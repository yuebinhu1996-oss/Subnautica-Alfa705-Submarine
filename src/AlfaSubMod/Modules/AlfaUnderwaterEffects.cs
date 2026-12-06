using UnityEngine;
using UnityEngine.Rendering;

namespace AlfaSubMod.Modules
{
    // Visual-only water displacement. Particles simulate in world space so a moving hull
    // leaves its muzzle cloud behind and the pressure front stays at the contact point.
    internal static class AlfaUnderwaterEffects
    {
        internal static void Eject(Vector3 muzzle, Quaternion orientation, Material bubbles, Material soft)
        {
            var cloud = Particles("Alfa_MuzzleWaterDischarge", muzzle, orientation, bubbles, 80, 1.45f);
            var nozzle = cloud.transform;
            for (int i = 0; i < 72; i++)
            {
                float t = i / 72f;
                float a = i * 2.39996f;
                Vector3 radial = Mathf.Cos(a) * nozzle.right + Mathf.Sin(a) * nozzle.up;
                var p = new ParticleSystem.EmitParams();
                p.position = muzzle + radial * (0.22f + 0.18f * t);
                p.velocity = nozzle.forward * (1.2f + 3.8f * t) + radial * (1.0f + 2.4f * (1f - t));
                p.startLifetime = 0.42f + 0.85f * t;
                p.startSize = Mathf.Lerp(0.36f, 0.07f, t);
                p.startColor = new Color(0.84f, 0.96f, 1f, 0.84f);
                cloud.Emit(p, 1);
            }
            var mist = Particles("Alfa_MuzzleVapour", muzzle, orientation, soft, 28, 1.5f);
            for (int i = 0; i < 26; i++)
            {
                float t = i / 25f;
                float angle = i * 2.39996f;
                Vector3 radial = Mathf.Cos(angle) * nozzle.right + Mathf.Sin(angle) * nozzle.up;
                var puff = new ParticleSystem.EmitParams();
                puff.position = muzzle + radial * 0.30f + nozzle.forward * (0.1f + 0.65f*t);
                puff.velocity = nozzle.forward * (1.3f + t*3.1f) + radial * (2.4f - 1.1f*t);
                puff.startColor = new Color(0.74f, 0.86f, 0.88f, 0.64f);
                puff.startSize = 0.7f + 0.65f*t;
                puff.startLifetime = 0.40f + 0.85f*t;
                mist.Emit(puff, 1);
            }
        }

        internal static void Impact(Vector3 point, bool pressureRound, Material bubbles, Material soft)
        {
            var root = new GameObject("Alfa_UnderwaterBlast");
            root.transform.position = point;
            root.AddComponent<AlfaImpactCloud>().Begin(pressureRound, bubbles, soft);
        }
        internal static ParticleSystem Particles(string name, Vector3 point, Quaternion orientation,
            Material material, int capacity, float duration)
        {
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(point, orientation);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = capacity;
            main.gravityModifier = -0.08f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.7f, 1f, 1.25f));
            var fade = ps.colorOverLifetime;
            fade.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.32f), new GradientAlphaKey(0f, 1f) });
            fade.color = gradient;
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (material) renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            ps.Play();
            Object.Destroy(go, duration);
            return ps;
        }
    }
}

