using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class Twin Bow Torpedo Tubes + Dual 8-Chamber Skeletonized Revolver Drums (16 torpedoes total):
    /// - Load vanilla WhirlpoolTorpedo & GasTorpedo inside the lower forward Torpedo Bay (X=13..21m)
    /// - Fire one round per helm command, alternating between available tubes.
    /// - Smoothly rotates Pivot_Torpedo_Drum_L/R by 45 degrees per shot (360 / 8)
    /// - Smoothly hinges open Pivot_Torpedo_Muzzle_Cap_L/R during firing and closes after launch
    /// - Clones full-scale multi-material PBR torpedo 3D model directly from the bow rack/drum with prominent
    ///   supercavitation + twin-helix bubble wake and live Pilot Reticle Beam-Riding Guidance (0.00 Mat/s!)
    /// </summary>
    public class RevolverTorpedoSystem : MonoBehaviour
    {
        public const int ChambersPerDrum = 8;
        public const float StepDegrees = 360f / ChambersPerDrum; // 45.0 deg per shot
        public const float MuzzleOpenDegrees = 72f;
        public const float TorpedoLaunchSpeed = 30f;
        public const float TorpedoLifetime = 15f;
        public const float PerTubeCooldown = 4f;

        [Header("Twin Forward Torpedo Tubes")]
        public Transform leftMuzzle;
        public Transform rightMuzzle;

        [Header("Dual 8-Chamber Revolver Drums & Muzzle Caps")]
        public Transform leftDrumTransform;
        public Transform rightDrumTransform;
        public Transform leftMuzzleCapTransform;
        public Transform rightMuzzleCapTransform;
        public int chambersPerDrum = ChambersPerDrum;

        public ItemsContainer LeftDrumContainer { get; private set; }
        public ItemsContainer RightDrumContainer { get; private set; }

        private readonly TechType[] _leftChambers = new TechType[ChambersPerDrum];
        private readonly TechType[] _rightChambers = new TechType[ChambersPerDrum];

        private Transform _storageRoot;
        private Quaternion _leftDrumBaseRot = Quaternion.identity;
        private Quaternion _rightDrumBaseRot = Quaternion.identity;
        private Quaternion _leftCapBaseRot = Quaternion.identity;
        private Quaternion _rightCapBaseRot = Quaternion.identity;

        private float _leftTargetAngle;
        private float _rightTargetAngle;
        private float _leftCurrentAngle;
        private float _rightCurrentAngle;
        private float _leftCapOpenTimer;
        private float _rightCapOpenTimer;
        private float _leftCapCurrentAngle;
        private float _rightCapCurrentAngle;
        private float _lastLeftFireTime = -999f;
        private float _lastRightFireTime = -999f;
        private static FMODAsset _launchSound;
        internal static float RemainingAt(float now, float start) =>
            Math.Max(0f, Math.Min(PerTubeCooldown, PerTubeCooldown - (now - start)));
        internal static float RestoreStart(float now, float remaining) =>
            remaining > 0f ? now - PerTubeCooldown + Math.Min(remaining, PerTubeCooldown) : float.NegativeInfinity;
        internal float FeedRemaining(bool left) => RemainingAt(Time.time, left ? _lastLeftFireTime : _lastRightFireTime);
        private bool _nextAlternatingLeft = true;
        private bool _initialized;
        private AlfaSubController _subController;
        private ParticleSystem _leftMuzzleRingPs;
        private ParticleSystem _rightMuzzleRingPs;
        private Material _sharedMuzzleRingMat;
        private Material _sharedWakeTrailMat;
        private Material _sharedWakeSpiralMat;
        private Material _sharedWakeBubbleMat;
        private Texture2D _sharedWakeRibbonTex;
        private Texture2D _sharedWakeBubbleTex;
        private Material _fallbackTorpedoBodyMat;
        private Material _fallbackTorpedoAccentMat;
        private Mesh _vortexRackTorpedoMesh;
        private Material[] _vortexRackTorpedoMats;
        private float _vortexTailLocalZ = -6.4f;
        private Mesh _gasRackTorpedoMesh;
        private Material[] _gasRackTorpedoMats;
        private float _gasTailLocalZ = -6.4f;
        private readonly RaycastHit[] _aimRayHitBuffer = new RaycastHit[32];
        public TechType SelectedAmmoFilter { get; private set; } = TechType.None;

        // Shared vanilla SeamothTorpedo prefab cache populated from SeaMoth prefab
        private static readonly Dictionary<TechType, GameObject> CachedTorpedoPrefabs = new Dictionary<TechType, GameObject>();
        private static GameObject _decoyPrefab;
        private static GameObject _cachedWhirlpoolTrailPrefab;
        private static GameObject _cachedGasSmokePrefab;
        private static bool _prefabCacheRequested;
        private float _nextPrefabRetryTime;
        private bool _drumTorpedoesRequested;
        private readonly GameObject[] _leftWhirlpoolVisuals = new GameObject[ChambersPerDrum];
        private readonly GameObject[] _leftGasVisuals = new GameObject[ChambersPerDrum];
        private readonly GameObject[] _rightWhirlpoolVisuals = new GameObject[ChambersPerDrum];
        private readonly GameObject[] _rightGasVisuals = new GameObject[ChambersPerDrum];
        public int VanillaDrumTorpedoesMountedCount { get; private set; }

        // Public properties & QA hooks
        public int LeftDrumIndex { get; private set; }
        public int RightDrumIndex { get; private set; }
        public float CurrentLeftDrumAngle => _leftCurrentAngle;
        public float CurrentRightDrumAngle => _rightCurrentAngle;
        public float TargetLeftDrumAngle => _leftTargetAngle;
        public float TargetRightDrumAngle => _rightTargetAngle;
        public float LeftMuzzleCapAngle => _leftCapCurrentAngle;
        public float RightMuzzleCapAngle => _rightCapCurrentAngle;
        public bool IsLeftMuzzleCapOpen => _leftCapOpenTimer > 0f || _leftCapCurrentAngle > 5f;
        public bool IsRightMuzzleCapOpen => _rightCapOpenTimer > 0f || _rightCapCurrentAngle > 5f;
        public int TotalFiredCount { get; private set; }
        public GameObject LastFiredTorpedo { get; private set; }
        public int LeftLoadedCount => CountLoaded(_leftChambers);
        public int RightLoadedCount => CountLoaded(_rightChambers);
        public TechType LeftTube { get; private set; }
        public TechType RightTube { get; private set; }
        public TechType NextTubeRound => ((_nextAlternatingLeft && LeftTube != TechType.None) || RightTube == TechType.None) ? LeftTube : RightTube;
        public int TotalLoadedTorpedoes => LeftLoadedCount + RightLoadedCount
            + (LeftTube == TechType.None ? 0 : 1) + (RightTube == TechType.None ? 0 : 1);
        private bool _syncingContainer;
        private bool _openingDrum;
        private readonly Dictionary<TechType, GameObject> _ammoItems = new Dictionary<TechType, GameObject>();
        private readonly int[] _manualFeedSlot = { -1, -1 };
        private readonly GameObject[] _tubeModels = new GameObject[2];
        private readonly int[] _pendingFeedOrigin = { -1, -1 };
        private readonly int[] _loadedModelSlot = new int[2];
        private readonly int[] _displayModelSlot = { 0, 0 };
        internal int GetLoadedModelSlot(bool left) => _loadedModelSlot[left ? 0 : 1];

        private readonly Vector3[] _feedOrigin = new Vector3[2];
        private readonly GameObject[][] _rackModels = {
            new GameObject[ChambersPerDrum], new GameObject[ChambersPerDrum]
        };
        private static TechType Explosive => AlfaCustomModulesCraftable.ExplosiveRound;
        private static TechType Payload(TechType type)
        {
            if (type == TechType.None) return type;
            var rounds = AlfaWorkshop.Rounds;
            if (type == rounds[0] || type == rounds[4]) return Explosive;
            if (type == rounds[1]) return TechType.GasTorpedo;
            if (type == rounds[3]) return TechType.WhirlpoolTorpedo;
            return type;
        }
        private static bool IsDecoy(TechType type) => type != TechType.None && type == AlfaWorkshop.Rounds[2];
        private static TechType[] CompatibleAmmo()
        {
            var result = new List<TechType> { TechType.WhirlpoolTorpedo, TechType.GasTorpedo };
            if (Explosive != TechType.None) result.Add(Explosive);
            foreach (var item in AlfaWorkshop.Rounds) if (item != TechType.None) result.Add(item);
            return result.ToArray();
        }
        private static string AmmoName(TechType type) => Array.IndexOf(AlfaWorkshop.Rounds, type) >= 0 ? Language.main.Get(type) : type == Explosive ? AlfaLoc.Pick("Explosive Torpedo", "爆炸鱼雷", "Фугасная торпеда") :
            type == TechType.WhirlpoolTorpedo ? AlfaLoc.Pick("Vortex Torpedo", "漩涡鱼雷", "Вихревая торпеда") : AlfaLoc.Pick("Gas Torpedo", "毒气鱼雷", "Газовая торпеда");

        public event Action<bool, TechType, GameObject> OnTorpedoFired;
        private bool _drumEventsAttached;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            chambersPerDrum = ChambersPerDrum;

            var rootObj = new GameObject("RevolverTorpedo_StorageRoot");
            rootObj.transform.SetParent(transform, false);
            _storageRoot = rootObj.transform;

            LeftDrumContainer = new ItemsContainer(ChambersPerDrum, 1, _storageRoot, "Port 8-Chamber Revolver Drum", null);
            LeftDrumContainer.SetAllowedTechTypes(CompatibleAmmo());
            LeftDrumContainer.isAllowedToAdd = (_, __) => _syncingContainer || LeftLoadedCount < ChambersPerDrum;

            RightDrumContainer = new ItemsContainer(ChambersPerDrum, 1, _storageRoot, "Starboard 8-Chamber Revolver Drum", null);
            RightDrumContainer.SetAllowedTechTypes(CompatibleAmmo());
            RightDrumContainer.isAllowedToAdd = (_, __) => _syncingContainer || RightLoadedCount < ChambersPerDrum;
            if (isActiveAndEnabled) AttachDrumEvents();

            DiscoverPivotsAndMuzzles();
            CreateTorpedoBayInteractables();

            // Pre-stock alternating Whirlpool & Gas torpedoes across both 8-chamber drums (16 total)
            LoadAllChambers();

            if (!_prefabCacheRequested && gameObject.activeInHierarchy)
            {
                _prefabCacheRequested = true;
                StartCoroutine(WarmTorpedoPrefabCache());
            }
            TryStartDrumTorpedoVisuals();
        }

        private void OnEnable()
        {
            AttachDrumEvents();
            if (!_prefabCacheRequested && gameObject.activeInHierarchy)
            {
                _prefabCacheRequested = true;
                StartCoroutine(WarmTorpedoPrefabCache());
            }
            if (_initialized) TryStartDrumTorpedoVisuals();
        }

        private void OnLeftAdded(InventoryItem item) => SyncContainerAdded(true, item);
        private void OnLeftRemoved(InventoryItem item) => SyncContainerRemoved(true, item);
        private void OnRightAdded(InventoryItem item) => SyncContainerAdded(false, item);
        private void OnRightRemoved(InventoryItem item) => SyncContainerRemoved(false, item);

        private void AttachDrumEvents()
        {
            if (_drumEventsAttached || RightDrumContainer == null) return;
            LeftDrumContainer.onAddItem += OnLeftAdded;
            LeftDrumContainer.onRemoveItem += OnLeftRemoved;
            RightDrumContainer.onAddItem += OnRightAdded;
            RightDrumContainer.onRemoveItem += OnRightRemoved;
            _drumEventsAttached = true;
        }

        // Unity destroys the physical PDA items during scene teardown, emitting inventory removals.
        private void DetachDrumEvents()
        {
            if (!_drumEventsAttached) return;
            LeftDrumContainer.onAddItem -= OnLeftAdded;
            LeftDrumContainer.onRemoveItem -= OnLeftRemoved;
            RightDrumContainer.onAddItem -= OnRightAdded;
            RightDrumContainer.onRemoveItem -= OnRightRemoved;
            _drumEventsAttached = false;
        }

        private bool _rackVisualsMounted;
        private void OnDisable()
        {
            DetachDrumEvents();
            if (!gameObject.activeInHierarchy && !_rackVisualsMounted) _drumTorpedoesRequested = false;
        }
        private void OnApplicationQuit() => DetachDrumEvents();

        private void TryStartDrumTorpedoVisuals()
        {
            if (!_drumTorpedoesRequested && gameObject.activeInHierarchy)
            {
                _drumTorpedoesRequested = true;
                StartCoroutine(MountVanillaDrumTorpedoesRoutine());
            }
        }

        /// <summary>
        /// Wave 1 Approved Vanilla Reuse (R-16): Mounts 16 dynamic real vanilla WhirlpoolTorpedo & GasTorpedo visual
        /// models inside all 16 revolver drum chambers (8 Port + 8 Starboard) synced live with chamber load/fire!
        /// </summary>
        private IEnumerator MountVanillaDrumTorpedoesRoutine()
        {
            if (!CachedTorpedoPrefabs.ContainsKey(TechType.WhirlpoolTorpedo))
            {
                yield return WarmTorpedoPrefabCache();
            }

            if (_cachedWhirlpoolTrailPrefab == null)
            {
                yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(
                    AlfaVanillaReuseLibrary.Keys.WhirlpoolTorpedoTrail, p => _cachedWhirlpoolTrailPrefab = p);
            }
            if (_cachedGasSmokePrefab == null)
            {
                yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(
                    AlfaVanillaReuseLibrary.Keys.GasTorpedoSmoke, p => _cachedGasSmokePrefab = p);
            }

            CachedTorpedoPrefabs.TryGetValue(TechType.WhirlpoolTorpedo, out GameObject vortexPrefab);
            CachedTorpedoPrefabs.TryGetValue(TechType.GasTorpedo, out GameObject gasPrefab);


            MountDrumSet(leftDrumTransform, true, vortexPrefab, gasPrefab, _leftWhirlpoolVisuals, _leftGasVisuals);
            MountDrumSet(rightDrumTransform, false, vortexPrefab, gasPrefab, _rightWhirlpoolVisuals, _rightGasVisuals);
            _rackVisualsMounted = true;
            SyncDrumTorpedoVisuals();
        }

        private void MountDrumSet(Transform drumPivot, bool isLeft, GameObject vortexPrefab, GameObject gasPrefab, GameObject[] vortexSlots, GameObject[] gasSlots)
        {
            if (drumPivot == null) return;
            if (MountSculptedRack(drumPivot, isLeft)) return;
            var root = drumPivot.Find("VanillaRevolverTorpedoes") ?? new GameObject("VanillaRevolverTorpedoes").transform;
            root.SetParent(drumPivot, false);
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;

            // P0-BOARD-03 + GI3-28 + USER-FIX-49: Match restored original precision CAD Torpedo_Drum_L/R (16 full-length 7.45m torpedoes)!
            // When sculpted CAD or Cinema drums already occupy the 8 outer chambers, nest our 16 live vanilla Whirlpool/Gas
            // torpedo cores cleanly inside the drum hub (0.0mm side-clipping, Torps=16 intact!).
            string sideTag = isLeft ? "L" : "R";
            bool hasSculptedDrumTorpedoes = drumPivot.Find($"Torpedo_Drum_{sideTag}") != null
                                         || drumPivot.Find($"Cinema_C11_RevolverDrum_{sideTag}") != null
                                         || AlfaVanillaReuseLibrary.FindDeepChild(drumPivot, $"Torpedo_Drum_{sideTag}") != null;
            float chamberRadius = hasSculptedDrumTorpedoes ? 0.34f : 0.64f;
            float torpDiameter = hasSculptedDrumTorpedoes ? 0.18f : 0.46f;
            float torpLength = hasSculptedDrumTorpedoes ? 0.88f : 5.40f;
            float zCenterOffset = 0f;
            if (!hasSculptedDrumTorpedoes && AlfaVanillaReuseLibrary.TryComputeSafeBounds(drumPivot.gameObject, drumPivot, out Vector3 dMin, out Vector3 dMax, includeUiGraphics: false))
            {
                Vector3 dSz = dMax - dMin;
                float measuredRad = 0.5f * Mathf.Max(dSz.x, dSz.y);
                if (measuredRad > 0.45f)
                {
                    chamberRadius = Mathf.Clamp(measuredRad * 0.62f, 0.54f, 0.78f);
                    torpDiameter = Mathf.Clamp(measuredRad * 0.46f, 0.42f, 0.52f);
                }
                if (dSz.z > 1.5f)
                {
                    torpLength = Mathf.Clamp(dSz.z * 0.90f, 3.80f, 6.40f);
                    zCenterOffset = 0.5f * (dMin.z + dMax.z);
                }
            }
            Vector3 torpFitBox = new Vector3(torpDiameter, torpDiameter, torpLength);

            for (int i = 0; i < ChambersPerDrum; i++)
            {
                float angRad = (i * StepDegrees) * Mathf.Deg2Rad;
                var slot = new GameObject($"Chamber_{(isLeft ? "L" : "R")}_{i}");
                slot.transform.SetParent(root, false);
                slot.transform.localPosition = new Vector3(Mathf.Cos(angRad) * chamberRadius, Mathf.Sin(angRad) * chamberRadius, zCenterOffset);
                slot.transform.localRotation = Quaternion.identity;

                if (vortexPrefab != null)
                {
                    var vClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(vortexPrefab, slot.transform, $"Vanilla_Whirlpool_{i}");
                    if (vClone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(vClone, preserveUiGraphics: false);
                        vClone.transform.localPosition = Vector3.zero;
                        vClone.transform.localRotation = Quaternion.identity;
                        vClone.SetActive(true);
                        AlfaVanillaReuseLibrary.FitCloneToBox(vClone, slot.transform, torpFitBox, alignBottomToZero: false, minScale: 0.01f, maxScale: 12.0f);
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(vClone, transform);
                        vortexSlots[i] = vClone;
                        VanillaDrumTorpedoesMountedCount++;
                    }
                }
                if (gasPrefab != null)
                {
                    var gClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(gasPrefab, slot.transform, $"Vanilla_Gas_{i}");
                    if (gClone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(gClone, preserveUiGraphics: false);
                        gClone.transform.localPosition = Vector3.zero;
                        gClone.transform.localRotation = Quaternion.identity;
                        gClone.SetActive(true);
                        AlfaVanillaReuseLibrary.FitCloneToBox(gClone, slot.transform, torpFitBox, alignBottomToZero: false, minScale: 0.01f, maxScale: 12.0f);
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(gClone, transform);
                        gasSlots[i] = gClone;
                    }
                }
            }
        }

        private bool MountSculptedRack(Transform pivot, bool isLeft)
        {
            int side = isLeft ? 0 : 1;
            var tag = isLeft ? "L" : "R";
            var first = AlfaVanillaReuseLibrary.FindDeepChild(pivot, $"R2_Rack_{tag}_0");
            if (first != null)
            {
                for (int i = 0; i < ChambersPerDrum; i++)
                {
                    var chamber = AlfaVanillaReuseLibrary.FindDeepChild(pivot, $"R2_Rack_{tag}_{i}");
                    if (chamber == null) throw new InvalidOperationException("Incomplete R2 rack: " + tag);
                    _rackModels[side][i] = chamber.gameObject;
                    VanillaDrumTorpedoesMountedCount++;
                }
                var tube = Instantiate(first.gameObject, transform, false);
                tube.name = "R2_TubeRound_" + tag;
                _tubeModels[side] = tube;
                return true;
            }
            var original = AlfaVanillaReuseLibrary.FindDeepChild(pivot, isLeft ? "Torpedoes_Body_L_8x" : "Torpedoes_Body_R_8x");
            if (original == null) return false;
            EnsureRackTorpedoProjectileMesh(TechType.GasTorpedo, out var mesh, out var materials, out _);
            if (mesh == null) return false;
            var source = original.GetComponent<MeshFilter>();
            if (source == null || source.sharedMesh == null) return false;
            var toLocal = pivot.worldToLocalMatrix * original.localToWorldMatrix;
            float nose = float.MinValue;
            foreach (var vertex in source.sharedMesh.vertices)
                nose = Mathf.Max(nose, toLocal.MultiplyPoint3x4(vertex).z);
            // The CAD nose and extracted mesh use different origins. Seat rounds aft in the spider rings.
            float anchor = nose - mesh.bounds.max.z - 0.40f;
            float pitch = 0.772f;
            for (int i = 0; i < ChambersPerDrum; i++)
            {
                float angle = i * StepDegrees * Mathf.Deg2Rad;
                var visual = MakeRackRound(pivot, mesh, materials, "ChamberRound_" + i);
                visual.transform.localPosition = new Vector3(pitch * Mathf.Cos(angle), pitch * Mathf.Sin(angle), anchor);
                _rackModels[side][i] = visual;
                VanillaDrumTorpedoesMountedCount++;
            }
            _tubeModels[side] = MakeRackRound(transform, mesh, materials, isLeft ? "TubeRound_L" : "TubeRound_R");
            foreach (var renderer in pivot.GetComponentsInChildren<MeshRenderer>(true))
                if (renderer.name.StartsWith("Torpedoes_", StringComparison.OrdinalIgnoreCase)) renderer.enabled = false;
            return true;
        }

        private static GameObject MakeRackRound(Transform parent, Mesh mesh, Material[] materials, string name)
        {
            var model = new GameObject(name);
            model.transform.SetParent(parent, false);
            model.AddComponent<MeshFilter>().sharedMesh = mesh;
            model.AddComponent<MeshRenderer>().sharedMaterials = materials;
            return model;
        }

        private void AnimateFeed(int side)
        {
            int slot = _loadedModelSlot[side];
            if (_displayModelSlot[side] != slot && _rackModels[side][slot] != null)
            {
                var old = _tubeModels[side];
                if (old != null) { old.SetActive(false); Destroy(old); }
                _tubeModels[side] = Instantiate(_rackModels[side][slot], transform, false);
                _tubeModels[side].name = side == 0 ? "R2_TubeRound_L" : "R2_TubeRound_R";
                _displayModelSlot[side] = slot;
            }
            var model = _tubeModels[side];
            var muzzle = side == 0 ? leftMuzzle : rightMuzzle;
            if (model == null || muzzle == null) return;
            var tube = side == 0 ? LeftTube : RightTube;
            model.SetActive(tube != TechType.None);
            if (tube == TechType.None) return;
            var destination = transform.InverseTransformPoint(muzzle.position - muzzle.forward * 0.6f);
            float t = 1f - FeedRemaining(side == 0) / PerTubeCooldown;
            if (_pendingFeedOrigin[side] >= 0)
            {
                var source = _rackModels[side][_pendingFeedOrigin[side]];
                if (source != null)
                {
                    _feedOrigin[side] = transform.InverseTransformPoint(source.transform.position);
                    _pendingFeedOrigin[side] = -1;
                }
            }
            var origin = _feedOrigin[side];
            var aligned = new Vector3(destination.x, destination.y, origin.z);
            model.transform.localPosition = t < 0.35f
                ? Vector3.Lerp(origin, aligned, Mathf.SmoothStep(0f, 1f, t / 0.35f))
                : Vector3.Lerp(aligned, destination, Mathf.SmoothStep(0f, 1f, (t - 0.35f) / 0.65f));
            model.transform.rotation = muzzle.rotation;
        }

        public int AmmoRevision { get; private set; }
        internal int LaunchSoundsPlayed { get; private set; }

        internal int VisibleRackSlots()
        {
            int count = 0;
            for (int side = 0; side < 2; side++)
            {
                foreach (var slot in _rackModels[side])
                {
                    if (slot == null || !slot.activeInHierarchy) continue;
                    foreach (var renderer in slot.GetComponentsInChildren<MeshRenderer>())
                    {
                        if (!renderer.enabled) continue;
                        count++;
                        break;
                    }
                }
            }
            return count;
        }

        private void SyncDrumTorpedoVisuals()
        {
            AmmoRevision++;
            for (int i = 0; i < ChambersPerDrum; i++)
            {
                if (_rackModels[0][i] != null) _rackModels[0][i].SetActive(_leftChambers[i] != TechType.None);
                if (_rackModels[1][i] != null) _rackModels[1][i].SetActive(_rightChambers[i] != TechType.None);
                if (_leftWhirlpoolVisuals[i] != null) _leftWhirlpoolVisuals[i].SetActive(_leftChambers[i] == TechType.WhirlpoolTorpedo);
                if (_leftGasVisuals[i] != null) _leftGasVisuals[i].SetActive(_leftChambers[i] == TechType.GasTorpedo || _leftChambers[i] == Explosive);
                if (_rightWhirlpoolVisuals[i] != null) _rightWhirlpoolVisuals[i].SetActive(_rightChambers[i] == TechType.WhirlpoolTorpedo);
                if (_rightGasVisuals[i] != null) _rightGasVisuals[i].SetActive(_rightChambers[i] == TechType.GasTorpedo || _rightChambers[i] == Explosive);
            }
        }

        private void DiscoverPivotsAndMuzzles()
        {
            var rig = GetComponent<AlfaSubRig>();
            if (rig != null)
            {
                if (leftDrumTransform == null) leftDrumTransform = rig.TorpedoDrumLeft;
                if (rightDrumTransform == null) rightDrumTransform = rig.TorpedoDrumRight;
                if (leftMuzzleCapTransform == null) leftMuzzleCapTransform = rig.TorpedoMuzzleCapLeft;
                if (rightMuzzleCapTransform == null) rightMuzzleCapTransform = rig.TorpedoMuzzleCapRight;
                if (leftMuzzle == null) leftMuzzle = rig.TorpedoMuzzleLeft;
                if (rightMuzzle == null) rightMuzzle = rig.TorpedoMuzzleRight;
            }
            if (leftDrumTransform == null)
                leftDrumTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Drum_L");
            if (rightDrumTransform == null)
                rightDrumTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Drum_R");
            if (leftMuzzleCapTransform == null)
                leftMuzzleCapTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Muzzle_Cap_L");
            if (rightMuzzleCapTransform == null)
                rightMuzzleCapTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Muzzle_Cap_R");

            if (leftDrumTransform != null) _leftDrumBaseRot = leftDrumTransform.localRotation;
            if (rightDrumTransform != null) _rightDrumBaseRot = rightDrumTransform.localRotation;
            if (leftMuzzleCapTransform != null) _leftCapBaseRot = leftMuzzleCapTransform.localRotation;
            if (rightMuzzleCapTransform != null) _rightCapBaseRot = rightMuzzleCapTransform.localRotation;

            if (leftMuzzle == null)
            {
                var go = new GameObject("TorpedoMuzzle_L");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(2.4f, -1.3f, -2.8f);
                leftMuzzle = go.transform;
            }
            if (rightMuzzle == null)
            {
                var go = new GameObject("TorpedoMuzzle_R");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(2.4f, -1.3f, 2.8f);
                rightMuzzle = go.transform;
            }
        }

        private void CreateTorpedoBayInteractables()
        {
            // IT19-04: Seat BOTH drum loader triggers proud inboard of Solid_TorpedoBank (±1.205m -> inboard face at ±0.88m)
            // and register Starboard (+X) first so REAL-04 08_TorpedoLoader aims cleanly from the open center aisle!
            SpawnLoaderTrigger("Interact_TorpedoDrumLoader_R",
                NuclearPowerGridSystem.ShipToUnityLocal(17.0f, -1.3f, 1.55f),
                () => AlfaLoc.Pick(
                    $"Starboard 8-Chamber Torpedo Drum ({RightLoadedCount}/{ChambersPerDrum})",
                    $"右舷 8 联装左轮鱼雷弹鼓 ({RightLoadedCount}/{ChambersPerDrum})", $"Торпедный барабан правого борта ({RightLoadedCount}/{ChambersPerDrum})"),
                () => OpenDrumLoaderUI(false));

            SpawnLoaderTrigger("Interact_TorpedoDrumLoader_L",
                NuclearPowerGridSystem.ShipToUnityLocal(17.0f, -1.3f, -1.55f),
                () => AlfaLoc.Pick(
                    $"Port 8-Chamber Torpedo Drum ({LeftLoadedCount}/{ChambersPerDrum})",
                    $"左舷 8 联装左轮鱼雷弹鼓 ({LeftLoadedCount}/{ChambersPerDrum})", $"Торпедный барабан левого борта ({LeftLoadedCount}/{ChambersPerDrum})"),
                () => OpenDrumLoaderUI(true));
        }

        private void SpawnLoaderTrigger(string goName, Vector3 localPos, Func<string> dynamicLabel, Action onClick)
        {
            if (transform.Find(goName) != null) return;
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1.35f, 1.65f, 2.40f);
            NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
            var target = go.AddComponent<AlfaActionHandTarget>();
            target.dynamicHoverText = dynamicLabel;
            target.onClickAction = onClick;
        }

        private IEnumerator WarmTorpedoPrefabCache()
        {
            if (_decoyPrefab == null)
            {
                var request = CraftData.GetPrefabForTechTypeAsync(TechType.CyclopsDecoy,false);
                yield return request;
                _decoyPrefab = request.GetResult();
            }
            CoroutineTask<GameObject> seamothTask = CraftData.GetPrefabForTechTypeAsync(TechType.Seamoth, false);
            yield return seamothTask;
            GameObject seamothPrefab = seamothTask != null ? seamothTask.GetResult() : null;
            if (seamothPrefab != null)
            {
                var veh = seamothPrefab.GetComponent<Vehicle>();
                if (veh != null && veh.torpedoTypes != null)
                {
                    for (int i = 0; i < veh.torpedoTypes.Length; i++)
                    {
                        var tt = veh.torpedoTypes[i];
                        if (tt != null && tt.prefab != null)
                        {
                            CachedTorpedoPrefabs[tt.techType] = tt.prefab;
                            var native = tt.prefab.GetComponent<SeamothTorpedo>();
                            if (_launchSound == null && native != null) _launchSound = native.fireSound;
                        }
                    }
                }
            }
        }

        public void LoadAllChambers(TechType leftType = TechType.None, TechType rightType = TechType.None)
        {
            if (!_initialized) Initialize();
            if (leftType == TechType.None) leftType = Explosive != TechType.None ? Explosive : TechType.WhirlpoolTorpedo;
            if (rightType == TechType.None) rightType = leftType;
            LeftTube = leftType;
            RightTube = rightType;
            _lastLeftFireTime = _lastRightFireTime = -999f;
            _pendingFeedOrigin[0] = _pendingFeedOrigin[1] = -1;
            _loadedModelSlot[0] = _loadedModelSlot[1] = 0;
            for (int i = 0; i < ChambersPerDrum; i++)
            {
                _leftChambers[i] = (i % 2 == 0) ? leftType : rightType;
                _rightChambers[i] = (i % 2 == 0) ? rightType : leftType;
            }
            SyncDrumTorpedoVisuals();
        }

        public bool LoadTorpedo(bool isLeft, TechType torpedoType)
        {
            if (!_initialized) Initialize();
            if (torpedoType == TechType.None || Array.IndexOf(CompatibleAmmo(), torpedoType) < 0)
                return false;

            var chambers = isLeft ? _leftChambers : _rightChambers;
            int startIdx = isLeft ? LeftDrumIndex : RightDrumIndex;
            for (int offset = 0; offset < ChambersPerDrum; offset++)
            {
                int idx = (startIdx + offset) % ChambersPerDrum;
                if (chambers[idx] == TechType.None)
                {
                    chambers[idx] = torpedoType;
                    if ((isLeft ? LeftTube : RightTube) == TechType.None) _manualFeedSlot[isLeft ? 0 : 1] = idx;
                    SyncDrumTorpedoVisuals();
                    return true;
                }
            }
            return false;
        }

        public void LoadChamber(bool isLeft, int chamberIndex, TechType torpedoType)
        {
            if (!_initialized) Initialize();
            int idx = ((chamberIndex % ChambersPerDrum) + ChambersPerDrum) % ChambersPerDrum;
            var chambers = isLeft ? _leftChambers : _rightChambers;
            chambers[idx] = torpedoType;
            SyncDrumTorpedoVisuals();
        }

        /// <summary>
        /// Bridge hotkey handler invoked by AlfaSubController BroadcastMessage("FireNextTorpedo").
        /// </summary>
        public void FireNextTorpedo()
        {
            FireNext();
        }

        /// <summary>
        /// Fires one round, alternating between available tubes.
        /// The salvo parameter preserves the signature used by older callers.
        /// </summary>
        public bool FireNext(bool salvo = false, bool ignoreCooldown = false)
        {
            if (!_initialized) Initialize();

            bool primary = _nextAlternatingLeft;
            if (FireSide(primary, ignoreCooldown))
            {
                _nextAlternatingLeft = !primary;
                return true;
            }
            if (FireSide(!primary, ignoreCooldown))
            {
                _nextAlternatingLeft = primary;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Fires the next loaded chamber from the Port (isLeft=true) or Starboard (isLeft=false) 8-chamber revolver drum,
        /// advances the drum by exactly 45 degrees, hinges open the bow muzzle cap, and launches a real SeamothTorpedo.
        /// </summary>
        public bool FireSide(bool isLeft, bool ignoreCooldown = false)
        {
            if (!_initialized) Initialize();

            if (!ignoreCooldown && FeedRemaining(isLeft) > 0f)
                return false;

            var chambers = isLeft ? _leftChambers : _rightChambers;
            int currentIdx = isLeft ? LeftDrumIndex : RightDrumIndex;

            // Find next loaded chamber starting from current index (preferring SelectedAmmoFilter if set)
            int foundIdx = -1;
            if (SelectedAmmoFilter != TechType.None)
            {
                for (int offset = 0; offset < ChambersPerDrum; offset++)
                {
                    int idx = (currentIdx + offset) % ChambersPerDrum;
                    if (chambers[idx] == SelectedAmmoFilter)
                    {
                        foundIdx = idx;
                        break;
                    }
                }
            }
            if (foundIdx < 0)
            {
                for (int offset = 0; offset < ChambersPerDrum; offset++)
                {
                    int idx = (currentIdx + offset) % ChambersPerDrum;
                    if (chambers[idx] != TechType.None)
                    {
                        foundIdx = idx;
                        break;
                    }
                }
            }

            var torpedoType = isLeft ? LeftTube : RightTube;
            if ((IsDecoy(torpedoType) && _decoyPrefab == null) || (torpedoType != TechType.None && Payload(torpedoType) != Explosive && !IsDecoy(torpedoType) &&
                (!CachedTorpedoPrefabs.TryGetValue(Payload(torpedoType), out var prefab) || prefab == null ||
                 prefab.GetComponent<SeamothTorpedo>()?.explosionPrefab == null)))
            {
                if (Time.unscaledTime >= _nextPrefabRetryTime)
                {
                    _nextPrefabRetryTime = Time.unscaledTime + 2f;
                    StartCoroutine(WarmTorpedoPrefabCache());
                }
                ErrorMessage.AddMessage(AlfaLoc.Pick("Torpedo effect is loading.", "鱼雷效果资源尚未就绪。", "Торпеда готовится к пуску."));
                return false;
            }
            if (foundIdx < 0 && torpedoType == TechType.None)
            {
                ErrorMessage.AddMessage(isLeft
                    ? AlfaLoc.Pick("Port torpedo revolver drum empty!", "左舷鱼雷左轮弹鼓已空！", "Торпедный барабан левого борта пуст!")
                    : AlfaLoc.Pick("Starboard torpedo revolver drum empty!", "右舷鱼雷左轮弹鼓已空！", "Торпедный барабан правого борта пуст!"));
                return false;
            }

            if (torpedoType == TechType.None)
            {
                // A legacy drum can be loaded while its tube is empty. Finish a real feed cycle before it fires.
                PrimeTube(isLeft, foundIdx);
                return false;
            }
            int side = isLeft ? 0 : 1;
            var firedModel = _rackModels[side][_loadedModelSlot[side]] ?? _tubeModels[side];
            if (isLeft) LeftTube = TechType.None;
            else RightTube = TechType.None;
            if (foundIdx >= 0) FeedFromDrum(isLeft, foundIdx);
            if (isLeft)
            {
                _lastLeftFireTime = Time.time;
                _leftCapOpenTimer = 1.6f;
            }
            else
            {
                _lastRightFireTime = Time.time;
                _rightCapOpenTimer = 1.6f;
            }

            // Advance drum by 45 degrees (exact 1/8 revolution)
            SyncDrumTorpedoVisuals();

            TotalFiredCount++;
            TriggerMuzzleShockwaveBubbleRing(isLeft);
            StartCoroutine(LaunchVanillaTorpedoRoutine(isLeft, torpedoType, firedModel));
            string ammoLabel = AmmoName(torpedoType);
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                $"Fired {ammoLabel} ({(isLeft ? "PORT" : "STBD")} Tube) | Remaining: {TotalLoadedTorpedoes}/18",
                $"发射{ammoLabel}（{(isLeft ? "左舷" : "右舷")}发射管）| 剩余备弹: {TotalLoadedTorpedoes}/18", $"Пуск: {ammoLabel} ({(isLeft ? "левый" : "правый")} борт). Осталось: {TotalLoadedTorpedoes}/18"));
            return true;
        }

        /// <summary>
        /// [B2-04] Cycles revolver drums between WhirlpoolTorpedo and GasTorpedo (`[Y]` hotkey while piloting).
        /// </summary>
        public bool CycleNextAmmoType()
        {
            if (!_initialized) Initialize();

            var types = CompatibleAmmo();
            int start = Array.IndexOf(types, SelectedAmmoFilter);
            TechType nextType = TechType.None;
            for (int i = 1; i <= types.Length; i++)
            {
                var type = types[(start + i) % types.Length];
                if (type != TechType.None && (Array.IndexOf(_leftChambers, type) >= 0 ||
                    Array.IndexOf(_rightChambers, type) >= 0 || LeftTube == type || RightTube == type))
                {
                    nextType = type;
                    break;
                }
            }
            if (nextType == TechType.None) return false;
            SelectedAmmoFilter = nextType;
            AlignDrumToAmmoType(true, nextType);
            AlignDrumToAmmoType(false, nextType);
            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            string name = AmmoName(nextType);
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                $"[ALFA-705] Revolver drums indexed to: {name}",
                $"[阿尔法-705] 左轮鱼雷弹鼓已切弹就位：{name}", $"Выбран боеприпас: {name}"));
            return true;
        }

        private void PrimeTube(bool isLeft, int index)
        {
            FeedFromDrum(isLeft, index);
            if (isLeft) _lastLeftFireTime = Time.time;
            else _lastRightFireTime = Time.time;
            SyncDrumTorpedoVisuals();
        }

        private void ProcessManualFeed(int side)
        {
            int slot = _manualFeedSlot[side];
            if (slot < 0) return;
            _manualFeedSlot[side] = -1;
            bool left = side == 0;
            var chambers = left ? _leftChambers : _rightChambers;
            if ((left ? LeftTube : RightTube) != TechType.None) return;
            if (chambers[slot] == TechType.None) slot = Array.FindIndex(chambers, ammo => ammo != TechType.None);
            if (slot >= 0) PrimeTube(left, slot);
        }

        private void FeedFromDrum(bool isLeft, int index)
        {
            var chambers = isLeft ? _leftChambers : _rightChambers;
            var ammo = chambers[index];
            chambers[index] = TechType.None;
            int side = isLeft ? 0 : 1;
            if (isLeft) LeftTube = ammo;
            else RightTube = ammo;
            _loadedModelSlot[side] = index;
            var model = _rackModels[side][index];
            _pendingFeedOrigin[side] = model == null ? index : -1;
            if (model != null)
            {
                _feedOrigin[side] = transform.InverseTransformPoint(model.transform.position);
            }

            var container = isLeft ? LeftDrumContainer : RightDrumContainer;
            if (container != null && container.GetCount(ammo) > 0)
            {
                var item = container.GetItems(ammo)[0].item;
                _syncingContainer = true;
                try { container.RemoveItem(item); }
                finally { _syncingContainer = false; }
                if (item != null) Destroy(item.gameObject);
            }
            int current = isLeft ? LeftDrumIndex : RightDrumIndex;
            int steps = ((index - current + ChambersPerDrum) % ChambersPerDrum) + 1;
            for (int i = 0; i < steps; i++) AdvanceDrum(isLeft);
        }

        private void AlignDrumToAmmoType(bool isLeft, TechType want)
        {
            var chambers = isLeft ? _leftChambers : _rightChambers;
            int cur = isLeft ? LeftDrumIndex : RightDrumIndex;
            for (int offset = 0; offset < ChambersPerDrum; offset++)
            {
                int idx = (cur + offset) % ChambersPerDrum;
                if (chambers[idx] == want)
                {
                    float stepAngle = 360f / Mathf.Max(1, chambersPerDrum);
                    if (isLeft)
                    {
                        LeftDrumIndex = idx;
                        _leftTargetAngle += offset * stepAngle;
                    }
                    else
                    {
                        RightDrumIndex = idx;
                        _rightTargetAngle += offset * stepAngle;
                    }
                    return;
                }
            }
        }

        private void TriggerMuzzleShockwaveBubbleRing(bool isLeft)
        {
            EnsureMuzzleBubbleRings();
            ParticleSystem ps = isLeft ? _leftMuzzleRingPs : _rightMuzzleRingPs;
            if (ps != null)
            {
                ps.Clear(true);
                ps.Play(true);
            }
        }

        private void EnsureMuzzleBubbleRings()
        {
            if (_sharedMuzzleRingMat == null)
            {
                _sharedMuzzleRingMat = AlfaSubController.CreateSafeParticleMaterial(
                    "Alfa_TorpedoMuzzleShockRing_Mat", new Color(0.75f, 0.95f, 1.0f, 0.72f), true);
            }
            if (_leftMuzzleRingPs == null && leftMuzzle != null)
                _leftMuzzleRingPs = BuildMuzzleBubbleRing("TorpedoShockRing_L", leftMuzzle);
            if (_rightMuzzleRingPs == null && rightMuzzle != null)
                _rightMuzzleRingPs = BuildMuzzleBubbleRing("TorpedoShockRing_R", rightMuzzle);
        }

        private ParticleSystem BuildMuzzleBubbleRing(string name, Transform muzzleParent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(muzzleParent, false);
            go.transform.localPosition = new Vector3(0f, 0f, 0.45f);
            go.transform.localRotation = Quaternion.identity;

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.duration = 0.65f;
            main.maxParticles = 36;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.90f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2.4f, 4.2f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.22f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.72f, 0.96f, 1.0f, 0.80f),
                new Color(0.92f, 0.99f, 1.0f, 0.50f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 28) });

            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Donut;
            sh.radius = 0.42f;
            sh.donutRadius = 0.08f;

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(new Color(0.75f, 0.96f, 1f), 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0f, 1f) });
            colLife.color = new ParticleSystem.MinMaxGradient(grad);

            var psr = go.GetComponent<ParticleSystemRenderer>();
            if (psr != null) psr.sharedMaterial = _sharedMuzzleRingMat;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        /// <summary>
        /// Advances the specified revolver drum by 1 chamber (45 degrees).
        /// </summary>
        public void AdvanceDrum(bool isLeft)
        {
            float stepAngle = 360f / Mathf.Max(1, chambersPerDrum);
            if (isLeft)
            {
                LeftDrumIndex = (LeftDrumIndex + 1) % chambersPerDrum;
                _leftTargetAngle += stepAngle;
            }
            else
            {
                RightDrumIndex = (RightDrumIndex + 1) % chambersPerDrum;
                _rightTargetAngle += stepAngle;
            }
        }

        private IEnumerator LaunchVanillaTorpedoRoutine(bool isLeft, TechType torpedoType, GameObject firedModel)
        {
            var payload = Payload(torpedoType);
            if (!IsDecoy(torpedoType) && payload != Explosive && !CachedTorpedoPrefabs.ContainsKey(payload))
            {
                yield return WarmTorpedoPrefabCache();
            }

            Transform muzzle = isLeft ? leftMuzzle : rightMuzzle;
            Vector3 launchDir = muzzle != null ? muzzle.forward : transform.forward;
            if (launchDir.sqrMagnitude < 0.001f) launchDir = transform.forward;
            launchDir.Normalize();
            Quaternion launchRot = Quaternion.LookRotation(launchDir, transform.up);

            // Place warhead nose cleanly emerging +2.15m forward of the bow muzzle lip so the full ~6.9m torpedo
            // visibly slides straight out of the open bow tube with zero cabin/hull clipping.
            Vector3 launchPos = muzzle != null
                ? muzzle.position + launchDir * 2.15f
                : transform.TransformPoint(NuclearPowerGridSystem.ShipToUnityLocal(0.5f, -1.3f, isLeft ? -2.8f : 2.8f));

            GameObject torpedoObj;
            CachedTorpedoPrefabs.TryGetValue(payload, out GameObject prefab);
            if (IsDecoy(torpedoType)) prefab = _decoyPrefab;
            if (prefab != null)
            {
                torpedoObj = Instantiate(prefab, launchPos, launchRot);
                torpedoObj.name = $"Alfa705_{torpedoType}_LiveProjectile";
                torpedoObj.SetActive(true);
                if (IsDecoy(torpedoType))
                {
                    var lure = torpedoObj.GetComponent<CyclopsDecoy>();
                    lure.launch = true;
                    lure.launchSpeed = 0f;
                    lure.noiseScalar = 2f;
                    Destroy(torpedoObj, TorpedoLifetime);
                }
            }
            else
            {
                // The custom round owns its effect. Stock ammo always uses its authored prefab.
                torpedoObj = new GameObject($"Alfa705_{torpedoType}_LiveProjectile");
                torpedoObj.transform.SetPositionAndRotation(launchPos, launchRot);
                var col = torpedoObj.AddComponent<SphereCollider>();
                col.radius = 0.32f;
                var rb = torpedoObj.AddComponent<Rigidbody>();
                rb.useGravity = false;
                rb.drag = 0f;
                rb.angularDrag = 0f;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                rb.isKinematic = true;
                col.isTrigger = true;
                torpedoObj.AddComponent<AlfaExplosiveImpact>().Initialize(transform, TorpedoLifetime,
                    shockOnly: torpedoType == AlfaWorkshop.Rounds[0]);
                if (torpedoType == AlfaWorkshop.Rounds[4])
                    AlfaCreaturePassEffect.Attach(torpedoObj);
            }

            // NEXT-06 (1): Replace tiny Seamoth dot visual with full-scale PBR 3D torpedo model cloned from the bow rack/drum!
            Transform visualModelTf = AttachFullRackTorpedoModel(torpedoObj, firedModel, torpedoType, out float tailLocalZ);

            var projRb = torpedoObj.GetComponent<Rigidbody>();
            var torpedo = torpedoObj.GetComponent<SeamothTorpedo>();
            var launchSound = torpedo != null && torpedo.fireSound != null ? torpedo.fireSound : _launchSound;
            if (torpedo != null) torpedo.fireSound = null;
            if (launchSound != null)
            {
                FMODUWE.PlayOneShot(launchSound, muzzle != null ? muzzle.position : launchPos, 1f);
                LaunchSoundsPlayed++;
            }
            var wf = torpedoObj.GetComponent<WorldForces>();
            if (wf != null)
            {
                wf.underwaterGravity = 0f;
                wf.aboveWaterGravity = 9.81f;
                wf.underwaterDrag = 0f;
                if (torpedo != null) wf.enabled = false;
            }

            IgnoreSubmarineCollisions(torpedoObj);

            if (torpedo != null)
            {
                // SeamothTorpedo inherits Bullet, whose Update() advances tr.position += tr.forward * (speed * dt)
                // and runs SphereCast impact checks. Lock Rigidbody kinematic with 0 velocity so PhysX never double-integrates!
                if (projRb != null)
                {
                    projRb.useGravity = false;
                    projRb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                    if (!projRb.isKinematic)
                    {
                        projRb.velocity = Vector3.zero;
                        projRb.angularVelocity = Vector3.zero;
                    }
                    projRb.isKinematic = true;
                }

                torpedo.speed = TorpedoLaunchSpeed;
                torpedo.homingTorpedo = false;
                torpedo.hitLayers |= (1 << LayerID.Default) | (1 << LayerID.TerrainCollider) | (1 << LayerID.NotUseable);
                torpedo.Shoot(launchPos, launchRot, TorpedoLaunchSpeed, TorpedoLifetime);
                torpedo.speed = TorpedoLaunchSpeed;

                if (projRb != null)
                {
                    projRb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                    if (!projRb.isKinematic)
                    {
                        projRb.velocity = Vector3.zero;
                        projRb.angularVelocity = Vector3.zero;
                    }
                    projRb.isKinematic = true;
                }
            }
            else if (projRb != null && payload != Explosive && !IsDecoy(torpedoType))
            {
                projRb.useGravity = false;
                projRb.drag = 0f;
                projRb.angularDrag = 0f;
                projRb.isKinematic = false;
                projRb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                projRb.velocity = launchDir * TorpedoLaunchSpeed;
            }

            // NEXT-06 (2): Attach high-visibility underwater supercavitation ribbon + twin-helix corkscrew + bubble plume wake (0.00 Mat/s!)
            SpawnTorpedoSupercavitationWake(torpedoObj.transform, tailLocalZ, torpedoType);
            AlfaUnderwaterEffects.Eject(muzzle != null ? muzzle.position : launchPos, launchRot, _sharedWakeBubbleMat, _sharedWakeVapourMat);
            var impactVisual = torpedoObj.GetComponent<AlfaExplosiveImpact>();
            if (impactVisual)
            {
                impactVisual.BubbleMaterial = _sharedWakeBubbleMat;
                impactVisual.VapourMaterial = _sharedWakeVapourMat;
            }

            // NEXT-06 (3 & 4): Attach live Pilot Reticle Beam-Riding Guidance at exact 30 m/s cruise speed
            // (with automatic fallback to acoustic lock target when fired outside pilot mode).
            Transform fallbackAcousticTarget = AcquireAcousticHomingTarget(launchPos, launchDir, out _);
            var beamGuidance = torpedoObj.AddComponent<AlfaBeamRidingTorpedoGuidance>();
            beamGuidance.Initialize(this, visualModelTf, fallbackAcousticTarget, TorpedoLaunchSpeed, TorpedoLifetime);

            LastFiredTorpedo = torpedoObj;
            OnTorpedoFired?.Invoke(isLeft, torpedoType, torpedoObj);
        }

        /// <summary>
        /// NEXT-06: Resolves the live pilot crosshair aiming ray (beamOrigin + beamDir) and world aim target point
        /// whenever the player is piloting (compatible with AR Dome free mouse-look, Seamoth Flight Mode, and External Cameras!).
        /// Uses preallocated RaycastNonAlloc skipping all submarine/player/torpedo colliders -> 0 GC!
        /// </summary>
        public bool TryGetPilotGuidanceBeam(Transform activeTorpedo, out Vector3 beamOrigin, out Vector3 beamDir, out Vector3 aimWorldPoint)
        {
            beamOrigin = Vector3.zero;
            beamDir = Vector3.forward;
            aimWorldPoint = Vector3.zero;

            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            bool isPilotingNow = (_subController != null && _subController.IsPiloting) ||
                                 (_subController != null && _subController.ARDomeController != null && _subController.ARDomeController.IsPlayerSeated);
            if (!isPilotingNow) return false;

            Camera aimCam = null;
            if (_subController != null && _subController.ExternalCameras != null && _subController.ExternalCameras.IsViewingCamera)
            {
                int camIdx = _subController.ExternalCameras.ActiveCameraIndex;
                var mounts = _subController.ExternalCameras.CameraMounts;
                if (mounts != null && camIdx >= 0 && camIdx < mounts.Length && mounts[camIdx] != null)
                {
                    aimCam = mounts[camIdx].CameraComponent;
                }
            }
            if (aimCam == null)
            {
                aimCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            }
            if (aimCam == null) return false;

            beamOrigin = aimCam.transform.position;
            beamDir = aimCam.transform.forward;
            if (beamDir.sqrMagnitude < 0.0001f) beamDir = transform.forward;
            beamDir.Normalize();

            const float maxAimRange = 450f;
            int mask = ~((1 << LayerID.Player) | (1 << LayerID.Trigger) | (1 << LayerID.Useable));
            int hitCount = Physics.RaycastNonAlloc(beamOrigin, beamDir, _aimRayHitBuffer, maxAimRange, mask, QueryTriggerInteraction.Ignore);

            float bestDist = maxAimRange;
            Transform playerTf = Player.main != null ? Player.main.transform : null;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit rh = _aimRayHitBuffer[i];
                if (rh.collider == null || rh.transform == null) continue;
                if (rh.distance < 6.0f) continue;
                if (rh.transform == transform || rh.transform.IsChildOf(transform)) continue;
                if (activeTorpedo != null && (rh.transform == activeTorpedo || rh.transform.IsChildOf(activeTorpedo))) continue;
                if (playerTf != null && (rh.transform == playerTf || rh.transform.IsChildOf(playerTf))) continue;
                if (rh.distance < bestDist)
                {
                    bestDist = rh.distance;
                }
            }

            aimWorldPoint = beamOrigin + beamDir * bestDist;
            return true;
        }

        private Transform AttachFullRackTorpedoModel(GameObject torpedoObj, GameObject tube, TechType torpedoType, out float tailLocalZ)
        {
            tailLocalZ = -6.45f;
            if (torpedoObj == null) return null;

            // Hide vanilla tiny Seamoth dot/capsule renderers & micro particle emitters without breaking [RequireComponent]
            Renderer[] existingRends = torpedoObj.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < existingRends.Length; i++)
            {
                Renderer r = existingRends[i];
                if (r != null) r.enabled = false;
            }
            ParticleSystem[] existingPs = torpedoObj.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < existingPs.Length; i++)
            {
                if (existingPs[i] != null)
                {
                    existingPs[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }

            // The loaded tube already holds a single authored rack round. Copy that visual
            // hierarchy as a unit, preserving its four parts and their shared materials.
            // The caller captured the firing slot before the next round entered the tube.
            if (tube != null)
            {
                var visual = Instantiate(tube, torpedoObj.transform, false);
                visual.name = "Alfa_RackTorpedo_3DModel";
                var parentScale = torpedoObj.transform.lossyScale;
                var rackScale = tube.transform.lossyScale;
                visual.transform.localScale = new Vector3(rackScale.x / parentScale.x,
                    rackScale.y / parentScale.y, rackScale.z / parentScale.z);
                visual.transform.localRotation = Quaternion.identity;
                visual.transform.localPosition = Vector3.zero;
                visual.SetActive(true);
                float nose = float.NegativeInfinity;
                float tail = float.PositiveInfinity;
                foreach (var part in visual.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (part.sharedMesh == null) continue;
                    var bounds = part.sharedMesh.bounds;
                    var matrix = torpedoObj.transform.worldToLocalMatrix * part.transform.localToWorldMatrix;
                    float center = matrix.MultiplyPoint3x4(bounds.center).z;
                    float extent = Mathf.Abs(matrix.m20) * bounds.extents.x
                        + Mathf.Abs(matrix.m21) * bounds.extents.y + Mathf.Abs(matrix.m22) * bounds.extents.z;
                    tail = Mathf.Min(tail, center - extent);
                    nose = Mathf.Max(nose, center + extent);
                }
                if (nose > tail)
                {
                    visual.transform.localPosition = Vector3.back * nose;
                    tailLocalZ = tail - nose;
                    return visual.transform;
                }
                visual.SetActive(false);
                Destroy(visual);
            }
            EnsureRackTorpedoProjectileMesh(torpedoType, out Mesh rackMesh, out Material[] rackMats, out float extractedTailZ);

            var modelGo = new GameObject("Alfa_RackTorpedo_3DModel");
            modelGo.transform.SetParent(torpedoObj.transform, false);
            modelGo.transform.localPosition = Vector3.zero;
            modelGo.transform.localRotation = Quaternion.identity;
            modelGo.transform.localScale = Vector3.one;

            if (rackMesh != null && rackMats != null && rackMats.Length > 0)
            {
                tailLocalZ = extractedTailZ;
                var mf = modelGo.AddComponent<MeshFilter>();
                mf.sharedMesh = rackMesh;
                var mr = modelGo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = rackMats;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;
                return modelGo.transform;
            }

            // Procedural heavy-caliber multi-part torpedo fallback if drum meshes were absent
            if (_fallbackTorpedoBodyMat == null)
            {
                _fallbackTorpedoBodyMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.88f, 0.91f, 0.94f), false);
            }
            if (_fallbackTorpedoAccentMat == null)
            {
                Color warheadCol = torpedoType == TechType.WhirlpoolTorpedo
                    ? new Color(0.12f, 0.92f, 1.0f)
                    : new Color(0.92f, 0.24f, 0.14f);
                _fallbackTorpedoAccentMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, warheadCol, false, warheadCol, 1.15f);
            }

            var bodyGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            bodyGo.name = "HeavyTorpedo_Hull";
            bodyGo.transform.SetParent(modelGo.transform, false);
            bodyGo.transform.localPosition = new Vector3(0f, 0f, -3.05f);
            bodyGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            bodyGo.transform.localScale = new Vector3(0.58f, 3.45f, 0.58f);
            var bCol = bodyGo.GetComponent<Collider>();
            if (bCol != null) Destroy(bCol);
            var bRen = bodyGo.GetComponent<Renderer>();
            if (bRen != null) bRen.sharedMaterial = _fallbackTorpedoBodyMat;

            var bandGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            bandGo.name = "HeavyTorpedo_WarheadBand";
            bandGo.transform.SetParent(modelGo.transform, false);
            bandGo.transform.localPosition = new Vector3(0f, 0f, -0.55f);
            bandGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            bandGo.transform.localScale = new Vector3(0.59f, 0.35f, 0.59f);
            var wCol = bandGo.GetComponent<Collider>();
            if (wCol != null) Destroy(wCol);
            var wRen = bandGo.GetComponent<Renderer>();
            if (wRen != null) wRen.sharedMaterial = _fallbackTorpedoAccentMat;

            tailLocalZ = -6.45f;
            return modelGo.transform;
        }

        private void EnsureRackTorpedoProjectileMesh(TechType torpedoType, out Mesh outMesh, out Material[] outMats, out float outTailZ)
        {
            bool wantVortex = torpedoType == TechType.WhirlpoolTorpedo;
            if (wantVortex && _vortexRackTorpedoMesh != null && _vortexRackTorpedoMats != null)
            {
                outMesh = _vortexRackTorpedoMesh;
                outMats = _vortexRackTorpedoMats;
                outTailZ = _vortexTailLocalZ;
                return;
            }
            if (!wantVortex && _gasRackTorpedoMesh != null && _gasRackTorpedoMats != null)
            {
                outMesh = _gasRackTorpedoMesh;
                outMats = _gasRackTorpedoMats;
                outTailZ = _gasTailLocalZ;
                return;
            }

            DiscoverPivotsAndMuzzles();
            Transform drumSource = leftDrumTransform != null ? leftDrumTransform : rightDrumTransform;
            if (drumSource != null && TryExtractSingleRackTorpedoFromDrum(drumSource, wantVortex, out Mesh builtMesh, out Material[] builtMats, out float tailZ))
            {
                if (wantVortex)
                {
                    _vortexRackTorpedoMesh = builtMesh;
                    _vortexRackTorpedoMats = builtMats;
                    _vortexTailLocalZ = tailZ;
                }
                else
                {
                    _gasRackTorpedoMesh = builtMesh;
                    _gasRackTorpedoMats = builtMats;
                    _gasTailLocalZ = tailZ;
                }
                outMesh = builtMesh;
                outMats = builtMats;
                outTailZ = tailZ;
                return;
            }

            outMesh = null;
            outMats = null;
            outTailZ = -6.45f;
        }

        /// <summary>
        /// Extracts a single complete multi-material 3D torpedo mesh directly from the bow revolver drum / rack
        /// (`Torpedoes_Body_*`, `Torpedoes_TailFins_*`, `Torpedoes_TrimBands_*`, `Torpedoes_Warhead_*`, or refined variants),
        /// preserving all original PBR sharedMaterials (0 Material clones -> 0.00 Mat/s!) and aligning +Z to flight nose.
        /// Compatible with both thickened refined torpedo meshes and baseline meshes (auto-ensuring heavy caliber if unthickened).
        /// </summary>
        private static bool TryExtractSingleRackTorpedoFromDrum(
            Transform drumPivot,
            bool wantVortex,
            out Mesh resultMesh,
            out Material[] resultMats,
            out float tailLocalZ)
        {
            resultMesh = null;
            resultMats = null;
            tailLocalZ = -6.45f;
            if (drumPivot == null) return false;

            try
            {
                MeshFilter[] filters = drumPivot.GetComponentsInChildren<MeshFilter>(true);
                if (filters == null || filters.Length == 0) return false;

                var candidateParts = new List<KeyValuePair<MeshFilter, MeshRenderer>>(8);
                MeshFilter specificWarheadMf = null;

                for (int i = 0; i < filters.Length; i++)
                {
                    MeshFilter mf = filters[i];
                    if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                    if (mf.transform.name.StartsWith("Vanilla_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (mf.transform.parent != null && mf.transform.parent.name == "VanillaRevolverTorpedoes") continue;

                    string n = mf.gameObject.name;
                    bool isTorpPart = n.StartsWith("Torpedoes_", StringComparison.OrdinalIgnoreCase) ||
                                      n.IndexOf("Torpedo_Body", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Torpedo_Tail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Torpedo_Trim", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Torpedo_Warhead", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Torpedo_Prop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Torpedo_Fin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Torpedo_Nose", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      n.IndexOf("Refined_Torpedo", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (!isTorpPart) continue;
                    if (n.IndexOf("Drum", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("DriveGear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Cradle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Roller", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Tube", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Muzzle", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    bool isVortexWarhead = n.IndexOf("Warhead_Vortex", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isGasWarhead = n.IndexOf("Warhead_Gas", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (wantVortex && isGasWarhead) continue;
                    if (!wantVortex && isVortexWarhead) continue;

                    MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                    if (mr == null || mr.sharedMaterials == null || mr.sharedMaterials.Length == 0) continue;

                    candidateParts.Add(new KeyValuePair<MeshFilter, MeshRenderer>(mf, mr));
                    if ((wantVortex && isVortexWarhead) || (!wantVortex && isGasWarhead))
                    {
                        specificWarheadMf = mf;
                    }
                }

                if (candidateParts.Count == 0) return false;

                // Determine which 45-degree chamber sector contains a complete torpedo + matching warhead
                float sectorDeg = wantVortex ? 45f : 0f;
                MeshFilter probeMf = specificWarheadMf != null ? specificWarheadMf : candidateParts[0].Key;
                Matrix4x4 drumWorldToLocal = drumPivot.worldToLocalMatrix;
                {
                    Vector3[] pv = probeMf.sharedMesh.vertices;
                    Matrix4x4 pRel = drumWorldToLocal * probeMf.transform.localToWorldMatrix;
                    int bestCount = 0;
                    for (int s = 0; s < 8; s++)
                    {
                        float testDeg = s * 45f;
                        int cnt = 0;
                        int step = Mathf.Max(1, pv.Length / 512);
                        for (int vi = 0; vi < pv.Length; vi += step)
                        {
                            Vector3 dp = pRel.MultiplyPoint3x4(pv[vi]);
                            float r = Mathf.Sqrt(dp.x * dp.x + dp.y * dp.y);
                            if (r > 0.18f)
                            {
                                float ang = Mathf.Atan2(dp.y, dp.x) * Mathf.Rad2Deg;
                                if (Mathf.Abs(Mathf.DeltaAngle(ang, testDeg)) <= 22.0f) cnt++;
                            }
                        }
                        if (cnt > bestCount)
                        {
                            bestCount = cnt;
                            sectorDeg = testDeg;
                        }
                    }
                }

                Quaternion unspinRot = Quaternion.Euler(0f, 0f, -sectorDeg);
                var matList = new List<Material>(8);
                var submeshTris = new List<List<int>>(8);
                var outVerts = new List<Vector3>(6000);
                var outNormals = new List<Vector3>(6000);
                var outUvs = new List<Vector2>(6000);

                for (int p = 0; p < candidateParts.Count; p++)
                {
                    MeshFilter mf = candidateParts[p].Key;
                    MeshRenderer mr = candidateParts[p].Value;
                    Mesh sm = mf.sharedMesh;
                    Vector3[] sv = sm.vertices;
                    Vector3[] sn = sm.normals;
                    Vector2[] suv = sm.uv;
                    bool hasNormals = sn != null && sn.Length == sv.Length;
                    bool hasUvs = suv != null && suv.Length == sv.Length;

                    Matrix4x4 toDrum = drumWorldToLocal * mf.transform.localToWorldMatrix;
                    Bounds b = sm.bounds;
                    Vector3 bMin = toDrum.MultiplyPoint3x4(b.min);
                    Vector3 bMax = toDrum.MultiplyPoint3x4(b.max);
                    bool isMultiSectorRing = (Mathf.Min(bMin.x, bMax.x) < -0.22f && Mathf.Max(bMin.x, bMax.x) > 0.22f) ||
                                             (Mathf.Min(bMin.y, bMax.y) < -0.22f && Mathf.Max(bMin.y, bMax.y) > 0.22f);

                    Material[] sharedMats = mr.sharedMaterials;
                    int subCount = Mathf.Min(sm.subMeshCount, sharedMats.Length);
                    var vertRemap = new Dictionary<int, int>(1024);

                    for (int s = 0; s < subCount; s++)
                    {
                        Material mat = sharedMats[s];
                        if (mat == null) continue;

                        int[] tris = sm.GetTriangles(s);
                        if (tris == null || tris.Length < 3) continue;

                        int matSlot = matList.IndexOf(mat);
                        if (matSlot < 0)
                        {
                            matSlot = matList.Count;
                            matList.Add(mat);
                            submeshTris.Add(new List<int>(1024));
                        }
                        List<int> dstTris = submeshTris[matSlot];

                        for (int t = 0; t + 2 < tris.Length; t += 3)
                        {
                            int i0 = tris[t];
                            int i1 = tris[t + 1];
                            int i2 = tris[t + 2];
                            Vector3 p0 = toDrum.MultiplyPoint3x4(sv[i0]);
                            Vector3 p1 = toDrum.MultiplyPoint3x4(sv[i1]);
                            Vector3 p2 = toDrum.MultiplyPoint3x4(sv[i2]);

                            if (isMultiSectorRing)
                            {
                                Vector3 c = (p0 + p1 + p2) * (1f / 3f);
                                float r = Mathf.Sqrt(c.x * c.x + c.y * c.y);
                                if (r < 0.16f) continue;
                                float ang = Mathf.Atan2(c.y, c.x) * Mathf.Rad2Deg;
                                if (Mathf.Abs(Mathf.DeltaAngle(ang, sectorDeg)) > 22.2f) continue;
                            }

                            int ni0 = MapTorpedoVert(i0, p0);
                            int ni1 = MapTorpedoVert(i1, p1);
                            int ni2 = MapTorpedoVert(i2, p2);
                            dstTris.Add(ni0);
                            dstTris.Add(ni1);
                            dstTris.Add(ni2);
                        }

                        int MapTorpedoVert(int origIdx, Vector3 drumPt)
                        {
                            if (vertRemap.TryGetValue(origIdx, out int mapped)) return mapped;
                            int newIdx = outVerts.Count;
                            vertRemap[origIdx] = newIdx;
                            outVerts.Add(unspinRot * drumPt);
                            if (hasNormals)
                            {
                                Vector3 dn = toDrum.MultiplyVector(sn[origIdx]).normalized;
                                outNormals.Add(unspinRot * dn);
                            }
                            else
                            {
                                outNormals.Add(Vector3.up);
                            }
                            outUvs.Add(hasUvs ? suv[origIdx] : Vector2.zero);
                            return newIdx;
                        }
                    }
                }

                if (outVerts.Count < 24 || matList.Count == 0) return false;

                Vector3 minV = outVerts[0];
                Vector3 maxV = outVerts[0];
                for (int i = 1; i < outVerts.Count; i++)
                {
                    Vector3 v = outVerts[i];
                    if (v.x < minV.x) minV.x = v.x;
                    if (v.y < minV.y) minV.y = v.y;
                    if (v.z < minV.z) minV.z = v.z;
                    if (v.x > maxV.x) maxV.x = v.x;
                    if (v.y > maxV.y) maxV.y = v.y;
                    if (v.z > maxV.z) maxV.z = v.z;
                }

                float lengthZ = maxV.z - minV.z;
                float diamXY = Mathf.Max(maxV.x - minV.x, maxV.y - minV.y);
                if (lengthZ < 0.5f || diamXY < 0.05f) return false;

                // NEXT-06: Preserve exact torpedo length; if the source mesh has not yet been thickened by art variant
                // (diam < 7.8% of length, e.g. baseline 0.42m on 6.90m body), thicken radially to a robust ~590mm caliber!
                float radialScale = 1.0f;
                float minDesiredDiam = lengthZ * 0.078f;
                if (diamXY < minDesiredDiam)
                {
                    radialScale = Mathf.Clamp((lengthZ * 0.086f) / diamXY, 1.0f, 1.55f);
                }

                float centerX = 0.5f * (minV.x + maxV.x);
                float centerY = 0.5f * (minV.y + maxV.y);
                float noseAnchorZ = maxV.z - Mathf.Min(0.38f, lengthZ * 0.08f);

                for (int i = 0; i < outVerts.Count; i++)
                {
                    Vector3 v = outVerts[i];
                    outVerts[i] = new Vector3(
                        (v.x - centerX) * radialScale,
                        (v.y - centerY) * radialScale,
                        v.z - noseAnchorZ);
                }

                tailLocalZ = minV.z - noseAnchorZ;

                var finalMats = new List<Material>(matList.Count);
                var finalSubTris = new List<int[]>(matList.Count);
                for (int s = 0; s < matList.Count; s++)
                {
                    if (submeshTris[s].Count >= 3)
                    {
                        finalMats.Add(matList[s]);
                        finalSubTris.Add(submeshTris[s].ToArray());
                    }
                }
                if (finalMats.Count == 0) return false;

                resultMesh = new Mesh
                {
                    name = wantVortex ? "Alfa705_RackTorpedo_Vortex_Mesh" : "Alfa705_RackTorpedo_Gas_Mesh",
                    indexFormat = outVerts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
                };
                resultMesh.SetVertices(outVerts);
                resultMesh.SetNormals(outNormals);
                resultMesh.SetUVs(0, outUvs);
                resultMesh.subMeshCount = finalSubTris.Count;
                for (int s = 0; s < finalSubTris.Count; s++)
                {
                    resultMesh.SetTriangles(finalSubTris[s], s, calculateBounds: false);
                }
                resultMesh.RecalculateBounds();
                if (radialScale > 1.01f)
                {
                    resultMesh.RecalculateNormals();
                }
                resultMesh.RecalculateTangents();
                resultMats = finalMats.ToArray();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AlfaTorpedo] Rack torpedo mesh extraction fallback: {ex.Message}");
                return false;
            }
        }

        private Material _sharedWakeVapourMat;
        private Texture2D _sharedWakeVapourTex;

        private void EnsureSharedWakeMaterials()
        {
            if (_sharedWakeRibbonTex == null)
            {
                const int w = 64;
                const int h = 32;
                _sharedWakeRibbonTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = "Alfa_TorpedoSupercavitationRibbon_Tex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                var px = new Color32[w * h];
                for (int y = 0; y < h; y++)
                {
                    float v = (y + 0.5f) / h;
                    float distFromCenter = Mathf.Abs(v - 0.5f) * 2f; // 0 at center, 1 at edge
                    float core = Mathf.Pow(Mathf.Clamp01(1f - distFromCenter), 1.45f);
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        float headBoost = Mathf.Lerp(1.0f, 0.72f, u);
                        byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(core * headBoost * 255f), 0, 255);
                        px[y * w + x] = new Color32(255, 255, 255, a);
                    }
                }
                _sharedWakeRibbonTex.SetPixels32(px);
                _sharedWakeRibbonTex.Apply(false, false);
            }

            if (_sharedWakeBubbleTex == null)
            {
                const int sz = 32;
                _sharedWakeBubbleTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
                {
                    name = "Alfa_TorpedoWakeBubbleDisc_Tex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                var px = new Color32[sz * sz];
                float half = sz * 0.5f;
                for (int y = 0; y < sz; y++)
                {
                    for (int x = 0; x < sz; x++)
                    {
                        float dx = (x + 0.5f - half) / half;
                        float dy = (y + 0.5f - half) / half;
                        float r = Mathf.Sqrt(dx * dx + dy * dy);
                        // Crisp bubble rim + translucent center
                        float softDisc = Mathf.Clamp01((1f - r) * 2.2f);
                        float rimBoost = Mathf.Exp(-Mathf.Pow((r - 0.68f) / 0.18f, 2f)) * 0.45f;
                        float glint = Mathf.Exp(-45f * ((dx + 0.36f) * (dx + 0.36f) + (dy - 0.46f) * (dy - 0.46f)));
                        float alpha = r > 1f ? 0f : Mathf.Clamp01(softDisc * 0.15f + rimBoost * (0.6f + dy * 0.45f) + glint * 0.9f);
                        px[y * sz + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                    }
                }
                _sharedWakeBubbleTex.SetPixels32(px);
                _sharedWakeBubbleTex.Apply(false, false);
            }

            Shader wakeShader = Shader.Find("Sprites/Default")
                             ?? Shader.Find("Particles/Alpha Blended")
                             ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended");

            if (!_sharedWakeVapourMat)
            {
                const int side = 64;
                _sharedWakeVapourTex = new Texture2D(side, side, TextureFormat.RGBA32, false);
                _sharedWakeVapourTex.wrapMode = TextureWrapMode.Clamp;
                var pixels = new Color32[side * side];
                for (int i = 0; i < pixels.Length; i++)
                {
                    float x = (i % side + 0.5f) / side * 2f - 1f;
                    float y = (i / side + 0.5f) / side * 2f - 1f;
                    float grain = 0.64f * Mathf.PerlinNoise(7f + x * 3f, 11f + y * 3f)
                                + 0.36f * Mathf.PerlinNoise(23f + x * 8f, 2f + y * 8f);
                    float alpha = Mathf.Clamp01((0.94f - x*x - y*y + (grain - 0.5f) * 0.58f) * 1.52f) * grain;
                    byte shade = (byte)(135 + 120 * Mathf.Clamp01(grain + y * 0.25f));
                    pixels[i] = new Color32(shade, shade, shade, (byte)(255f * alpha));
                }
                _sharedWakeVapourTex.SetPixels32(pixels);
                _sharedWakeVapourTex.Apply(false, true);
                _sharedWakeVapourMat = wakeShader ? new Material(wakeShader) :
                    AlfaSubController.CreateSafeParticleMaterial("Alfa_Vapour", Color.white, false);
                _sharedWakeVapourMat.mainTexture = _sharedWakeVapourTex;
            }
            if (_sharedWakeTrailMat == null)
            {
                _sharedWakeTrailMat = wakeShader != null
                    ? new Material(wakeShader) { name = "Alfa_TorpedoWakeTrail_SharedMat", color = Color.white }
                    : AlfaSubController.CreateSafeParticleMaterial("Alfa_TorpedoWakeTrail_SharedMat", Color.white, true);
                _sharedWakeTrailMat.mainTexture = _sharedWakeRibbonTex;
                if (_sharedWakeTrailMat.HasProperty("_MainTex"))
                    _sharedWakeTrailMat.SetTexture("_MainTex", _sharedWakeRibbonTex);
            }

            if (_sharedWakeSpiralMat == null)
            {
                _sharedWakeSpiralMat = wakeShader != null
                    ? new Material(wakeShader) { name = "Alfa_TorpedoWakeSpiral_SharedMat", color = Color.white }
                    : AlfaSubController.CreateSafeParticleMaterial("Alfa_TorpedoWakeSpiral_SharedMat", Color.white, true);
                _sharedWakeSpiralMat.mainTexture = _sharedWakeRibbonTex;
                if (_sharedWakeSpiralMat.HasProperty("_MainTex"))
                    _sharedWakeSpiralMat.SetTexture("_MainTex", _sharedWakeRibbonTex);
            }

            if (_sharedWakeBubbleMat == null)
            {
                _sharedWakeBubbleMat = wakeShader != null
                    ? new Material(wakeShader) { name = "Alfa_TorpedoWakeBubbles_SharedMat", color = Color.white }
                    : AlfaSubController.CreateSafeParticleMaterial("Alfa_TorpedoWakeBubbles_SharedMat", Color.white, true);
                _sharedWakeBubbleMat.mainTexture = _sharedWakeBubbleTex;
                if (_sharedWakeBubbleMat.HasProperty("_MainTex"))
                    _sharedWakeBubbleMat.SetTexture("_MainTex", _sharedWakeBubbleTex);
            }
        }

        private void SpawnTorpedoSupercavitationWake(Transform torpedoTf, float tailLocalZ, TechType torpedoType)
        {
            if (torpedoTf == null) return;
            EnsureSharedWakeMaterials();

            Vector3 tailWorld = torpedoTf.TransformPoint(new Vector3(0f, 0f, tailLocalZ));
            var wakeGo = new GameObject("Alfa705_TorpedoSupercavitationWake");
            wakeGo.transform.SetPositionAndRotation(tailWorld, torpedoTf.rotation);

            bool isVortex = torpedoType == TechType.WhirlpoolTorpedo;
            Color tintMid = isVortex
                ? new Color(0.32f, 0.94f, 1.00f)
                : new Color(0.82f, 0.94f, 0.97f);
            Color tintTail = isVortex
                ? new Color(0.14f, 0.76f, 0.98f)
                : new Color(0.48f, 0.74f, 0.82f);

            // 1. Thick long-persistence core supercavitation wake ribbon (~128m long at 30 m/s!)
            var coreTrail = wakeGo.AddComponent<TrailRenderer>();
            coreTrail.time = 0.85f;
            coreTrail.minVertexDistance = 0.25f;
            coreTrail.numCornerVertices = 4;
            coreTrail.numCapVertices = 4;
            coreTrail.alignment = LineAlignment.View;
            coreTrail.textureMode = LineTextureMode.Stretch;
            coreTrail.shadowCastingMode = ShadowCastingMode.Off;
            coreTrail.receiveShadows = false;
            coreTrail.sharedMaterial = _sharedWakeTrailMat;

            var widthCurve = new AnimationCurve(
                new Keyframe(0.00f, 0.46f),
                new Keyframe(0.12f, 0.50f),
                new Keyframe(0.45f, 0.66f),
                new Keyframe(1.00f, 0.18f));
            coreTrail.widthCurve = widthCurve;

            var coreGrad = new Gradient();
            coreGrad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.94f, 0.99f, 1.00f), 0.00f),
                    new GradientColorKey(tintMid, 0.28f),
                    new GradientColorKey(tintTail, 1.00f)
                },
                new[]
                {
                    new GradientAlphaKey(0.50f, 0.00f),
                    new GradientAlphaKey(0.27f, 0.28f),
                    new GradientAlphaKey(0.13f, 0.68f),
                    new GradientAlphaKey(0.00f, 1.00f)
                });
            coreTrail.colorGradient = coreGrad;

            // 2. Dual counter-rotating pump-jet corkscrew cavitation filaments
            var spinnerGo = new GameObject("SpiralCavitationHub");
            spinnerGo.transform.SetParent(wakeGo.transform, false);
            spinnerGo.transform.localPosition = Vector3.zero;
            spinnerGo.transform.localRotation = Quaternion.identity;

            var spiralGrad = new Gradient();
            spiralGrad.SetKeys(
                new[]
                {
                    new GradientColorKey(Color.white, 0.0f),
                    new GradientColorKey(tintMid, 0.5f),
                    new GradientColorKey(tintTail, 1.0f)
                },
                new[]
                {
                    new GradientAlphaKey(0.88f, 0.00f),
                    new GradientAlphaKey(0.45f, 0.45f),
                    new GradientAlphaKey(0.00f, 1.00f)
                });

            var spiralTrails = new TrailRenderer[2];
            for (int s = 0; s < 2; s++)
            {
                var tipGo = new GameObject($"HelixTip_{s}");
                tipGo.transform.SetParent(spinnerGo.transform, false);
                tipGo.transform.localPosition = new Vector3(s == 0 ? 0.23f : -0.23f, 0f, 0f);
                var tr = tipGo.AddComponent<TrailRenderer>();
                tr.time = 0.50f;
                tr.minVertexDistance = 0.14f;
                tr.startWidth = 0.13f;
                tr.endWidth = 0.015f;
                tr.numCapVertices = 2;
                tr.numCornerVertices = 2;
                tr.shadowCastingMode = ShadowCastingMode.Off;
                tr.receiveShadows = false;
                tr.sharedMaterial = _sharedWakeSpiralMat;
                tr.colorGradient = spiralGrad;
                spiralTrails[s] = tr;
            }

            // 3. Dense world-space turbulent cavitation bubble plume
            var bubbleGo = new GameObject("CavitationBubblePlume");
            bubbleGo.transform.SetParent(wakeGo.transform, false);
            bubbleGo.transform.localPosition = Vector3.zero;
            bubbleGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // Emit aft (-Z of torpedo)

            var ps = bubbleGo.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 460;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 2.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.2f, 4.6f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.09f, 0.32f);
            main.gravityModifier = -0.07f; // Subtle underwater bubble buoyancy
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.88f, 0.98f, 1.00f, 0.88f),
                new Color(tintMid.r, tintMid.g, tintMid.b, 0.72f));

            var em = ps.emission;
            em.rateOverTime = 12f;
            em.rateOverDistance = 5.2f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 17f;
            shape.radius = 0.22f;
            var turbulence = ps.noise;
            turbulence.enabled = true;
            turbulence.quality = ParticleSystemNoiseQuality.Low;
            turbulence.strength = 0.48f;
            turbulence.frequency = 0.65f;
            turbulence.scrollSpeed = 0.35f;

            var szLife = ps.sizeOverLifetime;
            szLife.enabled = true;
            szLife.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0.0f, 0.65f),
                new Keyframe(0.35f, 1.25f),
                new Keyframe(1.0f, 1.85f)));

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var bGrad = new Gradient();
            bGrad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(tintMid, 0.45f), new GradientColorKey(tintTail, 1f) },
                new[] { new GradientAlphaKey(0.88f, 0f), new GradientAlphaKey(0.55f, 0.45f), new GradientAlphaKey(0f, 1f) });
            colLife.color = new ParticleSystem.MinMaxGradient(bGrad);

            var psr = bubbleGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                psr.sharedMaterial = _sharedWakeBubbleMat;
                psr.shadowCastingMode = ShadowCastingMode.Off;
                psr.receiveShadows = false;
            }
            ps.Play(true);

            var carrier = wakeGo.AddComponent<AlfaTorpedoWakeCarrier>();
            carrier.Initialize(torpedoTf, tailLocalZ, spinnerGo.transform, ps, coreTrail, spiralTrails);
        }

        private Transform AcquireAcousticHomingTarget(Vector3 origin, Vector3 forward, out bool decoyResonance)
        {
            decoyResonance = false;
            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            if (_subController != null && _subController.ARDomeController != null && _subController.ARDomeController.HasTorpedoLock)
            {
                Transform domeLocked = _subController.ARDomeController.CurrentLockedTarget;
                if (domeLocked != null)
                {
                    return domeLocked;
                }
            }
            Transform best = null;
            float bestScore = float.MaxValue;

            // Scan 150m forward sector (±16 deg normal, ±30 deg if lured near a CyclopsDecoy)
            Collider[] hits = Physics.OverlapSphere(origin + forward * 68f, 92f);
            List<Vector3> activeDecoys = null;
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i];
                if (c == null) continue;
                var decoy = c.GetComponentInParent<CyclopsDecoy>();
                if (decoy != null)
                {
                    if (activeDecoys == null) activeDecoys = new List<Vector3>(4);
                    activeDecoys.Add(decoy.transform.position);
                }
            }

            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i];
                if (c == null) continue;
                Creature creature = c.GetComponentInParent<Creature>();
                if (creature == null || creature is Reefback) continue;
                LiveMixin lm = creature.GetComponent<LiveMixin>();
                if (lm != null && !lm.IsAlive()) continue;

                // Prioritize hostile / large threats (AggressiveWhenSeeTarget or high HP Leviathans)
                bool isHostile = creature.GetComponent<AggressiveWhenSeeTarget>() != null || (lm != null && lm.maxHealth >= 350f);
                if (!isHostile) continue;

                Vector3 toTarget = creature.transform.position - origin;
                float dist = toTarget.magnitude;
                if (dist < 4f || dist > 155f) continue;

                bool nearDecoy = false;
                if (activeDecoys != null)
                {
                    for (int d = 0; d < activeDecoys.Count; d++)
                    {
                        if ((creature.transform.position - activeDecoys[d]).sqrMagnitude <= 65f * 65f)
                        {
                            nearDecoy = true;
                            break;
                        }
                    }
                }

                float maxConeDeg = nearDecoy ? 30f : 16f;
                float angle = Vector3.Angle(forward, toTarget / dist);
                if (angle > maxConeDeg) continue;

                float score = angle * 2.5f + dist * 0.25f - (nearDecoy ? 25f : 0f);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = creature.transform;
                    decoyResonance = nearDecoy;
                }
            }
            return best;
        }

        private void IgnoreSubmarineCollisions(GameObject torpedoObj)
        {
            if (torpedoObj == null) return;
            var subCols = GetComponentsInChildren<Collider>(true);
            var torpCols = torpedoObj.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < subCols.Length; i++)
            {
                if (subCols[i] == null) continue;
                for (int j = 0; j < torpCols.Length; j++)
                {
                    if (torpCols[j] == null) continue;
                    Physics.IgnoreCollision(subCols[i], torpCols[j], true);
                }
            }
        }

        private void Update()
        {
            if (!_initialized) Initialize();

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            if (_subController != null && _subController.IsPiloting && !AlfaSubController.IsAnyTextInputFocused())
            {
                if (Input.GetKeyDown(KeyCode.Y))
                {
                    CycleNextAmmoType();
                }
            }

            ProcessManualFeed(0);
            ProcessManualFeed(1);
            AnimateFeed(0);
            AnimateFeed(1);
            // Smooth 45-degree drum indexing rotation around longitudinal ship axis (Unity local Z)
            float drumSpinSpeed = 160f;
            _leftCurrentAngle = Mathf.MoveTowards(_leftCurrentAngle, _leftTargetAngle, drumSpinSpeed * dt);
            _rightCurrentAngle = Mathf.MoveTowards(_rightCurrentAngle, _rightTargetAngle, drumSpinSpeed * dt);

            if (leftDrumTransform != null)
            {
                leftDrumTransform.localRotation = _leftDrumBaseRot * Quaternion.Euler(0f, 0f, _leftCurrentAngle);
            }
            if (rightDrumTransform != null)
            {
                rightDrumTransform.localRotation = _rightDrumBaseRot * Quaternion.Euler(0f, 0f, -_rightCurrentAngle);
            }

            // [A1-03] Smooth outward-tangent bow muzzle cap hinge animation so caps open flush along the outer hull cheek!
            if (_leftCapOpenTimer > 0f) _leftCapOpenTimer -= dt;
            if (_rightCapOpenTimer > 0f) _rightCapOpenTimer -= dt;

            float targetLeftCap = _leftCapOpenTimer > 0f ? MuzzleOpenDegrees : 0f;
            float targetRightCap = _rightCapOpenTimer > 0f ? MuzzleOpenDegrees : 0f;

            _leftCapCurrentAngle = Mathf.MoveTowards(_leftCapCurrentAngle, targetLeftCap, 240f * dt);
            _rightCapCurrentAngle = Mathf.MoveTowards(_rightCapCurrentAngle, targetRightCap, 240f * dt);

            if (leftMuzzleCapTransform != null)
            {
                leftMuzzleCapTransform.localRotation = _leftCapBaseRot * Quaternion.Euler(-_leftCapCurrentAngle * 0.25f, -_leftCapCurrentAngle * 0.88f, 0f);
            }
            if (rightMuzzleCapTransform != null)
            {
                rightMuzzleCapTransform.localRotation = _rightCapBaseRot * Quaternion.Euler(-_rightCapCurrentAngle * 0.25f, _rightCapCurrentAngle * 0.88f, 0f);
            }
        }

        public void OpenDrumLoaderUI(bool isLeft)
        {
            var container = isLeft ? LeftDrumContainer : RightDrumContainer;
            if (Player.main == null || Inventory.main == null || container == null) return;
            if (!_openingDrum) StartCoroutine(PrepareDrumContainer(isLeft, openPda: true));
        }

        internal IEnumerator PrepareDrumContainer(bool isLeft, bool openPda)
        {
            var container = isLeft ? LeftDrumContainer : RightDrumContainer;
            _openingDrum = true;
            try
            {
                var types = CompatibleAmmo();
                foreach (var type in types)
                {
                    if (type == TechType.None || _ammoItems.ContainsKey(type)) continue;
                    var request = CraftData.GetPrefabForTechTypeAsync(type, false);
                    yield return request;
                    var prefab = request.GetResult();
                    if (prefab == null) yield break;
                    _ammoItems[type] = prefab;
                }
                var chambers = isLeft ? _leftChambers : _rightChambers;
                _syncingContainer = true;
                try
                {
                    foreach (var type in types)
                    {
                        if (type == TechType.None) continue;
                        int expected = 0;
                        foreach (var ammo in chambers) if (ammo == type) expected++;
                        for (int i = container.GetCount(type); i > expected; i--)
                        {
                            var obsolete = container.RemoveItem(type);
                            if (obsolete == null) break;
                            Destroy(obsolete.gameObject);
                        }
                    }
                    foreach (var type in types)
                    {
                        if (type == TechType.None) continue;
                        int expected = 0;
                        foreach (var ammo in chambers) if (ammo == type) expected++;
                        for (int i = container.GetCount(type); i < expected; i++)
                        {
                            var obj = Instantiate(_ammoItems[type]);
                            var pickup = obj.GetComponent<Pickupable>();
                            pickup.Initialize();
                            if (container.AddItem(pickup) == null)
                            {
                                Destroy(obj);
                                yield break;
                            }
                        }
                    }
                }
                finally { _syncingContainer = false; }
                if (openPda) AlfaSafePdaHelper.OpenStorageDeferred(this, container, transform);
            }
            finally { _openingDrum = false; }
        }

        private void SyncContainerAdded(bool isLeft, InventoryItem item)
        {
            if (_syncingContainer || item == null || item.item == null) return;
            LoadTorpedo(isLeft, item.item.GetTechType());
        }

        private void SyncContainerRemoved(bool isLeft, InventoryItem item)
        {
            if (_syncingContainer || item == null || item.item == null) return;
            TechType tt = item.item.GetTechType();
            var chambers = isLeft ? _leftChambers : _rightChambers;
            for (int i = ChambersPerDrum - 1; i >= 0; i--)
            {
                if (chambers[i] == tt)
                {
                    chambers[i] = TechType.None;
                    SyncDrumTorpedoVisuals();
                    break;
                }
            }
        }

        private static int CountLoaded(TechType[] chambers)
        {
            int c = 0;
            for (int i = 0; i < chambers.Length; i++)
                if (chambers[i] != TechType.None) c++;
            return c;
        }

        public TechType[] GetChamberSnapshot(bool isLeft)
        {
            var copy = new TechType[ChambersPerDrum];
            Array.Copy(isLeft ? _leftChambers : _rightChambers, copy, ChambersPerDrum);
            return copy;
        }

        public void RestoreChambers(TechType[] left, TechType[] right, int leftIdx, int rightIdx, TechType leftTube = TechType.None, TechType rightTube = TechType.None,
            float leftFeedRemaining = 0f, float rightFeedRemaining = 0f) =>
            RestoreChambers(left, right, leftIdx, rightIdx, leftTube, rightTube, leftFeedRemaining, rightFeedRemaining, 0, 0);

        internal void RestoreChambers(TechType[] left, TechType[] right, int leftIdx, int rightIdx,
            TechType leftTube, TechType rightTube, float leftFeedRemaining, float rightFeedRemaining, int leftSlot, int rightSlot)
        {
            _loadedModelSlot[0] = Mathf.Clamp(leftSlot, 0, ChambersPerDrum - 1);
            _loadedModelSlot[1] = Mathf.Clamp(rightSlot, 0, ChambersPerDrum - 1);
            LeftTube = leftTube;
            RightTube = rightTube;
            _lastLeftFireTime = RestoreStart(Time.time, leftFeedRemaining);
            _lastRightFireTime = RestoreStart(Time.time, rightFeedRemaining);
            _manualFeedSlot[0] = _manualFeedSlot[1] = -1;
            if (left != null)
                for (int i = 0; i < ChambersPerDrum && i < left.Length; i++) _leftChambers[i] = left[i];
            if (right != null)
                for (int i = 0; i < ChambersPerDrum && i < right.Length; i++) _rightChambers[i] = right[i];
            LeftDrumIndex = ((leftIdx % ChambersPerDrum) + ChambersPerDrum) % ChambersPerDrum;
            RightDrumIndex = ((rightIdx % ChambersPerDrum) + ChambersPerDrum) % ChambersPerDrum;
            _leftTargetAngle = _leftCurrentAngle = LeftDrumIndex * StepDegrees;
            _rightTargetAngle = _rightCurrentAngle = RightDrumIndex * StepDegrees;
            for (int side = 0; side < 2; side++)
            {
                int previous = ((side == 0 ? LeftDrumIndex : RightDrumIndex) + ChambersPerDrum - 1) % ChambersPerDrum;
                _pendingFeedOrigin[side] = FeedRemaining(side == 0) > 0f ? previous : -1;
            }
            SyncDrumTorpedoVisuals();
        }

        public string GetDiagnosticsSummary()
        {
            return $"Loaded={TotalLoadedTorpedoes}/18 (L={LeftLoadedCount}, R={RightLoadedCount}), Fired={TotalFiredCount}, Filter={SelectedAmmoFilter}, DrumAngles=(L:{CurrentLeftDrumAngle:F1}deg, R:{CurrentRightDrumAngle:F1}deg), MuzzleCaps=(L:{LeftMuzzleCapAngle:F1}deg, R:{RightMuzzleCapAngle:F1}deg)";
        }

        private void OnDestroy()
        {
            DetachDrumEvents();
            if (_sharedMuzzleRingMat != null)
            {
                Destroy(_sharedMuzzleRingMat);
                _sharedMuzzleRingMat = null;
            }
            if (_sharedWakeTrailMat != null)
            {
                Destroy(_sharedWakeTrailMat);
                _sharedWakeTrailMat = null;
            }
            if (_sharedWakeSpiralMat != null)
            {
                Destroy(_sharedWakeSpiralMat);
                _sharedWakeSpiralMat = null;
            }
            if (_sharedWakeBubbleMat != null)
            {
                Destroy(_sharedWakeBubbleMat);
                _sharedWakeBubbleMat = null;
            }
            if (_sharedWakeVapourMat) Destroy(_sharedWakeVapourMat);
            if (_sharedWakeVapourTex) Destroy(_sharedWakeVapourTex);
            if (_sharedWakeRibbonTex != null)
            {
                Destroy(_sharedWakeRibbonTex);
                _sharedWakeRibbonTex = null;
            }
            if (_sharedWakeBubbleTex != null)
            {
                Destroy(_sharedWakeBubbleTex);
                _sharedWakeBubbleTex = null;
            }
            if (_fallbackTorpedoBodyMat != null)
            {
                Destroy(_fallbackTorpedoBodyMat);
                _fallbackTorpedoBodyMat = null;
            }
            if (_fallbackTorpedoAccentMat != null)
            {
                Destroy(_fallbackTorpedoAccentMat);
                _fallbackTorpedoAccentMat = null;
            }
            if (_vortexRackTorpedoMesh != null)
            {
                Destroy(_vortexRackTorpedoMesh);
                _vortexRackTorpedoMesh = null;
            }
            if (_gasRackTorpedoMesh != null)
            {
                Destroy(_gasRackTorpedoMesh);
                _gasRackTorpedoMesh = null;
            }
            _vortexRackTorpedoMats = null;
            _gasRackTorpedoMats = null;
        }
    }

    /// <summary>
    /// NEXT-06: World-space supercavitation & spiral wake carrier that tracks the torpedo's pump-jet tail nozzle
    /// and lingers naturally for 3.3s after detonation so the wake fades out smoothly (0.00 Mat/s, 0 OnDestroy reparenting!).
    /// </summary>
    public sealed class AlfaTorpedoWakeCarrier : MonoBehaviour
    {
        private Transform _torpedo;
        private float _tailLocalZ;
        private Transform _spinnerHub;
        private ParticleSystem _bubbles;
        private TrailRenderer _coreTrail;
        private TrailRenderer[] _spiralTrails;
        private bool _detached;
        private float _lingerTimer;

        public void Initialize(
            Transform torpedo,
            float tailLocalZ,
            Transform spinnerHub,
            ParticleSystem bubbles,
            TrailRenderer coreTrail,
            TrailRenderer[] spiralTrails)
        {
            _torpedo = torpedo;
            _tailLocalZ = tailLocalZ;
            _spinnerHub = spinnerHub;
            _bubbles = bubbles;
            _coreTrail = coreTrail;
            _spiralTrails = spiralTrails;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (!_detached)
            {
                if (_torpedo == null || !_torpedo.gameObject.activeInHierarchy)
                {
                    _detached = true;
                    _lingerTimer = 3.35f;
                    if (_bubbles != null)
                    {
                        _bubbles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    }
                    if (_coreTrail != null) _coreTrail.emitting = false;
                    if (_spiralTrails != null)
                    {
                        for (int i = 0; i < _spiralTrails.Length; i++)
                        {
                            if (_spiralTrails[i] != null) _spiralTrails[i].emitting = false;
                        }
                    }
                    return;
                }

                Vector3 tailPos = _torpedo.TransformPoint(new Vector3(0f, 0f, _tailLocalZ));
                transform.SetPositionAndRotation(tailPos, _torpedo.rotation);
                if (_spinnerHub != null)
                {
                    _spinnerHub.Rotate(0f, 0f, 780f * dt, Space.Self);
                }
            }
            else
            {
                _lingerTimer -= dt;
                if (_lingerTimer <= 0f)
                {
                    Destroy(gameObject);
                }
            }
        }
    }

    /// <summary>
    /// NEXT-06: Pilot Reticle Beam-Riding + Lookahead Proportional Guidance Controller (30 m/s exact cruise speed).
    /// While the player is piloting, continuously tracks the pilot camera's crosshair line-of-sight ray
    /// (compatible with AR Dome free mouse-look, Seamoth Flight Mode, and External Cameras) and steers the
    /// full-scale torpedo directly onto the beam toward the aimed target ("指哪打哪").
    /// </summary>
    public sealed class AlfaBeamRidingTorpedoGuidance : MonoBehaviour
    {
        private RevolverTorpedoSystem _owner;
        private Transform _visualModel;
        private Transform _fallbackAcousticTarget;
        private SeamothTorpedo _bullet;
        private Rigidbody _rb;
        private float _speed = RevolverTorpedoSystem.TorpedoLaunchSpeed;
        private float _maxLifetime = RevolverTorpedoSystem.TorpedoLifetime;
        private float _elapsed;
        private float _bankRollDeg;

        public void Initialize(
            RevolverTorpedoSystem owner,
            Transform visualModel,
            Transform fallbackAcousticTarget,
            float speed,
            float maxLifetime)
        {
            _owner = owner;
            _visualModel = visualModel;
            _fallbackAcousticTarget = fallbackAcousticTarget;
            _speed = speed > 1f ? speed : RevolverTorpedoSystem.TorpedoLaunchSpeed;
            _maxLifetime = Mathf.Max(2f, maxLifetime);
            _bullet = GetComponent<SeamothTorpedo>();
            _rb = GetComponent<Rigidbody>();
        }

        public static Vector3 TurnTowards(Vector3 current, Vector3 desired, float degreesPerSecond, float dt)
        {
            return Vector3.RotateTowards(current, desired, degreesPerSecond * Mathf.Deg2Rad * dt, 0f).normalized;
        }

        public static float PilotTurnRate(float ramp) => Mathf.Lerp(42f, 123f, ramp);
        public static float AcousticTurnRate(float ramp) => Mathf.Lerp(36f, 63f, ramp);

        private void Update()
        {
            AdvanceFlight(Time.deltaTime);
        }

        // The in-game regression advances the real projectile with fixed physics steps and controlled helm input.
        internal void AdvanceFlight(float dt, bool referenceRates = false, bool scriptedPilotBeam = false)
        {
            if (dt <= 0f) return;

            _elapsed += dt;
            if (_elapsed > _maxLifetime + 0.5f)
            {
                enabled = false;
                return;
            }

            Vector3 curPos = transform.position;
            Vector3 curDir = (_bullet == null && _rb != null && !_rb.isKinematic && _rb.velocity.sqrMagnitude > 1.0f)
                ? _rb.velocity.normalized
                : transform.forward;
            if (curDir.sqrMagnitude < 0.001f) curDir = Vector3.forward;
            curDir.Normalize();

            Vector3 desiredDir = curDir;
            float maxTurnDegPerSec = 0f;

            // Allow clean 0.16s (~6.4m) straight tube-exit clearance before engaging active steering
            if (_elapsed >= 0.16f)
            {
                float authorityRamp = Mathf.Clamp01((_elapsed - 0.16f) / 0.32f);

                Vector3 beamOrigin = curPos;
                Vector3 beamDir = Vector3.right;
                Vector3 aimWorldPt = curPos + beamDir * 500f;
                if (scriptedPilotBeam || (_owner != null && _owner.TryGetPilotGuidanceBeam(transform, out beamOrigin, out beamDir, out aimWorldPt)))
                {
                    // Classic Beam-Riding + Lookahead Carrot + Proportional Convergence:
                    // Project torpedo onto pilot's live crosshair ray and steer toward a dynamic lookahead point along the beam
                    // clamped to the raycast impact point so the torpedo rides smoothly down the crosshair straight into the target!
                    Vector3 relFromOrigin = curPos - beamOrigin;
                    float alongBeam = Mathf.Max(0f, Vector3.Dot(relFromOrigin, beamDir));
                    float aimDist = Vector3.Distance(beamOrigin, aimWorldPt);
                    float lookahead = Mathf.Clamp(22f + alongBeam * 0.16f, 20f, 46f);
                    float carrotDist = Mathf.Min(aimDist, Mathf.Max(14f, alongBeam + lookahead));
                    Vector3 carrotPoint = beamOrigin + beamDir * carrotDist;

                    Vector3 toCarrot = carrotPoint - curPos;
                    if (toCarrot.sqrMagnitude > 0.25f)
                    {
                        desiredDir = toCarrot.normalized;
                    }
                    else
                    {
                        desiredDir = beamDir;
                    }
                    maxTurnDegPerSec = referenceRates ? Mathf.Lerp(28f, 82f, authorityRamp) : PilotTurnRate(authorityRamp);
                }
                else if (_fallbackAcousticTarget != null && _elapsed <= 6.5f)
                {
                    Vector3 toAcoustic = _fallbackAcousticTarget.position - curPos;
                    if (toAcoustic.sqrMagnitude > 1.0f)
                    {
                        desiredDir = toAcoustic.normalized;
                        maxTurnDegPerSec = referenceRates ? Mathf.Lerp(24f, 42f, authorityRamp) : AcousticTurnRate(authorityRamp);
                    }
                }
            }

            Vector3 nextDir = curDir;
            if (maxTurnDegPerSec > 0.01f)
            {
                nextDir = TurnTowards(curDir, desiredDir, maxTurnDegPerSec, dt);
            }

            // Strictly align transform.forward so Bullet.Update() advances along nextDir at exact 30.0 m/s
            Quaternion flightRot = Quaternion.LookRotation(nextDir, Vector3.up);
            transform.rotation = flightRot;

            if (_visualModel != null)
            {
                Vector3 turnCross = Vector3.Cross(curDir, nextDir);
                float yawRateApprox = (turnCross.y / Mathf.Max(0.001f, dt)) * Mathf.Rad2Deg;
                float targetBank = Mathf.Clamp(-yawRateApprox * 0.28f, -24f, 24f);
                _bankRollDeg = Mathf.Lerp(_bankRollDeg, targetBank, Mathf.Clamp01(dt * 8f));
                _visualModel.localRotation = Quaternion.Euler(0f, 0f, _bankRollDeg);
            }

            if (_bullet != null)
            {
                _bullet.speed = _speed;
            }
            else if (_rb != null && !_rb.isKinematic)
            {
                _rb.velocity = nextDir * _speed;
                _rb.angularVelocity = Vector3.zero;
            }
            else
            {
                transform.position += nextDir * (_speed * dt);
            }
        }
    }

    /// <summary>
    /// [B2-04] Legacy semi-active acoustic torpedo homing controller kept for API compatibility (30 m/s default).
    /// </summary>
    public sealed class AlfaAcousticTorpedoGuidance : MonoBehaviour
    {
        private Transform _target;
        private SeamothTorpedo _bullet;
        private Rigidbody _rb;
        private float _speed = RevolverTorpedoSystem.TorpedoLaunchSpeed;
        private float _maxTurnDegPerSec = 32f;
        private float _guidanceDuration = 4.5f;
        private float _elapsed;

        public void Initialize(Transform target, float speed, float maxTurnDegPerSec, float duration)
        {
            _target = target;
            _speed = Mathf.Max(14f, speed);
            _maxTurnDegPerSec = Mathf.Clamp(maxTurnDegPerSec, 8f, 65f);
            _guidanceDuration = Mathf.Clamp(duration, 0.5f, 8.0f);
            _bullet = GetComponent<SeamothTorpedo>();
            _rb = GetComponent<Rigidbody>();
        }

        private void Update()
        {
            if (_target == null)
            {
                enabled = false;
                return;
            }
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            _elapsed += dt;
            if (_elapsed > _guidanceDuration)
            {
                enabled = false;
                return;
            }

            Vector3 toTarget = _target.position - transform.position;
            if (toTarget.sqrMagnitude < 1.0f) return;

            Vector3 curDir = (_bullet == null && _rb != null && !_rb.isKinematic && _rb.velocity.sqrMagnitude > 1.0f)
                ? _rb.velocity.normalized
                : transform.forward;
            float maxRad = _maxTurnDegPerSec * Mathf.Deg2Rad * dt;
            Vector3 nextDir = Vector3.RotateTowards(curDir, toTarget.normalized, maxRad, 0f).normalized;
            transform.rotation = Quaternion.LookRotation(nextDir, Vector3.up);
            if (_bullet != null)
            {
                _bullet.speed = _speed;
            }
            else if (_rb != null && !_rb.isKinematic)
            {
                _rb.velocity = nextDir * _speed;
            }
            else
            {
                transform.position += nextDir * (_speed * dt);
            }
        }
    }
}
