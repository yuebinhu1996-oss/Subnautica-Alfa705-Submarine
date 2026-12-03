using System;
using System.Collections.Generic;
using UnityEngine;

namespace AlfaSubMod.Modules
{
    // The ocean camera can exclude render-only meshes in one culling-mask operation.
    // Physics, interaction and scripted render objects stay on their original layers.
    internal sealed class AlfaPortalVisibility : IDisposable
    {
        private static AlfaPortalVisibility owner;
        private readonly Camera portal;
        private readonly int layer;
        private readonly int original;
        private readonly HashSet<Renderer> assigned = new HashSet<Renderer>();
        private readonly HashSet<Renderer> present = new HashSet<Renderer>();
        private readonly HashSet<Renderer> ineligible = new HashSet<Renderer>();
        private readonly List<Renderer> removed = new List<Renderer>();
        private readonly List<Component> components = new List<Component>();
        private readonly List<Renderer> fallback = new List<Renderer>();
        private readonly Dictionary<Camera, int> cameraBits = new Dictionary<Camera, int>();
        private readonly Dictionary<Light, int> lightBits = new Dictionary<Light, int>();
        private Light[] lights;
        private int lightSyncFrame = -1;
        private bool disposed;
        internal int CullingBit => 1 << layer;
        internal Renderer[] Fallback { get; private set; }

        private AlfaPortalVisibility(Camera portal, int layer, int original)
        {
            this.portal = portal;
            this.layer = layer;
            this.original = original;
        }

        internal static AlfaPortalVisibility TryCreate(Camera portal, Renderer[] renderers)
        {
            if (owner != null || !portal) return null;
            int free = 0;
            for (int i = 8; i < 32; i++)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) free |= 1 << i;
            if (free == 0) return null;
            // Include inactive render objects and loaded prefabs from other mods.
            foreach (var node in Resources.FindObjectsOfTypeAll<Transform>()) if (node) free &= ~(1 << node.gameObject.layer);
            if (free == 0) return null;
            int dest = 31;
            while ((free & (1 << dest)) == 0) dest--;
            var counts = new int[32];
            foreach (var r in renderers)
                if (r is MeshRenderer && r) counts[r.gameObject.layer]++;
            int source = 0;
            for (int i = 1; i < counts.Length; i++) if (counts[i] > counts[source]) source = i;
            var result = new AlfaPortalVisibility(portal, dest, source);
            owner = result;
            Camera.onPreCull += result.BeforeCamera;
            Camera.onPostRender += result.AfterCamera;
            result.Rebuild(renderers);
            return result;
        }

        internal void Rebuild(Renderer[] renderers)
        {
            present.Clear();
            fallback.Clear();
            foreach (var r in renderers)
            {
                if (!r) continue;
                present.Add(r);
                if (assigned.Contains(r) && r.gameObject.layer == layer) continue;
                assigned.Remove(r);
                if (r is MeshRenderer && r.gameObject.layer == original && !ineligible.Contains(r))
                {
                    r.GetComponents(components);
                    bool pure = true;
                    foreach (var component in components)
                        if (!(component is Transform || component is MeshFilter || component == r)) { pure = false; break; }
                    if (pure)
                    {
                        r.gameObject.layer = layer;
                        assigned.Add(r);
                        continue;
                    }
                    ineligible.Add(r);
                }
                fallback.Add(r);
            }
            removed.Clear();
            foreach (var r in assigned) if (!r || !present.Contains(r)) removed.Add(r);
            foreach (var r in removed)
            {
                if (r && r.gameObject.layer == layer) r.gameObject.layer = original;
                assigned.Remove(r);
            }
            Fallback = fallback.ToArray();
            // Match the source mesh's light visibility for the main view, shadows
            // and other vessels. Most vanilla lights already include both bits.
            lights = UnityEngine.Object.FindObjectsOfType<Light>();
            lightSyncFrame = -1;
            SyncLights();
        }

        private int Mirror(int mask) => (mask & (1 << original)) != 0 ? mask | CullingBit : mask & ~CullingBit;

        private void SyncLights()
        {
            if (lightSyncFrame == Time.frameCount) return;
            lightSyncFrame = Time.frameCount;
            foreach (var light in lights)
            {
                if (!light) continue;
                int mask = light.cullingMask, target = Mirror(mask);
                if (target == mask) continue;
                if (!lightBits.ContainsKey(light)) lightBits.Add(light, mask & CullingBit);
                light.cullingMask = target;
            }
        }

        private void BeforeCamera(Camera camera)
        {
            if (!camera || camera == portal) return;
            int mask = camera.cullingMask, target = Mirror(mask);
            if (target != mask)
            {
                cameraBits[camera] = mask & CullingBit;
                camera.cullingMask = target;
            }
            SyncLights();
            float[] distances = camera.layerCullDistances;
            if (distances[layer] == distances[original]) return;
            cameraDistances[camera] = distances[layer];
            distances[layer] = distances[original];
            camera.layerCullDistances = distances;
        }

        private readonly Dictionary<Camera, float> cameraDistances = new Dictionary<Camera, float>();

        private void AfterCamera(Camera camera)
        {
            if (!camera) return;
            if (cameraBits.TryGetValue(camera, out int bit))
            {
                camera.cullingMask = (camera.cullingMask & ~CullingBit) | bit;
                cameraBits.Remove(camera);
            }
            if (cameraDistances.TryGetValue(camera, out float previous))
            {
                float[] distances = camera.layerCullDistances;
                distances[layer] = previous;
                camera.layerCullDistances = distances;
                cameraDistances.Remove(camera);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Camera.onPreCull -= BeforeCamera;
            Camera.onPostRender -= AfterCamera;
            foreach (var r in assigned) if (r && r.gameObject.layer == layer) r.gameObject.layer = original;
            foreach (var light in lightBits)
                if (light.Key) light.Key.cullingMask = (light.Key.cullingMask & ~CullingBit) | light.Value;
            var pending = new HashSet<Camera>(cameraBits.Keys);
            pending.UnionWith(cameraDistances.Keys);
            foreach (var camera in pending) AfterCamera(camera);
            if (owner == this) owner = null;
        }
    }
}
