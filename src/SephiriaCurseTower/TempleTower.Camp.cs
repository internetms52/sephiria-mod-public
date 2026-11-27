using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 營地：經驗商店、背包商店 ----------

        private static readonly HashSet<int> campShopsPlaced = new HashSet<int>();

        private const string ExpShopUsedPrefix = "TempleTower_ExpShopUsed_";        // + campGuid：這座塔買了幾次經驗
        private const string InventoryShopBoughtPrefix = "TempleTower_InvShopBought_"; // + campGuid：這座塔買過背包了

        /// <summary>
        /// 在營地生成原版的經驗商店（ExpShop）和背包商店（InventoryShop）。
        /// 出不出現：每座塔各擲一次（用營地的種子，回營地重建時結果不變），機率照原版 30%（可調）。
        /// 營地每次回來都是新建的，所以購買次數記在存檔裡（每座塔：經驗 3 次、背包 1 次），不會重建就重置。
        /// </summary>
        private static void PlaceCampShops(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !campShops.Value || !NetworkServer.active || !IsTowerCamp(floor.guid, out FloorData campData) ||
                    !campShopsPlaced.Add(floor.GetInstanceID()))
                {
                    return;
                }
                var roll = new System.Random(campData.seed ^ 0x5EED);
                bool expAppears = roll.NextDouble() * 100 < expShopChance.Value;
                bool invAppears = roll.NextDouble() * 100 < inventoryShopChance.Value;
                int expUsed = SaveManager.CurrentRun?.GetInt(ExpShopUsedPrefix + floor.guid, 0) ?? 0;
                bool invBought = SaveManager.CurrentRun?.GetInt(InventoryShopBoughtPrefix + floor.guid, 0) > 0;
                Plugin.Log.LogInfo($"[TempleTower] camp shops roll: exp {expAppears} (used {expUsed}), inventory {invAppears} (bought {invBought})");
                Transform merchant = floor.GetComponentsInChildren<Transform>(true)
                    .FirstOrDefault(t => t.name.StartsWith("MerchantSpawner"));
                Vector3 anchor = merchant != null ? merchant.position : floor.transform.position + (Vector3)DefaultBoardPosition;
                Vector3 expPos = TryParsePosition(expShopPosition, out Vector2 e) ? floor.transform.position + (Vector3)e : anchor + new Vector3(-2.5f, 0f);
                Vector3 invPos = TryParsePosition(inventoryShopPosition, out Vector2 i) ? floor.transform.position + (Vector3)i : anchor + new Vector3(2.5f, 0f);

                GameObject exp = null;
                ExpShop expPrefab = expAppears ? FindShopPrefab<ExpShop>() : null;
                if (expPrefab != null && expUsed < expPrefab.shopUseCount)
                {
                    exp = SpawnShopProp<ExpShop>(floor, expPos);
                    if (exp != null)
                    {
                        ExpShop shop = exp.GetComponent<ExpShop>();
                        shop.shopUseCount -= expUsed;   // 這座塔已經買過的次數要扣掉
                        Traverse.Create(shop).Field("sendInactivate").SetValue(false);
                    }
                }
                GameObject inv = null;
                if (invAppears && !invBought)
                {
                    inv = SpawnShopProp<InventoryShop>(floor, invPos);
                    if (inv != null)
                    {
                        inv.GetComponent<InventoryShop>().Networkactivated = true;
                    }
                }
                Plugin.Log.LogInfo($"[TempleTower] camp shops: exp {(exp != null ? "ok" : "missing")} at {expPos - floor.transform.position}, " +
                                   $"inventory {(inv != null ? "ok" : "missing")} at {invPos - floor.transform.position} " +
                                   $"(merchant spawner {(merchant != null ? "found" : "not found")})");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[TempleTower] place camp shops failed: {ex}");
            }
        }

        private static T FindShopPrefab<T>() where T : Component
        {
            return PropDatabase.GetAll()
                .Where(p => p != null && p.propPrefab != null)
                .Select(p => p.propPrefab.GetComponent<T>())
                .FirstOrDefault(c => c != null);
        }

        // 經驗商店：伺服器實際賣出時記一次（這座塔）
        [HarmonyPatch(typeof(ExpShop), "ServerCreateExp")]
        [HarmonyPrefix]
        private static void ExpShop_ServerCreateExp_Prefix(ExpShop __instance, PlayerAvatar player, out bool __state)
        {
            __state = false;
            try
            {
                var players = Traverse.Create(__instance).Field("players").GetValue<SyncDictionary<PlayerAvatar, int>>();
                __state = player != null && !(players != null && players.ContainsKey(player) && players[player] == 0);
            }
            catch (Exception) { }
        }

        [HarmonyPatch(typeof(ExpShop), "ServerCreateExp")]
        [HarmonyPostfix]
        private static void ExpShop_ServerCreateExp_Postfix(ExpShop __instance, PlayerAvatar player, bool __state)
        {
            try
            {
                if (!__state || player == null || SaveManager.CurrentRun == null || !IsTowerCamp(player.currentFloorGuid, out _))
                {
                    return;
                }
                string key = ExpShopUsedPrefix + player.currentFloorGuid;
                SaveManager.CurrentRun.SetInt(key, SaveManager.CurrentRun.GetInt(key, 0) + 1);
                Plugin.Log.LogInfo($"[TempleTower] exp shop used: {SaveManager.CurrentRun.GetInt(key, 0)} time(s) this tower");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] exp shop record failed: {e}");
            }
        }

        // 背包商店：買下時會加「INVENTORY_SLOT/n」狀態（伺服器端執行），在營地發生就記這座塔已經買過
        [HarmonyPatch(typeof(UnitAvatar), "UserCode_CmdAddOrphanedStatusInstance__String")]
        [HarmonyPostfix]
        private static void UnitAvatar_AddOrphanedStatus_Postfix(UnitAvatar __instance, string status)
        {
            try
            {
                if (status == null || !status.StartsWith("INVENTORY_SLOT/") || !(__instance is PlayerAvatar player) ||
                    SaveManager.CurrentRun == null || !IsTowerCamp(player.currentFloorGuid, out _))
                {
                    return;
                }
                SaveManager.CurrentRun.SetInt(InventoryShopBoughtPrefix + player.currentFloorGuid, 1);
                Plugin.Log.LogInfo("[TempleTower] inventory shop bought this tower");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] inventory shop record failed: {e}");
            }
        }

        private static GameObject SpawnShopProp<T>(FloorGenerator floor, Vector3 position) where T : Component
        {
            PropEntity prop = PropDatabase.GetAll().FirstOrDefault(p => p != null && p.propPrefab != null && p.propPrefab.GetComponent<T>() != null);
            if (prop == null)
            {
                Plugin.Log.LogWarning($"[TempleTower] no prop with {typeof(T).Name} in PropDatabase");
                return null;
            }
            Plugin.Log.LogInfo($"[TempleTower] spawning {typeof(T).Name} from prop {prop.id}");
            return floor.CreateProp(UnityEngine.Random.Range(1, int.MaxValue), prop, position, Vector3.one, null, null);
        }
    }
}

namespace SephiriaCurseTower
{
    /// <summary>
    /// 從事件走樓梯回營地時，營地商人的貨刷新。
    /// 營地每次回來都用同一份樓層資料重建，商人的貨由生成器的 RandomID 決定，所以每次都一樣。
    /// 這裡每回營地一次就把次數記進存檔（每座塔分開），營地重建時把 NPC 生成器的 RandomID 依次數換掉。
    /// 只換 NPC（商人）的種子，看板、經驗商店、背包商店不受影響。
    /// </summary>
    internal static partial class TempleTower
    {
        private const string MerchantRefreshPrefix = "TempleTower_MerchantRefresh_";   // + campGuid：回營地幾次
        private static ConfigEntry<bool> campMerchantRefresh;

        private static void BindMerchantRefreshConfig(ConfigFile config)
        {
            campMerchantRefresh = config.Bind("TempleTower", "CampMerchantRefresh", true,
                "從事件走樓梯回營地時，營地商人的貨刷新。false = 一座塔只有一批貨。");
        }

        private static void BumpMerchantRefresh(string campGuid)
        {
            if (campMerchantRefresh == null || !campMerchantRefresh.Value || SaveManager.CurrentRun == null || campGuid == null) return;
            string key = MerchantRefreshPrefix + campGuid;
            SaveManager.CurrentRun.SetInt(key, SaveManager.CurrentRun.GetInt(key, 0) + 1);
            Plugin.Log.LogInfo($"[TempleTower] camp merchant refresh #{SaveManager.CurrentRun.GetInt(key, 0)}");
        }

        // 商人的貨是在 UnitAI_NewBasic.SetSocialID 裡用商人自己的 RandomID 擲出來的（不管是哪個生成器生的）。
        // 由 MerchantSetup 在擲貨前呼叫（商人生成的所有處理都集中在 MerchantSetup）。
        // 所以在那之前，營地裡的商人（merchant 不是 None）依回營地次數把 RandomID 換掉。
        internal static void ReseedCampMerchant(UnitAI_NewBasic __instance, EProceduralMerchantType merchant)
        {
            try
            {
                if (merchant == EProceduralMerchantType.None || !enabled.Value || campMerchantRefresh == null || !campMerchantRefresh.Value ||
                    SaveManager.CurrentRun == null || !NetworkServer.active || __instance.Avatar == null)
                {
                    return;
                }
                FloorGenerator floor = FindFloorOf(__instance);
                if (floor == null || floor.guid == null || !IsTowerCamp(floor.guid, out _)) return;
                int count = SaveManager.CurrentRun.GetInt(MerchantRefreshPrefix + floor.guid, 0);
                if (count <= 0) return;
                int seed = new System.Random(unchecked(__instance.Avatar.RandomID + count * 7919)).Next();
                __instance.Avatar.SetRandomID(seed);
                // 營地保留著，金庫是舊的那個：原版只會把新貨「加進」金庫，所以先清空舊貨（含玩家賣給他的東西）
                Safe safe = Safe.Find(__instance.transform.position);
                GridInventory inventory = safe != null ? safe.Inventory : null;
                if (inventory != null)
                {
                    int removed = 0;
                    foreach (KeyValuePair<ItemPosition, NewItemOwnInstance> pair in inventory.inventoryMatrix.ToList())
                    {
                        if (pair.Value == null || pair.Value.Quantity <= 0) continue;
                        inventory.DecreaseItemQuantity(pair.Key.x, pair.Key.y, pair.Value.Quantity);
                        removed++;
                    }
                    Plugin.Log.LogInfo($"[TempleTower] camp merchant safe cleared ({removed} item stack(s))");
                }
                Plugin.Log.LogInfo($"[TempleTower] camp merchant {__instance.Avatar.name} ({merchant}) restocked (refresh #{count})");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] merchant refresh failed: {e}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // 除錯（F8）：印出玩家附近的所有物件（含隱藏的），找被擋住的區域有沒有隱藏內容
        private static void DumpObjectsNear(FloorGenerator floor, Vector3 center, float radius)
        {
            try
            {
                if (floor == null) return;
                Vector3 origin = floor.transform.position;
                var skip = new HashSet<string> { "Transform", "SortingGroup", "TilemapRenderer", "Tilemap", "RectTransform" };
                int count = 0;
                foreach (Transform t in floor.GetComponentsInChildren<Transform>(true).OrderBy(t => (t.position - center).sqrMagnitude))
                {
                    if (((Vector2)(t.position - center)).magnitude > radius) break;
                    var comps = t.GetComponents<Component>()
                        .Where(c => c != null && !skip.Contains(c.GetType().Name))
                        // 純裝飾通常只有 SpriteRenderer：列出圖片名稱和世界尺寸（寬x高），方便挑物件、比大小
                        .Select(c => c is SpriteRenderer sr ? (sr.sprite != null
                                       ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "Sprite({0}, {1:0.##}x{2:0.##}{3})",
                                           sr.sprite.name, sr.bounds.size.x, sr.bounds.size.y, sr.enabled ? "" : ", off")
                                       : "Sprite(none)")
                                   : c is Collider2D col ? $"{c.GetType().Name}{(col.isTrigger ? "(trigger)" : "")}{(col.enabled ? "" : "(off)")}"
                                   : c is LoreActivateTrigger lore && lore.lore != null ? $"LoreActivateTrigger(lore {lore.lore.name}, key {lore.lore.key}, title \"{lore.lore.journalTitle}\", dialogGroup {lore.lore.dialogPropGroupName})"
                                   : c is SequentialDialogProp ? "SequentialDialogProp" : c.GetType().Name)
                        .ToList();
                    if (comps.Count == 0) continue;
                    string path = t.name;
                    for (Transform up = t.parent; up != null && up != floor.transform; up = up.parent) path = up.name + "/" + path;
                    Plugin.Log.LogInfo($"[NearDump]   {(t.gameObject.activeInHierarchy ? "" : "[inactive] ")}{path} @ {(Vector2)(t.position - origin)}: {string.Join(", ", comps)}");
                    if (++count >= 150) { Plugin.Log.LogInfo("[NearDump]   (truncated)"); break; }
                }
                Plugin.Log.LogInfo($"[NearDump] {count} object(s) within {radius} of {(Vector2)(center - origin)} on {floor.name}");
                // 場上所有載入中的樓層：同一個位置有兩張圖的話會疊在一起
                foreach (FloorGenerator other in FloorGenerator.FloorGenerators)
                {
                    if (other == null) continue;
                    string tag = other == floor ? "THIS" : (other.transform.position - origin).sqrMagnitude < 1f ? "SAME POSITION!" : "";
                    TryGetFloorData(other, out FloorData od);
                    Plugin.Log.LogInfo($"[NearDump] loaded floor {other.name} guid {other.guid} at {(Vector2)other.transform.position}" +
                                       $"{(od != null ? $" slot ({od.globalX},{od.globalY})" : "")} {tag}");
                    if (other != floor && (other.transform.position - origin).sqrMagnitude < 1f)
                    {
                        foreach (MonoBehaviour m in other.GetComponentsInChildren<MonoBehaviour>(true))
                        {
                            if (m == null || ((Vector2)(m.transform.position - center)).magnitude > radius) continue;
                            if (!(m is NetworkBehaviour) && !(m is Collider2D)) continue;
                            Plugin.Log.LogInfo($"[NearDump]     overlapping: {PathOf(m.transform)} ({m.GetType().Name}) @ {(Vector2)(m.transform.position - origin)}");
                        }
                    }
                }
                // 網路生成、沒有掛在樓層底下的物件（獎勵、選擇石、清場獎勵、商人…）：場景最上層的物件，近的先列，略過特效
                int loose = 0;
                foreach (GameObject root in floor.gameObject.scene.GetRootGameObjects()
                             .Where(r => r != null && r.GetComponent<SpriteFx>() == null)
                             .OrderBy(r => (r.transform.position - center).sqrMagnitude))
                {
                    if (root == null || root.transform == floor.transform || root.GetComponent<FloorGenerator>() != null) continue;
                    if (((Vector2)(root.transform.position - center)).magnitude > radius) continue;
                    var comps = root.GetComponents<Component>()
                        .Where(c => c != null && !skip.Contains(c.GetType().Name))
                        .Select(c => c.GetType().Name).ToList();
                    string children = string.Join(", ", root.GetComponentsInChildren<MonoBehaviour>(true)
                        .Where(m => m != null && m.gameObject != root).Select(m => m.GetType().Name).Distinct().Take(8));
                    Plugin.Log.LogInfo($"[NearDump]   (loose) {(root.activeInHierarchy ? "" : "[inactive] ")}{root.name} @ {(Vector2)(root.transform.position - origin)}: " +
                                       $"{string.Join(", ", comps)}{(children.Length > 0 ? " | children: " + children : "")}");
                    if (++loose >= 60) break;
                }
                Plugin.Log.LogInfo($"[NearDump] {loose} loose object(s) nearby");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[NearDump] failed: {e}");
            }
        }
    }
}
