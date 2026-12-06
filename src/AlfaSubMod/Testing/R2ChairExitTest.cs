using System;
using System.Collections;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class R2ChairExitTest
    {
        internal static IEnumerator Run(AlfaSubController sub, InGameTestReport report)
        {
            Player player = Player.main;
            var cockpit = sub.ARDomeController;
            var interior = sub.InteriorController;
            var target = sub.transform.Find("Interact_BoardPilotChair_Lower")?.GetComponent<AlfaPilotChairHandTarget>();
            if (target == null || player == null || cockpit == null || interior == null)
            {
                InGameTestHarness.AddCheck(report, "R2-CHAIR", "Lower-deck chair exit on rotated hull", false, "Chair or player binding unavailable");
                yield break;
            }

            Quaternion previousRotation = sub.transform.rotation;
            Vector3 previousLocal = sub.transform.InverseTransformPoint(player.transform.position);
            bool previouslyInside = interior.IsPlayerInside;
            bool previousHud = AlfaSubController.SuppressHudForScreenshots;
            var body = sub.SubRigidbody;
            var previousConstraints = body != null ? body.constraints : RigidbodyConstraints.None;
            bool boarded = false;
            bool animatedExit = false;
            string leaveHint = null;
            bool stable = true;
            bool moved = false;
            Vector3 finalLocal = Vector3.zero;
            float bootsHeight = float.NaN;
            Vector3 firstLocal = Vector3.zero;
            float horizontalMove = 0f;
            string firstFailure = string.Empty;
            try
            {
                AlfaSubController.SuppressHudForScreenshots = false;
                Quaternion rotated = Quaternion.AngleAxis(67f, Vector3.up) * previousRotation;
                sub.transform.rotation = rotated;
                if (body != null) body.rotation = rotated;
                Physics.SyncTransforms();
                yield return new WaitForEndOfFrame();

                interior.EnterSubmarine(player, new Vector3(0f, -1.08f, 21.65f));
                float deadline = Time.realtimeSinceStartup + 4f;
                while (!cockpit.CanTogglePilotSeatNow && Time.realtimeSinceStartup < deadline) yield return null;
                Debug.Log($"[AlfaChairTest] Boarding rotated hull, rendered portal frames={cockpit.ScheduledOceanFrames}");
                target.OnHandClick(player.guiHand);
                deadline = Time.realtimeSinceStartup + 12f;
                while ((!cockpit.IsPlayerSeated || !cockpit.CanTogglePilotSeatNow) && Time.realtimeSinceStartup < deadline) yield return null;
                boarded = cockpit.IsPlayerSeated && cockpit.CanTogglePilotSeatNow;
                if (boarded)
                {
                    leaveHint = cockpit.VisibleLeaveSeatKey;
                    // This is the same entry point used by the seated player's exit hotkey.
                    Debug.Log($"[AlfaChairTest] Exiting rotated hull, rendered portal frames={cockpit.ScheduledOceanFrames}");
                    cockpit.RequestExitPilotSeat(PilotChairDeckMode.LowerDeck);
                    animatedExit = cockpit.IsExitingPilotSeat;
                    deadline = Time.realtimeSinceStartup + 12f;
                    while (cockpit.IsExitingPilotSeat && Time.realtimeSinceStartup < deadline) yield return null;
                    var controller = player.groundMotor?.GetComponent<CharacterController>();
                    stable = !cockpit.IsExitingPilotSeat && controller != null && controller.enabled;
                    if (stable)
                    {
                        firstLocal = sub.transform.InverseTransformPoint(player.transform.position);
                        float end = Time.realtimeSinceStartup + 1.25f;
                        while (Time.realtimeSinceStartup < end)
                        {
                            finalLocal = sub.transform.InverseTransformPoint(player.transform.position);
                            Vector3 boots = controller.bounds.center - Vector3.up * controller.bounds.extents.y;
                            bootsHeight = sub.transform.InverseTransformPoint(boots).y;
                            bool support = HasLowerDeckSupport(sub.transform, boots, controller.radius);
                            stable &= interior.IsPlayerInside && interior.IsLocalPointInsideHull(finalLocal)
                                && player.GetCurrentSub() == sub.NativeSubRoot && !player.IsUnderwater()
                                && Mathf.Abs(finalLocal.x) < 0.65f && Mathf.Abs(finalLocal.z - 22.65f) < 0.8f
                                && bootsHeight > -2.64f && bootsHeight < -2.16f
                                && support;
                            if (!stable && firstFailure.Length == 0)
                            {
                                Collider floor = sub.transform.Find("Alfa_InteriorColliders/Walk_LowerDeck_AirlockCover")?.GetComponent<Collider>();
                                firstFailure = $"root={finalLocal} boots={bootsHeight:F2} floor={support} sub={player.GetCurrentSub() == sub.NativeSubRoot} dry={!player.IsUnderwater()} motor={controller.enabled}/{controller.detectCollisions} floorEnabled={floor?.enabled} ignored={(floor && Physics.GetIgnoreCollision(controller, floor))} rb={player.rigidBody?.isKinematic}";
                            }
                            yield return null;
                        }
                        Vector3 before = player.transform.position;
                        controller.Move(sub.transform.right * 0.24f);
                        horizontalMove = Vector3.Dot(player.transform.position - before, sub.transform.right);
                        moved = horizontalMove > 0.14f;
                        stable &= interior.IsPlayerInside && !cockpit.IsPlayerSeated && !sub.IsPiloting;
                    }
                }
                var binding = Plugin.LeaveHelmKey?.Value ?? KeyCode.B;
                var expected = binding == KeyCode.None ? "Esc" : binding.ToString();
                InGameTestHarness.AddCheck(report, "R2-CHAIR-HINT", "Seated HUD shows current exit key and hides it on leaving",
                    boarded && leaveHint == expected && cockpit.VisibleLeaveSeatKey == null,
                    $"configured={expected}, seated={leaveHint}, afterExit={cockpit.VisibleLeaveSeatKey}");
                InGameTestHarness.AddCheck(report, "R2-CHAIR", "Lower-deck chair exit on rotated hull",
                    boarded && animatedExit && stable && moved,
                    $"Boarded={boarded}, AnimatedExit={animatedExit}, Stable={stable}, Walked={moved}, First={firstLocal}, Local={finalLocal}, BootsY={bootsHeight:F2}, Move={horizontalMove:F2}, FirstFailure={firstFailure}");
            }
            finally
            {
                if (cockpit.IsPlayerSeated || cockpit.IsExitingPilotSeat || !boarded) cockpit.ExitPilotSeat();
                AlfaSubController.SuppressHudForScreenshots = previousHud;
                sub.transform.rotation = previousRotation;
                if (body != null)
                {
                    body.rotation = previousRotation;
                    body.constraints = previousConstraints;
                }
                if (previouslyInside) interior.EnterSubmarine(player, previousLocal);
                else interior.ExitSubmarine(player, sub.transform.TransformPoint(previousLocal));
                Physics.SyncTransforms();
            }
        }

        private static bool HasLowerDeckSupport(Transform hull, Vector3 boots, float radius)
        {
            // Require deck under both sides of the standing capsule, including after the chair has parked.
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 start = boots + hull.up * 0.20f + hull.right * side * radius * 0.75f;
                var hits = Physics.RaycastAll(start, -hull.up, 0.45f, ~0, QueryTriggerInteraction.Ignore);
                bool supported = Array.Exists(hits, h => h.collider != null && h.collider.transform.IsChildOf(hull)
                    && h.collider.name.StartsWith("Walk_LowerDeck", StringComparison.Ordinal)
                    && Vector3.Dot(h.normal, hull.up) > 0.85f);
                if (!supported) return false;
            }
            return true;
        }
    }
}
