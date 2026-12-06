using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class Automated 20m Warehouse & Pressurized Logistics Network (Iter 27 Upgrade):
    /// - 30 Uniform Hull-Flush Modular Alterra Lockers (15 Port + 15 Starboard, 3 identical compartments per column =
    ///   90 automated cells, ZERO drawers, ZERO hardcoded category names, 8x10 StorageContainer grid = 2,400 slots!)
    /// - 90 Individual Automated Bottom-Hinged Drop-Down Compartment Doors (`Pivot_LockerDoor_{col:00}_{tier}`,
    ///   `col=00..29`, `tier=0..2`) swinging 86.0 deg outward into a crisp horizontal shelf tray (+10..+45mm clear
    ///   above the -2.44m floor on Tier 0 and >= +195mm below the horizontal robotic gripper)!
    /// - Dual Ceiling-Suspended Multi-Joint Articulated KUKA Robotic Arms:
    ///     `Pivot_Logistics_Arm_{Fwd|Aft}` (Carriage: Z-only rail translation clamped to [-9.48, +6.65], Quaternion.identity)
    ///       -> `_Turret` (Yaw around +Y)
    ///         -> `_Shoulder` (Pitch L1 = 1.16m, sub-local Y = -0.46m)
    ///           -> `_Elbow` (Pitch L2 = 1.12m)
    ///             -> `_Wrist` (Horizontal pitch compensation `-(pitch_shoulder + pitch_elbow)`, L_wrist = 0.34m)
    ///               -> `_Gripper_L` & `_Gripper_R` (Parallel servo jaws clamping glowing Alterra Cargo Pods!)
    /// - Exact 2-Link Analytical IK (`SolveArmIK`) + 8-Stage Zero-Clipping Linear Horizontal Extraction/Insertion Choreography!
    /// - Aft floor pedestal (`Interact_LogisticsTerminalAft`) removed per playtest directive; players access the
    ///   Unified Smart Inventory UI from `Interact_LogisticsTerminalFwd`, `Interact_LogisticsChuteInterior`, or
    ///   both Exterior Dorsal/Ventral Pressurized Logistics Chute Hatches!
    /// </summary>
    public class LogisticsArmSystem : MonoBehaviour
    {
        public const int BuiltInLockerCount = 30;
        public const int TiersPerLocker = 3;
        public const int TotalCompartments = BuiltInLockerCount * TiersPerLocker;
        public const int LockerGridWidth = 8;
        public const int LockerGridHeight = 10;

        public const float LockerStartShipX = 23.85f;
        public const float LockerPitchM = 1.115f; // row 0..14 -> shipX = 23.85f .. 39.46f

        // Strict ceiling gantry rail Z bounds (Unity Z = 30 - X_b -> X_b in [23.35m, 39.48m], 0.0mm chute/doorway intrusion!)
        public const float RailMinZ = -9.48f;
        public const float RailMaxZ = 6.65f;

        // Exact multi-joint KUKA kinematic geometry (Submarine local space, meters)
        public const float ArmCarriageSubY = -0.20f;
        public const float ArmShoulderSubY = -0.46f;
        public const float ArmLinkL1 = 1.16f;
        public const float ArmLinkL2 = 1.12f;
        public const float ArmWristToTip = 0.34f;

        // The links retract against the ceiling for transit. The carriage remains on
        // the rail, and the turret lowers to its authored height for locker service.
        private const float DeployedTurretLocalY = -0.12f;
        private const float StowedLiftMeters = 0.30f;

        // Parallel servo gripper jaw half-gaps (meters)
        private const float JawClosedHalfGap = 0.115f;
        private const float JawClampedHalfGap = 0.118f;
        private const float JawOpenHalfGap = 0.168f;

        // Locker radial standoff & deep shelf grasp coordinates (|X_u|)
        private const float LockerApproachAbsX = 1.18f;
        private const float LockerGraspAbsX = 1.84f;
        private const float DoorOpenAngleDeg = 86.0f;

        // Exact CAD/Unity tier centerline heights (Bottom=0, Mid=1, Top=2)
        public static readonly float[] TierCenterY = { -2.01f, -1.31f, -0.61f };

        public enum ChuteCycleState
        {
            Idle,
            LoadingFromArm,
            SealingInnerDoor,
            PressurizingEqualize,
            OuterHatchOpen,
            DrainingReset
        }

        public enum ArmState
        {
            Idle,
            MovingToSource,
            OpeningSourceDoor,
            PickingCrate,
            ClosingSourceDoor,
            MovingToDestination,
            OpeningDestDoor,
            PlacingCrate,
            ClosingDestDoor
        }

        public struct ArmJob
        {
            public float sourceShipX;
            public float sourceSide; // -1 port (-X_u), +1 stbd (+X_u), 0 center
            public float destShipX;
            public float destSide;
            public string description;
            public bool deliverToChute;
            public bool chuteTopHatch;
            public int sourceCol;    // 0..29 (-1 if terminal/chute or auto-resolved)
            public int sourceTier;   // 0..2  (Bottom/Mid/Top)
            public int destCol;      // 0..29 (-1 if chute/terminal or auto-resolved)
            public int destTier;     // 0..2
        }

        private struct ArmPoseAngles
        {
            public float yawDeg;
            public float shoulderDeg;
            public float elbowDeg;
            public float wristDeg;
            public float jawHalfGap;
            public float liftMeters;
        }

        [Header("Ceiling KUKA Robotic Arms (auto-discovered if null)")]
        public Transform fwdArmPivot;      // Rectangular gantry rail carriage (translates ONLY along rail Z, Quaternion.identity!)
        public Transform aftArmPivot;      // Rectangular gantry rail carriage (translates ONLY along rail Z, Quaternion.identity!)
        public Transform fwdArmTurret;     // Circular harmonic-drive turret child (rotates in yaw ONLY!)
        public Transform aftArmTurret;     // Circular harmonic-drive turret child (rotates in yaw ONLY!)
        public Transform fwdArmShoulder;   // Pitch joint L1 = 1.16m
        public Transform fwdArmElbow;      // Pitch joint L2 = 1.12m
        public Transform fwdArmWrist;      // Horizontal pitch compensation joint
        public Transform fwdArmGripperL;   // Left parallel servo jaw
        public Transform fwdArmGripperR;   // Right parallel servo jaw
        public Transform aftArmShoulder;   // Pitch joint L1 = 1.16m
        public Transform aftArmElbow;      // Pitch joint L2 = 1.12m
        public Transform aftArmWrist;      // Horizontal pitch compensation joint
        public Transform aftArmGripperL;   // Left parallel servo jaw
        public Transform aftArmGripperR;   // Right parallel servo jaw

        [Header("Exterior Logistics Arm Joints (optional legacy refs)")]
        public Transform armBase;
        public Transform armSegment1;
        public Transform armSegment2;
        public Transform armClaw;

        [Header("Pressurized Vertical Chute")]
        public Transform chuteTopHatch;
        public Transform chuteBottomHatch;
        public Transform chuteInnerDoor;
        public Transform chuteDoorLowerLeft;
        public Transform chuteDoorLowerRight;
        public Transform chuteDoorUpperLeft;
        public Transform chuteDoorUpperRight;
        public Transform chuteCapsuleVisual;
        public float exteriorInteractRange = 12f;

        // 30 Built-in super-deep StorageContainers (ZERO hardcoded category names!)
        public List<StorageContainer> BuiltInLockers { get; } = new List<StorageContainer>(BuiltInLockerCount);
        private readonly List<float> _lockerShipX = new List<float>(BuiltInLockerCount);
        private readonly List<float> _lockerSide = new List<float>(BuiltInLockerCount);

        // 90 Individual Automated Bottom-Hinged Drop-Down Compartment Doors (30 cols x 3 tiers)
        private readonly Transform[,] _lockerDoors = new Transform[BuiltInLockerCount, TiersPerLocker];
        private readonly Vector3[,] _lockerDoorBaseScales = new Vector3[BuiltInLockerCount, TiersPerLocker];
        private readonly Quaternion[,] _lockerDoorBaseRots = new Quaternion[BuiltInLockerCount, TiersPerLocker];
        private readonly Vector3[,] _lockerDoorHingeAxes = new Vector3[BuiltInLockerCount, TiersPerLocker];
        private readonly float[,] _lockerDoorSwingSigns = new float[BuiltInLockerCount, TiersPerLocker];
        private readonly float[,] _lockerDoorOpen01 = new float[BuiltInLockerCount, TiersPerLocker];
        private int _activeDoorCol = -1;
        private int _activeDoorTier = -1;

        // KUKA Arm job queue & 8-stage zero-clipping choreography state
        private readonly Queue<ArmJob> _armJobQueue = new Queue<ArmJob>();
        private ArmJob _activeJob;
        private bool _hasActiveJob;
        private float _jobPhaseTimer;
        private float _armReach01;
        private Vector3 _fwdHomeLocalPos = new Vector3(0f, ArmCarriageSubY, 2.80f);
        private Vector3 _aftHomeLocalPos = new Vector3(0f, ArmCarriageSubY, -4.80f);
        private Quaternion _fwdTurretHomeLocalRot = Quaternion.identity;
        private Quaternion _aftTurretHomeLocalRot = Quaternion.identity;
        private ArmPoseAngles _fwdCurrentPose;
        private ArmPoseAngles _aftCurrentPose;

        // Glowing Alterra Cargo Pod visual carried between lockers / chute / terminal
        private Transform _cargoPodVisual;
        private readonly List<Material> _ownedCargoMaterials = new List<Material>(4);
        private bool _cargoAttachedToArm;
        private bool _cargoActiveInScene;
        private Vector3 _cargoShelfSubPos;
        private Quaternion _cargoShelfSubRot = Quaternion.identity;

        // Gentle live warehouse welcome demonstration state
        private bool _welcomeDemoTriggered;
        private float _warehousePresenceTimer;

        // Chute door state
        private Quaternion _chuteTopBaseRot = Quaternion.identity;
        private Quaternion _chuteBottomBaseRot = Quaternion.identity;
        private Vector3 _chuteInnerDoorBaseScale = Vector3.one;
        private Quaternion _chuteDoorLowerLBaseRot = Quaternion.identity;
        private Quaternion _chuteDoorLowerRBaseRot = Quaternion.identity;
        private Quaternion _chuteDoorUpperLBaseRot = Quaternion.identity;
        private Quaternion _chuteDoorUpperRBaseRot = Quaternion.identity;
        private float _chuteLowerOpen01;
        private float _chuteUpperOpen01;
        private float _armChuteTransferOpen01;
        private bool _chuteShowcaseLocked;
        private bool _chuteTargetTop;
        private float _chuteCycleTimer;

        // Deterministic Showcase Pose Lock (for QA FEAT-09 & Shots 41-48, 95)
        private bool _showcasePoseLocked;
        private int _showcaseCol = -1;
        private int _showcaseTier = -1;

        // Unified Ship-Wide Smart Inventory uGUI Modal & KUKA Auto-Deposit Staging Buffer state
        private bool _uiOpen;
        private bool _uiOpenedFromExterior;
        private bool _uiOpenedFromTopHatch;
        private bool _uiOpenedNearChute;
        private bool _uiOpenedAtUpperChute;
        private bool _pausedMainCamCtrl;
        private string _searchFilter = string.Empty;
        private string _statusBanner = "Alfa 30-Bay Modular Logistics Network Online";
        private float _modalRefreshTimer;
        private Transform _stagingBufferRoot;
        private Transform _lockerStorageRoot;
        private AlfaSubController _sub;
        private ItemsContainer _smartStagingBuffer;
        private bool _processingStagingBuffer;
        private bool _stagingDrainScheduled;

        public enum LogisticsCategoryFilter
        {
            All = 0,
            OresMetals = 1,
            CraftedMaterials = 2,
            PowerAmmo = 3,
            ToolsEquipment = 4,
            BioFood = 5
        }

        private GameObject _logisticsModalCanvasGo;
        private TextMeshProUGUI _modalTitleText;
        private TextMeshProUGUI _modalAccessBadgeText;
        private TextMeshProUGUI _modalSubtitleText;
        private TextMeshProUGUI _modalStatusBannerText;
        private TMP_InputField _searchInputField;
        private TextMeshProUGUI _searchPlaceholderText;
        private LogisticsHoverButton _btnPullPinned;
        private LogisticsHoverButton _btnStagingBuffer;
        private LogisticsHoverButton _btnDepositAll;
        private LogisticsHoverButton _btnAutoSort;
        private readonly List<LogisticsHoverButton> _categoryPillButtons = new List<LogisticsHoverButton>(6);
        private LogisticsCategoryFilter _activeCategory = LogisticsCategoryFilter.All;
        private RectTransform _modalGridContentRt;
        private TextMeshProUGUI _modalEmptyStateText;
        private readonly List<LogisticsItemCardWidget> _itemCardPool = new List<LogisticsItemCardWidget>(32);
        private readonly List<KeyValuePair<TechType, int>> _sortedStockEntries = new List<KeyValuePair<TechType, int>>(64);
        private readonly List<StorageContainer> _scratchStorages = new List<StorageContainer>(48);
        private bool _suppressSearchCallback;
        private bool _initialized;

        // NEXT-34: Per-locker vanilla 3D first-item showcase state (zero steady-state GC, 0.00 Mat/s)
        private static Transform s_showcasePrototypePoolRoot;
        private static readonly Dictionary<TechType, GameObject> s_showcaseVisualPrototypes = new Dictionary<TechType, GameObject>();
        private static readonly HashSet<TechType> s_showcaseLoadingTechs = new HashSet<TechType>();
        private static readonly HashSet<TechType> s_showcaseFailedTechs = new HashSet<TechType>();
        private static readonly List<Renderer> s_skyMergeBuffer = new List<Renderer>(512);
        private static readonly HashSet<Renderer> s_skySeenSet = new HashSet<Renderer>();

        private Transform _lockerShowcaseRoot;
        private readonly Transform[] _lockerShowcaseAnchors = new Transform[BuiltInLockerCount];
        private readonly GameObject[] _lockerShowcaseModels = new GameObject[BuiltInLockerCount];
        private readonly TechType[] _lockerDisplayedTech = new TechType[BuiltInLockerCount];
        private readonly bool[] _lockerShowcaseDirty = new bool[BuiltInLockerCount];
        private readonly ItemsContainer[] _lockerBoundContainers = new ItemsContainer[BuiltInLockerCount];
        private readonly int[] _lockerLastKnownCounts = new int[BuiltInLockerCount];
        private readonly TechType[] _lockerLastFirstTechs = new TechType[BuiltInLockerCount];
        private float _lockerSaveSyncTimer;
        private bool _skyApplierPruneDirty;
        private float _skyApplierPruneTimer;

        // Telemetry & QA Test Hooks
        public int DrawerCount => 0;
        public bool HasHardcodedCategoryNames => false;
        public int BoundLockerDoorCount { get; private set; }
        public int BoundArticulatedJointCount { get; private set; }
        public int ActiveDoorOpenCount { get; private set; }
        public int LastServicedLockerCol { get; private set; } = -1;
        public int LastServicedTier { get; private set; } = -1;
        public int ArmClippingViolations { get; private set; }
        public int CompletedDoorCycles { get; private set; }
        public ArmState CurrentArmState { get; private set; } = ArmState.Idle;
        public ChuteCycleState CurrentChuteState { get; private set; } = ChuteCycleState.Idle;
        public float ArmTravelDistanceTotal { get; private set; }
        public int CompletedArmJobs { get; private set; }
        public int CompletedChuteDeliveries { get; private set; }
        public int ChuteClamshellDoorCount { get; private set; }
        public float ChuteLowerDoorsOpen01 => _chuteLowerOpen01;
        public float ChuteUpperDoorsOpen01 => _chuteUpperOpen01;
        public int LastAutoSortMovedCount { get; private set; }
        public bool IsUIOpen => _uiOpen;
        public bool IsUnifiedUIOpen => _uiOpen;
        public bool IsHoldingCargoVisual => _cargoAttachedToArm && _cargoActiveInScene;
        public int TotalTrackedItems => GetTotalStoredItemCount();
        public Vector3 FwdArmLocalPosition => fwdArmPivot != null ? fwdArmPivot.localPosition : Vector3.zero;
        public Vector3 AftArmLocalPosition => aftArmPivot != null ? aftArmPivot.localPosition : Vector3.zero;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            DiscoverPivotsAndChute();
            Discover90LockerDoors();
            Create30SuperDeepLockers();
            Initialize30LockerWindowShowcases();
            CreateChuteAndTerminalInteractables();
            CreateChuteCapsuleVisual();
            CreateHeldCargoPodVisual();

            // Initialize both KUKA arms into compact Aisle Stowed Pose immediately so they never hang raw or clip!
            _fwdCurrentPose = GetStowedPose(0f);
            _aftCurrentPose = GetStowedPose(0f);
            ApplyArmPoseImmediate(isAft: false, _fwdCurrentPose);
            ApplyArmPoseImmediate(isAft: true, _aftCurrentPose);
        }

        private static ArmPoseAngles GetStowedPose(float yawDeg, float jawGap = JawClosedHalfGap)
        {
            return new ArmPoseAngles
            {
                yawDeg = yawDeg,
                liftMeters = StowedLiftMeters,
                jawHalfGap = jawGap
            };
        }

        private Transform FindSubNode(AlfaSubRig rig, string name)
        {
            return (rig != null ? rig.FindNode(name) : null)
                ?? NuclearPowerGridSystem.FindDeepChild(transform, name);
        }

        private static void AddMovingArmSolids(Transform turret)
        {
            if (turret == null) return;
            foreach (MeshFilter part in turret.GetComponentsInChildren<MeshFilter>(true))
            {
                if (part.sharedMesh == null || part.GetComponent<Renderer>() == null ||
                    part.GetComponent<Collider>() != null || part.transform.Find("Solid_LogisticsArm") != null) continue;
                Bounds bounds = part.sharedMesh.bounds;
                if (bounds.size.sqrMagnitude < 0.0001f) continue;
                var solid = new GameObject("Solid_LogisticsArm");
                solid.transform.SetParent(part.transform, false);
                BoxCollider shape = solid.AddComponent<BoxCollider>();
                shape.center = bounds.center;
                shape.size = bounds.size;
            }
        }

        private void DiscoverPivotsAndChute()
        {
            var rig = GetComponent<AlfaSubRig>();
            if (rig != null)
            {
                if (fwdArmPivot == null) fwdArmPivot = rig.FindNode("Pivot_Kuka_Carriage_1") ?? rig.LogisticsArmFwd;
                if (aftArmPivot == null) aftArmPivot = rig.FindNode("Pivot_Kuka_Carriage_2") ?? rig.LogisticsArmAft;
                if (fwdArmTurret == null) fwdArmTurret = rig.FindNode("Pivot_Kuka_Turret_1") ?? rig.LogisticsArmFwdTurret ?? rig.FindNode("Pivot_Logistics_Arm_Fwd_Turret");
                if (aftArmTurret == null) aftArmTurret = rig.FindNode("Pivot_Kuka_Turret_2") ?? rig.LogisticsArmAftTurret ?? rig.FindNode("Pivot_Logistics_Arm_Aft_Turret");
                if (chuteTopHatch == null) chuteTopHatch = rig.FindNode("Pivot_Chute_Top_Hatch") ?? rig.ChuteTopHatchMount;
                if (chuteBottomHatch == null) chuteBottomHatch = rig.FindNode("Pivot_Chute_Bottom_Hatch") ?? rig.ChuteBottomHatchMount;
                if (chuteInnerDoor == null) chuteInnerDoor = rig.FindNode("Pivot_Chute_Inner_Door") ?? rig.FindNode("Pivot_Logistics_Chute_Door");
                if (chuteDoorLowerLeft == null) chuteDoorLowerLeft = rig.FindNode("Pivot_ChuteDoor_Lower_L");
                if (chuteDoorLowerRight == null) chuteDoorLowerRight = rig.FindNode("Pivot_ChuteDoor_Lower_R");
                if (chuteDoorUpperLeft == null) chuteDoorUpperLeft = rig.FindNode("Pivot_ChuteDoor_Upper_L");
                if (chuteDoorUpperRight == null) chuteDoorUpperRight = rig.FindNode("Pivot_ChuteDoor_Upper_R");
            }

            if (fwdArmPivot == null)
                fwdArmPivot = FindSubNode(rig, "Pivot_Kuka_Carriage_1")
                           ?? FindSubNode(rig, "Logistics_Arm_Fwd_Carriage")
                           ?? FindSubNode(rig, "Pivot_Logistics_Arm_Fwd");
            if (aftArmPivot == null)
                aftArmPivot = FindSubNode(rig, "Pivot_Kuka_Carriage_2")
                           ?? FindSubNode(rig, "Logistics_Arm_Aft_Carriage")
                           ?? FindSubNode(rig, "Pivot_Logistics_Arm_Aft");
            if (fwdArmTurret == null)
                fwdArmTurret = FindSubNode(rig, "Pivot_Kuka_Turret_1")
                            ?? FindSubNode(rig, "Pivot_Logistics_Arm_Fwd_Turret");
            if (aftArmTurret == null)
                aftArmTurret = FindSubNode(rig, "Pivot_Kuka_Turret_2")
                            ?? FindSubNode(rig, "Pivot_Logistics_Arm_Aft_Turret");

            // Discover Iter 27 multi-joint articulated child pivots (Shoulder -> Elbow -> Wrist -> Gripper_L/R)
            if (fwdArmShoulder == null) fwdArmShoulder = FindSubNode(rig, "Pivot_Logistics_Arm_Fwd_Shoulder");
            if (fwdArmElbow == null) fwdArmElbow = FindSubNode(rig, "Pivot_Logistics_Arm_Fwd_Elbow");
            if (fwdArmWrist == null) fwdArmWrist = FindSubNode(rig, "Pivot_Logistics_Arm_Fwd_Wrist");
            if (fwdArmGripperL == null) fwdArmGripperL = FindSubNode(rig, "Pivot_Logistics_Arm_Fwd_Gripper_L");
            if (fwdArmGripperR == null) fwdArmGripperR = FindSubNode(rig, "Pivot_Logistics_Arm_Fwd_Gripper_R");

            if (aftArmShoulder == null) aftArmShoulder = FindSubNode(rig, "Pivot_Logistics_Arm_Aft_Shoulder");
            if (aftArmElbow == null) aftArmElbow = FindSubNode(rig, "Pivot_Logistics_Arm_Aft_Elbow");
            if (aftArmWrist == null) aftArmWrist = FindSubNode(rig, "Pivot_Logistics_Arm_Aft_Wrist");
            if (aftArmGripperL == null) aftArmGripperL = FindSubNode(rig, "Pivot_Logistics_Arm_Aft_Gripper_L");
            if (aftArmGripperR == null) aftArmGripperR = FindSubNode(rig, "Pivot_Logistics_Arm_Aft_Gripper_R");

            int joints = 0;
            Transform[] allJoints =
            {
                fwdArmTurret, fwdArmShoulder, fwdArmElbow, fwdArmWrist, fwdArmGripperL, fwdArmGripperR,
                aftArmTurret, aftArmShoulder, aftArmElbow, aftArmWrist, aftArmGripperL, aftArmGripperR
            };
            for (int i = 0; i < allJoints.Length; i++)
            {
                if (allJoints[i] != null) joints++;
            }
            BoundArticulatedJointCount = joints;
            AddMovingArmSolids(fwdArmTurret);
            AddMovingArmSolids(aftArmTurret);

            if (chuteTopHatch == null)
                chuteTopHatch = FindSubNode(rig, "Pivot_Chute_Top_Hatch") ?? FindSubNode(rig, "Logistics_Chute_Top_Hatch");
            if (chuteBottomHatch == null)
                chuteBottomHatch = FindSubNode(rig, "Pivot_Chute_Bottom_Hatch") ?? FindSubNode(rig, "Logistics_Chute_Bottom_Hatch");
            if (chuteInnerDoor == null)
                chuteInnerDoor = FindSubNode(rig, "Pivot_Chute_Inner_Door") ?? FindSubNode(rig, "Pivot_Logistics_Chute_Door");
            if (chuteDoorLowerLeft == null) chuteDoorLowerLeft = FindSubNode(rig, "Pivot_ChuteDoor_Lower_L");
            if (chuteDoorLowerRight == null) chuteDoorLowerRight = FindSubNode(rig, "Pivot_ChuteDoor_Lower_R");
            if (chuteDoorUpperLeft == null) chuteDoorUpperLeft = FindSubNode(rig, "Pivot_ChuteDoor_Upper_L");
            if (chuteDoorUpperRight == null) chuteDoorUpperRight = FindSubNode(rig, "Pivot_ChuteDoor_Upper_R");

            // Lock BOTH rectangular rail carriages strictly to Quaternion.identity and safe rail bounds!
            if (fwdArmPivot != null)
            {
                Vector3 fwdHome = fwdArmPivot.localPosition;
                fwdHome.z = Mathf.Clamp(fwdHome.z, 1.50f, RailMaxZ);
                fwdArmPivot.localPosition = fwdHome;
                fwdArmPivot.localRotation = Quaternion.identity;
                _fwdHomeLocalPos = fwdHome;
            }
            if (aftArmPivot != null)
            {
                // Park Aft KUKA cleanly at Z = -4.80m (X_b = 34.80m -> 100% clear of aft doorways & glass chute!)
                Vector3 aftHome = aftArmPivot.localPosition;
                aftHome.z = Mathf.Clamp(Mathf.Max(aftHome.z, -4.80f), RailMinZ, -2.50f);
                aftArmPivot.localPosition = aftHome;
                aftArmPivot.localRotation = Quaternion.identity;
                _aftHomeLocalPos = aftHome;
            }

            if (fwdArmTurret != null) _fwdTurretHomeLocalRot = Quaternion.identity;
            if (aftArmTurret != null) _aftTurretHomeLocalRot = Quaternion.identity;
            if (chuteTopHatch != null) _chuteTopBaseRot = chuteTopHatch.localRotation;
            if (chuteBottomHatch != null) _chuteBottomBaseRot = chuteBottomHatch.localRotation;
            if (chuteInnerDoor != null) _chuteInnerDoorBaseScale = chuteInnerDoor.localScale;

            if (chuteDoorLowerLeft != null) _chuteDoorLowerLBaseRot = chuteDoorLowerLeft.localRotation;
            if (chuteDoorLowerRight != null) _chuteDoorLowerRBaseRot = chuteDoorLowerRight.localRotation;
            if (chuteDoorUpperLeft != null) _chuteDoorUpperLBaseRot = chuteDoorUpperLeft.localRotation;
            if (chuteDoorUpperRight != null) _chuteDoorUpperRBaseRot = chuteDoorUpperRight.localRotation;

            // Each curved leaf must include a section of visible tube glass.
            ChuteClamshellDoorCount = 0;
            foreach (Transform leaf in new[] {chuteDoorLowerLeft, chuteDoorLowerRight, chuteDoorUpperLeft, chuteDoorUpperRight})
                if (leaf != null && leaf.GetComponentInChildren<MeshRenderer>(true) != null) ChuteClamshellDoorCount++;
        }

        /// <summary>
        /// Binds all 90 individual automated bottom-hinged compartment doors
        /// (`Pivot_LockerDoor_{col:00}_{tier}`, `col=00..29`, `tier=0..2`) across all 30 modular 3-tier lockers.
        /// </summary>
        private void Discover90LockerDoors()
        {
            var rig = GetComponent<AlfaSubRig>();
            int bound = 0;

            for (int col = 0; col < BuiltInLockerCount; col++)
            {
                for (int tier = 0; tier < TiersPerLocker; tier++)
                {
                    string exactName = $"Pivot_LockerDoor_{col:00}_{tier}";
                    string altName = $"Pivot_LockerDoor_{col}_{tier}";
                    Transform doorPivot = (rig != null ? (rig.FindNode(exactName) ?? rig.FindNode(altName)) : null)
                                       ?? NuclearPowerGridSystem.FindDeepChild(transform, exactName)
                                       ?? NuclearPowerGridSystem.FindDeepChild(transform, altName);

                    _lockerDoors[col, tier] = doorPivot;
                    _lockerDoorOpen01[col, tier] = 0f;
                    if (doorPivot != null)
                    {
                        _lockerDoorBaseScales[col, tier] = doorPivot.localScale;
                        _lockerDoorBaseRots[col, tier] = doorPivot.localRotation;
                        Vector3 subLocalPos = transform.InverseTransformPoint(doorPivot.position);
                        _lockerDoorSwingSigns[col, tier] = subLocalPos.x >= 0f ? 1f : -1f;
                        _lockerDoorHingeAxes[col, tier] = doorPivot.parent != null
                            ? doorPivot.parent.InverseTransformDirection(transform.forward).normalized
                            : Vector3.forward;
                        bound++;
                    }
                    else
                    {
                        _lockerDoorBaseScales[col, tier] = Vector3.one;
                        _lockerDoorBaseRots[col, tier] = Quaternion.identity;
                        _lockerDoorHingeAxes[col, tier] = Vector3.forward;
                        _lockerDoorSwingSigns[col, tier] = (col % 2 == 1) ? 1f : -1f;
                    }
                }
            }

            BoundLockerDoorCount = bound;
        }

        public static float GetLockerColumnShipX(int col)
        {
            int rowIndex = Mathf.Clamp(col / 2, 0, (BuiltInLockerCount / 2) - 1); // 0..14
            return LockerStartShipX + rowIndex * LockerPitchM; // 23.85m .. 39.46m
        }

        public static float GetLockerColumnSide(int col)
        {
            return (col % 2 == 1) ? 1f : -1f; // +1f Starboard (+X_u), -1f Port (-X_u)
        }

        private void Create30SuperDeepLockers()
        {
            if (BuiltInLockers.Count > 0) return;

            Transform existingRoot = transform.Find("Alfa_30_AlterraLockers");
            GameObject lockersRoot = existingRoot != null ? existingRoot.gameObject : new GameObject("Alfa_30_AlterraLockers");
            if (existingRoot == null)
            {
                lockersRoot.transform.SetParent(transform, false);
            }
            _lockerStorageRoot = lockersRoot.transform;

            // 15 Port + 15 Starboard along X_b = 23.85m .. 39.46m (pitch = 1.115m), synced 1:1 with Cinema_C05 & Pivot_LockerDoor_00..29!
            for (int i = 0; i < BuiltInLockerCount; i++)
            {
                float shipX = GetLockerColumnShipX(i);
                float side = GetLockerColumnSide(i);
                string lockerId = $"AlfaLocker_{i + 1:00}";

                var lockerGo = new GameObject(lockerId);
                lockerGo.SetActive(false);
                lockerGo.transform.SetParent(lockersRoot.transform, false);
                // Proud of locker face (|X|=1.54m) so Useable box reaches cleanly into aisle for effortless 2m GUIHand targeting
                lockerGo.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(shipX, -1.31f, side * 1.54f);

                var col = lockerGo.AddComponent<BoxCollider>();
                col.size = new Vector3(0.52f, 2.04f, 0.98f);
                lockerGo.layer = LayerID.Useable;
                col.isTrigger = false;

                var storageRootGo = new GameObject($"{lockerId}_Root");
                storageRootGo.transform.SetParent(lockerGo.transform, false);
                var childId = storageRootGo.AddComponent<ChildObjectIdentifier>();
                childId.ClassId = lockerId;

                var sc = lockerGo.AddComponent<StorageContainer>();
                sc.prefabRoot = lockerGo;
                sc.storageRoot = childId;
                if (sc.onUse == null) sc.onUse = new StorageContainer.UseEvent();
                sc.width = LockerGridWidth;
                sc.height = LockerGridHeight;
                sc.hoverText = $"Alterra Modular Locker #{i + 1:00}";
                sc.storageLabel = $"ALFA STORAGE BAY {i + 1:00}";
                sc.preventDeconstructionIfNotEmpty = false;
                lockerGo.SetActive(true);
                NuclearPowerGridSystem.ConfigureInteractableCollider(lockerGo, col);
                if (sc.container == null)
                {
                    sc.CreateContainer();
                }
                if (sc.container != null)
                {
                    sc.container.Resize(LockerGridWidth, LockerGridHeight);
                }

                BuiltInLockers.Add(sc);
                _lockerShipX.Add(shipX);
                _lockerSide.Add(side);
            }
        }

        // =====================================================================
        // NEXT-34: VANILLA 3D FIRST-ITEM SHOWCASE BEHIND EACH LOCKER GLASS WINDOW
        // =====================================================================

        private void Initialize30LockerWindowShowcases()
        {
            Transform existingRoot = transform.Find("Alfa_LockerWindowShowcases");
            GameObject rootGo = existingRoot != null ? existingRoot.gameObject : new GameObject("Alfa_LockerWindowShowcases");
            if (existingRoot == null)
            {
                rootGo.transform.SetParent(transform, false);
            }
            _lockerShowcaseRoot = rootGo.transform;

            for (int i = 0; i < BuiltInLockerCount; i++)
            {
                float shipX = i < _lockerShipX.Count ? _lockerShipX[i] : GetLockerColumnShipX(i);
                float side = i < _lockerSide.Count ? _lockerSide[i] : GetLockerColumnSide(i);
                string anchorName = $"LockerWindowShowcase_{i + 1:00}";

                Transform existingAnchor = _lockerShowcaseRoot.Find(anchorName);
                GameObject anchorGo = existingAnchor != null ? existingAnchor.gameObject : new GameObject(anchorName);
                if (existingAnchor == null)
                {
                    anchorGo.transform.SetParent(_lockerShowcaseRoot, false);
                }

                // Centered behind the middle eye-level clear glass window (`Cinema_C05_Door_{col:00}_1`):
                // Window clear opening: Y in [-1.484, -1.156] (center -1.320m, H=0.328m), Z width=0.710m, inner door rim |X|=1.728m, back wall |X|=2.725m.
                // Anchor at |X|=2.040m faces +Z outward through the glass into the central aisle (+90 deg on Port -X, -90 deg on Starboard +X).
                anchorGo.transform.localPosition = new Vector3(side * 2.040f, -1.320f, 30f - shipX);
                anchorGo.transform.localRotation = Quaternion.Euler(0f, side < 0f ? 90f : -90f, 0f);
                anchorGo.transform.localScale = Vector3.one;

                _lockerShowcaseAnchors[i] = anchorGo.transform;
                _lockerDisplayedTech[i] = TechType.None;
                _lockerLastKnownCounts[i] = -1;
                _lockerLastFirstTechs[i] = TechType.None;
                _lockerShowcaseDirty[i] = true;
                BindLockerContainerCallbacksIfNeeded(i);
            }
        }

        private void BindLockerContainerCallbacksIfNeeded(int idx)
        {
            if (idx < 0 || idx >= BuiltInLockers.Count) return;
            StorageContainer sc = BuiltInLockers[idx];
            ItemsContainer container = sc != null ? sc.container : null;
            if (container == null || ReferenceEquals(_lockerBoundContainers[idx], container)) return;

            _lockerBoundContainers[idx] = container;
            int capturedIdx = idx;
            container.onAddItem += _ => MarkLockerShowcaseDirty(capturedIdx);
            container.onRemoveItem += _ => MarkLockerShowcaseDirty(capturedIdx);
            container.onChangeItemPosition += _ => MarkLockerShowcaseDirty(capturedIdx);
            _lockerShowcaseDirty[idx] = true;
        }

        private void MarkLockerShowcaseDirty(int idx)
        {
            _stockRefreshTime = 0f;
            if (idx >= 0 && idx < BuiltInLockerCount)
            {
                _lockerShowcaseDirty[idx] = true;
            }
        }

        /// <summary>
        /// Zero-allocation lookup of the first item's TechType in a locker's ItemsContainer
        /// (top-leftmost occupied cell in `itemsMap`, with safe fallback for unsorted state).
        /// </summary>
        private static TechType ResolveLockerFirstItemTechType(ItemsContainer container)
        {
            if (container == null || container.count <= 0) return TechType.None;

            try
            {
                if (container.unsorted)
                {
                    container.Sort();
                }

                InventoryItem[,] map = container.itemsMap;
                if (map != null)
                {
                    int w = map.GetLength(0);
                    int h = map.GetLength(1);
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            InventoryItem cell = map[x, y];
                            if (cell != null && cell.item != null)
                            {
                                TechType tt = cell.item.GetTechType();
                                if (tt != TechType.None) return tt;
                            }
                        }
                    }
                }

                List<TechType> types = container.GetItemTypes();
                if (types != null)
                {
                    for (int i = 0; i < types.Count; i++)
                    {
                        TechType tt = types[i];
                        if (tt != TechType.None && container.GetCount(tt) > 0)
                        {
                            return tt;
                        }
                    }
                }
            }
            catch { }

            return TechType.None;
        }

        private void UpdateLockerWindowShowcases(float dt)
        {
            if (_lockerShowcaseRoot == null) return;

            // Lightweight 0.45s save-restore & container-swap poll (zero steady-state GC allocations)
            _lockerSaveSyncTimer += dt;
            if (_lockerSaveSyncTimer >= 0.45f)
            {
                _lockerSaveSyncTimer = 0f;
                int count = Mathf.Min(BuiltInLockerCount, BuiltInLockers.Count);
                for (int i = 0; i < count; i++)
                {
                    StorageContainer sc = BuiltInLockers[i];
                    ItemsContainer c = sc != null ? sc.container : null;
                    if (!ReferenceEquals(c, _lockerBoundContainers[i]))
                    {
                        BindLockerContainerCallbacksIfNeeded(i);
                    }
                    int curCount = c != null ? c.count : 0;
                    if (curCount != _lockerLastKnownCounts[i])
                    {
                        _lockerLastKnownCounts[i] = curCount;
                        _lockerShowcaseDirty[i] = true;
                    }
                    else if (curCount > 0)
                    {
                        TechType curFirst = ResolveLockerFirstItemTechType(c);
                        if (curFirst != _lockerLastFirstTechs[i] ||
                            (curFirst != _lockerDisplayedTech[i] && !s_showcaseLoadingTechs.Contains(curFirst) && !s_showcaseFailedTechs.Contains(curFirst)))
                        {
                            _lockerShowcaseDirty[i] = true;
                        }
                    }
                }
            }

            // Process dirty lockers & temporarily hide Tier-1 showcase while KUKA gripper reaches into that exact cubby
            int total = Mathf.Min(BuiltInLockerCount, BuiltInLockers.Count);
            for (int i = 0; i < total; i++)
            {
                Transform anchor = _lockerShowcaseAnchors[i];
                if (anchor == null) continue;

                bool kukaInsideMidCubby =
                    (_showcasePoseLocked && _showcaseCol == i && _showcaseTier == 1) ||
                    (_activeDoorCol == i && _activeDoorTier == 1 && _lockerDoorOpen01[i, 1] > 0.12f);

                if (_lockerShowcaseDirty[i])
                {
                    SyncSingleLockerShowcase(i);
                }

                GameObject model = _lockerShowcaseModels[i];
                if (model != null)
                {
                    bool shouldShow = (_lockerDisplayedTech[i] != TechType.None) && !kukaInsideMidCubby;
                    if (model.activeSelf != shouldShow)
                    {
                        model.SetActive(shouldShow);
                    }
                }
            }

            if (_skyApplierPruneDirty)
            {
                _skyApplierPruneTimer += dt;
                if (_skyApplierPruneTimer >= 0.25f)
                {
                    _skyApplierPruneDirty = false;
                    _skyApplierPruneTimer = 0f;
                    SyncSubSkyApplierWithShowcases(null);
                }
            }
        }

        private void SyncSingleLockerShowcase(int idx)
        {
            if (idx < 0 || idx >= BuiltInLockers.Count) return;
            StorageContainer sc = BuiltInLockers[idx];
            ItemsContainer container = sc != null ? sc.container : null;
            TechType wantTech = ResolveLockerFirstItemTechType(container);
            _lockerLastFirstTechs[idx] = wantTech;
            _lockerLastKnownCounts[idx] = container != null ? container.count : 0;

            if (wantTech == TechType.None)
            {
                _lockerShowcaseDirty[idx] = false;
                if (_lockerShowcaseModels[idx] != null)
                {
                    Destroy(_lockerShowcaseModels[idx]);
                    _lockerShowcaseModels[idx] = null;
                    _skyApplierPruneDirty = true;
                }
                _lockerDisplayedTech[idx] = TechType.None;
                return;
            }

            if (_lockerDisplayedTech[idx] == wantTech && _lockerShowcaseModels[idx] != null)
            {
                _lockerShowcaseDirty[idx] = false;
                return;
            }

            if (s_showcaseFailedTechs.Contains(wantTech))
            {
                _lockerShowcaseDirty[idx] = false;
                if (_lockerShowcaseModels[idx] != null)
                {
                    Destroy(_lockerShowcaseModels[idx]);
                    _lockerShowcaseModels[idx] = null;
                    _skyApplierPruneDirty = true;
                }
                _lockerDisplayedTech[idx] = TechType.None;
                return;
            }

            if (s_showcaseVisualPrototypes.TryGetValue(wantTech, out GameObject cachedProto) && cachedProto != null)
            {
                _lockerShowcaseDirty[idx] = false;
                InstantiateAndFitShowcaseModel(idx, wantTech, cachedProto);
                return;
            }

            // Prototype not cached yet: start single async load per TechType and re-sync when ready
            _lockerShowcaseDirty[idx] = false;
            if (s_showcaseLoadingTechs.Add(wantTech))
            {
                StartCoroutine(LoadAndCacheShowcasePrototypeRoutine(wantTech));
            }
        }

        private IEnumerator LoadAndCacheShowcasePrototypeRoutine(TechType techType)
        {
            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(techType, false);
            if (task != null)
            {
                yield return task;
            }

            s_showcaseLoadingTechs.Remove(techType);
            GameObject rawPrefab = task != null ? task.GetResult() : null;
            GameObject cleanProto = rawPrefab != null ? PrepareCleanShowcasePrototype(techType, rawPrefab) : null;
            if (cleanProto == null)
            {
                s_showcaseFailedTechs.Add(techType);
                yield break;
            }

            s_showcaseVisualPrototypes[techType] = cleanProto;

            // Mark any locker whose first item matches `techType` dirty so it instantiates immediately
            if (this != null && _initialized)
            {
                int count = Mathf.Min(BuiltInLockerCount, BuiltInLockers.Count);
                for (int i = 0; i < count; i++)
                {
                    StorageContainer sc = BuiltInLockers[i];
                    if (sc != null && sc.container != null && sc.container.count > 0)
                    {
                        if (ResolveLockerFirstItemTechType(sc.container) == techType)
                        {
                            _lockerShowcaseDirty[i] = true;
                        }
                    }
                }
            }
        }

        private static Transform EnsureShowcasePrototypePoolRoot()
        {
            if (s_showcasePrototypePoolRoot != null) return s_showcasePrototypePoolRoot;
            var poolGo = new GameObject("Alfa_LockerShowcasePrototypeCache");
            poolGo.SetActive(false);
            DontDestroyOnLoad(poolGo);
            s_showcasePrototypePoolRoot = poolGo.transform;
            return s_showcasePrototypePoolRoot;
        }

        private static GameObject PrepareCleanShowcasePrototype(TechType techType, GameObject rawPrefab)
        {
            if (rawPrefab == null) return null;
            Transform poolRoot = EnsureShowcasePrototypePoolRoot();
            GameObject proto = AlfaVanillaReuseLibrary.CloneInactiveSafe(rawPrefab, poolRoot, $"LockerProto_{techType}");
            if (proto == null) return null;

            proto.transform.localPosition = Vector3.zero;
            proto.transform.localRotation = Quaternion.identity;
            proto.transform.localScale = Vector3.one;

            // 1. Resolve FPModel (keep world `propModel` active, strip first-person `viewModel` arms/duplicates)
            FPModel[] fpModels = proto.GetComponentsInChildren<FPModel>(true);
            for (int i = 0; i < fpModels.Length; i++)
            {
                FPModel fp = fpModels[i];
                if (fp == null) continue;
                if (fp.propModel != null)
                {
                    fp.propModel.SetActive(true);
                    if (fp.viewModel != null && fp.viewModel != fp.propModel && !fp.propModel.transform.IsChildOf(fp.viewModel.transform))
                    {
                        DestroyImmediate(fp.viewModel);
                    }
                }
            }

            // 2. Collapse LODGroup to LOD0 only so display models never render stacked LOD meshes or cull at corridor distance
            LODGroup[] lodGroups = proto.GetComponentsInChildren<LODGroup>(true);
            for (int i = 0; i < lodGroups.Length; i++)
            {
                LODGroup lg = lodGroups[i];
                if (lg == null) continue;
                LOD[] lods = lg.GetLODs();
                if (lods != null && lods.Length > 0)
                {
                    var lod0Set = new HashSet<Renderer>();
                    Renderer[] r0 = lods[0].renderers;
                    if (r0 != null)
                    {
                        for (int k = 0; k < r0.Length; k++)
                        {
                            if (r0[k] != null)
                            {
                                lod0Set.Add(r0[k]);
                                r0[k].enabled = true;
                                if (!r0[k].gameObject.activeSelf) r0[k].gameObject.SetActive(true);
                            }
                        }
                    }
                    for (int l = 1; l < lods.Length; l++)
                    {
                        Renderer[] rl = lods[l].renderers;
                        if (rl == null) continue;
                        for (int k = 0; k < rl.Length; k++)
                        {
                            if (rl[k] != null && !lod0Set.Contains(rl[k]))
                            {
                                rl[k].enabled = false;
                            }
                        }
                    }
                }
                DestroyImmediate(lg);
            }

            // 3. Strip all gameplay scripts, Colliders, Rigidbodies, Particles, Lights, Audio & foreign SkyAppliers
            AlfaVanillaReuseLibrary.StripForVisualOnly(
                proto,
                preserveUiGraphics: false,
                preserveParticles: false,
                preserveLights: false,
                preserveAudio: false);

            SkyApplier[] skies = proto.GetComponentsInChildren<SkyApplier>(true);
            for (int i = 0; i < skies.Length; i++)
            {
                if (skies[i] != null) DestroyImmediate(skies[i]);
            }

            // 4. Sanitize active mesh renderers (0 shadow casting overhead, hide helper/collision/glow-plane cards)
            int validMeshCount = 0;
            Renderer[] rends = proto.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rends.Length; i++)
            {
                Renderer r = rends[i];
                if (r == null || !r.enabled) continue;

                string lower = r.gameObject.name.ToLowerInvariant();
                if (lower.Contains("collision") || lower.Contains("collider") || lower.Contains("shadow") ||
                    lower.Contains("vfx") || lower.Contains("bubble") || lower.Contains("beam"))
                {
                    r.enabled = false;
                    continue;
                }

                Mesh m = null;
                if (r is SkinnedMeshRenderer smr)
                {
                    smr.updateWhenOffscreen = true;
                    m = smr.sharedMesh;
                }
                else
                {
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null) m = mf.sharedMesh;
                }

                if (m == null || m.bounds.size.sqrMagnitude < 1e-8f)
                {
                    r.enabled = false;
                    continue;
                }

                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = true;
                r.gameObject.layer = 0;
                validMeshCount++;
            }

            if (validMeshCount == 0)
            {
                DestroyImmediate(proto);
                return null;
            }

            proto.SetActive(false);
            return proto;
        }

        private void InstantiateAndFitShowcaseModel(int idx, TechType techType, GameObject proto)
        {
            Transform anchor = _lockerShowcaseAnchors[idx];
            if (anchor == null || proto == null) return;

            if (_lockerShowcaseModels[idx] != null)
            {
                Destroy(_lockerShowcaseModels[idx]);
                _lockerShowcaseModels[idx] = null;
            }

            GameObject instance = Instantiate(proto, anchor, false);
            instance.name = $"ShowcaseItem_{techType}";
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;

            // 1. Measure raw unrotated visual bounds so flat chips/kits & elongated tools orient their broadest face toward the window (+Z)
            if (TryMeasureShowcaseBoundsInAnchor(instance, anchor, out Vector3 rawMin, out Vector3 rawMax))
            {
                Vector3 rawSize = rawMax - rawMin;
                Quaternion displayRot;
                if (rawSize.y < Mathf.Min(rawSize.x, rawSize.z) * 0.48f)
                {
                    // Flat wafer / chip / kit / ingot lying on XZ -> tilt upright toward window!
                    displayRot = Quaternion.Euler(-62f, -18f, 0f);
                }
                else if (rawSize.z > rawSize.x * 1.28f)
                {
                    // Elongated along Z (tools, torpedoes, salvage, seaglide) -> turn broadside across the 0.71m wide glass!
                    displayRot = Quaternion.Euler(-8f, 74f, 5f);
                }
                else
                {
                    // Upright canister / ore / flora -> crisp 3/4 Alterra display angle
                    displayRot = Quaternion.Euler(-10f, -22f, 0f);
                }
                instance.transform.localRotation = displayRot;
            }

            // 2. Uniformly scale to fill the 0.710m x 0.328m clear window generously while maintaining strict interior safety margins:
            //    Target showcase envelope: Width 0.55m (<= 0.71m window), Height 0.295m (<= 0.328m window), Depth 0.34m (<= 0.945m cubby)
            const float targetWidthX = 0.550f;
            const float targetHeightY = 0.295f;
            const float targetDepthZ = 0.340f;

            if (TryMeasureShowcaseBoundsInAnchor(instance, anchor, out Vector3 rotMin, out Vector3 rotMax))
            {
                Vector3 sz = rotMax - rotMin;
                float rx = sz.x > 0.002f ? (targetWidthX / sz.x) : 99f;
                float ry = sz.y > 0.002f ? (targetHeightY / sz.y) : 99f;
                float rz = sz.z > 0.002f ? (targetDepthZ / sz.z) : 99f;
                float uniformScale = Mathf.Clamp(Mathf.Min(rx, Mathf.Min(ry, rz)), 0.04f, 3.50f);
                instance.transform.localScale = Vector3.one * uniformScale;

                // 3. Re-measure scaled bounds in anchor space, center cleanly at (0, 0, 0), and hard-clamp away from glass/walls!
                if (TryMeasureShowcaseBoundsInAnchor(instance, anchor, out Vector3 scaledMin, out Vector3 scaledMax))
                {
                    Vector3 center = 0.5f * (scaledMin + scaledMax);
                    Vector3 pos = instance.transform.localPosition - center;

                    // Hard anti-clipping guard: inner door frame is at z = +0.312m, back wall at z = -0.685m,
                    // cubby side walls at x = +-0.439m, cubby floor/ceiling at y = +-0.280m.
                    float halfX = 0.5f * (scaledMax.x - scaledMin.x);
                    float halfY = 0.5f * (scaledMax.y - scaledMin.y);
                    float halfZ = 0.5f * (scaledMax.z - scaledMin.z);
                    if (halfZ > 0.22f || halfX > 0.36f || halfY > 0.23f)
                    {
                        float shrink = Mathf.Min(0.36f / Mathf.Max(halfX, 0.001f),
                                       Mathf.Min(0.23f / Mathf.Max(halfY, 0.001f), 0.22f / Mathf.Max(halfZ, 0.001f)));
                        instance.transform.localScale *= shrink;
                        if (TryMeasureShowcaseBoundsInAnchor(instance, anchor, out Vector3 cMin, out Vector3 cMax))
                        {
                            pos = -0.5f * (cMin + cMax);
                        }
                    }

                    instance.transform.localPosition = pos;
                }
            }

            instance.SetActive(true);
            _lockerShowcaseModels[idx] = instance;
            _lockerDisplayedTech[idx] = techType;

            Renderer[] newRenderers = instance.GetComponentsInChildren<Renderer>(true);
            SyncSubSkyApplierWithShowcases(newRenderers);
        }

        private static bool IsActiveWithinShowcaseSubtree(Transform leaf, Transform subtreeRoot)
        {
            Transform cur = leaf;
            while (cur != null && cur != subtreeRoot)
            {
                if (!cur.gameObject.activeSelf) return false;
                cur = cur.parent;
            }
            return true;
        }

        private static bool TryMeasureShowcaseBoundsInAnchor(
            GameObject modelRoot,
            Transform anchor,
            out Vector3 outMin,
            out Vector3 outMax)
        {
            outMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            outMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            if (modelRoot == null || anchor == null) return false;

            bool found = false;
            Matrix4x4 worldToAnchor = anchor.worldToLocalMatrix;
            Renderer[] renderers = modelRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;
                if (r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) continue;
                if (!IsActiveWithinShowcaseSubtree(r.transform, modelRoot.transform)) continue;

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
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                EncapsulateShowcasePoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                found = true;
            }
            return found;
        }

        private static void EncapsulateShowcasePoint(Vector3 p, ref Vector3 min, ref Vector3 max)
        {
            if (p.x < min.x) min.x = p.x;
            if (p.y < min.y) min.y = p.y;
            if (p.z < min.z) min.z = p.z;
            if (p.x > max.x) max.x = p.x;
            if (p.y > max.y) max.y = p.y;
            if (p.z > max.z) max.z = p.z;
        }

        private void SyncSubSkyApplierWithShowcases(Renderer[] addedRenderers)
        {
            try
            {
                AlfaSubRig rig = GetComponent<AlfaSubRig>();
                SkyApplier mainSky = (rig != null && rig.SkyApplier != null) ? rig.SkyApplier : GetComponent<SkyApplier>();
                if (mainSky == null) return;

                s_skyMergeBuffer.Clear();
                s_skySeenSet.Clear();

                if (mainSky.renderers != null)
                {
                    for (int i = 0; i < mainSky.renderers.Length; i++)
                    {
                        Renderer r = mainSky.renderers[i];
                        if (r != null && s_skySeenSet.Add(r))
                        {
                            s_skyMergeBuffer.Add(r);
                        }
                    }
                }

                if (addedRenderers != null)
                {
                    for (int i = 0; i < addedRenderers.Length; i++)
                    {
                        Renderer r = addedRenderers[i];
                        if (r != null && r.enabled && s_skySeenSet.Add(r))
                        {
                            s_skyMergeBuffer.Add(r);
                        }
                    }
                }

                mainSky.renderers = s_skyMergeBuffer.ToArray();
                mainSky.RefreshDirtySky();
                s_skyMergeBuffer.Clear();
                s_skySeenSet.Clear();
                _skyApplierPruneDirty = false;
                _skyApplierPruneTimer = 0f;
            }
            catch { }
        }

        private readonly List<TextMeshProUGUI> _warehouseDisplays = new List<TextMeshProUGUI>(2);
        private string _warehouseList = null;
        private float _stockRefreshTime, _scrollPixels, _listHeight;
        private float _lastDisplayScrollY = float.NaN;

        private void CreateWarehouseDisplays()
        {
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 pos = new Vector3(side * 2.54f, -1.36f, -10.034f);
                string id = "WarehouseInventory_" + (side < 0 ? "Port" : "Starboard");
                var label = AlfaWorldReadout.Create(transform, id, pos, Quaternion.identity,
                    new Vector2(0.96f, 1.60f), 47f);
                var clip = label.transform.parent.gameObject.AddComponent<RectMask2D>();
                clip.padding = new Vector4(18f, 20f, 18f, 20f);
                label.alignment = TextAlignmentOptions.TopLeft;
                label.enableWordWrapping = true;
                label.overflowMode = TextOverflowModes.Overflow;
                label.margin = new Vector4(32f, 22f, 32f, 22f);
                RectTransform rect = label.rectTransform;
                rect.anchorMin = new Vector2(0f, 1f);
                rect.anchorMax = Vector2.one;
                rect.pivot = new Vector2(0.5f, 1f);
                _warehouseDisplays.Add(label);
                SpawnLogisticsTrigger("Interact_" + id, pos - Vector3.forward * 0.017f,
                    new Vector3(0.96f, 1.60f, 0.03f),
                    () => AlfaLoc.Pick("Ship inventory", "本舰仓储", "Корабельный склад"), () => {
                        _uiOpenedNearChute = false;
                        OpenUnifiedLogisticsUI(false, false);
                    });
            }
        }

        private void UpdateWarehouseDisplays(float dt)
        {
            if (_warehouseDisplays.Count == 0 || Player.main == null ||
                (Player.main.transform.position - _warehouseDisplays[0].transform.position).sqrMagnitude > 324f)
                return;

            _stockRefreshTime -= dt;
            if (_stockRefreshTime <= 0f)
            {
                _stockRefreshTime = 1f;
                var rows = new List<string>();
                foreach (var pair in SearchShipInventory())
                    rows.Add(GetFriendlyItemName(pair.Key) + "  × " + pair.Value);
                rows.Sort(StringComparer.CurrentCulture);
                string text = rows.Count == 0 ? AlfaLoc.Pick("Storage empty", "仓储为空", "Склад пуст") : string.Join("\n", rows);
                if (text != _warehouseList)
                {
                    _warehouseList = text;
                    _scrollPixels = 0f;
                    _listHeight = _warehouseDisplays[0].GetPreferredValues(text, 896f, Mathf.Infinity).y + 48f;
                    foreach (var display in _warehouseDisplays)
                    {
                        display.text = text;
                        display.rectTransform.sizeDelta = new Vector2(0f, Mathf.Max(1600f, _listHeight));
                    }
                }
            }
            // Pause at each end so the final and first rows remain legible.
            float travel = Mathf.Max(0f, _listHeight - 1600f);
            _scrollPixels = travel > 0f ? Mathf.Repeat(_scrollPixels + dt * 49f, travel + 196f) : 0f;
            float y = Mathf.Clamp(_scrollPixels - 98f, 0f, travel);
            if (_lastDisplayScrollY == y) return;
            _lastDisplayScrollY = y;
            foreach (var display in _warehouseDisplays)
                display.rectTransform.anchoredPosition = new Vector2(0f, y);
        }

        private void CreateChuteAndTerminalInteractables()
        {
            // Remove legacy Interact_LogisticsTerminalAft if present (aft floor pedestal deleted in Iter 27!)
            Transform oldAftTrig = transform.Find("Interact_LogisticsTerminalAft");
            if (oldAftTrig != null)
            {
                Destroy(oldAftTrig.gameObject);
            }

            CreateWarehouseDisplays();

            // 1. Exterior Top Pressurized Logistics Chute Hatch (X=41.25m, Y=+4.45m)
            Vector3 topPos = NuclearPowerGridSystem.ShipToUnityLocal(41.25f, 4.45f, 0f);
            SpawnLogisticsTrigger("Interact_ExteriorChuteTopHatch", topPos, new Vector3(2.4f, 1.5f, 2.4f),
                () => AlfaLoc.Pick("Top Pressurized Logistics Hatch", "舰背加压物资传输舱口", "Верхний герметичный грузовой люк"),
                () => OpenUnifiedLogisticsUI(true, true));

            // 2. Exterior Bottom Pressurized Logistics Chute Hatch (X=41.25m, Y=-4.45m)
            Vector3 botPos = NuclearPowerGridSystem.ShipToUnityLocal(41.25f, -4.45f, 0f);
            SpawnLogisticsTrigger("Interact_ExteriorChuteBottomHatch", botPos, new Vector3(2.4f, 1.5f, 2.4f),
                () => AlfaLoc.Pick("Ventral Pressurized Logistics Hatch", "舰底加压物资传输舱口", "Нижний герметичный грузовой люк"),
                () => OpenUnifiedLogisticsUI(true, false));

            // 3. Forward Warehouse Smart Delivery Terminal (X_b=22.7m, Port -1.35m)
            SpawnLogisticsTrigger("Interact_LogisticsTerminalFwd",
                NuclearPowerGridSystem.ShipToUnityLocal(22.62f, -1.23f, -2.02f), new Vector3(0.55f, 0.42f, 0.08f),
                () => AlfaLoc.Pick("Smart Logistics Terminal (Fwd)", "全舰智能物流终端（前仓）", "Носовой терминал склада"),
                () =>
                {
                    _uiOpenedNearChute = false;
                    OpenUnifiedLogisticsUI(false, false);
                });

            // 4. Interior Pressurized Chute Airlock Station (X_b=40.55m — serves the entire aft warehouse!)
            AddChutePickup("Interact_LogisticsChuteInterior", -1.25f);
            AddChutePickup("Interact_LogisticsChuteUpper", 1.23f);
        }

        private void AddChutePickup(string name, float height)
        {
            SpawnLogisticsTrigger(name, NuclearPowerGridSystem.ShipToUnityLocal(40.65f, height, 0f),
                new Vector3(0.84f, 1.10f, 0.30f),
                () => AlfaLoc.Pick("Open glass cargo hatch", "打开玻璃取物门", "Открыть стеклянный грузовой люк"),
                () => OpenChutePickup(height > 0f));
        }

        private void OpenChutePickup(bool upper)
        {
            OpenUnifiedLogisticsUI(false, false);
            // The clicked hatch defines the deck even when the motor or camera
            // is still settling. Give the player immediate physical access.
            _uiOpenedNearChute = true;
            _uiOpenedAtUpperChute = upper;
            _chuteShowcaseLocked = false;
            if (upper) _chuteUpperOpen01 = 1f;
            else _chuteLowerOpen01 = 1f;
            ApplyChuteClamshellTransforms();
        }

        private void SpawnLogisticsTrigger(string goName, Vector3 localPos, Vector3 size, Func<string> dynamicLabel, Action onClick)
        {
            if (transform.Find(goName) != null) return;
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            var col = go.AddComponent<BoxCollider>();
            col.size = size;
            NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
            var target = go.AddComponent<AlfaActionHandTarget>();
            target.dynamicHoverText = dynamicLabel;
            target.onClickAction = onClick;
        }

        private void CreateChuteCapsuleVisual()
        {
            if (chuteCapsuleVisual != null) return;

            var rig = GetComponent<AlfaSubRig>();
            Transform sculptedCapsule = (rig != null
                ? (rig.FindNode("Pivot_Logistics_Chute_Capsule")
                   ?? rig.FindNode("Logistics_Chute_Capsule")
                   ?? rig.FindNode("Chute_Cargo_Capsule")
                   ?? rig.FindNode("LogisticsChute_TransferCapsule"))
                : null)
                ?? NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Logistics_Chute_Capsule")
                ?? NuclearPowerGridSystem.FindDeepChild(transform, "Logistics_Chute_Capsule")
                ?? NuclearPowerGridSystem.FindDeepChild(transform, "Chute_Cargo_Capsule")
                ?? NuclearPowerGridSystem.FindDeepChild(transform, "LogisticsChute_TransferCapsule");

            if (sculptedCapsule != null)
            {
                chuteCapsuleVisual = sculptedCapsule;
                return;
            }

            // A missing cargo asset leaves the transparent tube empty.
        }

        /// <summary>
        /// Builds a crisp multi-piece Alterra Smart Cargo Pod (`KukaHeldCargoVisual`, ~0.23m x 0.18m x 0.26m,
        /// ZERO colliders!) that appears inside the source compartment, gets clamped by the KUKA parallel jaws,
        /// rides smoothly to the destination locker or central glass chute, and gets placed onto the shelf!
        /// </summary>
        private void CreateHeldCargoPodVisual()
        {
            if (_cargoPodVisual != null) return;

            Transform existing = transform.Find("KukaHeldCargoVisual");
            if (existing != null && existing.GetComponent<ProceduralCargoPod>() == null)
            {
                // Authored pods retain their imported shared materials.
                _cargoPodVisual = existing;
                existing.gameObject.SetActive(false);
                return;
            }

            GameObject root = existing != null ? existing.gameObject : new GameObject("KukaHeldCargoVisual");
            if (existing == null)
            {
                root.transform.SetParent(transform, false);
                root.AddComponent<ProceduralCargoPod>();
            }

            Material OwnMaterial(Color color, Color? glow = null, float strength = 0f)
            {
                Material material = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, color, false, glow, strength);
                _ownedCargoMaterials.Add(material);
                return material;
            }
            Material matDark = OwnMaterial(new Color(0.16f, 0.19f, 0.23f));
            Material matWhite = OwnMaterial(new Color(0.92f, 0.95f, 0.98f));
            Material matOrange = OwnMaterial(new Color(0.94f, 0.43f, 0.08f));
            Material matCyan = OwnMaterial(new Color(0.08f, 0.88f, 1.00f), new Color(0.06f, 0.90f, 1.00f), 1.55f);

            void AddPart(string partName, Vector3 localPos, Vector3 scale, Material mat)
            {
                Transform part = root.transform.Find(partName);
                if (part == null)
                {
                    part = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
                    part.name = partName;
                    part.SetParent(root.transform, false);
                    part.localPosition = localPos;
                    part.localScale = scale;
                    var collider = part.GetComponent<Collider>();
                    if (collider != null) Destroy(collider);
                }
                // Cloned renderers initially reference the source ship's materials.
                // Rebind them to this ship's four allocations before displaying it.
                part.GetComponent<Renderer>().sharedMaterial = mat;
            }

            // Sleek layered Alterra modular cargo pod sized cleanly for 0.236m jaw clamp & 0.57m cubby aperture
            AddPart("Pod_CoreBody", Vector3.zero, new Vector3(0.220f, 0.165f, 0.250f), matDark);
            AddPart("Pod_TopShell", new Vector3(0f, 0.068f, 0f), new Vector3(0.205f, 0.038f, 0.232f), matWhite);
            AddPart("Pod_BotSkid", new Vector3(0f, -0.072f, 0f), new Vector3(0.205f, 0.028f, 0.232f), matWhite);
            AddPart("Pod_CyanTelemetryBand", Vector3.zero, new Vector3(0.228f, 0.022f, 0.190f), matCyan);
            AddPart("Pod_OrangeLatch_Fwd", new Vector3(0f, 0.032f, 0.118f), new Vector3(0.160f, 0.024f, 0.024f), matOrange);
            AddPart("Pod_OrangeLatch_Aft", new Vector3(0f, 0.032f, -0.118f), new Vector3(0.160f, 0.024f, 0.024f), matOrange);

            _cargoPodVisual = root.transform;
            _cargoPodVisual.gameObject.SetActive(false);
            _cargoActiveInScene = false;
            _cargoAttachedToArm = false;
        }

        // =====================================================================
        // EXACT 2-LINK ANALYTICAL IK + HORIZONTAL WRIST COMPENSATION
        // =====================================================================

        /// <summary>
        /// Solves exact 2-link analytical inverse kinematics from the nearest ceiling carriage to `targetSubLocal`
        /// (in submarine local coordinates), keeping the Wrist + Parallel Gripper 100.0% horizontal (`pitch_sum == 0 deg`)
        /// so the gripper enters every locker shelf and the glass chute with 0.0mm top/bottom collision!
        /// </summary>
        public bool SolveArmIK(
            Vector3 targetSubLocal,
            out float turretYawDeg,
            out float shoulderPitchDeg,
            out float elbowPitchDeg,
            out float wristPitchDeg)
        {
            float shipX = 30f - targetSubLocal.z;
            bool useAft = (shipX > 31.6f) && aftArmPivot != null;
            Transform carriage = useAft ? aftArmPivot : (fwdArmPivot != null ? fwdArmPivot : aftArmPivot);
            float carriageZ = carriage != null ? carriage.localPosition.z : Mathf.Clamp(targetSubLocal.z, RailMinZ, RailMaxZ);
            return SolveArmIKFromCarriageZ(carriageZ, targetSubLocal, out turretYawDeg, out shoulderPitchDeg, out elbowPitchDeg, out wristPitchDeg);
        }

        public static bool SolveArmIKFromCarriageZ(
            float carriageZ,
            Vector3 targetSubLocal,
            out float turretYawDeg,
            out float shoulderPitchDeg,
            out float elbowPitchDeg,
            out float wristPitchDeg)
        {
            float dx = targetSubLocal.x;
            float dz = targetSubLocal.z - carriageZ;
            float rTip = Mathf.Sqrt(dx * dx + dz * dz);
            turretYawDeg = rTip > 0.0005f ? Mathf.Atan2(dx, dz) * Mathf.Rad2Deg : 0f;

            // Horizontal wrist places the Wrist pitch joint at radial distance (rTip - ArmWristToTip) at exact target Y
            float rWrist = Mathf.Max(0.18f, rTip - ArmWristToTip);
            float dropY = ArmShoulderSubY - targetSubLocal.y;
            float rawDist = Mathf.Sqrt(rWrist * rWrist + dropY * dropY);
            float minReach = Mathf.Abs(ArmLinkL1 - ArmLinkL2) + 0.02f;
            float maxReach = (ArmLinkL1 + ArmLinkL2) - 0.02f;
            bool exactReach = rawDist >= minReach && rawDist <= maxReach;
            float dist = Mathf.Clamp(rawDist, minReach, maxReach);

            float alpha = Mathf.Atan2(dropY, rWrist);
            float cosBeta = Mathf.Clamp(
                (ArmLinkL1 * ArmLinkL1 + dist * dist - ArmLinkL2 * ArmLinkL2) / (2f * ArmLinkL1 * dist),
                -1f, 1f);
            float beta = Mathf.Acos(cosBeta);

            // Elbow-Low / Aisle-Safe branch: keeps Elbow cleanly at Y in [-1.62m..-1.38m], >= +305mm below ceiling & >= +325mm above floor!
            float theta1 = alpha + beta;
            float rElbow = ArmLinkL1 * Mathf.Cos(theta1);
            float dropElbow = ArmLinkL1 * Mathf.Sin(theta1);
            float theta2 = Mathf.Atan2(dropY - dropElbow, rWrist - rElbow);

            shoulderPitchDeg = theta1 * Mathf.Rad2Deg;
            elbowPitchDeg = (theta2 - theta1) * Mathf.Rad2Deg;
            wristPitchDeg = (-theta2) * Mathf.Rad2Deg; // Guarantees shoulderPitch + elbowPitch + wristPitch == 0.0 deg (horizontal)!
            return exactReach;
        }

        private static ArmPoseAngles SolveArmPoseForTarget(float carriageZ, Vector3 targetSubLocal, float jawGap)
        {
            SolveArmIKFromCarriageZ(
                carriageZ, targetSubLocal,
                out float yaw, out float sh, out float el, out float wr);
            return new ArmPoseAngles
            {
                yawDeg = yaw,
                shoulderDeg = sh,
                elbowDeg = el,
                wristDeg = wr,
                jawHalfGap = jawGap
            };
        }

        private static ArmPoseAngles MovePoseTowards(ArmPoseAngles current, ArmPoseAngles target, float degStep, float jawStep)
        {
            return new ArmPoseAngles
            {
                yawDeg = Mathf.MoveTowardsAngle(current.yawDeg, target.yawDeg, degStep * 1.15f),
                shoulderDeg = Mathf.MoveTowardsAngle(current.shoulderDeg, target.shoulderDeg, degStep),
                elbowDeg = Mathf.MoveTowardsAngle(current.elbowDeg, target.elbowDeg, degStep * 1.15f),
                wristDeg = Mathf.MoveTowardsAngle(current.wristDeg, target.wristDeg, degStep * 1.15f),
                liftMeters = Mathf.MoveTowards(current.liftMeters, target.liftMeters, degStep / 120f),
                jawHalfGap = Mathf.MoveTowards(current.jawHalfGap, target.jawHalfGap, jawStep)
            };
        }

        private void ApplyArmPoseImmediate(bool isAft, ArmPoseAngles pose)
        {
            if (isAft) _aftCurrentPose = pose;
            else _fwdCurrentPose = pose;

            Transform turret = isAft ? aftArmTurret : fwdArmTurret;
            Transform shoulder = isAft ? aftArmShoulder : fwdArmShoulder;
            Transform elbow = isAft ? aftArmElbow : fwdArmElbow;
            Transform wrist = isAft ? aftArmWrist : fwdArmWrist;
            Transform jawL = isAft ? aftArmGripperL : fwdArmGripperL;
            Transform jawR = isAft ? aftArmGripperR : fwdArmGripperR;
            Quaternion turretBase = isAft ? _aftTurretHomeLocalRot : _fwdTurretHomeLocalRot;

            if (turret != null)
            {
                Vector3 mount = turret.localPosition;
                mount.y = DeployedTurretLocalY + pose.liftMeters;
                turret.localPosition = mount;
                turret.localRotation = turretBase * Quaternion.Euler(0f, pose.yawDeg, 0f);
            }
            if (shoulder != null)
                shoulder.localRotation = Quaternion.Euler(pose.shoulderDeg, 0f, 0f);
            if (elbow != null)
                elbow.localRotation = Quaternion.Euler(pose.elbowDeg, 0f, 0f);
            if (wrist != null)
                wrist.localRotation = Quaternion.Euler(pose.wristDeg, 0f, 0f);
            if (jawL != null)
            {
                Vector3 lp = jawL.localPosition;
                lp.x = -pose.jawHalfGap;
                jawL.localPosition = lp;
            }
            if (jawR != null)
            {
                Vector3 rp = jawR.localPosition;
                rp.x = pose.jawHalfGap;
                jawR.localPosition = rp;
            }
        }

        private Vector3 EvaluateGripperTipSubLocal(bool isAft, out Quaternion tipSubRot)
        {
            Transform carriage = isAft ? aftArmPivot : fwdArmPivot;
            ArmPoseAngles p = isAft ? _aftCurrentPose : _fwdCurrentPose;
            float cz = carriage != null ? carriage.localPosition.z : (isAft ? -4.80f : 2.80f);

            float yawRad = p.yawDeg * Mathf.Deg2Rad;
            float t1 = p.shoulderDeg * Mathf.Deg2Rad;
            float t2 = (p.shoulderDeg + p.elbowDeg) * Mathf.Deg2Rad;
            float t3 = (p.shoulderDeg + p.elbowDeg + p.wristDeg) * Mathf.Deg2Rad;

            float rTip = ArmLinkL1 * Mathf.Cos(t1) + ArmLinkL2 * Mathf.Cos(t2) + ArmWristToTip * Mathf.Cos(t3);
            float dropTip = ArmLinkL1 * Mathf.Sin(t1) + ArmLinkL2 * Mathf.Sin(t2) + ArmWristToTip * Mathf.Sin(t3);

            tipSubRot = Quaternion.Euler(t3 * Mathf.Rad2Deg, p.yawDeg, 0f);
            return new Vector3(
                rTip * Mathf.Sin(yawRad),
                ArmShoulderSubY + p.liftMeters - dropTip,
                cz + rTip * Mathf.Cos(yawRad));
        }

        private void UpdateCargoPodTransform(bool activeArmIsAft)
        {
            if (_cargoPodVisual == null) return;
            if (!_cargoActiveInScene)
            {
                if (_cargoPodVisual.gameObject.activeSelf)
                    _cargoPodVisual.gameObject.SetActive(false);
                return;
            }

            if (!_cargoPodVisual.gameObject.activeSelf)
                _cargoPodVisual.gameObject.SetActive(true);

            if (_cargoAttachedToArm)
            {
                Vector3 tipPos = EvaluateGripperTipSubLocal(activeArmIsAft, out Quaternion tipRot);
                _cargoPodVisual.localPosition = tipPos;
                _cargoPodVisual.localRotation = tipRot;
            }
            else
            {
                _cargoPodVisual.localPosition = _cargoShelfSubPos;
                _cargoPodVisual.localRotation = _cargoShelfSubRot;
            }
        }

        // =====================================================================
        // SHIP-WIDE SMART INVENTORY & LOGISTICS OPERATIONS
        // =====================================================================

        /// <summary>
        /// [A4-05 / B4-07] Collects ONLY ship storage containers strictly inside _lockerStorageRoot
        /// (the 30 built-in Alterra lockers) and _sub.InteriorController.InteriorConstructablesRoot
        /// (player-built interior lockers), NEVER scanning across the entire submarine root!
        /// </summary>
        public List<StorageContainer> GetAllShipStorages()
        {
            var containers = new List<StorageContainer>(BuiltInLockerCount + 8);
            if (_lockerStorageRoot == null)
            {
                _lockerStorageRoot = transform.Find("Alfa_30_AlterraLockers");
            }

            if (_lockerStorageRoot != null)
            {
                _scratchStorages.Clear();
                _lockerStorageRoot.GetComponentsInChildren(true, _scratchStorages);
                for (int i = 0; i < _scratchStorages.Count; i++)
                {
                    StorageContainer sc = _scratchStorages[i];
                    if (sc != null && !containers.Contains(sc))
                    {
                        containers.Add(sc);
                    }
                }
                _scratchStorages.Clear();
            }
            else
            {
                for (int i = 0; i < BuiltInLockers.Count; i++)
                {
                    StorageContainer sc = BuiltInLockers[i];
                    if (sc != null && !containers.Contains(sc))
                    {
                        containers.Add(sc);
                    }
                }
            }

            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            Transform constructablesRoot = (_sub != null && _sub.InteriorController != null)
                ? _sub.InteriorController.InteriorConstructablesRoot
                : transform.Find("InteriorConstructables");

            if (constructablesRoot != null)
            {
                _scratchStorages.Clear();
                constructablesRoot.GetComponentsInChildren(true, _scratchStorages);
                for (int i = 0; i < _scratchStorages.Count; i++)
                {
                    StorageContainer sc = _scratchStorages[i];
                    if (sc != null && !containers.Contains(sc))
                    {
                        containers.Add(sc);
                    }
                }
                _scratchStorages.Clear();
            }

            return containers;
        }

        /// <summary>
        /// [A4-05] Directly sets the search filter on the Logistics Modal's own _searchInputField
        /// without touching any WorldSpace SubNameInput on the submarine!
        /// </summary>
        public void SetSearchQuery(string query)
        {
            _searchFilter = query ?? string.Empty;
            if (_searchInputField != null)
            {
                _suppressSearchCallback = true;
                try
                {
                    _searchInputField.SetTextWithoutNotify(_searchFilter);
                }
                catch
                {
                    _searchInputField.text = _searchFilter;
                }
                finally
                {
                    _suppressSearchCallback = false;
                }
            }
            RefreshLogisticsModalUi(rebuildItems: true);
        }

        public int GetTotalStoredItemCount()
        {
            int total = 0;
            var all = GetAllShipStorages();
            for (int i = 0; i < all.Count; i++)
            {
                var sc = all[i];
                if (sc != null && sc.container != null)
                {
                    total += sc.container.count;
                }
            }
            return total;
        }

        public Dictionary<TechType, int> SearchShipInventory(string query = "")
        {
            var totals = new Dictionary<TechType, int>();
            var all = GetAllShipStorages();
            string q = string.IsNullOrEmpty(query) ? string.Empty : query.Trim().ToLowerInvariant();

            for (int i = 0; i < all.Count; i++)
            {
                var sc = all[i];
                if (sc == null || sc.container == null) continue;
                var types = sc.container.GetItemTypes();
                for (int t = 0; t < types.Count; t++)
                {
                    TechType tt = types[t];
                    if (q.Length > 0)
                    {
                        bool matchRaw = tt.ToString().ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) >= 0;
                        bool matchLoc = !matchRaw && GetFriendlyItemName(tt).ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) >= 0;
                        if (!matchRaw && !matchLoc) continue;
                    }
                    int cnt = sc.container.GetCount(tt);
                    if (cnt <= 0) continue;
                    totals.TryGetValue(tt, out int existing);
                    totals[tt] = existing + cnt;
                }
            }
            return totals;
        }

        public bool DepositItem(Pickupable pickupable, bool animateArm = true)
        {
            if (pickupable == null) return false;
            if (!_initialized) Initialize();

            TechType tt = pickupable.GetTechType();
            int targetIdx = GetPreferredLockerIndex(tt);

            for (int attempt = 0; attempt < BuiltInLockers.Count; attempt++)
            {
                int idx = (targetIdx + attempt) % BuiltInLockers.Count;
                var sc = BuiltInLockers[idx];
                if (sc == null || sc.container == null) continue;
                if (sc.container.HasRoomFor(pickupable))
                {
                    InventoryItem added = sc.container.AddItem(pickupable);
                    if (added != null)
                    {
                        if (animateArm)
                        {
                            int tier = PickTierForTechType(tt);
                            bool fromChute = _uiOpen && (_uiOpenedFromExterior || _uiOpenedNearChute);
                            QueueArmJob(new ArmJob
                            {
                                sourceShipX = fromChute ? 40.68f : 22.70f,
                                sourceSide = fromChute ? 0f : -1f,
                                sourceCol = -1,
                                sourceTier = tier,
                                destShipX = _lockerShipX[idx],
                                destSide = _lockerSide[idx],
                                destCol = idx,
                                destTier = tier,
                                description = $"Deposit {tt} -> Bay #{idx + 1:00} Tier {tier}"
                            });
                        }
                        return true;
                    }
                }
            }
            return false;
        }

        public int DepositAllFromPlayerInventory()
        {
            if (Inventory.main == null || Inventory.main.container == null) return 0;
            var playerContainer = Inventory.main.container;
            var toMove = new List<InventoryItem>();
            foreach (TechType tt in playerContainer.GetItemTypes())
            {
                var items = playerContainer.GetItems(tt);
                if (items == null) continue;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null && items[i].item != null)
                        toMove.Add(items[i]);
                }
            }

            int moved = 0;
            for (int i = 0; i < toMove.Count; i++)
            {
                var item = toMove[i];
                if (item.item == null) continue;
                if (playerContainer.RemoveItem(item.item))
                {
                    if (DepositItem(item.item, moved < 4))
                    {
                        moved++;
                    }
                    else
                    {
                        playerContainer.AddItem(item.item);
                    }
                }
            }

            _statusBanner = moved > 0
                ? $"Deposited {moved} item(s) via Articulated KUKA Logistics Network."
                : "No items deposited.";
            return moved;
        }

        public int RetrieveItemToPlayer(TechType techType, int count = 1, bool viaExteriorChute = false, bool topHatch = true)
        {
            if (Inventory.main == null || Inventory.main.container == null || count <= 0) return 0;
            var all = GetAllShipStorages();
            int retrieved = 0;

            for (int i = 0; i < all.Count && retrieved < count; i++)
            {
                var sc = all[i];
                if (sc == null || sc.container == null) continue;
                var items = sc.container.GetItems(techType);
                if (items == null || items.Count == 0) continue;

                var snapshot = new List<InventoryItem>(items);
                for (int k = 0; k < snapshot.Count && retrieved < count; k++)
                {
                    var invItem = snapshot[k];
                    if (invItem == null || invItem.item == null) continue;
                    if (!Inventory.main.HasRoomFor(invItem.item)) break;

                    if (sc.container.RemoveItem(invItem.item))
                    {
                        if (Inventory.main.container.AddItem(invItem.item) != null)
                        {
                            retrieved++;
                            int lockerIdx = BuiltInLockers.IndexOf(sc);
                            float srcX = lockerIdx >= 0 ? _lockerShipX[lockerIdx] : 30f;
                            float srcSide = lockerIdx >= 0 ? _lockerSide[lockerIdx] : 0f;
                            int tier = PickTierForTechType(techType);
                            bool handoffToChute = viaExteriorChute || _uiOpenedNearChute;
                            QueueArmJob(new ArmJob
                            {
                                sourceShipX = srcX,
                                sourceSide = srcSide,
                                sourceCol = lockerIdx,
                                sourceTier = tier,
                                destShipX = handoffToChute ? 40.68f : 22.70f,
                                destSide = handoffToChute ? 0f : -1f,
                                destCol = -1,
                                destTier = 1,
                                description = $"Retrieve {techType}",
                                deliverToChute = handoffToChute,
                                chuteTopHatch = topHatch
                            });
                            if (viaExteriorChute)
                            {
                                CompletedChuteDeliveries++;
                                StartChuteDeliveryCycle(topHatch);
                            }
                        }
                        else
                        {
                            sc.container.AddItem(invItem.item);
                            break;
                        }
                    }
                }
            }

            _statusBanner = retrieved > 0
                ? $"Retrieved {retrieved}x {techType}" + (viaExteriorChute ? (topHatch ? " via Top Pressurized Hatch" : " via Bottom Pressurized Hatch") : " via KUKA Robotic Arm")
                : $"Could not retrieve {techType} (inventory full or not in stock).";
            return retrieved;
        }

        public int AutoSortAllLockers()
        {
            if (!_initialized) Initialize();
            int moved = 0;

            var homeBayByTech = new Dictionary<TechType, int>();
            for (int i = 0; i < BuiltInLockers.Count; i++)
            {
                var sc = BuiltInLockers[i];
                if (sc == null || sc.container == null) continue;
                var types = sc.container.GetItemTypes();
                for (int t = 0; t < types.Count; t++)
                {
                    TechType tt = types[t];
                    if (!homeBayByTech.ContainsKey(tt))
                    {
                        homeBayByTech[tt] = i;
                    }
                }
            }

            for (int i = 0; i < BuiltInLockers.Count; i++)
            {
                var srcLocker = BuiltInLockers[i];
                if (srcLocker == null || srcLocker.container == null) continue;

                var types = new List<TechType>(srcLocker.container.GetItemTypes());
                for (int t = 0; t < types.Count; t++)
                {
                    TechType tt = types[t];
                    if (!homeBayByTech.TryGetValue(tt, out int dstIdx)) continue;
                    if (dstIdx == i) continue;

                    var dstLocker = BuiltInLockers[dstIdx];
                    if (dstLocker == null || dstLocker.container == null || dstLocker == srcLocker) continue;

                    var items = srcLocker.container.GetItems(tt);
                    if (items == null) continue;
                    var snapshot = new List<InventoryItem>(items);
                    for (int k = 0; k < snapshot.Count; k++)
                    {
                        var item = snapshot[k];
                        if (item == null || item.item == null) continue;
                        if (!dstLocker.container.HasRoomFor(item.item)) break;

                        if (srcLocker.container.RemoveItem(item.item))
                        {
                            if (dstLocker.container.AddItem(item.item) != null)
                            {
                                moved++;
                                if (moved <= 6)
                                {
                                    int tier = PickTierForTechType(tt);
                                    QueueArmJob(new ArmJob
                                    {
                                        sourceShipX = _lockerShipX[i],
                                        sourceSide = _lockerSide[i],
                                        sourceCol = i,
                                        sourceTier = tier,
                                        destShipX = _lockerShipX[dstIdx],
                                        destSide = _lockerSide[dstIdx],
                                        destCol = dstIdx,
                                        destTier = tier,
                                        description = $"Auto-Sort {tt}: Bay #{i + 1:00} -> Bay #{dstIdx + 1:00}"
                                    });
                                }
                            }
                            else
                            {
                                srcLocker.container.AddItem(item.item);
                            }
                        }
                    }
                }
            }

            // Always dispatch a live KUKA single-door articulated cargo sweep if queue is empty
            if (_armJobQueue.Count == 0 && !_hasActiveJob)
            {
                DispatchLiveDemoTransfer();
            }

            LastAutoSortMovedCount = moved;
            _statusBanner = $"KUKA Auto-Sort complete: consolidated {moved} item(s) across 30 bays.";
            return moved;
        }

        /// <summary>
        /// Dispatches a full articulated KUKA door-open -> horizontal shelf pickup -> rail transfer -> shelf deposit cycle!
        /// </summary>
        public void DispatchLiveDemoTransfer(int srcCol = 6, int srcTier = 1, int dstCol = 23, int dstTier = 2)
        {
            if (!_initialized) Initialize();
            int sCol = Mathf.Clamp(srcCol, 0, BuiltInLockerCount - 1);
            int dCol = Mathf.Clamp(dstCol, 0, BuiltInLockerCount - 1);
            if (dCol == sCol) dCol = (sCol + 15) % BuiltInLockerCount;

            QueueArmJob(new ArmJob
            {
                sourceShipX = _lockerShipX[sCol],
                sourceSide = _lockerSide[sCol],
                sourceCol = sCol,
                sourceTier = Mathf.Clamp(srcTier, 0, TiersPerLocker - 1),
                destShipX = _lockerShipX[dCol],
                destSide = _lockerSide[dCol],
                destCol = dCol,
                destTier = Mathf.Clamp(dstTier, 0, TiersPerLocker - 1),
                description = $"KUKA Articulated Bay #{sCol + 1:00} -> Bay #{dCol + 1:00} Transfer"
            });
            _statusBanner = $"Dispatched KUKA Arm: Bay #{sCol + 1:00} (Tier {srcTier}) -> Bay #{dCol + 1:00} (Tier {dstTier})";
        }

        public Coroutine SpawnItemIntoLockerAsync(TechType techType, int lockerIndex = 0, Action<bool> onComplete = null)
        {
            return StartCoroutine(SpawnItemIntoLockerRoutine(techType, lockerIndex, onComplete));
        }

        private IEnumerator SpawnItemIntoLockerRoutine(TechType techType, int lockerIndex, Action<bool> onComplete)
        {
            if (!_initialized) Initialize();
            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(techType, false);
            yield return task;
            GameObject prefab = task != null ? task.GetResult() : null;
            if (prefab == null)
            {
                onComplete?.Invoke(false);
                yield break;
            }

            GameObject obj = Instantiate(prefab);
            var pickup = obj.GetComponent<Pickupable>();
            if (pickup == null)
            {
                Destroy(obj);
                onComplete?.Invoke(false);
                yield break;
            }

            pickup.Initialize();
            int idx = Mathf.Clamp(lockerIndex, 0, BuiltInLockers.Count - 1);
            var sc = BuiltInLockers[idx];
            bool ok = sc != null && sc.container != null && sc.container.AddItem(pickup) != null;
            if (!ok) Destroy(obj);
            onComplete?.Invoke(ok);
        }

        public void QueueArmJob(ArmJob job)
        {
            if (!_initialized) Initialize();
            if (job.sourceCol < 0 && Mathf.Abs(job.sourceSide) > 0.25f && job.sourceShipX >= 23.2f && job.sourceShipX <= 40.1f)
            {
                job.sourceCol = FindClosestLockerColumn(job.sourceShipX, job.sourceSide);
            }
            if (job.destCol < 0 && !job.deliverToChute && Mathf.Abs(job.destSide) > 0.25f && job.destShipX >= 23.2f && job.destShipX <= 40.1f)
            {
                job.destCol = FindClosestLockerColumn(job.destShipX, job.destSide);
            }
            job.sourceTier = Mathf.Clamp(job.sourceTier, 0, TiersPerLocker - 1);
            job.destTier = Mathf.Clamp(job.destTier, 0, TiersPerLocker - 1);
            _armJobQueue.Enqueue(job);
        }

        public void StartChuteDeliveryCycle(bool topHatch)
        {
            _chuteTargetTop = topHatch;
            CurrentChuteState = ChuteCycleState.LoadingFromArm;
            _chuteCycleTimer = 0f;
        }

        public void OpenUnifiedLogisticsUI(bool fromExterior, bool topHatch)
        {
            if (!_initialized) Initialize();

            // [SCEN-26] Cancel active Habitat Builder placement before unlocking cursor / opening modal UI
            try
            {
                if (Builder.isPlacing)
                {
                    Builder.End();
                }
            }
            catch { }

            _uiOpen = true;
            _uiOpenedFromExterior = fromExterior;
            _uiOpenedFromTopHatch = topHatch;
            if (!fromExterior && Player.main != null)
            {
                Vector3 pLocal = transform.InverseTransformPoint(Player.main.transform.position);
                _uiOpenedNearChute = pLocal.z < -8f;
                _uiOpenedAtUpperChute = pLocal.y > 0.1f;
            }
            if (fromExterior)
            {
                StartChuteDeliveryCycle(topHatch);
            }

            if (AlfaSubController.SuppressHudForScreenshots)
            {
                return;
            }

            EnsureLogisticsUguiModal();
            if (_logisticsModalCanvasGo != null)
            {
                _logisticsModalCanvasGo.transform.SetAsFirstSibling();
                _logisticsModalCanvasGo.SetActive(true);
            }
            RefreshLogisticsModalUi(rebuildItems: true);

            if (MainCameraControl.main != null && MainCameraControl.main.enabled)
            {
                _pausedMainCamCtrl = true;
                MainCameraControl.main.enabled = false;
            }
            UWE.Utils.lockCursor = false;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        public void CloseUnifiedLogisticsUI()
        {
            if (!_uiOpen) return;
            _uiOpen = false;

            if (_logisticsModalCanvasGo != null && _logisticsModalCanvasGo.activeSelf)
            {
                _logisticsModalCanvasGo.SetActive(false);
            }
            if (_pausedMainCamCtrl)
            {
                _pausedMainCamCtrl = false;
                try
                {
                    if (MainCameraControl.main != null)
                    {
                        MainCameraControl.main.enabled = true;
                    }
                }
                catch { }
            }

            if (gameObject != null && gameObject.scene.isLoaded)
            {
                try
                {
                    Player player = Player.main;
                    PDA pda = player != null ? player.GetPDA() : null;
                    bool pdaOpen = pda != null && pda.isOpen;
                    if (!pdaOpen)
                    {
                        UWE.Utils.lockCursor = true;
                    }
                }
                catch
                {
                    // Guard against Player.main.GetPDA() throwing during scene teardown / quit-to-menu!
                }
            }
        }

        private void OnDisable()
        {
            CloseUnifiedLogisticsUI();
        }

        private void OnDestroy()
        {
            foreach (Material material in _ownedCargoMaterials)
                if (material != null) Destroy(material);
            _ownedCargoMaterials.Clear();
            CloseUnifiedLogisticsUI();
            if (_logisticsModalCanvasGo != null)
            {
                Destroy(_logisticsModalCanvasGo);
                _logisticsModalCanvasGo = null;
            }
            for (int i = 0; i < BuiltInLockerCount; i++)
            {
                if (_lockerShowcaseModels[i] != null)
                {
                    Destroy(_lockerShowcaseModels[i]);
                    _lockerShowcaseModels[i] = null;
                }
                _lockerDisplayedTech[i] = TechType.None;
                _lockerBoundContainers[i] = null;
            }
        }

        // =====================================================================
        // DETERMINISTIC SHOWCASE POSE & 8-STAGE LIVE KUKA CHOREOGRAPHY
        // =====================================================================

        /// <summary>
        /// Deterministic Showcase & QA Hook (for FEAT-09 & Shots 41-48, 95):
        /// Slides the nearest KUKA carriage strictly parallel (`Quaternion.identity`) to `lockerCol`, opens ONLY
        /// `(lockerCol, tier)` to 1.0 (all other 89 doors strictly closed at 0.0!), solves exact 2-link analytical IK
        /// so the articulated Shoulder, Elbow, and Horizontal Wrist reach cleanly inside the open shelf clamping a
        /// glowing Alterra Cargo Pod with 0.0mm clipping, while folding the idle KUKA arm neatly at its home station!
        /// </summary>
        public void SetShowcaseSingleDoorPickupPose(int lockerCol, int tier)
        {
            if (!_initialized) Initialize();

            int col = Mathf.Clamp(lockerCol, 0, BuiltInLockerCount - 1);
            int t = Mathf.Clamp(tier, 0, TiersPerLocker - 1);
            _showcasePoseLocked = true;
            _showcaseCol = col;
            _showcaseTier = t;
            _activeDoorCol = col;
            _activeDoorTier = t;
            LastServicedLockerCol = col;
            LastServicedTier = t;

            // Close all 89 other doors strictly to 0.0, open ONLY (col, t) to 1.0!
            for (int c = 0; c < BuiltInLockerCount; c++)
            {
                for (int tr = 0; tr < TiersPerLocker; tr++)
                {
                    _lockerDoorOpen01[c, tr] = (c == col && tr == t) ? 1f : 0f;
                }
            }
            ApplyAllLockerDoorTransforms();

            float shipX = _lockerShipX[col];
            float side = _lockerSide[col];
            float lockerZ = 30f - shipX;
            float carriageZ = Mathf.Clamp(lockerZ, RailMinZ, RailMaxZ);

            bool useAft = shipX > 31.6f && aftArmPivot != null;
            Transform activeCarriage = useAft ? aftArmPivot : (fwdArmPivot != null ? fwdArmPivot : aftArmPivot);
            bool activeIsAft = (activeCarriage == aftArmPivot);
            Transform idleCarriage = activeIsAft ? fwdArmPivot : aftArmPivot;

            if (activeCarriage != null)
            {
                Vector3 homePos = activeIsAft ? _aftHomeLocalPos : _fwdHomeLocalPos;
                activeCarriage.localPosition = new Vector3(homePos.x, homePos.y, carriageZ);
                activeCarriage.localRotation = Quaternion.identity;
            }
            if (idleCarriage != null)
            {
                Vector3 idleHome = activeIsAft ? _fwdHomeLocalPos : _aftHomeLocalPos;
                idleCarriage.localPosition = idleHome;
                idleCarriage.localRotation = Quaternion.identity;
            }

            Vector3 graspTarget = new Vector3(side * LockerGraspAbsX, TierCenterY[t], lockerZ);
            ArmPoseAngles reachPose = SolveArmPoseForTarget(carriageZ, graspTarget, JawClampedHalfGap);
            ApplyArmPoseImmediate(activeIsAft, reachPose);
            ApplyArmPoseImmediate(!activeIsAft, GetStowedPose(0f));

            _cargoActiveInScene = true;
            _cargoAttachedToArm = true;
            UpdateCargoPodTransform(activeIsAft);

            CurrentArmState = ArmState.PickingCrate;
            _armReach01 = 1f;
        }

        /// <summary>
        /// Releases showcase pose lock, folds both articulated KUKA arms into central aisle Stowed Pose,
        /// hides held cargo pod, and closes ALL 90 compartment doors cleanly.
        /// </summary>
        public void ResetShowcasePose()
        {
            _showcasePoseLocked = false;
            _showcaseCol = -1;
            _showcaseTier = -1;
            _activeDoorCol = -1;
            _activeDoorTier = -1;
            _armReach01 = 0f;
            _armChuteTransferOpen01 = 0f;
            _hasActiveJob = false;
            _cargoActiveInScene = false;
            _cargoAttachedToArm = false;
            CurrentArmState = ArmState.Idle;

            for (int c = 0; c < BuiltInLockerCount; c++)
            {
                for (int tr = 0; tr < TiersPerLocker; tr++)
                {
                    _lockerDoorOpen01[c, tr] = 0f;
                }
            }
            ApplyAllLockerDoorTransforms();

            if (fwdArmPivot != null)
            {
                fwdArmPivot.localPosition = _fwdHomeLocalPos;
                fwdArmPivot.localRotation = Quaternion.identity;
            }
            if (aftArmPivot != null)
            {
                aftArmPivot.localPosition = _aftHomeLocalPos;
                aftArmPivot.localRotation = Quaternion.identity;
            }

            ApplyArmPoseImmediate(false, GetStowedPose(0f));
            ApplyArmPoseImmediate(true, GetStowedPose(0f));
            UpdateCargoPodTransform(false);
        }

        public float GetLockerDoorOpen01(int lockerCol, int tier)
        {
            if (lockerCol < 0 || lockerCol >= BuiltInLockerCount || tier < 0 || tier >= TiersPerLocker)
                return 0f;
            return _lockerDoorOpen01[lockerCol, tier];
        }

        private int GetPreferredLockerIndex(TechType tt)
        {
            for (int i = 0; i < BuiltInLockers.Count; i++)
            {
                var sc = BuiltInLockers[i];
                if (sc != null && sc.container != null && sc.container.GetCount(tt) > 0)
                {
                    return i;
                }
            }

            for (int i = 0; i < BuiltInLockers.Count; i++)
            {
                var sc = BuiltInLockers[i];
                if (sc != null && sc.container != null && sc.container.count == 0)
                {
                    return i;
                }
            }

            return Mathf.Abs((int)tt) % BuiltInLockerCount;
        }

        private static int PickTierForTechType(TechType tt)
        {
            return Mathf.Abs((int)tt) % TiersPerLocker;
        }

        private int FindClosestLockerColumn(float shipX, float side)
        {
            int best = 0;
            float bestDist = float.MaxValue;
            for (int i = 0; i < _lockerShipX.Count; i++)
            {
                if (side * _lockerSide[i] < 0f) continue;
                float d = Mathf.Abs(_lockerShipX[i] - shipX);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        private void Update()
        {
            if (!_initialized) Initialize();

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            UpdateWarehouseDisplays(dt);
            CheckWelcomeWarehouseDemo(dt);
            UpdateKukaArmsAndDoors(dt);
            UpdatePressurizedChute(dt);
            UpdateLockerWindowShowcases(dt);

            if (_uiOpen)
            {
                bool pdaOpen = false;
                try
                {
                    Player player = Player.main;
                    PDA pda = player != null ? player.GetPDA() : null;
                    pdaOpen = pda != null && pda.isOpen;
                }
                catch { }

                if (AlfaSubController.SuppressHudForScreenshots || Input.GetKeyDown(KeyCode.Escape) || pdaOpen)
                {
                    CloseUnifiedLogisticsUI();
                }
                else
                {
                    UWE.Utils.lockCursor = false;
                    Cursor.visible = true;
                    Cursor.lockState = CursorLockMode.None;
                    _modalRefreshTimer += dt;
                    if (_modalRefreshTimer >= 0.25f)
                    {
                        _modalRefreshTimer = 0f;
                        RefreshLogisticsModalUi(rebuildItems: false);
                    }
                }
            }
        }

        private void CheckWelcomeWarehouseDemo(float dt)
        {
            if (_welcomeDemoTriggered || _showcasePoseLocked || _hasActiveJob || _armJobQueue.Count > 0 || CompletedArmJobs > 0)
                return;

            if (Player.main == null || Player.main.GetCurrentSub() == null)
                return;

            // Check if player is physically standing inside the 20m Lower Warehouse (Z_u in [-11.5, +7.8], Y_u < -0.25)
            Vector3 pSub = transform.InverseTransformPoint(Player.main.transform.position);
            if (pSub.y < -0.25f && pSub.y > -2.8f && pSub.z > -11.5f && pSub.z < 7.8f && Mathf.Abs(pSub.x) < 3.6f)
            {
                _warehousePresenceTimer += dt;
                if (_warehousePresenceTimer >= 2.2f)
                {
                    _welcomeDemoTriggered = true;
                    // Pick bays right in view of the player for an unmistakable articulated KUKA showcase!
                    int srcCol = pSub.z < -1.5f ? 22 : 6;
                    int dstCol = pSub.z < -1.5f ? 27 : 13;
                    DispatchLiveDemoTransfer(srcCol, 1, dstCol, 2);
                }
            }
            else
            {
                _warehousePresenceTimer = 0f;
            }
        }

        private float GetDesiredCarriageZ(int col, float fallbackShipX, bool isChute)
        {
            if (isChute)
            {
                // Stop carriage cleanly at Z = -9.20m (X_b = 39.20m) and reach aft with 180-deg turret yaw into chute!
                return -9.20f;
            }
            if (col >= 0 && col < BuiltInLockerCount)
            {
                return Mathf.Clamp(30f - _lockerShipX[col], RailMinZ, RailMaxZ);
            }
            if (fallbackShipX > 39.8f)
            {
                return -9.20f;
            }
            if (fallbackShipX < 23.3f)
            {
                return 6.55f;
            }
            return Mathf.Clamp(30f - fallbackShipX, RailMinZ, RailMaxZ);
        }

        private void EvaluateEndpointWaypoints(
            int col,
            int tier,
            float shipX,
            float side,
            bool isChute,
            out Vector3 approachSubPos,
            out Vector3 graspSubPos,
            out Quaternion shelfCargoRot)
        {
            if (isChute || (col < 0 && shipX > 39.8f))
            {
                // Central Glass Chute Transfer Port (faces +Z_u bowward at Z = -10.68m, X = 0.0m, Y = -1.31m)
                approachSubPos = new Vector3(0f, -1.31f, -10.02f);
                graspSubPos = new Vector3(0f, -1.31f, -10.68f);
                shelfCargoRot = Quaternion.Euler(0f, 180f, 0f);
                return;
            }

            if (col >= 0 && col < BuiltInLockerCount)
            {
                float sx = _lockerShipX[col];
                float sd = _lockerSide[col];
                float z = 30f - sx;
                float y = TierCenterY[Mathf.Clamp(tier, 0, TiersPerLocker - 1)];
                approachSubPos = new Vector3(sd * LockerApproachAbsX, y, z);
                graspSubPos = new Vector3(sd * LockerGraspAbsX, y, z);
                shelfCargoRot = Quaternion.Euler(0f, sd > 0f ? 90f : -90f, 0f);
                return;
            }

            // Forward Warehouse Smart Delivery Terminal Tray (X_b = 22.70m, Port X_u = -1.35m, Y_u = -1.04m)
            approachSubPos = new Vector3(-1.02f, -1.04f, 7.05f);
            graspSubPos = new Vector3(-1.35f, -1.04f, 7.30f);
            shelfCargoRot = Quaternion.Euler(0f, -60f, 0f);
        }

        private void UpdateKukaArmsAndDoors(float dt)
        {
            // Enforce strict 0-deg rail-parallel alignment & rail Z clamps on BOTH overhead gantry carriages at ALL times!
            if (fwdArmPivot != null)
            {
                fwdArmPivot.localRotation = Quaternion.identity;
                Vector3 fp = fwdArmPivot.localPosition;
                fp.z = Mathf.Clamp(fp.z, RailMinZ, RailMaxZ);
                fwdArmPivot.localPosition = fp;
            }
            if (aftArmPivot != null)
            {
                aftArmPivot.localRotation = Quaternion.identity;
                Vector3 ap = aftArmPivot.localPosition;
                ap.z = Mathf.Clamp(ap.z, RailMinZ, RailMaxZ);
                aftArmPivot.localPosition = ap;
            }

            if (_showcasePoseLocked)
            {
                bool showcaseAft = _showcaseCol >= 0 && _lockerShipX[_showcaseCol] > 31.6f && aftArmPivot != null;
                UpdateCargoPodTransform(showcaseAft);
                return;
            }

            if (!_hasActiveJob && _armJobQueue.Count > 0)
            {
                _activeJob = _armJobQueue.Dequeue();
                _hasActiveJob = true;
                CurrentArmState = ArmState.MovingToSource;
                _jobPhaseTimer = 0f;
                _armReach01 = 0f;
                _armChuteTransferOpen01 = 0f;
                _cargoAttachedToArm = false;
                _cargoActiveInScene = false;
            }

            const float doorAnimSpeed = 3.4f;
            const float railSpeed = 8.8f;
            const float jointSpeedDeg = 260f;
            const float jawSpeed = 0.45f;

            if (!_hasActiveJob)
            {
                CurrentArmState = ArmState.Idle;
                _activeDoorCol = -1;
                _activeDoorTier = -1;
                _armReach01 = 0f;
                _armChuteTransferOpen01 = Mathf.MoveTowards(_armChuteTransferOpen01, 0f, 3.5f * dt);
                _cargoActiveInScene = false;
                _cargoAttachedToArm = false;

                StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);

                if (fwdArmPivot != null)
                    fwdArmPivot.localPosition = Vector3.MoveTowards(fwdArmPivot.localPosition, _fwdHomeLocalPos, 3.0f * dt);
                if (aftArmPivot != null)
                    aftArmPivot.localPosition = Vector3.MoveTowards(aftArmPivot.localPosition, _aftHomeLocalPos, 3.0f * dt);

                ApplyArmPoseImmediate(false, MovePoseTowards(_fwdCurrentPose, GetStowedPose(0f), 140f * dt, jawSpeed * dt));
                ApplyArmPoseImmediate(true, MovePoseTowards(_aftCurrentPose, GetStowedPose(0f), 140f * dt, jawSpeed * dt));
                UpdateCargoPodTransform(false);
                return;
            }

            float jobMaxShipX = Mathf.Max(_activeJob.sourceShipX, _activeJob.destShipX);
            bool useAft = (_activeJob.deliverToChute || jobMaxShipX > 32.0f) && aftArmPivot != null;
            Transform activeCarriage = useAft ? aftArmPivot : (fwdArmPivot != null ? fwdArmPivot : aftArmPivot);
            bool activeIsAft = (activeCarriage == aftArmPivot);
            Transform idleCarriage = activeIsAft ? fwdArmPivot : aftArmPivot;

            // Keep the non-participating KUKA carriage neatly parked out of the active carriage's rail span!
            if (idleCarriage != null)
            {
                Vector3 idleHome = activeIsAft ? _fwdHomeLocalPos : _aftHomeLocalPos;
                // Avoid carriage-to-carriage overlap when active arm crosses midship
                if (activeCarriage != null)
                {
                    if (activeIsAft && activeCarriage.localPosition.z > 0.6f)
                        idleHome.z = RailMaxZ;
                    else if (!activeIsAft && activeCarriage.localPosition.z < -2.6f)
                        idleHome.z = -7.8f;
                }
                idleCarriage.localPosition = Vector3.MoveTowards(idleCarriage.localPosition, idleHome, railSpeed * dt);
                ArmPoseAngles idleCur = activeIsAft ? _fwdCurrentPose : _aftCurrentPose;
                ApplyArmPoseImmediate(!activeIsAft, MovePoseTowards(idleCur, GetStowedPose(0f), 180f * dt, jawSpeed * dt));
            }

            if (activeCarriage == null)
            {
                _jobPhaseTimer += dt;
                if (_jobPhaseTimer >= 0.35f)
                {
                    if (_activeJob.sourceCol >= 0 || _activeJob.destCol >= 0) CompletedDoorCycles++;
                    CompletedArmJobs++;
                    _hasActiveJob = false;
                    CurrentArmState = ArmState.Idle;
                }
                StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                return;
            }

            Vector3 homePos = activeIsAft ? _aftHomeLocalPos : _fwdHomeLocalPos;
            ArmPoseAngles curPose = activeIsAft ? _aftCurrentPose : _fwdCurrentPose;

            bool srcIsChute = (_activeJob.sourceCol < 0 && _activeJob.sourceShipX > 39.8f);
            bool dstIsChute = _activeJob.deliverToChute || (_activeJob.destCol < 0 && _activeJob.destShipX > 39.8f);

            switch (CurrentArmState)
            {
                case ArmState.MovingToSource:
                {
                    _armReach01 = 0f;
                    _armChuteTransferOpen01 = Mathf.MoveTowards(_armChuteTransferOpen01, 0f, 4f * dt);
                    StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);

                    float targetZ = GetDesiredCarriageZ(_activeJob.sourceCol, _activeJob.sourceShipX, srcIsChute);
                    Vector3 dst = new Vector3(homePos.x, homePos.y, targetZ);
                    float step = MoveArmTowards(activeCarriage, dst, railSpeed * dt);

                    // Fold compactly along rail centerline during Z travel (0.0mm wall/doorway clearance!)
                    ApplyArmPoseImmediate(activeIsAft, MovePoseTowards(curPose, GetStowedPose(0f), jointSpeedDeg * dt, jawSpeed * dt));

                    if (step < 0.008f || Mathf.Abs(activeCarriage.localPosition.z - targetZ) < 0.04f)
                    {
                        activeCarriage.localPosition = dst;
                        _jobPhaseTimer = 0f;

                        // Stage glowing Alterra Cargo Pod inside source compartment/station ready for pickup!
                        EvaluateEndpointWaypoints(
                            _activeJob.sourceCol, _activeJob.sourceTier, _activeJob.sourceShipX, _activeJob.sourceSide, srcIsChute,
                            out _, out Vector3 srcGraspPos, out Quaternion srcPodRot);
                        _cargoShelfSubPos = srcGraspPos;
                        _cargoShelfSubRot = srcPodRot;
                        _cargoAttachedToArm = false;
                        _cargoActiveInScene = true;

                        if (_activeJob.sourceCol >= 0 && _activeJob.sourceCol < BuiltInLockerCount)
                        {
                            _activeDoorCol = _activeJob.sourceCol;
                            _activeDoorTier = _activeJob.sourceTier;
                            LastServicedLockerCol = _activeDoorCol;
                            LastServicedTier = _activeDoorTier;
                            CurrentArmState = ArmState.OpeningSourceDoor;
                        }
                        else
                        {
                            _activeDoorCol = -1;
                            _activeDoorTier = -1;
                            CurrentArmState = ArmState.OpeningSourceDoor;
                        }
                    }
                    break;
                }

                case ArmState.OpeningSourceDoor:
                {
                    _armReach01 = 0f;
                    if (_activeDoorCol >= 0)
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, _activeDoorCol, _activeDoorTier, 1f);
                    }
                    else
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                        if (srcIsChute)
                            _armChuteTransferOpen01 = Mathf.MoveTowards(_armChuteTransferOpen01, 1f, 4.0f * dt);
                    }

                    // Rotate turret & pre-align horizontal wrist at safe aisle standoff point (`LockerApproachAbsX = 1.18m`) with jaws open!
                    EvaluateEndpointWaypoints(
                        _activeJob.sourceCol, _activeJob.sourceTier, _activeJob.sourceShipX, _activeJob.sourceSide, srcIsChute,
                        out Vector3 srcApproach, out _, out _);
                    ArmPoseAngles approachPose = SolveArmPoseForTarget(activeCarriage.localPosition.z, srcApproach, JawOpenHalfGap);
                    ArmPoseAngles nextPose = MovePoseTowards(curPose, approachPose, jointSpeedDeg * dt, jawSpeed * dt);
                    ApplyArmPoseImmediate(activeIsAft, nextPose);

                    bool doorReady = _activeDoorCol >= 0
                        ? GetLockerDoorOpen01(_activeDoorCol, _activeDoorTier) >= 0.96f
                        : (!srcIsChute || _armChuteTransferOpen01 >= 0.92f);
                    bool armAligned = Mathf.Abs(Mathf.DeltaAngle(nextPose.yawDeg, approachPose.yawDeg)) < 4.0f
                                   && Mathf.Abs(Mathf.DeltaAngle(nextPose.shoulderDeg, approachPose.shoulderDeg)) < 5.0f;

                    if (doorReady && armAligned)
                    {
                        CurrentArmState = ArmState.PickingCrate;
                        _jobPhaseTimer = 0f;
                    }
                    break;
                }

                case ArmState.PickingCrate:
                {
                    _jobPhaseTimer += dt;
                    if (_activeDoorCol >= 0)
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, _activeDoorCol, _activeDoorTier, 1f);
                        if (GetLockerDoorOpen01(_activeDoorCol, _activeDoorTier) < 0.90f)
                        {
                            ArmClippingViolations++;
                        }
                    }
                    else
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                        if (srcIsChute) _armChuteTransferOpen01 = 1f;
                    }

                    EvaluateEndpointWaypoints(
                        _activeJob.sourceCol, _activeJob.sourceTier, _activeJob.sourceShipX, _activeJob.sourceSide, srcIsChute,
                        out Vector3 srcApproach, out Vector3 srcGrasp, out _);

                    // 3-Subphase Pure Linear Horizontal Insertion -> Jaw Clamp -> Pure Linear Horizontal Extraction (0.72s total)
                    const float pickDuration = 0.72f;
                    float u = Mathf.Clamp01(_jobPhaseTimer / pickDuration);
                    float jawGap;
                    if (u < 0.40f)
                    {
                        // Phase A: Straight horizontal slide into open shelf recess around Cargo Pod
                        _armReach01 = Mathf.SmoothStep(0f, 1f, u / 0.40f);
                        jawGap = JawOpenHalfGap;
                    }
                    else if (u < 0.58f)
                    {
                        // Phase B: Parallel servo jaws clamp firmly onto Cargo Pod inside open shelf!
                        _armReach01 = 1f;
                        float clampT = (u - 0.40f) / 0.18f;
                        jawGap = Mathf.Lerp(JawOpenHalfGap, JawClampedHalfGap, clampT);
                        if (clampT >= 0.65f) _cargoAttachedToArm = true;
                    }
                    else
                    {
                        // Phase C: Straight horizontal extraction out into open central aisle carrying Cargo Pod!
                        _cargoAttachedToArm = true;
                        _armReach01 = Mathf.SmoothStep(1f, 0f, (u - 0.58f) / 0.42f);
                        jawGap = JawClampedHalfGap;
                    }

                    Vector3 cartesianTip = Vector3.Lerp(srcApproach, srcGrasp, _armReach01);
                    ArmPoseAngles exactPose = SolveArmPoseForTarget(activeCarriage.localPosition.z, cartesianTip, jawGap);
                    ApplyArmPoseImmediate(activeIsAft, exactPose);

                    if (u >= 1f)
                    {
                        _cargoAttachedToArm = true;
                        _armReach01 = 0f;
                        _jobPhaseTimer = 0f;
                        CurrentArmState = _activeDoorCol >= 0 ? ArmState.ClosingSourceDoor : ArmState.MovingToDestination;
                        if (srcIsChute) _armChuteTransferOpen01 = 0f;
                    }
                    break;
                }

                case ArmState.ClosingSourceDoor:
                {
                    // Gripper + Cargo Pod are 100% outside locker mouth -> fold into aisle while sealing single door!
                    _armReach01 = 0f;
                    StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                    ApplyArmPoseImmediate(
                        activeIsAft,
                        MovePoseTowards(curPose, GetStowedPose(0f, JawClampedHalfGap), jointSpeedDeg * dt, jawSpeed * dt));

                    if (GetLockerDoorOpen01(_activeDoorCol, _activeDoorTier) <= 0.02f)
                    {
                        CompletedDoorCycles++;
                        _activeDoorCol = -1;
                        _activeDoorTier = -1;
                        CurrentArmState = ArmState.MovingToDestination;
                        _jobPhaseTimer = 0f;
                    }
                    break;
                }

                case ArmState.MovingToDestination:
                {
                    _armReach01 = 0f;
                    _armChuteTransferOpen01 = Mathf.MoveTowards(_armChuteTransferOpen01, 0f, 4f * dt);
                    StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);

                    float targetZ = GetDesiredCarriageZ(_activeJob.destCol, _activeJob.destShipX, dstIsChute);
                    Vector3 dst = new Vector3(homePos.x, homePos.y, targetZ);
                    float step = MoveArmTowards(activeCarriage, dst, railSpeed * dt);

                    // Carry Cargo Pod compactly centered in Stowed Pose along overhead rail!
                    ApplyArmPoseImmediate(
                        activeIsAft,
                        MovePoseTowards(curPose, GetStowedPose(0f, JawClampedHalfGap), jointSpeedDeg * dt, jawSpeed * dt));

                    if (step < 0.008f || Mathf.Abs(activeCarriage.localPosition.z - targetZ) < 0.04f)
                    {
                        activeCarriage.localPosition = dst;
                        _jobPhaseTimer = 0f;
                        if (!dstIsChute && _activeJob.destCol >= 0 && _activeJob.destCol < BuiltInLockerCount)
                        {
                            _activeDoorCol = _activeJob.destCol;
                            _activeDoorTier = _activeJob.destTier;
                            LastServicedLockerCol = _activeDoorCol;
                            LastServicedTier = _activeDoorTier;
                            CurrentArmState = ArmState.OpeningDestDoor;
                        }
                        else
                        {
                            _activeDoorCol = -1;
                            _activeDoorTier = -1;
                            CurrentArmState = ArmState.OpeningDestDoor;
                        }
                    }
                    break;
                }

                case ArmState.OpeningDestDoor:
                {
                    _armReach01 = 0f;
                    if (_activeDoorCol >= 0)
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, _activeDoorCol, _activeDoorTier, 1f);
                    }
                    else
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                        if (dstIsChute)
                            _armChuteTransferOpen01 = Mathf.MoveTowards(_armChuteTransferOpen01, 1f, 4.0f * dt);
                    }

                    EvaluateEndpointWaypoints(
                        _activeJob.destCol, _activeJob.destTier, _activeJob.destShipX, _activeJob.destSide, dstIsChute,
                        out Vector3 dstApproach, out _, out _);
                    ArmPoseAngles approachPose = SolveArmPoseForTarget(activeCarriage.localPosition.z, dstApproach, JawClampedHalfGap);
                    ArmPoseAngles nextPose = MovePoseTowards(curPose, approachPose, jointSpeedDeg * dt, jawSpeed * dt);
                    ApplyArmPoseImmediate(activeIsAft, nextPose);

                    bool doorReady = _activeDoorCol >= 0
                        ? GetLockerDoorOpen01(_activeDoorCol, _activeDoorTier) >= 0.96f
                        : (!dstIsChute || _armChuteTransferOpen01 >= 0.92f);
                    bool armAligned = Mathf.Abs(Mathf.DeltaAngle(nextPose.yawDeg, approachPose.yawDeg)) < 4.0f
                                   && Mathf.Abs(Mathf.DeltaAngle(nextPose.shoulderDeg, approachPose.shoulderDeg)) < 5.0f;

                    if (doorReady && armAligned)
                    {
                        CurrentArmState = ArmState.PlacingCrate;
                        _jobPhaseTimer = 0f;
                    }
                    break;
                }

                case ArmState.PlacingCrate:
                {
                    _jobPhaseTimer += dt;
                    if (_activeDoorCol >= 0)
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, _activeDoorCol, _activeDoorTier, 1f);
                        if (GetLockerDoorOpen01(_activeDoorCol, _activeDoorTier) < 0.90f)
                        {
                            ArmClippingViolations++;
                        }
                    }
                    else
                    {
                        StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                        if (dstIsChute) _armChuteTransferOpen01 = 1f;
                    }

                    EvaluateEndpointWaypoints(
                        _activeJob.destCol, _activeJob.destTier, _activeJob.destShipX, _activeJob.destSide, dstIsChute,
                        out Vector3 dstApproach, out Vector3 dstGrasp, out Quaternion dstPodRot);

                    const float placeDuration = 0.72f;
                    float u = Mathf.Clamp01(_jobPhaseTimer / placeDuration);
                    float jawGap;
                    if (u < 0.42f)
                    {
                        // Phase A: Pure horizontal insertion carrying Cargo Pod into open shelf or glass chute!
                        _armReach01 = Mathf.SmoothStep(0f, 1f, u / 0.42f);
                        jawGap = JawClampedHalfGap;
                    }
                    else if (u < 0.58f)
                    {
                        // Phase B: Open servo jaws & deposit Cargo Pod cleanly onto destination shelf / chute sled!
                        _armReach01 = 1f;
                        float relT = (u - 0.42f) / 0.16f;
                        jawGap = Mathf.Lerp(JawClampedHalfGap, JawOpenHalfGap, relT);
                        if (_cargoAttachedToArm && relT >= 0.45f)
                        {
                            _cargoAttachedToArm = false;
                            _cargoShelfSubPos = dstGrasp;
                            _cargoShelfSubRot = dstPodRot;
                        }
                    }
                    else
                    {
                        // Phase C: Pure horizontal retraction of empty gripper out into central aisle!
                        _cargoAttachedToArm = false;
                        _cargoShelfSubPos = dstGrasp;
                        _cargoShelfSubRot = dstPodRot;
                        _armReach01 = Mathf.SmoothStep(1f, 0f, (u - 0.58f) / 0.42f);
                        jawGap = Mathf.Lerp(JawOpenHalfGap, JawClosedHalfGap, (u - 0.58f) / 0.42f);
                    }

                    Vector3 cartesianTip = Vector3.Lerp(dstApproach, dstGrasp, _armReach01);
                    ArmPoseAngles exactPose = SolveArmPoseForTarget(activeCarriage.localPosition.z, cartesianTip, jawGap);
                    ApplyArmPoseImmediate(activeIsAft, exactPose);

                    if (u >= 1f)
                    {
                        _armReach01 = 0f;
                        _jobPhaseTimer = 0f;
                        if (_activeDoorCol >= 0)
                        {
                            CurrentArmState = ArmState.ClosingDestDoor;
                        }
                        else
                        {
                            _armChuteTransferOpen01 = 0f;
                            _cargoActiveInScene = false;
                            CompletedArmJobs++;
                            _hasActiveJob = false;
                            CurrentArmState = ArmState.Idle;
                        }
                    }
                    break;
                }

                case ArmState.ClosingDestDoor:
                {
                    _armReach01 = 0f;
                    StepAllDoorsTowardTarget(dt, doorAnimSpeed, -1, -1, 0f);
                    ApplyArmPoseImmediate(
                        activeIsAft,
                        MovePoseTowards(curPose, GetStowedPose(0f, JawClosedHalfGap), jointSpeedDeg * dt, jawSpeed * dt));

                    if (GetLockerDoorOpen01(_activeDoorCol, _activeDoorTier) <= 0.02f)
                    {
                        _cargoActiveInScene = false;
                        CompletedDoorCycles++;
                        CompletedArmJobs++;
                        _activeDoorCol = -1;
                        _activeDoorTier = -1;
                        _hasActiveJob = false;
                        CurrentArmState = ArmState.Idle;
                    }
                    break;
                }
            }

            UpdateCargoPodTransform(activeIsAft);
        }

        private void StepAllDoorsTowardTarget(float dt, float speed, int openCol, int openTier, float targetOpen01)
        {
            int openCount = 0;
            for (int c = 0; c < BuiltInLockerCount; c++)
            {
                for (int t = 0; t < TiersPerLocker; t++)
                {
                    float want = (c == openCol && t == openTier) ? targetOpen01 : 0f;
                    float cur = _lockerDoorOpen01[c, t];
                    if (!Mathf.Approximately(cur, want))
                    {
                        float next = Mathf.MoveTowards(cur, want, speed * dt);
                        _lockerDoorOpen01[c, t] = next;
                        ApplyLockerDoorTransform(c, t, next);
                    }
                    if (_lockerDoorOpen01[c, t] > 0.02f) openCount++;
                }
            }
            ActiveDoorOpenCount = openCount;
        }

        private void ApplyAllLockerDoorTransforms()
        {
            int openCount = 0;
            for (int c = 0; c < BuiltInLockerCount; c++)
            {
                for (int t = 0; t < TiersPerLocker; t++)
                {
                    float open01 = _lockerDoorOpen01[c, t];
                    if (open01 > 0.02f) openCount++;

                    ApplyLockerDoorTransform(c, t, open01);
                }
            }
            ActiveDoorOpenCount = openCount;
        }

        private void ApplyLockerDoorTransform(int c, int t, float open01)
        {
            Transform piv = _lockerDoors[c, t];
            if (piv == null) return;

            // All 90 C-05 locker doors rotate smoothly OUTWARD into the central aisle (86.0 deg) around their
            // bottom horizontal hinge (+10..+45mm above -2.44m floor on Tier 0 & >= +195mm below horizontal gripper!)
            float swingDeg = _lockerDoorSwingSigns[c, t] * DoorOpenAngleDeg * open01;
            Vector3 hingeAxis = _lockerDoorHingeAxes[c, t].sqrMagnitude > 0.01f
                ? _lockerDoorHingeAxes[c, t]
                : Vector3.forward;
            piv.localRotation = Quaternion.AngleAxis(swingDeg, hingeAxis) * _lockerDoorBaseRots[c, t];
            piv.localScale = _lockerDoorBaseScales[c, t];
        }

        private float MoveArmTowards(Transform arm, Vector3 targetLocalPos, float maxDelta)
        {
            Vector3 prev = arm.localPosition;
            targetLocalPos.z = Mathf.Clamp(targetLocalPos.z, RailMinZ, RailMaxZ);
            Vector3 next = Vector3.MoveTowards(prev, targetLocalPos, maxDelta);
            arm.localPosition = next;
            float moved = Vector3.Distance(prev, next);
            ArmTravelDistanceTotal += moved;
            return moved;
        }

        private void UpdatePressurizedChute(float dt)
        {
            if (CurrentChuteState == ChuteCycleState.Idle)
            {
                ApplyChuteDoorVisuals(innerOpen01: _armChuteTransferOpen01, topOpen01: 0f, bottomOpen01: 0f, dt);
                return;
            }

            _chuteCycleTimer += dt;
            float targetY = _chuteTargetTop ? 3.35f : -3.35f;

            switch (CurrentChuteState)
            {
                case ChuteCycleState.LoadingFromArm:
                    MoveCapsuleY(-1.2f, 6.0f * dt);
                    ApplyChuteDoorVisuals(Mathf.Max(1f, _armChuteTransferOpen01), 0f, 0f, dt);
                    if (_chuteCycleTimer >= 0.35f && _armChuteTransferOpen01 <= 0.05f)
                    {
                        CurrentChuteState = ChuteCycleState.SealingInnerDoor;
                        _chuteCycleTimer = 0f;
                    }
                    else if (_chuteCycleTimer >= 1.6f)
                    {
                        CurrentChuteState = ChuteCycleState.SealingInnerDoor;
                        _chuteCycleTimer = 0f;
                    }
                    break;
                case ChuteCycleState.SealingInnerDoor:
                    ApplyChuteDoorVisuals(0f, 0f, 0f, dt);
                    if (_chuteCycleTimer >= 0.20f) { CurrentChuteState = ChuteCycleState.PressurizingEqualize; _chuteCycleTimer = 0f; }
                    break;
                case ChuteCycleState.PressurizingEqualize:
                    MoveCapsuleY(targetY, 8.0f * dt);
                    ApplyChuteDoorVisuals(0f, 0f, 0f, dt);
                    if (_chuteCycleTimer >= 0.55f) { CurrentChuteState = ChuteCycleState.OuterHatchOpen; _chuteCycleTimer = 0f; }
                    break;
                case ChuteCycleState.OuterHatchOpen:
                    ApplyChuteDoorVisuals(0f, _chuteTargetTop ? 1f : 0f, _chuteTargetTop ? 0f : 1f, dt);
                    if (_chuteCycleTimer >= 1.2f) { CurrentChuteState = ChuteCycleState.DrainingReset; _chuteCycleTimer = 0f; }
                    break;
                case ChuteCycleState.DrainingReset:
                    MoveCapsuleY(-1.2f, 6.5f * dt);
                    ApplyChuteDoorVisuals(0f, 0f, 0f, dt);
                    if (_chuteCycleTimer >= 0.8f) { CurrentChuteState = ChuteCycleState.Idle; _chuteCycleTimer = 0f; }
                    break;
            }
        }

        public void SetChuteClamshellOpenForShowcase(float lowerOpen01, float upperOpen01)
        {
            if (!_initialized) Initialize();
            _chuteShowcaseLocked = true;
            _chuteLowerOpen01 = Mathf.Clamp01(lowerOpen01);
            _chuteUpperOpen01 = Mathf.Clamp01(upperOpen01);
            ApplyChuteClamshellTransforms();
        }

        public void ResetChuteClamshellShowcase()
        {
            _chuteShowcaseLocked = false;
            _chuteLowerOpen01 = 0f;
            _chuteUpperOpen01 = 0f;
            ApplyChuteClamshellTransforms();
        }

        private void ApplyChuteClamshellTransforms()
        {
            const float maxArcDeg = 55f;
            if (chuteDoorLowerLeft != null && chuteDoorLowerLeft.gameObject.activeSelf)
                chuteDoorLowerLeft.localRotation = _chuteDoorLowerLBaseRot * Quaternion.Euler(0f, -maxArcDeg * _chuteLowerOpen01, 0f);
            if (chuteDoorLowerRight != null && chuteDoorLowerRight.gameObject.activeSelf)
                chuteDoorLowerRight.localRotation = _chuteDoorLowerRBaseRot * Quaternion.Euler(0f, maxArcDeg * _chuteLowerOpen01, 0f);
            if (chuteDoorUpperLeft != null && chuteDoorUpperLeft.gameObject.activeSelf)
                chuteDoorUpperLeft.localRotation = _chuteDoorUpperLBaseRot * Quaternion.Euler(0f, -maxArcDeg * _chuteUpperOpen01, 0f);
            if (chuteDoorUpperRight != null && chuteDoorUpperRight.gameObject.activeSelf)
                chuteDoorUpperRight.localRotation = _chuteDoorUpperRBaseRot * Quaternion.Euler(0f, maxArcDeg * _chuteUpperOpen01, 0f);
        }

        private void ApplyChuteDoorVisuals(float innerOpen01, float topOpen01, float bottomOpen01, float dt)
        {
            if (!_chuteShowcaseLocked)
            {
                bool pickup = _uiOpen && !_uiOpenedFromExterior && _uiOpenedNearChute;
                float wantLower = pickup && !_uiOpenedAtUpperChute ? 1f : innerOpen01;
                _chuteLowerOpen01 = Mathf.MoveTowards(_chuteLowerOpen01, wantLower, 4.0f * dt);
                float wantUpper = pickup && _uiOpenedAtUpperChute ? 1f : 0f;
                _chuteUpperOpen01 = Mathf.MoveTowards(_chuteUpperOpen01, wantUpper, 4.0f * dt);
                ApplyChuteClamshellTransforms();
            }

            if (chuteInnerDoor != null)
            {
                float sx = Mathf.Abs(_chuteInnerDoorBaseScale.x) > 0.001f ? _chuteInnerDoorBaseScale.x : 1f;
                float sy = (Mathf.Abs(_chuteInnerDoorBaseScale.y) > 0.001f ? _chuteInnerDoorBaseScale.y : 1f) * Mathf.Lerp(1f, 0.10f, innerOpen01);
                float sz = Mathf.Abs(_chuteInnerDoorBaseScale.z) > 0.001f ? _chuteInnerDoorBaseScale.z : 1f;
                chuteInnerDoor.localScale = Vector3.Lerp(chuteInnerDoor.localScale, new Vector3(sx, sy, sz), 8f * dt);
            }
            if (chuteTopHatch != null && chuteTopHatch.name.StartsWith("Pivot_", StringComparison.Ordinal))
            {
                Quaternion target = _chuteTopBaseRot * Quaternion.Euler(0f, 0f, -72f * topOpen01);
                chuteTopHatch.localRotation = Quaternion.Slerp(chuteTopHatch.localRotation, target, 7f * dt);
            }
            if (chuteBottomHatch != null && chuteBottomHatch.name.StartsWith("Pivot_", StringComparison.Ordinal))
            {
                Quaternion target = _chuteBottomBaseRot * Quaternion.Euler(0f, 0f, 72f * bottomOpen01);
                chuteBottomHatch.localRotation = Quaternion.Slerp(chuteBottomHatch.localRotation, target, 7f * dt);
            }
        }

        private void MoveCapsuleY(float targetY, float maxDelta)
        {
            if (chuteCapsuleVisual == null) return;
            Vector3 p = chuteCapsuleVisual.localPosition;
            p.y = Mathf.MoveTowards(p.y, targetY, maxDelta);
            chuteCapsuleVisual.localPosition = p;
        }

        // =====================================================================
        // 100% VANILLA ALTERRA uGUI SMART LOGISTICS MODAL & STAGING BUFFER
        // =====================================================================

        private sealed class LogisticsHoverButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
        {
            public Image FillImage;
            public Image RimImage;
            public TextMeshProUGUI LabelText;
            public Color IdleFill;
            public Color HoverFill;
            public Color DisabledFill = new Color(0.025f, 0.085f, 0.125f, 0.55f);
            public Color IdleRim;
            public Color HoverRim;
            public Color DisabledRim = new Color(0.12f, 0.32f, 0.42f, 0.35f);
            public Color EnabledTextColor = AlfaVanillaUiTheme.TextBright;
            public Color DisabledTextColor = new Color(0.42f, 0.58f, 0.65f, 0.55f);
            public bool Interactable = true;
            public Action OnClicked;

            private bool _hovered;

            public void SetInteractable(bool interactable)
            {
                Interactable = interactable;
                if (!interactable) _hovered = false;
                ApplyVisual();
            }

            public void ApplyVisual()
            {
                if (!Interactable)
                {
                    if (FillImage != null) FillImage.color = DisabledFill;
                    if (RimImage != null) RimImage.color = DisabledRim;
                    if (LabelText != null) LabelText.color = DisabledTextColor;
                    return;
                }
                if (FillImage != null) FillImage.color = _hovered ? HoverFill : IdleFill;
                if (RimImage != null) RimImage.color = _hovered ? HoverRim : IdleRim;
                if (LabelText != null) LabelText.color = _hovered ? Color.white : EnabledTextColor;
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                if (!Interactable) return;
                _hovered = true;
                ApplyVisual();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                _hovered = false;
                ApplyVisual();
            }

            public void OnPointerClick(PointerEventData eventData)
            {
                if (!Interactable) return;
                if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
                OnClicked?.Invoke();
            }

            private void OnDisable()
            {
                _hovered = false;
                ApplyVisual();
            }
        }

        private sealed class LogisticsItemCardWidget
        {
            public GameObject Root;
            public TechType BoundTechType;
            public Image IconBg;
            public Image IconFg;
            public TextMeshProUGUI NameText;
            public TextMeshProUGUI CountPillText;
            public LogisticsHoverButton BtnRetrieve1;
            public LogisticsHoverButton BtnRetrieve5;
            public LogisticsHoverButton BtnOpenBayPda;
        }

        private ItemsContainer EnsureStagingBufferContainer()
        {
            if (_smartStagingBuffer != null) return _smartStagingBuffer;

            if (_stagingBufferRoot == null)
            {
                var rootGo = new GameObject("Alfa_LogisticsStagingBuffer_Root");
                rootGo.transform.SetParent(transform, false);
                _stagingBufferRoot = rootGo.transform;
            }

            _smartStagingBuffer = new ItemsContainer(8, 6, _stagingBufferRoot, "ALFA-705 KUKA AUTO-DEPOSIT BUFFER", null);
            _smartStagingBuffer.onAddItem += OnStagingBufferItemAdded;
            return _smartStagingBuffer;
        }

        private void OnStagingBufferItemAdded(InventoryItem item)
        {
            if (_processingStagingBuffer || _stagingDrainScheduled || item == null) return;
            _stagingDrainScheduled = true;
            StartCoroutine(DrainStagingBufferNextFrameRoutine());
        }

        private IEnumerator DrainStagingBufferNextFrameRoutine()
        {
            yield return null;
            _stagingDrainScheduled = false;

            if (_smartStagingBuffer == null || _processingStagingBuffer) yield break;
            _processingStagingBuffer = true;
            try
            {
                var pending = new List<Pickupable>(16);
                foreach (TechType tt in _smartStagingBuffer.GetItemTypes())
                {
                    var items = _smartStagingBuffer.GetItems(tt);
                    if (items == null) continue;
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (items[i]?.item != null)
                        {
                            pending.Add(items[i].item);
                        }
                    }
                }

                int moved = 0;
                for (int i = 0; i < pending.Count; i++)
                {
                    Pickupable p = pending[i];
                    if (p == null) continue;
                    if (_smartStagingBuffer.RemoveItem(p, true))
                    {
                        if (DepositItem(p, animateArm: moved < 6))
                        {
                            moved++;
                        }
                        else
                        {
                            _smartStagingBuffer.AddItem(p);
                        }
                    }
                }

                if (moved > 0)
                {
                    _statusBanner = AlfaLoc.Pick(
                        $"KUKA Staging Buffer auto-transferred {moved} item(s) into Modular Warehouse.",
                        $"KUKA 投料中转箱已自动将 {moved} 件物资转入模块化智能仓库。", $"Буфер KUKA передал на склад предметов: {moved}.");
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        $"ALFA-705 KUKA Buffer: Auto-deposited {moved} item(s) into 30-Bay Warehouse.",
                        $"ALFA-705 KUKA 投料箱：已自动将 {moved} 件物资存入 30 柜模块化仓库。", $"АЛЬФА-705: из буфера KUKA в складские ячейки перенесено предметов: {moved}."));
                }
            }
            finally
            {
                _processingStagingBuffer = false;
            }
        }

        private void OpenStagingBufferInPda()
        {
            ItemsContainer buffer = EnsureStagingBufferContainer();
            CloseUnifiedLogisticsUI();
            AlfaSafePdaHelper.OpenStorageDeferred(this, buffer, transform);
        }

        private StorageContainer FindBayContainingTechType(TechType tt)
        {
            if (tt == TechType.None) return null;
            for (int i = 0; i < BuiltInLockers.Count; i++)
            {
                var sc = BuiltInLockers[i];
                if (sc != null && sc.container != null && sc.container.GetCount(tt) > 0)
                {
                    return sc;
                }
            }
            var all = GetAllShipStorages();
            for (int i = 0; i < all.Count; i++)
            {
                var sc = all[i];
                if (sc != null && sc.container != null && sc.container.GetCount(tt) > 0)
                {
                    return sc;
                }
            }
            return null;
        }

        private bool CanOpenIndividualBayPda()
        {
            if (_uiOpenedFromExterior) return false;
            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            if (_sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)
            {
                return true;
            }
            if (Player.main != null && Player.main.GetCurrentSub() == null)
            {
                // Still allow if physically within submarine interior bounds
                Vector3 localPos = transform.InverseTransformPoint(Player.main.transform.position);
                return Mathf.Abs(localPos.x) < 4.2f && Mathf.Abs(localPos.y) < 4.2f && Mathf.Abs(localPos.z) < 28.5f;
            }
            return true;
        }

        /// <summary>
        /// [B3-06] Pulls missing ingredients for all blueprints currently pinned on the player's HUD (`PinManager.main.pins`)
        /// directly from the 30-bay automated warehouse into the player's inventory!
        /// </summary>
        public int PullPinnedRecipeIngredients()
        {
            if (Inventory.main == null || Inventory.main.container == null) return 0;

            var pinnedList = new List<TechType>(8);
            try
            {
                if (PinManager.main != null && PinManager.main.pins != null)
                {
                    foreach (TechType pinned in PinManager.main.pins)
                    {
                        if (pinned != TechType.None) pinnedList.Add(pinned);
                    }
                }
            }
            catch { }

            if (pinnedList.Count == 0)
            {
                _statusBanner = AlfaLoc.Pick(
                    "No blueprints pinned on HUD — pin a recipe in your PDA first.",
                    "当前屏幕右上角未钉选任何配方 — 请先在 PDA 蓝图中钉选配方。", "Нет закреплённых чертежей. Закрепите рецепт в КПК.");
                ErrorMessage.AddMessage(_statusBanner);
                return 0;
            }

            var totalNeeded = new Dictionary<TechType, int>();
            for (int p = 0; p < pinnedList.Count; p++)
            {
                AccumulateIngredientsForTechType(pinnedList[p], totalNeeded);
            }

            if (totalNeeded.Count == 0)
            {
                _statusBanner = AlfaLoc.Pick("Pinned blueprints require no raw ingredients.", "钉选蓝图无需基础原料。", "Для закреплённых рецептов сырьё не требуется.");
                return 0;
            }

            int totalPulled = 0;
            int missingTypes = 0;
            foreach (var kv in totalNeeded)
            {
                TechType mat = kv.Key;
                int have = Inventory.main.container.GetCount(mat);
                int deficit = kv.Value - have;
                if (deficit <= 0) continue;

                missingTypes++;
                int got = RetrieveItemToPlayer(mat, deficit, _uiOpenedFromExterior, _uiOpenedFromTopHatch);
                totalPulled += got;
            }

            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            if (missingTypes == 0)
            {
                _statusBanner = AlfaLoc.Pick(
                    "All pinned recipe ingredients are already in your inventory!",
                    "钉选配方所需的全部材料已在您的背包中！", "Все ингредиенты закреплённых рецептов уже в инвентаре.");
            }
            else if (totalPulled > 0)
            {
                _statusBanner = AlfaLoc.Pick(
                    $"KUKA Recipe Pull: dispatched {totalPulled} ingredient(s) for {pinnedList.Count} pinned blueprint(s).",
                    $"KUKA 智能配料完成：已为 {pinnedList.Count} 项钉选蓝图调拨 {totalPulled} 件缺口原料入包！", $"KUKA: отправлено ингредиентов: {totalPulled}. Чертежей: {pinnedList.Count}.");
            }
            else
            {
                _statusBanner = AlfaLoc.Pick(
                    "Pinned recipe ingredients not in stock (or inventory full).",
                    "仓库暂无钉选配方所需缺口原料（或背包已满）。", "Ингредиенты отсутствуют на складе или инвентарь полон.");
            }
            ErrorMessage.AddMessage(_statusBanner);
            return totalPulled;
        }

        private static void AccumulateIngredientsForTechType(TechType techType, Dictionary<TechType, int> target)
        {
            if (techType == TechType.None || target == null) return;
            try
            {
                var ingredients = TechData.GetIngredients(techType);
                if (ingredients != null)
                {
                    for (int i = 0; i < ingredients.Count; i++)
                    {
                        var ing = ingredients[i];
                        if (ing == null || ing.techType == TechType.None || ing.amount <= 0) continue;
                        target.TryGetValue(ing.techType, out int cur);
                        target[ing.techType] = cur + ing.amount;
                    }
                }
            }
            catch { }
        }

        private static bool MatchesLogisticsCategory(TechType tt, LogisticsCategoryFilter cat)
        {
            if (cat == LogisticsCategoryFilter.All) return true;
            string n = tt.ToString();

            bool isPowerAmmo = tt == TechType.Battery || tt == TechType.PrecursorIonBattery ||
                               tt == TechType.PowerCell || tt == TechType.PrecursorIonPowerCell ||
                               tt == TechType.ReactorRod || tt == TechType.DepletedReactorRod ||
                               tt == TechType.WhirlpoolTorpedo || tt == TechType.GasTorpedo ||
                               tt == TechType.CyclopsDecoy || n.IndexOf("Torpedo", StringComparison.OrdinalIgnoreCase) >= 0;
            if (cat == LogisticsCategoryFilter.PowerAmmo) return isPowerAmmo;
            if (isPowerAmmo) return false;

            bool isOre = tt == TechType.Titanium || tt == TechType.Copper || tt == TechType.Quartz ||
                         tt == TechType.Silver || tt == TechType.Gold || tt == TechType.Lead ||
                         tt == TechType.Lithium || tt == TechType.Diamond || tt == TechType.Magnetite ||
                         tt == TechType.Nickel || tt == TechType.AluminumOxide || tt == TechType.Kyanite ||
                         tt == TechType.UraniniteCrystal || tt == TechType.Sulphur || tt == TechType.Salt ||
                         tt == TechType.ScrapMetal || n.IndexOf("Ore", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         n.IndexOf("Crystal", StringComparison.OrdinalIgnoreCase) >= 0;
            if (cat == LogisticsCategoryFilter.OresMetals) return isOre;

            bool isCrafted = tt == TechType.TitaniumIngot || tt == TechType.PlasteelIngot ||
                             tt == TechType.Glass || tt == TechType.EnameledGlass ||
                             tt == TechType.Lubricant || tt == TechType.Silicone ||
                             tt == TechType.FiberMesh || tt == TechType.Bleach ||
                             tt == TechType.CopperWire || tt == TechType.WiringKit || tt == TechType.AdvancedWiringKit ||
                             tt == TechType.ComputerChip || tt == TechType.Aerogel || tt == TechType.Polyaniline ||
                             tt == TechType.Benzene || tt == TechType.HydrochloricAcid || tt == TechType.AramidFibers ||
                             n.IndexOf("Ingot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             n.IndexOf("Wire", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             n.IndexOf("Kit", StringComparison.OrdinalIgnoreCase) >= 0;
            if (cat == LogisticsCategoryFilter.CraftedMaterials) return isCrafted;

            CraftData.GetBuilderIndex(tt, out TechGroup group, out _, out _);
            bool isToolOrEquip = group == TechGroup.Personal || group == TechGroup.Machines ||
                                 group == TechGroup.Cyclops || group == TechGroup.VehicleUpgrades ||
                                 n.IndexOf("Module", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 n.IndexOf("Tank", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 n.IndexOf("Fins", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 n.IndexOf("Suit", StringComparison.OrdinalIgnoreCase) >= 0;
            if (cat == LogisticsCategoryFilter.ToolsEquipment) return isToolOrEquip;

            if (cat == LogisticsCategoryFilter.BioFood)
            {
                return !isOre && !isCrafted && !isToolOrEquip;
            }
            return true;
        }

        private void EnsureLogisticsUguiModal()
        {
            if (_logisticsModalCanvasGo != null) return;

            _logisticsModalCanvasGo = new GameObject("Alfa_LogisticsUguiModal");
            _logisticsModalCanvasGo.transform.SetParent(transform, false);

            var canvas = _logisticsModalCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.overrideSorting = true;
            canvas.sortingOrder = 60;

            var scaler = _logisticsModalCanvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _logisticsModalCanvasGo.AddComponent<GraphicRaycaster>();

            // Subtle dark ocean backdrop
            var dimBackdropGo = new GameObject("ModalDimBackdrop");
            dimBackdropGo.transform.SetParent(_logisticsModalCanvasGo.transform, false);
            RectTransform dimRt = dimBackdropGo.AddComponent<RectTransform>();
            dimRt.anchorMin = Vector2.zero;
            dimRt.anchorMax = Vector2.one;
            dimRt.offsetMin = Vector2.zero;
            dimRt.offsetMax = Vector2.zero;
            Image dimImg = dimBackdropGo.AddComponent<Image>();
            dimImg.color = new Color(0.005f, 0.025f, 0.045f, 0.52f);
            dimImg.raycastTarget = true;

            // Centered 1140x740px 9-slice rounded Alterra Teal-Glass frame (#051826F2 fill, glowing #2CE6FF border)
            Color modalDeepBg = new Color(0.020f, 0.094f, 0.149f, 0.95f);
            Color modalGlowRim = new Color(0.173f, 0.902f, 1.000f, 0.94f);
            Image modalFrame = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                _logisticsModalCanvasGo.transform, "AlterraModalWindow",
                modalDeepBg, modalGlowRim, out _, raycastTarget: true);
            RectTransform winRt = modalFrame.rectTransform;
            winRt.anchorMin = new Vector2(0.5f, 0.5f);
            winRt.anchorMax = new Vector2(0.5f, 0.5f);
            winRt.pivot = new Vector2(0.5f, 0.5f);
            winRt.anchoredPosition = Vector2.zero;
            winRt.sizeDelta = new Vector2(1140f, 740f);

            // ── 1. HEADER BAR (116px) ──
            Image hdrCard = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                winRt, "HeaderSection",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform hdrRt = hdrCard.rectTransform;
            hdrRt.anchorMin = new Vector2(0f, 1f);
            hdrRt.anchorMax = new Vector2(1f, 1f);
            hdrRt.pivot = new Vector2(0.5f, 1f);
            hdrRt.anchoredPosition = new Vector2(0f, -16f);
            hdrRt.sizeDelta = new Vector2(-36f, 112f);

            _modalTitleText = AlfaVanillaUiTheme.CreateTmpText(
                hdrRt, "Title",
                AlfaLoc.Pick("PROJECT 705 ALFA-CLASS  //  SMART LOGISTICS NETWORK", "705 工程“阿尔法级”  //  全舰智能物流与 KUKA 机械臂仓储网", "ПРОЕКТ 705 «АЛЬФА»  //  ГРУЗОВАЯ СЕТЬ"),
                21f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            _modalTitleText.rectTransform.anchorMin = new Vector2(0f, 0.54f);
            _modalTitleText.rectTransform.anchorMax = new Vector2(0.62f, 0.95f);
            _modalTitleText.rectTransform.offsetMin = new Vector2(20f, 0f);
            _modalTitleText.rectTransform.offsetMax = new Vector2(-8f, 0f);

            // Access point pill badge (FORWARD WAREHOUSE / AFT CHUTE / EXTERIOR HATCH)
            var accessPillGo = new GameObject("AccessPointPill");
            accessPillGo.transform.SetParent(hdrRt, false);
            RectTransform accessRt = accessPillGo.AddComponent<RectTransform>();
            accessRt.anchorMin = new Vector2(1f, 1f);
            accessRt.anchorMax = new Vector2(1f, 1f);
            accessRt.pivot = new Vector2(1f, 1f);
            accessRt.anchoredPosition = new Vector2(-150f, -12f);
            accessRt.sizeDelta = new Vector2(246f, 38f);
            Image accessBg = accessPillGo.AddComponent<Image>();
            accessBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            accessBg.type = Image.Type.Sliced;
            accessBg.color = AlfaVanillaUiTheme.CardActiveFill;
            accessBg.raycastTarget = false;

            _modalAccessBadgeText = AlfaVanillaUiTheme.CreateTmpText(
                accessRt, "BadgeText",
                "FORWARD WAREHOUSE",
                15f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            // [B4-07] Use native Aller SDF supported '×' (U+00D7) instead of U+2715 which rendered as '?'
            CreateModalButton(
                hdrRt, "Btn_CloseEsc", "×  ESC",
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-16f, -11f), new Vector2(120f, 40f),
                new Color(0.22f, 0.07f, 0.10f, 0.90f), AlfaVanillaUiTheme.AccentAmber,
                16f, CloseUnifiedLogisticsUI);

            // Live telemetry subtitle
            _modalSubtitleText = AlfaVanillaUiTheme.CreateTmpText(
                hdrRt, "TelemetrySubtitle",
                "30×3 Modular Bays  •  Stocked: 0  •  KUKA: Idle",
                16.5f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.MidlineLeft, FontStyles.Normal, raycastTarget: false);
            _modalSubtitleText.rectTransform.anchorMin = new Vector2(0f, 0.27f);
            _modalSubtitleText.rectTransform.anchorMax = new Vector2(0.98f, 0.54f);
            _modalSubtitleText.rectTransform.offsetMin = new Vector2(20f, 0f);
            _modalSubtitleText.rectTransform.offsetMax = new Vector2(-16f, 0f);

            // Status feedback line
            _modalStatusBannerText = AlfaVanillaUiTheme.CreateTmpText(
                hdrRt, "StatusFeedback",
                _statusBanner,
                14.5f, AlfaVanillaUiTheme.AccentEmerald,
                TextAlignmentOptions.MidlineLeft, FontStyles.Normal, raycastTarget: false);
            _modalStatusBannerText.rectTransform.anchorMin = new Vector2(0f, 0.04f);
            _modalStatusBannerText.rectTransform.anchorMax = new Vector2(0.98f, 0.28f);
            _modalStatusBannerText.rectTransform.offsetMin = new Vector2(20f, 0f);
            _modalStatusBannerText.rectTransform.offsetMax = new Vector2(-16f, 0f);

            // ── 2. TOOLBAR (Search + [PULL PINNED] + [STAGING BUFFER] + [DEPOSIT ALL] + [AUTO-SORT]) ──
            var toolbarGo = new GameObject("ToolbarRow");
            toolbarGo.transform.SetParent(winRt, false);
            RectTransform tbRt = toolbarGo.AddComponent<RectTransform>();
            tbRt.anchorMin = new Vector2(0f, 1f);
            tbRt.anchorMax = new Vector2(1f, 1f);
            tbRt.pivot = new Vector2(0.5f, 1f);
            tbRt.anchoredPosition = new Vector2(0f, -136f);
            tbRt.sizeDelta = new Vector2(-36f, 48f);

            _searchInputField = CreateAlterraSearchInputField(tbRt, new Vector2(0f, 0.5f), new Vector2(0f, 0f), new Vector2(296f, 46f));

            _btnPullPinned = CreateModalButton(
                tbRt, "Btn_PullPinned", AlfaLoc.Pick("PULL PINNED", "提取钉选配方", "ПО ЧЕРТЕЖАМ"),
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-590f, 0f), new Vector2(196f, 46f),
                new Color(0.28f, 0.18f, 0.03f, 0.94f), AlfaVanillaUiTheme.AccentAmber,
                15f, () =>
                {
                    PullPinnedRecipeIngredients();
                    RefreshLogisticsModalUi(rebuildItems: true);
                });

            _btnStagingBuffer = CreateModalButton(
                tbRt, "Btn_StagingBufferPda", AlfaLoc.Pick("STAGING BUFFER", "KUKA 投料中转箱", "ПРИЁМНЫЙ БУФЕР"),
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-366f, 0f), new Vector2(214f, 46f),
                AlfaVanillaUiTheme.CardActiveFill, AlfaVanillaUiTheme.AccentEmerald,
                15f, OpenStagingBufferInPda);

            _btnDepositAll = CreateModalButton(
                tbRt, "Btn_DepositAll", AlfaLoc.Pick("DEPOSIT ALL", "一键存入全部", "СДАТЬ ВСЁ"),
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-180f, 0f), new Vector2(176f, 46f),
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                15f, () =>
                {
                    DepositAllFromPlayerInventory();
                    RefreshLogisticsModalUi(rebuildItems: true);
                });

            _btnAutoSort = CreateModalButton(
                tbRt, "Btn_AutoSort", AlfaLoc.Pick("AUTO-SORT", "KUKA 自动归整", "СОРТИРОВАТЬ"),
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0f, 0f), new Vector2(170f, 46f),
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                15f, () =>
                {
                    AutoSortAllLockers();
                    RefreshLogisticsModalUi(rebuildItems: true);
                });

            // ── 2B. CATEGORY FILTER PILL STRIP ──
            var catRowGo = new GameObject("CategoryFilterRow");
            catRowGo.transform.SetParent(winRt, false);
            RectTransform catRt = catRowGo.AddComponent<RectTransform>();
            catRt.anchorMin = new Vector2(0f, 1f);
            catRowGo.transform.SetParent(winRt, false);
            catRt.anchorMax = new Vector2(1f, 1f);
            catRt.pivot = new Vector2(0.5f, 1f);
            catRt.anchoredPosition = new Vector2(0f, -190f);
            catRt.sizeDelta = new Vector2(-36f, 36f);

            _categoryPillButtons.Clear();
            LogisticsCategoryFilter[] cats =
            {
                LogisticsCategoryFilter.All,
                LogisticsCategoryFilter.OresMetals,
                LogisticsCategoryFilter.CraftedMaterials,
                LogisticsCategoryFilter.PowerAmmo,
                LogisticsCategoryFilter.ToolsEquipment,
                LogisticsCategoryFilter.BioFood
            };
            float pillW = 176f;
            float pillGap = 9f;
            for (int c = 0; c < cats.Length; c++)
            {
                LogisticsCategoryFilter capturedCat = cats[c];
                var pillBtn = CreateModalButton(
                    catRt, $"Btn_Cat_{capturedCat}", GetCategoryLabel(capturedCat),
                    new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(c * (pillW + pillGap), 0f), new Vector2(pillW, 34f),
                    AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimDim,
                    14f, () =>
                    {
                        _activeCategory = capturedCat;
                        AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                        RefreshLogisticsModalUi(rebuildItems: true);
                    });
                _categoryPillButtons.Add(pillBtn);
            }

            // ── 3. SCROLLABLE 2-COLUMN STOCKED ITEM GRID ──
            Image scrollFrame = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                winRt, "StockScrollContainer",
                new Color(0.014f, 0.068f, 0.110f, 0.88f), AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: true);
            RectTransform scrollFrameRt = scrollFrame.rectTransform;
            scrollFrameRt.anchorMin = Vector2.zero;
            scrollFrameRt.anchorMax = Vector2.one;
            scrollFrameRt.offsetMin = new Vector2(18f, 18f);
            scrollFrameRt.offsetMax = new Vector2(-18f, -234f);

            var scrollRect = scrollFrame.gameObject.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 38f;

            var viewportGo = new GameObject("Viewport");
            viewportGo.transform.SetParent(scrollFrameRt, false);
            RectTransform vpRt = viewportGo.AddComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = new Vector2(8f, 8f);
            vpRt.offsetMax = new Vector2(-22f, -8f);
            viewportGo.AddComponent<RectMask2D>();
            Image vpHitImg = viewportGo.AddComponent<Image>();
            vpHitImg.color = Color.clear;
            vpHitImg.raycastTarget = true;

            var contentGo = new GameObject("Content");
            contentGo.transform.SetParent(vpRt, false);
            _modalGridContentRt = contentGo.AddComponent<RectTransform>();
            _modalGridContentRt.anchorMin = new Vector2(0f, 1f);
            _modalGridContentRt.anchorMax = new Vector2(1f, 1f);
            _modalGridContentRt.pivot = new Vector2(0.5f, 1f);
            _modalGridContentRt.anchoredPosition = Vector2.zero;
            _modalGridContentRt.sizeDelta = Vector2.zero;

            var grid = contentGo.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(526f, 108f);
            grid.spacing = new Vector2(14f, 10f);
            grid.padding = new RectOffset(4, 4, 4, 10);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 2;
            grid.childAlignment = TextAnchor.UpperLeft;

            var fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Slim Alterra vertical scrollbar
            var sbGo = new GameObject("VerticalScrollbar");
            sbGo.transform.SetParent(scrollFrameRt, false);
            RectTransform sbRt = sbGo.AddComponent<RectTransform>();
            sbRt.anchorMin = new Vector2(1f, 0f);
            sbRt.anchorMax = new Vector2(1f, 1f);
            sbRt.pivot = new Vector2(1f, 0.5f);
            sbRt.offsetMin = new Vector2(-16f, 10f);
            sbRt.offsetMax = new Vector2(-6f, -10f);
            Image sbTrack = sbGo.AddComponent<Image>();
            sbTrack.sprite = AlfaVanillaUiTheme.GetPillSprite();
            sbTrack.type = Image.Type.Sliced;
            sbTrack.color = new Color(0.03f, 0.14f, 0.22f, 0.75f);

            var slideArea = new GameObject("SlidingArea");
            slideArea.transform.SetParent(sbRt, false);
            RectTransform slideRt = slideArea.AddComponent<RectTransform>();
            slideRt.anchorMin = Vector2.zero;
            slideRt.anchorMax = Vector2.one;
            slideRt.offsetMin = Vector2.zero;
            slideRt.offsetMax = Vector2.zero;

            var handleGo = new GameObject("Handle");
            handleGo.transform.SetParent(slideRt, false);
            RectTransform handleRt = handleGo.AddComponent<RectTransform>();
            handleRt.anchorMin = Vector2.zero;
            handleRt.anchorMax = Vector2.one;
            handleRt.offsetMin = Vector2.zero;
            handleRt.offsetMax = Vector2.zero;
            Image handleImg = handleGo.AddComponent<Image>();
            handleImg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            handleImg.type = Image.Type.Sliced;
            handleImg.color = AlfaVanillaUiTheme.RimCyan;

            var scrollbar = sbGo.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handleRt;
            scrollbar.targetGraphic = handleImg;

            scrollRect.viewport = vpRt;
            scrollRect.content = _modalGridContentRt;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;

            _modalEmptyStateText = AlfaVanillaUiTheme.CreateTmpText(
                vpRt, "EmptyStateLabel",
                "No matching items stocked in ship-wide storage.\nUse [STAGING BUFFER (PDA)] or [DEPOSIT ALL] to load cargo.",
                20f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center, FontStyles.Normal, raycastTarget: false);
            _modalEmptyStateText.enableWordWrapping = true;

            _logisticsModalCanvasGo.SetActive(false);
        }

        private TMP_InputField CreateAlterraSearchInputField(
            RectTransform parent,
            Vector2 anchor,
            Vector2 anchoredPos,
            Vector2 size)
        {
            // Construct inactive first so TMP_InputField.OnEnable() finds wired textComponent/placeholder cleanly!
            var rootGo = new GameObject("SearchInputField");
            rootGo.SetActive(false);
            rootGo.transform.SetParent(parent, false);
            RectTransform rt = rootGo.AddComponent<RectTransform>();
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            Image bg = rootGo.AddComponent<Image>();
            bg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            bg.type = Image.Type.Sliced;
            bg.color = new Color(0.024f, 0.115f, 0.180f, 0.94f);
            bg.raycastTarget = true;

            var rimGo = new GameObject("Rim");
            rimGo.transform.SetParent(rt, false);
            RectTransform rimRt = rimGo.AddComponent<RectTransform>();
            rimRt.anchorMin = Vector2.zero;
            rimRt.anchorMax = Vector2.one;
            rimRt.offsetMin = Vector2.zero;
            rimRt.offsetMax = Vector2.zero;
            Image rimImg = rimGo.AddComponent<Image>();
            rimImg.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            rimImg.type = Image.Type.Sliced;
            rimImg.color = AlfaVanillaUiTheme.RimCyan;
            rimImg.raycastTarget = false;

            var textAreaGo = new GameObject("TextArea");
            textAreaGo.transform.SetParent(rt, false);
            RectTransform areaRt = textAreaGo.AddComponent<RectTransform>();
            areaRt.anchorMin = Vector2.zero;
            areaRt.anchorMax = Vector2.one;
            areaRt.offsetMin = new Vector2(16f, 6f);
            areaRt.offsetMax = new Vector2(-16f, -6f);
            textAreaGo.AddComponent<RectMask2D>();

            _searchPlaceholderText = AlfaVanillaUiTheme.CreateTmpText(
                areaRt, "Placeholder",
                AlfaLoc.Pick("Filter stocked items...", "搜索库存物资名称...", "Поиск по складу…"),
                17f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.MidlineLeft, FontStyles.Italic, raycastTarget: false);
            TextMeshProUGUI placeholderTmp = _searchPlaceholderText;

            TextMeshProUGUI inputTmp = AlfaVanillaUiTheme.CreateTmpText(
                areaRt, "Text",
                string.Empty,
                17.5f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.MidlineLeft, FontStyles.Normal, raycastTarget: false);

            var inputField = rootGo.AddComponent<TMP_InputField>();
            inputField.targetGraphic = bg;
            inputField.textViewport = areaRt;
            inputField.textComponent = inputTmp;
            inputField.placeholder = placeholderTmp;
            TMP_FontAsset font = AlfaVanillaUiTheme.GetSubnauticaTmpFont();
            if (font != null) inputField.fontAsset = font;
            inputField.pointSize = 17.5f;
            inputField.customCaretColor = true;
            inputField.caretColor = AlfaVanillaUiTheme.RimCyan;
            inputField.selectionColor = new Color(0.17f, 0.90f, 1.00f, 0.30f);
            inputField.restoreOriginalTextOnEscape = false;
            inputField.onValueChanged.AddListener(val =>
            {
                if (_suppressSearchCallback) return;
                _searchFilter = val ?? string.Empty;
                RefreshLogisticsModalUi(rebuildItems: true);
            });

            rootGo.SetActive(true);
            return inputField;
        }

        private static LogisticsHoverButton CreateModalButton(
            RectTransform parent,
            string name,
            string label,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size,
            Color idleFill,
            Color idleRim,
            float fontSize,
            Action onClick)
        {
            Image fill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                parent, name, idleFill, idleRim, out Image rim, raycastTarget: true);
            RectTransform rt = fill.rectTransform;
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            TextMeshProUGUI txt = AlfaVanillaUiTheme.CreateTmpText(
                rt, "Label", label, fontSize, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            var btn = fill.gameObject.AddComponent<LogisticsHoverButton>();
            btn.FillImage = fill;
            btn.RimImage = rim;
            btn.LabelText = txt;
            btn.IdleFill = idleFill;
            btn.HoverFill = AlfaVanillaUiTheme.CardHoverFill;
            btn.IdleRim = idleRim;
            btn.HoverRim = AlfaVanillaUiTheme.RimHoverBright;
            btn.OnClicked = onClick;
            btn.ApplyVisual();
            return btn;
        }

        private LogisticsItemCardWidget CreateStockItemCardWidget(int index)
        {
            Image cardFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                _modalGridContentRt, $"StockItemCard_{index + 1:00}",
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform rt = cardFill.rectTransform;

            // Top-left 52x52 SpriteManager icon stack
            var iconSlot = new GameObject("IconSlot");
            iconSlot.transform.SetParent(rt, false);
            RectTransform iconRt = iconSlot.AddComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0f, 1f);
            iconRt.anchorMax = new Vector2(0f, 1f);
            iconRt.pivot = new Vector2(0f, 1f);
            iconRt.anchoredPosition = new Vector2(12f, -8f);
            iconRt.sizeDelta = new Vector2(54f, 54f);

            var bgGo = new GameObject("Bg");
            bgGo.transform.SetParent(iconRt, false);
            RectTransform bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0.5f, 0.5f);
            bgRt.anchorMax = new Vector2(0.5f, 0.5f);
            bgRt.sizeDelta = new Vector2(54f, 54f);
            Image bgImg = bgGo.AddComponent<Image>();
            bgImg.preserveAspect = true;
            bgImg.raycastTarget = false;

            var fgGo = new GameObject("Icon");
            fgGo.transform.SetParent(iconRt, false);
            RectTransform fgRt = fgGo.AddComponent<RectTransform>();
            fgRt.anchorMin = new Vector2(0.5f, 0.5f);
            fgRt.anchorMax = new Vector2(0.5f, 0.5f);
            fgRt.sizeDelta = new Vector2(50f, 50f);
            Image fgImg = fgGo.AddComponent<Image>();
            fgImg.preserveAspect = true;
            fgImg.raycastTarget = false;

            // Localized item name
            TextMeshProUGUI nameTmp = AlfaVanillaUiTheme.CreateTmpText(
                rt, "ItemName", "Item",
                19.5f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            nameTmp.rectTransform.anchorMin = new Vector2(0f, 1f);
            nameTmp.rectTransform.anchorMax = new Vector2(1f, 1f);
            nameTmp.rectTransform.pivot = new Vector2(0.5f, 1f);
            nameTmp.rectTransform.offsetMin = new Vector2(78f, -56f);
            nameTmp.rectTransform.offsetMax = new Vector2(-108f, -10f);

            // Cyan quantity pill ×{count}
            var qtyGo = new GameObject("QtyPill");
            qtyGo.transform.SetParent(rt, false);
            RectTransform qtyRt = qtyGo.AddComponent<RectTransform>();
            qtyRt.anchorMin = new Vector2(1f, 1f);
            qtyRt.anchorMax = new Vector2(1f, 1f);
            qtyRt.pivot = new Vector2(1f, 1f);
            qtyRt.anchoredPosition = new Vector2(-12f, -13f);
            qtyRt.sizeDelta = new Vector2(88f, 34f);
            Image qtyBg = qtyGo.AddComponent<Image>();
            qtyBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            qtyBg.type = Image.Type.Sliced;
            qtyBg.color = new Color(0.03f, 0.20f, 0.30f, 0.94f);
            qtyBg.raycastTarget = false;

            TextMeshProUGUI qtyTmp = AlfaVanillaUiTheme.CreateTmpText(
                qtyRt, "QtyText", "×1",
                17f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            var widget = new LogisticsItemCardWidget
            {
                Root = cardFill.gameObject,
                IconBg = bgImg,
                IconFg = fgImg,
                NameText = nameTmp,
                CountPillText = qtyTmp
            };

            // Bottom action strip: [ RETRIEVE 1× (Shift=10×) ]  [ RETRIEVE 5× ]  [ OPEN BAY (PDA) ]
            widget.BtnRetrieve1 = CreateModalButton(
                rt, "Btn_Retrieve1", AlfaLoc.Pick("RETRIEVE 1×", "提取 1×", "ВЗЯТЬ 1"),
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(12f, 9f), new Vector2(148f, 34f),
                new Color(0.04f, 0.21f, 0.32f, 0.92f), AlfaVanillaUiTheme.RimCyan,
                14f, () =>
                {
                    if (widget.BoundTechType == TechType.None) return;
                    int batch = (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) ? 10 : 1;
                    RetrieveItemToPlayer(widget.BoundTechType, batch, _uiOpenedFromExterior, _uiOpenedFromTopHatch);
                    RefreshLogisticsModalUi(rebuildItems: true);
                });

            widget.BtnRetrieve5 = CreateModalButton(
                rt, "Btn_Retrieve5", AlfaLoc.Pick("RETRIEVE 5×", "提取 5×", "ВЗЯТЬ 5"),
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(168f, 9f), new Vector2(148f, 34f),
                new Color(0.04f, 0.21f, 0.32f, 0.92f), AlfaVanillaUiTheme.RimCyan,
                14f, () =>
                {
                    if (widget.BoundTechType == TechType.None) return;
                    RetrieveItemToPlayer(widget.BoundTechType, 5, _uiOpenedFromExterior, _uiOpenedFromTopHatch);
                    RefreshLogisticsModalUi(rebuildItems: true);
                });

            widget.BtnOpenBayPda = CreateModalButton(
                rt, "Btn_OpenBayPda", AlfaLoc.Pick("OPEN BAY (PDA)", "打开所在货柜", "ЯЧЕЙКА (КПК)"),
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-12f, 9f), new Vector2(190f, 34f),
                new Color(0.06f, 0.32f, 0.26f, 0.92f), AlfaVanillaUiTheme.AccentEmerald,
                14f, () =>
                {
                    if (widget.BoundTechType == TechType.None) return;
                    StorageContainer bay = FindBayContainingTechType(widget.BoundTechType);
                    if (bay != null)
                    {
                        CloseUnifiedLogisticsUI();
                        AlfaSafePdaHelper.OpenStorageContainerDeferred(bay);
                    }
                });

            return widget;
        }

        private static string GetCategoryLabel(LogisticsCategoryFilter cat)
        {
            switch (cat)
            {
                case LogisticsCategoryFilter.OresMetals: return AlfaLoc.Pick("ORES & METALS", "矿石与金属", "РУДЫ И МЕТАЛЛЫ");
                case LogisticsCategoryFilter.CraftedMaterials: return AlfaLoc.Pick("CRAFTED MATS", "合成材料", "МАТЕРИАЛЫ");
                case LogisticsCategoryFilter.PowerAmmo: return AlfaLoc.Pick("POWER & AMMO", "能源与鱼雷", "ПИТАНИЕ И БОЕЗАПАС");
                case LogisticsCategoryFilter.ToolsEquipment: return AlfaLoc.Pick("TOOLS & MODS", "装备与模块", "ИНСТРУМЕНТЫ И МОДУЛИ");
                case LogisticsCategoryFilter.BioFood: return AlfaLoc.Pick("BIO & SUSTENANCE", "生物与饮食", "ОБРАЗЦЫ И ПРОВИЗИЯ");
                default: return AlfaLoc.Pick("ALL CARGO", "全部库存", "ВЕСЬ ГРУЗ");
            }
        }

        private void RefreshLogisticsModalUi(bool rebuildItems)
        {
            if (_logisticsModalCanvasGo == null || !_logisticsModalCanvasGo.activeSelf) return;

            if (_modalTitleText != null)
            {
                _modalTitleText.text = AlfaLoc.Pick(
                    "PROJECT 705 ALFA-CLASS  //  SMART LOGISTICS NETWORK",
                    "705 工程“阿尔法级”  //  全舰智能物流与 KUKA 机械臂仓储网", "ПРОЕКТ 705 «АЛЬФА»  //  ГРУЗОВАЯ СЕТЬ");
            }

            if (_modalAccessBadgeText != null)
            {
                _modalAccessBadgeText.text = _uiOpenedFromExterior
                    ? AlfaLoc.Pick("EXTERIOR HATCH", "艇外补给舱口", "НАРУЖНЫЙ ЛЮК")
                    : (_uiOpenedNearChute
                        ? AlfaLoc.Pick("AFT CHUTE", "后部气压传输井", "КОРМОВОЙ ШЛЮЗ")
                        : AlfaLoc.Pick("FORWARD WAREHOUSE", "前部物流终端", "НОСОВОЙ СКЛАД"));
            }

            int totalItems = GetTotalStoredItemCount();
            string kukaStateStr = AlfaLoc.FormatKukaState(CurrentArmState.ToString());
            if (_modalSubtitleText != null)
            {
                _modalSubtitleText.text = AlfaLoc.Pick(
                    $"30×3 Modular Bays  •  Stocked: {totalItems}  •  KUKA: {kukaStateStr}  •  [Shift+Click 1× = 10×]",
                    $"30×3 智能货柜  •  在库总量: {totalItems}  •  KUKA 机械臂: {kukaStateStr}  •  [按住 Shift 点 1× 提取 10×]", $"Ячейки: 30×3  •  На складе: {totalItems}  •  KUKA: {kukaStateStr}  •  Shift + щелчок: взять 10");
            }
            if (_modalStatusBannerText != null)
            {
                _modalStatusBannerText.text = _statusBanner;
            }
            if (_searchPlaceholderText != null)
            {
                _searchPlaceholderText.text = AlfaLoc.Pick("Filter stocked items...", "搜索库存物资名称...", "Поиск по складу…");
            }
            if (_btnPullPinned?.LabelText != null) _btnPullPinned.LabelText.text = AlfaLoc.Pick("PULL PINNED", "提取钉选配方", "ПО ЧЕРТЕЖАМ");
            if (_btnStagingBuffer?.LabelText != null) _btnStagingBuffer.LabelText.text = AlfaLoc.Pick("STAGING BUFFER", "KUKA 投料中转箱", "ПРИЁМНЫЙ БУФЕР");
            if (_btnDepositAll?.LabelText != null) _btnDepositAll.LabelText.text = AlfaLoc.Pick("DEPOSIT ALL", "一键存入全部", "СДАТЬ ВСЁ");
            if (_btnAutoSort?.LabelText != null) _btnAutoSort.LabelText.text = AlfaLoc.Pick("AUTO-SORT", "KUKA 自动归整", "СОРТИРОВАТЬ");

            for (int c = 0; c < _categoryPillButtons.Count; c++)
            {
                var btn = _categoryPillButtons[c];
                if (btn == null) continue;
                var cat = (LogisticsCategoryFilter)c;
                bool active = (_activeCategory == cat);
                btn.IdleFill = active ? AlfaVanillaUiTheme.CardActiveFill : AlfaVanillaUiTheme.CardIdleFill;
                btn.IdleRim = active ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.RimDim;
                if (btn.LabelText != null) btn.LabelText.text = GetCategoryLabel(cat);
                btn.ApplyVisual();
            }

            if (_searchInputField != null && !string.Equals(_searchInputField.text, _searchFilter, StringComparison.Ordinal))
            {
                _suppressSearchCallback = true;
                _searchInputField.text = _searchFilter ?? string.Empty;
                _suppressSearchCallback = false;
            }

            if (!rebuildItems) return;

            Dictionary<TechType, int> map = SearchShipInventory(_searchFilter);
            _sortedStockEntries.Clear();
            foreach (var kv in map)
            {
                if (!MatchesLogisticsCategory(kv.Key, _activeCategory)) continue;
                _sortedStockEntries.Add(kv);
            }
            _sortedStockEntries.Sort((a, b) =>
            {
                int cmp = b.Value.CompareTo(a.Value);
                return cmp != 0 ? cmp : string.Compare(GetFriendlyItemName(a.Key), GetFriendlyItemName(b.Key), StringComparison.OrdinalIgnoreCase);
            });

            int count = _sortedStockEntries.Count;
            if (_modalEmptyStateText != null)
            {
                _modalEmptyStateText.text = AlfaLoc.Pick(
                    "No matching items stocked in ship-wide storage.\nUse [STAGING BUFFER], [DEPOSIT ALL], or switch category filter above.",
                    "当前筛选条件下暂无在库物资。\n可使用上方【KUKA 投料中转箱】、【一键存入全部】或切换分类标签。", "На складе нет подходящих предметов.\nСмените фильтр или пополните склад через приёмный буфер.");
                _modalEmptyStateText.gameObject.SetActive(count == 0);
            }

            while (_itemCardPool.Count < count)
            {
                _itemCardPool.Add(CreateStockItemCardWidget(_itemCardPool.Count));
            }

            bool canOpenBay = CanOpenIndividualBayPda();
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            for (int i = 0; i < _itemCardPool.Count; i++)
            {
                LogisticsItemCardWidget card = _itemCardPool[i];
                if (i < count)
                {
                    TechType tt = _sortedStockEntries[i].Key;
                    int qty = _sortedStockEntries[i].Value;
                    card.BoundTechType = tt;
                    if (!card.Root.activeSelf) card.Root.SetActive(true);
                    if (card.IconBg != null) card.IconBg.sprite = AlfaVanillaUiTheme.GetTechBackgroundSprite(tt);
                    if (card.IconFg != null) card.IconFg.sprite = AlfaVanillaUiTheme.GetTechSprite(tt);
                    if (card.NameText != null) card.NameText.text = GetFriendlyItemName(tt);
                    if (card.CountPillText != null) card.CountPillText.text = $"×{qty}";
                    if (card.BtnRetrieve1?.LabelText != null)
                        card.BtnRetrieve1.LabelText.text = shiftHeld ? AlfaLoc.Pick("RETRIEVE 10×", "提取 10×", "ВЗЯТЬ 10") : AlfaLoc.Pick("RETRIEVE 1×", "提取 1×", "ВЗЯТЬ 1");
                    if (card.BtnRetrieve5?.LabelText != null)
                        card.BtnRetrieve5.LabelText.text = AlfaLoc.Pick("RETRIEVE 5×", "提取 5×", "ВЗЯТЬ 5");
                    if (card.BtnOpenBayPda?.LabelText != null)
                        card.BtnOpenBayPda.LabelText.text = AlfaLoc.Pick("OPEN BAY (PDA)", "打开所在货柜", "ЯЧЕЙКА (КПК)");
                    card.BtnOpenBayPda?.SetInteractable(canOpenBay);
                }
                else
                {
                    card.BoundTechType = TechType.None;
                    if (card.Root.activeSelf) card.Root.SetActive(false);
                }
            }
        }

        private static string GetFriendlyItemName(TechType tt)
        {
            if (tt == TechType.None) return "None";
            try
            {
                string key = tt.AsString();
                if (Language.main != null && !string.IsNullOrEmpty(key))
                {
                    string loc = Language.main.Get(key);
                    if (!string.IsNullOrEmpty(loc) && loc != key) return loc;
                }
            }
            catch { }

            string raw = tt.ToString();
            var sb = new System.Text.StringBuilder(raw.Length + 4);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(raw[i - 1])) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        public string GetDiagnosticsSummary()
        {
            return $"BuiltInLockers={BuiltInLockers.Count} ({TiersPerLocker} tiers, Drawers={DrawerCount}, BoundDoors={BoundLockerDoorCount}/{TotalCompartments}, Joints={BoundArticulatedJointCount}/12, OpenDoors={ActiveDoorOpenCount}, DoorCycles={CompletedDoorCycles}, ClipViolations={ArmClippingViolations}), TotalStorages={GetAllShipStorages().Count}, StoredItems={GetTotalStoredItemCount()}, KukaState={CurrentArmState}, HoldingCargo={IsHoldingCargoVisual}, ArmTravel={ArmTravelDistanceTotal:F2}m, ChuteState={CurrentChuteState}, ChuteDeliveries={CompletedChuteDeliveries}";
        }
    }
    // Serialized component presence distinguishes cloned procedural geometry
    // from a model author's own cargo asset. It owns no materials itself.
    internal sealed class ProceduralCargoPod : MonoBehaviour { }
}

