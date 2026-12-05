using System;
using System.Collections.Generic;
using System.Linq;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 分類先骰的神器抽選（設計見 docs/category-draw.md）。每一格：
    ///   1. 骰分類：每個分類、「無分類」各一支籤，基準一樣大。分類的籤 = 原版 GetCurrentCategoryItemDropWeight
    ///      （果串、胡蘿蔔連擊都照原版，負兩顆 = 0 = BANNED）；無分類固定是基準值。這次沒有候選的籤不參加。
    ///      多標籤神器（羈絆、靈魂粉末等）放進它每一個分類的籤：兩個標籤就有兩條路會抽到（同一格、同一顆水晶裡還是只算一件）。
    ///   2. 骰稀有度：用掉落來源原本的稀有度擲法；這個籤沒有那個稀有度就在這一格重擲（分類不動）。
    ///   3. 抽單件：在「籤 × 稀有度」裡用候選原本的權重（原版 GetItemDropWeight）加權抽。
    ///      單分類神器的分類項都一樣會抵銷，剩下的是單件層級（額外傷害、魔導書加成）；多標籤神器照原版的羈絆規則
    ///      （兩邊都啟動時權重大，只有一邊時 1 + 果串；任一邊負果串原版就排除）。
    /// 亂數只用呼叫端給的 rand（掉落的種子），籤依名稱排序：同種子、同狀態就是同結果（重進遊戲一樣）。
    /// 呼叫端負責篩選候選（跟原版一樣），這裡只決定抽哪一件。
    /// </summary>
    internal static class CategoryDraw
    {
        internal const string NoCategory = "(none)";
        private const int MaxRarityRerolls = 1000;

        /// <summary>這件神器在哪幾支籤：資料上的每個分類各一支（多標籤就有好幾支）；沒有分類 → 無分類。</summary>
        internal static IEnumerable<string> TicketsOf(ItemEntity item)
        {
            List<string> cats = item.categories;
            if (cats == null || cats.Count == 0) return new[] { NoCategory };
            return cats.Where(c => !string.IsNullOrEmpty(c)).Distinct();
        }

        internal static bool InTicket(ItemEntity item, string ticket) => TicketsOf(item).Contains(ticket);

        /// <summary>資料上有兩個以上分類（羈絆、靈魂粉末等）。</summary>
        internal static bool IsMultiTag(ItemEntity item) => item.categories != null && item.categories.Distinct().Count() >= 2;

        internal static int BaseWeight()
        {
            int w = KeywordDatabase.GetConstValue("defaultItemDropWeight");
            return w > 0 ? w : 4;
        }

        /// <summary>籤的大小：分類照原版（基準 + 果串×2 + 胡蘿蔔連擊，負果串時連擊歸零），無分類 = 基準。≤ 0 表示禁掉。</summary>
        internal static int TicketWeight(GridInventory inventory, string ticket)
        {
            if (ticket == NoCategory) return BaseWeight();
            return inventory.GetCurrentCategoryItemDropWeight(ticket, 0, bondBonus: false, allBondCategoryAcquired: false, addDefaultWeight: true);
        }

        /// <summary>候選依籤分組（籤名排序），每支籤附上大小；禁掉的籤不列。</summary>
        internal static List<KeyValuePair<string, int>> Tickets(IEnumerable<WeightedItem> candidates, GridInventory inventory)
        {
            return candidates.SelectMany(w => TicketsOf(w.item)).Distinct()
                .OrderBy(t => t, StringComparer.Ordinal)
                .Select(t => new KeyValuePair<string, int>(t, TicketWeight(inventory, t)))
                .Where(t => t.Value > 0)
                .ToList();
        }

        /// <summary>
        /// 抽一件。rollRarity 是來源原本的稀有度擲法（要用同一個 rand）。抽不出來（全部禁掉、重擲超過上限）回傳 false，
        /// 呼叫端那一格改走原版。
        /// </summary>
        internal static bool TryDraw(System.Random rand, List<WeightedItem> candidates, GridInventory inventory,
            Func<EItemRarity> rollRarity, out WeightedItem picked, out string ticket)
        {
            picked = default;
            ticket = null;
            if (inventory == null || candidates.Count == 0) return false;

            List<KeyValuePair<string, int>> tickets = Tickets(candidates, inventory);
            int total = tickets.Sum(t => t.Value);
            if (total <= 0) return false;
            int roll = rand.Next(1, total + 1);
            foreach (KeyValuePair<string, int> t in tickets)
            {
                roll -= t.Value;
                if (roll <= 0)
                {
                    ticket = t.Key;
                    break;
                }
            }
            if (ticket == null) ticket = tickets[tickets.Count - 1].Key;

            string chosen = ticket;
            List<WeightedItem> inTicket = candidates.Where(w => InTicket(w.item, chosen)).ToList();
            for (int tries = 0; tries < MaxRarityRerolls; tries++)
            {
                EItemRarity rarity = rollRarity();
                List<WeightedItem> pool = inTicket.Where(w => w.item.rarity == rarity).ToList();
                if (pool.Count == 0) continue;   // 這個籤沒有這個稀有度：這一格重擲稀有度
                int sum = pool.Sum(w => w.weight);
                int pick = rand.Next(1, sum + 1);
                foreach (WeightedItem w in pool)
                {
                    pick -= w.weight;
                    if (pick <= 0)
                    {
                        picked = w;
                        return true;
                    }
                }
                picked = pool[pool.Count - 1];
                return true;
            }
            return false;
        }

        // ---------- 比較用：精確機率（不抽，只算）----------

        /// <summary>用另一個亂數取樣稀有度擲法，得到各稀有度的機率（不動掉落本身的亂數）。</summary>
        internal static Dictionary<EItemRarity, double> SampleRarityOdds(Func<System.Random, EItemRarity> dice, int samples = 4000)
        {
            var rand = new System.Random(20261129);
            var counts = new Dictionary<EItemRarity, int>();
            for (int i = 0; i < samples; i++)
            {
                EItemRarity r = dice(rand);
                counts[r] = counts.TryGetValue(r, out int c) ? c + 1 : 1;
            }
            return counts.ToDictionary(k => k.Key, k => (double)k.Value / samples);
        }

        /// <summary>
        /// 在一群候選裡「擲稀有度（沒有的重擲）→ 那個稀有度裡按權重抽」，抽到符合 match 的機率。
        /// </summary>
        private static double ChanceInPool(List<WeightedItem> pool, Dictionary<EItemRarity, double> rarityOdds, Func<ItemEntity, bool> match)
        {
            var present = pool.Select(w => w.item.rarity).Distinct().ToList();
            double norm = present.Sum(r => rarityOdds.TryGetValue(r, out double p) ? p : 0);
            if (norm <= 0) return 0;
            double chance = 0;
            foreach (EItemRarity r in present)
            {
                double pr = (rarityOdds.TryGetValue(r, out double p) ? p : 0) / norm;
                List<WeightedItem> inRarity = pool.Where(w => w.item.rarity == r).ToList();
                double total = inRarity.Sum(w => (double)w.weight);
                if (total <= 0) continue;
                chance += pr * inRarity.Where(w => match(w.item)).Sum(w => (double)w.weight) / total;
            }
            return chance;
        }

        /// <summary>一格抽到符合 match 的機率：原版（全部候選一起擲稀有度）。</summary>
        internal static double VanillaSlotChance(List<WeightedItem> candidates, Dictionary<EItemRarity, double> rarityOdds, Func<ItemEntity, bool> match)
            => ChanceInPool(candidates, rarityOdds, match);

        /// <summary>一格抽到符合 match 的機率：分類先骰（籤 → 籤內擲稀有度 → 權重）。</summary>
        internal static double CategorySlotChance(List<WeightedItem> candidates, GridInventory inventory, Dictionary<EItemRarity, double> rarityOdds, Func<ItemEntity, bool> match)
        {
            List<KeyValuePair<string, int>> tickets = Tickets(candidates, inventory);
            double total = tickets.Sum(t => (double)t.Value);
            if (total <= 0) return 0;
            double chance = 0;
            foreach (KeyValuePair<string, int> t in tickets)
            {
                List<WeightedItem> inTicket = candidates.Where(w => InTicket(w.item, t.Key)).ToList();
                chance += t.Value / total * ChanceInPool(inTicket, rarityOdds, match);
            }
            return chance;
        }

        /// <summary>log 用：籤的大小和佔比，例如 "EMBER 4 (9.1%), GLACIER 10 (22.7%), ..."。</summary>
        internal static string DescribeTickets(List<KeyValuePair<string, int>> tickets)
        {
            int total = tickets.Sum(t => t.Value);
            if (total <= 0) return "(none)";
            return string.Join(", ", tickets.Select(t => $"{t.Key} {t.Value} ({100.0 * t.Value / total:0.#}%)"));
        }
    }
}
