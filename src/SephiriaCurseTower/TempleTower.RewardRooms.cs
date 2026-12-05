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
        /// <summary>
        /// 獎勵房的內容。Create 在進場時呼叫（每台電腦都會跑），Destroy 在樓層被釋放時呼叫。
        /// 網路物件用 ctx 生成或登記，樓層釋放時由原版清除，Destroy 只處理原版管不到的東西。
        /// </summary>
        private interface IRewardRoomContent
        {
            bool KeepAnvil { get; }
            /// <summary>這台電腦找得到需要的 prefab。RandomRewardContent 挑選前用來排除不能用的。</summary>
            bool IsAvailable { get; }
            void Create(RewardRoomContext ctx);
            void Destroy(RewardRoomContext ctx);
        }

        private sealed class RewardRoomContext
        {
            public FloorGenerator Floor { get; }
            public FloorData Data { get; }
            public Vector3 Spot { get; }

            public RewardRoomContext(FloorGenerator floor, FloorData data, Vector3 spot)
            {
                Floor = floor;
                Data = data;
                Spot = spot;
            }

            /// <summary>登記給這層，樓層釋放時原版會一起清除。</summary>
            public void Track(GameObject obj)
            {
                if (obj != null && !Floor.floorRelatedNetworkObjects.Contains(obj))
                {
                    Floor.floorRelatedNetworkObjects.Add(obj);
                }
            }

            /// <summary>依物件種類生成：網路物件只在主機生成，其他物件每台電腦各自生成。</summary>
            public GameObject Spawn(GameObject prefab, Vector3 position, System.Random rand = null)
            {
                return prefab.GetComponent<NetworkIdentity>() ? SpawnNetworked(prefab, position, rand) : SpawnLocal(prefab, position, rand);
            }

            public GameObject SpawnNetworked(GameObject prefab, Vector3 position, System.Random rand = null)
            {
                if (!NetworkServer.active) return null;
                GameObject obj = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
                ApplyRandomIds(obj, rand);
                NetworkServer.Spawn(obj);
                Track(obj);
                return obj;
            }

            public GameObject SpawnLocal(GameObject prefab, Vector3 position, System.Random rand = null)
            {
                GameObject obj = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity, Floor.transform);
                ApplyRandomIds(obj, rand);
                return obj;
            }

            private static void ApplyRandomIds(GameObject obj, System.Random rand)
            {
                if (rand == null) return;
                foreach (IRandomID id in obj.GetComponents<IRandomID>()) id.SetRandomID(rand.Next());
            }
        }

        private abstract class RewardRoomContent : IRewardRoomContent
        {
            public virtual bool KeepAnvil => false;
            public virtual bool IsAvailable => true;
            public abstract void Create(RewardRoomContext ctx);
            public virtual void Destroy(RewardRoomContext ctx) { }
        }

        private sealed class AnvilRewardContent : RewardRoomContent
        {
            public override bool KeepAnvil => true;

            public override void Create(RewardRoomContext ctx)
            {
                Plugin.Log.LogInfo($"[TempleTower] reward room {ctx.Data.guid}: keeping the anvil");
            }
        }

        private class PrefabRewardContent : RewardRoomContent
        {
            private readonly EFloorMainEventType reward;
            private readonly string label;

            public PrefabRewardContent(EFloorMainEventType reward, string label = null)
            {
                this.reward = reward;
                this.label = label ?? reward.ToString();
            }

            public override void Create(RewardRoomContext ctx)
            {
                GameObject prefab = PrefabCatalog.Reward(reward);
                if (prefab == null)
                {
                    Plugin.Log.LogWarning($"[TempleTower] reward room: no prefab for {label}");
                    return;
                }
                GameObject obj = ctx.Spawn(prefab, ctx.Spot, new System.Random(ctx.Data.seed ^ 0x5EED));
                OnSpawned(obj);
                Plugin.Log.LogInfo($"[TempleTower] reward room {ctx.Data.guid}: {label} placed at local {ctx.Spot - ctx.Floor.transform.position}");
            }

            /// <summary>生成之後（網路物件在客戶端是 null）。</summary>
            protected virtual void OnSpawned(GameObject obj) { }
        }

        private sealed class ObeliskRewardContent : PrefabRewardContent
        {
            private GameObject spawned;

            public ObeliskRewardContent() : base(ObeliskReward, "Obelisk") { }

            // 登記成塔裡的石碑：讀碑時多放詛咒籤（TempleTower.ObeliskCurse.cs）
            protected override void OnSpawned(GameObject obj)
            {
                spawned = obj;
                RegisterTowerObelisk(obj);
            }

            public override void Destroy(RewardRoomContext ctx)
            {
                UnregisterTowerObelisk(spawned);
                spawned = null;
            }
        }

        /// <summary>
        /// 鐵處女（捐血換神器）。原版要附近 8 格內有吸血蝙蝠才能用（鐵處女自己找），所以旁邊一起生一隻。
        /// </summary>
        private sealed class IronMaidenRewardContent : RewardRoomContent
        {
            // 蝙蝠相對鐵處女的位置：照原版荒地戰鬥圖的擺法（鐵處女左下方）
            private static readonly Vector3 BatOffset = new Vector3(-1.7f, -1.0f, 0f);

            public override bool IsAvailable => MaidenPrefab() != null && BatSocialId() != null;

            public override void Create(RewardRoomContext ctx)
            {
                if (!NetworkServer.active) return;   // 都是網路物件，由主機生成
                GameObject maiden = MaidenPrefab();
                SocialIDEntity bat = BatSocialId();
                if (maiden == null || bat == null) return;
                ctx.SpawnNetworked(maiden, ctx.Spot, new System.Random(ctx.Data.seed ^ 0x5EED));
                GameObject batObj = SpawnSocialNpc(bat, ctx.Spot + BatOffset, ctx.Data.seed ^ 0xBA7, ctx.Track);
                // 蝙蝠要待在鐵處女旁邊：鐵處女只認 8 格內的蝙蝠，晃太遠就不能捐
                UnitAI_NewBasic ai = batObj != null ? batObj.GetComponent<UnitAI_NewBasic>() : null;
                string aiType = ai != null ? ai.peacefulAIType.ToString() : "-";
                if (ai != null && ai.peacefulAIType == EPeacefulAITYpe.Wander) ai.peacefulAIType = EPeacefulAITYpe.StayPosition;
                Plugin.Log.LogInfo($"[TempleTower] reward room {ctx.Data.guid}: iron maiden ({maiden.name}) and vampire bat ({bat.name}) " +
                                   $"placed at local {ctx.Spot - ctx.Floor.transform.position}, bat peaceful AI {aiType}" +
                                   $"{(ai != null && aiType != ai.peacefulAIType.ToString() ? $" → {ai.peacefulAIType}" : "")}");
            }

            /// <summary>先找道具資料庫，再找記憶體裡的 prefab（不在場景裡的）。</summary>
            private static GameObject MaidenPrefab()
            {
                PropEntity prop = PropDatabase.GetAll().FirstOrDefault(p => p != null && p.propPrefab != null && p.propPrefab.GetComponent<IronMaiden>() != null);
                if (prop != null) return prop.propPrefab;
                IronMaiden loaded = PrefabCatalog.Loaded<IronMaiden>().FirstOrDefault(m => m != null && !m.gameObject.scene.IsValid());
                return loaded != null ? loaded.gameObject : null;
            }

            private static SocialIDEntity BatSocialId() =>
                PrefabCatalog.Social(s => s.avatarPrefab != null && s.avatarPrefab.GetComponent<Unit_VampireBat>() != null);
        }

        /// <summary>
        /// 用房間種子依權重挑一種內容（每台電腦算出來一樣、重進同一間房也不變），之後全部轉給挑中的那個。
        /// 挑之前先排除這台電腦用不了的；全都用不了就挑第一個（它自己會記警告）。
        /// </summary>
        private sealed class RandomRewardContent : IRewardRoomContent
        {
            private readonly IRewardRoomContent chosen;

            public RandomRewardContent(int seed, params (int weight, IRewardRoomContent content)[] options)
            {
                var usable = options.Where(o => o.weight > 0 && o.content.IsAvailable).ToList();
                foreach (var o in options.Where(o => o.weight > 0 && !o.content.IsAvailable))
                {
                    Plugin.Log.LogWarning($"[TempleTower] reward room option {o.content.GetType().Name} unavailable (prefab not found), skipped");
                }
                if (usable.Count == 0)
                {
                    chosen = options[0].content;
                    return;
                }
                int roll = new System.Random(seed).Next(usable.Sum(o => o.weight));
                foreach (var o in usable)
                {
                    if (roll < o.weight)
                    {
                        chosen = o.content;
                        break;
                    }
                    roll -= o.weight;
                }
            }

            public bool KeepAnvil => chosen.KeepAnvil;
            public bool IsAvailable => chosen.IsAvailable;
            public void Create(RewardRoomContext ctx) => chosen.Create(ctx);
            public void Destroy(RewardRoomContext ctx) => chosen.Destroy(ctx);
        }

        /// <summary>商人和他的攤位都登記給這層。商品用房間種子決定，重進同一間房不會變。</summary>
        private sealed class MerchantRewardContent : RewardRoomContent
        {
            public override void Create(RewardRoomContext ctx)
            {
                if (!NetworkServer.active) return;
                string id = RewardMerchantIds[new System.Random(ctx.Data.seed ^ 0x3E7).Next(RewardMerchantIds.Length)];
                if (SpawnMerchantNpc(id, ctx.Spot, ctx.Data.seed ^ 0x7A2, ctx.Track) != null)
                {
                    Plugin.Log.LogInfo($"[TempleTower] reward room {ctx.Data.guid}: merchant {id} spawned");
                }
            }
        }

        private static IRewardRoomContent CreateRewardContent(EFloorMainEventType reward, FloorData data)
        {
            if (reward == EFloorMainEventType.Anvil) return new AnvilRewardContent();
            if (reward == EFloorMainEventType.Merchant) return new MerchantRewardContent();
            // 方尖碑房：方尖碑或鐵處女各一半（鐵處女要付生命，不佔任務板的獎勵選項，借這間出現）
            if (reward == ObeliskReward)
            {
                return new RandomRewardContent(data.seed ^ 0x1B0D,
                    (50, new ObeliskRewardContent()),
                    (50, new IronMaidenRewardContent()));
            }
            return new PrefabRewardContent(reward);
        }

        private sealed class ActiveRewardRoom
        {
            public IRewardRoomContent Content;
            public RewardRoomContext Context;
        }

        // 目前存在的獎勵房（樓層物件 → 內容）。重進房間是新的樓層物件，會重新 Create
        private static readonly Dictionary<int, ActiveRewardRoom> activeRewardRooms = new Dictionary<int, ActiveRewardRoom>();

        /// <summary>
        /// 獎勵房（借神殿鐵砧房）進場：在原本鐵砧的位置放這一份獎勵。
        /// 獎勵不是鐵砧的話，主機和客戶端各自把房裡的鐵砧拿掉。
        /// </summary>
        private static void SetupRewardRoom(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || !TryGetFloorData(floor, out FloorData data) || !TryGetRewardRoom(data, out EFloorMainEventType reward) ||
                    activeRewardRooms.ContainsKey(floor.GetInstanceID()))
                {
                    return;
                }
                // 位置：用樓層預製物裡鐵砧的相對位置，每個玩家算出來都一樣
                GameObject roomPrefab = PrefabCatalog.Floor(RewardRoomFloor, out _);
                Anvil prefabAnvil = roomPrefab != null ? roomPrefab.GetComponentInChildren<Anvil>(true) : null;
                Vector3 spot = floor.transform.position +
                               (prefabAnvil != null ? prefabAnvil.transform.position - roomPrefab.transform.position : Vector3.zero);

                IRewardRoomContent content = CreateRewardContent(reward, data);
                var context = new RewardRoomContext(floor, data, spot);
                activeRewardRooms[floor.GetInstanceID()] = new ActiveRewardRoom { Content = content, Context = context };
                // 客戶端也要刪：鐵砧跟著樓層在每台電腦各自產生，主機刪掉的不會同步給客戶端（2026-11-22 多人實測）
                if (!content.KeepAnvil)
                {
                    floor.StartCoroutine(RemoveAnvilsLater(floor));
                }
                content.Create(context);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] reward room setup failed: {e}");
            }
        }

        // 樓層釋放：沒有玩家在這層、也沒有人正要過來時，原版才會移除樓層。
        // 掛子類別而不是 FloorGenerator：基底的 OnDestroy 很短，可能被內嵌到子類別裡，patch 就不會執行
        [HarmonyPatch(typeof(FullyDesignedFloorGenerator), "OnDestroy")]
        [HarmonyPostfix]
        private static void RewardRoomFloor_OnDestroy_Postfix(FullyDesignedFloorGenerator __instance)
        {
            int id = __instance.GetInstanceID();
            if (!activeRewardRooms.TryGetValue(id, out ActiveRewardRoom room)) return;
            activeRewardRooms.Remove(id);
            try
            {
                room.Content.Destroy(room.Context);
                Plugin.Log.LogInfo($"[TempleTower] reward room {room.Context.Data.guid}: released");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] reward room release failed: {e}");
            }
        }
    }
}
