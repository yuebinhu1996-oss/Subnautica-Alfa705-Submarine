using System.Collections.Generic;
using UnityEngine;

namespace AlfaSubMod.Modules
{
    // Trigger messages mirror the game's encounter-zone semantics for this ammunition.
    internal sealed class AlfaCreaturePassEffect : MonoBehaviour
    {
        private readonly Dictionary<Creature, HashSet<Collider>> occupants = new Dictionary<Creature, HashSet<Collider>>();
        private readonly HashSet<Creature> seenInFront = new HashSet<Creature>();
        private AlfaExplosiveImpact impact;
        private bool finished;
        internal bool CrossedInside { get; private set; }
        internal event System.Action<Creature,bool> Encounter;

        internal static void Attach(GameObject shot)
        {
            var zone = new GameObject("Alfa_HostileEncounter");
            zone.transform.SetParent(shot.transform, false);
            var area = zone.AddComponent<SphereCollider>();
            area.radius = 5f;
            area.isTrigger = true;
            zone.AddComponent<AlfaCreaturePassEffect>().impact = shot.GetComponent<AlfaExplosiveImpact>();
        }

        private void OnTriggerEnter(Collider other)
        {
            var creature = other.GetComponentInParent<Creature>();
            if (!creature || creature is Reefback || !creature.GetComponentInChildren<MeleeAttack>()) return;
            if (!occupants.TryGetValue(creature, out var parts))
                occupants.Add(creature, parts = new HashSet<Collider>());
            if (parts.Add(other) && parts.Count == 1)
            {
                if (transform.InverseTransformPoint(creature.transform.position).z >= 0f) seenInFront.Add(creature);
                Encounter?.Invoke(creature, true);
            }
        }

        private void OnTriggerExit(Collider other)
        {
            var creature = other.GetComponentInParent<Creature>();
            if (!creature || !occupants.TryGetValue(creature, out var parts) || !parts.Remove(other) || parts.Count > 0) return;
            occupants.Remove(creature);
            seenInFront.Remove(creature);
        }

        private void LateUpdate()
        {
            if (finished) return;
            foreach (var item in occupants)
            {
                var creature = item.Key;
                if (!creature || item.Value.Count == 0) continue;
                // Game encounter choreography: use the character origin crossing the local
                // centre plane, while an actual creature collider is still inside the effect.
                if (transform.InverseTransformPoint(creature.transform.position).z >= 0f)
                {
                    seenInFront.Add(creature);
                    continue;
                }
                if (!seenInFront.Contains(creature)) continue;
                CrossedInside = true;
                finished = true;
                Encounter?.Invoke(creature, false);
                if (impact) impact.Detonate(transform.position);
                return;
            }
        }

        private static Mesh arrowMesh;
        private static Material arrowMaterial;

        internal void ShowArrows(Vector3 position, Material fallback)
        {
            if (!arrowMesh)
            {
                arrowMesh = new Mesh { name = "Alfa decorative dart" };
                arrowMesh.vertices = new[]
                {
                    new Vector3(0,0,1.25f), new Vector3(-.27f,0,-.22f),
                    new Vector3(-.07f,0,-.10f), new Vector3(-.05f,0,-.82f),
                    new Vector3(.05f,0,-.82f), new Vector3(.07f,0,-.10f),
                    new Vector3(.27f,0,-.22f), new Vector3(0,.085f,-.06f)
                };
                arrowMesh.triangles = new[]{0,1,7, 1,2,7, 2,3,7, 3,4,7, 4,5,7, 5,6,7, 6,0,7,
                                            7,1,0, 7,2,1, 7,3,2, 7,4,3, 7,5,4, 7,6,5, 7,0,6};
                arrowMesh.RecalculateNormals();
                arrowMesh.RecalculateBounds();
            }
            if (!arrowMaterial)
            {
                var shader = Shader.Find("Sprites/Default");
                arrowMaterial = shader ? new Material(shader) { name = "Alfa silver dart glint" } : fallback;
            }
            const int count = 88;
            var particles = AlfaUnderwaterEffects.Particles("Alfa_DecorativeArrows",position,
                Quaternion.identity,arrowMaterial,count,1.5f);
            var renderer = particles.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Mesh;
            renderer.alignment = ParticleSystemRenderSpace.Velocity;
            renderer.mesh = arrowMesh;
            var size = particles.sizeOverLifetime;
            size.size = new ParticleSystem.MinMaxCurve(1f,AnimationCurve.EaseInOut(0f,1f,1f,.30f));
            var drag = particles.limitVelocityOverLifetime;
            drag.enabled = true;
            drag.limit = new ParticleSystem.MinMaxCurve(1f,AnimationCurve.Linear(0f,24f,1f,3f));
            drag.dampen = .22f;
            for (int i = 0; i < count; i++)
            {
                // Fibonacci directions keep the decorative flash readable from every camera.
                float y = 1f-2f*(i+.5f)/count, radial = Mathf.Sqrt(1f-y*y);
                float a = i*2.39996f;
                Vector3 dir = new Vector3(radial*Mathf.Cos(a),y,radial*Mathf.Sin(a));
                float t = Mathf.Repeat(i*.7548777f,1f);
                var particle = new ParticleSystem.EmitParams
                {
                    position = position+dir*(.65f+.65f*t), velocity = dir*(10f+14f*t),
                    startSize = .30f+.48f*t, startLifetime = .48f+.80f*t,
                    startColor = Color.Lerp(new Color(.37f,.56f,.64f,.74f),new Color(1f,.91f,.68f,.96f),t)
                };
                particles.Emit(particle,1);
            }
        }
    }
}