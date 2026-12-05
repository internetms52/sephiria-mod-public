using System;
using System.Collections.Generic;
using System.Linq;

namespace SephiriaCurseTower.Board
{
    /// <summary>
    /// 看板獎勵：整局共用的一副牌。只有規則，不碰存檔、log、Unity（亂數由呼叫的人給），
    /// 存檔用 <see cref="SaveCounts"/> / <see cref="SaveLastBoard"/> 的字串，讀回用 <see cref="Parse"/>。
    ///
    /// 每塊看板（<see cref="DealBoard"/>）：
    ///   1. reserved（鐵砧、藍寶石箱）直接佔格子。
    ///   2. 其餘格子抽牌，同一塊不重複：上一塊沒出現的種類優先，其次剩最多的，都一樣才隨機。
    ///   3. 先抽再蓋：reserved 每佔一格，就從這塊抽到的種類裡蓋掉一張剩最多的。
    /// 這塊沒出現的種類不會被蓋、下一塊又優先，所以任何一種最多只連續缺一塊看板
    /// （例外：reserved 太多，可以抽的格子比上一塊缺的種類少）。
    /// </summary>
    internal sealed class RewardDeck
    {
        /// <summary>一塊看板發了什麼（給 log 用）。</summary>
        internal sealed class Deal
        {
            /// <summary>這塊看板的主要獎勵，含 reserved，順序隨機。</summary>
            public List<EFloorMainEventType> Rewards = new List<EFloorMainEventType>();
            /// <summary>因為上一塊沒出現而優先抽到的種類；第一塊看板是 null。</summary>
            public List<EFloorMainEventType> Prioritized;
            /// <summary>被 reserved 蓋掉的種類。</summary>
            public List<EFloorMainEventType> Covered = new List<EFloorMainEventType>();
            /// <summary>牌不夠，每種能發的補過一張。</summary>
            public bool ToppedUp;
            /// <summary>從牌堆抽的張數（不含 reserved）。</summary>
            public int Drawn;
        }

        private readonly Dictionary<EFloorMainEventType, int> counts;
        private HashSet<EFloorMainEventType> lastBoard;   // null = 還沒發過看板

        private RewardDeck(Dictionary<EFloorMainEventType, int> counts, HashSet<EFloorMainEventType> lastBoard)
        {
            this.counts = counts;
            this.lastBoard = lastBoard;
        }

        /// <summary>新的一副：totalCards 張平均分給 types，除不盡的隨機幾種多一張。</summary>
        public static RewardDeck Build(IEnumerable<EFloorMainEventType> types, int totalCards, RandomIndex random)
        {
            List<EFloorMainEventType> list = types.Distinct().ToList();
            var counts = new Dictionary<EFloorMainEventType, int>();
            if (list.Count == 0) return new RewardDeck(counts, null);
            int each = totalCards / list.Count;
            var extra = new HashSet<EFloorMainEventType>(BoardRandom.Shuffle(list, random).Take(totalCards % list.Count));
            foreach (EFloorMainEventType t in list)
            {
                counts[t] = each + (extra.Contains(t) ? 1 : 0);
            }
            return new RewardDeck(counts, null);
        }

        /// <summary>從存檔字串讀回；沒有存過（或讀不出任何一種）回傳 null。</summary>
        public static RewardDeck Parse(string savedCounts, string savedLastBoard)
        {
            var counts = new Dictionary<EFloorMainEventType, int>();
            foreach (string entry in Split(savedCounts))
            {
                string[] kv = entry.Split(':');
                if (kv.Length == 2 && TryType(kv[0], out EFloorMainEventType type) && int.TryParse(kv[1], out int count))
                {
                    counts[type] = Math.Max(0, count);
                }
            }
            if (counts.Count == 0) return null;

            var last = new HashSet<EFloorMainEventType>();
            foreach (string entry in Split(savedLastBoard))
            {
                if (TryType(entry, out EFloorMainEventType type)) last.Add(type);
            }
            return new RewardDeck(counts, last.Count > 0 ? last : null);
        }

        public string SaveCounts() => string.Join(",", counts.Select(kv => $"{(int)kv.Key}:{kv.Value}"));

        public string SaveLastBoard() => lastBoard == null ? "" : string.Join(",", lastBoard.Select(t => (int)t));

        /// <summary>每種剩幾張，例如「Charm 4, StoneTablet 3」。</summary>
        public string Describe() => string.Join(", ", counts.Select(kv => $"{kv.Key} {kv.Value}"));

        public int TotalCards => counts.Values.Sum();

        public int Remaining(EFloorMainEventType type) => counts.TryGetValue(type, out int n) ? n : 0;

        /// <summary>
        /// 發一塊看板（共 slots 格）。usable：現在能發的種類（條件在建牌之後變了的話，用不了的牌留著不發）。
        /// </summary>
        public Deal DealBoard(int slots, IEnumerable<EFloorMainEventType> reserved, Func<EFloorMainEventType, bool> usable, RandomIndex random)
        {
            var deal = new Deal();
            HashSet<EFloorMainEventType> last = lastBoard;
            bool MissedLast(EFloorMainEventType r) => last != null && !last.Contains(r);

            List<EFloorMainEventType> placed = reserved.Take(Math.Max(0, slots)).ToList();
            var result = new List<EFloorMainEventType>(placed);
            var used = new HashSet<EFloorMainEventType>();
            while (result.Count < slots && counts.Keys.Any(usable))
            {
                EFloorMainEventType? pick = MostRemaining(r => usable(r) && !used.Contains(r), MissedLast, random);
                if (!pick.HasValue)
                {
                    // 牌不夠（超過原本算的看板數，或能發的種類太少）：每種能發的補一張
                    foreach (EFloorMainEventType t in counts.Keys.Where(usable).ToList()) counts[t]++;
                    deal.ToppedUp = true;
                    pick = MostRemaining(r => usable(r) && !used.Contains(r), MissedLast, random);
                }
                // 能發的種類比格子少：只好重複（商人一塊看板最多一個）
                if (!pick.HasValue)
                {
                    pick = MostRemaining(r => usable(r) && r != EFloorMainEventType.Merchant, null, random);
                }
                if (!pick.HasValue) break;
                counts[pick.Value]--;
                used.Add(pick.Value);
                result.Add(pick.Value);
                deal.Drawn++;
            }

            // 先抽再蓋：這塊沒出現的種類不會被蓋。抽到的都沒牌了（最後一塊）就不蓋
            foreach (EFloorMainEventType _ in placed)
            {
                EFloorMainEventType? cover = MostRemaining(used.Contains, null, random);
                if (!cover.HasValue) break;
                counts[cover.Value]--;
                deal.Covered.Add(cover.Value);
            }

            deal.Prioritized = last == null ? null : used.Where(MissedLast).ToList();
            lastBoard = used;
            deal.Rewards = BoardRandom.Shuffle(result, random);
            return deal;
        }

        /// <summary>
        /// 剩最多張的種類（同樣多就隨機）；沒有可以拿的回傳 null。
        /// first 有給、而且有符合的候選時，只從符合的裡面挑。
        /// </summary>
        private EFloorMainEventType? MostRemaining(Func<EFloorMainEventType, bool> ok, Func<EFloorMainEventType, bool> first, RandomIndex random)
        {
            List<EFloorMainEventType> candidates = counts.Where(kv => kv.Value > 0 && ok(kv.Key)).Select(kv => kv.Key).ToList();
            if (candidates.Count == 0) return null;
            if (first != null && candidates.Any(first)) candidates = candidates.Where(first).ToList();
            int most = candidates.Max(t => counts[t]);
            List<EFloorMainEventType> top = candidates.Where(t => counts[t] == most).ToList();
            return top[random(top.Count)];
        }

        private static IEnumerable<string> Split(string s) =>
            (s ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);

        private static bool TryType(string s, out EFloorMainEventType type)
        {
            type = EFloorMainEventType.None;
            if (!int.TryParse(s, out int value) || !Enum.IsDefined(typeof(EFloorMainEventType), value)) return false;
            type = (EFloorMainEventType)value;
            return true;
        }
    }
}
