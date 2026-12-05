using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 路線存檔：讀檔後樓梯仍知道要回哪裡 ----------

        private const string VisitSaveKey = "TempleTower_Visits";

        /// <summary>存成 "guid,originGuid,x,y,isCamp,campGuid;..."，跟著這一局的存檔走。</summary>
        private static void SaveVisits()
        {
            if (SaveManager.CurrentRun == null)
            {
                return;
            }
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            string data = string.Join(";", visits.Select(v => string.Join(",",
                v.Key, v.Value.originGuid,
                v.Value.returnPosition.x.ToString(culture), v.Value.returnPosition.y.ToString(culture),
                v.Value.isCamp ? "1" : "0", v.Value.campGuid ?? "", v.Value.isBoss ? "1" : "0", v.Value.nextGuid ?? "",
                v.Value.prevGuid ?? "", v.Value.prevPosition.x.ToString(culture), v.Value.prevPosition.y.ToString(culture))));
            SaveManager.CurrentRun.SetString(VisitSaveKey, data);
        }

        private static void LoadVisits()
        {
            if (SaveManager.CurrentRun == null)
            {
                return;
            }
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            int loaded = 0;
            foreach (string entry in (SaveManager.CurrentRun.GetString(VisitSaveKey, "") ?? "")
                         .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = entry.Split(',');
                if (f.Length < 6 || visits.ContainsKey(f[0]) ||
                    !float.TryParse(f[2], System.Globalization.NumberStyles.Float, culture, out float x) ||
                    !float.TryParse(f[3], System.Globalization.NumberStyles.Float, culture, out float y))
                {
                    continue;
                }
                visits[f[0]] = new TowerVisit
                {
                    originGuid = f[1], returnPosition = new Vector3(x, y, 0f), isCamp = f[4] == "1",
                    campGuid = string.IsNullOrEmpty(f[5]) ? null : f[5],
                    isBoss = f.Length > 6 && f[6] == "1",
                    nextGuid = f.Length > 7 && !string.IsNullOrEmpty(f[7]) ? f[7] : null,
                    prevGuid = f.Length > 8 && !string.IsNullOrEmpty(f[8]) ? f[8] : null,
                };
                if (f.Length > 10 &&
                    float.TryParse(f[9], System.Globalization.NumberStyles.Float, culture, out float px) &&
                    float.TryParse(f[10], System.Globalization.NumberStyles.Float, culture, out float py))
                {
                    visits[f[0]].prevPosition = new Vector3(px, py, 0f);
                }
                loaded++;
            }
            if (loaded > 0)
            {
                Plugin.Log.LogInfo($"[TempleTower] restored {loaded} tower route(s) from save");
            }
        }

        // ---------- 王房 ----------

        private static bool IsTowerCleared(string campGuid)
        {
            return campGuid != null && SaveManager.CurrentRun != null &&
                   SaveManager.CurrentRun.GetInt(ClearedSaveKeyPrefix + campGuid, 0) == 1;
        }

        // 高塔的王房：神殿王房或借用其他關卡的王房，都用 threatType = Boss 標記
        private static bool IsTowerBoss(FloorData floor)
        {
            return floor != null && floor.globalX == TowerMarkerX && floor.threatType == EFloorThreatType.Boss;
        }

        private static bool LocalPlayerInTowerBoss()
        {
            PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
            return player != null && DungeonManager.Instance != null && player.currentFloorGuid != null &&
                   DungeonManager.Instance.generatedFloors.TryGetValue(player.currentFloorGuid, out FloorData floor) &&
                   IsTowerBoss(floor);
        }

        // ---------- 多人：全隊一起移動（照原版 GoToNextPlaceTogether） ----------

        private const float PartyGatherDistance = 4f;   // 原版 GoToNextPlaceTogether.checkDistance

        /// <summary>
        /// 多人時，活著的玩家都在 point 附近才放行（原版 GoToNextPlaceTogether 的規則；在別處戰鬥的人自然不在附近）。
        /// 沒到齊就在 point 標記提示點並提示，回傳 false。單人一律 true。
        /// 要在任何副作用（建塔、改路線資料）之前呼叫。
        /// </summary>
        private static bool PartyGathered(PlayerAvatar trigger, Vector3 point)
        {
            List<PlayerSpawner> players = PlayerSpawner.MultiplayerList;
            if (players == null || players.Count <= 1) return true;
            bool gathered = players.All(s => s == null || s.PlayerAvatar == null || s.PlayerAvatar.IsDead ||
                                             Vector2.Distance(s.PlayerAvatar.transform.position, point) <= PartyGatherDistance);
            if (gathered) return true;
            if (trigger != null && trigger.spawner != null) trigger.spawner.CreateMultiplayPing(allowOnMultiplayer: true, point);
            ShowMessage(Text("等待其他玩家集合。", "等待其他玩家集合。", "Waiting for the other players to gather."));
            Plugin.Log.LogInfo($"[TempleTower] party not gathered at {point}");
            return false;
        }

        /// <summary>
        /// 把所有玩家移到同一層（原版 MoveTogether / GoToNextPlaceTogether 的做法，多帶塔需要的參數）。
        /// 單人時就是原本的 MoveFloor(trigger)。
        /// </summary>
        private static void MoveParty(DungeonManager dungeon, PlayerAvatar trigger, string floorGuid, bool keepPrevFloor = false, Vector3? overridePosition = null)
        {
            List<PlayerSpawner> players = PlayerSpawner.MultiplayerList;
            if (players == null || players.Count <= 1)
            {
                dungeon.MoveFloor(trigger, floorGuid, "FLOORSTARTING", 0, keepPrevFloor: keepPrevFloor, overridePosition: overridePosition);
                return;
            }
            foreach (PlayerSpawner spawner in players.ToList())
            {
                if (spawner == null || spawner.PlayerAvatar == null) continue;
                dungeon.MoveFloor(spawner.PlayerAvatar, floorGuid, "FLOORSTARTING", 0, keepPrevFloor: keepPrevFloor, overridePosition: overridePosition);
            }
            Plugin.Log.LogInfo($"[TempleTower] party ({players.Count}) -> {floorGuid}");
        }

        /// <summary>
        /// 打完王走樓梯：建下一座塔（新營地、新看板、下一個王），直接移到新營地。
        /// 舊營地和它的事件層不再用（跟 F7 重建一樣移除回程資訊）；上一輪的詛咒進度在 CreateTower 結算。
        /// </summary>
        private static void ContinueTower(DungeonManager dungeon, PlayerAvatar player, string bossGuid, TowerVisit visit)
        {
            if (!IsTowerCleared(visit.campGuid))
            {
                ShowMessage(Text("打倒高塔的主人之前，無法離開。", "打倒高塔的主人之前，无法离开。",
                    "You cannot leave until the master of the tower is defeated."));
                return;
            }
            if (IsFinalTower())
            {
                // 最後一座塔：先回營地（還能逛商店），從營地出口結算
                if (visit.campGuid != null && dungeon.generatedFloors.ContainsKey(visit.campGuid))
                {
                    Plugin.Log.LogInfo($"[TempleTower] final boss {bossGuid} cleared -> back to camp {visit.campGuid}, finish from camp exit");
                    MoveParty(dungeon, player, visit.campGuid);
                    return;
                }
                FinishRun(player);
                return;
            }
            if (TryEnterAbyssBoss(dungeon, visit))
            {
                return;
            }
            if (!dungeon.generatedFloors.TryGetValue(visit.originGuid, out FloorData originData))
            {
                Plugin.Log.LogError($"[TempleTower] continue tower: origin {visit.originGuid} not found, back to statue");
                MoveParty(dungeon, player, visit.originGuid, overridePosition: visit.returnPosition);
                return;
            }
            string oldCamp = visit.campGuid;
            foreach (string guid in visits.Where(v => v.Key == oldCamp || v.Value.campGuid == oldCamp).Select(v => v.Key).ToList())
            {
                visits.Remove(guid);
            }
            string newCamp = CreateTower(dungeon, visit.originGuid, originData, visit.returnPosition);
            if (newCamp == null)
            {
                Plugin.Log.LogError("[TempleTower] continue tower: build failed, back to statue");
                MoveParty(dungeon, player, visit.originGuid, overridePosition: visit.returnPosition);
                return;
            }
            Plugin.Log.LogInfo($"[TempleTower] boss {bossGuid} cleared -> next tower, camp {oldCamp} -> {newCamp}");
            MoveParty(dungeon, player, newCamp);
        }

        /// <summary>已經打倒第 TotalRounds 座塔的王（打王時計數已經 +1）。</summary>
        private static bool IsFinalTower()
        {
            int bosses = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0) : 0;
            return bosses >= TotalTowerRounds();
        }

        /// <summary>結束這一局並結算（跟原版終點的「世界盡頭的種子」一樣）。</summary>
        private static void FinishRun(PlayerAvatar player)
        {
            int bosses = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0) : 0;
            UIManager.Instance.GetElement<UI_MessageBoxHolder>().OpenYesNo(
                Text($"詛咒高塔已經完全征服（打倒 {bosses} 個高塔之王）。\n結算這一局嗎？",
                    $"诅咒高塔已经完全征服（打倒 {bosses} 个高塔之王）。\n结算这一局吗？",
                    $"The Cursed Tower is conquered ({bosses} tower masters defeated).\nFinish this run?"),
                () =>
                {
                    Plugin.Log.LogInfo($"[TempleTower] run finished after {bosses} tower boss(es)");
                    player.CancelCurrentAction();
                    player.spawner.RpcGameOver();
                }, null);
        }

        // 打倒高塔之王：記錄這座塔已完成，開放入口樓梯
        [HarmonyPatch(typeof(BossSpawner), nameof(BossSpawner.ClearBoss))]
        [HarmonyPostfix]
        private static void BossSpawner_ClearBoss_Postfix(BossSpawner __instance)
        {
            try
            {
                if (!NetworkServer.active || !TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    !IsTowerBoss(floor) || !TryGetVisit(floor.guid, out TowerVisit visit))
                {
                    return;
                }
                // 王房打完後原本會跑的劇情腳本（例如 Q 王的過場）不跑
                __instance.clearMiniscript = "";
                if (SaveManager.CurrentRun != null && SaveManager.CurrentRun.GetInt(ClearedSaveKeyPrefix + visit.campGuid, 0) == 0)
                {
                    SaveManager.CurrentRun.SetInt(BossCountSaveKey, SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0) + 1);
                }
                SaveManager.CurrentRun?.SetInt(ClearedSaveKeyPrefix + visit.campGuid, 1);
                Plugin.Log.LogInfo($"[TempleTower] tower boss cleared on {floor.name} (camp {visit.campGuid})");
                if (IsFinalTower())
                {
                    ShowMessage(Text("最後的高塔之主倒下了……走樓梯回營地，從營地出口結算這一局。",
                        "最后的高塔之主倒下了……走楼梯回营地，从营地出口结算这一局。",
                        "The last master of the tower has fallen... Return to camp and take its exit to finish the run."));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] boss clear failed: {e}");
            }
        }

        // 打倒王時每個玩家端都會收到這個 RPC：解成就、劇情開關、通關進度、圖鑑、樹商店、服裝解鎖……
        // 高塔的王房（包括借用的王房）全部略過
        [HarmonyPatch(typeof(BossSpawner), "UserCode_RpcClearAchievement__Int32__String__String")]
        [HarmonyPrefix]
        private static bool BossSpawner_RpcClearAchievement_Prefix(BossSpawner __instance)
        {
            try
            {
                if (TryGetFloorData(FindFloorOf(__instance), out FloorData floor) && IsTowerBoss(floor))
                {
                    Plugin.Log.LogInfo($"[TempleTower] skipped boss clear rewards/progression on {floor.name}");
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] boss clear rpc check failed: {e}");
            }
            return true;
        }

        // 王房原本會設定劇情開關（QBossClear）、解成就、記錄根之退通關，在高塔裡全部略過
        // （上面的 RPC 已經擋掉；這裡留著擋晚加入的玩家走的另一條路）
        [HarmonyPatch(typeof(BossSpawner), "ApplyClearProgressionLocal")]
        [HarmonyPrefix]
        private static bool BossSpawner_ApplyClearProgressionLocal_Prefix()
        {
            try
            {
                if (LocalPlayerInTowerBoss())
                {
                    Plugin.Log.LogInfo("[TempleTower] skipped boss clear progression (switch / achievement / hard mode clear)");
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] clear progression check failed: {e}");
            }
            return true;
        }

        private static readonly HashSet<string> loggedUpStairs = new HashSet<string>();

        /// <summary>
        /// 客戶端踩到塔裡的樓梯：擋下來並提示等房主。路線紀錄（visits）在房主的存檔裡，客戶端查不到，
        /// 所以先用同步的樓層標記判斷是不是塔，否則會掉回原版樓梯、打開大地圖（2026-11-21 多人實測）。
        /// </summary>
        private static bool BlockClientTowerStair(FloorGenerator floor)
        {
            if (NetworkServer.active || !TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX)
            {
                return false;
            }
            ShowMessage(Text("請等待房主移動。", "请等待房主移动。", "Wait for the host to move."));
            return true;
        }

        /// <summary>這一層現在是否還在場上（有 FloorGenerator），不是只有樓層資料。</summary>
        private static bool IsFloorLoaded(string guid)
        {
            return guid != null && FloorGenerator.FloorGenerators.Any(f => f != null && f.guid == guid);
        }

        // 王房入口的樓梯（往上）原本不能用；打完王後開放，用來離開高塔
        [HarmonyPatch(typeof(DungeonStair), "IsInteractable")]
        [HarmonyPostfix]
        private static void DungeonStair_IsInteractable_Postfix(DungeonStair __instance, ref bool __result)
        {
            if (__result || __instance.stairDir == EStairDir.Down)
            {
                return;
            }
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) || !TryGetVisit(floor.guid, out TowerVisit visit))
                {
                    return;
                }
                if (!loggedUpStairs.Contains(floor.guid))
                {
                    loggedUpStairs.Add(floor.guid);
                    Plugin.Log.LogInfo($"[TempleTower] up stair on {floor.name} ({floor.guid}): prev={visit.prevGuid ?? "none"}, " +
                                       $"prevLoaded={IsFloorLoaded(visit.prevGuid)}");
                }
                if (IsTowerBoss(floor) && IsTowerCleared(visit.campGuid))
                {
                    __result = true;
                }
                // 兩層事件的第二層：入口樓梯可以回第一層（跟一般關卡一樣）
                // 只在上一層還留著（沒被刪掉）時才能回去：讀檔後上一層會重新生成，回去等於重拿獎勵
                else if (IsFloorLoaded(visit.prevGuid))
                {
                    __result = true;
                }
            }
            catch (Exception)
            {
            }
        }

        private static bool TryGetVisit(string floorGuid, out TowerVisit visit)
        {
            if (!visits.TryGetValue(floorGuid, out visit))
            {
                LoadVisits();
                if (!visits.TryGetValue(floorGuid, out visit))
                {
                    return false;
                }
            }
            // 舊版建的塔沒有記第二層的上一層：從第一層的 nextGuid 反查
            if (visit.prevGuid == null)
            {
                string prev = visits.FirstOrDefault(v => v.Value.nextGuid == floorGuid).Key;
                if (prev != null)
                {
                    visit.prevGuid = prev;
                }
            }
            return true;
        }

        // ---------- 樓梯提示：靠近樓梯時顯示要去哪裡 ----------

        private static readonly HashSet<int> labeledStairs = new HashSet<int>();

        /// <summary>
        /// 依同步的樓層資料推算目的地（每個玩家都能算）：
        /// 營地 / 王房 → 離開高塔；兩層事件的第一層（中頭目標記、但不是小王圖）→ 下一層；其他事件 → 回營地。
        /// </summary>
        private static void LabelTowerStairs(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX)
                {
                    return;
                }
                // 重新讀設定檔：改了 StairLight* 不用重開遊戲，下次進樓層就生效
                try { stairLightCamp.ConfigFile.Reload(); } catch (Exception) { }
                string label;
                bool light;
                bool portal;   // true = 神殿傳送陣（菱形）；false = 營地那種地板上的框
                if (IsTowerBoss(data))
                {
                    // 打完王回營地（下一座塔的營地；最後一座塔回原本的營地，從營地出口結算）；下一關是深淵的 Q 就直接過去
                    label = IsAbyssBossRound(TowerRound() + 1)
                        ? Text("前往深淵", "前往深渊", "Enter the abyss")
                        : Text("回到營地", "回到营地", "Return to camp");
                    light = stairLightCamp.Value;
                    portal = true;
                }
                else if (data.name == CampFloor)
                {
                    label = IsFinalTower() && IsTowerCleared(data.guid)
                        ? Text("結算這一局", "结算这一局", "Finish the run")
                        : Text("高塔沒有回頭路", "高塔没有回头路", "There is no way back");
                    light = stairLightLeave.Value;
                    portal = data.name != CampFloor;   // 營地本來就是框；王房出口是別種樓梯，不動
                }
                else if ((data.threatType == EFloorThreatType.MiniBoss && data.name != MinibossFloor) ||
                         (TryGetVisit(data.guid, out TowerVisit labelVisit) &&
                          (labelVisit.nextGuid != null ||
                           (TryGetPendingFirstMiracle(labelVisit.campGuid, out string pendingMiracle) && pendingMiracle != data.guid))))
                {
                    // 後面還有接一層（小王圖、獎勵房），或是第一個任務（出口先到奇蹟房）
                    label = Text("前往下一層", "前往下一层", "Go to the next floor");
                    light = stairLightNext.Value;
                    portal = stairPortalNext.Value;
                }
                else
                {
                    label = Text("回到營地", "回到营地", "Return to camp");
                    light = stairLightCamp.Value;
                    portal = stairPortalCamp.Value;
                }
                // 借用的王房的自訂樓梯（原本通往下一區）：在高塔裡也是離開高塔
                foreach (DungeonStairCustom custom in floor.GetComponentsInChildren<DungeonStairCustom>(true))
                {
                    Interactable interactable = custom.GetComponent<Interactable>();
                    if (interactable != null && labeledStairs.Add(interactable.GetInstanceID()))
                    {
                        interactable.InteractionString += () => label;
                    }
                }
                // 深層洞窟王房的封印之門：在高塔裡也是離開王房
                foreach (DeepCaveRootDoor door in floor.GetComponentsInChildren<DeepCaveRootDoor>(true))
                {
                    if (door.interactable != null && labeledStairs.Add(door.interactable.GetInstanceID()))
                    {
                        door.interactable.InteractionString += () => label;
                    }
                }
                foreach (DungeonStair stair in floor.GetComponentsInChildren<DungeonStair>(true))
                {
                    // 一般層只有往下的樓梯是出口；王房的出口是入口那個往上的樓梯
                    bool isExit = stair.stairDir == EStairDir.Down || IsTowerBoss(data);
                    Interactable interactable = stair.GetComponent<Interactable>();
                    if (interactable == null || !labeledStairs.Add(interactable.GetInstanceID()))
                    {
                        continue;
                    }
                    if (!isExit)
                    {
                        // 兩層事件的第二層（小王圖）：入口樓梯回上一層
                        if ((data.name == MinibossFloor && data.threatType == EFloorThreatType.MiniBoss) ||
                            (TryGetVisit(data.guid, out TowerVisit upVisit) && upVisit.prevGuid != null))
                        {
                            string back = Text("回到上一層", "回到上一层", "Back to the previous floor");
                            interactable.InteractionString += () => back;
                        }
                        continue;
                    }
                    interactable.InteractionString += () => label;
                    foreach (Transform child in stair.GetComponentsInChildren<Transform>(true))
                    {
                        if (child == stair.transform)
                        {
                            continue;
                        }
                        // 用「有沒有光」區分目的地：關掉傳送陣底下的 Light 2D
                        if (!light && child.name.StartsWith("Light 2D"))
                        {
                            child.gameObject.SetActive(false);
                        }
                        // 營地出口的樣子：關掉菱形本體（Renderer），只留地板上的框（9-Sliced）
                        if (!portal && child.name == "Renderer" && child.GetComponent<SpriteRenderer>() != null)
                        {
                            child.gameObject.SetActive(false);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stair label failed: {e}");
            }
        }

        // ---------- 樓梯：戰鬥層 → 營地；營地 → 石像 ----------

        // 借用的王房有通往原版下一區的自訂樓梯（例如黑豹王房 → 圖書館入口），在高塔裡改成離開高塔
        [HarmonyPatch(typeof(DungeonStairCustom), nameof(DungeonStairCustom.MoveTo))]
        [HarmonyPrefix]
        private static bool DungeonStairCustom_MoveTo_Prefix(DungeonStairCustom __instance, GameObject actor)
        {
            try
            {
                FloorGenerator floor = FindFloorOf(__instance);
                if (BlockClientTowerStair(floor))
                {
                    return false;
                }
                if (floor == null || floor.guid == null || !TryGetVisit(floor.guid, out TowerVisit visit))
                {
                    return true;
                }
                if (!actor.TryGetComponent<PlayerAvatar>(out var player))
                {
                    return false;
                }
                DungeonManager dungeon = DungeonManager.Instance;
                if (!dungeon.isServer)
                {
                    ShowMessage(Text("請等待房主移動。", "请等待房主移动。", "Wait for the host to move."));
                    return false;
                }
                if (visit.isBoss && IsTowerCleared(visit.campGuid))
                {
                    if (PartyGathered(player, __instance.transform.position)) ContinueTower(dungeon, player, floor.guid, visit);
                }
                else
                {
                    ShowMessage(Text("打倒高塔的主人之前，無法離開。", "打倒高塔的主人之前，无法离开。",
                        "You cannot leave until the master of the tower is defeated."));
                }
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] custom stair failed: {e}");
                return false;
            }
        }

        // 深淵 Q 房打完的傳點：原版通往 DeepCaveDark_QTemple，從塔過來的這一局改成回塔（這個方法只在房主端執行）
        // 已經從這張 Q 房回塔了：之後的請求一律擋掉。多人時每個人按傳點都會送一次請求，
        // 第一個回塔後回塔資料已清掉，第二個會掉回原版、把全隊帶去 DeepCaveDark_QTemple（正式劇情的神殿）
        private static string abyssReturnedFloor;

        [HarmonyPatch(typeof(GoToNextPlaceTogether), "UserCode_CmdMoveRequest__PlayerAvatar")]
        [HarmonyPrefix]
        private static bool GoToNextPlaceTogether_MoveRequest_Prefix(GoToNextPlaceTogether __instance)
        {
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) || floor.name != AbyssBossFloor)
                {
                    return true;
                }
                if (floor.guid == abyssReturnedFloor)
                {
                    Plugin.Log.LogInfo($"[TempleTower] abyss portal: already returned to the tower, extra request ignored");
                    return false;
                }
                if (string.IsNullOrEmpty(SaveManager.CurrentRun?.GetString(AbyssReturnKey, "")))
                {
                    return true;
                }
                // 還有隊友沒到傳點旁：交給原版顯示等待訊息（原版這時不會移動）
                if (PlayerSpawner.MultiplayerList.Any(p => !p.PlayerAvatar.IsDead &&
                        Vector2.Distance(p.transform.position, __instance.transform.position) > __instance.checkDistance))
                {
                    return true;
                }
                if (!TryReturnFromAbyss(DungeonManager.Instance)) return true;
                abyssReturnedFloor = floor.guid;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] abyss portal failed: {e}");
                return true;
            }
        }

        // 深層洞窟王房的封印之門（蜥蜴、鳥）：原版解封後換到深淵關卡。
        // 高塔裡打倒王後放行，動畫和換關卡都照原版；下一關不接深淵（ChainAbyssBoss 關閉）時直接離開王房。
        // 用同步的樓層標記判斷，visits 只在房主端，客戶端也要擋下來
        [HarmonyPatch(typeof(DeepCaveRootDoor), "HandleInteraction")]
        [HarmonyPrefix]
        private static bool DeepCaveRootDoor_HandleInteraction_Prefix(DeepCaveRootDoor __instance, GameObject actor)
        {
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) || floor.globalX != TowerMarkerX)
                {
                    return true;
                }
                if (!actor.TryGetComponent<PlayerAvatar>(out var player))
                {
                    return false;
                }
                DungeonManager dungeon = DungeonManager.Instance;
                if (!dungeon.isServer)
                {
                    ShowMessage(Text("請等待房主移動。", "请等待房主移动。", "Wait for the host to move."));
                    return false;
                }
                if (AbyssMovePending())
                {
                    return true;   // 已經放行過（原版重試）
                }
                if (!TryGetVisit(floor.guid, out TowerVisit visit) || !visit.isBoss)
                {
                    return false;
                }
                if (!IsTowerCleared(visit.campGuid))
                {
                    ShowMessage(Text("打倒高塔的主人之前，無法離開。", "打倒高塔的主人之前，无法离开。",
                        "You cannot leave until the master of the tower is defeated."));
                    return false;
                }
                if (PrepareAbyssMove(visit))
                {
                    return true;
                }
                ContinueTower(dungeon, player, floor.guid, visit);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] root door failed: {e}");
                return false;
            }
        }

        // 高塔的樓層不能直接換到原版關卡（換過去就回不了塔）；只放行已經準備好回塔資料的深淵
        [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.RequestMoveStage))]
        [HarmonyPrefix]
        private static bool PlayerAvatar_RequestMoveStage_Prefix(PlayerAvatar __instance, string stageName)
        {
            try
            {
                DungeonManager dungeon = DungeonManager.Instance;
                if (dungeon == null || __instance.currentFloorGuid == null ||
                    !dungeon.generatedFloors.TryGetValue(__instance.currentFloorGuid, out FloorData floor) ||
                    floor.globalX != TowerMarkerX)
                {
                    return true;
                }
                if (stageName == AbyssStage && AbyssMovePending())
                {
                    return true;
                }
                Plugin.Log.LogWarning($"[TempleTower] blocked stage move to {stageName} from tower floor {floor.name}");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stage move check failed: {e}");
                return false;
            }
        }

        [HarmonyPatch(typeof(DungeonStair), nameof(DungeonStair.MoveTo))]
        [HarmonyPrefix]
        private static bool DungeonStair_MoveTo_Prefix(DungeonStair __instance, GameObject actor)
        {
            try
            {
                FloorGenerator floor = FindFloorOf(__instance);
                if (BlockClientTowerStair(floor))
                {
                    return false;
                }
                if (floor == null || floor.guid == null || !TryGetVisit(floor.guid, out TowerVisit visit))
                {
                    return true;
                }
                if (!actor.TryGetComponent<PlayerAvatar>(out var player))
                {
                    return false;
                }
                DungeonManager dungeon = DungeonManager.Instance;
                if (!dungeon.isServer)
                {
                    ShowMessage(Text("請等待房主移動。", "请等待房主移动。", "Wait for the host to move."));
                    return false;
                }
                if (visit.isBoss && !IsTowerCleared(visit.campGuid))
                {
                    // 借用的王房可能有往下的樓梯（一般樓梯永遠可用），打倒王之前不能走
                    ShowMessage(Text("打倒高塔的主人之前，無法離開。", "打倒高塔的主人之前，无法离开。",
                        "You cannot leave until the master of the tower is defeated."));
                }
                else if (__instance.stairDir == EStairDir.Up && !visit.isBoss)
                {
                    // 只有兩層事件的第二層入口能用：回第一層出口旁
                    if (IsFloorLoaded(visit.prevGuid) && PartyGathered(player, __instance.transform.position))
                    {
                        Plugin.Log.LogInfo($"[TempleTower] second floor {floor.guid} -> back to {visit.prevGuid}");
                        // keepPrevFloor：兩層之間來回時不銷毀另一層，怪和掉落物都留著（像同一張大圖）
                        MoveParty(dungeon, player, visit.prevGuid, keepPrevFloor: true,
                            overridePosition: visit.prevPosition != Vector3.zero ? visit.prevPosition : (Vector3?)null);
                    }
                }
                else if (visit.isBoss)
                {
                    if (PartyGathered(player, __instance.transform.position)) ContinueTower(dungeon, player, floor.guid, visit);
                }
                else if (visit.isCamp && IsFinalTower() && IsTowerCleared(floor.guid))
                {
                    // 最後一座塔的王打倒後回到營地：營地出口就是結算
                    FinishRun(player);
                }
                else if (visit.isCamp)
                {
                    // 高塔沒有回頭路：營地出口不能走（出口旁有上升粒子、互動文字「高塔沒有回頭路」，不另外跳訊息）
                }
                else if (!PartyGathered(player, __instance.transform.position))
                {
                    // 下面都是會移動的出口：沒到齊就不走
                }
                else if (visit.nextGuid != null && dungeon.generatedFloors.ContainsKey(visit.nextGuid))
                {
                    Plugin.Log.LogInfo($"[TempleTower] event floor {floor.guid} -> second floor {visit.nextGuid}");
                    // 記下第一層出口的位置，第二層往回走時回到這裡
                    if (TryGetVisit(visit.nextGuid, out TowerVisit next))
                    {
                        next.prevGuid = floor.guid;
                        next.prevPosition = player.transform.position;
                        SaveVisits();
                    }
                    MoveParty(dungeon, player, visit.nextGuid, keepPrevFloor: true);
                }
                else if (TryGetPendingFirstMiracle(visit.campGuid, out string miracleGuid) && miracleGuid != floor.guid)
                {
                    // 第一個任務完成：先到神殿奇蹟房，之後從奇蹟房回營地。
                    // 接成兩層（跟小王事件一樣）：這一層的下一層 = 奇蹟房，奇蹟房的入口樓梯可以走回這一層
                    Plugin.Log.LogInfo($"[TempleTower] event floor {floor.guid} -> first-task miracle floor {miracleGuid}");
                    SaveManager.CurrentRun.SetString(FirstMiracleKey, "done");
                    visit.nextGuid = miracleGuid;
                    if (TryGetVisit(miracleGuid, out TowerVisit miracleVisit))
                    {
                        miracleVisit.prevGuid = floor.guid;
                        miracleVisit.prevPosition = player.transform.position;
                    }
                    SaveVisits();
                    MoveParty(dungeon, player, miracleGuid, keepPrevFloor: true);
                }
                else
                {
                    Plugin.Log.LogInfo($"[TempleTower] event floor {floor.guid} -> camp {visit.campGuid}");
                    BumpMerchantRefresh(visit.campGuid);
                    MoveParty(dungeon, player, visit.campGuid);
                }
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stair failed: {e}");
                return true;
            }
        }
    }
}
