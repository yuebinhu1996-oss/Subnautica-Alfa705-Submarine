using System.Collections.Generic;
using UnityEngine;

namespace AlfaSubMod.Modules
{
    // Kinematic movement belongs to the beam guidance component. Sweep its actual path
    // after steering, including on frames where the entire projectile crosses a thin target.
    public sealed class AlfaExplosiveImpact : MonoBehaviour
    {
        private const float BlastRadius = 18f;
        private const float MaximumDamage = 1000f;
        private Transform _owner;
        private Vector3 _previous;
        private float _expires;
        private bool _spent;
        private bool _shockOnly;
        internal Material BubbleMaterial;
        internal Material VapourMaterial;

        public void Initialize(Transform owner, float lifetime, bool shockOnly = false)
        {
            _owner = owner;
            _shockOnly = shockOnly;
            _previous = transform.position;
            _expires = Time.time + lifetime;
        }

        private void LateUpdate()
        {
            if (_spent) return;
            Vector3 segment = transform.position - _previous;
            float distance = segment.magnitude;
            if (distance > 0.001f)
            {
                var hits = Physics.SphereCastAll(_previous, 0.28f, segment / distance, distance, ~0, QueryTriggerInteraction.Ignore);
                float nearest = float.MaxValue;
                Vector3 contact = transform.position;
                foreach (var hit in hits)
                {
                    var t = hit.collider.transform;
                    if (t.IsChildOf(transform) || (_owner != null && t.IsChildOf(_owner)) || hit.distance >= nearest) continue;
                    nearest = hit.distance;
                    contact = hit.point;
                }
                if (nearest < float.MaxValue) { Detonate(contact); return; }
            }
            _previous = transform.position;
            if (Time.time >= _expires) Destroy(gameObject);
        }

        internal void Detonate(Vector3 point)
        {
            if (_spent) return;
            _spent = true;
            var distances = new Dictionary<LiveMixin, float>();
            var moved = new HashSet<Rigidbody>();
            foreach (Collider collider in Physics.OverlapSphere(point, BlastRadius, ~0, QueryTriggerInteraction.Ignore))
            {
                if (_owner != null && collider.transform.IsChildOf(_owner)) continue;
                if (_shockOnly)
                {
                    var body = collider.attachedRigidbody;
                    if (body != null && !body.isKinematic && moved.Add(body))
                        body.AddExplosionForce(12f, point, BlastRadius, 0f, ForceMode.VelocityChange);
                    continue;
                }
                var health = collider.GetComponentInParent<LiveMixin>();
                if (health == null || (_owner != null && health.transform.IsChildOf(_owner))) continue;
                float distance = Vector3.Distance(point, collider.ClosestPointOnBounds(point));
                if (!distances.TryGetValue(health, out float prior) || distance < prior) distances[health] = distance;
            }
            foreach (var pair in distances)
                pair.Key.TakeDamage(MaximumDamage * Mathf.Clamp01(1f - pair.Value / BlastRadius), point, DamageType.Explosive, gameObject);

            var passEffect = GetComponentInChildren<AlfaCreaturePassEffect>();
            if (passEffect) passEffect.ShowArrows(point, BubbleMaterial);
            AlfaUnderwaterEffects.Impact(point, _shockOnly, BubbleMaterial, VapourMaterial);
            Destroy(gameObject);
        }
    }
}
