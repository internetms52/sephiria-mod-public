using BepInEx.Configuration;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 設定註冊和初始化，BepInEx 版（Plugin.cs）和工作坊版（Workshop/WorkshopMod.cs）共用。
    /// 工作坊版沒有 BepInEx，ConfigFile 由 src/Shared/WorkshopShims.cs 的替身提供（設定頁只放詛咒抽選的開關，其他一律預設值）。
    /// </summary>
    internal static class Features
    {
        internal const string HarmonyId = "sephiria.cursetower";
        /// <summary>開發用 log 的設定區段；工作坊版強制關掉。</summary>
        internal const string StatLogSection = "StatLog";

        internal static void BindAll(ConfigFile config)
        {
            TempleTower.BindConfig(config);
            MerchantSetup.BindConfig(config);
            TempleTower.RegisterTowerFruitMessages();
            // 開發用 log
            MonsterStatLog.BindConfig(config);
            MoneyLog.BindConfig(config);
            DamageLog.BindConfig(config);
            MerchantLog.BindConfig(config);
            SephiriteLog.BindConfig(config);
        }
    }
}
