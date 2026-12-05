using System.Collections.Generic;
using System.Linq;
using SephiriaCurseTower.Board;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 看板獎勵：整局共用一副牌（規則在 Board/RewardDeck.cs，這裡只接存檔、log、遊戲條件） ----------
        //
        // 進塔第一次建看板時，照「剩幾塊看板 × 每塊 6 格」準備整局的牌，平均分給這局能出現的獎勵種類
        // （石板、附魔要有人能用石板；骰子要有人能重擲；商人要開著商人和獎勵房。這些都是局外解鎖或設定，開局就決定）。
        // 鐵砧（有人武器還能強化）、藍寶石箱（設定開著、這局還沒拿過，一半機率）佔格子並蓋牌，見 RewardDeck.DealBoard。
        // 每種剩幾張、上一塊發了哪些，存在這一局的存檔（只有房主建看板）。

        private const string RewardDeckKey = "TempleTower_RewardDeck";
        private const string RewardDeckLastKey = "TempleTower_RewardDeckLast";

        private static int UnityRandomIndex(int n) => UnityEngine.Random.Range(0, n);

        /// <summary>讀這一局的牌堆；還沒有就照現在的條件建一副新的。</summary>
        private static RewardDeck LoadRewardDeck(bool tabletAvailable, bool diceAvailable, bool merchantAvailable)
        {
            RewardDeck deck = RewardDeck.Parse(SaveManager.CurrentRun?.GetString(RewardDeckKey, ""),
                                               SaveManager.CurrentRun?.GetString(RewardDeckLastKey, ""));
            if (deck != null)
            {
                return deck;
            }

            IEnumerable<EFloorMainEventType> types = RewardPool.Where(r =>
                r != EFloorMainEventType.Anvil &&      // 鐵砧不進牌堆：有人能強化就每塊保留一格，蓋掉一張牌
                r != EFloorMainEventType.Sapphire &&   // 藍寶石箱一局一次，不進牌堆
                (r != EFloorMainEventType.Dice || diceAvailable) &&
                (!IsTabletReward(r) || tabletAvailable) &&
                (r != EFloorMainEventType.Merchant || merchantAvailable));
            int boards = System.Math.Max(1, BoardRoundsLeft(TowerRound()));
            int total = boards * BoardSize;
            deck = RewardDeck.Build(types, total, UnityRandomIndex);
            Plugin.Log.LogInfo($"[TempleTower] reward deck built: {boards} board(s) x {BoardSize} = {total} card(s), {deck.Describe()}");
            return deck;
        }

        /// <summary>
        /// 發一塊看板的主要獎勵（共 slots 格）：reserved 是要直接放進去的（鐵砧、藍寶石箱），其餘從整局的牌堆抽。
        /// 回傳的順序是隨機的。
        /// </summary>
        private static List<EFloorMainEventType> DealBoardRewards(int slots, List<EFloorMainEventType> reserved,
            bool tabletAvailable, bool diceAvailable, bool merchantAvailable)
        {
            RewardDeck deck = LoadRewardDeck(tabletAvailable, diceAvailable, merchantAvailable);
            // 條件在建牌之後變了（例如中途改了設定），用不了的牌先留著，不發
            bool Usable(EFloorMainEventType r) =>
                (r != EFloorMainEventType.Dice || diceAvailable) &&
                (!IsTabletReward(r) || tabletAvailable) &&
                (r != EFloorMainEventType.Merchant || merchantAvailable);

            RewardDeck.Deal deal = deck.DealBoard(slots, reserved, Usable, UnityRandomIndex);
            SaveManager.CurrentRun?.SetString(RewardDeckKey, deck.SaveCounts());
            SaveManager.CurrentRun?.SetString(RewardDeckLastKey, deck.SaveLastBoard());

            if (deal.ToppedUp)
            {
                Plugin.Log.LogInfo("[TempleTower] reward deck ran short, topped up one card of each usable type");
            }
            string prioritized = deal.Prioritized == null ? "-" : string.Join(" ", deal.Prioritized);
            string covered = deal.Covered.Count > 0 ? $" ({string.Join(" ", deal.Covered)})" : "";
            Plugin.Log.LogInfo($"[TempleTower] reward deck dealt {deal.Drawn} card(s) (missed last board first: {prioritized}), " +
                               $"covered {deal.Covered.Count}{covered}; left: {deck.Describe()}");
            return deal.Rewards;
        }
    }
}
