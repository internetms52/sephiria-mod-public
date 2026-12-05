using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 獎勵水晶：分類先骰（docs/category-draw.md） ----------
        // 塔裡的獎勵水晶（含看板的神器獎勵、王的水晶）改用 CategoryDraw 抽神器，塔外照原版，沒有開關。
        // 做法：照抄原版 Sephirite.GenerateItems 的篩選建候選池，只換掉「每一格抽哪一件」。
        //   - 原版先擲一次決定水晶內容：只有石板 → 整顆照原版（這裡不接手）；
        //     神器石板混合 → 每一格先照原版擲，抽到石板就保留，抽到神器就丟掉、改用分類先骰重抽（石板佔比 = 原版）。
        //   - 稀有度照樣用 Sephirite.RarityDice，所以詛咒幸運（CurseLuck 的 RarityDice prefix）照樣有效。
        //   - 結果先放在暫存，全部抽完才寫進水晶；中途出錯就整顆交回原版，不會半套。
        // 優先序放低：CurseLuck（設定詛咒幸運）和 SephiriteLog（記錄是否第一次生成）的 prefix 要先跑。

        [HarmonyPatch(typeof(Sephirite), nameof(Sephirite.GenerateItems))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Sephirite_GenerateItems_CategoryDraw_Prefix(Sephirite __instance, GameObject actor)
        {
            try
            {
                if (!enabled.Value || !NetworkServer.active || __instance == null || actor == null ||
                    __instance.isGenerated || __instance.isAcquired)
                {
                    return true;
                }
                FloorGenerator floor = FindFloorOf(__instance);
                if (!TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX) return true;
                return !GenerateSephiriteByCategory(__instance, actor, floor);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[CategoryDraw] crystal failed, using vanilla: {e}");
                return true;
            }
        }

        /// <summary>照原版產生選項，但神器用分類先骰。回傳 false = 這顆不接手（呼叫端走原版）。</summary>
        private static bool GenerateSephiriteByCategory(Sephirite crystal, GameObject actor, FloorGenerator floor)
        {
            Sephirite.Type type = crystal.type;
            System.Random random = new System.Random(crystal.CurrentSeed);
            UnitAvatar avatar = actor.GetComponent<UnitAvatar>();
            PlayerSpawner spawner = actor.GetComponent<PlayerSpawner>();
            if (avatar == null || spawner == null || avatar.Inventory == null) return false;
            GridInventory inventory = avatar.Inventory;

            // 格數（原版：列出來的種類都是 5，其他 3；暈眩詛咒減、EXTRAITEMCHOICES 加）
            int slots = 3;
            switch (type)
            {
                case Sephirite.Type.NORMAL:
                case Sephirite.Type.BIG:
                case Sephirite.Type.BOSS:
                case Sephirite.Type.TABLET:
                case Sephirite.Type.CHARM:
                case Sephirite.Type.TABLET_BOSS:
                    slots = 5;
                    break;
            }
            if (DungeonManager.Instance != null && DungeonManager.Instance.hardModeEnvironment.TryGetValue("DIZZINESS", out int dizziness))
            {
                slots -= dizziness;
            }
            slots += avatar.GetCustomStatUnsafe("EXTRAITEMCHOICES");

            WeaponControllerSimple weapon = avatar.GetComponent<WeaponControllerSimple>();
            bool canUseTablets = avatar.GetCustomStat(ECustomStat.TABLET) > 0;

            // 原版的內容擲（亂數第一個）：< 0.7 只有神器、0.7～0.9 混合、≥ 0.9 只有石板
            double contentRoll = random.NextDouble();
            if (type == Sephirite.Type.TABLET || type == Sephirite.Type.TABLET_BOSS)
            {
                contentRoll = 1.0;
            }
            else if (!canUseTablets || type == Sephirite.Type.CHARM || type == Sephirite.Type.BOSS)
            {
                contentRoll = 0.0;
            }
            if (contentRoll >= 0.9) return false;   // 沒有神器：整顆照原版

            float luck = avatar.GetCustomStat(ECustomStat.Luck) / 100f;

            List<WeightedItem> charms = CollectSephiriteCharms(avatar, spawner, crystal.appearedItems, random);
            if (charms.Count == 0) return false;   // 沒有神器可抽：照原版
            var byRarity = new Dictionary<EItemRarity, WeightedItemSelector>();
            foreach (WeightedItem entry in charms)
            {
                if (!byRarity.ContainsKey(entry.item.rarity)) byRarity.Add(entry.item.rarity, new WeightedItemSelector());
                byRarity[entry.item.rarity].AddItem(entry);
            }

            // 混合水晶：石板跟神器在同一個稀有度池（原版權重 = 基準值）
            var tablets = new HashSet<int>();
            if (contentRoll > 0.7 && canUseTablets)
            {
                foreach (int id in spawner.unlockedStoneTablets)
                {
                    ItemEntity tablet = ItemDatabase.FindItemById(id);
                    if (!tablet || crystal.appearedItems.Contains(tablet.id)) continue;
                    if (!byRarity.ContainsKey(tablet.rarity)) byRarity.Add(tablet.rarity, new WeightedItemSelector());
                    byRarity[tablet.rarity].AddItem(new WeightedItem(tablet, KeywordDatabase.GetConstValue("defaultItemDropWeight")));
                    tablets.Add(tablet.id);
                }
            }

            string ticketTable = CategoryDraw.DescribeTickets(CategoryDraw.Tickets(charms, inventory));
            EItemRarity RollRarity() => Sephirite.RarityDice(type, random, luck);

            // ---- 每一格 ----
            var picked = new List<ItemEntity>();
            var notes = new List<string>();
            for (int i = 0; i < slots; i++)
            {
                ItemEntity item = null;
                string note;
                if (tablets.Count > 0)
                {
                    // 混合：先照原版擲，石板就保留
                    WeightedItem? vanilla = VanillaSlot(byRarity, RollRarity, random);
                    if (vanilla == null) break;
                    if (tablets.Contains(vanilla.Value.item.id)) item = vanilla.Value.item;
                }
                if (item != null)
                {
                    note = "tablet";
                }
                else if (CategoryDraw.TryDraw(random, charms, inventory, RollRarity, out WeightedItem drawn, out string ticket))
                {
                    item = drawn.item;
                    note = ticket;
                }
                else
                {
                    // 分類抽不出來（安全網）：這一格照原版
                    WeightedItem? vanilla = VanillaSlot(byRarity, RollRarity, random);
                    if (vanilla == null) break;
                    item = vanilla.Value.item;
                    note = "vanilla-fallback";
                }
                RemoveCandidate(byRarity, charms, item);
                picked.Add(item);
                notes.Add($"{note}/{item.rarity}:'{SafeName(item)}'");
            }
            if (picked.Count == 0) return false;

            // ---- 寫進水晶（跟原版一樣：選項、最近出現過的清單、已生成）----
            foreach (ItemEntity item in picked)
            {
                crystal.rewards.Add(new SephiriteRewardMetadata(ItemDatabase.GenerateInstanceID(random), item.id));
                crystal.appearedItems.Enqueue(item.id);
                if (crystal.appearedItems.Count > crystal.appearLimit) crystal.appearedItems.Dequeue();
            }
            crystal.NetworkisGenerated = true;

            Plugin.Log.LogInfo($"[CategoryDraw] {type} on {floor.name} (content {(tablets.Count > 0 ? "mixed" : "charms")}, luck {luck * 100:0}): " +
                               string.Join(", ", notes));
            Plugin.Log.LogInfo($"[CategoryDraw]   tickets: {ticketTable}");
            return true;
        }

        /// <summary>
        /// 獎勵水晶的神器候選（照抄原版 GenerateItems 的篩選，含「額外傷害類隨機留一件」，會用掉 random 一次）。
        /// 權重是原版 GetItemDropWeight，≤ 0 的不列（跟 WeightedItemSelector.AddItem 一樣）。
        /// </summary>
        private static List<WeightedItem> CollectSephiriteCharms(UnitAvatar avatar, PlayerSpawner spawner, IEnumerable<int> appeared, System.Random random)
        {
            GridInventory inventory = avatar.Inventory;
            WeaponControllerSimple weapon = avatar.GetComponent<WeaponControllerSimple>();
            var charms = new List<WeightedItem>();
            var connectedUnique = new List<ItemEntity>();
            var extraDamage = new List<ItemEntity>();
            foreach (int id in new List<int>(spawner.unlockedCharms))
            {
                ItemEntity item = ItemDatabase.FindItemById(id);
                if (!item || appeared.Contains(item.id) || item.IsDisabledFor(avatar)) continue;
                if (item.isDual)
                {
                    // 獎勵水晶：羈絆任一邊有啟動就能出
                    bool anyActive = false;
                    foreach (string category in item.categories)
                    {
                        ComboEffectBase combo = inventory.FindComboEffect(category);
                        if (combo && combo.isEnabled && combo.lastAppliedComboEffectCount > 0)
                        {
                            anyActive = true;
                            break;
                        }
                    }
                    if (!anyActive) continue;
                }
                if (!item.resourcePrefab || !item.resourcePrefab.TryGetComponent(out Charm_Basic charm)) continue;
                if (inventory.HasItem(item, out _, out _, out _))
                {
                    if (charm.isUniqueEffect && charm.connectedUniqueItems.Count > 0)
                    {
                        connectedUnique.AddRange(charm.connectedUniqueItems);
                    }
                    if (inventory.uniquePairCount > 0)
                    {
                        Charm_Basic owned = null;
                        foreach (Charm_Basic c in inventory.charms.Values)
                        {
                            if (c && c.Item != null && c.Item.EntityID == item.id)
                            {
                                owned = c;
                                break;
                            }
                        }
                        if (owned && owned.IsUniquePairLevelMaxed) continue;
                    }
                    else if (charm.isUniqueEffect)
                    {
                        continue;
                    }
                }
                if (item.cannotBeReward || !charm.IsAdvancedUnlockedFor(avatar)) continue;
                int weight = inventory.GetItemDropWeight(item);
                if (charm.isWeaponRelatedCharm &&
                    !(weapon && weapon.currentWeapon && charm.relatedWeapon == weapon.currentWeapon.weaponType))
                {
                    continue;
                }
                if (weight > 0) charms.Add(new WeightedItem(item, weight));   // 跟 WeightedItemSelector.AddItem 一樣，權重 ≤ 0 不進池
                if (item.isExtraDamage) extraDamage.Add(item);
            }
            // 額外傷害類：隨機留一件，其他移除（原版，用同一個亂數）
            if (extraDamage.Count > 0)
            {
                ItemEntity keep = extraDamage.GetRandom(random);
                foreach (ItemEntity item in extraDamage)
                {
                    if (item.id != keep.id) charms.RemoveAll(w => w.item.id == item.id);
                }
            }
            foreach (ItemEntity item in connectedUnique)
            {
                charms.RemoveAll(w => w.item.id == item.id);
            }
            return charms;
        }

        // ---------- 開發用：模擬（DebugTools 開啟時 Ctrl+F12）----------

        /// <summary>
        /// 用目前玩家的狀態建一顆一般水晶（NORMAL）的神器候選，模擬很多格（每格獨立、不移除），
        /// 記下每支籤的實際命中率 vs 預期佔比、各稀有度、多標籤和羈絆出現的比例，再跟原版比（同一批候選的精確機率）。只算神器，不含石板。
        /// </summary>
        internal static void SimulateCategoryDraw(int slots = 20000)
        {
            try
            {
                PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                PlayerSpawner spawner = player != null ? player.GetComponent<PlayerSpawner>() : null;
                if (player == null || spawner == null || player.Inventory == null)
                {
                    Plugin.Log.LogWarning("[CategoryDraw] simulate: no player");
                    return;
                }
                var random = new System.Random(12345);
                List<WeightedItem> charms = CollectSephiriteCharms(player, spawner, new List<int>(), random);
                List<KeyValuePair<string, int>> tickets = CategoryDraw.Tickets(charms, player.Inventory);
                int total = tickets.Sum(t => t.Value);
                float luck = player.GetCustomStat(ECustomStat.Luck) / 100f;
                EItemRarity RollRarity() => Sephirite.RarityDice(Sephirite.Type.NORMAL, random, luck);

                var hits = new Dictionary<string, int>();
                var rarities = new Dictionary<EItemRarity, int>();
                int bonds = 0, multi = 0, failed = 0;
                for (int i = 0; i < slots; i++)
                {
                    if (!CategoryDraw.TryDraw(random, charms, player.Inventory, RollRarity, out WeightedItem drawn, out string ticket))
                    {
                        failed++;
                        continue;
                    }
                    hits[ticket] = hits.TryGetValue(ticket, out int h) ? h + 1 : 1;
                    rarities[drawn.item.rarity] = rarities.TryGetValue(drawn.item.rarity, out int r) ? r + 1 : 1;
                    if (CategoryDraw.IsMultiTag(drawn.item))
                    {
                        multi++;
                        if (drawn.item.isDual) bonds++;
                    }
                }
                Plugin.Log.LogInfo($"[CategoryDraw] ===== simulate {slots} NORMAL slot(s), luck {luck * 100:0}, {charms.Count} candidate(s), failed {failed} =====");
                foreach (KeyValuePair<string, int> t in tickets)
                {
                    int got = hits.TryGetValue(t.Key, out int g) ? g : 0;
                    int count = charms.Count(w => CategoryDraw.InTicket(w.item, t.Key));
                    Plugin.Log.LogInfo($"[CategoryDraw]   {t.Key,-12} weight {t.Value,2}  expected {100.0 * t.Value / total,5:0.0}%  actual {100.0 * got / slots,5:0.0}%  ({count} item(s))");
                }
                Plugin.Log.LogInfo("[CategoryDraw]   rarity: " + string.Join(", ",
                    rarities.OrderBy(k => k.Key).Select(k => $"{k.Key} {100.0 * k.Value / slots:0.0}%")));
                Plugin.Log.LogInfo($"[CategoryDraw]   multi-tag drawn: {multi} slot(s) ({100.0 * multi / slots:0.0}%), bonds {bonds} ({100.0 * bonds / slots:0.00}%); " +
                                   "multi-tag candidates: " + string.Join(", ", charms.Where(w => CategoryDraw.IsMultiTag(w.item))
                                       .Select(w => $"'{SafeName(w.item)}'{(w.item.isDual ? "(bond)" : "")} w{w.weight}")));

                // 跟原版比（精確機率，同一批候選）：原版 = 全部候選一起擲稀有度，再按權重抽
                Dictionary<EItemRarity, double> odds = CategoryDraw.SampleRarityOdds(r => Sephirite.RarityDice(Sephirite.Type.NORMAL, r, luck));
                void Compare(string label, Func<ItemEntity, bool> match)
                {
                    double v = CategoryDraw.VanillaSlotChance(charms, odds, match);
                    double c = CategoryDraw.CategorySlotChance(charms, player.Inventory, odds, match);
                    Plugin.Log.LogInfo($"[CategoryDraw]   vs vanilla per slot: {label,-24} vanilla {100 * v,6:0.00}%  new {100 * c,6:0.00}%  x{(v > 0 ? c / v : 0):0.00}");
                }
                Compare("any bond", i => i.isDual);
                Compare("regular multi-tag", i => CategoryDraw.IsMultiTag(i) && !i.isDual);
                Compare("rare or better", i => i.rarity == EItemRarity.Rare || i.rarity == EItemRarity.Legend);
                Compare("legend", i => i.rarity == EItemRarity.Legend);
                foreach (WeightedItem w in charms.Where(w => w.item.isDual && w.weight >= 10).OrderByDescending(w => w.weight))
                {
                    int id = w.item.id;
                    Compare($"{SafeName(w.item)} (w{w.weight})", i => i.id == id);
                }

                // 每個分類一行（多標籤算進它每一個分類）；有放正果串的分類再展開裡面每一件
                foreach (KeyValuePair<string, int> t in tickets)
                {
                    string cat = t.Key;
                    Compare(cat, i => CategoryDraw.InTicket(i, cat));
                }
                foreach (KeyValuePair<string, int> t in tickets)
                {
                    string cat = t.Key;
                    if (!player.Inventory.itemDropBonusByCategory.TryGetValue(cat, out int fruit) || fruit <= 0) continue;
                    foreach (WeightedItem w in charms.Where(w => CategoryDraw.InTicket(w.item, cat)).OrderBy(w => w.item.rarity).ThenBy(w => w.item.id))
                    {
                        int id = w.item.id;
                        Compare($"  {cat} item: {SafeName(w.item)} ({w.item.rarity}{(w.item.isDual ? ", bond" : "")}, w{w.weight})", i => i.id == id);
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[CategoryDraw] simulate failed: {e}");
            }
        }

        /// <summary>原版的一格：擲稀有度，沒有候選就重擲，在那個稀有度裡按權重抽。全部都空就回傳 null。</summary>
        private static WeightedItem? VanillaSlot(Dictionary<EItemRarity, WeightedItemSelector> byRarity, Func<EItemRarity> rollRarity, System.Random random)
        {
            if (!byRarity.Values.Any(s => s.HasItems())) return null;
            for (int tries = 0; tries < 10000; tries++)
            {
                EItemRarity rarity = rollRarity();
                if (byRarity.TryGetValue(rarity, out WeightedItemSelector selector) && selector.HasItems())
                {
                    return selector.GetRandom(random);
                }
            }
            return null;
        }

        private static void RemoveCandidate(Dictionary<EItemRarity, WeightedItemSelector> byRarity, List<WeightedItem> charms, ItemEntity item)
        {
            if (byRarity.TryGetValue(item.rarity, out WeightedItemSelector selector)) selector.RemoveItem(item.id);
            charms.RemoveAll(w => w.item.id == item.id);
        }

        private static string SafeName(ItemEntity item)
        {
            try { return item.Name; }
            catch (Exception) { return item.name; }
        }
    }
}
