using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Mirror;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 營地上方出口（FloorMover_QTemple_Down）旁邊放一道原版戰鬥時的「上升粒子」門，提示這裡現在走不了。
    /// 粒子從營地自己的 RoomDoor 複製（RoomDoor 只有粒子、沒有碰撞，原版戰鬥時擋人的是 PreventPosition），
    /// 拿掉網路元件、每個玩家各自放一份（跟看板、水果攤一樣）。
    /// 最後一座塔打完、出口變成「結算這一局」時不放。營地每次回來都會重建，所以進營地時判斷一次就好。
    /// </summary>
    internal static partial class TempleTower
    {
        private const string CampExitBarrierObjectName = "TempleTower_CampExitBarrier";
        private static ConfigEntry<string> campExitBarrierPosition;
        private static ConfigEntry<float> campExitBarrierRotation;

        private static void BindCampExitBarrierConfig(ConfigFile config)
        {
            campExitBarrierPosition = config.Bind("TempleTower", "CampExitBarrierPosition", "18.72,18.57",
                "營地上方出口旁「上升粒子」的位置（營地內的相對座標 \"x,y\"，可用 F8 量）。空白 = 不放。");
            campExitBarrierRotation = config.Bind("TempleTower", "CampExitBarrierRotation", 45f,
                "營地上方出口粒子的角度（度，逆時針）。營地原本那道門是 135（朝右下），45 = 朝右上。");
        }

        private static void PlaceCampExitBarrier(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || floor == null || !IsTowerCamp(floor.guid, out FloorData camp) ||
                    floor.transform.Find(CampExitBarrierObjectName) != null)
                {
                    return;
                }
                if (IsFinalTower() && IsTowerCleared(camp.guid))
                {
                    return;   // 出口已經能用（結算這一局）
                }
                if (!TryParsePosition(campExitBarrierPosition, out Vector2 local))
                {
                    return;
                }
                // 用營地自己那道門（轉 135 度、朝右下）改個角度。原版斜門也是同一個 RoomDoor 直接轉，
                // 粒子是世界座標模擬，轉了還是往上飄
                RoomDoor source = floor.GetComponentsInChildren<RoomDoor>(true).FirstOrDefault();
                if (source == null)
                {
                    Plugin.Log.LogWarning("[TempleTower] camp exit barrier: no RoomDoor to copy");
                    return;
                }

                // 先複製到停用的容器底下，Awake 不會跑，趁這時候拿掉網路元件
                var holder = new GameObject("TempleTower_BarrierHolder");
                holder.SetActive(false);
                GameObject clone = UnityEngine.Object.Instantiate(source.gameObject, holder.transform);
                foreach (NetworkBehaviour nb in clone.GetComponentsInChildren<NetworkBehaviour>(true))
                {
                    UnityEngine.Object.DestroyImmediate(nb);
                }
                foreach (NetworkIdentity id in clone.GetComponentsInChildren<NetworkIdentity>(true))
                {
                    UnityEngine.Object.DestroyImmediate(id);
                }
                clone.name = CampExitBarrierObjectName;
                clone.transform.SetParent(floor.transform, worldPositionStays: false);
                clone.transform.position = floor.transform.position + (Vector3)local;
                clone.transform.rotation = Quaternion.Euler(0f, 0f, campExitBarrierRotation.Value);
                UnityEngine.Object.Destroy(holder);
                clone.SetActive(true);

                ParticleSystem particle = clone.GetComponentInChildren<ParticleSystem>(true);
                particle?.Play(true);
                Plugin.Log.LogInfo($"[TempleTower] camp exit barrier placed at local {local} rot {campExitBarrierRotation.Value} (copied from {source.name}), " +
                                   $"particle {(particle != null ? "playing" : "missing")}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] place camp exit barrier failed: {e}");
            }
        }

        /// <summary>
        /// 除錯：列出所有 RoomDoor（樓層裡擺的、程序生成用的 H/V prefab、其他已載入的），
        /// 看有沒有斜向（朝右上）的門，以及粒子轉向後還會不會往上飄（模擬空間、縮放模式、發射形狀）。
        /// 同樣擺法的門合併成一行，列出出現在哪些樓層。
        /// </summary>
        internal static void DumpRoomDoors()
        {
            try
            {
                Plugin.Log.LogInfo("[TempleTower] ===== room door dump begin =====");
                var groups = new Dictionary<string, List<string>>();
                var seen = new HashSet<int>();
                void Add(RoomDoor door, string where)
                {
                    if (door == null || !seen.Add(door.GetInstanceID())) return;
                    Transform t = door.transform;
                    string name = System.Text.RegularExpressions.Regex.Replace(door.name, @"\s*\(\d+\)$", "");
                    string key = $"{name} rot {t.eulerAngles.z:0.#} scale ({t.lossyScale.x:0.##}, {t.lossyScale.y:0.##}) | {DescribeParticles(door)}";
                    if (!groups.TryGetValue(key, out List<string> list)) groups[key] = list = new List<string>();
                    list.Add(where);
                }
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                    {
                        foreach (RoomDoor door in prefab.GetComponentsInChildren<RoomDoor>(true))
                        {
                            Add(door, $"{prefab.name}:{door.name}@{Fmt(door.transform.position - prefab.transform.position)}");
                        }
                        EnhancedProceduralFloorGenerator proc = prefab.GetComponent<EnhancedProceduralFloorGenerator>();
                        if (proc != null)
                        {
                            Add(proc.doorPrefab_H, $"{prefab.name}.doorPrefab_H");
                            Add(proc.doorPrefab_V, $"{prefab.name}.doorPrefab_V");
                        }
                        LibraryFloorGenerator lib = prefab.GetComponent<LibraryFloorGenerator>();
                        if (lib != null)
                        {
                            Add(lib.doorPrefab_H, $"{prefab.name}.doorPrefab_H");
                            Add(lib.doorPrefab_V, $"{prefab.name}.doorPrefab_V");
                        }
                    }
                }
                foreach (RoomDoor door in PrefabCatalog.Loaded<RoomDoor>())
                {
                    if (door == null) continue;
                    Add(door, door.gameObject.scene.IsValid() ? $"in scene: {PathOf(door.transform)}" : $"loaded asset: {door.name}");
                }
                foreach (var g in groups.OrderBy(g => g.Key))
                {
                    Plugin.Log.LogInfo($"[RoomDoor] {g.Key}");
                    Plugin.Log.LogInfo($"[RoomDoor]     x{g.Value.Count}: {string.Join(", ", g.Value.Take(12))}{(g.Value.Count > 12 ? ", ..." : "")}");
                }
                Plugin.Log.LogInfo($"[TempleTower] ===== room door dump end ({seen.Count} door(s), {groups.Count} kind(s)) =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] room door dump failed: {e}");
            }
        }

        private static string DescribeParticles(RoomDoor door)
        {
            var parts = new List<string>();
            foreach (ParticleSystem ps in door.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule main = ps.main;
                ParticleSystem.ShapeModule shape = ps.shape;
                ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
                ParticleSystem.ForceOverLifetimeModule force = ps.forceOverLifetime;
                string s = $"{(ps.gameObject == door.gameObject ? "self" : ps.name)}: space {main.simulationSpace}, scaling {main.scalingMode}, " +
                           $"speed {main.startSpeed.constant:0.##}, gravity {main.gravityModifier.constant:0.##}, " +
                           $"shape {(shape.enabled ? $"{shape.shapeType} rot {shape.rotation} scale {shape.scale}" : "off")}";
                if (vel.enabled) s += $", velocity {vel.space} ({vel.x.constant:0.##}, {vel.y.constant:0.##})";
                if (force.enabled) s += $", force {force.space} ({force.x.constant:0.##}, {force.y.constant:0.##})";
                parts.Add(s);
            }
            return parts.Count > 0 ? string.Join(" ; ", parts) : "no particles";
        }

    }
}
