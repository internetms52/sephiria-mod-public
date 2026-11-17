using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SephiriaWeaponBalance
{
    /// <summary>
    /// 紅布碎片（Item_RedCloth → Charm_DebuffDamage）：
    /// 「對敵人造成傷害時，每個施加給目標的減益將額外造成 X% 的傷害。」
    ///
    /// 原版：傷害 × (1 + 敵人身上減益種類數(+暈眩) × X%)，實際 X 由 prefab 決定（玩家實測 4%）。
    /// 這裡把 Lv1 的 X 改成設定值；有等級成長時，其他等級維持原本與 Lv1 的差距。
    /// 不修改原本的陣列，只在「計算傷害」與「說明文字」兩處換算，避免 prefab / 實例重複套用。
    /// </summary>
    [HarmonyPatch]
    internal static class DebuffDamageCharm
    {
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<int> percentPerDebuff;

        private static readonly HashSet<string> loggedOriginals = new HashSet<string>();

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("RedCloth", "Enabled", true,
                "是否調整紅布碎片（每個減益額外增傷）的數值。");
            percentPerDebuff = config.Bind("RedCloth", "PercentPerDebuff", 6,
                new ConfigDescription(
                    "Lv1 每個減益的額外傷害 %（原版實測 4）。有等級成長時，其他等級維持原本與 Lv1 的差距。",
                    new AcceptableValueRange<int>(0, 100)));
        }

        private static int GetPercent(Charm_DebuffDamage charm, int idx)
        {
            int[] original = charm.additionalDamage;
            if (original == null || original.Length == 0)
            {
                return 0;
            }
            LogOriginalOnce(charm, original);
            int orig = original[Mathf.Clamp(idx, 0, original.Length - 1)];
            if (!enabled.Value)
            {
                return orig;
            }
            return orig + (percentPerDebuff.Value - original[0]);
        }

        private static void LogOriginalOnce(Charm_DebuffDamage charm, int[] original)
        {
            string key = charm.name + ":" + string.Join(",", original);
            if (loggedOriginals.Add(key))
            {
                Plugin.Log.LogInfo($"[RedCloth] {charm.name} original additionalDamage = [{string.Join(", ", original)}], " +
                                   $"maxLevel = {charm.maxLevel}, Lv1 -> {percentPerDebuff.Value}%");
            }
        }

        // 取代原本的 AddDamage：邏輯相同，只換掉每個減益的 %
        [HarmonyPatch(typeof(Charm_DebuffDamage), "AddDamage")]
        [HarmonyPrefix]
        private static bool AddDamage_Prefix(Charm_DebuffDamage __instance, UnitAvatar avatar, DamageInstance instance)
        {
            if (!enabled.Value)
            {
                return true;
            }
            int count = 0;
            foreach (CharacterDebuff debuff in avatar.Debuffs)
            {
                if (debuff)
                {
                    count++;
                }
            }
            if (avatar.isInStun)
            {
                count++;
            }
            if (count > 0)
            {
                int bonus = count * GetPercent(__instance, __instance.CurrentLevelToIdx());
                instance.damage *= (100 + bonus) / 100f;
            }
            return false;
        }

        // 說明文字顯示新的數值（含「4→7」這種全等級顯示）
        [HarmonyPatch(typeof(Charm_DebuffDamage), nameof(Charm_DebuffDamage.BuildKeywords))]
        [HarmonyPostfix]
        private static void BuildKeywords_Postfix(Charm_DebuffDamage __instance, int level, bool showAllLevel, Loc.KeywordValue[] __result)
        {
            if (!enabled.Value || __result == null || __result.Length == 0)
            {
                return;
            }
            string value = showAllLevel
                ? GetPercent(__instance, 0) + "→" + GetPercent(__instance, __instance.maxLevel)
                : GetPercent(__instance, __instance.LevelToIdx(level)).ToString();
            __result[0].value = value;
        }
    }
}
