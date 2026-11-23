using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>
        /// 取得 prefab 和遊戲資料的統一入口。每次都向遊戲查詢，不做快取。
        /// DebugTools 的全量掃描不經過這裡。
        /// </summary>
        private static class PrefabCatalog
        {
            /// <summary>樓層 prefab：比對物件名稱或 FloorDataName，回傳第一個符合的。</summary>
            public static GameObject Floor(string floorName, out uint assetId)
            {
                assetId = 0;
                if (RaceDatabase.floorGeneratorDictionary == null)
                {
                    return null;
                }
                foreach (KeyValuePair<uint, GameObject> pair in RaceDatabase.floorGeneratorDictionary)
                {
                    if (pair.Value == null) continue;
                    FloorGenerator generator = pair.Value.GetComponent<FloorGenerator>();
                    if (pair.Value.name == floorName || (generator != null && generator.FloorDataName == floorName))
                    {
                        assetId = pair.Key;
                        return pair.Value;
                    }
                }
                return null;
            }

            /// <summary>
            /// 獎勵物件：同一張圖可能有好幾個獎勵生成器，有些欄位是空的，
            /// 所以先找神殿戰鬥圖，再找所有樓層、所有已載入的生成器，挑有設定這種獎勵的那個。
            /// </summary>
            public static GameObject Reward(EFloorMainEventType reward)
            {
                if (reward == ObeliskReward)
                {
                    return Prop(ObeliskPropId);
                }
                IEnumerable<NodeBasedRewardSpawner> spawners = BattleFloors
                    .Select(name => Floor(name, out _))
                    .Where(p => p != null)
                    .SelectMany(p => p.GetComponentsInChildren<NodeBasedRewardSpawner>(true));
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    spawners = spawners.Concat(RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null)
                        .SelectMany(p => p.GetComponentsInChildren<NodeBasedRewardSpawner>(true)));
                }
                spawners = spawners.Concat(Loaded<NodeBasedRewardSpawner>());
                GameObject found = spawners.Where(s => s != null).Select(s => RewardPrefab(s, reward)).FirstOrDefault(g => g != null);
                // 背包：原版的獎勵生成器 inventoryStorage 欄位都是空的（原版背包走專用樓層），改用道具資料庫裡的背包光球（InventoryOrb）
                if (found == null && reward == EFloorMainEventType.InventoryStorage)
                {
                    found = InventoryOrbPrefab();
                }
                return found;
            }

            /// <summary>背包光球（InventoryOrb）：每個玩家各自拿一次，+2 背包格（遊戲裡只有這一種，storage 2；營地背包商店是 +1）。先找道具資料庫，再找記憶體裡的 prefab。</summary>
            public static GameObject InventoryOrbPrefab()
            {
                PropEntity prop = PropDatabase.GetAll().FirstOrDefault(p => p != null && p.propPrefab != null && p.propPrefab.GetComponent<InventoryOrb>() != null);
                if (prop != null) return prop.propPrefab;
                // 不在場景裡的才是 prefab
                InventoryOrb orb = Loaded<InventoryOrb>().FirstOrDefault(o => o != null && !o.gameObject.scene.IsValid());
                return orb != null ? orb.gameObject : null;
            }

            public static GameObject Prop(string id)
            {
                PropEntity prop = PropDatabase.FindPropById(id);
                return prop != null ? prop.propPrefab : null;
            }

            public static SocialIDEntity Social(string name)
            {
                return SocialIDDatabase.FindByName(name);
            }

            /// <summary>名稱查不到的情況用，例如依 prefab 上的元件找角色。會掃描所有已載入的資料。</summary>
            public static SocialIDEntity Social(Func<SocialIDEntity, bool> match)
            {
                return Loaded<SocialIDEntity>().FirstOrDefault(s => s != null && match(s));
            }

            /// <summary>記憶體裡這個類型的所有物件，包含 prefab、資料資產和場上的實體。</summary>
            public static T[] Loaded<T>() where T : UnityEngine.Object
            {
                return Resources.FindObjectsOfTypeAll<T>();
            }
        }
    }
}
