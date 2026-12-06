using System.Collections;
using AlfaSubMod.Core;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class RestoreProbe
    {
        internal static IEnumerator Run(AlfaSubController sub, InGameTestReport report)
        {
            // Interrupt the initial asset loads before their startup delays expire.
            yield return null;
            sub.gameObject.SetActive(false);
            yield return null;
            sub.gameObject.SetActive(true);
            float deadline = Time.realtimeSinceStartup + 45f;
            var damage = sub.GetComponent<AlfaDamageFireSystem>();
            const string panels = "Alfa_OfficialVanillaCyclopsBridgePanels";
            while (Time.realtimeSinceStartup < deadline &&
                   (sub.transform.Find(panels) == null || damage == null ||
                    damage.VanillaFireVfxLoadedCount < 6 || damage.VanillaCrackVfxLoadedCount < 10 ||
                    sub.transform.Find("Alfa705Workshop") == null))
                yield return null;

            int roots = 0;
            foreach (Transform child in sub.transform) if (child.name == panels) roots++;
            InGameTestHarness.AddCheck(report, "RESTORE-PANELS", "Bridge remount after interruption",
                roots == 1, $"panelRoots={roots}");
            InGameTestHarness.AddCheck(report, "RESTORE-VFX", "Damage visuals after interruption",
                damage != null && damage.VanillaFireVfxLoadedCount == 6 && damage.VanillaCrackVfxLoadedCount == 10,
                $"fires={damage?.VanillaFireVfxLoadedCount} cracks={damage?.VanillaCrackVfxLoadedCount}");

            Transform desk = sub.transform.Find("Alfa705Workshop");
            var bodies = desk == null ? new Rigidbody[0] : desk.GetComponentsInChildren<Rigidbody>(true);
            foreach (var body in bodies) { body.isKinematic = false; body.useGravity = true; }
            if (desk != null && bodies.Length == 0)
            {
                var fixture = new GameObject("RestoreProbeFixture");
                fixture.transform.SetParent(desk, false);
                bodies = new[] { fixture.AddComponent<Rigidbody>() };
            }
            var persistence = sub.GetComponent<AlfaPersistence>();
            persistence?.TryAutoRestoreForCurrentSlot();
            bool fixedBodies = bodies.Length > 0;
            foreach (var body in bodies) fixedBodies &= body.isKinematic && !body.useGravity;
            InGameTestHarness.AddCheck(report, "RESTORE-WORKSHOP", "Fixed mounted workshop bodies",
                fixedBodies, $"bodies={bodies.Length}");
            foreach (var body in bodies)
                if (body.name == "RestoreProbeFixture") Object.Destroy(body.gameObject);

            Physics.SyncTransforms();
            var buttons = sub.GetComponentsInChildren<AlfaBridgeButtonTarget>();
            foreach (float height in new[] { 1.65f, 1.35f })
            {
                int hits = 0, tested = 0;
                foreach (var button in buttons)
                {
                    var col = button.GetComponent<Collider>();
                    if (!col || !col.enabled) continue;
                    tested++;
                    Vector3 origin = col.bounds.center - button.transform.forward * 0.85f;

                    // At the same standing position, vary the simulated head height by 30 cm.
                    origin += sub.transform.up * (height - 1.35f);
                    Vector3 delta = col.bounds.center - origin;
                    if (Physics.Raycast(origin, delta.normalized, out RaycastHit hit, delta.magnitude + 0.1f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide) &&
                        hit.collider.GetComponentInParent<AlfaBridgeButtonTarget>() == button) hits++;
                }
                InGameTestHarness.AddCheck(report, height > 1.5f ? "RESTORE-AIM-DEFAULT" : "RESTORE-AIM-LOW",
                    "Bridge button synthetic approach ray", tested > 0 && hits == tested, $"hits={hits}/{tested}");
            }
        }
    }
}
