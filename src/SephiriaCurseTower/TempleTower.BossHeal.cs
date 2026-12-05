using System;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // ---------- 王打完掉補血 ----------
        // 原版有些王打倒後會在獎勵區生一個補血物件（BossSpawner.spawnHPRestoreProp + hpRestorePropID，
        // 深洞的烏鴉、蜥蜴是 HPDispenserQ），有些王房裡本來就放著 HPDispenser（草原豹、圖書館），
        // 其他的（地鼠、沙漠、神殿）補血在樓下或根本沒有；塔裡打完王直接回營地，樓下那間不會去。
        // 這裡在塔的王房生王時，兩者都沒有的就把 spawnHPRestoreProp 打開，讓原版自己在獎勵區生補血。
        private static ConfigEntry<string> bossHpRestoreProp;
        private static bool hpRestorePropsLogged;

        private static void BindBossHealConfig(ConfigFile config)
        {
            bossHpRestoreProp = config.Bind("TempleTower", "BossHPRestoreProp", "HPDispenser",
                "塔裡的王房沒有補血時，打倒王後在獎勵區生的補血物件（PropDatabase 的 ID，例如 HPDispenser、HPDispenserQ）。" +
                "空白 = 不加（照原版）。");
        }

        // 在王的死亡演出結束、原版發獎勵之前才判斷：生王的時候房裡的網路物件（NetProps 底下的 HPDispenser）
        // 可能還沒生出來，也不一定掛在樓層底下，所以改成找場上所有 HPDispenser、看是不是在這一層。
        [HarmonyPatch(typeof(BossSpawner), "ServerEndBossDramaticDie")]
        [HarmonyPrefix]
        private static void BossSpawner_BossHeal_Prefix(BossSpawner __instance)
        {
            try
            {
                if (!enabled.Value || !Mirror.NetworkServer.active) return;
                FloorGenerator floorGen = FindFloorOf(__instance);
                if (!TryGetFloorData(floorGen, out FloorData floor) || !IsTowerBoss(floor)) return;   // 封印克里弗沒有塔的標記，不算塔王
                LogHpRestoreProps();

                var roomHeals = UnityEngine.Object.FindObjectsByType<HPDispenser>(UnityEngine.FindObjectsInactive.Include, UnityEngine.FindObjectsSortMode.None)
                    .Where(d => d != null && FindFloorOf(d) == floorGen)
                    .ToList();
                bool roomHeal = roomHeals.Count > 0;
                string state = $"enableReward={__instance.enableReward}, spawnHPRestoreProp={__instance.spawnHPRestoreProp}" +
                               $" ({__instance.hpRestorePropID}), HPDispenser on floor={roomHeals.Count}" +
                               (roomHeal ? $" [{string.Join(", ", roomHeals.Select(d => $"{d.name}@{d.transform.position}"))}]" : "");
                string id = (bossHpRestoreProp.Value ?? "").Trim();
                // 原版關掉獎勵的王（深淵 Q、神殿 QQ）打完本來就什麼都不給，照原版
                if (!__instance.enableReward || __instance.spawnHPRestoreProp || roomHeal || id.Length == 0)
                {
                    Plugin.Log.LogInfo($"[TempleTower] boss heal ({floor.name}/{__instance.name}): unchanged, {state}");
                    return;
                }
                // 最後一座塔打完就結算，原版沒補血就照原版不加
                if (IsLastTowerBoss(floor))
                {
                    Plugin.Log.LogInfo($"[TempleTower] boss heal ({floor.name}/{__instance.name}): unchanged (final tower), {state}");
                    return;
                }
                PropEntity prop = PropDatabase.FindPropById(id);
                if (prop == null || prop.propPrefab == null)
                {
                    Plugin.Log.LogWarning($"[TempleTower] boss heal ({floor.name}): prop '{id}' not found, unchanged");
                    return;
                }
                __instance.spawnHPRestoreProp = true;
                __instance.hpRestorePropID = id;
                Plugin.Log.LogInfo($"[TempleTower] boss heal ({floor.name}/{__instance.name}): added {id}, was {state}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] boss heal failed: {e}");
            }
        }


        /// <summary>
        /// 這個王是不是最後一座塔的王。實測死亡演出結束比 ClearBoss（計數 +1）早，
        /// 保險起見還是看這座塔記過打完沒：記過了 = 計數已含這一隻，還沒 = 要自己 +1。
        /// </summary>
        private static bool IsLastTowerBoss(FloorData floor)
        {
            if (SaveManager.CurrentRun == null || !TryGetVisit(floor.guid, out TowerVisit visit)) return false;
            int bosses = SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0);
            if (!IsTowerCleared(visit.campGuid)) bosses++;
            return bosses >= TotalTowerRounds();
        }

        /// <summary>診斷：PropDatabase 裡所有掛 HPDispenser 的物件和補血 %，每次遊戲啟動印一次。</summary>
        private static void LogHpRestoreProps()
        {
            if (hpRestorePropsLogged) return;
            hpRestorePropsLogged = true;
            var lines = PropDatabase.GetAll()
                .Where(p => p != null && p.propPrefab != null && p.propPrefab.GetComponent<HPDispenser>() != null)
                .Select(p => $"{p.id}: healPercent={p.propPrefab.GetComponent<HPDispenser>().healPercent}, prefab={p.propPrefab.name}");
            Plugin.Log.LogInfo("[TempleTower] HP restore props: " + string.Join(" | ", lines));
        }
    }
}
