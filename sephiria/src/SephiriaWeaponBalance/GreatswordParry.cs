using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SephiriaWeaponBalance
{
    /// <summary>
    /// 大劍旋風斬格擋：蓄滿力、放開並真的放出旋風斬（已付費）時，
    /// 開一段跟匕首同一套的格擋無敵窗口（EDodgeInvincibleType.Parry）。
    /// 窗口內格擋成功時（每次出手最多一次）：
    ///   1. 退還一部分這次旋風斬花掉的 MP
    ///   2. 旋風斬傷害提高（比照棍：完美防禦後第二段 ×2.25 → ×3.5，總倍率 ×4 → ×5.25 ≈ +31%）
    ///      只強化這一刀：打擊判定在放開後約 0.267 秒才產生（先衝刺再揮），
    ///      格擋發生在判定產生前才有加成；判定已產生就不加（不留給下一刀）。
    ///
    /// 遊戲端相關程式：
    ///   WeaponSimple_GreatSword.SubAttackButtonUp   放開副攻擊鍵（server 端執行）
    ///   WeaponControllerSimple.StartParryInvincible 開格擋窗口（匕首也是用這個）
    ///   UnitAvatar.OnParry                          格擋成功事件
    ///   WeaponSimple_GreatSword.GetAdditionalSpecialAttackDamagePercent  特殊攻擊額外傷害 %
    /// </summary>
    [HarmonyPatch]
    internal static class GreatswordParry
    {
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<float> windowSeconds;
        private static ConfigEntry<float> mpRefundRatio;
        private static ConfigEntry<int> damageBonusPercent;

        // OnParry 是在 StartParryInvincible 的窗口內觸發；這裡額外留一點時間，
        // 涵蓋遊戲對網路延遲的補償（計時器從 -latency 起算）。
        private const float WindowSlackSeconds = 0.3f;

        private sealed class Window
        {
            public float EndTime;
            public int MpCost;
            public bool Rewarded;
            public WeaponSimple_GreatSword Weapon;
        }

        private static readonly Dictionary<UnitAvatar, Window> windows = new Dictionary<UnitAvatar, Window>();
        private static readonly HashSet<UnitAvatar> subscribed = new HashSet<UnitAvatar>();

        // 目前這次旋風斬是否帶有加成（到下一次放出旋風斬時重置）
        private static readonly HashSet<WeaponSimple_GreatSword> activeBonus = new HashSet<WeaponSimple_GreatSword>();

        // 這次放開後，旋風斬的打擊判定是否已經產生；以及放開的時間（除錯用）
        private static readonly HashSet<WeaponSimple_GreatSword> hitCreated = new HashSet<WeaponSimple_GreatSword>();
        private static readonly Dictionary<WeaponSimple_GreatSword, float> releaseTime = new Dictionary<WeaponSimple_GreatSword, float>();

        // 用來判斷這次 SubAttackButtonUp 是否真的放出了特殊攻擊
        private static WeaponSimple_GreatSword releasing;
        private static bool specialAttackFired;

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("GreatswordParry", "Enabled", true,
                "蓄滿力放出旋風斬時，是否開啟格擋無敵窗口。");
            windowSeconds = config.Bind("GreatswordParry", "WindowSeconds", 0.28f,
                new ConfigDescription(
                    "格擋窗口長度（秒）。匕首為 0.2833。會再套用遊戲內的 PARRYBONUSTIMEPERCENT 加成。",
                    new AcceptableValueRange<float>(0f, 2f)));
            mpRefundRatio = config.Bind("GreatswordParry", "MpRefundRatio", 0.5f,
                new ConfigDescription(
                    "格擋成功時退還這次旋風斬花費 MP 的比例（每次出手最多一次）。0 = 不退。匕首為 0.5。",
                    new AcceptableValueRange<float>(0f, 1f)));
            damageBonusPercent = config.Bind("GreatswordParry", "ParryDamageBonusPercent", 31,
                new ConfigDescription(
                    "格擋成功時這一刀旋風斬的額外傷害 %（打擊判定產生前格擋才有效）。" +
                    "0 = 不加。預設 31 比照棍完美防禦（總倍率 ×4 → ×5.25）。",
                    new AcceptableValueRange<int>(0, 500)));
        }

        [HarmonyPatch(typeof(WeaponSimple_GreatSword), nameof(WeaponSimple_GreatSword.SubAttackButtonUp))]
        [HarmonyPrefix]
        private static void SubAttackButtonUp_Prefix(WeaponSimple_GreatSword __instance, out int __state)
        {
            releasing = __instance;
            specialAttackFired = false;
            UnitAvatar avatar = GetAvatar(__instance);
            __state = avatar ? avatar.MP : 0;
        }

        [HarmonyPatch(typeof(WeaponSimple_GreatSword), nameof(WeaponSimple_GreatSword.SubAttackButtonUp))]
        [HarmonyPostfix]
        private static void SubAttackButtonUp_Postfix(WeaponSimple_GreatSword __instance, int __state)
        {
            if (!enabled.Value || !specialAttackFired)
            {
                return;
            }
            WeaponControllerSimple controller = __instance.Networkowner;
            UnitAvatar avatar = GetAvatar(__instance);
            if (!controller || !avatar)
            {
                return;
            }

            // 新的一刀：重置狀態
            activeBonus.Remove(__instance);
            hitCreated.Remove(__instance);
            releaseTime[__instance] = Time.time;

            if (windowSeconds.Value <= 0f)
            {
                return;
            }
            controller.StartParryInvincible(windowSeconds.Value);

            float bonusPercent = avatar.GetCustomStatUnsafe("PARRYBONUSTIMEPERCENT");
            float length = windowSeconds.Value * (1f + bonusPercent / 100f);
            windows[avatar] = new Window
            {
                EndTime = Time.time + length + WindowSlackSeconds,
                MpCost = Mathf.Max(0, __state - avatar.MP),
                Rewarded = false,
                Weapon = __instance,
            };
            EnsureSubscribed(avatar);
        }

        [HarmonyPatch(typeof(WeaponSimple_GreatSword), nameof(WeaponSimple_GreatSword.SubAttackButtonUp))]
        [HarmonyFinalizer]
        private static void SubAttackButtonUp_Finalizer()
        {
            releasing = null;
            specialAttackFired = false;
        }

        // 一般旋風斬：SubAttackButtonUp 內呼叫 SetAnimationTrigger(SweepHash)
        [HarmonyPatch(typeof(WeaponControllerSimple), nameof(WeaponControllerSimple.SetAnimationTrigger))]
        [HarmonyPostfix]
        private static void SetAnimationTrigger_Postfix(int hash)
        {
            if (releasing != null && hash == AnimHashContainer.Instance.SweepHash)
            {
                specialAttackFired = true;
            }
        }

        // 變形大劍（specialAttackToTransform）：改成 SetAnimationInt(SweepNumHash, 100)
        [HarmonyPatch(typeof(WeaponControllerSimple), nameof(WeaponControllerSimple.SetAnimationInt))]
        [HarmonyPostfix]
        private static void SetAnimationInt_Postfix(int hash, int value)
        {
            if (releasing != null && hash == AnimHashContainer.Instance.SweepNumHash && value == 100)
            {
                specialAttackFired = true;
            }
        }

        // 強化旋風斬：在原本的額外傷害 % 上再加上設定值（產生打擊判定時讀取）
        [HarmonyPatch(typeof(WeaponSimple_GreatSword), nameof(WeaponSimple_GreatSword.GetAdditionalSpecialAttackDamagePercent))]
        [HarmonyPostfix]
        private static void GetAdditionalSpecialAttackDamagePercent_Postfix(WeaponSimple_GreatSword __instance, ref int __result)
        {
            if (enabled.Value && activeBonus.Contains(__instance))
            {
                __result += damageBonusPercent.Value;
            }
        }

        // 打擊判定產生：之後的格擋就來不及強化這一刀了
        [HarmonyPatch(typeof(WeaponSimple_GreatSword), "OnSpecialAttackCreated")]
        [HarmonyPostfix]
        private static void OnSpecialAttackCreated_Postfix(WeaponSimple_GreatSword __instance)
        {
            if (hitCreated.Add(__instance) && releaseTime.TryGetValue(__instance, out float t))
            {
                Plugin.Log.LogDebug($"Greatsword whirlwind hit created {Time.time - t:F3}s after release" +
                                    (activeBonus.Contains(__instance) ? $" (enhanced +{damageBonusPercent.Value}%)" : ""));
            }
        }

        private static UnitAvatar GetAvatar(WeaponSimple_GreatSword weapon)
        {
            WeaponControllerSimple controller = weapon.Networkowner;
            return controller ? controller.unitAvatar : null;
        }

        private static void EnsureSubscribed(UnitAvatar avatar)
        {
            // 清掉已被 Unity 銷毀的角色
            foreach (UnitAvatar dead in subscribed.Where(a => !a).ToList())
            {
                subscribed.Remove(dead);
                windows.Remove(dead);
            }
            activeBonus.RemoveWhere(w => !w);
            hitCreated.RemoveWhere(w => !w);
            foreach (WeaponSimple_GreatSword dead in releaseTime.Keys.Where(w => !w).ToList())
            {
                releaseTime.Remove(dead);
            }
            if (subscribed.Add(avatar))
            {
                avatar.OnParry += _ => HandleParry(avatar);
            }
        }

        private static void HandleParry(UnitAvatar avatar)
        {
            if (!avatar || !windows.TryGetValue(avatar, out Window window))
            {
                return;
            }
            if (window.Rewarded || Time.time > window.EndTime)
            {
                return;
            }
            window.Rewarded = true;

            int refund = Mathf.RoundToInt(window.MpCost * mpRefundRatio.Value);
            if (refund > 0)
            {
                avatar.HealMp(refund);
            }
            string bonusResult = "no bonus";
            if (damageBonusPercent.Value > 0)
            {
                WeaponSimple_GreatSword weapon = window.Weapon;
                if (weapon && !hitCreated.Contains(weapon))
                {
                    activeBonus.Add(weapon);   // 這一刀還沒產生判定 → 強化這一刀
                    bonusResult = $"+{damageBonusPercent.Value}% this whirlwind";
                }
                else
                {
                    bonusResult = "too late (hit already created), no bonus";
                }
            }
            Plugin.Log.LogDebug($"Greatsword parry! refund {refund} MP (cost {window.MpCost}), {bonusResult}");
        }
    }
}
