using System;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 量測用：每次神器面板（賽菲萊特）擲出選項時，記下面板種類、物件名稱、所在樓層、幸運、每格的稀有度。
    /// 原版的稀有度只看面板種類（NORMAL / BIG / BOSS…）和幸運，用來比較塔裡和原版各種面板拿到幾次。
    /// </summary>
    [HarmonyPatch]
    internal static class SephiriteLog
    {
        private static ConfigEntry<bool> enabled;

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("StatLog", "SephiriteLog", true,
                "量測用：每次神器面板擲出選項時，記下面板種類、樓層、幸運和每格稀有度（[SephiriteLog]）。量完可以關掉。");
        }

        [HarmonyPatch(typeof(Sephirite), nameof(Sephirite.GenerateItems))]
        [HarmonyPrefix]
        private static void GenerateItems_Prefix(Sephirite __instance, out bool __state)
        {
            __state = __instance != null && !__instance.isGenerated;
        }

        [HarmonyPatch(typeof(Sephirite), nameof(Sephirite.GenerateItems))]
        [HarmonyPostfix]
        private static void GenerateItems_Postfix(Sephirite __instance, UnityEngine.GameObject actor, bool __state)
        {
            if (enabled == null || !enabled.Value || !__state || __instance == null || !__instance.isGenerated) return;
            try
            {
                UnitAvatar avatar = actor != null ? actor.GetComponent<UnitAvatar>() : null;
                int luck = avatar != null ? avatar.GetCustomStat(ECustomStat.Luck) : 0;
                FloorGenerator floor = TempleTower.FloorOf(__instance);
                string rewards = string.Join(", ", __instance.Rewards.Select(r =>
                {
                    ItemEntity item = ItemDatabase.FindItemById(r.entityID);
                    return item != null ? $"{item.rarity}:'{item.Name}'" : $"#{r.entityID}";
                }));
                Plugin.Log.LogInfo($"[SephiriteLog] {__instance.type} ({__instance.gameObject.name}) on {(floor != null ? floor.name : "?")} luck {luck}: {rewards}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SephiriteLog] failed: {e}");
            }
        }
    }
}
