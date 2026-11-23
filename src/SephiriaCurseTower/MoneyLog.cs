using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 量測用：記錄玩家每一層拿到多少錢（只算增加，花錢不扣），離開那一層時寫進 log，
    /// 並累計到「關卡」（原版）或「第幾座塔」（高塔），用來比較原版一關和塔一輪的收入。
    /// 所有加錢都算：撿錢、金錢獎勵、賣東西給商人。量的時候不要賣東西比較準。
    /// </summary>
    [HarmonyPatch]
    internal static class MoneyLog
    {
        private static ConfigEntry<bool> enabled;

        private static readonly Dictionary<string, int> floorIncome = new Dictionary<string, int>();
        private static readonly Dictionary<string, string> floorGroup = new Dictionary<string, string>();
        private static readonly Dictionary<string, int> groupIncome = new Dictionary<string, int>();
        private static string lastFloor;

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("StatLog", "MoneyLog", true,
                "量測用：每離開一層，把這一層拿到的錢和這一關（或這一座塔）的累計寫進 log（[MoneyLog]）。量完可以關掉。");
        }

        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.NetworkcurrentMoney), MethodType.Setter)]
        [HarmonyPrefix]
        private static void SetMoney_Prefix(UnitAvatar __instance, out int __state)
        {
            __state = __instance.currentMoney;
        }

        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.NetworkcurrentMoney), MethodType.Setter)]
        [HarmonyPostfix]
        private static void SetMoney_Postfix(UnitAvatar __instance, int __state)
        {
            try
            {
                if (!enabled.Value || !(__instance is PlayerAvatar player)) return;
                int delta = __instance.currentMoney - __state;
                if (delta <= 0) return;
                string guid = player.currentFloorGuid ?? "?";
                floorIncome[guid] = (floorIncome.TryGetValue(guid, out int v) ? v : 0) + delta;
                if (!floorGroup.ContainsKey(guid))
                {
                    floorGroup[guid] = GroupOf(guid);
                }
            }
            catch (Exception)
            {
            }
        }

        // ---------- 經驗與升級（每升一級給一個神器，是神器的主要來源） ----------

        private static readonly Dictionary<string, int> floorExp = new Dictionary<string, int>();
        private static readonly Dictionary<string, int> floorLevels = new Dictionary<string, int>();
        private static readonly Dictionary<string, int> groupExp = new Dictionary<string, int>();
        private static readonly Dictionary<string, int> groupLevels = new Dictionary<string, int>();

        [HarmonyPatch(typeof(LevelController), "LocalAddExp")]
        [HarmonyPrefix]
        private static void LocalAddExp_Prefix(LevelController __instance, out int __state)
        {
            __state = __instance.currentLevel;
        }

        [HarmonyPatch(typeof(LevelController), "LocalAddExp")]
        [HarmonyPostfix]
        private static void LocalAddExp_Postfix(LevelController __instance, int exp, int __state)
        {
            try
            {
                if (!enabled.Value || exp <= 0 || __instance.Avatar == null) return;
                string guid = __instance.Avatar.currentFloorGuid ?? "?";
                floorExp[guid] = (floorExp.TryGetValue(guid, out int e) ? e : 0) + exp;
                int levels = __instance.currentLevel - __state;
                if (levels > 0)
                {
                    floorLevels[guid] = (floorLevels.TryGetValue(guid, out int l) ? l : 0) + levels;
                }
                if (!floorGroup.ContainsKey(guid))
                {
                    floorGroup[guid] = GroupOf(guid);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>原版：關卡名；高塔：第幾座塔。</summary>
        internal static string GroupOf(string guid, bool atEntry = false)
        {
            DungeonManager dungeon = DungeonManager.Instance;
            if (dungeon == null || !dungeon.generatedFloors.TryGetValue(guid, out FloorData data)) return "?";
            if (data.globalX != TempleTower.TowerMarkerX) return data.stageName ?? "?";
            // 王房的錢是打倒王之後才撿的，那時已經算進打倒數，要扣回來
            // 進場時一定還沒打倒這座塔的王；王房在場內才記的話，王已經打倒（計數已 +1）
            int round = TempleTower.TowerRound() + (!atEntry && data.threatType == EFloorThreatType.Boss ? 0 : 1);
            return $"tower #{Math.Max(1, round)}";
        }

        /// <summary>每一幀看玩家換層了沒，換了就把上一層的收入寫出來。</summary>
        internal static void Tick()
        {
            if (enabled == null || !enabled.Value) return;
            try
            {
                PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                string guid = player != null ? player.currentFloorGuid : null;
                if (guid == null || guid == lastFloor) return;
                if (lastFloor != null && floorGroup.TryGetValue(lastFloor, out string group))
                {
                    int income = floorIncome.TryGetValue(lastFloor, out int m) ? m : 0;
                    int exp = floorExp.TryGetValue(lastFloor, out int e) ? e : 0;
                    int levels = floorLevels.TryGetValue(lastFloor, out int l) ? l : 0;
                    groupIncome[group] = (groupIncome.TryGetValue(group, out int tm) ? tm : 0) + income;
                    groupExp[group] = (groupExp.TryGetValue(group, out int te) ? te : 0) + exp;
                    groupLevels[group] = (groupLevels.TryGetValue(group, out int tl) ? tl : 0) + levels;
                    string name = DungeonManager.Instance != null && DungeonManager.Instance.generatedFloors.TryGetValue(lastFloor, out FloorData data)
                        ? data.name : lastFloor;
                    Plugin.Log.LogInfo($"[MoneyLog] {name} ({group}): money +{income}, exp +{exp}, level-ups {levels} | " +
                                       $"{group} total: money {groupIncome[group]}, exp {groupExp[group]}, level-ups {groupLevels[group]} | " +
                                       $"now holding {player.currentMoney}");
                    floorIncome.Remove(lastFloor);
                    floorExp.Remove(lastFloor);
                    floorLevels.Remove(lastFloor);
                    floorGroup.Remove(lastFloor);
                }
                lastFloor = guid;
                // 進這一層就先記組別：就算整層沒拿到錢或經驗，離開時也會印一行（0）
                if (!floorGroup.ContainsKey(guid))
                {
                    floorGroup[guid] = GroupOf(guid, atEntry: true);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
