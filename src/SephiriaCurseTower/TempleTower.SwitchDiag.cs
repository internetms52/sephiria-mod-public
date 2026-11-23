using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 診斷：深層洞窟王房（蜥蜴、鳥）封印之門被牆擋住 ----------
        // 推測王房裡有依劇情開關切換的物件（SwitchRelatedProp），停在跟原版不同的分支。
        // 只印資訊，不改行為：
        // - 王房掃描（開場自動 / F10）直接看預製物件，不用進房間；
        // - 高塔裡封印之門生成時再印一次實際場景的狀態。

        [HarmonyPatch(typeof(DeepCaveRootDoor), "Start")]
        [HarmonyPostfix]
        private static void DeepCaveRootDoor_Start_Diag(DeepCaveRootDoor __instance)
        {
            try
            {
                FloorGenerator floor = FindFloorOf(__instance);
                if (!TryGetFloorData(floor, out FloorData data) || data.globalX != TowerMarkerX)
                {
                    return;
                }
                LogSwitchProps(floor.gameObject, $"{data.name} (in tower)");
                // 門跟牆同圖層同順序，誰在前面不固定：把門的圖往上提，整張畫在牆上面
                int boost = rootDoorSortBoost.Value;
                if (boost != 0)
                {
                    foreach (SpriteRenderer r in __instance.GetComponentsInChildren<SpriteRenderer>(true))
                    {
                        if (r.sortingLayerName != "Default") continue;
                        r.sortingOrder += boost;
                        Plugin.Log.LogInfo($"[SwitchDiag] door sprite {PathOf(r.transform)} order -> {r.sortingLayerName}/{r.sortingOrder}");
                    }
                }
                // 比較用：玩家角色的圖層，門提高後可能蓋到角色
                PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                if (player != null)
                {
                    foreach (Renderer r in player.GetComponentsInChildren<Renderer>(true).Take(6))
                    {
                        Plugin.Log.LogInfo($"[SwitchDiag] player renderer {PathOf(r.transform)} ({r.GetType().Name}) layer {r.sortingLayerName}/{r.sortingOrder}");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SwitchDiag] failed: {e}");
            }
        }

        /// <summary>列出 root 底下所有依開關切換的物件；有封印之門的話，再列門附近的碰撞物件。沒東西就不印。</summary>
        private static void LogSwitchProps(GameObject root, string label)
        {
            try
            {
                var lines = new List<string>();
                foreach (SwitchRelatedProp p in root.GetComponentsInChildren<SwitchRelatedProp>(true))
                {
                    lines.Add(DescribeProp("Synced", p.transform, p.relatedSwitch, p.isDestinySwitch,
                        p.targetObject, p.oppositeObject, p.targetObjects, p.oppositeObjects));
                }
                foreach (SwitchRelatedProp_Host p in root.GetComponentsInChildren<SwitchRelatedProp_Host>(true))
                {
                    lines.Add(DescribeProp("Host", p.transform, p.relatedSwitch, p.isDestinySwitch,
                        p.targetObject, p.oppositeObject, p.targetObjects, p.oppositeObjects));
                }
                foreach (SwitchRelatedProp_Local p in root.GetComponentsInChildren<SwitchRelatedProp_Local>(true))
                {
                    lines.Add(DescribeProp("Local", p.transform, p.relatedSwitch, p.isDestinySwitch,
                        p.targetObject, p.oppositeObject, p.targetObjects, p.oppositeObjects));
                }

                foreach (DeepCaveRootDoor door in root.GetComponentsInChildren<DeepCaveRootDoor>(true))
                {
                    Vector3 doorPos = door.transform.position;
                    lines.Add($"root door {PathOf(door.transform)} at {Fmt(doorPos)}, active {door.gameObject.activeInHierarchy}");
                    // 門自己的圖：每個 SpriteRenderer 的圖、圖層、是否啟用
                    foreach (SpriteRenderer r in door.GetComponentsInChildren<SpriteRenderer>(true))
                    {
                        lines.Add($"  door sprite: {PathOf(r.transform)} sprite '{(r.sprite != null ? r.sprite.name : "-")}' " +
                                  $"layer {r.sortingLayerName}/{r.sortingOrder}, enabled {r.enabled}, active {r.gameObject.activeSelf}, at {Fmt(r.transform.position)}");
                    }
                    // 房間的地圖磁磚：門周圍 3×4 格內有哪些圖層有磚，牆通常在這裡
                    foreach (UnityEngine.Tilemaps.Tilemap map in root.GetComponentsInChildren<UnityEngine.Tilemaps.Tilemap>(true))
                    {
                        Vector3Int center = map.WorldToCell(doorPos);
                        var hits = new List<string>();
                        for (int dy = -1; dy <= 3; dy++)
                        {
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                var cell = new Vector3Int(center.x + dx, center.y + dy, center.z);
                                UnityEngine.Tilemaps.TileBase tile = map.GetTile(cell);
                                if (tile != null) hits.Add($"({dx},{dy}){tile.name}");
                            }
                        }
                        if (hits.Count == 0) continue;
                        var tr = map.GetComponent<UnityEngine.Tilemaps.TilemapRenderer>();
                        string sorting = tr != null ? $"{tr.sortingLayerName}/{tr.sortingOrder}" : "no renderer";
                        lines.Add($"  tiles near door: {PathOf(map.transform)} layer {sorting}, active {map.gameObject.activeSelf}: {string.Join(" ", hits)}");
                    }
                    // 門附近的碰撞物件（牆通常有 Collider2D），含未啟用的物件；預製物件沒有實體，用 transform 位置
                    foreach (Collider2D c in root.GetComponentsInChildren<Collider2D>(true))
                    {
                        if (c == null) continue;
                        Vector3 pos = c.transform.position + (Vector3)c.offset;
                        if (((Vector2)(pos - doorPos)).magnitude > 4f) continue;
                        lines.Add($"  near door: {PathOf(c.transform)} ({c.GetType().Name}, active {c.gameObject.activeSelf}, " +
                                  $"trigger {c.isTrigger}, at {Fmt(pos)})");
                    }
                }

                if (lines.Count == 0) return;
                Plugin.Log.LogInfo($"[SwitchDiag] {label}:\n    " + string.Join("\n    ", lines));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SwitchDiag] {label} failed: {e}");
            }
        }

        /// <summary>原版每個關卡會用到哪些深層洞窟 / 深淵的王房（確認蜥蜴第 6 章有沒有出現在正式關卡）。</summary>
        internal static void LogStagesUsingDeepCaveBosses()
        {
            try
            {
                foreach (StageEntity stage in Resources.FindObjectsOfTypeAll<StageEntity>().OrderBy(s => s.name))
                {
                    var floors = new List<string>();
                    if (stage is StageEntity_Choice choice)
                    {
                        floors.AddRange((choice.essentialFloorPrefabs ?? new FloorGenerator[0]).Where(f => f != null).Select(f => "essential:" + f.name));
                        floors.AddRange((choice.uniqueFloorPrefabs ?? new FloorGenerator[0]).Where(f => f != null).Select(f => "unique:" + f.name));
                        floors.AddRange((choice.fixedEventFloorPrefabs ?? new GameObject[0]).Where(f => f != null).Select(f => "fixed:" + f.name));
                    }
                    if (stage is StageEntity_GrasslandTown town)
                    {
                        floors.AddRange((town.bossFloors ?? new FloorGenerator[0]).Where(f => f != null).Select(f => "boss:" + f.name));
                    }
                    var hits = floors.Where(f => f.IndexOf("Lizard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 f.IndexOf("Bird", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    if (hits.Count > 0)
                    {
                        Plugin.Log.LogInfo($"[SwitchDiag] stage {stage.name} ({stage.GetType().Name}) uses: {string.Join(", ", hits)}");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[SwitchDiag] stage scan failed: {e}");
            }
        }

        private static string DescribeProp(string kind, Transform t, string relatedSwitch, bool destiny,
            GameObject target, GameObject opposite, List<GameObject> targets, List<GameObject> opposites)
        {
            bool value = destiny
                ? SwitchManager.GetDestinySwitch(relatedSwitch, fallback: false)
                : SwitchManager.GetSwitch(relatedSwitch, fallback: false);
            IEnumerable<GameObject> on = new[] { target }.Concat(targets ?? new List<GameObject>()).Where(o => o != null);
            IEnumerable<GameObject> off = new[] { opposite }.Concat(opposites ?? new List<GameObject>()).Where(o => o != null);
            return $"{kind} prop {PathOf(t)}: switch '{relatedSwitch}' ({(destiny ? "destiny" : "normal")}) = {value} | " +
                   $"shown when ON: [{string.Join(", ", on.Select(o => o.name))}] | " +
                   $"shown when OFF: [{string.Join(", ", off.Select(o => o.name))}]";
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (int i = 0; t != null && i < 6; i++, t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string Fmt(Vector3 v) => $"({v.x:0.0}, {v.y:0.0})";
    }
}
