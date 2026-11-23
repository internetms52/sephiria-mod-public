using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 營地商人的主打分類輪換（不顯示給玩家）：
    ///   所有「商人抽得到神器」的連擊分類洗成一副牌，每批貨（每次回營地換貨）從牌堆抽 2 個分類，
    ///   原版 4 格神器裡 2 格改成這兩個分類各一個，其他照原版隨機。抽完整副才重洗，一輪內每個分類都會出現。
    /// 不看玩家的 build（跟水果串無關），只是讓商人每批的方向不同。
    /// 牌堆和每批抽到的分類存在這一局的存檔（主機）：讀檔、營地重建時同一批貨的主打分類不變。
    /// 只在主機上擲貨（原版商人擲貨就在主機），貨會同步給客戶端。
    /// </summary>
    [HarmonyPatch]
    internal static partial class TempleTower
    {
        private const string MerchantDeckKey = "TempleTower_MerchantCategoryDeck";        // 牌堆剩下的分類（逗號分隔）
        private const string MerchantDeckRefillKey = "TempleTower_MerchantCategoryRefill"; // 洗過幾副（決定洗牌種子）
        private const string MerchantFeaturedPrefix = "TempleTower_MerchantFeatured_";     // + campGuid_回營地次數：這批的主打分類
        private const int FeaturedCategoryCount = 2;   // 每批主打幾個分類（每個分類一格）
        private static ConfigEntry<bool> merchantRotation;

        // 正在擲貨的營地商人這批的主打分類（擲貨前設、擲完清）
        private static List<string> pendingFeatured;

        private static void BindMerchantRotationConfig(ConfigFile config)
        {
            merchantRotation = config.Bind("TempleTower", "CampMerchantCategoryRotation", true,
                "營地商人每批貨有 2 格神器固定從「這批的主打分類」各出一個（分類輪流，一輪內每個分類都會輪到），其他照原版隨機。不顯示給玩家。");
        }

        /// <summary>擲貨前（MerchantSetup.BeforeStock）：營地商人就決定這批的主打分類。</summary>
        internal static void PrepareCampMerchantFeatured(UnitAI_NewBasic merchant, EProceduralMerchantType type)
        {
            pendingFeatured = null;
            try
            {
                if (!enabled.Value || merchantRotation == null || !merchantRotation.Value || !NetworkServer.active ||
                    SaveManager.CurrentRun == null || type == EProceduralMerchantType.None)
                {
                    return;
                }
                FloorGenerator floor = FindFloorOf(merchant);
                if (floor == null || floor.guid == null || !IsTowerCamp(floor.guid, out _)) return;

                int refresh = SaveManager.CurrentRun.GetInt(MerchantRefreshPrefix + floor.guid, 0);
                string featuredKey = $"{MerchantFeaturedPrefix}{floor.guid}_{refresh}";
                string saved = SaveManager.CurrentRun.GetString(featuredKey, "");
                List<string> featured;
                if (!string.IsNullOrEmpty(saved))
                {
                    featured = saved.Split(',').Where(c => c.Length > 0).ToList();   // 同一批貨（重建營地、讀檔）：沿用
                }
                else
                {
                    featured = DrawFeaturedCategories(FeaturedCategoryCount);
                    SaveManager.CurrentRun.SetString(featuredKey, string.Join(",", featured));
                }
                pendingFeatured = featured;
                Plugin.Log.LogInfo($"[MerchantRotation] camp merchant batch #{refresh}: featured [{string.Join(", ", featured)}]" +
                                   (string.IsNullOrEmpty(saved) ? " (drawn)" : " (reused)") +
                                   $", deck left: {SaveManager.CurrentRun.GetString(MerchantDeckKey, "")}");
            }
            catch (Exception e)
            {
                pendingFeatured = null;
                Plugin.Log.LogError($"[MerchantRotation] prepare failed: {e}");
            }
        }

        /// <summary>擲貨後（MerchantSetup.AfterStock）：清掉。</summary>
        internal static void ClearCampMerchantFeatured() => pendingFeatured = null;

        /// <summary>從牌堆抽 n 個分類；牌堆空了就重洗一副（不跟這次已抽到的重複）。</summary>
        private static List<string> DrawFeaturedCategories(int n)
        {
            List<string> all = MerchantCategories();
            var deck = (SaveManager.CurrentRun.GetString(MerchantDeckKey, "") ?? "").Split(',')
                .Where(c => c.Length > 0 && all.Contains(c)).ToList();   // 解鎖變了：牌堆裡不存在的分類拿掉
            var drawn = new List<string>();
            int guard = 0;
            while (drawn.Count < n && all.Count > drawn.Count && guard++ < 4)
            {
                if (deck.Count == 0)
                {
                    int refill = SaveManager.CurrentRun.GetInt(MerchantDeckRefillKey, 0) + 1;
                    SaveManager.CurrentRun.SetInt(MerchantDeckRefillKey, refill);
                    var rand = new System.Random();   // 洗好的牌堆會存檔，不需要固定種子
                    deck = all.OrderBy(_ => rand.Next()).ToList();
                    Plugin.Log.LogInfo($"[MerchantRotation] deck reshuffled (#{refill}): {string.Join(", ", deck)}");
                }
                while (deck.Count > 0 && drawn.Count < n)
                {
                    string c = deck[0];
                    deck.RemoveAt(0);
                    if (!drawn.Contains(c)) drawn.Add(c);
                }
            }
            SaveManager.CurrentRun.SetString(MerchantDeckKey, string.Join(",", deck));
            return drawn;
        }

        /// <summary>商人抽得到的神器（照原版 AddTradingItemsToList 的條件，各玩家解鎖的聯集，玩家已擁有的排除）。</summary>
        private static List<ItemEntity> MerchantCharmPool()
        {
            var pool = new List<ItemEntity>();
            var seen = new HashSet<int>();
            foreach (PlayerSpawner spawner in PlayerSpawner.MultiplayerList)
            {
                if (spawner == null || spawner.PlayerAvatar == null) continue;
                foreach (int id in spawner.unlockedCharms)
                {
                    if (!seen.Add(id)) continue;
                    ItemEntity item = ItemDatabase.FindItemById(id);
                    if (item == null || item.isExtraDamage || item.isDual || item.cannotBeReward) continue;
                    Charm_Basic charm = item.resourcePrefab != null ? item.resourcePrefab.GetComponent<Charm_Basic>() : null;
                    if (charm == null || charm.isWeaponRelatedCharm || charm.IsAdvanced) continue;
                    if (spawner.PlayerAvatar.Inventory != null && spawner.PlayerAvatar.Inventory.HasItem(item, out _, out _, out _)) continue;
                    pool.Add(item);
                }
            }
            return pool;
        }

        private static List<string> MerchantCategories() =>
            MerchantCharmPool().SelectMany(i => i.categories).Where(c => ItemDatabase.FindItemCategory(c) != null)
                .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();

        // 原版擲貨：營地商人這批有主打分類時，原版少擲 N 格，擲完再補 N 格主打分類的神器
        [HarmonyPatch(typeof(UnitAI_NewBasic), nameof(UnitAI_NewBasic.AddTradingItemsToList))]
        [HarmonyPrefix]
        private static void AddTradingItems_Prefix(ref int charms, out int __state)
        {
            __state = 0;
            if (pendingFeatured == null || pendingFeatured.Count == 0 || charms <= 0) return;
            __state = Math.Min(pendingFeatured.Count, charms);
            charms -= __state;
        }

        [HarmonyPatch(typeof(UnitAI_NewBasic), nameof(UnitAI_NewBasic.AddTradingItemsToList))]
        [HarmonyPostfix]
        private static void AddTradingItems_Postfix(System.Random itemSeed, List<ItemMetadata> targetList, int __state)
        {
            if (__state <= 0 || pendingFeatured == null) return;
            try
            {
                List<ItemEntity> pool = MerchantCharmPool();
                var taken = new HashSet<int>(targetList.Select(m => m.entityID));
                var added = new List<string>();
                for (int i = 0; i < __state; i++)
                {
                    string category = pendingFeatured[i];
                    EItemRarity rarity = ItemDatabase.GetRandomRarity(itemSeed, 0.4f, 0.2f, 0.03f);   // 稀有度照原版擲法
                    List<ItemEntity> inCategory = pool.Where(p => !taken.Contains(p.id) && p.categories.Contains(category)).ToList();
                    List<ItemEntity> candidates = inCategory.Where(p => p.rarity == rarity).ToList();
                    if (candidates.Count == 0) candidates = inCategory;   // 這個稀有度沒有：同分類任何稀有度
                    string note = "";
                    if (candidates.Count == 0)
                    {
                        candidates = pool.Where(p => !taken.Contains(p.id) && p.rarity == rarity).ToList();   // 這個分類沒得抽：照原版
                        note = " (fallback)";
                    }
                    if (candidates.Count == 0) continue;
                    ItemEntity pick = candidates[itemSeed.Next(candidates.Count)];
                    taken.Add(pick.id);
                    targetList.Add(new ItemMetadata(itemSeed.Next(), pick, 1));
                    added.Add($"{category}: '{pick.Name}' {pick.rarity}{note}");
                }
                Plugin.Log.LogInfo($"[MerchantRotation] featured charms: {string.Join(" | ", added)}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[MerchantRotation] featured charms failed: {e}");
            }
        }
    }
}
