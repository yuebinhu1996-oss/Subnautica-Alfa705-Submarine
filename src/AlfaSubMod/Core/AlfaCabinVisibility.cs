using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    // Cull only if the complete bounds project inside a certified opaque rectangle on a real R4 bulkhead.
    // The rectangles exclude both door openings even when shut, glass, and the curved peripheral cutouts.
    internal sealed class AlfaCabinVisibility : MonoBehaviour
    {
        private sealed class Bulkhead
        {
            internal MeshRenderer Renderer;
            internal MeshFilter Filter;
            internal Mesh Mesh;
            internal Material[] Materials;
            internal Shader[] Shaders;
            internal float Z, HalfDepth;
            internal Rect[] Patches;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] internal float Number;
            [FieldOffset(0)] internal uint Bits;
        }

        private readonly List<Bulkhead> walls = new List<Bulkhead>(3);
        internal int VerifiedWallCount => walls.Count;
        private readonly List<Material> materialBuffer = new List<Material>(4);
        private static readonly int Tint = Shader.PropertyToID("_Color");
        private AlfaInteriorController interior;
        internal int LastCulledCount => 0; // The normal equipment render path is always used.

        private static Rect Patch(float left, float bottom, float right, float top)
            => Rect.MinMaxRect(left + .003f, bottom + .003f, right - .003f, top - .003f);

        private void Start()
        {
            interior = GetComponent<AlfaInteriorController>();
            var rig = GetComponent<AlfaSubRig>();
            if (!interior || !rig) return;
            BindWall(rig, "Bulkhead_X12", 0x82501b6eu, 18, .09f, new[] {
                Patch(.8f, -2.8f, 2.4f, 2.8f),
                Patch(-2.4f, -2.8f, -.8f, 2.8f),
                Patch(-1.8f, 2.2f, 1.8f, 3.2f),
                Patch(.8f, -.8f, 3.2f, 1.8f),
                Patch(-3.2f, -.8f, -.8f, 1.8f),
                Patch(-1.8f, -3.2f, 1.8f, -2.6f)});
            BindWall(rig, "Bulkhead_X22", 0x8a159a80u, 8, .09f, new[] {
                Patch(.8f, -2.4f, 2.8f, 2.4f),
                Patch(-2.8f, -2.4f, -.8f, 2.4f),
                Patch(-1.8f, 2.2f, 1.8f, 3.2f),
                Patch(-1.8f, -3.2f, 1.8f, -2.6f),
                Patch(.8f, -1.8f, 3.2f, 1.8f),
                Patch(-3.2f, -1.8f, -.8f, 1.8f)});
            BindWall(rig, "Bulkhead_X42_Reactor", 0xffef70ddu, -12, .11f, new[] {
                Patch(-1, .2f, 1, 3.2f),
                Patch(-1, -2.4f, 1, -.2f),
                Patch(-1.6f, -3.2f, 1.6f, -2.6f),
                Patch(-2, 2.2f, 2, 3),
                Patch(2.4f, .2f, 3, 2.2f),
                Patch(-3, .2f, -2.4f, 2.2f)});
        }

        private static void Project(float center, float extent, float t0, float t1, float origin, out float low, out float high)
        {
            float lo = center - extent;
            float hi = center + extent;
            low = origin + Mathf.Min(t0 * lo, t1 * lo);
            high = origin + Mathf.Max(t0 * hi, t1 * hi);
        }

        private void BindWall(AlfaSubRig rig, string name, uint expected, float z, float halfDepth, Rect[] patches)
        {
            var node = rig.FindNode(name);
            var filter = node ? node.GetComponent<MeshFilter>() : null;
            var renderer = node ? node.GetComponent<MeshRenderer>() : null;
            if (!filter || !filter.sharedMesh || !renderer) return;
            // Verify actual geometry before using baked coverage, including submesh triangle indices.
            uint hash = 2166136261u;
            void Add(uint bits) { unchecked { hash = (hash ^ bits) * 16777619u; } }
            void Coordinate(float f) { Add(f == 0f ? 0u : new FloatBits { Number = f }.Bits); }
            foreach (Vector3 v in filter.sharedMesh.vertices) { Coordinate(v.x); Coordinate(v.y); Coordinate(v.z); }
            foreach (int index in filter.sharedMesh.triangles) Add((uint)index);
            if (hash != expected) return;
            var materials = renderer.sharedMaterials;
            if (materials.Length != filter.sharedMesh.subMeshCount) return;
            var shaders = new Shader[materials.Length];
            for (int i = 0; i < materials.Length; i++)
            {
                if (!IsOpaque(materials[i])) return;
                shaders[i] = materials[i].shader;
            }
            walls.Add(new Bulkhead
            {
                Renderer = renderer,
                Filter = filter,
                Mesh = filter.sharedMesh,
                Materials = materials,
                Shaders = shaders,
                Z = z,
                HalfDepth = halfDepth,
                Patches = patches
            });
        }

        private static bool IsOpaque(Material material)
        {
            if (!material || !material.shader || material.renderQueue > 2500) return false;
            string tag = material.GetTag("RenderType", false, "");
            if (tag != "" && tag != "Opaque") return false;
            return !material.IsKeywordEnabled("_ALPHATEST_ON") && !material.IsKeywordEnabled("_ALPHABLEND_ON") &&
                !material.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON") &&
                (!material.HasProperty(Tint) || material.GetColor(Tint).a >= .999f);
        }

        private bool IsUsable(Bulkhead wall, Camera camera, Matrix4x4 worldToShip)
        {
            var renderer = wall.Renderer;
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff ||
                renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly || renderer.HasPropertyBlock()) return false;
            if ((camera.cullingMask & (1 << renderer.gameObject.layer)) == 0 ||
                !wall.Filter || wall.Filter.sharedMesh != wall.Mesh) return false;
            // Certified patches are in ship space, and the packed bulkhead has an identity transform there.
            // If a third-party component moves this wall, leave its contents in the regular render pass.
            var relative = worldToShip * renderer.localToWorldMatrix;
            if (((Vector3)relative.GetColumn(3)).sqrMagnitude > .000001f ||
                ((Vector3)relative.GetColumn(0) - Vector3.right).sqrMagnitude > 1e-8f ||
                ((Vector3)relative.GetColumn(1) - Vector3.up).sqrMagnitude > 1e-8f ||
                ((Vector3)relative.GetColumn(2) - Vector3.forward).sqrMagnitude > 1e-8f) return false;
            renderer.GetSharedMaterials(materialBuffer);
            if (materialBuffer.Count != wall.Materials.Length) return false;
            for (int i = 0; i < materialBuffer.Count; i++)
                if (materialBuffer[i] != wall.Materials[i] || !IsOpaque(materialBuffer[i]) ||
                    materialBuffer[i].shader != wall.Shaders[i]) return false;
            return true;
        }

        // A rectangle clipped by the four side planes has at most eight vertices.
        private readonly Vector2[] domePolygonA = new Vector2[10];
        private readonly Vector2[] domePolygonB = new Vector2[10];

        // A shut C-08 door has a transparent viewport. Only certified opaque
        // wall patches may occlude the live dome. Intersect the dome's ray cone
        // with the camera's ray cone in the plane of the bulkhead.
        internal bool OccludesDome(Camera camera, Transform dome, Bounds localDome, Plane[] planes)
        {
            if (!camera || camera.orthographic || camera.stereoEnabled || !interior) return false;
            Matrix4x4 local = transform.worldToLocalMatrix;
            Vector3 eye = local.MultiplyPoint3x4(camera.transform.position);
            if (!interior.IsLocalPointInsideHull(eye)) return false;
            Matrix4x4 toShip = local * dome.localToWorldMatrix;
            Vector3 center = toShip.MultiplyPoint3x4(localDome.center), e = localDome.extents;
            float ex = Mathf.Abs(toShip.m00)*e.x + Mathf.Abs(toShip.m01)*e.y + Mathf.Abs(toShip.m02)*e.z;
            float ey = Mathf.Abs(toShip.m10)*e.x + Mathf.Abs(toShip.m11)*e.y + Mathf.Abs(toShip.m12)*e.z;
            float ez = Mathf.Abs(toShip.m20)*e.x + Mathf.Abs(toShip.m21)*e.y + Mathf.Abs(toShip.m22)*e.z;
            foreach (var wall in walls)
            {
                float offset = wall.Z - wall.HalfDepth - eye.z;
                float depth = center.z - eye.z;
                if (offset <= 0.45f || depth-ez <= offset+0.02f || !IsUsable(wall,camera,local)) continue;
                float t0=offset/(depth+ez), t1=offset/(depth-ez);
                Project(center.x-eye.x, ex, t0,t1,eye.x,out float left,out float right);
                Project(center.y-eye.y, ey, t0,t1,eye.y,out float bottom,out float top);
                var poly = domePolygonA; var clip = domePolygonB;
                poly[0]=new Vector2(left,bottom); poly[1]=new Vector2(right,bottom);
                poly[2]=new Vector2(right,top); poly[3]=new Vector2(left,top);
                int count=4;
                Matrix4x4 toWorld=transform.localToWorldMatrix;
                Vector3 wallOrigin=toWorld.MultiplyPoint3x4(new Vector3(0,0,wall.Z-wall.HalfDepth));
                Vector3 xAxis=toWorld.MultiplyVector(Vector3.right), yAxis=toWorld.MultiplyVector(Vector3.up);
                // Clip the projected cone, even when some viewport corners look aft and
                // never intersect this plane. The tiny outward bias preserves edge pixels.
                for(int side=0;side<4 && count>0;side++)
                {
                    Plane plane=planes[side];
                    float nx=Vector3.Dot(plane.normal,xAxis), ny=Vector3.Dot(plane.normal,yAxis);
                    float d=plane.GetDistanceToPoint(wallOrigin)+.002f;
                    int next=0; Vector2 prev=poly[count-1];
                    float pd=nx*prev.x+ny*prev.y+d;
                    for(int k=0;k<count;k++)
                    {
                        Vector2 v=poly[k]; float vd=nx*v.x+ny*v.y+d;
                        if ((pd<0f)!=(vd<0f)) clip[next++]=Vector2.LerpUnclamped(prev,v,pd/(pd-vd));
                        if (vd>=0f) clip[next++]=v;
                        prev=v; pd=vd;
                    }
                    count=next; var swap=poly; poly=clip; clip=swap;
                }
                if (count==0) return true;
                left=right=poly[0].x; bottom=top=poly[0].y;
                float nearest=float.PositiveInfinity;
                for(int k=0;k<count;k++)
                {
                    var v=poly[k];
                    left=Mathf.Min(left,v.x); right=Mathf.Max(right,v.x);
                    bottom=Mathf.Min(bottom,v.y); top=Mathf.Max(top,v.y);
                    nearest=Mathf.Min(nearest,planes[4].GetDistanceToPoint(wallOrigin+xAxis*v.x+yAxis*v.y));
                }
                // An opaque face between the eye and near clipping plane cannot occlude the camera.
                if (nearest <= .002f) continue;
                foreach(Rect patch in wall.Patches)
                    if(left>=patch.xMin && right<=patch.xMax && bottom>=patch.yMin && top<=patch.yMax) return true;
            }
            return false;
        }

    }
}
