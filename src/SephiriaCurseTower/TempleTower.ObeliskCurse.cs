using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 塔裡的方尖石碑多放詛咒籤。
    /// 原版籤筒：每個屬性一支 + 「什麼都沒發生」一支，平均抽。塔裡的石碑再加 ObeliskCurseSlips 支詛咒籤：
    /// 抽到詛咒就從屬性籤裡重抽一支（不含「沒事」），數值照原本抽，再取負的。
    /// 只管獎勵房生成的石碑（生成時登記），野外的照原版。石碑在主機上讀，結果用原版的 TargetRpc 顯示（負的會顯示下降）。
    /// </summary>
    internal static partial class TempleTower
    {
        // 塔裡生成的石碑（只有主機會登記，讀碑也只在主機算）
        private static readonly HashSet<int> towerObelisks = new HashSet<int>();

        private static void RegisterTowerObelisk(GameObject obj)
        {
            Obelisk obelisk = obj != null ? obj.GetComponentInChildren<Obelisk>(true) : null;
            if (obelisk != null) towerObelisks.Add(obelisk.GetInstanceID());
        }

        private static void UnregisterTowerObelisk(GameObject obj)
        {
            Obelisk obelisk = obj != null ? obj.GetComponentInChildren<Obelisk>(true) : null;
            if (obelisk != null) towerObelisks.Remove(obelisk.GetInstanceID());
        }

        private static bool IsTowerObelisk(Obelisk obelisk) => obelisk != null && towerObelisks.Contains(obelisk.GetInstanceID());

        [HarmonyPatch(typeof(Obelisk), nameof(Obelisk.LocalRead))]
        [HarmonyPrefix]
        private static bool Obelisk_LocalRead_CursePrefix(Obelisk __instance, PlayerAvatar player)
        {
            int curseSlips = obeliskCurseSlips.Value;
            if (!enabled.Value || curseSlips <= 0 || !IsTowerObelisk(__instance) || player == null ||
                __instance.stats == null || __instance.stats.Length == 0)
            {
                return true;
            }
            bool applied = false;
            try
            {
                int statCount = __instance.stats.Length;
                int seed = __instance.RandomID + player.RandomID;
                // 籤：0 ~ statCount-1 屬性、statCount 沒事、之後是詛咒
                int slip = new System.Random(seed).Next(0, statCount + 1 + curseSlips);
                if (slip == statCount)
                {
                    applied = true;
                    __instance.TargetShowNotingMessage(player.connectionToClient);
                    Plugin.Log.LogInfo($"[Obelisk] {player.name} read tower obelisk {__instance.name}: nothing happened (slip {slip}/{statCount + 1 + curseSlips})");
                    return false;
                }
                bool curse = slip > statCount;
                // 詛咒：從屬性籤重抽（不含沒事），數值照原本抽再取負的
                int statIndex = curse ? new System.Random(seed + 2).Next(0, statCount) : slip;
                Obelisk.StatusGroup group = __instance.stats[statIndex];
                if (group == null || group.value == null || group.value.Length == 0) return true;
                int value = group.value[new System.Random(seed + (curse ? 3 : 1)).Next(0, group.value.Length)];
                if (curse) value = -value;

                StatusInstance status = StatusDatabase.CreateStatusEntity(group.statusID, value);
                player.AddOrphanedStatusInstance(status);
                applied = true;
                __instance.TargetShowMessage(player.connectionToClient, __instance.transform.position, status.ID, status.Value);
                Plugin.Log.LogInfo($"[Obelisk] {player.name} read tower obelisk {__instance.name}: " +
                                   $"{(curse ? "CURSE " : "")}{group.statusID}/{value} (slip {slip}/{statCount + 1 + curseSlips})");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Obelisk] tower obelisk read failed: {e}");
                // 屬性已經加了就不要再讓原版加一次
                return !applied;
            }
        }

        // 讀碑後中央的訊息：原版不管正負都說「變得更強了一些」。數值是負的（只有詛咒籤會）就換成「更弱」。
        // 這段在讀碑的那個玩家的電腦上跑（TargetRpc），UI_SystemMessage.Open 會直接蓋掉原版剛開的訊息
        [HarmonyPatch(typeof(Obelisk), "UserCode_TargetShowMessage__NetworkConnectionToClient__Vector2__String__Int32")]
        [HarmonyPostfix]
        private static void Obelisk_TargetShowMessage_Postfix(int value)
        {
            if (value >= 0) return;
            try
            {
                UIManager.Instance.GetElement<UI_SystemMessage>().Open(Text(
                    "當你閱讀尖塔上的銘文時，你感覺自己變得更弱了一些。",
                    "当你阅读方尖碑上的铭文时，你感觉自己变得更弱了一些。",
                    "As you read the inscription on the obelisk, you feel a little weaker."), 2.5f);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Obelisk] curse message failed: {e.Message}");
            }
        }
    }
}
