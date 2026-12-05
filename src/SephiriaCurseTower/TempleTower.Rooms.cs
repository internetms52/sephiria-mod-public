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
using SephiriaCurseTower.Board;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>
        /// 建立營地與看板上的戰鬥層。戰鬥層要先建好，營地的 connectionToOtherFloors 才能列出它們
        /// （FloorData 加入後再修改不會同步給其他玩家）。
        /// </summary>
        private static string CreateTower(DungeonManager dungeon, string originGuid, FloorData originData, Vector3 returnPosition)
        {
            GameObject campPrefab = PrefabCatalog.Floor(CampFloor, out uint campAssetId);
            if (campPrefab == null)
            {
                Plugin.Log.LogError($"[TempleTower] floor prefab '{CampFloor}' not found");
                return null;
            }

            var eventGuids = new List<string>();

            // 偽先鋒等固定詛咒：進塔直接勾滿
            foreach (string key in TowerBaseCurses)
            {
                HardModeShardEntity baseShard = HardModeDatebase.Find(key);
                if (baseShard != null)
                {
                    AddCurse(key, baseShard.shardMaxLevel, null);
                }
            }

            // 詛咒進度：把還沒拿到的根之退層數平均分給剩下的看板（見 PlanCurses）
            CursePlan plan = PlanCurses();
            List<CurseOffer> curses = plan.offers;
            int normalCount = plan.normalCount;

            // 隨機挑一個事件當小王事件（看板顯示中頭目圖示）
            int eventTotal = normalCount + curses.Count;
            // 小王事件（隨機一個）分兩層：神殿戰鬥圖（事件獎勵）→ 神殿小王圖（只有小王掉落）。
            // 小王圖的怪會換成石像那一關的中頭目。神殿小王圖不存在時，改成單層的石像關卡中頭目地圖。
            bool chainMiniboss = PrefabCatalog.Floor(MinibossFloor, out _) != null;
            // 王先決定：小王跟著王的地區走（王是洞穴的鳥，小王就用洞穴的中頭目）
            string bossFloorName = ChooseBossFloor();
            string minibossTag = RegionMinibossTag(bossFloorName);
            string[] originMinibossFloors = chainMiniboss ? new string[0] : OriginMinibossFloors(dungeon, originData);
            // 最後一座塔沒有小王任務（跟原版神殿一樣，大戰前休息）
            bool finalTower = TowerRound() + 1 >= TotalTowerRounds();
            int minibossIndex = !finalTower && (chainMiniboss || originMinibossFloors.Length > 0) ? UnityEngine.Random.Range(0, eventTotal) : -1;
            int index = 0;
            var chains = new Dictionary<string, string>();   // 第一層 guid → 第二層 guid

            string[] FloorsFor(bool miniboss, string[] normal) =>
                miniboss && !chainMiniboss ? originMinibossFloors : normal;

            void AddChain(FloorData first, bool miniboss)
            {
                if (first == null || !miniboss || !chainMiniboss) return;
                FloorData second = CreateEventFloor(dungeon, originData, MinibossFloors, EFloorMainEventType.None, minibossTag, true);
                if (second != null) chains[first.guid] = second.guid;
            }

            // 主要獎勵（看板上顯示的那個）從整局共用的牌堆發（見 TempleTower.RewardDeck.cs）。
            // 第二份（NormalSecondReward / CurseSecondReward，預設都關）照舊用這塊看板自己的一副牌，不動整局的牌堆。
            // 藍寶石箱一局只能拿一次：拿過就不再放進看板；一個看板也最多一格
            bool sapphireAvailable = boardSapphire.Value && (SaveManager.CurrentRun == null || SaveManager.CurrentRun.GetInt(SapphireTakenKey, 0) == 0);
            bool sapphireDealt = false;
            // 骰子：跟原版一樣，要有玩家能重擲（刻過重擲的命運刻印）才會出現
            bool diceAvailable = PlayerSpawner.MultiplayerList.Any(p => p != null && p.PlayerAvatar != null && p.PlayerAvatar.maxRerollDice > 0);
            // 鐵砧：有玩家手上的武器還能強化才發（強化到最後一階就沒有選項了）
            bool anvilAvailable = AnvilUseful();
            // 石板、附魔：跟原版路線關卡（StageEntity_Choice）一樣，要有玩家能用石板才會出現
            bool tabletAvailable = TabletUseful();
            // 第一份在戰鬥圖，第二份在接在最後的獎勵房（小王事件：戰鬥圖 → 小王圖 → 獎勵房）。
            bool useRewardRoom = rewardRoom.Value && PrefabCatalog.Floor(RewardRoomFloor, out _) != null;
            // 方尖石碑：每個看板隨機一個任務，後面多接一間獎勵房放石碑（看板上不顯示，白送）
            int obeliskIndex = useRewardRoom ? UnityEngine.Random.Range(0, eventTotal) : -1;
            // 商人：打完戰鬥後接一間獎勵房放商人，所以要開著獎勵房；一個看板最多一個
            bool merchantAvailable = useRewardRoom && rewardMerchant.Value;
            bool merchantDealt = !merchantAvailable;
            var deck = new List<EFloorMainEventType>();
            void Refill() => deck.AddRange(Shuffled(RewardPool.Where(r =>
                (r != EFloorMainEventType.Sapphire || (sapphireAvailable && !sapphireDealt)) &&
                (r != EFloorMainEventType.Dice || diceAvailable) &&
                r != EFloorMainEventType.Anvil &&   // 鐵砧不進牌堆，下面直接保留一格（同原版獨特事件）
                (!IsTabletReward(r) || tabletAvailable) &&
                (r != EFloorMainEventType.Merchant || !merchantDealt))));
            EFloorMainEventType Draw(EFloorMainEventType avoid, bool allowMerchant)
            {
                bool Ok(EFloorMainEventType r) => r != avoid && (allowMerchant || r != EFloorMainEventType.Merchant);
                if (deck.Count == 0) Refill();
                int at = deck.FindIndex(Ok);
                if (at < 0) { Refill(); at = deck.FindIndex(Ok); }
                if (deck[at] == EFloorMainEventType.Sapphire) sapphireDealt = true;
                if (deck[at] == EFloorMainEventType.Merchant) merchantDealt = true;
                EFloorMainEventType drawn = deck[at];
                deck.RemoveAt(at);
                return drawn;
            }
            // 鐵砧跟原版一樣是獨特事件：有玩家還能強化，看板上就保證一格鐵砧（位置隨機），一個看板只有一個。
            // 藍寶石箱（設定開著、這局還沒拿過）一半機率佔一格。這兩種每佔一格，就從整局牌堆蓋掉一張剩最多的牌
            var reserved = new List<EFloorMainEventType>();
            if (anvilAvailable) reserved.Add(EFloorMainEventType.Anvil);
            if (sapphireAvailable && UnityEngine.Random.value < 0.5f) reserved.Add(EFloorMainEventType.Sapphire);
            List<EFloorMainEventType> primary = eventTotal > 0
                ? DealBoardRewards(eventTotal, reserved, tabletAvailable, diceAvailable, merchantAvailable)
                : new List<EFloorMainEventType>();
            if (primary.Contains(EFloorMainEventType.Sapphire)) sapphireDealt = true;
            if (primary.Contains(EFloorMainEventType.Merchant)) merchantDealt = true;
            // 第二份跟同一個任務的第一份不同類型。一般任務（前 normalCount 個）預設沒有第二份（NormalSecondReward），
            // 不抽，避免商人等只當第二份的獎勵被抽走卻沒出現
            bool normalSecond = normalSecondReward.Value;
            bool curseSecond = curseSecondReward.Value;
            var secondary = primary.Select((p, i) => (i < normalCount ? normalSecond : curseSecond) ? Draw(p, true) : EFloorMainEventType.None).ToList();
            Plugin.Log.LogInfo($"[TempleTower] board rewards: {string.Join(", ", primary)} | second rewards: {string.Join(", ", secondary)}");            string roomFlag = useRewardRoom ? "|R" : "";   // R = 第二份在獎勵房（戰鬥圖就不再並排生成第二份）

            void AppendToChain(FloorData battle, FloorData room)
            {
                if (battle == null || room == null) return;
                string tail = battle.guid;
                while (chains.TryGetValue(tail, out string nextInChain)) tail = nextInChain;
                chains[tail] = room.guid;
            }

            void AddRewardRoom(FloorData battle, EFloorMainEventType reward)
            {
                if (battle == null || !useRewardRoom) return;
                AppendToChain(battle, CreateRewardRoom(dungeon, originData, reward));
            }

            // 詛咒任務的額外報酬：最後再接一間抽籤房（隨機一份獎勵）
            bool useLottery = useRewardRoom && curseLotteryRoom.Value;

            // 一般事件：bossHard = "TTNORMAL|第二份獎勵[|R]"
            for (int i = 0; i < normalCount; i++)
            {
                bool miniboss = index++ == minibossIndex;
                string tag = $"{NormalTag}|{(int)secondary[i]}{roomFlag}";
                FloorData battle = CreateEventFloor(dungeon, originData, FloorsFor(miniboss, BattleFloors), primary[i], tag, miniboss);
                if (battle != null) eventGuids.Add(battle.guid);
                AddChain(battle, miniboss);
                if (primary[i] == EFloorMainEventType.Merchant) AddRewardRoom(battle, EFloorMainEventType.Merchant);
                if (secondary[i] != EFloorMainEventType.None) AddRewardRoom(battle, secondary[i]);
                if (i == obeliskIndex) AddRewardRoom(battle, ObeliskReward);
            }

            // 詛咒事件：從還沒滿的根之退碎片抽，一個詛咒只升同一個碎片。
            for (int c = 0; c < curses.Count; c++)
            {
                CurseOffer offer = curses[c];
                bool miniboss = index++ == minibossIndex;
                string[] floors = FloorsFor(miniboss, offer.key == TrapCurseKey ? TrapFloors : BattleFloors);
                // 第 6 段：R = 第二份在獎勵房（- = 並排）；第 7 段：L = 後面有抽籤房
                string curse = $"{CurseTag}|{offer.key}|{(int)secondary[normalCount + c]}|{offer.points}|{offer.targetLevel}" +
                               (useRewardRoom ? "|R" : "|-") + (useLottery ? "|L" : "");
                FloorData battle = CreateEventFloor(dungeon, originData, floors, primary[normalCount + c], curse, miniboss);
                if (battle != null) eventGuids.Add(battle.guid);
                AddChain(battle, miniboss);
                if (primary[normalCount + c] == EFloorMainEventType.Merchant) AddRewardRoom(battle, EFloorMainEventType.Merchant);
                if (secondary[normalCount + c] != EFloorMainEventType.None) AddRewardRoom(battle, secondary[normalCount + c]);
                if (normalCount + c == obeliskIndex) AddRewardRoom(battle, ObeliskReward);
                if (battle != null && useLottery)
                {
                    AppendToChain(battle, CreateLotteryRoom(dungeon, originData));
                }
            }

            // 王房：放在 connectionToOtherFloors 最後，看板畫面畫在看板下方
            string bossGuid = null;
            GameObject bossPrefab = PrefabCatalog.Floor(bossFloorName, out uint bossAssetId);
            if (bossPrefab == null && bossFloorName != BossFloor)
            {
                Plugin.Log.LogWarning($"[TempleTower] boss floor '{bossFloorName}' not found, using {BossFloor}");
                bossFloorName = BossFloor;
                bossPrefab = PrefabCatalog.Floor(bossFloorName, out bossAssetId);
            }
            // 最後一座塔：王房換成原版的封印克里弗，之後的戰鬥、劇情、通關紀錄和結算都交給原版
            FloorData sealFloor = UseSealFloor(bossFloorName) ? CreateSealFloor(dungeon) : null;
            if (sealFloor != null)
            {
                bossGuid = sealFloor.guid;
            }
            else if (bossPrefab != null)
            {
                FloorData boss = NewFloorData(bossPrefab, bossAssetId, originData.stageName, originData.difficulty);
                boss.threatType = EFloorThreatType.Boss;
                addToGeneratedFloor.Invoke(dungeon, new object[] { boss });
                bossGuid = boss.guid;
                Plugin.Log.LogInfo($"[TempleTower] created boss floor {boss.name} ({boss.guid})");
            }
            else
            {
                Plugin.Log.LogError($"[TempleTower] floor prefab '{BossFloor}' not found");
            }

            FloorData camp = NewFloorData(campPrefab, campAssetId, originData.stageName, originData.difficulty);
            camp.connectionToOtherFloors = bossGuid != null ? eventGuids.Append(bossGuid).ToArray() : eventGuids.ToArray();
            addToGeneratedFloor.Invoke(dungeon, new object[] { camp });
            Plugin.Log.LogInfo($"[TempleTower] created camp {camp.name} ({camp.guid}) with {eventGuids.Count} event(s)");
            // 封印克里弗那層不記回程資訊：它不算塔的樓層，樓梯等都維持原版
            if (bossGuid != null && sealFloor == null)
            {
                visits[bossGuid] = new TowerVisit
                {
                    originGuid = originGuid, returnPosition = returnPosition, isCamp = false, campGuid = camp.guid, isBoss = true,
                };
            }

            visits[camp.guid] = new TowerVisit { originGuid = originGuid, returnPosition = returnPosition, isCamp = true };
            foreach (string guid in eventGuids)
            {
                visits[guid] = new TowerVisit
                {
                    originGuid = originGuid, returnPosition = returnPosition, isCamp = false, campGuid = camp.guid,
                    nextGuid = chains.TryGetValue(guid, out string next) ? next : null,
                };
            }
            // 接在後面的層（小王圖、獎勵房）：可能接成三層，先建好所有層，再接前後
            foreach (KeyValuePair<string, string> chain in chains)
            {
                if (!visits.ContainsKey(chain.Value))
                {
                    visits[chain.Value] = new TowerVisit
                    {
                        originGuid = originGuid, returnPosition = returnPosition, isCamp = false, campGuid = camp.guid,
                    };
                }
            }
            foreach (KeyValuePair<string, string> chain in chains)
            {
                visits[chain.Value].prevGuid = chain.Key;
                if (visits.TryGetValue(chain.Key, out TowerVisit before))
                {
                    before.nextGuid = chain.Value;
                }
            }
            CreateFirstMiracleFloor(dungeon, originData, originGuid, returnPosition, camp.guid);
            SaveVisits();
            return camp.guid;
        }

        // ---------- 最後一座塔：原版的封印克里弗 ----------

        private const string SealFloor = "QTemple_Boss3";
        // 不用 TowerMarkerX：沒有塔的標記，塔的規則（關卡加成、略過通關紀錄、移除幫手、改出口）都不會套用
        private const int SealMarkerX = TowerMarkerX - 1;
        private const int SealDifficulty = 10;   // 原版神殿王房的難度

        private static bool IsSealFloor(FloorData floor) => floor != null && floor.globalX == SealMarkerX;

        /// <summary>看板下方的王節點：塔的王房，或最後一座塔的封印克里弗。</summary>
        private static bool IsBoardBoss(FloorData floor) => IsTowerBoss(floor) || IsSealFloor(floor);

        private static bool UseSealFloor(string bossFloorName)
        {
            return finalSealBoss.Value && followChapterStages.Value && bossFloorName == BossFloor &&
                   string.IsNullOrWhiteSpace(bossFloorOverride.Value) && TowerRound() + 1 >= TotalTowerRounds();
        }

        /// <summary>建原版的封印克里弗。找不到地圖或章節時回傳 null，這座塔改用一般的王房。</summary>
        private static FloorData CreateSealFloor(DungeonManager dungeon)
        {
            GameObject prefab = PrefabCatalog.Floor(SealFloor, out uint assetId);
            List<StageStep> steps = ChapterSteps();
            if (prefab == null || steps.Count == 0)
            {
                Plugin.Log.LogError($"[TempleTower] seal floor '{SealFloor}' not available, using the normal boss floor");
                return null;
            }
            FloorData seal = NewFloorData(prefab, assetId, steps[steps.Count - 1].name, SealDifficulty);
            seal.globalX = SealMarkerX;
            seal.threatType = EFloorThreatType.Boss;
            addToGeneratedFloor.Invoke(dungeon, new object[] { seal });
            Plugin.Log.LogInfo($"[TempleTower] created seal floor {seal.name} ({seal.guid}), stage {seal.stageName}, difficulty {seal.difficulty}");
            return seal;
        }

        // ---------- 深層洞窟的王之後直接接深淵的 Q（跟原版劇本一樣，這一關沒有營地和看板） ----------

        private const string AbyssStage = "DeepCave_Dark";
        private const string AbyssBossFloor = "DeepCaveDark_Boss_Q_Chapter6";

        private static bool IsChainedStep(StageStep step) =>
            chainAbyssBoss.Value && step.name == AbyssStage && PrefabCatalog.Floor(AbyssBossFloor, out _) != null;

        /// <summary>章節的第 index 關（0 開始）是直接接上的深淵 Q。</summary>
        private static bool IsAbyssBossRound(int index)
        {
            if (!followChapterStages.Value) return false;
            List<StageStep> steps = ChapterSteps();
            return index >= 0 && index < steps.Count && IsChainedStep(steps[index]);
        }

        /// <summary>還有幾塊看板（詛咒要在這些看板內分完）：直接接上的 Q 沒有看板。</summary>
        private static int BoardRoundsLeft(int bossesDefeated)
        {
            List<StageStep> steps = followChapterStages.Value ? ChapterSteps() : new List<StageStep>();
            return steps.Count > 0
                ? steps.Skip(bossesDefeated).Count(s => !IsChainedStep(s))
                : TotalTowerRounds() - bossesDefeated;
        }

        // 等著從深淵回塔："石像那層 guid|x|y"（存在這一局的存檔，Q 房裡讀檔也還在）
        private const string AbyssReturnKey = "TempleTower_AbyssReturn";

        private static bool AbyssMovePending() =>
            !string.IsNullOrEmpty(SaveManager.CurrentRun?.GetString(AbyssReturnKey, ""));

        /// <summary>樓梯離開王房：下一關是深淵就照原版換關卡（Q 的戰鬥、劇情、加成都是原版的）。</summary>
        private static bool TryEnterAbyssBoss(DungeonManager dungeon, TowerVisit visit)
        {
            if (!PrepareAbyssMove(visit))
            {
                return false;
            }
            dungeon.LoadStageAndMove(AbyssStage);
            return true;
        }

        /// <summary>下一關是深淵：記下回塔要用的資料，收掉這座塔的路線。不是這種情況回傳 false。</summary>
        private static bool PrepareAbyssMove(TowerVisit visit)
        {
            // 這座塔的王打倒時計數已經 +1，所以 TowerRound 就是下一關
            if (!IsAbyssBossRound(TowerRound()) || SaveManager.CurrentRun == null)
            {
                return false;
            }
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            SaveManager.CurrentRun.SetString(AbyssReturnKey, string.Join("|", visit.originGuid,
                visit.returnPosition.x.ToString(culture), visit.returnPosition.y.ToString(culture)));
            string oldCamp = visit.campGuid;
            foreach (string guid in visits.Where(v => v.Key == oldCamp || v.Value.campGuid == oldCamp).Select(v => v.Key).ToList())
            {
                visits.Remove(guid);
            }
            SaveVisits();
            Plugin.Log.LogInfo($"[TempleTower] camp {oldCamp} finished -> vanilla stage {AbyssStage}");
            return true;
        }

        /// <summary>打完 Q：算打倒一個高塔之王，建下一座塔，全隊移到新營地。失敗回傳 false（維持原版的傳點）。</summary>
        private static bool TryReturnFromAbyss(DungeonManager dungeon)
        {
            string[] saved = (SaveManager.CurrentRun?.GetString(AbyssReturnKey, "") ?? "").Split('|');
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (saved.Length != 3 || !dungeon.generatedFloors.TryGetValue(saved[0], out FloorData originData) ||
                !float.TryParse(saved[1], System.Globalization.NumberStyles.Float, culture, out float x) ||
                !float.TryParse(saved[2], System.Globalization.NumberStyles.Float, culture, out float y))
            {
                return false;
            }
            int bosses = TowerRound();
            SaveManager.CurrentRun.SetInt(BossCountSaveKey, bosses + 1);
            string newCamp = CreateTower(dungeon, saved[0], originData, new Vector3(x, y, 0f));
            if (newCamp == null)
            {
                SaveManager.CurrentRun.SetInt(BossCountSaveKey, bosses);
                Plugin.Log.LogError("[TempleTower] return from abyss: build failed");
                return false;
            }
            SaveManager.CurrentRun.SetString(AbyssReturnKey, "");
            Plugin.Log.LogInfo($"[TempleTower] abyss boss cleared -> tower camp {newCamp}");
            foreach (PlayerSpawner spawner in PlayerSpawner.MultiplayerList)
            {
                dungeon.MoveFloor(spawner.PlayerAvatar, newCamp, "FLOORSTARTING", 0);
            }
            return true;
        }

        // ---------- 詛咒事件的獎勵房 ----------

        private const string RewardRoomFloor = "QTemple_Anvil";
        private const string RewardRoomTag = "TTREWARD";   // FloorData.bossHard = "TTREWARD|獎勵類型"

        private static FloorData CreateRewardRoom(DungeonManager dungeon, FloorData originData, EFloorMainEventType reward)
        {
            GameObject prefab = PrefabCatalog.Floor(RewardRoomFloor, out uint assetId);
            if (prefab == null)
            {
                return null;
            }
            FloorData room = NewFloorData(prefab, assetId, originData.stageName, originData.difficulty);
            // 石碑不是原版的獎勵種類：樓層的事件類型給 Unknown（原版的地圖圖示等不認得 9001）
            room.mainEventType = reward == ObeliskReward ? EFloorMainEventType.Unknown : reward;
            room.threatType = EFloorThreatType.Peace;
            room.bossHard = $"{RewardRoomTag}|{(int)reward}";
            addToGeneratedFloor.Invoke(dungeon, new object[] { room });
            Plugin.Log.LogInfo($"[TempleTower] created reward room {room.name} ({room.guid}) reward {(reward == ObeliskReward ? "Obelisk" : reward.ToString())}");
            return room;
        }

        private static bool TryGetRewardRoom(FloorData floor, out EFloorMainEventType reward)
        {
            reward = EFloorMainEventType.None;
            if (floor == null || floor.globalX != TowerMarkerX || string.IsNullOrEmpty(floor.bossHard))
            {
                return false;
            }
            string[] parts = floor.bossHard.Split('|');
            if (parts.Length < 2 || parts[0] != RewardRoomTag)
            {
                return false;
            }
            if (parts[1] == LotteryMark)
            {
                // 抽籤房：用這間房的種子抽，每個玩家結果一樣。不抽樹根（奇蹟一局一次）、不抽骰子（要有重擲才合理）、不抽商人（商人在看板上直接抽）、不抽背包（只在看板上抽）
                // 石板、附魔要有玩家能用石板才抽（同原版路線關卡）
                bool tabletUseful = TabletUseful();
                var pool = RewardPool.Where(r => r != EFloorMainEventType.Sapphire && r != EFloorMainEventType.Dice && r != EFloorMainEventType.Merchant &&
                                               r != EFloorMainEventType.InventoryStorage &&
                                               (r != EFloorMainEventType.Anvil || AnvilUseful()) &&
                                               (!IsTabletReward(r) || tabletUseful)).ToList();
                reward = pool[new System.Random(floor.seed ^ 0x7077).Next(pool.Count)];
                return true;
            }
            if (!int.TryParse(parts[1], out int value))
            {
                return false;
            }
            reward = (EFloorMainEventType)value;
            return true;
        }

        private const string LotteryMark = "?";   // 抽籤房：bossHard = "TTREWARD|?"

        // 獎勵房的自訂獎勵：方尖石碑（每個看板隨機一個任務多接一間；不是原版的獎勵種類，用一個不會跟原版重複的值代表）
        private const EFloorMainEventType ObeliskReward = (EFloorMainEventType)9001;
        private const string ObeliskPropId = "Obelisk";

        private static FloorData CreateLotteryRoom(DungeonManager dungeon, FloorData originData)
        {
            GameObject prefab = PrefabCatalog.Floor(RewardRoomFloor, out uint assetId);
            if (prefab == null)
            {
                return null;
            }
            FloorData room = NewFloorData(prefab, assetId, originData.stageName, originData.difficulty);
            room.mainEventType = EFloorMainEventType.Unknown;
            room.threatType = EFloorThreatType.Peace;
            room.bossHard = $"{RewardRoomTag}|{LotteryMark}";
            addToGeneratedFloor.Invoke(dungeon, new object[] { room });
            Plugin.Log.LogInfo($"[TempleTower] created lottery room {room.name} ({room.guid})");
            return room;
        }

        /// <summary>詛咒事件後面有抽籤房（bossHard 第 7 段是 L）。</summary>
        internal static bool CurseHasLottery(FloorData floor)
        {
            string[] parts = floor?.bossHard?.Split('|');
            return parts != null && parts.Length >= 7 && parts[0] == CurseTag && parts[6] == "L";
        }

        private const string NormalTag = "TTNORMAL";   // 一般事件：bossHard = "TTNORMAL|第二份獎勵[|R]"

        /// <summary>
        /// 任務的第二份獎勵（一般事件或詛咒事件）。inRoom = 放在接在後面的獎勵房，不在戰鬥圖並排。
        /// </summary>
        internal static bool TryGetSecondReward(FloorData floor, out EFloorMainEventType second, out bool inRoom)
        {
            second = EFloorMainEventType.None;
            inRoom = false;
            if (floor == null || floor.globalX != TowerMarkerX || string.IsNullOrEmpty(floor.bossHard))
            {
                return false;
            }
            string[] parts = floor.bossHard.Split('|');
            int rewardIndex, roomIndex;
            if (parts[0] == NormalTag) { rewardIndex = 1; roomIndex = 2; }
            else if (parts[0] == CurseTag) { rewardIndex = 2; roomIndex = 5; }
            else return false;
            if (parts.Length <= rewardIndex || !int.TryParse(parts[rewardIndex], out int value))
            {
                return false;
            }
            second = (EFloorMainEventType)value;
            inRoom = parts.Length > roomIndex && parts[roomIndex] == "R";
            return second != EFloorMainEventType.None;
        }

        /// <summary>第二份獎勵放在獎勵房。</summary>
        private static bool CurseHasRewardRoom(FloorData floor)
        {
            return TryGetSecondReward(floor, out _, out bool inRoom) && inRoom;
        }

        // ---------- 第一個任務後的神殿奇蹟房 ----------

        private const string MiracleFloor = "QTemple_Miracle";
        // 這一局的「第一個任務奇蹟房」：空白 = 還沒建；guid = 等著給；"done" = 給過了
        private const string FirstMiracleKey = "TempleTower_FirstMiracle";

        /// <summary>
        /// 這一局還沒拿過的話，替這座塔建一間神殿奇蹟房：玩家完成第一個任務後，出口先到奇蹟房，再回營地。
        /// 不管選哪一個任務都一樣，給過一次就不再出現。
        /// </summary>
        private static void CreateFirstMiracleFloor(DungeonManager dungeon, FloorData originData, string originGuid,
            Vector3 returnPosition, string campGuid)
        {
            if (!firstMiracleRoom.Value || SaveManager.CurrentRun == null ||
                SaveManager.CurrentRun.GetString(FirstMiracleKey, "") == "done")
            {
                return;
            }
            GameObject prefab = PrefabCatalog.Floor(MiracleFloor, out uint assetId);
            if (prefab == null)
            {
                Plugin.Log.LogError($"[TempleTower] floor prefab '{MiracleFloor}' not found");
                return;
            }
            FloorData miracle = NewFloorData(prefab, assetId, originData.stageName, originData.difficulty);
            miracle.mainEventType = EFloorMainEventType.Miracle;
            miracle.threatType = EFloorThreatType.Peace;
            addToGeneratedFloor.Invoke(dungeon, new object[] { miracle });
            visits[miracle.guid] = new TowerVisit
            {
                originGuid = originGuid, returnPosition = returnPosition, isCamp = false, campGuid = campGuid,
            };
            SaveManager.CurrentRun.SetString(FirstMiracleKey, miracle.guid);
            Plugin.Log.LogInfo($"[TempleTower] created first-task miracle floor {miracle.name} ({miracle.guid})");
        }

        /// <summary>
        /// 舊版建的塔沒有奇蹟房：進到這座塔的任務圖時（伺服器），這一局還沒建過就補建一間。
        /// 要在標樓梯文字之前呼叫，出口才會顯示「前往下一層」。
        /// </summary>
        private static void EnsureFirstMiracleFloor(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !firstMiracleRoom.Value || !NetworkServer.active || SaveManager.CurrentRun == null ||
                    SaveManager.CurrentRun.GetString(FirstMiracleKey, "") != "" ||
                    !TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX || data.name == CampFloor ||
                    IsTowerBoss(data) || !TryGetVisit(data.guid, out TowerVisit visit) || visit.isCamp || visit.isBoss ||
                    visit.campGuid == null || !DungeonManager.Instance.generatedFloors.TryGetValue(visit.campGuid, out FloorData camp))
                {
                    return;
                }
                CreateFirstMiracleFloor(DungeonManager.Instance, camp, visit.originGuid, visit.returnPosition, visit.campGuid);
                SaveVisits();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] ensure first miracle floor failed: {e}");
            }
        }

        /// <summary>還沒給出去、而且屬於這座塔的奇蹟房。</summary>
        private static bool TryGetPendingFirstMiracle(string campGuid, out string guid)
        {
            guid = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetString(FirstMiracleKey, "") : "";
            return firstMiracleRoom.Value && !string.IsNullOrEmpty(guid) && guid != "done" && DungeonManager.Instance != null &&
                   DungeonManager.Instance.generatedFloors.ContainsKey(guid) &&
                   TryGetVisit(guid, out TowerVisit visit) && visit.campGuid == campGuid;
        }

        private const string BossCountSaveKey = "TempleTower_BossCount";

        /// <summary>
        /// 這座塔的王房：設定 BossFloorOverride 時固定用那張（測試用）；
        /// 否則照 BossFloorOrder 的順序，依這一局已經打倒的高塔之王數量往下輪。
        /// </summary>
        private static string ChooseBossFloor()
        {
            try { bossFloorOrder.ConfigFile.Reload(); } catch (Exception) { }
            string forced = (bossFloorOverride.Value ?? "").Trim();
            if (forced.Length > 0)
            {
                return forced;
            }
            // 一個地區一格（逗號分隔），同地區的幾個王用 | 分開。
            // 第一次輪到這一格隨機挑一個，之後每輪到一次就換下一個，所以有兩個王的地區會有兩輪。
            string[][] order = (bossFloorOrder.Value ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(slot => slot.Split('|').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray())
                .Where(slot => slot.Length > 0).ToArray();
            if (order.Length == 0)
            {
                return BossFloor;
            }
            int count = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0) : 0;
            // 照章節：第 n 座塔用目前章節第 n 關的地區（TempleTower.Stages.cs）；對不到時照下面的固定順序
            int slot = count % order.Length;
            int pass = count / order.Length;
            if (TryChapterSlot(order, count, out int chapterSlot, out int chapterPass, out StageStep step))
            {
                slot = chapterSlot;
                pass = chapterPass;
                Plugin.Log.LogInfo($"[TempleTower] boss #{count + 1} follows chapter stage {step.position}. {step.name} " +
                                   $"(HP+{step.hp}% ATK+{step.atk}% DEF+{step.def})");
            }
            string[] group = order[slot];
            // 每一局的起點隨機（存在這一局的存檔，重建塔也一樣）
            int seed = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetInt(BossSeedSaveKey, 0) : 0;
            if (seed == 0 && SaveManager.CurrentRun != null)
            {
                seed = UnityEngine.Random.Range(1, int.MaxValue);
                SaveManager.CurrentRun.SetInt(BossSeedSaveKey, seed);
            }
            int start = new System.Random(seed ^ slot * 7919).Next(group.Length);
            string chosen = group[(start + pass) % group.Length];
            // 測試用：同一格裡有指定的王房就固定挑它（不影響其他格，小王也照那一格的地區）
            string preferred = (preferBossFloor.Value ?? "").Trim();
            if (preferred.Length > 0 && group.Contains(preferred))
            {
                chosen = preferred;
            }
            Plugin.Log.LogInfo($"[TempleTower] boss #{count + 1}: slot {slot + 1}/{order.Length} " +
                               $"[{string.Join("|", group)}] pass {pass + 1} -> {chosen}");
            return chosen;
        }

        private const string BossSeedSaveKey = "TempleTower_BossSeed";

        /// <summary>石像那一關（例如鼴鼠基地）會出現的中頭目地圖。</summary>
        // 各地區的中頭目地圖（王房名稱開頭 → 那個地區的中頭目地圖）
        private static readonly (string region, string[] floors)[] RegionMinibossFloors =
        {
            ("Grassland", new[] { "Grassland_Miniboss" }),
            ("Moleland", new[] { "Moleland_MiniBoss_0", "Moleland_MiniBoss_1_Jail" }),
            ("Desert", new[] { "Desert_Miniboss" }),
            ("Library", new[] { "Library_MiniBoss" }),
            ("DeepCave", new[] { "DeepCave_Miniboss" }),
            ("QTemple", new[] { "DeepCave_Miniboss" }),   // 神殿沒有自己的中頭目地圖，洞穴的就是神殿三人組
        };
        private const string MinibossTagPrefix = "TTMB|";   // 小王圖 bossHard = "TTMB|地圖1|地圖2"

        /// <summary>王房所屬地區的中頭目地圖，寫成小王圖的標記。找不到地區就回傳 null（照舊用石像那一關）。</summary>
        private static string RegionMinibossTag(string bossFloorName)
        {
            foreach (var (region, floors) in RegionMinibossFloors)
            {
                if (bossFloorName != null && bossFloorName.StartsWith(region, StringComparison.Ordinal))
                {
                    string[] found = floors.Where(f => PrefabCatalog.Floor(f, out _) != null).ToArray();
                    if (found.Length > 0)
                    {
                        Plugin.Log.LogInfo($"[TempleTower] minibosses follow boss {bossFloorName}: {string.Join(", ", found)}");
                        return MinibossTagPrefix + string.Join("|", found);
                    }
                }
            }
            return null;
        }

        private static string[] OriginMinibossFloors(DungeonManager dungeon, FloorData originData)
        {
            // 小王圖有指定地區（跟著王走）就用那個地區的中頭目地圖
            if (originData != null && originData.bossHard != null && originData.bossHard.StartsWith(MinibossTagPrefix, StringComparison.Ordinal))
            {
                return originData.bossHard.Substring(MinibossTagPrefix.Length).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            }
            var names = new List<string>();
            try
            {
                StageEntity stage = dungeon.FindStage(originData.stageName);
                if (stage != null)
                {
                    Traverse t = Traverse.Create(stage);
                    var prefabs = new List<GameObject>();
                    foreach (string field in new[] { "randomEventFloorPrefabs", "fixedEventFloorPrefabs" })
                    {
                        if (t.Field(field).GetValue() is GameObject[] arr) prefabs.AddRange(arr);
                    }
                    foreach (string field in new[] { "essentialFloorPrefabs", "uniqueFloorPrefabs" })
                    {
                        if (t.Field(field).GetValue() is FloorGenerator[] arr) prefabs.AddRange(arr.Where(g => g != null).Select(g => g.gameObject));
                    }
                    foreach (GameObject prefab in prefabs.Where(p => p != null).Distinct())
                    {
                        FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                        if (generator != null && generator.floorThreatType == EFloorThreatType.MiniBoss &&
                            PrefabCatalog.Floor(prefab.name, out _) != null)
                        {
                            names.Add(prefab.name);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TempleTower] origin miniboss lookup failed: {e.Message}");
            }
            Plugin.Log.LogInfo($"[TempleTower] miniboss floors for stage {originData.stageName}: " +
                               (names.Count > 0 ? string.Join(", ", names) : "(none)"));
            return names.ToArray();
        }

        private static FloorData CreateEventFloor(DungeonManager dungeon, FloorData originData, string[] floorNames,
            EFloorMainEventType reward, string curse, bool miniboss = false)
        {
            string floorName = floorNames[UnityEngine.Random.Range(0, floorNames.Length)];
            GameObject prefab = PrefabCatalog.Floor(floorName, out uint assetId);
            if (prefab == null)
            {
                Plugin.Log.LogError($"[TempleTower] floor prefab '{floorName}' not found");
                return null;
            }
            // 出怪與數值加成都跟石像那層同一個關卡、同一個難度
            FloorData battle = NewFloorData(prefab, assetId, originData.stageName, originData.difficulty);
            battle.mainEventType = reward;
            if (curse != null)
            {
                battle.bossHard = curse;
            }
            if (miniboss)
            {
                battle.threatType = EFloorThreatType.MiniBoss;
            }
            addToGeneratedFloor.Invoke(dungeon, new object[] { battle });
            Plugin.Log.LogInfo($"[TempleTower] created event floor {battle.name} ({battle.guid}) reward {reward}" +
                               (curse != null ? $" curse {curse}" : "") + (miniboss ? " MINIBOSS" : "") +
                               $" (stage {battle.stageName}, difficulty {battle.difficulty})");
            return battle;
        }

        private static int floorIndex;

        private static FloorData NewFloorData(GameObject prefab, uint assetId, string stageName, int difficulty)
        {
            FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
            // 讀檔重開後 floorIndex 會從 0 開始，跟存檔裡之前建的高塔樓層撞到同一個世界位置（兩張圖疊在一起）。
            // 每次都從存檔裡已有的高塔樓層往後排。
            DungeonManager dungeon = DungeonManager.Instance;
            if (dungeon != null && dungeon.generatedFloors != null)
            {
                foreach (FloorData existing in dungeon.generatedFloors.Values)
                {
                    if (existing != null && existing.globalX == TowerMarkerX)
                    {
                        floorIndex = Math.Max(floorIndex, -40 - existing.globalY);
                    }
                }
            }
            floorIndex++;
            return new FloorData
            {
                guid = Guid.NewGuid().ToString(),
                name = generator.FloorDataName,
                stageName = stageName,
                seed = UnityEngine.Random.Range(1, int.MaxValue),
                difficulty = difficulty,
                globalX = TowerMarkerX,
                globalY = -40 - floorIndex,
                nodeProgress = -1,
                isHidden = true,
                prefabAssetId = assetId,
                hasTraveler = false,
                mainEventType = generator.floorMainEventType,
                threatType = generator.floorThreatType,
                disturbance = "",
                bossHard = "",
                connectionToOtherFloors = new string[0],
            };
        }

        // 小王地圖：神殿中頭目是終盤強度，生成後依設定調低生命與傷害
        [HarmonyPatch(typeof(EnemySpawner), nameof(EnemySpawner.OnStartServer))]
        [HarmonyPostfix]
        private static void EnemySpawner_OnStartServer_Postfix(EnemySpawner __instance)
        {
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    floor.globalX != TowerMarkerX || floor.threatType != EFloorThreatType.MiniBoss ||
                    floor.name != MinibossFloor)   // 只處理神殿的小王圖
                {
                    return;
                }
                if (ReplaceWithOriginElite(__instance, floor))
                {
                    return;
                }
                // 找不到石像那一關的精英怪時，保留神殿三人組並削弱
                __instance.OnPhaseSpawnEnd += units => WeakenMinibossUnits(units);
                Plugin.Log.LogInfo($"[TempleTower] miniboss spawner hooked on {floor.name} (temple trio, weakened)");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] miniboss hook failed: {e}");
            }
        }

        /// <summary>
        /// 把神殿小王圖的出怪換成石像那一關中頭目地圖的精英怪（eliteMonsterSpawnPool），
        /// 數值加成本來就照石像那一關。
        /// </summary>
        private static bool ReplaceWithOriginElite(EnemySpawner spawner, FloorData floor)
        {
            // 優先：中頭目地圖房間配置裡的中頭目出怪器，整組照搬（包含小怪與分階段）
            List<List<MonsterSpawnPhase>> encounters = OriginMinibossEncounters(floor);
            if (encounters.Count > 0)
            {
                List<MonsterSpawnPhase> chosen = encounters[new System.Random(floor.seed).Next(encounters.Count)];
                spawner.spawnDatasByPhase.Clear();
                spawner.spawnDatasByPhase.AddRange(chosen);
                Plugin.Log.LogInfo($"[TempleTower] miniboss replaced with encounter: " +
                    string.Join(" / ", chosen.Select(p => string.Join("+", p.spawnDatas.Select(d =>
                        $"{d.spawnEntity.name}x{d.count}{(d.monsterType == EMonsterType.Miniboss ? "(MB)" : "")}")))) +
                    $" (from {encounters.Count} candidate(s))");
                return true;
            }

            // 退路：已知的關卡中頭目（房間配置找不到時）
            if (KnownStageMinibosses.TryGetValue(floor.stageName ?? "", out string knownId))
            {
                AvatarSpawnEntity known = UnitDatabase.GetSpawnEntity(knownId);
                if (known != null)
                {
                    Vector2 pos = spawner.spawnDatasByPhase.SelectMany(p => p.spawnDatas).Select(d => d.position).FirstOrDefault();
                    var single = new MonsterSpawnPhase();
                    single.spawnDatas.Add(new MonsterSpawnData(known, 1, pos, 0f, EMonsterType.Miniboss));
                    spawner.spawnDatasByPhase.Clear();
                    spawner.spawnDatasByPhase.Add(single);
                    Plugin.Log.LogInfo($"[TempleTower] miniboss replaced with known {knownId} for stage {floor.stageName}");
                    return true;
                }
            }

            var pool = new List<AvatarSpawnEntity>();
            foreach (string name in OriginMinibossFloors(DungeonManager.Instance, floor))
            {
                GameObject prefab = PrefabCatalog.Floor(name, out _);
                var generator = prefab != null ? prefab.GetComponent<EnhancedProceduralFloorGenerator>() : null;
                if (generator != null && generator.eliteMonsterSpawnPool != null)
                {
                    pool.AddRange(generator.eliteMonsterSpawnPool.Where(e => e != null));
                }
            }
            pool = pool.Distinct().ToList();
            if (pool.Count == 0)
            {
                Plugin.Log.LogWarning($"[TempleTower] no miniboss encounter / elite pool for stage {floor.stageName}");
                return false;
            }
            AvatarSpawnEntity elite = pool[new System.Random(floor.seed).Next(pool.Count)];
            Vector2 position = spawner.spawnDatasByPhase.SelectMany(p => p.spawnDatas).Select(d => d.position).FirstOrDefault();
            var phase = new MonsterSpawnPhase();
            phase.spawnDatas.Add(new MonsterSpawnData(elite, 1, position, 0f, EMonsterType.Miniboss));
            spawner.spawnDatasByPhase.Clear();
            spawner.spawnDatasByPhase.Add(phase);
            Plugin.Log.LogInfo($"[TempleTower] miniboss replaced with {elite.name} " +
                               $"(pool: {string.Join(", ", pool.Select(e => e.name))})");
            return true;
        }

        /// <summary>
        /// 讀石像那一關中頭目地圖用到的房間配置（presetDirectory_*），
        /// 找出含中頭目（monsterType = 1）的出怪器設定，解析成出怪階段。
        /// </summary>
        private static List<List<MonsterSpawnPhase>> OriginMinibossEncounters(FloorData floor)
        {
            var result = new List<List<MonsterSpawnPhase>>();
            var seenDirs = new HashSet<string>();
            foreach (string floorName in OriginMinibossFloors(DungeonManager.Instance, floor))
            {
                GameObject prefab = PrefabCatalog.Floor(floorName, out _);
                FloorGenerator generator = prefab != null ? prefab.GetComponent<FloorGenerator>() : null;
                foreach (PresetProp prop in PresetProps(generator, seenDirs))
                {
                    List<MonsterSpawnPhase> phases = ParseMinibossSpawner(prop.options);
                    if (phases != null)
                    {
                        result.Add(phases);
                        Plugin.Log.LogInfo($"[TempleTower] miniboss encounter found in {prop.dir} / {prop.room} / {prop.id}");
                    }
                }
            }
            return result;
        }

        /// <summary>跟 EnemySpawner.Import 相同的格式；沒有中頭目時回傳 null。</summary>
        private static List<MonsterSpawnPhase> ParseMinibossSpawner(System.Xml.Linq.XElement options)
        {
            var spawn = options?.Element("enemySpawner")?.Element("spawn");
            if (spawn == null) return null;
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var phases = new List<MonsterSpawnPhase>();
            bool hasMiniboss = false;
            foreach (var phaseElement in spawn.Elements())
            {
                var phase = new MonsterSpawnPhase();
                foreach (var unit in phaseElement.Elements())
                {
                    string id = unit.Element("id")?.Value;
                    AvatarSpawnEntity entity = id != null ? UnitDatabase.GetSpawnEntity(id) : null;
                    if (entity == null) continue;
                    int.TryParse(unit.Element("count")?.Value, out int count);
                    Vector2 position = HorayUtility.ParseToVector2(unit.Element("position")?.Value ?? "0,0");
                    float.TryParse(unit.Element("delayAfterSpawn")?.Value ?? "0", System.Globalization.NumberStyles.Float, culture, out float delay);
                    var type = EMonsterType.Normal;
                    if (int.TryParse(unit.Element("monsterType")?.Value, out int t)) type = (EMonsterType)t;
                    hasMiniboss |= type == EMonsterType.Miniboss;
                    var data = new MonsterSpawnData(entity, Math.Max(1, count), position, delay, type);
                    if (unit.Element("israndomposition")?.Value == "1")
                    {
                        data.SetRandomPosition(HorayUtility.ParseToVector2(unit.Element("position2")?.Value ?? "0,0"));
                    }
                    phase.spawnDatas.Add(data);
                }
                if (phase.spawnDatas.Count > 0) phases.Add(phase);
            }
            return hasMiniboss && phases.Count > 0 ? phases : null;
        }

        private static void WeakenMinibossUnits(List<UnitAvatar> units)
        {
            float hpRatio = Mathf.Max(1, minibossHpPercent.Value) / 100f;
            int damageBonus = Mathf.Clamp(minibossDamagePercent.Value, 1, 1000) - 100;
            foreach (UnitAvatar unit in units)
            {
                if (unit == null) continue;
                unit.NetworkmaxHp = unit.maxHp * hpRatio;
                unit.SetHp(unit.MaxHp);
                if (damageBonus != 0)
                {
                    unit.AddCustomStat(ECustomStat.AllDamageBonus, damageBonus);
                }
                Plugin.Log.LogInfo($"[TempleTower] miniboss unit {unit.name} ({unit.monsterType}) HP -> {unit.MaxHp:0}, damage {damageBonus:+0;-0}%");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>有玩家能用石板（解鎖了石板能力）。</summary>
        private static bool TabletUseful() =>
            PlayerSpawner.MultiplayerList.Any(p => p != null && p.PlayerAvatar != null && p.PlayerAvatar.GetCustomStat(ECustomStat.TABLET) > 0);

        /// <summary>要能用石板才有意義的獎勵：石板、附魔。</summary>
        private static bool IsTabletReward(EFloorMainEventType reward) =>
            reward == EFloorMainEventType.StoneTablet || reward == EFloorMainEventType.Enchant;

        /// <summary>有玩家手上的武器還能在鐵砧強化（原版強化清單不是空的）。查不到就當可以。</summary>
        private static bool AnvilUseful()
        {
            try
            {
                return PlayerSpawner.MultiplayerList.Any(p =>
                {
                    WeaponControllerSimple controller = p != null && p.PlayerAvatar != null ? p.PlayerAvatar.GetComponent<WeaponControllerSimple>() : null;
                    WeaponSimple weapon = controller != null ? controller.currentWeapon : null;
                    if (weapon == null) return false;
                    var list = WeaponDatabase.GetWeaponEnhancements(weapon.entityId);
                    return list != null && list.Count > 0;
                });
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
