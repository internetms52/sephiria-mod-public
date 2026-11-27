using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using FMODUnity;
using HarmonyLib;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 營地的書堆：翻閱後選一個區域，塔裡神殿一般樓層的 BGM 就換成那個區域的一般曲。
    /// - 只換「神殿一般曲」：王房開打後播的 Boss 曲不是這首，照原版播。
    /// - 各區的曲子不寫死：讀各區域樓層 prefab 的 bgmSoundEvent，取用得最多的那首。
    /// - 外觀取自圖書館可打壞的書堆（Library-Book001）的圖片，加上記載（Lore_*）的發光和亮點；
    ///   只複製圖，不帶打壞、連線、圖鑑的元件。不是網路物件：每個玩家各自放一份、各自選（音樂本來就是各自播的）。
    /// </summary>
    internal static partial class TempleTower
    {
        internal const string TowerMusicSection = "TowerMusic";
        private const string MusicBooksObjectName = "TempleTower_MusicBooks";
        private const string MusicBooksSourceProp = "Library-Book001";
        private const string MusicGlowSourceLore = "Lore_Badland_002";
        private const string TempleMusicRegion = "QTemple";
        private static ConfigEntry<string> towerMusicRegion;
        private static ConfigEntry<string> musicBooksPosition;
        private static FMOD.GUID lastRequestedBgm;
        private static bool musicTracksLogged;
        private static bool musicMenuEscOverride;

        // 可選的區域：樓層 prefab 名稱前綴（第一個底線前）→ 區域名稱的語系 key
        private static readonly (string prefix, string nameKey)[] MusicRegions =
        {
            ("Grassland", "Stage_Grassland_Name"),
            ("Moleland", "Stage_TheMoleland_Name"),
            ("DeepCave", "Stage_DeepCave_Name"),
            ("Library", "Stage_Library_Name"),
            ("Desert", "Stage_Desert_Name"),
        };

        private static void BindTowerMusicConfig(ConfigFile config)
        {
            towerMusicRegion = config.Bind(TowerMusicSection, "Region", "",
                "塔裡神殿一般樓層要播哪個區域的音樂（營地書堆選的，會自動存）。空白 = 原本的神殿音樂。" +
                "可填 Grassland、Moleland、DeepCave、Library、Desert。");
            musicBooksPosition = config.Bind("TempleTower", "MusicBooksPosition", "-13.07,-20.41",
                "營地書堆（換塔內音樂）的位置（營地內的相對座標 \"x,y\"，可用 F8 量）。空白 = 營地樓梯左邊。");
        }

        // ── 曲子 ──

        /// <summary>這個區域的一般曲：該區所有樓層 prefab 的 bgmSoundEvent 裡出現最多次的（王房少，不會蓋過一般樓層）。</summary>
        private static bool TryRegionTrack(string prefix, out EventReference track)
        {
            track = default;
            if (string.IsNullOrEmpty(prefix) || RaceDatabase.floorGeneratorDictionary == null) return false;
            var best = RaceDatabase.floorGeneratorDictionary.Values
                .Where(p => p != null && StageRegion(p.name) == prefix)
                .Select(p => p.GetComponent<FloorGenerator>())
                .Where(g => g != null && !g.bgmSoundEvent.IsNull)
                .GroupBy(g => g.bgmSoundEvent.Guid)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();
            if (best == null) return false;
            track = best.First().bgmSoundEvent;
            return true;
        }

        private static string TrackPath(FMOD.GUID guid)
        {
            try
            {
                if (RuntimeManager.StudioSystem.lookupPath(guid, out string path) == FMOD.RESULT.OK && !string.IsNullOrEmpty(path)) return path;
            }
            catch (Exception)
            {
            }
            return guid.ToString();
        }

        private static string MusicRegionName(string prefix)
        {
            string key = prefix == TempleMusicRegion ? "Stage_QTemple_Name" : MusicRegions.FirstOrDefault(r => r.prefix == prefix).nameKey;
            if (key == null) return prefix;
            try
            {
                return KeywordDatabase.Convert(new LocalizedString(key).ToString(), useColor: false, useSprite: false).Trim();
            }
            catch (Exception)
            {
                return prefix;
            }
        }

        /// <summary>可選的區域：找得到曲子、而且不是神殿那首。</summary>
        private static List<(string prefix, EventReference track)> AvailableMusicRegions()
        {
            bool hasTemple = TryRegionTrack(TempleMusicRegion, out EventReference temple);
            var list = new List<(string, EventReference)>();
            foreach (var (prefix, _) in MusicRegions)
            {
                if (TryRegionTrack(prefix, out EventReference track) && !(hasTemple && track.Guid.Equals(temple.Guid)))
                {
                    list.Add((prefix, track));
                }
            }
            return list;
        }

        private static void LogMusicTracks()
        {
            if (musicTracksLogged) return;
            musicTracksLogged = true;
            try
            {
                Plugin.Log.LogInfo(TryRegionTrack(TempleMusicRegion, out EventReference temple)
                    ? $"[TowerMusic] temple track: {TrackPath(temple.Guid)}"
                    : "[TowerMusic] temple track not found (music swap disabled)");
                foreach (var (prefix, _) in MusicRegions)
                {
                    Plugin.Log.LogInfo(TryRegionTrack(prefix, out EventReference track)
                        ? $"[TowerMusic] {prefix}: {TrackPath(track.Guid)}"
                        : $"[TowerMusic] {prefix}: no track found");
                }
                Plugin.Log.LogInfo($"[TowerMusic] current choice: {(string.IsNullOrEmpty(towerMusicRegion.Value) ? "(original)" : towerMusicRegion.Value)}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TowerMusic] track log failed: {e.Message}");
            }
        }

        private static bool LocalPlayerInTower()
        {
            PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
            return player != null && DungeonManager.Instance != null && player.currentFloorGuid != null &&
                   DungeonManager.Instance.generatedFloors.TryGetValue(player.currentFloorGuid, out FloorData floor) &&
                   floor.globalX == TowerMarkerX;
        }

        // 塔裡要播神殿一般曲時，換成選的區域的曲子（原版的「同一首就不重播」用換過的那首比對）
        [HarmonyPatch(typeof(SoundManager), nameof(SoundManager.PlayBGM))]
        [HarmonyPrefix]
        private static void SoundManager_PlayBGM_Prefix(ref EventReference eventRef)
        {
            try
            {
                lastRequestedBgm = eventRef.Guid;
                if (!enabled.Value || towerMusicRegion == null || string.IsNullOrEmpty(towerMusicRegion.Value) || eventRef.IsNull) return;
                if (!TryRegionTrack(TempleMusicRegion, out EventReference temple) || !eventRef.Guid.Equals(temple.Guid)) return;
                if (!LocalPlayerInTower() || !TryRegionTrack(towerMusicRegion.Value, out EventReference chosen)) return;
                eventRef = chosen;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TowerMusic] BGM swap failed: {e.Message}");
            }
        }

        /// <summary>選完馬上生效：現在播的是神殿一般曲（換過或沒換）的話，重新要求一次。</summary>
        private static void ReapplyTempleBgm()
        {
            if (SoundManager.Instance == null || lastRequestedBgm.IsNull) return;
            if (!TryRegionTrack(TempleMusicRegion, out EventReference temple) || !lastRequestedBgm.Equals(temple.Guid)) return;
            SoundManager.Instance.PlayBGM(temple);
        }

        // ── 書堆 ──

        private static void PlaceMusicBooks(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || floor == null || !IsTowerCamp(floor.guid, out _) || floor.transform.Find(MusicBooksObjectName) != null)
                {
                    return;
                }
                LogMusicTracks();
                GameObject books = FindMusicBooksSource();
                if (books == null)
                {
                    Plugin.Log.LogError($"[TowerMusic] book stack source '{MusicBooksSourceProp}' not found");
                    return;
                }
                GameObject lore = FindLoreGlowSource();

                Vector3 position;
                string where;
                if (TryParsePosition(musicBooksPosition, out Vector2 custom))
                {
                    position = floor.transform.position + (Vector3)custom;
                    where = "config";
                }
                else
                {
                    Transform stair = floor.GetComponentsInChildren<DungeonStair>(true).Select(s => s.transform)
                        .Concat(floor.GetComponentsInChildren<DungeonStairCustom>(true).Select(s => s.transform))
                        .FirstOrDefault();
                    position = stair != null ? stair.position + new Vector3(-2.5f, 0f) : floor.transform.position + (Vector3)DefaultBoardPosition;
                    where = stair != null ? $"left of stair '{stair.name}'" : "default (no stair found)";
                }

                GameObject root = new GameObject(MusicBooksObjectName);
                root.SetActive(false);
                root.transform.SetParent(floor.transform, false);
                root.transform.position = position;
                root.layer = lore != null ? lore.layer : books.layer;

                int parts = CopySprites(books, root.transform);

                // 記載的發光和亮點（WavingLight2D 所在物件的上一層，例如 BodyWrapper）
                bool glow = false;
                WavingLight2D light = lore != null ? lore.GetComponentsInChildren<WavingLight2D>(true).FirstOrDefault() : null;
                if (light != null)
                {
                    Transform wrapper = light.transform.parent != null && light.transform.parent != lore.transform ? light.transform.parent : light.transform;
                    GameObject copy = UnityEngine.Object.Instantiate(wrapper.gameObject, root.transform);
                    copy.transform.localPosition = wrapper.position - lore.transform.position;
                    copy.SetActive(true);
                    glow = true;
                }

                // 互動：觸發範圍照記載的大小，沒有就給 1.5 格
                BoxCollider2D trigger = root.AddComponent<BoxCollider2D>();
                trigger.isTrigger = true;
                BoxCollider2D loreTrigger = lore != null ? lore.GetComponents<BoxCollider2D>().FirstOrDefault(c => c.isTrigger) : null;
                trigger.size = loreTrigger != null ? loreTrigger.size : new Vector2(1.5f, 1.5f);
                trigger.offset = loreTrigger != null ? loreTrigger.offset : Vector2.zero;
                Interactable interactable = root.AddComponent<Interactable>();
                interactable.applyCustomHeight = true;
                interactable.customHeight = 1.2f;
                interactable.InteractionString += () => Text("翻閱書堆", "翻阅书堆", "Browse the books");
                interactable.OnInteraction += OpenMusicBooksMenu;
                root.SetActive(true);

                Plugin.Log.LogInfo($"[TowerMusic] book stack placed at local {position - floor.transform.position} ({where}), " +
                                   $"{parts} sprite(s) from {books.name}, glow {(glow ? $"from {lore.name}" : "none")}, trigger {trigger.size}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TowerMusic] place book stack failed: {e}");
            }
        }

        /// <summary>
        /// 複製 prefab 裡看得到的圖（每個啟用中的 SpriteRenderer）到新物件，位置照原本的相對位置。
        /// 跳過被關掉的和打壞時才出現的碎片。
        /// </summary>
        private static int CopySprites(GameObject source, Transform target)
        {
            int count = 0;
            Vector3 origin = source.transform.position;
            foreach (SpriteRenderer src in source.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (src == null || src.sprite == null || !src.enabled) continue;
                bool visible = true;
                for (Transform t = src.transform; t != null && t != source.transform; t = t.parent)
                {
                    if (!t.gameObject.activeSelf || t.GetComponent<Unit_LibraryLivingStatue_Fragment>() != null)
                    {
                        visible = false;
                        break;
                    }
                }
                if (!visible) continue;
                GameObject part = new GameObject(src.gameObject.name);
                part.layer = src.gameObject.layer;
                part.transform.SetParent(target, false);
                part.transform.localPosition = src.transform.position - origin;
                part.transform.localRotation = src.transform.rotation;
                part.transform.localScale = src.transform.lossyScale;
                SpriteRenderer sr = part.AddComponent<SpriteRenderer>();
                sr.sprite = src.sprite;
                sr.sharedMaterial = src.sharedMaterial;
                sr.color = src.color;
                sr.flipX = src.flipX;
                sr.flipY = src.flipY;
                sr.sortingLayerID = src.sortingLayerID;
                sr.sortingOrder = src.sortingOrder;
                sr.spriteSortPoint = src.spriteSortPoint;
                count++;
                Plugin.Log.LogInfo($"[TowerMusic]   sprite {src.sprite.name} ({src.bounds.size.x:0.##}x{src.bounds.size.y:0.##}) at {(Vector2)part.transform.localPosition}");
            }
            return count;
        }

        /// <summary>書堆 prefab：先找樓層 prefab 裡生成它的 BreakablePropSpawner，再找記憶體裡的 prefab。</summary>
        private static GameObject FindMusicBooksSource()
        {
            if (RaceDatabase.floorGeneratorDictionary != null)
            {
                GameObject found = RaceDatabase.floorGeneratorDictionary.Values
                    .Where(p => p != null)
                    .SelectMany(p => p.GetComponentsInChildren<BreakablePropSpawner>(true))
                    .Select(s => s != null ? s.breakablePropPrefab : null)
                    .FirstOrDefault(g => g != null && g.name == MusicBooksSourceProp);
                if (found != null) return found;
            }
            BreakableProp loaded = PrefabCatalog.Loaded<BreakableProp>()
                .FirstOrDefault(b => b != null && !b.gameObject.scene.IsValid() && b.gameObject.name == MusicBooksSourceProp);
            return loaded != null ? loaded.gameObject : null;
        }

        /// <summary>記載（Lore_*）prefab：有發光的那種。優先用荒地那本，找不到就任何一本。</summary>
        private static GameObject FindLoreGlowSource()
        {
            IEnumerable<DialogProp> candidates = PrefabCatalog.Loaded<DialogProp>()
                .Where(d => d != null && !d.gameObject.scene.IsValid());
            if (RaceDatabase.floorGeneratorDictionary != null)
            {
                candidates = candidates.Concat(RaceDatabase.floorGeneratorDictionary.Values
                    .Where(p => p != null)
                    .SelectMany(p => p.GetComponentsInChildren<DialogProp>(true)));
            }
            List<GameObject> lores = candidates
                .Select(d => d.gameObject)
                .Where(g => g.name.StartsWith("Lore_", StringComparison.Ordinal) && g.GetComponentInChildren<WavingLight2D>(true) != null)
                .ToList();
            return lores.FirstOrDefault(g => g.name.Replace("(Clone)", "") == MusicGlowSourceLore) ?? lores.FirstOrDefault();
        }

        // ── 選單 ──

        private static void OpenMusicBooksMenu(GameObject actor)
        {
            try
            {
                if (actor == null || GameCamera.Instance == null || GameCamera.Instance.Observer == null ||
                    GameCamera.Instance.Observer.gameObject != actor)
                {
                    return;   // 只回應本地玩家
                }
                UI_ConversationChoicePanel panel = UIManager.Instance.GetElement<UI_ConversationChoicePanel>();
                if (panel == null || panel.IsOpened) return;

                string current = towerMusicRegion.Value;
                var ids = new List<string>();
                var choices = new List<ConversationChoice>();
                void Add(string id, string text)
                {
                    ids.Add(id);
                    choices.Add(new ConversationChoice(new LocalizedString(""), true, null, () => text));
                }
                // 選單要短（太長會超出畫面）：神殿那本 = 原本的音樂，沒有「離開」（ESC／取消鍵可以關）
                void AddBook(string id, string name)
                {
                    Add(id, Text($"《{name}》的記載", $"《{name}》的记载", $"Chronicle of {name}"));
                }
                AddBook("", MusicRegionName(TempleMusicRegion));
                foreach (var (prefix, _) in AvailableMusicRegions())
                {
                    AddBook(prefix, MusicRegionName(prefix));
                }

                panel.SetChoices(choices, idx =>
                {
                    if (idx >= 0 && idx < ids.Count && ids[idx] != null) ChooseTowerMusic(ids[idx]);
                });
                // 沒有「離開」：暫時讓 ESC／取消鍵能關（原版這個面板不給 ESC 關，關掉時還原，見 OnClosed）
                if (!panel.canCloseControlWithESC)
                {
                    musicMenuEscOverride = true;
                    panel.canCloseControlWithESC = true;
                }
                panel.Open();
                panel.transform.position = actor.transform.position;
                Plugin.Log.LogInfo($"[TowerMusic] menu opened ({choices.Count} choices), ESC {(musicMenuEscOverride ? "enabled by mod" : "already allowed")}, " +
                                   $"in control stack: {UIManager.Instance.CurrentControlStack != null && UIManager.Instance.CurrentControlStack.Contains(panel)}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TowerMusic] open menu failed: {e}");
            }
        }

        // 書堆選單關掉時（選了或按 ESC），把面板的 ESC 設定還原，原版其他對話照舊
        [HarmonyPatch(typeof(UI_ConversationChoicePanel), nameof(UI_ConversationChoicePanel.OnClosed))]
        [HarmonyPostfix]
        private static void UI_ConversationChoicePanel_OnClosed_Postfix(UI_ConversationChoicePanel __instance)
        {
            if (!musicMenuEscOverride) return;
            musicMenuEscOverride = false;
            __instance.canCloseControlWithESC = false;
        }

        private static void ChooseTowerMusic(string prefix)
        {
            try
            {
                towerMusicRegion.Value = prefix;
                Plugin.Log.LogInfo($"[TowerMusic] choice set to {(string.IsNullOrEmpty(prefix) ? "(original)" : prefix)}");
                string name = MusicRegionName(string.IsNullOrEmpty(prefix) ? TempleMusicRegion : prefix);
                ShowMessage(Text($"你想起了你在{name}經歷的故事", $"你想起了你在{name}经历的故事", $"You recall the story of your time in {name}."));
                ReapplyTempleBgm();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TowerMusic] choose failed: {e}");
            }
        }
    }
}
