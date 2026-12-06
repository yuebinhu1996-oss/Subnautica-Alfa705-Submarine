using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Modules
{
    // Query the same exterior compound shapes that PhysX uses on the ship.
    internal sealed class AlfaTerrainGuard
    {
        internal System.Action<Collider, float, Vector3> OnImpact;
        private Collider deepestObstacle;
        private Vector3 deepestHullCenter;
        private Collider[] nearby = new Collider[256];
        // Use the same neighborhood query for cabin contact filtering and for terrain prediction.
        // Moving objects are included only in the former; they retain their native PhysX motion.
        private Collider[] world = new Collider[256];
        private Bounds[] worldBounds = new Bounds[256];
        private int worldCount;
        private int queryMask;
        private AlfaSubMod.Core.AlfaInteriorController interior;
        private readonly int mask = (1 << LayerID.TerrainCollider) | (1 << LayerID.Default) | (1 << LayerID.NotUseable);
        private readonly Pose[] safe = new Pose[12];
        private int nextSafe, safeCount;
        private Rigidbody body;
        private Collider[] hull;
        private Vector3 queryOrigin;
        private float queryMargin;
        private int obstacleCount;
        private Bounds[] nearbyBounds = new Bounds[256];
        private int[] groupCandidates = new int[3 * 256];
        private readonly int[] groupCounts = new int[3];
        private readonly Bounds[] groupEnvelopes = new Bounds[3];
        private readonly bool[] groupUsed = new bool[3];
        private struct HullPart
        {
            public Collider Collider;
            public Vector3 Offset, BoundsOffset, Extents;
            public Quaternion Rotation;
            public int Group;
        }
        private HullPart[] activeHull = System.Array.Empty<HullPart>();
        private Bounds[] projectedHull = System.Array.Empty<Bounds>();
        private int activeCount;
        private Quaternion inverseBodyRotation;

        private bool Bind(Rigidbody rigidbody, AlfaSubRig rig)
        {
            if (hull != null && hull.Length > 0) return true;
            if (rig == null || rig.ExteriorCollider == null) return false;
            body = rigidbody;
            queryMask = mask;
            // Fish have additional project-specific physics layers. Use Unity's collision
            // matrix for walkable cabin walls (Default) rather than enumerating creature layers.
            for (int layer = 0; layer < 32; layer++)
                if (!Physics.GetIgnoreLayerCollision(LayerID.Default, layer)) queryMask |= 1 << layer;
            interior = rig.GetComponent<AlfaSubMod.Core.AlfaInteriorController>();
            if (rig.ExteriorColliders != null && rig.ExteriorColliders.Length > 0
                && rig.ExteriorColliders[0] && rig.ExteriorColliders[0].attachedRigidbody == body)
            {
                hull = rig.ExteriorColliders;
                return true;
            }
            // Internal rig arrays may be empty on cloned Unity prefabs.
            var parts = new List<Collider>();
            foreach (var c in rig.GetComponentsInChildren<Collider>(true))
                if (!c.isTrigger && c.name.StartsWith("Exterior_Collider", System.StringComparison.Ordinal)
                    && c.attachedRigidbody == body) parts.Add(c);
            hull = parts.ToArray();
            return hull.Length > 0;
        }

        private void QueryNeighborhood(Vector3 origin, float margin)
        {
            queryOrigin = origin;
            queryMargin = margin;
            // The entire 60 m ship and its rotating pumps fit within 34 m of the rigidbody origin.
            float reach = 34f + margin;
            Vector3 extent = new Vector3(reach, reach, reach);
            int count;

            while ((count = Physics.OverlapBoxNonAlloc(origin, extent, nearby, Quaternion.identity, queryMask,
                QueryTriggerInteraction.Ignore)) == nearby.Length)
                System.Array.Resize(ref nearby, nearby.Length * 2);
            if (nearbyBounds.Length < count)
            {
                nearbyBounds = new Bounds[nearby.Length];
                groupCandidates = new int[3 * nearby.Length];
            }
            if (world.Length < count)
            {
                world = new Collider[nearby.Length];
                worldBounds = new Bounds[nearby.Length];
            }
            obstacleCount = worldCount = 0;
            for (int i = 0; i < count; i++)
            {
                Collider part = nearby[i];
                if (!part || part.isTrigger || part.transform.IsChildOf(body.transform) || part is CharacterController ||
                    (Player.main && part.transform.IsChildOf(Player.main.transform))) continue;
                Rigidbody other = part.attachedRigidbody;
                bool terrain = (!other || other.isKinematic) && ((1 << part.gameObject.layer) & mask) != 0;
                if (!terrain && !other) continue;
                Bounds actual = part.bounds;
                if (terrain)
                {
                    nearby[obstacleCount] = part;
                    nearbyBounds[obstacleCount++] = actual;
                }
                // Loose cargo inside a cabin still needs its floors and walls. Exterior bodies
                // (including fish and other vehicles) should contact only the visible outer hull.
                if (other && interior && interior.IsLocalPointInsideHull(body.transform.InverseTransformPoint(other.worldCenterOfMass), -0.10f)
                    && !other.GetComponentInParent<Creature>()) continue;
                world[worldCount] = part;
                Bounds swept = actual;
                if (other && !other.isKinematic)
                {
                    Vector3 endpoint = swept.center + other.velocity * 0.25f;
                    swept.Encapsulate(new Bounds(endpoint, swept.size));
                    swept.Expand(6f); // Include bodies that start moving between parked scans.
                }
                worldBounds[worldCount++] = swept;
            }

        }

        // Refresh on every physics call so moving doors, pump jets and changing enabled states are included.
        private void SnapshotHull()
        {
            if (activeHull.Length < hull.Length)
            {
                activeHull = new HullPart[hull.Length];
                projectedHull = new Bounds[hull.Length];
            }
            var origin = body.transform.position;
            inverseBodyRotation = Quaternion.Inverse(body.transform.rotation);
            activeCount = 0;
            foreach (Collider part in hull)
            {
                if (!part || !part.enabled || !part.gameObject.activeInHierarchy) continue;
                var bounds = part.bounds;
                Vector3 offset = bounds.center - origin;
                float longitudinal = (inverseBodyRotation * offset).z;
                activeHull[activeCount++] = new HullPart
                {
                    Collider = part, Offset = part.transform.position - origin, Rotation = part.transform.rotation,
                    BoundsOffset = offset, Extents = bounds.extents,
                    Group = longitudinal < -10f ? 0 : longitudinal > 10f ? 2 : 1
                };
            }
        }

        private float Depth(Pose target, out Vector3 push)
        {
            push = Vector3.zero;
            float deepest = 0f;
            if ((target.position - queryOrigin).sqrMagnitude > queryMargin * queryMargin)
                QueryNeighborhood(target.position, 2f);
            if (obstacleCount == 0) return 0f;
            Quaternion delta = target.rotation * inverseBodyRotation;
            System.Array.Clear(groupUsed, 0, groupUsed.Length);
            System.Array.Clear(groupCounts, 0, groupCounts.Length);

            for (int j = 0; j < activeCount; j++)
            {
                var part = activeHull[j];
                Vector3 e = part.Extents;
                Vector3 x = delta * (Vector3.right * e.x), y = delta * (Vector3.up * e.y), z = delta * (Vector3.forward * e.z);
                var extents = new Vector3(
                    Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                    Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                    Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
                Bounds bounds = new Bounds(target.position + delta * part.BoundsOffset, extents * 2f);
                projectedHull[j] = bounds;
                if (groupUsed[part.Group]) groupEnvelopes[part.Group].Encapsulate(bounds);
                else { groupEnvelopes[part.Group] = bounds; groupUsed[part.Group] = true; }
            }
            int stride = nearbyBounds.Length;
            for (int g = 0; g < groupUsed.Length; g++)
            {
                if (!groupUsed[g]) continue;
                Bounds coarse = groupEnvelopes[g];
                coarse.Expand(0.02f);
                int count = 0;
                for (int i = 0; i < obstacleCount; i++)
                    if (coarse.Intersects(nearbyBounds[i])) groupCandidates[g * stride + count++] = i;
                groupCounts[g] = count;
            }
            // Keep input order, including ties for the deepest contact.
            for (int j = 0; j < activeCount; j++)
            {
                var part = activeHull[j];
                int begin = part.Group * stride, end = begin + groupCounts[part.Group];
                for (int k = begin; k < end; k++)
                {
                    int i = groupCandidates[k];
                    if (!projectedHull[j].Intersects(nearbyBounds[i])) continue;
                    Collider other = nearby[i];
                    if (Physics.ComputePenetration(part.Collider, target.position + delta * part.Offset,
                        delta * part.Rotation, other, other.transform.position, other.transform.rotation,
                        out Vector3 direction, out float depth) && depth > deepest)
                    {
                        deepest = depth;
                        push = direction;
                        deepestObstacle = other;
                        deepestHullCenter = projectedHull[j].center;
                    }
                }
            }
            return deepest;
        }

        private Pose Predicted(Pose initial, Vector3 velocity, Vector3 angular, float t)
        {
            Quaternion turn = angular.sqrMagnitude > 1e-10f
                ? Quaternion.AngleAxis(angular.magnitude * t * Mathf.Rad2Deg, angular.normalized)
                : Quaternion.identity;
            return new Pose(initial.position + velocity * t, turn * initial.rotation);
        }

        private bool PathClear(Pose pose, Vector3 velocity, Vector3 angular, float dt, out Vector3 normal)
        {
            // The farthest hull extremity is ~32 m from the rotation centre.
            int steps = Mathf.Max(1, Mathf.CeilToInt((velocity.magnitude + angular.magnitude * 34f) * dt / 0.20f));
            for (int i = 1; i <= steps; i++)
                if (Depth(Predicted(pose, velocity, angular, dt * i / steps), out normal) > 0.006f) return false;
            normal = Vector3.zero;
            return true;
        }

        private void Remember(Pose pose)
        {
            if (safeCount > 0)
            {
                Pose recent = safe[(nextSafe + safe.Length - 1) % safe.Length];
                if ((recent.position - pose.position).sqrMagnitude < 0.25f
                    && Quaternion.Angle(recent.rotation, pose.rotation) < 2f) return;
            }
            safe[nextSafe] = pose;
            nextSafe = (nextSafe + 1) % safe.Length;
            safeCount = Mathf.Min(safe.Length, safeCount + 1);
        }

        internal bool TryGetSafePose(out Pose pose)
        {
            pose = safeCount == 0 ? default : safe[(nextSafe + safe.Length - 1) % safe.Length];
            return safeCount > 0;
        }

        internal void SeedSafePose(Pose pose)
        {
            safeCount = nextSafe = 0;
            Remember(pose);
        }

        private void Recover(Pose pose, float depth, Vector3 normal)
        {
            Pose origin = pose;
            for (int i = 0; i < 12; i++)
            {
                pose.position += normal * (depth + 0.015f);
                depth = Depth(pose, out normal);
                if (depth <= 0.001f) { Restore(pose); return; }
            }
            for (int i = 1; i <= safeCount; i++)
            {
                Pose previous = safe[(nextSafe + safe.Length - i) % safe.Length];
                if (Depth(previous, out _) <= 0.001f) { Restore(previous); return; }
            }
            // Older saves have no checkpoint. Search both sides of the jam, nearest clear offset first.
            for (float distance = 0.5f; distance <= 8f; distance *= 2f)
            {
                for (int axis = 0; axis < 6; axis++)
                {
                    Vector3 direction = axis < 2 ? Vector3.forward : axis < 4 ? Vector3.right : Vector3.up;
                    pose = origin;
                    pose.position += origin.rotation * direction * (axis % 2 == 0 ? distance : -distance);
                    if (Depth(pose, out _) <= 0.001f) { Restore(pose); return; }
                }
            }
        }

        private void Restore(Pose pose)
        {
            // This is a teleport. Publish the transform as well as the PhysX pose before other
            // ship systems can re-synchronize the old visual transform to the rigidbody.
            body.transform.SetPositionAndRotation(pose.position, pose.rotation);
            body.position = pose.position;
            body.rotation = pose.rotation;
            body.velocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        public void Constrain(Rigidbody rigidbody, AlfaSubRig rig, float dt)
        {
            if (!Bind(rigidbody, rig)) return;
            Pose pose = new Pose(body.position, body.rotation);
            QueryNeighborhood(pose.position, Mathf.Max(2f, body.velocity.magnitude * dt + 0.1f));
            rig.InteriorContacts.FilterTerrain(rig, world, worldBounds, worldCount);
            if (obstacleCount == 0) { Remember(pose); return; }
            SnapshotHull();
            float depth = Depth(pose, out Vector3 normal);
            if (depth > 0.008f)
            {
                Recover(pose, depth, normal);
                return;
            }
            if (depth <= 0.001f) Remember(pose);
            Vector3 velocity = body.velocity, angular = body.angularVelocity;
            if (velocity.sqrMagnitude + angular.sqrMagnitude < 1e-10f) return;
            if (PathClear(pose, velocity, angular, dt, out normal)) return;
            float approachSpeed = -Vector3.Dot(velocity + Vector3.Cross(angular, deepestHullCenter - pose.position), normal);
            if (approachSpeed > 0f) OnImpact?.Invoke(deepestObstacle, approachSpeed, deepestHullCenter);
            // Keep free translations and tangential sliding even if a yaw sweeps the stern into terrain.
            if (!PathClear(pose, Vector3.zero, angular, dt, out _)) angular = Vector3.zero;
            for (int i = 0; i < 4; i++)
            {
                if (PathClear(pose, velocity, angular, dt, out normal)) break;
                float into = Vector3.Dot(velocity, normal);
                if (into < -0.0001f) velocity -= normal * into;
                else if (angular.sqrMagnitude > 0f) angular = Vector3.zero;
                else { velocity = Vector3.zero; break; }
            }
            if (!PathClear(pose, velocity, angular, dt, out _)) { velocity = Vector3.zero; angular = Vector3.zero; }
            body.velocity = velocity;
            body.angularVelocity = angular;
        }

        public void RefreshParkedContacts(Rigidbody rigidbody, AlfaSubRig rig)
        {
            if (!Bind(rigidbody, rig)) return;
            QueryNeighborhood(body.position, 2f);
            rig.InteriorContacts.FilterTerrain(rig, world, worldBounds, worldCount);
        }
    }
}


