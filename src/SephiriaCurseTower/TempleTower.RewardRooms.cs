using System;
using System.Collections.Generic;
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
                ctx.Spawn(prefab, ctx.Spot, new System.Random(ctx.Data.seed ^ 0x5EED));
                Plugin.Log.LogInfo($"[TempleTower] reward room {ctx.Data.guid}: {label} placed at local {ctx.Spot - ctx.Floor.transform.position}");
            }
        }

        private sealed class ObeliskRewardContent : PrefabRewardContent
        {
            public ObeliskRewardContent() : base(ObeliskReward, "Obelisk") { }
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

        private static IRewardRoomContent CreateRewardContent(EFloorMainEventType reward)
        {
            if (reward == EFloorMainEventType.Anvil) return new AnvilRewardContent();
            if (reward == EFloorMainEventType.Merchant) return new MerchantRewardContent();
            if (reward == ObeliskReward) return new ObeliskRewardContent();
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

                IRewardRoomContent content = CreateRewardContent(reward);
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
