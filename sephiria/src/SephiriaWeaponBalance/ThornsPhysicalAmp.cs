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
    /// 荊棘（THORNS）：原版反傷 = 防禦 × 荊棘% ÷ 100（UnitAvatar.ApplyDamage 內，id "Ability_Thorns"），
    /// 只在結果 &gt; 0 時觸發，所以防禦為 0 時完全不會反傷。屬性是物理，但吃不到物理傷害與物理增幅。
    ///
    /// 改成：反傷 = (防禦 + 物理傷害 × 權重) × 荊棘% × (1 + 物理增幅%)
    /// - 物理傷害用不含增幅的基礎值（GetCustomBaseStatUnsafe），增幅只在最後乘一次。
    /// - 用加法而不是乘法：防禦與荊棘%（荊棘殼最高 450%）都能堆高，三者相乘容易失控。
    /// - 直接替換原版的計算（Transpiler），所以防禦為 0 時只要有荊棘%也會觸發；在來源端計算，
    ///   不受部分王（如 AskardTentacle）覆寫 ApplyDamage 影響。
    /// </summary>
    [HarmonyPatch]
    internal static class ThornsPhysicalAmp
    {
        private const string PhysicalDamageStat = "PHYSICALDAMAGE";

        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<int> physicalWeightPercent;

        // 角色基礎物理傷害：PlayerAvatar.OnStartServer 以此常數加上（實測 20）
        private const string PlayerDefaultDamageConst = "playerDefaultElementalDamage";
        private const int PlayerDefaultDamageFallback = 20;
        private static bool loggedOnce;

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("Thorns", "Enabled", true,
                "荊棘反傷改為 (防禦 + 額外物理傷害 × 權重) × 荊棘% × (1 + 物理增幅%)。");
            physicalWeightPercent = config.Bind("Thorns", "PhysicalWeightPercent", 100,
                new ConfigDescription("額外物理傷害加進荊棘基礎值的比例 %（100 = 全額，50 = 一半，0 = 不加）。",
                    new AcceptableValueRange<int>(0, 500)));
        }

        /// <summary>角色基礎物理傷害（非玩家角色沒有這筆基礎值）。</summary>
        private static int GetDefaultPhysical(UnitAvatar avatar)
        {
            if (!(avatar is PlayerAvatar))
            {
                return 0;
            }
            try
            {
                return KeywordDatabase.GetConstValue(PlayerDefaultDamageConst);
            }
            catch (Exception)
            {
                return PlayerDefaultDamageFallback;
            }
        }

        /// <summary>由 Transpiler 呼叫，取代原版的「防禦 × 荊棘% ÷ 100」。</summary>
        public static float ComputeThorns(float original, UnitAvatar avatar)
        {
            try
            {
                if (!enabled.Value || avatar == null)
                {
                    return original;
                }
                int thorns = avatar.GetCustomStat(ECustomStat.Thorns);
                if (thorns <= 0)
                {
                    return original;
                }
                int defense = avatar.GetCustomStat(ECustomStat.DamageReduction);
                int physical = avatar.GetCustomBaseStatUnsafe(PhysicalDamageStat);
                int defaultPhysical = GetDefaultPhysical(avatar);
                int extraPhysical = Mathf.Max(0, physical - defaultPhysical);
                int amp = avatar.GetCustomStatAmpUnsafe(PhysicalDamageStat);

                float baseValue = Mathf.Max(0, defense) + extraPhysical * physicalWeightPercent.Value / 100f;
                float result = Mathf.Max(0f, baseValue * thorns / 100f * (1f + amp / 100f));

                string detail = $"(defense {defense} + extra physical {extraPhysical} (= {physical} - default {defaultPhysical}) " +
                                $"x {physicalWeightPercent.Value}%) x thorns {thorns}% x (1 + amp {amp}%) = {result:0.##} " +
                                $"(original {original:0.##})";
                if (!loggedOnce)
                {
                    loggedOnce = true;
                    Plugin.Log.LogInfo($"[Thorns] {detail}");
                }
                else
                {
                    Plugin.Log.LogDebug($"[Thorns] {detail}");
                }
                return result;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Thorns] ComputeThorns failed: {e}");
                return original;
            }
        }

        private static bool LoadsConstant(CodeInstruction code, int value)
        {
            if (code.opcode == OpCodes.Ldc_I4_S || code.opcode == OpCodes.Ldc_I4)
            {
                return Convert.ToInt32(code.operand) == value;
            }
            OpCode[] shortForms =
            {
                OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2, OpCodes.Ldc_I4_3, OpCodes.Ldc_I4_4,
                OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6, OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8,
            };
            return value >= 0 && value <= 8 && code.opcode == shortForms[value];
        }

        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.ApplyDamage))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ApplyDamage_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            MethodInfo getCustomStat = AccessTools.Method(typeof(UnitAvatar), nameof(UnitAvatar.GetCustomStat), new[] { typeof(ECustomStat) });
            MethodInfo compute = AccessTools.Method(typeof(ThornsPhysicalAmp), nameof(ComputeThorns));
            int thornsValue = (int)ECustomStat.Thorns;

            // 原版：GetCustomStat(DamageReduction) * GetCustomStat(Thorns); conv.r4; ldc.r4 100; div
            for (int i = 1; i < codes.Count - 4; i++)
            {
                if (!(codes[i].Calls(getCustomStat) && LoadsConstant(codes[i - 1], thornsValue) &&
                      codes[i + 1].opcode == OpCodes.Mul && codes[i + 2].opcode == OpCodes.Conv_R4 &&
                      codes[i + 3].opcode == OpCodes.Ldc_R4 && codes[i + 4].opcode == OpCodes.Div))
                {
                    continue;
                }
                // 堆疊上是原版結果 → ComputeThorns(原版結果, this)
                codes.InsertRange(i + 5, new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, compute),
                });
                Plugin.Log.LogInfo("[Thorns] ApplyDamage patched");
                return codes;
            }

            Plugin.Log.LogError("[Thorns] ApplyDamage: thorns calculation not found; effect disabled");
            return codes;
        }
    }
}
