using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class AlfaSurfaceInspection
    {
        internal static string Inspect(Transform ship, Camera camera)
        {
            if (ship == null || camera == null) return "An active Alfa and player camera are required.";
            Ray ray = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f));
            var surfaces = new List<(float distance, string name, int triangle)>();
            const float range = 15f;
            foreach (var filter in ship.GetComponentsInChildren<MeshFilter>())
            {
                var renderer = filter.GetComponent<MeshRenderer>();
                var mesh = filter.sharedMesh;
                if (renderer == null || !renderer.enabled || mesh == null || !mesh.isReadable ||
                    !renderer.bounds.IntersectRay(ray, out float boxDistance) || boxDistance > range) continue;
                var matrix = filter.transform.worldToLocalMatrix;
                Vector3 origin = matrix.MultiplyPoint3x4(ray.origin);
                Vector3 direction = matrix.MultiplyVector(ray.direction);
                Vector3[] vertices = mesh.vertices;
                int[] indices = mesh.triangles;
                float closest = range;
                int hit = -1;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = vertices[indices[i]];
                    Vector3 edge1 = vertices[indices[i + 1]] - a;
                    Vector3 edge2 = vertices[indices[i + 2]] - a;
                    Vector3 cross = Vector3.Cross(direction, edge2);
                    float det = Vector3.Dot(edge1, cross);
                    if (Mathf.Abs(det) < 0.0000001f) continue;
                    Vector3 offset = origin - a;
                    float u = Vector3.Dot(offset, cross) / det;
                    if (u < 0f || u > 1f) continue;
                    Vector3 q = Vector3.Cross(offset, edge1);
                    float v = Vector3.Dot(direction, q) / det;
                    if (v < 0f || u + v > 1f) continue;
                    float distance = Vector3.Dot(edge2, q) / det;
                    if (distance < 0 || distance >= closest) continue;
                    closest = distance;
                    hit = i / 3;
                }
                if (hit >= 0) surfaces.Add((closest, filter.name, hit));
            }
            surfaces.Sort((a, b) => a.distance.CompareTo(b.distance));
            var report = new StringBuilder("Alfa inspection | camera ")
                .Append(ship.InverseTransformPoint(ray.origin).ToString("F3"))
                .Append(" | direction ").Append(ship.InverseTransformDirection(ray.direction).ToString("F3"));
            for (int i = 0; i < Mathf.Min(3, surfaces.Count); ++i)
            {
                var hit = surfaces[i];
                report.Append(" | ").Append(hit.name).Append(" tri ").Append(hit.triangle)
                    .Append(" at ").Append(ship.InverseTransformPoint(ray.GetPoint(hit.distance)).ToString("F3"));
            }
            foreach (var ps in ship.GetComponentsInChildren<ParticleSystem>())
            {
                var renderer = ps.GetComponent<ParticleSystemRenderer>();
                if (ps.particleCount > 0 && renderer != null && renderer.enabled &&
                    renderer.bounds.IntersectRay(ray, out float distance) && distance <= range)
                    report.Append(" | emitter ").Append(ps.name).Append(" x").Append(ps.particleCount);
            }
            if (surfaces.Count > 0)
            {
                Vector3 point = ray.GetPoint(surfaces[0].distance);
                foreach (var light in ship.GetComponentsInChildren<Light>())
                {
                    if (light.enabled && light.type == LightType.Point && light.intensity > 0.01f &&
                        (point - light.transform.position).sqrMagnitude < light.range * light.range)
                        report.Append(" | nearby light ").Append(light.name);
                }
            }
            string result = report.ToString();
            Debug.Log(result);
            return result;
        }
    }
}
