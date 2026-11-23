using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using Mirror;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 量測用：每隻怪被打死時，記錄玩家和同伴各打了幾下、平均每下多少（實際扣掉的血）。
    /// DoT（減益跳血）另外算，不算進「下」數。每一關（或每一座塔）累計平均，用來比較角色和同伴的輸出。
    /// </summary>
    [HarmonyPatch]
    internal static class DamageLog
    {
        private static ConfigEntry<bool> enabled;

        private class Tally
        {
            public int playerHits, companionHits, frostHits;
            public float playerDamage, companionDamage, frostDamage, dotDamage, otherDamage;
            public bool playerCrit;
            public int playerCrits;
        }

        private class GroupStats
        {
            public int kills;
            public int playerHits, companionHits, frostHits;
            public float playerDamage, companionDamage, frostDamage, dotDamage, otherDamage;
            public int playerCrits;
        }

        private static readonly Dictionary<int, Tally> tallies = new Dictionary<int, Tally>();
        private static readonly Dictionary<string, GroupStats> groups = new Dictionary<string, GroupStats>();

        internal static void BindConfig(ConfigFile config)
        {
            enabled = config.Bind("StatLog", "DamageLog", true,
                "量測用：每隻怪死掉時記錄玩家 / 同伴各打幾下、每下平均多少（[DmgLog]），並累計每一關的平均。量完可以關掉。");
        }

        private enum Source { None, Player, Companion }

        private static Source SourceOf(DamageInstance damage)
        {
            if (!(damage.origin is UnitAvatar attacker)) return Source.None;
            if (attacker is PlayerAvatar) return Source.Player;
            if (attacker.NetworkLeader is PlayerAvatar) return Source.Companion;
            return Source.None;
        }

        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.ApplyDamage))]
        [HarmonyPrefix]
        private static void ApplyDamage_Prefix(UnitAvatar __instance, out float __state)
        {
            __state = __instance.hp;
        }

        [HarmonyPatch(typeof(UnitAvatar), nameof(UnitAvatar.ApplyDamage))]
        [HarmonyPostfix]
        private static void ApplyDamage_Postfix(UnitAvatar __instance, DamageInstance damage, float __state)
        {
            try
            {
                if (enabled == null || !enabled.Value || !NetworkServer.active || damage == null ||
                    __instance is PlayerAvatar || __instance.NetworkLeader != null ||
                    __instance.monsterType == EMonsterType.Dummy)
                {
                    return;
                }
                float dealt = __state - __instance.hp;
                if (dealt <= 0f) return;
                int id = __instance.GetInstanceID();
                if (!tallies.TryGetValue(id, out Tally t))
                {
                    tallies[id] = t = new Tally();
                }
                Source source = SourceOf(damage);
                if (damage.damageType == EDamageType.ElementalEffectDamage && source != Source.None)
                {
                    t.dotDamage += dealt;
                }
                else if (source == Source.Player && damage.flag != null && damage.flag.Contains("FROSTRELIC"))
                {
                    // 冰霜武具（冰槍、冰弓、冰錘、斷頭台、空氣斬…）的子彈都標 FROSTRELIC，從角色傷害裡分出來
                    t.frostHits++;
                    t.frostDamage += dealt;
                }
                else if (source == Source.Player)
                {
                    t.playerHits++;
                    t.playerDamage += dealt;
                    if (damage.isCriticalAttack) t.playerCrits++;
                }
                else if (source == Source.Companion)
                {
                    t.companionHits++;
                    t.companionDamage += dealt;
                }
                else
                {
                    t.otherDamage += dealt;
                }

                if (__instance.hp > 0f && !__instance.IsDead) return;
                tallies.Remove(id);
                Report(__instance, t);
            }
            catch (Exception)
            {
            }
        }

        private static void Report(UnitAvatar unit, Tally t)
        {
            string guid = null;
            if (string.IsNullOrEmpty(guid))
            {
                PlayerAvatar p = CombatManager.Instance != null ? CombatManager.Instance.CurrentPlayer : null;
                guid = p != null ? p.currentFloorGuid : null;
            }
            string group = guid != null ? MoneyLog.GroupOf(guid, atEntry: true) : "?";
            string key = group + " " + unit.monsterType;
            if (!groups.TryGetValue(key, out GroupStats g))
            {
                groups[key] = g = new GroupStats();
            }
            g.kills++;
            g.playerHits += t.playerHits;
            g.companionHits += t.companionHits;
            g.playerDamage += t.playerDamage;
            g.companionDamage += t.companionDamage;
            g.frostHits += t.frostHits;
            g.frostDamage += t.frostDamage;
            g.dotDamage += t.dotDamage;
            g.otherDamage += t.otherDamage;
            g.playerCrits += t.playerCrits;

            float total = t.playerDamage + t.companionDamage + t.frostDamage + t.dotDamage + t.otherDamage;
            string name = unit.name.Replace("(Clone)", "");
            string frost = t.frostHits > 0 ? $"frost relic {t.frostHits} hits avg {Avg(t.frostDamage, t.frostHits)} | " : "";
            Plugin.Log.LogInfo(
                $"[DmgLog] {name} [{unit.monsterType}] maxHP {unit.MaxHp:0} ({group}) | " +
                $"player {t.playerHits} hits avg {Avg(t.playerDamage, t.playerHits)} (crit {t.playerCrits}) | " +
                $"companion {t.companionHits} hits avg {Avg(t.companionDamage, t.companionHits)} | " + frost +
                $"share player {Pct(t.playerDamage, total)} companion {Pct(t.companionDamage, total)} frost {Pct(t.frostDamage, total)} " +
                $"dot {Pct(t.dotDamage, total)} other {Pct(t.otherDamage, total)}");
            Plugin.Log.LogInfo(
                $"[DmgLog]   {key} so far ({g.kills} kills): player avg hit {Avg(g.playerDamage, g.playerHits)} " +
                $"(crit {Pct(g.playerCrits, g.playerHits)}), companion avg hit {Avg(g.companionDamage, g.companionHits)}, " +
                $"frost relic avg hit {Avg(g.frostDamage, g.frostHits)} | " +
                $"share player {Pct(g.playerDamage, Sum(g))} companion {Pct(g.companionDamage, Sum(g))} frost {Pct(g.frostDamage, Sum(g))} dot {Pct(g.dotDamage, Sum(g))}");
        }

        private static float Sum(GroupStats g) => g.playerDamage + g.companionDamage + g.frostDamage + g.dotDamage + g.otherDamage;

        // ───────────── 冰霜武具：每次發動記錄間隔和傷害，分辨問題在觸發速度還是傷害 ─────────────

        private static readonly AccessTools.FieldRef<ChargingCharm, UnitAvatar> ChargeOwner =
            AccessTools.FieldRefAccess<ChargingCharm, UnitAvatar>("avatar");
        private static readonly Dictionary<int, float> lastFire = new Dictionary<int, float>();
        private static readonly Dictionary<int, float> readyAt = new Dictionary<int, float>();

        // 充能滿的那一刻（原版 Update 裡計時跑完時呼叫）
        [HarmonyPatch(typeof(ChargingCharm), "RpcAvailable")]
        [HarmonyPostfix]
        private static void ChargingCharm_RpcAvailable_Postfix(ChargingCharm __instance)
        {
            if (enabled != null && enabled.Value) readyAt[__instance.GetInstanceID()] = UnityEngine.Time.time;
        }

        // 充能滿之後打到敵人時發動
        [HarmonyPatch(typeof(ChargingCharm), nameof(ChargingCharm.ActivateChargingCharm))]
        [HarmonyPrefix]
        private static void ChargingCharm_Activate_Prefix(ChargingCharm __instance, float damageMultiplier)
        {
            if (!__instance.isAvailable) return;
            LogFrostFire(__instance, "charged", damageMultiplier);
        }

        // 不吃充能的額外發動（冰槍每 N 次武器攻擊、攻速重複觸發…）
        [HarmonyPatch(typeof(ChargingCharm), nameof(ChargingCharm.ActivateChargingCharmNoCount))]
        [HarmonyPrefix]
        private static void ChargingCharm_ActivateNoCount_Prefix(ChargingCharm __instance, float damageMultiplier, bool canRetrigger, string parameter)
        {
            LogFrostFire(__instance, parameter == "WEAPON" ? "weapon" : canRetrigger ? "extra" : "retrigger", damageMultiplier);
        }

        private static void LogFrostFire(ChargingCharm cc, string how, float damageMultiplier)
        {
            try
            {
                if (enabled == null || !enabled.Value || !NetworkServer.active) return;
                UnitAvatar owner = ChargeOwner(cc);
                if (owner == null || owner.IsDead) return;
                Charm_Basic charm = cc.GetComponentInParent<Charm_Basic>() ?? cc.GetComponentInChildren<Charm_Basic>();
                string key = "?";
                if (charm != null && charm.Item != null)
                {
                    ItemEntity entity = ItemDatabase.FindItemById(charm.Item.EntityID);
                    if (entity != null && entity.aName != null) key = entity.aName.key.Replace("_Name", "");
                }
                int id = cc.GetInstanceID();
                float now = UnityEngine.Time.time;
                string since = "", waited = "";
                if (how == "charged")
                {
                    since = lastFire.TryGetValue(id, out float last) ? $", since last fire {now - last:0.0}s" : ", first fire";
                    if (readyAt.TryGetValue(id, out float ready)) waited = $" (ready for {now - ready:0.0}s before firing)";
                    lastFire[id] = now;
                    readyAt.Remove(id);
                }
                float perHit = charm != null ? Charm_Basic.CalculateDamage(charm) * damageMultiplier : 0f;
                Plugin.Log.LogInfo(
                    $"[FrostLog] {key} fire ({how}): per hit {perHit:0}, charge {cc.GetChargeTimer():0.0}s " +
                    $"(charge speed +{owner.GetCustomStatUnsafe("CHARGINGCHARMBONUS")}%){since}{waited}, " +
                    $"ice {owner.GetCustomStat(ECustomStat.IceDamage)}, fire {owner.GetCustomStat(ECustomStat.FireDamage)}, " +
                    $"relic damage +{owner.GetCustomStatUnsafe("FROSTRELICDAMAGE")}%, amplify x{1 + owner.GetCustomStatUnsafe("CHARGINGCHARMAMPLIFY")}, " +
                    $"MP {owner.MP:0}, in battle {owner.IsInBattle}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[FrostLog] failed: {e}");
            }
        }
        private static string Avg(float total, int count) => count > 0 ? (total / count).ToString("0") : "-";
        private static string Pct(float part, float total) => total > 0f ? (part / total * 100f).ToString("0") + "%" : "-";
    }
}
