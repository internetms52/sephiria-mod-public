using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 量測用：找出可以輪替到營地的商人，以及商人實際擺了什麼。
    ///   1. 第一次有商人擲貨時，把 SocialIDDatabase 裡所有「會擲貨」的角色（proceduralMerchantType 不是 None）列出來，
    ///      連同固定商品（startingItems）；另外列出「額外傷害」神器池（Vendor 每批一定會從這裡多擺一個）。
    ///   2. 每次商人擲完貨，列出金庫裡的商品（稀有度、是否額外傷害、分類）。
    /// 由 MerchantSetup.AfterStock 呼叫。
    /// </summary>
    internal static class MerchantLog
    {
        private static ConfigEntry<bool> enabled;
        private static bool databaseDumped;

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("StatLog", "MerchantLog", true,
                "量測用：列出所有會擲貨的商人角色和額外傷害神器池（只列一次），並在每次商人擲貨後列出商品（[MerchantLog]）。量完可以關掉。");
        }

        internal static void OnStocked(UnitAI_NewBasic merchant, EProceduralMerchantType type)
        {
            if (enabled == null || !enabled.Value) return;
            try
            {
                if (!databaseDumped)
                {
                    databaseDumped = true;
                    DumpMerchantRoster();
                    DumpExtraDamagePool();
                }
                DumpStock(merchant, type);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[MerchantLog] failed: {e}");
            }
        }

        private static void DumpMerchantRoster()
        {
            var entities = AccessTools.Field(typeof(SocialIDDatabase), "socialEntities").GetValue(null) as Dictionary<string, SocialIDEntity>;
            if (entities == null)
            {
                Plugin.Log.LogWarning("[MerchantLog] SocialIDDatabase not initialized");
                return;
            }
            List<SocialIDEntity> merchants = entities.Values
                .Where(e => e != null && e.proceduralMerchantType != EProceduralMerchantType.None)
                .OrderBy(e => e.proceduralMerchantType.ToString()).ThenBy(e => e.name)
                .ToList();
            Plugin.Log.LogInfo($"[MerchantLog] ===== merchant roster: {merchants.Count} of {entities.Count} social IDs =====");
            foreach (SocialIDEntity e in merchants)
            {
                string items = e.startingItems == null || e.startingItems.Length == 0
                    ? "-"
                    : string.Join(", ", e.startingItems.Select(m => $"{ItemLabel(ItemDatabase.FindItemById(m.entityID), m.entityID)} x{m.quantity}"));
                Plugin.Log.LogInfo($"[MerchantLog]   {e.name} '{SafeName(e)}' type={e.proceduralMerchantType} trade={e.tradeType} " +
                                   $"money={e.startingMoney} prefab={(e.avatarPrefab != null ? e.avatarPrefab.name : "-")} startingItems=[{items}]");
            }
        }

        private static void DumpExtraDamagePool()
        {
            // GetAllCharm() 在這版是 NotImplementedException，改從全部 ID 找
            List<ItemEntity> pool = (ItemDatabase.GetAllItemID() ?? new int[0])
                .Select(ItemDatabase.FindItemById)
                .Where(i => i != null && i.type == EItemType.Charm && i.isExtraDamage)
                .OrderBy(i => i.rarity).ThenBy(i => i.id)
                .ToList();
            Plugin.Log.LogInfo($"[MerchantLog] ===== extra-damage charm pool: {pool.Count} (before unlock filter) =====");
            foreach (ItemEntity item in pool)
            {
                Plugin.Log.LogInfo($"[MerchantLog]   {ItemLabel(item, item.id)} cannotBeReward={item.cannotBeReward}");
            }
        }

        private static void DumpStock(UnitAI_NewBasic merchant, EProceduralMerchantType type)
        {
            Safe safe = merchant.NetworkMySafe;
            GridInventory inventory = safe != null ? safe.Inventory : null;
            string who = merchant.Avatar != null ? merchant.Avatar.name : merchant.name;
            if (inventory == null)
            {
                Plugin.Log.LogInfo($"[MerchantLog] stock {who} ({type}): no safe");
                return;
            }
            List<NewItemOwnInstance> stock = inventory.inventoryMatrix.Values
                .Where(v => v != null && v.Quantity > 0)
                .Distinct()
                .ToList();
            Plugin.Log.LogInfo($"[MerchantLog] stock {who} ({type}) seed={(merchant.Avatar != null ? merchant.Avatar.RandomID : 0)} negotiation={(merchant.Avatar != null ? merchant.Avatar.GetCustomStat(ECustomStat.Negotiation) : 0)} avatarId={(merchant.Avatar != null ? merchant.Avatar.GetInstanceID() : 0)}: {stock.Count} stack(s)");
            foreach (NewItemOwnInstance v in stock)
            {
                Plugin.Log.LogInfo($"[MerchantLog]   {ItemLabel(v.Entity, v.EntityID)} x{v.Quantity}");
            }
        }

        private static string ItemLabel(ItemEntity item, int id)
        {
            if (item == null) return $"#{id} (missing)";
            string name;
            try { name = item.Name; } catch (Exception) { name = "?"; }
            string cats = item.categories != null && item.categories.Count > 0 ? string.Join("/", item.categories) : "-";
            return $"#{id} '{name}' {item.type} {item.rarity}{(item.isExtraDamage ? " EXTRA-DMG" : "")} [{cats}]";
        }

        private static string SafeName(SocialIDEntity e)
        {
            try { return e.Name != null ? e.Name.ToString() : ""; } catch (Exception) { return "?"; }
        }
    }
}
