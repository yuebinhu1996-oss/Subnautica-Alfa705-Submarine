using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    internal static class AlfaExteriorHull
    {
        private sealed class Part
        {
            internal string Name;
            internal string Parent;
            internal Mesh Mesh;
        }

        private static Part[] parts;

        internal static Collider[] Attach(Dictionary<string, Transform> nodes)
        {
            if (parts == null) parts = ReadMeshes();
            var result = new Collider[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                Part part = parts[i];
                Transform anchor = nodes[part.Parent];
                GameObject owner = anchor.gameObject;
                if (i > 0)
                {
                    owner = new GameObject("Exterior_Collider_" + part.Name);
                    owner.transform.SetParent(anchor, false);
                }
                // Raycast interaction reaches the original hatch targets. Terrain and swimmers still collide.
                owner.layer = LayerID.NotUseable;
                var collider = owner.AddComponent<MeshCollider>();
                collider.convex = true;
                collider.sharedMesh = part.Mesh;
                result[i] = collider;
            }
            return result;
        }

        private static Part[] ReadMeshes()
        {
            using Stream stream = typeof(AlfaExteriorHull).Assembly.GetManifestResourceStream("AlfaExteriorHull.bin")
                ?? throw new InvalidDataException("Missing embedded Alfa exterior collision profile");
            using var reader = new BinaryReader(stream);
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "AEH1")
                throw new InvalidDataException("Unsupported Alfa exterior collision profile");
            var loaded = new Part[reader.ReadInt32()];
            for (int i = 0; i < loaded.Length; i++)
            {
                string name = reader.ReadString();
                string parent = reader.ReadString();
                int vertexCount = reader.ReadUInt16();
                int triangleCount = reader.ReadUInt16();
                var vertices = new Vector3[vertexCount];
                var indices = new int[triangleCount * 3];
                for (int v = 0; v < vertexCount; v++)
                    vertices[v] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                for (int j = 0; j < indices.Length; j++) indices[j] = reader.ReadUInt16();
                var mesh = new Mesh { name = "AlfaPhysics_" + name, vertices = vertices, triangles = indices };
                loaded[i] = new Part { Name = name, Parent = parent, Mesh = mesh };
            }
            return loaded;
        }
    }
}
