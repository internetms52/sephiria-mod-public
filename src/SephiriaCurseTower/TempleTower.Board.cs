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
        // ---------- 看板畫面：在營地打開世界地圖時，改畫高塔看板 ----------

        private static StageEntity_GrasslandTown townStage;

        private static StageEntity_GrasslandTown FindTownStage()
        {
            if (townStage == null)
            {
                townStage = PrefabCatalog.Loaded<StageEntity_GrasslandTown>()
                    .FirstOrDefault(s => s.questSelectionBoardPrefab != null && s.questSelectionBoardEventPrefab != null);
            }
            return townStage;
        }

        // 原版 OnOpened 會把目前樓層的 connectionToOtherFloors 逐一拿去 floorElements[guid] 設成可點，
        // 但高塔樓層是 isHidden、原版地圖沒有它們的節點 → KeyNotFoundException（原版自己 catch，只印紅字）。
        // 原版跑的期間暫時把營地的連接清空讓它跳過，看板接手前再還原（看板自己會處理可點、聚焦）。
        private static FloorData hiddenConnectionsCamp;
        private static string[] hiddenConnections;

        [HarmonyPatch(typeof(UI_NewWorldMapPanel), nameof(UI_NewWorldMapPanel.OnOpened))]
        [HarmonyPrefix]
        private static void WorldMap_OnOpened_Prefix(UI_NewWorldMapPanel __instance)
        {
            try
            {
                RestoreCampConnections();
                if (!enabled.Value || __instance.openedForCheating)
                {
                    return;
                }
                var player = Traverse.Create(__instance).Field("playerAvatar").GetValue<PlayerAvatar>();
                if (player == null || !IsTowerCamp(player.currentFloorGuid, out FloorData camp))
                {
                    return;
                }
                hiddenConnectionsCamp = camp;
                hiddenConnections = camp.connectionToOtherFloors;
                camp.connectionToOtherFloors = new string[0];
            }
            catch (Exception e)
            {
                RestoreCampConnections();
                Plugin.Log.LogError($"[TempleTower] world map prefix failed: {e}");
            }
        }

        // 原版若丟出例外 postfix 不會跑，finalizer 一定會跑
        [HarmonyPatch(typeof(UI_NewWorldMapPanel), nameof(UI_NewWorldMapPanel.OnOpened))]
        [HarmonyFinalizer]
        private static void WorldMap_OnOpened_Finalizer() => RestoreCampConnections();

        private static void RestoreCampConnections()
        {
            if (hiddenConnectionsCamp != null)
            {
                hiddenConnectionsCamp.connectionToOtherFloors = hiddenConnections;
                hiddenConnectionsCamp = null;
                hiddenConnections = null;
            }
        }

        [HarmonyPatch(typeof(UI_NewWorldMapPanel), nameof(UI_NewWorldMapPanel.OnOpened))]
        [HarmonyPostfix]
        private static void WorldMap_OnOpened_Postfix(UI_NewWorldMapPanel __instance)
        {
            try
            {
                RestoreCampConnections();
                if (!enabled.Value || __instance.openedForCheating)
                {
                    return;
                }
                var player = Traverse.Create(__instance).Field("playerAvatar").GetValue<PlayerAvatar>();
                if (player == null || !IsTowerCamp(player.currentFloorGuid, out FloorData camp))
                {
                    return;
                }
                BuildTowerBoard(__instance, player, camp);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] build board UI failed: {e}");
            }
        }

        private static readonly string[][] NormalEventNames =
        {
            new[] { "肅清殘黨", "肃清残党", "Purge the Remnants" },
            new[] { "掃蕩迴廊", "扫荡回廊", "Sweep the Corridors" },
            new[] { "守住祭壇", "守住祭坛", "Hold the Altar" },
            new[] { "擊退入侵者", "击退入侵者", "Repel the Intruders" },
        };

        private static readonly MethodInfo createFloorElements =
            AccessTools.Method(typeof(UI_NewWorldMapPanel), "CreateFloorElements");

        /// <summary>用世界地圖原本的節點（圖示、說明框、點擊移動都沿用）。</summary>
        private static UI_WorldMapStageElement CreateMapNode(UI_NewWorldMapPanel panel, FloorData floor, RectTransform parent, float x, float y)
        {
            try
            {
                return (UI_WorldMapStageElement)createFloorElements.Invoke(panel, new object[] { floor, parent, x, y });
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] map node for {floor.name} failed: {e}");
                return null;
            }
        }

        private static void BuildTowerBoard(UI_NewWorldMapPanel panel, PlayerAvatar player, FloorData camp)
        {
            StageEntity_GrasslandTown town = FindTownStage();
            if (town == null)
            {
                Plugin.Log.LogError("[TempleTower] town stage (board prefabs) not found");
                return;
            }

            panel.ClearAll();
            Traverse traverse = Traverse.Create(panel);
            var stageAreas = traverse.Field("stageAreas").GetValue<Dictionary<string, RectTransform>>();
            var boardEvents = traverse.Field("boardEventElements").GetValue<Dictionary<string, UI_NewWorldMapStageBoardEvent>>();

            // 跟 AddStage 一樣建立一個區塊，放進 stageAreas 讓 ClearAll 一起清掉
            RectTransform area = new GameObject("StageUI_TempleTower", typeof(RectTransform)).GetComponent<RectTransform>();
            area.SetParent(panel.bgContent, worldPositionStays: false);
            area.anchorMin = area.anchorMax = area.pivot = new Vector2(0.5f, 1f);
            stageAreas["TempleTower"] = area;

            var floorElements = traverse.Field("floorElements").GetValue<Dictionary<string, UI_WorldMapStageElement>>();
            FloorData bossFloor = camp.connectionToOtherFloors
                .Select(g => DungeonManager.Instance.generatedFloors.TryGetValue(g, out FloorData f) ? f : null)
                .FirstOrDefault(IsBoardBoss);

            // 跟草原鎮一樣：上方是目前所在的營地節點、中間看板、下方王的節點
            float bottom = 0f;
            UI_WorldMapStageElement head = CreateMapNode(panel, camp, area, 0f, 0f);
            if (head != null)
            {
                head.SetInteractable(false);
                floorElements[camp.guid] = head;
                bottom = head.rectTransform.anchoredPosition.y - head.rectTransform.sizeDelta.y;
            }

            UI_NewWorldMapStageBoard board = UnityEngine.Object.Instantiate(town.questSelectionBoardPrefab, area)
                .GetComponent<UI_NewWorldMapStageBoard>();
            panel.boardObject = board;
            board.rectTransform.anchoredPosition = new Vector2(0f, bottom - town.distanceBetweenNodes);
            ReplaceBoardTitle(board);

            GrasslandTownEventEntity baseEntity = town.nodeEvents.FirstOrDefault(e => e != null);
            int cleared = camp.connectionToOtherFloors.Count(g => g != bossFloor?.guid && player.floorTravelHistory.Contains(g));
            // 要完成的場數：最多 3 場；詛咒只剩 1～2 個時，事件比 3 少，就以事件數為準
            int eventCount = camp.connectionToOtherFloors.Count(g => g != bossFloor?.guid);
            int requiredClears = Mathf.Max(1, Mathf.Min(MaxClears, eventCount));
            bool full = cleared >= requiredClears;

            GameObject firstSelectable = null;
            int normalIndex = 0;
            foreach (string guid in camp.connectionToOtherFloors)
            {
                if (!DungeonManager.Instance.generatedFloors.TryGetValue(guid, out FloorData floor) || IsBoardBoss(floor))
                {
                    continue;
                }
                bool isVisited = player.floorTravelHistory.Contains(guid);
                bool cursed = TryGetCurse(floor, out string curseKey, out _, out int cursePoints, out int curseLevel);

                UI_NewWorldMapStageBoardEvent element = UnityEngine.Object.Instantiate(town.questSelectionBoardEventPrefab, board.content)
                    .GetComponent<UI_NewWorldMapStageBoardEvent>();
                // 詛咒事件：獎勵圖示顯示「未知」（兩份隨機），借用困難戰鬥的威脅圖示
                element.SetEvent(baseEntity,
                    cursed ? EFloorMainEventType.Unknown : floor.mainEventType,
                    floor.threatType == EFloorThreatType.MiniBoss ? EFloorThreatType.MiniBoss
                    : cursed ? EFloorThreatType.HardBattle : floor.threatType,
                    floor, isVisited);

                if (cursed)
                {
                    string name = ShardName(curseKey);
                    string lv = ShardLevelText(curseKey, curseLevel);
                    // 標題放不下級數（會換行），級數只寫在說明
                    element.eventNameText.text = Text($"<color=#ff6060>【詛咒】{name} +{cursePoints}</color>",
                        $"<color=#ff6060>【诅咒】{name} +{cursePoints}</color>", $"<color=#ff6060>[Curse] {name} +{cursePoints}</color>");
                    element.eventDescriptionText.text = Text(
                        $"接受後，這一局根之退「{name}」立即永久提升 {cursePoints} 級（{lv}）。",
                        $"接受后，这一局根之退「{name}」立即永久提升 {cursePoints} 级（{lv}）。",
                        $"Accepting it raises \"{name}\" by {cursePoints} ({lv}) for the rest of this run.");
                }
                else
                {
                    string[] names = NormalEventNames[normalIndex++ % NormalEventNames.Length];
                    element.eventNameText.text = Text(names[0], names[1], names[2]);
                    element.eventDescriptionText.text = Text("擊敗神殿中的敵人，獲得獎勵。",
                        "击败神殿中的敌人，获得奖励。", "Defeat the enemies in the temple to earn a reward.");
                }

                if (full && !isVisited)
                {
                    element.SetInteractable(false);
                }
                TowerEventTooltip tooltip = element.buttonBase.gameObject.AddComponent<TowerEventTooltip>();
                tooltip.floor = floor;

                element.OnClick += OnBoardEventClicked;
                boardEvents[guid] = element;
                if (firstSelectable == null && !isVisited && !full)
                {
                    firstSelectable = element.buttonBase.gameObject;
                }
            }
            board.SetVisitedEventCount(requiredClears, Mathf.Min(cleared, requiredClears));
            LayoutRebuilder.ForceRebuildLayoutImmediate(board.rectTransform);
            bottom = board.rectTransform.anchoredPosition.y - board.rectTransform.sizeDelta.y;

            // 王的節點：完成 3 場前不能點
            UI_WorldMapStageElement bossNode = null;
            if (bossFloor != null)
            {
                bossNode = CreateMapNode(panel, bossFloor, area, 0f, bottom - town.distanceBetweenNodes);
                if (bossNode != null)
                {
                    // 最後一座塔打完王會回到這個營地：王已經打倒，不能再點進去
                    bossNode.SetInteractable(full && !IsTowerCleared(camp.guid));
                    floorElements[bossFloor.guid] = bossNode;
                    bottom = bossNode.rectTransform.anchoredPosition.y - bossNode.rectTransform.sizeDelta.y;
                }
            }
            area.sizeDelta = new Vector2(0f, -bottom);

            // 把看板移到畫面中間
            Vector2 focus = board.rectTransform.anchoredPosition + area.anchoredPosition -
                            new Vector2(0f, board.rectTransform.sizeDelta.y * 0.33f);
            panel.bgContent.anchoredPosition = new Vector2(0f, -focus.y - 180f);
            if (head != null)
            {
                panel.player.position = head.transform.position;
                panel.player.anchoredPosition -= new Vector2(0f, head.rectTransform.sizeDelta.y * 0.5f);
            }
            else
            {
                panel.player.anchoredPosition = area.anchoredPosition + board.rectTransform.anchoredPosition + new Vector2(0f, 60f);
            }
            panel.defaultSelectable = full && bossNode != null
                ? bossNode.gameObject
                : firstSelectable ?? boardEvents.Values.FirstOrDefault()?.buttonBase.gameObject;

            Plugin.Log.LogInfo($"[TempleTower] board UI built with {boardEvents.Count} event(s), cleared {cleared}/{requiredClears}");
        }

        /// <summary>換掉看板上第二個城鎮的文字：標題「修繕現況板」與下方的說明。</summary>
        private static void ReplaceBoardTitle(UI_NewWorldMapStageBoard board)
        {
            ReplaceBoardText(board, "UI_WorldMap_QuestBoard_Title",
                Text("詛咒高塔", "诅咒高塔", "Cursed Tower"));
            ReplaceBoardText(board, "UI_WorldMap_QuestBoard_EventList",
                Text("你被捲入了時空的異變當中，完成任務以離開詛咒高塔。",
                    "你被卷入了时空的异变当中，完成任务以离开诅咒高塔。",
                    "You have been caught in a rift of time and space. Complete the quests to escape the Cursed Tower."));
        }

        private static void ReplaceBoardText(UI_NewWorldMapStageBoard board, string key, string replacement)
        {
            string raw = new LocalizedString(key).ToString();
            var originals = new HashSet<string> { raw.Trim() };
            try
            {
                originals.Add(KeywordDatabase.Convert(raw).Trim());
                originals.Add(KeywordDatabase.Convert(raw, useColor: false, useSprite: false).Trim());
            }
            catch (Exception)
            {
            }
            string original = raw;
            string title = replacement;
            int replaced = 0;
            foreach (TMPro.TMP_Text text in board.GetComponentsInChildren<TMPro.TMP_Text>(true))
            {
                if (text.transform.IsChildOf(board.content) || string.IsNullOrEmpty(raw) || !originals.Contains(text.text.Trim()))
                {
                    continue;
                }
                // 停掉同一個物件上的在地化元件，免得之後又被改回原本的字
                foreach (MonoBehaviour behaviour in text.GetComponents<MonoBehaviour>())
                {
                    if (behaviour != text && behaviour.GetType().Name.IndexOf("Locali", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        behaviour.enabled = false;
                    }
                }
                text.text = title;
                replaced++;
            }
            if (replaced == 0)
            {
                Plugin.Log.LogWarning($"[TempleTower] board text {key} '{original}' not found; texts: " +
                    string.Join(" | ", board.GetComponentsInChildren<TMPro.TMP_Text>(true)
                        .Where(t => !t.transform.IsChildOf(board.content))
                        .Select(t => $"{t.name}='{t.text}'")));
            }
        }

        /// <summary>選到事件時，下方說明框的內容（跟世界地圖節點同一種）。</summary>
        internal static KeywordArray BuildTooltip(FloorData floor)
        {
            var list = new List<KeywordArray.Element>();
            bool cursed = TryGetCurse(floor, out string curseKey, out EFloorMainEventType second, out int cursePoints, out int curseLevel);
            AddRewardLine(list, floor.mainEventType);
            if (!cursed && TryGetSecondReward(floor, out EFloorMainEventType normalSecond, out _))
            {
                AddRewardLine(list, normalSecond);
            }
            if (floor.threatType == EFloorThreatType.MiniBoss)
            {
                KeywordEntity mb = KeywordDatabase.GetEntity($"Node_Threat_{EFloorThreatType.MiniBoss}");
                if (mb != null)
                {
                    list.Add(new KeywordArray.Element(
                        KeywordDatabase.Convert(mb.GetVisualText(), useColor: false, useSprite: false),
                        KeywordDatabase.Convert(mb.description.ToString(), useColor: false, useSprite: false),
                        mb.keywordImage));
                }
            }
            if (cursed)
            {
                if (second != EFloorMainEventType.None) AddRewardLine(list, second);
                if (CurseHasLottery(floor))
                {
                    KeywordEntity unknown = KeywordDatabase.GetEntity($"Node_Event_{EFloorMainEventType.Unknown}");
                    list.Add(new KeywordArray.Element(
                        Text("隨機獎勵 ？", "随机奖励 ？", "Random reward ?"),
                        Text("最後一間是抽籤房，進去才知道是哪一種獎勵。", "最后一间是抽签房，进去才知道是哪一种奖励。",
                            "The last room is a lottery: the reward is revealed when you enter."),
                        unknown != null ? unknown.keywordImage : null));
                }
                HardModeShardEntity shard = HardModeDatebase.Find(curseKey);
                KeywordEntity threat = KeywordDatabase.GetEntity($"Node_Threat_{EFloorThreatType.HardBattle}");
                string name = ShardName(curseKey);
                string description = shard != null
                    ? KeywordDatabase.Convert(shard.GetConvertedDescription(curseLevel), useColor: false, useSprite: false)
                    : "";
                list.Add(new KeywordArray.Element(
                    Text($"詛咒：{name} +{cursePoints}（{ShardLevelText(curseKey, curseLevel)}）", $"诅咒：{name} +{cursePoints}（{ShardLevelText(curseKey, curseLevel)}）",
                        $"Curse: {name} +{cursePoints} ({ShardLevelText(curseKey, curseLevel)})"),
                    description + Text("\n接受任務時立即生效，這一局永久有效。", "\n接受任务时立即生效，这一局永久有效。", "\nTakes effect on accepting, for the rest of this run."),
                    threat != null ? threat.keywordImage : null));
            }
            return new KeywordArray(list.ToArray());
        }

        private static void AddRewardLine(List<KeywordArray.Element> list, EFloorMainEventType type)
        {
            KeywordEntity entity = KeywordDatabase.GetEntity($"Node_Event_{type}");
            if (entity == null)
            {
                return;
            }
            list.Add(new KeywordArray.Element(
                KeywordDatabase.Convert(entity.GetVisualText(), useColor: false, useSprite: false),
                KeywordDatabase.Convert(entity.description.ToString(), useColor: false, useSprite: false),
                entity.keywordImage));
        }

        private static void OnBoardEventClicked(UI_NewWorldMapStageBoardEvent element)
        {
            try
            {
                PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                if (player == null || element.floor == null)
                {
                    return;
                }
                Plugin.Log.LogInfo($"[TempleTower] board event clicked: {element.floor.name} ({element.floor.guid})");
                if (player.isServer)
                {
                    player.MoveFloorViaWorldmap(element.floor.guid, delayOnMultiplayer: true, "FLOORSTARTING");
                }
                else
                {
                    player.MoveToFloorAppeal(element.floor.guid);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] board click failed: {e}");
            }
        }
    }

    /// <summary>看板事件被選到（鍵盤 / 手把）或滑鼠移上去時，顯示獎勵與詛咒說明。</summary>
    internal class TowerEventTooltip : MonoBehaviour, ISelectHandler, IDeselectHandler,
        IPointerEnterHandler, IPointerExitHandler, IUITooltipOpener
    {
        public FloorData floor;

        public bool Showing { get; set; }

        public UI_BaseTooltip LastTooltip { get; set; }

        public void OnSelect(BaseEventData eventData) => Open();

        public void OnPointerEnter(PointerEventData eventData) => Open();

        public void OnDeselect(BaseEventData eventData) => Showing = false;

        public void OnPointerExit(PointerEventData eventData) => Showing = false;

        private void OnDisable() => Showing = false;

        private void Open()
        {
            try
            {
                if (floor == null) return;
                KeywordArray data = TempleTower.BuildTooltip(floor);
                UI_KeywordArrayTooltip tooltip = UIManager.Instance.GetElement<UI_KeywordArrayTooltip>();
                if (data.elements.Length > tooltip.nameTexts.Length)
                {
                    data = new KeywordArray(data.elements.Take(tooltip.nameTexts.Length).ToArray());
                }
                tooltip.Open(this, (RectTransform)transform, Vector2.zero, data);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] tooltip failed: {e}");
            }
        }
    }
}
