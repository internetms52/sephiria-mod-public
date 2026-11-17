using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SephiriaWeaponBalance
{
    /// <summary>
    /// 中和劑·黑（Item_AllStat → Charm_StatusInstance）：
    /// 「使用減益造成的傷害 +4%」＋「爆擊機率 -10%」（爆擊代價隨等級降低）。
    /// 實測 prefab（v1.1.3，DCharm_1121AllStat）：DEBUFF_DAMAGE=[4, 8, 12, 16]；CRITICAL=[-1000, -1000, -600, -600]（萬分比）。
    ///
    /// DEBUFFDAMAGE 只加在 ElementalEffectDamage（減益本身的持續傷害）上，+4% 換算總傷害幾乎沒有，
    /// 卻要付出約 -4% 平均傷害的爆擊代價。這裡把減益傷害改成「未強化 = 設定值，其他等級維持原本每級增量」，
    /// 爆擊代價維持原樣。
    ///
    /// Charm_StatusInstance 是很多道具共用的通用類別，所以用「同時有 DEBUFFDAMAGE 與 CRITICAL 屬性」辨認。
    /// 直接改寫該道具的 valuesByLevel（效果與說明文字都讀它）；以「第一格是否已等於設定值」判斷是否已套用，
    /// 避免 prefab 與實例重複放大。
    /// </summary>
    [HarmonyPatch]
    internal static class NeutralizerCharm
    {
        private const string DebuffDamageId = "DEBUFFDAMAGE";
        private const string CriticalKeyword = "CRITICAL";

        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<int> startPercent;
        private static ConfigEntry<string> criticalPenaltyByLevel;

        private static readonly HashSet<string> logged = new HashSet<string>();

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("Neutralizer", "Enabled", true,
                "是否調整中和劑·黑的「使用減益造成的傷害」與爆擊代價數值。");
            startPercent = config.Bind("Neutralizer", "DebuffDamageStartPercent", 10,
                new ConfigDescription(
                    "未強化時的減益傷害 %（原版 4）。其他等級維持原本每級的增量（原版每級 +4%）。",
                    new AcceptableValueRange<int>(1, 500)));
            criticalPenaltyByLevel = config.Bind("Neutralizer", "CriticalPenaltyByLevel", "6,7,8,10",
                "每個等級扣的爆擊機率 %（逗號分隔，1 級起算；不夠的等級沿用最後一個）。" +
                "越強代價越重：混合配裝可以停在低等級，純 DoT 再升滿。原版 = 10,10,6,6；留空 = 維持原版。");
        }

        [HarmonyPatch(typeof(Charm_StatusInstance), nameof(Charm_StatusInstance.GetEffectString))]
        [HarmonyPrefix]
        private static void GetEffectString_Prefix(Charm_StatusInstance __instance) => EnsureAdjusted(__instance);

        [HarmonyPatch(typeof(Charm_StatusInstance), "OnEnabledEffect")]
        [HarmonyPrefix]
        private static void OnEnabledEffect_Prefix(Charm_StatusInstance __instance) => EnsureAdjusted(__instance);

        [HarmonyPatch(typeof(Charm_StatusInstance), "OnUpdatedLevel")]
        [HarmonyPrefix]
        private static void OnUpdatedLevel_Prefix(Charm_StatusInstance __instance) => EnsureAdjusted(__instance);

        // 比對時忽略大小寫與底線：prefab 實際用的是 "DEBUFF_DAMAGE"
        private static bool IsId(string statusId, string id)
        {
            if (string.IsNullOrEmpty(statusId))
            {
                return false;
            }
            string normalized = statusId.Split('/')[0].Replace("_", "");
            return string.Equals(normalized, id.Replace("_", ""), StringComparison.OrdinalIgnoreCase);
        }

        private static void EnsureAdjusted(Charm_StatusInstance charm)
        {
            if (charm == null || charm.stats == null)
            {
                return;
            }
            Charm_StatusInstance.StatusGroup debuff = charm.stats.FirstOrDefault(s => s != null && IsId(s.statusID, DebuffDamageId));
            if (debuff == null || debuff.valuesByLevel == null || debuff.valuesByLevel.Length == 0)
            {
                return;
            }
            bool hasCritical = charm.stats.Any(s => s != null && s.statusID != null &&
                                                    s.statusID.IndexOf(CriticalKeyword, StringComparison.OrdinalIgnoreCase) >= 0);
            LogOnce(charm, hasCritical);
            if (!enabled.Value || !hasCritical)
            {
                return;
            }

            AdjustCriticalPenalty(charm);

            int[] values = debuff.valuesByLevel;
            int target = startPercent.Value;
            if (values[0] == target || values[0] <= 0)
            {
                return;   // 已套用過（或無法換算）
            }
            int offset = target - values[0];
            debuff.valuesByLevel = values.Select(v => v + offset).ToArray();
            Plugin.Log.LogInfo($"[Neutralizer] {charm.name} {debuff.statusID}: " +
                               $"[{string.Join(", ", values)}] -> [{string.Join(", ", debuff.valuesByLevel)}] ({offset:+0;-0})");
        }

        /// <summary>
        /// 爆擊代價改成依等級加重（設定的 % 轉成遊戲用的萬分比，-10% = -1000）。
        /// 設定的數量比等級少時，後面的等級沿用最後一個值。直接覆寫，重複呼叫結果相同。
        /// </summary>
        private static void AdjustCriticalPenalty(Charm_StatusInstance charm)
        {
            Charm_StatusInstance.StatusGroup crit = charm.stats.FirstOrDefault(s => s != null && s.statusID != null &&
                s.statusID.IndexOf(CriticalKeyword, StringComparison.OrdinalIgnoreCase) >= 0);
            if (crit == null || crit.valuesByLevel == null || crit.valuesByLevel.Length == 0)
            {
                return;
            }
            int[] penalties = (criticalPenaltyByLevel.Value ?? "")
                .Split(',')
                .Select(s => int.TryParse(s.Trim(), out int v) ? (int?)Math.Abs(v) : null)
                .Where(v => v.HasValue)
                .Select(v => v.Value)
                .ToArray();
            if (penalties.Length == 0)
            {
                return;   // 沒設定 = 維持原版
            }
            int[] wanted = Enumerable.Range(0, crit.valuesByLevel.Length)
                .Select(i => -penalties[Math.Min(i, penalties.Length - 1)] * 100)
                .ToArray();
            if (crit.valuesByLevel.SequenceEqual(wanted))
            {
                return;
            }
            Plugin.Log.LogInfo($"[Neutralizer] {charm.name} {crit.statusID}: " +
                               $"[{string.Join(", ", crit.valuesByLevel)}] -> [{string.Join(", ", wanted)}]");
            crit.valuesByLevel = wanted;
        }

        private static void LogOnce(Charm_StatusInstance charm, bool hasCritical)
        {
            string desc = string.Join("; ", charm.stats
                .Where(s => s != null)
                .Select(s => $"{s.statusID}=[{string.Join(", ", s.valuesByLevel ?? new int[0])}]"));
            if (logged.Add(charm.name + "|" + desc))
            {
                Plugin.Log.LogInfo($"[Neutralizer] found {charm.name} (maxLevel {charm.maxLevel}, " +
                                   $"{(hasCritical ? "target" : "skip: no CRITICAL stat")}): {desc}");
            }
        }
    }
}
