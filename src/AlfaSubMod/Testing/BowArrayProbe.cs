using System;
using System.Collections;
using System.IO;
using System.Linq;
using AlfaSubMod.Modules;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class BowArrayProbe
    {
        internal static IEnumerator Run(GameObject ship, InGameTestReport report, string directory)
        {
            var renderers = ship.GetComponentsInChildren<Renderer>(true);
            var tiles = renderers.FirstOrDefault(r => r.name.StartsWith("Bow_Sonar_Hex_Array_Tiles", StringComparison.OrdinalIgnoreCase));
            var camera = Camera.main;
            var sonar = ship.GetComponentInChildren<ARDomeCockpitController>(true);
            if (!tiles || !camera || !sonar)
            {
                InGameTestHarness.AddCheck(report,"AESA-GEOMETRY","Bow array components present",false,
                    $"tiles={tiles} camera={camera} sonar={sonar}");
                yield break;
            }

            var control = MainCameraControl.main;
            var hud = uGUI.main ? uGUI.main.hud : null;
            bool controlEnabled = control && control.enabled;
            bool hudEnabled = hud && hud.gameObject.activeSelf;
            var parent = camera.transform.parent;
            var position = camera.transform.localPosition;
            var rotation = camera.transform.localRotation;
            var scale = camera.transform.localScale;
            float fov = camera.fieldOfView;
            try
            {
                if (control) control.enabled = false;
                if (hud) hud.gameObject.SetActive(false);
                camera.transform.SetParent(null,true);
                var center = tiles.bounds.center;
                float distance = Mathf.Max(5f,tiles.bounds.extents.magnitude*2.6f);
                var offset = (ship.transform.forward + .24f*ship.transform.right + .12f*ship.transform.up).normalized*distance;
                camera.transform.SetPositionAndRotation(center+offset,Quaternion.LookRotation(-offset,ship.transform.up));
                camera.fieldOfView = 52f;
                yield return new WaitForSeconds(.4f);
                if (Environment.GetEnvironmentVariable("ALFA_BOW_ABLATE") == "1")
                {
                    var lights = ship.GetComponentsInChildren<Light>(true);
                    foreach (string group in new[]{"baseline","outerGlass","innerGlass","projector","rim","lamps","array","allGlass","bareBow"})
                    {
                        bool Match(Renderer r)
                        {
                            if (group=="baseline") return false;
                            string name=r.name;
                            bool outer = name=="BowGlass_Exterior", inner=name=="BowGlass_Interior";
                            bool projector=name.StartsWith("AR_Dome_",StringComparison.OrdinalIgnoreCase);
                            bool rim=name.StartsWith("Bow_Glass_",StringComparison.OrdinalIgnoreCase);
                            bool lamp=name.IndexOf("Floodlight",StringComparison.OrdinalIgnoreCase)>=0 || name.StartsWith("Bow_Cheek_");
                            switch(group)
                            {
                                case "outerGlass": return outer;
                                case "innerGlass": return inner;
                                case "projector": return projector;
                                case "rim": return rim;
                                case "lamps": return lamp;
                                case "array": return IsArray(r.transform);
                                case "allGlass": return outer || inner;
                                default: return outer || inner || projector || rim || lamp;
                            }
                        }
                        var disabled=renderers.Where(r=>r && r.enabled && !r.forceRenderingOff && Match(r)).ToArray();
                        var suppressed=lights.Where(l=>l && l.enabled && (group=="lamps" || group=="bareBow")).ToArray();
                        try
                        {
                            foreach(var r in disabled) r.forceRenderingOff=true;
                            foreach(var l in suppressed) l.enabled=false;
                            yield return new WaitForEndOfFrame();
                            var img=InGameTestHarness.CaptureProbeImage();
                            try { File.WriteAllBytes(Path.Combine(directory,"aesa_ablate_"+group+".png"),img.EncodeToPNG()); }
                            finally { UnityEngine.Object.Destroy(img); }
                        }
                        finally
                        {
                            foreach(var r in disabled) r.forceRenderingOff=false;
                            foreach(var l in suppressed) l.enabled=true;
                        }
                    }
                }
                foreach (bool pulse in new[]{false,true})
                {
                    if (pulse) sonar.TriggerAesaSonarPulse();
                    yield return new WaitForEndOfFrame();
                    string state = pulse ? "pulse" : "normal";
                    var picture = InGameTestHarness.CaptureProbeImage();
                    try
                    {
                        // The external rig is aimed at the tile bounds with a fixed FOV.
                        // Bright rims used to clip all three channels across ~42% of this annulus.
                        float clipped = ClippedBowRim(picture);
                        InGameTestHarness.AddCheck(report,"AESA-RIM-"+state.ToUpperInvariant(),
                            "Bow close-up has no broad overexposed ring",clipped<.03f,$"white rim pixels={clipped:P2}");
                        File.WriteAllBytes(Path.Combine(directory,"aesa_"+state+".png"),picture.EncodeToPNG());
                    }
                    finally { UnityEngine.Object.Destroy(picture); }
                    var parts = ship.GetComponentsInChildren<Renderer>(true).Where(r => r && IsArray(r.transform)).ToArray();
                    var materials = parts.SelectMany(r => r.sharedMaterials).Where(m => m).Distinct().ToArray();
                    var glowing = materials.Where(m => m.IsKeywordEnabled("_EMISSION") || m.IsKeywordEnabled("MARMO_EMISSION")
                        || m.name.StartsWith("MAT_AESA_Sonar_",StringComparison.Ordinal) && new[]{"_GlowStrength","_GlowStrengthNight","_EnableGlow"}.Any(k => m.HasProperty(k) && m.GetFloat(k)>.001f)).ToArray();
                    var overrides = new MaterialPropertyBlock();
                    int luminousOverrides = 0;
                    foreach (var part in parts)
                    {
                        part.GetPropertyBlock(overrides);
                        if (Emits(overrides)) luminousOverrides++;
                        for (int slot = 0; slot < part.sharedMaterials.Length; slot++)
                        {
                            part.GetPropertyBlock(overrides, slot);
                            if (Emits(overrides)) luminousOverrides++;
                        }
                    }
                    int lights=ship.GetComponentsInChildren<Light>(true).Count(l => IsArray(l.transform) && l.enabled && l.intensity>0f);
                    string names=string.Join(",",materials.Select(m=>m.name));
                    bool surfaces = new[]{"Ceramic","Transducer","Bezel"}.All(s=>materials.Any(m=>m.name.Contains("MAT_AESA_Sonar_"+s)));
                    InGameTestHarness.AddCheck(report,"AESA-"+state.ToUpperInvariant(),"Exterior array remains passive",surfaces
                        && lights==0 && luminousOverrides==0 && glowing.Length==0 && sonar.IsSonarPulseActive==pulse,
                        $"parts={parts.Length} materials={names} glowing={string.Join(",",glowing.Select(m=>m.name))} overrides={luminousOverrides} lights={lights} pulse={sonar.IsSonarPulseActive}");
                }
            }
            finally
            {
                camera.transform.SetParent(parent,false);
                camera.transform.localPosition=position;
                camera.transform.localRotation=rotation;
                camera.transform.localScale=scale;
                camera.fieldOfView=fov;
                if(control) control.enabled=controlEnabled;
                if(hud) hud.gameObject.SetActive(hudEnabled);
            }
        }

        private static float ClippedBowRim(Texture2D picture)
        {
            var pixels=picture.GetPixels32();
            float radius=picture.height*.201f;
            float cx=picture.width*.509f, cy=picture.height*.495f;
            int total=0, white=0;
            for (int y=Mathf.Max(0,(int)(cy-radius*1.04f)); y<Mathf.Min(picture.height,cy+radius*1.04f); y+=2)
            for (int x=Mathf.Max(0,(int)(cx-radius*1.04f)); x<Mathf.Min(picture.width,cx+radius*1.04f); x+=2)
            {
                float area=((x-cx)*(x-cx)+(y-cy)*(y-cy))/(radius*radius);
                if (area<.59f || area>1.07f) continue;
                var color=pixels[y*picture.width+x];
                if(color.r>=245 && color.g>=245 && color.b>=245) white++;
                total++;
            }
            return white/(float)Mathf.Max(1,total);
        }

        private static bool Emits(MaterialPropertyBlock block)
        {
            return !block.isEmpty && (block.GetFloat("_EnableGlow") > .001f
                || block.GetFloat("_GlowStrength") > .001f || block.GetFloat("_GlowStrengthNight") > .001f
                || block.GetColor("_EmissionColor").maxColorComponent > .001f);
        }

        private static bool IsArray(Transform part)
        {
            for(var t=part;t;t=t.parent)
                if(t.name.StartsWith("Bow_Sonar_",StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
