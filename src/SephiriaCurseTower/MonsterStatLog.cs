using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 量測用：每隻怪（一般怪、中頭目、王）生成後，把最終的生命、攻擊、防禦寫進 log，用來比較各區域的怪物強度。
    ///
    /// 原版的出怪器與加成來源（v1.1.3），加成都來自樓層 stageName 對應的 StageEntity（additionalHP / ATK / DEF），
    /// 樓層的 difficulty 只影響程序生成圖抽哪些怪（StageEntity.GenerateMonsterSpawnData），不影響數值：
    /// - RandomEnemyPhaseSpawner：程序生成圖的一般怪。攻擊 += attack × ATK%（正常計算）。
    /// - CommonEnemySpawner：房間配置裡的出怪器。攻擊 += attack × (int)(ATK% / 100)，未滿 100% 等於沒加。
    /// - EnemySpawner：手工地圖（神殿戰鬥圖、小王圖）。攻擊同樣先轉 int。
    /// - BossSpawner：王。生命 ×(100 + HP%)%，傷害走 AllDamageBonus +ATK%。
    ///
    /// 晚一幀再讀，讓其他 patch（例如高塔小王的削弱）先套用，記下的是實際打到的數值。
    /// </summary>
    [HarmonyPatch]
    internal static class MonsterStatLog
    {
        private static ConfigEntry<bool> enabled;

        // 同一隻怪只記一次
        private static readonly HashSet<int> loggedUnits = new HashSet<int>();

        private static readonly AccessTools.FieldRef<RandomEnemyPhaseSpawner, List<UnitAvatar>> randomSpawned =
            AccessTools.FieldRefAccess<RandomEnemyPhaseSpawner, List<UnitAvatar>>("spawned");
        private static readonly AccessTools.FieldRef<CommonEnemySpawner, List<UnitAvatar>> commonSpawned =
            AccessTools.FieldRefAccess<CommonEnemySpawner, List<UnitAvatar>>("spawned");

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("StatLog", "Enabled", true,
                "量測用：每隻怪生成後把生命、攻擊、防禦寫進 log（[StatLog]）。量完可以關掉。");
        }

        // ---------- 手工地圖（EnemySpawner）：有生完一波的事件 ----------

        [HarmonyPatch(typeof(EnemySpawner), nameof(EnemySpawner.OnStartServer))]
        [HarmonyPostfix]
        private static void EnemySpawner_OnStartServer_Postfix(EnemySpawner __instance)
        {
            if (!enabled.Value) return;
            EnemySpawner spawner = __instance;
            spawner.OnPhaseSpawnEnd += units =>
            {
                if (spawner != null && units != null && units.Count > 0)
                {
                    spawner.StartCoroutine(LogNextFrame(units, spawner.parent, spawner, "EnemySpawner",
                        $"HP+{spawner.additionalHPPercent}% ATK+{spawner.additionalAtkPercent}%(int) DEF+{spawner.additionalDefense}"));
                }
            };
        }

        // ---------- 程序生成圖（RandomEnemyPhaseSpawner、CommonEnemySpawner）：沒有事件，開始出怪後輪詢 spawned ----------

        [HarmonyPatch(typeof(RandomEnemyPhaseSpawner), nameof(RandomEnemyPhaseSpawner.StartSpawn))]
        [HarmonyPostfix]
        private static void RandomEnemyPhaseSpawner_StartSpawn_Postfix(RandomEnemyPhaseSpawner __instance)
        {
            if (!enabled.Value) return;
            RandomEnemyPhaseSpawner s = __instance;
            s.StartCoroutine(Poll(s, () => randomSpawned(s), "RandomEnemyPhaseSpawner",
                $"HP+{s.additionalHPPercent}% ATK+{s.additionalAtkPercent}% DEF+{s.additionalDefense}"));
        }

        [HarmonyPatch(typeof(CommonEnemySpawner), nameof(CommonEnemySpawner.ServerBattleBegin))]
        [HarmonyPostfix]
        private static void CommonEnemySpawner_ServerBattleBegin_Postfix(CommonEnemySpawner __instance)
        {
            if (!enabled.Value) return;
            CommonEnemySpawner s = __instance;
            Traverse t = Traverse.Create(s);
            s.StartCoroutine(Poll(s, () => commonSpawned(s), "CommonEnemySpawner",
                $"HP+{t.Field("stageHPPercent").GetValue<float>()}% ATK+{t.Field("stageAtkPercent").GetValue<float>()}%(int) " +
                $"DEF+{t.Field("stageDefense").GetValue<int>()}"));
        }

        private static IEnumerator Poll(MonoBehaviour spawner, Func<List<UnitAvatar>> getSpawned, string kind, string spawnerInfo)
        {
            // 分好幾波出怪：每 0.5 秒看一次有沒有新的怪，最多看 10 分鐘
            for (float elapsed = 0f; elapsed < 600f && spawner != null; elapsed += 0.5f)
            {
                yield return new WaitForSeconds(0.5f);
                if (spawner == null) yield break;
                List<UnitAvatar> fresh = new List<UnitAvatar>();
                List<UnitAvatar> spawned;
                try { spawned = getSpawned(); } catch (Exception) { yield break; }
                if (spawned == null) continue;
                foreach (UnitAvatar unit in spawned)
                {
                    if (unit != null && !loggedUnits.Contains(unit.GetInstanceID()))
                    {
                        fresh.Add(unit);
                    }
                }
                if (fresh.Count > 0)
                {
                    WriteLog(fresh, null, spawner, kind, spawnerInfo);
                }
            }
        }

        // ---------- 王 ----------

        [HarmonyPatch(typeof(BossSpawner), nameof(BossSpawner.OnStartServer))]
        [HarmonyPostfix]
        private static void BossSpawner_OnStartServer_Postfix(BossSpawner __instance)
        {
            if (!enabled.Value || __instance.NetworkbossObject == null) return;
            __instance.StartCoroutine(LogNextFrame(new List<UnitAvatar> { __instance.NetworkbossObject }, __instance.parent, __instance,
                "BossSpawner", $"DEF+{__instance.additionalDefense}"));
        }

        // ---------- 共用 ----------

        private static IEnumerator LogNextFrame(List<UnitAvatar> units, FloorGenerator parent, Component source, string kind, string spawnerInfo)
        {
            yield return null;
            WriteLog(units, parent, source, kind, spawnerInfo);
        }

        private static void WriteLog(List<UnitAvatar> units, FloorGenerator parent, Component source, string kind, string spawnerInfo)
        {
            try
            {
                FloorGenerator floor = parent != null ? parent : source != null ? source.GetComponentInParent<FloorGenerator>() : null;
                if (floor == null && source != null)
                {
                    // 程序生成圖的出怪器生在場景根目錄，找最近的樓層
                    Vector3 pos = source.transform.position;
                    float best = float.MaxValue;
                    foreach (FloorGenerator f in FloorGenerator.FloorGenerators)
                    {
                        if (f == null) continue;
                        float d = (f.transform.position - pos).sqrMagnitude;
                        if (d < best) { best = d; floor = f; }
                    }
                }
                FloorData data = floor != null ? floor.DataOnServer : null;
                string floorName = data?.name ?? (floor != null ? floor.name : "?");
                string stageName = data?.stageName ?? "?";
                bool tower = data != null && data.globalX == TempleTower.TowerMarkerX;

                string stageInfo = "";
                StageEntity stage = DungeonManager.Instance != null && data != null ? DungeonManager.Instance.FindStage(stageName) : null;
                if (stage != null)
                {
                    stageInfo = $" | stageBonus HP+{stage.additionalHP}% ATK+{stage.additionalATK}% DEF+{stage.additionalDEF}";
                }

                Plugin.Log.LogInfo($"[StatLog] floor {floorName} stage {stageName} difficulty {data?.difficulty.ToString() ?? "?"}" +
                                   $"{(tower ? " TOWER" : "")} | {kind} {spawnerInfo}{stageInfo}");
                foreach (UnitAvatar unit in units)
                {
                    if (unit == null || !loggedUnits.Add(unit.GetInstanceID())) continue;
                    Plugin.Log.LogInfo(
                        $"[StatLog]   {unit.name.Replace("(Clone)", "")} [{unit.monsterType}]" +
                        $" HP {unit.MaxHp:0}" +
                        $" ATK {unit.attack}" +
                        $" dmgBonus {unit.GetCustomStat(ECustomStat.AllDamageBonus):+0;-0;0}%" +
                        $" DEF {unit.GetCustomStat(ECustomStat.DamageReduction)}" +
                        $" atkSpeed {unit.GetCustomStat(ECustomStat.AttackSpeed):+0;-0;0}%" +
                        $" superArmor {unit.InitializedMaxSuperArmor:0}");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[StatLog] failed: {e}");
            }
        }
    }
}
