using System.IO;
using UnityEngine;

namespace AlfaSubMod.Modules
{
    internal sealed class AlfaImpactCloud : MonoBehaviour
    {
        private const float Lifetime = 3.6f;
        private static readonly AlfaImpactCloud[] Active = new AlfaImpactCloud[3];
        private static int nextSlot;
        private static Material cloudMaterial;
        private Light flash;
        private float age;

        internal void Begin(bool pressure, Material bubbles, Material mist)
        {
            var previous = Active[nextSlot];
            if (previous)
            {
                previous.gameObject.SetActive(false);
                Destroy(previous.gameObject);
            }
            Active[nextSlot] = this;
            nextSlot = (nextSlot + 1) % Active.Length;
            float scale = pressure ? 0.82f : 1f;
            var random = new System.Random(GetInstanceID());
            var cloud = Spray("Alfa_RollingWater", CloudMaterial(), 14);
            var sheet = cloud.textureSheetAnimation;
            sheet.enabled = true;
            sheet.numTilesX = 4;
            sheet.numTilesY = 4;
            sheet.frameOverTime = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, .999f));
            var growth = cloud.sizeOverLifetime;
            growth.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, .13f), new Keyframe(.11f, .94f), new Keyframe(.32f, .82f),
                new Keyframe(.63f, 1.04f), new Keyframe(1f, 1.35f)));
            for (int i = 0; i < 12; i++)
            {
                float angle = i * 2.39996f;
                float up = (float)random.NextDouble() * 1.8f - .78f;
                Vector3 axis = new Vector3(Mathf.Cos(angle), up, Mathf.Sin(angle));
                float variation = (float)random.NextDouble();
                float diameter = i == 0 ? 13f : 6f + variation * 4.1f;
                var color = Color.Lerp(new Color(.45f,.59f,.63f,.82f), new Color(.89f,.95f,.96f,.92f),
                    Mathf.Clamp01(.35f + .45f*up + .25f*variation));
                Emit(cloud, axis*(i==0 ? 0f : .67f)*scale, (axis*(i==0 ? .12f : 1.0f+variation)+Vector3.up*.64f)*scale,
                    diameter*scale, 1.7f+variation*1.6f, color, (variation-.5f)*45f);
            }

            // Thin streaks at the advancing edge give the expanding water a scale reference.
            var front = Spray("Alfa_WaterFront", mist, 54);
            var drag = front.limitVelocityOverLifetime;
            drag.enabled = true;
            drag.limit = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 18f, 1f, 1.8f));
            drag.dampen = .20f;
            var frontRenderer = front.GetComponent<ParticleSystemRenderer>();
            frontRenderer.renderMode = ParticleSystemRenderMode.Stretch;
            frontRenderer.velocityScale = .055f;
            frontRenderer.lengthScale = 1.6f;
            var rising = Spray("Alfa_BlastRisingFoam", bubbles, 100);
            for (int i = 0; i < 96; i++)
            {
                float angle = i*2.39996f;
                float y = 1f-2f*(i+.5f)/96f;
                float ring = Mathf.Sqrt(1f-y*y);
                Vector3 dir = new Vector3(Mathf.Cos(angle)*ring, y, Mathf.Sin(angle)*ring);
                float u = (float)random.NextDouble();
                if ((i & 1) == 0)
                    Emit(front,dir*.45f,dir*(10f+8f*u)*scale,.10f+.55f*u,.20f+.48f*u,
                        new Color(.70f,.84f,.86f,.48f),0);
                Emit(rising,dir*(.2f+u),dir*(.8f+5f*u)*scale+Vector3.up*(1.0f+1.7f*u),
                    .035f+.25f*u*u,.85f+2.2f*u,new Color(.68f,.83f,.85f,.63f),360f*u);
            }
            Color hot = pressure ? new Color(.72f,.90f,1f) : new Color(1f,.84f,.55f);
            var flare = Spray("Alfa_ImpactFlash", mist, 1);
            Emit(flare,Vector3.zero,Vector3.zero,7.5f*scale,.115f,hot,0);
            flash = gameObject.AddComponent<Light>();
            flash.color = hot;
            flash.shadows = LightShadows.None;
            flash.range = 18f*scale;
            flash.intensity = 4f;
            Destroy(gameObject,Lifetime);
        }

        private static Material CloudMaterial()
        {
            if (cloudMaterial) return cloudMaterial;
            using var stream = typeof(AlfaImpactCloud).Assembly.GetManifestResourceStream("CavitationCloud.png");
            using var data = new MemoryStream();
            stream.CopyTo(data);
            var atlas = new Texture2D(2,2,TextureFormat.RGBA32,false) {name="Cavitation scattering atlas",wrapMode=TextureWrapMode.Clamp};
            ImageConversion.LoadImage(atlas,data.ToArray(),true);
            cloudMaterial = new Material(Shader.Find("Sprites/Default")) {name="Alfa shaded water vapour", mainTexture=atlas};
            return cloudMaterial;
        }

        private ParticleSystem Spray(string name, Material mat, int count)
        {
            var ps = AlfaUnderwaterEffects.Particles(name,transform.position,Quaternion.identity,mat,count,Lifetime);
            ps.transform.SetParent(transform,true);
            return ps;
        }

        private void Emit(ParticleSystem system, Vector3 offset, Vector3 velocity, float size,
            float life, Color color, float rotation)
        {
            var particle = new ParticleSystem.EmitParams
            {
                position = transform.position+offset, velocity = velocity, startSize = size,
                startLifetime = life, startColor = color, rotation = rotation
            };
            system.Emit(particle,1);
        }

        private void Update()
        {
            if (!flash || !flash.enabled) return;
            age += Time.deltaTime;
            flash.intensity = 4f*Mathf.Exp(-age*23f);
            if (age > .23f) flash.enabled=false;
        }
    }
}
