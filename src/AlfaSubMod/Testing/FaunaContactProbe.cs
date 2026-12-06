using System.Collections;
using AlfaSubMod.Core;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class FaunaContactProbe
    {
        internal static IEnumerator Run(GameObject sub, InGameTestReport report)
        {
            var ship = sub.GetComponent<AlfaSubController>();
            var hull = sub.GetComponent<AlfaHullContact>();
            var live = sub.GetComponent<LiveMixin>();
            var native = sub.GetComponent<SubRoot>();
            var previousSub = Player.main.GetCurrentSub();
            var body = ship.SubRigidbody;
            var originalPose = new Pose(body.position, body.rotation);
            var originalVelocity = body.velocity;
            var originalSpin = body.angularVelocity;
            bool wasSleeping = body.IsSleeping();
            var playerPose = new Pose(Player.main.transform.position, Player.main.transform.rotation);
            var playerParent = Player.main.transform.parent;
            bool wasAboard = ship.InteriorController.IsPlayerInside;
            bool wasSeated = ship.ARDomeController.IsPlayerSeated;
            bool engine = ship.EngineRunning;
            var originalData = live.data;
            var temporary = Object.Instantiate(originalData);
            temporary.invincibleInCreative = false;
            live.data = temporary;
            float originalHealth = live.health;
            ship.SetEngineRunning(true, false);
            GameObject spawned = null;
            try
            {
                if (!wasSeated)
                {
                    // Cross the actual hatch both ways; a previous fixture can leave the
                    // native empty-Cyclops grace timer running after teleporting the player.
                    ship.InteriorController.ExitSubmarine(Player.main, sub.transform.TransformPoint(Vector3.right * 45f));
                    yield return new WaitForSeconds(4f);
                    ship.InteriorController.EnterSubmarine(Player.main);
                    ship.ARDomeController.RequestEnterPilotSeat();
                }
                float deadline = Time.realtimeSinceStartup + 18f;
                while ((!ship.ARDomeController.IsPlayerSeated || Player.main.GetCurrentSub() != native
                    || live.invincible || live.shielded) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                yield return new WaitForSeconds(1.15f);
                bool occupied = ship.ARDomeController.IsPlayerSeated && Player.main.GetCurrentSub() == native;
                float before = live.health;
                hull.ReportImpact(4f, sub.transform.position);
                bool quiet = live.health == before;
                hull.ReportImpact(14f, sub.transform.position);
                float after = live.health;
                hull.ReportImpact(14f, sub.transform.position);
                InGameTestHarness.AddCheck(report, "FAUNA-IMPACT", "Hull impact threshold and duplicate suppression",
                    occupied && quiet && after < before && live.health == after, $"seated={occupied}; invincible={live.invincible}; shielded={live.shielded}; quiet={quiet}; heavy loss={before-after}; duplicate loss={after-live.health}");

                foreach (var type in new[] {TechType.Reefback, TechType.Peeper, TechType.ReaperLeviathan,
                    TechType.GhostLeviathanJuvenile, TechType.GhostLeviathan, TechType.SeaDragon})
                {
                    var request = CraftData.GetPrefabForTechTypeAsync(type, false);
                    yield return request;
                    var prefab = request.GetResult();
                    if (!prefab)
                    {
                        InGameTestHarness.AddCheck(report, "FAUNA-" + type, "Creature prefab", false, "Missing stock prefab");
                        continue;
                    }
                    Vector3 pos = sub.transform.TransformPoint(new Vector3(12f, 0f, 0f));
                    spawned = Object.Instantiate(prefab, pos, Quaternion.identity);
                    spawned.SetActive(true);
                    yield return null;
                    Player.main.SetCurrentSub(native, true);
                    ship.InjectTransientNoise(1f, 1f); // Deliberately audible at the 12 m fixture distance.
                    var attack = spawned.GetComponentInChildren<AttackCyclops>(true);
                    bool passed;
                    string detail;
                    if (type == TechType.Reefback || type == TechType.Peeper)
                    {
                        before = live.health;
                        live.TakeDamage(100f, pos, DamageType.Collide, spawned);
                        live.TakeDamage(5f, pos, DamageType.Normal, spawned);
                        ship.DiagnosticsController.ScanThreatRadar();
                        passed = before == live.health && !ship.DiagnosticsController.HasHostileLeviathanInRange && (!attack || !attack.IsAggressiveTowardsCyclops(sub));
                        detail = $"contact/weak attack loss={before-live.health}, attack component={attack != null}";
                    }
                    else
                    {
                        var bite = spawned.GetComponentInChildren<MeleeAttack>(true);
                        if (attack && bite)
                        {
                            // Accelerate the native half-second decision ticks on a fresh creature.
                            // Keep its prefab-configured aggression increments and attack thresholds.
                            attack.timeLastAttack = -10000f;
                            for (int tick = 0; tick < 160 && attack.aggressiveToNoise.Value < 0.99f; tick++)
                                attack.UpdateAggression();
                            bool acquired = attack.IsAggressiveTowardsCyclops(sub);
                            if (acquired)
                            {
                                attack.StartPerform(attack.creature, Time.time);
                                attack.Perform(attack.creature, Time.time, 0.5f);
                            }
                            ship.DiagnosticsController.ScanThreatRadar();
                            bool pursuitWarning = ship.DiagnosticsController.HasHostileLeviathanInRange;
                            var rig = ship.Rig;
                            Collider shell = rig.ExteriorCollider;
                            bool canHit = bite.CanDealDamageTo(sub);
                            before = live.health;
                            bite.timeLastBite = -10000f;
                            if (bite is SeaDragonMeleeAttack dragon) dragon.OnTouchFront(shell);
                            else bite.OnTouch(shell);
                            float dealt = before - live.health;
                            live.TakeDamage(50f, pos, DamageType.Normal, spawned);
                            bool duplicateFree = Mathf.Approximately(live.health, before - dealt);
                            if (acquired) attack.StopPerform(attack.creature, Time.time);
                            ship.DiagnosticsController.ScanThreatRadar();
                            bool cleared = !ship.DiagnosticsController.HasHostileLeviathanInRange;
                            passed = acquired && pursuitWarning && canHit && dealt > 0f && duplicateFree && cleared;
                            detail = $"acquired={acquired}; hitEligible={canHit}; loss={dealt}; duplicateFree={duplicateFree}; pursuit={pursuitWarning}; cleared={cleared}; noise={native.noiseManager.GetNoisePercent():F3}";
                        }
                        else
                        {
                            passed = false;
                            detail = $"AttackCyclops={attack != null}; MeleeAttack={bite != null}";
                        }
                    }
                    InGameTestHarness.AddCheck(report, "FAUNA-" + type, type.ToString(), passed, detail);
                    Object.Destroy(spawned);
                    spawned = null;
                    yield return null;
                }
            }
            finally
            {
                if (!wasSeated && ship.ARDomeController.IsPlayerSeated) ship.ARDomeController.ExitPilotSeat();
                if (spawned) Object.Destroy(spawned);
                ship.DamageFireSystem.ResetHullAndAbortAbandonShip();
                live.data = originalData;
                live.health = originalHealth;
                Object.Destroy(temporary);
                ship.SetEngineRunning(engine, false);
                body.transform.SetPositionAndRotation(originalPose.position, originalPose.rotation);
                body.position = originalPose.position;
                body.rotation = originalPose.rotation;
                if (!body.isKinematic)
                {
                    body.velocity = originalVelocity;
                    body.angularVelocity = originalSpin;
                }
                if (wasSleeping) body.Sleep();
                if (wasAboard) ship.InteriorController.EnterSubmarine(Player.main, sub.transform.InverseTransformPoint(playerPose.position));
                else ship.InteriorController.ExitSubmarine(Player.main, playerPose.position);
                Player.main.transform.SetParent(playerParent, true);
                Player.main.SetPosition(playerPose.position);
                Player.main.transform.rotation = playerPose.rotation;
                Player.main.SetCurrentSub(previousSub, true);
                Physics.SyncTransforms();
            }
        }
    }
}
