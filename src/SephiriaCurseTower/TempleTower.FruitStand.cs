using System;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 營地的水果攤：從兔子鎮（TheRabbittown）的樓層預製物複製原版的「FruitSkewerSelector」放進營地。
    /// 原版這個物件本身是隱形的（只有 BoxCollider2D + Interactable + FruitSkewerSelector），水果攤的圖是樓層另外擺的。
    /// 不是網路物件：每個玩家各自放一份（跟看板一樣）。
    /// 互動時原版呼叫 FruitSkewerSelector.OpenUI；在塔的營地改成用高塔模式打開面板（見 TempleTower.FruitSkewerTest.cs）。
    /// </summary>
    internal static partial class TempleTower
    {
        private const string FruitStandSourceFloor = "TheRabbittown";
        private const string FruitStandSourceChild = "FruitSkewerSelector";
        private const string FruitStandObjectName = "TempleTower_FruitStand";
        private static ConfigEntry<string> fruitStandPosition;

        private static void BindFruitStandConfig(ConfigFile config)
        {
            fruitStandPosition = config.Bind("TempleTower", "FruitStandPosition", "-14.7,-9.03",
                "營地水果攤（調整高塔水果）的位置（營地內的相對座標 \"x,y\"，可用 F8 量）。空白 = 營地樓梯旁邊。");
        }

        private static void PlaceFruitStand(FloorGenerator floor)
        {
            try
            {
                if (!enabled.Value || floor == null || !IsTowerCamp(floor.guid, out _) || floor.transform.Find(FruitStandObjectName) != null)
                {
                    return;
                }
                Transform source = FindFruitStandSource();
                if (source == null)
                {
                    Plugin.Log.LogError("[TempleTower] fruit stand source not found");
                    return;
                }

                // 位置：設定檔指定的，否則放在營地樓梯旁邊
                Vector3 position;
                string where;
                if (TryParsePosition(fruitStandPosition, out Vector2 custom))
                {
                    position = floor.transform.position + (Vector3)custom;
                    where = "config";
                }
                else
                {
                    Transform stair = floor.GetComponentsInChildren<DungeonStair>(true).Select(s => s.transform)
                        .Concat(floor.GetComponentsInChildren<DungeonStairCustom>(true).Select(s => s.transform))
                        .FirstOrDefault();
                    position = stair != null ? stair.position + new Vector3(2.5f, 0f) : floor.transform.position + (Vector3)DefaultBoardPosition;
                    where = stair != null ? $"next to stair '{stair.name}'" : "default (no stair found)";
                }

                GameObject clone = UnityEngine.Object.Instantiate(source.gameObject, position, Quaternion.identity, floor.transform);
                clone.name = FruitStandObjectName;
                clone.SetActive(true);
                BoxCollider2D box = clone.GetComponent<BoxCollider2D>();
                Plugin.Log.LogInfo($"[TempleTower] fruit stand placed at local {position - floor.transform.position} ({where}), " +
                                   $"collider {(box != null ? $"size {box.size} offset {box.offset} trigger={box.isTrigger}" : "none")}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] place fruit stand failed: {e}");
            }
        }

        private static Transform FindFruitStandSource()
        {
            GameObject floor = PrefabCatalog.Floor(FruitStandSourceFloor, out _);
            Transform child = floor != null ? floor.GetComponentsInChildren<FruitSkewerSelector>(true).Select(s => s.transform).FirstOrDefault() : null;
            if (child != null) return child;
            // 備案：任何一個預製物裡的水果攤
            return PrefabCatalog.Loaded<FruitSkewerSelector>()
                .Where(s => s != null && !s.gameObject.scene.IsValid())
                .Select(s => s.transform)
                .FirstOrDefault();
        }

        // 營地的水果攤：用高塔模式打開面板（其他地方照原版）
        [HarmonyPatch(typeof(FruitSkewerSelector), nameof(FruitSkewerSelector.OpenUI))]
        [HarmonyPrefix]
        private static bool FruitSkewerSelector_OpenUI_Prefix(FruitSkewerSelector __instance)
        {
            try
            {
                if (!enabled.Value || __instance.gameObject.name != FruitStandObjectName) return true;
                OpenTowerFruitPanel();
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] fruit stand open failed: {e}");
                return false;
            }
        }
    }
}
