using System;
using System.Collections.Generic;
using System.Linq;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 高塔水果：玩家關閉面板時送給主機，「我的高塔水果改成這些」。
    /// 格式："分類:值,分類:值"，例如 "COMPANION:1,GUARDIAN:-1"（每顆水果一筆，照選的順序）。
    /// 解碼時不認得的分類、值為 0 或格式錯的那筆會丟掉。
    /// </summary>
    internal sealed class TowerFruitMessage : IChannelMessage
    {
        public string Type => "TOWERFRUIT";

        public List<KeyValuePair<string, int>> Fruits = new List<KeyValuePair<string, int>>();

        public string Encode() => string.Join(",", Fruits.Select(f => $"{f.Key}:{f.Value}"));

        public void Decode(string payload)
        {
            Fruits.Clear();
            foreach (string part in (payload ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = part.Split(':');
                if (kv.Length == 2 && int.TryParse(kv[1], out int value) && value != 0 && ItemDatabase.FindItemCategory(kv[0]) != null)
                {
                    Fruits.Add(new KeyValuePair<string, int>(kv[0], value));
                }
                else
                {
                    Plugin.Log.LogWarning($"[TowerFruitMessage] bad fruit '{part}' ignored");
                }
            }
        }
    }

    /// <summary>高塔水果：客戶端要打開水果攤時問主機「我的高塔水果有幾顆」（N 存在主機的這一局存檔）。沒有內容。</summary>
    internal sealed class TowerFruitCountRequest : IChannelMessage
    {
        public string Type => "TOWERFRUITN_REQ";

        public string Encode() => "";

        public void Decode(string payload)
        {
        }
    }

    /// <summary>高塔水果：主機回覆客戶端的 N（水果清單本身是原版的 SyncList，客戶端已經有了）。</summary>
    internal sealed class TowerFruitCountMessage : IChannelMessage
    {
        public string Type => "TOWERFRUITN";

        public int Count;

        public string Encode() => Count.ToString();

        public void Decode(string payload)
        {
            Count = int.TryParse(payload, out int n) && n >= 0 ? n : 0;
        }
    }
}
