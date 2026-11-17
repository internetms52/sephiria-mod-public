using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SephiriaWeaponBalance
{
    /// <summary>
    /// 湖泊連擊（ComboEffect_Lake，原版只有 3/6/9 件的 MAX_MP / MP_REGEN / MP_SKILL_DAMAGE 屬性）
    /// 新增效果：「生命值低於 X% 時，受到的傷害改由 MP 承受」，件數越多，每 1 點傷害消耗的 MP 越少。
    ///
    /// - 只吸收「會讓 HP 掉到門檻以下」的那部分傷害（看挨打後的 HP），一記重擊從門檻上方打下來也會被接住。
    /// - 插在 UnitAvatar.ApplyDamage 中原版 MPSHIELD 判斷之前：防禦、元素抗性、護盾都已算完，扣血與死亡判定還沒做。
    /// - 不設定原版的 MPSHIELD 屬性，所以閃避照常有效。
    /// - 吸收量記進原版的 MP 受擊變數（num31），受擊數字 / 受擊警示沿用原版 MP 護盾的顯示。
    /// - 說明文字比照烏雲 / 炎劍，寫在連擊上方的描述（GetDefaultEffectString）。
    /// </summary>
    [HarmonyPatch]
    internal static class LakeComboMpGuard
    {
        private const string LakeCategoryId = "LAKE";
        private const string LakePrefabName = "ComboEffect_Lake";

        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<int> hpThresholdPercent;
        private static ConfigEntry<float> mpPerDamage3;
        private static ConfigEntry<float> mpPerDamage6;
        private static ConfigEntry<float> mpPerDamage9;

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("LakeCombo", "Enabled", true,
                "湖泊連擊新增「生命值低於門檻時，受到的傷害改由 MP 承受」。");
            hpThresholdPercent = config.Bind("LakeCombo", "HpThresholdPercent", 30,
                new ConfigDescription("生命值低於最大生命值的此 % 時生效。",
                    new AcceptableValueRange<int>(1, 100)));
            mpPerDamage3 = config.Bind("LakeCombo", "MpPerDamage3", 4f,
                new ConfigDescription("湖泊 3 件時，每 1 點傷害消耗的 MP。0 = 此階不生效。",
                    new AcceptableValueRange<float>(0f, 100f)));
            mpPerDamage6 = config.Bind("LakeCombo", "MpPerDamage6", 3f,
                new ConfigDescription("湖泊 6 件時，每 1 點傷害消耗的 MP。0 = 此階不生效。",
                    new AcceptableValueRange<float>(0f, 100f)));
            mpPerDamage9 = config.Bind("LakeCombo", "MpPerDamage9", 2f,
                new ConfigDescription("湖泊 9 件時，每 1 點傷害消耗的 MP。0 = 此階不生效。",
                    new AcceptableValueRange<float>(0f, 100f)));
        }

        // ---------------- 傷害邏輯 ----------------

        private static ComboEffectBase FindLakeCombo(UnitAvatar avatar)
        {
            GridInventory inventory = avatar.Inventory;
            if (inventory == null)
            {
                return null;
            }
            ComboEffectBase combo = inventory.FindComboEffect(LakeCategoryId);
            if (combo != null)
            {
                return combo;
            }
            foreach (KeyValuePair<string, ComboEffectBase> pair in inventory.lastAppliedComboEffects)
            {
                if (string.Equals(pair.Key, LakeCategoryId, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
            return null;
        }

        /// <summary>目前湖泊階數對應的「每 1 點傷害消耗的 MP」，0 = 不生效。</summary>
        private static float GetMpPerDamage(UnitAvatar avatar)
        {
            ComboEffectBase combo = FindLakeCombo(avatar);
            if (combo == null || !combo.isEnabled)
            {
                return 0f;
            }
            int tier = combo.lastAppliedComboEffectCount;
            if (tier >= 9)
            {
                return mpPerDamage9.Value;
            }
            if (tier >= 6)
            {
                return mpPerDamage6.Value;
            }
            if (tier >= 3)
            {
                return mpPerDamage3.Value;
            }
            return 0f;
        }

        /// <summary>湖泊正在承受傷害：有湖泊階數、還有 MP、生命值在門檻以下。</summary>
        private static bool IsGuarding(UnitAvatar avatar)
        {
            if (!enabled.Value || avatar == null || avatar.mp <= 0 || avatar.IsDead)
            {
                return false;
            }
            if (avatar.hp > avatar.MaxHp * hpThresholdPercent.Value / 100f)
            {
                return false;
            }
            return GetMpPerDamage(avatar) > 0f;
        }

        private static readonly AccessTools.FieldRef<UnitAvatar, Mirror.SyncList<UnitAvatar.ShieldData>> ShieldDatasRef =
            AccessTools.FieldRefAccess<UnitAvatar, Mirror.SyncList<UnitAvatar.ShieldData>>("curShieldDatas");

        /// <summary>湖泊生效時護盾歸 0（連擊效果的一部分）。</summary>
        private static void ClearShields(UnitAvatar avatar)
        {
            Mirror.SyncList<UnitAvatar.ShieldData> shields = ShieldDatasRef(avatar);
            if (shields == null || shields.Count == 0)
            {
                return;
            }
            var keys = new List<string>();
            foreach (UnitAvatar.ShieldData data in shields)
            {
                keys.Add(data.key);
            }
            foreach (string key in keys)
            {
                avatar.RemoveShield(key);
            }
            Plugin.Log.LogDebug($"[LakeCombo] shields cleared ({string.Join(", ", keys)})");
        }

        // 湖泊生效期間無法獲得護盾（例如瑟倫潦草的信、衝刺護盾）
        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.AddShield))]
        [HarmonyPrefix]
        private static bool AddShield_Prefix(UnitAvatar __instance)
        {
            try
            {
                if (Mirror.NetworkServer.active && IsGuarding(__instance))
                {
                    ClearShields(__instance);
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[LakeCombo] AddShield check failed: {e}");
            }
            return true;
        }

        // 進到門檻以下之前拿到的護盾，挨打前先清掉，不讓它先擋這一下
        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.ApplyDamage))]
        [HarmonyPrefix]
        private static void ApplyDamage_Prefix(UnitAvatar __instance)
        {
            try
            {
                if (Mirror.NetworkServer.active && IsGuarding(__instance))
                {
                    ClearShields(__instance);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[LakeCombo] ApplyDamage shield check failed: {e}");
            }
        }

        /// <summary>
        /// 由 Transpiler 插入 ApplyDamage：回傳吸收後的傷害，並把吸收量加進原版的 MP 受擊變數。
        /// </summary>
        public static float AbsorbDamage(UnitAvatar avatar, float damage, ref float mpDamage)
        {
            try
            {
                if (!enabled.Value || damage <= 0f || avatar == null || avatar.mp <= 0)
                {
                    return damage;
                }
                float mpPerDamage = GetMpPerDamage(avatar);
                if (mpPerDamage <= 0f)
                {
                    return damage;
                }

                float threshold = avatar.MaxHp * hpThresholdPercent.Value / 100f;
                // 這一下打完會掉到門檻以下的部分
                float belowThreshold = damage - Mathf.Max(0f, avatar.hp - threshold);
                if (belowThreshold <= 0f)
                {
                    return damage;
                }

                int mpBefore = avatar.mp;
                int mpCost = Mathf.Min(mpBefore, Mathf.CeilToInt(belowThreshold * mpPerDamage));
                if (mpCost <= 0)
                {
                    return damage;
                }
                float absorbed = Mathf.Min(belowThreshold, mpCost / mpPerDamage);
                avatar.UseMp(mpCost);
                ClearShields(avatar);

                mpDamage += absorbed;
                Plugin.Log.LogDebug($"[LakeCombo] hp {avatar.hp:0.#}/{avatar.MaxHp:0.#}, damage {damage:0.##} -> " +
                                    $"{damage - absorbed:0.##} (absorbed {absorbed:0.##}, MP {mpBefore} -> {avatar.mp}, " +
                                    $"{mpPerDamage:0.##} MP/dmg)");
                return damage - absorbed;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[LakeCombo] AbsorbDamage failed: {e}");
                return damage;
            }
        }

        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.ApplyDamage))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ApplyDamage_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            MethodInfo getCustomStat = AccessTools.Method(typeof(UnitAvatar), nameof(UnitAvatar.GetCustomStatUnsafe));
            FieldInfo mpField = AccessTools.Field(typeof(UnitAvatar), nameof(UnitAvatar.mp));
            MethodInfo absorb = AccessTools.Method(typeof(LakeComboMpGuard), nameof(AbsorbDamage));

            // 原版有兩處 MPSHIELD：第一處是閃避判斷，第二處才是「傷害改扣 MP」
            int found = 0;
            for (int i = 1; i < codes.Count - 1; i++)
            {
                if (!(codes[i].opcode == OpCodes.Ldstr && (codes[i].operand as string) == "MPSHIELD" &&
                      codes[i + 1].Calls(getCustomStat) && codes[i - 1].opcode == OpCodes.Ldarg_0))
                {
                    continue;
                }
                if (++found != 2)
                {
                    continue;
                }

                // 傷害變數：區塊內「ldfld mp; conv.r4; ldloc <damage>」
                // MP 受擊變數：區塊內「sub; conv.r4; stloc <mpDamage>」
                // 兩者在原版都是 ldloc.s / stloc.s（operand 為 LocalBuilder），直接沿用 operand
                LocalBuilder damageLocal = null;
                LocalBuilder mpDamageLocal = null;
                for (int j = i + 2; j < Math.Min(codes.Count - 2, i + 80); j++)
                {
                    if (damageLocal == null && codes[j].LoadsField(mpField) && codes[j + 1].opcode == OpCodes.Conv_R4 &&
                        codes[j + 2].opcode == OpCodes.Ldloc_S)
                    {
                        damageLocal = codes[j + 2].operand as LocalBuilder;
                    }
                    if (mpDamageLocal == null && codes[j].opcode == OpCodes.Sub && codes[j + 1].opcode == OpCodes.Conv_R4 &&
                        codes[j + 2].opcode == OpCodes.Stloc_S)
                    {
                        mpDamageLocal = codes[j + 2].operand as LocalBuilder;
                    }
                }
                if (damageLocal == null || mpDamageLocal == null ||
                    damageLocal.LocalType != typeof(float) || mpDamageLocal.LocalType != typeof(float))
                {
                    Plugin.Log.LogError($"[LakeCombo] ApplyDamage: locals not found (damage={damageLocal}, mpDamage={mpDamageLocal}); effect disabled");
                    return codes;
                }

                // damage = LakeComboMpGuard.AbsorbDamage(this, damage, ref mpDamage);
                var inject = new List<CodeInstruction>
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldloc_S, damageLocal),
                    new CodeInstruction(OpCodes.Ldloca_S, mpDamageLocal),
                    new CodeInstruction(OpCodes.Call, absorb),
                    new CodeInstruction(OpCodes.Stloc_S, damageLocal),
                };
                // 原本跳到 MPSHIELD 判斷的分支改成跳到插入的程式
                inject[0].MoveLabelsFrom(codes[i - 1]);
                codes.InsertRange(i - 1, inject);
                Plugin.Log.LogInfo($"[LakeCombo] ApplyDamage patched (damage local {damageLocal.LocalIndex}, MP damage local {mpDamageLocal.LocalIndex})");
                return codes;
            }

            Plugin.Log.LogError($"[LakeCombo] ApplyDamage: MPSHIELD block not found (found {found}); effect disabled");
            return codes;
        }

        // ---------------- 說明文字 ----------------

        private static bool IsLake(ComboEffectBase combo)
        {
            if (combo == null)
            {
                return false;
            }
            if (string.Equals(combo.categoryName, LakeCategoryId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return combo.gameObject != null && combo.gameObject.name.StartsWith(LakePrefabName, StringComparison.Ordinal);
        }

        private static string CurrentLanguage()
        {
            try
            {
                return LocalizationManager.Instance != null ? LocalizationManager.Instance.CurrentLanguage : "";
            }
            catch (Exception)
            {
                return "";   // 沒有語系資訊時用英文
            }
        }

        // 描述只寫機制；各階的消耗量在 (3)/(6)/(9) 那一行另列一項
        private static string BuildDescription()
        {
            int pct = hpThresholdPercent.Value;
            switch (CurrentLanguage())
            {
                case "zh-TW":
                    return $"生命值低於{pct}%時，受到的傷害改由<tag=MP>承受，期間<tag=Shield>變為0。";
                case "zh-CN":
                    return $"生命值低于{pct}%时，受到的伤害改由<tag=MP>承受，期间<tag=Shield>变为0。";
                default:
                    return $"While HP is below {pct}%, damage taken is absorbed by <tag=MP> and <tag=Shield> becomes 0.";
            }
        }

        // 獨立成該階的一項（遊戲會用逗號接在原版屬性後面），不接在原版屬性的文字上，
        // 避免看起來像在補充「消耗MP的能力傷害」
        private static string BuildTierEntry(float mpPerDamage)
        {
            string cost = mpPerDamage.ToString("0.##");
            switch (CurrentLanguage())
            {
                case "zh-TW":
                    return $"受到1點傷害消耗{cost}<tag=MP>";
                case "zh-CN":
                    return $"受到1点伤害消耗{cost}<tag=MP>";
                default:
                    return $"{cost} <tag=MP> per 1 damage taken";
            }
        }

        // BuildEffectData 會再對 effectName 做 KeywordDatabase.Convert，所以這裡直接用 <tag=MP>
        [HarmonyPatch(typeof(ComboEffectBase), nameof(ComboEffectBase.RequestComboData))]
        [HarmonyPostfix]
        private static void RequestComboData_Postfix(ComboEffectBase __instance, List<ComboEffectElement> __result)
        {
            if (!enabled.Value || __result == null || !IsLake(__instance))
            {
                return;
            }
            try
            {
                var costs = new Dictionary<int, float>
                {
                    { 3, mpPerDamage3.Value },
                    { 6, mpPerDamage6.Value },
                    { 9, mpPerDamage9.Value },
                };
                foreach (KeyValuePair<int, float> tier in costs)
                {
                    if (tier.Value <= 0f)
                    {
                        continue;
                    }
                    __result.Add(new ComboEffectElement
                    {
                        comboCount = tier.Key,
                        effectName = BuildTierEntry(tier.Value),
                    });
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[LakeCombo] combo data failed: {e}");
            }
        }

        [HarmonyPatch(typeof(ComboEffectBase), nameof(ComboEffectBase.GetDefaultEffectString))]
        [HarmonyPostfix]
        private static void GetDefaultEffectString_Postfix(ComboEffectBase __instance, ref string __result)
        {
            if (!enabled.Value || !IsLake(__instance))
            {
                return;
            }
            try
            {
                string text = KeywordDatabase.Convert(BuildDescription(), useColor: false, useSprite: false);
                __result = string.IsNullOrEmpty(__result) ? text : __result + "\n" + text;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[LakeCombo] description failed: {e}");
            }
        }
    }
}
