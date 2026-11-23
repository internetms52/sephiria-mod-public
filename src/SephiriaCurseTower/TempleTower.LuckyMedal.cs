using System;
using HarmonyLib;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 幸運獎章（Charm_TradeMoney）：塔裡的商人怎樣算「新商人」 ----------
        // 原版：打開交易畫面時給錢，同一個商人代號（SocialID）一局只給一次（記在玩家的 HaveTraded/<代號>）。
        // 塔裡的商人代號固定（營地商人換貨也是同一個人，獎勵房只有女巫帽商人和塔茲），整局只能觸發大約 3 次。
        // 這裡只改獎章看到的代號，商人本身和貨都不動：
        //   營地商人：<代號>#<營地guid>，每座塔一次（同一座塔換貨不再給）
        //   獎勵房商人：<代號>#<獎勵房guid>，每一間一次（佔一個看板位置換來的）
        // 其他情況（塔外、塔裡其他樓層）照原版。這是讓獎章在塔裡照原意運作的修正，不另外給開關。

        // 掛在獎章自己的處理上（不是 UnitAvatar.ServerTradeBegin）：只影響獎章，而且是事件呼叫，不會被內嵌
        [HarmonyPatch(typeof(Charm_TradeMoney), "HandleTradeBegin")]
        [HarmonyPrefix]
        private static void TradeMoney_HandleTradeBegin_Prefix(Charm_TradeMoney __instance, ref string socialID)
        {
            try
            {
                if (!enabled.Value || string.IsNullOrEmpty(socialID) || socialID.Contains("#") ||
                    !(__instance.NetworkAvatar is PlayerAvatar player) || SocialIDDatabase.FindByName(socialID) == null)
                {
                    return;
                }
                string floorGuid = player.currentFloorGuid;
                string where;
                if (IsTowerCamp(floorGuid, out _))
                {
                    where = "camp";
                }
                else if (DungeonManager.Instance != null && floorGuid != null &&
                         DungeonManager.Instance.generatedFloors.TryGetValue(floorGuid, out FloorData data) &&
                         TryGetRewardRoom(data, out EFloorMainEventType reward) && reward == EFloorMainEventType.Merchant)
                {
                    where = "reward room";
                }
                else
                {
                    return;
                }
                string original = socialID;
                socialID = $"{original}#{floorGuid}";
                bool first = !player.savableParameters.Contains("HaveTraded/" + socialID);
                Plugin.Log.LogInfo($"[LuckyMedal] trade with {original} in tower {where}: counted as {socialID} " +
                                   (first ? "(new merchant, medal pays)" : "(already traded here)"));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[LuckyMedal] failed: {e}");
            }
        }
    }
}
