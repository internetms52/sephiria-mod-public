using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 高塔跟著原版章節的關卡走：第 n 座塔 = 目前章節（DungeonManager.Race.stages）的第 n 關。
    /// - 王：用那一關所屬地區的王房（BossFloorOrder 裡對應的那一格），小王跟著王走（RegionMinibossTag）。
    /// - 怪物加成：塔裡所有出怪器（一般怪、小王、王）改用那一關 StageEntity 的 additionalHP / ATK / DEF，
    ///   防護鎧甲（PLATEARMOR）照原版依「第幾關」加防禦。
    /// 塔的總數 = 章節的關卡數（TotalTowerRounds）：打完最後一關的王就結算，詛咒也在這幾輪內分完。
    /// （關卡用完還繼續的情況只在 TotalRounds 模式：王照章節順序從頭輪，加成停在最後一關。）
    ///
    /// 原版塔的樓層 stageName 是石像那一關（鼴鼠基地，加成 0），這裡不改 stageName（地圖、掉錢、商人等都還讀它），
    /// 只在生怪時覆寫加成。
    /// 另外 EnemySpawner 原版算攻擊時把百分比先轉 int（未滿 100% 等於沒加），塔裡改成生完再照正常比例加。
    /// </summary>
    internal static partial class TempleTower
    {
        private static ConfigEntry<bool> followChapterStages;
        private static ConfigEntry<string> skipStages;

        private static void BindStageConfig(ConfigFile config)
        {
            followChapterStages = config.Bind("TempleTower", "FollowChapterStages", true,
                "第 n 座塔照目前章節原版的第 n 關：王用那一關地區的王房，塔裡所有怪套用那一關的生命 / 攻擊 / 防禦加成。" +
                "塔的總數 = 章節的關卡數，打完最後一關的王就結算（取代 TotalRounds）。" +
                "false = 照 BossFloorOrder 的順序、打 TotalRounds 座，怪物加成維持石像那一關。");
            skipStages = config.Bind("TempleTower", "SkipStages", "QTempleNormal",
                "照章節關卡時略過的關卡（逗號分隔）。QTempleNormal 跟 QTemple 是同一個地區的兩個版本，只算一次。");
        }

        private static bool chapterBossesLogged;

        /// <summary>
        /// 診斷：列出目前章節每一關原版會出現的王房（StageEntity_Choice.fixedEventFloorPrefabs 裡 Boss 類型的，原版從中隨機挑；
        /// 草原城鎮用 bossFloors），對照 BossFloorOrder 有沒有漏。每次遊戲啟動只印一次。
        /// </summary>
        private static void LogChapterBossFloors()
        {
            if (chapterBossesLogged) return;
            try
            {
                RaceEntity race = DungeonManager.Instance != null ? DungeonManager.Instance.Race : null;
                if (race == null || race.stages == null) return;
                chapterBossesLogged = true;
                var lines = new List<string>();
                for (int i = 0; i < race.stages.Length; i++)
                {
                    StageEntity stage = race.stages[i];
                    if (stage == null) continue;
                    IEnumerable<string> bosses;
                    switch (stage)
                    {
                        case StageEntity_Choice choice:
                            bosses = (choice.fixedEventFloorPrefabs ?? new GameObject[0])
                                .Where(p => p != null && p.GetComponent<FloorGenerator>() is FloorGenerator g && g.floorThreatType == EFloorThreatType.Boss)
                                .Select(p => p.name);
                            break;
                        case StageEntity_GrasslandTown town:
                            bosses = (town.bossFloors ?? new FloorGenerator[0]).Where(g => g != null).Select(g => g.name);
                            break;
                        default:
                            bosses = new[] { $"({stage.GetType().Name})" };
                            break;
                    }
                    lines.Add($"    {i + 1}. {stage.name}: {string.Join(", ", bosses)}");
                }
                Plugin.Log.LogInfo($"[TempleTower] ===== vanilla chapter boss floors ({race.name}) =====\n" + string.Join("\n", lines) +
                                   $"\n    BossFloorOrder: {bossFloorOrder.Value}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TempleTower] chapter boss floor log failed: {e.Message}");
            }
        }

        private class StageStep
        {
            public string name;
            public string region;
            public int position;   // 在原版關卡清單的第幾關（1 開始），防護鎧甲用
            public int hp, atk, def;
        }

        /// <summary>目前章節的關卡順序（略過 SkipStages）。拿不到章節時回傳空清單。</summary>
        private static List<StageStep> ChapterSteps()
        {
            var steps = new List<StageStep>();
            RaceEntity race = DungeonManager.Instance != null ? DungeonManager.Instance.Race : null;
            if (race == null || race.stages == null)
            {
                return steps;
            }
            var skip = new HashSet<string>((skipStages.Value ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
            for (int i = 0; i < race.stages.Length; i++)
            {
                StageEntity stage = race.stages[i];
                if (stage == null || skip.Contains(stage.name)) continue;
                steps.Add(new StageStep
                {
                    name = stage.name, region = StageRegion(stage.name), position = i + 1,
                    hp = stage.additionalHP, atk = stage.additionalATK, def = stage.additionalDEF,
                });
            }
            return steps;
        }

        /// <summary>關卡的地區：名稱第一個底線前（Desert_Chapter2 → Desert、DeepCave_Dark → DeepCave）。</summary>
        private static string StageRegion(string stageName)
        {
            int cut = stageName.IndexOf('_');
            return cut > 0 ? stageName.Substring(0, cut) : stageName;
        }

        /// <summary>王房的地區：名稱第一個底線前，再去掉結尾的 Boss（GrasslandBoss_Panther → Grassland）。</summary>
        private static string BossRegion(string bossFloor)
        {
            string s = StageRegion(bossFloor);
            return s.EndsWith("Boss", StringComparison.Ordinal) && s.Length > 4 ? s.Substring(0, s.Length - 4) : s;
        }

        /// <summary>這一關對應 BossFloorOrder 的哪一格：關卡地區以那一格的地區開頭，挑最長的（QTempleNormal → QTemple）。</summary>
        private static int MatchSlot(string[][] order, StageStep step)
        {
            int best = -1, bestLength = 0;
            for (int i = 0; i < order.Length; i++)
            {
                string region = BossRegion(order[i][0]);
                if (step.region.StartsWith(region, StringComparison.Ordinal) && region.Length > bestLength)
                {
                    best = i;
                    bestLength = region.Length;
                }
            }
            return best;
        }

        /// <summary>
        /// 一共幾座塔：照章節時 = 章節的關卡數（打完最後一關的王就結算，詛咒也在這幾輪內分完）；
        /// 否則照 TotalRounds。
        /// </summary>
        private static int TotalTowerRounds()
        {
            if (followChapterStages.Value)
            {
                int count = ChapterSteps().Count;
                if (count > 0) return count;
            }
            return Math.Max(1, totalRounds.Value);
        }

        internal static int TowerRound()
        {
            return SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetInt(BossCountSaveKey, 0) : 0;
        }

        /// <summary>
        /// 照章節挑這座塔的王房那一格與第幾次輪到（同一格每輪到一次換下一個王）。
        /// 這一關對不到任何一格時回傳 false，改用舊的順序。
        /// </summary>
        private static bool TryChapterSlot(string[][] order, int round, out int slot, out int pass, out StageStep step)
        {
            slot = -1;
            pass = 0;
            step = null;
            if (!followChapterStages.Value) return false;
            List<StageStep> steps = ChapterSteps();
            if (steps.Count == 0) return false;
            step = steps[round % steps.Count];
            slot = MatchSlot(order, step);
            if (slot < 0) return false;
            for (int r = 0; r < round; r++)
            {
                if (MatchSlot(order, steps[r % steps.Count]) == slot) pass++;
            }
            return true;
        }

        /// <summary>這座塔的怪物加成：第 n 關的加成，用完停在最後一關；防護鎧甲照原版依第幾關加防禦。</summary>
        private static bool TryGetTowerBonus(FloorData floor, out int hp, out int atk, out int def, out string stageName)
        {
            hp = atk = def = 0;
            stageName = null;
            if (!enabled.Value || !followChapterStages.Value || floor == null || floor.globalX != TowerMarkerX)
            {
                return false;
            }
            List<StageStep> steps = ChapterSteps();
            if (steps.Count == 0) return false;
            StageStep step = steps[Math.Min(TowerRound(), steps.Count - 1)];
            hp = step.hp;
            atk = step.atk;
            def = step.def + PlateArmorDefense(step.position);
            stageName = step.name;
            return true;
        }

        /// <summary>原版 DungeonManager.GetHardModeDefense：防護鎧甲每級的值 ×（第幾關 − 1）。</summary>
        private static int PlateArmorDefense(int position)
        {
            DungeonManager dungeon = DungeonManager.Instance;
            return dungeon != null && position > 0 && dungeon.hardModeEnvironment.TryGetValue("PLATEARMOR", out int value)
                ? value * (position - 1)
                : 0;
        }

        // ---------- 套用加成 ----------

        // 手工地圖（神殿戰鬥圖、小王圖）：原版在 OnStartServer 依 stageName 設好加成，這裡接在後面覆寫
        [HarmonyPatch(typeof(EnemySpawner), nameof(EnemySpawner.OnStartServer))]
        [HarmonyPostfix]
        private static void EnemySpawner_StageBonus_Postfix(EnemySpawner __instance)
        {
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    !TryGetTowerBonus(floor, out int hp, out int atk, out int def, out string stageName))
                {
                    return;
                }
                __instance.additionalHPPercent = hp;
                __instance.additionalDefense = def;
                // 原版攻擊 = attack + attack × (int)(ATK% / 100)，未滿 100% 等於沒加；改成生完照比例加
                __instance.additionalAtkPercent = 0;
                if (atk != 0)
                {
                    __instance.OnPhaseSpawnEnd += units =>
                    {
                        foreach (UnitAvatar unit in units)
                        {
                            if (unit != null) unit.Networkattack = unit.attack + Mathf.RoundToInt(unit.attack * atk / 100f);
                        }
                    };
                }
                Plugin.Log.LogInfo($"[TempleTower] stage bonus on {floor.name} ({__instance.name}): {stageName} HP+{hp}% ATK+{atk}% DEF+{def}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stage bonus (EnemySpawner) failed: {e}");
            }
        }

        // 房間配置裡的出怪器（塔的地圖目前沒有，保險起見也處理）。攻擊照原版先轉 int。
        [HarmonyPatch(typeof(CommonEnemySpawner), nameof(CommonEnemySpawner.ServerBattleBegin))]
        [HarmonyPrefix]
        private static void CommonEnemySpawner_StageBonus_Prefix(CommonEnemySpawner __instance)
        {
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    !TryGetTowerBonus(floor, out int hp, out int atk, out int def, out string stageName))
                {
                    return;
                }
                int exp = Traverse.Create(__instance).Field("stageExpBonus").GetValue<int>();
                __instance.SetStage(exp, hp, atk, def);
                Plugin.Log.LogInfo($"[TempleTower] stage bonus on {floor.name} (common spawner): {stageName} HP+{hp}% ATK+{atk}% DEF+{def}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stage bonus (CommonEnemySpawner) failed: {e}");
            }
        }

        // 程序生成的出怪器（塔的地圖目前沒有，保險起見也處理）
        [HarmonyPatch(typeof(RandomEnemyPhaseSpawner), nameof(RandomEnemyPhaseSpawner.StartSpawn))]
        [HarmonyPrefix]
        private static void RandomEnemyPhaseSpawner_StageBonus_Prefix(RandomEnemyPhaseSpawner __instance)
        {
            try
            {
                if (!TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    !TryGetTowerBonus(floor, out int hp, out int atk, out int def, out string stageName))
                {
                    return;
                }
                __instance.additionalHPPercent = hp;
                __instance.additionalAtkPercent = atk;
                __instance.additionalDefense = def;
                Plugin.Log.LogInfo($"[TempleTower] stage bonus on {floor.name} (random spawner): {stageName} HP+{hp}% ATK+{atk}% DEF+{def}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stage bonus (RandomEnemyPhaseSpawner) failed: {e}");
            }
        }

        // 王：原版在 OnStartServer 裡依 stageName 算好加成並直接生出王，這裡把差額補上去
        [HarmonyPatch(typeof(BossSpawner), nameof(BossSpawner.OnStartServer))]
        [HarmonyPostfix]
        private static void BossSpawner_StageBonus_Postfix(BossSpawner __instance)
        {
            try
            {
                UnitAvatar boss = __instance.NetworkbossObject;
                if (boss == null || !TryGetFloorData(FindFloorOf(__instance), out FloorData floor) ||
                    !TryGetTowerBonus(floor, out int hp, out int atk, out int def, out string stageName))
                {
                    return;
                }
                // 原版已經套的（石像那一關）
                StageEntity original = DungeonManager.Instance.FindStage(floor.stageName);
                int oldHp = original != null ? original.additionalHP : 0;
                int oldAtk = original != null ? original.additionalATK : 0;
                int oldDef = (original != null ? original.additionalDEF : 0) + DungeonManager.Instance.GetHardModeDefense(floor.stageName);

                // 生命：原版 = 基礎 ×（100 + HP%）% ×（人數、頑強之軀），換掉第一項
                float ratio = boss.MaxHp > 0f ? boss.hp / boss.MaxHp : 0f;
                boss.NetworkmaxHp = boss.maxHp * (100f + hp) / (100f + oldHp);
                boss.SetHp(boss.MaxHp * ratio);
                if (atk != oldAtk) boss.AddCustomStat(ECustomStat.AllDamageBonus, atk - oldAtk);
                if (def != oldDef) boss.AddCustomStat(ECustomStat.DamageReduction, def - oldDef);
                // 出怪器自己的加成也要換：有些王之後才生出真正的本體，直接讀出怪器的數值
                // （圖書館的魔像在 OnStartServer 裡就生出來了，已在 ActivateDramaticDie 前先換過，這裡不會重複）
                AdjustSpawnerToTower(__instance, floor, hp, atk, def, oldHp, oldAtk, oldDef);
                Plugin.Log.LogInfo($"[TempleTower] stage bonus on boss {boss.name} ({floor.name}): {stageName} " +
                                   $"HP+{hp}% ATK+{atk}% DEF+{def} (was HP+{oldHp}% ATK+{oldAtk}% DEF+{oldDef}), HP -> {boss.MaxHp:0}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stage bonus (BossSpawner) failed: {e}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    /// <summary>
    /// 塔裡一般怪的種類跟著這座塔的關卡（也就是王的地區）走。
    /// 神殿戰鬥圖（FullyDesignedFloorGenerator）生成時會呼叫 StageEntity.GenerateMonsterSpawnData 決定怪物組合，
    /// 原版用樓層的 stageName（石像那一關），這裡在塔的樓層生成期間改用這座塔對應的關卡。
    /// 不套用地圖指定的派系（神殿圖的派系跟其他地區對不上），該難度沒有組合就往下、再往上找，都沒有就維持原版。
    /// </summary>
    internal static partial class TempleTower
    {
        private static StageEntity towerMonsterStage;

        [HarmonyPatch]
        private static class TowerMonsterKindPatch
        {
            private static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(FullyDesignedFloorGenerator), "GenerateInner"));
            }

            private static void Prefix(object __instance)
            {
                towerMonsterStage = null;
                try
                {
                    if (!Mirror.NetworkServer.active) return;
                    var generator = Traverse.Create(__instance).Field("<>4__this").GetValue<FullyDesignedFloorGenerator>();
                    if (generator == null || !DungeonManager.Instance.generatedFloors.TryGetValue(generator.guid, out FloorData floor) ||
                        !TryGetTowerBonus(floor, out _, out _, out _, out string stageName))
                    {
                        return;
                    }
                    towerMonsterStage = DungeonManager.Instance.FindStage(stageName);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"[TempleTower] tower monster kind setup failed: {e}");
                }
            }

            private static void Finalizer()
            {
                towerMonsterStage = null;
            }
        }

        [HarmonyPatch(typeof(StageEntity), nameof(StageEntity.GenerateMonsterSpawnData))]
        [HarmonyPrefix]
        private static bool StageEntity_GenerateMonsterSpawnData_Prefix(StageEntity __instance, int difficulty, ref MonsterSpawnPhases[] __result)
        {
            StageEntity target = towerMonsterStage;
            if (target == null || target == __instance)
            {
                return true;
            }
            try
            {
                towerMonsterStage = null;   // 避免下面的呼叫又被改道
                var tried = new List<int>();
                for (int d = difficulty; d >= 0; d--) tried.Add(d);
                for (int d = difficulty + 1; d <= difficulty + 6; d++) tried.Add(d);
                foreach (int d in tried)
                {
                    MonsterSpawnPhases[] pool = target.GenerateMonsterSpawnData(d, null);
                    if (pool != null && pool.Length > 0)
                    {
                        Plugin.Log.LogInfo($"[TempleTower] tower monsters from {target.name} (difficulty {d}, wanted {difficulty}): {pool.Length} groups, instead of {__instance.name}");
                        __result = pool;
                        return false;
                    }
                }
                Plugin.Log.LogWarning($"[TempleTower] {target.name} has no monster groups near difficulty {difficulty}, keeping {__instance.name}");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] tower monster kind failed: {e}");
                return true;
            }
            finally
            {
                towerMonsterStage = target;
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>
        /// 塔內樓層對應關卡的怪物生命、攻擊加成 %（給同伴成長用，跟怪物同一個數字）。
        /// 不是塔內樓層時回傳 false。
        /// </summary>
        internal static bool TryGetTowerStageBonus(string floorGuid, out int hp, out int atk)
        {
            hp = atk = 0;
            DungeonManager dungeon = DungeonManager.Instance;
            return dungeon != null && floorGuid != null && dungeon.generatedFloors.TryGetValue(floorGuid, out FloorData floor) &&
                   TryGetTowerBonus(floor, out hp, out atk, out _, out _);
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // 出怪器上的加成換成這座塔的（每個出怪器只換一次）
        private static readonly HashSet<int> towerAdjustedSpawners = new HashSet<int>();

        private static void AdjustSpawnerToTower(BossSpawner spawner, FloorData floor, int hp, int atk, int def, int oldHp, int oldAtk, int oldDef)
        {
            if (!towerAdjustedSpawners.Add(spawner.GetInstanceID())) return;
            spawner.hpBonusPercent = spawner.hpBonusPercent * (100f + hp) / (100f + oldHp);
            spawner.damageBonusPercent += atk - oldAtk;
            spawner.additionalDefense += def - oldDef;
            Plugin.Log.LogInfo($"[TempleTower] boss spawner {spawner.name} ({floor.name}) bonus -> HP {spawner.hpBonusPercent:0}% ATK +{spawner.damageBonusPercent:0}% DEF {spawner.additionalDefense}");
        }

        private static bool TryAdjustSpawnerToTower(BossSpawner spawner)
        {
            if (spawner == null || !TryGetFloorData(FindFloorOf(spawner), out FloorData floor) ||
                !TryGetTowerBonus(floor, out int hp, out int atk, out int def, out _))
            {
                return false;
            }
            StageEntity original = DungeonManager.Instance.FindStage(floor.stageName);
            int oldHp = original != null ? original.additionalHP : 0;
            int oldAtk = original != null ? original.additionalATK : 0;
            int oldDef = (original != null ? original.additionalDEF : 0) + DungeonManager.Instance.GetHardModeDefense(floor.stageName);
            AdjustSpawnerToTower(spawner, floor, hp, atk, def, oldHp, oldAtk, oldDef);
            return true;
        }

        // 圖書館的魔像：原版在 BossSpawner.OnStartServer 裡就召喚出來（讀出怪器的加成），比我們的 Postfix 早，
        // 所以召喚前先把出怪器的加成換成這座塔的
        [HarmonyPatch(typeof(UnitAI_MadArmadillo), nameof(UnitAI_MadArmadillo.ActivateDramaticDie))]
        [HarmonyPrefix]
        private static void MadArmadillo_ActivateDramaticDie_Prefix(BossEnvironment environment)
        {
            try
            {
                if (!enabled.Value || !Mirror.NetworkServer.active || environment == null) return;
                TryAdjustSpawnerToTower(environment.GetComponent<BossSpawner>());
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] golem stage bonus failed: {e}");
            }
        }

        // 驗證用：圖書館的魔像生成時，印出出怪器上的加成和魔像的血量（魔像的血量 = 原始 × 出怪器 hpBonusPercent / 100）
        [HarmonyPatch(typeof(UnitAI_MadArmadillo), nameof(UnitAI_MadArmadillo.ActivateDramaticDie))]
        [HarmonyPostfix]
        private static void MadArmadillo_ActivateDramaticDie_Postfix(UnitAI_MadArmadillo __instance, BossEnvironment environment)
        {
            try
            {
                Unit_ArmadilloGolem golem = __instance.Networkgolem;
                BossSpawner spawner = environment != null ? environment.GetComponent<BossSpawner>() : null;
                if (golem == null || spawner == null) return;
                float bonus = spawner.hpBonusPercent;
                Plugin.Log.LogInfo($"[TempleTower] armadillo golem: maxHp {golem.MaxHp:0} (spawner hpBonus {bonus:0}% -> base {golem.MaxHp / (bonus / 100f):0}), " +
                                   $"damage bonus {spawner.damageBonusPercent:0}%, defense {spawner.additionalDefense}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] golem log failed: {e}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // 結算畫面的地名：塔的樓層原版 stageName 是鼴鼠基地，這裡改成這座塔對應的關卡（同時記進遊玩紀錄）。
        // 原版在 OnOpened 裡先設好 stageName，接著呼叫 ShouldSkipRunResult，再存紀錄、顯示地名，所以在這裡換掉。
        private static readonly AccessTools.FieldRef<UI_GameOverLabel, string> GameOverStageName =
            AccessTools.FieldRefAccess<UI_GameOverLabel, string>("stageName");
        private static readonly AccessTools.FieldRef<UI_GameOverLabel, PlayerAvatar> GameOverPlayer =
            AccessTools.FieldRefAccess<UI_GameOverLabel, PlayerAvatar>("playerAvatar");

        [HarmonyPatch(typeof(UI_GameOverLabel), "ShouldSkipRunResult")]
        [HarmonyPrefix]
        private static void GameOver_ShouldSkipRunResult_Prefix(UI_GameOverLabel __instance)
        {
            try
            {
                if (!enabled.Value || DungeonManager.Instance == null) return;
                PlayerAvatar player = GameOverPlayer(__instance);
                if (player == null || player.currentFloorGuid == null ||
                    !DungeonManager.Instance.generatedFloors.TryGetValue(player.currentFloorGuid, out FloorData floor))
                {
                    return;
                }
                if (floor.globalX != TowerMarkerX && !IsTowerCamp(floor.guid, out _)) return;
                List<StageStep> steps = ChapterSteps();
                if (steps.Count == 0) return;
                string name = steps[Math.Min(TowerRound(), steps.Count - 1)].name;
                if (GameOverStageName(__instance) == name) return;
                Plugin.Log.LogInfo($"[TempleTower] game over place: {GameOverStageName(__instance)} -> {name}");
                GameOverStageName(__instance) = name;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] game over place failed: {e}");
            }
        }
    }
}
