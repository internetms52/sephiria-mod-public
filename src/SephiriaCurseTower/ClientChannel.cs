using System;
using System.Collections.Generic;
using HarmonyLib;
using Mirror;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 主機 → 指定客戶端的訊息通道（HostChannel 的反方向），只負責「怎麼送」，不管訊息內容。
    ///
    /// 底層借用原版的 UnitAvatar.TargetSendCustomMessage(conn, string)（主機呼叫、只在那位玩家的客戶端執行）：
    /// 送出的字串是「TTMSG:種類/內容」，客戶端攔截後交給註冊的處理函式，並擋掉原版流程
    /// （原版只會印 log 再發 OnCustomMessageReceivedClientside；原版的使用者是交易金錢護符，字串開頭是 TradeMoneyAdded/，不會撞到）。
    /// 對象是主機自己的角色時不經網路，直接處理，一樣走 Encode/Decode。
    /// </summary>
    [HarmonyPatch]
    internal static class ClientChannel
    {
        private const string Prefix = "TTMSG:";
        private static readonly Dictionary<string, Action<string>> handlers = new Dictionary<string, Action<string>>();

        /// <summary>客戶端：註冊某種訊息的處理函式。</summary>
        internal static void Register<T>(Action<T> handler) where T : IChannelMessage, new()
        {
            string type = new T().Type;
            if (string.IsNullOrEmpty(type) || type.Contains("/")) throw new ArgumentException($"bad message type '{type}'");
            handlers[type] = payload =>
            {
                T message = new T();
                message.Decode(payload);
                handler(message);
            };
        }

        /// <summary>主機：送訊息給這位玩家的客戶端。</summary>
        internal static void Send(PlayerAvatar to, IChannelMessage message)
        {
            if (to == null || message == null) return;
            string type = message.Type;
            string payload = message.Encode() ?? "";
            if (!NetworkServer.active)
            {
                Plugin.Log.LogWarning($"[ClientChannel] cannot send '{type}': not the host");
                return;
            }
            if (to.isLocalPlayer || to.connectionToClient == null || to.connectionToClient is LocalConnectionToClient)
            {
                Dispatch(type, payload);
                return;
            }
            Plugin.Log.LogInfo($"[ClientChannel] send '{type}' to {to.name} ({payload.Length} chars)");
            to.TargetSendCustomMessage(to.connectionToClient, Prefix + type + "/" + payload);
        }

        private static void Dispatch(string type, string payload)
        {
            if (!handlers.TryGetValue(type, out var handler))
            {
                Plugin.Log.LogWarning($"[ClientChannel] no handler for '{type}'");
                return;
            }
            try
            {
                handler(payload);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[ClientChannel] handler '{type}' failed: {e}");
            }
        }

        // 客戶端收到：是通道的訊息就分派，並跳過原版
        [HarmonyPatch(typeof(UnitAvatar), "UserCode_TargetSendCustomMessage__NetworkConnectionToClient__String")]
        [HarmonyPrefix]
        private static bool UnitAvatar_TargetSendCustomMessage_Prefix(string message)
        {
            if (message == null || !message.StartsWith(Prefix, StringComparison.Ordinal)) return true;
            string body = message.Substring(Prefix.Length);
            int slash = body.IndexOf('/');
            string type = slash >= 0 ? body.Substring(0, slash) : body;
            string payload = slash >= 0 ? body.Substring(slash + 1) : "";
            Plugin.Log.LogInfo($"[ClientChannel] received '{type}'");
            Dispatch(type, payload);
            return false;
        }
    }
}
