using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 商人生成（包括回營地刷新）時的所有處理，集中在這裡。
    /// 每個商人都會經過 UnitAI_NewBasic.SetSocialID：擲貨、找（或生成）金庫都在裡面，所以
    ///   擲貨前（Prefix）：BeforeStock —— 營地商人依回營地次數換種子（換貨）
    ///   擲貨後（Postfix）：AfterStock —— 金庫加空格
    /// 新的商人處理請加在這兩個函式裡。
    /// </summary>
    [HarmonyPatch]
    internal static class MerchantSetup
    {
        private static ConfigEntry<int> extraSlots;
        private static readonly Dictionary<int, int> baseSlots = new Dictionary<int, int>();

        internal static void BindConfig(ConfigFile config)
        {
            extraSlots = config.Bind("Merchant", "ExtraInventorySlots", 12,
                new ConfigDescription("商人背包額外增加的格數（一排 6 格），只加空格不加商品。0 = 原版。", new AcceptableValueRange<int>(0, 60)));
        }

        [HarmonyPatch(typeof(UnitAI_NewBasic), nameof(UnitAI_NewBasic.SetSocialID))]
        [HarmonyPrefix]
        private static void SetSocialID_Prefix(UnitAI_NewBasic __instance, EProceduralMerchantType merchant)
        {
            if (merchant == EProceduralMerchantType.None || !NetworkServer.active) return;
            BeforeStock(__instance, merchant);
        }

        [HarmonyPatch(typeof(UnitAI_NewBasic), nameof(UnitAI_NewBasic.SetSocialID))]
        [HarmonyPostfix]
        private static void SetSocialID_Postfix(UnitAI_NewBasic __instance, EProceduralMerchantType merchant)
        {
            if (merchant == EProceduralMerchantType.None || !NetworkServer.active) return;
            AfterStock(__instance, merchant);
        }

        /// <summary>擲貨前：會影響商品的處理。</summary>
        private static void BeforeStock(UnitAI_NewBasic merchant, EProceduralMerchantType type)
        {
            TempleTower.ReseedCampMerchant(merchant, type);
            TempleTower.PrepareCampMerchantFeatured(merchant, type);
        }

        /// <summary>擲貨後：商品已經放進金庫，金庫也找到了。</summary>
        private static void AfterStock(UnitAI_NewBasic merchant, EProceduralMerchantType type)
        {
            TempleTower.ClearCampMerchantFeatured();
            ExpandInventory(merchant, type);
            MerchantLog.OnStocked(merchant, type);
        }

        // 金庫加空格：刷新商人時可能接到同一個金庫但格數被重設，所以每次都補到「原本 + 額外」
        private static void ExpandInventory(UnitAI_NewBasic merchant, EProceduralMerchantType type)
        {
            try
            {
                if (extraSlots == null || extraSlots.Value <= 0) return;
                Safe safe = merchant.NetworkMySafe;
                GridInventory inventory = safe != null ? safe.Inventory : null;
                if (inventory == null) return;
                int id = inventory.GetInstanceID();
                int before = inventory.CurrentInventoryStorage;
                if (!baseSlots.TryGetValue(id, out int baseCount)) baseSlots[id] = baseCount = before;
                int add = baseCount + extraSlots.Value - before;
                if (add <= 0) return;
                inventory.AddStorage((short)add);
                Plugin.Log.LogInfo($"[Merchant] {merchant.name} ({type}) inventory {before} -> {inventory.CurrentInventoryStorage} slots");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Merchant] inventory expand failed: {e}");
            }
        }
    }
}
