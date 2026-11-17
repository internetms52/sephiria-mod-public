using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace SephiriaWeaponBalance
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "sephiria.weaponbalance";
        public const string PluginName = "Sephiria Weapon Balance";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            GreatswordParry.BindConfig(Config);
            DebuffDamageCharm.BindConfig(Config);
            NeutralizerCharm.BindConfig(Config);
            LakeComboMpGuard.BindConfig(Config);
            ThornsPhysicalAmp.BindConfig(Config);
            new Harmony(PluginGuid).PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo($"{PluginName} {PluginVersion} loaded");
        }
    }
}
