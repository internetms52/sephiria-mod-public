using System;
using System.Collections.Generic;
using System.Linq;

namespace SephiriaCurseTower.Board
{
    /// <summary>看板上的一個詛咒任務：碎片 key、這次加幾層、加完是幾級。</summary>
    internal sealed class CurseOffer
    {
        public string key;
        public int points;
        public int targetLevel;
    }

    /// <summary>一塊看板的任務：詛咒任務 + 幾個一般任務。</summary>
    internal sealed class CursePlan
    {
        public List<CurseOffer> offers = new List<CurseOffer>();
        public int normalCount;

        // 給 log 用：這次怎麼算的
        public int boardsLeft;
        public int openShards;
        public int pointsLeft;
        public int pieces;
    }

    /// <summary>一種還能加的詛咒碎片：key、現在幾級、最高幾級。</summary>
    internal readonly struct OpenCurse
    {
        public readonly string key;
        public readonly int current;
        public readonly int max;

        public OpenCurse(string key, int current, int max)
        {
            this.key = key;
            this.current = current;
            this.max = max;
        }
    }

    /// <summary>
    /// 詛咒任務的分配。只有規則，不碰遊戲資料（碎片清單、剩幾塊看板由呼叫的人給）。
    ///
    /// 把剩下的詛咒層數拆成任務，分給剩下的看板（boardsLeft 塊），這塊看板抽出最多 maxCurseEvents 種不同的詛咒，
    /// 其餘補一般任務到 boardSize 個。每建一塊看板都用「還沒拿到的部分」重算，所以跳過的詛咒會自動回到分配裡。
    ///   份數 = maxClears × B − (maxClears − 1)：每塊最多完成 maxClears 個任務，接滿時最後一塊還剩 1 份；
    ///   接得少時份數跟著縮，低層自動併成高層。
    ///   份數不少於詛咒種類數，也不超過「每種 min(剩餘層數, B)」的總和（同一塊看板不放重複的詛咒）。
    ///   份數優先加給平均每份最大的詛咒，所以每份盡量小；看板優先放份數最多的詛咒，種類才留得到後面。
    /// </summary>
    internal static class CursePlanner
    {
        /// <summary>一種還沒滿的詛咒：還剩幾層（left）、這次拆成幾份（pieces）。</summary>
        private sealed class Pile
        {
            public OpenCurse curse;
            public int left;
            public int pieces = 1;
        }

        public static CursePlan Plan(IEnumerable<OpenCurse> curses, int boardsLeft, int boardSize, int maxClears, int maxCurseEvents,
            RandomIndex random)
        {
            boardsLeft = Math.Max(1, boardsLeft);
            // 先洗牌：下面的排序是穩定的，同分時就是隨機
            List<Pile> open = BoardRandom.Shuffle(curses
                .Select(c => new Pile { curse = c, left = c.max - c.current })
                .Where(x => x.left > 0), random);
            var plan = new CursePlan { boardsLeft = boardsLeft, openShards = open.Count, pointsLeft = open.Sum(x => x.left) };
            if (open.Count == 0)
            {
                plan.normalCount = boardSize;
                return plan;
            }

            int mostPieces = open.Sum(x => Math.Min(x.left, boardsLeft));
            int targetPieces = Math.Min(mostPieces, Math.Max(open.Count, maxClears * boardsLeft - (maxClears - 1)));
            for (int total = open.Count; total < targetPieces; total++)
            {
                open.Where(x => x.pieces < Math.Min(x.left, boardsLeft))
                    .OrderByDescending(x => x.left / (float)x.pieces)
                    .First().pieces++;
            }
            plan.pieces = targetPieces;

            foreach (Pile pile in open.OrderByDescending(x => x.pieces).Take(maxCurseEvents))
            {
                // 從這種詛咒的幾份裡抽一份：份與份的層數最多差 1
                int points = pile.left / pile.pieces + (random(pile.pieces) < pile.left % pile.pieces ? 1 : 0);
                plan.offers.Add(new CurseOffer { key = pile.curse.key, points = points, targetLevel = pile.curse.current + points });
            }
            plan.normalCount = boardSize - plan.offers.Count;
            return plan;
        }
    }
}
