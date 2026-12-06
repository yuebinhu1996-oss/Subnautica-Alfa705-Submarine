using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AlfaSubMod.Assets;
using AlfaSubMod.Modules;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AlfaSubMod.Testing
{
    internal static class TorpedoVisualProbe
    {
        internal static IEnumerator Run(GameObject ship, InGameTestReport report, string dir)
        {
            var system = ship.GetComponent<RevolverTorpedoSystem>();
            var muzzle = system.leftMuzzle;
            var direction = muzzle.forward;
            var target = new GameObject("AlfaVisualProbe_Target");
            target.transform.SetPositionAndRotation(muzzle.position + direction * 25f, muzzle.rotation);
            target.AddComponent<BoxCollider>().size = new Vector3(9f, 9f, 0.6f);
            var cam = Camera.main;
            var ctrl = MainCameraControl.main;
            var hud = uGUI.main != null ? uGUI.main.hud : null;
            bool oldCtrl = ctrl && ctrl.enabled;
            bool oldHud = hud && hud.gameObject.activeSelf;
            var oldParent = cam.transform.parent;
            var oldPosition = cam.transform.localPosition;
            var oldRotation = cam.transform.localRotation;
            var oldScale = cam.transform.localScale;
            var oldFov = cam.fieldOfView;
            var focus = muzzle.position + direction * 12f;
            var pos = focus - muzzle.right * 25f + muzzle.up * 2f;
            var frames = new Dictionary<string, Texture2D>();
            var times = new List<float>();
            try
            {
                if (ctrl) ctrl.enabled = false;
                if (hud) hud.gameObject.SetActive(false);
                cam.transform.SetParent(null, true);
                cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(focus - pos, muzzle.up));
                cam.fieldOfView = 60f;
                yield return new WaitForSeconds(1.5f);
                Physics.SyncTransforms();
                var ammoTypes = new List<TechType> { AlfaCustomModulesCraftable.ExplosiveRound, TechType.GasTorpedo };
                if (AlfaWorkshop.Rounds.Length > 4) ammoTypes.Add(AlfaWorkshop.Rounds[4]);
                foreach (var ammo in ammoTypes)
                {
                    string label = ammo == TechType.GasTorpedo ? "gas" : ammo == AlfaCustomModulesCraftable.ExplosiveRound ? "explosive" : "arrows";
                    system.LoadAllChambers(ammo, ammo);
                    yield return Capture(frames, label + "_00_before");
                    int count = system.TotalFiredCount;
                    bool fired = system.FireSide(true, ignoreCooldown: true);
                    yield return null;
                    var shot = system.LastFiredTorpedo;
                    var native = shot ? shot.GetComponent<SeamothTorpedo>() : null;
                    string effectName = label != "gas" ? "Alfa_UnderwaterBlast" :
                        (native && native.explosionPrefab ? native.explosionPrefab.name + "(Clone)" : null);
                    yield return Capture(frames, label + "_01_launch");
                    float until = Time.realtimeSinceStartup + 7f;
                    bool wake = false;
                    while (shot && Time.realtimeSinceStartup < until)
                    {
                        yield return null;
                        times.Add(Time.unscaledDeltaTime * 1000f);
                        if (shot && !wake && Vector3.Distance(shot.transform.position, muzzle.position) > 10f)
                        {
                            wake = Object.FindObjectsOfType<AlfaTorpedoWakeCarrier>().Length > 0;
                            if (wake) yield return Capture(frames, label + "_02_wake");
                        }
                    }
                    var effect = effectName != null ? GameObject.Find(effectName) : null;
                    bool contact = effect && Vector3.Distance(effect.transform.position, target.transform.position) < 6f;
                    float impactTime = Time.time;
                    yield return Capture(frames, label + "_03_impact");
                    while (Time.time < impactTime + 0.18f) yield return null;
                    yield return Capture(frames, label + "_04_after");
                    while (Time.time < impactTime + 0.4f) yield return null;
                    yield return Capture(frames, label + "_05_diffusion400ms");
                    while (Time.time < impactTime + 0.9f) yield return null;
                    yield return Capture(frames, label + "_06_diffusion900ms");
                    InGameTestHarness.AddCheck(report, "VFX-" + label.ToUpperInvariant(), "Live projectile, wake and impact at instrumented target",
                        fired && system.TotalFiredCount == count + 1 && wake && contact && !shot,
                        $"fired={fired} wake={wake} effect={effectName} hit={contact} cameraDistance=25m fov=60 camera=game batchOffscreen={Application.isBatchMode}");
                    until = Time.realtimeSinceStartup + 55f;
                    while ((effect || Object.FindObjectOfType<AlfaTorpedoWakeCarrier>()) && Time.realtimeSinceStartup < until)
                        yield return new WaitForSecondsRealtime(0.25f);
                    bool cleaned = !effect && !Object.FindObjectOfType<AlfaTorpedoWakeCarrier>();
                    InGameTestHarness.AddCheck(report, "VFX-CLEAN-" + label.ToUpperInvariant(), "Effect and detached wake lifetime", contact && cleaned, $"cleaned={cleaned}");
                }
                if (Environment.GetEnvironmentVariable("ALFA_VFX_CLIP") == "1")
                {
                    string clip = Path.Combine(dir, "sequence");
                    Directory.CreateDirectory(clip);
                    int previousRate = Time.captureFramerate;
                    try
                    {
                        Time.captureFramerate = 24;
                        var clipRound = Environment.GetEnvironmentVariable("ALFA_VFX_ARROW_CLIP") == "1"
                            ? AlfaWorkshop.Rounds[4] : AlfaCustomModulesCraftable.ExplosiveRound;
                        system.LoadAllChambers(clipRound, clipRound);
                        for (int frame = 0; frame < 124; frame++)
                        {
                            if (frame == 12) system.FireSide(true, ignoreCooldown: true);
                            yield return new WaitForEndOfFrame();
                            var photo = InGameTestHarness.CaptureProbeImage();
                            try { File.WriteAllBytes(Path.Combine(clip, frame.ToString("D4") + ".jpg"), photo.EncodeToJPG(92)); }
                            finally { Object.Destroy(photo); }
                        }
                    }
                    finally { Time.captureFramerate = previousRate; }
                }
                foreach (var image in frames)
                    File.WriteAllBytes(Path.Combine(dir, image.Key + ".png"), image.Value.EncodeToPNG());
                times.Sort();
                InGameTestHarness.AddCheck(report, "VFX-FRAMES", "Observed rendered frame durations during effects", times.Count > 0,
                    times.Count == 0 ? "No samples" : $"n={times.Count} p95Ms={times[(int)((times.Count-1)*0.95f)]:F2} maxMs={times.Last():F2}; includes camera readback");
            }
            finally
            {
                foreach (var texture in frames.Values) Object.Destroy(texture);
                cam.transform.SetParent(oldParent, false);
                cam.transform.localPosition = oldPosition;
                cam.transform.localRotation = oldRotation;
                cam.transform.localScale = oldScale;
                cam.fieldOfView = oldFov;
                if (ctrl) ctrl.enabled = oldCtrl;
                if (hud) hud.gameObject.SetActive(oldHud);
                Object.Destroy(target);
            }
        }

        private static IEnumerator Capture(Dictionary<string,Texture2D> frames, string label)
        {
            yield return new WaitForEndOfFrame();
            frames.Add(label, InGameTestHarness.CaptureProbeImage());
        }
    }
}
