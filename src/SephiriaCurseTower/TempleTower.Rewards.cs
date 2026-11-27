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
        // 女巫帽商人：賣「女巫帽物品」（紅蘑菇、各種徽章、轉換之書…），一般商人和掉落都拿不到。
        // 用特殊代號，實際的 SocialID 是「頭像上有 UnitAI_WitchHat 的那個」
        private const string WitchHatMerchantId = "@WITCHHAT";
        // 獎勵房的商人：女巫帽商人或旅人藥水商人塔茲，用房間種子二選一
        private static readonly string[] RewardMerchantIds = { WitchHatMerchantId, "Traveler_Merchant_Taz" };

        /// <summary>
        /// 照原版 SpawnTravelers 生出一個商人 NPC（伺服器端）。
        /// track 會收到商人和他的攤位，讓呼叫端登記給樓層；不傳就不登記（除錯用）。
        /// </summary>
        private static GameObject SpawnMerchantNpc(string socialId, Vector3 spot, int seed, Action<GameObject> track = null)
        {
            SocialIDEntity entity = socialId == WitchHatMerchantId
                ? PrefabCatalog.Social(s => s.avatarPrefab != null && s.avatarPrefab.GetComponent<UnitAI_WitchHat>() != null)
                : PrefabCatalog.Social(socialId);
            if (entity == null || entity.avatarPrefab == null)
            {
                Plugin.Log.LogWarning($"[TempleTower] merchant {socialId} not found");
                return null;
            }
            // 女巫帽商人自己會生專用的攤位並放商品，不用另外給
            bool witchHat = entity.avatarPrefab.GetComponent<UnitAI_WitchHat>() != null;
            if (witchHat) Plugin.Log.LogInfo($"[TempleTower] witch hat merchant is {entity.name}");
            // 商品放在腳下的攤位（Safe）裡。遊戲會找 10 格內最近的攤位，附近有別的商人時會搶到人家的，
            // 所以先在正下方放一張自己的攤位（距離 0，一定最近）
            GameObject matPrefab = witchHat ? null : PrefabCatalog.Prop("Mat_TravelerMerchant");
            if (matPrefab != null)
            {
                GameObject stall = UnityEngine.Object.Instantiate(matPrefab, spot, Quaternion.identity);
                NetworkServer.Spawn(stall);
                track?.Invoke(stall);
            }
            return SpawnSocialNpc(entity, spot, seed, track);
        }

        /// <summary>
        /// 照原版 SpawnTravelers 生出一個 SocialID 的 NPC（伺服器端）：生成、陣營、補滿血、設定身分（對話角色、商店）。
        /// track 會收到 NPC（和原版自己生的攤位），讓呼叫端登記給樓層。
        /// </summary>
        private static GameObject SpawnSocialNpc(SocialIDEntity entity, Vector3 spot, int seed, Action<GameObject> track = null)
        {
            GameObject obj = UnityEngine.Object.Instantiate(entity.avatarPrefab, spot, Quaternion.identity);
            NetworkServer.Spawn(obj);
            track?.Invoke(obj);
            UnitAvatar avatar = obj.GetComponent<UnitAvatar>();
            if (avatar != null)
            {
                avatar.SetRandomID(seed);
                if (entity.startingFaction != null) avatar.ChangeFaction(entity.startingFaction.name);
                avatar.HealPercent(100f);
            }
            // 原版 SpawnTravelers 最後會設定身分（商店類型、資金、對話角色），沒有這步就不能互動、也沒有商店。
            // npcRole 是 XNode 型別，這裡不直接引用，用反射取名稱
            UnitAI_NewBasic ai = obj.GetComponent<UnitAI_NewBasic>();
            if (ai != null)
            {
                UnityEngine.Object role = Traverse.Create(entity).Field("npcRole").GetValue() as UnityEngine.Object;
                ai.SetSocialID(socialID: entity.name, nameSource: entity.aName.key, personality: entity.personality,
                    alignment: entity.alignment, roleName: role != null ? role.name : "",
                    merchant: entity.proceduralMerchantType, startingMoney: entity.startingMoney, startingItems: entity.startingItems);
                // 原版 SocialAvatarSpawer 也會套用 SocialID 指定的和平行為（例如待在原地），沒套的話是預設的四處亂晃
                if (entity.overridePeacrfulAIType) ai.peacefulAIType = entity.peacefulAIType;
                // 女巫帽商人的攤位是自己生的，原版找不到攤位時也會另外生一張，都要算進去
                if (ai.NetworkMySafe != null) track?.Invoke(ai.NetworkMySafe.gameObject);
            }
            return obj;
        }

        private static System.Collections.IEnumerator RemoveAnvilsLater(FloorGenerator floor)
        {
            // 網路物件可能比 SetFloorFinalized 晚生成，等一下再找
            for (int attempt = 0; attempt < 5; attempt++)
            {
                yield return new WaitForSeconds(0.3f);
                if (floor == null) yield break;
                var anvils = UnityEngine.Object.FindObjectsByType<Anvil>(FindObjectsSortMode.None).Where(a => a != null && FindFloorOf(a) == floor).ToList();
                foreach (Anvil anvil in anvils)
                {
                    // 主機：有網路身分的用 NetworkServer.Destroy；客戶端只刪自己這一份
                    if (NetworkServer.active && anvil.GetComponent<NetworkIdentity>() != null) NetworkServer.Destroy(anvil.gameObject);
                    else UnityEngine.Object.Destroy(anvil.gameObject);
                }
                if (anvils.Count > 0)
                {
                    Plugin.Log.LogInfo($"[TempleTower] reward room {floor.guid}: removed {anvils.Count} anvil(s)");
                    yield break;
                }
            }
            Plugin.Log.LogWarning($"[TempleTower] reward room {floor.guid}: no anvil found to remove");
        }

        private const string SapphireTakenKey = "TempleTower_SapphireTaken";

        /// <summary>接了有樹根獎勵的任務（主要獎勵或詛咒的第二份）：這一局之後的看板不再出現樹根。</summary>
        private static void MarkSapphireTaken(FloorData floor)
        {
            if (SaveManager.CurrentRun == null || floor.globalX != TowerMarkerX)
            {
                return;
            }
            bool hasSapphire = floor.mainEventType == EFloorMainEventType.Sapphire ||
                               (TryGetSecondReward(floor, out EFloorMainEventType second, out _) && second == EFloorMainEventType.Sapphire);
            if (hasSapphire && SaveManager.CurrentRun.GetInt(SapphireTakenKey, 0) == 0)
            {
                SaveManager.CurrentRun.SetInt(SapphireTakenKey, 1);
                Plugin.Log.LogInfo($"[TempleTower] sapphire (miracle) reward taken on {floor.name}; no more sapphire this run");
            }
        }

        /// <summary>
        /// 掉錢倍率 = max(EnemyMoneyPercent, 目前根之退等級總和 × EnemyMoneyPercentPerShard)：保底原版，勾越多掉越多。
        /// 技術上不能當詛咒的不算（NeverCurses：偽先鋒、戰鬥姿態、心之重擔），其他都算（含 CursePool 關掉的），城裡勾的和詛咒加的都算。
        /// </summary>
        private static int CurrentEnemyMoneyPercent()
        {
            DungeonManager dungeon = DungeonManager.Instance;
            int levels = 0;
            if (dungeon != null)
            {
                foreach (KeyValuePair<string, int> shard in dungeon.hardModeShardLevels)
                {
                    if (!NeverCurses.Contains(shard.Key)) levels += Math.Max(0, shard.Value);
                }
            }
            return Math.Max(enemyMoneyPercent.Value, levels * enemyMoneyPercentPerShard.Value);
        }

        private static readonly HashSet<int> moneyLogged = new HashSet<int>();

        /// <summary>進塔裡的戰鬥圖時重新讀設定（改了倍率不用重開遊戲），並記下這張圖的倍率。</summary>
        private static void LogMoneyPercent(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !NetworkServer.active || !TryGetFloorData(floor, out FloorData data) ||
                    data.globalX != TowerMarkerX || data.name == CampFloor || !moneyLogged.Add(floor.GetInstanceID()))
                {
                    return;
                }
                try { enemyMoneyPercent.ConfigFile.Reload(); } catch (Exception) { }
                Plugin.Log.LogInfo($"[TempleTower] enemy money on {data.name}: {CurrentEnemyMoneyPercent()}% " +
                                   $"(max of base {enemyMoneyPercent.Value}% and {enemyMoneyPercentPerShard.Value}% per shard level)");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TempleTower] money percent log failed: {e.Message}");
            }
        }

        // 塔裡的怪掉比較多錢：神殿戰鬥圖是設計好的地圖，沒有原版一般樓層的金錢箱子。
        // 原版每隻怪 50% 機率掉 dropMoney × randomDropMoneyPercent%（增殖讓怪變多時百分比會平分），這裡只乘上倍率。
        [HarmonyPatch(typeof(DropItemOnDie), "DropItems")]
        [HarmonyPrefix]
        private static void DropItemOnDie_DropItems_Prefix(DropItemOnDie __instance)
        {
            try
            {
                if (!enabled.Value || !NetworkServer.active ||
                    !TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    floor.globalX != TowerMarkerX || floor.name == CampFloor)
                {
                    return;
                }
                int percent = CurrentEnemyMoneyPercent();
                if (percent != 100)
                {
                    __instance.randomDropMoneyPercent *= Mathf.Max(0, percent) / 100f;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] enemy money bonus failed: {e}");
            }
        }

        // ---------- 詛咒事件的第二份獎勵 ----------

        private static GameObject RewardPrefab(NodeBasedRewardSpawner spawner, EFloorMainEventType type)
        {
            switch (type)
            {
                case EFloorMainEventType.Anvil: return spawner.anvil;
                case EFloorMainEventType.Charm: return spawner.charm;
                case EFloorMainEventType.EXP: return spawner.exp;
                case EFloorMainEventType.HP: return spawner.hp;
                case EFloorMainEventType.MaxHP: return spawner.maxHp;
                case EFloorMainEventType.Miracle: return spawner.miracle;
                case EFloorMainEventType.Money: return spawner.money;
                case EFloorMainEventType.StoneTablet: return spawner.stoneTablet;
                case EFloorMainEventType.Dice: return spawner.dice;
                case EFloorMainEventType.Enchant: return spawner.enchantSpawner;
                case EFloorMainEventType.Sapphire: return spawner.sapphireChest;
                case EFloorMainEventType.InventoryStorage: return spawner.inventoryStorage;
                default: return null;
            }
        }

        // 看板抽到背包當主要獎勵：神殿戰鬥圖的獎勵生成器沒有設定 inventoryStorage，原版 SpawnReward 會什麼都不生就結束。
        // 生成前把背包光球補進這個生成器（場上的實體，不是 prefab），之後交給原版生成
        private static readonly HashSet<int> backpackSpawnerFilled = new HashSet<int>();

        [HarmonyPatch(typeof(NodeBasedRewardSpawner), nameof(NodeBasedRewardSpawner.SpawnReward))]
        [HarmonyPrefix]
        private static void SpawnReward_Prefix(NodeBasedRewardSpawner __instance, FloorGenerator floorGenerator)
        {
            try
            {
                if (!enabled.Value || __instance.inventoryStorage != null || floorGenerator == null ||
                    floorGenerator.floorMainEventType != EFloorMainEventType.InventoryStorage ||
                    !TryGetFloorData(floorGenerator, out FloorData floor) || floor.globalX != TowerMarkerX)
                {
                    return;
                }
                // 神殿戰鬥圖有兩個生成器（2026-11-22 實測兩個都補會生兩顆）。只補有設定一般獎勵（護符）的那個，
                // 也就是其他主要獎勵實際生成的那個；一層最多補一次
                if (RewardPrefab(__instance, EFloorMainEventType.Charm) == null || !backpackSpawnerFilled.Add(floorGenerator.GetInstanceID()))
                {
                    return;
                }
                __instance.inventoryStorage = PrefabCatalog.Reward(EFloorMainEventType.InventoryStorage);
                if (__instance.inventoryStorage != null)
                    Plugin.Log.LogInfo($"[TempleTower] backpack reward on {floor.name}: using {__instance.inventoryStorage.name} (spawner {__instance.name}, timing {__instance.rewardSpawnTiming})");
                else
                    Plugin.Log.LogWarning($"[TempleTower] backpack reward on {floor.name}: no InventoryOrb prefab found");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] backpack reward setup failed: {e}");
            }
        }

        [HarmonyPatch(typeof(NodeBasedRewardSpawner), nameof(NodeBasedRewardSpawner.SpawnReward))]
        [HarmonyPostfix]
        private static void SpawnReward_Postfix(NodeBasedRewardSpawner __instance, FloorGenerator floorGenerator)
        {
            try
            {
                if (!TryGetFloorData(floorGenerator, out FloorData floor) ||
                    !TryGetSecondReward(floor, out EFloorMainEventType second, out bool inRoom) || inRoom ||
                    !extraRewardSpawned.Add(floorGenerator.GetInstanceID()))
                {
                    return;
                }
                GameObject prefab = RewardPrefab(__instance, second);
                if (prefab == null) prefab = PrefabCatalog.Reward(second);   // 例如背包：這個生成器沒設定，改從其他來源找
                if (prefab == null)
                {
                    Plugin.Log.LogWarning($"[TempleTower] no reward prefab for {second}");
                    return;
                }
                // 各玩家用同一個種子，非網路物件的隨機結果才會一致
                var rand = new System.Random(floorGenerator.seed ^ 0x5EED);
                Vector3 position = __instance.transform.position + ExtraRewardOffset;
                if (!prefab.GetComponent<NetworkIdentity>())
                {
                    GameObject reward = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity, __instance.transform);
                    foreach (IRandomID id in reward.GetComponents<IRandomID>()) id.SetRandomID(rand.Next());
                }
                else if (__instance.isServer)
                {
                    GameObject reward = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
                    foreach (IRandomID id in reward.GetComponents<IRandomID>()) id.SetRandomID(rand.Next());
                    NetworkServer.Spawn(reward);
                    floorGenerator.floorRelatedNetworkObjects.Add(reward);
                }
                Plugin.Log.LogInfo($"[TempleTower] extra reward {second} spawned on {floor.name}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] extra reward failed: {e}");
            }
        }

        // ---------- 事件圖：金錢箱子 ----------

        private static readonly HashSet<int> goldBoxesPlaced = new HashSet<int>();

        /// <summary>
        /// 原版程序生成的樓層每層會把 2 個（minCommonRewardProp）可破壞物換成金錢箱子；
        /// 神殿的戰鬥圖是設計好的，沒有這一步，所以塔裡沒有賺錢的手段。這裡照原版的做法補上：
        /// 有可破壞物就挑幾個換掉，不夠的話放在獎勵生成器附近。
        /// </summary>
        private static void PlaceGoldBoxes(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !NetworkServer.active || goldBoxesPerFloor.Value <= 0 ||
                    !TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX ||
                    data.name == CampFloor || data.threatType == EFloorThreatType.Boss ||
                    !goldBoxesPlaced.Add(floor.GetInstanceID()))
                {
                    return;
                }
                var rand = new System.Random(data.seed);
                var props = Traverse.Create(floor).Field("allProps").GetValue<List<GameObject>>() ?? new List<GameObject>();
                List<BreakableProp> breakables = props.Where(p => p != null)
                    .Select(p => p.GetComponent<BreakableProp>())
                    .Concat(floor.GetComponentsInChildren<BreakableProp>(false))
                    .Where(b => b != null && b.GetType() == typeof(BreakableProp))
                    .Distinct()
                    .ToList();
                int replaced = 0, placed = 0;
                for (int n = 0; n < goldBoxesPerFloor.Value; n++)
                {
                    PropEntity gold = PropDatabase.GetRandomGoldBreakable(rand);
                    if (gold == null)
                    {
                        break;
                    }
                    if (breakables.Count > 0)
                    {
                        BreakableProp old = breakables[rand.Next(breakables.Count)];
                        breakables.Remove(old);
                        floor.CreateProp(old.RandomID, gold, old.transform.position, Vector3.one, null, null);
                        floor.DestroyProp(old.gameObject);
                        replaced++;
                    }
                    else
                    {
                        Vector3 center = floor.GetComponentsInChildren<NodeBasedRewardSpawner>(true).FirstOrDefault()?.transform.position
                                         ?? floor.transform.position;
                        float angle = (float)(rand.NextDouble() * Math.PI * 2);
                        Vector3 position = center + new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * 3.5f;
                        floor.CreateProp(rand.Next(1, int.MaxValue), gold, position, Vector3.one, null, null);
                        placed++;
                    }
                }
                Plugin.Log.LogInfo($"[TempleTower] gold boxes on {data.name}: {replaced} replaced breakable(s), {placed} placed near reward " +
                                   $"({breakables.Count + replaced} breakable(s) found)");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[TempleTower] gold boxes failed: {ex}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 戰鬥區清場獎勵：第一座塔不出分解站 ----------
        // 原版 BattleZone 清場時：擲骰 > rewardChance 才給，從 rewardPrefabs 隨機一個
        // （神殿戰鬥房：幸運祭壇、附魔祭壇、隱藏房獎勵、分解站）。第一座塔（還沒打倒任何高塔之王）把分解站從這一場的清單拿掉。
        private static ConfigEntry<bool> noSalvageFirstTower;
        private static ConfigEntry<bool> clearRewardSecondRoll;

        private static void BindClearRewardConfig(ConfigFile config)
        {
            noSalvageFirstTower = config.Bind("TempleTower", "NoSalvageFirstTower", true,
                "第一座塔的戰鬥清場獎勵不會出現分解站（改從其他清場獎勵裡抽）。");
            clearRewardSecondRoll = config.Bind("TempleTower", "ClearRewardCurseReroll", true,
                "詛咒任務的戰鬥清場獎勵沒擲到時，依詛咒層數（+N）重擲 N 次，擲到為止（每次約 67%）。一般任務照原版只擲一次。同一層結果仍然固定。");
        }

        [HarmonyPatch(typeof(BattleZone), "OnClear")]
        [HarmonyPrefix]
        private static void BattleZone_OnClear_Prefix(BattleZone __instance)
        {
            try
            {
                if (!enabled.Value || !NetworkServer.active || __instance.rewardPrefabs == null || __instance.rewardPrefabs.Count == 0) return;
                FloorGenerator floor = FindFloorOf(__instance);
                if (!TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX) return;

                // 第一座塔：分解站從清單拿掉
                if (noSalvageFirstTower.Value && TowerRound() == 0)
                {
                    int removed = __instance.rewardPrefabs.RemoveAll(p => p != null && p.GetComponentsInChildren<SalvageStation>(true).Length > 0);
                    if (removed > 0)
                    {
                        Plugin.Log.LogInfo($"[TempleTower] first tower: salvage station removed from clear rewards on {floor.name} " +
                                           $"(left: {string.Join(", ", __instance.rewardPrefabs.Select(p => p != null ? p.name : "null"))})");
                    }
                }

                // 詛咒任務：清場獎勵沒擲到時，依這個詛咒的層數（+N）重擲 N 次，擲到為止。
                // 先照原版的種子算第一次，沒過就用其他固定種子重擲；擲到就讓原版這次一定給（同一層結果仍然固定）
                if (clearRewardSecondRoll.Value && __instance.spawner != null &&
                    TryGetCurse(data, out string curseKey, out _, out int cursePoints, out _) && cursePoints > 0)
                {
                    int seed = __instance.spawner.RandomID;
                    if (new System.Random(seed).NextDouble() > __instance.rewardChance)
                    {
                        Plugin.Log.LogInfo($"[TempleTower] clear reward on {floor.name} ({curseKey} +{cursePoints}): first roll hit");
                    }
                    else
                    {
                        int hitAt = 0;
                        for (int i = 1; i <= cursePoints; i++)
                        {
                            if (new System.Random(unchecked(seed ^ (0x2E2011 * i))).NextDouble() > __instance.rewardChance)
                            {
                                hitAt = i;
                                break;
                            }
                        }
                        Plugin.Log.LogInfo($"[TempleTower] clear reward on {floor.name} ({curseKey} +{cursePoints}): first roll missed, " +
                                           (hitAt > 0 ? $"reroll #{hitAt} hit" : $"all {cursePoints} reroll(s) missed"));
                        if (hitAt > 0) __instance.rewardChance = -1f;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] clear reward adjust failed: {e}");
            }
        }
    }
}
