using System.Collections.Generic;
using HarmonyLib;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace AlfaSubMod.Core
{
    // AttackCyclops discovers the occupied SubRoot through its noiseManager. Its normal
    // aggression, leash, decoy and cooldown rules then target the manager's GameObject.
    internal sealed class AlfaHullContact : CyclopsNoiseManager
    {
        internal const float MinImpactSpeed = 9f;
        internal const float MinImpactMass = 1200f;
        internal const float MinAttackDamage = 25f;
        private float nextImpact;
        private readonly Dictionary<Creature, float> recentAttackers = new Dictionary<Creature, float>();
        private AlfaSubController ship;

        internal float NoisePercent()
        {
            if (!ship) ship = GetComponent<AlfaSubController>();
            return ship && ship.EngineRunning && ship.HasPower
                ? Mathf.Clamp01(ship.GetNoiseRadiusMeters() / 150f) : 0f;
        }

        internal bool AcceptAttack(Creature source, float damage)
        {
            if (damage < MinAttackDamage) return false;
            float now = Time.time;
            if (recentAttackers.TryGetValue(source, out float last) && now - last < 0.35f) return false;
            // A group can attack simultaneously. Prune inactive attackers only when needed.
            if (recentAttackers.Count >= 16)
            {
                var stale = new List<Creature>();
                foreach (var entry in recentAttackers)
                    if (!entry.Key || now - entry.Value >= 0.35f) stale.Add(entry.Key);
                foreach (var key in stale) recentAttackers.Remove(key);
            }
            recentAttackers[source] = now;
            return true;
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (collision.contactCount == 0 || collision.collider.transform.IsChildOf(transform)) return;
            var other = collision.rigidbody;
            if (other && other.mass < MinImpactMass) return;
            if (collision.collider.GetComponentInParent<Creature>()) return;
            float normalSpeed = 0f;
            Vector3 point = transform.position;
            for (int i = 0; i < collision.contactCount; i++)
            {
                var contact = collision.GetContact(i);
                if (!contact.thisCollider || !contact.thisCollider.name.StartsWith("Exterior_Collider", System.StringComparison.Ordinal)) continue;
                float speed = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contact.normal));
                if (speed > normalSpeed) { normalSpeed = speed; point = contact.point; }
            }
            ReportImpact(normalSpeed, point);
        }

        internal void ReportImpact(float normalSpeed, Vector3 point)
        {
            if (normalSpeed < MinImpactSpeed || Time.time < nextImpact || !subRoot || !subRoot.live) return;
            // Native unoccupied/creative immunity and shields may decline a contact.
            // A declined hit must not consume the cooldown of the next valid hit.
            var live = subRoot.live;
            if (live.invincible || live.shielded || (live.invincibleInCreative && GameModeUtils.IsInvisible())) return;
            nextImpact = Time.time + 1f;
            float damage = Mathf.Min(200f, 25f + (normalSpeed - MinImpactSpeed) * 8f);
            subRoot.live.TakeDamage(damage, point, DamageType.Collide, gameObject);
        }
    }

    // The Cyclops UI/engine components accessed by the original methods do not exist on Alfa.
    [HarmonyPatch(typeof(CyclopsNoiseManager), nameof(CyclopsNoiseManager.GetNoisePercent))]
    internal static class AlfaNoiseQueryPatch
    {
        private static bool Prefix(CyclopsNoiseManager __instance, ref float __result)
        {
            if (!(__instance is AlfaHullContact hull)) return true;
            __result = hull.NoisePercent();
            return false;
        }
    }

    [HarmonyPatch(typeof(CyclopsNoiseManager), nameof(CyclopsNoiseManager.RecalculateNoiseValues))]
    internal static class AlfaNoiseRecalculatePatch
    {
        private static bool Prefix(CyclopsNoiseManager __instance, ref float __result)
        {
            if (!(__instance is AlfaHullContact hull)) return true;
            __result = hull.NoisePercent();
            return false;
        }
    }

    // Stock melee code uses the presence of a Cyclops flight controller as a type
    // test. Broaden just those four identity checks, preserving line of sight,
    // bite intervals, species damage, decoys, targeting and the dragon shove.
    [HarmonyPatch]
    internal static class AlfaCyclopsMeleeIdentity
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(MeleeAttack), "CanDealDamageTo");
            yield return AccessTools.Method(typeof(GhostLeviathanMeleeAttack), "GetBiteDamage");
            yield return AccessTools.Method(typeof(ReaperMeleeAttack), "GetBiteDamage");
            yield return AccessTools.Method(typeof(SeaDragonMeleeAttack), "OnTouchFront");
        }

        private static Component GetSubmarineMarker(GameObject target)
        {
            var control = target.GetComponent<SubControl>();
            if (control) return control;
            return target.GetComponent<AlfaHullContact>();
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            for (int i = 0; i + 2 < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo method) || method.DeclaringType != typeof(GameObject) ||
                    method.Name != nameof(GameObject.GetComponent) || !method.IsGenericMethod ||
                    method.GetGenericArguments()[0] != typeof(SubControl) || code[i + 1].opcode != OpCodes.Ldnull ||
                    !(code[i + 2].operand is MethodInfo comparison) || comparison.Name != "op_Inequality")
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = AccessTools.Method(typeof(AlfaCyclopsMeleeIdentity), nameof(GetSubmarineMarker));
            }
            return code;
        }
    }
    [HarmonyPatch(typeof(LiveMixin), nameof(LiveMixin.TakeDamage))]
    internal static class AlfaIncomingAttackPatch
    {
        private static bool Prefix(LiveMixin __instance, float originalDamage, DamageType type, GameObject dealer)
        {
            if (type != DamageType.Collide && type != DamageType.Normal && type != DamageType.Puncture) return true;
            var hull = __instance.GetComponent<AlfaHullContact>();
            if (!hull) return true;
            // Hull physics is authoritative for contact damage; native impact handlers on
            // the other rigidbody can report the very same contact independently.
            if (type == DamageType.Collide) return dealer == hull.gameObject;
            var creature = dealer ? dealer.GetComponentInParent<Creature>() : null;
            return !creature || hull.AcceptAttack(creature, originalDamage);
        }
    }
}
