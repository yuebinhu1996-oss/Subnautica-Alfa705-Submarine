using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;
using AlfaSubMod.Core;
using Object = UnityEngine.Object;

namespace AlfaSubMod.Testing
{
    internal sealed class FaunaImpactWitness : MonoBehaviour
    {
        internal Rigidbody Hull;
        internal int Contacts;
        internal float Speed, NormalSpeed;
        internal string OtherCollider, AllContacts;
        internal int Manifold;
        private void OnCollisionEnter(Collision collision)
        {
            if (collision.rigidbody != Hull) return;
            Contacts++;
            OtherCollider = collision.collider.name;
            if (Contacts <= 8) AllContacts += OtherCollider + "#" + collision.collider.gameObject.layer + " ";
            Manifold = collision.contactCount;
            for (int i = 0; i < Manifold; i++)
                NormalSpeed = Mathf.Max(NormalSpeed, Mathf.Abs(Vector3.Dot(collision.relativeVelocity, collision.GetContact(i).normal)));
            Speed = Mathf.Max(Speed, collision.relativeVelocity.magnitude);
        }
    }

    internal static class FaunaNaturalProbe
    {
        private const string ObserverId = "com.user.subnautica.alfasubmod.tests.fauna";
        private static int impactAlerts, attackAlerts, hits;
        private static Creature expectedAttacker;
        private static AlfaDamageFireSystem victim;
        private static float dealt;

        // Count dispatches after the ship's voice cooldown, before the sound/subtitle backend.
        private static void ObserveAlert(AlfaVoiceAlert alert)
        {
            if (alert == AlfaVoiceAlert.HullDamage || alert == AlfaVoiceAlert.HullCritical) impactAlerts++;
            if (alert == AlfaVoiceAlert.CreatureAttack) attackAlerts++;
        }

        private static void ObserveDamage(AlfaDamageFireSystem __instance, DamageInfo damageInfo)
        {
            if (__instance != victim || !expectedAttacker || !damageInfo.dealer) return;
            if (damageInfo.dealer.GetComponentInParent<Creature>() != expectedAttacker || damageInfo.damage <= 0f) return;
            hits++;
            dealt += damageInfo.damage;
        }

        private static void ResetCounters()
        {
            impactAlerts = attackAlerts = hits = 0;
            dealt = 0f;
        }

        internal static IEnumerator Run(GameObject sub, InGameTestReport report, bool contactsOnly = false)
        {
            var ship = sub.GetComponent<AlfaSubController>();
            var body = ship.SubRigidbody;
            var player = Player.main;
            var previousSub = player.GetCurrentSub();
            var pos = body.position;
            var rot = body.rotation;
            var velocity = body.velocity;
            var spin = body.angularVelocity;
            var constraints = body.constraints;
            bool kinematic = body.isKinematic;
            bool sleeping = body.IsSleeping();
            var playerPos = player.transform.position;
            var playerRot = player.transform.rotation;
            var playerParent = player.transform.parent;
            var playerBody = player.GetComponent<Rigidbody>();
            var playerVelocity = playerBody ? playerBody.velocity : Vector3.zero;
            var playerSpin = playerBody ? playerBody.angularVelocity : Vector3.zero;
            bool aboard = ship.InteriorController.IsPlayerInside;
            bool running = ship.EngineRunning;
            var save = ship.GetComponent<AlfaPersistence>();
            var original = save.CaptureState();
            var observer = new Harmony(ObserverId);
            GameModeUtils.GetGameMode(out var mode, out var cheats);
            victim = ship.DamageFireSystem;
            var native = ship.NativeSubRoot;
            var live = native.live;
            var damageData = live.data;
            var testData = Object.Instantiate(damageData);
            var testCenter = new Vector3(pos.x, Mathf.Min(pos.y, -65f), pos.z);
            try
            {
                observer.Patch(AccessTools.Method(typeof(AlfaSoundscapeHarvester), "PlayCyclopsVoice"),
                    prefix: new HarmonyMethod(typeof(FaunaNaturalProbe), nameof(ObserveAlert)));
                observer.Patch(AccessTools.Method(typeof(AlfaDamageFireSystem), "OnTakeDamage"),
                    postfix: new HarmonyMethod(typeof(FaunaNaturalProbe), nameof(ObserveDamage)));
                GameModeUtils.SetGameMode(mode & ~GameModeOption.NoAggression, cheats & ~GameModeOption.NoAggression);
                testData.invincibleInCreative = false;
                live.data = testData;
                PositionShip(body, testCenter, rot);
                ship.InteriorController.EnterSubmarine(player);
                ship.SetEngineRunning(true, false);
                ship.InteriorController.ExitSubmarine(player, testCenter + sub.transform.right * 45f);
                yield return new WaitForSeconds(4f);
                yield return Contact(sub, "unoccupied", report);
                ship.InteriorController.EnterSubmarine(player);
                yield return new WaitForSeconds(7f);
                yield return Contact(sub, "walking", report);
                ship.ARDomeController.RequestEnterPilotSeat();
                float seatDeadline = Time.realtimeSinceStartup + 12f;
                while (!ship.ARDomeController.IsPlayerSeated && Time.realtimeSinceStartup < seatDeadline) yield return null;
                yield return new WaitForSeconds(4f);
                foreach (var fixture in new[] {"light", "fish", "heavy"})
                {
                    yield return Contact(sub, fixture, report);
                    yield return new WaitForSeconds(4f);
                }
                ship.ARDomeController.ExitPilotSeat();
                if (contactsOnly) yield break;
                foreach (var type in new[] {TechType.ReaperLeviathan, TechType.GhostLeviathanJuvenile,
                    TechType.GhostLeviathan, TechType.SeaDragon})
                {
                    PositionShip(body, testCenter, rot);
                    ship.InteriorController.EnterSubmarine(player);
                    victim.ResetHullAndAbortAbandonShip();
                    yield return new WaitForSeconds(4f);
                    yield return Chase(sub, type, report);
                }
            }
            finally
            {
                observer.UnpatchSelf();
                expectedAttacker = null;
                victim = null;
                live.data = damageData;
                Object.Destroy(testData);
                GameModeUtils.SetGameMode(mode, cheats);
                ship.DamageFireSystem.ResetHullAndAbortAbandonShip();
                save.ApplyState(original, false);
                ship.SetEngineRunning(running, false);
                PositionShip(body, pos, rot);
                body.constraints = constraints;
                body.isKinematic = kinematic;
                if (!kinematic) { body.velocity = velocity; body.angularVelocity = spin; }
                if (sleeping) body.Sleep();
                if (aboard) ship.InteriorController.EnterSubmarine(player, sub.transform.InverseTransformPoint(playerPos));
                else ship.InteriorController.ExitSubmarine(player, playerPos);
                player.transform.SetParent(playerParent, true);
                player.SetPosition(playerPos);
                player.transform.rotation = playerRot;
                player.SetCurrentSub(previousSub, true);
                if (playerBody && !playerBody.isKinematic)
                {
                    playerBody.velocity = playerVelocity;
                    playerBody.angularVelocity = playerSpin;
                }
                Physics.SyncTransforms();
            }
        }

        private static void PositionShip(Rigidbody body, Vector3 position, Quaternion rotation)
        {
            body.transform.SetPositionAndRotation(position, rotation);
            body.position = position;
            body.rotation = rotation;
            if (!body.isKinematic) { body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
            Physics.SyncTransforms();
        }

        private static IEnumerator Contact(GameObject sub, string fixture, InGameTestReport report)
        {
            var rb = sub.GetComponent<Rigidbody>();
            var live = victim.SubLiveMixin;
            bool fish = fixture == "fish", outside = fixture == "unoccupied", walking = fixture == "walking";
            bool heavy = fixture == "heavy" || walking || outside;
            float speed = fish ? 22f : heavy ? 15f : 2f;
            Vector3 dir = -sub.transform.right;
            Vector3 start = sub.transform.position - dir * 50f;
            float distance = 99f;
            foreach (var hit in Physics.RaycastAll(start, dir, 65f, ~0, QueryTriggerInteraction.Ignore))
                if (hit.rigidbody == rb && hit.collider.name.StartsWith("Exterior_Collider", StringComparison.Ordinal))
                    distance = Mathf.Min(distance, hit.distance);
            if (distance == 99f)
            {
                InGameTestHarness.AddCheck(report, "NATURAL-CONTACT-" + fixture, fixture, false, "Exterior surface not found");
                yield break;
            }
            Vector3 from = start + dir * (distance - 2.5f);
            GameObject projectile;
            if (fish)
            {
                var request = CraftData.GetPrefabForTechTypeAsync(TechType.Peeper, false);
                yield return request;
                projectile = Object.Instantiate(request.GetResult(), from, Quaternion.LookRotation(dir));
                projectile.SetActive(true);
            }
            else
            {
                projectile = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                projectile.transform.position = from;
                projectile.AddComponent<Rigidbody>().mass = 1800f;
            }
            try
            {
                var shot = projectile.GetComponent<Rigidbody>();
                var witness = projectile.AddComponent<FaunaImpactWitness>();
                witness.Hull = rb;
                var target = rb.gameObject.AddComponent<FaunaImpactWitness>();
                target.Hull = shot;
                // Allow the parked hull's contact neighborhood to see the newly spawned body,
                // as it would see one approaching from open water.
                yield return new WaitForSeconds(0.25f);
                shot.isKinematic = false;
                shot.useGravity = false;
                shot.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                ResetCounters();
                float before = live.health;
                float deadline = Time.realtimeSinceStartup + 6f;
                while (Time.realtimeSinceStartup < deadline && witness.Contacts == 0)
                {
                    shot.velocity = dir * speed;
                    yield return new WaitForFixedUpdate();
                }
                yield return null;
                float loss = before - live.health;
                var hull = sub.GetComponent<AlfaHullContact>();
                var modifiers = string.Join(",", System.Array.ConvertAll(sub.GetComponentsInChildren<DamageModifier>(), m => m.GetType().Name + "=" + m.ModifyDamage(65f, DamageType.Collide)));
                float nativeDamage = DamageSystem.CalculateDamage(65f, DamageType.Collide, sub, sub);
                var cooldown = (float)AccessTools.Field(typeof(AlfaHullContact), "nextImpact").GetValue(hull) - Time.time;
                string diagnostics = $"projNormal={witness.NormalSpeed:F1}:{witness.Manifold}:{witness.AllContacts} fishLayers={target.AllContacts}, hullSide={target.Contacts}/{target.NormalSpeed:F1}:{target.Manifold}:{target.OtherCollider}, nativeDamage={nativeDamage}, modifiers={modifiers}, cooldown={cooldown:F2}, binding={hull.subRoot && hull.subRoot.live == live}, health={before}->{live.health}, invincible={live.invincible}, shielded={live.shielded}, occupied={Player.main.GetCurrentSub() == sub.GetComponent<SubRoot>()}, playerLocal={sub.transform.InverseTransformPoint(Player.main.transform.position)}, piloting={sub.GetComponent<AlfaSubController>().IsPiloting}";
                Object.Destroy(target);
                bool exterior = witness.OtherCollider != null && witness.OtherCollider.StartsWith("Exterior_Collider", StringComparison.Ordinal);
                var ship = sub.GetComponent<AlfaSubController>();
                bool aboard = Player.main.GetCurrentSub() == ship.NativeSubRoot;
                bool stateCorrect = outside ? !aboard && live.invincible :
                    aboard && !live.invincible && (walking ? !ship.IsPiloting : ship.IsPiloting);
                bool damaging = heavy && !outside;
                bool ok = witness.Contacts > 0 && exterior && stateCorrect &&
                    (damaging ? loss > 0f && impactAlerts == 1 : loss == 0f && impactAlerts == 0) && attackAlerts == 0;
                InGameTestHarness.AddCheck(report, "NATURAL-CONTACT-" + fixture, fixture, ok,
                    $"contacts={witness.Contacts}, speed={witness.Speed:F1}, mass={shot.mass}, hullLoss={loss}, impactAlerts={impactAlerts}, attackAlerts={attackAlerts}, {diagnostics}");
            }
            finally { Object.Destroy(projectile); }
        }

        private static IEnumerator Chase(GameObject sub, TechType type, InGameTestReport report)
        {
            var ship = sub.GetComponent<AlfaSubController>();
            var request = CraftData.GetPrefabForTechTypeAsync(type, false);
            yield return request;
            Vector3 center = sub.transform.position;
            Vector3 from = center + sub.transform.right * 40f;
            var spawned = Object.Instantiate(request.GetResult(), from, Quaternion.LookRotation(center - from));
            try
            {
                spawned.SetActive(true);
                expectedAttacker = spawned.GetComponentInChildren<Creature>();
                var action = spawned.GetComponentInChildren<AttackCyclops>();
                ResetCounters();
                float start = Time.realtimeSinceStartup;
                float acquired = -1f, pursued = -1f, closest = 40f;
                float before = victim.CurrentHealth;
                while (Time.realtimeSinceStartup - start < 100f && hits == 0)
                {
                    float elapsed = Time.realtimeSinceStartup - start;
                    // Hold a loud acoustic profile while the stock decision scheduler runs.
                    ship.InjectTransientNoise(1f, 1f);
                    if (action && action.IsAggressiveTowardsCyclops(sub) && acquired < 0f) acquired = elapsed;
                    if (action && action.isActive && action.currentTarget == sub && pursued < 0f) pursued = elapsed;
                    if (spawned) closest = Mathf.Min(closest, Vector3.Distance(sub.transform.position, spawned.transform.position));
                    yield return null;
                }
                bool ok = acquired >= 0 && pursued >= 0 && hits > 0 && attackAlerts > 0 && before > victim.CurrentHealth;
                string behaviour = expectedAttacker ? expectedAttacker.GetActiveBehaviourName() : "missing";
                InGameTestHarness.AddCheck(report, "NATURAL-CHASE-" + type, type.ToString(), ok,
                    $"lock={acquired:F2}s, chase={pursued:F2}s, elapsed={Time.realtimeSinceStartup-start:F2}s, closest={closest:F1}m, nativeAction={behaviour}, hits={hits}, damage={dealt}, hullLoss={before-victim.CurrentHealth}, attackAlerts={attackAlerts}, impactAlerts={impactAlerts}");
            }
            finally { expectedAttacker = null; Object.Destroy(spawned); }
        }
    }
}
