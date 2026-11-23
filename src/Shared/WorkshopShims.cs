using System;
using System.Collections.Generic;
using UnityEngine;

// 工作坊版（遊戲官方 mod 系統）共用：工作坊版沒有 BepInEx，這裡提供功能檔案用到的同名類別，
// 讓和 BepInEx 版共用的功能程式碼不用改就能編譯。各 mod 的 Workshop/*.csproj 把這個檔案編進去；BepInEx 版不編。
// - BepInEx.Configuration 的 ConfigFile / ConfigEntry / ConfigDescription / AcceptableValueRange：
//   有給 ModOptions 時存在官方 ModOptions（遊戲的裝置設定），開關類（bool）設定會出現在遊戲內的 mod 設定頁；
//   數值和文字設定只用預設值（或之前存過的值）。沒給 ModOptions 時一律用預設值、沒有設定頁。
// - SephiriaShared.WorkshopLog：取代 BepInEx 的 log，改用 Unity 的 Debug.Log，寫進 Player.log。

namespace BepInEx.Configuration
{
    public abstract class AcceptableValueBase
    {
        internal abstract object ClampObject(object value);
    }

    public sealed class AcceptableValueRange<T> : AcceptableValueBase where T : IComparable
    {
        public T MinValue { get; }
        public T MaxValue { get; }

        public AcceptableValueRange(T minValue, T maxValue)
        {
            MinValue = minValue;
            MaxValue = maxValue;
        }

        internal override object ClampObject(object value)
        {
            if (!(value is T v)) return value;
            if (v.CompareTo(MinValue) < 0) return MinValue;
            if (v.CompareTo(MaxValue) > 0) return MaxValue;
            return v;
        }
    }

    public sealed class ConfigDescription
    {
        public string Description { get; }
        public AcceptableValueBase AcceptableValues { get; }

        public ConfigDescription(string description, AcceptableValueBase acceptableValues = null, params object[] tags)
        {
            Description = description ?? "";
            AcceptableValues = acceptableValues;
        }
    }

    public sealed class ConfigEntry<T>
    {
        private readonly AcceptableValueBase range;
        private readonly Action<T> store;
        private T value;

        public ConfigFile ConfigFile { get; }
        public string Section { get; }
        public string Key { get; }
        public T DefaultValue { get; }
        public ConfigDescription Description { get; }

        public event EventHandler SettingChanged;

        internal ConfigEntry(ConfigFile file, string section, string key, T defaultValue, ConfigDescription description, T initial, Action<T> store)
        {
            ConfigFile = file;
            Section = section;
            Key = key;
            DefaultValue = defaultValue;
            Description = description;
            range = description?.AcceptableValues;
            this.store = store;
            value = Clamp(initial);
        }

        public T Value
        {
            get => value;
            set
            {
                T clamped = Clamp(value);
                if (Equals(this.value, clamped)) return;
                this.value = clamped;
                store?.Invoke(clamped);
                SettingChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        // 設定頁改了值（或補讀存檔值）：存檔已由設定頁處理，這裡只更新並通知
        internal void SetFromOptionsUi(T newValue)
        {
            T clamped = Clamp(newValue);
            if (Equals(value, clamped)) return;
            value = clamped;
            SettingChanged?.Invoke(this, EventArgs.Empty);
        }

        private T Clamp(T v) => range != null ? (T)range.ClampObject(v) : v;
    }

    /// <summary>設定存在官方 ModOptions（鍵 = 區段.名稱）；沒給 ModOptions 或還不能用時用預設值。</summary>
    public sealed class ConfigFile
    {
        private readonly ModOptions options;
        private readonly string logPrefix;
        // 綁定時遊戲設定還沒準備好（mod 很早就載入）的話，存過的值要等之後再讀
        private readonly List<Action> pendingLoads = new List<Action>();
        // 工作坊版強制的開關值（例如開發用 log 一律關），整個區段的 bool 設定都套用
        private readonly Dictionary<string, bool> forcedSections = new Dictionary<string, bool>(StringComparer.Ordinal);

        public int ToggleCount { get; private set; }

        /// <param name="options">null = 沒有設定頁，一律用預設值。</param>
        public ConfigFile(ModOptions options, string logPrefix)
        {
            this.options = options;
            this.logPrefix = logPrefix;
        }

        // 只開放這些區段給玩家（設定頁 + 存檔）；null = 全部開放。其他區段一律預設值
        private HashSet<string> playerSections;

        /// <summary>這個區段的所有 bool 設定一律用 value（要在 Bind 之前呼叫）。</summary>
        public void ForceSection(string section, bool value) => forcedSections[section] = value;

        /// <summary>只有這些區段會出現在設定頁、存玩家的選擇；其他區段一律預設值（要在 Bind 之前呼叫）。</summary>
        public void OnlyPlayerSections(params string[] sections) => playerSections = new HashSet<string>(sections, StringComparer.Ordinal);

        /// <summary>BepInEx 的重讀設定檔；工作坊版沒有設定檔，不做事。</summary>
        public void Reload()
        {
        }

        /// <summary>遊戲設定準備好之後，補讀綁定時讀不到的存檔值。可以重複呼叫。</summary>
        public void LoadPendingValues()
        {
            if (!Available || pendingLoads.Count == 0) return;
            foreach (Action load in pendingLoads) load();
            pendingLoads.Clear();
        }

        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, string description) =>
            Bind(section, key, defaultValue, new ConfigDescription(description));

        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, ConfigDescription description)
        {
            if (defaultValue is bool && forcedSections.TryGetValue(section, out bool forced))
            {
                return new ConfigEntry<T>(this, section, key, (T)(object)forced, description, (T)(object)forced, null);
            }
            if (options == null || (playerSections != null && !playerSections.Contains(section)))
            {
                return new ConfigEntry<T>(this, section, key, defaultValue, description, defaultValue, null);
            }

            string optionKey = section + "." + key;
            ConfigEntry<T> entry = new ConfigEntry<T>(this, section, key, defaultValue, description,
                Load(optionKey, defaultValue), v => Store(optionKey, v));

            if (!Available)
                pendingLoads.Add(() => entry.SetFromOptionsUi(Load(optionKey, defaultValue)));

            // 開關類設定放進遊戲內設定頁（除錯用的不放）。註冊本身不需要遊戲設定準備好
            if (entry is ConfigEntry<bool> toggle && key.IndexOf("Debug", StringComparison.OrdinalIgnoreCase) < 0)
            {
                ToggleCount++;
                try
                {
                    options.AddToggle(optionKey, (bool)(object)defaultValue, section + " / " + key, v =>
                    {
                        toggle.SetFromOptionsUi(v);
                        options.Save();
                    });
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"{logPrefix}option UI for {optionKey} failed: {e.Message}");
                }
            }
            return entry;
        }

        private bool Available => options != null && options.IsAvailable;

        private T Load<T>(string optionKey, T defaultValue)
        {
            if (!Available || !options.HasKey(optionKey)) return defaultValue;
            object v = defaultValue;
            switch (defaultValue)
            {
                case bool b: v = options.GetBool(optionKey, b); break;
                case int i: v = options.GetInt(optionKey, i); break;
                case float f: v = options.GetFloat(optionKey, f); break;
                case string s: v = options.GetString(optionKey, s); break;
            }
            return v is T t ? t : defaultValue;
        }

        private void Store<T>(string optionKey, T value)
        {
            if (!Available) return;
            switch (value)
            {
                case bool b: options.SetBool(optionKey, b); break;
                case int i: options.SetInt(optionKey, i); break;
                case float f: options.SetFloat(optionKey, f); break;
                case string s: options.SetString(optionKey, s); break;
                default: return;
            }
            options.Save();
        }
    }
}

namespace SephiriaShared
{
    /// <summary>取代 BepInEx 的 ManualLogSource（只用到這四個方法），寫進 Unity 的 Player.log。</summary>
    internal sealed class WorkshopLog
    {
        private readonly string prefix;

        public WorkshopLog(string prefix)
        {
            this.prefix = prefix;
        }

        public void LogInfo(object message) => Debug.Log(prefix + message);
        public void LogDebug(object message) => Debug.Log(prefix + message);
        public void LogWarning(object message) => Debug.LogWarning(prefix + message);
        public void LogError(object message) => Debug.LogError(prefix + message);
    }
}
