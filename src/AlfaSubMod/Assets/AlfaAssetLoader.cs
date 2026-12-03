using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace AlfaSubMod.Assets
{
    /// <summary>
    /// Fast zero-Unity-Editor binary runtime loader for <c>AlfaSubAssets.bin</c> (ALFA v1 format).
    /// Constructs all 466 Unity meshes, 30 articulated Empty/Pivot transforms, <c>Exterior_Collider</c>,
    /// and hollow walkable interior deck/catwalk/bulkhead/safety colliders in &lt; 0.5s.
    /// </summary>
    public static class AlfaAssetLoader
    {
        private const uint ExpectedVersion = 1;

        private sealed class CachedNodeDef
        {
            public string Name;
            public int ParentIndex;
            public byte NodeType; // 0 = Empty/Pivot, 1 = Mesh
            public Vector3 LocalPosition;
            public Mesh Mesh;
            public string[] MaterialNames;
        }

        private sealed class CachedBundle
        {
            public string[] MaterialTable;
            public CachedNodeDef[] Nodes;
            public int MeshCount;
            public float ParseSeconds;
        }

        public sealed class LoadedHierarchy
        {
            public GameObject ModelRoot;
            public Dictionary<string, Transform> NamedNodes;
            public Dictionary<Renderer, string[]> RendererMaterialNames;
            public Collider ExteriorCollider;
            public Collider[] ExteriorColliders;
            public Collider[] InteriorWalkColliders;
            public Collider InteriorDryTrigger;
            public int MeshCount;
            public float LoadSeconds;
        }

        private static CachedBundle _cachedBundle;
        private static readonly object _cacheLock = new object();

        /// <summary>
        /// Clears cached runtime meshes (e.g., on mod reload).
        /// </summary>
        public static void ClearCache()
        {
            lock (_cacheLock)
            {
                _cachedBundle = null;
            }
        }

        /// <summary>
        /// Instantiates the complete 60m Project 705 Alfa-Class Submarine hierarchy and colliders
        /// under <paramref name="parent"/>. Caches binary mesh data so repeated spawns take milliseconds.
        /// </summary>
        public static LoadedHierarchy InstantiateModelHierarchy(Transform parent, string assetRootDir)
        {
            var sw = Stopwatch.StartNew();
            var bundle = LoadOrGetCachedBundle(assetRootDir);

            var namedNodes = new Dictionary<string, Transform>(bundle.Nodes.Length + 16, StringComparer.Ordinal);
            var rendererMatNames = new Dictionary<Renderer, string[]>(bundle.MeshCount);
            var nodeTransforms = new Transform[bundle.Nodes.Length];


            GameObject modelRoot = null;

            for (int i = 0; i < bundle.Nodes.Length; i++)
            {
                var def = bundle.Nodes[i];
                var go = new GameObject(def.Name);
                Transform tf = go.transform;

                Transform parentTf = (def.ParentIndex >= 0 && def.ParentIndex < i)
                    ? nodeTransforms[def.ParentIndex]
                    : parent;

                tf.SetParent(parentTf, false);
                tf.localPosition = def.LocalPosition;
                tf.localRotation = Quaternion.identity;
                tf.localScale = Vector3.one;

                nodeTransforms[i] = tf;
                namedNodes[def.Name] = tf;

                if (i == 0 || string.Equals(def.Name, "Alfa_Submarine_Root", StringComparison.Ordinal))
                {
                    modelRoot = go;
                }

                if (def.NodeType == 1 && def.Mesh != null)
                {
                    if (string.Equals(def.Name, "Exterior_Collider", StringComparison.OrdinalIgnoreCase))
                    {
                        // Bind the physical shell after all six moving pump-jet pivots exist.
                        continue;
                    }

                    var mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = def.Mesh;

                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = new Material[def.MaterialNames.Length];

                    // Decals, hairline AR dome seams & transparent glass/holograms should not cast opaque shadow blocks
                    if (def.Name.StartsWith("Decal_", StringComparison.OrdinalIgnoreCase) ||
                        def.Name.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (def.Name.IndexOf("Holo", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         def.Name.IndexOf("Console", StringComparison.OrdinalIgnoreCase) < 0 &&
                         def.Name.IndexOf("Pedestal", StringComparison.OrdinalIgnoreCase) < 0) ||
                        string.Equals(def.Name, "AR_Dome_Micro_Bezels", StringComparison.OrdinalIgnoreCase))
                    {
                        mr.shadowCastingMode = ShadowCastingMode.Off;
                    }

                    rendererMatNames[mr] = def.MaterialNames;
                }
            }

            if (modelRoot == null)
            {
                modelRoot = nodeTransforms.Length > 0 ? nodeTransforms[0].gameObject : new GameObject("Alfa_Submarine_Root");
                if (modelRoot.transform.parent != parent)
                {
                    modelRoot.transform.SetParent(parent, false);
                }
            }

            Collider[] exteriorColliders = AlfaExteriorHull.Attach(namedNodes);

            // Build hollow primitive walkable interior colliders & dry interior trigger volume
            var walkColliders = BuildWalkableInteriorColliders(parent, out Collider dryTrigger);

            sw.Stop();
            float totalSec = (float)sw.Elapsed.TotalSeconds + (bundle.ParseSeconds > 0f && sw.Elapsed.TotalSeconds < bundle.ParseSeconds ? 0f : 0f);
            float reportedSec = Mathf.Max((float)sw.Elapsed.TotalSeconds, bundle.ParseSeconds);

            Plugin.Log?.LogInfo(
                $"[AlfaAssetLoader] Instantiated {bundle.MeshCount} meshes, {bundle.Nodes.Length} nodes, " +
                $"{walkColliders.Length} walkable interior colliders in {sw.Elapsed.TotalMilliseconds:F1} ms " +
                $"(bundle parse: {bundle.ParseSeconds * 1000f:F1} ms).");

            return new LoadedHierarchy
            {
                ModelRoot = modelRoot,
                NamedNodes = namedNodes,
                RendererMaterialNames = rendererMatNames,
                ExteriorCollider = exteriorColliders[0],
                ExteriorColliders = exteriorColliders,
                InteriorWalkColliders = walkColliders,
                InteriorDryTrigger = dryTrigger,
                MeshCount = bundle.MeshCount,
                LoadSeconds = reportedSec
            };
        }

        private static CachedBundle LoadOrGetCachedBundle(string assetRootDir)
        {
            lock (_cacheLock)
            {
                if (_cachedBundle != null && _cachedBundle.Nodes != null && _cachedBundle.Nodes.Length > 0)
                {
                    // Verify Unity hasn't destroyed cached meshes on scene unload
                    bool intact = true;
                    for (int i = 0; i < _cachedBundle.Nodes.Length; i++)
                    {
                        if (_cachedBundle.Nodes[i].NodeType == 1 && _cachedBundle.Nodes[i].Mesh == null)
                        {
                            intact = false;
                            break;
                        }
                    }
                    if (intact)
                    {
                        return _cachedBundle;
                    }
                }

                string binPath = Path.Combine(assetRootDir, "AlfaSubAssets.bin");
                if (!File.Exists(binPath))
                {
                    throw new FileNotFoundException($"[AlfaAssetLoader] Runtime binary asset bundle not found: {binPath}", binPath);
                }

                var sw = Stopwatch.StartNew();
                byte[] raw = File.ReadAllBytes(binPath);

                using (var ms = new MemoryStream(raw, writable: false))
                using (var br = new BinaryReader(ms, Encoding.UTF8))
                {
                    byte[] magic = br.ReadBytes(4);
                    if (magic.Length != 4 || magic[0] != 'A' || magic[1] != 'L' || magic[2] != 'F' || magic[3] != 'A')
                    {
                        throw new InvalidDataException($"[AlfaAssetLoader] Invalid binary magic header in {binPath}");
                    }

                    uint version = br.ReadUInt32();
                    if (version != ExpectedVersion)
                    {
                        throw new InvalidDataException($"[AlfaAssetLoader] Unsupported AlfaSubAssets.bin version {version} (expected {ExpectedVersion})");
                    }

                    uint matCount = br.ReadUInt32();
                    uint nodeCount = br.ReadUInt32();

                    string[] matTable = new string[matCount];
                    for (int m = 0; m < matCount; m++)
                    {
                        matTable[m] = ReadUtf8String(br);
                    }

                    var nodes = new CachedNodeDef[nodeCount];
                    int meshCount = 0;

                    for (int n = 0; n < nodeCount; n++)
                    {
                        string name = ReadUtf8String(br);
                        int parentIdx = br.ReadInt32();
                        byte nodeType = br.ReadByte();
                        float lx = br.ReadSingle();
                        float ly = br.ReadSingle();
                        float lz = br.ReadSingle();

                        var def = new CachedNodeDef
                        {
                            Name = name,
                            ParentIndex = parentIdx,
                            NodeType = nodeType,
                            LocalPosition = new Vector3(lx, ly, lz)
                        };

                        if (nodeType == 1)
                        {
                            uint vertCount = br.ReadUInt32();
                            byte indexBits = br.ReadByte();
                            ushort subMeshCount = br.ReadUInt16();

                            var verts = ReadVector3Array(br, (int)vertCount);
                            var normals = ReadVector3Array(br, (int)vertCount);
                            var uvs = ReadVector2Array(br, (int)vertCount);

                            var mesh = new Mesh
                            {
                                name = name,
                                indexFormat = indexBits == 32 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                                hideFlags = HideFlags.DontUnloadUnusedAsset
                            };
                            mesh.vertices = verts;
                            mesh.normals = normals;
                            mesh.uv = uvs;
                            mesh.subMeshCount = subMeshCount;

                            var subMatNames = new string[subMeshCount];
                            for (int s = 0; s < subMeshCount; s++)
                            {
                                int matId = br.ReadInt32();
                                uint idxCount = br.ReadUInt32();
                                subMatNames[s] = (matId >= 0 && matId < matTable.Length)
                                    ? matTable[matId]
                                    : "MAT_Alterra_Hull_White";

                                int[] tris = ReadIndexArray(br, (int)idxCount, indexBits);
                                mesh.SetTriangles(tris, s, calculateBounds: false);
                            }

                            mesh.RecalculateBounds();
                            if (vertCount > 0 && !string.Equals(name, "Exterior_Collider", StringComparison.OrdinalIgnoreCase))
                            {
                                mesh.RecalculateTangents();
                            }

                            def.Mesh = mesh;
                            def.MaterialNames = subMatNames;
                            meshCount++;
                        }

                        nodes[n] = def;
                    }

                    sw.Stop();
                    _cachedBundle = new CachedBundle
                    {
                        MaterialTable = matTable,
                        Nodes = nodes,
                        MeshCount = meshCount,
                        ParseSeconds = (float)sw.Elapsed.TotalSeconds
                    };

                    Plugin.Log?.LogInfo(
                        $"[AlfaAssetLoader] Parsed {binPath} ({raw.Length / (1024f * 1024f):F2} MB): " +
                        $"{meshCount} meshes, {nodeCount} nodes, {matCount} materials in {sw.Elapsed.TotalMilliseconds:F1} ms.");

                    return _cachedBundle;
                }
            }
        }

        private static string ReadUtf8String(BinaryReader br)
        {
            ushort len = br.ReadUInt16();
            if (len == 0) return string.Empty;
            byte[] bytes = br.ReadBytes(len);
            return Encoding.UTF8.GetString(bytes);
        }

        private static Vector3[] ReadVector3Array(BinaryReader br, int count)
        {
            if (count <= 0) return Array.Empty<Vector3>();
            int byteLen = count * 12;
            byte[] buf = br.ReadBytes(byteLen);
            float[] floats = new float[count * 3];
            Buffer.BlockCopy(buf, 0, floats, 0, byteLen);
            var arr = new Vector3[count];
            for (int i = 0, j = 0; i < count; i++, j += 3)
            {
                arr[i] = new Vector3(floats[j], floats[j + 1], floats[j + 2]);
            }
            return arr;
        }

        private static Vector2[] ReadVector2Array(BinaryReader br, int count)
        {
            if (count <= 0) return Array.Empty<Vector2>();
            int byteLen = count * 8;
            byte[] buf = br.ReadBytes(byteLen);
            float[] floats = new float[count * 2];
            Buffer.BlockCopy(buf, 0, floats, 0, byteLen);
            var arr = new Vector2[count];
            for (int i = 0, j = 0; i < count; i++, j += 2)
            {
                arr[i] = new Vector2(floats[j], floats[j + 1]);
            }
            return arr;
        }

        private static int[] ReadIndexArray(BinaryReader br, int count, byte indexBits)
        {
            if (count <= 0) return Array.Empty<int>();
            var arr = new int[count];
            if (indexBits == 16)
            {
                int byteLen = count * 2;
                byte[] buf = br.ReadBytes(byteLen);
                ushort[] u16 = new ushort[count];
                Buffer.BlockCopy(buf, 0, u16, 0, byteLen);
                for (int i = 0; i < count; i++)
                {
                    arr[i] = u16[i];
                }
            }
            else
            {
                int byteLen = count * 4;
                byte[] buf = br.ReadBytes(byteLen);
                uint[] u32 = new uint[count];
                Buffer.BlockCopy(buf, 0, u32, 0, byteLen);
                for (int i = 0; i < count; i++)
                {
                    arr[i] = (int)u32[i];
                }
            }
            return arr;
        }

        /// <summary>
        /// Builds crisp invisible primitive BoxColliders for all walkable decks, catwalks, and
        /// hollow perimeter walls (compatible with non-kinematic Rigidbody!), leaving clean
        /// openings for the 4 ladder wells, Forward Airlock (Z=+22), Logistics Chute (Z=-11.25),
        /// and Prawn Drop Bay (Z=-23).
        /// </summary>
        private static Collider[] BuildWalkableInteriorColliders(Transform rootParent, out Collider dryTrigger)
        {
            var colRoot = new GameObject("Alfa_InteriorColliders");
            colRoot.transform.SetParent(rootParent, false);
            colRoot.layer = 0; // Default layer for crisp player walking & Habitat Builder raycasts

            var list = new List<Collider>(36);

            void AddBox(string name, Vector3 center, Vector3 size, int layer = 0)
            {
                var go = new GameObject(name);
                go.transform.SetParent(colRoot.transform, false);
                go.transform.localPosition = center;
                go.layer = layer;
                var box = go.AddComponent<BoxCollider>();
                box.center = Vector3.zero;
                box.size = size;
                list.Add(box);
            }

            void AddRotatedWallOrRamp(string name, Vector3 center, Vector3 size, Vector3 localEuler, int layer = 0)
            {
                var go = new GameObject(name);
                go.transform.SetParent(colRoot.transform, false);
                go.transform.localPosition = center;
                go.transform.localRotation = Quaternion.Euler(localEuler);
                go.layer = layer;
                var box = go.AddComponent<BoxCollider>();
                box.center = Vector3.zero;
                box.size = size;
                list.Add(box);
            }

            // =========================================================================
            // 1. LOWER DECK FLOOR (Y = -2.50m, top surface = -2.44m, thickness = 0.12m)
            //    COLLIDER SIMPLIFICATION: Merged Hemisphere + MainAndGlass into 1 continuous seamless plate
            //    (Z = -10.65 .. +25.95) + compact flush airlock hatch pad (Z = +21.10 .. +22.90) -> 0 seams!
            // =========================================================================
            AddBox("Walk_LowerDeck_AirlockCover", new Vector3(0f, -2.48f, 22.00f), new Vector3(2.40f, 0.14f, 1.85f));
            AddBox("Walk_LowerDeck_MainAndGlass", new Vector3(0f, -2.50f, 7.65f), new Vector3(6.80f, 0.12f, 36.60f));

            // Flanking strips around Vertical Logistics Chute (X_b = 40.55..42.15 -> Z = -10.55..-12.15, hole X=[-0.64..+0.64])
            // Connects seamlessly through BOTH cleared Port & Stbd Bulkhead_X42 doorways into Reactor Lower Deck!
            AddBox("Walk_LowerDeck_ChuteSide_L", new Vector3(-2.12f, -2.50f, -11.35f), new Vector3(3.00f, 0.12f, 1.85f));
            AddBox("Walk_LowerDeck_ChuteSide_R", new Vector3(+2.12f, -2.50f, -11.35f), new Vector3(3.00f, 0.12f, 1.85f));

            // =========================================================================
            // 2. UPPER DECK FLOOR (Y = 0.00m, top surface = +0.06m, terminates at X_b=8.0 -> Z=+22.0)
            //    P0-BOARD-04 + GI3-33 + COLLIDER SIMPLIFICATION:
            //      - +30mm X-overlap on CenterSpine (sx=2.06 -> X=[-1.03..+1.03]) eliminates zero-thickness raycast seams
            //        at |X|=1.00m while keeping all 4 circular ladder shafts 100% open!
            //      - Merged Stbd_AftTip into AftChute_L!
            // =========================================================================
            // Center unbroken spine (X = -1.03 .. +1.03, Z = -10.60 .. +21.38) + USER-FIX-106 Bridge Pilot Gangway (Z = +21.36 .. +21.785)
            AddBox("Walk_UpperDeck_CenterSpine", new Vector3(0f, 0.00f, 5.39f), new Vector3(2.06f, 0.12f, 31.98f));
            AddBox("Walk_Bridge_PilotGangway",   new Vector3(0f, 0.00f, 21.5725f), new Vector3(1.36f, 0.12f, 0.425f));

            // Port Flank (X = +1.00 .. +3.75) segmented cleanly around Ladder 1 (Z=18.33..19.23) & Ladder 3 (Z=6.77..7.67)
            AddBox("Walk_UpperDeck_Port_Fwd",    new Vector3(+2.375f, 0.00f, +20.62f),  new Vector3(2.75f, 0.12f,  2.81f));
            AddBox("Walk_UpperDeck_Port_L1Out",  new Vector3(+2.975f, 0.00f, +18.78f),  new Vector3(1.55f, 0.12f,  0.94f));
            AddBox("Walk_UpperDeck_Port_L1In",   new Vector3(+1.15f,  0.00f, +18.78f),  new Vector3(0.32f, 0.12f,  0.94f));
            AddBox("Walk_UpperDeck_Port_Mid1",   new Vector3(+2.375f, 0.00f, +13.00f),  new Vector3(2.75f, 0.12f, 10.70f));
            AddBox("Walk_UpperDeck_Port_L3Out",  new Vector3(+2.825f, 0.00f,  +7.22f),  new Vector3(1.85f, 0.12f,  0.94f));
            AddBox("Walk_UpperDeck_Port_Aft",    new Vector3(+2.375f, 0.00f,  -1.91f),  new Vector3(2.75f, 0.12f, 17.38f));

            // Starboard Flank (X = -3.75 .. -1.00) segmented cleanly around Ladder 2 (Z=16.83..17.73);
            // Ladder 4 removed per user request -> continuous unbroken aft Starboard plate (Z = -10.32 .. +16.85)!
            AddBox("Walk_UpperDeck_Stbd_Fwd",    new Vector3(-2.375f, 0.00f, +19.87f),   new Vector3(2.75f, 0.12f,  4.32f));
            AddBox("Walk_UpperDeck_Stbd_L2Out",  new Vector3(-2.925f, 0.00f, +17.28f),   new Vector3(1.65f, 0.12f,  0.94f));
            AddBox("Walk_UpperDeck_Stbd_L2In",   new Vector3(-1.10f,  0.00f, +17.28f),   new Vector3(0.22f, 0.12f,  0.94f));
            AddBox("Walk_UpperDeck_Stbd_Mid",    new Vector3(-2.375f, 0.00f,  +3.265f),  new Vector3(2.75f, 0.12f, 27.17f));

            // Aft Upper Hall around Logistics Chute (merged Stbd_AftTip into AftChute_L: Z = -12.18..-10.28 -> 0 gaps!)
            AddBox("Walk_UpperDeck_AftChute_L", new Vector3(-2.20f, 0.00f, -11.23f), new Vector3(3.15f, 0.12f, 1.90f));
            AddBox("Walk_UpperDeck_AftChute_R", new Vector3(+2.20f, 0.00f, -11.35f), new Vector3(3.15f, 0.12f, 1.66f));

            // [A2-08] Upper Deck Ladder Shaft Anti-Fall Guard Caps over L1, L2, L3 circular wells:
            // Named with "Walk_UpperDeck" prefix so LadderAirlockSystem.SetDeckPassThrough automatically passes the climbing
            // player cleanly through them, while walking laterally past bulkhead doorways 100% prevents 2.5m shaft drops!
            AddBox("Walk_UpperDeck_LadderGuardCap_1", new Vector3(+1.75f, 0.00f, +18.78f), new Vector3(0.96f, 0.12f, 0.96f));
            AddBox("Walk_UpperDeck_LadderGuardCap_2", new Vector3(-1.65f, 0.00f, +17.28f), new Vector3(0.96f, 0.12f, 0.96f));
            AddBox("Walk_UpperDeck_LadderGuardCap_3", new Vector3(+1.45f, 0.00f, +7.22f),  new Vector3(0.96f, 0.12f, 0.96f));

            // =========================================================================
            // 3. NUCLEAR REACTOR CATWALK, HELICAL ARC STAIR RAMPS & UNIFIED -1.26m C-09 AIRLOCK VESTIBULE
            //    NEXT-14 + NEXT-15 + NEXT-20:
            //      - Tightened Walk_Reactor_LowerDeck + hull-conforming Contain_ReactorBilge_* & Contain_ReactorUnderStair_*
            //        eliminating curved lower hull wall & under-stair clipping!
            //      - Retracted reactor pedestal skirt (R=1.56m) + widened 7-segment Lower Helical Arc Stair Ramps
            //        (R_mid = 2.25m, sx = 1.28m -> R = [1.61..2.89m]) stepping seamlessly onto extended C-09 platform!
            // =========================================================================
            AddBox("Walk_Reactor_LowerDeck", new Vector3(0f, -2.50f, -15.55f), new Vector3(6.30f, 0.14f, 7.10f));
            AddBox("Walk_Reactor_Catwalk_L", new Vector3(-3.26f, 0.00f, -14.70f), new Vector3(1.18f, 0.12f, 5.00f));
            AddBox("Walk_Reactor_Catwalk_R", new Vector3(+3.26f, 0.00f, -14.70f), new Vector3(1.18f, 0.12f, 5.00f));
            AddBox("Walk_Reactor_EntryBridge", new Vector3(0.00f, 0.00f, -12.555f), new Vector3(6.80f, 0.12f, 1.39f));

            // USER-FIX-107: Overlapping 7-sector-per-side annular Upper Catwalk floor plates (R = [2.66 .. 3.78m], theta = 67.5..157.5 deg)
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_1", new Vector3(-2.9749f, 0.0000f, -16.8822f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +157.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_2", new Vector3(-3.1925f, 0.0000f, -16.0703f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +172.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_3", new Vector3(-3.1925f, 0.0000f, -15.2297f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +187.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_4", new Vector3(-2.9749f, 0.0000f, -14.4178f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +202.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_5", new Vector3(-2.5546f, 0.0000f, -13.6898f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +217.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_6", new Vector3(-1.9602f, 0.0000f, -13.0954f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +232.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_L_7", new Vector3(-1.2322f, 0.0000f, -12.6751f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, +247.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_1", new Vector3(+2.9749f, 0.0000f, -16.8822f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -157.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_2", new Vector3(+3.1925f, 0.0000f, -16.0703f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -172.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_3", new Vector3(+3.1925f, 0.0000f, -15.2297f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -187.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_4", new Vector3(+2.9749f, 0.0000f, -14.4178f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -202.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_5", new Vector3(+2.5546f, 0.0000f, -13.6898f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -217.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_6", new Vector3(+1.9602f, 0.0000f, -13.0954f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -232.50f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_UpperArc_R_7", new Vector3(+1.2322f, 0.0000f, -12.6751f), new Vector3(1.120f, 0.120f, 0.980f), new Vector3(0.00f, -247.50f, 0.00f));

            // Widened Upper Helical Stair Ramps (R_mid = 3.22m, sx = 1.12m -> R = [2.66 .. 3.78m] flush to wall!)
            AddRotatedWallOrRamp("Walk_Reactor_CatwalkEnd_L", new Vector3(-2.8690f,  0.0000f, -17.1100f), new Vector3(1.120f, 0.120f, 0.5400f), new Vector3( 0.00f, +153.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_CatwalkEnd_R", new Vector3(+2.8690f,  0.0000f, -17.1100f), new Vector3(1.120f, 0.120f, 0.5400f), new Vector3( 0.00f, -153.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_L_1", new Vector3(-2.6380f, -0.1995f, -17.4970f), new Vector3(1.120f, 0.120f, 0.5600f), new Vector3(+36.54f, +145.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_L_2", new Vector3(-2.4110f, -0.4652f, -17.7770f), new Vector3(1.120f, 0.120f, 0.7250f), new Vector3(+36.54f, +138.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_L_3", new Vector3(-2.0920f, -0.7982f, -18.0930f), new Vector3(1.120f, 0.120f, 0.7250f), new Vector3(+36.54f, +130.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_L_4", new Vector3(-1.7320f, -1.1332f, -18.3610f), new Vector3(1.120f, 0.120f, 0.7250f), new Vector3(+36.54f, +122.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_R_1", new Vector3(+2.6380f, -0.1995f, -17.4970f), new Vector3(1.120f, 0.120f, 0.5600f), new Vector3(+36.54f, -145.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_R_2", new Vector3(+2.4110f, -0.4652f, -17.7770f), new Vector3(1.120f, 0.120f, 0.7250f), new Vector3(+36.54f, -138.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_R_3", new Vector3(+2.0920f, -0.7982f, -18.0930f), new Vector3(1.120f, 0.120f, 0.7250f), new Vector3(+36.54f, -130.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_SideRamp_R_4", new Vector3(+1.7320f, -1.1332f, -18.3610f), new Vector3(1.120f, 0.120f, 0.7250f), new Vector3(+36.54f, -122.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_Apron_L",      new Vector3(-1.2950f, -1.3200f, -18.5750f), new Vector3(1.120f, 0.120f, 0.6400f), new Vector3( 0.00f, +113.73f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_Apron_R",      new Vector3(+1.2950f, -1.3200f, -18.5750f), new Vector3(1.120f, 0.120f, 0.6400f), new Vector3( 0.00f, -113.73f, 0.00f));

            // NEXT-15: Widened 7-segment Lower Helical Arc Stair Ramps (R_mid = 2.26m, sx = 1.260m -> R = [1.63..2.89m],
            // theta = 70.5 -> 21.5 deg, ascending Y_top = -2.435 -> -1.260m with gentle 0.168m sub-step delta!)
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_1", new Vector3(-2.0803f, -2.4040f, -16.5331f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +157.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_2", new Vector3(-1.9572f, -2.2362f, -16.7800f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +150.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_3", new Vector3(-1.8049f, -2.0683f, -17.0101f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +143.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_4", new Vector3(-1.6257f, -1.9005f, -17.2199f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +136.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_5", new Vector3(-1.4223f, -1.7326f, -17.4063f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +129.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_6", new Vector3(-1.1976f, -1.5647f, -17.5666f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +122.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_L_7", new Vector3(-0.9551f, -1.3969f, -17.6982f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, +115.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_1", new Vector3(+2.0803f, -2.4040f, -16.5331f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -157.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_2", new Vector3(+1.9572f, -2.2362f, -16.7800f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -150.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_3", new Vector3(+1.8049f, -2.0683f, -17.0101f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -143.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_4", new Vector3(+1.6257f, -1.9005f, -17.2199f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -136.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_5", new Vector3(+1.4223f, -1.7326f, -17.4063f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -129.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_6", new Vector3(+1.1976f, -1.5647f, -17.5666f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -122.00f, 0.00f));
            AddRotatedWallOrRamp("Walk_Reactor_LowerRamp_R_7", new Vector3(+0.9551f, -1.3969f, -17.6982f), new Vector3(1.260f, 0.120f, 0.5950f), new Vector3(-28.04f, -115.00f, 0.00f));

            // [A2-04] Outer curved anti-fall guardrails along R ≈ 3.02m of Lower Helical Stairs (sx = 0.08m, sy = 0.88m, sloped)
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_L_1", new Vector3(-2.7825f, -2.0141f, -16.8239f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, +157.12f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_L_2", new Vector3(-2.6252f, -1.8522f, -17.1429f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, +150.38f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_L_3", new Vector3(-2.4316f, -1.6903f, -17.4411f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, +143.62f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_L_4", new Vector3(-2.2042f, -1.5285f, -17.7144f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, +136.88f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_R_1", new Vector3(+2.7825f, -2.0141f, -16.8239f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, -157.12f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_R_2", new Vector3(+2.6252f, -1.8522f, -17.1429f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, -150.38f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_R_3", new Vector3(+2.4316f, -1.6903f, -17.4411f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, -143.62f, 0.00f));
            AddRotatedWallOrRamp("Solid_ReactorLowerRail_R_4", new Vector3(+2.2042f, -1.5285f, -17.7144f), new Vector3(0.080f, 0.880f, 0.4709f), new Vector3(-24.46f, -136.88f, 0.00f));

            // Unified flush Y_top = -1.26m depressed center corridor + C-09 platform extended forward to Z_u = -17.24m for widened lower stairs!
            // Keep the approach narrow until the two sloping flights reach deck height.
            // A full-width rectangular lip intersects a climbing capsule at ~34 degrees.
            AddBox("Walk_Reactor_To_Prawn_Tunnel", new Vector3(0f, -1.32f, -19.69f), new Vector3(2.32f, 0.12f, 3.10f));
            AddBox("Walk_Reactor_LandingNose", new Vector3(0f, -1.32f, -17.72f), new Vector3(1.22f, 0.12f, 0.96f));
            AddBox("Walk_Reactor_LandingJoin", new Vector3(0f, -1.32f, -17.965f), new Vector3(1.58f, 0.12f, 0.43f));
            AddBox("Walk_Reactor_LandingFlare", new Vector3(0f, -1.32f, -18.095f), new Vector3(1.88f, 0.12f, 0.17f));
            AddBox("Solid_Vestibule_Wall_L", new Vector3(-1.40f, +0.20f, -19.52f), new Vector3(0.68f, 2.90f, 1.24f));
            AddBox("Solid_Vestibule_Wall_R", new Vector3(+1.40f, +0.20f, -19.52f), new Vector3(0.68f, 2.90f, 1.24f));
            AddBox("Solid_Vestibule_Roof",   new Vector3(0.00f, +1.72f, -19.52f), new Vector3(3.60f, 0.28f, 1.46f));

            // =========================================================================
            // 4. PRAWN SPHERICAL DOCKING BAY ANNULAR CATWALK (Flush Y_top = -1.26m matching C-09 1:1!)
            //    NEXT-20: Extended Walk_PrawnBay_Catwalk_Fwd forward to Z = -20.88 (sz = 1.64 -> Z=[-21.70..-20.06])
            //    meeting the recessed Z = -20.08m C-09 Aft Double Door with 0.0mm seam!
            // =========================================================================
            AddBox("Walk_PrawnBay_Catwalk_Fwd", new Vector3(0f, -1.32f, -20.88f), new Vector3(5.40f, 0.12f, 1.64f));
            AddBox("Walk_PrawnBay_Catwalk_Aft", new Vector3(0f, -1.32f, -25.10f), new Vector3(5.40f, 0.12f, 1.40f));
            AddBox("Walk_PrawnBay_Catwalk_L", new Vector3(-2.12f, -1.32f, -23.00f), new Vector3(1.66f, 0.12f, 5.40f));
            AddBox("Walk_PrawnBay_Catwalk_R", new Vector3(+2.12f, -1.32f, -23.00f), new Vector3(1.66f, 0.12f, 5.40f));

            // =========================================================================
            // 5. #184-2 COMPLETE NON-CLIPPING INTERIOR OBSTACLE & BULKHEAD COLLIDERS
            // =========================================================================
            // Bulkhead_X12 (Z=+18.0) solid flanks leaving open center doorway (|X| < 1.15) on Upper & Lower decks
            AddBox("Solid_Bulkhead_X12_Flank_L", new Vector3(-2.45f, 0.0f, 18.00f), new Vector3(2.60f, 6.40f, 0.22f));
            AddBox("Solid_Bulkhead_X12_Flank_R", new Vector3(+2.45f, 0.0f, 18.00f), new Vector3(2.60f, 6.40f, 0.22f));
            // Bulkhead_X22 (Z=+8.0) solid flanks leaving open center doorway (|X| < 1.15) on Upper & Lower decks
            AddBox("Solid_Bulkhead_X22_Flank_L", new Vector3(-2.45f, 0.0f, 8.00f), new Vector3(2.60f, 6.40f, 0.22f));
            AddBox("Solid_Bulkhead_X22_Flank_R", new Vector3(+2.45f, 0.0f, 8.00f), new Vector3(2.60f, 6.40f, 0.22f));
            // Bulkhead_X42 (Z=-12.0) center pillar (|X| < 0.92) + outer piers (|X| > 2.65) leaving Port & Stbd doorways (|X|=1.0..2.6) WIDE OPEN!
            AddBox("Solid_Bulkhead_X42_CenterPillar", new Vector3(0.00f, 0.0f, -12.00f), new Vector3(1.80f, 6.40f, 0.24f));
            AddBox("Solid_Bulkhead_X42_OuterPier_L", new Vector3(-3.22f, 0.0f, -12.00f), new Vector3(1.12f, 6.40f, 0.24f));
            AddBox("Solid_Bulkhead_X42_OuterPier_R", new Vector3(+3.22f, 0.0f, -12.00f), new Vector3(1.12f, 6.40f, 0.24f));
            // Bulkhead_X50 (Reactor Aft Z=-19.22 & Prawn Bay Fwd recessed to Z=-20.06 for NEXT-20!) solid flanks sealing 100% of the blind wedge outside C-09!
            AddBox("Solid_Reactor_AftBulkhead_L", new Vector3(-2.65f, 0.0f, -19.22f), new Vector3(2.74f, 6.40f, 0.28f));
            AddBox("Solid_Reactor_AftBulkhead_R", new Vector3(+2.65f, 0.0f, -19.22f), new Vector3(2.74f, 6.40f, 0.28f));
            AddBox("Solid_PrawnBay_FwdBulkhead_L", new Vector3(-2.35f, 0.0f, -20.06f), new Vector3(2.34f, 5.80f, 0.24f));
            AddBox("Solid_PrawnBay_FwdBulkhead_R", new Vector3(+2.35f, 0.0f, -20.06f), new Vector3(2.34f, 5.80f, 0.24f));

            // 30 Super-Deep Warehouse 3-Tier Hull-Flush Locker Banks (15 Port + 15 Stbd, Z = -10.04 .. +6.72m; inner aisle face at |X|=1.66m!)
            AddBox("Solid_Lockers_Bank_Port", new Vector3(+2.68f, -1.30f, -1.66f), new Vector3(2.04f, 2.25f, 16.76f));
            AddBox("Solid_Lockers_Bank_Stbd", new Vector3(-2.68f, -1.30f, -1.66f), new Vector3(2.04f, 2.25f, 16.76f));

            // Vertical Transparent Glass Logistics Chute Shaft (X_b=40.6..41.9 -> Z=-10.6..-11.9, |X|<=0.64)
            AddBox("Solid_LogisticsChute_Shaft", new Vector3(0f, 0.0f, -11.25f), new Vector3(1.28f, 7.60f, 1.28f));

            // Twin 2x8 Revolver Torpedo Drums & Tubes (P1-02: inner face tightened |X|=1.48 -> 1.12m matching drum geometry!)
            AddBox("Solid_TorpedoBank_Port", new Vector3(+2.24f, -1.30f, 12.75f), new Vector3(2.24f, 2.15f, 7.80f));
            AddBox("Solid_TorpedoBank_Stbd", new Vector3(-2.24f, -1.30f, 12.75f), new Vector3(2.24f, 2.15f, 7.80f));
            // Lower Bridge Bow Torpedo Launch Tubes (P0-BOARD-05)
            AddBox("Solid_C11_BowTube_Port", new Vector3(+2.80f, -1.30f, 21.60f), new Vector3(0.92f, 0.92f, 5.60f));
            AddBox("Solid_C11_BowTube_Stbd", new Vector3(-2.80f, -1.30f, 21.60f), new Vector3(0.92f, 0.92f, 5.60f));

            // P0-BOARD-05: C-01 Bridge Dual Pilot Elevator Guide Pillars (X=±1.28, Z=+21.68, full floor-to-ceiling!)
            AddBox("Solid_C01_GuidePillar_Port", new Vector3(+1.28f, 0.00f, 21.68f), new Vector3(0.24f, 4.88f, 0.24f));
            AddBox("Solid_C01_GuidePillar_Stbd", new Vector3(-1.28f, 0.00f, 21.68f), new Vector3(0.24f, 4.88f, 0.24f));

            // USER-FIX-70 & USER-FIX-75 (Scheme A S-02): Rotated 90 deg inward C-03 Desk (+2.82, 19.65) & S-02 Decoy Tower (+2.05, 16.35)
            AddBox("Solid_TacticalConsole", new Vector3(+2.82f, 0.72f, 19.65f), new Vector3(0.72f, 1.32f, 1.28f));
            AddBox("Solid_DecoyLauncher", new Vector3(+2.05f, 1.13f, 16.35f), new Vector3(0.58f, 2.15f, 0.58f));

            // USER-FIX-40: Slimmed C-14 Reactor 3+3 PowerCell & 8-Slot Upgrade Dual Cabinets (|X|<=0.88m -> >=50mm clear of BOTH X=42m doorways!)
            AddBox("Solid_C14_ReactorDualCabinets", new Vector3(0.00f, -1.56f, -12.50f), new Vector3(1.76f, 1.76f, 0.52f));
            // Forward Warehouse Smart Terminal & Prawn Bay Wall Arm Rack (Aft Pedestal & Floor Prawn Pedestals removed per user request!)
            AddBox("Solid_LogisticsTerminal_Fwd", new Vector3(-2.02f, -1.75f, +7.61f), new Vector3(0.56f, 1.38f, 0.40f));
            AddBox("Solid_PrawnArmRack",          new Vector3(+2.66f, +0.15f, -23.00f), new Vector3(0.28f, 1.28f, 1.62f));

            // P0-03: Replace PhysX sphere-inflating CapsuleCollider (which hung -0.53m into Lower Torpedo Bay!) with 4 crossed
            // octagonal BoxColliders strictly above Upper Deck (Y_bottom = +0.06m -> ZERO Torpedo Bay ceiling snag!)
            void AddRotatedBox(string name, Vector3 center, Vector3 size, float yawDeg)
            {
                var go = new GameObject(name);
                go.transform.SetParent(colRoot.transform, false);
                go.transform.localPosition = center;
                go.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
                go.layer = 0;
                var box = go.AddComponent<BoxCollider>();
                box.center = Vector3.zero;
                box.size = size;
                list.Add(box);
            }
            // P0-03 + COLLIDER SIMPLIFICATION: 2 crossed BoxColliders strictly above Upper Deck (Y=+0.06..+0.90m, -50% faces vs 4 boxes,
            // 0.0mm Torpedo Bay ceiling protrusion & +18cm clear of |X|=1.80m Scanner Room aisles!)
            AddBox("Solid_ScannerRoom_Table",   new Vector3(0.00f, +0.48f, 13.00f), new Vector3(1.52f, 0.84f, 2.24f));
            AddBox("Solid_ScannerRoom_Table_B", new Vector3(0.00f, +0.48f, 13.00f), new Vector3(2.24f, 0.84f, 1.52f));

            // NEXT-43: Enlarged Unified Port Wing Pedestal (-2.72, 0.52, +20.75, sz=1.50m matching 4x2 HUD cowl, top Y=0.98 < 1.22 HUD -> 0 click block!) + single-row C-04 pedestals!
            AddBox("Solid_BridgeWing_Port", new Vector3(-2.72f, 0.52f, 20.75f), new Vector3(0.58f, 0.92f, 1.50f));
            AddBox("Solid_HoloPedestal_Stbd", new Vector3(-2.72f, 0.54f, 19.45f), new Vector3(0.74f, 0.96f, 0.74f));
            AddBox("Solid_NoiseRadar_Port", new Vector3(+2.75f, 0.54f, 21.05f), new Vector3(0.74f, 0.96f, 0.74f));

            // USER-FIX-106: Bridge Balcony Guard Rails stopping at |X_u|=1.28f + Gangway Return & Side Rails leaving 1.28m center open!
            AddBox("Solid_BridgeBalconyRail_L",   new Vector3(-2.48f, 0.55f, 21.95f), new Vector3(2.40f, 1.00f, 0.14f));
            AddBox("Solid_BridgeBalconyRail_R",   new Vector3(+2.48f, 0.55f, 21.95f), new Vector3(2.40f, 1.00f, 0.14f));
            AddBox("Solid_BridgeGangwayReturn_L", new Vector3(-0.96f, 0.46f, 21.33f), new Vector3(0.56f, 0.80f, 0.10f));
            AddBox("Solid_BridgeGangwayReturn_R", new Vector3(+0.96f, 0.46f, 21.33f), new Vector3(0.56f, 0.80f, 0.10f));
            AddBox("Solid_BridgeGangwayRail_L",   new Vector3(-0.68f, 0.46f, 21.56f), new Vector3(0.08f, 0.80f, 0.45f));
            AddBox("Solid_BridgeGangwayRail_R",   new Vector3(+0.68f, 0.46f, 21.56f), new Vector3(0.08f, 0.80f, 0.45f));

            // NEXT-15: Retracted Nuclear Reactor Containment Core (Z=-15.65, R=1.56m freeing wide R=1.66..2.82m Lower Helical Stairs!)
            var rxGo = new GameObject("Solid_ReactorCore_Containment");
            rxGo.transform.SetParent(colRoot.transform, false);
            rxGo.transform.localPosition = new Vector3(0f, -0.30f, -15.65f);
            rxGo.layer = 0;
            var rxCap = rxGo.AddComponent<CapsuleCollider>();
            rxCap.direction = 1; // Y-axis
            rxCap.radius = 1.56f;
            rxCap.height = 5.60f;
            list.Add(rxCap);

            // USER-FIX-108: Shifted tangential Reactor Pit Balustrade rail boxes inward from R=2.74m to R=2.65m
            // with rk=3,5 aligned along the widened R=2.685m inner helical stair handrail (>0.96m clear stair corridor!).
            for (int rk = 0; rk < 8; rk++)
            {
                float angDeg = rk * 45f; // 0 = +Z (fwd), 180 = -Z (aft stairs)
                if (rk == 4) continue;   // leave aft stair entrance cleanly open!
                if (rk == 3)
                {
                    // Strictly horizontal Upper Deck rim rail (R=2.51m, Y_min=+0.12m > +0.06m floor): 0 TopStair pinch & 0 overhead stair snag!
                    AddRotatedWallOrRamp("Solid_ReactorPitRail_3", new Vector3(+2.0500f, +0.5400f, -17.0800f), new Vector3(0.060f, 0.840f, 0.8600f), new Vector3(0.00f, -125.00f, 0.00f));
                    continue;
                }
                if (rk == 5)
                {
                    AddRotatedWallOrRamp("Solid_ReactorPitRail_5", new Vector3(-2.0500f, +0.5400f, -17.0800f), new Vector3(0.060f, 0.840f, 0.8600f), new Vector3(0.00f, +125.00f, 0.00f));
                    continue;
                }
                float rad = angDeg * Mathf.Deg2Rad;
                float rx = Mathf.Sin(rad) * 2.65f;
                float rz = (rk == 0) ? -13.00f : (-15.65f + Mathf.Cos(rad) * 2.65f);
                float segLen = (rk == 0) ? 1.28f : 1.40f;
                AddRotatedBox($"Solid_ReactorPitRail_{rk}", new Vector3(rx, +0.52f, rz), new Vector3(segLen, 0.92f, 0.08f), angDeg);
            }

            // [A2-01] Tightened 8 tangential Prawn Bay guardrails from R=1.74m to R=1.58m (sx=1.24m, sz=0.08m)
            // giving >= 0.96m net catwalk corridor width at Z=-20.42..-21.42 so player capsule (r=0.26m) circles with 0 snags!
            string[] prawnRailNames =
            {
                "Solid_PrawnRail_Fwd", "Solid_PrawnRail_NE", "Solid_PrawnRail_R", "Solid_PrawnRail_SE",
                "Solid_PrawnRail_Aft", "Solid_PrawnRail_SW", "Solid_PrawnRail_L", "Solid_PrawnRail_NW",
            };
            for (int pk = 0; pk < 8; pk++)
            {
                if (pk == 4) continue; // Ladder opening in the aft balustrade.
                float angDeg = pk * 45f;
                float rad = angDeg * Mathf.Deg2Rad;
                float px = Mathf.Sin(rad) * 1.58f;
                float pz = -23.00f + Mathf.Cos(rad) * 1.58f;
                AddRotatedBox(prawnRailNames[pk], new Vector3(px, -0.76f, pz), new Vector3(1.24f, 0.98f, 0.08f), angDeg);
            }

            AddBox("Solid_PrawnRail_Aft_L", new Vector3(-0.54f, -0.76f, -24.58f), new Vector3(0.16f, 0.98f, 0.08f));
            AddBox("Solid_PrawnRail_Aft_R", new Vector3(+0.54f, -0.76f, -24.58f), new Vector3(0.16f, 0.98f, 0.08f));

            // =========================================================================
            // 6. WATERTIGHT TAPER-CONFORMING INTERIOR CONTAINMENT SHELL
            //    - Cylindrical midbody walls/keel strictly stop at Z = -19.30m (NEVER extending outside the tapered stern pump-jets!)
            //    - Octagonal R=2.70m Prawn Spherical Bay perimeter walls + corner bevels keep 100% of walkable space inside the R=2.90m sphere!
            // =========================================================================
            AddBox("Contain_Wall_Left", new Vector3(-3.86f, 0.0f, 3.30f), new Vector3(0.22f, 6.80f, 45.20f));
            AddBox("Contain_Wall_Right", new Vector3(+3.86f, 0.0f, 3.30f), new Vector3(0.22f, 6.80f, 45.20f));
            AddRotatedBox("Contain_BowCheek_L", new Vector3(-3.18f, 0.0f, 24.30f), new Vector3(2.60f, 6.20f, 0.24f), -62f);
            AddRotatedBox("Contain_BowCheek_R", new Vector3(+3.18f, 0.0f, 24.30f), new Vector3(2.60f, 6.20f, 0.24f), +62f);

            // NEXT-14: Hull-conforming Reactor Lower-Deck bilge chines & under-stair pocket seals (prevents walking through curved lower hull or under upper helical stairs!)
            AddRotatedWallOrRamp("Contain_ReactorBilge_L",      new Vector3(-3.52f, -1.48f, -15.57f), new Vector3(0.16f, 2.24f, 7.26f), new Vector3(0f, 0f, -12f));
            AddRotatedWallOrRamp("Contain_ReactorBilge_R",      new Vector3(+3.52f, -1.48f, -15.57f), new Vector3(0.16f, 2.24f, 7.26f), new Vector3(0f, 0f, +12f));
            // Keep the pocket sealed down to -2.49 m, with its top below the crossing ramp.
            AddRotatedWallOrRamp("Contain_ReactorUnderStair_L", new Vector3(-2.93f, -1.72f, -18.40f), new Vector3(0.14f, 1.54f, 2.18f), new Vector3(0f, +42f, 0f));
            AddRotatedWallOrRamp("Contain_ReactorUnderStair_R", new Vector3(+2.93f, -1.72f, -18.40f), new Vector3(0.14f, 1.54f, 2.18f), new Vector3(0f, -42f, 0f));

            // Close the outer arc above both flights. These overlapping tangents sit
            // outside the 3.22m ramp centreline and follow the rounded pressure wall.
            for (int side = -1; side <= 1; side += 2)
            {
                for (int segment = 0; segment < 10; segment++)
                {
                    float degrees = 24f + 6f * segment;
                    float theta = degrees * Mathf.Deg2Rad;
                    const float radius = 3.84f;
                    Vector3 normal = new Vector3(side * Mathf.Sin(theta), 0f, -Mathf.Cos(theta));
                    Vector3 center = new Vector3(0f, 0.58f, -15.65f) + radius * normal;
                    float yaw = Mathf.Atan2(normal.x, normal.z) * Mathf.Rad2Deg;
                    AddRotatedWallOrRamp($"Contain_ReactorOuterStair_{side}_{segment}", center,
                        new Vector3(0.45f, 3.28f, 0.12f), new Vector3(0f, yaw, 0f));
                }
            }

            AddBox("Contain_PrawnWall_Left", new Vector3(-2.78f, 0.0f, -23.0f), new Vector3(0.22f, 5.20f, 5.60f));
            AddBox("Contain_PrawnWall_Right", new Vector3(+2.78f, 0.0f, -23.0f), new Vector3(0.22f, 5.20f, 5.60f));
            AddRotatedBox("Contain_PrawnCorner_FL", new Vector3(-2.12f, 0.0f, -20.88f), new Vector3(1.85f, 5.20f, 0.22f), -45f);
            AddRotatedBox("Contain_PrawnCorner_FR", new Vector3(+2.12f, 0.0f, -20.88f), new Vector3(1.85f, 5.20f, 0.22f), +45f);
            AddRotatedBox("Contain_PrawnCorner_AL", new Vector3(-2.12f, 0.0f, -25.12f), new Vector3(1.85f, 5.20f, 0.22f), +45f);
            AddRotatedBox("Contain_PrawnCorner_AR", new Vector3(+2.12f, 0.0f, -25.12f), new Vector3(1.85f, 5.20f, 0.22f), -45f);

            // =========================================================================
            // 5b. [A2-05] PLUMB VERTICAL (0° ROLL) LAYER 0 INTERIOR BUILDABLE WALL COLLIDERS (BuildWall_*)
            //     Pure vertical normal (±1, 0, 0) so Habitat Builder wall lockers, fabricators, chargers,
            //     and modification stations mount 100% upright (0° tilt!), strictly contained inside R_max <= 3.87m
            //     (< 3.89m hull envelope) with >= 50mm capsule clearance on all corridors & Reactor catwalks!
            // =========================================================================
            // Upper Deck vertical waist-to-eye buildable walls (|cx|=3.50, sx=0.08, cy=+0.90, sy=1.24 -> R_max=3.852m)
            AddRotatedWallOrRamp("BuildWall_UpperHall_Stbd", new Vector3(-3.50f, +0.90f, -2.00f),  new Vector3(0.08f, 1.24f, 19.76f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_UpperHall_Port", new Vector3(+3.50f, +0.90f, -2.00f),  new Vector3(0.08f, 1.24f, 19.76f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_Scanner_Stbd",   new Vector3(-3.50f, +0.90f, +13.00f), new Vector3(0.08f, 1.24f, 9.76f),  new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_Scanner_Port",   new Vector3(+3.50f, +0.90f, +13.00f), new Vector3(0.08f, 1.24f, 9.76f),  new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_Bridge_Stbd",    new Vector3(-3.50f, +0.90f, +19.98f), new Vector3(0.08f, 1.24f, 3.72f),  new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_Bridge_Port",    new Vector3(+3.50f, +0.90f, +19.98f), new Vector3(0.08f, 1.24f, 3.72f),  new Vector3(0f, 0f, 0f));
            // Reactor Upper vertical buildable walls (|cx|=3.57 -> inner face 3.53m, +50mm clear of |X|=3.22m r=0.26m capsule; R_max=3.865m)
            AddRotatedWallOrRamp("BuildWall_ReactorUpper_Stbd", new Vector3(-3.57f, +0.78f, -14.55f), new Vector3(0.08f, 1.20f, 4.60f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_ReactorUpper_Port", new Vector3(+3.57f, +0.78f, -14.55f), new Vector3(0.08f, 1.20f, 4.60f), new Vector3(0f, 0f, 0f));
            // Lower Deck vertical buildable walls (|cx|=3.50, sx=0.08, cy=-0.95, sy=1.12 -> R_max=3.849m)
            AddRotatedWallOrRamp("BuildWall_LowerAftChute_Stbd",   new Vector3(-3.50f, -0.95f, -10.98f), new Vector3(0.08f, 1.12f, 1.80f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerAftChute_Port",   new Vector3(+3.50f, -0.95f, -10.98f), new Vector3(0.08f, 1.12f, 1.80f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerMidGap_Stbd",     new Vector3(-3.50f, -0.95f, +7.315f), new Vector3(0.08f, 1.12f, 1.13f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerMidGap_Port",     new Vector3(+3.50f, -0.95f, +7.315f), new Vector3(0.08f, 1.12f, 1.13f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerTorpFwdGap_Stbd", new Vector3(-3.50f, -0.95f, +17.28f), new Vector3(0.08f, 1.12f, 1.20f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerTorpFwdGap_Port", new Vector3(+3.50f, -0.95f, +17.28f), new Vector3(0.08f, 1.12f, 1.20f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerBowUpper_Stbd",   new Vector3(-3.50f, -0.45f, +19.98f), new Vector3(0.08f, 0.72f, 3.72f), new Vector3(0f, 0f, 0f));
            AddRotatedWallOrRamp("BuildWall_LowerBowUpper_Port",   new Vector3(+3.50f, -0.45f, +19.98f), new Vector3(0.08f, 0.72f, 3.72f), new Vector3(0f, 0f, 0f));

            AddBox("Contain_Ceiling", new Vector3(0f, 3.35f, 3.30f), new Vector3(7.80f, 0.24f, 45.20f));
            AddBox("Contain_PrawnCeiling", new Vector3(0f, 2.75f, -23.0f), new Vector3(5.40f, 0.24f, 5.60f));
            AddBox("Contain_KeelFloor", new Vector3(0f, -3.10f, 3.30f), new Vector3(7.40f, 0.24f, 45.20f));
            // Tangent facets follow the screen across its full accessible height.
            const float screenRadius = 3.73f;
            for (int band = -3; band <= 3; band++)
            {
                float elevation = 13f * band;
                float pitch = elevation * Mathf.Deg2Rad;
                for (int sector = -6; sector <= 6; sector++)
                {
                    float yaw = sector * 15f;
                    Quaternion rotation = Quaternion.Euler(-elevation, yaw, 0f);
                    Vector3 center = new Vector3(0f, 0f, 22f) + rotation * Vector3.forward * screenRadius;
                    float width = 2f * screenRadius * Mathf.Cos(pitch) * Mathf.Tan(7.5f * Mathf.Deg2Rad) + 0.07f;
                    AddRotatedWallOrRamp($"Contain_ARScreen_{band}_{sector}", center,
                        new Vector3(width, 0.92f, 0.10f), rotation.eulerAngles);
                }
            }
            AddBox("Contain_BowStop", new Vector3(0f, 0.0f, 25.80f), new Vector3(6.40f, 6.20f, 0.25f));
            AddBox("Contain_SternStop", new Vector3(0f, 0.0f, -25.78f), new Vector3(5.20f, 5.20f, 0.25f));

            // =========================================================================
            // 7. DRY INTERIOR TRIGGER VOLUME (Layer 2 = Ignore Raycast so it NEVER steals crosshairs!)
            // =========================================================================
            var trigGo = new GameObject("Alfa_InteriorDryTrigger");
            trigGo.transform.SetParent(rootParent, false);
            trigGo.transform.localPosition = new Vector3(0f, -0.10f, -0.10f);
            trigGo.layer = 2; // Ignore Raycast (guaranteed never blocks Targeting.GetTarget!)
            var trig = trigGo.AddComponent<BoxCollider>();
            trig.isTrigger = true;
            trig.size = new Vector3(7.20f, 6.80f, 51.40f);
            dryTrigger = trig;

            return list.ToArray();
        }
    }
}
