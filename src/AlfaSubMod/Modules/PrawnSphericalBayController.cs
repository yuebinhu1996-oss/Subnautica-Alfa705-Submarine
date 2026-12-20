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
    /// Project 705 Alfa-Class D=5.8m Prawn Suit Spherical Docking Bay (X=50..56m, centered at X=53.0m):
    /// - Detects approaching Exosuit below X=53m
    /// - Sequences the 3-door double-hull pressure lock:
    ///     1. Outer Fairing Petals (Pivot_Prawn_Drop_Hatch_Petal_L / R)
    ///     2. Thick 220mm Inner Sphere Blast Gate (Pivot_Prawn_Inner_Blast_Gate)
    ///     3. 200mm Reactor-to-Prawn Tunnel Vault Gate (Pivot_Reactor_Tunnel_Vault_Gate, interlocked dry!)
    /// - Animates 4 Extended Cyclops Docking Claw Arms latching onto the Prawn Suit
    /// - Auto-recharges Prawn Suit from NuclearPowerGridSystem & auto-repairs with Docking Bay Repair module
    /// - Provides annular catwalk terminals for Prawn Upgrade/Arm-Swap, Prawn Storage, and Board/Undock Drop
    /// - Cleanly drops/undocks with 2.5s temporary Physics.IgnoreCollision safety window
    /// </summary>
    public class PrawnSphericalBayController : MonoBehaviour
    {
        public enum BaySequenceState
        {
            IdleEmpty,
            OpeningOuterPetals,
            OpeningInnerBlastGate,
            CapturingPrawn,
            LatchingFourArms,
            SealingBottomLock,
            OpeningVaultGate,
            DockedReady,
            ClosingVaultGateForDrop,
            OpeningBottomForDrop,
            ReleasingPrawn,
            ClosingAfterDrop
        }

        public const float ApproachDetectRadius = 6.2f;
        public const float UndockColliderIgnoreSeconds = 2.5f;
        public const float RechargeRatePerSecond = 25f;
        public const float RepairRatePerSecond = 18f;
        public const float UnifiedPrawnCatwalkY = -1.26f;
        public const float BasePrawnDockCenterY = -0.55f;
        public const float MinSafeDockedPrawnSoleY = -2.55f;
        public const float MaxSafeDockedPrawnCrownY = 1.85f;
        public const float GlideBeaconMaxRangeMeters = 110f;
        public const float MaxSafeClampPistonSlide = 0.48f;

        private sealed class AlfaRackIssuedArmTag : MonoBehaviour { }

        private sealed class AlfaPrawnBayHandTarget : HandTarget, IHandTarget
        {
            private static string DefaultHoverText => AlfaLoc.Pick("Interact", "交互", "Взаимодействовать");
            public Func<string> DynamicHoverText;
            public Func<string> DynamicSubscript;
            public Action OnLeftClick;
            public Action OnReloadPressed;
            public HandReticle.IconType Icon = HandReticle.IconType.Hand;

            public override void Awake()
            {
                base.Awake();
                isValidHandTarget = true;
            }

            public void OnHandHover(GUIHand hand)
            {
                if (HandReticle.main != null)
                {
                    string mainTxt = DynamicHoverText != null ? DynamicHoverText() : DefaultHoverText;
                    string subTxt = DynamicSubscript != null ? DynamicSubscript() : string.Empty;
                    HandReticle.main.SetText(HandReticle.TextType.Hand, mainTxt ?? string.Empty, false, GameInput.Button.LeftHand);
                    HandReticle.main.SetText(HandReticle.TextType.HandSubscript, subTxt ?? string.Empty, false, GameInput.Button.None);
                    HandReticle.main.SetIcon(Icon, 1f);
                }

                if (OnReloadPressed != null)
                {
                    bool rDown = Input.GetKeyDown(KeyCode.R);
                    try { rDown |= GameInput.GetButtonDown(GameInput.Button.Reload); } catch { }
                    if (rDown)
                    {
                        OnReloadPressed.Invoke();
                    }
                }
            }

            public void OnHandClick(GUIHand hand)
            {
                OnLeftClick?.Invoke();
            }
        }

        [Header("Single Conformal Bottom Gate & Spacecraft Dual-Door Airlock Pivots (auto-discovered if null)")]
        public Transform outerPetalLeft;
        public Transform outerPetalRight;
        public Transform innerBlastGate;
        public Transform reactorAirlockFwdLeftGate;
        public Transform reactorAirlockFwdGate;
        public Transform reactorTunnelVaultGate;
        public Transform reactorAirlockAftRightGate;

        [Header("Docking Anchors & 4 Extended Claw Arms")]
        public Transform prawnDockCenter;
        public Transform prawnApproachPoint;
        public Transform[] dockingClawArms = new Transform[4];

        // State & References
        private Quaternion _petalLBaseRot = Quaternion.identity;
        private Quaternion _petalRBaseRot = Quaternion.identity;
        private Quaternion _innerGateBaseRot = Quaternion.identity;
        private Vector3 _innerGateBasePos;
        private Quaternion _airlockFwdLeftBaseRot = Quaternion.identity;
        private Quaternion _airlockFwdGateBaseRot = Quaternion.identity;
        private Quaternion _vaultGateBaseRot = Quaternion.identity;
        private Quaternion _airlockAftRightBaseRot = Quaternion.identity;
        private readonly Quaternion[] _clawBaseRots = new Quaternion[4];
        private float _airlockManualFwdTarget = 0f;
        private float _airlockManualAftTarget = 0f;
        private float _c09FwdOpenDuration;
        private float _c09FwdFarDuration;
        private float _c09AftOpenDuration;
        private float _c09AftFarDuration;
        private Collider _c09AirlockLeafTriggerFwd;
        private Collider _c09AirlockLeafTriggerAft;

        private AlfaSubController _sub;
        private LogisticsArmSystem _logisticsSystem;
        private NuclearPowerGridSystem _powerGrid;
        private UpgradeConsoleSystem _upgradeConsole;
        private Exosuit _capturingExosuit;
        private Exosuit _lastUndockedExosuit;
        private bool _releasedSuitMustLeaveApproach;
        private Quaternion _savedLeftArmRot = Quaternion.identity;
        private Quaternion _savedRightArmRot = Quaternion.identity;
        private bool _hasSavedArmRots;

        private float _sequenceTimer;
        private float _approachScanTimer;
        private float _undockCooldownTimer;
        private float _showcasePoseHoldTimer;
        private bool _initialized;
        private bool _officialArmsRequested;
        private BaseUpgradeConsoleGeometry _nativeVehicleConsole;
        private Exosuit _nativeConsoleVehicle;
        private float _nativeConsoleRefresh;
        private readonly List<GameObject> _mountedOfficialRackArms = new List<GameObject>(4);
        private readonly Collider[] _individualRackArmTriggers = new Collider[4];
        private bool _armSwapBusy;
        private bool _lastSyncedDockedState;
        private BaySequenceState _lastSyncedBayState = BaySequenceState.IdleEmpty;
        private string _lastSyncedLanguage;
        private bool _hasSyncedConsoleStateOnce;
        private bool _hasBuiltWallUguiScreens;

        // [B2-06] Ventral Glide-Slope Beacon (3 pooled holographic rings: 5.2m -> 3.6m -> 2.2m, 0 colliders, 0 material leaks)
        private GameObject _glideBeaconRoot;
        private readonly Transform[] _glideRingTransforms = new Transform[3];
        private readonly MeshRenderer[] _glideRingRenderers = new MeshRenderer[3];
        private readonly Mesh[] _glideRingMeshes = new Mesh[3];
        private Material _glideBeaconMat;
        private MaterialPropertyBlock _glideBeaconMpb;
        private readonly Transform[] _moonpoolSideArms = new Transform[4];
        private readonly Transform[] _moonpoolElbowJoints = new Transform[4];
        private readonly Transform[] _moonpoolWristJoints = new Transform[4];
        private readonly Transform[] _moonpoolClampPistons = new Transform[4];
        private readonly Transform[] _moonpoolPistonRods = new Transform[4];
        private readonly Quaternion[] _moonpoolSideArmBaseRots = new Quaternion[4];
        private readonly Quaternion[] _moonpoolElbowBaseRots = new Quaternion[4];
        private readonly Quaternion[] _moonpoolWristBaseRots = new Quaternion[4];
        private readonly Vector3[] _moonpoolClampBasePos = new Vector3[4];
        private readonly Vector3[] _moonpoolPistonRodBaseScale = new Vector3[4];
        private bool _hasMoonpoolSideArmPivots;
        private bool _hasMultiJointMoonpoolArms;
        // P1-04 (#543): Physical watertight seal colliders for both C-09 Spacecraft Airlock Vestibule doors
        private BoxCollider _c09AirlockSealFwd;
        private BoxCollider _c09AirlockSealAft;
        // Iter 27 + USER-FIX-110: Dynamic docked Prawn vertical clearance calibration & 3 WorldSpace uGUI wall screens
        private float _dockedLocalOffsetY;
        private float _dockedShoulderClampSlide;
        private float _wallScreenHudTimer;
        private Collider _dockedPrawnBoardTrigger;
        private float _seatedInputGraceTimer;
        private bool _wasPlayerInBayPrawn;
        private readonly RaycastHit[] _seabedCheckHits = new RaycastHit[16];

        // NEXT-36 & NEXT-18: Bottom Blast Gate Personnel Ingress/Egress, Walkable Safety Deck & Aft Straight Boarding Ladder
        private BoxCollider _bottomGateWalkDeckCollider;
        private Collider _bottomGateExteriorTrigger;
        private Collider _bottomGateInteriorTrigger;
        private Collider _bottomGateInteriorPanelTrigger;
        private Collider _fallbackBoardingLadderBottomTrigger;
        private Collider _fallbackBoardingLadderTopTrigger;
        private GameObject _proceduralBoardingLadderRoot;
        private Material _proceduralLadderTiMat;
        private Material _proceduralLadderCyanMat;
        private bool _isPersonnelGateTransiting;
        private bool _isBoardingLadderClimbing;
        private float _lastPersonnelGateInteractTime = -10f;

        public bool IsPersonnelTransitActive => _isPersonnelGateTransiting || _isBoardingLadderClimbing;
        public bool IsBottomWalkDeckActive => _bottomGateWalkDeckCollider != null && _bottomGateWalkDeckCollider.enabled;

        // WorldSpace uGUI Screen 1: WallHUD_Storage (980x620px)
        private TextMeshProUGUI _storageHeaderTitleText;
        private Image _storageStatusPillBg;
        private TextMeshProUGUI _storageStatusPillText;
        private Image _storageCapFillBar;
        private TextMeshProUGUI _storageSlotsLabel;
        private TextMeshProUGUI _storageSubNoteLabel;
        private TextMeshProUGUI _storageFooterPromptText;
        private readonly StoragePreviewCell[] _storagePreviewCells = new StoragePreviewCell[8];

        // WorldSpace uGUI Screen 2: WallHUD_Status (980x620px)
        private TextMeshProUGUI _statusHeaderTitleText;
        private Image _statusPillBg;
        private TextMeshProUGUI _statusPillText;
        private Image _statusCenterRingImg;
        private Image _statusCenterExosuitIcon;
        private TextMeshProUGUI _statusClampBadgeText;
        private Image _statusHullRadialFill;
        private TextMeshProUGUI _statusHullValueText;
        private TextMeshProUGUI _statusHullCaptionText;
        private Image _statusPowerRadialFill;
        private TextMeshProUGUI _statusPowerValueText;
        private TextMeshProUGUI _statusPowerCaptionText;
        private TextMeshProUGUI _statusFooterPromptText;

        // WorldSpace uGUI Screen 3: WallHUD_Upgrade (1180x700px)
        private TextMeshProUGUI _upgradeHeaderTitleText;
        private Image _upgradeStatusPillBg;
        private TextMeshProUGUI _upgradeStatusPillText;
        private TextMeshProUGUI _upgradeFooterPromptText;
        private ArmCardBinding _leftArmCard;
        private ArmCardBinding _rightArmCard;
        private readonly ModuleSocketBinding[] _moduleSockets = new ModuleSocketBinding[6];

        // Zero-GC scratch lists for 4 Hz WorldSpace uGUI refresh
        private readonly List<KeyValuePair<TechType, int>> _scratchCargoItems = new List<KeyValuePair<TechType, int>>(16);
        private readonly List<TechType> _scratchModuleTechs = new List<TechType>(8);

        public int OfficialVanillaArmsMountedCount => _mountedOfficialRackArms.Count;
        public int VanillaBayTerminalsMountedCount { get; private set; }
        public float DockedPrawnLowestSubY { get; private set; }
        public float DockedPrawnHighestSubY { get; private set; }
        public float ArmExtendOutOfHatch01 { get; private set; }
        public bool HasMultiJointMoonpoolArms => _hasMultiJointMoonpoolArms;

        // Animated mechanical progress [0..1]
        public float OuterPetalsOpen01 { get; private set; }
        public float InnerBlastGateOpen01 { get; private set; }
        public float ReactorAirlockFwdGateOpen01 { get; private set; } = 0f; // USER-FIX-97: Starts closed by default
        public float ReactorVaultGateOpen01 { get; private set; } = 0f;      // USER-FIX-97: Starts closed by default
        public float FourArmsLatch01 { get; private set; }
        public bool HasDualDoorAirlockVestibule => reactorAirlockFwdGate != null && reactorTunnelVaultGate != null;
        public bool AutoCloseSuspended { get; private set; }

        public void SetAutoCloseSuspended(bool suspended) => AutoCloseSuspended = suspended;

        // Public Telemetry & Test Hooks
        public BaySequenceState State { get; private set; } = BaySequenceState.IdleEmpty;
        public Exosuit DockedPrawn { get; private set; }
        public Exosuit LastUndockedExosuit => _lastUndockedExosuit;
        public bool HasDockedPrawn => DockedPrawn != null;
        private string _pendingDockedUid;
        private float _nextDockRestoreAttempt;
        internal bool HasSavedDockedPrawn => HasDockedPrawn || _pendingDockedUid != null;
        internal string SavedDockedPrawnUid => HasDockedPrawn ? GetDockedPrawnUid() : _pendingDockedUid ?? string.Empty;

        internal void RestoreSavedDock(bool occupied, string uid)
        {
            _pendingDockedUid = occupied ? uid ?? string.Empty : null;
            TryRestoreSavedDock();
        }

        private void TryRestoreSavedDock()
        {
            if (_pendingDockedUid == null) return;
            _nextDockRestoreAttempt = Time.unscaledTime + 1f;
            if (DockedPrawn != null)
            {
                _pendingDockedUid = null;
                return;
            }
            Exosuit saved = null;
            if (_pendingDockedUid.Length != 0)
            {
                if (UniqueIdentifier.TryGetIdentifier(_pendingDockedUid, out UniqueIdentifier id) && id)
                    saved = id.GetComponent<Exosuit>();
            }
            else
            {
                // Legacy records without an ID can only claim an unambiguous native child.
                var children = GetComponentsInChildren<Exosuit>(true);
                if (children.Length == 1) saved = children[0];
            }
            if (!saved || !saved.gameObject.activeInHierarchy) return;
            var owner = saved.GetComponentInParent<SubRoot>();
            if (owner && owner.transform != transform) return;
            ForceDockImmediateForShowcase(saved);
        }
        public bool IsPrawnDocked => DockedPrawn != null;
        public float TotalEnergyTransferredToPrawn { get; private set; }
        public float TotalHealthRepairedOnPrawn { get; private set; }
        public int DockedCountTotal { get; private set; }
        public int UndockedCountTotal { get; private set; }

        public event Action<Exosuit> OnPrawnDocked;
        public event Action<Exosuit> OnPrawnUndocked;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _sub = GetComponent<AlfaSubController>();
            _logisticsSystem = GetComponent<LogisticsArmSystem>() ?? GetComponentInChildren<LogisticsArmSystem>(true);
            _powerGrid = GetComponent<NuclearPowerGridSystem>() ?? GetComponentInChildren<NuclearPowerGridSystem>(true);
            _upgradeConsole = GetComponent<UpgradeConsoleSystem>() ?? GetComponentInChildren<UpgradeConsoleSystem>(true);

            DiscoverPivotsAndAnchors();
            EnsureC09AirlockSealColliders();
            EnsureFourExtendedClawArms();
            EnsureVentralGlideSlopeBeacon();
            EnsureBottomGatePersonnelAccessAndBoardingLadder();
            CreateCatwalkTerminals();
            EnsureFlushWallScreensAndStatusOverlays();
            ApplyMechanicalAnimations();
            TryStartOfficialVanillaRackArms();
        }

        /// <summary>
        /// P1-04 (#543) + NEXT-20: Builds solid Layer-0 physical seal colliders for both lowered Z=-1.26m C-09
        /// Spacecraft Airlock Vestibule doors (Z=-18.92 Fwd & recessed Z=-20.08 Aft, clear height Y=[-1.26..+0.87m]).
        /// </summary>
        private IEnumerator MountNativeVehicleConsole()
        {
            if (transform.Find("PrawnBay_VehicleUpgradeConsole") != null) yield break;
            GameObject piece = null;
            yield return AlfaVanillaReuseLibrary.LoadBasePiecePrefabAsync(Base.Piece.MoonpoolUpgradeConsoleShort, p => piece = p);
            if (piece == null)
                yield return AlfaVanillaReuseLibrary.LoadBasePiecePrefabAsync(Base.Piece.MoonpoolUpgradeConsole, p => piece = p);
            var source = piece != null ? piece.GetComponentInChildren<BaseUpgradeConsoleGeometry>(true) : null;
            if (source == null || source.fabricator == null || source.subNameInput == null)
            {
                Debug.LogWarning("[Alfa] Native moonpool upgrade console geometry unavailable.");
                yield break;
            }
            var mount = new GameObject("PrawnBay_VehicleUpgradeConsole").transform;
            mount.SetParent(transform, false);
            mount.localPosition = new Vector3(0.92f, 0.03f, -25.70f);
            mount.localRotation = Quaternion.LookRotation(new Vector3(0.33f, 0f, -0.94f));
            var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(source.gameObject, mount, "Vanilla_VehicleUpgradeConsole");
            var console = clone.GetComponent<BaseUpgradeConsoleGeometry>();
            // Keep the native crafter, naming/color input and vehicle status panel. This bay
            // supplies its own docking state rather than a Base.Face and VehicleDockingBay.
            console.enabled = false;
            var logic = clone.GetComponent<CrafterLogic>() ?? clone.AddComponent<CrafterLogic>();
            console.fabricator.crafterLogic = logic; // Crafter.Awake reads this serialized reference.
            console.fabricator.powerRelay = GetComponent<PowerRelay>();
            var uiFacing = clone.transform.InverseTransformDirection(console.subNameInput.transform.forward);
            var up = clone.transform.InverseTransformDirection(console.subNameInput.transform.up);
            clone.transform.localRotation = Quaternion.Inverse(Quaternion.LookRotation(uiFacing, up));
            if (!AlfaVanillaReuseLibrary.FitCloneToBox(clone, mount, new Vector3(1.65f, 1.35f, 0.46f)))
            {
                Destroy(mount.gameObject);
                yield break;
            }
            _nativeVehicleConsole = console;
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
            clone.SetActive(true);
            SyncVehicleConsole(true);
        }

        private void SyncVehicleConsole(bool force)
        {
            if (_nativeVehicleConsole == null) return;
            if (force || _nativeConsoleVehicle != DockedPrawn)
            {
                _nativeConsoleVehicle = DockedPrawn;
                _nativeVehicleConsole.subNameInput.SetTarget(DockedPrawn != null ? DockedPrawn.subName : null);
                force = true;
            }
            if (force || Time.unscaledTime >= _nativeConsoleRefresh)
            {
                _nativeConsoleRefresh = Time.unscaledTime + 1f;
                if (_nativeVehicleConsole.infoPanel != null)
                    _nativeVehicleConsole.infoPanel.text = _nativeVehicleConsole.GetVehicleInfo(DockedPrawn);
            }
        }

        private void EnsureC09AirlockSealColliders()
        {
            _c09AirlockSealFwd = CreateOrFindAirlockSeal("C09_AirlockSeal_Fwd", new Vector3(0f, -0.20f, -18.92f));
            _c09AirlockSealAft = CreateOrFindAirlockSeal("C09_AirlockSeal_Aft", new Vector3(0f, -0.20f, -20.08f));
            if (_c09AirlockSealFwd != null) _c09AirlockSealFwd.enabled = ReactorAirlockFwdGateOpen01 < 0.5f;
            if (_c09AirlockSealAft != null) _c09AirlockSealAft.enabled = ReactorVaultGateOpen01 < 0.5f;
        }

        private BoxCollider CreateOrFindAirlockSeal(string name, Vector3 localPos)
        {
            Transform existing = transform.Find(name);
            GameObject go = existing != null ? existing.gameObject : new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            go.layer = 0;
            BoxCollider bc = go.GetComponent<BoxCollider>() ?? go.AddComponent<BoxCollider>();
            bc.isTrigger = false;
            bc.center = Vector3.zero;
            bc.size = new Vector3(1.20f, 2.20f, 0.20f);
            return bc;
        }

        private void OnEnable()
        {
            if (_initialized)
            {
                TryStartOfficialVanillaRackArms();
            }
        }

        private void OnDisable()
        {
            if (!gameObject.activeInHierarchy) _officialArmsRequested = false;
        }

        private void TryStartOfficialVanillaRackArms()
        {
            if (!_officialArmsRequested && gameObject.activeInHierarchy)
            {
                _officialArmsRequested = true;
                StartCoroutine(MountOfficialVanillaPrawnArmsRoutine());
                StartCoroutine(MountVanillaBayTerminalsAndClampTrimRoutine());
                StartCoroutine(MountNativeVehicleConsole());
            }
        }

        /// <summary>
        /// Iter 27 Flush Wall-Screen Architecture + Wave 3 Vanilla Clamp Trim (R-29):
        /// - Eliminates ALL bulky floor-standing console pedestals (both custom white hooded pedestals and floor-standing
        ///   Vanilla_CyclopsStorageTerminal / Vanilla_MoonpoolUpgradeConsole) so the 360-deg Prawn Bay catwalk is 100% clear!
        /// - Mounts crisp live status header overlays onto the 3 flush curved-wall touchscreens (with procedural flush wall-panel
        ///   fallback if running against an older un-repacked AlfaSubAssets.bin), and keeps Moonpool clamp jaw tip accents!
        /// </summary>
        private IEnumerator MountVanillaBayTerminalsAndClampTrimRoutine()
        {
            EnsureFlushWallScreensAndStatusOverlays();

            // R-29: Optional Moonpool clamp jaw tip accent on our 4 telescopic clamp heads (keeping 5.65m kinematics intact!)
            GameObject moonpoolPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(
                AlfaVanillaReuseLibrary.Keys.BaseMoonpool, p => moonpoolPrefab = p);
            if (moonpoolPrefab == null)
            {
                yield return AlfaVanillaReuseLibrary.LoadBasePiecePrefabAsync(Base.Piece.Moonpool, p => moonpoolPrefab = p);
            }
            if (moonpoolPrefab != null)
            {
                Transform jawNode = AlfaVanillaReuseLibrary.FindDeepChild(moonpoolPrefab.transform, "arm_claw")
                                 ?? AlfaVanillaReuseLibrary.FindDeepChild(moonpoolPrefab.transform, "Clamp")
                                 ?? AlfaVanillaReuseLibrary.FindDeepChild(moonpoolPrefab.transform, "claw");
                if (jawNode != null)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (_moonpoolClampPistons[i] == null) continue;
                        if (_moonpoolClampPistons[i].Find($"VanillaMoonpoolJawTrim_{i + 1}") != null) continue;
                        var tipAnchor = new GameObject($"VanillaMoonpoolJawTrim_{i + 1}");
                        tipAnchor.transform.SetParent(_moonpoolClampPistons[i], false);
                        // USER-FIX-71/73 (#534 REV-2): Anchor vanilla jaw trim directly at Clamp pivot (0mm detachment!)
                        tipAnchor.transform.localPosition = Vector3.zero;
                        var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(jawNode.gameObject, tipAnchor.transform, $"Vanilla_MoonpoolClampTip_{i + 1}");
                        if (clone != null)
                        {
                            AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: false);
                            clone.transform.localPosition = Vector3.zero;
                            clone.transform.localRotation = Quaternion.identity;
                            clone.SetActive(true);
                            if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, tipAnchor.transform, new Vector3(0.32f, 0.24f, 0.24f)))
                            {
                                AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                                VanillaBayTerminalsMountedCount++;
                            }
                            else
                            {
                                Destroy(clone);
                            }
                        }
                    }
                }
            }
        }

        private sealed class StoragePreviewCell
        {
            public Image CardFill;
            public Image CardRim;
            public Image IconBg;
            public Image IconFg;
            public TextMeshProUGUI NameText;
            public GameObject QtyPillRoot;
            public TextMeshProUGUI QtyText;
        }

        private sealed class ArmCardBinding
        {
            public Image CardFill;
            public Image CardRim;
            public Image IconBg;
            public Image IconFg;
            public TextMeshProUGUI MountHeaderText;
            public TextMeshProUGUI ArmNameText;
            public TextMeshProUGUI StateSubText;
        }

        private sealed class ModuleSocketBinding
        {
            public GameObject Root;
            public Image CardFill;
            public Image CardRim;
            public Image IconBg;
            public Image IconFg;
            public TextMeshProUGUI SlotTitleText;
            public TextMeshProUGUI ModuleNameText;
        }

        private void EnsureFlushWallScreensAndStatusOverlays()
        {
            // Hide any legacy floor-standing console pedestals if an older asset bundle is loaded
            string[] legacyFloorPedestals =
            {
                "Cyclops_PrawnBay_StatusTerminal_White",
                "Cyclops_PrawnBay_StatusTerminal_Trim",
                "Cyclops_PrawnBay_StatusTerminal_Screen",
                "Cyclops_PrawnBay_StatusTerminal_Charge",
                "Cyclops_PrawnBay_StatusTerminal_Levers",
                "Prawn_Upgrade_Terminal",
                "Prawn_Terminal_Display",
                "Prawn_Storage_Terminal_Placeholder",
                "Prawn_Upgrade_Console_Placeholder",
                "Alfa_VanillaPrawnBayTerminals"
            };
            for (int i = 0; i < legacyFloorPedestals.Length; i++)
            {
                var oldTf = NuclearPowerGridSystem.FindDeepChild(transform, legacyFloorPedestals[i]);
                if (oldTf != null) oldTf.gameObject.SetActive(false);
            }

            if (_hasBuiltWallUguiScreens) return;
            _hasBuiltWallUguiScreens = true;

            Transform hudRoot = transform.Find("Alfa_PrawnWallScreenHUD") ?? new GameObject("Alfa_PrawnWallScreenHUD").transform;
            hudRoot.SetParent(transform, false);

            // Keep baked Prawn_WallScreen_* MeshRenderers active behind our WorldSpace uGUI Canvases (preserving COLLIDE-5X hasUiPrawn!)
            bool hasBakedWallScreens = NuclearPowerGridSystem.FindDeepChild(transform, "Prawn_WallScreen_Storage") != null;
            Material bezelMat = null;
            Material screenMat = null;
            Material cyanMat = null;
            if (!hasBakedWallScreens)
            {
                bezelMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.86f, 0.90f, 0.94f), transparent: false);
                screenMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.04f, 0.14f, 0.22f), transparent: false,
                    glowColor: new Color(0.10f, 0.78f, 0.96f), glowStrength: 1.25f);
                cyanMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.12f, 0.85f, 1.0f), transparent: false,
                    glowColor: new Color(0.14f, 0.90f, 1.0f), glowStrength: 1.50f);
            }

            // 1. WallHUD_Storage (+1.937f, +0.200f, -21.063f), Euler(9f, -135f, 0f), 980x620px
            RectTransform storageCanvasRt = CreateBayWallCanvasMount(
                hudRoot, "WallHUD_Storage",
                new Vector3(+1.937f, +0.200f, -21.063f),
                Quaternion.Euler(9f, -135f, 0f),
                new Vector2(0.98f, 0.62f),
                hasBakedWallScreens, bezelMat, screenMat, cyanMat);
            BuildWallStorageUguiScreen(storageCanvasRt);

            // 2. WallHUD_Status (-1.937f, +0.200f, -21.063f), Euler(9f, +135f, 0f), 980x620px
            RectTransform statusCanvasRt = CreateBayWallCanvasMount(
                hudRoot, "WallHUD_Status",
                new Vector3(-1.937f, +0.200f, -21.063f),
                Quaternion.Euler(9f, +135f, 0f),
                new Vector2(0.98f, 0.62f),
                hasBakedWallScreens, bezelMat, screenMat, cyanMat);
            BuildWallStatusUguiScreen(statusCanvasRt);

            // 3. WallHUD_Upgrade (-2.740f, +0.200f, -23.000f), Euler(9f, +90f, 0f), 1180x700px
            RectTransform upgradeCanvasRt = CreateBayWallCanvasMount(
                hudRoot, "WallHUD_Upgrade",
                new Vector3(-2.740f, +0.200f, -23.000f),
                Quaternion.Euler(9f, +90f, 0f),
                new Vector2(1.18f, 0.70f),
                hasBakedWallScreens, bezelMat, screenMat, cyanMat);
            BuildWallUpgradeUguiScreen(upgradeCanvasRt);

            _hasSyncedConsoleStateOnce = false;
            SyncVanillaBayConsoleStatusText();
        }

        private RectTransform CreateBayWallCanvasMount(
            Transform hudRoot,
            string mountName,
            Vector3 localPos,
            Quaternion inwardLookRot,
            Vector2 meterSize,
            bool hasBakedWallScreens,
            Material bezelMat,
            Material screenMat,
            Material cyanMat)
        {
            var panelGo = new GameObject(mountName);
            panelGo.transform.SetParent(hudRoot, false);
            panelGo.transform.localPosition = localPos;
            panelGo.transform.localRotation = inwardLookRot;

            if (!hasBakedWallScreens)
            {
                CreateClawPart(panelGo.transform, "FlushBezel", PrimitiveType.Cube,
                    new Vector3(0f, 0f, -0.018f), Vector3.zero, new Vector3(meterSize.x + 0.12f, meterSize.y + 0.12f, 0.036f), bezelMat);
                CreateClawPart(panelGo.transform, "FlushOLED", PrimitiveType.Cube,
                    new Vector3(0f, 0f, -0.002f), Vector3.zero, new Vector3(meterSize.x, meterSize.y, 0.012f), screenMat);
                CreateClawPart(panelGo.transform, "TopCyanAccent", PrimitiveType.Cube,
                    new Vector3(0f, meterSize.y * 0.5f + 0.038f, 0.004f), Vector3.zero, new Vector3(meterSize.x * 0.78f, 0.014f, 0.008f), cyanMat);
            }

            var canvasGo = new GameObject($"{mountName}_WorldSpaceCanvas");
            canvasGo.transform.SetParent(panelGo.transform, false);
            canvasGo.transform.localPosition = new Vector3(0f, 0f, +0.014f);
            canvasGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.001f;

            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.overrideSorting = true;
            canvas.sortingOrder = 5;

            var cg = canvasGo.AddComponent<CanvasGroup>();
            cg.interactable = false;
            cg.blocksRaycasts = false;
            cg.alpha = 1f;

            RectTransform rt = canvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(meterSize.x * 1000f, meterSize.y * 1000f);
            return rt;
        }

        private static RectTransform BuildBayScreenScaffold(
            RectTransform canvasRt,
            string headerTitle,
            string footerPrompt,
            out TextMeshProUGUI headerTitleOut,
            out Image statusPillBg,
            out TextMeshProUGUI statusPillText,
            out TextMeshProUGUI footerPromptTmp)
        {
            // Deep high-opacity Alterra glass frame so underlying baked screen texture never bleeds through!
            Image outerFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                canvasRt, "AlterraScreenFrame",
                new Color(0.018f, 0.090f, 0.145f, 0.98f), AlfaVanillaUiTheme.RimCyan,
                out _, raycastTarget: false);
            RectTransform frameRt = outerFill.rectTransform;
            frameRt.offsetMin = new Vector2(8f, 8f);
            frameRt.offsetMax = new Vector2(-8f, -8f);

            // Header bar (top 78px)
            Image hdrFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                frameRt, "HeaderBar",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform hdrRt = hdrFill.rectTransform;
            hdrRt.anchorMin = new Vector2(0f, 1f);
            hdrRt.anchorMax = new Vector2(1f, 1f);
            hdrRt.pivot = new Vector2(0.5f, 1f);
            hdrRt.anchoredPosition = new Vector2(0f, -12f);
            hdrRt.sizeDelta = new Vector2(-24f, 74f);

            headerTitleOut = AlfaVanillaUiTheme.CreateTmpText(
                hdrRt, "Title", headerTitle,
                22f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            headerTitleOut.rectTransform.offsetMin = new Vector2(20f, 0f);
            headerTitleOut.rectTransform.offsetMax = new Vector2(-216f, 0f);

            var pillGo = new GameObject("StatePill");
            pillGo.transform.SetParent(hdrRt, false);
            RectTransform pillRt = pillGo.AddComponent<RectTransform>();
            pillRt.anchorMin = new Vector2(1f, 0.5f);
            pillRt.anchorMax = new Vector2(1f, 0.5f);
            pillRt.pivot = new Vector2(1f, 0.5f);
            pillRt.anchoredPosition = new Vector2(-16f, 0f);
            pillRt.sizeDelta = new Vector2(182f, 44f);
            statusPillBg = pillGo.AddComponent<Image>();
            statusPillBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            statusPillBg.type = Image.Type.Sliced;
            statusPillBg.color = AlfaVanillaUiTheme.CardIdleFill;
            statusPillBg.raycastTarget = false;

            statusPillText = AlfaVanillaUiTheme.CreateTmpText(
                pillRt, "PillLabel", "STANDBY",
                18f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            // Footer bar (bottom 60px)
            Image ftrFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                frameRt, "FooterBar",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform ftrRt = ftrFill.rectTransform;
            ftrRt.anchorMin = new Vector2(0f, 0f);
            ftrRt.anchorMax = new Vector2(1f, 0f);
            ftrRt.pivot = new Vector2(0.5f, 0f);
            ftrRt.anchoredPosition = new Vector2(0f, 12f);
            ftrRt.sizeDelta = new Vector2(-24f, 58f);

            footerPromptTmp = AlfaVanillaUiTheme.CreateTmpText(
                ftrRt, "FooterPrompt", footerPrompt,
                19.5f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            // Body content area between header and footer
            var bodyGo = new GameObject("BodyArea");
            bodyGo.transform.SetParent(frameRt, false);
            RectTransform bodyRt = bodyGo.AddComponent<RectTransform>();
            bodyRt.anchorMin = Vector2.zero;
            bodyRt.anchorMax = Vector2.one;
            bodyRt.offsetMin = new Vector2(16f, 82f);
            bodyRt.offsetMax = new Vector2(-16f, -98f);
            return bodyRt;
        }

        private void BuildWallStorageUguiScreen(RectTransform canvasRt)
        {
            RectTransform bodyRt = BuildBayScreenScaffold(
                canvasRt,
                AlfaLoc.Get("Alfa_Prawn_StorageHeader"),
                AlfaLoc.Pick("[LMB] OPEN CARGO (PDA)  •  [R] OFFLOAD ALL TO SMART LOGISTICS", "[左键] 打开货舱 (PDA)  •  [R] 一键转入智能物流仓", "[ЛКМ] ОТКРЫТЬ ТРЮМ (КПК)  •  [R] ВЫГРУЗИТЬ ВСЁ НА СКЛАД"),
                out _storageHeaderTitleText,
                out _storageStatusPillBg,
                out _storageStatusPillText,
                out _storageFooterPromptText);

            // Left column: VehicleStorageModule icon + capacity fill bar + "{used} / {capacity} SLOTS"
            Image leftCard = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                bodyRt, "StorageCapacityCard",
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform leftRt = leftCard.rectTransform;
            leftRt.anchorMin = new Vector2(0f, 0f);
            leftRt.anchorMax = new Vector2(0f, 1f);
            leftRt.pivot = new Vector2(0f, 0.5f);
            leftRt.offsetMin = Vector2.zero;
            leftRt.offsetMax = new Vector2(292f, 0f);

            var modBgGo = new GameObject("ModuleBg");
            modBgGo.transform.SetParent(leftRt, false);
            RectTransform modBgRt = modBgGo.AddComponent<RectTransform>();
            modBgRt.anchorMin = new Vector2(0.5f, 1f);
            modBgRt.anchorMax = new Vector2(0.5f, 1f);
            modBgRt.pivot = new Vector2(0.5f, 1f);
            modBgRt.anchoredPosition = new Vector2(0f, -28f);
            modBgRt.sizeDelta = new Vector2(138f, 138f);
            Image modBgImg = modBgGo.AddComponent<Image>();
            modBgImg.sprite = AlfaVanillaUiTheme.GetTechBackgroundSprite(TechType.VehicleStorageModule);
            modBgImg.preserveAspect = true;
            modBgImg.raycastTarget = false;

            var modFgGo = new GameObject("ModuleIcon");
            modFgGo.transform.SetParent(modBgRt, false);
            RectTransform modFgRt = modFgGo.AddComponent<RectTransform>();
            modFgRt.anchorMin = new Vector2(0.5f, 0.5f);
            modFgRt.anchorMax = new Vector2(0.5f, 0.5f);
            modFgRt.sizeDelta = new Vector2(122f, 122f);
            Image modFgImg = modFgGo.AddComponent<Image>();
            modFgImg.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.VehicleStorageModule);
            modFgImg.preserveAspect = true;
            modFgImg.raycastTarget = false;

            // Capacity bar track + filled bar
            var barTrackGo = new GameObject("CapacityBarTrack");
            barTrackGo.transform.SetParent(leftRt, false);
            RectTransform barTrackRt = barTrackGo.AddComponent<RectTransform>();
            barTrackRt.anchorMin = new Vector2(0.5f, 0f);
            barTrackRt.anchorMax = new Vector2(0.5f, 0f);
            barTrackRt.pivot = new Vector2(0.5f, 0f);
            barTrackRt.anchoredPosition = new Vector2(0f, 146f);
            barTrackRt.sizeDelta = new Vector2(242f, 26f);
            Image barTrackImg = barTrackGo.AddComponent<Image>();
            barTrackImg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            barTrackImg.type = Image.Type.Sliced;
            barTrackImg.color = new Color(0.015f, 0.075f, 0.120f, 0.95f);
            barTrackImg.raycastTarget = false;

            var barFillGo = new GameObject("CapacityBarFill");
            barFillGo.transform.SetParent(barTrackRt, false);
            RectTransform barFillRt = barFillGo.AddComponent<RectTransform>();
            barFillRt.anchorMin = Vector2.zero;
            barFillRt.anchorMax = Vector2.one;
            barFillRt.offsetMin = new Vector2(3f, 3f);
            barFillRt.offsetMax = new Vector2(-3f, -3f);
            _storageCapFillBar = barFillGo.AddComponent<Image>();
            _storageCapFillBar.sprite = AlfaVanillaUiTheme.GetSceneProgressBarSprite();
            _storageCapFillBar.type = Image.Type.Filled;
            _storageCapFillBar.fillMethod = Image.FillMethod.Horizontal;
            _storageCapFillBar.fillOrigin = (int)Image.OriginHorizontal.Left;
            _storageCapFillBar.fillAmount = 0f;
            _storageCapFillBar.color = AlfaVanillaUiTheme.RimCyan;
            _storageCapFillBar.raycastTarget = false;

            _storageSlotsLabel = AlfaVanillaUiTheme.CreateTmpText(
                leftRt, "SlotsCountLabel", "0 / 24 SLOTS",
                25f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
            _storageSlotsLabel.rectTransform.anchorMin = new Vector2(0f, 0f);
            _storageSlotsLabel.rectTransform.anchorMax = new Vector2(1f, 0f);
            _storageSlotsLabel.rectTransform.pivot = new Vector2(0.5f, 0f);
            _storageSlotsLabel.rectTransform.offsetMin = new Vector2(10f, 84f);
            _storageSlotsLabel.rectTransform.offsetMax = new Vector2(-10f, 130f);

            _storageSubNoteLabel = AlfaVanillaUiTheme.CreateTmpText(
                leftRt, "StorageSubNote", "CARGO HOLD STANDBY",
                16.5f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
            _storageSubNoteLabel.rectTransform.anchorMin = new Vector2(0f, 0f);
            _storageSubNoteLabel.rectTransform.anchorMax = new Vector2(1f, 0f);
            _storageSubNoteLabel.rectTransform.pivot = new Vector2(0.5f, 0f);
            _storageSubNoteLabel.rectTransform.offsetMin = new Vector2(10f, 28f);
            _storageSubNoteLabel.rectTransform.offsetMax = new Vector2(-10f, 74f);

            // Right 4x2 live item preview grid (up to 8 item cells)
            var gridGo = new GameObject("CargoPreviewGrid_4x2");
            gridGo.transform.SetParent(bodyRt, false);
            RectTransform gridRt = gridGo.AddComponent<RectTransform>();
            gridRt.anchorMin = Vector2.zero;
            gridRt.anchorMax = Vector2.one;
            gridRt.offsetMin = new Vector2(308f, 0f);
            gridRt.offsetMax = Vector2.zero;

            var grid = gridGo.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(146f, 204f);
            grid.spacing = new Vector2(12f, 14f);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 4;
            grid.childAlignment = TextAnchor.MiddleCenter;

            for (int i = 0; i < 8; i++)
            {
                Image cellFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                    gridRt, $"CargoCell_{i + 1}",
                    AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimDim,
                    out Image cellRim, raycastTarget: false);
                RectTransform cellRt = cellFill.rectTransform;

                var bgGo = new GameObject("Bg");
                bgGo.transform.SetParent(cellRt, false);
                RectTransform bgRt = bgGo.AddComponent<RectTransform>();
                bgRt.anchorMin = new Vector2(0.5f, 1f);
                bgRt.anchorMax = new Vector2(0.5f, 1f);
                bgRt.pivot = new Vector2(0.5f, 1f);
                bgRt.anchoredPosition = new Vector2(0f, -18f);
                bgRt.sizeDelta = new Vector2(84f, 84f);
                Image bgImg = bgGo.AddComponent<Image>();
                bgImg.preserveAspect = true;
                bgImg.raycastTarget = false;

                var fgGo = new GameObject("Icon");
                fgGo.transform.SetParent(bgRt, false);
                RectTransform fgRt = fgGo.AddComponent<RectTransform>();
                fgRt.anchorMin = new Vector2(0.5f, 0.5f);
                fgRt.anchorMax = new Vector2(0.5f, 0.5f);
                fgRt.sizeDelta = new Vector2(74f, 74f);
                Image fgImg = fgGo.AddComponent<Image>();
                fgImg.preserveAspect = true;
                fgImg.raycastTarget = false;

                TextMeshProUGUI itemTmp = AlfaVanillaUiTheme.CreateTmpText(
                    cellRt, "ItemLabel", "EMPTY",
                    15f, AlfaVanillaUiTheme.TextMuted,
                    TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
                itemTmp.rectTransform.anchorMin = new Vector2(0f, 0f);
                itemTmp.rectTransform.anchorMax = new Vector2(1f, 0f);
                itemTmp.rectTransform.offsetMin = new Vector2(8f, 52f);
                itemTmp.rectTransform.offsetMax = new Vector2(-8f, 92f);

                var qtyGo = new GameObject("QtyPill");
                qtyGo.transform.SetParent(cellRt, false);
                RectTransform qtyRt = qtyGo.AddComponent<RectTransform>();
                qtyRt.anchorMin = new Vector2(0.5f, 0f);
                qtyRt.anchorMax = new Vector2(0.5f, 0f);
                qtyRt.pivot = new Vector2(0.5f, 0f);
                qtyRt.anchoredPosition = new Vector2(0f, 12f);
                qtyRt.sizeDelta = new Vector2(92f, 32f);
                Image qtyBg = qtyGo.AddComponent<Image>();
                qtyBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
                qtyBg.type = Image.Type.Sliced;
                qtyBg.color = new Color(0.03f, 0.22f, 0.32f, 0.94f);
                qtyBg.raycastTarget = false;

                TextMeshProUGUI qtyTmp = AlfaVanillaUiTheme.CreateTmpText(
                    qtyRt, "QtyText", "×1",
                    16f, AlfaVanillaUiTheme.TextCyan,
                    TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

                _storagePreviewCells[i] = new StoragePreviewCell
                {
                    CardFill = cellFill,
                    CardRim = cellRim,
                    IconBg = bgImg,
                    IconFg = fgImg,
                    NameText = itemTmp,
                    QtyPillRoot = qtyGo,
                    QtyText = qtyTmp
                };
            }
        }

        private void BuildWallStatusUguiScreen(RectTransform canvasRt)
        {
            RectTransform bodyRt = BuildBayScreenScaffold(
                canvasRt,
                AlfaLoc.Get("Alfa_Prawn_StatusHeader"),
                AlfaLoc.Pick("CLICK SCREEN TO BOARD & LAUNCH EXOSUIT", "点击屏幕登机并向下弹射海虾号", "НАЖМИТЕ НА ЭКРАН, ЧТОБЫ СЕСТЬ В «КРАБ» И ВЫЙТИ ИЗ ДОКА"),
                out _statusHeaderTitleText,
                out _statusPillBg,
                out _statusPillText,
                out _statusFooterPromptText);

            // Left Radial360 Gauge: HULL INTEGRITY
            BuildRadialTelemetryGauge(
                bodyRt, "HullIntegrityGauge", AlfaLoc.Pick("HULL INTEGRITY", "机甲壳体完整度", "ПРОЧНОСТЬ КОРПУСА"),
                new Vector2(-304f, 18f),
                out _statusHullRadialFill, out _statusHullValueText, out _statusHullCaptionText);

            // Right Radial360 Gauge: POWER CELLS
            BuildRadialTelemetryGauge(
                bodyRt, "PowerCellsGauge", AlfaLoc.Pick("POWER CELLS", "动力电池电量", "ЭНЕРГОЯЧЕЙКИ"),
                new Vector2(+304f, 18f),
                out _statusPowerRadialFill, out _statusPowerValueText, out _statusPowerCaptionText);

            // Center Exosuit Emblem inside glowing Alterra ring + bottom clamp status pill
            var centerGo = new GameObject("ExosuitCenterEmblem");
            centerGo.transform.SetParent(bodyRt, false);
            RectTransform centerRt = centerGo.AddComponent<RectTransform>();
            centerRt.anchorMin = new Vector2(0.5f, 0.5f);
            centerRt.anchorMax = new Vector2(0.5f, 0.5f);
            centerRt.pivot = new Vector2(0.5f, 0.5f);
            centerRt.anchoredPosition = new Vector2(0f, 34f);
            centerRt.sizeDelta = new Vector2(224f, 224f);

            var discGo = new GameObject("InnerDisc");
            discGo.transform.SetParent(centerRt, false);
            RectTransform discRt = discGo.AddComponent<RectTransform>();
            discRt.anchorMin = new Vector2(0.5f, 0.5f);
            discRt.anchorMax = new Vector2(0.5f, 0.5f);
            discRt.sizeDelta = new Vector2(184f, 184f);
            Image discImg = discGo.AddComponent<Image>();
            discImg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            discImg.color = AlfaVanillaUiTheme.CardIdleFill;
            discImg.preserveAspect = true;
            discImg.raycastTarget = false;

            var ringGo = new GameObject("OuterGlowRing");
            ringGo.transform.SetParent(centerRt, false);
            RectTransform ringRt = ringGo.AddComponent<RectTransform>();
            ringRt.anchorMin = new Vector2(0.5f, 0.5f);
            ringRt.anchorMax = new Vector2(0.5f, 0.5f);
            ringRt.sizeDelta = new Vector2(218f, 218f);
            _statusCenterRingImg = ringGo.AddComponent<Image>();
            _statusCenterRingImg.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _statusCenterRingImg.color = AlfaVanillaUiTheme.RimCyan;
            _statusCenterRingImg.preserveAspect = true;
            _statusCenterRingImg.raycastTarget = false;

            var exoIconGo = new GameObject("ExosuitIcon");
            exoIconGo.transform.SetParent(centerRt, false);
            RectTransform exoRt = exoIconGo.AddComponent<RectTransform>();
            exoRt.anchorMin = new Vector2(0.5f, 0.5f);
            exoRt.anchorMax = new Vector2(0.5f, 0.5f);
            exoRt.sizeDelta = new Vector2(142f, 142f);
            _statusCenterExosuitIcon = exoIconGo.AddComponent<Image>();
            _statusCenterExosuitIcon.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.Exosuit);
            _statusCenterExosuitIcon.preserveAspect = true;
            _statusCenterExosuitIcon.raycastTarget = false;

            var clampPillGo = new GameObject("ClampStatusPill");
            clampPillGo.transform.SetParent(bodyRt, false);
            RectTransform clampRt = clampPillGo.AddComponent<RectTransform>();
            clampRt.anchorMin = new Vector2(0.5f, 0f);
            clampRt.anchorMax = new Vector2(0.5f, 0f);
            clampRt.pivot = new Vector2(0.5f, 0f);
            clampRt.anchoredPosition = new Vector2(0f, 12f);
            clampRt.sizeDelta = new Vector2(368f, 48f);
            Image clampBg = clampPillGo.AddComponent<Image>();
            clampBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            clampBg.type = Image.Type.Sliced;
            clampBg.color = AlfaVanillaUiTheme.CardIdleFill;
            clampBg.raycastTarget = false;

            _statusClampBadgeText = AlfaVanillaUiTheme.CreateTmpText(
                clampRt, "ClampStatusText", "AUTO-CAPTURE SONAR ARMED",
                17.5f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
        }

        private static void BuildRadialTelemetryGauge(
            RectTransform parent,
            string name,
            string caption,
            Vector2 anchoredOffset,
            out Image radialFill,
            out TextMeshProUGUI valueText,
            out TextMeshProUGUI captionText)
        {
            var holder = new GameObject(name);
            holder.transform.SetParent(parent, false);
            RectTransform rt = holder.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredOffset;
            rt.sizeDelta = new Vector2(250f, 290f);

            var trackGo = new GameObject("RingTrack");
            trackGo.transform.SetParent(rt, false);
            RectTransform trackRt = trackGo.AddComponent<RectTransform>();
            trackRt.anchorMin = new Vector2(0.5f, 1f);
            trackRt.anchorMax = new Vector2(0.5f, 1f);
            trackRt.pivot = new Vector2(0.5f, 1f);
            trackRt.anchoredPosition = new Vector2(0f, -8f);
            trackRt.sizeDelta = new Vector2(216f, 216f);
            Image trackImg = trackGo.AddComponent<Image>();
            trackImg.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            trackImg.color = new Color(0.08f, 0.30f, 0.42f, 0.48f);
            trackImg.preserveAspect = true;
            trackImg.raycastTarget = false;

            var fillGo = new GameObject("RingFill");
            fillGo.transform.SetParent(trackRt, false);
            RectTransform fillRt = fillGo.AddComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            radialFill = fillGo.AddComponent<Image>();
            radialFill.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            radialFill.type = Image.Type.Filled;
            radialFill.fillMethod = Image.FillMethod.Radial360;
            radialFill.fillOrigin = (int)Image.Origin360.Top;
            radialFill.fillClockwise = true;
            radialFill.fillAmount = 1f;
            radialFill.color = AlfaVanillaUiTheme.AccentEmerald;
            radialFill.preserveAspect = true;
            radialFill.raycastTarget = false;

            valueText = AlfaVanillaUiTheme.CreateTmpText(
                trackRt, "PercentValue", "--%",
                38f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            captionText = AlfaVanillaUiTheme.CreateTmpText(
                rt, "GaugeCaption", caption,
                19f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Bottom, FontStyles.Bold, raycastTarget: false);
            captionText.rectTransform.anchorMin = new Vector2(0f, 0f);
            captionText.rectTransform.anchorMax = new Vector2(1f, 0f);
            captionText.rectTransform.offsetMin = new Vector2(0f, 8f);
            captionText.rectTransform.offsetMax = new Vector2(0f, 48f);
        }

        private void BuildWallUpgradeUguiScreen(RectTransform canvasRt)
        {
            RectTransform bodyRt = BuildBayScreenScaffold(
                canvasRt,
                AlfaLoc.Get("Alfa_Prawn_UpgradeHeader"),
                AlfaLoc.Pick("CLICK SCREEN FOR MODULES (PDA)  •  AIM AT STARBOARD RACK TO SWAP ARMS", "点击屏幕管理升级模块 (PDA)  •  瞄准右舷挂架左键/R换装机械臂", "НАЖМИТЕ НА ЭКРАН ДЛЯ ВЫБОРА МОДУЛЕЙ (КПК)  •  СМЕНА РУК — НА ПРАВОЙ СТОЙКЕ"),
                out _upgradeHeaderTitleText,
                out _upgradeStatusPillBg,
                out _upgradeStatusPillText,
                out _upgradeFooterPromptText);

            // Top row: Left & Right Installed Arm Cards (2 x 556x204px)
            _leftArmCard = CreateInstalledArmCard(
                bodyRt, "LeftArmCard", "PORT ARM MOUNT (LEFT)",
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0f));
            _rightArmCard = CreateInstalledArmCard(
                bodyRt, "RightArmCard", "STARBOARD ARM MOUNT (RIGHT)",
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0f));

            // Bottom row: Installed Upgrade Module Sockets (up to 6 sockets)
            var socketsRowGo = new GameObject("UpgradeModuleSocketsRow");
            socketsRowGo.transform.SetParent(bodyRt, false);
            RectTransform rowRt = socketsRowGo.AddComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0f, 0f);
            rowRt.anchorMax = new Vector2(1f, 0f);
            rowRt.pivot = new Vector2(0.5f, 0f);
            rowRt.anchoredPosition = Vector2.zero;
            rowRt.sizeDelta = new Vector2(0f, 276f);

            var hLayout = socketsRowGo.AddComponent<HorizontalLayoutGroup>();
            hLayout.spacing = 14f;
            hLayout.padding = new RectOffset(4, 4, 4, 4);
            hLayout.childAlignment = TextAnchor.MiddleCenter;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = true;
            hLayout.childForceExpandHeight = true;

            for (int i = 0; i < _moduleSockets.Length; i++)
            {
                Image sockFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                    rowRt, $"ModuleSocket_{i + 1}",
                    AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimDim,
                    out Image sockRim, raycastTarget: false);
                RectTransform sockRt = sockFill.rectTransform;

                TextMeshProUGUI slotTitle = AlfaVanillaUiTheme.CreateTmpText(
                    sockRt, "SlotHeader", $"MOD {i + 1:00}",
                    16f, AlfaVanillaUiTheme.TextCyan,
                    TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
                slotTitle.rectTransform.anchorMin = new Vector2(0f, 1f);
                slotTitle.rectTransform.anchorMax = new Vector2(1f, 1f);
                slotTitle.rectTransform.offsetMin = new Vector2(6f, -38f);
                slotTitle.rectTransform.offsetMax = new Vector2(-6f, -8f);

                var bgGo = new GameObject("Bg");
                bgGo.transform.SetParent(sockRt, false);
                RectTransform bgRt = bgGo.AddComponent<RectTransform>();
                bgRt.anchorMin = new Vector2(0.5f, 0.5f);
                bgRt.anchorMax = new Vector2(0.5f, 0.5f);
                bgRt.anchoredPosition = new Vector2(0f, 14f);
                bgRt.sizeDelta = new Vector2(96f, 96f);
                Image bgImg = bgGo.AddComponent<Image>();
                bgImg.preserveAspect = true;
                bgImg.raycastTarget = false;

                var fgGo = new GameObject("Icon");
                fgGo.transform.SetParent(bgRt, false);
                RectTransform fgRt = fgGo.AddComponent<RectTransform>();
                fgRt.anchorMin = new Vector2(0.5f, 0.5f);
                fgRt.anchorMax = new Vector2(0.5f, 0.5f);
                fgRt.sizeDelta = new Vector2(84f, 84f);
                Image fgImg = fgGo.AddComponent<Image>();
                fgImg.preserveAspect = true;
                fgImg.raycastTarget = false;

                TextMeshProUGUI modName = AlfaVanillaUiTheme.CreateTmpText(
                    sockRt, "ModuleName", "EMPTY",
                    15.5f, AlfaVanillaUiTheme.TextMuted,
                    TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
                modName.enableWordWrapping = true;
                modName.rectTransform.anchorMin = new Vector2(0f, 0f);
                modName.rectTransform.anchorMax = new Vector2(1f, 0f);
                modName.rectTransform.offsetMin = new Vector2(8f, 10f);
                modName.rectTransform.offsetMax = new Vector2(-8f, 68f);

                _moduleSockets[i] = new ModuleSocketBinding
                {
                    Root = sockFill.gameObject,
                    CardFill = sockFill,
                    CardRim = sockRim,
                    IconBg = bgImg,
                    IconFg = fgImg,
                    SlotTitleText = slotTitle,
                    ModuleNameText = modName
                };
            }
        }

        private static ArmCardBinding CreateInstalledArmCard(
            RectTransform parent,
            string name,
            string mountTitle,
            Vector2 anchor,
            Vector2 pivot,
            Vector2 anchoredPos)
        {
            Image fill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                parent, name,
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                out Image rim, raycastTarget: false);
            RectTransform rt = fill.rectTransform;
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(556f, 206f);

            var bgGo = new GameObject("ArmBg");
            bgGo.transform.SetParent(rt, false);
            RectTransform bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.5f);
            bgRt.anchorMax = new Vector2(0f, 0.5f);
            bgRt.pivot = new Vector2(0f, 0.5f);
            bgRt.anchoredPosition = new Vector2(24f, 0f);
            bgRt.sizeDelta = new Vector2(124f, 124f);
            Image bgImg = bgGo.AddComponent<Image>();
            bgImg.preserveAspect = true;
            bgImg.raycastTarget = false;

            var fgGo = new GameObject("ArmIcon");
            fgGo.transform.SetParent(bgRt, false);
            RectTransform fgRt = fgGo.AddComponent<RectTransform>();
            fgRt.anchorMin = new Vector2(0.5f, 0.5f);
            fgRt.anchorMax = new Vector2(0.5f, 0.5f);
            fgRt.sizeDelta = new Vector2(110f, 110f);
            Image fgImg = fgGo.AddComponent<Image>();
            fgImg.preserveAspect = true;
            fgImg.raycastTarget = false;

            TextMeshProUGUI hdrTmp = AlfaVanillaUiTheme.CreateTmpText(
                rt, "MountHeader", mountTitle,
                17f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            hdrTmp.rectTransform.offsetMin = new Vector2(168f, 126f);
            hdrTmp.rectTransform.offsetMax = new Vector2(-20f, -20f);

            TextMeshProUGUI armTmp = AlfaVanillaUiTheme.CreateTmpText(
                rt, "ArmName", "STANDBY",
                25f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            armTmp.rectTransform.offsetMin = new Vector2(168f, 64f);
            armTmp.rectTransform.offsetMax = new Vector2(-20f, -72f);

            TextMeshProUGUI subTmp = AlfaVanillaUiTheme.CreateTmpText(
                rt, "ArmSubState", "AWAITING EXOSUIT DOCK",
                16.5f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.MidlineLeft, FontStyles.Normal, raycastTarget: false);
            subTmp.rectTransform.offsetMin = new Vector2(168f, 22f);
            subTmp.rectTransform.offsetMax = new Vector2(-20f, -134f);

            return new ArmCardBinding
            {
                CardFill = fill,
                CardRim = rim,
                IconBg = bgImg,
                IconFg = fgImg,
                MountHeaderText = hdrTmp,
                ArmNameText = armTmp,
                StateSubText = subTmp
            };
        }

        private void SyncVanillaBayConsoleStatusText()
        {
            bool docked = HasDockedPrawn && DockedPrawn != null;
            string currentLanguage = Language.main?.GetCurrentLanguage();
            Color pillBgCol = docked
                ? new Color(0.06f, 0.36f, 0.28f, 0.94f)
                : AlfaVanillaUiTheme.CardIdleFill;
            Color pillTxtCol = docked
                ? AlfaVanillaUiTheme.AccentEmerald
                : AlfaVanillaUiTheme.TextMuted;
            string pillStr = docked
                ? AlfaLoc.Pick("● DOCKED", "● 已锁紧", "● ПРИСТЫКОВАН")
                : AlfaLoc.Pick("STANDBY", "待命空置", "ОЖИДАНИЕ");

            // 1. Update WallHUD_Storage
            if (_storageHeaderTitleText != null) _storageHeaderTitleText.text = AlfaLoc.Get("Alfa_Prawn_StorageHeader");
            if (_storageFooterPromptText != null)
            {
                _storageFooterPromptText.text = AlfaLoc.Pick(
                    "[LMB] OPEN CARGO (PDA)  •  [R] OFFLOAD ALL TO SMART LOGISTICS",
                    "[左键] 打开货舱 (PDA)  •  [R] 一键转入智能物流仓", "[ЛКМ] ОТКРЫТЬ ТРЮМ (КПК)  •  [R] ВЫГРУЗИТЬ ВСЁ НА СКЛАД");
            }
            if (_storageStatusPillBg != null) _storageStatusPillBg.color = pillBgCol;
            if (_storageStatusPillText != null)
            {
                _storageStatusPillText.text = pillStr;
                _storageStatusPillText.color = pillTxtCol;
            }
            RefreshStorageWallScreen(docked);

            // 2. Update WallHUD_Status
            if (_statusHeaderTitleText != null) _statusHeaderTitleText.text = AlfaLoc.Get("Alfa_Prawn_StatusHeader");
            if (_statusHullCaptionText != null) _statusHullCaptionText.text = AlfaLoc.Pick("HULL INTEGRITY", "机甲壳体完整度", "ПРОЧНОСТЬ КОРПУСА");
            if (_statusPowerCaptionText != null) _statusPowerCaptionText.text = AlfaLoc.Pick("POWER CELLS", "动力电池电量", "ЭНЕРГОЯЧЕЙКИ");
            if (_statusFooterPromptText != null)
            {
                _statusFooterPromptText.text = docked
                    ? AlfaLoc.Pick("CLICK SCREEN TO BOARD & LAUNCH EXOSUIT", "点击屏幕登机并向下弹射海虾号", "НАЖМИТЕ НА ЭКРАН, ЧТОБЫ СЕСТЬ В «КРАБ» И ВЫЙТИ ИЗ ДОКА")
                    : AlfaLoc.Pick("APPROACH BELOW STERN BAY IN EXOSUIT TO AUTO-DOCK", "驾驶海虾号靠近艇尾下方自动捕获入坞", "ДЛЯ АВТОСТЫКОВКИ ПОДВЕДИТЕ «КРАБ» ПОД КОРМОВОЙ ДОК");
            }
            if (_statusPillBg != null) _statusPillBg.color = pillBgCol;
            if (_statusPillText != null)
            {
                _statusPillText.text = pillStr;
                _statusPillText.color = pillTxtCol;
            }
            RefreshStatusWallScreen(docked);

            // 3. Update WallHUD_Upgrade
            if (_upgradeHeaderTitleText != null) _upgradeHeaderTitleText.text = AlfaLoc.Get("Alfa_Prawn_UpgradeHeader");
            if (_upgradeFooterPromptText != null)
            {
                _upgradeFooterPromptText.text = AlfaLoc.Pick(
                    "CLICK SCREEN FOR MODULES (PDA)  •  AIM AT STARBOARD RACK TO SWAP ARMS",
                    "点击屏幕管理升级模块 (PDA)  •  瞄准右舷挂架左键/R换装机械臂", "НАЖМИТЕ НА ЭКРАН ДЛЯ ВЫБОРА МОДУЛЕЙ (КПК)  •  СМЕНА РУК — НА ПРАВОЙ СТОЙКЕ");
            }
            if (_upgradeStatusPillBg != null) _upgradeStatusPillBg.color = pillBgCol;
            if (_upgradeStatusPillText != null)
            {
                _upgradeStatusPillText.text = pillStr;
                _upgradeStatusPillText.color = pillTxtCol;
            }
            RefreshUpgradeWallScreen(docked);

            _lastSyncedDockedState = docked;
            _lastSyncedBayState = State;
            _lastSyncedLanguage = currentLanguage;
            _hasSyncedConsoleStateOnce = true;
        }

        private void RefreshStorageWallScreen(bool docked)
        {
            _scratchCargoItems.Clear();
            int usedSlots = 0;
            int totalSlots = 24;

            if (docked && DockedPrawn.storageContainer != null && DockedPrawn.storageContainer.container != null)
            {
                ItemsContainer container = DockedPrawn.storageContainer.container;
                totalSlots = Mathf.Max(1, container.sizeX * container.sizeY);
                var types = container.GetItemTypes();
                for (int t = 0; t < types.Count; t++)
                {
                    TechType tt = types[t];
                    var items = container.GetItems(tt);
                    if (items == null || items.Count == 0) continue;
                    _scratchCargoItems.Add(new KeyValuePair<TechType, int>(tt, items.Count));
                    for (int k = 0; k < items.Count; k++)
                    {
                        InventoryItem ii = items[k];
                        if (ii != null) usedSlots += Mathf.Max(1, ii.width * ii.height);
                    }
                }
            }

            float fill01 = docked && totalSlots > 0 ? Mathf.Clamp01(usedSlots / (float)totalSlots) : 0f;
            if (_storageCapFillBar != null)
            {
                _storageCapFillBar.fillAmount = fill01;
                _storageCapFillBar.color = fill01 > 0.88f
                    ? AlfaVanillaUiTheme.AccentAmber
                    : AlfaVanillaUiTheme.RimCyan;
            }
            if (_storageSlotsLabel != null)
            {
                _storageSlotsLabel.text = docked
                    ? AlfaLoc.Pick($"{usedSlots} / {totalSlots} SLOTS", $"{usedSlots} / {totalSlots} 格容量", $"ЯЧЕЙКИ: {usedSlots} / {totalSlots}")
                    : AlfaLoc.Pick("0 / 24 SLOTS", "0 / 24 格容量", "ЯЧЕЙКИ: 0 / 24");
                _storageSlotsLabel.color = docked ? AlfaVanillaUiTheme.TextBright : AlfaVanillaUiTheme.TextMuted;
            }
            if (_storageSubNoteLabel != null)
            {
                _storageSubNoteLabel.text = docked
                    ? (_scratchCargoItems.Count > 0
                        ? AlfaLoc.Pick($"{_scratchCargoItems.Count} ITEM TYPES  •  [R] OFFLOAD", $"已装 {_scratchCargoItems.Count} 类物资  •  按[R]转仓", $"ВИДОВ ГРУЗА: {_scratchCargoItems.Count}  •  [R] ВЫГРУЗИТЬ")
                        : AlfaLoc.Pick("EXOSUIT HOLD CLEAR", "机甲货舱已清空", "ТРЮМ «КРАБА» ПУСТ"))
                    : AlfaLoc.Pick("AWAITING EXOSUIT DOCK", "等待海虾号入坞", "ОЖИДАЕТСЯ СТЫКОВКА");
            }

            for (int i = 0; i < _storagePreviewCells.Length; i++)
            {
                StoragePreviewCell cell = _storagePreviewCells[i];
                if (cell == null) continue;
                if (docked && i < _scratchCargoItems.Count)
                {
                    TechType tt = _scratchCargoItems[i].Key;
                    int qty = _scratchCargoItems[i].Value;
                    cell.CardFill.color = AlfaVanillaUiTheme.CardIdleFill;
                    cell.CardRim.color = AlfaVanillaUiTheme.RimCyan;
                    cell.IconBg.sprite = AlfaVanillaUiTheme.GetTechBackgroundSprite(tt);
                    cell.IconBg.color = Color.white;
                    cell.IconFg.gameObject.SetActive(true);
                    cell.IconFg.sprite = AlfaVanillaUiTheme.GetTechSprite(tt);
                    cell.NameText.text = GetFriendlyBayTechName(tt);
                    cell.NameText.color = AlfaVanillaUiTheme.TextBright;
                    cell.QtyPillRoot.SetActive(true);
                    cell.QtyText.text = $"×{qty}";
                }
                else
                {
                    cell.CardFill.color = new Color(0.025f, 0.105f, 0.160f, 0.58f);
                    cell.CardRim.color = AlfaVanillaUiTheme.RimDim;
                    cell.IconBg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
                    cell.IconBg.color = new Color(0.12f, 0.36f, 0.48f, 0.32f);
                    cell.IconFg.gameObject.SetActive(false);
                    cell.NameText.text = docked ? AlfaLoc.Pick("EMPTY", "空置", "ПУСТО") : "—";
                    cell.NameText.color = AlfaVanillaUiTheme.TextMuted;
                    cell.QtyPillRoot.SetActive(false);
                }
            }
        }

        private void RefreshStatusWallScreen(bool docked)
        {
            float hp01 = 0f;
            float pwr01 = 0f;

            if (docked)
            {
                hp01 = DockedPrawn.liveMixin != null && DockedPrawn.liveMixin.maxHealth > 0.1f
                    ? Mathf.Clamp01(DockedPrawn.liveMixin.health / DockedPrawn.liveMixin.maxHealth)
                    : 1f;
                pwr01 = 1f;
                if (DockedPrawn.energyInterface != null)
                {
                    DockedPrawn.energyInterface.GetValues(out float curE, out float maxE);
                    pwr01 = maxE > 0.1f ? Mathf.Clamp01(curE / maxE) : 0f;
                }
            }

            if (_statusHullRadialFill != null)
            {
                _statusHullRadialFill.fillAmount = docked ? hp01 : 0f;
                _statusHullRadialFill.color = hp01 < 0.35f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (hp01 < 0.70f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald);
            }
            if (_statusHullValueText != null)
            {
                _statusHullValueText.text = docked ? $"{Mathf.RoundToInt(hp01 * 100f)}%" : "--%";
                _statusHullValueText.color = docked ? AlfaVanillaUiTheme.TextBright : AlfaVanillaUiTheme.TextMuted;
            }

            if (_statusPowerRadialFill != null)
            {
                _statusPowerRadialFill.fillAmount = docked ? pwr01 : 0f;
                _statusPowerRadialFill.color = pwr01 < 0.25f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (pwr01 < 0.55f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.RimCyan);
            }
            if (_statusPowerValueText != null)
            {
                _statusPowerValueText.text = docked ? $"{Mathf.RoundToInt(pwr01 * 100f)}%" : "--%";
                _statusPowerValueText.color = docked ? AlfaVanillaUiTheme.TextBright : AlfaVanillaUiTheme.TextMuted;
            }

            if (_statusCenterRingImg != null)
            {
                _statusCenterRingImg.color = docked ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.RimDim;
            }
            if (_statusCenterExosuitIcon != null)
            {
                _statusCenterExosuitIcon.color = docked ? Color.white : new Color(0.55f, 0.78f, 0.88f, 0.45f);
            }
            if (_statusClampBadgeText != null)
            {
                string locState = FormatLocalizedBayState(State);
                _statusClampBadgeText.text = docked
                    ? AlfaLoc.Pick($"4 OVERHEAD CLAMPS LATCHED  •  {locState}", $"4 组天顶机械爪已锁紧  •  {locState}", $"4 ВЕРХНИХ ЗАХВАТА ЗАМКНУТЫ  •  {locState}")
                    : AlfaLoc.Pick($"BAY STANDBY  •  {locState}", $"球形船坞待命  •  {locState}", $"ДОК В РЕЖИМЕ ОЖИДАНИЯ  •  {locState}");
                _statusClampBadgeText.color = docked ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan;
            }
            if (_statusFooterPromptText != null)
            {
                _statusFooterPromptText.color = docked ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan;
            }
        }

        private static string FormatLocalizedBayState(BaySequenceState st)
        {
            switch (st)
            {
                case BaySequenceState.IdleEmpty: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "空置待命", "Док пуст");
                case BaySequenceState.OpeningOuterPetals: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "气闸闭锁准备", "Подготовка шлюза");
                case BaySequenceState.OpeningInnerBlastGate: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "开启底耐压门", "Открытие нижних ворот");
                case BaySequenceState.CapturingPrawn: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "牵引捕获机甲", "Захват «КРАБа»");
                case BaySequenceState.LatchingFourArms: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "四爪夹持锁紧", "Замыкание захватов");
                case BaySequenceState.SealingBottomLock: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "密封底耐压门", "Герметизация нижних ворот");
                case BaySequenceState.OpeningVaultGate: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "舱压平衡就绪", "Выравнивание давления");
                case BaySequenceState.DockedReady: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "快充整备就绪", "Стыковка завершена");
                case BaySequenceState.ClosingVaultGateForDrop: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "密封气闸隔离", "Изоляция шлюза");
                case BaySequenceState.OpeningBottomForDrop: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "开启弹射底舱", "Открытие нижнего люка");
                case BaySequenceState.ReleasingPrawn: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "释放投放机甲", "Выпуск «КРАБа»");
                case BaySequenceState.ClosingAfterDrop: return AlfaLoc.Pick(st.ToString().ToUpperInvariant(), "复位关闭底门", "Закрытие нижних ворот");
                default: return st.ToString();
            }
        }

        private void RefreshUpgradeWallScreen(bool docked)
        {
            if (_leftArmCard != null && _leftArmCard.MountHeaderText != null)
            {
                _leftArmCard.MountHeaderText.text = AlfaLoc.Pick("PORT ARM MOUNT (LEFT)", "左舷机械臂挂点（左臂）", "ЛЕВЫЙ МАНИПУЛЯТОР");
            }
            if (_rightArmCard != null && _rightArmCard.MountHeaderText != null)
            {
                _rightArmCard.MountHeaderText.text = AlfaLoc.Pick("STARBOARD ARM MOUNT (RIGHT)", "右舷机械臂挂点（右臂）", "ПРАВЫЙ МАНИПУЛЯТОР");
            }
            BindInstalledArmCard(_leftArmCard, docked, docked ? DockedPrawn.leftArmType : TechType.None);
            BindInstalledArmCard(_rightArmCard, docked, docked ? DockedPrawn.rightArmType : TechType.None);

            _scratchModuleTechs.Clear();
            if (docked && DockedPrawn.modules != null && DockedPrawn.slotIDs != null)
            {
                string[] slots = DockedPrawn.slotIDs;
                for (int i = 0; i < slots.Length && _scratchModuleTechs.Count < _moduleSockets.Length; i++)
                {
                    string slot = slots[i];
                    if (string.IsNullOrEmpty(slot)) continue;
                    if (string.Equals(slot, Exosuit.leftArmID, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(slot, Exosuit.rightArmID, StringComparison.OrdinalIgnoreCase) ||
                        slot.IndexOf("Arm", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }
                    _scratchModuleTechs.Add(DockedPrawn.modules.GetTechTypeInSlot(slot));
                }
            }

            int visibleSocketCount = _scratchModuleTechs.Count > 0
                ? Mathf.Clamp(_scratchModuleTechs.Count, 4, _moduleSockets.Length)
                : 4;

            for (int i = 0; i < _moduleSockets.Length; i++)
            {
                ModuleSocketBinding sock = _moduleSockets[i];
                if (sock == null) continue;
                bool showSocket = i < visibleSocketCount;
                if (sock.Root.activeSelf != showSocket) sock.Root.SetActive(showSocket);
                if (!showSocket) continue;
                if (sock.SlotTitleText != null)
                {
                    sock.SlotTitleText.text = AlfaLoc.Pick($"MOD {i + 1:00}", $"槽位 {i + 1:00}", $"МОДУЛЬ {i + 1:00}");
                }

                TechType modTt = (docked && i < _scratchModuleTechs.Count) ? _scratchModuleTechs[i] : TechType.None;
                if (modTt != TechType.None)
                {
                    sock.CardFill.color = AlfaVanillaUiTheme.CardActiveFill;
                    sock.CardRim.color = AlfaVanillaUiTheme.AccentEmerald;
                    sock.IconBg.sprite = AlfaVanillaUiTheme.GetTechBackgroundSprite(modTt);
                    sock.IconBg.color = Color.white;
                    sock.IconFg.gameObject.SetActive(true);
                    sock.IconFg.sprite = AlfaVanillaUiTheme.GetTechSprite(modTt);
                    sock.ModuleNameText.text = GetFriendlyBayTechName(modTt);
                    sock.ModuleNameText.color = AlfaVanillaUiTheme.TextBright;
                }
                else
                {
                    sock.CardFill.color = new Color(0.025f, 0.105f, 0.160f, 0.62f);
                    sock.CardRim.color = AlfaVanillaUiTheme.RimDim;
                    sock.IconBg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
                    sock.IconBg.color = new Color(0.12f, 0.36f, 0.48f, 0.34f);
                    sock.IconFg.gameObject.SetActive(false);
                    sock.ModuleNameText.text = docked
                        ? AlfaLoc.Pick("EMPTY SOCKET", "空置模块槽", "СВОБОДНО")
                        : AlfaLoc.Pick("STANDBY", "待命", "ОЖИДАНИЕ");
                    sock.ModuleNameText.color = AlfaVanillaUiTheme.TextMuted;
                }
            }
        }

        private static void BindInstalledArmCard(ArmCardBinding card, bool docked, TechType armTech)
        {
            if (card == null) return;
            if (!docked)
            {
                card.CardFill.color = new Color(0.025f, 0.105f, 0.160f, 0.65f);
                card.CardRim.color = AlfaVanillaUiTheme.RimDim;
                card.IconBg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
                card.IconBg.color = new Color(0.14f, 0.40f, 0.52f, 0.36f);
                card.IconFg.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.Exosuit);
                card.IconFg.color = new Color(0.55f, 0.78f, 0.88f, 0.40f);
                card.ArmNameText.text = AlfaLoc.Pick("NO EXOSUIT DOCKED", "未停靠海虾号", "«КРАБ» НЕ ПРИСТЫКОВАН");
                card.ArmNameText.color = AlfaVanillaUiTheme.TextMuted;
                card.StateSubText.text = AlfaLoc.Pick("AWAITING SPHERICAL BAY CAPTURE", "等待球形船坞捕获锁定", "ОЖИДАЕТСЯ ЗАХВАТ В СФЕРИЧЕСКОМ ДОКЕ");
                return;
            }

            bool isClawDefault = armTech == TechType.None || armTech == TechType.ExosuitClawArmModule;
            TechType iconTech = isClawDefault ? TechType.Exosuit : armTech;
            card.CardFill.color = AlfaVanillaUiTheme.CardIdleFill;
            card.CardRim.color = AlfaVanillaUiTheme.AccentEmerald;
            card.IconBg.sprite = AlfaVanillaUiTheme.GetTechBackgroundSprite(iconTech);
            card.IconBg.color = Color.white;
            card.IconFg.sprite = AlfaVanillaUiTheme.GetTechSprite(iconTech);
            card.IconFg.color = Color.white;
            card.ArmNameText.text = isClawDefault
                ? AlfaLoc.Pick("Standard Claw Arm", "标准液压机械爪", "Стандартная клешня")
                : GetFriendlyBayTechName(armTech);
            card.ArmNameText.color = AlfaVanillaUiTheme.TextBright;
            card.StateSubText.text = isClawDefault
                ? AlfaLoc.Pick("DEFAULT HYDRAULIC MANIPULATOR", "默认通用抓取机械臂", "ШТАТНЫЙ ГИДРАВЛИЧЕСКИЙ МАНИПУЛЯТОР")
                : AlfaLoc.Pick("SPECIALIZED EXOSUIT TOOL ONLINE", "专用重型作业机械臂在线", "СПЕЦИАЛЬНЫЙ ИНСТРУМЕНТ ГОТОВ");
        }

        private static string GetFriendlyBayTechName(TechType tt)
        {
            if (tt == TechType.None) return "Empty";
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

        private void DiscoverPivotsAndAnchors()
        {
            var rig = GetComponent<AlfaSubRig>();
            if (rig != null)
            {
                if (outerPetalLeft == null) outerPetalLeft = rig.PrawnOuterPetalLeft;
                if (outerPetalRight == null) outerPetalRight = rig.PrawnOuterPetalRight;
                // USER-FIX-06: prefer explicit rear-hinged bottom pressure blast gate pivot if present
                if (innerBlastGate == null)
                    innerBlastGate = rig.FindNode("Pivot_Prawn_BottomPressureGate_RearHinge") ?? rig.PrawnInnerBlastGate;
                if (reactorAirlockFwdLeftGate == null)
                    reactorAirlockFwdLeftGate = rig.FindNode("Pivot_Airlock_C09_Fwd_L");
                if (reactorAirlockFwdGate == null)
                    reactorAirlockFwdGate = rig.FindNode("Pivot_Airlock_ReactorPrawn_Fwd") ?? rig.FindNode("Pivot_Airlock_C09_Fwd_R");
                if (reactorTunnelVaultGate == null)
                    reactorTunnelVaultGate = rig.ReactorTunnelVaultGate ?? rig.FindNode("Pivot_Airlock_C09_Aft_L");
                if (reactorAirlockAftRightGate == null)
                    reactorAirlockAftRightGate = rig.FindNode("Pivot_Airlock_C09_Aft_R");
                if (prawnDockCenter == null) prawnDockCenter = rig.FindNode("Pivot_Prawn_Dock_Center") ?? rig.PrawnDockCenter;
                if (prawnApproachPoint == null) prawnApproachPoint = rig.PrawnDropEntryZone;
            }
            if (outerPetalLeft == null)
                outerPetalLeft = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Prawn_Drop_Hatch_Petal_L");
            if (outerPetalRight == null)
                outerPetalRight = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Prawn_Drop_Hatch_Petal_R");
            if (innerBlastGate == null)
                innerBlastGate = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Prawn_BottomPressureGate_RearHinge")
                              ?? NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Prawn_Inner_Blast_Gate");
            if (reactorAirlockFwdLeftGate == null)
                reactorAirlockFwdLeftGate = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Airlock_C09_Fwd_L");
            if (reactorAirlockFwdGate == null)
                reactorAirlockFwdGate = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Airlock_ReactorPrawn_Fwd")
                                     ?? NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Airlock_C09_Fwd_R");
            if (reactorTunnelVaultGate == null)
                reactorTunnelVaultGate = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Reactor_Tunnel_Vault_Gate")
                                      ?? NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Airlock_C09_Aft_L");
            if (reactorAirlockAftRightGate == null)
                reactorAirlockAftRightGate = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Airlock_C09_Aft_R");

            // USER-FIX-01 & USER-FIX-12: Discover 3-segment/4-joint Moonpool-style long-reach side-clamping arm pivots
            // (Shoulder -> Upper Boom -> Elbow -> Forearm -> Wrist -> C-Clamp Pad, ~4.0m total reach!)
            _hasMoonpoolSideArmPivots = false;
            _hasMultiJointMoonpoolArms = false;
            string[] sideArmPrefixes = { "Pivot_Prawn_ClampArm_", "Pivot_Prawn_Moonpool_Arm_", "Prawn_Moonpool_Arm_" };
            for (int i = 0; i < 4; i++)
            {
                Transform shoulder = null;
                for (int p = 0; p < sideArmPrefixes.Length && shoulder == null; p++)
                {
                    string n1s = sideArmPrefixes[p] + (i + 1) + "_Shoulder";
                    string n1 = sideArmPrefixes[p] + (i + 1);
                    string n0 = sideArmPrefixes[p] + i;
                    shoulder = (rig != null ? (rig.FindNode(n1s) ?? rig.FindNode(n1) ?? rig.FindNode(n0)) : null)
                         ?? NuclearPowerGridSystem.FindDeepChild(transform, n1s)
                         ?? NuclearPowerGridSystem.FindDeepChild(transform, n1)
                         ?? NuclearPowerGridSystem.FindDeepChild(transform, n0);
                }
                _moonpoolSideArms[i] = shoulder;
                if (shoulder != null)
                {
                    _moonpoolSideArmBaseRots[i] = shoulder.localRotation;
                    _hasMoonpoolSideArmPivots = true;

                    string elbowName = $"Pivot_Prawn_ClampArm_{i + 1}_Elbow";
                    string wristName = $"Pivot_Prawn_ClampArm_{i + 1}_Wrist";
                    string clampName = $"Pivot_Prawn_ClampArm_{i + 1}_Clamp";
                    string pistonRodName = $"Prawn_Moonpool_Arm_{i + 1}_PistonRod";
                    Transform elbow = (rig != null ? rig.FindNode(elbowName) : null)
                                   ?? NuclearPowerGridSystem.FindDeepChild(shoulder, elbowName)
                                   ?? NuclearPowerGridSystem.FindDeepChild(transform, elbowName);
                    Transform wrist = (rig != null ? rig.FindNode(wristName) : null)
                                   ?? NuclearPowerGridSystem.FindDeepChild(shoulder, wristName)
                                   ?? NuclearPowerGridSystem.FindDeepChild(transform, wristName);
                    Transform clamp = (rig != null ? rig.FindNode(clampName) : null)
                                   ?? NuclearPowerGridSystem.FindDeepChild(shoulder, clampName)
                                   ?? NuclearPowerGridSystem.FindDeepChild(transform, clampName);
                    Transform pistonRod = (rig != null ? rig.FindNode(pistonRodName) : null)
                                   ?? (wrist != null ? NuclearPowerGridSystem.FindDeepChild(wrist, pistonRodName) : null)
                                   ?? NuclearPowerGridSystem.FindDeepChild(shoulder, pistonRodName)
                                   ?? NuclearPowerGridSystem.FindDeepChild(transform, pistonRodName);

                    _moonpoolElbowJoints[i] = elbow;
                    _moonpoolWristJoints[i] = wrist;
                    _moonpoolClampPistons[i] = clamp;
                    _moonpoolPistonRods[i] = pistonRod;
                    if (elbow != null)
                    {
                        _moonpoolElbowBaseRots[i] = elbow.localRotation;
                        _hasMultiJointMoonpoolArms = true;
                    }
                    if (wrist != null)
                    {
                        _moonpoolWristBaseRots[i] = wrist.localRotation;
                    }
                    if (clamp != null)
                    {
                        _moonpoolClampBasePos[i] = clamp.localPosition;
                    }
                    if (pistonRod != null)
                    {
                        _moonpoolPistonRodBaseScale[i] = pistonRod.localScale;
                    }
                }
            }

            if (outerPetalLeft != null) _petalLBaseRot = outerPetalLeft.localRotation;
            if (outerPetalRight != null) _petalRBaseRot = outerPetalRight.localRotation;
            if (innerBlastGate != null)
            {
                _innerGateBaseRot = innerBlastGate.localRotation;
                _innerGateBasePos = innerBlastGate.localPosition;
            }
            if (reactorAirlockFwdLeftGate != null) _airlockFwdLeftBaseRot = reactorAirlockFwdLeftGate.localRotation;
            if (reactorAirlockFwdGate != null) _airlockFwdGateBaseRot = reactorAirlockFwdGate.localRotation;
            if (reactorTunnelVaultGate != null) _vaultGateBaseRot = reactorTunnelVaultGate.localRotation;
            if (reactorAirlockAftRightGate != null) _airlockAftRightBaseRot = reactorAirlockAftRightGate.localRotation;

            if (prawnDockCenter == null)
            {
                prawnDockCenter = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Prawn_Dock_Center");
            }
            if (prawnDockCenter == null)
            {
                var go = new GameObject("PrawnDockCenter");
                go.transform.SetParent(transform, false);
                prawnDockCenter = go.transform;
            }
            // Iter 27: Raise PrawnDockCenter by +1.30m (from -1.85m -> -0.55m at Unity Z=-23.0m) + dynamic Renderer.bounds
            // sole clamp (>= -2.55m) so 100% of docked Exosuit legs & feet stay >= +0.47m inside the closed bottom blast gate
            // while top shoulder crown aligns cleanly with all 4 overhead clamping jaws!
            if (prawnDockCenter.parent != transform)
            {
                prawnDockCenter.SetParent(transform, false);
            }
            prawnDockCenter.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(53.0f, BasePrawnDockCenterY, 0f);
            prawnDockCenter.localRotation = Quaternion.identity;

            if (prawnApproachPoint == null)
            {
                var go = new GameObject("PrawnDropApproachZone");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(53.0f, -4.6f, 0f);
                prawnApproachPoint = go.transform;
            }
        }

        private void EnsureFourExtendedClawArms()
        {
            float[] anglesDeg = { 45f, 135f, 225f, 315f };
            Vector3 bayTopLocal = NuclearPowerGridSystem.ShipToUnityLocal(53.0f, 1.92f, 0f);

            // VIS6-03: Skip duplicate procedural primitive meshes when Blender's sculpted Prawn_Overhead_Docking_Rig
            // (4 sculpted white/orange/charcoal hydraulic arms) is already present — keep clean empty pivots for telemetry!
            bool hasSculptedRig = NuclearPowerGridSystem.FindDeepChild(transform, "Prawn_Overhead_Docking_Rig") != null;

            Material titaniumMat = null;
            Material charcoalMat = null;
            Material orangeMat = null;
            Material cyanPadMat = null;
            if (!hasSculptedRig)
            {
                titaniumMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.66f, 0.70f, 0.75f), transparent: false);
                charcoalMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.18f, 0.21f, 0.25f), transparent: false);
                orangeMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.92f, 0.42f, 0.08f), transparent: false);
                cyanPadMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform, new Color(0.12f, 0.82f, 0.96f), transparent: false,
                    glowColor: new Color(0.12f, 0.88f, 1.0f), glowStrength: 1.35f);
            }

            for (int i = 0; i < 4; i++)
            {
                if (dockingClawArms[i] == null)
                {
                    var armPivot = new GameObject($"Prawn_ExtendedClawArm_{i + 1}");
                    armPivot.transform.SetParent(transform, false);
                    float rad = anglesDeg[i] * Mathf.Deg2Rad;
                    armPivot.transform.localPosition = bayTopLocal + new Vector3(Mathf.Cos(rad) * 1.28f, 0f, Mathf.Sin(rad) * 1.28f);
                    armPivot.transform.localRotation = Quaternion.Euler(0f, -anglesDeg[i], 0f);

                    if (!hasSculptedRig)
                    {
                        // Fallback procedural claw visuals only when sculpted Blender rig is absent
                        CreateClawPart(armPivot.transform, $"ShoulderCollar_{i + 1}", PrimitiveType.Cylinder,
                            new Vector3(0f, -0.06f, 0f), Vector3.zero, new Vector3(0.28f, 0.14f, 0.28f), charcoalMat);
                        CreateClawPart(armPivot.transform, $"UpperBoom_{i + 1}", PrimitiveType.Cube,
                            new Vector3(-0.18f, -0.58f, 0f), new Vector3(0f, 0f, -14f), new Vector3(0.15f, 0.98f, 0.17f), titaniumMat);
                        CreateClawPart(armPivot.transform, $"HydraulicPiston_{i + 1}", PrimitiveType.Cylinder,
                            new Vector3(-0.04f, -0.54f, 0f), new Vector3(0f, 0f, -14f), new Vector3(0.065f, 0.44f, 0.065f), charcoalMat);
                        CreateClawPart(armPivot.transform, $"ElbowJoint_{i + 1}", PrimitiveType.Sphere,
                            new Vector3(-0.31f, -1.04f, 0f), Vector3.zero, new Vector3(0.23f, 0.23f, 0.23f), charcoalMat);
                        CreateClawPart(armPivot.transform, $"ElbowAccentRing_{i + 1}", PrimitiveType.Cylinder,
                            new Vector3(-0.31f, -1.04f, 0f), new Vector3(90f, 0f, 0f), new Vector3(0.25f, 0.055f, 0.25f), orangeMat);
                        CreateClawPart(armPivot.transform, $"LowerForearm_{i + 1}", PrimitiveType.Cube,
                            new Vector3(-0.46f, -1.42f, 0f), new Vector3(0f, 0f, 22f), new Vector3(0.12f, 0.78f, 0.14f), titaniumMat);
                        CreateClawPart(armPivot.transform, $"CyanLatchPad_{i + 1}", PrimitiveType.Cylinder,
                            new Vector3(-0.62f, -1.76f, 0f), new Vector3(0f, 0f, 58f), new Vector3(0.22f, 0.055f, 0.22f), cyanPadMat);
                    }

                    dockingClawArms[i] = armPivot.transform;
                }
                _clawBaseRots[i] = dockingClawArms[i].localRotation;
            }

            // Crisp overhead hero spotlight & soft ventral moonpool bounce light inside D=5.8m sphere
            EnsureBayHeroLighting();
        }

        private static void CreateClawPart(Transform parent, string partName, PrimitiveType type, Vector3 localPos, Vector3 localEuler, Vector3 localScale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localEulerAngles = localEuler;
            go.transform.localScale = localScale;
            var col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            var r = go.GetComponent<Renderer>();
            if (r != null) r.sharedMaterial = mat;
        }

        private void EnsureBayHeroLighting()
        {
            if (transform.Find("PrawnBay_HeroSpotlight") == null)
            {
                var spotGo = new GameObject("PrawnBay_HeroSpotlight");
                spotGo.transform.SetParent(transform, false);
                spotGo.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(53.0f, 2.65f, 0f);
                spotGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                var spot = spotGo.AddComponent<Light>();
                spot.type = LightType.Spot;
                spot.color = new Color(0.86f, 0.96f, 1.0f);
                spot.intensity = 1.75f;
                spot.range = 8.5f;
                spot.spotAngle = 82f;
                spot.shadows = LightShadows.None;
            }

            if (transform.Find("PrawnBay_MoonpoolFillLight") == null)
            {
                var fillGo = new GameObject("PrawnBay_MoonpoolFillLight");
                fillGo.transform.SetParent(transform, false);
                fillGo.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(53.0f, -2.05f, 0f);
                var pt = fillGo.AddComponent<Light>();
                pt.type = LightType.Point;
                pt.color = new Color(0.18f, 0.82f, 0.95f);
                pt.intensity = 0.68f;
                pt.range = 5.8f;
                pt.shadows = LightShadows.None;
            }
        }

        /// <summary>
        /// [B2-06] Builds 3 persistent object-pooled semi-transparent cyan holographic glide-slope rings
        /// (radii 5.2m -> 3.6m -> 2.2m, 0 colliders, 1 shared material + MaterialPropertyBlock = 0 material leaks)
        /// beneath PrawnDropCenter / Approach to guide Exosuit pilots upward in dark Lava Zone waters.
        /// </summary>
        private void EnsureVentralGlideSlopeBeacon()
        {
            if (_glideBeaconRoot != null) return;

            Transform existing = transform.Find("Alfa_HoloGlideSlopeBeacon_Root");
            _glideBeaconRoot = existing != null ? existing.gameObject : new GameObject("Alfa_HoloGlideSlopeBeacon_Root");
            _glideBeaconRoot.transform.SetParent(transform, false);
            _glideBeaconRoot.transform.localPosition = new Vector3(0f, 0f, -23.0f);
            _glideBeaconRoot.transform.localRotation = Quaternion.identity;

            if (_glideBeaconMat == null)
            {
                Shader s = Shader.Find("Sprites/Default") ?? Shader.Find("Particles/Alpha Blended") ?? Shader.Find("UI/Default");
                _glideBeaconMat = new Material(s)
                {
                    name = "Alfa_HoloGlideBeacon_SharedMat",
                    color = new Color(0.14f, 0.92f, 1.00f, 0.42f),
                    renderQueue = 3100
                };
            }
            if (_glideBeaconMpb == null)
            {
                _glideBeaconMpb = new MaterialPropertyBlock();
            }

            float[] radii = { 5.2f, 3.6f, 2.2f };
            float[] thicknesses = { 0.14f, 0.11f, 0.09f };
            float[] baseLocalY = { -8.60f, -6.55f, -4.55f };

            for (int i = 0; i < 3; i++)
            {
                string ringName = $"HoloGlideRing_{i + 1}_{Mathf.RoundToInt(radii[i] * 100f)}cm";
                Transform ringTf = _glideBeaconRoot.transform.Find(ringName);
                GameObject ringGo = ringTf != null ? ringTf.gameObject : new GameObject(ringName);
                ringGo.transform.SetParent(_glideBeaconRoot.transform, false);
                ringGo.transform.localPosition = new Vector3(0f, baseLocalY[i], 0f);
                ringGo.transform.localRotation = Quaternion.identity;

                MeshFilter mf = ringGo.GetComponent<MeshFilter>() ?? ringGo.AddComponent<MeshFilter>();
                MeshRenderer mr = ringGo.GetComponent<MeshRenderer>() ?? ringGo.AddComponent<MeshRenderer>();

                if (_glideRingMeshes[i] == null)
                {
                    _glideRingMeshes[i] = BuildPooledHoloRingMesh(ringName, radii[i], thicknesses[i]);
                }
                mf.sharedMesh = _glideRingMeshes[i];
                mr.sharedMaterial = _glideBeaconMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;

                _glideRingTransforms[i] = ringGo.transform;
                _glideRingRenderers[i] = mr;
            }

            _glideBeaconRoot.SetActive(false);
        }

        private static Mesh BuildPooledHoloRingMesh(string meshName, float radius, float halfWidth)
        {
            const int segs = 48;
            var verts = new Vector3[segs * 2];
            var uvs = new Vector2[segs * 2];
            var tris = new int[segs * 12];
            float rIn = Mathf.Max(0.10f, radius - halfWidth);
            float rOut = radius + halfWidth;

            for (int i = 0; i < segs; i++)
            {
                float u = i / (float)segs;
                float ang = u * Mathf.PI * 2f;
                float c = Mathf.Cos(ang);
                float s = Mathf.Sin(ang);
                verts[i * 2] = new Vector3(c * rIn, 0f, s * rIn);
                verts[i * 2 + 1] = new Vector3(c * rOut, 0f, s * rOut);
                uvs[i * 2] = new Vector2(u, 0f);
                uvs[i * 2 + 1] = new Vector2(u, 1f);

                int ni = (i + 1) % segs;
                int t = i * 12;
                // Double-sided triangles (visible from below AND above)
                tris[t + 0] = i * 2;
                tris[t + 1] = ni * 2 + 1;
                tris[t + 2] = i * 2 + 1;
                tris[t + 3] = i * 2;
                tris[t + 4] = ni * 2;
                tris[t + 5] = ni * 2 + 1;
                tris[t + 6] = i * 2;
                tris[t + 7] = i * 2 + 1;
                tris[t + 8] = ni * 2 + 1;
                tris[t + 9] = i * 2;
                tris[t + 10] = ni * 2 + 1;
                tris[t + 11] = ni * 2;
            }

            var mesh = new Mesh { name = meshName };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private void UpdateVentralGlideSlopeBeacon()
        {
            if (_glideBeaconRoot == null) return;

            bool shouldShow = false;
            Player player = Player.main;
            if (!AlfaSubController.SuppressHudForScreenshots &&
                DockedPrawn == null &&
                _capturingExosuit == null &&
                player != null)
            {
                if (_sub == null) _sub = GetComponent<AlfaSubController>();
                bool playerInsideSub = _sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside;
                if (!playerInsideSub && player.GetVehicle() is Exosuit pilotedExo)
                {
                    float sqrDist = (pilotedExo.transform.position - transform.position).sqrMagnitude;
                    shouldShow = sqrDist < GlideBeaconMaxRangeMeters * GlideBeaconMaxRangeMeters;
                }
            }

            if (_glideBeaconRoot.activeSelf != shouldShow)
            {
                _glideBeaconRoot.SetActive(shouldShow);
            }
            if (!shouldShow) return;

            float[] baseLocalY = { -8.60f, -6.55f, -4.55f };
            float cycle = Time.time * 2.15f;

            for (int i = 0; i < 3; i++)
            {
                Transform rTf = _glideRingTransforms[i];
                MeshRenderer mr = _glideRingRenderers[i];
                if (rTf == null || mr == null) continue;

                // Upward-travelling wave from Ring 0 (5.2m) -> Ring 1 (3.6m) -> Ring 2 (2.2m)
                float wave = Mathf.Sin(cycle - i * 1.15f) * 0.5f + 0.5f;
                float liftOffset = Mathf.Repeat(Time.time * 0.65f + i * 0.33f, 1f) * 0.55f;
                rTf.localPosition = new Vector3(0f, baseLocalY[i] + liftOffset, 0f);

                float alpha = Mathf.Lerp(0.18f, 0.72f, wave);
                Color pulseCol = new Color(0.14f, 0.94f, 1.00f, alpha);
                mr.GetPropertyBlock(_glideBeaconMpb);
                _glideBeaconMpb.SetColor("_Color", pulseCol);
                mr.SetPropertyBlock(_glideBeaconMpb);
            }
        }

        private void CreateCatwalkTerminals()
        {
            // Iter 27 + Phase 2 [B3-08 / B2-06]: All 3 Prawn Bay terminals are sleek, flush curved-wall touchscreens
            // at ergonomic eye height Y_u = +0.200m (+1.46m above the unified Y_u = -1.260m catwalk) with bilingual prompts!

            // 1. Prawn Storage Access Screen on Forward-Starboard Wall (+45 deg: +1.937, +0.200, -21.063)
            //    Supports [LMB] Open Cargo (PDA) AND [R] One-Key Offload All Cargo into 30-Bay Smart Logistics!
            SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnStorageTerminal",
                new Vector3(+1.910f, +0.200f, -21.090f),
                new Vector3(1.10f, 0.76f, 0.24f),
                Quaternion.Euler(0f, -135f, 0f),
                () => HasDockedPrawn
                    ? AlfaLoc.Pick("Access Exosuit Cargo Storage", "海虾号机甲货舱存储终端", "Открыть трюм «КРАБа»")
                    : AlfaLoc.Pick("Exosuit Storage Terminal (Empty Bay)", "海虾号货舱终端（船坞空置）", "Грузовой терминал «КРАБа» (док пуст)"),
                () => HasDockedPrawn
                    ? AlfaLoc.Pick("[LMB] Open Cargo (PDA) • [R] Transfer All to Smart Logistics", "[左键] 打开货舱 (PDA) • [R] 一键转入智能物流仓", "[ЛКМ] Открыть трюм (КПК) • [R] Переместить всё на склад")
                    : string.Empty,
                OpenPrawnStorageUI,
                () => OffloadDockedPrawnCargoToLogistics(),
                HandReticle.IconType.Interact);

            // 2. Prawn Launch / Drop & Telemetry Screen on Forward-Port Wall (-45 deg: -1.937, +0.200, -21.063)
            SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnLaunchControl",
                new Vector3(-1.910f, +0.200f, -21.090f),
                new Vector3(1.10f, 0.76f, 0.24f),
                Quaternion.Euler(0f, +135f, 0f),
                () => HasDockedPrawn
                    ? AlfaLoc.Pick("Board & Launch Docked Exosuit", "登机并弹射释放海虾号", "Сесть в «КРАБ» и выйти из дока")
                    : AlfaLoc.Pick("Spherical Docking Bay (Empty)", "球形停靠船坞（空置待命）", "Сферический док (пуст)"),
                () => HasDockedPrawn
                    ? AlfaLoc.Pick($"Status: {FormatLocalizedBayState(State)}", $"当前状态：{FormatLocalizedBayState(State)}", $"Состояние: {FormatLocalizedBayState(State)}")
                    : string.Empty,
                () => UndockPrawn(true),
                null,
                HandReticle.IconType.Interact);

            // 3. Prawn Upgrade & Arm-Swap Screen on Port Center Wall (-90 deg: -2.740, +0.200, -23.000)
            SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnUpgradeArmSwap",
                new Vector3(-2.700f, +0.200f, -23.000f),
                new Vector3(1.26f, 0.78f, 0.24f),
                Quaternion.Euler(0f, +90f, 0f),
                () => HasDockedPrawn
                    ? AlfaLoc.Pick("Exosuit Upgrade Modules & Arms (PDA)", "海虾号升级模块与机械臂终端", "Модули и манипуляторы «КРАБа» (КПК)")
                    : AlfaLoc.Pick("Exosuit Upgrade Console (Empty Bay)", "海虾号升级模块终端（船坞空置）", "Пульт улучшений «КРАБа» (док пуст)"),
                () => string.Empty,
                OpenPrawnUpgradesAndArmsUI,
                null,
                HandReticle.IconType.Interact);

            // 3b. [B3-08] 4 Individual Starboard Arm-Rack Crosshair Targets (Drill, Grappling, Propulsion, Torpedo)
            //     [LMB] equips Left Arm, [R] equips Right Arm!
            TechType[] rackArmTypes =
            {
                TechType.ExosuitDrillArmModule,
                TechType.ExosuitGrapplingArmModule,
                TechType.ExosuitPropulsionArmModule,
                TechType.ExosuitTorpedoArmModule
            };
            string[] rackArmGoNames =
            {
                "Interact_PrawnArmRack_1_Drill",
                "Interact_PrawnArmRack_2_Grappling",
                "Interact_PrawnArmRack_3_Propulsion",
                "Interact_PrawnArmRack_4_Torpedo"
            };
            for (int slot = 0; slot < 4; slot++)
            {
                TechType armTech = rackArmTypes[slot];
                float shipX = Mathf.Lerp(52.38f, 53.62f, slot / 3f);
                Vector3 slotLocalPos = NuclearPowerGridSystem.ShipToUnityLocal(shipX, 0.180f, 2.360f);
                _individualRackArmTriggers[slot] = SpawnPrawnBayInteractiveTrigger(
                    rackArmGoNames[slot],
                    slotLocalPos,
                    new Vector3(0.32f, 0.92f, 0.37f),
                    Quaternion.identity,
                    () => GetLocalizedRackArmTitle(armTech),
                    () => HasDockedPrawn
                        ? AlfaLoc.Pick("[LMB] Equip Left Arm • [R] Equip Right Arm", "[左键] 换装左臂 • [R] 换装右臂", "[ЛКМ] Установить слева • [R] Установить справа")
                        : AlfaLoc.Pick("Dock Exosuit in Spherical Bay to swap arms", "停靠海虾号后可点选换装", "Для замены манипуляторов пристыкуйте «КРАБ»"),
                    () => RequestSwapDockedPrawnArm(armTech, isLeftArm: true),
                    () => RequestSwapDockedPrawnArm(armTech, isLeftArm: false),
                    HandReticle.IconType.Hand);
            }

            // 4. USER-FIX-31 + Iter 27 + USER-FIX-97: Spacecraft Dual-Door Cyclops Airlock Vestibule Controls (all sides clickable)
            SpawnPrawnBayInteractiveTrigger("Interact_ReactorPrawnAirlock_Fwd",
                new Vector3(-0.98f, -0.10f, -18.70f),
                new Vector3(0.55f, 1.25f, 0.55f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Spacecraft Airlock Door (Reactor Side)", "双门气闸前舱门（反应堆侧）", "Дверь шлюза со стороны реактора"),
                () => _airlockManualFwdTarget > 0.5f
                    ? AlfaLoc.Pick("OPEN — Click to Seal", "已开启 — 点击闭锁", "ОТКРЫТО — нажмите, чтобы закрыть")
                    : AlfaLoc.Pick("SEALED — Click to Open", "已密封 — 点击开启", "ЗАКРЫТО — нажмите, чтобы открыть"),
                () => ToggleAirlockVestibuleDoor(true), null, HandReticle.IconType.Hand);

            SpawnPrawnBayInteractiveTrigger("Interact_ReactorPrawnAirlock_Fwd_Inner",
                new Vector3(-0.78f, -0.10f, -19.22f),
                new Vector3(0.35f, 1.25f, 0.45f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Spacecraft Airlock Door (Reactor Side)", "双门气闸前舱门（反应堆侧）", "Дверь шлюза со стороны реактора"),
                () => _airlockManualFwdTarget > 0.5f
                    ? AlfaLoc.Pick("OPEN — Click to Seal", "已开启 — 点击闭锁", "ОТКРЫТО — нажмите, чтобы закрыть")
                    : AlfaLoc.Pick("SEALED — Click to Open", "已密封 — 点击开启", "ЗАКРЫТО — нажмите, чтобы открыть"),
                () => ToggleAirlockVestibuleDoor(true), null, HandReticle.IconType.Hand);

            _c09AirlockLeafTriggerFwd = SpawnPrawnBayInteractiveTrigger("Interact_ReactorPrawnAirlock_Fwd_Leaf",
                new Vector3(0f, -0.20f, -18.92f),
                new Vector3(1.22f, 2.20f, 0.30f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Spacecraft Airlock Door (Reactor Side)", "双门气闸前舱门（反应堆侧）", "Дверь шлюза со стороны реактора"),
                () => _airlockManualFwdTarget > 0.5f
                    ? AlfaLoc.Pick("OPEN — Click to Seal", "已开启 — 点击闭锁", "ОТКРЫТО — нажмите, чтобы закрыть")
                    : AlfaLoc.Pick("SEALED — Click to Open", "已密封 — 点击开启", "ЗАКРЫТО — нажмите, чтобы открыть"),
                () => ToggleAirlockVestibuleDoor(true), null, HandReticle.IconType.Hand);

            SpawnPrawnBayInteractiveTrigger("Interact_ReactorPrawnAirlock_Aft",
                new Vector3(-0.98f, -0.10f, -20.32f),
                new Vector3(0.55f, 1.25f, 0.55f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Spacecraft Airlock Door (Prawn Bay Side)", "双门气闸后舱门（海虾舱侧）", "Дверь шлюза со стороны дока"),
                () => _airlockManualAftTarget > 0.5f
                    ? AlfaLoc.Pick("OPEN — Click to Seal", "已开启 — 点击闭锁", "ОТКРЫТО — нажмите, чтобы закрыть")
                    : AlfaLoc.Pick("SEALED — Click to Open", "已密封 — 点击开启", "ЗАКРЫТО — нажмите, чтобы открыть"),
                () => ToggleAirlockVestibuleDoor(false), null, HandReticle.IconType.Hand);

            // [A2-02 + NEXT-20] Aft_Inner airlock trigger inside [-20.08, -18.92] vestibule
            SpawnPrawnBayInteractiveTrigger("Interact_ReactorPrawnAirlock_Aft_Inner",
                new Vector3(+0.66f, -0.10f, -19.82f),
                new Vector3(0.24f, 1.10f, 0.28f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Spacecraft Airlock Door (Prawn Bay Side)", "双门气闸后舱门（海虾舱侧）", "Дверь шлюза со стороны дока"),
                () => _airlockManualAftTarget > 0.5f
                    ? AlfaLoc.Pick("OPEN — Click to Seal", "已开启 — 点击闭锁", "ОТКРЫТО — нажмите, чтобы закрыть")
                    : AlfaLoc.Pick("SEALED — Click to Open", "已密封 — 点击开启", "ЗАКРЫТО — нажмите, чтобы открыть"),
                () => ToggleAirlockVestibuleDoor(false), null, HandReticle.IconType.Hand);

            _c09AirlockLeafTriggerAft = SpawnPrawnBayInteractiveTrigger("Interact_ReactorPrawnAirlock_Aft_Leaf",
                new Vector3(0f, -0.20f, -20.08f),
                new Vector3(1.22f, 2.20f, 0.30f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Spacecraft Airlock Door (Prawn Bay Side)", "双门气闸后舱门（海虾舱侧）", "Дверь шлюза со стороны дока"),
                () => _airlockManualAftTarget > 0.5f
                    ? AlfaLoc.Pick("OPEN — Click to Seal", "已开启 — 点击闭锁", "ОТКРЫТО — нажмите, чтобы закрыть")
                    : AlfaLoc.Pick("SEALED — Click to Open", "已密封 — 点击开启", "ЗАКРЫТО — нажмите, чтобы открыть"),
                () => ToggleAirlockVestibuleDoor(false), null, HandReticle.IconType.Hand);

            // [A2-06 / B2-01] Direct catwalk cockpit boarding target centered on DockedPrawn torso
            _dockedPrawnBoardTrigger = SpawnPrawnBayInteractiveTrigger("Interact_BoardDockedPrawn",
                new Vector3(0f, -0.15f, -23.00f),
                new Vector3(1.52f, 1.80f, 1.52f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Board Docked Exosuit", "进入海虾号驾驶舱", "Сесть в пристыкованный «КРАБ»"),
                () => AlfaLoc.Pick("Space / W inside cockpit to launch • Press E to exit onto catwalk", "进舱按 空格/W 弹射出舱 • 按 E 返回猫道", "Пробел / W — выход из дока • E — выйти на мостки"),
                BoardDockedPrawnFromCatwalk, null, HandReticle.IconType.Interact);
            if (_dockedPrawnBoardTrigger != null)
            {
                _dockedPrawnBoardTrigger.enabled = false;
            }
        }

        private Collider SpawnPrawnBayInteractiveTrigger(
            string goName,
            Vector3 localPos,
            Vector3 size,
            Quaternion localRot,
            Func<string> dynamicHover,
            Func<string> dynamicSub,
            Action onLeftClick,
            Action onReloadKey,
            HandReticle.IconType icon)
        {
            Transform existing = transform.Find(goName);
            if (existing != null) return existing.GetComponent<Collider>();
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            var col = go.AddComponent<BoxCollider>();
            col.size = size;
            NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
            var target = go.AddComponent<AlfaPrawnBayHandTarget>();
            target.DynamicHoverText = dynamicHover;
            target.DynamicSubscript = dynamicSub;
            target.OnLeftClick = onLeftClick;
            target.OnReloadPressed = onReloadKey;
            target.Icon = icon;
            return col;
        }

        private static string GetLocalizedRackArmTitle(TechType armTech)
        {
            switch (armTech)
            {
                case TechType.ExosuitDrillArmModule:
                    return AlfaLoc.Pick("Prawn Suit Drill Arm", "海虾号重型电钻臂", "Бур «КРАБа»");
                case TechType.ExosuitGrapplingArmModule:
                    return AlfaLoc.Pick("Prawn Suit Grappling Arm", "海虾号电磁抓钩臂", "Рука-захват «КРАБа»");
                case TechType.ExosuitPropulsionArmModule:
                    return AlfaLoc.Pick("Prawn Suit Propulsion Cannon Arm", "海虾号引力冲击炮臂", "Пропульсионная пушка «КРАБа»");
                case TechType.ExosuitTorpedoArmModule:
                    return AlfaLoc.Pick("Prawn Suit Torpedo Arm", "海虾号微型鱼雷臂", "Торпедная установка «КРАБа»");
                default:
                    return GetFriendlyBayTechName(armTech);
            }
        }

        /// <summary>
        /// [B3-08 / B2-06] One-key [R] cargo vacuum transfer from DockedPrawn.storageContainer.container
        /// directly into LogisticsArmSystem's 30 smart warehouse lockers, with instant capacity bar refresh & cyan subtitle!
        /// </summary>
        public int OffloadDockedPrawnCargoToLogistics()
        {
            Vector3 sfxPos = transform.TransformPoint(new Vector3(+1.91f, +0.20f, -21.09f));
            if (DockedPrawn == null || DockedPrawn.storageContainer == null || DockedPrawn.storageContainer.container == null)
            {
                AlfaSoundscapeHarvester.PlayUiClick(sfxPos);
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick("Spherical Bay: No Exosuit docked.", "球形船坞：当前未停靠海虾号。", "В сферическом доке нет «КРАБа»."), 1.2f);
                return 0;
            }

            if (_logisticsSystem == null)
            {
                _logisticsSystem = GetComponent<LogisticsArmSystem>() ?? GetComponentInChildren<LogisticsArmSystem>(true);
            }
            if (_logisticsSystem == null)
            {
                return 0;
            }

            ItemsContainer cargo = DockedPrawn.storageContainer.container;
            var snapshot = new List<InventoryItem>(cargo.count);
            foreach (TechType tt in cargo.GetItemTypes())
            {
                var items = cargo.GetItems(tt);
                if (items == null) continue;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null && items[i].item != null)
                    {
                        snapshot.Add(items[i]);
                    }
                }
            }

            if (snapshot.Count == 0)
            {
                AlfaSoundscapeHarvester.PlayUiClick(sfxPos);
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick("Exosuit cargo hold is already empty.", "海虾号货舱已空，无需抽吸转运。", "Трюм «КРАБа» уже пуст."), 1.2f);
                return 0;
            }

            int transferred = 0;
            for (int i = 0; i < snapshot.Count; i++)
            {
                Pickupable pk = snapshot[i].item;
                if (pk == null) continue;
                if (cargo.RemoveItem(pk))
                {
                    if (_logisticsSystem.DepositItem(pk, animateArm: transferred < 4))
                    {
                        transferred++;
                    }
                    else
                    {
                        cargo.AddItem(pk);
                    }
                }
            }

            AlfaSoundscapeHarvester.PlayUiClick(sfxPos);
            SyncVanillaBayConsoleStatusText();

            if (transferred > 0)
            {
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick(
                        $"Vacuum-offloaded {transferred} item(s) from Exosuit hold into 30-bay Smart Logistics Warehouse.",
                        $"已一键抽吸 {transferred} 件海虾货舱物资转入 30 柜智能物流仓。", $"Из трюма «КРАБа» на корабельный склад перемещено предметов: {transferred}."),
                    1.0f);
            }
            else
            {
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick("Smart Logistics Warehouse is full — could not transfer Exosuit cargo.", "30 柜智能物流仓已满，无法继续转入物资。", "Корабельный склад заполнен. Выгрузка невозможна."),
                    1.5f);
            }

            return transferred;
        }

        /// <summary>
        /// [B3-08] Direct crosshair swap of any of the 4 Starboard rack arms onto DockedPrawn's Left ([LMB]) or Right ([R]) arm!
        /// </summary>
        public void RequestSwapDockedPrawnArm(TechType wantArmTech, bool isLeftArm)
        {
            Vector3 rackPos = transform.TransformPoint(new Vector3(+2.36f, +0.18f, -23.00f));
            if (DockedPrawn == null || DockedPrawn.modules == null)
            {
                AlfaSoundscapeHarvester.PlayUiClick(rackPos);
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick("Spherical Bay: Dock an Exosuit first to swap arms.", "球形船坞：请先停靠海虾号再换装机械臂。", "Сначала пристыкуйте «КРАБ» для замены манипулятора."),
                    1.2f);
                return;
            }

            if (_armSwapBusy) return;
            StartCoroutine(SwapDockedPrawnArmRoutine(wantArmTech, isLeftArm, rackPos));
        }

        private IEnumerator SwapDockedPrawnArmRoutine(TechType wantArmTech, bool isLeftArm, Vector3 rackWorldPos)
        {
            _armSwapBusy = true;
            try
            {
                if (DockedPrawn == null || DockedPrawn.modules == null) yield break;

                Equipment modules = DockedPrawn.modules;
                string targetSlot = isLeftArm ? Exosuit.leftArmID : Exosuit.rightArmID;
                string otherSlot = isLeftArm ? Exosuit.rightArmID : Exosuit.leftArmID;
                string sideLabelEn = isLeftArm ? "Left Arm" : "Right Arm";
                string sideLabelZh = isLeftArm ? "左臂" : "右臂";
                string armTitle = GetLocalizedRackArmTitle(wantArmTech);

                TechType curInTarget = modules.GetTechTypeInSlot(targetSlot);

                // Pressing the same arm already equipped on that side unequips back to Standard Claw Arm
                if (curInTarget == wantArmTech)
                {
                    InventoryItem removedSame = modules.RemoveItem(targetSlot, true, false);
                    StowOrRecycleRemovedArmItem(removedSame);
                    AlfaSoundscapeHarvester.PlayUiClick(rackWorldPos);
                    SyncVanillaBayConsoleStatusText();
                    AlfaSoundscapeHarvester.PostCustomSubtitle(
                        AlfaLoc.Pick(
                            $"Reverted Exosuit {sideLabelEn} to Standard Claw Arm.",
                            $"海虾号{sideLabelZh}已卸下专用臂，恢复标准液压机械爪。", $"Стандартная клешня установлена {(isLeftArm ? "слева" : "справа")}."),
                        1.0f);
                    yield break;
                }

                // 1. Try pulling an existing player-owned module from Inventory -> Prawn Cargo -> Smart Logistics
                InventoryItem sourceItem = TryExtractArmModuleFromShipOrPlayer(wantArmTech);

                // 2. If not in storage, check if the opposite arm has it and no spare exists -> swap sides cleanly
                bool swappedFromOtherArm = false;
                if (sourceItem == null && modules.GetTechTypeInSlot(otherSlot) == wantArmTech)
                {
                    sourceItem = modules.RemoveItem(otherSlot, true, false);
                    swappedFromOtherArm = sourceItem != null;
                }

                // 3. Otherwise issue directly from the Starboard 4-Arm Integrated Rack (tagged to prevent item duplication)
                if (sourceItem == null)
                {
                    CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(wantArmTech, false);
                    yield return task;
                    GameObject pf = task != null ? task.GetResult() : null;
                    if (pf != null && DockedPrawn != null && DockedPrawn.modules != null)
                    {
                        GameObject go = Instantiate(pf);
                        Pickupable pk = go.GetComponent<Pickupable>();
                        if (pk != null)
                        {
                            pk.Initialize();
                            go.AddComponent<AlfaRackIssuedArmTag>();
                            go.SetActive(false);
                            sourceItem = new InventoryItem(pk);
                        }
                        else
                        {
                            Destroy(go);
                        }
                    }
                }

                if (sourceItem == null || DockedPrawn == null || DockedPrawn.modules == null)
                {
                    yield break;
                }

                InventoryItem oldTargetItem = modules.RemoveItem(targetSlot, true, false);
                if (swappedFromOtherArm && oldTargetItem != null)
                {
                    if (!modules.AddItem(otherSlot, oldTargetItem, true))
                    {
                        StowOrRecycleRemovedArmItem(oldTargetItem);
                    }
                }
                else
                {
                    StowOrRecycleRemovedArmItem(oldTargetItem);
                }

                if (!modules.AddItem(targetSlot, sourceItem, true))
                {
                    StowOrRecycleRemovedArmItem(sourceItem);
                    yield break;
                }

                yield return null;
                if (DockedPrawn != null)
                {
                    ApplyDockedArmTuck(DockedPrawn, true);
                }
                SyncVanillaBayConsoleStatusText();
                AlfaSoundscapeHarvester.PlayUiClick(rackWorldPos);
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick(
                        $"Equipped {armTitle} onto Exosuit {sideLabelEn}.",
                        $"已将【{armTitle}】换装至海虾号{sideLabelZh}。", $"На «КРАБ» установлен {armTitle} ({(isLeftArm ? "слева" : "справа")})."),
                    1.0f);
            }
            finally
            {
                _armSwapBusy = false;
            }
        }

        private InventoryItem TryExtractArmModuleFromShipOrPlayer(TechType armTech)
        {
            // 1. Player Inventory
            if (Inventory.main != null && Inventory.main.container != null)
            {
                var invItems = Inventory.main.container.GetItems(armTech);
                if (invItems != null && invItems.Count > 0 && invItems[0]?.item != null)
                {
                    Pickupable pk = invItems[0].item;
                    if (Inventory.main.container.RemoveItem(pk))
                    {
                        pk.gameObject.SetActive(false);
                        return new InventoryItem(pk);
                    }
                }
            }

            // 2. Docked Prawn Cargo
            if (DockedPrawn?.storageContainer?.container != null)
            {
                ItemsContainer pc = DockedPrawn.storageContainer.container;
                var pItems = pc.GetItems(armTech);
                if (pItems != null && pItems.Count > 0 && pItems[0]?.item != null)
                {
                    Pickupable pk = pItems[0].item;
                    if (pc.RemoveItem(pk))
                    {
                        pk.gameObject.SetActive(false);
                        return new InventoryItem(pk);
                    }
                }
            }

            // 3. 30-Bay Smart Logistics Lockers
            if (_logisticsSystem == null) _logisticsSystem = GetComponent<LogisticsArmSystem>();
            if (_logisticsSystem != null && _logisticsSystem.BuiltInLockers != null)
            {
                for (int i = 0; i < _logisticsSystem.BuiltInLockers.Count; i++)
                {
                    StorageContainer sc = _logisticsSystem.BuiltInLockers[i];
                    if (sc == null || sc.container == null) continue;
                    var lItems = sc.container.GetItems(armTech);
                    if (lItems != null && lItems.Count > 0 && lItems[0]?.item != null)
                    {
                        Pickupable pk = lItems[0].item;
                        if (sc.container.RemoveItem(pk))
                        {
                            pk.gameObject.SetActive(false);
                            return new InventoryItem(pk);
                        }
                    }
                }
            }

            return null;
        }

        private void StowOrRecycleRemovedArmItem(InventoryItem removed)
        {
            if (removed == null || removed.item == null) return;
            Pickupable pk = removed.item;

            // Rack-issued arm returns directly to the rack bracket (zero infinite-item exploit)
            if (pk.GetComponent<AlfaRackIssuedArmTag>() != null)
            {
                Destroy(pk.gameObject);
                return;
            }

            if (Inventory.main != null && Inventory.main.container != null && Inventory.main.HasRoomFor(pk))
            {
                if (Inventory.main.container.AddItem(pk) != null) return;
            }

            if (DockedPrawn?.storageContainer?.container != null && DockedPrawn.storageContainer.container.HasRoomFor(pk))
            {
                if (DockedPrawn.storageContainer.container.AddItem(pk) != null) return;
            }

            if (_logisticsSystem == null) _logisticsSystem = GetComponent<LogisticsArmSystem>();
            if (_logisticsSystem != null && _logisticsSystem.DepositItem(pk, animateArm: false))
            {
                return;
            }
        }

        public void ToggleAirlockVestibuleDoor(bool reactorSide)
        {
            if (_isPersonnelGateTransiting ||
                InnerBlastGateOpen01 > 0.05f ||
                State == BaySequenceState.OpeningInnerBlastGate ||
                State == BaySequenceState.CapturingPrawn ||
                State == BaySequenceState.OpeningBottomForDrop ||
                State == BaySequenceState.ReleasingPrawn)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    "Airlock Interlock Active: Prawn Bay bottom blast gate is open!",
                    "气闸安全互锁：海虾舱底部大闸门处于开启状态，严禁打开内气闸！", "Блокировка шлюза: нижние ворота дока открыты!"));
                return;
            }

            // NEXT-16: Strict dual-door mutual-exclusion interlock — Fwd & Aft doors NEVER open simultaneously!
            if (reactorSide)
            {
                bool openingFwd = _airlockManualFwdTarget <= 0.5f;
                _airlockManualFwdTarget = openingFwd ? 1f : 0f;
                _c09FwdOpenDuration = 0f;
                _c09FwdFarDuration = 0f;
                if (openingFwd)
                {
                    if (_airlockManualAftTarget > 0.01f || ReactorVaultGateOpen01 > 0.02f)
                    {
                        _airlockManualAftTarget = 0f;
                        _c09AftOpenDuration = 0f;
                        _c09AftFarDuration = 0f;
                        AlfaSoundscapeHarvester.PostCustomSubtitle(
                            AlfaLoc.Pick(
                                "Airlock Interlock: Sealing Prawn Bay side first, then opening Reactor side...",
                                "双门气闸互锁：正在先闭锁海虾舱侧门，随后开启反应堆侧门...", "Сначала закрывается дверь со стороны дока, затем откроется дверь к реактору."),
                            1.5f);
                    }
                }
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(new Vector3(0f, -0.20f, -18.92f)));
            }
            else
            {
                bool openingAft = _airlockManualAftTarget <= 0.5f;
                _airlockManualAftTarget = openingAft ? 1f : 0f;
                _c09AftOpenDuration = 0f;
                _c09AftFarDuration = 0f;
                if (openingAft)
                {
                    if (_airlockManualFwdTarget > 0.01f || ReactorAirlockFwdGateOpen01 > 0.02f)
                    {
                        _airlockManualFwdTarget = 0f;
                        _c09FwdOpenDuration = 0f;
                        _c09FwdFarDuration = 0f;
                        AlfaSoundscapeHarvester.PostCustomSubtitle(
                            AlfaLoc.Pick(
                                "Airlock Interlock: Sealing Reactor side first, then opening Prawn Bay side...",
                                "双门气闸互锁：正在先闭锁反应堆侧门，随后开启海虾舱侧门...", "Сначала закрывается дверь со стороны реактора, затем откроется дверь к доку."),
                            1.5f);
                    }
                }
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(new Vector3(0f, -0.20f, -20.08f)));
            }
        }

        public void SetAirlockVestibuleDoors(float fwdOpen01, float aftOpen01)
        {
            float clampedFwd = Mathf.Clamp01(fwdOpen01);
            // NEXT-16: Strictly enforce mutual exclusion so both C-09 doors can NEVER be open simultaneously
            float clampedAft = clampedFwd > 0.01f ? 0f : Mathf.Clamp01(aftOpen01);
            ReactorAirlockFwdGateOpen01 = clampedFwd;
            ReactorVaultGateOpen01 = clampedAft;
            _airlockManualFwdTarget = ReactorAirlockFwdGateOpen01;
            _airlockManualAftTarget = ReactorVaultGateOpen01;
            _c09FwdOpenDuration = 0f;
            _c09FwdFarDuration = 0f;
            _c09AftOpenDuration = 0f;
            _c09AftFarDuration = 0f;
            _showcasePoseHoldTimer = 0.65f;
            ApplyMechanicalAnimations();
        }

        private void Update()
        {
            if (!_initialized) Initialize();
            if (_pendingDockedUid != null && Time.unscaledTime >= _nextDockRestoreAttempt)
                TryRestoreSavedDock();

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            if (_undockCooldownTimer > 0f)
            {
                _undockCooldownTimer -= dt;
            }

            // 1. Scan for approaching Prawn Suit below X=53m when bay is idle & empty
            if (State == BaySequenceState.IdleEmpty && DockedPrawn == null && _undockCooldownTimer <= 0f)
            {
                _approachScanTimer += dt;
                if (_approachScanTimer >= 0.25f)
                {
                    _approachScanTimer = 0f;
                    DetectApproachingPrawn();
                }
            }

            // 2. Advance 3-door + 4-arm sequence state machine (paused briefly while a deterministic showcase pose or personnel bottom-gate transit is active)
            if (_showcasePoseHoldTimer > 0f)
            {
                _showcasePoseHoldTimer -= dt;
            }
            else if (!_isPersonnelGateTransiting)
            {
                UpdateC09AutoClose(dt);
                UpdateSequenceStateMachine(dt);
            }

            // Stowed arms and stationary local doors follow the ship without being rewritten.
            ApplyMechanicalAnimations(onlyIfChanged: true);

            // 4. Keep docked Prawn locked to sphere center + auto-recharge + auto-repair
            if (DockedPrawn != null &&
                (State == BaySequenceState.DockedReady ||
                 State == BaySequenceState.LatchingFourArms ||
                 State == BaySequenceState.SealingBottomLock ||
                 State == BaySequenceState.OpeningVaultGate))
            {
                MaintainDockedPrawn(dt);
            }

            // 5. Handle direct cockpit boarding trigger, seated thrust-to-drop, & safe [E] catwalk egress guard
            UpdateDockedPilotAndSafeCatwalkEgress(dt);

            // 5b. NEXT-36 & NEXT-18: Update bottom blast-gate personnel ingress/egress deck, triggers & boarding straight ladder
            UpdateBottomGatePersonnelTriggersAndProximity();

            // 6. [B2-06] Update 3-ring ventral holographic glide-slope beacon
            UpdateVentralGlideSlopeBeacon();
        }

        private void UpdateC09AutoClose(float dt)
        {
            if (AutoCloseSuspended || AlfaSubController.SuppressHudForScreenshots || Player.main == null)
            {
                return;
            }

            Vector3 playerPos = Player.main.transform.position;

            // NEXT-32: Auto-close far distance thresholds halved (3.2m -> 1.6m, 1.8m -> 0.9m)
            if (_airlockManualFwdTarget > 0.5f)
            {
                _c09FwdOpenDuration += dt;
                float distFwd = Vector3.Distance(playerPos, transform.TransformPoint(new Vector3(0f, -0.20f, -18.92f)));
                _c09FwdFarDuration = distFwd > 1.6f ? _c09FwdFarDuration + dt : 0f;
                if (_c09FwdOpenDuration > 1.5f && (_c09FwdFarDuration >= 1.2f || (_c09FwdOpenDuration > 8.0f && distFwd > 0.9f)))
                {
                    _airlockManualFwdTarget = 0f;
                    _c09FwdOpenDuration = 0f;
                    _c09FwdFarDuration = 0f;
                }
            }
            else
            {
                _c09FwdOpenDuration = 0f;
                _c09FwdFarDuration = 0f;
            }

            if (_airlockManualAftTarget > 0.5f)
            {
                _c09AftOpenDuration += dt;
                float distAft = Vector3.Distance(playerPos, transform.TransformPoint(new Vector3(0f, -0.20f, -20.08f)));
                _c09AftFarDuration = distAft > 1.6f ? _c09AftFarDuration + dt : 0f;
                if (_c09AftOpenDuration > 1.5f && (_c09AftFarDuration >= 1.2f || (_c09AftOpenDuration > 8.0f && distAft > 0.9f)))
                {
                    _airlockManualAftTarget = 0f;
                    _c09AftOpenDuration = 0f;
                    _c09AftFarDuration = 0f;
                }
            }
            else
            {
                _c09AftOpenDuration = 0f;
                _c09AftFarDuration = 0f;
            }
        }

        private void LateUpdate()
        {
            SyncVehicleConsole(false);
            if (DockedPrawn != null)
            {
                SyncDockedPrawnWorldPose();
                ApplyDockedArmTuck(DockedPrawn, true);
                CalibrateAndEnforceDockedPrawnClearance();
            }

            EnforcePostExitCatwalkSafety();

            if (_hasBuiltWallUguiScreens)
            {
                _wallScreenHudTimer += Time.deltaTime;
                string currentLanguage = Language.main?.GetCurrentLanguage();
                if (!_hasSyncedConsoleStateOnce ||
                    _lastSyncedDockedState != HasDockedPrawn ||
                    _lastSyncedBayState != State ||
                    _lastSyncedLanguage != currentLanguage ||
                    (HasDockedPrawn && _wallScreenHudTimer >= 0.25f))
                {
                    _wallScreenHudTimer = 0f;
                    SyncVanillaBayConsoleStatusText();
                }
            }
        }

        private void DetectApproachingPrawn()
        {
            Vector3 probePos = prawnApproachPoint != null
                ? prawnApproachPoint.position
                : transform.TransformPoint(NuclearPowerGridSystem.ShipToUnityLocal(53.0f, -4.6f, 0f));

            Collider[] hits = Physics.OverlapSphere(probePos, ApproachDetectRadius);
            if (_releasedSuitMustLeaveApproach)
                _releasedSuitMustLeaveApproach = _lastUndockedExosuit != null &&
                    Array.Exists(hits, hit => hit && hit.GetComponentInParent<Exosuit>() == _lastUndockedExosuit);
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i];
                if (c == null) continue;
                var exo = c.GetComponentInParent<Exosuit>();
                if (exo == null || exo == DockedPrawn) continue;
                if (exo == _lastUndockedExosuit && _releasedSuitMustLeaveApproach) continue;

                if (exo.docked || !exo.useRigidbody || exo.useRigidbody.isKinematic) continue;
                DockExosuit(exo);
                return;
            }
        }

        private static void MakeRigidbodyKinematicSafe(Rigidbody rb)
        {
            if (rb == null) return;
            if (!rb.isKinematic)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                rb.isKinematic = true;
            }
            else if (rb.collisionDetectionMode == CollisionDetectionMode.Continuous ||
                     rb.collisionDetectionMode == CollisionDetectionMode.ContinuousDynamic)
            {
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            }
            if (rb.detectCollisions)
            {
                rb.detectCollisions = false;
            }
        }

        /// <summary>
        /// [SCEN-14] Safely releases active arm triggers and retracts any deployed ExosuitGrapplingArm hooks
        /// the instant an Exosuit is captured underwater so grappling cables never snag the seabed through closed doors!
        /// </summary>
        private static void ReleaseExosuitArmsAndGrappleHooks(Exosuit exo)
        {
            if (exo == null) return;
            try
            {
                exo.SlotLeftUp();
                exo.SlotRightUp();
                exo.leftArm?.ResetArm();
                exo.rightArm?.ResetArm();

                var grappleArms = exo.GetComponentsInChildren<ExosuitGrapplingArm>(true);
                for (int i = 0; i < grappleArms.Length; i++)
                {
                    ExosuitGrapplingArm g = grappleArms[i];
                    if (g == null) continue;
                    g.ResetHook();
                    ((IExosuitArm)g).ResetArm();
                }
            }
            catch { }
        }

        /// <summary>
        /// Initiates the full 3-door double-hull pressure lock + 4-arm latching docking sequence for an Exosuit.
        /// Keeps any seated pilot inside the Exosuit while the 4 arms haul it up into the sphere and latch it,
        /// then transfers the pilot to the dry catwalk after sealing the hatch.
        /// </summary>
        public bool DockExosuit(Exosuit exosuit)
        {
            if (!_initialized) Initialize();
            if (exosuit == null || DockedPrawn != null || _capturingExosuit != null) return false;
            _pendingDockedUid = null;

            _undockCooldownTimer = 0f;
            _showcasePoseHoldTimer = 0f;
            _seatedInputGraceTimer = 0.75f;
            _capturingExosuit = exosuit;

            // [SCEN-14] Immediately release grappling hooks & active drill/propulsion arms upon capture!
            ReleaseExosuitArmsAndGrappleHooks(exosuit);
            SetExosuitSubmarineCollisionIgnored(exosuit, true);

            MakeRigidbodyKinematicSafe(exosuit.GetComponent<Rigidbody>());

            State = BaySequenceState.OpeningOuterPetals;
            _sequenceTimer = 0f;
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                "Prawn Spherical Bay: Sequencing 3-Door Double-Hull Pressure Lock...",
                "球形停靠船坞：正在执行三门双壳体耐压锁紧序列...", "Сферический док: начат цикл трёхдверного шлюза."));
            return true;
        }

        /// <summary>
        /// Undocks the currently docked Prawn Suit cleanly through the bottom double-hull hatch with clearance-guarded collider restore.
        /// Safe to call from any docked state (LatchingFourArms, SealingBottomLock, OpeningVaultGate, or DockedReady).
        /// </summary>
        public bool UndockPrawn(bool putPlayerInside = false)
        {
            if (!_initialized) Initialize();
            if (DockedPrawn == null) return false;
            if (State == BaySequenceState.ClosingVaultGateForDrop ||
                State == BaySequenceState.OpeningBottomForDrop ||
                State == BaySequenceState.ReleasingPrawn)
            {
                return true;
            }

            bool boardForLaunch = putPlayerInside && Player.main != null;
            if (boardForLaunch && Player.main.GetVehicle() != DockedPrawn)
            {
                if (Player.main.GetVehicle() != null) return false;
                BoardPlayerIntoDockedExosuit(DockedPrawn);
                if (Player.main.GetVehicle() != DockedPrawn) return false;
            }
            _showcasePoseHoldTimer = 0f;
            State = (ReactorVaultGateOpen01 > 0.05f || ReactorAirlockFwdGateOpen01 > 0.05f)
                ? BaySequenceState.ClosingVaultGateForDrop
                : BaySequenceState.OpeningBottomForDrop;
            _sequenceTimer = 0f;
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                "Prawn Spherical Bay: Sealing Reactor Vault Gate & Opening Drop Hatch...",
                "球形停靠船坞：正在闭锁内侧气闸并开启底部弹射舱门...", "Закрывается дверь к реактору, открывается нижний люк."));
            return true;
        }

        public void BoardDockedPrawnFromCatwalk()
        {
            if (DockedPrawn == null || Player.main == null) return;
            if (Player.main.GetVehicle() == DockedPrawn) return;

            BoardPlayerIntoDockedExosuit(DockedPrawn);
            _seatedInputGraceTimer = 0.50f;
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                "Prawn Cockpit Seated — Press [Space / W] to Launch or [E] to Exit to Catwalk.",
                "已进入海虾号驾驶舱 — 按 [空格 / W] 弹射出舱，或按 [E] 返回环形猫道。", "Вы в кабине «КРАБа». [Пробел / W] — выход из дока, [E] — выйти на мостки."));
        }

        private void BoardPlayerIntoDockedExosuit(Exosuit exo)
        {
            if (exo == null || Player.main == null) return;
            try
            {
                SetExosuitDockedFlagSafe(exo, false);
                try
                {
                    exo.EnterVehicle(Player.main, true, false);
                }
                finally
                {
                    SetExosuitDockedFlagSafe(exo, true);
                }
                _wasPlayerInBayPrawn = (Player.main.GetVehicle() == exo);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AlfaPrawnBay] BoardPlayerIntoDockedExosuit warning: {ex.Message}");
            }
        }

        private void UpdateDockedPilotAndSafeCatwalkEgress(float dt)
        {
            Player player = Player.main;
            bool inDockedNow = player != null && DockedPrawn != null && player.GetVehicle() == DockedPrawn;
            bool inCapturingNow = player != null && _capturingExosuit != null && player.GetVehicle() == _capturingExosuit;
            bool inBayPrawnNow = inDockedNow || inCapturingNow;

            if (_dockedPrawnBoardTrigger != null)
            {
                bool enableBoardTrigger = DockedPrawn != null &&
                                          State == BaySequenceState.DockedReady &&
                                          !inDockedNow;
                if (_dockedPrawnBoardTrigger.enabled != enableBoardTrigger)
                {
                    _dockedPrawnBoardTrigger.enabled = enableBoardTrigger;
                    if (enableBoardTrigger)
                    {
                        NuclearPowerGridSystem.IgnorePlayerAllColliders(_dockedPrawnBoardTrigger);
                    }
                }
            }

            if (_seatedInputGraceTimer > 0f)
            {
                _seatedInputGraceTimer -= dt;
            }

            if (inDockedNow && State == BaySequenceState.DockedReady && _seatedInputGraceTimer <= 0f)
            {
                bool pdaOrConsoleOpen = false;
                try
                {
                    PDA pda = player.GetPDA();
                    pdaOrConsoleOpen = (pda != null && pda.isOpen) || (DevConsole.instance != null && DevConsole.instance.state);
                }
                catch { }

                if (!pdaOrConsoleOpen)
                {
                    // 1. Press [E] (GameInput.Button.Exit) -> cleanly exit DockedPrawn onto dry Prawn Bay catwalk!
                    if (GameInput.GetButtonDown(GameInput.Button.Exit))
                    {
                        ExitDockedPrawnToSafeCatwalk();
                        return;
                    }

                    // A pilot can already be holding thrust when the seat animation ends.
                    Vector3 move = GameInput.GetMoveDirection();
                    if (move.y > 0.3f || move.z > 0.3f ||
                        GameInput.GetButtonHeld(GameInput.Button.MoveUp) ||
                        GameInput.GetButtonHeld(GameInput.Button.MoveForward) ||
                        Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.W))
                    {
                        UndockPrawn(putPlayerInside: true);
                        return;
                    }
                }
            }

            if (_wasPlayerInBayPrawn && !inBayPrawnNow)
            {
                EnforcePostExitCatwalkSafety(forceFromRecentExit: true);
            }

            _wasPlayerInBayPrawn = inBayPrawnNow;
        }

        public void ExitDockedPrawnToSafeCatwalk()
        {
            Player player = Player.main;
            if (player == null || DockedPrawn == null || player.GetVehicle() != DockedPrawn) return;

            Exosuit exo = DockedPrawn;
            try
            {
                SetExosuitDockedFlagSafe(exo, false);
                player.ToNormalMode(false);
            }
            finally
            {
                SetExosuitDockedFlagSafe(exo, true);
            }
            if (player.GetVehicle() != null) return;
            _wasPlayerInBayPrawn = false;
            PlacePlayerSafelyOnPrawnCatwalk(player);
        }

        private void EnforcePostExitCatwalkSafety(bool forceFromRecentExit = false)
        {
            Player player = Player.main;
            if (player == null || player.GetVehicle() != null) return;
            if (!forceFromRecentExit && !_wasPlayerInBayPrawn) return;

            // The vanilla exit callback can place the player beyond the bay bounds.
            // Only a confirmed exit from the still-docked Prawn may recover from outside.
            if (forceFromRecentExit && DockedPrawn != null && State == BaySequenceState.DockedReady)
            {
                PlacePlayerSafelyOnPrawnCatwalk(player);
                return;
            }

            Vector3 pSub = transform.InverseTransformPoint(player.transform.position);
            // Check if player exited inside/near the D=5.8m Spherical Bay (Z in [-26.4, -19.8])
            if (pSub.z < -19.8f && pSub.z > -26.4f && Mathf.Abs(pSub.x) < 3.4f)
            {
                float wellRadial = new Vector2(pSub.x, pSub.z + 23.0f).magnitude;
                bool overOpenWellOrOutOfBand = wellRadial < 1.62f || pSub.y < -1.35f || pSub.y > 0.65f;
                if (forceFromRecentExit || overOpenWellOrOutOfBand)
                {
                    PlacePlayerSafelyOnPrawnCatwalk(player);
                }
            }
        }

        private void PlacePlayerSafelyOnPrawnCatwalk(Player player)
        {
            if (player == null) return;

            Vector3 curLocal = transform.InverseTransformPoint(player.transform.position);
            // Choose forward catwalk (0, +0.10, -21.0) or port catwalk (-1.65, +0.10, -21.5) -> boots flush on Y_catwalk_top = -1.260f!
            float catwalkStandRootY = UnifiedPrawnCatwalkY + 1.36f; // +0.10f
            Vector3 safeCatwalkLocal = curLocal.x < -0.55f
                ? new Vector3(-1.65f, catwalkStandRootY, -21.50f)
                : new Vector3(0.00f, catwalkStandRootY, -21.00f);
            Vector3 safeWorld = transform.TransformPoint(safeCatwalkLocal);

            try
            {
                if (_sub == null) _sub = GetComponent<AlfaSubController>();
                AlfaInteriorController interior = (_sub != null ? _sub.InteriorController : null) ?? GetComponent<AlfaInteriorController>();
                if (interior != null)
                {
                    // [SCEN-18] Synchronize _sub.InteriorController dry cabin state on the EXACT same frame
                    // so holding [W] during catwalk egress never causes a transient underwater swim frame!
                    interior.EnterSubmarine(player, safeCatwalkLocal);
                    if (player.rigidBody != null && !player.rigidBody.isKinematic)
                    {
                        player.rigidBody.velocity = Vector3.zero;
                        player.rigidBody.angularVelocity = Vector3.zero;
                    }
                    player.SetPrecursorOutOfWater(true);
                    player.SetMotorMode(Player.MotorMode.Walk);
                    AlfaInteriorController.ApplyCameraDryState(true);
                    interior.IgnoreAllUseableCollidersWithPlayer(player, force: true);
                }
                else
                {
                    player.SetPosition(safeWorld);
                    player.SetPrecursorOutOfWater(true);
                    player.SetMotorMode(Player.MotorMode.Walk);
                    AlfaInteriorController.ApplyCameraDryState(true);
                }
            }
            catch
            {
                player.SetPosition(safeWorld);
            }
        }

        /// <summary>
        /// Helper for automated QA: spawns a real vanilla Exosuit right below X=53m so the bay detects & docks it live.
        /// </summary>
        public Coroutine SpawnPrawnBelowBayAsync(Action<Exosuit> onSpawned = null)
        {
            return StartCoroutine(SpawnPrawnBelowBayRoutine(onSpawned));
        }

        private IEnumerator SpawnPrawnBelowBayRoutine(Action<Exosuit> onSpawned)
        {
            Vector3 spawnPos = prawnApproachPoint != null
                ? prawnApproachPoint.position
                : transform.TransformPoint(NuclearPowerGridSystem.ShipToUnityLocal(53.0f, -5.0f, 0f));

            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(TechType.Exosuit, false);
            yield return task;
            GameObject prefab = task != null ? task.GetResult() : null;
            if (prefab == null)
            {
                onSpawned?.Invoke(null);
                yield break;
            }

            GameObject go = Instantiate(prefab, spawnPos, transform.rotation);
            go.SetActive(true);
            var exo = go.GetComponent<Exosuit>();
            // Only provision the new test suit. Saved and player-built suits own their batteries.
            if (exo && exo.energyInterface && exo.energyInterface.sources != null)
            {
                foreach (var source in exo.energyInterface.sources)
                {
                    if (!source) continue;
                    if (source.GetBattery() == null)
                        yield return source.SpawnDefaultBatteryAsync();
                    // Creative mode ignores ModifyCharge. Initialize only these newly spawned cells.
                    var cell = source.GetBattery();
                    if (cell != null) cell.charge = cell.capacity;
                }
            }
            onSpawned?.Invoke(exo);
        }

        private void UpdateSequenceStateMachine(float dt)
        {
            float doorSpeed = 2.4f;
            float armSpeed = 2.6f;

            switch (State)
            {
                case BaySequenceState.IdleEmpty:
                    OuterPetalsOpen01 = Mathf.MoveTowards(OuterPetalsOpen01, 0f, doorSpeed * dt);
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 0f, doorSpeed * dt);
                    AdvanceAirlockDoorsStaggered(_airlockManualFwdTarget, _airlockManualAftTarget, doorSpeed, dt);
                    FourArmsLatch01 = Mathf.MoveTowards(FourArmsLatch01, 0f, armSpeed * dt);
                    ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 0f, armSpeed * dt);
                    break;

                case BaySequenceState.OpeningOuterPetals:
                    // USER-FIX-20 & USER-FIX-31: Double-seal spacecraft airlock vestibule doors before opening single conformal bottom gate!
                    _airlockManualFwdTarget = 0f;
                    _airlockManualAftTarget = 0f;
                    _c09FwdOpenDuration = 0f;
                    _c09FwdFarDuration = 0f;
                    _c09AftOpenDuration = 0f;
                    _c09AftFarDuration = 0f;
                    AdvanceAirlockDoorsStaggered(0f, 0f, doorSpeed * 1.4f, dt);
                    bool hasLegacyPetals = (outerPetalLeft != null || outerPetalRight != null);
                    if (hasLegacyPetals)
                    {
                        OuterPetalsOpen01 = Mathf.MoveTowards(OuterPetalsOpen01, 1f, doorSpeed * dt);
                    }
                    else
                    {
                        OuterPetalsOpen01 = InnerBlastGateOpen01;
                    }
                    if (ReactorVaultGateOpen01 <= 0.02f && ReactorAirlockFwdGateOpen01 <= 0.02f && (!hasLegacyPetals || OuterPetalsOpen01 >= 0.98f))
                    {
                        State = BaySequenceState.OpeningInnerBlastGate;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.OpeningInnerBlastGate:
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 1f, doorSpeed * dt);
                    if (outerPetalLeft == null && outerPetalRight == null)
                    {
                        OuterPetalsOpen01 = InnerBlastGateOpen01;
                    }
                    // USER-FIX-71/73 (#534 REV-2): Gate interlock >= 0.75 so arms never collide with swinging bottom hatch
                    if (InnerBlastGateOpen01 >= 0.75f)
                    {
                        ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 1f, armSpeed * dt);
                    }
                    if (InnerBlastGateOpen01 >= 0.98f)
                    {
                        State = BaySequenceState.CapturingPrawn;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.CapturingPrawn:
                    ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 1f, armSpeed * dt);
                    if (_capturingExosuit == null)
                    {
                        State = BaySequenceState.ClosingAfterDrop;
                        break;
                    }
                    ReleaseExosuitArmsAndGrappleHooks(_capturingExosuit);
                    _capturingExosuit.transform.position = Vector3.MoveTowards(
                        _capturingExosuit.transform.position, prawnDockCenter.position, 6.8f * dt);
                    _capturingExosuit.transform.rotation = Quaternion.Slerp(
                        _capturingExosuit.transform.rotation, prawnDockCenter.rotation, 5.5f * dt);
                    // NEXT-30: Begin folding Exosuit legs smoothly into native Cyclops/Moonpool docked crouch as it rises into the sphere!
                    if (Vector3.Distance(_capturingExosuit.transform.position, prawnDockCenter.position) < 2.25f)
                    {
                        ApplyDockedArmTuck(_capturingExosuit, true);
                    }
                    if (Vector3.Distance(_capturingExosuit.transform.position, prawnDockCenter.position) < 0.08f)
                    {
                        DockedPrawn = _capturingExosuit;
                        _capturingExosuit = null;
                        _dockedLocalOffsetY = 0f;
                        _dockedShoulderClampSlide = 0f;
                        SetExosuitDockedFlagSafe(DockedPrawn, true);
                        SyncDockedPrawnWorldPose();
                        ApplyDockedArmTuck(DockedPrawn, true);
                        CalibrateAndEnforceDockedPrawnClearance();
                        State = BaySequenceState.LatchingFourArms;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.LatchingFourArms:
                    ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 0f, armSpeed * 1.2f * dt);
                    FourArmsLatch01 = Mathf.MoveTowards(FourArmsLatch01, 1f, armSpeed * dt);
                    if (FourArmsLatch01 >= 0.98f && ArmExtendOutOfHatch01 <= 0.02f)
                    {
                        State = BaySequenceState.SealingBottomLock;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.SealingBottomLock:
                    ArmExtendOutOfHatch01 = 0f;
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 0f, doorSpeed * dt);
                    if (outerPetalLeft == null && outerPetalRight == null)
                    {
                        OuterPetalsOpen01 = InnerBlastGateOpen01;
                    }
                    else if (InnerBlastGateOpen01 <= 0.25f)
                    {
                        OuterPetalsOpen01 = Mathf.MoveTowards(OuterPetalsOpen01, 0f, doorSpeed * dt);
                    }
                    if (InnerBlastGateOpen01 <= 0.01f && OuterPetalsOpen01 <= 0.01f)
                    {
                        State = BaySequenceState.OpeningVaultGate;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.OpeningVaultGate:
                    // USER-FIX-97: Keep C-09 doors manual-open only; do not auto-open after docking
                    State = BaySequenceState.DockedReady;
                    _seatedInputGraceTimer = 0.65f;
                    DockedCountTotal++;
                    SyncVanillaBayConsoleStatusText();
                    AlfaSoundscapeHarvester.PostCustomSubtitle("Alfa_Sub_PrawnDocked", 2.0f);
                    // Transfer only on arrival. Boarding an already docked suit must stay possible.
                    ExitDockedPrawnToSafeCatwalk();
                    OnPrawnDocked?.Invoke(DockedPrawn);
                    break;

                case BaySequenceState.DockedReady:
                    OuterPetalsOpen01 = 0f;
                    InnerBlastGateOpen01 = 0f;
                    AdvanceAirlockDoorsStaggered(_airlockManualFwdTarget, _airlockManualAftTarget, doorSpeed, dt);
                    FourArmsLatch01 = 1f;
                    ArmExtendOutOfHatch01 = 0f;
                    break;

                case BaySequenceState.ClosingVaultGateForDrop:
                    _airlockManualFwdTarget = 0f;
                    _airlockManualAftTarget = 0f;
                    _c09FwdOpenDuration = 0f;
                    _c09FwdFarDuration = 0f;
                    _c09AftOpenDuration = 0f;
                    _c09AftFarDuration = 0f;
                    AdvanceAirlockDoorsStaggered(0f, 0f, doorSpeed * 1.4f, dt);
                    if (ReactorVaultGateOpen01 <= 0.02f && ReactorAirlockFwdGateOpen01 <= 0.02f)
                    {
                        State = BaySequenceState.OpeningBottomForDrop;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.OpeningBottomForDrop:
                    if (outerPetalLeft != null || outerPetalRight != null)
                    {
                        OuterPetalsOpen01 = Mathf.MoveTowards(OuterPetalsOpen01, 1f, doorSpeed * dt);
                        if (OuterPetalsOpen01 >= 0.35f)
                        {
                            InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 1f, doorSpeed * dt);
                        }
                    }
                    else
                    {
                        // USER-FIX-20: Single conformal rear-hinged bottom pressure blast gate swings directly open
                        InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 1f, doorSpeed * dt);
                        OuterPetalsOpen01 = InnerBlastGateOpen01;
                    }
                    FourArmsLatch01 = Mathf.MoveTowards(FourArmsLatch01, 0f, armSpeed * dt);
                    // NEXT-30: Begin unfolding Exosuit legs smoothly as bottom blast gate swings wide open for launch
                    if (InnerBlastGateOpen01 >= 0.55f && DockedPrawn != null)
                    {
                        ApplyDockedArmTuck(DockedPrawn, false);
                    }
                    // USER-FIX-71/73 (#534 REV-2): Gate interlock >= 0.75 before extending arms through bottom drop hatch
                    if (InnerBlastGateOpen01 >= 0.75f)
                    {
                        ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 1f, armSpeed * dt);
                    }
                    if (InnerBlastGateOpen01 >= 0.98f && FourArmsLatch01 <= 0.05f)
                    {
                        State = BaySequenceState.ReleasingPrawn;
                        _sequenceTimer = 0f;
                        ExecutePrawnRelease();
                    }
                    break;

                case BaySequenceState.ReleasingPrawn:
                    ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 1f, armSpeed * dt);
                    _sequenceTimer += dt;
                    if (_sequenceTimer >= 0.85f)
                    {
                        State = BaySequenceState.ClosingAfterDrop;
                        _sequenceTimer = 0f;
                    }
                    break;

                case BaySequenceState.ClosingAfterDrop:
                    ArmExtendOutOfHatch01 = Mathf.MoveTowards(ArmExtendOutOfHatch01, 0f, armSpeed * 1.3f * dt);
                    // USER-FIX-71/73 (#534 REV-2): Retract arms <= 0.25 before closing bottom blast gate
                    if (ArmExtendOutOfHatch01 <= 0.25f)
                    {
                        InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 0f, doorSpeed * dt);
                    }
                    if (outerPetalLeft == null && outerPetalRight == null)
                    {
                        OuterPetalsOpen01 = InnerBlastGateOpen01;
                    }
                    else if (InnerBlastGateOpen01 <= 0.2f)
                    {
                        OuterPetalsOpen01 = Mathf.MoveTowards(OuterPetalsOpen01, 0f, doorSpeed * dt);
                    }
                    if (InnerBlastGateOpen01 <= 0.01f && OuterPetalsOpen01 <= 0.01f)
                    {
                        // USER-FIX-97: Leave C-09 airlock doors closed until manually clicked open
                        State = BaySequenceState.IdleEmpty;
                    }
                    break;
            }
        }

        private bool OccupiesAirlockSeal(BoxCollider seal)
        {
            Player player = Player.main;
            if (seal == null || player == null || player.groundMotor == null) return false;
            CharacterController motor = player.groundMotor.GetComponent<CharacterController>();
            if (motor == null || !motor.enabled) return false;
            Vector3 p = seal.transform.InverseTransformPoint(motor.bounds.center) - seal.center;
            Vector3 half = seal.size * 0.5f;
            return Mathf.Abs(p.x) <= half.x + motor.radius && Mathf.Abs(p.y) <= half.y + motor.height * 0.5f
                && Mathf.Abs(p.z) <= half.z + motor.radius + 0.04f;
        }

        private void AdvanceAirlockDoorsStaggered(float targetFwd, float targetAft, float speed, float dt)
        {
            // NEXT-16: Strict Dual-Door Airlock Mutual-Exclusion Interlock:
            // Fwd and Aft doors are NEVER allowed to be open simultaneously — opening either door MUST seal the opposite door to 0% first!
            float curFwd = ReactorAirlockFwdGateOpen01;
            float curAft = ReactorVaultGateOpen01;
            float maxStep = speed * dt;

            float wantFwd = Mathf.Clamp01(targetFwd);
            float wantAft = wantFwd > 0.001f ? 0f : Mathf.Clamp01(targetAft);

            // A requested interlock transition must not re-enable a solid
            // seal around the player while the dry motor crosses that leaf.
            if ((curFwd > 0.5f && wantFwd < curFwd && OccupiesAirlockSeal(_c09AirlockSealFwd)) ||
                (curAft > 0.5f && wantAft < curAft && OccupiesAirlockSeal(_c09AirlockSealAft)))
                return;

            // Recovery guard if both doors ever start partially open simultaneously: close Aft first while holding/closing Fwd
            if (curFwd > 0.001f && curAft > 0.001f)
            {
                ReactorVaultGateOpen01 = Mathf.MoveTowards(curAft, 0f, maxStep);
                if (wantFwd <= 0.001f)
                {
                    ReactorAirlockFwdGateOpen01 = Mathf.MoveTowards(curFwd, 0f, maxStep);
                }
                return;
            }

            if (wantFwd > 0.001f)
            {
                // Must seal Aft door strictly to 0% before Fwd door begins opening
                if (curAft > 0.001f)
                {
                    ReactorVaultGateOpen01 = Mathf.MoveTowards(curAft, 0f, maxStep);
                    ReactorAirlockFwdGateOpen01 = 0f;
                }
                else
                {
                    ReactorVaultGateOpen01 = 0f;
                    ReactorAirlockFwdGateOpen01 = Mathf.MoveTowards(curFwd, wantFwd, maxStep);
                }
            }
            else if (wantAft > 0.001f)
            {
                // Must seal Fwd door strictly to 0% before Aft door begins opening
                if (curFwd > 0.001f)
                {
                    ReactorAirlockFwdGateOpen01 = Mathf.MoveTowards(curFwd, 0f, maxStep);
                    ReactorVaultGateOpen01 = 0f;
                }
                else
                {
                    ReactorAirlockFwdGateOpen01 = 0f;
                    ReactorVaultGateOpen01 = Mathf.MoveTowards(curAft, wantAft, maxStep);
                }
            }
            else
            {
                ReactorAirlockFwdGateOpen01 = Mathf.MoveTowards(curFwd, 0f, maxStep);
                ReactorVaultGateOpen01 = Mathf.MoveTowards(curAft, 0f, maxStep);
            }
        }

        private void SetExosuitDockedFlagSafe(Exosuit exo, bool isDocked)
        {
            if (exo == null) return;
            if (isDocked)
            {
                // Match VehicleDockingBay.DockVehicle: the ship owns the native suit,
                // including all its inventory and equipment, for the entire docking.
                if (exo.transform.parent != transform)
                {
                    LargeWorldStreamer.main?.cellManager?.UnregisterEntity(exo.gameObject);
                    exo.transform.SetParent(transform, true);
                }
                // The stock setter immediately makes its Rigidbody kinematic, including on a repeat docking.
                MakeRigidbodyKinematicSafe(exo.useRigidbody);
                exo.docked = true;
            }
            else
            {
                exo.docked = false;
                // Vehicle.set_docked(false) already returns it to CellManager.
            }
        }

        /// <summary>
        /// Immediately latches an Exosuit into the Spherical Docking Bay (4 arms clamped, bottom blast gate sealed)
        /// for post-test restoration and deterministic screenshot showcases.
        /// </summary>
        public bool ForceDockImmediateForShowcase(Exosuit exosuit)
        {
            if (!_initialized) Initialize();
            if (exosuit == null) return false;
            _pendingDockedUid = null;
            if (DockedPrawn == exosuit && State == BaySequenceState.DockedReady)
            {
                SyncDockedPrawnWorldPose();
                ApplyDockedArmTuck(DockedPrawn, true, immediateSnap: true);
                CalibrateAndEnforceDockedPrawnClearance();
                SyncVanillaBayConsoleStatusText();
                return true;
            }

            _capturingExosuit = null;
            _undockCooldownTimer = 0f;
            _dockedLocalOffsetY = 0f;
            _dockedShoulderClampSlide = 0f;
            DockedPrawn = exosuit;

            SetExosuitSubmarineCollisionIgnored(exosuit, true);
            SetExosuitDockedFlagSafe(exosuit, true);
            SyncDockedPrawnWorldPose();
            ApplyDockedArmTuck(exosuit, true, immediateSnap: true);
            CalibrateAndEnforceDockedPrawnClearance();

            OuterPetalsOpen01 = 0f;
            InnerBlastGateOpen01 = 0f;
            FourArmsLatch01 = 1f;
            ArmExtendOutOfHatch01 = 0f;
            State = BaySequenceState.DockedReady;
            ApplyMechanicalAnimations();
            SyncVanillaBayConsoleStatusText();
            return true;
        }

        private void SyncDockedPrawnWorldPose()
        {
            if (DockedPrawn == null || prawnDockCenter == null) return;
            DockedPrawn.transform.position = prawnDockCenter.TransformPoint(0f, _dockedLocalOffsetY, 0f);
            DockedPrawn.transform.rotation = prawnDockCenter.rotation;
            MakeRigidbodyKinematicSafe(DockedPrawn.GetComponent<Rigidbody>());
        }

        private Vector3 ComputeSeabedSafeDropWorldPosition()
        {
            Vector3 defaultDropWorld = transform.TransformPoint(NuclearPowerGridSystem.ShipToUnityLocal(53.0f, -4.6f, 0f));
            Vector3 originWorld = prawnDockCenter != null
                ? prawnDockCenter.position
                : transform.TransformPoint(new Vector3(0f, -0.55f, -23.0f));

            int hitCount = Physics.RaycastNonAlloc(originWorld, Vector3.down, _seabedCheckHits, 8.0f, ~0, QueryTriggerInteraction.Ignore);
            float highestSeabedY = float.NegativeInfinity;
            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _seabedCheckHits[i].collider;
                if (col == null) continue;
                if (col.transform.IsChildOf(transform)) continue;
                if (DockedPrawn != null && col.transform.IsChildOf(DockedPrawn.transform)) continue;
                if (_lastUndockedExosuit != null && col.transform.IsChildOf(_lastUndockedExosuit.transform)) continue;
                if (Player.main != null && col.transform.IsChildOf(Player.main.transform)) continue;
                if (_seabedCheckHits[i].point.y > highestSeabedY)
                {
                    highestSeabedY = _seabedCheckHits[i].point.y;
                }
            }

            if (!float.IsNegativeInfinity(highestSeabedY))
            {
                float safeMinY = highestSeabedY + 1.35f;
                if (defaultDropWorld.y < safeMinY)
                {
                    defaultDropWorld.y = Mathf.Min(originWorld.y - 0.85f, safeMinY);
                }
            }
            return defaultDropWorld;
        }

        private void ExecutePrawnRelease()
        {
            if (DockedPrawn == null) return;
            Exosuit released = DockedPrawn;
            bool playerAlreadyInside = Player.main != null && Player.main.GetVehicle() == released;

            DockedPrawn = null;
            _lastUndockedExosuit = released;
            _releasedSuitMustLeaveApproach = true;
            _undockCooldownTimer = 5.0f;
            _dockedLocalOffsetY = 0f;
            _dockedShoulderClampSlide = 0f;
            _wasPlayerInBayPrawn = false;

            // Restore Prawn docked animator & tucked arm rotations cleanly on undock
            ApplyDockedArmTuck(released, false);
            SetExosuitDockedFlagSafe(released, false);
            released.transform.position = ComputeSeabedSafeDropWorldPosition();
            released.transform.rotation = prawnDockCenter != null ? prawnDockCenter.rotation : transform.rotation;
            // Older versions wrote the alien-base dry flag while animating a docked suit.
            // Clear that legacy state at an underwater launch before native jet physics resumes.
            if (released.worldForces != null && released.transform.position.y < released.worldForces.waterDepth)
                released.precursorOutOfWater = false;

            SetExosuitSubmarineCollisionIgnored(released, true);
            StartCoroutine(RestoreExosuitCollisionsAfterDelay(released, UndockColliderIgnoreSeconds));

            var rb = released.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.detectCollisions = true;
                rb.isKinematic = false;
                rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
                // Let gravity settle the suit. A forced drop can drive its feet through shallow terrain.
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            if (playerAlreadyInside)
            {
                try
                {
                    Player.main.SetPrecursorOutOfWater(false);
                    AlfaInteriorController.ApplyCameraDryState(false);
                    if (_sub != null && Player.main.GetCurrentSub() == _sub.NativeSubRoot)
                    {
                        Player.main.SetCurrentSub(null, true);
                    }

                }
                catch { }
            }

            UndockedCountTotal++;
            SyncVanillaBayConsoleStatusText();
            OnPrawnUndocked?.Invoke(released);
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                "Prawn Suit dropped from Spherical Docking Bay.",
                "海虾号已从球形停靠船坞弹射出舱。", "«КРАБ» покинул сферический док."));
        }

        private void MaintainDockedPrawn(float dt)
        {
            if (DockedPrawn == null) return;
            SyncDockedPrawnWorldPose();
            ApplyDockedArmTuck(DockedPrawn, true);
            CalibrateAndEnforceDockedPrawnClearance();

            if (_upgradeConsole == null) _upgradeConsole = GetComponent<UpgradeConsoleSystem>();
            TechType cogenTt = AlfaCustomModulesCraftable.CherenkovCogenTechType;
            bool hasCogen = cogenTt != TechType.None && _upgradeConsole != null &&
                            (_upgradeConsole.HasModule(cogenTt) ||
                             (_upgradeConsole.UpgradeContainer != null && _upgradeConsole.UpgradeContainer.GetCount(cogenTt) > 0));
            float cogenMult = hasCogen ? 2.4f : 1.0f;

            // 1. Auto-Recharge Prawn Suit energy from submarine Hybrid Power Grid (25 E/s, or 60 E/s with CherenkovCogen)
            if (DockedPrawn.energyInterface != null)
            {
                DockedPrawn.energyInterface.GetValues(out float curCharge, out float maxCharge);
                float deficit = Mathf.Max(0f, maxCharge - curCharge);
                if (deficit > 0.05f)
                {
                    float want = Mathf.Min(deficit, RechargeRatePerSecond * cogenMult * dt);
                    float supplied = _powerGrid != null ? _powerGrid.ConsumeEnergy(want) : want;
                    if (supplied > 0f)
                    {
                        DockedPrawn.energyInterface.AddEnergy(supplied);
                        TotalEnergyTransferredToPrawn += supplied;
                    }
                }
            }

            // 2. Auto-Repair Prawn Suit hull if Docking Bay Repair Module or CherenkovCogen is installed
            bool canRepair = _upgradeConsole != null && (_upgradeConsole.HasDockingBayRepair || hasCogen);
            if (canRepair && DockedPrawn.liveMixin != null)
            {
                float missingHp = DockedPrawn.liveMixin.maxHealth - DockedPrawn.liveMixin.health;
                if (missingHp > 0.05f)
                {
                    float heal = Mathf.Min(missingHp, RepairRatePerSecond * cogenMult * dt);
                    float powerCost = heal * 0.5f;
                    if (_powerGrid == null || _powerGrid.ConsumeEnergy(powerCost) >= powerCost * 0.5f)
                    {
                        DockedPrawn.liveMixin.AddHealth(heal);
                        TotalHealthRepairedOnPrawn += heal;
                    }
                }
            }
        }

        /// <summary>
        /// Iter 27 Dynamic Submarine-Local Clearance Guard:
        /// Continuously measures the lowest & highest posed Renderer.bounds of DockedPrawn along the submarine's
        /// local +Y axis and enforces:
        ///   - Lowest foot/sole >= MinSafeDockedPrawnSoleY (-2.55m, i.e. +0.47m ABOVE closed bottom blast gate & +0.69m ABOVE outer belly!)
        ///   - Highest crown    <= MaxSafeDockedPrawnCrownY (+1.85m, safely below Y=+2.18m overhead gantry halo!)
        ///   - Updates _dockedShoulderClampSlide so all 4 overhead clamping jaws land flush on DockedPrawn's shoulders!
        /// </summary>
        private void CalibrateAndEnforceDockedPrawnClearance()
        {
            if (DockedPrawn == null || prawnDockCenter == null) return;

            SyncDockedPrawnWorldPose();

            if (!TryMeasurePrawnSubLocalYBounds(DockedPrawn, out float minSubY, out float maxSubY))
            {
                return;
            }

            float deltaLift = 0f;
            if (minSubY < MinSafeDockedPrawnSoleY - 0.005f)
            {
                deltaLift = MinSafeDockedPrawnSoleY - minSubY;
            }
            else if (maxSubY > MaxSafeDockedPrawnCrownY + 0.005f && minSubY > MinSafeDockedPrawnSoleY + 0.02f)
            {
                deltaLift = -Mathf.Min(maxSubY - MaxSafeDockedPrawnCrownY, minSubY - MinSafeDockedPrawnSoleY);
            }

            if (Mathf.Abs(deltaLift) > 0.005f)
            {
                _dockedLocalOffsetY = Mathf.Clamp(_dockedLocalOffsetY + deltaLift, -0.55f, 1.85f);
                SyncDockedPrawnWorldPose();
                minSubY += deltaLift;
                maxSubY += deltaLift;
            }

            DockedPrawnLowestSubY = minSubY;
            DockedPrawnHighestSubY = maxSubY;

            // Align the 4 #544 REV-3 overhead clamping jaws (baseline Y=+0.62m at slide=0) cleanly onto DockedPrawn's upper shoulder crown
            float targetShoulderY = Mathf.Clamp(maxSubY - 0.22f, 0.36f, 0.90f);
            float desiredSlide = Mathf.Clamp(0.62f - targetShoulderY, -0.26f, 0.32f);
            if (Mathf.Abs(desiredSlide - _dockedShoulderClampSlide) > 0.006f)
            {
                _dockedShoulderClampSlide = desiredSlide;
                ApplyMechanicalAnimations();
            }
        }

        private bool TryMeasurePrawnSubLocalYBounds(Exosuit exo, out float minSubY, out float maxSubY)
        {
            minSubY = float.PositiveInfinity;
            maxSubY = float.NegativeInfinity;
            if (exo == null || !exo.gameObject.activeInHierarchy) return false;

            Vector3 subOrigin = transform.position;
            Vector3 subUp = transform.up;
            float invScaleY = Mathf.Abs(transform.lossyScale.y) > 0.001f ? 1f / transform.lossyScale.y : 1f;

            bool found = false;
            var renderers = exo.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;

                string rn = r.gameObject.name.ToLowerInvariant();
                if (rn.Contains("vfx") || rn.Contains("fx") || rn.Contains("beam") || rn.Contains("glow") ||
                    rn.Contains("light") || rn.Contains("shadow") || rn.Contains("ui") || rn.Contains("canvas") ||
                    rn.Contains("bubble") || rn.Contains("jet"))
                {
                    continue;
                }

                if (r is SkinnedMeshRenderer smr)
                {
                    smr.updateWhenOffscreen = true;
                }

                Bounds wb = r.bounds;
                Vector3 ext = wb.extents;
                if (ext.sqrMagnitude < 1e-6f || ext.y > 4.0f) continue;

                float centerSubY = Vector3.Dot(wb.center - subOrigin, subUp) * invScaleY;
                float projHalfY = (Mathf.Abs(subUp.x) * ext.x + Mathf.Abs(subUp.y) * ext.y + Mathf.Abs(subUp.z) * ext.z) * invScaleY;
                float lo = centerSubY - projHalfY;
                float hi = centerSubY + projHalfY;
                if (lo < minSubY) minSubY = lo;
                if (hi > maxSubY) maxSubY = hi;
                found = true;
            }

            return found && minSubY < maxSubY;
        }

        private Vector4 _lastGatePose;
        private Vector3 _lastArmPose;
        private bool _hasMechanicalPose;
        private static readonly float[] ArmYawDegrees = { 180f, -90f, 90f, 0f };

        private void ApplyMechanicalAnimations(bool onlyIfChanged = false)
        {
            Vector4 gates = new Vector4(OuterPetalsOpen01, InnerBlastGateOpen01, ReactorAirlockFwdGateOpen01, ReactorVaultGateOpen01);
            Vector3 arms = new Vector3(FourArmsLatch01, ArmExtendOutOfHatch01, DockedPrawn ? _dockedShoulderClampSlide : 0f);
            if (onlyIfChanged && _hasMechanicalPose && gates.Equals(_lastGatePose) && arms.Equals(_lastArmPose)) return;
            _lastGatePose = gates;
            _lastArmPose = arms;
            _hasMechanicalPose = true;
            // Door 1 (Legacy fallback only; deleted under USER-FIX-20 single conformal bottom blast gate)
            if (outerPetalLeft != null)
                outerPetalLeft.localRotation = _petalLBaseRot * Quaternion.Euler(0f, 0f, -78f * OuterPetalsOpen01);
            if (outerPetalRight != null)
                outerPetalRight.localRotation = _petalRBaseRot * Quaternion.Euler(0f, 0f, 78f * OuterPetalsOpen01);

            // Single Bottom Gate (USER-FIX-06, USER-FIX-20 & GI1-06): Thick 220mm Conformal Bottom Pressure Blast Gate
            // mounted directly on the obliquely trimmed hull-flush drop-well mouth! Swings OUTWARD/DOWNWARD (+112 deg)
            // around its REAR (Aft -Z Unity / +X CAD) rim hinge for generous Prawn thruster clearance, and closes dead-flush at 0 deg!
            if (innerBlastGate != null)
            {
                float openDeg = 112f * InnerBlastGateOpen01;
                Quaternion swingRot = Quaternion.Euler(openDeg, 0f, 0f);
                if (_innerGateBasePos.z <= -23.80f)
                {
                    innerBlastGate.localPosition = _innerGateBasePos;
                    innerBlastGate.localRotation = _innerGateBaseRot * swingRot;
                }
                else
                {
                    // Legacy centered pivot fallback: rigid-body swing around the aft rim hinge at Z = -24.585m (CAD X = 54.585m)
                    Vector3 aftRimHinge = new Vector3(_innerGateBasePos.x, _innerGateBasePos.y, -24.585f);
                    Vector3 offsetFromHinge = _innerGateBasePos - aftRimHinge;
                    innerBlastGate.localPosition = aftRimHinge + (swingRot * offsetFromHinge);
                    innerBlastGate.localRotation = _innerGateBaseRot * swingRot;
                }
            }

            // Door 2a & 2b (NEXT-16 + NEXT-20): Spacecraft Dual-Door Watertight Airlock Vestibule
            // Forward leaves swing toward the reactor (+Z); aft leaves swing toward the vestibule.
            // and physically seal (Layer 0 + clickable _Leaf triggers) whenever <50% open!
            if (reactorAirlockFwdLeftGate != null)
                reactorAirlockFwdLeftGate.localRotation = _airlockFwdLeftBaseRot * Quaternion.Euler(0f, -90f * ReactorAirlockFwdGateOpen01, 0f);
            if (reactorAirlockFwdGate != null)
                reactorAirlockFwdGate.localRotation = _airlockFwdGateBaseRot * Quaternion.Euler(0f, +90f * ReactorAirlockFwdGateOpen01, 0f);
            if (reactorTunnelVaultGate != null)
                reactorTunnelVaultGate.localRotation = _vaultGateBaseRot * Quaternion.Euler(0f, -90f * ReactorVaultGateOpen01, 0f);
            if (reactorAirlockAftRightGate != null)
                reactorAirlockAftRightGate.localRotation = _airlockAftRightBaseRot * Quaternion.Euler(0f, +90f * ReactorVaultGateOpen01, 0f);
            if (_c09AirlockSealFwd != null)
                _c09AirlockSealFwd.enabled = ReactorAirlockFwdGateOpen01 < 0.5f;
            if (_c09AirlockSealAft != null)
                _c09AirlockSealAft.enabled = ReactorVaultGateOpen01 < 0.5f;
            if (_c09AirlockLeafTriggerFwd != null)
            {
                bool wantLeafFwd = ReactorAirlockFwdGateOpen01 < 0.5f;
                if (_c09AirlockLeafTriggerFwd.enabled != wantLeafFwd)
                {
                    _c09AirlockLeafTriggerFwd.enabled = wantLeafFwd;
                    if (wantLeafFwd) NuclearPowerGridSystem.IgnorePlayerAllColliders(_c09AirlockLeafTriggerFwd);
                }
            }
            if (_c09AirlockLeafTriggerAft != null)
            {
                bool wantLeafAft = ReactorVaultGateOpen01 < 0.5f;
                if (_c09AirlockLeafTriggerAft.enabled != wantLeafAft)
                {
                    _c09AirlockLeafTriggerAft.enabled = wantLeafAft;
                    if (wantLeafAft) NuclearPowerGridSystem.IgnorePlayerAllColliders(_c09AirlockLeafTriggerAft);
                }
            }

            // USER-FIX-79 (#544 REV-3): 4-Fold Rotational Iris (Pinwheel) Cardinal-Plane Symmetry, Canon Top-Grab,
            // Ceiling-Tuck Wrist Joint (Z_W=+2.539m), L1=1.50m, L2=1.90m, L3=1.90..2.76m — mathematically verified
            // 0.000000m joint gap, +0.441m inside outer hull skin, +0.111m ceiling clearance across 4 arms x 201 frames!
            if (_hasMoonpoolSideArmPivots)
            {
                // Exact cardinal-plane rotational iris yaws (Unity +Y): Arm 1 Port-Fwd (+180), Arm 2 Stbd-Fwd (-90), Arm 3 Port-Aft (+90), Arm 4 Stbd-Aft (0)


                // Exact #544 REV-3 4-keyframe pitch + analytic parabolic lift-arch (bump = 4 * ext * (1 - ext)):
                // Stowed  (latch=0, ext=0): (+15, -169, +159, slide=0.00)
                // Docked  (latch=1, ext=0): (+16, -168, +156, slide=0.00)
                // Approach(latch=0, ext=1): ( +2,   -2,   +2, slide=0.86)
                // Grab    (latch=1, ext=1): (  0,   -2,   -1, slide=0.86)
                float ext = Mathf.Clamp01(ArmExtendOutOfHatch01);
                float bump = 4f * ext * (1f - ext);

                float sRet = Mathf.Lerp(15f, 16f, FourArmsLatch01);
                float eRet = Mathf.Lerp(-169f, -168f, FourArmsLatch01);
                float wRet = Mathf.Lerp(159f, 156f, FourArmsLatch01);

                float sExt = Mathf.Lerp(2f, 0f, FourArmsLatch01);
                float eExt = -2f;
                float wExt = Mathf.Lerp(2f, -1f, FourArmsLatch01);

                float shoulderPitch = Mathf.Lerp(sRet, sExt, ext) + 22f * bump;
                float elbowPitch = Mathf.Lerp(eRet, eExt, ext);
                float wristPitch = Mathf.Lerp(wRet, wExt, ext) - 22f * bump;
                float dockedSlideAdj = (DockedPrawn != null ? _dockedShoulderClampSlide : 0f) * FourArmsLatch01 * (1f - ext);
                // [A1-07] Clamp max piston slide strictly within physical piston-rod link stroke (<= 0.48m)
                // so at high extension (e.g. t=0.72..1.0) _moonpoolClampPistons NEVER detaches or floats past the rod!
                float rawClampSlide = MaxSafeClampPistonSlide * Mathf.Pow(ext, 1.35f) + dockedSlideAdj;

                for (int i = 0; i < 4; i++)
                {
                    if (_moonpoolSideArms[i] == null) continue;

                    if (_hasMultiJointMoonpoolArms)
                    {
                        float yaw = ArmYawDegrees[i];
                        bool hasRod = _moonpoolPistonRods[i] != null;
                        float maxAllowedSlide = hasRod ? MaxSafeClampPistonSlide : 0.08f;
                        float clampSlide = Mathf.Clamp(rawClampSlide, -0.26f, maxAllowedSlide);

                        _moonpoolSideArms[i].localRotation = _moonpoolSideArmBaseRots[i] * Quaternion.Euler(0f, yaw, shoulderPitch);
                        if (_moonpoolElbowJoints[i] != null)
                            _moonpoolElbowJoints[i].localRotation = _moonpoolElbowBaseRots[i] * Quaternion.Euler(0f, 0f, elbowPitch);
                        if (_moonpoolWristJoints[i] != null)
                            _moonpoolWristJoints[i].localRotation = _moonpoolWristBaseRots[i] * Quaternion.Euler(0f, 0f, wristPitch);
                        if (_moonpoolClampPistons[i] != null)
                        {
                            _moonpoolClampPistons[i].localPosition = _moonpoolClampBasePos[i] + new Vector3(0f, -clampSlide, 0f);
                            // #544 REV-3: Constant -45 deg yaw aims every C-clamp pad dead-radially inward onto Prawn top crown!
                            _moonpoolClampPistons[i].localRotation = Quaternion.Euler(0f, -45f, 0f);
                        }
                        if (hasRod)
                        {
                            // [A1-07] Socket rod +4cm deep inside ClampJaw's [-0.127..+0.127] collar across 100% of stroke -> 0.0mm detachment!
                            Vector3 baseS = _moonpoolPistonRodBaseScale[i];
                            float sx = Mathf.Abs(baseS.x) > 0.001f ? baseS.x : 1f;
                            float sz = Mathf.Abs(baseS.z) > 0.001f ? baseS.z : 1f;
                            float baseDist = Mathf.Abs(_moonpoolClampBasePos[i].y) > 0.1f ? Mathf.Abs(_moonpoolClampBasePos[i].y) : 1.90f;
                            float rodLen = Mathf.Max(0.25f, baseDist + clampSlide + 0.04f);
                            _moonpoolPistonRods[i].localScale = new Vector3(sx, rodLen, sz);
                        }
                    }
                    else
                    {
                        // Single-pivot Moonpool fallback
                        float sideInward = _moonpoolSideArms[i].localPosition.x < 0f ? 1f : -1f;
                        float deg = sideInward * (14f * FourArmsLatch01 - 10f * ArmExtendOutOfHatch01);
                        _moonpoolSideArms[i].localRotation = _moonpoolSideArmBaseRots[i] * Quaternion.Euler(0f, 0f, deg);
                    }
                }
            }

            // Legacy/fallback 4 claw arm telemetry pivots
            for (int i = 0; i < dockingClawArms.Length; i++)
            {
                if (dockingClawArms[i] == null) continue;
                dockingClawArms[i].localRotation = _clawBaseRots[i] * Quaternion.Euler(0f, 0f, -20f * FourArmsLatch01);
            }
        }

        /// <summary>
        /// USER-FIX-02: Asynchronously instantiates & mounts the 4 REAL official Unknown Worlds vanilla Subnautica
        /// 3D Prawn Arm prefabs (Drill, Grappling, Propulsion, Torpedo from Exosuit.armPrefabs) cleanly inside the
        /// 4 glowing cyan wall rack sockets on Prawn_Arm_Swap_Rack!
        /// </summary>
        private IEnumerator MountOfficialVanillaPrawnArmsRoutine()
        {
            if (_mountedOfficialRackArms.Count >= 4) yield break;

            Exosuit exosuitTemplate = DockedPrawn;
            if (exosuitTemplate == null)
            {
                CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(TechType.Exosuit, false);
                yield return task;
                GameObject exoPrefab = task != null ? task.GetResult() : null;
                if (exoPrefab != null)
                {
                    exosuitTemplate = exoPrefab.GetComponent<Exosuit>();
                }
            }

            if (exosuitTemplate == null || exosuitTemplate.armPrefabs == null || exosuitTemplate.armPrefabs.Length == 0)
            {
                yield break;
            }

            // Hide legacy crude placeholder arm meshes if still present in an older asset bundle
            HideLegacyPlaceholderRackMeshes();

            var rackRoot = transform.Find("Alfa_OfficialVanillaPrawnArmsRack") ?? new GameObject("Alfa_OfficialVanillaPrawnArmsRack").transform;
            rackRoot.SetParent(transform, false);

            TechType[] targetArmTechs =
            {
                TechType.ExosuitDrillArmModule,
                TechType.ExosuitGrapplingArmModule,
                TechType.ExosuitPropulsionArmModule,
                TechType.ExosuitTorpedoArmModule
            };

            var rig = GetComponent<AlfaSubRig>();

            for (int slot = 0; slot < targetArmTechs.Length; slot++)
            {
                TechType wantTech = targetArmTechs[slot];
                GameObject sourcePrefab = null;
                for (int k = 0; k < exosuitTemplate.armPrefabs.Length; k++)
                {
                    var ap = exosuitTemplate.armPrefabs[k];
                    if (ap.techType == wantTech && ap.prefab != null)
                    {
                        sourcePrefab = ap.prefab;
                        break;
                    }
                }
                if (sourcePrefab == null) continue;

                // Resolve exact wall socket position (explicit pivot if exported, else CAD Prawn_Arm_Rack_Bay 4-slot spacing)
                Transform socketNode = (rig != null ? (rig.FindNode($"Pivot_Prawn_Arm_Rack_Slot_{slot}") ?? rig.FindNode($"Prawn_Arm_Rack_Socket_{slot + 1}")) : null)
                    ?? NuclearPowerGridSystem.FindDeepChild(transform, $"Pivot_Prawn_Arm_Rack_Slot_{slot}")
                    ?? NuclearPowerGridSystem.FindDeepChild(transform, $"Prawn_Arm_Rack_Socket_{slot + 1}");

                string slotName = $"OfficialPrawnArmSlot_{slot + 1}_{wantTech}";
                var oldAnchor = rackRoot.Find(slotName);
                if (oldAnchor != null)
                {
                    var previous = oldAnchor.Find($"Vanilla_{wantTech}_Model");
                    if (previous != null && _mountedOfficialRackArms.Contains(previous.gameObject)) continue;
                    oldAnchor.SetParent(null, false);
                    oldAnchor.gameObject.SetActive(false);
                    Destroy(oldAnchor.gameObject);
                }
                var mountAnchor = new GameObject(slotName);
                mountAnchor.transform.SetParent(rackRoot, false);
                if (socketNode != null)
                {
                    mountAnchor.transform.position = socketNode.position;
                    mountAnchor.transform.rotation = socketNode.rotation;
                }
                else
                {
                    // Starboard wall rack X=[52.38..53.62], Unity X=+2.46, Unity Y=+0.54m cyan collar (matching -1.26m catwalk!)
                    float shipX = Mathf.Lerp(52.38f, 53.62f, slot / 3f);
                    mountAnchor.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(shipX, 0.54f, 2.46f);
                    mountAnchor.transform.localRotation = Quaternion.identity;
                }

                // Instantiate inactive so zero vanilla arm scripts Awake/run, then strip all gameplay components cleanly
                bool prevPrefabActive = sourcePrefab.activeSelf;
                sourcePrefab.SetActive(false);
                GameObject armClone = null;
                try
                {
                    armClone = Instantiate(sourcePrefab, mountAnchor.transform, false);
                }
                finally
                {
                    sourcePrefab.SetActive(prevPrefabActive);
                }
                if (armClone == null) continue;

                armClone.name = $"Vanilla_{wantTech}_Model";
                StripNonVisualComponents(armClone);

                // IT11-07: Orient official Prawn arm RIGHT-SIDE-UP: round shoulder attach socket AT TOP (+Y) tucked
                // cleanly into the dark charcoal cyan-lit collar, tool tips (Drill/Grapple/Propulsion/Torpedo) pointing
                // cleanly DOWNWARD (-Y), with detail face looking INWARD (-X) toward the catwalk & camera!
                armClone.transform.localPosition = Vector3.zero;
                armClone.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
                armClone.transform.localScale = Vector3.one;
                armClone.SetActive(true);

                // Ensure SkinnedMeshRenderers update offscreen so BakeMesh & bounds reflect exact pose
                var smrs = armClone.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                for (int s = 0; s < smrs.Length; s++)
                {
                    if (smrs[s] != null) smrs[s].updateWhenOffscreen = true;
                }

                // Wait 1 frame so Unity flushes bone transforms before Pass-1 scale & Pass-2 exact collar tuck!
                // GI4-05 & VIS17-04: targetHeight = 0.78f; nudge Arm #2 (slot==1) -3cm down (tuck 0.06 vs 0.09) so 0 crescent lip clip!
                yield return null;
                ScaleMountedArmToTargetHeight(armClone, mountAnchor.transform, targetHeight: 0.78f);
                yield return null;
                AlignMountedArmTopFlushInCollar(armClone, mountAnchor.transform, collarTopTuckY: slot == 1 ? 0.06f : 0.09f);

                if (slot >= 0 && slot < _individualRackArmTriggers.Length && _individualRackArmTriggers[slot] != null)
                {
                    Vector3 anchorSubLocal = transform.InverseTransformPoint(mountAnchor.transform.position);
                    _individualRackArmTriggers[slot].transform.localPosition = new Vector3(
                        Mathf.Min(anchorSubLocal.x, 2.360f),
                        anchorSubLocal.y - 0.360f,
                        anchorSubLocal.z);
                }

                _mountedOfficialRackArms.Add(armClone);
            }
        }

        private void HideLegacyPlaceholderRackMeshes()
        {
            string[] legacyNames = { "Prawn_Arm_Tools_Orange", "Prawn_Arm_Tools_Titanium" };
            for (int i = 0; i < legacyNames.Length; i++)
            {
                var t = NuclearPowerGridSystem.FindDeepChild(transform, legacyNames[i]);
                if (t != null) t.gameObject.SetActive(false);
            }
        }

        private static void StripNonVisualComponents(GameObject root)
        {
            if (root == null) return;

            // IT11-01: Strip all gameplay MonoBehaviours FIRST (before LineRenderer/ParticleSystem/Collider!)
            // so [RequireComponent(typeof(LineRenderer))] scripts like VFXElectricLine never throw removal errors!
            // Run 2 passes to satisfy any nested MonoBehaviour RequireComponent dependencies cleanly.
            for (int pass = 0; pass < 2; pass++)
            {
                var behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = behaviours.Length - 1; i >= 0; i--)
                {
                    var mb = behaviours[i];
                    if (mb == null || mb is SkyApplier) continue;
                    DestroyImmediate(mb);
                }
            }

            var lineRenderers = root.GetComponentsInChildren<LineRenderer>(true);
            for (int i = 0; i < lineRenderers.Length; i++)
            {
                if (lineRenderers[i] != null) DestroyImmediate(lineRenderers[i]);
            }

            var trailRenderers = root.GetComponentsInChildren<TrailRenderer>(true);
            for (int i = 0; i < trailRenderers.Length; i++)
            {
                if (trailRenderers[i] != null) DestroyImmediate(trailRenderers[i]);
            }

            var particleRenderers = root.GetComponentsInChildren<ParticleSystemRenderer>(true);
            for (int i = 0; i < particleRenderers.Length; i++)
            {
                if (particleRenderers[i] != null) DestroyImmediate(particleRenderers[i]);
            }

            var particles = root.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] != null) DestroyImmediate(particles[i]);
            }

            var lights = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null) DestroyImmediate(lights[i]);
            }

            var colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null) DestroyImmediate(colliders[i]);
            }

            var rbs = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                if (rbs[i] != null) DestroyImmediate(rbs[i]);
            }

            var anims = root.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < anims.Length; i++)
            {
                if (anims[i] != null) DestroyImmediate(anims[i]);
            }

            var audios = root.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audios.Length; i++)
            {
                if (audios[i] != null) DestroyImmediate(audios[i]);
            }
        }

        /// <summary>
        /// IT10-03, IT11-01 & IT11-07: Pass 1 scales the official vanilla Prawn arm cleanly to targetHeight using exact
        /// SkinnedMeshRenderer.BakeMesh / non-readable bounds fallback (0 Unity errors!).
        /// </summary>
        private static void ScaleMountedArmToTargetHeight(GameObject armClone, Transform socketAnchor, float targetHeight)
        {
            if (armClone == null || socketAnchor == null) return;
            if (!TryComputeExactLocalVertexBounds(armClone, socketAnchor, out Vector3 min1, out Vector3 max1))
                return;

            Vector3 size1 = max1 - min1;
            float primarySpan = size1.y > 0.15f ? size1.y : Mathf.Max(size1.x, Mathf.Max(size1.y, size1.z));
            if (primarySpan > 0.05f)
            {
                float scaleFactor = Mathf.Clamp(targetHeight / primarySpan, 0.35f, 1.35f);
                armClone.transform.localScale = Vector3.one * scaleFactor;
            }
        }

        /// <summary>
        /// IT11-07: Pass 2 (run 1 frame after scaling so Unity updates SkinnedMeshRenderer bones) plugs the arm's
        /// top shoulder socket cleanly UP INSIDE the dark charcoal cyan-lit collar (collarTopTuckY = +0.07m -> Y=+0.73m
        /// dead-center inside the 0.65..0.77m charcoal collar) for 0.0mm floating gap!
        /// </summary>
        private static void AlignMountedArmTopFlushInCollar(GameObject armClone, Transform socketAnchor, float collarTopTuckY)
        {
            if (armClone == null || socketAnchor == null) return;
            if (!TryComputeExactLocalVertexBounds(armClone, socketAnchor, out Vector3 min2, out Vector3 max2))
                return;

            Vector3 center2 = 0.5f * (min2 + max2);
            armClone.transform.localPosition -= new Vector3(center2.x, max2.y - collarTopTuckY, center2.z);
        }

        private static bool TryComputeExactLocalVertexBounds(GameObject armClone, Transform socketAnchor, out Vector3 outMin, out Vector3 outMax)
        {
            outMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            outMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            bool foundAny = false;

            Matrix4x4 worldToSocket = socketAnchor.worldToLocalMatrix;
            Mesh tempBaked = new Mesh();
            try
            {
                var renderers = armClone.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;

                    // Skip VFX / beam / muzzle helper meshes that would skew the solid mechanical arm bounds
                    string rn = r.gameObject.name.ToLowerInvariant();
                    if (rn.Contains("vfx") || rn.Contains("beam") || rn.Contains("fx") || rn.Contains("glow") || rn.Contains("muzzle") || rn.Contains("laser"))
                        continue;

                    Mesh meshToRead = null;
                    Matrix4x4 localToWorld = r.transform.localToWorldMatrix;

                    if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                    {
                        if (smr.sharedMesh.isReadable)
                        {
                            tempBaked.Clear();
                            smr.BakeMesh(tempBaked);
                            meshToRead = tempBaked;
                            localToWorld = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                        }
                        else
                        {
                            // IT11-01 & IT11-07: Non-readable SkinnedMeshRenderer -> use posed world-space smr.bounds (0 errors!)
                            Bounds wb = smr.bounds;
                            Vector3 wMin = wb.min;
                            Vector3 wMax = wb.max;
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMin.x, wMin.y, wMin.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMax.x, wMin.y, wMin.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMin.x, wMax.y, wMin.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMax.x, wMax.y, wMin.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMin.x, wMin.y, wMax.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMax.x, wMin.y, wMax.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMin.x, wMax.y, wMax.z)), ref outMin, ref outMax);
                            EncapsulatePoint(worldToSocket.MultiplyPoint3x4(new Vector3(wMax.x, wMax.y, wMax.z)), ref outMin, ref outMax);
                            foundAny = true;
                            continue;
                        }
                    }
                    else
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null)
                        {
                            meshToRead = mf.sharedMesh;
                        }
                    }

                    if (meshToRead == null) continue;
                    Matrix4x4 toSocket = worldToSocket * localToWorld;

                    if (meshToRead.isReadable && meshToRead.vertexCount > 0)
                    {
                        Vector3[] verts = meshToRead.vertices;
                        for (int v = 0; v < verts.Length; v++)
                        {
                            EncapsulatePoint(toSocket.MultiplyPoint3x4(verts[v]), ref outMin, ref outMax);
                            foundAny = true;
                        }
                    }
                    else
                    {
                        // IT11-01: Safe non-readable mesh fallback (e.g. torpedo_innr1_geo) using 8 local Bounds corners -> 0 Unity errors!
                        Bounds mb = meshToRead.bounds;
                        Vector3 bMin = mb.min;
                        Vector3 bMax = mb.max;
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                        EncapsulatePoint(toSocket.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                        foundAny = true;
                    }
                }
            }
            finally
            {
                DestroyImmediate(tempBaked);
            }

            return foundAny;
        }

        private static void EncapsulatePoint(Vector3 p, ref Vector3 outMin, ref Vector3 outMax)
        {
            if (p.x < outMin.x) outMin.x = p.x;
            if (p.y < outMin.y) outMin.y = p.y;
            if (p.z < outMin.z) outMin.z = p.z;
            if (p.x > outMax.x) outMax.x = p.x;
            if (p.y > outMax.y) outMax.y = p.y;
            if (p.z > outMax.z) outMax.z = p.z;
        }

        private static void SetAnimatorBoolIfPresent(Animator anim, string paramName, bool value)
        {
            if (anim == null || !anim.isActiveAndEnabled) return;
            var pars = anim.parameters;
            if (pars == null) return;
            for (int i = 0; i < pars.Length; i++)
            {
                if (pars[i].type == AnimatorControllerParameterType.Bool &&
                    string.Equals(pars[i].name, paramName, StringComparison.Ordinal))
                {
                    anim.SetBool(paramName, value);
                    return;
                }
            }
        }

        private void ApplyDockedArmTuck(Exosuit exo, bool docked, bool immediateSnap = false)
        {
            if (exo == null) return;
            try
            {
                if (docked)
                {
                    var smrs = exo.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    for (int i = 0; i < smrs.Length; i++)
                    {
                        if (smrs[i] != null) smrs[i].updateWhenOffscreen = true;
                    }
                }

                if (exo.mainAnimator != null)
                {
                    // NEXT-30: Drive Subnautica's authentic Exosuit AnimatorController parameters:
                    //   - "cyclops_dock" (cinematics layer: exo_cyclops_launchbay_dock -> exo_docked compact leg-tucked pose)
                    //   - "onGround" & "sit" (base layer: Sit.seat_in -> Sit.seat_idle folded crouch when unpiloted)
                    SetAnimatorBoolIfPresent(exo.mainAnimator, "cyclops_dock", docked);
                    SetAnimatorBoolIfPresent(exo.mainAnimator, "onGround", docked);
                    bool pilotInside = Player.main != null && Player.main.GetVehicle() == exo;
                    SetAnimatorBoolIfPresent(exo.mainAnimator, "sit", docked && !pilotInside);
                    if (!docked)
                    {
                        SetAnimatorBoolIfPresent(exo.mainAnimator, "moonpool_dock", false);
                    }
                    else if (immediateSnap && exo.mainAnimator.isActiveAndEnabled)
                    {
                        int cinLayer = exo.mainAnimator.GetLayerIndex("cinematics");
                        if (cinLayer >= 0)
                        {
                            exo.mainAnimator.Play("exo_docked", cinLayer, 1f);
                        }
                        exo.mainAnimator.Update(0f);
                    }
                }

                if (docked)
                {
                    if (!_hasSavedArmRots)
                    {
                        if (exo.leftArmAttach != null) _savedLeftArmRot = exo.leftArmAttach.localRotation;
                        if (exo.rightArmAttach != null) _savedRightArmRot = exo.rightArmAttach.localRotation;
                        _hasSavedArmRots = true;
                    }
                    // Gently tuck both outstretched Prawn arms downward & inward so 0% touches the R=1.74m circular glass railing!
                    if (exo.leftArmAttach != null)
                        exo.leftArmAttach.localRotation = _savedLeftArmRot * Quaternion.Euler(52f, 18f, -16f);
                    if (exo.rightArmAttach != null)
                        exo.rightArmAttach.localRotation = _savedRightArmRot * Quaternion.Euler(52f, -18f, 16f);
                }
                else if (_hasSavedArmRots)
                {
                    if (exo.leftArmAttach != null) exo.leftArmAttach.localRotation = _savedLeftArmRot;
                    if (exo.rightArmAttach != null) exo.rightArmAttach.localRotation = _savedRightArmRot;
                    _hasSavedArmRots = false;
                }
            }
            catch
            {
                // Ignore if Exosuit animator/arm transforms aren't active
            }
        }

        // =====================================================================
        // NEXT-36 & NEXT-18: BOTTOM BLAST GATE PERSONNEL ACCESS & BOARDING LADDER
        // =====================================================================

        private void EnsureBottomGatePersonnelAccessAndBoardingLadder()
        {
            // 1. NEXT-18: Hide legacy Port (-1.57, -24.32) hanging vertical ladder if an older un-repacked bundle is loaded,
            //    while preserving the new sculpted Dead-Aft Prawn_Access_Ladder at (0.00, Y, -24.76)!
            bool hasAftSculptedLadder = false;
            Transform ladTf = NuclearPowerGridSystem.FindDeepChild(transform, "Prawn_Access_Ladder");
            if (ladTf != null)
            {
                Renderer lr = ladTf.GetComponent<Renderer>() ?? ladTf.GetComponentInChildren<Renderer>(true);
                if (lr != null)
                {
                    Vector3 localCenter = transform.InverseTransformPoint(lr.bounds.center);
                    if (Mathf.Abs(localCenter.x) > 0.65f)
                    {
                        // Legacy port-catwalk hanging vertical ladder -> hide completely!
                        ladTf.gameObject.SetActive(false);
                    }
                    else
                    {
                        hasAftSculptedLadder = true;
                    }
                }
            }

            // Build sleek procedural Alterra straight boarding ladder at Dead Aft (0.00, -2.30..-1.26, -24.74) ONLY as fallback
            // if running before AlfaSubAssets.bin repack!
            if (!hasAftSculptedLadder && _proceduralBoardingLadderRoot == null)
            {
                Transform existingLad = transform.Find("Alfa_PrawnAftBoardingLadder_Visual");
                if (existingLad != null)
                {
                    _proceduralBoardingLadderRoot = existingLad.gameObject;
                }
                else
                {
                    _proceduralBoardingLadderRoot = new GameObject("Alfa_PrawnAftBoardingLadder_Visual");
                    _proceduralBoardingLadderRoot.transform.SetParent(transform, false);
                    _proceduralBoardingLadderRoot.transform.localPosition = new Vector3(0f, 0f, -24.74f);
                    _proceduralBoardingLadderRoot.transform.localRotation = Quaternion.identity;

                    if (_proceduralLadderTiMat == null)
                    {
                        _proceduralLadderTiMat = AlfaSubController.CreateSafeMeshMaterial(
                            "Alfa_PrawnLadder_Titanium_Shared", new Color(0.76f, 0.81f, 0.86f, 1f), false, 0f);
                    }
                    if (_proceduralLadderCyanMat == null)
                    {
                        _proceduralLadderCyanMat = AlfaSubController.CreateSafeMeshMaterial(
                            "Alfa_PrawnLadder_Cyan_Shared", new Color(0.14f, 0.88f, 1.00f, 1f), true, 1.35f);
                    }

                    // Left & Right vertical stiles (Y = -2.32 .. -1.24, spacing 0.46m)
                    CreateClawPart(_proceduralBoardingLadderRoot.transform, "LadderStile_L", PrimitiveType.Cylinder,
                        new Vector3(-0.23f, -1.78f, 0.04f), Vector3.zero, new Vector3(0.042f, 0.56f, 0.042f), _proceduralLadderTiMat);
                    CreateClawPart(_proceduralBoardingLadderRoot.transform, "LadderStile_R", PrimitiveType.Cylinder,
                        new Vector3(+0.23f, -1.78f, 0.04f), Vector3.zero, new Vector3(0.042f, 0.56f, 0.042f), _proceduralLadderTiMat);
                    CreateClawPart(_proceduralBoardingLadderRoot.transform, "LadderGlowStrip_L", PrimitiveType.Cube,
                        new Vector3(-0.23f, -1.78f, 0.064f), Vector3.zero, new Vector3(0.014f, 1.04f, 0.010f), _proceduralLadderCyanMat);
                    CreateClawPart(_proceduralBoardingLadderRoot.transform, "LadderGlowStrip_R", PrimitiveType.Cube,
                        new Vector3(+0.23f, -1.78f, 0.064f), Vector3.zero, new Vector3(0.014f, 1.04f, 0.010f), _proceduralLadderCyanMat);

                    // 4 anti-slip horizontal rungs from Y = -2.14 up to -1.36
                    for (int r = 0; r < 4; r++)
                    {
                        float ry = Mathf.Lerp(-2.14f, -1.36f, r / 3f);
                        CreateClawPart(_proceduralBoardingLadderRoot.transform, $"LadderRung_{r + 1}", PrimitiveType.Cylinder,
                            new Vector3(0f, ry, 0.04f), new Vector3(0f, 0f, 90f), new Vector3(0.028f, 0.23f, 0.028f), _proceduralLadderTiMat);
                    }
                    AlfaVanillaReuseLibrary.RebindToSubSkyApplier(_proceduralBoardingLadderRoot, transform);
                }
            }

            // 2. Solid Layer-0 Walkable Bottom Blast-Gate Safety Deck (Y_top = -2.30m when gate is sealed; disabled when gate opens!)
            Transform existingDeck = transform.Find("PrawnBay_BottomGateWalkDeck");
            GameObject deckGo = existingDeck != null ? existingDeck.gameObject : new GameObject("PrawnBay_BottomGateWalkDeck");
            deckGo.transform.SetParent(transform, false);
            deckGo.transform.localPosition = new Vector3(0f, -2.36f, -23.42f);
            deckGo.transform.localRotation = Quaternion.identity;
            deckGo.layer = 0;
            _bottomGateWalkDeckCollider = deckGo.GetComponent<BoxCollider>() ?? deckGo.AddComponent<BoxCollider>();
            _bottomGateWalkDeckCollider.isTrigger = false;
            _bottomGateWalkDeckCollider.center = Vector3.zero;
            _bottomGateWalkDeckCollider.size = new Vector3(2.36f, 0.12f, 2.68f); // Z = [-24.76..-22.08], top = -2.30m flush with aft ladder foot!

            // 3. Exterior Bottom Blast Gate Personnel Boarding HandTarget
            _bottomGateExteriorTrigger = SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnBottomGate_Exterior",
                new Vector3(0f, -3.42f, -23.00f),
                new Vector3(2.85f, 1.35f, 2.95f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Board Alfa-705 (Prawn Bay Bottom Blast Gate)", "从海虾舱底部大闸门登舰", "Войти на «Альфу-705» через нижние ворота дока"),
                () => AlfaLoc.Pick("Cycles pressure lock & opens ventral blast gate", "开启海虾舱底部耐压大闸门进入安全踏台", "Запустить цикл шлюза и открыть нижние ворота"),
                () => BoardViaPrawnBottomGate(),
                null,
                HandReticle.IconType.Hand);

            // 4. Interior Bottom Blast Gate Personnel Disembark HandTargets (floor hatch + lower collar wall switch)
            _bottomGateInteriorTrigger = SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnBottomGate_Interior",
                new Vector3(0f, -2.27f, -23.10f),
                new Vector3(1.56f, 0.10f, 1.56f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Disembark (Prawn Bay Bottom Blast Gate)", "从海虾舱底部大闸门离舰下水", "Выйти через нижние ворота дока «КРАБа»"),
                () => AlfaLoc.Pick("Seals airlock, opens bottom blast gate & dives out", "闭锁内气闸、开启底部大闸门潜入深海", "Закрыть внутренний шлюз и выйти через нижние ворота"),
                () => ExitViaPrawnBottomGate(),
                null,
                HandReticle.IconType.Hand);

            _bottomGateInteriorPanelTrigger = SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnBottomGate_Panel",
                new Vector3(+1.18f, -1.35f, -24.38f),
                new Vector3(0.36f, 0.48f, 0.30f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Disembark (Prawn Bay Bottom Blast Gate)", "从海虾舱底部大闸门离舰下水", "Выйти через нижние ворота дока «КРАБа»"),
                () => AlfaLoc.Pick("Seals airlock, opens bottom blast gate & dives out", "闭锁内气闸、开启底部大闸门潜入深海", "Закрыть внутренний шлюз и выйти через нижние ворота"),
                () => ExitViaPrawnBottomGate(),
                null,
                HandReticle.IconType.Hand);

            // 5. Fallback Boarding Straight Ladder HandTargets (auto-disabled if LadderAirlockSystem already placed Interact_Ladder_4 at Z < -24.4)
            _fallbackBoardingLadderBottomTrigger = SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnBoardingLadder_Bottom",
                new Vector3(0f, -1.52f, -24.58f),
                new Vector3(0.92f, 1.45f, 0.65f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Climb Up Boarding Ladder (To Annular Catwalk)", "向上攀爬登舱直梯（至环形步道）", "Подняться на кольцевые мостки"),
                () => string.Empty,
                () => ClimbPrawnBayBoardingLadder(true),
                null,
                HandReticle.IconType.Hand);

            _fallbackBoardingLadderTopTrigger = SpawnPrawnBayInteractiveTrigger(
                "Interact_PrawnBoardingLadder_Top",
                new Vector3(0f, -0.52f, -24.84f),
                new Vector3(0.92f, 1.35f, 0.65f),
                Quaternion.identity,
                () => AlfaLoc.Pick("Climb Down Boarding Ladder (To Bottom Gate)", "向下攀爬登舱直梯（至底部大闸门）", "Спуститься к нижним воротам"),
                () => string.Empty,
                () => ClimbPrawnBayBoardingLadder(false),
                null,
                HandReticle.IconType.Hand);
        }

        private void UpdateBottomGatePersonnelTriggersAndProximity()
        {
            bool gateClosedAndIdle = !_isPersonnelGateTransiting &&
                                     InnerBlastGateOpen01 < 0.08f &&
                                     State != BaySequenceState.OpeningInnerBlastGate &&
                                     State != BaySequenceState.CapturingPrawn &&
                                     State != BaySequenceState.OpeningBottomForDrop &&
                                     State != BaySequenceState.ReleasingPrawn;

            // The transit coroutine owns the lower deck until the player has landed and the gate has sealed.
            if (!_isPersonnelGateTransiting && _bottomGateWalkDeckCollider != null && _bottomGateWalkDeckCollider.enabled != gateClosedAndIdle)
            {
                _bottomGateWalkDeckCollider.enabled = gateClosedAndIdle;
                if (gateClosedAndIdle && DockedPrawn != null)
                {
                    SetExosuitSubmarineCollisionIgnored(DockedPrawn, true);
                }
            }

            Player player = Player.main;
            if (player == null) return;

            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            AlfaInteriorController interior = (_sub != null ? _sub.InteriorController : null) ?? GetComponent<AlfaInteriorController>();
            bool inside = (interior != null && interior.IsPlayerInside) ||
                          (player.GetCurrentSub() != null && player.GetCurrentSub().gameObject == gameObject);
            bool inVehicle = player.GetVehicle() != null;

            bool showExterior = !inside && !inVehicle && !_isPersonnelGateTransiting;
            if (_bottomGateExteriorTrigger != null && _bottomGateExteriorTrigger.enabled != showExterior)
            {
                _bottomGateExteriorTrigger.enabled = showExterior;
            }

            bool showInterior = inside && !inVehicle && !_isPersonnelGateTransiting;
            if (_bottomGateInteriorTrigger != null && _bottomGateInteriorTrigger.enabled != showInterior)
            {
                _bottomGateInteriorTrigger.enabled = showInterior;
                if (showInterior) NuclearPowerGridSystem.IgnorePlayerAllColliders(_bottomGateInteriorTrigger);
            }
            if (_bottomGateInteriorPanelTrigger != null && _bottomGateInteriorPanelTrigger.enabled != showInterior)
            {
                _bottomGateInteriorPanelTrigger.enabled = showInterior;
                if (showInterior) NuclearPowerGridSystem.IgnorePlayerAllColliders(_bottomGateInteriorPanelTrigger);
            }

            // Auto-defer to LadderAirlockSystem's Interact_Ladder_4_Bottom/Top if already positioned at Dead Aft (|X|<0.45, Z<-24.4)
            Transform lad4Bot = transform.Find("Interact_Ladder_4_Bottom");
            bool lad4AlignedAft = lad4Bot != null &&
                                  Mathf.Abs(lad4Bot.localPosition.x) < 0.45f &&
                                  lad4Bot.localPosition.z < -24.40f;
            bool showFallbackLadder = showInterior && !lad4AlignedAft && !_isBoardingLadderClimbing;
            if (_fallbackBoardingLadderBottomTrigger != null && _fallbackBoardingLadderBottomTrigger.enabled != showFallbackLadder)
            {
                _fallbackBoardingLadderBottomTrigger.enabled = showFallbackLadder;
                if (showFallbackLadder) NuclearPowerGridSystem.IgnorePlayerAllColliders(_fallbackBoardingLadderBottomTrigger);
            }
            if (_fallbackBoardingLadderTopTrigger != null && _fallbackBoardingLadderTopTrigger.enabled != showFallbackLadder)
            {
                _fallbackBoardingLadderTopTrigger.enabled = showFallbackLadder;
                if (showFallbackLadder) NuclearPowerGridSystem.IgnorePlayerAllColliders(_fallbackBoardingLadderTopTrigger);
            }

            // Convenience [E] key when swimming directly below the Prawn Bay bottom blast gate outside without a vehicle
            if (showExterior && Time.time - _lastPersonnelGateInteractTime > 0.65f)
            {
                if (player.GetPDA() == null || !player.GetPDA().isOpen)
                {
                    Vector3 gateMouthWorld = transform.TransformPoint(new Vector3(0f, -3.45f, -23.00f));
                    if (Vector3.Distance(player.transform.position, gateMouthWorld) <= 3.65f && Input.GetKeyDown(KeyCode.E))
                    {
                        _lastPersonnelGateInteractTime = Time.time;
                        BoardViaPrawnBottomGate();
                    }
                }
            }
        }

        public bool BoardViaPrawnBottomGate()
        {
            if (!_initialized) Initialize();
            if (_isPersonnelGateTransiting || _isBoardingLadderClimbing || Player.main == null) return false;
            if (Player.main.GetVehicle() != null) return false;
            if (State != BaySequenceState.IdleEmpty && State != BaySequenceState.DockedReady)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    "Prawn Spherical Bay is currently cycling — please wait.",
                    "海虾球形船坞正在执行序列中，请稍候。", "Идёт цикл шлюзования. Подождите."));
                return false;
            }

            _lastPersonnelGateInteractTime = Time.time;
            StartCoroutine(BoardViaPrawnBottomGateRoutine());
            return true;
        }

        public bool ExitViaPrawnBottomGate()
        {
            if (!_initialized) Initialize();
            if (_isPersonnelGateTransiting || _isBoardingLadderClimbing || Player.main == null) return false;
            if (Player.main.GetVehicle() != null) return false;
            if (State != BaySequenceState.IdleEmpty && State != BaySequenceState.DockedReady)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    "Prawn Spherical Bay is currently cycling — please wait.",
                    "海虾球形船坞正在执行序列中，请稍候。", "Идёт цикл шлюзования. Подождите."));
                return false;
            }

            _lastPersonnelGateInteractTime = Time.time;
            StartCoroutine(ExitViaPrawnBottomGateRoutine());
            return true;
        }

        private IEnumerator BoardViaPrawnBottomGateRoutine()
        {
            _isPersonnelGateTransiting = true;
            _showcasePoseHoldTimer = 0f;

            Player player = Player.main;
            Rigidbody prb = player != null ? player.rigidBody : null;
            PlayerController pc = player != null ? player.playerController : null;
            bool prevInput = pc == null || pc.inputEnabled;

            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            AlfaInteriorController interior = (_sub != null ? _sub.InteriorController : null) ?? GetComponent<AlfaInteriorController>();

            try
            {
                // 1. Strictly seal both C-09 inner airlock doors before opening bottom blast gate
                _airlockManualFwdTarget = 0f;
                _airlockManualAftTarget = 0f;
                while ((ReactorAirlockFwdGateOpen01 > 0.01f || ReactorVaultGateOpen01 > 0.01f) && player != null)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    ReactorAirlockFwdGateOpen01 = Mathf.MoveTowards(ReactorAirlockFwdGateOpen01, 0f, 3.2f * dt);
                    ReactorVaultGateOpen01 = Mathf.MoveTowards(ReactorVaultGateOpen01, 0f, 3.2f * dt);
                    ApplyMechanicalAnimations();
                    yield return null;
                }
                ReactorAirlockFwdGateOpen01 = 0f;
                ReactorVaultGateOpen01 = 0f;

                // 2. Disable bottom walk deck & ignore exterior hull collision on player, then swing open 220mm bottom blast gate
                if (_bottomGateWalkDeckCollider != null) _bottomGateWalkDeckCollider.enabled = false;
                _sub?.Rig?.SetExteriorCollisionWithPlayer(true, force: true);
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(new Vector3(0f, -3.10f, -23.00f)));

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

                while (InnerBlastGateOpen01 < 0.98f && Player.main != null)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 1f, 2.35f * dt);
                    if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = InnerBlastGateOpen01;
                    ApplyMechanicalAnimations();
                    yield return null;
                }
                InnerBlastGateOpen01 = 1f;
                if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = 1f;
                ApplyMechanicalAnimations();

                // 3. Smoothly glide swimmer up through the open drop-well mouth onto the aft lower boarding platform
                //    (landing at (0.00, -0.94, -24.18) -> boots at Y=-2.30m, facing 180 deg directly at the aft straight ladder!)
                if (Player.main != null)
                {
                    Vector3 startLocal = transform.InverseTransformPoint(Player.main.transform.position);
                    Vector3 midGateLocal = new Vector3(0f, -3.05f, -23.55f);
                    Vector3 landingLocal = LadderAirlockSystem.PrawnLowerLanding;
                    GetFirstPersonWorldYawAndPitch(out float startWorldYaw, out float startPitch);
                    float aftLadderWorldYaw = transform.eulerAngles.y + 180f;

                    const float transitDuration = 1.15f;
                    float elapsed = 0f;
                    bool switchedDry = false;

                    while (elapsed < transitDuration && Player.main != null)
                    {
                        elapsed += Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                        float u = Mathf.Clamp01(elapsed / transitDuration);
                        Vector3 curLocal;
                        float curWorldYaw;
                        float curPitch;

                        if (u < 0.48f)
                        {
                            float p1 = Mathf.SmoothStep(0f, 1f, u / 0.48f);
                            curLocal = Vector3.Lerp(startLocal, midGateLocal, p1);
                            curWorldYaw = Mathf.LerpAngle(startWorldYaw, aftLadderWorldYaw, p1);
                            curPitch = Mathf.LerpAngle(startPitch, 14f, p1);
                        }
                        else
                        {
                            if (!switchedDry)
                            {
                                switchedDry = true;
                                Player.main.SetPrecursorOutOfWater(true);
                                AlfaInteriorController.ApplyCameraDryState(true);
                            }
                            float p2 = Mathf.SmoothStep(0f, 1f, (u - 0.48f) / 0.52f);
                            curLocal = Vector3.Lerp(midGateLocal, landingLocal, p2);
                            curWorldYaw = aftLadderWorldYaw;
                            curPitch = Mathf.LerpAngle(14f, 0f, p2);
                        }

                        Player.main.SetPosition(transform.TransformPoint(curLocal));
                        ApplyFirstPersonWorldYawAndPitch(curWorldYaw, curPitch);
                        yield return null;
                    }

                    if (Player.main != null)
                    {
                        if (_bottomGateWalkDeckCollider != null) _bottomGateWalkDeckCollider.enabled = true;
                        if (interior != null)
                        {
                            interior.EnterSubmarine(Player.main, landingLocal);
                            interior.IgnoreAllUseableCollidersWithPlayer(Player.main, force: true);
                        }
                        else
                        {
                            Player.main.SetPosition(transform.TransformPoint(landingLocal));
                        }
                        ApplyFirstPersonWorldYawAndPitch(aftLadderWorldYaw, 0f);
                        Player.main.SetPrecursorOutOfWater(true);
                        Player.main.SetMotorMode(Player.MotorMode.Walk);
                        AlfaInteriorController.ApplyCameraDryState(true);
                        Physics.SyncTransforms();
                    }
                }

                // Restore player walking controls immediately once standing on the lower safety deck while gate seals beneath!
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

                // Enabling the walking motor can recreate its capsule. Restore
                // hull collision ignores before running the next physics step.
                if (player != null && interior != null)
                {
                    Vector3 landing = LadderAirlockSystem.PrawnLowerLanding;
                    interior.EnterSubmarine(player, landing);
                    Vector3 worldLanding = transform.TransformPoint(landing);
                    player.SetPosition(worldLanding);
                    if (prb != null) prb.position = worldLanding;
                    Physics.SyncTransforms();
                }

                // 4. Smoothly seal the bottom blast gate
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(new Vector3(0f, -2.80f, -23.00f)));
                while (InnerBlastGateOpen01 > 0.01f)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 0f, 2.45f * dt);
                    if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = InnerBlastGateOpen01;
                    ApplyMechanicalAnimations();
                    yield return null;
                }
                InnerBlastGateOpen01 = 0f;
                if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = 0f;
                ApplyMechanicalAnimations();
            }
            finally
            {
                if (_bottomGateWalkDeckCollider != null) _bottomGateWalkDeckCollider.enabled = true;
                if (prb != null) prb.detectCollisions = true;
                if (pc != null)
                {
                    pc.inputEnabled = prevInput;
                    pc.SetEnabled(true);
                }
                _isPersonnelGateTransiting = false;
            }
        }

        private IEnumerator ExitViaPrawnBottomGateRoutine()
        {
            _isPersonnelGateTransiting = true;
            _showcasePoseHoldTimer = 0f;

            Player player = Player.main;
            Rigidbody prb = player != null ? player.rigidBody : null;
            PlayerController pc = player != null ? player.playerController : null;
            bool prevInput = pc == null || pc.inputEnabled;

            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            AlfaInteriorController interior = (_sub != null ? _sub.InteriorController : null) ?? GetComponent<AlfaInteriorController>();

            try
            {
                // 1. Seal both C-09 inner airlock doors first
                _airlockManualFwdTarget = 0f;
                _airlockManualAftTarget = 0f;
                while ((ReactorAirlockFwdGateOpen01 > 0.01f || ReactorVaultGateOpen01 > 0.01f) && Player.main != null)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    ReactorAirlockFwdGateOpen01 = Mathf.MoveTowards(ReactorAirlockFwdGateOpen01, 0f, 3.2f * dt);
                    ReactorVaultGateOpen01 = Mathf.MoveTowards(ReactorVaultGateOpen01, 0f, 3.2f * dt);
                    ApplyMechanicalAnimations();
                    yield return null;
                }
                ReactorAirlockFwdGateOpen01 = 0f;
                ReactorVaultGateOpen01 = 0f;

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

                _sub?.Rig?.SetExteriorCollisionWithPlayer(true, force: true);
                if (_bottomGateWalkDeckCollider != null) _bottomGateWalkDeckCollider.enabled = false;
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(new Vector3(0f, -2.80f, -23.00f)));

                Vector3 startLocal = Player.main != null
                    ? transform.InverseTransformPoint(Player.main.transform.position)
                    : LadderAirlockSystem.PrawnLowerLanding;
                Vector3 prepLocal = new Vector3(0f, -1.05f, -23.35f);
                GetFirstPersonWorldYawAndPitch(out float startWorldYaw, out float startPitch);
                float subWorldYaw = transform.eulerAngles.y;

                // 2. Swing open bottom blast gate while stepping smoothly to drop-well rim
                while (InnerBlastGateOpen01 < 0.98f && Player.main != null)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 1f, 2.35f * dt);
                    if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = InnerBlastGateOpen01;
                    ApplyMechanicalAnimations();

                    float pOpen = Mathf.SmoothStep(0f, 1f, InnerBlastGateOpen01);
                    Player.main.SetPosition(transform.TransformPoint(Vector3.Lerp(startLocal, prepLocal, pOpen)));
                    ApplyFirstPersonWorldYawAndPitch(
                        Mathf.LerpAngle(startWorldYaw, subWorldYaw, pOpen),
                        Mathf.LerpAngle(startPitch, -18f, pOpen));
                    yield return null;
                }
                InnerBlastGateOpen01 = 1f;
                if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = 1f;
                ApplyMechanicalAnimations();

                // 3. Smoothly descend through open bottom gate into safe ocean exit below hull
                Vector3 safeExitWorld = ComputeSeabedSafeDropWorldPosition();
                Vector3 exitLocal = transform.InverseTransformPoint(safeExitWorld);

                const float dropDuration = 0.82f;
                float elapsed = 0f;
                while (elapsed < dropDuration && Player.main != null)
                {
                    elapsed += Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / dropDuration));
                    Vector3 curLocal = Vector3.Lerp(prepLocal, exitLocal, u);
                    Player.main.SetPosition(transform.TransformPoint(curLocal));
                    ApplyFirstPersonWorldYawAndPitch(subWorldYaw, Mathf.LerpAngle(-18f, 0f, u));
                    yield return null;
                }

                if (Player.main != null)
                {
                    Vector3 finalExitWorld = transform.TransformPoint(exitLocal);
                    if (interior != null)
                    {
                        interior.ExitSubmarine(Player.main, finalExitWorld);
                    }
                    else
                    {
                        Player.main.SetPrecursorOutOfWater(false);
                        AlfaInteriorController.ApplyCameraDryState(false);
                        if (_sub != null && Player.main.GetCurrentSub() == _sub.NativeSubRoot) Player.main.SetCurrentSub(null, true);
                        Player.main.SetPosition(finalExitWorld);
                        Player.main.SetMotorMode(Player.MotorMode.Dive);
                    }
                    ApplyFirstPersonWorldYawAndPitch(subWorldYaw, 0f);
                    Physics.SyncTransforms();
                }

                if (prb != null)
                {
                    prb.detectCollisions = true;
                    prb.isKinematic = false;
                    prb.velocity = -transform.up * 1.2f;
                    prb.angularVelocity = Vector3.zero;
                }
                if (pc != null)
                {
                    pc.inputEnabled = prevInput;
                    pc.SetEnabled(true);
                }

                // 4. Seal bottom blast gate behind exiting swimmer
                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.TransformPoint(new Vector3(0f, -3.10f, -23.00f)));
                while (InnerBlastGateOpen01 > 0.01f)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    InnerBlastGateOpen01 = Mathf.MoveTowards(InnerBlastGateOpen01, 0f, 2.45f * dt);
                    if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = InnerBlastGateOpen01;
                    ApplyMechanicalAnimations();
                    yield return null;
                }
                InnerBlastGateOpen01 = 0f;
                if (outerPetalLeft == null && outerPetalRight == null) OuterPetalsOpen01 = 0f;
                ApplyMechanicalAnimations();

                _sub?.Rig?.SetExteriorCollisionWithPlayer(false, force: true);
            }
            finally
            {
                if (_bottomGateWalkDeckCollider != null) _bottomGateWalkDeckCollider.enabled = true;
                if (prb != null) prb.detectCollisions = true;
                if (pc != null)
                {
                    pc.inputEnabled = prevInput;
                    pc.SetEnabled(true);
                }
                _isPersonnelGateTransiting = false;
            }
        }

        /// <summary>
        /// NEXT-36 & NEXT-29: Smooth 3-phase climb up/down the Dead-Aft Prawn Bay boarding straight ladder
        /// (`(0.00f, Y=-2.30..-1.26f, -24.76f)`), strictly facing the ladder rungs (`Yaw = 180°` toward `-Z_u`)!
        /// </summary>
        public bool ClimbPrawnBayBoardingLadder(bool climbUp)
        {
            if (!_initialized) Initialize();
            if (_isBoardingLadderClimbing || _isPersonnelGateTransiting || Player.main == null) return false;
            if (Player.main.GetVehicle() != null) return false;

            StartCoroutine(ClimbPrawnBayBoardingLadderRoutine(climbUp));
            return true;
        }

        private IEnumerator ClimbPrawnBayBoardingLadderRoutine(bool climbUp)
        {
            _isBoardingLadderClimbing = true;
            Player player = Player.main;
            Rigidbody prb = player != null ? player.rigidBody : null;
            PlayerController pc = player != null ? player.playerController : null;
            bool prevInput = pc == null || pc.inputEnabled;

            var passCols = new List<Collider>(8);
            var allCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allCols.Length; i++)
            {
                Collider c = allCols[i];
                if (c == null || !c.enabled) continue;
                string cn = c.gameObject.name;
                if (cn.IndexOf("Walk_PrawnBay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cn.IndexOf("Solid_Prawn", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    passCols.Add(c);
                }
            }

            Collider[] playerCols = player != null ? player.GetComponentsInChildren<Collider>(true) : Array.Empty<Collider>();
            CharacterController charCtrl = player?.groundMotor != null ? player.groundMotor.GetComponent<CharacterController>() : null;
            void IgnorePassThrough(bool ignore)
            {
                for (int d = 0; d < passCols.Count; d++)
                {
                    Collider dc = passCols[d];
                    if (dc == null) continue;
                    for (int p = 0; p < playerCols.Length; p++)
                    {
                        if (playerCols[p] != null) Physics.IgnoreCollision(playerCols[p], dc, ignore);
                    }
                    if (Player.mainCollider != null) Physics.IgnoreCollision(Player.mainCollider, dc, ignore);
                    if (charCtrl != null) Physics.IgnoreCollision(charCtrl, dc, ignore);
                }
            }

            IgnorePassThrough(true);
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
                Vector3 lowerLandingLocal = LadderAirlockSystem.PrawnLowerLanding;
                Vector3 upperLandingLocal = LadderAirlockSystem.PrawnUpperLanding;
                Vector3 startLocal = player != null ? transform.InverseTransformPoint(player.transform.position) : (climbUp ? lowerLandingLocal : upperLandingLocal);
                Vector3 endLocal = climbUp ? upperLandingLocal : lowerLandingLocal;

                Vector3 rungStartLocal = new Vector3(0f, climbUp ? -0.94f : +0.10f, -24.48f);
                Vector3 rungEndLocal = new Vector3(0f, climbUp ? +0.14f : -0.94f, -24.48f);

                float subWorldYaw = transform.eulerAngles.y;
                GetFirstPersonWorldYawAndPitch(out float startWorldYaw, out float startPitch);
                // NEXT-29: Rungs on Dead-Aft wall (-24.76) are in front when looking -Z_u (Yaw = 180 deg = facing rungs squarely!)
                float faceRungsWorldYaw = subWorldYaw + 180f;
                float stepOffWorldYaw = subWorldYaw;

                AlfaSoundscapeHarvester.PlayUiClick(player != null ? player.transform.position : transform.position);

                const float duration = 1.15f;
                float t = 0f;
                while (t < duration && Player.main != null)
                {
                    t += Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    float u = Mathf.Clamp01(t / duration);
                    Vector3 curLocal;
                    float curWorldYaw;
                    float curPitch;

                    if (u < 0.20f)
                    {
                        float p1 = Mathf.SmoothStep(0f, 1f, u / 0.20f);
                        curLocal = Vector3.Lerp(startLocal, rungStartLocal, p1);
                        curWorldYaw = Mathf.LerpAngle(startWorldYaw, faceRungsWorldYaw, p1);
                        curPitch = Mathf.LerpAngle(startPitch, climbUp ? 5.5f : -5.5f, p1);
                    }
                    else if (u < 0.80f)
                    {
                        float p2 = (u - 0.20f) / 0.60f;
                        float rungPhase = p2 * Mathf.PI * 8f;
                        float pull = Mathf.Clamp01(p2 + 0.02f * Mathf.Sin(rungPhase));
                        curLocal = Vector3.Lerp(rungStartLocal, rungEndLocal, pull);
                        curLocal.x += Mathf.Sin(rungPhase * 0.5f) * 0.022f;
                        curWorldYaw = faceRungsWorldYaw + Mathf.Sin(rungPhase * 0.5f) * 1.4f;
                        curPitch = (climbUp ? 5.5f : -5.5f) + Mathf.Sin(rungPhase) * 2.0f;
                    }
                    else
                    {
                        float p3 = Mathf.SmoothStep(0f, 1f, (u - 0.80f) / 0.20f);
                        curLocal = Vector3.Lerp(rungEndLocal, endLocal, p3);
                        curWorldYaw = Mathf.LerpAngle(faceRungsWorldYaw, stepOffWorldYaw, p3);
                        curPitch = Mathf.LerpAngle(climbUp ? 5.5f : -5.5f, 0f, p3);
                    }

                    Player.main.SetPosition(transform.TransformPoint(curLocal));
                    ApplyFirstPersonWorldYawAndPitch(curWorldYaw, curPitch);
                    yield return null;
                }

                if (Player.main != null)
                {
                    if (!climbUp && _bottomGateWalkDeckCollider != null) _bottomGateWalkDeckCollider.enabled = true;
                    Vector3 finalWorld = transform.TransformPoint(endLocal);
                    Player.main.SetPosition(finalWorld);
                    ApplyFirstPersonWorldYawAndPitch(stepOffWorldYaw, 0f);
                    if (prb != null) prb.position = finalWorld;
                    Physics.SyncTransforms();
                }
            }
            finally
            {
                IgnorePassThrough(false);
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
                if (Player.main != null)
                {
                    try
                    {
                        Player.main.SetPrecursorOutOfWater(true);
                        Player.main.SetMotorMode(Player.MotorMode.Walk);
                    }
                    catch { }
                }
                _isBoardingLadderClimbing = false;
            }
        }

        /// <summary>
        /// Directly poses the 3-door double-hull pressure lock and 4 extended claw arms for deterministic
        /// multi-phase visual inspection / 10a-10d showcase captures.
        /// </summary>
        public void SetMechanicalPoseForShowcase(float outerPetals01, float innerBlastGate01, float reactorVaultGate01, float fourArmsLatch01)
        {
            // Auto-unfold long-reach arms out past the open bottom hatch during approach/undock showcases (10a/10d)!
            float autoExtend = (innerBlastGate01 > 0.5f && fourArmsLatch01 < 0.5f) ? 1f : 0f;
            SetMechanicalPoseForShowcase(outerPetals01, innerBlastGate01, reactorVaultGate01, fourArmsLatch01, autoExtend);
        }

        public void SetMechanicalPoseForShowcase(float outerPetals01, float innerBlastGate01, float reactorVaultGate01, float fourArmsLatch01, float armsExtendOut01)
        {
            OuterPetalsOpen01 = Mathf.Clamp01(outerPetals01);
            InnerBlastGateOpen01 = Mathf.Clamp01(innerBlastGate01);
            ReactorVaultGateOpen01 = Mathf.Clamp01(reactorVaultGate01);
            // NEXT-16: Strict mutual exclusion — never open both C-09 airlock doors simultaneously
            ReactorAirlockFwdGateOpen01 = 0f;
            _airlockManualFwdTarget = 0f;
            _airlockManualAftTarget = ReactorVaultGateOpen01;
            _c09FwdOpenDuration = 0f;
            _c09FwdFarDuration = 0f;
            _c09AftOpenDuration = 0f;
            _c09AftFarDuration = 0f;
            FourArmsLatch01 = Mathf.Clamp01(fourArmsLatch01);
            ArmExtendOutOfHatch01 = Mathf.Clamp01(armsExtendOut01);
            _showcasePoseHoldTimer = 0.65f;
            ApplyMechanicalAnimations();
        }

        private void SetExosuitSubmarineCollisionIgnored(Exosuit exosuit, bool ignore)
        {
            if (exosuit == null) return;
            var subCols = GetComponentsInChildren<Collider>(true);
            var exoCols = exosuit.GetComponentsInChildren<Collider>(true);
            Transform playerTf = Player.main != null ? Player.main.transform : null;
            for (int i = 0; i < subCols.Length; i++)
            {
                // P0-10 (#543): NEVER touch LayerID.Useable interactable colliders!
                if (subCols[i] == null || subCols[i].gameObject.layer == LayerID.Useable ||
                    subCols[i].transform.IsChildOf(exosuit.transform)) continue;
                for (int j = 0; j < exoCols.Length; j++)
                {
                    if (exoCols[j] == null) continue;
                    // P0-10 (#543): NEVER re-enable Player.main vs Exterior_Collider while player is piloting the Prawn!
                    if (playerTf != null && exoCols[j].transform.IsChildOf(playerTf)) continue;
                    Physics.IgnoreCollision(subCols[i], exoCols[j], ignore);
                }
            }
        }

        private IEnumerator RestoreExosuitCollisionsAfterDelay(Exosuit exosuit, float delay)
        {
            float minWait = Mathf.Max(delay, 1.5f);
            yield return new WaitForSeconds(minWait);

            // [A2-06] Clearance distance guard: wait until Exosuit clears >= 5.2m from dock center (or 8.5s max timeout)
            // before re-enabling submarine<->Exosuit collisions so seabed drops NEVER fling the Prawn or submarine!
            float elapsed = minWait;
            const float minClearanceMeters = 5.2f;
            const float maxTimeoutSeconds = 8.5f;
            while (exosuit != null &&
                   exosuit != DockedPrawn &&
                   exosuit != _capturingExosuit &&
                   elapsed < maxTimeoutSeconds)
            {
                Vector3 bayCenterWorld = prawnDockCenter != null
                    ? prawnDockCenter.position
                    : transform.TransformPoint(new Vector3(0f, -0.55f, -23.0f));
                if (Vector3.Distance(exosuit.transform.position, bayCenterWorld) >= minClearanceMeters)
                {
                    break;
                }
                yield return new WaitForSeconds(0.20f);
                elapsed += 0.20f;
            }

            if (exosuit != null && exosuit != DockedPrawn && exosuit != _capturingExosuit)
            {
                SetExosuitSubmarineCollisionIgnored(exosuit, false);
            }
        }

        public string GetDockedPrawnUid()
        {
            if (DockedPrawn == null) return string.Empty;
            PrefabIdentifier pid = DockedPrawn.GetComponent<PrefabIdentifier>();
            if (pid != null && !string.IsNullOrEmpty(pid.Id)) return pid.Id;
            UniqueIdentifier uid = DockedPrawn.GetComponent<UniqueIdentifier>();
            return uid != null && !string.IsNullOrEmpty(uid.Id) ? uid.Id : string.Empty;
        }

        public void OpenPrawnUpgradesAndArmsUI()
        {
            if (DockedPrawn == null || Player.main == null || Inventory.main == null)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    "No Prawn Suit docked in Spherical Bay.",
                    "球形停靠船坞内当前未停靠海虾号。", "В сферическом доке нет пристыкованного «КРАБа»."));
                return;
            }
            if (DockedPrawn.modules == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, DockedPrawn.modules, transform);
        }

        public void OpenPrawnStorageUI()
        {
            if (DockedPrawn == null || DockedPrawn.storageContainer == null || Player.main == null || Inventory.main == null)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    "No Prawn Suit docked in Spherical Bay.",
                    "球形停靠船坞内当前未停靠海虾号。", "В сферическом доке нет пристыкованного «КРАБа»."));
                return;
            }
            if (DockedPrawn.storageContainer.container == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, DockedPrawn.storageContainer.container, transform);
        }

        public string GetDiagnosticsSummary()
        {
            return $"State={State}, Docked={(DockedPrawn != null ? DockedPrawn.name : "none")}, PrawnSubY=[{DockedPrawnLowestSubY:F2},{DockedPrawnHighestSubY:F2}], Doors=(Outer:{OuterPetalsOpen01:F2}, Inner:{InnerBlastGateOpen01:F2}, Vault:{ReactorVaultGateOpen01:F2}), Arms={FourArmsLatch01:F2}, Recharged={TotalEnergyTransferredToPrawn:F1}, Repaired={TotalHealthRepairedOnPrawn:F1}";
        }

        private static void GetFirstPersonWorldYawAndPitch(out float worldYawDeg, out float pitchDeg)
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
                Player.main.transform.rotation = Quaternion.identity;
                mcc.rotationX = Mathf.Repeat(worldYawDeg + 180f, 360f) - 180f;
                mcc.rotationY = Mathf.Clamp(pitchDeg, -80f, 80f);
            }
            else
            {
                Player.main.transform.rotation = Quaternion.Euler(0f, worldYawDeg, 0f);
            }
        }

        private void OnDestroy()
        {
            if (_glideBeaconMat != null)
            {
                Destroy(_glideBeaconMat);
                _glideBeaconMat = null;
            }
            if (_proceduralLadderTiMat != null)
            {
                Destroy(_proceduralLadderTiMat);
                _proceduralLadderTiMat = null;
            }
            if (_proceduralLadderCyanMat != null)
            {
                Destroy(_proceduralLadderCyanMat);
                _proceduralLadderCyanMat = null;
            }
            for (int i = 0; i < _glideRingMeshes.Length; i++)
            {
                if (_glideRingMeshes[i] != null)
                {
                    Destroy(_glideRingMeshes[i]);
                    _glideRingMeshes[i] = null;
                }
            }
        }
    }
}

