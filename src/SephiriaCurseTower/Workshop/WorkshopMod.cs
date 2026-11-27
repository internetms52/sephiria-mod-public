using System;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using SephiriaShared;

namespace SephiriaCurseTower
{
    /// <summary>工作坊版的 Plugin：只提供 Log（BepInEx 版的 Plugin 在 Plugin.cs，工作坊版不編譯它）。</summary>
    internal static class Plugin
    {
        internal const string LogPrefix = "[Sephiria Curse Tower] ";
        internal static readonly WorkshopLog Log = new WorkshopLog(LogPrefix);
    }

    /// <summary>
    /// 工作坊版進入點（遊戲官方 mod 系統，metadata.json 的 entryClass）。初始化和 BepInEx 版共用（Features.BindAll）。
    /// - 詛咒之塔是一整套玩法，設定頁只放詛咒抽選（CursePool 區段）的開關，其他一律預設值；不想玩就在 mod 清單整個關掉。
    /// - 開發用 log 和 F 鍵工具不啟用（沒有 Update；StatLog 區段強制關）。
    /// - BepInEx 版已經載入就不啟用這一版（避免 patch 套兩次）。
    /// - Weapon Balance 的同伴連動：載入順序不固定，自己載入時找一次，遊戲資料全部載入完（所有 mod 都已啟用）再找一次。
    /// </summary>
    public class WorkshopMod : WorkshopModBase
    {
        private const string BepInExAssemblyName = "SephiriaCurseTower";
        private Harmony harmony;

        protected override void OnModLoaded()
        {
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == BepInExAssemblyName))
            {
                Plugin.Log.LogWarning("BepInEx version is already loaded; the workshop version stays inactive. Remove one of them.");
                return;
            }
            ModOptions options = Context?.Options;
            try
            {
                if (options != null) options.DisplayName = "Sephiria Curse Tower";
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"option page name failed: {e.Message}");
            }
            config = new ConfigFile(options, Plugin.LogPrefix);
            config.ForceSection(Features.StatLogSection, false);
            config.OnlyPlayerSections(TempleTower.CursePoolSection, TempleTower.TowerMusicSection);
            Features.BindAll(config);
            config.LoadPendingValues();
            harmony = new Harmony(Features.HarmonyId);
            harmony.PatchAll(typeof(WorkshopMod).Assembly);
            CompanionStageBridge.TryLink(harmony, logIfMissing: false);
            HorayModAPI.OnAllDatabasesReady += OnAllDatabasesReady;
            Plugin.Log.LogInfo($"Sephiria Curse Tower {metadata.modVersion} (workshop) loaded, {harmony.GetPatchedMethods().Count()} method(s) patched, " +
                               $"{config.ToggleCount} option toggle(s), options store {(options?.IsAvailable == true ? "ready" : "not ready yet")}, " +
                               $"Harmony {typeof(Harmony).Assembly.GetName().Version}");
        }

        protected override void OnModUnloaded()
        {
            HorayModAPI.OnAllDatabasesReady -= OnAllDatabasesReady;
            harmony?.UnpatchAll(Features.HarmonyId);
            harmony = null;
            config = null;
            CompanionStageBridge.Unlinked();
        }

        private ConfigFile config;

        // 所有 mod 都啟用、遊戲資料也載入完：補讀存檔的設定值，再找一次 Weapon Balance
        private void OnAllDatabasesReady()
        {
            config?.LoadPendingValues();
            if (harmony != null) CompanionStageBridge.TryLink(harmony, logIfMissing: true);
        }
    }
}
