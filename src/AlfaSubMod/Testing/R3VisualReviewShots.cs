using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using TMPro;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    public partial class InGameTestHarness
    {
        private IEnumerator CaptureR3VisualReview(GameObject sub, Camera camera, string outputDir,
            InGameTestReport report, List<(Behaviour b, bool wasEnabled)> waterEffects,
            WaterscapeVolume water)
        {
            if (_triggerConfig == null) yield break;
            var shots = new (string file, Vector3 eye, Vector3 target, float fov, bool wet, int slots)[]
            {
                ("r3v_01_bridge.png", new Vector3(-0.86f,1.66f,20.57f),new Vector3(-2.60f,1.48f,20.75f),48,false,-1),
                ("r3v_02_scanner_0.png", new Vector3(1.10f,1.48f,14.01f),new Vector3(.81f,.93f,13.70f),38,false,0),
                ("r3v_02_scanner_2.png", new Vector3(1.10f,1.48f,14.01f),new Vector3(.81f,.93f,13.70f),38,false,2),
                ("r3v_02_scanner_4.png", new Vector3(1.10f,1.48f,14.01f),new Vector3(.81f,.93f,13.70f),38,false,4),
                ("r3v_04_reactor_panel.png",new Vector3(.10f,-.36f,-14.08f),new Vector3(0f,-.40f,-12.96f),37,false,-1),
                ("r3v_07_kiosk.png",new Vector3(-.10f,-.90f,6.51f),new Vector3(-1.65f,-1.58f,7.30f),55,false,-1),
                ("r3v_11_upper_deck.png",new Vector3(.30f,1.55f,2.00f),new Vector3(2.74f,.06f,.90f),62,false,-1),
                ("r3v_11_lower_deck.png",new Vector3(.1f,-1.08f,-7.10f),new Vector3(1.10f,-2.48f,-8.25f),62,false,-1),
                ("r3v_12_warehouse_end.png",new Vector3(2.22f,-1.41f,-11.65f),new Vector3(3.00f,-1.60f,-10.00f),46,false,-1),
                ("r3v_14_hull_port.png",new Vector3(6.14f,-1.26f,8.59f),new Vector3(3.76f,-1.22f,5.85f),63,true,-1),
                ("r3v_14_hull_stbd.png",new Vector3(-6.14f,-1.26f,8.59f),new Vector3(-3.76f,-1.22f,5.85f),63,true,-1),
                ("r3v_17_18_cabinet.png",new Vector3(.53f,-1.28f,-14.37f),new Vector3(.34f,-1.66f,-12.42f),54,false,-1),
                ("r3v_19_20_walkway.png",new Vector3(2.45f,1.23f,-13.12f),new Vector3(3.77f,.37f,-14.20f),65,false,-1),
            };
            bool Selected(string file) => _triggerConfig.screenshot_files == null ||
                _triggerConfig.screenshot_files.Length == 0 || Array.IndexOf(_triggerConfig.screenshot_files, file) >= 0;
            if (!shots.Any(s => Selected(s.file))) yield break;
            PrepareShotVisualState(sub, "normal");
            var scanner = sub.GetComponent<MobileScannerRoomSystem>();
            var damage = sub.GetComponent<AlfaDamageFireSystem>();
            var notes = new List<string>();
            foreach (var shot in shots)
            {
                if (!Selected(shot.file)) continue;
                var pos = sub.transform.TransformPoint(shot.eye);
                if (shot.wet) PrepareExteriorUnderwaterCamera(sub, pos);
                else PrepareInteriorDryCamera(sub, sub.transform.TransformPoint(new Vector3(0,1,0)));
                foreach (var effect in waterEffects)
                    if (effect.b != null) effect.b.enabled = shot.wet && effect.wasEnabled;
                if (water != null) water.fogEnabled = shot.wet;
                RenderSettings.fog = shot.wet;

                List<TechType> original = null;
                bool originalActive = false;
                try
                {
                    if (shot.slots >= 0 && scanner != null)
                    {
                        original = scanner.GetInstalledUpgradeNames().Select(value => (TechType)Enum.Parse(typeof(TechType), value)).ToList();
                        originalActive = scanner.IsScanningActive;
                        // RestoreScannerState preserves real inventory and replaces only programmatic fixtures.
                        // None leaves the selected target and smart-lock settings intact.
                        scanner.RestoreScannerState(Enumerable.Repeat(TechType.MapRoomUpgradeScanRange, shot.slots),
                            TechType.None, originalActive);
                    }
                    yield return null;
                    camera.transform.position = pos;
                    camera.transform.LookAt(sub.transform.TransformPoint(shot.target), sub.transform.up);
                    camera.fieldOfView = shot.fov;
                    // Let the post-process history settle after the fixed camera jumps.
                    for (int frame = 0; frame < 5; ++frame)
                    {
                        yield return new WaitForEndOfFrame();
                        camera.transform.position = pos;
                        camera.transform.LookAt(sub.transform.TransformPoint(shot.target), sub.transform.up);
                    }
                    Canvas.ForceUpdateCanvases();
                    string path = Path.Combine(outputDir, shot.file);
                    var rec = CaptureCameraToPng(camera, path, 1920, 1080, shot.file);
                    report?.screenshots.Add(rec);
                    notes.Add(shot.file + " | " + AlfaSurfaceInspection.Inspect(sub.transform, camera));
                    if (shot.slots >= 0)
                    {
                        var text = sub.GetComponentsInChildren<TextMeshProUGUI>(true)
                            .Where(t => t.transform.parent != null && t.transform.parent.name.StartsWith("ScannerTableReadout", StringComparison.Ordinal))
                            .ToArray();
                        bool pass = rec.captured && scanner != null && scanner.GetInstalledUpgradeNames().Count == shot.slots &&
                            text.Length == 4 && text.All(t => t.isActiveAndEnabled && t.text.Contains(shot.slots + "/4"));
                        AddCheck(report, "R3-SCANNER-" + shot.slots, "Four station readouts follow scanner inventory", pass,
                            "slots=" + scanner?.GetInstalledUpgradeNames().Count + ", readouts=" +
                            string.Join(" | ", text.Select(t => t.text.Replace("\n", " "))));
                    }
                    if (shot.file.StartsWith("r3v_11") || shot.file.StartsWith("r3v_14"))
                    {
                        notes.Add("health=" + damage?.HealthPercent + ", fires=" + damage?.ActiveFireCount +
                            ", breaches=" + damage?.ActiveBreachCount);
                        foreach (var ps in sub.GetComponentsInChildren<ParticleSystem>())
                            if (ps.particleCount > 0 && ps.GetComponent<ParticleSystemRenderer>()?.enabled == true)
                                notes.Add("  ship emitter " + ps.name + " particles=" + ps.particleCount +
                                    " position=" + sub.transform.InverseTransformPoint(ps.transform.position).ToString("F2"));
                        foreach (var light in sub.GetComponentsInChildren<Light>())
                            if (light.enabled && light.intensity > .01f && light.cullingMask != 0)
                                notes.Add("  ship light " + light.name + " " + light.type + " range=" + light.range.ToString("F1") +
                                    " position=" + sub.transform.InverseTransformPoint(light.transform.position).ToString("F2"));
                    }
                }
                finally
                {
                    if (original != null) scanner.RestoreScannerState(original, TechType.None, originalActive);
                }
            }
            File.WriteAllLines(Path.Combine(outputDir, "r3_visual_diagnostics.txt"), notes);
        }
    }
}
