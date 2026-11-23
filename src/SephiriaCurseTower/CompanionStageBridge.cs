using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 同伴攻擊、血量成長在 Sephiria Weapon Balance，它只看得到原版關卡。
    /// 有裝的話，塔內樓層改回報這座塔對應的關卡（塔的進度是這個 mod 自己存的）。沒裝就不做事。
    /// Weapon Balance 有 BepInEx 版和工作坊版兩種 dll，用組件名稱找（BepInEx 版優先：兩個都在時工作坊版不啟用）。
    /// 不跟著 PatchAll 套用：工作坊版的載入順序不固定，由進入點在 Weapon Balance 載入後呼叫 TryLink。
    /// </summary>
    [HarmonyPatch]
    internal static class CompanionStageBridge
    {
        private static readonly string[] WeaponBalanceAssemblies = { "SephiriaWeaponBalance", "SephiriaWeaponBalance.Workshop" };
        private const string WeaponBalanceType = "SephiriaWeaponBalance.CompanionLevelScaling";

        private static bool linking;
        private static bool linked;

        private static MethodBase FindTarget()
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            foreach (string name in WeaponBalanceAssemblies)
            {
                Assembly assembly = loaded.FirstOrDefault(a => a.GetName().Name == name);
                Type type = assembly?.GetType(WeaponBalanceType);
                MethodBase method = type != null ? AccessTools.Method(type, "ResolveStage") : null;
                if (method != null) return method;
            }
            return null;
        }

        /// <summary>找得到 Weapon Balance 就套用連動（只套一次）。回傳是否已連動。</summary>
        internal static bool TryLink(Harmony harmony, bool logIfMissing)
        {
            if (linked) return true;
            if (FindTarget() == null)
            {
                if (logIfMissing) Plugin.Log.LogInfo("[Companion] Weapon Balance companion scaling not found; tower stage link skipped");
                return false;
            }
            linking = true;
            try
            {
                harmony.CreateClassProcessor(typeof(CompanionStageBridge)).Patch();
                linked = true;
                Plugin.Log.LogInfo("[Companion] tower stages linked to Weapon Balance companion scaling");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Companion] tower stage link failed: {e}");
            }
            finally
            {
                linking = false;
            }
            return linked;
        }

        internal static void Unlinked() => linked = false;

        // PatchAll 時跳過，只在 TryLink 裡套用
        [HarmonyPrepare]
        private static bool Prepare() => linking && FindTarget() != null;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            return FindTarget();
        }

        [HarmonyPostfix]
        private static void Postfix(string floorGuid, ref int stageHp, ref int stageAtk)
        {
            try
            {
                if (TempleTower.TryGetTowerStageBonus(floorGuid, out int hp, out int atk))
                {
                    stageHp = hp;
                    stageAtk = atk;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Companion] tower stage lookup failed: {e}");
            }
        }
    }
}
