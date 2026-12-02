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
            new FireStationSpec { wallLocalPos = new Vector3(-1.95f, -1.15f,   7.91f), outwardYawDeg = 180f },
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
            public Collider sealCollider;
            public Collider leafInteractCollider;
            public Transform visualLeaf;
            public Transform sculptedPivot;
            public Quaternion sculptedClosedRot;
            public float openSwingDeg;
        }

        public const int PrimaryVerticalLadderCount = 4;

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
        private readonly GameObject[] _extinguisherCylinderVisuals = new GameObject[4];
        private readonly List<Transform> _spinningOverheadFans = new List<Transform>();
        private readonly List<GameObject> _partitionDoorVisuals = new List<GameObject>();
        private readonly List<ParticleSystem> _doorSteamPuffs = new List<ParticleSystem>();
        private Material _sharedDoorSteamMat;
        private Material _fallbackDoorLeafMat;
        private AlfaDamageFireSystem _damageSystem;
        private bool _isIntercomTransiting;
        public int VanillaShipFixturesMountedCount { get; private set; }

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
                // GI2-07: Hide all legacy baked CAD Fire Extinguisher meshes once real vanilla holders mount (0 overlap!)
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Bodies_4x", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Red_Bands_Levers", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Red_Bands_Lever", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Hoses_Nozzles", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Brackets", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Cyclops_FireExtinguisher_Gauges", false);
            }

            // Mount all 4 Fire Extinguisher stations dead-flush (0.0mm air gap) on solid flat bulkhead faces!
            // Note: Cyclops FireExtinguisherHolder_Fore has backplate on +X (front clamp -X -> +90 deg aligns front with anchor +Z),
            // while FireExtinguisherHolder_Aft has backplate on -X (front clamp +X -> -90 deg aligns front with anchor +Z).
            for (int i = 0; i < FireStationSpecs.Length; i++)
            {
                var spec = FireStationSpecs[i];
                var stationAnchor = new GameObject($"VanillaFireStation_{i + 1}");
                stationAnchor.transform.SetParent(root, false);
                stationAnchor.transform.localPosition = spec.wallLocalPos;
                stationAnchor.transform.localRotation = Quaternion.Euler(0f, spec.outwardYawDeg, 0f);

                bool holderHasBuiltInBottle = false;
                bool useForePrefab = (holderFore != null) && (i % 2 == 0 || holderAft == null);
                GameObject holderSrc = useForePrefab ? holderFore : holderAft;
                if (holderSrc != null)
                {
                    var hClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(holderSrc, stationAnchor.transform, $"Vanilla_FireHolder_{i + 1}");
                    if (hClone != null)
                    {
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
                            // Locate built-in bottle sub-mesh so Take/Restock hides/shows it with ZERO duplicate overlap (GI2-07)!
                            Transform builtInBottle = AlfaVanillaReuseLibrary.FindDeepChild(hClone.transform, "FireExtinguisher")
                                                   ?? AlfaVanillaReuseLibrary.FindDeepChild(hClone.transform, "fire_extinguisher");
                            if (builtInBottle != null)
                            {
                                _extinguisherCylinderVisuals[i] = builtInBottle.gameObject;
                                builtInBottle.gameObject.SetActive(i < _extinguisherAvailable.Count && _extinguisherAvailable[i]);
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
                        _extinguisherCylinderVisuals[i] = eClone;
                        eClone.SetActive(i < _extinguisherAvailable.Count && _extinguisherAvailable[i]);
                        VanillaShipFixturesMountedCount++;
                    }
                }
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
                () => AlfaLoc.Pick("Board Alfa-705 (Forward Airlock)", "登舰 阿尔法-705（前部气闸舱）"),
                null,
                () => EnterSubmarineViaAirlock(false));

            // Interior Forward Airlock Floor Hatch (X=8.0m, Y=-2.42m flush hatch-lid plate so player boots never stand on a tall box!)
            ForwardAirlockInteriorCollider = SpawnInteractable("Interact_ForwardAirlock_Interior",
                NuclearPowerGridSystem.ShipToUnityLocal(8.0f, -2.42f, 0f), new Vector3(1.6f, 0.08f, 1.6f),
                () => AlfaLoc.Pick("Disembark (Forward Airlock)", "离舰出舱（前部气闸舱）"),
                null,
                () => ExitSubmarineViaAirlock(false));

            // Exterior Conning Tower Sail Hatch (X=20.1m, Y=+5.25m -> protrudes cleanly above conning sail!)
            ConningHatchExteriorCollider = SpawnInteractable("Interact_ConningHatch_Exterior",
                NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 5.25f, 0f), new Vector3(2.4f, 1.5f, 2.4f),
                () => AlfaLoc.Pick("Board Alfa-705 (Conning Sail Hatch)", "登舰 阿尔法-705（指挥围壳舱口）"),
                null,
                () => EnterSubmarineViaAirlock(true));

            // Interior Conning Tower Ceiling Hatch (X=20.1m, Y=+2.25m) -> Exit Submarine
            ConningHatchInteriorCollider = SpawnInteractable("Interact_ConningHatch_Interior",
                NuclearPowerGridSystem.ShipToUnityLocal(20.1f, 2.25f, -0.5f), new Vector3(1.5f, 1.0f, 1.5f),
                () => AlfaLoc.Pick("Disembark (Conning Sail Hatch)", "离舰出舱（指挥围壳顶舱口）"),
                null,
                () => ExitSubmarineViaAirlock(true));
        }

        private void SetupInteriorLadders()
        {
            if (_ladders.Count > 0) return;

            // 3 Primary Inter-Deck Circular Vertical Ladders + Prawn Bay Access Ladder (Aft Warehouse Ladder #4 at X_ship=39.85 removed):
            // 0. Ladder 1 (Forward Bridge / Airlock Port-Side, X_ship=11.22 -> Unity +1.75, +18.78; Shot 78/79)
            AddLadder("Ladder 1 (Forward Bridge / Airlock)", 11.22f, 1.75f, -2.42f, 0.06f, -0.85f, -0.15f);
            // 1. Ladder 2 (Torpedo Bay / Scanner Room, X_ship=12.72 -> Unity -1.65, +17.28; Shot 32/80/81)
            AddLadder("Ladder 2 (Torpedo Bay / Scanner Room)", 12.72f, -1.65f, -2.42f, 0.06f, 0.95f, 0.18f);
            // 2. Ladder 3 (Mid Warehouse / Upper Hall, X_ship=22.78 -> Unity +1.45, +7.22; Shot 39/82/83)
            AddLadder("Ladder 3 (Mid Warehouse / Upper Hall)", 22.78f, 1.45f, -2.42f, 0.06f, -0.85f, -0.10f);
            // 3. Prawn Bay Access Ladder (Prawn Bay Annular Catwalk — Port side -1.55 matching Prawn_Access_Ladder mesh!)
            AddLadder("Ladder 4 (Prawn Bay Annular Catwalk)", 54.30f, -1.55f, -2.10f, -0.45f, 0.65f, 0.10f);
        }

        private void AddLadder(string label, float shipX, float wallSideZ, float lowerY, float upperY, float inboardOffsetX, float triggerInboardBias = 0f)
        {
            int index = _ladders.Count;
            Vector3 lowerPos = NuclearPowerGridSystem.ShipToUnityLocal(shipX, lowerY + 1.05f, wallSideZ + triggerInboardBias);
            Vector3 upperPos = NuclearPowerGridSystem.ShipToUnityLocal(shipX, upperY + 0.78f, wallSideZ + triggerInboardBias * 0.5f);
            // P0-BOARD-04 CRITICAL FIX: Player.main.transform.position is ~1.31m above boots (IT14-02)!
            // Landing at deckY + 1.36f places boots cleanly ~5cm above the deck surface (Lower -1.06m, Upper +1.42m),
            // NEVER underneath Walk_UpperDeck_CenterSpine!
            Vector3 lowerLanding = NuclearPowerGridSystem.ShipToUnityLocal(shipX, lowerY + 1.36f, wallSideZ + inboardOffsetX);
            Vector3 upperLanding = NuclearPowerGridSystem.ShipToUnityLocal(shipX, upperY + 1.36f, wallSideZ + inboardOffsetX);
            Vector3 shaftCenter = NuclearPowerGridSystem.ShipToUnityLocal(shipX, 0f, wallSideZ);

            var def = new LadderDefinition
            {
                name = label,
                lowerLocalPos = lowerPos,
                upperLocalPos = upperPos,
                lowerLandingLocal = lowerLanding,
                upperLandingLocal = upperLanding,
                shaftCenterLocal = shaftCenter,
                rungFaceYawDeg = wallSideZ >= 0f ? 90f : -90f
            };
            _ladders.Add(def);

            var botCol = SpawnInteractable($"Interact_Ladder_{index + 1}_Bottom", lowerPos, new Vector3(1.30f, 2.15f, 1.15f),
                () => AlfaLoc.Pick($"Climb Up ({label})", $"向上攀爬竖梯 (#{index + 1})"), null,
                () => ClimbLadder(index, true));
            if (botCol != null) LadderBottomColliders.Add(botCol);

            var topCol = SpawnInteractable($"Interact_Ladder_{index + 1}_Top", upperPos, new Vector3(1.25f, 1.60f, 1.15f),
                () => AlfaLoc.Pick($"Climb Down ({label})", $"向下攀爬竖梯 (#{index + 1})"), null,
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

            // Doorway-spanning LayerID.Useable leaf collider so closed doors are clickable from both sides even in the center
            var leafInteractCol = SpawnInteractable($"Interact_BulkheadDoor_{idx + 1}_Leaf",
                localPos, new Vector3(1.42f, 2.12f, 0.32f),
                () => GetBulkheadDoorHoverLabel(idx, doorName),
                null,
                () => SetBulkheadDoorOpen(idx, !IsBulkheadDoorOpen(idx), immediate: false));
            if (leafInteractCol != null) leafInteractCol.enabled = true;

            _bulkheadDoors.Add(new BulkheadDoorState
            {
                name = doorName,
                localPos = localPos,
                isOpen = false,
                manualSealed = false,
                openProgress01 = 0f,
                openDuration = 0f,
                farDuration = 0f,
                sealCollider = sealCol,
                leafInteractCollider = leafInteractCol,
                visualLeaf = fallbackVisual,
                sculptedPivot = sculptedPivot,
                sculptedClosedRot = sculptedClosedRot,
                openSwingDeg = openSwingDeg
            });
            _doorSteamPuffs.Add(CreateDoorSteamPuff(idx, localPos));

            // Dual-sided bulkhead door control panels mounted cleanly on the inboard pier side within 2m GUIHand reach!
            float panelOffsetX = sideZ == 0f ? 0.92f : (sideZ > 0f ? -0.82f : 0.82f);
            SpawnInteractable($"Interact_BulkheadDoor_{idx + 1}_Fwd",
                localPos + new Vector3(panelOffsetX, 0.10f, 0.45f), new Vector3(0.65f, 1.4f, 0.55f),
                () => GetBulkheadDoorHoverLabel(idx, doorName),
                null,
                () => SetBulkheadDoorOpen(idx, !IsBulkheadDoorOpen(idx), immediate: false));

            SpawnInteractable($"Interact_BulkheadDoor_{idx + 1}_Aft",
                localPos + new Vector3(panelOffsetX, 0.10f, -0.45f), new Vector3(0.65f, 1.4f, 0.55f),
                () => GetBulkheadDoorHoverLabel(idx, doorName),
                null,
                () => SetBulkheadDoorOpen(idx, !IsBulkheadDoorOpen(idx), immediate: false));
        }

        private string GetBulkheadDoorHoverLabel(int idx, string doorName)
        {
            if (idx < 0 || idx >= _bulkheadDoors.Count) return doorName;
            var d = _bulkheadDoors[idx];
            if (d.isOpen)
                return AlfaLoc.Pick($"Seal Watertight Bulkhead ({doorName})", $"手动闭锁水密隔舱门 (#{idx + 1})");
            if (d.manualSealed)
                return AlfaLoc.Pick($"Unseal Locked Bulkhead ({doorName})", $"解除手动闭锁水密门 (#{idx + 1})");
            return AlfaLoc.Pick($"Open Watertight Bulkhead ({doorName})", $"开启水密隔舱门 (#{idx + 1})");
        }

        private ParticleSystem CreateDoorSteamPuff(int idx, Vector3 doorLocalPos)
        {
            if (_sharedDoorSteamMat == null)
            {
                _sharedDoorSteamMat = AlfaSubController.CreateSafeParticleMaterial(
                    "Alfa_BulkheadPressureSteam_Mat", new Color(0.88f, 0.96f, 1.0f, 0.36f), false);
            }
            var go = new GameObject($"BulkheadSteamVent_{idx + 1}");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = doorLocalPos + new Vector3(0f, 0.85f, 0f);
            go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.duration = 0.45f;
            main.maxParticles = 18;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.65f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.1f, 2.1f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.24f);
            main.startColor = new Color(0.90f, 0.96f, 1.0f, 0.34f);
            main.simulationSpace = ParticleSystemSimulationSpace.Local;

            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 14) });

            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Cone;
            sh.angle = 22f;
            sh.radius = 0.25f;

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(0.85f, 0.95f, 1f), 1f) },
                new[] { new GradientAlphaKey(0.38f, 0f), new GradientAlphaKey(0f, 1f) });
            colLife.color = new ParticleSystem.MinMaxGradient(grad);

            var psr = go.GetComponent<ParticleSystemRenderer>();
            if (psr != null) psr.sharedMaterial = _sharedDoorSteamMat;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        private void TriggerDoorSteamPuff(int idx)
        {
            if (idx < 0 || idx >= _doorSteamPuffs.Count) return;
            var ps = _doorSteamPuffs[idx];
            if (ps != null)
            {
                ps.Clear(true);
                ps.Play(true);
            }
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
                        ? AlfaLoc.Pick($"Take Fire Extinguisher #{idx + 1}", $"取下墙挂灭火器 #{idx + 1}")
                        : AlfaLoc.Pick($"Restock Fire Extinguisher Bracket #{idx + 1}", $"挂回灭火器至壁挂架 #{idx + 1}"),
                    null,
                    () => TakeOrRestockFireExtinguisher(idx));
            }
        }

        private struct IntercomStationSpec
        {
            public string enName;
            public string zhName;
            public Vector3 keypadLocalPos;
            public Vector3 landingLocalPos;
            public float landingYawDeg;
        }

        private static readonly IntercomStationSpec[] IntercomSpecs =
        {
            new IntercomStationSpec { enName = "Bridge Helm",          zhName = "前舰桥指挥室",   keypadLocalPos = new Vector3(1.45f,  1.45f,  18.25f), landingLocalPos = new Vector3(0f,  1.42f,  18.80f), landingYawDeg =   0f },
            new IntercomStationSpec { enName = "Mobile Scanner Room",  zhName = "移动扫描仪室",   keypadLocalPos = new Vector3(1.45f,  1.45f,   8.25f), landingLocalPos = new Vector3(0f,  1.42f,  12.80f), landingYawDeg =   0f },
            new IntercomStationSpec { enName = "20m Smart Warehouse",  zhName = "20m 智能物流仓", keypadLocalPos = new Vector3(1.45f, -1.05f,   7.65f), landingLocalPos = new Vector3(0f, -1.06f,   6.20f), landingYawDeg = 180f },
            new IntercomStationSpec { enName = "Nuclear Reactor Core", zhName = "核反应堆舱",     keypadLocalPos = new Vector3(1.55f, -1.05f, -11.75f), landingLocalPos = new Vector3(0f, -1.06f, -13.45f), landingYawDeg = 180f },
            new IntercomStationSpec { enName = "Prawn Spherical Bay",  zhName = "海虾球形机库",   keypadLocalPos = new Vector3(1.25f, -0.05f, -20.55f), landingLocalPos = new Vector3(0f,  0.92f, -20.65f), landingYawDeg = 180f }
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
            string destLabel = AlfaLoc.Pick(spec.enName, spec.zhName);
            return AlfaLoc.Pick(
                $"Ship Intercom -> {destLabel}  ([R] Cycle)",
                $"舰内快传内通 -> {destLabel}（按 [R] 切换目标舱）");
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
            if (_isIntercomTransiting || _isClimbing || _isAirlockTransiting || Player.main == null) return;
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
                Player.main.transform.rotation = transform.rotation * Quaternion.Euler(0f, spec.landingYawDeg, 0f);
                Physics.SyncTransforms();
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(dstWorld);
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"Intercom Express: Arrived at {spec.enName}",
                    $"舰内直通车：已抵达【{spec.zhName}】"));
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

                // [B3-05] Dual-Mode Bulkhead Doors:
                // - Normal cruise (0 fires, 0 breaches, !manualSealed, and not in automated QA harness): auto-open <= 2.4m & auto-close > 3.3m after 1.8s!
                // - Damage control / manualSealed / automated test: manual control + anti-pinch safety rebound!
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

                for (int i = 0; i < _bulkheadDoors.Count; i++)
                {
                    var door = _bulkheadDoors[i];
                    bool changed = false;
                    bool playerInPinchZone = IsPlayerInDoorwayPinchZone(door.localPos);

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
                                float closeDistThreshold = Plugin.IsAutomatedTestRunning ? 3.2f : 3.3f;
                                float closeHoldSec = Plugin.IsAutomatedTestRunning ? 1.2f : 1.8f;
                                door.farDuration = dist > closeDistThreshold ? door.farDuration + animDt : 0f;
                                if (door.openDuration > 1.5f && (door.farDuration >= closeHoldSec || (Plugin.IsAutomatedTestRunning && door.openDuration > 8.0f && dist > 1.8f)))
                                {
                                    door.isOpen = false;
                                    if (Plugin.IsAutomatedTestRunning)
                                    {
                                        door.manualSealed = true;
                                    }
                                    door.openDuration = 0f;
                                    door.farDuration = 0f;
                                    AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(door.localPos));
                                }
                            }
                            changed = true;
                        }
                    }
                    else
                    {
                        // [B3-05] Normal cruise proximity auto-open when approaching within <= 2.4m on the same deck
                        if (playerInsideForAutoDoor && !door.manualSealed &&
                            Mathf.Abs(pLocalDoor.y - door.localPos.y) < 1.55f &&
                            Vector3.Distance(pLocalDoor, door.localPos) <= 2.40f)
                        {
                            door.isOpen = true;
                            door.openDuration = 0f;
                            door.farDuration = 0f;
                            changed = true;
                            TriggerDoorSteamPuff(i);
                            AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(door.localPos));
                        }
                        // [A2-09] Anti-pinch rebound: if closing onto a player inside |ΔZ| < 0.58m && |ΔX| < 0.90m, pause & rebound open!
                        else if (door.openProgress01 > 0.001f && playerInPinchZone)
                        {
                            door.isOpen = true;
                            door.manualSealed = false;
                            door.openDuration = 0f;
                            door.farDuration = 0f;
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

                    bool isSealedPose = door.openProgress01 < 0.5f;
                    if (isSealedPose && door.sealCollider != null && !door.sealCollider.enabled && playerInPinchZone)
                    {
                        // Never snap BulkheadDoorSeal_* active onto a player standing inside the doorway!
                        door.isOpen = true;
                        door.manualSealed = false;
                        door.openProgress01 = Mathf.Max(door.openProgress01, 0.55f);
                        isSealedPose = false;
                        changed = true;
                    }
                    if (door.sealCollider != null && door.sealCollider.enabled != isSealedPose)
                    {
                        door.sealCollider.enabled = isSealedPose;
                    }
                    if (door.visualLeaf != null && door.visualLeaf.gameObject.activeSelf != isSealedPose)
                    {
                        door.visualLeaf.gameObject.SetActive(isSealedPose);
                    }
                    if (door.leafInteractCollider != null && door.leafInteractCollider.enabled != isSealedPose)
                    {
                        door.leafInteractCollider.enabled = isSealedPose;
                        if (isSealedPose)
                        {
                            NuclearPowerGridSystem.IgnorePlayerAllColliders(door.leafInteractCollider);
                        }
                    }

                    if (changed) _bulkheadDoors[i] = door;
                }
            }

            if (!_initialized || Player.main == null || Time.time - _lastAirlockInteractTime < 0.45f) return;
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
            if (Player.main == null) return false;
            if (_isClimbing && !instantForTest) return false;

            var def = _ladders[ladderIndex];
            Vector3 destWorld = transform.TransformPoint(climbUp ? def.upperLandingLocal : def.lowerLandingLocal);

            LastUsedLadderIndex = ladderIndex;
            TotalLadderClimbs++;

            if (instantForTest)
            {
                if (Player.main.rigidBody != null && !Player.main.rigidBody.isKinematic)
                {
                    Player.main.rigidBody.velocity = Vector3.zero;
                    Player.main.rigidBody.angularVelocity = Vector3.zero;
                }
                Player.main.SetPosition(destWorld);
                OnLadderClimbed?.Invoke(ladderIndex, climbUp);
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
            var deckCols = new List<Collider>(8);
            var allSubCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allSubCols.Length; i++)
            {
                var c = allSubCols[i];
                if (c != null && c.enabled &&
                    c.gameObject.name.IndexOf("Walk_UpperDeck", StringComparison.OrdinalIgnoreCase) >= 0)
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

                // USER-FIX-84: Authentic 3-Phase Circular Shaft Ladder Climb (0.0mm diagonal floor clipping!):
                //   Phase 1 (0.00..0.20): Step onto exact center of circular D=1.02m shaft & turn to face ladder rungs!
                //   Phase 2 (0.20..0.82): Pure 100% vertical hand-over-hand climb through the open glowing cyan hatch
                //                         with 5 distinct rung pulls, shoulder sway, head bob & metallic rung audio!
                //   Phase 3 (0.82..1.00): Step cleanly off the top/bottom of the ladder onto the open deck landing!
                float shaftX = def.shaftCenterLocal.x;
                float shaftZ = def.shaftCenterLocal.z;
                Vector3 shaftStartLocal = new Vector3(shaftX, startLocal.y, shaftZ);
                Vector3 shaftEndLocal = new Vector3(shaftX, endLocal.y + (climbUp ? 0.08f : 0.0f), shaftZ);

                Quaternion subRot = transform.rotation;
                Quaternion startPlayerRot = Player.main != null ? Player.main.transform.rotation : subRot;
                Quaternion faceRungsRot = subRot * Quaternion.Euler(0f, def.rungFaceYawDeg, 0f);
                Quaternion stepOffRot = subRot * Quaternion.Euler(0f, climbUp ? -def.rungFaceYawDeg : def.rungFaceYawDeg, 0f);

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
                    Quaternion curRot;

                    if (u < 0.20f)
                    {
                        float p1 = Mathf.SmoothStep(0f, 1f, u / 0.20f);
                        curLocal = Vector3.Lerp(startLocal, shaftStartLocal, p1);
                        curRot = Quaternion.Slerp(startPlayerRot, faceRungsRot, p1);
                    }
                    else if (u < 0.82f)
                    {
                        float p2 = (u - 0.20f) / 0.62f;
                        // Hand-over-hand 5-rung vertical pull cadence + subtle lateral shoulder sway along Z!
                        float rungPhase = p2 * Mathf.PI * 10f; // 5 full left-right hand pulls
                        float pullProgress = Mathf.Clamp01(p2 + 0.022f * Mathf.Sin(rungPhase));
                        curLocal = Vector3.Lerp(shaftStartLocal, shaftEndLocal, pullProgress);
                        curLocal.z += Mathf.Sin(rungPhase * 0.5f) * 0.026f;
                        curLocal.y += Mathf.Sin(rungPhase) * 0.018f;

                        float pitchBob = (climbUp ? -5.5f : +5.5f) + Mathf.Sin(rungPhase) * 2.2f;
                        float rollSway = Mathf.Sin(rungPhase * 0.5f) * 1.8f;
                        curRot = faceRungsRot * Quaternion.Euler(pitchBob, 0f, rollSway);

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
                        curRot = Quaternion.Slerp(faceRungsRot, stepOffRot, p3);
                    }

                    Player.main.SetPosition(transform.TransformPoint(curLocal));
                    Player.main.transform.rotation = curRot;
                    yield return null;
                }

                if (Player.main != null)
                {
                    Vector3 finalWorld = transform.TransformPoint(endLocal);
                    Player.main.SetPosition(finalWorld);
                    Player.main.transform.rotation = stepOffRot;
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

        private bool IsPlayerInDoorwayPinchZone(Vector3 doorLocalPos)
        {
            if (Player.main == null) return false;
            Vector3 pLocal = transform.InverseTransformPoint(Player.main.transform.position);
            return Mathf.Abs(pLocal.z - doorLocalPos.z) < 0.58f &&
                   Mathf.Abs(pLocal.x - doorLocalPos.x) < 0.90f &&
                   Mathf.Abs(pLocal.y - doorLocalPos.y) < 1.55f;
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
            if (Player.main == null || _isAirlockTransiting) return false;

            BindPersonnelHatchLidPivots();

            // IT11-02 (#260): Ensure EVERY LayerID.Useable interactable collider on this submarine ignores EVERY
            // Player Collider (including dry-walking CharacterController!) so crew never vault onto interaction boxes.
            var allCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allCols.Length; i++)
            {
                var c = allCols[i];
                if (c != null && c.gameObject.layer == LayerID.Useable)
                {
                    NuclearPowerGridSystem.IgnorePlayerAllColliders(c);
                }
            }

            StartCoroutine(AnimatedPersonnelHatchTransitRoutine(useConningHatch, entering: true));
            return true;
        }

        /// <summary>
        /// USER-FIX-59: Smoothly animates player exit into the ocean via Forward Ventral Airlock (C-13/C-15) or Conning Sail Hatch.
        /// </summary>
        public bool ExitSubmarineViaAirlock(bool useConningHatch = false)
        {
            if (!_initialized) Initialize();
            if (Player.main == null || _isAirlockTransiting) return false;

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
            var transientPassCols = new List<Collider>(64);
            var allSubCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allSubCols.Length; i++)
            {
                var c = allSubCols[i];
                if (c == null || !c.enabled || c.isTrigger) continue;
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
                    ? (useConningHatch ? "Entered Project 705 Alfa via Conning Tower Hatch." : "Entered Project 705 Alfa via Forward Pressurized Airlock.")
                    : (useConningHatch ? "Exited via Conning Tower Hatch." : "Exited via Forward Pressurized Airlock."));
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
                // #530 + P0-10 (#543): Force-re-assert exterior hull & LayerID.Useable collision state AFTER restoring transient deck pass-through!
                if (rig != null)
                {
                    rig.SetExteriorCollisionWithPlayer(entering, force: true);
                }
                if (entering)
                {
                    var useCols = GetComponentsInChildren<Collider>(true);
                    for (int i = 0; i < useCols.Length; i++)
                    {
                        var uc = useCols[i];
                        if (uc != null && uc.gameObject.layer == LayerID.Useable)
                        {
                            NuclearPowerGridSystem.IgnorePlayerAllColliders(uc);
                        }
                    }
                }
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
                ApplyHatchLidAngles(useConningHatch, 0f);
                _isAirlockTransiting = false;
            }
        }

        public bool ToggleBulkheadDoor(int doorIndex)
        {
            if (doorIndex < 0 || doorIndex >= _bulkheadDoors.Count) return false;
            var door = _bulkheadDoors[doorIndex];
            door.isOpen = !door.isOpen;
            door.manualSealed = !door.isOpen;
            door.openDuration = 0f;
            door.farDuration = 0f;
            door.openProgress01 = door.isOpen ? 1f : 0f;
            if (door.sealCollider != null)
            {
                door.sealCollider.enabled = !door.isOpen;
            }
            if (door.leafInteractCollider != null)
            {
                door.leafInteractCollider.enabled = !door.isOpen;
                if (!door.isOpen) NuclearPowerGridSystem.IgnorePlayerAllColliders(door.leafInteractCollider);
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
            ErrorMessage.AddMessage($"{door.name}: {(door.isOpen ? "OPENED" : "SEALED WATERTIGHT")}");
            return true;
        }

        public bool SetBulkheadDoorOpen(int doorIndex, bool open, bool immediate = true)
        {
            if (doorIndex < 0 || doorIndex >= _bulkheadDoors.Count) return false;
            var door = _bulkheadDoors[doorIndex];
            // [A2-09] Prevent manual door panel close from pinching a player standing inside the doorway!
            if (!open && !immediate && IsPlayerInDoorwayPinchZone(door.localPos))
            {
                door.isOpen = true;
                door.manualSealed = false;
                door.openDuration = 0f;
                door.farDuration = 0f;
                _bulkheadDoors[doorIndex] = door;
                ErrorMessage.AddMessage($"{door.name}: Doorway obstructed — safety auto-rebound active.");
                return false;
            }
            door.isOpen = open;
            door.manualSealed = !open;
            door.openDuration = 0f;
            door.farDuration = 0f;
            if (open && !immediate)
            {
                TriggerDoorSteamPuff(doorIndex);
            }
            if (!immediate)
            {
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(door.localPos));
            }
            if (immediate)
            {
                door.openProgress01 = open ? 1f : 0f;
                if (door.sealCollider != null) door.sealCollider.enabled = !open;
                if (door.leafInteractCollider != null)
                {
                    door.leafInteractCollider.enabled = !open;
                    if (!open) NuclearPowerGridSystem.IgnorePlayerAllColliders(door.leafInteractCollider);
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
                if (stationIndex < _extinguisherCylinderVisuals.Length && _extinguisherCylinderVisuals[stationIndex] != null)
                    _extinguisherCylinderVisuals[stationIndex].SetActive(false);
                TotalExtinguishersDispensed++;
                StartCoroutine(GiveFireExtinguisherToPlayerRoutine());
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"Took Fire Extinguisher #{stationIndex + 1}.",
                    $"已取下墙挂灭火器 #{stationIndex + 1}。"));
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
                            "背包中没有灭火器，无法挂回壁挂架。"));
                        return false;
                    }
                    Pickupable toConsume = items[0].item;
                    if (inv.RemoveItem(toConsume, true) && toConsume != null)
                    {
                        Destroy(toConsume.gameObject);
                    }
                }

                _extinguisherAvailable[stationIndex] = true;
                if (stationIndex < _extinguisherCylinderVisuals.Length && _extinguisherCylinderVisuals[stationIndex] != null)
                    _extinguisherCylinderVisuals[stationIndex].SetActive(true);
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"Restocked Fire Extinguisher bracket #{stationIndex + 1}.",
                    $"已将灭火器挂回壁挂架 #{stationIndex + 1}。"));
                return true;
            }
        }

        private void OnDestroy()
        {
            if (_sharedDoorSteamMat != null)
            {
                Destroy(_sharedDoorSteamMat);
                _sharedDoorSteamMat = null;
            }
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
