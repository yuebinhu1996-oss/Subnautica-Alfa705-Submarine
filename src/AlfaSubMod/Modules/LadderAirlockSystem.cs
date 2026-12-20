using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class Internal Circulation & Safety Fixtures:
    /// - 4 Wall-Hugging Vertical Ladders (3 Inter-Deck + Prawn Bay Access Ladder) with smooth climb
    /// - Forward X=8.0m Pressurized Entry/Exit Airlock Hatch + Conning Tower Sail Emergency Hatch
    /// - Watertight Bulkhead Sliding Doors (X=12m, X=22m, X=42m)
    /// - 4 Wall-Mounted Fire Extinguisher Stations dispensing real vanilla FireExtinguisher items
    /// </summary>
    public class LadderAirlockSystem : MonoBehaviour
    {
        private struct FireStationSpec
        {
            public Vector3 wallLocalPos;
            public float outwardYawDeg;
        }

        // All 4 Fire Extinguisher stations sit dead-flush (0.0mm air gap) on real solid flat bulkhead faces:
        //   0 (Station 1): Upper Bridge Port Bulkhead_X12 forward face (X_b=11.91 -> Z_u=+18.09, facing +Z_u yaw 0)
        //   1 (Station 2): 20m Upper Hall Port Bulkhead_X22 aft face (X_b=22.09 -> Z_u=+7.91, facing -Z_u yaw 180)
        //   2 (Station 3): 20m Lower Warehouse Port Bulkhead_X22 aft face (X_b=22.09 -> Z_u=+7.91, facing -Z_u yaw 180)
        //   3 (Station 4): Upper Nuclear Reactor Center Pier Bulkhead_X42 aft face (X_b=42.11 -> Z_u=-12.11, facing -Z_u yaw 180)
        private static readonly FireStationSpec[] FireStationSpecs =
        {
            new FireStationSpec { wallLocalPos = new Vector3(-1.95f,  1.15f,  18.09f), outwardYawDeg =   0f },
            new FireStationSpec { wallLocalPos = new Vector3(-1.85f,  1.15f,   7.91f), outwardYawDeg = 180f },
            new FireStationSpec { wallLocalPos = new Vector3(-1.31f, -1.15f,   7.91f), outwardYawDeg = 180f },
            new FireStationSpec { wallLocalPos = new Vector3( 0.00f,  1.36f, -12.11f), outwardYawDeg = 180f }
        };

        public struct LadderDefinition
        {
            public string name;
            public Vector3 lowerLocalPos;
            public Vector3 upperLocalPos;
            public Vector3 lowerLandingLocal;
            public Vector3 upperLandingLocal;
            public Vector3 shaftCenterLocal;
            public float rungFaceYawDeg;
            public float stepOffUpYawDeg;
            public float stepOffDownYawDeg;
        }

        public struct BulkheadDoorState
        {
            public string name;
            public Vector3 localPos;
            public bool isOpen;
            public bool manualSealed;
            public float openProgress01;
            public float openDuration;
            public float farDuration;
            public float lastAutoOpenTime;
            public bool inApproachRange;
            public bool passedCloseRadius;
            public float closestOpenDistance;
            public float lastToggleTime;
            public Collider sealCollider;
            public Collider leafInteractCollider;
            public Transform visualLeaf;
            public Transform sculptedPivot;
            public Quaternion sculptedClosedRot;
            public float openSwingDeg;
        }

        public const int PrimaryVerticalLadderCount = 4;

        // The new approach radius extends past the existing leave radius. Track the
        // approach and subsequent retreat separately to avoid cycling on a stationary player.
        public const float BulkheadAutoOpenRadiusMeters = 1.80f;
        public const float BulkheadAutoCloseRadiusMeters = 1.65f;
        public const float BulkheadAutoCloseTestRadiusMeters = 1.60f;
        public const float BulkheadAutoCloseTestFallbackRadiusMeters = 0.90f;

        [Header("Optional External Mounts (auto-created if null)")]
        public Transform forwardAirlockInteriorPoint;
        public Transform forwardAirlockExteriorPoint;
        public Transform forwardAirlockOuterHatchPivot;
        public Transform forwardAirlockInnerHatchPivot;
        public Transform conningHatchLidPivot;
        public Transform conningHatchExteriorPoint;
        public Transform conningHatchInteriorPoint;

        private readonly List<LadderDefinition> _ladders = new List<LadderDefinition>();
        private readonly List<BulkheadDoorState> _bulkheadDoors = new List<BulkheadDoorState>();
        private readonly List<bool> _extinguisherAvailable = new List<bool>();

        private bool _isClimbing;
        private bool _isAirlockTransiting;
        private bool _initialized;
        private bool _vanillaFixturesRequested;
        private float _lastAirlockInteractTime = -10f;
        private Quaternion _fwdOuterHatchClosedRot = Quaternion.identity;
        private Quaternion _fwdInnerHatchClosedRot = Quaternion.identity;
        private Quaternion _conningHatchClosedRot = Quaternion.identity;
        private float _fwdOuterHatchOpenTimer;
        private float _fwdOuterHatchOpen01;
        private float _fwdInnerHatchOpen01;
        private float _conningHatchOpen01;
        private readonly List<GameObject>[] _extinguisherVisualGroups = new List<GameObject>[FireStationSpecs.Length];
        private readonly List<Transform> _spinningOverheadFans = new List<Transform>();
        private readonly List<GameObject> _partitionDoorVisuals = new List<GameObject>();
        private Material _fallbackDoorLeafMat;
        private AlfaDamageFireSystem _damageSystem;
        private PrawnSphericalBayController _prawnBay;
        private Transform _c09FwdLeafL;
        private Transform _c09FwdLeafR;
        private Transform _c09AftLeafL;
        private Transform _c09AftLeafR;
        private Quaternion _c09FwdLeafLBaseRot = Quaternion.identity;
        private Quaternion _c09FwdLeafRBaseRot = Quaternion.identity;
        private Quaternion _c09AftLeafLBaseRot = Quaternion.identity;
        private Quaternion _c09AftLeafRBaseRot = Quaternion.identity;
        private bool _c09PivotsCached;
        private bool _doorTransitionLock;
        private float _lastDoorSfxTime = -10f;
        private static int _doorFmodOneShotValidState; // 0 = unchecked, 1 = valid oneshot, -1 = invalid/skip
        private bool _isIntercomTransiting;
        public int VanillaShipFixturesMountedCount { get; private set; }
        public bool IsC09InterlockCompliant { get; private set; } = true;

        // Public Collider Refs for Targeting.GetTarget / Raycast QA verification
        public Collider ForwardAirlockExteriorCollider { get; private set; }
        public Collider ForwardAirlockInteriorCollider { get; private set; }
        public Collider ConningHatchExteriorCollider { get; private set; }
        public Collider ConningHatchInteriorCollider { get; private set; }
        public List<Collider> LadderBottomColliders { get; } = new List<Collider>();
        public List<Collider> LadderTopColliders { get; } = new List<Collider>();

        // Public Telemetry & Test Hooks (USER-FIX-59: animated hatch & ladder transit telemetry!)
        public bool IsTransitAnimating => _isClimbing || _isAirlockTransiting;
        public float LastHatchAnimMaxAngle { get; private set; }
        public float CurrentForwardHatchOpen01 => Mathf.Max(_fwdOuterHatchOpen01, _fwdInnerHatchOpen01);
        public float CurrentConningHatchOpen01 => _conningHatchOpen01;
        public int LadderCount => _ladders.Count;
        public int BulkheadDoorCount => _bulkheadDoors.Count;
        public int FireExtinguisherStationCount => _extinguisherAvailable.Count;
        public int TotalLadderClimbs { get; private set; }
        public int TotalAirlockTransitions { get; private set; }
        public int TotalExtinguishersDispensed { get; private set; }
        public bool IsPlayerInsideSub { get; private set; }
        public int LastUsedLadderIndex { get; private set; } = -1;
        public bool AutoCloseSuspended { get; private set; }

        public void SetAutoCloseSuspended(bool suspended) => AutoCloseSuspended = suspended;

        public event Action<int, bool> OnLadderClimbed;
        public event Action<bool> OnAirlockUsed;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _damageSystem = GetComponent<AlfaDamageFireSystem>();
            _prawnBay = GetComponent<PrawnSphericalBayController>();
            HideLegacyExtinguisherHooksAndPlaceholders(hideExtinguisherBodies: false);
            SetupAirlockPointsAndInteractables();
            SetupInteriorLadders();
            SetupWatertightBulkheadDoors();
            SetupWallFireExtinguishers();
            SetupShipboardIntercomNetwork();
            TryStartVanillaShipFixtures();
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaShipFixtures();
        }

        private void TryStartVanillaShipFixtures()
        {
            if (!_vanillaFixturesRequested && gameObject.activeInHierarchy)
            {
                _vanillaFixturesRequested = true;
                StartCoroutine(MountVanillaShipFixturesRoutine());
            }
        }

        /// <summary>
        /// Wave 1, 2 & 3 Approved Vanilla Reuse (R-08, R-09, R-10, R-11B Option C, R-12, R-13, R-15, R-19):
        /// - R-08 (Option A): CyclopsEntryHatch detail on Pivot_Forward_Airlock_OuterHatch
        /// - R-09: 5x official BaseLargeRoomLadderBottom vertical tubular ladders (0 ceiling protrusion!)
        /// - R-10: BaseCorridorIShapeHatchTop on Conning Tower Sail hatch
        /// - R-11B (Option C): Living Large 2.0 BasePartitionDoor frames at X=12/22m + Cyclops bulkhead accents
        /// - R-12: DoorKeypadConsole access pads on bulkhead jambs
        /// - R-13: 4x official FireExtinguisherHolder_Fore/Aft + physically removable TechType.FireExtinguisher!
        /// - R-15: 6x vent_constructor_cover_01 O2 grilles + 4 gently rotating vent_constructor_deadend_01_fan overhead fans!
        /// - R-19: 2x BaseLargeRoomInteriorTop end-cap ceiling trims ONLY (zero touch on 20m buildable side walls!).
        /// </summary>
        private IEnumerator MountVanillaShipFixturesRoutine()
        {
            var root = transform.Find("Alfa_VanillaShipFixtures") ?? new GameObject("Alfa_VanillaShipFixtures").transform;
            root.SetParent(transform, false);

            // 1. R-13: 4x Official FireExtinguisherHolder + Removable Vanilla FireExtinguisher cylinders!
            GameObject holderFore = null;
            GameObject holderAft = null;
            GameObject extPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.FireExtinguisherHolderFore, p => holderFore = p);
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.FireExtinguisherHolderAft, p => holderAft = p);
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.FireExtinguisher, p => extPrefab = p);

            if (holderFore != null || holderAft != null || extPrefab != null)
            {
                // GI2-07 + NEXT-09: Hide all legacy baked CAD Fire Extinguisher meshes & stray pipe hooks once real vanilla holders mount!
                HideLegacyExtinguisherHooksAndPlaceholders(hideExtinguisherBodies: true);
            }

            // Mount all Fire Extinguisher stations dead-flush (0.0mm air gap) on solid flat bulkhead faces!
            // Note: Cyclops FireExtinguisherHolder_Fore has backplate on +X (front clamp -X -> +90 deg aligns front with anchor +Z),
            // while FireExtinguisherHolder_Aft has backplate on -X (front clamp +X -> -90 deg aligns front with anchor +Z).
            for (int i = 0; i < FireStationSpecs.Length; i++)
            {
                if (_extinguisherVisualGroups[i] == null)
                {
                    _extinguisherVisualGroups[i] = new List<GameObject>(4);
                }
                else
                {
                    _extinguisherVisualGroups[i].Clear();
                }

                var spec = FireStationSpecs[i];
                var stationAnchor = new GameObject($"VanillaFireStation_{i + 1}");
                stationAnchor.transform.SetParent(root, false);
                stationAnchor.transform.localPosition = spec.wallLocalPos;
                stationAnchor.transform.localRotation = Quaternion.Euler(0f, spec.outwardYawDeg, 0f);

                bool isAvailableNow = i < _extinguisherAvailable.Count ? _extinguisherAvailable[i] : true;
                bool holderHasBuiltInBottle = false;
                bool useForePrefab = (holderFore != null) && (i % 2 == 0 || holderAft == null);
                GameObject holderSrc = useForePrefab ? holderFore : holderAft;
                if (holderSrc != null)
                {
                    var hClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(holderSrc, stationAnchor.transform, $"Vanilla_FireHolder_{i + 1}");
                    if (hClone != null)
                    {
                        // [NEXT-09] Capture genuine FireExtinguisherHolder.tankObject BEFORE StripForVisualOnly removes FireExtinguisherHolder!
                        GameObject nativeTankObj = null;
                        try
                        {
                            var nativeHolder = hClone.GetComponentInChildren<FireExtinguisherHolder>(true);
                            if (nativeHolder != null && nativeHolder.tankObject != null)
                            {
                                nativeTankObj = nativeHolder.tankObject;
                            }
                        }
                        catch { }

                        AlfaVanillaReuseLibrary.StripForVisualOnly(hClone, preserveUiGraphics: false);
                        hClone.transform.localPosition = Vector3.zero;
                        hClone.transform.localRotation = Quaternion.Euler(0f, useForePrefab ? 90f : -90f, 0f);
                        hClone.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(hClone, stationAnchor.transform, new Vector3(0.28f, 0.72f, 0.28f)))
                        {
                            if (AlfaVanillaReuseLibrary.TryComputeSafeBounds(hClone, stationAnchor.transform, out Vector3 hMin, out Vector3 _, includeUiGraphics: false))
                            {
                                // Seat bracket backplate 3mm (-0.003m) flush into the flat bulkhead wall -> 0.0mm air gap!
                                hClone.transform.localPosition += new Vector3(0f, 0f, -hMin.z - 0.003f);
                            }
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(hClone, transform);
                            VanillaShipFixturesMountedCount++;

                            // [NEXT-09] Register nativeTankObj + any bottle/tank/hose child sub-meshes on hClone so taking
                            // the extinguisher hides 100% of the bottle while leaving the empty wall bracket cleanly mounted!
                            CollectBuiltInExtinguisherBottleObjects(hClone, nativeTankObj, _extinguisherVisualGroups[i]);
                            if (_extinguisherVisualGroups[i].Count > 0)
                            {
                                holderHasBuiltInBottle = true;
                            }
                        }
                        else Destroy(hClone);
                    }
                }
                if (!holderHasBuiltInBottle && extPrefab != null)
                {
                    var eClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(extPrefab, stationAnchor.transform, $"Vanilla_FireExtinguisher_{i + 1}");
                    if (eClone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(eClone, preserveUiGraphics: false);
                        eClone.transform.localPosition = Vector3.zero;
                        eClone.transform.localRotation = Quaternion.identity;
                        eClone.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(eClone, stationAnchor.transform, new Vector3(0.18f, 0.58f, 0.18f)))
                        {
                            if (AlfaVanillaReuseLibrary.TryComputeSafeBounds(eClone, stationAnchor.transform, out Vector3 eMin, out Vector3 _, includeUiGraphics: false))
                            {
                                eClone.transform.localPosition += new Vector3(0f, -0.02f, -eMin.z + 0.035f);
                            }
                        }
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(eClone, transform);
                        _extinguisherVisualGroups[i].Add(eClone);
                        VanillaShipFixturesMountedCount++;
                    }
                }

                ApplyExtinguisherVisualState(i, isAvailableNow);
            }

            // 2. R-12: DoorKeypadConsole illuminated keypad pads beside main bulkhead doors
            // GI4-27c: Skip duplicate floating Vanilla_DoorKeypad overlays when Cinema C-08 doors (with integrated keypads!) are mounted!
            bool hasCinemaC08Doors = AlfaVanillaReuseLibrary.FindDeepChild(transform, "Cinema_C08_Leaf_Pivot_Bulkhead_X42_Upper_Port") != null
                                  || AlfaVanillaReuseLibrary.FindDeepChild(transform, "Cinema_C08_Frame_Pivot_Bulkhead_X42_Upper_Port") != null;
            GameObject keypadPrefab = null;
            if (!hasCinemaC08Doors)
            {
                yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                    new[] { AlfaVanillaReuseLibrary.Keys.DoorKeypadConsole, AlfaVanillaReuseLibrary.Keys.StarshipCircuitBox },
                    (p, _) => keypadPrefab = p);
            }
            if (keypadPrefab != null)
            {
                for (int i = 0; i < _bulkheadDoors.Count && i < 8; i++)
                {
                    var door = _bulkheadDoors[i];
                    var kAnchor = new GameObject($"VanillaKeypad_{i + 1}");
                    kAnchor.transform.SetParent(root, false);
                    float px = door.localPos.x == 0f ? 0.92f : (door.localPos.x > 0f ? -0.82f : 0.82f);
                    kAnchor.transform.localPosition = door.localPos + new Vector3(px, 0.14f, 0.22f);
                    kAnchor.transform.localRotation = Quaternion.identity;

                    var kClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(keypadPrefab, kAnchor.transform, $"Vanilla_DoorKeypad_{i + 1}");
                    if (kClone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(kClone, preserveUiGraphics: true);
                        kClone.transform.localPosition = Vector3.zero;
                        kClone.transform.localRotation = Quaternion.identity;
                        kClone.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(kClone, kAnchor.transform, new Vector3(0.22f, 0.34f, 0.10f)))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(kClone, transform);
                            VanillaShipFixturesMountedCount++;
                        }
                        else Destroy(kClone);
                    }
                }
            }

            // 3. R-15: 6x vent_constructor_cover_01 O2 bulkhead grilles + 4 rotating vent_constructor_deadend_01_fan ceiling fans
            GameObject ventCoverPrefab = null;
            GameObject ventFanPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.VentCover01, p => ventCoverPrefab = p);
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.VentFan01, p => ventFanPrefab = p);

            if (ventCoverPrefab != null)
            {
                Vector3[] ventPos =
                {
                    NuclearPowerGridSystem.ShipToUnityLocal(12.20f, 1.95f, -1.65f),
                    NuclearPowerGridSystem.ShipToUnityLocal(12.20f, 1.95f,  1.65f),
                    NuclearPowerGridSystem.ShipToUnityLocal(21.80f, 1.95f, -1.65f),
                    NuclearPowerGridSystem.ShipToUnityLocal(21.80f, 1.95f,  1.65f),
                    NuclearPowerGridSystem.ShipToUnityLocal(41.75f, 1.95f, -1.90f),
                    NuclearPowerGridSystem.ShipToUnityLocal(41.75f, 1.95f,  1.90f)
                };
                for (int i = 0; i < ventPos.Length; i++)
                {
                    var va = new GameObject($"VanillaVentCover_{i + 1}");
                    va.transform.SetParent(root, false);
                    va.transform.localPosition = ventPos[i];
                    var vc = AlfaVanillaReuseLibrary.CloneInactiveSafe(ventCoverPrefab, va.transform, $"Vanilla_O2Grille_{i + 1}");
                    if (vc != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(vc, preserveUiGraphics: false);
                        vc.transform.localPosition = Vector3.zero;
                        vc.transform.localRotation = Quaternion.identity;
                        vc.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(vc, va.transform, new Vector3(0.58f, 0.36f, 0.14f)))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(vc, transform);
                            VanillaShipFixturesMountedCount++;
                        }
                        else Destroy(vc);
                    }
                }
            }

            if (ventFanPrefab != null)
            {
                float[] fanShipXs = { 16.5f, 26.5f, 34.5f, 45.5f };
                for (int i = 0; i < fanShipXs.Length; i++)
                {
                    var fa = new GameObject($"VanillaCeilingFan_{i + 1}");
                    fa.transform.SetParent(root, false);
                    fa.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(fanShipXs[i], 2.92f, 0f);
                    fa.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                    var fc = AlfaVanillaReuseLibrary.CloneInactiveSafe(ventFanPrefab, fa.transform, $"Vanilla_OverheadFan_{i + 1}");
                    if (fc != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(fc, preserveUiGraphics: false);
                        fc.transform.localPosition = Vector3.zero;
                        fc.transform.localRotation = Quaternion.identity;
                        fc.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(fc, fa.transform, new Vector3(0.75f, 0.75f, 0.25f)))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(fc, transform);
                            _spinningOverheadFans.Add(fc.transform);
                            VanillaShipFixturesMountedCount++;
                        }
                        else Destroy(fc);
                    }
                }
            }

            // 4. GI3-02: Skip buried BaseLargeRoomLadderBottom floor stubs (Blender's sculpted full-height vertical ladders are clean & flush!)

            // 5. R-10: BaseCorridorIShapeHatchTop on Conning Tower Sail dorsal hatch (X=20.1m, Y=+4.92m)
            GameObject conningHatchPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.BaseCorridorIShapeHatchTop, p => conningHatchPrefab = p);
            if (conningHatchPrefab != null)
            {
                var ca = new GameObject("VanillaConningSailHatchAnchor");
                ca.transform.SetParent(root, false);
                ca.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 4.92f, 0f);
                var cc = AlfaVanillaReuseLibrary.CloneInactiveSafe(conningHatchPrefab, ca.transform, "Vanilla_ConningTopHatch");
                if (cc != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(cc, preserveUiGraphics: false);
                    cc.transform.localPosition = Vector3.zero;
                    cc.transform.localRotation = Quaternion.identity;
                    cc.SetActive(true);
                    if (AlfaVanillaReuseLibrary.FitCloneToBox(cc, ca.transform, new Vector3(1.15f, 0.42f, 1.15f), alignBottomToZero: true))
                    {
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(cc, transform);
                        VanillaShipFixturesMountedCount++;
                    }
                    else Destroy(cc);
                }
            }

            // 6. GI2-02 / GI3-01 / GI3-04: Skip sideways BasePartitionDoor sill tab (32/39) & ceiling-slicing BaseLargeRoomInteriorTop slab (51)
            // — our AAA USER-FIX-19 sculpted doorway frames & transverse ceiling trusses stay 100% clean and un-clipped!

            // 8. R-08 (Option A): Official CyclopsEntryHatch detail nested cleanly onto Pivot_Forward_Airlock_OuterHatch
            // P0-BOARD-02: Skip legacy CyclopsEntryHatch overlay when Fusion E Cinema_C15_Ventral_Airlock_Well is installed
            // so the 16-bolt titanium collar + glowing cyan beacon + illuminated vertical well remain 100% unobstructed!
            bool hasCinemaC15Well = AlfaVanillaReuseLibrary.FindDeepChild(transform, "Cinema_C15_Ventral_Airlock_Well") != null;
            GameObject cyclopsPrefab = null;
            if (!hasCinemaC15Well)
            {
                yield return AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(p => cyclopsPrefab = p);
            }
            if (cyclopsPrefab != null && forwardAirlockOuterHatchPivot != null)
            {
                Transform entryHatch = AlfaVanillaReuseLibrary.FindDeepChild(cyclopsPrefab.transform, "CyclopsEntryHatch")
                                    ?? AlfaVanillaReuseLibrary.FindDeepChild(cyclopsPrefab.transform, "EntryHatch");
                if (entryHatch != null)
                {
                    // IT13-08: Tuck +4cm cleanly up inside the recessed ventral bow coaming for 0.0mm jagged rim
                    var ha = new GameObject("VanillaCyclopsEntryHatchTrim");
                    ha.transform.SetParent(forwardAirlockOuterHatchPivot, false);
                    ha.transform.localPosition = new Vector3(0f, 0.04f, 0f);
                    var hc = AlfaVanillaReuseLibrary.CloneInactiveSafe(entryHatch.gameObject, ha.transform, "Vanilla_CyclopsEntryHatch");
                    if (hc != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(hc, preserveUiGraphics: false);
                        hc.transform.localPosition = Vector3.zero;
                        hc.transform.localRotation = Quaternion.identity;
                        hc.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(hc, ha.transform, new Vector3(1.55f, 0.34f, 1.55f)))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(hc, transform);
                            VanillaShipFixturesMountedCount++;
                        }
                        else Destroy(hc);
                    }
                }
            }
        }

        private void SetupAirlockPointsAndInteractables()
        {
            var rig = GetComponent<AlfaSubRig>();
            if (rig != null)
            {
                if (forwardAirlockExteriorPoint == null) forwardAirlockExteriorPoint = rig.ForwardAirlockExteriorExit;
                if (conningHatchExteriorPoint == null) conningHatchExteriorPoint = rig.ConningHatchExteriorExit;
            }
            BindPersonnelHatchLidPivots();
            if (forwardAirlockInteriorPoint == null)
            {
                var go = new GameObject("ForwardAirlock_InteriorLanding");
                go.transform.SetParent(transform, false);
                // IT14-02: Walk_LowerDeck_AirlockCover top sits at Y=-2.41m; Player.main transform is ~1.31m above boots,
                // so landing at Y=-1.10m places boots dead-flush at -2.41m (gap ~ 0.00m)!
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(8.8f, -1.10f, 0f);
                forwardAirlockInteriorPoint = go.transform;
            }
            if (forwardAirlockExteriorPoint == null)
            {
                var go = new GameObject("ForwardAirlock_ExteriorExit");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(8.0f, -5.25f, 0f);
                forwardAirlockExteriorPoint = go.transform;
            }
            if (conningHatchInteriorPoint == null)
            {
                var go = new GameObject("ConningHatch_InteriorLanding");
                go.transform.SetParent(transform, false);
                // [A2-07] Standard standing waist height (~1.36m above Y=+0.06m Upper Deck -> Y=+1.42m) so boots land flush!
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 1.42f, 0f);
                conningHatchInteriorPoint = go.transform;
            }
            if (conningHatchExteriorPoint == null)
            {
                var go = new GameObject("ConningHatch_ExteriorExit");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(0f, 5.45f, 9.90f);
                conningHatchExteriorPoint = go.transform;
            }

            // Exterior Ventral Forward Airlock (USER-FIX-28: recessed at Z=+21.08m, Y=-3.96m; box covers Z=+20.0..+23.0m!)
            ForwardAirlockExteriorCollider = SpawnInteractable("Interact_ForwardAirlock_Exterior",
                NuclearPowerGridSystem.ShipToUnityLocal(8.4f, -4.38f, 0f), new Vector3(2.8f, 1.8f, 3.0f),
                () => AlfaLoc.Pick("Board Alfa-705 (Forward Airlock)", "登舰 阿尔法-705（前部气闸舱）", "Войти на «Альфу-705» через носовой шлюз"),
                null,
                () => EnterSubmarineViaAirlock(false));

            // Interior Forward Airlock Floor Hatch (X=8.0m, Y=-2.42m flush hatch-lid plate so player boots never stand on a tall box!)
            ForwardAirlockInteriorCollider = SpawnInteractable("Interact_ForwardAirlock_Interior",
                NuclearPowerGridSystem.ShipToUnityLocal(8.0f, -2.42f, 0f), new Vector3(1.6f, 0.08f, 1.6f),
                () => AlfaLoc.Pick("Disembark (Forward Airlock)", "离舰出舱（前部气闸舱）", "Выйти через носовой шлюз"),
                null,
                () => ExitSubmarineViaAirlock(false));

            // Exterior Conning Tower Sail Hatch (X=20.1m, Y=+5.25m -> protrudes cleanly above conning sail!)
            ConningHatchExteriorCollider = SpawnInteractable("Interact_ConningHatch_Exterior",
                NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 5.25f, 0f), new Vector3(2.4f, 1.5f, 2.4f),
                () => AlfaLoc.Pick("Board Alfa-705 (Conning Sail Hatch)", "登舰 阿尔法-705（指挥围壳舱口）", "Войти на «Альфу-705» через люк рубки"),
                null,
                () => EnterSubmarineViaAirlock(true));

            // Interior Conning Tower Ceiling Hatch (X=20.1m, Y=+2.25m) -> Exit Submarine
            ConningHatchInteriorCollider = SpawnInteractable("Interact_ConningHatch_Interior",
                NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 2.25f, -0.5f), new Vector3(1.5f, 1.0f, 1.5f),
                () => AlfaLoc.Pick("Disembark (Conning Sail Hatch)", "离舰出舱（指挥围壳顶舱口）", "Выйти через люк рубки"),
                null,
                () => ExitSubmarineViaAirlock(true));
        }

        internal static readonly Vector3 PrawnLowerLanding = new Vector3(0f, -0.94f, -24.02f);
        internal static readonly Vector3 PrawnUpperLanding = new Vector3(0f, 0.10f, -25.20f);

        private void SetupInteriorLadders()
        {
            if (_ladders.Count > 0) return;

            // 3 Primary Inter-Deck Circular Vertical Ladders + Prawn Bay Dead-Aft Access Ladder:
            // 0. Ladder 1 (Forward Bridge / Airlock Port-Side, X_ship=11.22 -> Unity +1.75, +18.78; rungs at X_u=+2.09)
            AddLadder("Ladder 1 (Forward Bridge / Airlock)", 11.22f, 1.75f, -2.42f, 0.06f, -0.85f, -0.15f);
            // 1. Ladder 2 (Torpedo Bay / Scanner Room, X_ship=12.72 -> Unity -1.65, +17.28; rungs at X_u=-1.99)
            AddLadder("Ladder 2 (Torpedo Bay / Scanner Room)", 12.72f, -1.65f, -2.42f, 0.06f, 0.95f, 0.18f);
            // 2. Ladder 3 (Mid Warehouse / Upper Hall, X_ship=22.78 -> Unity +1.45, +7.22; rungs at X_u=+1.79)
            AddLadder("Ladder 3 (Mid Warehouse / Upper Hall)", 22.78f, 1.45f, -2.42f, 0.06f, -0.85f, -0.10f);
            // 3. [NEXT-18 + NEXT-36 + NEXT-29] Prawn Bay Dead-Aft Centerline Access Ladder at (X_u=0.00, Y_u=-2.30..-1.26, Z_u=-24.76)
            AddLadder("Ladder 4 (Prawn Bay Annular Catwalk)", 54.76f, 0.00f, -2.30f, -1.26f, 0.00f, 0.00f);
        }

        private void AddLadder(string label, float shipX, float wallSideZ, float lowerY, float upperY, float inboardOffsetX, float triggerInboardBias = 0f)
        {
            int index = _ladders.Count;
            Vector3 lowerPos = NuclearPowerGridSystem.ShipToUnityLocal(shipX, lowerY + 1.05f, wallSideZ + triggerInboardBias);
            Vector3 upperPos = NuclearPowerGridSystem.ShipToUnityLocal(shipX, upperY + 0.78f, wallSideZ + triggerInboardBias * 0.5f);

            // P0-BOARD-04 + NEXT-29 + NEXT-18/36:
            //   - Player.main.transform.position is ~1.31m above boots -> landing at deckY + 1.36f seats boots ~5cm above deck.
            //   - Side shafts (|wallSideZ| >= 0.05): physical rungs sit outboard at X_u = wallSideZ + sign(wallSideZ)*0.34m,
            //     so facing rungs squarely is +90 deg (for +X_u) or -90 deg (for -X_u), and stepping off onto the inboard
            //     corridor faces -rungFaceYawDeg.
            //   - Dead-aft centerline ladder (|wallSideZ| < 0.05, Ladder 4 at Z_u=-24.76): physical rungs sit on the aft
            //     moonpool wall (-Z_u = 180 deg), climbing shaft stands 0.38m forward at Z_u=-24.38, bottom landing sits on
            //     the blast-gate pad at (0, -0.94, -24.18) facing +Z_u (0 deg), and top landing steps aft onto (0, +0.10, -25.15)
            //     facing -Z_u (180 deg).
            Vector3 lowerLanding;
            Vector3 upperLanding;
            Vector3 shaftCenter;
            float rungYaw;
            float stepUpYaw;
            float stepDownYaw;

            if (Mathf.Abs(wallSideZ) < 0.05f)
            {
                Vector3 baseCenter = NuclearPowerGridSystem.ShipToUnityLocal(shipX, 0f, 0f);
                lowerLanding = PrawnLowerLanding;
                upperLanding = PrawnUpperLanding;
                shaftCenter = new Vector3(baseCenter.x, 0f, baseCenter.z + 0.38f);              // (0.00,  0.00, -24.38)
                rungYaw = 180f;
                stepUpYaw = 180f;
                stepDownYaw = 0f;
            }
            else
            {
                lowerLanding = NuclearPowerGridSystem.ShipToUnityLocal(shipX, lowerY + 1.36f, wallSideZ + inboardOffsetX);
                upperLanding = NuclearPowerGridSystem.ShipToUnityLocal(shipX, upperY + 1.36f, wallSideZ + inboardOffsetX);
                float climbStandOff = wallSideZ > 0f ? -0.05f : 0.05f;
                shaftCenter = NuclearPowerGridSystem.ShipToUnityLocal(shipX, 0f, wallSideZ + climbStandOff);
                rungYaw = wallSideZ >= 0f ? 90f : -90f;
                stepUpYaw = -rungYaw;
                stepDownYaw = -rungYaw;
            }

            bool shortAftLadder = Mathf.Abs(wallSideZ) < 0.05f;
            if (shortAftLadder)
            {
                // Only 1.04 m separates the decks. Opposing full-height hand
                // targets overlapped, allowing "down" to intercept "up".
                lowerPos = new Vector3(shaftCenter.x, -1.04f, shaftCenter.z - 0.35f);
                upperPos = new Vector3(upperLanding.x, 0.19f, upperLanding.z);
            }

            Vector3 upperSize = shortAftLadder ? new Vector3(0.92f, 1.18f, 0.52f) : new Vector3(1.25f, 1.60f, 1.15f);
            if (index == 1)
            {
                upperPos.x = wallSideZ + Mathf.Sign(wallSideZ) * 0.34f;
                // The exported top rung spans Y=0.24..0.28, while the grab
                // rails alone extend to Y=1.00. Aim at the rung to descend.
                upperPos.y = upperY + 0.19f;
                upperSize = new Vector3(0.15f, 0.22f, 0.40f);
            }
            var def = new LadderDefinition
            {
                name = label,
                lowerLocalPos = lowerPos,
                upperLocalPos = upperPos,
                lowerLandingLocal = lowerLanding,
                upperLandingLocal = upperLanding,
                shaftCenterLocal = shaftCenter,
                rungFaceYawDeg = rungYaw,
                stepOffUpYawDeg = stepUpYaw,
                stepOffDownYawDeg = stepDownYaw
            };
            _ladders.Add(def);

            var botCol = SpawnInteractable($"Interact_Ladder_{index + 1}_Bottom", lowerPos, shortAftLadder ? new Vector3(0.87f, 0.98f, 0.36f) : new Vector3(1.30f, 2.15f, 1.15f),
                () => AlfaLoc.Pick($"Climb Up ({label})", $"向上攀爬竖梯 (#{index + 1})", $"Подняться по трапу № {index + 1}"), null,
                () => ClimbLadder(index, true));
            if (botCol != null) LadderBottomColliders.Add(botCol);

            var topCol = SpawnInteractable($"Interact_Ladder_{index + 1}_Top", upperPos, upperSize,
                () => AlfaLoc.Pick($"Climb Down ({label})", $"向下攀爬竖梯 (#{index + 1})", $"Спуститься по трапу № {index + 1}"), null,
                () => ClimbLadder(index, false));
            if (topCol != null) LadderTopColliders.Add(topCol);
        }

        public Vector3 GetLadderLandingLocal(int ladderIndex, bool upper)
        {
            if (ladderIndex < 0 || ladderIndex >= _ladders.Count) return Vector3.zero;
            return upper ? _ladders[ladderIndex].upperLandingLocal : _ladders[ladderIndex].lowerLandingLocal;
        }

        public Vector3 GetLadderTriggerLocal(int ladderIndex, bool upper)
        {
            if (ladderIndex < 0 || ladderIndex >= _ladders.Count) return Vector3.zero;
            return upper ? _ladders[ladderIndex].upperLocalPos : _ladders[ladderIndex].lowerLocalPos;
        }

        private void SetupWatertightBulkheadDoors()
        {
            if (_bulkheadDoors.Count > 0) return;

            // P0-BOARD-02 + VIS19-03 + GI2-24a + USER-FIX-38 + GI3-30: Auto-bind sculpted Cinema C-08 pivots on X=12m & X=22m!
            // X=12m swings AFT (-98 deg) clear of Bridge (13/14/20); X=22m hinges on Port (-Y) & swings AFT-Port (+98 deg) clear of Stbd Ladder 3 (39/82)!
            AddBulkheadDoor("Bulkhead X=12m (Upper Deck)", 12.0f, 1.1f, 0f, "Pivot_Bulkhead_X12_Upper", -98f);
            AddBulkheadDoor("Bulkhead X=12m (Lower Deck)", 12.0f, -1.35f, 0f, "Pivot_Bulkhead_X12_Lower", -98f);
            AddBulkheadDoor("Bulkhead X=22m (Upper Hall)", 22.0f, 1.1f, 0f, "Pivot_Bulkhead_X22_Upper", 98f);
            AddBulkheadDoor("Bulkhead X=22m (Warehouse)", 22.0f, -1.35f, 0f, "Pivot_Bulkhead_X22_Lower", 98f);

            // USER-FIX-15 + VIS19-03 + GI4-29 + USER-FIX-38: ALL FOUR X=42m openings use unified C-08 watertight gates!
            // BOTH Upper Port (+98 deg) & Upper Stbd (-98 deg) swing forward flush against the empty outer Hall walls
            // so BOTH Reactor perimeter catwalks (Shots 59 & 60) are 100% unobstructed!
            AddBulkheadDoor("Cyclops Gate X=42m (Upper Port)", 42.0f, 1.10f, 1.72f, "Pivot_Bulkhead_X42_Upper_Port", 98f);
            AddBulkheadDoor("Cyclops Gate X=42m (Upper Stbd)", 42.0f, 1.10f, -1.72f, "Pivot_Bulkhead_X42_Upper_Stbd", -98f);
            AddBulkheadDoor("Cyclops Gate X=42m (Lower Port)", 42.0f, -1.35f, 1.72f, "Pivot_Bulkhead_X42_Lower_Port", -98f);
            AddBulkheadDoor("Cyclops Gate X=42m (Lower Stbd)", 42.0f, -1.35f, -1.72f, "Pivot_Bulkhead_X42_Lower_Stbd", 98f);
        }

        private void AddBulkheadDoor(string doorName, float shipX, float deckMidY, float sideZ, string sculptedPivotName, float openSwingDeg)
        {
            int idx = _bulkheadDoors.Count;
            Vector3 localPos = NuclearPowerGridSystem.ShipToUnityLocal(shipX, deckMidY, sideZ);

            var rig = GetComponent<AlfaSubRig>();
            Transform sculptedPivot = null;
            if (!string.IsNullOrEmpty(sculptedPivotName))
            {
                sculptedPivot = (rig != null ? rig.FindNode(sculptedPivotName) : null)
                             ?? NuclearPowerGridSystem.FindDeepChild(transform, sculptedPivotName);
            }

            // The wall colliders leave a wider construction opening than the
            // visible C-08 jambs. Leave the tread flush with the deck.
            for (int side = -1; side <= 1; side += 2)
            {
                var jamb = new GameObject($"Solid_BulkheadJamb_{idx + 1}_{side}");
                jamb.transform.SetParent(transform, false);
                jamb.transform.localPosition = localPos + Vector3.right * (0.79f * side);
                jamb.AddComponent<BoxCollider>().size = new Vector3(0.36f, 2.10f, 0.18f);
            }

            // Physical watertight blocker collider (USER-FIX-97: closed by default; disabled when door opens >= 50%)
            var sealGo = new GameObject($"BulkheadDoorSeal_{idx + 1}");
            sealGo.transform.SetParent(transform, false);
            sealGo.transform.localPosition = localPos;
            var sealCol = sealGo.AddComponent<BoxCollider>();
            sealCol.size = new Vector3(1.45f, 2.15f, 0.25f);
            sealCol.enabled = true;

            Transform fallbackVisual = null;
            Quaternion sculptedClosedRot = Quaternion.identity;
            if (sculptedPivot != null)
            {
                sculptedClosedRot = sculptedPivot.localRotation;
                // The stationary seal handles blocking; the dedicated leaf trigger
                // handles clicks. Decorative moving meshes need no solid shape.
                foreach (var mesh in sculptedPivot.GetComponentsInChildren<MeshCollider>(true))
                    if (!mesh.isTrigger) mesh.enabled = false;
            }
            else
            {
                var leafGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                leafGo.name = $"BulkheadDoorVisual_{idx + 1}";
                leafGo.transform.SetParent(sealGo.transform, false);
                leafGo.transform.localPosition = Vector3.zero;
                leafGo.transform.localScale = new Vector3(1.40f, 2.10f, 0.14f);
                var leafCol = leafGo.GetComponent<Collider>();
                if (leafCol != null) Destroy(leafCol);
                var leafR = leafGo.GetComponent<Renderer>();
                if (leafR != null)
                {
                    if (_fallbackDoorLeafMat == null)
                    {
                        _fallbackDoorLeafMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                            transform, new Color(0.74f, 0.79f, 0.84f), false, new Color(0.95f, 0.45f, 0.08f), 0.25f);
                    }
                    leafR.sharedMaterial = _fallbackDoorLeafMat;
                }
                leafGo.SetActive(true);
                fallbackVisual = leafGo.transform;
            }

            // Doorway-spanning LayerID.Useable leaf collider so closed doors are clickable from both sides even in the center.
            // [NEXT-27] Configured as a pure LayerID.Useable trigger (accepted 100% by Targeting.GetTarget/Filter via
            // QueryTriggerInteraction.Collide, while generating ZERO PhysX contact manifolds / speculative CCD sweeps on
            // AlfaSubmarine's dynamic compound Rigidbody and requiring ZERO runtime IgnoreCollision churn when toggled!).
            var leafInteractCol = SpawnInteractable($"Interact_BulkheadDoor_{idx + 1}_Leaf",
                localPos, new Vector3(1.42f, 2.12f, 0.32f),
                () => GetBulkheadDoorHoverLabel(idx, doorName),
                null,
                () => SetBulkheadDoorOpen(idx, !IsBulkheadDoorOpen(idx), immediate: false));
            if (leafInteractCol != null)
            {
                leafInteractCol.isTrigger = true;
                leafInteractCol.enabled = true;
            }

            _bulkheadDoors.Add(new BulkheadDoorState
            {
                name = doorName,
                localPos = localPos,
                isOpen = false,
                manualSealed = false,
                openProgress01 = 0f,
                openDuration = 0f,
                farDuration = 0f,
                lastAutoOpenTime = -10f,
                lastToggleTime = -10f,
                sealCollider = sealCol,
                leafInteractCollider = leafInteractCol,
                visualLeaf = fallbackVisual,
                sculptedPivot = sculptedPivot,
                sculptedClosedRot = sculptedClosedRot,
                openSwingDeg = openSwingDeg
            });

            // Dual-sided bulkhead door control panels mounted cleanly on the inboard pier side within 2m GUIHand reach!
            float panelOffsetX = sideZ == 0f ? 0.92f : (sideZ > 0f ? -0.82f : 0.82f);
            var fwdPanelCol = SpawnInteractable($"Interact_BulkheadDoor_{idx + 1}_Fwd",
                localPos + new Vector3(panelOffsetX, 0.10f, 0.45f), new Vector3(0.65f, 1.4f, 0.55f),
                () => GetBulkheadDoorHoverLabel(idx, doorName),
                null,
                () => SetBulkheadDoorOpen(idx, !IsBulkheadDoorOpen(idx), immediate: false));
            if (fwdPanelCol != null) fwdPanelCol.isTrigger = true;

            var aftPanelCol = SpawnInteractable($"Interact_BulkheadDoor_{idx + 1}_Aft",
                localPos + new Vector3(panelOffsetX, 0.10f, -0.45f), new Vector3(0.65f, 1.4f, 0.55f),
                () => GetBulkheadDoorHoverLabel(idx, doorName),
                null,
                () => SetBulkheadDoorOpen(idx, !IsBulkheadDoorOpen(idx), immediate: false));
            if (aftPanelCol != null) aftPanelCol.isTrigger = true;
        }

        private string GetBulkheadDoorHoverLabel(int idx, string doorName)
        {
            if (idx < 0 || idx >= _bulkheadDoors.Count) return doorName;
            var d = _bulkheadDoors[idx];
            if (d.isOpen)
                return AlfaLoc.Pick($"Seal Watertight Bulkhead ({doorName})", $"手动闭锁水密隔舱门 (#{idx + 1})", $"Закрыть гермодверь № {idx + 1}");
            if (d.manualSealed)
                return AlfaLoc.Pick($"Unseal Locked Bulkhead ({doorName})", $"解除手动闭锁水密门 (#{idx + 1})", $"Снять блокировку гермодвери № {idx + 1}");
            return AlfaLoc.Pick($"Open Watertight Bulkhead ({doorName})", $"开启水密隔舱门 (#{idx + 1})", $"Открыть гермодверь № {idx + 1}");
        }

        /// <summary>
        /// [NEXT-27] Validates once via FMOD StudioSystem that the door sound event exists in loaded banks AND is a finite
        /// one-shot event before calling FMODUWE.PlayOneShot, with a 0.22s per-submarine debounce so simultaneous auto-open
        /// + click transitions can never spam or stall FMOD Studio.
        /// </summary>
        private void PlayDoorSfxValidatedSafe(Vector3 worldPos)
        {
            float now = Time.unscaledTime;
            if (now - _lastDoorSfxTime < 0.22f) return;
            _lastDoorSfxTime = now;

            try
            {
                if (_doorFmodOneShotValidState == 0)
                {
                    FMOD.RESULT res = FMODUnity.RuntimeManager.StudioSystem.getEvent("event:/sub/base/door_open", out FMOD.Studio.EventDescription desc);
                    bool ok = res == FMOD.RESULT.OK && desc.isValid();
                    if (ok && desc.isOneshot(out bool isOneshot) == FMOD.RESULT.OK)
                    {
                        ok = isOneshot;
                    }
                    _doorFmodOneShotValidState = ok ? 1 : -1;
                }
                if (_doorFmodOneShotValidState == 1)
                {
                    AlfaSoundscapeHarvester.PlayBulkheadDoorSound(worldPos);
                }
            }
            catch
            {
                _doorFmodOneShotValidState = -1;
            }
        }

        /// <summary>
        /// [NEXT-09] Collects all removable extinguisher bottle/tank/hose/nozzle objects inside a cloned vanilla
        /// FireExtinguisherHolder while keeping the wall mounting plate and clamping bracket visible.
        /// </summary>
        private static void CollectBuiltInExtinguisherBottleObjects(GameObject holderClone, GameObject nativeTankObj, List<GameObject> outBottleObjects)
        {
            if (holderClone == null || outBottleObjects == null) return;
            if (nativeTankObj != null && !outBottleObjects.Contains(nativeTankObj))
            {
                outBottleObjects.Add(nativeTankObj);
            }

            Transform[] allTfs = holderClone.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allTfs.Length; i++)
            {
                Transform t = allTfs[i];
                if (t == null || t == holderClone.transform) continue;
                if (nativeTankObj != null && t.IsChildOf(nativeTankObj.transform)) continue;

                string n = t.name;
                bool nameIsBracket = n.IndexOf("holder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("bracket", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("clamp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("mount", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("wall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("plate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("base", StringComparison.OrdinalIgnoreCase) >= 0;
                if (nameIsBracket) continue;

                bool nameIsBottle = n.IndexOf("extinguish", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("tank", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("bottle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("cylinder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("canister", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("nozzle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("hose", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    n.IndexOf("tube", StringComparison.OrdinalIgnoreCase) >= 0;
                if (nameIsBottle)
                {
                    if (!outBottleObjects.Contains(t.gameObject))
                    {
                        outBottleObjects.Add(t.gameObject);
                    }
                    continue;
                }

                Renderer rend = t.GetComponent<Renderer>();
                if (rend != null && rend.sharedMaterials != null)
                {
                    for (int m = 0; m < rend.sharedMaterials.Length; m++)
                    {
                        Material mat = rend.sharedMaterials[m];
                        if (mat == null) continue;
                        string mn = mat.name;
                        if (mn.IndexOf("holder", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (mn.IndexOf("fire_extinguisher", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mn.IndexOf("FireExtinguisher", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (!outBottleObjects.Contains(t.gameObject))
                            {
                                outBottleObjects.Add(t.gameObject);
                            }
                            break;
                        }
                    }
                }
            }
        }

        private void ApplyExtinguisherVisualState(int stationIndex, bool available)
        {
            if (stationIndex < 0 || stationIndex >= _extinguisherVisualGroups.Length) return;
            var group = _extinguisherVisualGroups[stationIndex];
            if (group == null) return;
            for (int i = 0; i < group.Count; i++)
            {
                if (group[i] != null)
                {
                    group[i].SetActive(available);
                }
            }
        }

        /// <summary>
        /// [NEXT-09] Belt-and-suspenders runtime scan hiding legacy baked extinguisher placeholders and any stray
        /// curved pipe hook / bracket remnant near the wall extinguisher stations.
        /// </summary>
        private void HideLegacyExtinguisherHooksAndPlaceholders(bool hideExtinguisherBodies)
        {
            try
            {
                if (hideExtinguisherBodies)
                {
                    AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Bodies_4x", false);
                    AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Red_Bands_Levers", false);
                    AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Red_Bands_Lever", false);
                    AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Hoses_Nozzles", false);
                    AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Brackets", false);
                    AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Gauges", false);
                }

                Renderer[] allRends = GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < allRends.Length; i++)
                {
                    Renderer r = allRends[i];
                    if (r == null || r.gameObject == null) continue;
                    if (r.transform.name.StartsWith("Vanilla_", StringComparison.OrdinalIgnoreCase)) continue;

                    string n = r.gameObject.name;
                    bool explicitLegacyHook = n.IndexOf("Extinguisher_Hook", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              n.IndexOf("Fire_Hook", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              n.IndexOf("Legacy_Hook", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              n.IndexOf("Pipe_Hook", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (explicitLegacyHook)
                    {
                        r.enabled = false;
                        continue;
                    }

                    // If a small standalone grab-handle / curved pipe hook (< 0.95m total span, NOT a full-ship merged rail mesh)
                    // sits right beside a FireStationSpec (< 0.58m), hide it cleanly.
                    if (n.IndexOf("Grab", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Hook", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        MeshFilter mf = r.GetComponent<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null && mf.sharedMesh.bounds.size.magnitude < 0.95f)
                        {
                            Vector3 centerLocal = transform.InverseTransformPoint(r.bounds.center);
                            for (int s = 0; s < FireStationSpecs.Length; s++)
                            {
                                if (Vector3.Distance(centerLocal, FireStationSpecs[s].wallLocalPos) < 0.58f)
                                {
                                    r.enabled = false;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void SetupWallFireExtinguishers()
        {
            if (_extinguisherAvailable.Count > 0) return;

            for (int i = 0; i < FireStationSpecs.Length; i++)
            {
                int idx = i;
                var spec = FireStationSpecs[i];
                Vector3 outwardDir = Quaternion.Euler(0f, spec.outwardYawDeg, 0f) * Vector3.forward;
                // Center LayerID.Useable collider on the 3D bottle (+0.16m proud of wall surface) so raycasts clear solid bulkhead colliders!
                Vector3 interactLocalPos = spec.wallLocalPos + outwardDir * 0.16f;
                _extinguisherAvailable.Add(true);
                SpawnInteractable($"Interact_FireExtinguisher_{idx + 1}",
                    interactLocalPos, new Vector3(0.44f, 0.76f, 0.26f),
                    () => _extinguisherAvailable[idx]
                        ? AlfaLoc.Pick($"Take Fire Extinguisher #{idx + 1}", $"取下墙挂灭火器 #{idx + 1}", $"Взять огнетушитель № {idx + 1}")
                        : AlfaLoc.Pick($"Restock Fire Extinguisher Bracket #{idx + 1}", $"挂回灭火器至壁挂架 #{idx + 1}", $"Вернуть огнетушитель в крепление № {idx + 1}"),
                    null,
                    () => TakeOrRestockFireExtinguisher(idx));
            }
        }

        private struct IntercomStationSpec
        {
            public string enName;
            public string ruName;
            public string zhName;
            public Vector3 keypadLocalPos;
            public Vector3 landingLocalPos;
            public float landingYawDeg;
        }

        private static readonly IntercomStationSpec[] IntercomSpecs =
        {
            new IntercomStationSpec { enName = "Bridge Helm", ruName = "Мостик",          zhName = "前舰桥指挥室",   keypadLocalPos = new Vector3(1.45f,  1.45f,  18.25f), landingLocalPos = new Vector3(0f,  1.42f,  18.80f), landingYawDeg =   0f },
            new IntercomStationSpec { enName = "Mobile Scanner Room", ruName = "Сканерная",  zhName = "移动扫描仪室",   keypadLocalPos = new Vector3(1.45f,  1.45f,   8.25f), landingLocalPos = new Vector3(0f,  1.42f,  12.80f), landingYawDeg =   0f },
            new IntercomStationSpec { enName = "20m Smart Warehouse", ruName = "Грузовой склад",  zhName = "20m 智能物流仓", keypadLocalPos = new Vector3(1.45f, -1.05f,   7.65f), landingLocalPos = new Vector3(0f, -1.06f,   6.20f), landingYawDeg = 180f },
            new IntercomStationSpec { enName = "Nuclear Reactor Core", ruName = "Реакторный отсек", zhName = "核反应堆舱",     keypadLocalPos = new Vector3(1.55f, -1.05f, -11.75f), landingLocalPos = new Vector3(0f, -1.06f, -13.45f), landingYawDeg = 180f },
            new IntercomStationSpec { enName = "Prawn Spherical Bay", ruName = "Док «КРАБа»",  zhName = "海虾球形机库",   keypadLocalPos = new Vector3(1.25f, +0.12f, -20.55f), landingLocalPos = new Vector3(0f,  0.10f, -20.85f), landingYawDeg = 180f }
        };

        private readonly int[] _intercomSelectedDest = new int[5];

        private void SetupShipboardIntercomNetwork()
        {
            for (int i = 0; i < IntercomSpecs.Length; i++)
            {
                int stationIdx = i;
                _intercomSelectedDest[i] = (i + 2) % IntercomSpecs.Length;
                string goName = $"Interact_ShipIntercom_{i + 1}";
                if (transform.Find(goName) != null) continue;

                var go = new GameObject(goName);
                go.transform.SetParent(transform, false);
                go.transform.localPosition = IntercomSpecs[i].keypadLocalPos;
                var col = go.AddComponent<BoxCollider>();
                col.size = new Vector3(0.32f, 0.42f, 0.32f);
                NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);

                var target = go.AddComponent<AlfaIntercomHandTarget>();
                target.Owner = this;
                target.StationIndex = stationIdx;
            }
        }

        internal string GetIntercomHoverText(int stationIdx)
        {
            int destIdx = GetValidIntercomDest(stationIdx);
            var spec = IntercomSpecs[destIdx];
            string destLabel = AlfaLoc.Pick(spec.enName, spec.zhName, spec.ruName);
            return AlfaLoc.Pick(
                $"Ship Intercom -> {destLabel}  ([R] Cycle)",
                $"舰内快传内通 -> {destLabel}（按 [R] 切换目标舱）", $"Корабельная связь → {destLabel} ([R] — сменить пункт)");
        }

        internal void CycleIntercomDestination(int stationIdx)
        {
            if (stationIdx < 0 || stationIdx >= IntercomSpecs.Length) return;
            int next = (_intercomSelectedDest[stationIdx] + 1) % IntercomSpecs.Length;
            if (next == stationIdx) next = (next + 1) % IntercomSpecs.Length;
            _intercomSelectedDest[stationIdx] = next;
            AlfaSoundscapeHarvester.PlayUiClick(transform.TransformPoint(IntercomSpecs[stationIdx].keypadLocalPos));
        }

        private int GetValidIntercomDest(int stationIdx)
        {
            int d = Mathf.Clamp(_intercomSelectedDest[stationIdx], 0, IntercomSpecs.Length - 1);
            if (d == stationIdx) d = (d + 1) % IntercomSpecs.Length;
            return d;
        }

        internal void ActivateIntercomTransit(int stationIdx)
        {
            if (_isIntercomTransiting || _isClimbing || _isAirlockTransiting || Player.main == null || Player.main.GetVehicle() != null) return;
            int destIdx = GetValidIntercomDest(stationIdx);
            StartCoroutine(IntercomBlinkTransitRoutine(destIdx));
        }

        private GameObject _intercomBlinkCanvasGo;
        private UnityEngine.UI.Image _intercomBlinkImg;

        private void EnsureIntercomBlinkOverlay()
        {
            if (_intercomBlinkCanvasGo != null && _intercomBlinkImg != null) return;
            _intercomBlinkCanvasGo = new GameObject("Alfa_IntercomBlinkOverlay");
            var canvas = _intercomBlinkCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32700;
            _intercomBlinkImg = _intercomBlinkCanvasGo.AddComponent<UnityEngine.UI.Image>();
            _intercomBlinkImg.raycastTarget = false;
            _intercomBlinkImg.color = new Color(0.01f, 0.05f, 0.09f, 0f);
            _intercomBlinkCanvasGo.SetActive(false);
        }

        private IEnumerator IntercomBlinkTransitRoutine(int destIdx)
        {
            _isIntercomTransiting = true;
            var spec = IntercomSpecs[destIdx];
            AlfaSoundscapeHarvester.PlayUiClick(Player.main.transform.position);
            EnsureIntercomBlinkOverlay();
            if (_intercomBlinkCanvasGo != null && _intercomBlinkImg != null)
            {
                _intercomBlinkCanvasGo.SetActive(true);
                float t = 0f;
                while (t < 0.08f)
                {
                    t += Time.unscaledDeltaTime;
                    _intercomBlinkImg.color = new Color(0.01f, 0.05f, 0.09f, Mathf.Clamp01(t / 0.08f) * 0.90f);
                    yield return null;
                }
            }
            else
            {
                yield return new WaitForSeconds(0.08f);
            }

            if (Player.main != null)
            {
                Vector3 dstWorld = transform.TransformPoint(spec.landingLocalPos);
                if (Player.main.rigidBody != null && !Player.main.rigidBody.isKinematic)
                {
                    Player.main.rigidBody.velocity = Vector3.zero;
                    Player.main.rigidBody.angularVelocity = Vector3.zero;
                }
                Player.main.SetPosition(dstWorld);
                ApplyFirstPersonWorldYawAndPitch(transform.eulerAngles.y + spec.landingYawDeg, 0f);
                Physics.SyncTransforms();
                PlayDoorSfxValidatedSafe(dstWorld);
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"Intercom Express: Arrived at {spec.enName}",
                    $"舰内直通车：已抵达【{spec.zhName}】", $"Вы прибыли в отсек: {spec.ruName}"));
            }

            if (_intercomBlinkCanvasGo != null && _intercomBlinkImg != null)
            {
                float t = 0f;
                while (t < 0.09f)
                {
                    t += Time.unscaledDeltaTime;
                    _intercomBlinkImg.color = new Color(0.01f, 0.05f, 0.09f, (1f - Mathf.Clamp01(t / 0.09f)) * 0.90f);
                    yield return null;
                }
                _intercomBlinkImg.color = new Color(0.01f, 0.05f, 0.09f, 0f);
                _intercomBlinkCanvasGo.SetActive(false);
            }
            else
            {
                yield return new WaitForSeconds(0.09f);
            }
            _isIntercomTransiting = false;
        }

        private Collider SpawnInteractable(string goName, Vector3 localPos, Vector3 size, Func<string> dynamicLabel, Func<string> sub, Action onClick)
        {
            var existing = transform.Find(goName);
            if (existing != null) return existing.GetComponent<Collider>();
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            var col = go.AddComponent<BoxCollider>();
            col.size = size;
            NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
            var target = go.AddComponent<AlfaActionHandTarget>();
            target.dynamicHoverText = dynamicLabel;
            target.dynamicSubscript = sub;
            target.onClickAction = onClick;
            return col;
        }

        private void Update()
        {
            // USER-FIX-28 + USER-FIX-59: Drive all 3 personnel hatch lids cleanly (animated coroutines override during transit!)
            float animDt = Time.deltaTime;
            if (animDt > 0f && animDt <= 0.5f)
            {
                if (!_isAirlockTransiting && forwardAirlockOuterHatchPivot != null)
                {
                    if (_fwdOuterHatchOpenTimer > 0f)
                    {
                        _fwdOuterHatchOpenTimer -= animDt;
                        _fwdOuterHatchOpen01 = Mathf.MoveTowards(_fwdOuterHatchOpen01, 1f, 3.8f * animDt);
                    }
                    else if (_fwdOuterHatchOpen01 > 0f)
                    {
                        _fwdOuterHatchOpen01 = Mathf.MoveTowards(_fwdOuterHatchOpen01, 0f, 2.8f * animDt);
                    }
                    forwardAirlockOuterHatchPivot.localRotation = _fwdOuterHatchClosedRot * Quaternion.Euler(95f * _fwdOuterHatchOpen01, 0f, 0f);
                }

                // R-15: Gently spin overhead duct ventilation fans above the ceiling glass
                for (int i = 0; i < _spinningOverheadFans.Count; i++)
                {
                    if (_spinningOverheadFans[i] != null)
                    {
                        _spinningOverheadFans[i].Rotate(0f, 0f, 52f * animDt, Space.Self);
                    }
                }

                // [B3-05 + NEXT-27 + NEXT-32] Dual-Mode Bulkhead Doors (with re-entrancy lock, hysteresis & halved radii!):
                // - Normal cruise (0 fires, 0 breaches, !manualSealed, and not in automated QA harness):
                //   auto-open <= 1.20m (halved from 2.40m) & auto-close > 1.65m (halved from 3.30m) after 1.8s!
                // - Damage control / manualSealed / automated test: manual control + anti-pinch safety rebound!
                StepBulkheadDoorsSafe(animDt);
            }

            if (!_initialized || Player.main == null || Player.main.GetVehicle() != null || Time.time - _lastAirlockInteractTime < 0.45f) return;
            if (Player.main.GetPDA() != null && Player.main.GetPDA().isOpen) return;

            bool inside = IsPlayerInsideSub || (Player.main.GetCurrentSub() != null && Player.main.GetCurrentSub().gameObject == gameObject);
            Vector3 playerPos = Player.main.transform.position;

            // P0-BOARD-04: Always provide effortless [E] proximity ladder climbing whenever standing beside ANY ladder
            // (Interact_Ladder_* HandTargets already display native HandReticle.main when looked at; zero legacy screen banners!)
            if (inside && !_isClimbing)
            {
                Vector3 playerLocal = transform.InverseTransformPoint(playerPos);
                int nearestLadder = -1;
                bool nearestClimbUp = true;
                // [A2-08] Tightened [E] proximity trigger radius from 1.65m to 1.15m so passing doorways never hijacks [E]!
                float bestSq = 1.15f * 1.15f;

                for (int i = 0; i < _ladders.Count; i++)
                {
                    var lad = _ladders[i];
                    // Check Bottom (climb up)
                    Vector3 dBot = playerLocal - lad.lowerLocalPos;
                    float hSqBot = dBot.x * dBot.x + dBot.z * dBot.z;
                    if (Mathf.Abs(dBot.y) < 1.35f && hSqBot < bestSq)
                    {
                        bestSq = hSqBot;
                        nearestLadder = i;
                        nearestClimbUp = true;
                    }
                    // Check Top (climb down)
                    Vector3 dTop = playerLocal - lad.upperLocalPos;
                    float hSqTop = dTop.x * dTop.x + dTop.z * dTop.z;
                    if (Mathf.Abs(dTop.y) < 1.35f && hSqTop < bestSq)
                    {
                        bestSq = hSqTop;
                        nearestLadder = i;
                        nearestClimbUp = false;
                    }
                }

                if (nearestLadder >= 0)
                {
                    if (Input.GetKeyDown(KeyCode.E))
                    {
                        _lastAirlockInteractTime = Time.time;
                        ClimbLadder(nearestLadder, nearestClimbUp);
                        return;
                    }
                }
            }

            // If AlfaInteriorController is attached, it already handles the airlock proximity [E]/[F] convenience keys
            var interior = GetComponent<AlfaInteriorController>();
            if (interior != null) return;

            if (!inside)
            {
                // Effortless proximity fallback when swimming right beneath Forward Airlock or above Conning Hatch
                if (ForwardAirlockExteriorCollider != null &&
                    Vector3.Distance(playerPos, ForwardAirlockExteriorCollider.bounds.center) <= 4.2f)
                {
                    if (Input.GetKeyDown(KeyCode.E))
                    {
                        _lastAirlockInteractTime = Time.time;
                        EnterSubmarineViaAirlock(false);
                    }
                }
                else if (ConningHatchExteriorCollider != null &&
                    Vector3.Distance(playerPos, ConningHatchExteriorCollider.bounds.center) <= 3.8f)
                {
                    if (Input.GetKeyDown(KeyCode.E))
                    {
                        _lastAirlockInteractTime = Time.time;
                        EnterSubmarineViaAirlock(true);
                    }
                }
            }
            else
            {
                if (ForwardAirlockInteriorCollider != null &&
                    Vector3.Distance(playerPos, ForwardAirlockInteriorCollider.bounds.center) <= 2.3f)
                {
                    if (Input.GetKeyDown(KeyCode.E))
                    {
                        _lastAirlockInteractTime = Time.time;
                        ExitSubmarineViaAirlock(false);
                    }
                }
            }
        }

        /// <summary>
        /// Smoothly climbs the specified vertical ladder up or down (0-based index: 0..4 primary, 5 Prawn bay).
        /// </summary>
        public bool ClimbLadder(int ladderIndex, bool climbUp, bool instantForTest = false)
        {
            if (!_initialized) Initialize();
            if (ladderIndex < 0 || ladderIndex >= _ladders.Count) return false;
            if (Player.main == null || Player.main.GetVehicle() != null) return false;
            if (_isClimbing && !instantForTest) return false;

            var def = _ladders[ladderIndex];
            Vector3 destWorld = transform.TransformPoint(climbUp ? def.upperLandingLocal : def.lowerLandingLocal);



            if (instantForTest)
            {
                if (Player.main.rigidBody != null && !Player.main.rigidBody.isKinematic)
                {
                    Player.main.rigidBody.velocity = Vector3.zero;
                    Player.main.rigidBody.angularVelocity = Vector3.zero;
                }
                Player.main.SetPosition(destWorld);
                CompleteLadderClimb(ladderIndex, climbUp);
            }
            else
            {
                StartCoroutine(SmoothClimbRoutine(ladderIndex, climbUp, def, destWorld));
            }
            return true;
        }

        private IEnumerator SmoothClimbRoutine(int ladderIndex, bool climbUp, LadderDefinition def, Vector3 targetWorld)
        {
            _isClimbing = true;

            // USER-FIX-59: Lock conflicting player physics & input during smooth vertical ladder climb so capsule NEVER snags or bounces!
            Rigidbody prb = Player.main != null ? Player.main.rigidBody : null;
            PlayerController pc = Player.main != null ? Player.main.playerController : null;
            bool prevInput = pc == null || pc.inputEnabled;

            var playerCols = CollectAllPlayerColliders();
            var deckCols = new List<Collider>(16);
            var allSubCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allSubCols.Length; i++)
            {
                var c = allSubCols[i];
                if (c == null || !c.enabled) continue;
                string cn = c.gameObject.name;
                if (cn.IndexOf("Walk_UpperDeck", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cn.IndexOf("Walk_PrawnBay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cn.IndexOf("Solid_Prawn", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    deckCols.Add(c);
                }
            }

            SetDeckPassThrough(playerCols, deckCols, true);
            if (pc != null) pc.inputEnabled = false;
            if (prb != null)
            {
                if (!prb.isKinematic)
                {
                    prb.velocity = Vector3.zero;
                    prb.angularVelocity = Vector3.zero;
                }
                prb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                prb.detectCollisions = false;
                prb.isKinematic = true;
            }
            try
            {
                Vector3 startWorld = Player.main != null ? Player.main.transform.position : targetWorld;
                Vector3 startLocal = transform.InverseTransformPoint(startWorld);
                Vector3 endLocal = climbUp ? def.upperLandingLocal : def.lowerLandingLocal;

                // USER-FIX-84 + NEXT-29: Authentic 3-Phase Vertical Ladder Climb Facing Rungs Squarely!
                //   - In Subnautica, horizontal first-person yaw lives on MainCameraControl.main.rotationX while
                //     Player.main.transform.rotation stays upright at Quaternion.identity!
                //   - Driving MainCameraControl.main.rotationX/rotationY directly eliminates 180-deg compounded root+camera
                //     yaw inversion and keeps the player facing the physical ladder rungs 100% squarely!
                float shaftX = def.shaftCenterLocal.x;
                float shaftZ = def.shaftCenterLocal.z;
                Vector3 shaftStartLocal = new Vector3(shaftX, startLocal.y, shaftZ);
                Vector3 shaftEndLocal = new Vector3(shaftX, endLocal.y + (climbUp ? 0.08f : 0.0f), shaftZ);

                float subWorldYaw = transform.eulerAngles.y;
                GetCurrentFirstPersonWorldYawAndPitch(out float startWorldYaw, out float startPitch);
                float faceRungsWorldYaw = subWorldYaw + def.rungFaceYawDeg;
                float stepOffLocalYaw = climbUp ? def.stepOffUpYawDeg : def.stepOffDownYawDeg;
                float stepOffWorldYaw = subWorldYaw + stepOffLocalYaw;

                PlayTransitSfxSafe(startWorld, 0.75f,
                    climbUp ? "event:/sub/base/climb_up" : "event:/sub/base/climb_down",
                    "event:/sub/base/climb_up",
                    "event:/player/climb_ladder",
                    "event:/sub/base/enter_hatch",
                    "event:/sub/cyclops/docking_doors_close");

                // [A2-08] Smoothed 3-phase climb duration to 1.35s
                const float duration = 1.35f;
                float t = 0f;
                bool playedMidRungSfx = false;

                while (t < duration && Player.main != null)
                {
                    t += Time.deltaTime;
                    float u = Mathf.Clamp01(t / duration);
                    Vector3 curLocal;
                    float curWorldYaw;
                    float curPitch;

                    if (u < 0.20f)
                    {
                        float p1 = Mathf.SmoothStep(0f, 1f, u / 0.20f);
                        curLocal = Vector3.Lerp(startLocal, shaftStartLocal, p1);
                        curWorldYaw = Mathf.LerpAngle(startWorldYaw, faceRungsWorldYaw, p1);
                        curPitch = Mathf.LerpAngle(startPitch, climbUp ? -5.5f : +5.5f, p1);
                    }
                    else if (u < 0.82f)
                    {
                        float p2 = (u - 0.20f) / 0.62f;
                        // Hand-over-hand 5-rung vertical pull cadence + subtle lateral shoulder sway!
                        float rungPhase = p2 * Mathf.PI * 10f; // 5 full left-right hand pulls
                        float pullProgress = Mathf.Clamp01(p2 + 0.022f * Mathf.Sin(rungPhase));
                        curLocal = Vector3.Lerp(shaftStartLocal, shaftEndLocal, pullProgress);
                        if (Mathf.Abs(def.rungFaceYawDeg) > 135f)
                        {
                            curLocal.x += Mathf.Sin(rungPhase * 0.5f) * 0.024f;
                        }
                        else
                        {
                            curLocal.z += Mathf.Sin(rungPhase * 0.5f) * 0.024f;
                        }
                        curLocal.y += Mathf.Sin(rungPhase) * 0.018f;

                        curWorldYaw = faceRungsWorldYaw + Mathf.Sin(rungPhase * 0.5f) * 1.4f;
                        curPitch = (climbUp ? -5.5f : +5.5f) + Mathf.Sin(rungPhase) * 2.2f;

                        if (!playedMidRungSfx && p2 >= 0.48f)
                        {
                            playedMidRungSfx = true;
                            PlayTransitSfxSafe(Player.main.transform.position, 0.55f,
                                "event:/player/climb_ladder",
                                climbUp ? "event:/sub/base/climb_up" : "event:/sub/base/climb_down",
                                "event:/sub/base/climb_up",
                                "event:/sub/base/enter_hatch");
                        }
                    }
                    else
                    {
                        float p3 = Mathf.SmoothStep(0f, 1f, (u - 0.82f) / 0.18f);
                        curLocal = Vector3.Lerp(shaftEndLocal, endLocal, p3);
                        curWorldYaw = Mathf.LerpAngle(faceRungsWorldYaw, stepOffWorldYaw, p3);
                        curPitch = Mathf.LerpAngle(climbUp ? -5.5f : +5.5f, 0f, p3);
                    }

                    Player.main.SetPosition(transform.TransformPoint(curLocal));
                    ApplyFirstPersonWorldYawAndPitch(curWorldYaw, curPitch);
                    yield return null;
                }

                if (Player.main != null)
                {
                    Vector3 finalWorld = transform.TransformPoint(endLocal);
                    Player.main.SetPosition(finalWorld);
                    ApplyFirstPersonWorldYawAndPitch(stepOffWorldYaw, 0f);
                    if (prb != null) prb.position = finalWorld;
                    Physics.SyncTransforms();
                }
            }
            finally
            {
                SetDeckPassThrough(playerCols, deckCols, false);
                if (prb != null)
                {
                    prb.detectCollisions = true;
                    if (!prb.isKinematic)
                    {
                        prb.velocity = Vector3.zero;
                        prb.angularVelocity = Vector3.zero;
                    }
                }
                if (pc != null)
                {
                    pc.inputEnabled = prevInput;
                    pc.SetEnabled(true);
                }
                // Restore dry-walking GroundMotor cleanly WITHOUT clobbering rigidBody.isKinematic!
                Player pNow = Player.main;
                if (pNow != null)
                {
                    try
                    {
                        pNow.SetPrecursorOutOfWater(true);
                        pNow.SetMotorMode(Player.MotorMode.Walk);
                    }
                    catch { }
                }
                _isClimbing = false;
            }

            if (Player.main != null)
            {
                var interior = GetComponent<AlfaInteriorController>();
                if (interior) interior.EnterSubmarine(Player.main, climbUp ? def.upperLandingLocal : def.lowerLandingLocal);
                CompleteLadderClimb(ladderIndex, climbUp);
            }
        }

        private void CompleteLadderClimb(int ladderIndex, bool climbUp)
        {
            LastUsedLadderIndex = ladderIndex;
            TotalLadderClimbs++;
            OnLadderClimbed?.Invoke(ladderIndex, climbUp);
        }

        private static Collider[] CollectAllPlayerColliders()
        {
            if (Player.main == null) return Array.Empty<Collider>();
            var list = new List<Collider>(8);
            var childCols = Player.main.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < childCols.Length; i++)
            {
                if (childCols[i] != null && !list.Contains(childCols[i]))
                    list.Add(childCols[i]);
            }
            if (Player.mainCollider != null && !list.Contains(Player.mainCollider))
            {
                list.Add(Player.mainCollider);
            }
            if (Player.main.groundMotor != null)
            {
                var cc = Player.main.groundMotor.GetComponent<CharacterController>();
                if (cc != null && !list.Contains(cc))
                    list.Add(cc);
            }
            return list.ToArray();
        }

        private static void GetCurrentFirstPersonWorldYawAndPitch(out float worldYawDeg, out float pitchDeg)
        {
            worldYawDeg = 0f;
            pitchDeg = 0f;
            if (Player.main != null)
            {
                worldYawDeg = Player.main.transform.eulerAngles.y;
            }
            MainCameraControl mcc = MainCameraControl.main;
            if (mcc != null)
            {
                worldYawDeg += mcc.rotationX;
                pitchDeg = mcc.rotationY;
            }
        }

        private static void ApplyFirstPersonWorldYawAndPitch(float worldYawDeg, float pitchDeg)
        {
            if (Player.main == null) return;
            MainCameraControl mcc = MainCameraControl.main;
            if (mcc != null)
            {
                // Keep Player root upright at Quaternion.identity just like Subnautica's GroundMotor so mouse-look
                // yaw (MainCameraControl.rotationX) never compounds onto a rotated root transform!
                Player.main.transform.rotation = Quaternion.identity;
                mcc.rotationX = Mathf.Repeat(worldYawDeg + 180f, 360f) - 180f;
                mcc.rotationY = Mathf.Clamp(pitchDeg, -80f, 80f);
            }
            else
            {
                Player.main.transform.rotation = Quaternion.Euler(0f, worldYawDeg, 0f);
            }
        }

        private bool IsPlayerInDoorwayPinchZone(Vector3 doorLocalPos)
        {
            if (Player.main == null || Player.main.GetVehicle() != null) return false;
            Vector3 pLocal = transform.InverseTransformPoint(Player.main.transform.position);
            return Mathf.Abs(pLocal.z - doorLocalPos.z) < 0.50f &&
                   Mathf.Abs(pLocal.x - doorLocalPos.x) < 0.85f &&
                   Mathf.Abs(pLocal.y - doorLocalPos.y) < 1.55f;
        }

        /// <summary>
        /// Re-entrancy-locked bulkhead door update with directional proximity
        /// radii (1.80m approach, 1.65m leave) and a [0.18..0.32] collider hysteresis deadband so PxShapes
        /// on AlfaSubmarine's compound Rigidbody NEVER chatter or deadlock PhysX/FMOD.
        /// </summary>
        // Compartment end walls at ship stations 12, 22 and 42 m are at Unity Z +18, +8 and -12.
        private bool BordersBreachedCompartment(Vector3 doorPosition)
        {
            if (_damageSystem == null) return false;
            foreach (var breach in _damageSystem.BreachPoints)
            {
                if (breach == null || !breach.IsBreached) continue;
                Vector3 point = transform.InverseTransformPoint(breach.transform.position);
                if (point.y * doorPosition.y < 0f && Mathf.Abs(point.y) > 0.5f) continue;
                float first = point.z > 18f ? 18f : point.z > 8f ? 8f : -12f;
                float second = point.z > 18f ? 18f : point.z > 8f ? 18f : point.z > -12f ? 8f : -12f;
                if (Mathf.Abs(doorPosition.z - first) < 0.75f || Mathf.Abs(doorPosition.z - second) < 0.75f)
                    return true;
            }
            return false;
        }

        private void StepBulkheadDoorsSafe(float animDt)
        {
            if (_doorTransitionLock) return;
            _doorTransitionLock = true;
            try
            {
                if (_damageSystem == null) _damageSystem = GetComponent<AlfaDamageFireSystem>();
                bool emergencyActive = _damageSystem != null && (_damageSystem.ActiveFireCount > 0 || _damageSystem.ActiveBreachCount > 0);
                bool canAutoClose = !AutoCloseSuspended &&
                                    !AlfaSubController.SuppressHudForScreenshots &&
                                    Player.main != null;
                bool playerInsideForAutoDoor = canAutoClose &&
                                               !Plugin.IsAutomatedTestRunning &&
                                               !emergencyActive &&
                                               (IsPlayerInsideSub || (Player.main.GetCurrentSub() != null && Player.main.GetCurrentSub().gameObject == gameObject));
                Vector3 pLocalDoor = canAutoClose ? transform.InverseTransformPoint(Player.main.transform.position) : Vector3.zero;
                float now = Time.unscaledTime;

                for (int i = 0; i < _bulkheadDoors.Count; i++)
                {
                    var door = _bulkheadDoors[i];
                    bool changed = false;
                    bool playerInPinchZone = IsPlayerInDoorwayPinchZone(door.localPos);
                    float distance = Vector3.Distance(pLocalDoor, door.localPos);
                    bool inRange = playerInsideForAutoDoor && Mathf.Abs(pLocalDoor.y - door.localPos.y) < 1.55f &&
                                   distance <= BulkheadAutoOpenRadiusMeters;
                    bool approaching = inRange && !door.inApproachRange;
                    door.inApproachRange = inRange;
                    door.closestOpenDistance = Mathf.Min(door.closestOpenDistance, distance);
                    if (distance <= BulkheadAutoCloseRadiusMeters || distance > door.closestOpenDistance + 0.02f)
                        door.passedCloseRadius = true;
                    if (!inRange) door.passedCloseRadius = true;
                    changed = true;

                    if (door.isOpen)
                    {
                        if (canAutoClose)
                        {
                            if (playerInPinchZone)
                            {
                                door.farDuration = 0f;
                            }
                            else
                            {
                                door.openDuration += animDt;
                                float dist = Vector3.Distance(pLocalDoor, door.localPos);
                                float closeDistThreshold = Plugin.IsAutomatedTestRunning
                                    ? BulkheadAutoCloseTestRadiusMeters
                                    : BulkheadAutoCloseRadiusMeters;
                                float closeHoldSec = Plugin.IsAutomatedTestRunning ? 1.2f : 1.8f;
                                door.farDuration = dist > closeDistThreshold && (door.passedCloseRadius || Plugin.IsAutomatedTestRunning) ? door.farDuration + animDt : 0f;
                                if (door.openDuration > 1.5f &&
                                    (door.farDuration >= closeHoldSec || (emergencyActive && BordersBreachedCompartment(door.localPos)) ||
                                     (Plugin.IsAutomatedTestRunning && door.openDuration > 8.0f && dist > BulkheadAutoCloseTestFallbackRadiusMeters)))
                                {
                                    door.isOpen = false;
                                    if (Plugin.IsAutomatedTestRunning)
                                    {
                                        door.manualSealed = true;
                                    }
                                    door.openDuration = 0f;
                                    door.farDuration = 0f;
                                    door.lastToggleTime = now;
                                    PlayDoorSfxValidatedSafe(transform.TransformPoint(door.localPos));
                                }
                            }
                            changed = true;
                        }
                    }
                    else
                    {
                        if (approaching && !door.manualSealed)
                        {
                            door.isOpen = true;
                            door.openDuration = 0f;
                            door.farDuration = 0f;
                            door.lastAutoOpenTime = now;
                            door.closestOpenDistance = distance;
                            door.passedCloseRadius = distance <= BulkheadAutoCloseRadiusMeters;
                            door.lastToggleTime = now;
                            changed = true;
                            PlayDoorSfxValidatedSafe(transform.TransformPoint(door.localPos));
                        }
                        // [A2-09] Anti-pinch rebound: if closing onto a player inside doorway, pause & rebound open!
                        else if (door.openProgress01 > 0.001f && playerInPinchZone)
                        {
                            door.isOpen = true;
                            door.manualSealed = false;
                            door.openDuration = 0f;
                            door.farDuration = 0f;
                            door.lastAutoOpenTime = now;
                            changed = true;
                        }
                        else if (door.openDuration != 0f || door.farDuration != 0f)
                        {
                            door.openDuration = 0f;
                            door.farDuration = 0f;
                            changed = true;
                        }
                    }

                    float target01 = door.isOpen ? 1f : 0f;
                    if (Mathf.Abs(door.openProgress01 - target01) > 0.001f)
                    {
                        door.openProgress01 = Mathf.MoveTowards(door.openProgress01, target01, 4.8f * animDt);
                        if (door.sculptedPivot != null)
                        {
                            door.sculptedPivot.localRotation = door.sculptedClosedRot * Quaternion.Euler(0f, door.openSwingDeg * door.openProgress01, 0f);
                        }
                        changed = true;
                    }

                    // [NEXT-27] Wide hysteresis band on BulkheadDoorSeal_* so sealCollider.enabled NEVER oscillates:
                    //   - Opening: unseal early at openProgress01 >= 0.32f so walking player never wedges against doorway
                    //   - Closing: re-seal only when openProgress01 <= 0.18f (and doorway is clear)
                    bool curSealEnabled = door.sealCollider != null && door.sealCollider.enabled;
                    bool wantSealEnabled = curSealEnabled
                        ? (door.openProgress01 < 0.32f)
                        : (door.openProgress01 <= 0.18f);

                    if (wantSealEnabled && !curSealEnabled && playerInPinchZone)
                    {
                        door.isOpen = true;
                        door.manualSealed = false;
                        door.openProgress01 = Mathf.Max(door.openProgress01, 0.36f);
                        wantSealEnabled = false;
                        changed = true;
                    }

                    if (door.sealCollider != null && door.sealCollider.enabled != wantSealEnabled)
                    {
                        door.sealCollider.enabled = wantSealEnabled;
                    }

                    bool wantLeafInteract = door.openProgress01 < 0.50f;
                    if (door.visualLeaf != null && door.visualLeaf.gameObject.activeSelf != wantLeafInteract)
                    {
                        door.visualLeaf.gameObject.SetActive(wantLeafInteract);
                    }
                    if (door.leafInteractCollider != null && door.leafInteractCollider.enabled != wantLeafInteract)
                    {
                        door.leafInteractCollider.enabled = wantLeafInteract;
                    }

                    if (changed) _bulkheadDoors[i] = door;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[LadderAirlockSystem] StepBulkheadDoorsSafe guarded exception: {ex.Message}");
            }
            finally
            {
                _doorTransitionLock = false;
            }
        }

        private void LateUpdate()
        {
            EnforceC09DualDoorInterlockSafety();
        }

        /// <summary>
        /// [NEXT-16] Read/safety interlock invariant monitor for the Reactor–Prawn Bay (C-09) dual-door airlock:
        /// works in tandem with PrawnSphericalBayController to guarantee the forward (Z=-18.92m) and aft (Z=-20.08m)
        /// inward double-doors can NEVER be open simultaneously on any rendered frame.
        /// </summary>
        private void EnforceC09DualDoorInterlockSafety()
        {
            try
            {
                if (_prawnBay == null) _prawnBay = GetComponent<PrawnSphericalBayController>();
                if (!_c09PivotsCached)
                {

                    var rig = GetComponent<AlfaSubRig>();
                    Transform FindNode(string n) => (rig != null ? rig.FindNode(n) : null) ?? NuclearPowerGridSystem.FindDeepChild(transform, n);

                    _c09FwdLeafL = FindNode("Pivot_Airlock_C09_Fwd_L");
                    _c09FwdLeafR = FindNode("Pivot_Airlock_ReactorPrawn_Fwd") ?? FindNode("Pivot_Airlock_C09_Fwd_R");
                    _c09AftLeafL = FindNode("Pivot_Reactor_Tunnel_Vault_Gate") ?? FindNode("Pivot_Airlock_C09_Aft_L");
                    _c09AftLeafR = FindNode("Pivot_Airlock_C09_Aft_R");

                    _c09PivotsCached = _c09FwdLeafL != null && _c09FwdLeafR != null &&
                        _c09AftLeafL != null && _c09AftLeafR != null;
                    if (!_c09PivotsCached) return;
                    if (_c09FwdLeafL != null) _c09FwdLeafLBaseRot = _c09FwdLeafL.localRotation;
                    if (_c09FwdLeafR != null) _c09FwdLeafRBaseRot = _c09FwdLeafR.localRotation;
                    if (_c09AftLeafL != null) _c09AftLeafLBaseRot = _c09AftLeafL.localRotation;
                    if (_c09AftLeafR != null) _c09AftLeafRBaseRot = _c09AftLeafR.localRotation;
                }

                if (_prawnBay == null) return;
                float fwd01 = _prawnBay.ReactorAirlockFwdGateOpen01;
                float aft01 = _prawnBay.ReactorVaultGateOpen01;
                IsC09InterlockCompliant = !(fwd01 > 0.005f && aft01 > 0.005f);

                // Hard safety clamp if any external caller ever left both sides > 0 simultaneously:
                // keep only the dominant side open and seal the opposite pair inward to 0 deg.
                if (!IsC09InterlockCompliant)
                {
                    if (fwd01 >= aft01)
                    {
                        if (_c09AftLeafL != null) _c09AftLeafL.localRotation = _c09AftLeafLBaseRot;
                        if (_c09AftLeafR != null) _c09AftLeafR.localRotation = _c09AftLeafRBaseRot;
                    }
                    else
                    {
                        if (_c09FwdLeafL != null) _c09FwdLeafL.localRotation = _c09FwdLeafLBaseRot;
                        if (_c09FwdLeafR != null) _c09FwdLeafR.localRotation = _c09FwdLeafRBaseRot;
                    }
                }
            }
            catch { }
        }

        private static void SetDeckPassThrough(Collider[] playerCols, List<Collider> deckCols, bool ignore)
        {
            if (playerCols == null || deckCols == null) return;
            for (int p = 0; p < playerCols.Length; p++)
            {
                var pc = playerCols[p];
                if (pc == null) continue;
                for (int d = 0; d < deckCols.Count; d++)
                {
                    var dc = deckCols[d];
                    if (dc == null) continue;
                    Physics.IgnoreCollision(pc, dc, ignore);
                }
            }
        }

        private void BindPersonnelHatchLidPivots()
        {
            var rig = GetComponent<AlfaSubRig>();
            Transform FindAny(params string[] names)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    Transform found = (rig != null ? rig.FindNode(names[i]) : null)
                                   ?? NuclearPowerGridSystem.FindDeepChild(transform, names[i]);
                    if (found != null) return found;
                }
                return null;
            }

            if (forwardAirlockOuterHatchPivot == null)
            {
                forwardAirlockOuterHatchPivot = FindAny(
                    "Pivot_Airlock_BottomHatch_Lid",
                    "Pivot_Forward_Airlock_OuterHatch",
                    "Pivot_C15_Bottom_Hatch",
                    "Pivot_Ventral_Airlock_Hatch");
                if (forwardAirlockOuterHatchPivot != null)
                    _fwdOuterHatchClosedRot = forwardAirlockOuterHatchPivot.localRotation;
            }
            if (forwardAirlockInnerHatchPivot == null)
            {
                forwardAirlockInnerHatchPivot = FindAny(
                    "Pivot_Airlock_TopHatch_Lid",
                    "Pivot_C13_Top_Hatch",
                    "Pivot_Forward_Airlock_TopHatch",
                    "Pivot_Forward_Airlock_InnerHatch",
                    "Cinema_C13_Hatch_Lid");
                if (forwardAirlockInnerHatchPivot != null)
                    _fwdInnerHatchClosedRot = forwardAirlockInnerHatchPivot.localRotation;
            }
            if (conningHatchLidPivot == null)
            {
                conningHatchLidPivot = FindAny(
                    "Pivot_ConningSail_Hatch_Lid",
                    "Pivot_Conning_Sail_Hatch",
                    "Pivot_Conning_Tower_Hatch",
                    "VanillaConningSailHatchAnchor");
                if (conningHatchLidPivot != null)
                    _conningHatchClosedRot = conningHatchLidPivot.localRotation;
            }
        }

        private void ApplyHatchLidAngles(bool useConningHatch, float open01)
        {
            float deg = 95f * Mathf.Clamp01(open01);
            if (deg > LastHatchAnimMaxAngle) LastHatchAnimMaxAngle = deg;

            if (useConningHatch)
            {
                _conningHatchOpen01 = open01;
                if (conningHatchLidPivot != null)
                    conningHatchLidPivot.localRotation = _conningHatchClosedRot * Quaternion.Euler(-deg, 0f, 0f);
            }
            else
            {
                _fwdOuterHatchOpen01 = open01;
                _fwdInnerHatchOpen01 = open01;
                if (forwardAirlockOuterHatchPivot != null)
                    forwardAirlockOuterHatchPivot.localRotation = _fwdOuterHatchClosedRot * Quaternion.Euler(deg, 0f, 0f);
                if (forwardAirlockInnerHatchPivot != null)
                    forwardAirlockInnerHatchPivot.localRotation = _fwdInnerHatchClosedRot * Quaternion.Euler(-deg, 0f, 0f);
            }
        }

        private bool PlayTransitSfxSafe(string fmodPath, Vector3? worldPos = null, float volume = 0.75f)
        {
            if (string.IsNullOrEmpty(fmodPath)) return false;
            try
            {
                // #520: Strictly validate event path against live FMOD Studio bank first -> ZERO FMOD exceptions!
                if (FMODUnity.RuntimeManager.StudioSystem.getEvent(fmodPath, out _) != FMOD.RESULT.OK)
                    return false;
                var asset = ScriptableObject.CreateInstance<FMODAsset>();
                asset.path = fmodPath;
                FMODUWE.PlayOneShot(asset, worldPos ?? transform.position, volume);
                Destroy(asset, 0.25f);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool PlayTransitSfxSafe(Vector3 worldPos, float volume, params string[] candidateFmodPaths)
        {
            if (candidateFmodPaths == null) return false;
            for (int i = 0; i < candidateFmodPaths.Length; i++)
            {
                if (PlayTransitSfxSafe(candidateFmodPaths[i], worldPos, volume))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// USER-FIX-59: Smoothly animates player entry through the Forward Ventral Airlock (C-13/C-15) or Conning Sail Hatch
        /// (opens hinged hatch lid 0->95 deg -> smoothly glides player through trunk -> closes hatch lid 95->0 deg; ZERO instant teleport!).
        /// </summary>
        public bool EnterSubmarineViaAirlock(bool useConningHatch = false)
        {
            if (!_initialized) Initialize();
            if (Player.main == null || Player.main.GetVehicle() != null || _isAirlockTransiting) return false;

            BindPersonnelHatchLidPivots();

            StartCoroutine(AnimatedPersonnelHatchTransitRoutine(useConningHatch, entering: true));
            return true;
        }

        /// <summary>
        /// USER-FIX-59: Smoothly animates player exit into the ocean via Forward Ventral Airlock (C-13/C-15) or Conning Sail Hatch.
        /// </summary>
        public bool ExitSubmarineViaAirlock(bool useConningHatch = false)
        {
            if (!_initialized) Initialize();
            if (Player.main == null || Player.main.GetVehicle() != null || _isAirlockTransiting) return false;

            BindPersonnelHatchLidPivots();
            StartCoroutine(AnimatedPersonnelHatchTransitRoutine(useConningHatch, entering: false));
            return true;
        }

        private IEnumerator AnimatedPersonnelHatchTransitRoutine(bool useConningHatch, bool entering)
        {
            _isAirlockTransiting = true;
            LastHatchAnimMaxAngle = 0f;

            Transform inPt = useConningHatch ? conningHatchInteriorPoint : forwardAirlockInteriorPoint;
            Transform outPt = useConningHatch ? conningHatchExteriorPoint : forwardAirlockExteriorPoint;

            Vector3 insideLocal = inPt != null
                ? transform.InverseTransformPoint(inPt.position)
                : (useConningHatch ? NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 1.42f, 0f) : NuclearPowerGridSystem.ShipToUnityLocal(8.8f, -1.10f, 0f));
            insideLocal.y = useConningHatch ? Mathf.Max(insideLocal.y, 1.42f) : Mathf.Max(insideLocal.y, -1.10f);

            Vector3 outsideLocal = outPt != null
                ? transform.InverseTransformPoint(outPt.position)
                : (useConningHatch ? new Vector3(0f, 5.45f, 9.90f) : NuclearPowerGridSystem.ShipToUnityLocal(8.0f, -5.25f, 0f));

            // Trunk waypoints so the player smoothly glides vertically straight through the illuminated hatch shaft!
            Vector3 trunkStartLocal = useConningHatch
                ? NuclearPowerGridSystem.ShipToUnityLocal(20.1f, entering ? 5.10f : 1.70f, -0.35f)
                : NuclearPowerGridSystem.ShipToUnityLocal(8.0f, entering ? -4.35f : -1.45f, 0f);
            Vector3 trunkMidLocal = useConningHatch
                ? NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 3.45f, -0.35f)
                : NuclearPowerGridSystem.ShipToUnityLocal(8.0f, -2.95f, 0f);
            Vector3 trunkEndLocal = useConningHatch
                ? NuclearPowerGridSystem.ShipToUnityLocal(20.1f, entering ? 1.75f : 5.20f, -0.35f)
                : NuclearPowerGridSystem.ShipToUnityLocal(8.0f, entering ? -1.45f : -4.45f, 0f);

            Vector3 startLocal = Player.main != null
                ? transform.InverseTransformPoint(Player.main.transform.position)
                : (entering ? outsideLocal : insideLocal);
            Vector3 destLocal = entering ? insideLocal : outsideLocal;

            // #530 CRITICAL P0 FIX: Strictly exclude ALL ExteriorHull / OuterHull / Useable / Trigger colliders from
            // transientPassCols so finally NEVER re-enables collision with Alfa_ExteriorHull_Collider while the player
            // is inside the submarine (which catapulted the player onto the roof Y=+4.82m on BOTH hatches!).
            var playerCols = CollectAllPlayerColliders();
            var transientPassCols = new List<Collider>(16);
            var transitBounds = new Bounds(transform.TransformPoint(startLocal), Vector3.zero);
            foreach (Vector3 waypoint in new[] { trunkStartLocal, trunkMidLocal, trunkEndLocal, destLocal })
                transitBounds.Encapsulate(transform.TransformPoint(waypoint));
            // Bound the whole player capsule over the three linear glide segments.
            // Only hatch/deck shapes along this particular passage need temporary pair filtering.
            transitBounds.Expand(4f);
            var allSubCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allSubCols.Length; i++)
            {
                var c = allSubCols[i];
                if (c == null || !c.enabled || c.isTrigger || !transitBounds.Intersects(c.bounds)) continue;
                if (c.gameObject.layer == LayerID.Useable) continue;
                string cn = c.gameObject.name.ToLowerInvariant();
                if (cn.Contains("exterior") || cn.Contains("hullcollider") || cn.Contains("outerhull") || cn.Contains("subhull"))
                    continue;
                transientPassCols.Add(c);
            }
            SetDeckPassThrough(playerCols, transientPassCols, true);

            // #520 REAL-01 FIX: Lock player physics & input during animated airlock transit so Unity physics / hull
            // colliders NEVER fight the glide or eject the player upward onto Contain_Ceiling!
            Rigidbody prb = Player.main != null ? Player.main.rigidBody : null;
            PlayerController pc = Player.main != null ? Player.main.playerController : null;
            bool prevInput = pc == null || pc.inputEnabled;
            if (pc != null) pc.inputEnabled = false;
            if (prb != null)
            {
                if (!prb.isKinematic)
                {
                    prb.velocity = Vector3.zero;
                    prb.angularVelocity = Vector3.zero;
                }
                prb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                prb.detectCollisions = false;
                prb.isKinematic = true;
            }

            bool switchedSubState = false;
            var interior = GetComponent<AlfaInteriorController>();
            var rig = GetComponent<AlfaSubRig>();
            var subRoot = GetComponent<SubRoot>();

            void PerformSubStateSwitchAtSafeDest()
            {
                if (switchedSubState || Player.main == null) return;
                switchedSubState = true;
                Vector3 safeDestWorld = transform.TransformPoint(destLocal);
                if (entering)
                {
                    if (interior != null)
                    {
                        interior.EnterSubmarine(Player.main, destLocal);
                    }
                    else
                    {
                        if (rig != null) rig.SetExteriorCollisionWithPlayer(true, force: true);
                        if (subRoot != null) Player.main.SetCurrentSub(subRoot);
                        Player.main.SetPrecursorOutOfWater(true);
                        Player.main.SetPosition(safeDestWorld);
                    }
                    IsPlayerInsideSub = true;
                    gameObject.SendMessage("OnPlayerEnteredInterior", SendMessageOptions.DontRequireReceiver);
                }
                else
                {
                    if (interior != null)
                    {
                        interior.ExitSubmarine(Player.main, safeDestWorld);
                    }
                    else
                    {
                        if (rig != null) rig.SetExteriorCollisionWithPlayer(false, force: true);
                        Player.main.SetCurrentSub(null);
                        Player.main.SetPrecursorOutOfWater(false);
                        Player.main.SetPosition(safeDestWorld);
                    }
                    IsPlayerInsideSub = false;
                    gameObject.SendMessage("OnPlayerExitedInterior", SendMessageOptions.DontRequireReceiver);
                }
                // Re-assert kinematic glide lock until Phase 3 hatch close completes cleanly
                if (prb != null)
                {
                    if (!prb.isKinematic)
                    {
                        prb.velocity = Vector3.zero;
                        prb.angularVelocity = Vector3.zero;
                    }
                    prb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                    prb.detectCollisions = false;
                    prb.isKinematic = true;
                }
            }

            try
            {
                PlayTransitSfxSafe(entering ? "event:/sub/base/enter_hatch" : "event:/sub/base/exit_hatch");

                // Phase 1 (0.40s): Swing circular hatch lid(s) smoothly open 0 -> 95 deg & align player with hatch mouth
                const float openDur = 0.40f;
                float t = 0f;
                while (t < openDur && Player.main != null)
                {
                    t += Time.deltaTime;
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / openDur));
                    ApplyHatchLidAngles(useConningHatch, u);
                    Vector3 posL = Vector3.Lerp(startLocal, trunkStartLocal, u);
                    Player.main.SetPosition(transform.TransformPoint(posL));
                    yield return null;
                }
                ApplyHatchLidAngles(useConningHatch, 1f);

                // Phase 2 (0.74s): Smoothly glide player vertically through the illuminated airlock / conning sail trunk
                const float glideDur = 0.74f;
                t = 0f;
                while (t < glideDur && Player.main != null)
                {
                    t += Time.deltaTime;
                    float u = Mathf.Clamp01(t / glideDur);
                    float su = Mathf.SmoothStep(0f, 1f, u);
                    Vector3 posL = su < 0.5f
                        ? Vector3.Lerp(trunkStartLocal, trunkMidLocal, su * 2f)
                        : Vector3.Lerp(trunkMidLocal, trunkEndLocal, (su - 0.5f) * 2f);
                    Player.main.SetPosition(transform.TransformPoint(posL));
                    yield return null;
                }

                // Switch dry/wet SubRoot cleanly once player has reached the safe interior/exterior side of the trunk
                PerformSubStateSwitchAtSafeDest();

                // Phase 3 (0.38s): Settle cleanly onto exact deck/ocean landing & smoothly close/latch hatch lid 95 -> 0 deg
                PlayTransitSfxSafe("event:/sub/cyclops/docking_doors_close");
                const float closeDur = 0.38f;
                t = 0f;
                while (t < closeDur && Player.main != null)
                {
                    t += Time.deltaTime;
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / closeDur));
                    ApplyHatchLidAngles(useConningHatch, 1f - u);
                    Vector3 posL = Vector3.Lerp(trunkEndLocal, destLocal, u);
                    Player.main.SetPosition(transform.TransformPoint(posL));
                    yield return null;
                }

                ApplyHatchLidAngles(useConningHatch, 0f);
                if (Player.main != null)
                {
                    Vector3 finalW = transform.TransformPoint(destLocal);
                    Player.main.SetPosition(finalW);
                    Physics.SyncTransforms();
                }

                TotalAirlockTransitions++;
                OnAirlockUsed?.Invoke(entering);
                ErrorMessage.AddMessage(entering
                    ? (useConningHatch
                        ? AlfaLoc.Pick("Entered Project 705 Alfa via Conning Tower Hatch.", "已通过指挥围壳顶舱口进入 阿尔法-705 潜艇。", "Вы вошли на «Альфу-705» через люк рубки.")
                        : AlfaLoc.Pick("Entered Project 705 Alfa via Forward Pressurized Airlock.", "已通过前部耐压气闸舱进入 阿尔法-705 潜艇。", "Вы вошли на «Альфу-705» через носовой шлюз."))
                    : (useConningHatch
                        ? AlfaLoc.Pick("Exited via Conning Tower Hatch.", "已通过指挥围壳顶舱口离舰出舱。", "Вы вышли через люк рубки.")
                        : AlfaLoc.Pick("Exited via Forward Pressurized Airlock.", "已通过前部耐压气闸舱离舰出舱。", "Вы вышли через носовой шлюз.")));
            }
            finally
            {
                Player pNow = Player.main;
                if (pNow != null)
                {
                    pNow.SetPosition(transform.TransformPoint(destLocal));
                    Physics.SyncTransforms();
                }
                SetDeckPassThrough(playerCols, transientPassCols, false);
                if (prb != null)
                {
                    prb.detectCollisions = true;
                    if (!prb.isKinematic)
                    {
                        prb.velocity = Vector3.zero;
                        prb.angularVelocity = Vector3.zero;
                    }
                }
                if (pc != null)
                {
                    pc.inputEnabled = prevInput;
                    pc.SetEnabled(true);
                }
                // Let Subnautica's GroundMotor / UnderWaterMotor own rigidBody.isKinematic cleanly (ZERO prevKin clobbering!)
                if (pNow != null)
                {
                    try
                    {
                        if (entering)
                        {
                            pNow.SetPrecursorOutOfWater(true);
                            pNow.SetMotorMode(Player.MotorMode.Walk);
                        }
                        else
                        {
                            pNow.SetPrecursorOutOfWater(false);
                            pNow.UpdateMotorMode();
                        }
                    }
                    catch { }
                }
                // The final switch between swimming and walking can re-enable the
                // destination capsule. Apply persistent filters after that switch.
                if (pNow && rig) rig.SetExteriorCollisionWithPlayer(entering, force: true);
                if (pNow && entering && interior) interior.IgnoreAllUseableCollidersWithPlayer(pNow, force: true);
                ApplyHatchLidAngles(useConningHatch, 0f);
                _isAirlockTransiting = false;
            }
        }

        public bool ToggleBulkheadDoor(int doorIndex)
        {
            if (doorIndex < 0 || doorIndex >= _bulkheadDoors.Count) return false;
            if (_doorTransitionLock) return false;
            _doorTransitionLock = true;
            try
            {
                var door = _bulkheadDoors[doorIndex];
                door.isOpen = !door.isOpen;
                door.manualSealed = !door.isOpen;
                door.openDuration = 0f;
                door.farDuration = 0f;
                door.lastToggleTime = Time.unscaledTime;
                door.openProgress01 = door.isOpen ? 1f : 0f;
                if (door.sealCollider != null)
                {
                    door.sealCollider.enabled = !door.isOpen;
                }
                if (door.leafInteractCollider != null)
                {
                    door.leafInteractCollider.enabled = !door.isOpen;
                }
                if (door.sculptedPivot != null)
                {
                    door.sculptedPivot.localRotation = door.isOpen
                        ? door.sculptedClosedRot * Quaternion.Euler(0f, door.openSwingDeg, 0f)
                        : door.sculptedClosedRot;
                }
                if (door.visualLeaf != null)
                {
                    door.visualLeaf.gameObject.SetActive(!door.isOpen);
                }
                _bulkheadDoors[doorIndex] = door;
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"{door.name}: {(door.isOpen ? "OPENED" : "SEALED WATERTIGHT")}",
                    $"{door.name}：{(door.isOpen ? "已开启" : "已水密闭锁")}", $"Гермодверь: {(door.isOpen ? "открыта" : "герметично закрыта")}."));
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[LadderAirlockSystem] ToggleBulkheadDoor({doorIndex}) guarded exception: {ex.Message}");
                return false;
            }
            finally
            {
                _doorTransitionLock = false;
            }
        }

        public bool SetBulkheadDoorOpen(int doorIndex, bool open, bool immediate = true)
        {
            if (doorIndex < 0 || doorIndex >= _bulkheadDoors.Count) return false;
            if (_doorTransitionLock) return false;
            _doorTransitionLock = true;
            try
            {
                var door = _bulkheadDoors[doorIndex];
                float now = Time.unscaledTime;

                if (!immediate)
                {
                    // [NEXT-27a] If proximity auto-open JUST triggered within the last 0.38s while the player simultaneously
                    // clicked to open the door, absorb the click as an open confirmation instead of violently slam-reversing!
                    if (!open && door.isOpen && (now - door.lastAutoOpenTime) < 0.38f)
                    {
                        return true;
                    }
                    // Debounce sub-frame duplicate GUIHand click invocations
                    if ((now - door.lastToggleTime) < 0.14f)
                    {
                        return false;
                    }
                }

                // [A2-09] Prevent manual door panel close from pinching a player standing inside the doorway!
                if (!open && !immediate && IsPlayerInDoorwayPinchZone(door.localPos))
                {
                    door.isOpen = true;
                    door.manualSealed = false;
                    door.openDuration = 0f;
                    door.farDuration = 0f;
                    door.lastToggleTime = now;
                    _bulkheadDoors[doorIndex] = door;
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        $"{door.name}: Doorway obstructed — safety auto-rebound active.",
                        $"{door.name}：舱门口受阻 — 防夹自动回弹已触发。", $"В дверном проёме препятствие. Дверь открывается."));
                    return false;
                }

                door.isOpen = open;
                door.manualSealed = !open;
                door.openDuration = 0f;
                door.farDuration = 0f;
                door.lastToggleTime = now;

                if (!immediate)
                {
                    PlayDoorSfxValidatedSafe(transform.TransformPoint(door.localPos));
                }
                if (immediate)
                {
                    door.openProgress01 = open ? 1f : 0f;
                    if (door.sealCollider != null) door.sealCollider.enabled = !open;
                    if (door.leafInteractCollider != null)
                    {
                        door.leafInteractCollider.enabled = !open;
                    }
                    if (door.sculptedPivot != null)
                    {
                        door.sculptedPivot.localRotation = open
                            ? door.sculptedClosedRot * Quaternion.Euler(0f, door.openSwingDeg, 0f)
                            : door.sculptedClosedRot;
                    }
                    if (door.visualLeaf != null) door.visualLeaf.gameObject.SetActive(!open);
                }
                _bulkheadDoors[doorIndex] = door;
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[LadderAirlockSystem] SetBulkheadDoorOpen({doorIndex}) guarded exception: {ex.Message}");
                return false;
            }
            finally
            {
                _doorTransitionLock = false;
            }
        }

        public bool IsBulkheadDoorOpen(int doorIndex)
        {
            if (doorIndex < 0 || doorIndex >= _bulkheadDoors.Count) return true;
            return _bulkheadDoors[doorIndex].isOpen;
        }

        public bool TakeOrRestockFireExtinguisher(int stationIndex)
        {
            if (stationIndex < 0 || stationIndex >= _extinguisherAvailable.Count) return false;
            if (_extinguisherAvailable[stationIndex])
            {
                _extinguisherAvailable[stationIndex] = false;
                ApplyExtinguisherVisualState(stationIndex, false);
                TotalExtinguishersDispensed++;
                StartCoroutine(GiveFireExtinguisherToPlayerRoutine());
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"Took Fire Extinguisher #{stationIndex + 1}.",
                    $"已取下墙挂灭火器 #{stationIndex + 1}。", $"Вы взяли огнетушитель № {stationIndex + 1}."));
                return true;
            }
            else
            {
                // [SCEN-21] In Survival/Hardcore, consume 1 real FireExtinguisher from player inventory when restocking!
                bool requiresRealItem = false;
                try { requiresRealItem = !Plugin.IsAutomatedTestRunning && GameModeUtils.RequiresIngredients(); } catch { }
                if (requiresRealItem)
                {
                    var inv = Inventory.main != null ? Inventory.main.container : null;
                    var items = inv != null ? inv.GetItems(TechType.FireExtinguisher) : null;
                    if (items == null || items.Count == 0 || items[0]?.item == null)
                    {
                        ErrorMessage.AddMessage(AlfaLoc.Pick(
                            "No Fire Extinguisher in inventory to restock bracket.",
                            "背包中没有灭火器，无法挂回壁挂架。", "В инвентаре нет огнетушителя."));
                        return false;
                    }
                    Pickupable toConsume = items[0].item;
                    if (inv.RemoveItem(toConsume, true) && toConsume != null)
                    {
                        Destroy(toConsume.gameObject);
                    }
                }

                _extinguisherAvailable[stationIndex] = true;
                ApplyExtinguisherVisualState(stationIndex, true);
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"Restocked Fire Extinguisher bracket #{stationIndex + 1}.",
                    $"已将灭火器挂回壁挂架 #{stationIndex + 1}。", $"Огнетушитель возвращён в крепление № {stationIndex + 1}."));
                return true;
            }
        }

        private void OnDestroy()
        {
            if (_fallbackDoorLeafMat != null)
            {
                Destroy(_fallbackDoorLeafMat);
                _fallbackDoorLeafMat = null;
            }
            if (_intercomBlinkCanvasGo != null)
            {
                Destroy(_intercomBlinkCanvasGo);
                _intercomBlinkCanvasGo = null;
                _intercomBlinkImg = null;
            }
        }

        private IEnumerator GiveFireExtinguisherToPlayerRoutine()
        {
            if (Inventory.main == null) yield break;
            yield return CraftData.AddToInventoryAsync(TechType.FireExtinguisher, null, 1, false, true);
        }

        public Vector3 GetLadderLandingWorldPosition(int ladderIndex, bool upperDeck)
        {
            if (ladderIndex < 0 || ladderIndex >= _ladders.Count) return transform.position;
            var def = _ladders[ladderIndex];
            return transform.TransformPoint(upperDeck ? def.upperLandingLocal : def.lowerLandingLocal);
        }

        public string GetDiagnosticsSummary()
        {
            return $"Ladders={LadderCount} (Climbs={TotalLadderClimbs}), AirlockTransitions={TotalAirlockTransitions}, BulkheadDoors={BulkheadDoorCount}, Extinguishers={FireExtinguisherStationCount} (Dispensed={TotalExtinguishersDispensed}), Intercoms={IntercomSpecs.Length}";
        }
    }

    /// <summary>
    /// [B3-05] HandTarget for the 5 Shipboard Intercom Express keypads (`[LMB]` fast transit, `[R]` cycle destination).
    /// </summary>
    public sealed class AlfaIntercomHandTarget : HandTarget, IHandTarget
    {
        public LadderAirlockSystem Owner;
        public int StationIndex;

        public override void Awake()
        {
            base.Awake();
            isValidHandTarget = true;
        }

        public void OnHandHover(GUIHand hand)
        {
            if (Owner == null || HandReticle.main == null) return;
            if (Input.GetKeyDown(KeyCode.R) && !AlfaSubController.IsAnyTextInputFocused())
            {
                Owner.CycleIntercomDestination(StationIndex);
            }
            HandReticle.main.SetText(HandReticle.TextType.Hand, Owner.GetIntercomHoverText(StationIndex), false, GameInput.Button.LeftHand);
            HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false, GameInput.Button.None);
            HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
        }

        public void OnHandClick(GUIHand hand)
        {
            Owner?.ActivateIntercomTransit(StationIndex);
        }
    }
}
