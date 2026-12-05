using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>每幀由 Plugin.Update 呼叫：F8 記錄玩家在目前樓層的相對座標。</summary>
        internal static void Tick()
        {
            try
            {
                if (!debugTools.Value)
                {
                    return;   // 開發用的按鍵（F8 位置、F9～F12 掃描）
                }
                var keyboard = UnityEngine.InputSystem.Keyboard.current;
                if (enabled.Value && keyboard != null && keyboard.f12Key.wasPressedThisFrame && keyboard.ctrlKey.isPressed)
                {
                    // Ctrl+F12：分類抽選模擬（F12 本身是掃描，所以 Ctrl 要先判斷）
                    SimulateCategoryDraw();
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f2Key.wasPressedThisFrame)
                {
                    // 跳到深淵 Q 前面那座塔（深層洞窟）
                    SkipToRoundForTesting(ChapterSteps().FindIndex(IsChainedStep) - 1);
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f3Key.wasPressedThisFrame)
                {
                    SkipToRoundForTesting(TotalTowerRounds() - 1);
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f4Key.wasPressedThisFrame)
                {
                    DumpFruitStands();
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f5Key.wasPressedThisFrame)
                {
                    OpenTowerFruitPanel();
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f6Key.wasPressedThisFrame)
                {
                    SpawnNextMerchantCandidate();
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f7Key.wasPressedThisFrame)
                {
                    RebuildTowerForTesting();
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f9Key.wasPressedThisFrame)
                {
                    ScanAllMinibosses(notify: true);
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f10Key.wasPressedThisFrame)
                {
                    ScanAllBosses(notify: true);
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f12Key.wasPressedThisFrame)
                {
                    ScanEventRooms(notify: true);
                    DumpMiracles();
                    DumpStageLengths();
                    DumpSpecialRooms();
                    DumpObelisks();
                    DumpComboEffects();
                    DumpMerchants();
                    DumpRewardPrefabs();
                    DumpItemCategoryTable();
                    return;
                }
                if (enabled.Value && keyboard != null && keyboard.f11Key.wasPressedThisFrame)
                {
                    LogHardModeShards("F11", notify: true);
                    return;
                }
                if (!enabled.Value || keyboard == null || !keyboard.f8Key.wasPressedThisFrame)
                {
                    return;
                }
                PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                if (player == null)
                {
                    return;
                }
                FloorGenerator floor = FindFloorOf(player);
                Vector3 local = player.transform.position - (floor != null ? floor.transform.position : Vector3.zero);
                string text = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##},{1:0.##}", local.x, local.y);
                Plugin.Log.LogInfo($"[TempleTower] F8 position on {(floor != null ? floor.FloorDataName : "?")}: {text}");
                ShowMessage($"{(floor != null ? floor.FloorDataName : "?")}: {text}");
                DumpObjectsNear(floor, player.transform.position, 10f);
                // 場上（不一定掛在樓層底下）的分解站：網路生成的物件不會在樓層的子物件裡
                foreach (SalvageStation s in UnityEngine.Object.FindObjectsByType<SalvageStation>(FindObjectsSortMode.None))
                {
                    Vector3 sp = s.transform.position - (floor != null ? floor.transform.position : Vector3.zero);
                    Plugin.Log.LogInfo($"[NearDump] SalvageStation in scene: {s.name} @ {(Vector2)sp}, parent {(s.transform.parent != null ? s.transform.parent.name : "-")}, floorGuid {s.NetworkfloorGuid}, uses {s.UsedCount}/{s.maxUses}");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[TempleTower] F8 failed: {e.Message}");
            }
        }

        /// <summary>
        /// 開發用（F7，要在營地）：用同一個石像重建一座新塔（新的營地與看板），把玩家移到新營地。
        /// 舊塔的路線資料拿掉，石像之後會找到新營地。上一輪的應拿數不算進欠數。
        /// </summary>
        private static void RebuildTowerForTesting()
        {
            DungeonManager dungeon = DungeonManager.Instance;
            PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
            if (dungeon == null || !dungeon.isServer || player == null || !IsTowerCamp(player.currentFloorGuid, out _) ||
                !TryGetVisit(player.currentFloorGuid, out TowerVisit campVisit) ||
                !dungeon.generatedFloors.TryGetValue(campVisit.originGuid, out FloorData originData))
            {
                ShowMessage(Text("要在營地（房主）才能重建高塔。", "要在营地（房主）才能重建高塔。", "Rebuild only works in the camp (host)."));
                return;
            }
            string oldCamp = player.currentFloorGuid;
            foreach (string guid in visits.Where(v => v.Key == oldCamp || v.Value.campGuid == oldCamp).Select(v => v.Key).ToList())
            {
                visits.Remove(guid);
            }
            string newCamp = CreateTower(dungeon, campVisit.originGuid, originData, campVisit.returnPosition);
            if (newCamp == null)
            {
                ShowMessage("rebuild failed");
                return;
            }
            Plugin.Log.LogInfo($"[TempleTower] F7 rebuilt tower: {oldCamp} -> {newCamp}");
            MoveParty(dungeon, player, newCamp);
        }

        /// <summary>開發用（要在營地）：F2 跳到深淵 Q 前面那座塔，F3 跳到最後一座塔，並重建營地與看板。</summary>
        private static void SkipToRoundForTesting(int bossesDefeated)
        {
            PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
            if (!NetworkServer.active || SaveManager.CurrentRun == null || player == null || bossesDefeated < 0 ||
                !IsTowerCamp(player.currentFloorGuid, out _))
            {
                ShowMessage(Text("要在營地（房主）才能跳關。", "要在营地（房主）才能跳关。", "Only works in the camp (host)."));
                return;
            }
            SaveManager.CurrentRun.SetInt(BossCountSaveKey, bossesDefeated);
            RebuildTowerForTesting();
        }

        // F6 測試用：輪流生出候選商人，找「會賣特殊道具」的那一個
        private static readonly string[] MerchantCandidates =
        {
            WitchHatMerchantId, "Traveler_Merchant_Taz",
        };
        private static int merchantCandidateIndex;

        private static void SpawnNextMerchantCandidate()
        {
            if (!NetworkServer.active || GameCamera.Instance == null || GameCamera.Instance.Observer == null)
            {
                return;
            }
            int slot = merchantCandidateIndex % MerchantCandidates.Length;
            string id = MerchantCandidates[slot];
            merchantCandidateIndex++;
            // 每個錯開 3 格，避免攤位疊在一起
            Vector3 pos = GameCamera.Instance.Observer.transform.position + new Vector3(2f + slot * 3f, 0f, 0f);
            if (SpawnMerchantNpc(id, pos, UnityEngine.Random.Range(1, int.MaxValue)) != null)
            {
                Plugin.Log.LogInfo($"[TempleTower] F6: spawned merchant {id}");
            }
        }

        // ---------- 中頭目清單掃描（F9，或第一次進樓層時自動跑一次） ----------

        private static bool minibossScanDone;

        /// <summary>
        /// 掃遊戲裡所有中頭目地圖（floorThreatType = MiniBoss），把裡面的中頭目寫進 log：
        /// 地圖物件上的 EnemySpawner、房間配置（presetDirectory_*）、精英怪池都看。
        /// </summary>
        internal static void ScanAllMinibosses(bool notify = false)
        {
            minibossScanDone = true;
            try
            {
                if (RaceDatabase.floorGeneratorDictionary == null)
                {
                    Plugin.Log.LogWarning("[TempleTower] miniboss scan: floor database not ready");
                    return;
                }
                Plugin.Log.LogInfo("[TempleTower] ===== miniboss scan begin =====");
                foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                {
                    FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                    bool nameHint = prefab.name.IndexOf("miniboss", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (generator == null || (generator.floorThreatType != EFloorThreatType.MiniBoss && !nameHint))
                    {
                        continue;
                    }
                    var found = new List<string>();

                    // 1. 地圖物件上直接擺的出怪器
                    foreach (EnemySpawner spawner in prefab.GetComponentsInChildren<EnemySpawner>(true))
                    {
                        if (spawner.spawnDatasByPhase == null) continue;
                        foreach (MonsterSpawnData d in spawner.spawnDatasByPhase.Where(p => p?.spawnDatas != null).SelectMany(p => p.spawnDatas))
                        {
                            if (d?.spawnEntity != null && d.monsterType != EMonsterType.Normal)
                            {
                                found.Add($"{d.spawnEntity.name}[{d.monsterType}] (spawner {spawner.name})");
                            }
                        }
                    }

                    // 2. 程序生成：精英怪池與房間配置（一般程序生成、圖書館式都看）
                    if (generator is EnhancedProceduralFloorGenerator procedural && procedural.eliteMonsterSpawnPool != null)
                    {
                        found.AddRange(procedural.eliteMonsterSpawnPool.Where(e => e != null).Select(e => $"{e.name} (elite pool)"));
                    }
                    foreach (PresetProp prop in PresetProps(generator))
                    {
                        List<MonsterSpawnPhase> phases = ParseMinibossSpawner(prop.options);
                        if (phases == null) continue;
                        foreach (MonsterSpawnData d in phases.SelectMany(p => p.spawnDatas).Where(d => d.monsterType != EMonsterType.Normal))
                        {
                            found.Add($"{d.spawnEntity.name}[{d.monsterType}] (preset {prop.dir} / {prop.room})");
                        }
                    }

                    // 3. 其他種類的出怪物件：只列名稱，方便之後追
                    var otherSpawners = prefab.GetComponentsInChildren<MonoBehaviour>(true)
                        .Where(c => c != null && !(c is EnemySpawner) && c.GetType().Name.IndexOf("Spawn", StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(c => $"{c.GetType().Name}:{c.name}")
                        .Distinct()
                        .ToList();

                    Plugin.Log.LogInfo($"[TempleTower] [MB] {prefab.name} ({generator.GetType().Name}, threat {generator.floorThreatType}): " +
                                       (found.Count > 0 ? string.Join(", ", found.Distinct()) : "<no miniboss found>") +
                                       (otherSpawners.Count > 0 ? $" | other spawners: {string.Join(", ", otherSpawners)}" : ""));
                }
                Plugin.Log.LogInfo("[TempleTower] ===== miniboss scan end =====");
                if (notify)
                {
                    ShowMessage(Text("中頭目清單已寫入 log。", "中头目清单已写入 log。", "Miniboss list written to the log."));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] miniboss scan failed: {e}");
            }
        }

        /// <summary>
        /// 掃所有王房（floorThreatType = Boss，或名稱含 boss），列出：王是誰、出口樓梯、
        /// 打完會動到的劇情（開關、成就、通關類型、腳本）、可能有過場的物件。
        /// </summary>
        internal static void ScanAllBosses(bool notify = false)
        {
            try
            {
                if (RaceDatabase.floorGeneratorDictionary == null)
                {
                    Plugin.Log.LogWarning("[TempleTower] boss scan: floor database not ready");
                    return;
                }
                Plugin.Log.LogInfo("[TempleTower] ===== boss scan begin =====");
                foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                {
                    FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                    bool nameHint = prefab.name.IndexOf("boss", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                    prefab.name.IndexOf("miniboss", StringComparison.OrdinalIgnoreCase) < 0;
                    if (generator == null || (generator.floorThreatType != EFloorThreatType.Boss && !nameHint))
                    {
                        continue;
                    }
                    var bosses = new List<string>();
                    foreach (BossSpawner spawner in prefab.GetComponentsInChildren<BossSpawner>(true))
                    {
                        string unit = spawner.bossSocialID != null
                            ? $"{spawner.bossSocialID.name}/{(spawner.bossSocialID.avatarPrefab != null ? spawner.bossSocialID.avatarPrefab.name : "?")}"
                            : "?";
                        var flags = new List<string>();
                        if (!string.IsNullOrEmpty(spawner.achievementID)) flags.Add($"achv={spawner.achievementID}");
                        if (!string.IsNullOrEmpty(spawner.clearSwitchName)) flags.Add($"switch={spawner.clearSwitchName}");
                        if (spawner.gameClearType != 0) flags.Add($"gameClear={spawner.gameClearType}");
                        if (!string.IsNullOrEmpty(spawner.clearMiniscript)) flags.Add("clearScript");
                        if (!string.IsNullOrEmpty(spawner.setGameClearTypeMiniscript)) flags.Add("gameClearScript");
                        if (!string.IsNullOrEmpty(spawner.detectSwitchName)) flags.Add($"detect={spawner.detectSwitchName}");
                        flags.Add($"start={spawner.bossBattleStartDetectType}");
                        if (spawner.spawnHPRestoreProp) flags.Add($"HPRESTORE={spawner.hpRestorePropID}");
                        if (!spawner.enableReward) flags.Add("NOREWARD");   // 原版關掉獎勵：補血、賽菲莉特、獎勵 prefab 都不生
                        bosses.Add($"{spawner.GetType().Name}:{spawner.name} -> {unit} [{string.Join(", ", flags)}]");
                    }
                    var stairs = new List<string>();
                    foreach (DungeonStair stair in prefab.GetComponentsInChildren<DungeonStair>(true))
                    {
                        stairs.Add($"{stair.name}({stair.stairDir}{(stair.isLocked ? ",locked" : "")})");
                    }
                    foreach (DungeonStairCustom stair in prefab.GetComponentsInChildren<DungeonStairCustom>(true))
                    {
                        stairs.Add($"{stair.name}(custom->{stair.floorName})");
                    }
                    var story = prefab.GetComponentsInChildren<MonoBehaviour>(true)
                        .Where(c => c != null && !(c is BossSpawner) &&
                                    System.Text.RegularExpressions.Regex.IsMatch(c.GetType().Name, "Scenario|CutScene|Cutscene|Event|Timeline|Conversation|Environment", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        .Select(c => $"{c.GetType().Name}:{c.name}")
                        .Distinct()
                        .ToList();
                    Plugin.Log.LogInfo($"[TempleTower] [BOSS] {prefab.name} ({generator.GetType().Name}, threat {generator.floorThreatType})" +
                                       $"\n    boss: {(bosses.Count > 0 ? string.Join(" | ", bosses) : "<none>")}" +
                                       $"\n    stairs: {(stairs.Count > 0 ? string.Join(", ", stairs) : "<none>")}" +
                                       (story.Count > 0 ? $"\n    story: {string.Join(", ", story)}" : ""));
                    LogSwitchProps(prefab, prefab.name);
                }
                LogStagesUsingDeepCaveBosses();
                ScanBossHeals();
                Plugin.Log.LogInfo("[TempleTower] ===== boss scan end =====");
                if (notify)
                {
                    ShowMessage(Text("王房清單已寫入 log。", "王房清单已写入 log。", "Boss floor list written to the log."));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] boss scan failed: {e}");
            }
        }

        /// <summary>
        /// 診斷：王房打完後的補血在哪裡。掃所有王房、以及王房自訂樓梯通往的房（原版「樓下」那間），
        /// 列出名字含 Heal / Fountain / Regen / Restore 的物件（含 Sound-Heal）、它跟上兩層掛的元件，
        /// 以及型別名稱含這些字的元件。
        /// </summary>
        private static void ScanBossHeals()
        {
            var pattern = new System.Text.RegularExpressions.Regex("Heal|Fountain|Regen|Restore|Recover|Spring",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var prefabs = RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).ToList();
            var bossFloors = prefabs.Where(p => p.GetComponent<FloorGenerator>() is FloorGenerator g &&
                                                (g.floorThreatType == EFloorThreatType.Boss ||
                                                 (p.name.IndexOf("boss", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                  p.name.IndexOf("miniboss", StringComparison.OrdinalIgnoreCase) < 0)))
                                    .OrderBy(p => p.name).ToList();
            var targets = new List<(GameObject prefab, string from)>();
            foreach (GameObject boss in bossFloors)
            {
                foreach (DungeonStairCustom stair in boss.GetComponentsInChildren<DungeonStairCustom>(true))
                {
                    GameObject target = prefabs.FirstOrDefault(p => p.name == stair.floorName);
                    if (target != null && !bossFloors.Contains(target) && !targets.Any(t => t.prefab == target))
                    {
                        targets.Add((target, boss.name));
                    }
                }
            }

            string Components(Transform t) => t == null ? "-" :
                $"{t.name}[{string.Join(",", t.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name))}]";

            void Scan(GameObject prefab, string label)
            {
                var lines = new List<string>();
                foreach (Transform t in prefab.GetComponentsInChildren<Transform>(true))
                {
                    if (!pattern.IsMatch(t.name)) continue;
                    lines.Add($"obj {Components(t)} <- {Components(t.parent)} <- {Components(t.parent != null ? t.parent.parent : null)}" +
                              $"{(t.gameObject.activeSelf ? "" : " (inactive)")}");
                }
                foreach (MonoBehaviour c in prefab.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (c != null && pattern.IsMatch(c.GetType().Name)) lines.Add($"comp {c.GetType().Name} on {c.name}");
                }
                Plugin.Log.LogInfo($"[TempleTower] [HEAL] {label}: " +
                                   (lines.Count > 0 ? "\n    " + string.Join("\n    ", lines.Distinct()) : "<nothing>"));
            }

            foreach (GameObject boss in bossFloors) Scan(boss, boss.name);
            foreach (var (prefab, from) in targets) Scan(prefab, $"{prefab.name} (after {from})");
        }

        /// <summary>
        /// 掃所有完整設計（FullyDesigned）的非王、非中頭目樓層，找沒有出怪器的「非戰鬥房」，
        /// 列出裡面可以互動的東西，用來挑詛咒事件的特殊房。
        /// </summary>
        internal static void ScanEventRooms(bool notify = false)
        {
            try
            {
                if (RaceDatabase.floorGeneratorDictionary == null)
                {
                    Plugin.Log.LogWarning("[TempleTower] event room scan: floor database not ready");
                    return;
                }
                Plugin.Log.LogInfo("[TempleTower] ===== event room scan begin =====");
                foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                {
                    FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                    // 程序生成的樓層（一般關卡）房間是隨機拼的，借不了整張；只看設計好的樓層
                    if (generator == null || generator is EnhancedProceduralFloorGenerator || generator is LibraryFloorGenerator ||
                        generator.floorThreatType == EFloorThreatType.Boss || generator.floorThreatType == EFloorThreatType.MiniBoss)
                    {
                        continue;
                    }
                    var behaviours = prefab.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c != null).ToList();
                    bool hasEnemies = behaviours.Any(c => c is EnemySpawner ||
                                                          c.GetType().Name.IndexOf("EnemyPhaseSpawner", StringComparison.Ordinal) >= 0 ||
                                                          c.GetType().Name == "BattleZone");
                    var interactables = behaviours
                        .Where(c => c.GetComponent<Interactable>() != null && !(c is Interactable) && !(c is DungeonStair) && !(c is DungeonStairCustom))
                        .Select(c => c.GetType().Name)
                        .Concat(behaviours.Where(c => c is NodeBasedRewardSpawner || c is SocialAvatarSpawer ||
                                                      System.Text.RegularExpressions.Regex.IsMatch(c.GetType().Name, "Merchant|Shop|Altar|Anvil|Miracle|Dispenser|Fountain|Tablet|Chest|Reward|Lore|Achievement|Scenario|CutScene", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                    .Select(c => c is SocialAvatarSpawer sp && sp.socialID != null ? $"NPC:{sp.socialID.name}" : c.GetType().Name))
                        .GroupBy(n => n)
                        .Select(g => g.Count() > 1 ? $"{g.Key}x{g.Count()}" : g.Key)
                        .ToList();
                    Plugin.Log.LogInfo($"[TempleTower] [ROOM] {prefab.name} ({generator.GetType().Name}, threat {generator.floorThreatType}, event {generator.floorMainEventType}" +
                                       $"{(hasEnemies ? ", HAS ENEMIES" : "")}): {(interactables.Count > 0 ? string.Join(", ", interactables) : "<nothing>")}");
                }
                Plugin.Log.LogInfo("[TempleTower] ===== event room scan end =====");
                if (notify)
                {
                    ShowMessage(Text("房間清單已寫入 log。", "房间清单已写入 log。", "Room list written to the log."));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] event room scan failed: {e}");
            }
        }

        /// <summary>
        /// 各關卡（StageEntity_Choice）的長度：幾步、每步幾個選項、可能的威脅與事件，
        /// 用來粗估原版一關要過幾張圖。也印出這一局已經生成的樓層數（依關卡、步數）。
        /// </summary>
        internal static void DumpStageLengths()
        {
            try
            {
                Plugin.Log.LogInfo("[TempleTower] ===== stage length dump begin =====");
                foreach (StageEntity_Choice stage in Resources.FindObjectsOfTypeAll<StageEntity_Choice>().OrderBy(s => s.name))
                {
                    var steps = stage.steps ?? new StageEntity_Choice.EachStep[0];
                    string detail = string.Join(" | ", steps.Select((s, i) =>
                        $"{i + 1}:{s.choiceMin}-{s.choiceMax}" +
                        $"{(s.includeMerchant ? " shop" : "")}" +
                        $" [{string.Join(",", (s.possibleThreats ?? new EFloorThreatType[0]).Distinct())}]" +
                        $"{((s.matchEvents?.Length ?? 0) > 0 ? $" fixed({string.Join(",", s.matchEvents.Select(m => $"{m.threat}/{m.ev}"))})" : "")}"));
                    Plugin.Log.LogInfo($"[TempleTower] [STAGE] {stage.name}: {steps.Length} step(s), miniboss node {stage.createMiniBossNode}, " +
                                       $"difficulty {stage.firstDifficulty}-{stage.lastDifficulty}: {detail}");
                }
                // 各章節（RaceEntity）的關卡順序與怪物加成。同名的 StageEntity 有好幾個（每章一份），
                // 遊戲用 DungeonManager.FindStage 只在目前這一章的 Race.stages / sideStages 裡找。
                DungeonManager dungeon = DungeonManager.Instance;
                RaceEntity current = dungeon != null ? dungeon.Race : null;
                foreach (RaceEntity race in Resources.FindObjectsOfTypeAll<RaceEntity>().Where(r => r != null).OrderBy(r => r.id))
                {
                    Plugin.Log.LogInfo($"[TempleTower] [STAGEBONUS] race {race.id} {race.name} (chapter {race.actualChapterNum})" +
                                       $"{(race == current ? " <- CURRENT" : "")}");
                    int index = 0;
                    foreach (StageEntity stage in race.stages ?? new StageEntity[0])
                    {
                        index++;
                        if (stage == null) continue;
                        Plugin.Log.LogInfo($"[TempleTower] [STAGEBONUS]   {index}. {stage.name}: " +
                                           $"HP+{stage.additionalHP}% ATK+{stage.additionalATK}% DEF+{stage.additionalDEF}");
                    }
                    foreach (StageEntity stage in race.sideStages ?? new StageEntity[0])
                    {
                        if (stage == null) continue;
                        Plugin.Log.LogInfo($"[TempleTower] [STAGEBONUS]   side {stage.name}: " +
                                           $"HP+{stage.additionalHP}% ATK+{stage.additionalATK}% DEF+{stage.additionalDEF}");
                    }
                }
                if (dungeon != null)
                {
                    foreach (var group in dungeon.generatedFloors.Values.Where(f => f != null && f.globalX != TowerMarkerX)
                                 .GroupBy(f => f.stageName))
                    {
                        int maxStep = group.Max(f => f.nodeProgress);
                        Plugin.Log.LogInfo($"[TempleTower] [RUN] {group.Key}: {group.Count()} floor(s) generated, steps 0-{maxStep}, " +
                                           $"battle-ish {group.Count(f => f.threatType != EFloorThreatType.Peace && f.threatType != EFloorThreatType.Unknown)}");
                    }
                }
                Plugin.Log.LogInfo("[TempleTower] ===== stage length dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] stage length dump failed: {e}");
            }
        }

        /// <summary>
        /// 列出各關的祕密房（Hidden）、旅人房（Traveler）、商人房（Merchant）房間樣式裡放了哪些物件，
        /// 用來找祕密房的商人是哪個 NPC / 物件。
        /// </summary>
        internal static void DumpSpecialRooms()
        {
            try
            {
                if (RaceDatabase.floorGeneratorDictionary == null)
                {
                    return;
                }
                Plugin.Log.LogInfo("[TempleTower] ===== special room dump begin =====");
                var seenDirs = new HashSet<string>();
                var skip = new System.Text.RegularExpressions.Regex("Breakable|Torch|Deco|Grass|Light|Pot$|Rock|Barrel|Box\\d*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                {
                    FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                    foreach (var room in PresetProps(generator, seenDirs)
                                 .Where(p => p.dir.IndexOf("Hidden", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             p.dir.IndexOf("Traveler", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             p.dir.IndexOf("Merchant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             p.dir.IndexOf("WitchHat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             p.dir.IndexOf("Lucky", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             p.dir.IndexOf("Event", StringComparison.OrdinalIgnoreCase) >= 0)
                                 .GroupBy(p => (p.dir, p.room)))
                    {
                        var items = room.Where(p => !string.IsNullOrEmpty(p.id) && !skip.IsMatch(p.id))
                            .GroupBy(p => p.id)
                            .Select(g =>
                            {
                                string extra = "";
                                string xml = g.First().options?.ToString(System.Xml.Linq.SaveOptions.DisableFormatting) ?? "";
                                // NPC 是哪一個寫在 <socialAvatarSpawner socialID="..."> 的屬性裡；同一種物件可能有好幾個不同的 NPC
                                var ids = g.Select(p => System.Text.RegularExpressions.Regex.Match(
                                        p.options?.ToString(System.Xml.Linq.SaveOptions.DisableFormatting) ?? "", "socialID=\"([^\"]+)\""))
                                    .Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();
                                var merchant = System.Text.RegularExpressions.Regex.Match(xml, "<(merchantType|overrideMerchantType|roleOverride)>([^<]+)<");
                                if (ids.Count > 0) extra = $"(NPC={string.Join("/", ids)})";
                                if (merchant.Success) extra += $"({merchant.Groups[1].Value}={merchant.Groups[2].Value})";
                                return (g.Count() > 1 ? $"{g.Key}x{g.Count()}" : g.Key) + extra;
                            });
                        Plugin.Log.LogInfo($"[TempleTower] [SPECIAL] {prefab.name} | {room.Key.dir} / {room.Key.room}: {string.Join(", ", items)}");
                    }
                }
                // 女巫帽物品：一種特殊物品類別，只能從特定來源拿到
                foreach (ItemEntity item in ItemDatabase.GetAllWitchHatItems() ?? Enumerable.Empty<ItemEntity>())
                {
                    if (item == null) continue;
                    string name;
                    try { name = item.aName.ToString(); } catch (Exception) { name = "?"; }
                    Plugin.Log.LogInfo($"[TempleTower] [WITCHHAT] #{item.id} {item.name}「{name}」 {item.type} {item.rarity}");
                }
                Plugin.Log.LogInfo("[TempleTower] ===== special room dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] special room dump failed: {e}");
            }
        }

        /// <summary>列出每種事件獎勵實際生成的物件，以及物件（含子物件）上的元件，用來確認樹根獎勵是什麼。</summary>
        internal static void DumpRewardPrefabs()
        {
            try
            {
                Plugin.Log.LogInfo("[TempleTower] ===== reward prefab dump begin =====");
                foreach (EFloorMainEventType type in Enum.GetValues(typeof(EFloorMainEventType)).Cast<EFloorMainEventType>())
                {
                    GameObject prefab = PrefabCatalog.Reward(type);
                    if (prefab == null) continue;
                    string parts = string.Join(", ", prefab.GetComponentsInChildren<Component>(true)
                        .Where(c => c != null && !(c is Transform) && !(c is SpriteRenderer))
                        .Select(c => (c.gameObject == prefab ? "" : c.gameObject.name + "/") + c.GetType().Name)
                        .Distinct());
                    Plugin.Log.LogInfo($"[TempleTower] [REWARD] {type} -> {prefab.name}: {parts}");
                }
                Plugin.Log.LogInfo("[TempleTower] ===== reward prefab dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] reward prefab dump failed: {e}");
            }
        }

        /// <summary>列出所有商人類 NPC（有商店類型、陣營是 Merchant 或有初始貨品），找特殊商人用。</summary>
        internal static void DumpMerchants()
        {
            try
            {
                Plugin.Log.LogInfo("[TempleTower] ===== merchant dump begin =====");
                // 旅人：每一關有一張圖有旅人房，依這個順序一關一組（lastMetTravelerIdx 每次 +1）
                if (DungeonManager.Instance != null)
                {
                    TravelersGroup[] groups = DungeonManager.Instance.travelers ?? new TravelersGroup[0];
                    for (int g = 0; g < groups.Length; g++)
                    {
                        if (groups[g] == null) continue;
                        string names = string.Join(", ", (groups[g].travelers ?? new SocialIDEntity[0])
                            .Where(t => t != null).Select(t => t.name));
                        Plugin.Log.LogInfo($"[TempleTower] [TRAVELER] #{g} id {groups[g].id} enabled {groups[g].enabled}: {names}");
                    }
                    int met = SaveManager.CurrentRun != null ? SaveManager.CurrentRun.GetInt("LastMetTravelerIdx", -1) : -1;
                    Plugin.Log.LogInfo($"[TempleTower] [TRAVELER] last met index this run: {met}");
                }
                foreach (SocialIDEntity s in Resources.FindObjectsOfTypeAll<SocialIDEntity>().Where(s => s != null).OrderBy(s => s.name))
                {
                    string faction = s.startingFaction != null ? s.startingFaction.name : "";
                    bool items = s.startingItems != null && s.startingItems.Length > 0;
                    if (s.proceduralMerchantType == EProceduralMerchantType.None && faction != "Merchant" && !items)
                    {
                        continue;
                    }
                    string name;
                    try { name = s.aName.ToString(); } catch (Exception) { name = "?"; }
                    string stock = items
                        ? string.Join(", ", s.startingItems.Select(m =>
                        {
                            try
                            {
                                ItemEntity item = ItemDatabase.FindItemById(m.entityID);
                                return (item != null ? item.Name : $"#{m.entityID}") + (m.quantity > 1 ? $"x{m.quantity}" : "");
                            }
                            catch (Exception) { return $"#{m.entityID}"; }
                        }))
                        : "";
                    Plugin.Log.LogInfo($"[TempleTower] [MERCHANT] {s.name} 「{name}」 type {s.proceduralMerchantType}, faction {faction}, " +
                                       $"trade {s.tradeType}, money {s.startingMoney}" +
                                       (items ? $": {stock}" : ""));
                }
                Plugin.Log.LogInfo("[TempleTower] ===== merchant dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] merchant dump failed: {e}");
            }
        }

        /// <summary>把所有奇蹟（id、名稱、階級、翻面對象、類別、效果文字）寫進 log。</summary>
        internal static void DumpMiracles()
        {
            try
            {
                Plugin.Log.LogInfo("[TempleTower] ===== miracle dump begin =====");
                foreach (Miracle m in MiracleDatabase.GetAll().Where(m => m != null).OrderBy(m => m.IsFlipSide).ThenBy(m => m.id))
                {
                    string effects = string.Join(" / ", (m.effects ?? new Miracle.Effect[0]).Select(ef =>
                    {
                        try
                        {
                            string raw = KeywordDatabase.Convert(ef.effectString.ToString(), useColor: false, useSprite: false);
                            return System.Text.RegularExpressions.Regex.Replace(raw ?? "", "<[^>]+>", "").Replace("\n", " ");
                        }
                        catch (Exception) { return "?"; }
                    }));
                    string name;
                    try { name = m.Name; } catch (Exception) { name = "?"; }
                    Plugin.Log.LogInfo($"[TempleTower] [MIRACLE] {m.id} 「{name}」 tier {m.tier}" +
                                       $"{(m.IsFlipSide ? $", flip of {m.flipSideOfId}" : "")}{(m.isEnabled ? "" : ", DISABLED")}" +
                                       $", categories [{string.Join(",", m.categories ?? new string[0])}], give {m.giveItem}: {effects}");
                }
                Plugin.Log.LogInfo("[TempleTower] ===== miracle dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[TempleTower] miracle dump failed: {e}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // 開發用：分解站（SalvageStation）放在哪些地圖、哪些物件裡（包括小王房、戰鬥房的子物件）
        private static void ScanSalvageSources()
        {
            try
            {
                int found = 0;
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    foreach (KeyValuePair<uint, GameObject> pair in RaceDatabase.floorGeneratorDictionary)
                    {
                        if (pair.Value == null) continue;
                        foreach (SalvageStation s in pair.Value.GetComponentsInChildren<SalvageStation>(true))
                        {
                            string path = s.name;
                            for (Transform up = s.transform.parent; up != null && up != pair.Value.transform; up = up.parent) path = up.name + "/" + path;
                            Plugin.Log.LogInfo($"[Salvage] floor {pair.Value.name}: {path}");
                            found++;
                        }
                    }
                }
                // 獎勵生成點的每一種獎勵實際指到的物件（不同地圖的生成點可能指到不同物件）
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    var fields = typeof(NodeBasedRewardSpawner).GetFields(BindingFlags.Public | BindingFlags.Instance)
                        .Where(f => f.FieldType == typeof(GameObject)).ToList();
                    var seenSpawner = new HashSet<string>();
                    foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                    {
                        foreach (NodeBasedRewardSpawner spawner in prefab.GetComponentsInChildren<NodeBasedRewardSpawner>(true))
                        {
                            var parts = fields.Select(f => (f.Name, obj: f.GetValue(spawner) as GameObject))
                                .Where(x => x.obj != null)
                                .Select(x => $"{x.Name}={x.obj.name}{(x.obj.GetComponentsInChildren<SalvageStation>(true).Length > 0 ? "(SALVAGE)" : "")}")
                                .ToList();
                            string line = string.Join(", ", parts);
                            if (line.Contains("(SALVAGE)") || (prefab.name.StartsWith("QTemple", StringComparison.Ordinal) && seenSpawner.Add(line)))
                            {
                                Plugin.Log.LogInfo($"[Salvage] reward spawner {prefab.name}/{spawner.name} ({spawner.rewardSpawnTiming}): {line}");
                                if (line.Contains("(SALVAGE)")) found++;
                            }
                        }
                    }
                }
                // 戰鬥區（BattleZone）清場後的隨機獎勵：rewardPrefabs 裡隨機一個，擲骰 > rewardChance 才給
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                    {
                        foreach (BattleZone zone in prefab.GetComponentsInChildren<BattleZone>(true))
                        {
                            if (zone.rewardPrefabs == null || zone.rewardPrefabs.Count == 0) continue;
                            string list = string.Join(", ", zone.rewardPrefabs.Select(r => r == null ? "null"
                                : r.name + (r.GetComponentsInChildren<SalvageStation>(true).Length > 0 ? "(SALVAGE)" : "")));
                            Plugin.Log.LogInfo($"[Salvage] battle zone {prefab.name}/{zone.name}: chance roll > {zone.rewardChance} -> [{list}]");
                            if (list.Contains("(SALVAGE)")) found++;
                        }
                    }
                }
                // 程序生成的地圖：房間配置裡放的物件（戰鬥房、小王房、隱藏房…全部房間）
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    var seen = new HashSet<string>();
                    foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                    {
                        FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                        if (generator == null) continue;
                        foreach (var room in PresetProps(generator, seen)
                                     .Where(p => p.id != null && p.id.IndexOf("Salvage", StringComparison.OrdinalIgnoreCase) >= 0)
                                     .GroupBy(p => (p.dir, p.room)))
                        {
                            Plugin.Log.LogInfo($"[Salvage] room preset {prefab.name} | {room.Key.dir} / {room.Key.room} (x{room.Count()})");
                            found++;
                        }
                    }
                }
                foreach (PropEntity prop in PropDatabase.GetAll())
                {
                    if (prop == null || prop.propPrefab == null) continue;
                    if (prop.propPrefab.GetComponentsInChildren<SalvageStation>(true).Length > 0)
                    {
                        Plugin.Log.LogInfo($"[Salvage] prop {prop.name} ({prop.propPrefab.name})");
                        found++;
                    }
                }
                Plugin.Log.LogInfo($"[Salvage] scan done: {found} source(s)");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Salvage] scan failed: {e}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        // 除錯：石板祭壇 / 神器、石板選擇石是誰生的（印出呼叫來源）
        [HarmonyPatch(typeof(AltarOfTablet), nameof(AltarOfTablet.SetRandomID))]
        [HarmonyPostfix]
        private static void AltarOfTablet_SetRandomID_Postfix(AltarOfTablet __instance, int id)
        {
            LogSpawnSource("AltarOfTablet", __instance, id);
        }

        [HarmonyPatch(typeof(SephiriteSpawner), nameof(SephiriteSpawner.OnStartServer))]
        [HarmonyPostfix]
        private static void SephiriteSpawner_OnStartServer_Postfix(SephiriteSpawner __instance)
        {
            int chapter = DungeonManager.Instance != null ? (DungeonManager.Instance.dungeonEnvironment.TryGetValue("ChapterNum", out int cn) ? cn : 0) : -1;
            LogSpawnSource($"SephiriteSpawner({__instance.sephiritePrefabName}, ChapterNum {chapter})", __instance, __instance.RandomID);
        }

        private static void LogSpawnSource(string what, Component c, int id)
        {
            try
            {
                if (!enabled.Value || !debugTools.Value || c == null) return;
                FloorGenerator floor = FindFloorOf(c);
                Vector3 local = c.transform.position - (floor != null ? floor.transform.position : Vector3.zero);
                string stack = string.Join(" <- ", new System.Diagnostics.StackTrace(2, false).GetFrames()?
                    .Select(f => f.GetMethod())
                    .Where(m => m != null && m.DeclaringType != null && !m.DeclaringType.FullName.StartsWith("System", StringComparison.Ordinal))
                    .Take(6)
                    .Select(m => m.DeclaringType.Name + "." + m.Name) ?? Enumerable.Empty<string>());
                Plugin.Log.LogInfo($"[SpawnSrc] {what} on {(floor != null ? floor.name : "?")} @ {(Vector2)local} id {id} | from {stack}");
            }
            catch (Exception)
            {
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>
        /// 開發用：方尖石碑（Obelisk，讀了隨機給一個永久屬性）。
        ///   1. 哪些物件（PropDatabase）是石碑，每個石碑能抽到的屬性和數值（另有一格「什麼都沒發生」）
        ///   2. 哪些樓層、哪些房間配置擺了石碑（也找樓層 prefab 裡直接擺的）
        /// </summary>
        internal static void DumpObelisks()
        {
            try
            {
                Plugin.Log.LogInfo("[Obelisk] ===== obelisk dump begin =====");
                var ids = new HashSet<string>();
                foreach (PropEntity prop in PropDatabase.GetAll() ?? new PropEntity[0])
                {
                    Obelisk obelisk = prop != null && prop.propPrefab != null ? prop.propPrefab.GetComponentInChildren<Obelisk>(true) : null;
                    if (obelisk == null) continue;
                    ids.Add(prop.id);
                    string stats = string.Join(" | ", (obelisk.stats ?? new Obelisk.StatusGroup[0])
                        .Select(s => $"{s.statusID} [{string.Join(",", s.value ?? new int[0])}]"));
                    int n = obelisk.stats != null ? obelisk.stats.Length : 0;
                    Plugin.Log.LogInfo($"[Obelisk] prop '{prop.id}': {n} stat(s) + nothing (each 1/{n + 1}): {stats}");
                }
                if (RaceDatabase.floorGeneratorDictionary != null)
                {
                    var seenDirs = new HashSet<string>();
                    foreach (GameObject prefab in RaceDatabase.floorGeneratorDictionary.Values.Where(p => p != null).OrderBy(p => p.name))
                    {
                        FloorGenerator generator = prefab.GetComponent<FloorGenerator>();
                        foreach (var room in PresetProps(generator, seenDirs).Where(p => p.id != null && ids.Contains(p.id))
                                     .GroupBy(p => (p.dir, p.room)))
                        {
                            Plugin.Log.LogInfo($"[Obelisk] {prefab.name} | {room.Key.dir} / {room.Key.room}: {string.Join(", ", room.Select(p => p.id))}");
                        }
                        foreach (Obelisk o in prefab.GetComponentsInChildren<Obelisk>(true))
                        {
                            Plugin.Log.LogInfo($"[Obelisk] {prefab.name} | placed in prefab: {o.name}");
                        }
                    }
                }
                Plugin.Log.LogInfo("[Obelisk] ===== obelisk dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Obelisk] dump failed: {e}");
            }
        }

        // 讀石碑時記下抽到什麼（誰、哪一層、屬性和數值；沒抽到也記）
        [HarmonyPatch(typeof(Obelisk), nameof(Obelisk.LocalRead))]
        [HarmonyPrefix]
        private static void Obelisk_LocalRead_Prefix(Obelisk __instance, PlayerAvatar player)
        {
            try
            {
                if (__instance == null || player == null || __instance.stats == null) return;
                // 塔裡的石碑抽法不同，由 ObeliskCurse 自己記
                if (enabled.Value && obeliskCurseSlips.Value > 0 && IsTowerObelisk(__instance)) return;
                int num = new System.Random(__instance.RandomID + player.RandomID).Next(0, __instance.stats.Length + 1);
                FloorGenerator floor = FindFloorOf(__instance);
                string result = "nothing happened";
                if (num < __instance.stats.Length)
                {
                    Obelisk.StatusGroup g = __instance.stats[num];
                    int idx = new System.Random(__instance.RandomID + player.RandomID + 1).Next(0, g.value.Length);
                    result = $"{g.statusID}/{g.value[idx]}";
                }
                Plugin.Log.LogInfo($"[Obelisk] {player.name} read {__instance.name} on {(floor != null ? floor.name : "?")}: {result}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Obelisk] read log failed: {e}");
            }
        }
    }
}

namespace SephiriaCurseTower
{
    internal static partial class TempleTower
    {
        /// <summary>
        /// 開發用：列出每個連擊分類的效果。
        ///   set = 分類本身的 setStatus（幾個道具 → 狀態）
        ///   combo = 連擊效果物件（comboEffectPrefab）的 addStatByCombo（連擊數 → 狀態），以及特殊效果的欄位（例如守護的地震、護盾）
        /// </summary>
        internal static void DumpComboEffects()
        {
            try
            {
                var categories = AccessTools.Field(typeof(ItemDatabase), "itemCategories").GetValue(null) as Dictionary<string, ItemCategoryEntity>;
                if (categories == null) return;
                Plugin.Log.LogInfo("[Combo] ===== combo effect dump begin =====");
                foreach (ItemCategoryEntity c in categories.Values.Where(c => c != null).OrderBy(c => c.id))
                {
                    string name;
                    try { name = c.categoryName.ToString(); } catch (Exception) { name = "?"; }
                    string set = string.Join(" | ", (c.setStatus ?? new ItemCategoryEntity.SetTarget[0]).Select(s => $"{s.itemCount}: {s.status}"));
                    ComboEffectBase combo = c.comboEffectPrefab != null ? c.comboEffectPrefab.GetComponent<ComboEffectBase>() : null;
                    string stats = combo != null
                        ? string.Join(" | ", (combo.addStatByCombo ?? new ComboEffectBase.ComboStat[0]).Select(s => $"{s.comboCount}: {string.Join(", ", s.status ?? new string[0])}"))
                        : "-";
                    string extra = "";
                    if (combo != null)
                    {
                        // 子類別自己的欄位（特殊效果的數值）
                        var fields = combo.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
                            .Where(f => f.FieldType.IsPrimitive || f.FieldType == typeof(string))
                            .Select(f => $"{f.Name}={f.GetValue(combo)}");
                        extra = string.Join(", ", fields);
                    }
                    Plugin.Log.LogInfo($"[Combo] {c.id} 「{name}」 enabled={c.isEnabled} | set: {set} | combo ({(combo != null ? combo.GetType().Name : "none")}): {stats}" +
                                       (extra.Length > 0 ? $" | special: {extra}" : ""));
                }
                Plugin.Log.LogInfo("[Combo] ===== combo effect dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Combo] dump failed: {e}");
            }
        }

        /// <summary>
        /// 開發用（F12）：分類 × 稀有度的神器件數，給分類抽選的討論用。
        /// 只算會進獎勵池的神器（Charm、有 Charm_Basic、非 cannotBeReward）；
        /// 已解鎖 = 目前玩家的 unlockedCharms 有它。武器專屬、強化版（IsAdvanced）另外標。
        /// </summary>
        internal static void DumpItemCategoryTable()
        {
            try
            {
                PlayerAvatar player = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                HashSet<int> unlocked = player != null && player.spawner != null
                    ? new HashSet<int>(player.spawner.unlockedCharms) : new HashSet<int>();
                var categories = AccessTools.Field(typeof(ItemDatabase), "itemCategories").GetValue(null) as Dictionary<string, ItemCategoryEntity>;
                string CatName(string id)
                {
                    try { return categories != null && categories.TryGetValue(id, out var c) && c != null ? $"{id}「{c.categoryName}」" : id; }
                    catch (Exception) { return id; }
                }

                var rows = new List<(ItemEntity item, Charm_Basic charm, List<string> cats, bool unlocked)>();
                foreach (int id in ItemDatabase.GetAllItemID() ?? new int[0])
                {
                    ItemEntity item = ItemDatabase.FindItemById(id);
                    if (item == null || item.type != EItemType.Charm || item.cannotBeReward || item.resourcePrefab == null) continue;
                    Charm_Basic charm = item.resourcePrefab.GetComponent<Charm_Basic>();
                    if (charm == null) continue;
                    List<string> cats;
                    try { cats = charm.GetPossibleCategory(item).Distinct().ToList(); }
                    catch (Exception) { cats = item.categories.Distinct().ToList(); }
                    rows.Add((item, charm, cats, unlocked.Contains(item.id)));
                }

                Plugin.Log.LogInfo($"[CatTable] ===== item category dump begin: {rows.Count} reward charm(s), {rows.Count(r => r.unlocked)} unlocked for current player =====");
                foreach (var r in rows.OrderBy(r => r.item.rarity).ThenBy(r => r.item.id))
                {
                    string name;
                    try { name = r.item.Name; } catch (Exception) { name = "?"; }
                    string entityCats = string.Join("+", r.item.categories);
                    string possible = string.Join("+", r.cats);
                    Plugin.Log.LogInfo($"[CatTable]   {r.item.id} '{name}' {r.item.rarity} cats={possible}" +
                                       (possible != entityCats ? $" (entity={entityCats})" : "") +
                                       (r.item.isDual ? " DUAL" : "") + (r.item.isExtraDamage ? " EXTRA" : "") +
                                       (r.charm.isWeaponRelatedCharm ? " WEAPON" : "") + (r.charm.IsAdvanced ? " ADV" : "") +
                                       (r.charm.isUniqueEffect ? " UNIQUE" : "") + (r.unlocked ? "" : " LOCKED"));
                }

                // 摘要：一般神器（非羈絆、非武器專屬、非強化版），單標籤 / 多標籤分開算，全部 vs 已解鎖
                EItemRarity[] rarities = { EItemRarity.Common, EItemRarity.Uncommon, EItemRarity.Rare, EItemRarity.Legend };
                var normal = rows.Where(r => !r.item.isDual && !r.charm.isWeaponRelatedCharm && !r.charm.IsAdvanced).ToList();
                Plugin.Log.LogInfo("[CatTable] --- normal charms per category (single-tag / multi-tag), all | unlocked; columns C U R L ---");
                foreach (string cat in normal.SelectMany(r => r.cats).Distinct().OrderBy(c => c, StringComparer.Ordinal))
                {
                    string Cells(bool onlyUnlocked) => string.Join(" ", rarities.Select(rar =>
                    {
                        var inCat = normal.Where(r => r.item.rarity == rar && r.cats.Contains(cat) && (!onlyUnlocked || r.unlocked)).ToList();
                        int single = inCat.Count(r => r.cats.Count == 1);
                        int multi = inCat.Count - single;
                        return multi > 0 ? $"{single}/{multi}" : $"{single}";
                    }));
                    Plugin.Log.LogInfo($"[CatTable]   {CatName(cat)}: all [{Cells(false)}] | unlocked [{Cells(true)}]");
                }
                int noCat = normal.Count(r => r.cats.Count == 0);
                Plugin.Log.LogInfo($"[CatTable]   (no category): {noCat}");

                Plugin.Log.LogInfo("[CatTable] --- dual (bond) charms per category pair, all | unlocked; columns C U R L ---");
                foreach (var g in rows.Where(r => r.item.isDual).GroupBy(r => string.Join("+", r.item.categories.OrderBy(c => c, StringComparer.Ordinal))).OrderBy(g => g.Key))
                {
                    string all = string.Join(" ", rarities.Select(rar => g.Count(r => r.item.rarity == rar)));
                    string unl = string.Join(" ", rarities.Select(rar => g.Count(r => r.item.rarity == rar && r.unlocked)));
                    Plugin.Log.LogInfo($"[CatTable]   {g.Key}: all [{all}] | unlocked [{unl}]");
                }
                Plugin.Log.LogInfo("[CatTable] ===== item category dump end =====");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[CatTable] dump failed: {e}");
            }
        }
    }
}
