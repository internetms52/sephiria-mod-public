using System.Collections.Generic;
using System.Linq;

namespace SephiriaCurseTower.Board
{
    /// <summary>回傳 [0, n) 的亂數。Board 裡的規則不直接用 Unity 的亂數，由呼叫的人給（遊戲裡用 UnityEngine.Random，測試用固定種子）。</summary>
    internal delegate int RandomIndex(int n);

    internal static class BoardRandom
    {
        /// <summary>洗牌（Fisher–Yates），回傳新的 list。</summary>
        public static List<T> Shuffle<T>(IEnumerable<T> source, RandomIndex random)
        {
            List<T> list = source.ToList();
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }
    }
}
