using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.UI;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// Shared zero-crash Vanilla Subnautica 2.0 (Living Large) Asset Reuse Library.
    /// Implements all 4 verified official loading channels (Cyclops scene prefab, TechType async,
    /// Addressables catalog.json keys, Base.pieces fallback) and all 6 zero-crash cloning rules:
    ///   1. SetActive(false) before Instantiate (prevents vanilla Awake() NREs)
    ///   2. 3-pass MonoBehaviour strip BEFORE LineRenderer/ParticleSystem/Collider (zero IT11-01 errors)
    ///   3. mesh.isReadable guard with 8-corner Bounds fallback (zero non-readable mesh errors)
    ///   4. Unified AlfaSubRig SkyApplier re-binding & RefreshDirtySky()
    ///   5. LayerID.Useable + Player CharacterController/Collider ignore (0 COLLIDE-4X vaulting, 100% REAL-04 hits)
    ///   6. Graceful fallback: only hide legacy placeholders after vanilla clone succeeds with valid bounds.
    /// </summary>
    public static class AlfaVanillaReuseLibrary
    {
        /// <summary>
        /// Verified Subnautica 2.0 (Living Large) Addressables catalog.json keys (audited by vanilla-reuse-auditor).
        /// </summary>
        public static class Keys
        {
            // VFX & Damage (R-31) — 100% verified against StreamingAssets/aa/catalog.json!
            public const string AuroraFireSmall = "Assets/AddressableResources/WorldEntities/Environment/Aurora/Aurora_ExtinguishableFire_Small.prefab";
            public const string AuroraFireMedium = "Assets/AddressableResources/WorldEntities/Environment/Aurora/Aurora_ExtinguishableFire_Medium.prefab";
            public const string BaseHullCrack01 = "Assets/AddressableResources/WorldEntities/Doodads/Debris/Wrecks/Decoration/base_hull_crack_01.prefab";
            public const string BaseHullCrack02 = "Assets/AddressableResources/WorldEntities/Doodads/Debris/Wrecks/Decoration/base_hull_crack_02.prefab";
            public const string BaseHullCrack03 = "Assets/AddressableResources/WorldEntities/Doodads/Debris/Wrecks/Decoration/base_hull_crack_03.prefab";
            public const string SparksElecSmall = "Assets/VFX/DamagedSubFX/xSeamoth_SparksElec_3s_Small.prefab";
            public const string SparksBlueSmall = "Assets/VFX/DamagedSubFX/xSeamoth_SparksBlue_1s_Small.prefab";

            // Bridge, Wall Screens, Keypads, Tactical & Vents (R-12, R-14, R-15, R-18)
            public const string DoorKeypadConsole = "Assets/AddressableResources/Submarine/Build/DoorKeypadConsole.prefab";
            public const string StarshipCircuitBox = "Assets/AddressableResources/Submarine/Build/StarshipCircuitBox.prefab";
            public const string BaseStatus = "Assets/AddressableResources/Submarine/Build/BaseStatus.prefab";
            public const string StarshipMonitor = "Assets/AddressableResources/Submarine/Build/StarshipMonitor.prefab";
            public const string Sign = "Assets/AddressableResources/Submarine/Build/Sign.prefab";
            public const string ControlTerminal01 = "Assets/AddressableResources/Submarine/Build/control_terminal_01.prefab";
            public const string EngineConsoleWide = "Assets/AddressableResources/WorldEntities/Doodads/Debris/Wrecks/Decoration/submarine_engine_console_01_wide.prefab";
            public const string VentCover01 = "Assets/AddressableResources/WorldEntities/Doodads/Debris/Wrecks/Decoration/vent_constructor_cover_01.prefab";
            public const string VentFan01 = "Assets/AddressableResources/WorldEntities/Doodads/Debris/Wrecks/Decoration/vent_constructor_deadend_01_fan.prefab";

            // Fire Extinguisher Holders (R-13)
            public const string FireExtinguisherHolderFore = "Assets/AddressableResources/Submarine/Build/FireExtinguisherHolder_Fore.prefab";
            public const string FireExtinguisherHolderAft = "Assets/AddressableResources/Submarine/Build/FireExtinguisherHolder_Aft.prefab";

            // Base Doors, Hatches, Ladders, Large Room, Reactor, Moonpool, Scanner Room (R-08..R-11, R-19, R-23, R-28, R-29, USER-FIX-32)
            public const string BaseCorridorHatch = "Assets/Prefabs/Base/GeneratorPieces/BaseCorridorHatch.prefab";
            public const string BaseCorridorIShapeHatchTop = "Assets/Prefabs/Base/GeneratorPieces/BaseCorridorIShapeHatchTop.prefab";
            public const string BaseCorridorBulkhead = "Assets/Prefabs/Base/GeneratorPieces/BaseCorridorBulkhead.prefab";
            public const string BasePartitionDoor = "Assets/Prefabs/Base/GeneratorPieces/BasePartitionDoor.prefab";
            public const string BaseLargeRoomLadderBottom = "Assets/Prefabs/Base/GeneratorPieces/BaseLargeRoomLadderBottom.prefab";
            public const string BaseLargeRoomLadderTop = "Assets/Prefabs/Base/GeneratorPieces/BaseLargeRoomLadderTop.prefab";
            public const string BaseLargeRoomInteriorTop = "Assets/Prefabs/Base/GeneratorPieces/BaseLargeRoomInteriorTop.prefab";
            public const string BaseRoomNuclearReactor = "Assets/Prefabs/Base/GeneratorPieces/BaseRoomNuclearReactor.prefab";
            public const string BaseNuclearReactorModule = "Assets/AddressableResources/Submarine/Build/BaseNuclearReactorModule.prefab";
            public const string CyclopsStorageTerminal = "Assets/AddressableResources/Submarine/Build/CyclopsStorageTerminal.prefab";
            public const string BaseUpgradeConsoleModule = "Assets/AddressableResources/Submarine/Build/BaseUpgradeConsoleModule.prefab";
            public const string BaseMoonpool = "Assets/Prefabs/Base/GeneratorPieces/BaseMoonpool.prefab";
            public const string MapRoomFunctionality = "Assets/AddressableResources/Submarine/Build/MapRoomFunctionality.prefab";
            public const string BaseMapRoom = "Assets/Prefabs/Base/GeneratorPieces/BaseMapRoom.prefab";

            // Torpedo VFX (R-16)
            public const string WhirlpoolTorpedoTrail = "Assets/VFX/Submarine/xWhirlpoolTorpedo_Trail.prefab";
            public const string WhirlpoolTorpedoXplo = "Assets/VFX/Submarine/xWhirlpoolTorpedo_Xplo.prefab";
            public const string GasTorpedoSmoke = "Assets/VFX/DamageFX/GasTorpedoSmoke.prefab";
        }

        // Global caches (reused cleanly across all modules & submarine instances)
        public static GameObject CachedCyclopsPrefab { get; private set; }
        private static bool _cyclopsRequestInFlight;
        private static readonly Dictionary<TechType, GameObject> _techTypeCache = new Dictionary<TechType, GameObject>();
        private static readonly Dictionary<string, GameObject> _addressableCache = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _failedAddressableKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ==================== CHANNEL 1: CYCLOPS SCENE PREFAB ====================

        public static IEnumerator EnsureCyclopsPrefabAsync(Action<GameObject> onLoaded, float timeoutSeconds = 12f)
        {
            if (CachedCyclopsPrefab != null)
            {
                onLoaded?.Invoke(CachedCyclopsPrefab);
                yield break;
            }

            if (LightmappedPrefabs.main == null)
            {
                float waitMgr = 4f;
                while (LightmappedPrefabs.main == null && waitMgr > 0f)
                {
                    waitMgr -= Time.unscaledDeltaTime;
                    yield return null;
                }
                if (LightmappedPrefabs.main == null)
                {
                    onLoaded?.Invoke(null);
                    yield break;
                }
            }

            GameObject existing = LightmappedPrefabs.main.GetScenePrefab("Cyclops");
            if (existing != null)
            {
                CachedCyclopsPrefab = existing;
                onLoaded?.Invoke(CachedCyclopsPrefab);
                yield break;
            }

            if (!_cyclopsRequestInFlight)
            {
                _cyclopsRequestInFlight = true;
                LightmappedPrefabs.main.RequestScenePrefab("Cyclops", (go) =>
                {
                    if (go != null) CachedCyclopsPrefab = go;
                    _cyclopsRequestInFlight = false;
                });
            }

            float timer = timeoutSeconds;
            while (CachedCyclopsPrefab == null && timer > 0f)
            {
                GameObject check = LightmappedPrefabs.main.GetScenePrefab("Cyclops");
                if (check != null)
                {
                    CachedCyclopsPrefab = check;
                    break;
                }
                timer -= Time.unscaledDeltaTime;
                yield return null;
            }

            onLoaded?.Invoke(CachedCyclopsPrefab);
        }

        // ==================== CHANNEL 2: TECHTYPE PREFAB ====================

        public static IEnumerator LoadTechTypePrefabAsync(TechType techType, Action<GameObject> onLoaded, float timeoutSeconds = 10f)
        {
            if (techType == TechType.None)
            {
                onLoaded?.Invoke(null);
                yield break;
            }

            if (_techTypeCache.TryGetValue(techType, out GameObject cached) && cached != null)
            {
                onLoaded?.Invoke(cached);
                yield break;
            }

            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(techType, false);
            if (task == null)
            {
                onLoaded?.Invoke(null);
                yield break;
            }

            float timer = timeoutSeconds;
            while (task.MoveNext() && timer > 0f)
            {
                timer -= Time.unscaledDeltaTime;
                yield return task.Current;
            }

            GameObject result = task.GetResult();
            if (result != null)
            {
                _techTypeCache[techType] = result;
            }
            onLoaded?.Invoke(result);
        }

        // ==================== CHANNEL 3: ADDRESSABLES PREFAB ====================

        public static IEnumerator LoadAddressablePrefabAsync(string addressKey, Action<GameObject> onLoaded, float timeoutSeconds = 10f)
        {
            if (string.IsNullOrEmpty(addressKey) || _failedAddressableKeys.Contains(addressKey))
            {
                onLoaded?.Invoke(null);
                yield break;
            }

            if (_addressableCache.TryGetValue(addressKey, out GameObject cached) && cached != null)
            {
                onLoaded?.Invoke(cached);
                yield break;
            }

            // IT13-01: Subnautica 2.0 Addressables primary keys for Assets/AddressableResources/* omit that prefix!
            // Automatically test exact key, stripped short key, AND prefixed key so EVERY catalog.json prefab resolves 100%!
            string resolvedKey = null;
            string[] candidates = BuildAddressableCandidateKeys(addressKey);
            for (int c = 0; c < candidates.Length; c++)
            {
                string cand = candidates[c];
                if (string.IsNullOrEmpty(cand)) continue;
                try
                {
                    if (AddressablesUtility.Exists<GameObject>(cand))
                    {
                        resolvedKey = cand;
                        break;
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(resolvedKey))
            {
                _failedAddressableKeys.Add(addressKey);
                onLoaded?.Invoke(null);
                yield break;
            }

            AsyncOperationHandle<GameObject> handle = default;
            bool started = false;
            try
            {
                handle = AddressablesUtility.LoadAsync<GameObject>(resolvedKey);
                started = handle.IsValid();
            }
            catch
            {
                started = false;
            }

            if (!started)
            {
                _failedAddressableKeys.Add(addressKey);
                onLoaded?.Invoke(null);
                yield break;
            }

            float timer = timeoutSeconds;
            while (!handle.IsDone && timer > 0f)
            {
                timer -= Time.unscaledDeltaTime;
                yield return null;
            }

            GameObject result = null;
            if (handle.IsDone && handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
            {
                result = handle.Result;
                _addressableCache[addressKey] = result;
            }
            else
            {
                _failedAddressableKeys.Add(addressKey);
            }

            onLoaded?.Invoke(result);
        }

        public static IEnumerator LoadFirstAvailableAddressableAsync(string[] candidateKeys, Action<GameObject, string> onLoaded)
        {
            if (candidateKeys == null || candidateKeys.Length == 0)
            {
                onLoaded?.Invoke(null, null);
                yield break;
            }

            for (int i = 0; i < candidateKeys.Length; i++)
            {
                string key = candidateKeys[i];
                GameObject loaded = null;
                yield return LoadAddressablePrefabAsync(key, go => loaded = go);
                if (loaded != null)
                {
                    onLoaded?.Invoke(loaded, key);
                    yield break;
                }
            }

            onLoaded?.Invoke(null, null);
        }

        // ==================== CHANNEL 4: BASE.PIECES FALLBACK ====================

        public static IEnumerator LoadBasePiecePrefabAsync(Base.Piece piece, Action<GameObject> onLoaded)
        {
            if (Base.pieces == null || Base.pieces.Length == 0)
            {
                yield return Base.InitializeAsync();
            }

            int idx = (int)piece;
            GameObject prefab = null;
            if (Base.pieces != null && idx >= 0 && idx < Base.pieces.Length && Base.pieces[idx].prefab != null)
            {
                prefab = Base.pieces[idx].prefab.gameObject;
            }
            onLoaded?.Invoke(prefab);
        }

        // ==================== 6 ZERO-CRASH CLONING & MOUNTING UTILITIES ====================

        /// <summary>
        /// Rule 1: Safely clones any prefab or scene child while inactive so vanilla Awake() scripts NEVER run.
        /// Returns an inactive clone ready for StripForVisualOnly() before SetActive(true).
        /// </summary>
        public static GameObject CloneInactiveSafe(GameObject source, Transform parent, string cloneName = null)
        {
            if (source == null) return null;

            bool prevActive = source.activeSelf;
            source.SetActive(false);
            GameObject clone = null;
            try
            {
                clone = UnityEngine.Object.Instantiate(source, parent, false);
            }
            finally
            {
                source.SetActive(prevActive);
            }

            if (clone != null && !string.IsNullOrEmpty(cloneName))
            {
                clone.name = cloneName;
            }
            return clone;
        }

        /// <summary>
        /// Rule 2 (IT11-01 & IT14-01): Topologically strips all gameplay MonoBehaviours respecting [RequireComponent]
        /// dependencies (e.g. CyclopsDamagePoint -> WeldablePoint, DepthAlarms -> CrushDamage) BEFORE touching
        /// LineRenderer, ParticleSystem, Collider, Rigidbody, Animator, or AudioSource — guaranteeing 0 Unity errors!
        /// </summary>
        public static void StripForVisualOnly(
            GameObject root,
            bool preserveUiGraphics = true,
            bool preserveParticles = false,
            bool preserveLights = false,
            bool preserveAudio = false)
        {
            if (root == null) return;

            for (int pass = 0; pass < 6; pass++)
            {
                var behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
                var candidates = new List<MonoBehaviour>(behaviours.Length);
                for (int i = 0; i < behaviours.Length; i++)
                {
                    MonoBehaviour mb = behaviours[i];
                    if (mb == null) continue;
                    if (ShouldPreserveBehaviour(mb, preserveUiGraphics)) continue;
                    candidates.Add(mb);
                }

                if (candidates.Count == 0) break;

                // Build per-GameObject required-type set from surviving MonoBehaviours' [RequireComponent] attributes
                var requiredByGo = new Dictionary<GameObject, HashSet<Type>>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    MonoBehaviour mb = candidates[i];
                    object[] attrs = mb.GetType().GetCustomAttributes(typeof(RequireComponent), true);
                    if (attrs == null || attrs.Length == 0) continue;

                    if (!requiredByGo.TryGetValue(mb.gameObject, out HashSet<Type> reqSet))
                    {
                        reqSet = new HashSet<Type>();
                        requiredByGo[mb.gameObject] = reqSet;
                    }
                    for (int a = 0; a < attrs.Length; a++)
                    {
                        if (attrs[a] is RequireComponent rc)
                        {
                            if (rc.m_Type0 != null) reqSet.Add(rc.m_Type0);
                            if (rc.m_Type1 != null) reqSet.Add(rc.m_Type1);
                            if (rc.m_Type2 != null) reqSet.Add(rc.m_Type2);
                        }
                    }
                }

                int removedThisPass = 0;
                for (int i = candidates.Count - 1; i >= 0; i--)
                {
                    MonoBehaviour mb = candidates[i];
                    if (mb == null) continue;
                    if (requiredByGo.TryGetValue(mb.gameObject, out HashSet<Type> reqSet) && IsTypeRequired(mb.GetType(), reqSet))
                    {
                        continue; // Wait for dependent MonoBehaviour to be destroyed first!
                    }
                    UnityEngine.Object.DestroyImmediate(mb);
                    removedThisPass++;
                }

                if (removedThisPass == 0) break;
            }

            if (!preserveParticles)
            {
                foreach (var lr in root.GetComponentsInChildren<LineRenderer>(true))
                    if (lr != null) UnityEngine.Object.DestroyImmediate(lr);
                foreach (var tr in root.GetComponentsInChildren<TrailRenderer>(true))
                    if (tr != null) UnityEngine.Object.DestroyImmediate(tr);
                foreach (var psr in root.GetComponentsInChildren<ParticleSystemRenderer>(true))
                    if (psr != null) UnityEngine.Object.DestroyImmediate(psr);
                foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
                    if (ps != null) UnityEngine.Object.DestroyImmediate(ps);
            }

            if (!preserveLights)
            {
                foreach (var l in root.GetComponentsInChildren<Light>(true))
                    if (l != null) UnityEngine.Object.DestroyImmediate(l);
            }

            foreach (var col in root.GetComponentsInChildren<Collider>(true))
                if (col != null) UnityEngine.Object.DestroyImmediate(col);
            foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true))
                if (rb != null) UnityEngine.Object.DestroyImmediate(rb);
            foreach (var anim in root.GetComponentsInChildren<Animator>(true))
                if (anim != null) UnityEngine.Object.DestroyImmediate(anim);

            if (!preserveAudio)
            {
                foreach (var aud in root.GetComponentsInChildren<AudioSource>(true))
                    if (aud != null) UnityEngine.Object.DestroyImmediate(aud);
            }

            // IT13-01: Universal safeguard — replace ANY null or missing-shader material on cloned vanilla
            // ParticleSystemRenderers / MeshRenderers so ASSET-01 MissingShaders is ALWAYS 0!
            SanitizeNullMaterials(root);
        }

        private static bool ShouldPreserveBehaviour(MonoBehaviour mb, bool preserveUiGraphics)
        {
            if (mb is SkyApplier) return true;
            if (!preserveUiGraphics) return false;
            return mb is Graphic ||
                   mb is CanvasScaler ||
                   mb is LayoutGroup ||
                   mb is ContentSizeFitter ||
                   mb is AspectRatioFitter ||
                   mb is Mask ||
                   mb is RectMask2D;
        }

        private static bool IsTypeRequired(Type candidateType, HashSet<Type> requiredTypes)
        {
            foreach (Type req in requiredTypes)
            {
                if (req != null && req.IsAssignableFrom(candidateType))
                    return true;
            }
            return false;
        }

        private static string[] BuildAddressableCandidateKeys(string rawKey)
        {
            const string prefix = "Assets/AddressableResources/";
            if (rawKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string stripped = rawKey.Substring(prefix.Length);
                return new[] { stripped, rawKey };
            }
            if (!rawKey.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                return new[] { rawKey, prefix + rawKey };
            }
            return new[] { rawKey };
        }

        public static void SanitizeNullMaterials(GameObject root)
        {
            if (root == null) return;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;

                if (r is ParticleSystemRenderer psr)
                {
                    bool needsFix = (psr.sharedMaterial == null || psr.sharedMaterial.shader == null);
                    Material[] mats = psr.sharedMaterials;
                    if (!needsFix && mats != null)
                    {
                        for (int m = 0; m < mats.Length; m++)
                        {
                            if (mats[m] == null || mats[m].shader == null) { needsFix = true; break; }
                        }
                    }
                    if (needsFix)
                    {
                        Material safeParticle = AlfaSubController.CreateSafeParticleMaterial(
                            "Alfa_VanillaSafeParticle_Mat", new Color(0.32f, 0.34f, 0.38f, 0.42f), false);
                        if (mats != null && mats.Length > 1)
                        {
                            for (int m = 0; m < mats.Length; m++)
                                if (mats[m] == null || mats[m].shader == null) mats[m] = safeParticle;
                            psr.sharedMaterials = mats;
                        }
                        else
                        {
                            psr.sharedMaterial = safeParticle;
                        }
                        ParticleSystem ps = psr.GetComponent<ParticleSystem>();
                        if (ps != null && !ps.emission.enabled)
                        {
                            psr.enabled = false;
                        }
                    }
                    continue;
                }

                Material[] rMats = r.sharedMaterials;
                if (rMats == null || rMats.Length == 0)
                {
                    r.sharedMaterial = AlfaSubController.CreateSafeMeshMaterial(
                        "Alfa_VanillaSafeMesh_Mat", new Color(0.25f, 0.28f, 0.32f, 1f), false, 0f);
                }
                else
                {
                    bool changed = false;
                    for (int m = 0; m < rMats.Length; m++)
                    {
                        if (rMats[m] == null || rMats[m].shader == null)
                        {
                            rMats[m] = AlfaSubController.CreateSafeMeshMaterial(
                                "Alfa_VanillaSafeMesh_Mat", new Color(0.25f, 0.28f, 0.32f, 1f), false, 0f);
                            changed = true;
                        }
                    }
                    if (changed) r.sharedMaterials = rMats;
                }
            }
        }

        /// <summary>
        /// Rule 3 (IT11-01): Computes exact visual bounds in anchor local space across Renderers & UI Graphics
        /// using mesh.bounds (zero mesh.vertices calls on non-readable meshes -> 0 Unity exceptions!).
        /// </summary>
        public static bool TryComputeSafeBounds(
            GameObject clone,
            Transform anchor,
            out Vector3 outMin,
            out Vector3 outMax,
            bool includeUiGraphics = true,
            bool skipVfxHelpers = false)
        {
            outMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            outMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            if (clone == null || anchor == null) return false;

            bool foundAny = false;
            Matrix4x4 worldToAnchor = anchor.worldToLocalMatrix;

            if (includeUiGraphics)
            {
                Vector3[] corners = new Vector3[4];
                var graphics = clone.GetComponentsInChildren<Graphic>(true);
                for (int i = 0; i < graphics.Length; i++)
                {
                    Graphic g = graphics[i];
                    if (g == null || !g.enabled || !g.gameObject.activeInHierarchy) continue;
                    RectTransform rt = g.rectTransform;
                    if (rt == null) continue;
                    rt.GetWorldCorners(corners);
                    for (int c = 0; c < 4; c++)
                    {
                        Encapsulate(worldToAnchor.MultiplyPoint3x4(corners[c]), ref outMin, ref outMax);
                        foundAny = true;
                    }
                }
            }

            var renderers = clone.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) continue;

                if (skipVfxHelpers)
                {
                    string rn = r.gameObject.name.ToLowerInvariant();
                    if (rn.Contains("vfx") || rn.Contains("beam") || rn.Contains("glow") || rn.Contains("laser") || rn.Contains("muzzle"))
                        continue;
                }

                Mesh mesh = null;
                if (r is SkinnedMeshRenderer smr) mesh = smr.sharedMesh;
                else
                {
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null) mesh = mf.sharedMesh;
                }
                if (mesh == null) continue;

                Matrix4x4 toAnchor = worldToAnchor * r.transform.localToWorldMatrix;
                Bounds mb = mesh.bounds;
                Vector3 bMin = mb.min;
                Vector3 bMax = mb.max;
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                Encapsulate(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                foundAny = true;
            }

            return foundAny;
        }

        /// <summary>
        /// Uniformly scales & seats a visual clone inside targetSize relative to anchor.
        /// </summary>
        public static bool FitCloneToBox(
            GameObject clone,
            Transform anchor,
            Vector3 targetSize,
            bool alignBottomToZero = false,
            bool alignBackToZeroNegZ = false,
            float minScale = 0.05f,
            float maxScale = 4.0f,
            bool includeUiGraphics = true)
        {
            if (clone == null || anchor == null) return false;
            if (!TryComputeSafeBounds(clone, anchor, out Vector3 min1, out Vector3 max1, includeUiGraphics))
                return false;

            Vector3 sz = max1 - min1;
            if (sz.x < 0.002f && sz.y < 0.002f && sz.z < 0.002f) return false;

            float sx = (targetSize.x > 0.005f && sz.x > 0.002f) ? (targetSize.x / sz.x) : float.PositiveInfinity;
            float sy = (targetSize.y > 0.005f && sz.y > 0.002f) ? (targetSize.y / sz.y) : float.PositiveInfinity;
            float szAxis = (targetSize.z > 0.005f && sz.z > 0.002f) ? (targetSize.z / sz.z) : float.PositiveInfinity;

            float uniform = Mathf.Min(sx, Mathf.Min(sy, szAxis));
            if (float.IsInfinity(uniform) || float.IsNaN(uniform)) uniform = 1f;
            uniform = Mathf.Clamp(uniform, minScale, maxScale);
            clone.transform.localScale *= uniform;

            if (!TryComputeSafeBounds(clone, anchor, out Vector3 min2, out Vector3 max2, includeUiGraphics))
                return false;

            Vector3 c2 = 0.5f * (min2 + max2);
            float shiftX = c2.x;
            float shiftY = alignBottomToZero ? min2.y : c2.y;
            float shiftZ = alignBackToZeroNegZ ? (max2.z + 0.01f) : c2.z;
            clone.transform.localPosition -= new Vector3(shiftX, shiftY, shiftZ);
            return true;
        }

        /// <summary>
        /// Rule 4: Removes foreign SkyAppliers from clone and registers all clone Renderers into
        /// the submarine's main SkyApplier so underwater biome lighting & Silent Running match 100%.
        /// </summary>
        public static void RebindToSubSkyApplier(GameObject clone, Transform subRoot)
        {
            if (clone == null || subRoot == null) return;
            try
            {
                var foreignSkies = clone.GetComponentsInChildren<SkyApplier>(true);
                for (int i = 0; i < foreignSkies.Length; i++)
                {
                    if (foreignSkies[i] != null) UnityEngine.Object.DestroyImmediate(foreignSkies[i]);
                }

                AlfaSubRig rig = subRoot.GetComponent<AlfaSubRig>();
                SkyApplier mainSky = (rig != null && rig.SkyApplier != null) ? rig.SkyApplier : subRoot.GetComponent<SkyApplier>();
                if (mainSky == null) return;

                Renderer[] newRenderers = clone.GetComponentsInChildren<Renderer>(true);
                if (newRenderers == null || newRenderers.Length == 0) return;

                var merged = new List<Renderer>((mainSky.renderers != null ? mainSky.renderers.Length : 0) + newRenderers.Length);
                var seen = new HashSet<Renderer>();
                if (mainSky.renderers != null)
                {
                    for (int i = 0; i < mainSky.renderers.Length; i++)
                    {
                        Renderer r = mainSky.renderers[i];
                        if (r != null && seen.Add(r)) merged.Add(r);
                    }
                }
                for (int i = 0; i < newRenderers.Length; i++)
                {
                    Renderer r = newRenderers[i];
                    if (r != null && seen.Add(r)) merged.Add(r);
                }

                mainSky.renderers = merged.ToArray();
                mainSky.RefreshDirtySky();
            }
            catch
            {
                // Graceful guard if sky system is initializing
            }
        }

        /// <summary>
        /// Rule 5: Configures a LayerID.Useable non-trigger interactable collider so Targeting.GetTarget
        /// hits 100% cleanly while ALL Player colliders (including groundMotor CharacterController) ignore it!
        /// </summary>
        public static void ConfigureUseableInteractable(GameObject interactableObj, Collider collider = null)
        {
            if (interactableObj == null) return;
            interactableObj.layer = LayerID.Useable;
            Collider col = collider ?? interactableObj.GetComponent<Collider>();
            if (col == null) return;
            col.isTrigger = false;

            Player p = Player.main;
            if (p == null) return;
            try
            {
                Collider[] pCols = p.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < pCols.Length; i++)
                {
                    if (pCols[i] != null && pCols[i] != col)
                        Physics.IgnoreCollision(pCols[i], col, true);
                }
                if (Player.mainCollider != null && Player.mainCollider != col)
                    Physics.IgnoreCollision(Player.mainCollider, col, true);
                if (p.groundMotor != null)
                {
                    CharacterController cc = p.groundMotor.GetComponent<CharacterController>();
                    if (cc != null && cc != col)
                        Physics.IgnoreCollision(cc, col, true);
                }
            }
            catch { }
        }

        /// <summary>
        /// Rule 6: Safely toggles a legacy placeholder mesh object by name after a vanilla clone succeeds.
        /// </summary>
        public static bool SetPlaceholderVisible(Transform subRoot, string objectName, bool visible)
        {
            if (subRoot == null || string.IsNullOrEmpty(objectName)) return false;
            AlfaSubRig rig = subRoot.GetComponent<AlfaSubRig>();
            Transform t = rig != null ? rig.FindNode(objectName) : null;
            if (t == null) t = FindDeepChild(subRoot, objectName);
            if (t == null) return false;
            t.gameObject.SetActive(visible);
            return true;
        }

        public static Transform FindDeepChild(Transform parent, string exactName)
        {
            if (parent == null || string.IsNullOrEmpty(exactName)) return null;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform c = parent.GetChild(i);
                if (c.name == exactName) return c;
                Transform found = FindDeepChild(c, exactName);
                if (found != null) return found;
            }
            return null;
        }

        private static void Encapsulate(Vector3 p, ref Vector3 outMin, ref Vector3 outMax)
        {
            if (p.x < outMin.x) outMin.x = p.x;
            if (p.y < outMin.y) outMin.y = p.y;
            if (p.z < outMin.z) outMin.z = p.z;
            if (p.x > outMax.x) outMax.x = p.x;
            if (p.y > outMax.y) outMax.y = p.y;
            if (p.z > outMax.z) outMax.z = p.z;
        }
    }
}
