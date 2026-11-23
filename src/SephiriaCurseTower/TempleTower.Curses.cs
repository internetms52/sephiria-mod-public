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
        /// <summary>
        /// 詛咒事件：bossHard = "TTCURSE|碎片代號|第二份獎勵|加幾級|加完的等級"
        /// （舊版只有前三段，視為 +1、等級 1）。
        /// </summary>
        internal static bool TryGetCurse(FloorData floor, out string shardKey, out EFloorMainEventType secondReward)
        {
            return TryGetCurse(floor, out shardKey, out secondReward, out _, out _);
        }

        internal static bool TryGetCurse(FloorData floor, out string shardKey, out EFloorMainEventType secondReward,
            out int points, out int targetLevel)
        {
            shardKey = null;
            secondReward = EFloorMainEventType.None;
            points = 1;
            targetLevel = 1;
            if (floor == null || floor.globalX != TowerMarkerX || string.IsNullOrEmpty(floor.bossHard))
            {
                return false;
            }
            string[] parts = floor.bossHard.Split('|');
            if (parts.Length < 3 || parts[0] != CurseTag || !int.TryParse(parts[2], out int reward))
            {
                return false;
            }
            shardKey = parts[1];
            secondReward = (EFloorMainEventType)reward;
            if (parts.Length >= 5 && int.TryParse(parts[3], out int p) && int.TryParse(parts[4], out int t))
            {
                points = Math.Max(1, p);
                targetLevel = Math.Max(1, t);
            }
            return true;
        }

        // ---------- 詛咒：根之退 ----------

        private static bool HardModeShardsAllowed(DungeonManager dungeon)
        {
            CustomGameEntity custom = dungeon.CurrentCustomGame;
            return custom == null || custom.applyHardModeShards;
        }

        /// <summary>
        /// 把每個根之退碎片的「目前等級 / 上限 / 是否解鎖 / 能不能當詛咒」寫進 log，並算出還剩幾點。
        /// 「可用」= 啟用、已解鎖、不在排除名單（跟詛咒抽選的條件一樣，但不管目前有沒有勾）。
        /// </summary>
        internal static void LogHardModeShards(string reason, bool notify = false)
        {
            try
            {
                DungeonManager dungeon = DungeonManager.Instance;
                var all = HardModeDatebase.GetAll().Where(s => s != null && !string.IsNullOrEmpty(s.shardKey)).ToList();
                int totalMax = 0, totalCurrent = 0, usableMax = 0, usableCurrent = 0, totalStageMax = 0;
                var lines = new List<string>();
                foreach (HardModeShardEntity s in all.OrderBy(s => s.shardKey))
                {
                    int current = 0;
                    if (dungeon != null && dungeon.hardModeShardLevels.TryGetValue(s.shardKey, out int level))
                    {
                        current = level;
                    }
                    bool unlocked;
                    try { unlocked = s.IsUnlocked(); } catch (Exception) { unlocked = false; }
                    string name;
                    try { name = s.aName.ToString(); } catch (Exception) { name = ""; }
                    bool usable = s.isActive && !s.isGlitchedText && unlocked && IsInCursePool(s.shardKey) && !string.IsNullOrEmpty(name);
                    if (s.isActive)
                    {
                        totalMax += s.shardMaxLevel;
                        totalCurrent += current;
                    }
                    if (usable)
                    {
                        usableMax += s.shardMaxLevel;
                        usableCurrent += Mathf.Min(current, s.shardMaxLevel);
                    }
                    var flags = new List<string>();
                    if (!s.isActive) flags.Add("inactive");
                    if (!unlocked) flags.Add("locked");
                    if (s.isGlitchedText) flags.Add("glitched");
                    if (!IsInCursePool(s.shardKey)) flags.Add("excluded");
                    // 獎勵階段（HardModeManager.GetTryStage）= 每級的 stepIncreasePerLevel 加總，不是等級數
                    int[] steps = s.stepIncreasePerLevel ?? new int[0];
                    int stageMax = steps.Take(s.shardMaxLevel).Sum();
                    if (s.isActive) totalStageMax += stageMax;
                    lines.Add($"    {s.shardKey,-20} {name} : {current}/{s.shardMaxLevel}" +
                              $"  stage [{string.Join(",", steps.Take(s.shardMaxLevel))}]={stageMax}" +
                              $"  effect [{string.Join(",", s.effectPerLevel ?? new int[0])}]" +
                              (flags.Count > 0 ? $"  [{string.Join(", ", flags)}]" : usable ? "  [usable]" : ""));
                }
                Plugin.Log.LogInfo($"[TempleTower] ===== hard mode shards ({reason}) =====\n" + string.Join("\n", lines) +
                                   $"\n    total (active): {totalCurrent}/{totalMax}, remaining {totalMax - totalCurrent}" +
                                   $"\n    usable for curses: {usableCurrent}/{usableMax}, remaining {usableMax - usableCurrent}" +
                                   $"\n    reward stage max (active): {totalStageMax}");
                if (notify)
                {
                    ShowMessage(Text($"根之退：可用的還剩 {usableMax - usableCurrent} 點（詳細寫入 log）。",
                        $"根之退：可用的还剩 {usableMax - usableCurrent} 点（详细写入 log）。",
                        $"Hard mode: {usableMax - usableCurrent} usable point(s) left (details in the log)."));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] hard mode shard log failed: {e}");
            }
        }

        // ---------- 詛咒進度 ----------

        private const string AppliedFloorsKey = "TempleTower_CurseFloorsApplied";
        private const int BoardSize = 6;

        private class CurseOffer
        {
            public string key;
            public int points;
            public int targetLevel;
        }

        private class CursePlan
        {
            public List<CurseOffer> offers = new List<CurseOffer>();
            public int normalCount = MaxClears;
        }

        /// <summary>一種還沒滿的詛咒：還剩幾層（left）、這次拆成幾份（pieces）。</summary>
        private class CursePile
        {
            public HardModeShardEntity shard;
            public int current;
            public int left;
            public int pieces = 1;
        }

        private static bool IsUsableCurseShard(HardModeShardEntity s)
        {
            try
            {
                return s != null && s.isActive && !s.isGlitchedText && !string.IsNullOrEmpty(s.shardKey) &&
                       IsInCursePool(s.shardKey) && !string.IsNullOrEmpty(s.aName.ToString()) &&
                       s.IsUnlocked();
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int CurrentShardLevel(DungeonManager dungeon, string key)
        {
            return dungeon != null && dungeon.hardModeShardLevels.TryGetValue(key, out int level) ? level : 0;
        }

        /// <summary>
        /// 算這一座塔的看板：
        ///   把剩下的詛咒層數拆成任務，分給剩下的看板（B 塊，不含直接接上的深淵 Q），這塊看板抽出最多 4 種不同的詛咒，
        ///   其餘補一般任務到 6 個。每建一塊看板都用「還沒拿到的部分」重算，所以跳過的詛咒會自動回到分配裡。
        ///   份數 = 3B − 2：每塊最多完成 3 個任務，接滿時最後一塊還剩 1 份；接得少時份數跟著縮，低層自動併成高層。
        ///   份數不少於詛咒種類數，也不超過「每種 min(剩餘層數, B)」的總和（同一塊看板不放重複的詛咒）。
        ///   份數優先加給平均每份最大的詛咒，所以每份盡量小；看板優先放份數最多的詛咒，種類才留得到後面。
        /// </summary>
        private static CursePlan PlanCurses()
        {
            var plan = new CursePlan();
            LogHardModeShards("building tower");
            LogChapterBossFloors();
            DungeonManager dungeon = DungeonManager.Instance;
            if (dungeon == null || !HardModeShardsAllowed(dungeon) || SaveManager.CurrentRun == null)
            {
                return plan;
            }

            // 先洗牌：下面的排序是穩定的，同分時就是隨機
            List<CursePile> open = Shuffled(HardModeDatebase.GetAll().Where(IsUsableCurseShard)
                .Select(s => new CursePile
                {
                    shard = s,
                    current = CurrentShardLevel(dungeon, s.shardKey),
                    left = s.shardMaxLevel - CurrentShardLevel(dungeon, s.shardKey),
                })
                .Where(x => x.left > 0));
            if (open.Count == 0)
            {
                plan.normalCount = BoardSize;
                Plugin.Log.LogInfo($"[TempleTower] curse plan: no shard left, {BoardSize} normal events");
                return plan;
            }

            int boardsLeft = Math.Max(1, BoardRoundsLeft(SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0)));
            int mostPieces = open.Sum(x => Math.Min(x.left, boardsLeft));
            int targetPieces = Math.Min(mostPieces, Math.Max(open.Count, MaxClears * boardsLeft - (MaxClears - 1)));
            for (int total = open.Count; total < targetPieces; total++)
            {
                open.Where(x => x.pieces < Math.Min(x.left, boardsLeft))
                    .OrderByDescending(x => x.left / (float)x.pieces)
                    .First().pieces++;
            }

            foreach (CursePile pile in open.OrderByDescending(x => x.pieces).Take(CurseEventCount))
            {
                // 從這種詛咒的幾份裡抽一份：份與份的層數最多差 1
                int points = pile.left / pile.pieces + (UnityEngine.Random.Range(0, pile.pieces) < pile.left % pile.pieces ? 1 : 0);
                plan.offers.Add(new CurseOffer { key = pile.shard.shardKey, points = points, targetLevel = pile.current + points });
            }
            plan.normalCount = BoardSize - plan.offers.Count;
            Plugin.Log.LogInfo($"[TempleTower] curse plan: boards left {boardsLeft}, shards {open.Count}, points {open.Sum(x => x.left)}, " +
                               $"pieces {targetPieces} -> {plan.normalCount} normal + {plan.offers.Count} curse(s): " +
                               string.Join(", ", plan.offers.Select(o => $"{o.key}+{o.points}(->Lv{o.targetLevel})")));
            return plan;
        }

        /// <summary>這一局詛咒加上去的等級：存成 "KEY:加幾級,KEY:加幾級"（舊版只有 KEY，視為 +1）。</summary>
        private static Dictionary<string, int> LoadCurses()
        {
            var result = new Dictionary<string, int>();
            string saved = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetString(CurseSaveKey, "") : "";
            foreach (string entry in (saved ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = entry.Split(':');
                int levels = kv.Length > 1 && int.TryParse(kv[1], out int n) ? n : 1;
                result[kv[0]] = (result.TryGetValue(kv[0], out int old) ? old : 0) + levels;
            }
            return result;
        }

        /// <summary>
        /// 加詛咒：碎片 key 多加 levels 級。floorGuid 不是 null 時，同一層只會加一次（避免重複接任務）。
        /// </summary>
        private static void AddCurse(string shardKey, int levels, string floorGuid)
        {
            if (SaveManager.CurrentRun == null)
            {
                return;
            }
            if (floorGuid != null)
            {
                List<string> applied = (SaveManager.CurrentRun.GetString(AppliedFloorsKey, "") ?? "")
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (applied.Contains(floorGuid))
                {
                    return;
                }
                applied.Add(floorGuid);
                SaveManager.CurrentRun.SetString(AppliedFloorsKey, string.Join(",", applied));
            }
            Dictionary<string, int> curses = LoadCurses();
            HardModeShardEntity shard = HardModeDatebase.Find(shardKey);
            int maxAdd = shard != null ? Math.Max(0, shard.shardMaxLevel - SettingShardLevel(shard)) : levels;
            int before = curses.TryGetValue(shardKey, out int old) ? old : 0;
            curses[shardKey] = Math.Min(maxAdd, before + levels);
            SaveManager.CurrentRun.SetString(CurseSaveKey, string.Join(",", curses.Select(kv => $"{kv.Key}:{kv.Value}")));
            ApplyCurses();
        }

        /// <summary>玩家在城裡勾的等級（原版開局時讀的那個值）。</summary>
        private static int SettingShardLevel(HardModeShardEntity shard)
        {
            int value = SaveManager.Current != null ? SaveManager.Current.GetInt("HardModeShard_" + shard.shardKey + "_Level", 0) : 0;
            return Mathf.Clamp(value, 0, shard.shardMaxLevel);
        }

        /// <summary>
        /// 把這一局得到的詛咒疊到根之退上（只在伺服器）：等級 = 城裡勾的等級 + 詛咒加的等級（不超過上限），
        /// 效果照原版公式取 effectPerLevel[等級 − 1]。
        /// </summary>
        private static void ApplyCurses()
        {
            DungeonManager dungeon = DungeonManager.Instance;
            if (!NetworkServer.active || dungeon == null || !HardModeShardsAllowed(dungeon))
            {
                return;
            }
            bool applied = false;
            foreach (KeyValuePair<string, int> curse in LoadCurses())
            {
                HardModeShardEntity shard = HardModeDatebase.Find(curse.Key);
                if (shard == null || curse.Value <= 0)
                {
                    continue;
                }
                int level = Math.Min(shard.shardMaxLevel, SettingShardLevel(shard) + curse.Value);
                if (level <= 0 || CurrentShardLevel(dungeon, curse.Key) == level)
                {
                    continue;
                }
                int effect = shard.effectPerLevel != null && shard.effectPerLevel.Length > 0
                    ? shard.effectPerLevel[Mathf.Clamp(level - 1, 0, shard.effectPerLevel.Length - 1)]
                    : 0;
                dungeon.hardModeShardLevels[curse.Key] = level;
                dungeon.hardModeEnvironment[curse.Key] = effect;
                applied = true;
                Plugin.Log.LogInfo($"[TempleTower] curse applied: {curse.Key} level {level} (+{curse.Value} from curses, effect {effect})");
            }
            if (applied && HardModeManager.Instance != null)
            {
                setIsHardMode?.Invoke(HardModeManager.Instance, new object[] { true });
            }
        }

        // 開局、讀檔、在城裡調整根之退時，遊戲都會從設定重算，算完再把詛咒疊回去
        [HarmonyPatch(typeof(HardModeManager), nameof(HardModeManager.ActivateHardModeOnServer))]
        [HarmonyPostfix]
        private static void ActivateHardMode_Postfix()
        {
            try
            {
                ApplyCurses();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] reapply curses failed: {e}");
            }
        }

        // 接受詛咒事件（從看板移動到那一層）時立即套用。此時目的地還沒生成，
        // 生怪、建地圖時讀的根之退效果在這一場就會生效。房主點擊與隊友請求最後都走這裡。
        [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.MoveFloorViaWorldmap))]
        [HarmonyPrefix]
        private static void PlayerAvatar_MoveFloorViaWorldmap_Prefix(string floorGuid)
        {
            try
            {
                if (NetworkServer.active && floorGuid != null && DungeonManager.Instance != null &&
                    DungeonManager.Instance.generatedFloors.TryGetValue(floorGuid, out FloorData floor))
                {
                    ApplyFloorCurse(floor);
                    MarkSapphireTaken(floor);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] accept curse failed: {e}");
            }
        }

        private static void ApplyFloorCurse(FloorData floor)
        {
            try
            {
                if (!NetworkServer.active || !TryGetCurse(floor, out string key, out _, out int points, out _))
                {
                    return;
                }
                string applied = SaveManager.CurrentRun?.GetString(AppliedFloorsKey, "") ?? "";
                if (applied.Split(',').Contains(floor.guid))
                {
                    return;
                }
                AddCurse(key, points, floor.guid);
                // 提示在進入那一層後才顯示（跟干擾同一個畫面），見 ShowCurseWarning
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] apply curse failed: {e}");
            }
        }

        // ---------- 詛咒提示：進入詛咒事件那一層時，用干擾的警告畫面顯示 ----------

        private static void ShowCurseWarning(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !TryGetFloorData(floor, out FloorData data) ||
                    !TryGetCurse(data, out string key, out _, out int points, out int level) || UIManager.Instance == null)
                {
                    return;
                }
                UIManager.Instance.StartCoroutine(CurseWarningCoroutine(floor, key, points, level));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] curse warning failed: {e}");
            }
        }

        private static System.Collections.IEnumerator CurseWarningCoroutine(FloorGenerator floor, string key, int points, int level)
        {
            // 跟原版干擾提示一樣：等地圖生成完成再等 1 秒
            while (floor != null && !floor.GenerateSuccess)
            {
                yield return null;
            }
            yield return new WaitForSeconds(1f);
            if (floor == null)
            {
                yield break;
            }
            HardModeShardEntity shard = HardModeDatebase.Find(key);
            string name = ShardName(key);
            string description = shard != null ? shard.GetConvertedDescription(level) : "";
            string text = Text($"<color=#ff6060>{name} +{points}（Lv.{level}）</color>\n{description}",
                $"<color=#ff6060>{name} +{points}（Lv.{level}）</color>\n{description}",
                $"<color=#ff6060>{name} +{points} (Lv.{level})</color>\n{description}");
            try
            {
                UI_HardBattleWarningHUD hud = UIManager.Instance.GetElement<UI_HardBattleWarningHUD>();
                hud.Open(text);
                SetWarningTitle(hud, Text("獲得詛咒", "获得诅咒", "Curse Gained"));
                Plugin.Log.LogInfo($"[TempleTower] curse warning shown: {key}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TempleTower] curse warning HUD failed ({e.Message}), fallback to message");
                ShowMessage(KeywordDatabase.Convert(text));
            }
        }

        internal static string ShardName(string key)
        {
            HardModeShardEntity shard = HardModeDatebase.Find(key);
            return shard != null ? KeywordDatabase.Convert(shard.aName.ToString(), useColor: false, useSprite: false) : key;
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // 干擾警告畫面的標題（「偵測到干擾」）：詛咒提示時換成詛咒的標題，原版干擾再打開時換回來
        private static readonly Dictionary<TMPro.TextMeshProUGUI, string> warningTitles = new Dictionary<TMPro.TextMeshProUGUI, string>();

        private static void SetWarningTitle(UI_HardBattleWarningHUD hud, string title)
        {
            foreach (TMPro.TextMeshProUGUI tmp in hud.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
            {
                if (tmp == null || tmp == hud.text || string.IsNullOrEmpty(tmp.text)) continue;
                if (!warningTitles.ContainsKey(tmp)) warningTitles[tmp] = tmp.text;
                tmp.text = title;
            }
        }

        [HarmonyPatch(typeof(UI_HardBattleWarningHUD), nameof(UI_HardBattleWarningHUD.Open), typeof(string))]
        [HarmonyPrefix]
        private static void HardBattleWarning_Open_Prefix()
        {
            try
            {
                foreach (KeyValuePair<TMPro.TextMeshProUGUI, string> pair in warningTitles)
                {
                    if (pair.Key != null) pair.Key.text = pair.Value;
                }
                warningTitles.Clear();
            }
            catch (Exception)
            {
            }
        }
    }
}
