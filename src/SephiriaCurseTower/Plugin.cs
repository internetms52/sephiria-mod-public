using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace SephiriaCurseTower
{
    /// <summary>BepInEx 版進入點。工作坊版的進入點在 Workshop/WorkshopMod.cs，初始化兩邊共用 Features.BindAll。</summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(WeaponBalanceGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = Features.HarmonyId;
        public const string PluginName = "Sephiria Curse Tower";
        public const string PluginVersion = "0.3.0";
        internal const string WeaponBalanceGuid = "sephiria.weaponbalance";

        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            Features.BindAll(Config);
            var harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(Plugin).Assembly);
            // 軟依賴保證 Weapon Balance 先載入，這時就能連動
            CompanionStageBridge.TryLink(harmony, logIfMissing: true);
            Log.LogInfo($"{PluginName} {PluginVersion} loaded, {System.Linq.Enumerable.Count(harmony.GetPatchedMethods())} method(s) patched");
        }

        // 開發用：F 鍵工具（DebugTools 開啟時）和每層金錢 log。工作坊版沒有。
        private void Update()
        {
            TempleTower.Tick();
            MoneyLog.Tick();
        }
    }
}
