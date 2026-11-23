using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 詛咒任務的幸運：在詛咒任務那一關（戰鬥層，以及接在後面的獎勵房、抽籤房）打開的神器面板，
    /// 擲稀有度時幸運 + 這個詛咒的根之退點數 × CurseLuckPerPoint（預設 4）。離開那一關就沒有了，不累加。
    /// 點數 = 這次加上去的那幾級的 stepIncreasePerLevel 加總（例如頑強之軀 5→7 級 = 1 + 2 = 3 點 → 幸運 +12）。
    /// 只影響神器面板的稀有度（Sephirite.RarityDice），不改角色的幸運屬性。神器面板在主機上擲。
    /// </summary>
    [HarmonyPatch]
    internal static partial class TempleTower
    {
        private static ConfigEntry<int> curseLuckPerPoint;

        // 正在擲的神器面板要加的幸運（屬性值，100 = 稀有度上限）；GenerateItems 前設、後清
        private static int pendingCurseLuck;

        private static void BindCurseLuckConfig(ConfigFile config)
        {
            curseLuckPerPoint = config.Bind("TempleTower", "CurseLuckPerPoint", 4,
                "詛咒任務那一關（含後面的獎勵房、抽籤房）打開的神器面板，擲稀有度時幸運 + 根之退點數 × 這個值。0 = 不加。只在那一關有效，不累加。");
        }

        /// <summary>這個詛咒任務加的根之退點數（加上去的那幾級的點數加總）。</summary>
        private static int CurseHardModePoints(string shardKey, int levels, int targetLevel)
        {
            HardModeShardEntity shard = HardModeDatebase.Find(shardKey);
            int[] steps = shard != null ? shard.stepIncreasePerLevel ?? new int[0] : new int[0];
            int sum = 0;
            for (int i = Math.Max(0, targetLevel - levels); i < targetLevel; i++)
            {
                sum += i < steps.Length ? steps[i] : 1;
            }
            return sum;
        }

        /// <summary>這一層屬於哪個詛咒任務（自己就是詛咒層，或在同一條鏈上：小王圖、獎勵房、抽籤房），回傳根之退點數。</summary>
        private static bool TryGetCurseOfChain(FloorGenerator floor, out string shardKey, out int hardModePoints)
        {
            shardKey = null;
            hardModePoints = 0;
            if (floor == null || floor.guid == null || DungeonManager.Instance == null) return false;
            string head = floor.guid;
            var seen = new HashSet<string> { head };
            while (TryGetVisit(head, out TowerVisit v) && v.prevGuid != null && seen.Add(v.prevGuid)) head = v.prevGuid;
            for (string guid = head; guid != null;)
            {
                if (DungeonManager.Instance.generatedFloors.TryGetValue(guid, out FloorData data) &&
                    TryGetCurse(data, out string key, out _, out int levels, out int targetLevel))
                {
                    shardKey = key;
                    hardModePoints = CurseHardModePoints(key, levels, targetLevel);
                    return true;
                }
                string next = TryGetVisit(guid, out TowerVisit visit) ? visit.nextGuid : null;
                guid = next != null && seen.Add(next) ? next : null;
            }
            return false;
        }

        [HarmonyPatch(typeof(Sephirite), nameof(Sephirite.GenerateItems))]
        [HarmonyPrefix]
        private static void Sephirite_GenerateItems_CurseLuck_Prefix(Sephirite __instance)
        {
            pendingCurseLuck = 0;
            try
            {
                if (!enabled.Value || curseLuckPerPoint == null || curseLuckPerPoint.Value == 0 || !NetworkServer.active ||
                    __instance == null || __instance.isGenerated)
                {
                    return;
                }
                FloorGenerator floor = FindFloorOf(__instance);
                if (!TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX) return;
                if (!TryGetCurseOfChain(floor, out string key, out int points)) return;
                pendingCurseLuck = points * curseLuckPerPoint.Value;
                Plugin.Log.LogInfo($"[CurseLuck] {__instance.type} on {floor.name}: curse {key} = {points} hard-mode point(s) -> luck +{pendingCurseLuck}");
            }
            catch (Exception e)
            {
                pendingCurseLuck = 0;
                Plugin.Log.LogError($"[CurseLuck] failed: {e}");
            }
        }

        [HarmonyPatch(typeof(Sephirite), nameof(Sephirite.GenerateItems))]
        [HarmonyPostfix]
        private static void Sephirite_GenerateItems_CurseLuck_Postfix() => pendingCurseLuck = 0;

        // 擲稀有度：原版的 luck = 幸運屬性 ÷ 100
        [HarmonyPatch(typeof(Sephirite), nameof(Sephirite.RarityDice))]
        [HarmonyPrefix]
        private static void Sephirite_RarityDice_Prefix(ref float luck)
        {
            if (pendingCurseLuck != 0) luck += pendingCurseLuck / 100f;
        }
    }
}
