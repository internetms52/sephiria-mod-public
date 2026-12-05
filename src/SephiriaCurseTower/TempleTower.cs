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
    /// <summary>
    /// 神殿高塔（實驗）：跟鼴鼠基地一樓「不祥的巨大石像」破損版（Statue_Askard_0_Broken）互動，
    /// 進入劇情專用的神殿營地（QTemple_Last）。
    ///
    /// 流程：
    ///   石像 → 營地（QTemple_Last，放一塊第二個城鎮的看板）
    ///        ├ 調查看板 → 6 個事件選 3 個（3 個一般、3 個詛咒）
    ///        │   一般事件：1 份指定獎勵
    ///        │   詛咒事件：2 份隨機獎勵；清場後，這一局永久勾上一個原本沒勾的根之退碎片
    ///        │   選一個 → 神殿戰鬥層（QTemple_Battle1~4）→ 往下的樓梯 → 回營地
    ///        └ 營地往下的樓梯 → 回到石像旁邊，繼續這一局
    ///
    /// - 樓層只在房主（伺服器）端建立；戰鬥層的關卡與難度跟石像那層相同。
    /// - 塔的樓層用 globalX = TowerMarkerX 標記；詛咒內容寫在 FloorData.bossHard
    ///   （只有 Boss 生成器會讀，神殿戰鬥層沒有），FloorData 會同步到所有玩家。
    /// - 詛咒存在這一局的存檔（SaveManager.CurrentRun），讀檔後在根之退重算時再疊回去。
    /// </summary>
    [HarmonyPatch]
    internal static partial class TempleTower
    {
        private const string StatueName = "Statue_Askard_0_Broken";
        private const float ConfirmWindowSeconds = 5f;

        private const string CampFloor = "QTemple_Last";
        // 神殿的第一個王房：一般王戰（Q），沒有劇情演出。最後一座塔預設改用原版的封印克里弗（SealFloor）
        private const string BossFloor = "QTemple_Boss";
        private const string ClearedSaveKeyPrefix = "TempleTower_Cleared_";
        private static readonly string[] BattleFloors = { "QTemple_Battle1", "QTemple_Battle2", "QTemple_Battle3", "QTemple_Battle4" };
        // 有神殿機關（Trap_QTemple）的戰鬥層，抽到「機關的反叛」時用
        private static readonly string[] TrapFloors = { "QTemple_Battle1", "QTemple_Battle2" };
        private const string TrapCurseKey = "TRAPDAMAGE";
        // 小王地圖（神殿中頭目，EnemySpawner 固定出怪）
        private const string MinibossFloor = "QTemple_Miniboss(old)";
        private static readonly string[] MinibossFloors = { MinibossFloor };
        // 各關卡的中頭目（房間配置找不到時用）：關卡名 → AvatarSpawnEntity id
        private static readonly Dictionary<string, string> KnownStageMinibosses = new Dictionary<string, string>
        {
            { "Moleland", "GoatSkeleton" },
        };

        private const int CurseEventCount = 4;   // 一塊看板最多幾個詛咒任務
        private const int MaxClears = 3;

        // 事件獎勵從這些類型抽
        private static readonly EFloorMainEventType[] RewardPool =
        {
            EFloorMainEventType.Charm, EFloorMainEventType.StoneTablet,
            EFloorMainEventType.Enchant, EFloorMainEventType.EXP, EFloorMainEventType.Money,
            // 藍寶石箱（Sapphire）：+3 藍寶石（局外貨幣），一局只能拿一次；BoardSapphire 控制要不要出現。奇蹟來自 FirstMiracleRoom
            // （「奇蹟」獎勵不放，避免奇蹟太多）
            EFloorMainEventType.MaxHP, EFloorMainEventType.Sapphire, EFloorMainEventType.Anvil,
            EFloorMainEventType.Dice,   // 要有玩家能重擲才會放進看板（同原版）
            EFloorMainEventType.Merchant,   // 女巫帽商人或塔茲，只當第二份（獎勵房），一個看板最多一個
            EFloorMainEventType.InventoryStorage,   // 背包：只在看板上抽（抽籤房不抽），跟其他獎勵一樣隨機，不是獨特事件
        };
        private static readonly Vector3 ExtraRewardOffset = new Vector3(2.5f, 0f, 0f);

        // 中途勾上不會生效的碎片（只在開局判定）
        // 偽先鋒（MIBO：中頭目多出強化招式）：高塔每輪都有中頭目，進塔就直接勾上，不放進詛咒抽選
        // 戰鬥姿態（BOSSPATTERN：首領攻擊更凶猛）：每輪的王固定用強化招式，難度才好調，進塔就直接勾上
        private static readonly string[] TowerBaseCurses = { "MIBO", "BOSSPATTERN" };
        // 技術上不能當詛咒的：心之重擔（MINDBURDEN）只在開局判定、中途勾上不生效；偽先鋒、戰鬥姿態進塔就直接勾上。
        // 這三個也不算進掉錢倍率。
        private static readonly HashSet<string> NeverCurses = new HashSet<string> { "MINDBURDEN", "MIBO", "BOSSPATTERN" };
        // 玩家可選的詛咒（CursePool 區段，工作坊版設定頁只放這幾個）：
        // 血之祭典（BLOODFESTIVAL：敵人攻擊時回血）、緊張（HOSTILITY：打王不能喝藥水）太難，預設不抽；
        // 斷絕交流（HARDMERCHANT：商人變貴）預設會抽，不喜歡商店漲價的玩家可以關掉（使用者決定，2026-11-21）。
        // 緊張 + 斷絕交流疊在一起回血管道全斷：兩個都是玩家自己選的，不另外避開。
        internal const string CursePoolSection = "CursePool";
        private static ConfigEntry<bool> poolBloodFestival;
        private static ConfigEntry<bool> poolHostility;
        private static ConfigEntry<bool> poolHardMerchant;

        /// <summary>這個碎片會不會被塔抽成詛咒。</summary>
        private static bool IsInCursePool(string key)
        {
            if (string.IsNullOrEmpty(key) || NeverCurses.Contains(key)) return false;
            switch (key)
            {
                case "BLOODFESTIVAL": return poolBloodFestival == null || poolBloodFestival.Value;
                case "HOSTILITY": return poolHostility == null || poolHostility.Value;
                case "HARDMERCHANT": return poolHardMerchant == null || poolHardMerchant.Value;
                default: return true;
            }
        }
        private const string CurseTag = "TTCURSE";
        private const string CurseSaveKey = "TempleTower_Curses";

        // 看板借用第二個城鎮的場景物件
        private const string BoardSourceFloor = "Grasstown_Chapter6";
        private const string BoardSourceChild = "QuestBoard";
        private const string BoardObjectName = "TempleTower_QuestBoard";
        // 營地內的相對座標：出口上方平台、雕像旁邊（在遊戲裡用 F8 量的）
        private static readonly Vector2 DefaultBoardPosition = new Vector2(9.9f, 13.81f);
        private static ConfigEntry<string> boardPosition;
        private static ConfigEntry<bool> stairLightCamp;
        private static ConfigEntry<bool> stairLightNext;
        private static ConfigEntry<bool> stairLightLeave;
        private static ConfigEntry<bool> removeAllies;
        private static ConfigEntry<int> rootDoorSortBoost;
        private static ConfigEntry<int> totalRounds;
        private static ConfigEntry<bool> finalSealBoss;
        private static ConfigEntry<bool> chainAbyssBoss;
        private static ConfigEntry<string> bossFloorOrder;
        private static ConfigEntry<string> bossFloorOverride;
        private static ConfigEntry<string> preferBossFloor;
        private static ConfigEntry<bool> stairPortalCamp;
        private static ConfigEntry<bool> stairPortalNext;
        private static ConfigEntry<int> minibossHpPercent;
        private static ConfigEntry<int> minibossDamagePercent;

        // 塔樓層的標記（樓層實體座標 = global × 500，放在一般樓層用不到的位置）
        internal const int TowerMarkerX = -40;

        private static ConfigEntry<bool> enabled;
        private static float lastPromptTime = -100f;

        private class TowerVisit
        {
            public string originGuid;
            public Vector3 returnPosition;
            public bool isCamp;
            public string campGuid;   // 戰鬥層：回哪個營地
            public bool isBoss;       // 王房：打完從入口樓梯回石像
            public string nextGuid;   // 兩層的事件：第一層的出口先到第二層
            public string prevGuid;   // 兩層的事件：第二層的入口樓梯回第一層
            public Vector3 prevPosition;  // 回第一層時站的位置（第一層出口旁）
        }

        // 塔樓層 guid → 回程資訊（只在房主端）
        private static readonly Dictionary<string, TowerVisit> visits = new Dictionary<string, TowerVisit>();
        // 已經補過第二份獎勵的樓層實體（每個玩家各自記）
        private static readonly HashSet<int> extraRewardSpawned = new HashSet<int>();

        private static readonly MethodInfo addToGeneratedFloor =
            AccessTools.Method(typeof(DungeonManager), "AddToGeneratedFloor");
        private static readonly MethodInfo setIsHardMode =
            AccessTools.PropertySetter(typeof(HardModeManager), nameof(HardModeManager.IsHardMode));

        internal static void BindConfig(ConfigFile config)
        {
            poolBloodFestival = config.Bind(CursePoolSection, "BloodFestival", false,
                "血之祭典（敵人攻擊時回血）放進詛咒抽選。很難，預設不抽。下一座塔生效。");
            poolHostility = config.Bind(CursePoolSection, "Hostility", false,
                "緊張（打王時不能喝藥水）放進詛咒抽選。很難，預設不抽；和斷絕交流一起抽到時回血管道會全斷。下一座塔生效。");
            poolHardMerchant = config.Bind(CursePoolSection, "HardMerchant", true,
                "斷絕交流（商人變貴）放進詛咒抽選。false = 不抽（開局在大廳自己勾的照原版生效）。下一座塔生效。");
            enabled = config.Bind("TempleTower", "Enabled", true,
                "實驗功能：與鼴鼠基地一樓破損的「不祥的巨大石像」互動，進入劇情專用的神殿營地。");
            stairLightCamp = config.Bind("TempleTower", "StairLightReturnCamp", true,
                "「回到營地」的傳送陣要不要有光。有光 = 通往營地或離開高塔，沒有光 = 任務途中。");
            stairLightNext = config.Bind("TempleTower", "StairLightNextFloor", false,
                "「前往下一層」的傳送陣要不要有光。");
            stairLightLeave = config.Bind("TempleTower", "StairLightLeaveTower", true,
                "「離開詛咒高塔」的傳送陣要不要有光。");
            bossFloorOrder = config.Bind("TempleTower", "BossFloorOrder",
                "GrasslandBoss_Panther|GrasslandBoss,Moleland_Boss_Bomb|Moleland_Boss_RootDemon|Moleland_Boss2,Desert_Boss_Chapter3,LibraryBoss|LibraryBoss_Factory,DeepCave_Boss_Bird_Chapter6|DeepCave_Boss_Lizard_Chapter6,QTemple_Boss",
                "高塔王房：一個地區一格（逗號分隔），同地區的幾個王用 | 分開；同一格第一次隨機挑一個，之後每輪換下一個。" +
                "FollowChapterStages = true 時照目前章節的關卡順序挑地區，這裡的順序不重要；false 時照這裡的順序輪。");
            BindStageConfig(config);
            BindMerchantRefreshConfig(config);
            BindMerchantRotationConfig(config);
            BindCurseLuckConfig(config);
            BindClearRewardConfig(config);
            BindFruitStandConfig(config);
            BindTowerMusicConfig(config);
            BindCampExitBarrierConfig(config);
            BindBossHealConfig(config);
            bossFloorOverride = config.Bind("TempleTower", "BossFloorOverride", "",
                "測試用：填樓層名稱就固定用那張王房（例如 LibraryBoss），空白 = 照 BossFloorOrder。");
            preferBossFloor = config.Bind("TempleTower", "PreferBossFloor", "",
                "測試用：輪到包含這張王房的那一格時固定挑它（例如 DeepCave_Boss_Lizard_Chapter6），其他格和小王照常。空白 = 照常隨機。");
            totalRounds = config.Bind("TempleTower", "TotalRounds", 14,
                "打倒幾個高塔之王結算這一局，可用的根之退點數也在這幾輪內分完（算每輪應拿幾個詛咒、每個詛咒幾點）。" +
                "FollowChapterStages = true 時不用這個值，改用目前章節的關卡數（第六章 = 7 座，打完神殿結算）。");
            finalSealBoss = config.Bind("TempleTower", "FinalSealBoss", true,
                "最後一座塔的王改成原版的封印克里弗（QTemple_Boss3）：QQ、QQQ、劇情、難度通關紀錄與結算都照原版。" +
                "要 FollowChapterStages = true。false = 用一般的神殿王房，打完回營地從出口結算。");
            chainAbyssBoss = config.Bind("TempleTower", "ChainAbyssBoss", true,
                "打倒深層洞窟的王（蜥蜴或鳥）後直接接深淵的 Q，跟原版劇本一樣；深淵這一關沒有營地和看板，詛咒在其餘看板內分完。" +
                "要 FollowChapterStages = true。false = 深淵這一關也是一座有看板的塔，王用深層洞窟的另一隻。");
            removeAllies = config.Bind("TempleTower", "RemoveAllies", true,
                "高塔的事件圖不生成幫手（原版部分神殿戰鬥圖有鼴鼠士兵、守衛幫打）。");
            rootDoorSortBoost = config.Bind("TempleTower", "RootDoorSortBoost", 1,
                "深層洞窟王房的封印之門在高塔裡跟牆疊在同一格、同一個圖層，畫面會一半門一半牆。門的圖往上提幾層（sortingOrder），畫在牆上面。0 = 原版。");
            stairPortalCamp = config.Bind("TempleTower", "StairPortalReturnCamp", true,
                "「回到營地」的出口用神殿傳送陣（菱形）。false = 跟營地出口一樣，只有地板上的框。");
            stairPortalNext = config.Bind("TempleTower", "StairPortalNextFloor", false,
                "「前往下一層」的出口用神殿傳送陣（菱形）。false = 只有地板上的框。");
            minibossHpPercent = config.Bind("TempleTower", "MinibossHpPercent", 50,
                "小王地圖找不到這一關的地區精英怪、保留神殿三人組時，他們的生命值 %（神殿中頭目原本是終盤強度）。100 = 原版。");
            minibossDamagePercent = config.Bind("TempleTower", "MinibossDamagePercent", 60,
                "保留神殿三人組時，他們的傷害 %。100 = 原版。");
            boardPosition = config.Bind("TempleTower", "BoardPosition", "",
                "看板在營地內的位置（相對座標 \"x,y\"）。空白 = 預設位置（出口平台的雕像旁邊）。在營地按 F8 可以在 log 裡記下目前站的位置。");
            enemyMoneyPercent = config.Bind("TempleTower", "EnemyMoneyPercent", 100,
                "塔裡的怪掉錢的基本倍率 %（原版每隻怪 50% 機率掉約 20 元）。100 = 原版。" +
                "實際倍率 = max(這個值, 根之退等級總和 × EnemyMoneyPercentPerShard)，也就是保底。進每張圖時重新讀設定。");
            enemyMoneyPercentPerShard = config.Bind("TempleTower", "EnemyMoneyPercentPerShard", 10,
                "根之退每 1 級（城裡勾的加上詛咒，不含偽先鋒、戰鬥姿態、心之重擔、血之祭典）算幾 % 的掉錢倍率（跟 EnemyMoneyPercent 取大的）。12 級 = 120%，全滿 38 級 = 380%。");
            rewardRoom = config.Bind("TempleTower", "CurseRewardRoom", true,
                "任務的第二份獎勵放在接在後面的獎勵房（借神殿鐵砧房，沒有怪）。false = 兩份並排在戰鬥圖。");
            curseLotteryRoom = config.Bind("TempleTower", "CurseLotteryRoom", true,
                "詛咒任務最後再接一間抽籤房：進去才決定的隨機一份獎勵（不抽樹根、骰子、商人）。要 CurseRewardRoom = true。");
            curseSecondReward = config.Bind("TempleTower", "CurseSecondReward", false,
                "詛咒任務給第二份獎勵（獎勵房）。false = 詛咒任務只給一份 + 抽籤房（CurseLotteryRoom）。商人在看板上直接抽。");
            normalSecondReward = config.Bind("TempleTower", "NormalSecondReward", false,
                "一般（沒詛咒的）任務也給第二份獎勵（獎勵房）。false = 一般任務只給一份，第二份只有詛咒任務才有。");
            rewardMerchant = config.Bind("TempleTower", "RewardMerchant", true,
                "看板獎勵可能出現「商人」：獎勵房裡出現女巫帽商人（賣紅蘑菇、徽章等女巫帽物品）或藥水商人塔茲，二選一。在看板上直接抽（一個看板最多一個），打完戰鬥後接一間獎勵房放商人；抽籤房不會抽到。要 CurseRewardRoom = true。");
            obeliskCurseSlips = config.Bind("TempleTower", "ObeliskCurseSlips", 1,
                "塔裡的方尖石碑多放幾支詛咒籤（原版是 10 支屬性籤 + 1 支「沒事」，平均抽）。" +
                "抽到詛咒就從 10 支屬性籤重抽一支，數值照原本抽但變成扣的（例如防禦 -7）。1 支 ≈ 8.3% 扣屬性。0 = 原版（不扣）。野外的石碑不受影響。");
            boardSapphire = config.Bind("TempleTower", "BoardSapphire", false,
                "看板獎勵可能出現藍寶石箱（+3 藍寶石，局外貨幣，不是奇蹟），一局最多一次。false = 看板上不會出現。");
            firstMiracleRoom = config.Bind("TempleTower", "FirstMiracleRoom", true,
                "這一局第一個完成的任務，出口先到神殿奇蹟房（3 選 1），再回營地。只給一次。" +
                "塔裡唯一的奇蹟來源（看板的藍寶石箱只給藍寶石，不給奇蹟）。");
            goldBoxesPerFloor = config.Bind("TempleTower", "GoldBoxesPerFloor", 0,
                "塔裡每張事件圖放幾個金錢箱子（原版一般樓層是 2 個）。0 = 不放（預設改用 EnemyMoneyPercent 讓怪多掉錢）。王房不放。");
            debugTools = config.Bind("TempleTower", "DebugTools", false,
                "開發用：第一次進樓層時自動掃描（小王、王房、房間、奇蹟、關卡長度、祕密房）並寫進 log，" +
                "啟用 F8（記錄位置）、F9～F12（各種掃描）按鍵。一般遊玩請保持 false。");
            campShops = config.Bind("TempleTower", "CampShops", true,
                "營地可能出現經驗商店、背包商店（每座塔各擲一次，機率見下面兩項）。");
            expShopChance = config.Bind("TempleTower", "ExpShopChance", 30,
                "每座塔的營地出現經驗商店的機率 %（原版 30）。每座塔最多買 3 次。");
            inventoryShopChance = config.Bind("TempleTower", "InventoryShopChance", 30,
                "每座塔的營地出現背包商店的機率 %（原版 30）。每座塔最多買 1 次。");
            expShopPosition = config.Bind("TempleTower", "ExpShopPosition", "",
                "經驗商店在營地內的位置（相對座標 \"x,y\"）。空白 = 商人左邊。");
            inventoryShopPosition = config.Bind("TempleTower", "InventoryShopPosition", "",
                "背包商店在營地內的位置（相對座標 \"x,y\"）。空白 = 商人右邊。");
        }

        private static ConfigEntry<bool> debugTools;
        private static ConfigEntry<bool> campShops;
        private static ConfigEntry<int> expShopChance;
        private static ConfigEntry<int> inventoryShopChance;
        private static ConfigEntry<int> goldBoxesPerFloor;
        private static ConfigEntry<bool> firstMiracleRoom;
        private static ConfigEntry<bool> boardSapphire;
        private static ConfigEntry<bool> rewardRoom;
        private static ConfigEntry<bool> normalSecondReward;
        private static ConfigEntry<bool> curseSecondReward;
        private static ConfigEntry<bool> curseLotteryRoom;
        private static ConfigEntry<bool> rewardMerchant;
        private static ConfigEntry<int> obeliskCurseSlips;
        private static ConfigEntry<int> enemyMoneyPercent;
        private static ConfigEntry<int> enemyMoneyPercentPerShard;
        private static ConfigEntry<string> expShopPosition;
        private static ConfigEntry<string> inventoryShopPosition;

        private static bool TryParseBoardPosition(out Vector2 local) => TryParsePosition(boardPosition, out local);

        private static bool TryParsePosition(ConfigEntry<string> entry, out Vector2 local)
        {
            local = Vector2.zero;
            // 重新讀設定檔，改了位置不用重開遊戲（下次進營地生效）
            try { entry.ConfigFile.Reload(); } catch (Exception) { }
            string[] parts = (entry.Value ?? "").Split(',');
            return parts.Length == 2 &&
                   float.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture, out local.x) &&
                   float.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture, out local.y);
        }

        internal static string Text(string zhTW, string zhCN, string en)
        {
            try
            {
                string lang = LocalizationManager.Instance != null ? LocalizationManager.Instance.CurrentLanguage : "";
                if (lang == "zh-TW") return zhTW;
                if (lang == "zh-CN") return zhCN;
            }
            catch (Exception)
            {
            }
            return en;
        }

        private static void ShowMessage(string message)
        {
            try
            {
                UIManager.Instance.GetElement<UI_SystemMessage>().Open(message, 3f);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TempleTower] message failed: {e.Message}");
            }
        }

        private static bool IsTowerCamp(string floorGuid, out FloorData data)
        {
            data = null;
            DungeonManager dungeon = DungeonManager.Instance;
            return dungeon != null && floorGuid != null &&
                   dungeon.generatedFloors.TryGetValue(floorGuid, out data) &&
                   data.globalX == TowerMarkerX && data.name == CampFloor;
        }

        private static bool TryGetFloorData(FloorGenerator floor, out FloorData data)
        {
            data = null;
            return floor != null && DungeonManager.Instance != null && floor.guid != null &&
                   DungeonManager.Instance.generatedFloors.TryGetValue(floor.guid, out data);
        }

        internal static FloorGenerator FloorOf(Component component) => FindFloorOf(component);

        private static FloorGenerator FindFloorOf(Component component)
        {
            FloorGenerator floor = component.GetComponentInParent<FloorGenerator>();
            if (floor != null)
            {
                return floor;
            }
            Vector3 pos = component.transform.position;
            return FloorGenerator.FloorGenerators
                .Where(f => f != null)
                .OrderBy(f => (f.transform.position - pos).sqrMagnitude)
                .FirstOrDefault();
        }

        private static List<T> Shuffled<T>(IEnumerable<T> source)
        {
            List<T> list = source.ToList();
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }

        // ---------- 入口：石像 ----------

        [HarmonyPatch(typeof(Interactable), "Awake")]
        [HarmonyPostfix]
        private static void Interactable_Awake_Postfix(Interactable __instance)
        {
            if (!enabled.Value || !__instance.gameObject.name.StartsWith(StatueName))
            {
                return;
            }
            __instance.enabled = true;
            __instance.hideGuide = false;
            // 破損版拿掉了互動用的觸發範圍，照完整版（Statue_Askard_0）補回：
            // BoxCollider2D trigger, offset (0, -0.6), size (5, 1.04)
            if (!__instance.GetComponents<Collider2D>().Any(c => c.isTrigger))
            {
                BoxCollider2D trigger = __instance.gameObject.AddComponent<BoxCollider2D>();
                trigger.isTrigger = true;
                trigger.offset = new Vector2(0f, -0.6f);
                trigger.size = new Vector2(5f, 1.04f);
            }
            __instance.OnInteraction += actor => OnStatueInteraction(__instance, actor);
            Plugin.Log.LogInfo($"[TempleTower] statue hooked: {__instance.gameObject.name} at {__instance.transform.position}");
        }

        private static void OnStatueInteraction(Interactable statue, GameObject actor)
        {
            try
            {
                if (!actor.TryGetComponent<PlayerAvatar>(out var player))
                {
                    return;
                }
                if (player.IsInBattle)
                {
                    ShowMessage(Text("戰鬥中無法使用。", "战斗中无法使用。", "Cannot use during battle."));
                    return;
                }
                DungeonManager dungeon = DungeonManager.Instance;
                if (dungeon == null || !dungeon.isServer)
                {
                    ShowMessage(Text("只有房主可以開啟高塔。", "只有房主可以开启高塔。", "Only the host can open the tower."));
                    return;
                }

                if (!PartyGathered(player, statue.transform.position))
                {
                    return;
                }
                if (Time.time - lastPromptTime > ConfirmWindowSeconds)
                {
                    lastPromptTime = Time.time;
                    ShowMessage(Text("石像深處傳來呼喚……再調查一次以進入高塔。",
                        "石像深处传来呼唤……再调查一次以进入高塔。",
                        "Something calls from within the statue... Interact again to enter the tower."));
                    return;
                }
                lastPromptTime = -100f;
                EnterTower(dungeon, player, statue);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] interaction failed: {e}");
            }
        }

        private static void EnterTower(DungeonManager dungeon, PlayerAvatar player, Interactable statue)
        {
            FloorGenerator origin = FindFloorOf(statue);
            if (origin == null || !dungeon.generatedFloors.TryGetValue(origin.guid, out FloorData originData))
            {
                Plugin.Log.LogError("[TempleTower] origin floor not found");
                return;
            }

            // 同一個石像再次進入時沿用已建立的營地
            LoadVisits();
            string campGuid = visits.FirstOrDefault(v => v.Value.isCamp && v.Value.originGuid == origin.guid &&
                                                         dungeon.generatedFloors.ContainsKey(v.Key)).Key;
            if (campGuid != null && IsTowerCleared(campGuid))
            {
                ShowMessage(Text("石像已經沉寂，不再回應。", "石像已经沉寂，不再回应。", "The statue has fallen silent."));
                return;
            }
            if (campGuid == null)
            {
                campGuid = CreateTower(dungeon, origin.guid, originData,
                    statue.transform.position + Vector3.down * 1.5f);
                if (campGuid == null)
                {
                    return;
                }
            }
            MoveParty(dungeon, player, campGuid);
        }

        // 高塔的事件圖不生成幫手（Battle2/4 原本有鼴鼠士兵、守衛幫打）；營地的商人不受影響
        [HarmonyPatch(typeof(SocialAvatarSpawer), nameof(SocialAvatarSpawer.OnStartServer))]
        [HarmonyPrefix]
        private static bool SocialAvatarSpawer_OnStartServer_Prefix(SocialAvatarSpawer __instance)
        {
            try
            {
                if (!enabled.Value || !removeAllies.Value || __instance.name.StartsWith("MerchantSpawner"))
                {
                    return true;
                }
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    floor.globalX != TowerMarkerX || floor.name == CampFloor)
                {
                    return true;
                }
                // 只關掉生成，原版其他的初始化照跑
                __instance.enableSpawn = false;
                Plugin.Log.LogInfo($"[TempleTower] ally spawner {__instance.name} " +
                                   $"({(__instance.socialID != null ? __instance.socialID.name : "?")}) skipped on {floor.name}");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] ally spawner check failed: {e}");
                return true;
            }
        }

        private struct PresetProp
        {
            public string dir;
            public string room;
            public string id;
            public System.Xml.Linq.XElement options;
        }

        /// <summary>
        /// 列出樓層生成器所有房間配置（presetDirectory_*）裡的物件。
        /// 一般程序生成（EnhancedProcedural）與圖書館式（Library，沙漠、圖書館用）兩種都支援。
        /// </summary>
        private static IEnumerable<PresetProp> PresetProps(FloorGenerator generator, HashSet<string> seenDirs = null)
        {
            if (generator == null || !(generator is EnhancedProceduralFloorGenerator || generator is LibraryFloorGenerator))
            {
                yield break;
            }
            foreach (FieldInfo field in generator.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                         .Where(f => f.Name.StartsWith("presetDirectory")))
            {
                var dirs = new List<string>();
                object value = field.GetValue(generator);
                if (value is string s) dirs.Add(s);
                else if (value is string[] arr) dirs.AddRange(arr);
                foreach (string dir in dirs.Where(d => !string.IsNullOrEmpty(d) && (seenDirs == null || seenDirs.Add(d))))
                {
                    var found = new List<PresetProp>();
                    try
                    {
                        if (generator is LibraryFloorGenerator)
                        {
                            var rooms = LibraryFloorMetadataBaker.Instance?.GetPreset(dir);
                            if (rooms != null)
                            {
                                foreach (var room in rooms)
                                {
                                    if (room.mainProps == null) continue;
                                    found.AddRange(room.mainProps.Where(p => p != null).Select(p =>
                                        new PresetProp { dir = dir, room = room.name, id = p.id, options = p.options }));
                                }
                            }
                        }
                        else
                        {
                            var rooms = ProceduralFloorMetadataBaker.Instance?.GetPreset(dir);
                            if (rooms != null)
                            {
                                foreach (var room in rooms)
                                {
                                    var props = new List<ProceduralFloorMetadataBaker.TestPropMetadata>();
                                    if (room.mainProps != null) props.AddRange(room.mainProps);
                                    if (room.passageProps != null) props.AddRange(room.passageProps.Where(p => p != null).SelectMany(p => p));
                                    found.AddRange(props.Where(p => p != null).Select(p =>
                                        new PresetProp { dir = dir, room = room.name, id = p.id, options = p.options }));
                                }
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                    foreach (PresetProp prop in found)
                    {
                        yield return prop;
                    }
                }
            }
        }

        // ---------- 營地：放看板（每個玩家各自放，看板不是網路物件） ----------

        [HarmonyPatch(typeof(FloorGenerator), nameof(FloorGenerator.SetFloorFinalized))]
        [HarmonyPostfix]
        private static void FloorGenerator_SetFloorFinalized_Postfix(FloorGenerator __instance)
        {
            ShowCurseWarning(__instance);
            EnsureFirstMiracleFloor(__instance);
            SetupRewardRoom(__instance);
            LogMoneyPercent(__instance);
            LabelTowerStairs(__instance);
            if (debugTools.Value && !minibossScanDone)
            {
                ScanAllMinibosses();
                ScanAllBosses();
                ScanEventRooms();
                ScanSalvageSources();
                DumpMiracles();
                DumpStageLengths();
                DumpSpecialRooms();
                DumpObelisks();
                DumpComboEffects();
                DumpMerchants();
                DumpRewardPrefabs();
                DumpRoomDoors();
                DumpItemCategoryTable();
                LogHardModeShards("first floor");
            }
            PlaceCampShops(__instance);
            PlaceFruitStand(__instance);
            PlaceMusicBooks(__instance);
            PlaceCampExitBarrier(__instance);
            PlaceGoldBoxes(__instance);
            try
            {
                if (!enabled.Value || !IsTowerCamp(__instance.guid, out _) ||
                    __instance.transform.Find(BoardObjectName) != null)
                {
                    return;
                }
                GameObject source = PrefabCatalog.Floor(BoardSourceFloor, out _);
                Transform board = source != null ? source.transform.Find(BoardSourceChild) : null;
                if (board == null)
                {
                    Plugin.Log.LogError($"[TempleTower] board source {BoardSourceFloor}/{BoardSourceChild} not found");
                    return;
                }
                // 設定檔有指定位置（營地內的相對座標，可用 F8 量）就用它，否則放在出口平台的雕像旁邊
                Vector2 local = TryParseBoardPosition(out Vector2 custom) ? custom : DefaultBoardPosition;
                Vector3 position = __instance.transform.position + (Vector3)local;
                GameObject clone = UnityEngine.Object.Instantiate(board.gameObject, position, Quaternion.identity, __instance.transform);
                clone.name = BoardObjectName;
                Plugin.Log.LogInfo($"[TempleTower] quest board placed at local {position - __instance.transform.position}");            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] place board failed: {e}");
            }
        }
    }
}
