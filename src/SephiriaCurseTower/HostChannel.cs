using System;
using System.Collections.Generic;
using HarmonyLib;
using Mirror;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 通道訊息（HostChannel 客戶端→主機、ClientChannel 主機→客戶端共用）。每種訊息一個型別：自己知道種類名稱、怎麼轉成字串、怎麼從字串還原。
    /// 型別要有無參數建構子（收到時用它建立，再呼叫 Decode）。
    /// </summary>
    internal interface IChannelMessage
    {
        /// <summary>訊息種類，例如 "TOWERFRUIT"（不能有 '/'）。</summary>
        string Type { get; }

        string Encode();

        void Decode(string payload);
    }

    /// <summary>
    /// 客戶端 → 主機的訊息通道（給 mod 自己主動送的訊息用），只負責「怎麼送」，不管訊息內容。
    ///
    /// 底層借用原版的 UnitAvatar.CmdAddOrphanedStatusInstance(string)（客戶端呼叫、主機執行的指令）：
    /// 送出的字串是「TTMSG:種類/內容」，主機攔截後交給註冊的處理函式，並擋掉原版「加狀態」的流程；
    /// 其他字串照原版處理。以後要換成自訂網路訊息，只要改這個檔案。
    /// 自己就是主機（單人、主機玩家）時不經網路，但一樣走 Encode/Decode，跟客戶端走同一套格式。
    ///
    /// 注意：監聽原版行為（例如背包商店買下時原版加的 INVENTORY_SLOT/n 狀態）不走這裡。
    /// 指令只能從自己擁有的角色送（Mirror 權限），所以主機拿到的 PlayerAvatar 就是送訊息的玩家。
    /// </summary>
    [HarmonyPatch]
    internal static class HostChannel
    {
        private const string Prefix = "TTMSG:";
        private static readonly Dictionary<string, Action<PlayerAvatar, string>> handlers = new Dictionary<string, Action<PlayerAvatar, string>>();

        /// <summary>主機端：註冊某種訊息的處理函式（送訊息的玩家, 訊息）。</summary>
        internal static void Register<T>(Action<PlayerAvatar, T> handler) where T : IChannelMessage, new()
        {
            string type = new T().Type;
            if (string.IsNullOrEmpty(type) || type.Contains("/")) throw new ArgumentException($"bad message type '{type}'");
            handlers[type] = (player, payload) =>
            {
                T message = new T();
                message.Decode(payload);
                handler(player, message);
            };
        }

        /// <summary>送訊息給主機（from = 送訊息的玩家，客戶端只能是自己的角色）。</summary>
        internal static void Send(PlayerAvatar from, IChannelMessage message)
        {
            if (from == null || message == null) return;
            string type = message.Type;
            string payload = message.Encode() ?? "";
            if (NetworkServer.active)
            {
                Dispatch(from, type, payload);
                return;
            }
            if (!NetworkClient.active || !from.isOwned)
            {
                Plugin.Log.LogWarning($"[HostChannel] cannot send '{type}': not connected or not our avatar");
                return;
            }
            Plugin.Log.LogInfo($"[HostChannel] send '{type}' ({payload.Length} chars)");
            from.CmdAddOrphanedStatusInstance(Prefix + type + "/" + payload);
        }

        private static void Dispatch(PlayerAvatar from, string type, string payload)
        {
            if (!handlers.TryGetValue(type, out var handler))
            {
                Plugin.Log.LogWarning($"[HostChannel] no handler for '{type}' (from {from.name})");
                return;
            }
            try
            {
                handler(from, payload);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[HostChannel] handler '{type}' failed: {e}");
            }
        }

        // 主機收到指令：是通道的訊息就分派，並跳過原版（不真的加狀態）
        [HarmonyPatch(typeof(UnitAvatar), "UserCode_CmdAddOrphanedStatusInstance__String")]
        [HarmonyPrefix]
        private static bool UnitAvatar_CmdAddOrphanedStatus_Prefix(UnitAvatar __instance, string status)
        {
            if (status == null || !status.StartsWith(Prefix, StringComparison.Ordinal)) return true;
            string body = status.Substring(Prefix.Length);
            int slash = body.IndexOf('/');
            string type = slash >= 0 ? body.Substring(0, slash) : body;
            string payload = slash >= 0 ? body.Substring(slash + 1) : "";
            if (__instance is PlayerAvatar player)
            {
                Plugin.Log.LogInfo($"[HostChannel] received '{type}' from {player.name}");
                Dispatch(player, type, payload);
            }
            else
            {
                Plugin.Log.LogWarning($"[HostChannel] '{type}' from a non-player avatar ignored");
            }
            return false;
        }
    }
}
