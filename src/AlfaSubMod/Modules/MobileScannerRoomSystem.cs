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
    /// USER-FIX-32 / USER-FIX-110: Project 705 Alfa-Class Mobile Scanner Room (Upper Deck directly above Torpedo Bay,
    /// X_cad = 12..22m, Unity Z = +8..+18m, centered on Anchor_MobileScannerRoom_Center at (0, 0.06, +13.0)):
    /// - Directly reuses the official vanilla Subnautica Scanner Room (MapRoomFunctionality.prefab):
    ///   holographic terrain projector table + live standalone MiniWorld (WorldMeshes/Mini2 real 3D seabed chunks!),
    ///   harvested uGUI_MapRoomScanner FMOD sounds, 4-Slot Scanner Upgrade Console, and glowing 3D resource blips!
    /// - Mounts 100% Vanilla Subnautica Alterra WorldSpace uGUI interactive screens (1260x1020px, uGUI_GraphicRaycaster,
    ///   Aller SDF TMP, SpriteManager resource icons, 6-row pagination) on BOTH Port & Starboard curved walls!
    /// - Renders authentic circular uGUI_ResourceTracker ocean HUD pings gated strictly by MapRoomHUDChip,
    ///   submarine piloting / external cameras, or ShowcaseScannerHud (100% pure Subnautica TMP & Alterra uGUI!).
    /// </summary>
    public class MobileScannerRoomSystem : MonoBehaviour
    {
        public const float MaxMobileScanRangeMeters = 200f;
        public const float HologramRadiusMeters = 1.02f;
        public const int MaxVisibleBlips = 48;
        public const int UpgradeSlotCount = 4;
        public const int RowsPerPage = 6;
        public const int MaxHudTrackerBlips = 20;

        private static readonly TechType[] PriorityScanTargets =
        {
            TechType.LimestoneChunk,
            TechType.SandstoneChunk,
            TechType.ShaleChunk,
            TechType.Quartz,
            TechType.Salt,
            TechType.ScrapMetal,
            TechType.Titanium,
            TechType.Copper,
            TechType.Silver,
            TechType.Gold,
            TechType.Magnetite,
            TechType.Lithium,
            TechType.Nickel,
            TechType.Kyanite,
            TechType.Fragment,
            TechType.Wreck,
            TechType.HeatArea
        };

        private sealed class AlfaScannerScreenHandTarget : HandTarget, IHandTarget
        {
            public MobileScannerRoomSystem Owner;
            public Func<string> SubscriptBuilder;

            public override void Awake()
            {
                base.Awake();
                isValidHandTarget = true;
            }

            private bool IsChildUguiRaycastActive()
            {
                if (Owner == null || FPSInputModule.current == null) return false;
                GameObject hitGo = FPSInputModule.current.lastRaycastResult.gameObject;
                if (hitGo == null || hitGo == gameObject) return false;
                return hitGo.transform.IsChildOf(Owner.transform);
            }

            public void OnHandHover(GUIHand hand)
            {
                if (IsChildUguiRaycastActive())
                {
                    // Let FPSInputModule + WorldSpace uGUI button/row pointer hover drive HandReticle cleanly!
                    return;
                }
                if (HandReticle.main == null) return;
                string sub = SubscriptBuilder != null ? SubscriptBuilder() : string.Empty;
                HandReticle.main.SetText(
                    HandReticle.TextType.Hand,
                    AlfaLoc.Pick("Use Mobile Scanner Room", "操作移动扫描室探测阵列", "Пульт сканерной"),
                    false,
                    GameInput.Button.LeftHand);
                HandReticle.main.SetText(HandReticle.TextType.HandSubscript, sub ?? string.Empty, false, GameInput.Button.None);
                HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
            }

            public void OnHandClick(GUIHand hand)
            {
                if (IsChildUguiRaycastActive())
                {
                    return;
                }
                if (Owner == null) return;
                Owner.OnDirectWallScreenFallbackClick();
            }
        }

        private sealed class ScannerWallActionButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
        {
            public MobileScannerRoomSystem Owner;
            public Image FillImage;
            public Image RimImage;
            public Color IdleFill;
            public Color HoverFill;
            public Color IdleRim;
            public Color HoverRim;
            public Func<string> ReticlePromptProvider;
            public Func<string> SubscriptPromptProvider = null;
            public Action OnClicked;

            private bool _hovered;

            public void RefreshVisual()
            {
                if (FillImage != null) FillImage.color = _hovered ? HoverFill : IdleFill;
                if (RimImage != null) RimImage.color = _hovered ? HoverRim : IdleRim;
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                _hovered = true;
                RefreshVisual();
                Owner?.PlayHoverSfx();
                PushReticlePrompt();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                _hovered = false;
                RefreshVisual();
            }

            public void OnPointerClick(PointerEventData eventData)
            {
                if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
                OnClicked?.Invoke();
                RefreshVisual();
            }

            private void Update()
            {
                if (!_hovered) return;
                if (FPSInputModule.current != null)
                {
                    GameObject hit = FPSInputModule.current.lastRaycastResult.gameObject;
                    if (hit == null || (hit != gameObject && !hit.transform.IsChildOf(transform)))
                    {
                        _hovered = false;
                        RefreshVisual();
                        return;
                    }
                }
                PushReticlePrompt();
            }

            private void OnDisable()
            {
                _hovered = false;
                RefreshVisual();
            }

            private void PushReticlePrompt()
            {
                if (HandReticle.main == null || ReticlePromptProvider == null) return;
                string prompt = ReticlePromptProvider();
                string sub = SubscriptPromptProvider != null ? SubscriptPromptProvider() : string.Empty;
                if (!string.IsNullOrEmpty(prompt))
                {
                    HandReticle.main.SetText(HandReticle.TextType.Hand, prompt, false, GameInput.Button.LeftHand);
                    // [B3-02] Explicitly clear stale HandSubscript when hovering top/bottom action buttons!
                    HandReticle.main.SetText(HandReticle.TextType.HandSubscript, sub ?? string.Empty, false, GameInput.Button.None);
                    HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
                }
            }
        }

        private sealed class ScannerResourceRowWidget : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
        {
            public MobileScannerRoomSystem Owner;
            public TechType BoundTechType = TechType.None;
            public string LocalizedName = string.Empty;
            public int DrillableVeinCount;
            public bool IsActiveScanTarget;

            public Image CardFill;
            public Image CardRim;
            public Image ActiveIconHalo;
            public Image IconBg;
            public Image IconFg;
            public TextMeshProUGUI NameText;
            public Image CountPillBg;
            public TextMeshProUGUI CountText;
            public Image StateBadgeBg;
            public TextMeshProUGUI StateBadgeText;

            private bool _hovered;

            public void Bind(TechType tt, string locName, int contactCount, int drillableCount, bool isActiveTarget, bool largeVeinsOnly)
            {
                BoundTechType = tt;
                LocalizedName = locName;
                DrillableVeinCount = drillableCount;
                IsActiveScanTarget = isActiveTarget;

                if (IconBg != null) IconBg.sprite = AlfaVanillaUiTheme.GetTechBackgroundSprite(tt);
                if (IconFg != null) IconFg.sprite = AlfaVanillaUiTheme.GetTechSprite(tt);

                if (NameText != null)
                {
                    if (drillableCount > 0)
                    {
                        string veinBadge = AlfaLoc.Pick("[VEIN]", "[大矿脉]", "[ЖИЛА]");
                        NameText.text = $"{locName} <size=76%><color=#FFBD2E>{veinBadge}</color></size>";
                    }
                    else
                    {
                        NameText.text = locName;
                    }
                }

                if (CountText != null)
                {
                    if (largeVeinsOnly)
                    {
                        CountText.text = AlfaLoc.Pick($"{drillableCount} VEIN(S)", $"{drillableCount} 处大矿脉", $"КРУПНЫЕ ЗАЛЕЖИ: {drillableCount}");
                    }
                    else if (drillableCount > 0)
                    {
                        CountText.text = AlfaLoc.Pick($"{contactCount} ({drillableCount} VEIN)", $"{contactCount} 处 (含{drillableCount}矿脉)", $"{contactCount} (жил: {drillableCount})");
                    }
                    else
                    {
                        CountText.text = AlfaLoc.Pick($"{contactCount} CONTACTS", $"{contactCount} 处目标", $"ОТМЕТОК: {contactCount}");
                    }
                }

                ApplyVisualState();
            }

            public void ApplyVisualState()
            {
                bool powered = Owner == null || Owner.HasSubPower;
                bool hasVein = DrillableVeinCount > 0;

                if (!powered)
                {
                    if (CardFill != null) CardFill.color = new Color(0.015f, 0.035f, 0.050f, 0.45f);
                    if (CardRim != null) CardRim.color = new Color(0.18f, 0.24f, 0.28f, 0.35f);
                    if (ActiveIconHalo != null) ActiveIconHalo.gameObject.SetActive(false);
                    if (NameText != null) NameText.color = new Color(0.45f, 0.52f, 0.58f, 0.55f);
                    if (CountPillBg != null) CountPillBg.color = new Color(0.02f, 0.05f, 0.08f, 0.45f);
                    if (CountText != null) CountText.color = new Color(0.42f, 0.50f, 0.55f, 0.50f);
                    if (StateBadgeBg != null) StateBadgeBg.color = new Color(0.12f, 0.05f, 0.06f, 0.55f);
                    if (StateBadgeText != null)
                    {
                        StateBadgeText.text = AlfaLoc.Pick("NO POWER", "断电离线", "НЕТ ПИТАНИЯ");
                        StateBadgeText.color = new Color(0.72f, 0.28f, 0.28f, 0.70f);
                    }
                    return;
                }

                if (CardFill != null)
                {
                    CardFill.color = _hovered
                        ? AlfaVanillaUiTheme.CardHoverFill
                        : (IsActiveScanTarget
                            ? AlfaVanillaUiTheme.CardActiveFill
                            : (hasVein ? new Color(0.14f, 0.16f, 0.12f, 0.88f) : AlfaVanillaUiTheme.CardIdleFill));
                }
                if (CardRim != null)
                {
                    CardRim.color = _hovered
                        ? AlfaVanillaUiTheme.RimHoverBright
                        : (IsActiveScanTarget
                            ? (hasVein ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald)
                            : (hasVein ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.RimDim));
                }
                if (ActiveIconHalo != null)
                {
                    ActiveIconHalo.gameObject.SetActive(IsActiveScanTarget || _hovered || hasVein);
                    ActiveIconHalo.color = hasVein
                        ? AlfaVanillaUiTheme.AccentAmber
                        : (IsActiveScanTarget ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.RimHoverBright);
                }
                if (NameText != null)
                {
                    NameText.color = IsActiveScanTarget || _hovered
                        ? AlfaVanillaUiTheme.TextBright
                        : new Color(0.86f, 0.96f, 1.00f, 0.96f);
                }
                if (CountPillBg != null)
                {
                    CountPillBg.color = hasVein
                        ? new Color(0.32f, 0.20f, 0.04f, 0.94f)
                        : (IsActiveScanTarget
                            ? new Color(0.06f, 0.34f, 0.28f, 0.92f)
                            : new Color(0.025f, 0.115f, 0.175f, 0.90f));
                }
                if (CountText != null)
                {
                    CountText.color = hasVein
                        ? AlfaVanillaUiTheme.AccentAmber
                        : (IsActiveScanTarget ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan);
                }
                if (StateBadgeBg != null)
                {
                    StateBadgeBg.color = IsActiveScanTarget
                        ? new Color(0.08f, 0.44f, 0.32f, 0.95f)
                        : (_hovered ? new Color(0.08f, 0.36f, 0.48f, 0.92f) : new Color(0.03f, 0.14f, 0.21f, 0.85f));
                }
                if (StateBadgeText != null)
                {
                    StateBadgeText.text = IsActiveScanTarget
                        ? AlfaLoc.Pick("● SCANNING", "● 正在扫描", "● ИДЁТ ПОИСК")
                        : AlfaLoc.Pick("SCAN ▶", "扫描 ▶", "ПОИСК ▶");
                    StateBadgeText.color = IsActiveScanTarget
                        ? AlfaVanillaUiTheme.AccentEmerald
                        : (_hovered ? AlfaVanillaUiTheme.TextBright : AlfaVanillaUiTheme.TextMuted);
                }
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                if (BoundTechType == TechType.None) return;
                _hovered = true;
                ApplyVisualState();
                Owner?.PlayHoverSfx();
                PushReticlePrompt();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                _hovered = false;
                ApplyVisualState();
            }

            public void OnPointerClick(PointerEventData eventData)
            {
                if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return;
                if (Owner == null || BoundTechType == TechType.None) return;
                Owner.OnResourceRowClicked(BoundTechType);
            }

            private void Update()
            {
                if (!_hovered) return;
                if (FPSInputModule.current != null)
                {
                    GameObject hit = FPSInputModule.current.lastRaycastResult.gameObject;
                    if (hit == null || (hit != gameObject && !hit.transform.IsChildOf(transform)))
                    {
                        _hovered = false;
                        ApplyVisualState();
                        return;
                    }
                }
                PushReticlePrompt();
            }

            private void OnDisable()
            {
                _hovered = false;
                if (Language.isNotQuitting) ApplyVisualState();
            }

            private void PushReticlePrompt()
            {
                if (HandReticle.main == null || BoundTechType == TechType.None) return;
                bool activeNow = Owner != null && Owner.IsScanningActive && Owner.SelectedScanTarget == BoundTechType;
                string prompt = activeNow
                    ? AlfaLoc.Format("Alfa_Scanner_PromptCancel", LocalizedName)
                    : AlfaLoc.Format("Alfa_Scanner_PromptScan", LocalizedName);
                string sub = DrillableVeinCount > 0
                    ? AlfaLoc.Pick($"Includes {DrillableVeinCount} Large Drillable Vein(s)", $"包含 {DrillableVeinCount} 处大型可钻探矿脉", $"Крупных залежей под бур: {DrillableVeinCount}")
                    : string.Empty;
                HandReticle.main.SetText(HandReticle.TextType.Hand, prompt, false, GameInput.Button.LeftHand);
                // [B3-02] Clear stale HandSubscript on row hover!
                HandReticle.main.SetText(HandReticle.TextType.HandSubscript, sub, false, GameInput.Button.None);
                HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
            }
        }

        private sealed class ScannerWallScreenInstance
        {
            public Canvas Canvas;
            public TextMeshProUGUI HeaderTitleText;
            public Image StatusPillBg;
            public Image StatusPillRim;
            public TextMeshProUGUI StatusPillText;
            public ScannerWallActionButton AutoBiomeBtn;
            public TextMeshProUGUI AutoBiomeBtnLabel;
            public ScannerWallActionButton LargeVeinsBtn;
            public TextMeshProUGUI LargeVeinsBtnLabel;
            public ScannerWallActionButton RefreshBtn;
            public TextMeshProUGUI RefreshBtnLabel;
            public ScannerWallActionButton StopScanBtn;
            public TextMeshProUGUI StopScanBtnLabel;
            public readonly ScannerResourceRowWidget[] Rows = new ScannerResourceRowWidget[RowsPerPage];
            public TextMeshProUGUI EmptyHintText;
            public TextMeshProUGUI PageText;
            public TextMeshProUGUI TelemetryFooterText;
            public ScannerWallActionButton PrevPageBtn;
            public TextMeshProUGUI PrevPageBtnLabel;
            public ScannerWallActionButton NextPageBtn;
            public TextMeshProUGUI NextPageBtnLabel;
        }

        private sealed class HudTrackerBlipWidget
        {
            public GameObject Root;
            public RectTransform Rect;
            public TextMeshProUGUI Label;
            public Image[] TintImages;
        }

        public ItemsContainer UpgradeContainer { get; private set; }
        public Collider ScannerScreenCollider { get; private set; }
        public Collider ScannerScreenPortCollider { get; private set; }
        public Collider ScannerUpgradeCollider { get; private set; }

        // Public Telemetry & FEAT-13 QA Hooks
        public bool IsVanillaScannerTableMounted { get; private set; }
        public bool IsMiniWorldActive => HasSubPower && _liveMiniWorld != null && _liveMiniWorld.active && _liveMiniWorld.isActiveAndEnabled;
        internal int NativeMapChunks => _liveMiniWorld?.loadedChunks?.Count ?? 0;
        public float ScanRadiusMeters => Mathf.Min(500f, 200f + 75f * _rangeUpgradeCount);
        public bool HasSubPower => _subController == null || _subController.HasPower;
        public TechType SelectedScanTarget { get; private set; } = TechType.LimestoneChunk;
        public bool IsScanningActive { get; private set; } = true;
        public bool LargeVeinsOnlyFilter { get; private set; }
        public bool AutoBiomeSmartLock { get; private set; } = true;
        public bool IsControlUiOpen => _controlUiOpen;
        public bool ShowcaseScannerHud { get; set; }
        public int AvailableTargetTypeCount => _availableTechTypes.Count;
        public int ActiveBlipCount { get; private set; }
        public int LastScanContactCount { get; private set; }
        public int LastScanDrillableVeinCount { get; private set; }
        public int TotalScansExecuted { get; private set; }
        public float ScanRefreshIntervalSeconds { get; private set; } = 3.0f;

        private AlfaSubController _subController;
        private int _rangeUpgradeCount;
        private bool _hadSubPowerLastFrame = true;
        private string _lastSyncedLanguage;
        private readonly List<TechType> _programmaticScannerUpgrades = new List<TechType>(UpgradeSlotCount);
        private Transform _storageRoot;
        private Transform _scannerRoot;
        private Transform _centerAnchor;
        private Transform _screenAnchor;
        private readonly List<TMPro.TextMeshProUGUI> _tableReadouts = new List<TMPro.TextMeshProUGUI>(4);
        private Transform _upgradeAnchor;
        private MiniWorld _liveMiniWorld;
        private IEnumerator _topographyBuild;
        private float _nextTopographyBuildTime;
        private bool _projectorObserved;
        private Transform _blipContainer;
        private Transform _topoMeshTransform;
        private Transform _topoBlipContainer;
        private Transform _centerSubMarker;
        private Mesh _topoMesh;
        private Mesh _topoWireMesh;
        private Material _topoMat;
        private Material _topoWireMat;
        private Material _ringMat;
        private Material _blipDiamondMat;
        private Material _blipLargeVeinGoldMat;
        private Material _blipStemMat;
        private Material _slotActiveGlowMat;
        private Material _slotIdleGlowMat;
        private Material _darkScreenGlassMat;
        private GameObject _blipTemplate;
        private Material _fallbackBlipMat;
        private readonly List<GameObject> _topoDiamondBlips = new List<GameObject>(24);
        private readonly List<Renderer> _topoDiamondHeadRenderers = new List<Renderer>(24);
        private readonly Renderer[] _upgradeSlotLedRenderers = new Renderer[UpgradeSlotCount];
        private readonly Transform[] _upgradeSlotChipTransforms = new Transform[UpgradeSlotCount];

        // Harvested official uGUI_MapRoomScanner FMOD sound assets
        private FMODAsset _sfxStartScan;
        private FMODAsset _sfxCancelScan;
        private FMODAsset _sfxHover;
        private FMODAsset _sfxPageChange;

        // Interactive WorldSpace uGUI wall screens (Port & Starboard)
        private readonly List<ScannerWallScreenInstance> _wallScreens = new List<ScannerWallScreenInstance>(2);
        private int _currentPage;
        private int _activeTopoBlipCount;

        // Circular uGUI_ResourceTracker Ocean HUD Overlay
        private GameObject _hudOverlayGo;
        private RectTransform _hudOverlayRect;
        private readonly List<HudTrackerBlipWidget> _hudBlipPool = new List<HudTrackerBlipWidget>(MaxHudTrackerBlips);

        private readonly List<GameObject> _blipPool = new List<GameObject>(MaxVisibleBlips);
        private readonly HashSet<TechType> _availableTechTypes = new HashSet<TechType>();
        private readonly List<TechType> _selectableTargets = new List<TechType>();
        private readonly Dictionary<TechType, int> _targetContactCounts = new Dictionary<TechType, int>();
        private readonly Dictionary<TechType, int> _targetDrillableCounts = new Dictionary<TechType, int>();
        private readonly Dictionary<string, bool> _drillableUidCache = new Dictionary<string, bool>(256, StringComparer.Ordinal);
        private readonly List<ResourceTrackerDatabase.ResourceInfo> _scanNodes = new List<ResourceTrackerDatabase.ResourceInfo>();
        private readonly List<ResourceTrackerDatabase.ResourceInfo> _rawScanNodes = new List<ResourceTrackerDatabase.ResourceInfo>(64);
        private readonly List<ResourceTrackerDatabase.ResourceInfo> _tempCountNodes = new List<ResourceTrackerDatabase.ResourceInfo>(64);
        private readonly List<ResourceTrackerDatabase.ResourceInfo> _hudSortedNodes = new List<ResourceTrackerDatabase.ResourceInfo>(48);
        private int _selectedTargetIndex;
        private float _scanTimer;
        private bool _hasBuiltTopo;
        private Vector3 _lastTopoWorldPos;
        private float[] _topoHeightGrid;
        private const int TopoGridN = 22;
        private bool _userSelectedExplicitTarget;
        private bool _controlUiOpen;
        private bool _initialized;
        private bool _cloneRequested;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _subController = GetComponent<AlfaSubController>();

            var rootObj = new GameObject("MobileScannerRoom_StorageRoot");
            rootObj.transform.SetParent(transform, false);
            _storageRoot = rootObj.transform;

            UpgradeContainer = new ItemsContainer(UpgradeSlotCount, 1, _storageRoot, "Mobile Scanner Room Upgrades", null);
            UpgradeContainer.SetAllowedTechTypes(new[]
            {
                TechType.MapRoomUpgradeScanSpeed,
                TechType.MapRoomUpgradeScanRange
            });
            UpgradeContainer.onAddItem += _ => RecalculateUpgradeSpeed();
            UpgradeContainer.onRemoveItem += _ => RecalculateUpgradeSpeed();

            ResolveAnchors();
            CreateInteractiveTargets();
            TryStartVanillaScannerClone();
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaScannerClone();
        }

        private void OnDisable()
        {
            CloseScannerControlUI();
            _projectorObserved = false;
            _topographyBuild = null;
            if (_liveMiniWorld != null) _liveMiniWorld.gameObject.SetActive(false);
            if (_hudOverlayGo != null && _hudOverlayGo.activeSelf)
            {
                _hudOverlayGo.SetActive(false);
            }
        }

        private void ResolveAnchors()
        {
            var rig = GetComponent<AlfaSubRig>();
            _centerAnchor = (rig != null ? rig.FindNode("Anchor_MobileScannerRoom_Center") : null)
                         ?? AlfaVanillaReuseLibrary.FindDeepChild(transform, "Anchor_MobileScannerRoom_Center");
            _screenAnchor = (rig != null ? rig.FindNode("Anchor_Scanner_Screen") : null)
                         ?? AlfaVanillaReuseLibrary.FindDeepChild(transform, "Anchor_Scanner_Screen");
            _upgradeAnchor = (rig != null ? rig.FindNode("Anchor_Scanner_UpgradeConsole") : null)
                          ?? AlfaVanillaReuseLibrary.FindDeepChild(transform, "Anchor_Scanner_UpgradeConsole");

            _scannerRoot = transform.Find("Alfa_MobileScannerRoom_Root") ?? new GameObject("Alfa_MobileScannerRoom_Root").transform;
            _scannerRoot.SetParent(transform, false);
            _scannerRoot.localPosition = Vector3.zero;
            _scannerRoot.localRotation = Quaternion.identity;

            if (_centerAnchor == null)
            {
                var go = new GameObject("Anchor_MobileScannerRoom_Center_Fallback");
                go.transform.SetParent(_scannerRoot, false);
                go.transform.localPosition = new Vector3(0.0f, 0.06f, 13.0f);
                _centerAnchor = go.transform;
            }
            if (_screenAnchor == null)
            {
                var go = new GameObject("Anchor_Scanner_Screen_Fallback");
                go.transform.SetParent(_scannerRoot, false);
                go.transform.localPosition = new Vector3(2.85f, 0.06f, 13.0f);
                _screenAnchor = go.transform;
            }
            if (_upgradeAnchor == null)
            {
                var go = new GameObject("Anchor_Scanner_UpgradeConsole_Fallback");
                go.transform.SetParent(_scannerRoot, false);
                go.transform.localPosition = new Vector3(-2.85f, 0.06f, 13.0f);
                _upgradeAnchor = go.transform;
            }
        }

        private void CreateInteractiveTargets()
        {
            string BuildScreenSubscript()
            {
                if (!HasSubPower)
                {
                    return AlfaLoc.Pick("OFFLINE — 0% Ship Power", "离线待机 — 全艇电力中断", "ОТКЛЮЧЕНО — заряд корабля 0 %");
                }
                string state = IsScanningActive
                    ? AlfaLoc.Pick($"SCANNING {GetFriendlyTechName(SelectedScanTarget)}", $"正在扫描 {GetFriendlyTechName(SelectedScanTarget)}", $"ПОИСК: {GetFriendlyTechName(SelectedScanTarget)}")
                    : AlfaLoc.Pick("STANDBY", "待命", "ОЖИДАНИЕ");
                return AlfaLoc.Pick(
                    $"{state} | {LastScanContactCount} Contacts ({ScanRadiusMeters:F0}m) • Aim at rows/buttons",
                    $"{state} | {ScanRadiusMeters:F0}m 内 {LastScanContactCount} 处目标 • 准星指向行/顶栏按钮直接点选", $"{state} | Объектов: {LastScanContactCount} ({ScanRadiusMeters:F0} м). Наведитесь на строку или кнопку");
            }

            // NEXT-38: Raised (+1.460m eye-level), straightened (11-deg near-vertical tilt), and recessed into the curved wall!
            // Keep Interact_MobileScannerScreen & Interact_MobileScannerScreen_Port on LayerID.Useable ~2cm behind the
            // WorldSpace uGUI Canvas along the 11-deg wall normal so uGUI_GraphicRaycaster hits resource rows first!
            if (transform.Find("Interact_MobileScannerScreen") == null)
            {
                var go = new GameObject("Interact_MobileScannerScreen");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(+3.118f, 1.468f, 13.00f);
                go.transform.localRotation = Quaternion.Euler(0f, 0f, +24f);
                var col = go.AddComponent<BoxCollider>();
                col.size = new Vector3(0.06f, 1.04f, 1.30f);
                AlfaVanillaReuseLibrary.ConfigureUseableInteractable(go, col);
                var target = go.AddComponent<AlfaScannerScreenHandTarget>();
                target.Owner = this;
                target.SubscriptBuilder = BuildScreenSubscript;
                ScannerScreenCollider = col;
            }

            if (transform.Find("Interact_MobileScannerScreen_Port") == null)
            {
                var go = new GameObject("Interact_MobileScannerScreen_Port");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(-3.118f, 1.468f, 13.00f);
                go.transform.localRotation = Quaternion.Euler(0f, 0f, -24f);
                var col = go.AddComponent<BoxCollider>();
                col.size = new Vector3(0.06f, 1.04f, 1.30f);
                AlfaVanillaReuseLibrary.ConfigureUseableInteractable(go, col);
                var target = go.AddComponent<AlfaScannerScreenHandTarget>();
                target.Owner = this;
                target.SubscriptBuilder = BuildScreenSubscript;
                ScannerScreenPortCollider = col;
            }

            // 3. Physical 4-Slot Scanner Upgrade Rack interactable (USER-FIX-37 + GI2-17: directly on Scanner_4Slot_UpgradeRack_Visual!)
            if (transform.Find("Interact_MobileScannerUpgrades") == null)
            {
                var go = new GameObject("Interact_MobileScannerUpgrades");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(-1.90f, 1.28f, 17.64f);
                var col = go.AddComponent<BoxCollider>();
                col.size = new Vector3(0.96f, 0.50f, 0.36f);
                AlfaVanillaReuseLibrary.ConfigureUseableInteractable(go, col);
                var target = go.AddComponent<AlfaActionHandTarget>();
                target.dynamicHoverText = () => AlfaLoc.Pick("Mobile Scanner Room Upgrade Rack", "移动扫描室 4 槽升级模块插架", "Стойка модулей сканерной");
                target.dynamicSubscript = () =>
                {
                    int installed = GetTotalInstalledUpgradeCount();
                    return AlfaLoc.Pick(
                        $"Speed/Range Modules ({installed}/{UpgradeSlotCount} installed | {ScanRefreshIntervalSeconds:F1}s pulse, {ScanRadiusMeters:F0}m range)",
                        $"扫描速度/距离增强模块（已装 {installed}/{UpgradeSlotCount} | 脉冲 {ScanRefreshIntervalSeconds:F1}秒，半径 {ScanRadiusMeters:F0}米）", $"Модули скорости и дальности: {installed}/{UpgradeSlotCount}; интервал {ScanRefreshIntervalSeconds:F1} с, радиус {ScanRadiusMeters:F0} м");
                };
                target.onClickAction = OpenScannerUpgradesUI;
                ScannerUpgradeCollider = col;
            }
        }

        private void TryStartVanillaScannerClone()
        {
            if (!_cloneRequested && gameObject.activeInHierarchy)
            {
                _cloneRequested = true;
                StartCoroutine(MountOfficialVanillaScannerRoomRoutine());
            }
        }

        private IEnumerator MountOfficialVanillaScannerRoomRoutine()
        {
            GameObject mrfPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                new[]
                {
                    AlfaVanillaReuseLibrary.Keys.MapRoomFunctionality,
                    "Assets/AddressableResources/Submarine/Build/MapRoomFunctionality.prefab",
                    "Submarine/Build/MapRoomFunctionality.prefab"
                },
                (p, _) => mrfPrefab = p);

            if (mrfPrefab == null)
            {
                if (Base.pieces == null || Base.pieces.Length == 0)
                {
                    yield return Base.InitializeAsync();
                }
                mrfPrefab = Base.mapRoomFunctionalityPrefab;
            }

            if (mrfPrefab == null)
            {
                EnsureFallbackHologramPedestal();
                MountDualCurvedWallScreens();
                TriggerMobileScan(SelectedScanTarget);
                yield break;
            }

            var tableMount = new GameObject("Vanilla_MobileScannerTable_Mount");
            tableMount.transform.SetParent(_scannerRoot, false);
            tableMount.transform.localPosition = _centerAnchor.localPosition;
            tableMount.transform.localRotation = Quaternion.identity;

            // Rule 1: Clone strictly inactive so MapRoomFunctionality.Start() NEVER runs on our SubRoot!
            GameObject clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(mrfPrefab, tableMount.transform, "Vanilla_MapRoomFunctionality_Clone");
            if (clone == null)
            {
                EnsureFallbackHologramPedestal();
                MountDualCurvedWallScreens();
                yield break;
            }

            // Harvest official serialized references & uGUI_MapRoomScanner FMOD sounds BEFORE stripping Seabase scripts!
            MapRoomFunctionality mrf = clone.GetComponent<MapRoomFunctionality>() ?? clone.GetComponentInChildren<MapRoomFunctionality>(true);
            MiniWorld miniWorld = mrf != null ? mrf.miniWorld : clone.GetComponentInChildren<MiniWorld>(true);
            GameObject screenRoot = mrf != null ? mrf.screenRoot : null;
            GameObject worldDisplay = mrf != null ? mrf.worlddisplay : null;
            GameObject blipPrefab = mrf != null ? mrf.blipPrefab : null;
            GameObject[] upgradeSlots = mrf != null ? mrf.upgradeSlots : null;

            HarvestMapRoomScannerAudio(clone, screenRoot);

            if (screenRoot != null)
            {
                screenRoot.SetActive(false);
                Destroy(screenRoot);
                screenRoot = null;
            }

            if (upgradeSlots != null)
            {
                for (int u = 0; u < upgradeSlots.Length; u++)
                {
                    if (upgradeSlots[u] != null)
                    {
                        upgradeSlots[u].gameObject.SetActive(false);
                    }
                }
                if (upgradeSlots.Length > 0 && upgradeSlots[0] != null && upgradeSlots[0].transform.parent != null && upgradeSlots[0].transform.parent != clone.transform)
                {
                    upgradeSlots[0].transform.parent.gameObject.SetActive(false);
                    Destroy(upgradeSlots[0].transform.parent.gameObject);
                }
            }

            if (blipPrefab != null)
            {
                _blipTemplate = AlfaVanillaReuseLibrary.CloneInactiveSafe(blipPrefab, _storageRoot, "Vanilla_ScannerBlipTemplate");
                if (_blipTemplate != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(_blipTemplate, preserveUiGraphics: true, preserveParticles: true);
                    _blipTemplate.SetActive(false);
                }
            }

            // Rule 2 (Zero-Crash Strip): Remove ALL Seabase MonoBehaviours while keeping MiniWorld & UI Graphics!
            StripScannerPreserveMiniWorld(clone);

            bool hasCinemaS01 = HasCinemaS01ScannerConsole();

            if (miniWorld != null)
            {
                float holoR = hasCinemaS01 ? 0.94f : HologramRadiusMeters;
                miniWorld.transform.SetParent(tableMount.transform, false);
                miniWorld.transform.localPosition = new Vector3(0f, 1.12f, 0f);
                miniWorld.transform.localRotation = Quaternion.identity;
                miniWorld.transform.localScale = Vector3.one;
                miniWorld.mapWorldRadius = Mathf.RoundToInt(ScanRadiusMeters);
                miniWorld.hologramRadius = holoR;
                miniWorld.fadeRadius = holoR * 1.12f;
                miniWorld.fadeSharpness = 1.4f;
                miniWorld.updatePosition = true;
                miniWorld.active = true;
                miniWorld.enabled = true;
                miniWorld.gameObject.SetActive(false);
                _liveMiniWorld = miniWorld;

                // Hide any stray cloned Seabase Canvas / TMP_Text (e.g. floating "SCAN RANGE: 200m") inside miniWorld
                foreach (Canvas strayCv in miniWorld.GetComponentsInChildren<Canvas>(true))
                {
                    if (strayCv != null) strayCv.gameObject.SetActive(false);
                }
                foreach (TMP_Text strayTmp in miniWorld.GetComponentsInChildren<TMP_Text>(true))
                {
                    if (strayTmp != null) strayTmp.gameObject.SetActive(false);
                }

                if (miniWorld.hologramHolder == null)
                {
                    var holder = new GameObject("HologramHolder");
                    holder.transform.SetParent(miniWorld.transform, false);
                    holder.transform.localPosition = Vector3.zero;
                    miniWorld.hologramHolder = holder.transform;
                }
                miniWorld.hologramHolder.localScale = Vector3.one;

                var blipsGo = new GameObject("MobileScanner_ResourceBlips");
                blipsGo.transform.SetParent(miniWorld.hologramHolder, false);
                blipsGo.transform.localPosition = Vector3.zero;
                blipsGo.transform.localRotation = Quaternion.identity;
                _blipContainer = blipsGo.transform;
            }
            else
            {
                var blipsGo = new GameObject("MobileScanner_ResourceBlips");
                blipsGo.transform.SetParent(tableMount.transform, false);
                blipsGo.transform.localPosition = new Vector3(0f, 1.12f, 0f);
                _blipContainer = blipsGo.transform;
            }

            if (!hasCinemaS01)
            {
                yield return StartCoroutine(MountVisibleVanillaScannerMapPedestalTableRoutine(tableMount.transform));
            }
            else
            {
                var oldFallback = tableMount.transform.Find("Vanilla_ScannerMapPedestalTable");
                if (oldFallback != null) oldFallback.gameObject.SetActive(false);
            }

            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.SetActive(!hasCinemaS01);
            if (!hasCinemaS01 && worldDisplay != null)
            {
                worldDisplay.SetActive(true);
                if (miniWorld == null || !miniWorld.transform.IsChildOf(worldDisplay.transform))
                {
                    worldDisplay.transform.SetParent(tableMount.transform, false);
                    worldDisplay.transform.localPosition = new Vector3(0f, 0.76f, 0f);
                    worldDisplay.transform.localRotation = Quaternion.identity;
                    if (AlfaVanillaReuseLibrary.TryComputeSafeBounds(worldDisplay, tableMount.transform, out Vector3 wdMin, out Vector3 wdMax, includeUiGraphics: false))
                    {
                        Vector3 wdSz = wdMax - wdMin;
                        float sx = wdSz.x > 0.02f ? 1.65f / wdSz.x : 1f;
                        float sy = wdSz.y > 0.02f ? 0.52f / wdSz.y : 1f;
                        float sz = wdSz.z > 0.02f ? 1.65f / wdSz.z : 1f;
                        worldDisplay.transform.localScale = new Vector3(
                            worldDisplay.transform.localScale.x * Mathf.Clamp(sx, 0.1f, 5f),
                            worldDisplay.transform.localScale.y * Mathf.Clamp(sy, 0.1f, 3f),
                            worldDisplay.transform.localScale.z * Mathf.Clamp(sz, 0.1f, 5f));
                    }
                }
            }

            BuildLive3DTopographyHolomap(tableMount.transform, miniWorld != null ? miniWorld.hologramMaterial : null, hasCinemaS01);
            BuildVisibleScannerUpgradeRack();
            MountDualCurvedWallScreens();

            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);

            foreach (var strayCol in tableMount.GetComponentsInChildren<Collider>(true))
            {
                if (strayCol != null)
                {
                    strayCol.enabled = false;
                    DestroyImmediate(strayCol);
                }
            }

            UpdateProjectorVisibility();
            IsVanillaScannerTableMounted = true;
            TriggerMobileScan(SelectedScanTarget);
        }

        private void HarvestMapRoomScannerAudio(GameObject clone, GameObject screenRoot)
        {
            try
            {
                uGUI_MapRoomScanner scannerUi = null;
                if (clone != null)
                {
                    scannerUi = clone.GetComponentInChildren<uGUI_MapRoomScanner>(true);
                }
                if (scannerUi == null && screenRoot != null)
                {
                    scannerUi = screenRoot.GetComponentInChildren<uGUI_MapRoomScanner>(true);
                }
                if (scannerUi != null)
                {
                    _sfxStartScan = scannerUi.startScanningSound;
                    _sfxCancelScan = scannerUi.cancelScanningSound;
                    _sfxHover = scannerUi.hoverSound;
                    _sfxPageChange = scannerUi.pageChangeSound;
                }
            }
            catch { }
        }

        private void PlayScannerSfx(FMODAsset asset)
        {
            if (asset == null || AlfaSubController.SuppressHudForScreenshots) return;
            try
            {
                Vector3 pos = Player.main != null ? Player.main.transform.position : transform.position;
                FMODUWE.PlayOneShot(asset, pos, 1f);
            }
            catch { }
        }

        private void PlayHoverSfx() => PlayScannerSfx(_sfxHover);

        private void MountDualCurvedWallScreens()
        {
            if (_scannerRoot == null) return;

            // NEXT-38: Synchronized with @geo-struct & @art-v1/v2/v3 recessed wall-alcove screens:
            // Raised to Y=+1.460m, straightened from 21 deg -> 11.0 deg tilt, and recessed flush at |X|=3.285m!
            ResolveScannerWallScreenPose(isPort: true, out Vector3 portPos, out Quaternion portRot, out Vector3 portNormalInboard);
            ResolveScannerWallScreenPose(isPort: false, out Vector3 stbdPos, out Quaternion stbdRot, out Vector3 stbdNormalInboard);

            if (_scannerRoot.Find("Vanilla_ScannerPortScreen_Mount") == null)
            {
                var portScreenMount = new GameObject("Vanilla_ScannerPortScreen_Mount");
                portScreenMount.transform.SetParent(_scannerRoot, false);
                portScreenMount.transform.localPosition = portPos;
                portScreenMount.transform.localRotation = portRot;
                MountBacklitScannerOverlayQuad(portScreenMount.transform, Vector3.zero, new Vector2(1.22f, 0.98f));
            }

            if (_scannerRoot.Find("Vanilla_ScannerStbdScreen_Mount") == null)
            {
                var stbdScreenMount = new GameObject("Vanilla_ScannerStbdScreen_Mount");
                stbdScreenMount.transform.SetParent(_scannerRoot, false);
                stbdScreenMount.transform.localPosition = stbdPos;
                stbdScreenMount.transform.localRotation = stbdRot;
                MountBacklitScannerOverlayQuad(stbdScreenMount.transform, Vector3.zero, new Vector2(1.22f, 0.98f));
            }

            // Keep Useable fallback colliders aligned 2cm behind the live screen face along its inward normal
            Transform portInteract = transform.Find("Interact_MobileScannerScreen_Port");
            if (portInteract != null)
            {
                portInteract.localPosition = portPos - portNormalInboard * 0.020f;
                float portTiltDeg = Mathf.Atan2(-portNormalInboard.y, Mathf.Abs(portNormalInboard.x)) * Mathf.Rad2Deg;
                portInteract.localRotation = Quaternion.Euler(0f, 0f, -portTiltDeg);
            }
            Transform stbdInteract = transform.Find("Interact_MobileScannerScreen");
            if (stbdInteract != null)
            {
                stbdInteract.localPosition = stbdPos - stbdNormalInboard * 0.020f;
                float stbdTiltDeg = Mathf.Atan2(-stbdNormalInboard.y, Mathf.Abs(stbdNormalInboard.x)) * Mathf.Rad2Deg;
                stbdInteract.localRotation = Quaternion.Euler(0f, 0f, +stbdTiltDeg);
            }

            if (_tableReadouts.Count == 0 && HasCinemaS01ScannerConsole())
            {
                for (int i = 0; i < 4; ++i)
                {
                    float angle = (45f + 90f * i) * Mathf.Deg2Rad;
                    Vector3 radial = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                    Vector3 tangent = Vector3.Cross(Vector3.up, radial);
                    Vector3 normal = Vector3.up * 0.99145f + radial * 0.13053f;
                    Vector3 center = new Vector3(0f, 0.931f, 13f) + radial * 1.07f + tangent * 0.075f;
                    _tableReadouts.Add(AlfaWorldReadout.Create(transform, "ScannerTableReadout" + i,
                        center + normal * 0.002f, Quaternion.LookRotation(-normal, -radial),
                        new Vector2(0.302f, 0.118f), 23f));
                }
            }
            UpdateLiveScreenStatusText();
        }

        private void ResolveScannerWallScreenPose(bool isPort, out Vector3 localPos, out Quaternion localRot, out Vector3 inboardNormal)
        {
            float sideSign = isPort ? -1f : +1f;
            const float tilt = 24f * Mathf.Deg2Rad;
            inboardNormal = new Vector3(-sideSign * Mathf.Cos(tilt), -Mathf.Sin(tilt), 0f);
            Vector3 up = new Vector3(-sideSign * Mathf.Sin(tilt), Mathf.Cos(tilt), 0f);
            localPos = new Vector3(sideSign * 3.10f, 1.460f, 13f);
            localRot = Quaternion.LookRotation(inboardNormal, up);
        }

        private bool HasCinemaS01ScannerConsole()
        {
            var rig = GetComponent<AlfaSubRig>();
            Transform node = (rig != null ? rig.FindNode("Cinema_S01_Scanner_Holo_Console") : null)
                          ?? AlfaVanillaReuseLibrary.FindDeepChild(transform, "Cinema_S01_Scanner_Holo_Console")
                          ?? AlfaVanillaReuseLibrary.FindDeepChild(transform, "S01_Scanner_Holo_Console");
            if (node != null && node.gameObject.activeInHierarchy)
            {
                return true;
            }
            foreach (Transform tf in GetComponentsInChildren<Transform>(true))
            {
                if (tf == null || !tf.gameObject.activeInHierarchy) continue;
                string n = tf.name;
                if (n.IndexOf("Cinema_S01_Scanner", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("S01_Scanner_Holo_Console", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (tf.GetComponentInChildren<Renderer>(false) != null)
                        return true;
                }
            }
            return false;
        }

        private IEnumerator MountVisibleVanillaScannerMapPedestalTableRoutine(Transform tableMount)
        {
            if (tableMount == null || tableMount.Find("Vanilla_ScannerMapPedestalTable") != null) yield break;
            if (HasCinemaS01ScannerConsole()) yield break;

            var tableRoot = new GameObject("Vanilla_ScannerMapPedestalTable");
            tableRoot.transform.SetParent(tableMount, false);
            tableRoot.transform.localPosition = Vector3.zero;
            tableRoot.transform.localRotation = Quaternion.identity;

            bool mountedVanillaTableMesh = false;
            GameObject baseMapRoomPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                new[] { AlfaVanillaReuseLibrary.Keys.BaseMapRoom },
                (p, _) => baseMapRoomPrefab = p);

            if (baseMapRoomPrefab == null && Base.pieces != null && Base.pieces.Length > (int)Base.Piece.MapRoom)
            {
                var pieceTf = Base.pieces[(int)Base.Piece.MapRoom].prefab;
                if (pieceTf != null) baseMapRoomPrefab = pieceTf.gameObject;
            }

            if (baseMapRoomPrefab != null)
            {
                Transform bestTable = null;
                foreach (var r in baseMapRoomPrefab.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    string rn = r.gameObject.name.ToLowerInvariant();
                    if (rn.Contains("wall") || rn.Contains("floor") || rn.Contains("ceil") || rn.Contains("shell") || rn.Contains("exterior") || rn.Contains("window"))
                        continue;
                    bool nameMatch = rn.Contains("table") || rn.Contains("holo") || rn.Contains("pedestal") ||
                                     rn.Contains("projector") || rn.Contains("console") || rn.Contains("center") ||
                                     rn.Contains("map_room") || rn.Contains("maproom");
                    Bounds b = r.bounds;
                    if (nameMatch && b.size.x > 0.35f && b.size.x < 3.4f && b.size.z > 0.35f && b.size.z < 3.4f && b.size.y > 0.25f && b.size.y < 1.65f)
                    {
                        bestTable = r.transform;
                        break;
                    }
                }

                if (bestTable != null)
                {
                    var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(bestTable.gameObject, tableRoot.transform, "Vanilla_BaseMapRoom_CentralTable");
                    if (clone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true, preserveParticles: false, preserveLights: false);
                        clone.transform.localPosition = Vector3.zero;
                        clone.transform.localRotation = Quaternion.identity;
                        clone.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, tableRoot.transform, new Vector3(1.88f, 0.78f, 1.88f), alignBottomToZero: true))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                            mountedVanillaTableMesh = true;
                        }
                        else Destroy(clone);
                    }
                }
            }

            if (!mountedVanillaTableMesh)
            {
                Material whiteMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.86f, 0.90f, 0.94f), false);
                Material darkMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.14f, 0.18f, 0.23f), false);
                Material tiMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.36f, 0.42f, 0.48f), false);
                Material orangeMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.92f, 0.36f, 0.08f), false);
                Material cyanGlowMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.10f, 0.88f, 1.00f), false, new Color(0.12f, 0.94f, 1.00f), 1.45f);

                GameObject AddCyl(string nm, Vector3 pos, Vector3 scl, Material mat)
                {
                    var g = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    g.name = nm;
                    g.transform.SetParent(tableRoot.transform, false);
                    g.transform.localPosition = pos;
                    g.transform.localScale = scl;
                    var col = g.GetComponent<Collider>(); if (col != null) Destroy(col);
                    var rr = g.GetComponent<Renderer>(); if (rr != null) rr.sharedMaterial = mat;
                    return g;
                }

                AddCyl("Table_FloorPlinth", new Vector3(0f, 0.05f, 0f), new Vector3(1.96f, 0.05f, 1.96f), darkMat);
                AddCyl("Table_MainDrum_White", new Vector3(0f, 0.37f, 0f), new Vector3(1.64f, 0.27f, 1.64f), whiteMat);
                AddCyl("Table_MidBand_Dark", new Vector3(0f, 0.36f, 0f), new Vector3(1.67f, 0.045f, 1.67f), darkMat);
                AddCyl("Table_OrangeAccentBand", new Vector3(0f, 0.65f, 0f), new Vector3(1.74f, 0.014f, 1.74f), orangeMat);
                AddCyl("Table_TopConsoleCollar_White", new Vector3(0f, 0.72f, 0f), new Vector3(1.88f, 0.060f, 1.88f), whiteMat);
                AddCyl("Table_ProjectorWell_Dark", new Vector3(0f, 0.782f, 0f), new Vector3(1.56f, 0.012f, 1.56f), darkMat);
                AddCyl("Table_ProjectorRing_Cyan", new Vector3(0f, 0.790f, 0f), new Vector3(1.42f, 0.006f, 1.42f), cyanGlowMat);
                AddCyl("Table_ProjectorInner_Dark", new Vector3(0f, 0.794f, 0f), new Vector3(1.30f, 0.006f, 1.30f), darkMat);
                AddCyl("Table_ProjectorLens_Cyan", new Vector3(0f, 0.798f, 0f), new Vector3(0.42f, 0.006f, 0.42f), cyanGlowMat);

                for (int k = 0; k < 6; k++)
                {
                    float angDeg = k * 60f;
                    float rad = angDeg * Mathf.Deg2Rad;
                    var rib = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    rib.name = $"Table_RadialRib_{k + 1}";
                    rib.transform.SetParent(tableRoot.transform, false);
                    rib.transform.localPosition = new Vector3(Mathf.Cos(rad) * 0.86f, 0.39f, Mathf.Sin(rad) * 0.86f);
                    rib.transform.localRotation = Quaternion.Euler(0f, -angDeg, 0f);
                    rib.transform.localScale = new Vector3(0.14f, 0.58f, 0.09f);
                    var rc = rib.GetComponent<Collider>(); if (rc != null) Destroy(rc);
                    var rr = rib.GetComponent<Renderer>(); if (rr != null) rr.sharedMaterial = tiMat;
                }

                AlfaVanillaReuseLibrary.RebindToSubSkyApplier(tableRoot, transform);
            }
        }

        private void MountBacklitScannerOverlayQuad(Transform parent, Vector3 localPos, Vector2 size)
        {
            if (parent == null) return;

            // Keep ScannerScreen_LiveBacklitDisplay MeshRenderer active behind the WorldSpace Canvas
            // (tinted deep dark Alterra glass so static baked text never bleeds through, while preserving COLLIDE-5X hasUiScanner!)
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "ScannerScreen_LiveBacklitDisplay";
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = localPos;
            quad.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            quad.transform.localScale = new Vector3(size.x, size.y, 1f);
            var col = quad.GetComponent<Collider>();
            if (col != null) Destroy(col);

            var r = quad.GetComponent<Renderer>();
            if (r != null)
            {
                if (_darkScreenGlassMat == null)
                {
                    Shader s = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                    _darkScreenGlassMat = new Material(s)
                    {
                        name = "Alfa_ScannerScreen_DarkAlterraGlass",
                        color = new Color(0.025f, 0.095f, 0.150f, 0.97f),
                        renderQueue = 2990
                    };
                }
                r.sharedMaterial = _darkScreenGlassMat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }

            MountLiveScreenStatusCanvas(parent, localPos, size);
        }

        private void MountLiveScreenStatusCanvas(Transform parent, Vector3 localPos, Vector2 size)
        {
            var canvasGo = new GameObject("ScannerScreen_LiveTelemetryCanvas", typeof(RectTransform), typeof(Canvas));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.overrideSorting = true;
            canvas.sortingOrder = 5;
            canvasGo.transform.SetParent(parent, false);
            canvasGo.transform.localPosition = localPos + new Vector3(0f, 0f, +0.015f);
            canvasGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.001f;



            var rt = canvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(size.x * 1000f, size.y * 1000f); // 1260 x 1020 px

            var cg = canvasGo.AddComponent<CanvasGroup>();
            cg.interactable = true;
            cg.blocksRaycasts = true;
            cg.alpha = 1f;

            var raycaster = canvasGo.AddComponent<uGUI_GraphicRaycaster>();
            raycaster.guiCameraSpace = false;
            raycaster.interactionDistance = 4.5f;
            raycaster.blockingObjects = GraphicRaycaster.BlockingObjects.None;
            raycaster.ignoreReversedGraphics = false;

            var inst = new ScannerWallScreenInstance { Canvas = canvas };

            // Outer 9-slice Alterra rounded glass frame
            Image frameFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                canvasGo.transform, "AlterraOuterFrame",
                AlfaVanillaUiTheme.PanelDeepBg, AlfaVanillaUiTheme.RimCyan,
                out _, raycastTarget: false);
            RectTransform frameRt = frameFill.rectTransform;
            frameRt.offsetMin = new Vector2(16f, 14f);
            frameRt.offsetMax = new Vector2(-16f, -14f);

            // 1. HEADER BAR (top 132px)
            Image hdrFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                frameRt, "HeaderBar",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform hdrRt = hdrFill.rectTransform;
            hdrRt.anchorMin = new Vector2(0f, 1f);
            hdrRt.anchorMax = new Vector2(1f, 1f);
            hdrRt.pivot = new Vector2(0.5f, 1f);
            hdrRt.anchoredPosition = new Vector2(0f, -14f);
            hdrRt.sizeDelta = new Vector2(-28f, 124f);

            TextMeshProUGUI titleTmp = AlfaVanillaUiTheme.CreateTmpText(
                hdrRt, "HeaderTitle",
                AlfaLoc.Get("Alfa_Scanner_Header"),
                21f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            titleTmp.rectTransform.anchorMin = new Vector2(0f, 0.52f);
            titleTmp.rectTransform.anchorMax = new Vector2(0.62f, 0.96f);
            titleTmp.rectTransform.offsetMin = new Vector2(20f, 0f);
            titleTmp.rectTransform.offsetMax = new Vector2(-8f, 0f);
            inst.HeaderTitleText = titleTmp;

            // Active scan / standby pill inside header bottom-left
            var pillGo = new GameObject("ActiveScanPill");
            pillGo.transform.SetParent(hdrRt, false);
            RectTransform pillRt = pillGo.AddComponent<RectTransform>();
            pillRt.anchorMin = new Vector2(0f, 0.08f);
            pillRt.anchorMax = new Vector2(0.61f, 0.48f);
            pillRt.offsetMin = new Vector2(20f, 0f);
            pillRt.offsetMax = Vector2.zero;
            Image pillBg = pillGo.AddComponent<Image>();
            pillBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            pillBg.type = Image.Type.Sliced;
            pillBg.color = AlfaVanillaUiTheme.CardActiveFill;
            pillBg.raycastTarget = false;

            var pillRimGo = new GameObject("Rim");
            pillRimGo.transform.SetParent(pillGo.transform, false);
            RectTransform pillRimRt = pillRimGo.AddComponent<RectTransform>();
            pillRimRt.anchorMin = Vector2.zero;
            pillRimRt.anchorMax = Vector2.one;
            pillRimRt.offsetMin = Vector2.zero;
            pillRimRt.offsetMax = Vector2.zero;
            Image pillRim = pillRimGo.AddComponent<Image>();
            pillRim.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            pillRim.type = Image.Type.Sliced;
            pillRim.color = AlfaVanillaUiTheme.AccentEmerald;
            pillRim.raycastTarget = false;

            TextMeshProUGUI pillTxt = AlfaVanillaUiTheme.CreateTmpText(
                pillGo.transform, "StatusText",
                "SCANNING: LIMESTONE",
                19f, AlfaVanillaUiTheme.AccentEmerald,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            pillTxt.rectTransform.offsetMin = new Vector2(16f, 0f);
            pillTxt.rectTransform.offsetMax = new Vector2(-14f, 0f);

            inst.StatusPillBg = pillBg;
            inst.StatusPillRim = pillRim;
            inst.StatusPillText = pillTxt;

            // Header 2x2 interactive tactical button cluster (zero overlap with left title/pill!)
            // Top-Left: [AUTO-BIOME / 生态优选] [B3-08]
            inst.AutoBiomeBtn = CreateWallScreenButton(
                hdrRt, "Btn_AutoBiome", "[ AUTO-BIOME ]",
                new Vector2(1f, 0.5f), new Vector2(-318f, +27f), new Vector2(196f, 48f),
                AlfaVanillaUiTheme.CardActiveFill, AlfaVanillaUiTheme.AccentEmerald,
                () => AutoBiomeSmartLock
                    ? AlfaLoc.Pick("Disable Auto-Biome Smart Lock", "关闭生态优选智能锁定", "Выключить автопоиск по биому")
                    : AlfaLoc.Pick("Enable Auto-Biome Smart Lock (High-Value Veins)", "开启生态优选智能锁定（自动锁定高价值稀有矿脉）", "Включить автопоиск ценных залежей по биому"),
                ToggleAutoBiomeSmartLock,
                out inst.AutoBiomeBtnLabel);
            inst.AutoBiomeBtnLabel.fontSize = 17.5f;

            // Top-Right: [LARGE VEINS / 仅看大矿脉] [B2-06]
            inst.LargeVeinsBtn = CreateWallScreenButton(
                hdrRt, "Btn_LargeVeins", "[ LARGE VEINS ]",
                new Vector2(1f, 0.5f), new Vector2(-112f, +27f), new Vector2(192f, 48f),
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                () => LargeVeinsOnlyFilter
                    ? AlfaLoc.Pick("Show All Resource Nodes (Chunks + Veins)", "显示全部矿点（散落小矿 + 大矿脉）", "Показать все ресурсы (обломки и залежи)")
                    : AlfaLoc.Pick("Filter: Large Drillable Veins Only", "筛选：仅显示大型可钻探矿脉", "Фильтр: только крупные залежи"),
                ToggleLargeVeinsOnlyFilter,
                out inst.LargeVeinsBtnLabel);
            inst.LargeVeinsBtnLabel.fontSize = 17.5f;

            // Bottom-Left: [REFRESH / 刷新探测]
            inst.RefreshBtn = CreateWallScreenButton(
                hdrRt, "Btn_Refresh", "[ REFRESH ]",
                new Vector2(1f, 0.5f), new Vector2(-318f, -27f), new Vector2(196f, 48f),
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                () => AlfaLoc.Pick($"Refresh {ScanRadiusMeters:0}m Resource Scan", $"立即刷新 {ScanRadiusMeters:0}米 资源探测", $"Повторить поиск в радиусе {ScanRadiusMeters:0} м"),
                () =>
                {
                    PlayScannerSfx(_sfxStartScan);
                    RefreshAvailableTechTypes(computeCounts: true);
                    if (IsScanningActive) TriggerMobileScan(SelectedScanTarget);
                    else UpdateLiveScreenStatusText();
                },
                out inst.RefreshBtnLabel);
            inst.RefreshBtnLabel.fontSize = 17.5f;

            // Bottom-Right: [STOP SCAN / RESUME]
            inst.StopScanBtn = CreateWallScreenButton(
                hdrRt, "Btn_StopScan", "[ STOP SCAN ]",
                new Vector2(1f, 0.5f), new Vector2(-112f, -27f), new Vector2(192f, 48f),
                new Color(0.24f, 0.08f, 0.10f, 0.90f), AlfaVanillaUiTheme.AccentAmber,
                () => IsScanningActive
                    ? AlfaLoc.Pick("Stop Active Resource Scan", "停止当前资源扫描", "Остановить поиск ресурсов")
                    : AlfaLoc.Pick("Resume Resource Scan", "恢复资源探测扫描", "Возобновить поиск ресурсов"),
                () =>
                {
                    if (IsScanningActive)
                    {
                        PlayScannerSfx(_sfxCancelScan);
                        StopScan();
                    }
                    else
                    {
                        PlayScannerSfx(_sfxStartScan);
                        StartScanOnPrimaryOrCycle();
                    }
                },
                out inst.StopScanBtnLabel);
            inst.StopScanBtnLabel.fontSize = 17.5f;

            // 2. RESOURCE NODE LIST (6 rows per page, matching uGUI_MapRoomScanner)
            var listRoot = new GameObject("ResourceRowsContainer");
            listRoot.transform.SetParent(frameRt, false);
            RectTransform listRt = listRoot.AddComponent<RectTransform>();
            listRt.anchorMin = new Vector2(0f, 0f);
            listRt.anchorMax = new Vector2(1f, 1f);
            listRt.offsetMin = new Vector2(22f, 108f);
            listRt.offsetMax = new Vector2(-22f, -152f);

            const float rowHeight = 106f;
            const float rowSpacing = 12f;
            for (int r = 0; r < RowsPerPage; r++)
            {
                inst.Rows[r] = CreateResourceRowWidget(listRt, r, -r * (rowHeight + rowSpacing), rowHeight);
            }

            inst.EmptyHintText = AlfaVanillaUiTheme.CreateTmpText(
                listRt, "EmptyHint",
                "NO RESOURCE NODES DETECTED WITHIN 200M",
                25f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
            inst.EmptyHintText.gameObject.SetActive(false);

            // 3. FOOTER PAGINATION & TELEMETRY BAR (bottom 84px)
            Image ftrFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                frameRt, "FooterBar",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform ftrRt = ftrFill.rectTransform;
            ftrRt.anchorMin = new Vector2(0f, 0f);
            ftrRt.anchorMax = new Vector2(1f, 0f);
            ftrRt.pivot = new Vector2(0.5f, 0f);
            ftrRt.anchoredPosition = new Vector2(0f, 14f);
            ftrRt.sizeDelta = new Vector2(-28f, 82f);

            inst.PrevPageBtn = CreateWallScreenButton(
                ftrRt, "Btn_PrevPage", "◀ PREV",
                new Vector2(0f, 0.5f), new Vector2(96f, 0f), new Vector2(154f, 54f),
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                () => AlfaLoc.Pick("Previous Resource Page", "上一页资源列表", "Предыдущая страница ресурсов"),
                () => ChangePage(-1),
                out inst.PrevPageBtnLabel);

            inst.PageText = AlfaVanillaUiTheme.CreateTmpText(
                ftrRt, "PageIndicator",
                "PAGE 1 / 1",
                22f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
            inst.PageText.rectTransform.anchorMin = new Vector2(0f, 0f);
            inst.PageText.rectTransform.anchorMax = new Vector2(0f, 1f);
            inst.PageText.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            inst.PageText.rectTransform.anchoredPosition = new Vector2(276f, 0f);
            inst.PageText.rectTransform.sizeDelta = new Vector2(180f, 0f);

            inst.NextPageBtn = CreateWallScreenButton(
                ftrRt, "Btn_NextPage", "NEXT ▶",
                new Vector2(0f, 0.5f), new Vector2(456f, 0f), new Vector2(154f, 54f),
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimCyan,
                () => AlfaLoc.Pick("Next Resource Page", "下一页资源列表", "Следующая страница ресурсов"),
                () => ChangePage(1),
                out inst.NextPageBtnLabel);

            inst.TelemetryFooterText = AlfaVanillaUiTheme.CreateTmpText(
                ftrRt, "TelemetryInfo",
                "RANGE 200m  •  INTERVAL 3.0s",
                21f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.MidlineRight, FontStyles.Bold, raycastTarget: false);
            inst.TelemetryFooterText.rectTransform.anchorMin = new Vector2(0.46f, 0f);
            inst.TelemetryFooterText.rectTransform.anchorMax = new Vector2(1f, 1f);
            inst.TelemetryFooterText.rectTransform.offsetMin = new Vector2(12f, 0f);
            inst.TelemetryFooterText.rectTransform.offsetMax = new Vector2(-22f, 0f);

            _wallScreens.Add(inst);
        }

        private ScannerWallActionButton CreateWallScreenButton(
            RectTransform parent,
            string name,
            string label,
            Vector2 anchor,
            Vector2 anchoredPos,
            Vector2 size,
            Color idleFill,
            Color idleRim,
            Func<string> reticlePrompt,
            Action onClick,
            out TextMeshProUGUI outLabel)
        {
            Image fill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                parent, name, idleFill, idleRim, out Image rim, raycastTarget: true);
            RectTransform rt = fill.rectTransform;
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            outLabel = AlfaVanillaUiTheme.CreateTmpText(
                rt, "Label", label, 20f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            var btn = fill.gameObject.AddComponent<ScannerWallActionButton>();
            btn.Owner = this;
            btn.FillImage = fill;
            btn.RimImage = rim;
            btn.IdleFill = idleFill;
            btn.HoverFill = AlfaVanillaUiTheme.CardHoverFill;
            btn.IdleRim = idleRim;
            btn.HoverRim = AlfaVanillaUiTheme.RimHoverBright;
            btn.ReticlePromptProvider = reticlePrompt;
            btn.OnClicked = onClick;
            return btn;
        }

        private ScannerResourceRowWidget CreateResourceRowWidget(RectTransform parent, int slotIndex, float topY, float height)
        {
            Image cardFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                parent, $"ResourceRow_{slotIndex + 1}",
                AlfaVanillaUiTheme.CardIdleFill, AlfaVanillaUiTheme.RimDim,
                out Image cardRim, raycastTarget: true);

            RectTransform rt = cardFill.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, topY);
            rt.sizeDelta = new Vector2(0f, height);

            // Left crisp 56x56 SpriteManager icon + background + active ring
            var iconHolder = new GameObject("IconSlot");
            iconHolder.transform.SetParent(rt, false);
            RectTransform iconSlotRt = iconHolder.AddComponent<RectTransform>();
            iconSlotRt.anchorMin = new Vector2(0f, 0.5f);
            iconSlotRt.anchorMax = new Vector2(0f, 0.5f);
            iconSlotRt.pivot = new Vector2(0.5f, 0.5f);
            iconSlotRt.anchoredPosition = new Vector2(56f, 0f);
            iconSlotRt.sizeDelta = new Vector2(72f, 72f);

            var haloGo = new GameObject("ActiveRingHalo");
            haloGo.transform.SetParent(iconSlotRt, false);
            RectTransform haloRt = haloGo.AddComponent<RectTransform>();
            haloRt.anchorMin = new Vector2(0.5f, 0.5f);
            haloRt.anchorMax = new Vector2(0.5f, 0.5f);
            haloRt.sizeDelta = new Vector2(78f, 78f);
            Image haloImg = haloGo.AddComponent<Image>();
            haloImg.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            haloImg.color = AlfaVanillaUiTheme.AccentEmerald;
            haloImg.preserveAspect = true;
            haloImg.raycastTarget = false;

            var bgGo = new GameObject("TechBg");
            bgGo.transform.SetParent(iconSlotRt, false);
            RectTransform bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0.5f, 0.5f);
            bgRt.anchorMax = new Vector2(0.5f, 0.5f);
            bgRt.sizeDelta = new Vector2(64f, 64f);
            Image bgImg = bgGo.AddComponent<Image>();
            bgImg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            bgImg.color = new Color(1f, 1f, 1f, 0.94f);
            bgImg.preserveAspect = true;
            bgImg.raycastTarget = false;

            var fgGo = new GameObject("TechIcon");
            fgGo.transform.SetParent(iconSlotRt, false);
            RectTransform fgRt = fgGo.AddComponent<RectTransform>();
            fgRt.anchorMin = new Vector2(0.5f, 0.5f);
            fgRt.anchorMax = new Vector2(0.5f, 0.5f);
            fgRt.sizeDelta = new Vector2(56f, 56f);
            Image fgImg = fgGo.AddComponent<Image>();
            fgImg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            fgImg.color = Color.white;
            fgImg.preserveAspect = true;
            fgImg.raycastTarget = false;

            // Localized resource name
            TextMeshProUGUI nameTmp = AlfaVanillaUiTheme.CreateTmpText(
                rt, "ResourceName", "Resource",
                28f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            nameTmp.rectTransform.anchorMin = new Vector2(0f, 0f);
            nameTmp.rectTransform.anchorMax = new Vector2(1f, 1f);
            nameTmp.rectTransform.offsetMin = new Vector2(114f, 6f);
            nameTmp.rectTransform.offsetMax = new Vector2(-410f, -6f);

            // Contact count pill
            var countGo = new GameObject("CountPill");
            countGo.transform.SetParent(rt, false);
            RectTransform countRt = countGo.AddComponent<RectTransform>();
            countRt.anchorMin = new Vector2(1f, 0.5f);
            countRt.anchorMax = new Vector2(1f, 0.5f);
            countRt.pivot = new Vector2(1f, 0.5f);
            countRt.anchoredPosition = new Vector2(-194f, 0f);
            countRt.sizeDelta = new Vector2(204f, 50f);
            Image countBg = countGo.AddComponent<Image>();
            countBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            countBg.type = Image.Type.Sliced;
            countBg.color = new Color(0.025f, 0.115f, 0.175f, 0.90f);
            countBg.raycastTarget = false;

            TextMeshProUGUI countTmp = AlfaVanillaUiTheme.CreateTmpText(
                countRt, "CountText", "0 CONTACTS",
                20f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            // Active / Scan action badge
            var badgeGo = new GameObject("StateBadge");
            badgeGo.transform.SetParent(rt, false);
            RectTransform badgeRt = badgeGo.AddComponent<RectTransform>();
            badgeRt.anchorMin = new Vector2(1f, 0.5f);
            badgeRt.anchorMax = new Vector2(1f, 0.5f);
            badgeRt.pivot = new Vector2(1f, 0.5f);
            badgeRt.anchoredPosition = new Vector2(-20f, 0f);
            badgeRt.sizeDelta = new Vector2(158f, 50f);
            Image badgeBg = badgeGo.AddComponent<Image>();
            badgeBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            badgeBg.type = Image.Type.Sliced;
            badgeBg.color = new Color(0.03f, 0.14f, 0.21f, 0.85f);
            badgeBg.raycastTarget = false;

            TextMeshProUGUI badgeTmp = AlfaVanillaUiTheme.CreateTmpText(
                badgeRt, "BadgeText", "SCAN ▶",
                19f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            var row = cardFill.gameObject.AddComponent<ScannerResourceRowWidget>();
            row.Owner = this;
            row.CardFill = cardFill;
            row.CardRim = cardRim;
            row.ActiveIconHalo = haloImg;
            row.IconBg = bgImg;
            row.IconFg = fgImg;
            row.NameText = nameTmp;
            row.CountPillBg = countBg;
            row.CountText = countTmp;
            row.StateBadgeBg = badgeBg;
            row.StateBadgeText = badgeTmp;
            return row;
        }

        private void ChangePage(int delta)
        {
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(_selectableTargets.Count / (float)RowsPerPage));
            int next = (_currentPage + delta) % totalPages;
            if (next < 0) next += totalPages;
            if (next != _currentPage)
            {
                _currentPage = next;
                PlayScannerSfx(_sfxPageChange);
                UpdateLiveScreenStatusText();
            }
        }

        private void OnResourceRowClicked(TechType tt)
        {
            if (tt == TechType.None) return;
            if (!HasSubPower)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick("[ALFA-705] Mobile Scanner Room offline: NO POWER.", "[阿尔法-705] 移动扫描室离线：全艇断电。", "[АЛЬФА-705] Сканерная отключена: нет питания."));
                return;
            }
            if (IsScanningActive && SelectedScanTarget == tt)
            {
                PlayScannerSfx(_sfxCancelScan);
                StopScan();
            }
            else
            {
                PlayScannerSfx(_sfxStartScan);
                StartScanForTarget(tt);
            }
        }

        private void StartScanOnPrimaryOrCycle()
        {
            if (!HasSubPower)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick("[ALFA-705] Mobile Scanner Room offline: NO POWER.", "[阿尔法-705] 移动扫描室离线：全艇断电。", "[АЛЬФА-705] Сканерная отключена: нет питания."));
                return;
            }
            RefreshAvailableTechTypes(computeCounts: true);
            if (_selectableTargets.Count > 0)
            {
                TechType pick = SelectedScanTarget != TechType.None && _selectableTargets.Contains(SelectedScanTarget)
                    ? SelectedScanTarget
                    : _selectableTargets[0];
                StartScanForTarget(pick);
            }
        }

        private void OnDirectWallScreenFallbackClick()
        {
            if (!HasSubPower)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick("[ALFA-705] Mobile Scanner Room offline: NO POWER.", "[阿尔法-705] 移动扫描室离线：全艇断电。", "[АЛЬФА-705] Сканерная отключена: нет питания."));
                return;
            }
            if (!IsScanningActive)
            {
                PlayScannerSfx(_sfxStartScan);
                StartScanOnPrimaryOrCycle();
            }
            else
            {
                PlayScannerSfx(_sfxStartScan);
                CycleAndScanNextTarget();
            }
        }

        private void UpdateLiveScreenStatusText()
        {
            if (_wallScreens.Count == 0) return;

            _lastSyncedLanguage = Language.main?.GetCurrentLanguage();
            bool powered = HasSubPower;
            int totalTargets = _selectableTargets.Count;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(totalTargets / (float)RowsPerPage));
            _currentPage = Mathf.Clamp(_currentPage, 0, totalPages - 1);

            string activeName = GetFriendlyTechName(SelectedScanTarget);
            string veinNote = LastScanDrillableVeinCount > 0
                ? AlfaLoc.Pick($" • {LastScanDrillableVeinCount} VEIN", $" • {LastScanDrillableVeinCount}大矿脉", $" • ЖИЛ: {LastScanDrillableVeinCount}")
                : string.Empty;
            string pillText = !powered
                ? AlfaLoc.Pick("NO POWER  //  ELECTRICAL BUS OFFLINE", "电力中断  //  相控阵雷达待机离线", "НЕТ ПИТАНИЯ  //  ШИНА ОБЕСТОЧЕНА")
                : IsScanningActive
                    ? AlfaLoc.Pick(
                        $"SCANNING: {activeName.ToUpperInvariant()} ({LastScanContactCount}{veinNote})",
                        $"正在扫描：{activeName}（{LastScanContactCount}处{veinNote}）", $"ПОИСК: {activeName.ToUpperInvariant()} ({LastScanContactCount}{veinNote})")
                    : AlfaLoc.Pick("STANDBY  //  SELECT RESOURCE TO SCAN", "待命就绪  //  请点击下方矿种启动扫描", "ОЖИДАНИЕ  //  ВЫБЕРИТЕ РЕСУРС");

            int upgrades = GetTotalInstalledUpgradeCount();
            foreach (var readout in _tableReadouts)
            {
                if (readout != null)
                    readout.text = AlfaLoc.Pick("SCANNER", "扫描台", "СКАНЕР") + "  " + upgrades + "/" + UpgradeSlotCount
                        + "\n" + (powered ? ScanRadiusMeters.ToString("0") + " m" : AlfaLoc.Pick("OFFLINE", "离线", "ОТКЛЮЧЁН"));
            }
            string footerTelemetry = !powered
                ? AlfaLoc.Pick(
                    $"NO POWER  •  ARRAY SUSPENDED  •  MODULES {upgrades}/{UpgradeSlotCount}",
                    $"断电挂起  •  探测阵列离线  •  增强模块 {upgrades}/{UpgradeSlotCount}", $"НЕТ ПИТАНИЯ  •  ПОИСК ОСТАНОВЛЕН  •  МОДУЛИ: {upgrades}/{UpgradeSlotCount}")
                : AlfaLoc.Pick(
                    $"RANGE {ScanRadiusMeters:0}m  •  INTERVAL {ScanRefreshIntervalSeconds:0.0}s  •  MODULES {upgrades}/{UpgradeSlotCount}",
                    $"探测半径 {ScanRadiusMeters:0}m  •  刷新间隔 {ScanRefreshIntervalSeconds:0.0}s  •  增强模块 {upgrades}/{UpgradeSlotCount}", $"РАДИУС: {ScanRadiusMeters:0} м  •  ИНТЕРВАЛ: {ScanRefreshIntervalSeconds:0.0} с  •  МОДУЛИ: {upgrades}/{UpgradeSlotCount}");

            string headerText = AlfaLoc.Get("Alfa_Scanner_Header");
            string autoBiomeLabel = AutoBiomeSmartLock
                ? $"● {AlfaLoc.Get("Alfa_Scanner_AutoBiome")}"
                : $"[ {AlfaLoc.Get("Alfa_Scanner_AutoBiome")} ]";
            string largeVeinsLabel = LargeVeinsOnlyFilter
                ? $"● {AlfaLoc.Get("Alfa_Scanner_DrillOnly")}"
                : $"[ {AlfaLoc.Get("Alfa_Scanner_DrillOnly")} ]";

            for (int s = 0; s < _wallScreens.Count; s++)
            {
                ScannerWallScreenInstance screen = _wallScreens[s];
                if (screen == null || screen.Canvas == null) continue;

                CanvasGroup screenCg = screen.Canvas.GetComponent<CanvasGroup>() ?? screen.Canvas.gameObject.AddComponent<CanvasGroup>();
                screenCg.alpha = powered ? 1.0f : 0.48f;

                if (screen.HeaderTitleText != null)
                {
                    screen.HeaderTitleText.text = headerText;
                }

                if (screen.StatusPillText != null)
                {
                    screen.StatusPillText.text = pillText;
                    screen.StatusPillText.color = !powered
                        ? AlfaVanillaUiTheme.AccentRed
                        : (IsScanningActive
                            ? (LastScanDrillableVeinCount > 0 ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald)
                            : AlfaVanillaUiTheme.TextMuted);
                }
                if (screen.StatusPillBg != null)
                {
                    screen.StatusPillBg.color = !powered
                        ? new Color(0.22f, 0.05f, 0.06f, 0.90f)
                        : (IsScanningActive
                            ? (LastScanDrillableVeinCount > 0 ? new Color(0.28f, 0.18f, 0.04f, 0.92f) : new Color(0.05f, 0.30f, 0.24f, 0.92f))
                            : new Color(0.03f, 0.13f, 0.19f, 0.88f));
                }
                if (screen.StatusPillRim != null)
                {
                    screen.StatusPillRim.color = !powered
                        ? AlfaVanillaUiTheme.AccentRed
                        : (IsScanningActive
                            ? (LastScanDrillableVeinCount > 0 ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald)
                            : AlfaVanillaUiTheme.RimDim);
                }

                if (screen.AutoBiomeBtn != null)
                {
                    screen.AutoBiomeBtn.IdleFill = AutoBiomeSmartLock
                        ? new Color(0.06f, 0.34f, 0.26f, 0.94f)
                        : AlfaVanillaUiTheme.CardIdleFill;
                    screen.AutoBiomeBtn.IdleRim = AutoBiomeSmartLock
                        ? AlfaVanillaUiTheme.AccentEmerald
                        : AlfaVanillaUiTheme.RimDim;
                    screen.AutoBiomeBtn.RefreshVisual();
                }
                if (screen.AutoBiomeBtnLabel != null)
                {
                    screen.AutoBiomeBtnLabel.text = autoBiomeLabel;
                    screen.AutoBiomeBtnLabel.color = !powered
                        ? AlfaVanillaUiTheme.TextMuted
                        : (AutoBiomeSmartLock ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextBright);
                }

                if (screen.LargeVeinsBtn != null)
                {
                    screen.LargeVeinsBtn.IdleFill = LargeVeinsOnlyFilter
                        ? new Color(0.32f, 0.20f, 0.04f, 0.94f)
                        : AlfaVanillaUiTheme.CardIdleFill;
                    screen.LargeVeinsBtn.IdleRim = LargeVeinsOnlyFilter
                        ? AlfaVanillaUiTheme.AccentAmber
                        : AlfaVanillaUiTheme.RimDim;
                    screen.LargeVeinsBtn.RefreshVisual();
                }
                if (screen.LargeVeinsBtnLabel != null)
                {
                    screen.LargeVeinsBtnLabel.text = largeVeinsLabel;
                    screen.LargeVeinsBtnLabel.color = !powered
                        ? AlfaVanillaUiTheme.TextMuted
                        : (LargeVeinsOnlyFilter ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextBright);
                }

                if (screen.RefreshBtnLabel != null)
                {
                    screen.RefreshBtnLabel.text = AlfaLoc.Pick("[ REFRESH ]", "[ 刷新探测 ]", "[ ОБНОВИТЬ ]");
                }
                if (screen.StopScanBtnLabel != null)
                {
                    screen.StopScanBtnLabel.text = !powered
                        ? AlfaLoc.Pick("[ NO POWER ]", "[ 断电离线 ]", "[ НЕТ ПИТАНИЯ ]")
                        : (IsScanningActive
                            ? AlfaLoc.Pick("[ STOP SCAN ]", "[ 停止扫描 ]", "[ СТОП ]")
                            : AlfaLoc.Pick("[ RESUME ]", "[ 恢复扫描 ]", "[ ПРОДОЛЖИТЬ ]"));
                    screen.StopScanBtnLabel.color = !powered
                        ? AlfaVanillaUiTheme.TextMuted
                        : (IsScanningActive ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald);
                }
                if (screen.PrevPageBtnLabel != null)
                {
                    screen.PrevPageBtnLabel.text = AlfaLoc.Pick("◀ PREV", "◀ 上一页", "◀ НАЗАД");
                }
                if (screen.NextPageBtnLabel != null)
                {
                    screen.NextPageBtnLabel.text = AlfaLoc.Pick("NEXT ▶", "下一页 ▶", "ДАЛЕЕ ▶");
                }
                if (screen.PageText != null)
                {
                    screen.PageText.text = AlfaLoc.Pick($"PAGE {_currentPage + 1} / {totalPages}", $"第 {_currentPage + 1} / {totalPages} 页", $"СТР. {_currentPage + 1} / {totalPages}");
                }
                if (screen.TelemetryFooterText != null)
                {
                    screen.TelemetryFooterText.text = footerTelemetry;
                }
                if (screen.EmptyHintText != null)
                {
                    screen.EmptyHintText.text = LargeVeinsOnlyFilter
                        ? AlfaLoc.Pick(
                            $"NO LARGE DRILLABLE VEINS DETECTED WITHIN {ScanRadiusMeters:0}M",
                            $"{ScanRadiusMeters:0}米 范围内未探测到大型可钻探矿脉", $"В РАДИУСЕ {ScanRadiusMeters:0} М КРУПНЫХ ЗАЛЕЖЕЙ НЕТ")
                        : AlfaLoc.Pick(
                            $"NO RESOURCE NODES DETECTED WITHIN {ScanRadiusMeters:0}M",
                            $"{ScanRadiusMeters:0}米 范围内未探测到可采集资源", $"В РАДИУСЕ {ScanRadiusMeters:0} М РЕСУРСЫ НЕ ОБНАРУЖЕНЫ");
                    screen.EmptyHintText.gameObject.SetActive(totalTargets == 0);
                }

                int pageStart = _currentPage * RowsPerPage;
                for (int r = 0; r < RowsPerPage; r++)
                {
                    ScannerResourceRowWidget row = screen.Rows[r];
                    if (row == null) continue;
                    int idx = pageStart + r;
                    if (idx < totalTargets)
                    {
                        TechType tt = _selectableTargets[idx];
                        int cnt = _targetContactCounts.TryGetValue(tt, out int c) ? c : 0;
                        int veinCnt = _targetDrillableCounts.TryGetValue(tt, out int vc) ? vc : 0;
                        bool isActive = IsScanningActive && tt == SelectedScanTarget;
                        row.gameObject.SetActive(true);
                        row.Bind(tt, GetFriendlyTechName(tt), cnt, veinCnt, isActive, LargeVeinsOnlyFilter);
                    }
                    else
                    {
                        row.BoundTechType = TechType.None;
                        row.gameObject.SetActive(false);
                    }
                }
            }
        }

        // =====================================================================
        // AUTHENTIC CIRCULAR uGUI_ResourceTracker OCEAN HUD BLIPS
        // =====================================================================

        private void EnsureHudTrackerOverlay()
        {
            if (_hudOverlayGo != null) return;

            Transform parentTf = _scannerRoot != null ? _scannerRoot : transform;
            _hudOverlayGo = new GameObject("Alfa_ScannerTrackerOverlay");
            _hudOverlayGo.transform.SetParent(parentTf, false);

            var canvas = _hudOverlayGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.overrideSorting = true;
            canvas.sortingOrder = 4;

            var scaler = _hudOverlayGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            var cg = _hudOverlayGo.AddComponent<CanvasGroup>();
            cg.interactable = false;
            cg.blocksRaycasts = false;
            cg.alpha = 1f;

            _hudOverlayRect = _hudOverlayGo.GetComponent<RectTransform>();
            _hudBlipPool.Clear();

            GameObject vanillaBlipTpl = AlfaVanillaUiTheme.GetResourceTrackerBlipTemplate();
            for (int i = 0; i < MaxHudTrackerBlips; i++)
            {
                _hudBlipPool.Add(CreateHudTrackerBlipWidget(i, vanillaBlipTpl));
            }
            _hudOverlayGo.SetActive(false);
        }

        private HudTrackerBlipWidget CreateHudTrackerBlipWidget(int index, GameObject vanillaBlipTpl)
        {
            GameObject blipGo = null;
            TextMeshProUGUI labelTmp = null;

            if (vanillaBlipTpl != null)
            {
                try
                {
                    bool prevActive = vanillaBlipTpl.activeSelf;
                    vanillaBlipTpl.SetActive(false);
                    try
                    {
                        blipGo = Instantiate(vanillaBlipTpl, _hudOverlayRect, false);
                    }
                    finally
                    {
                        vanillaBlipTpl.SetActive(prevActive);
                    }

                    if (blipGo != null)
                    {
                        blipGo.name = $"Alfa_ResourceTrackerBlip_{index + 1:00}";
                        var mbs = blipGo.GetComponentsInChildren<MonoBehaviour>(true);
                        for (int m = mbs.Length - 1; m >= 0; m--)
                        {
                            MonoBehaviour mb = mbs[m];
                            if (mb == null) continue;
                            if (mb is Graphic || mb is LayoutGroup || mb is ContentSizeFitter)
                                continue;
                            DestroyImmediate(mb);
                        }

                        bool hasValidImage = false;
                        foreach (var g in blipGo.GetComponentsInChildren<Graphic>(true))
                        {
                            if (g == null) continue;
                            g.raycastTarget = false;
                            Color c = g.color;
                            if (c.a < 0.85f) c.a = 0.94f;
                            g.color = c;
                            g.enabled = true;
                            g.gameObject.SetActive(true);
                            if (g is Image img && img.sprite != null) hasValidImage = true;
                        }

                        var subCgs = blipGo.GetComponentsInChildren<CanvasGroup>(true);
                        for (int c = 0; c < subCgs.Length; c++)
                        {
                            if (subCgs[c] != null) subCgs[c].alpha = 1f;
                        }

                        labelTmp = blipGo.GetComponentInChildren<TextMeshProUGUI>(true);
                        if (labelTmp != null)
                        {
                            AlfaVanillaUiTheme.ApplyTmpFont(labelTmp);
                            labelTmp.enableWordWrapping = false;
                            labelTmp.overflowMode = TextOverflowModes.Overflow;
                            labelTmp.raycastTarget = false;
                        }

                        if (!hasValidImage)
                        {
                            DestroyImmediate(blipGo);
                            blipGo = null;
                            labelTmp = null;
                        }
                    }
                }
                catch
                {
                    if (blipGo != null) DestroyImmediate(blipGo);
                    blipGo = null;
                    labelTmp = null;
                }
            }

            if (blipGo == null)
            {
                blipGo = new GameObject($"Alfa_ResourceTrackerBlip_{index + 1:00}");
                blipGo.transform.SetParent(_hudOverlayRect, false);
                RectTransform rootRt = blipGo.AddComponent<RectTransform>();
                rootRt.anchorMin = new Vector2(0.5f, 0.5f);
                rootRt.anchorMax = new Vector2(0.5f, 0.5f);
                rootRt.pivot = new Vector2(0.5f, 0.5f);
                rootRt.sizeDelta = new Vector2(38f, 38f);

                var ringGo = new GameObject("PingRing");
                ringGo.transform.SetParent(rootRt, false);
                RectTransform ringRt = ringGo.AddComponent<RectTransform>();
                ringRt.anchorMin = new Vector2(0.5f, 0.5f);
                ringRt.anchorMax = new Vector2(0.5f, 0.5f);
                ringRt.sizeDelta = new Vector2(38f, 38f);
                Image ringImg = ringGo.AddComponent<Image>();
                ringImg.sprite = AlfaVanillaUiTheme.GetPingRingSprite();
                ringImg.color = AlfaVanillaUiTheme.RimCyan;
                ringImg.preserveAspect = true;
                ringImg.raycastTarget = false;

                var dotGo = new GameObject("CenterDot");
                dotGo.transform.SetParent(rootRt, false);
                RectTransform dotRt = dotGo.AddComponent<RectTransform>();
                dotRt.anchorMin = new Vector2(0.5f, 0.5f);
                dotRt.anchorMax = new Vector2(0.5f, 0.5f);
                dotRt.sizeDelta = new Vector2(6f, 6f);
                Image dotImg = dotGo.AddComponent<Image>();
                dotImg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
                dotImg.color = AlfaVanillaUiTheme.TextBright;
                dotImg.preserveAspect = true;
                dotImg.raycastTarget = false;
            }

            RectTransform blipRt = blipGo.GetComponent<RectTransform>() ?? blipGo.AddComponent<RectTransform>();
            blipRt.anchorMin = new Vector2(0.5f, 0.5f);
            blipRt.anchorMax = new Vector2(0.5f, 0.5f);
            blipRt.pivot = new Vector2(0.5f, 0.5f);
            blipRt.localScale = Vector3.one;

            if (labelTmp == null)
            {
                labelTmp = AlfaVanillaUiTheme.CreateTmpText(
                    blipRt, "BlipDistanceText", "",
                    15f, AlfaVanillaUiTheme.TextCyan,
                    TextAlignmentOptions.Top, FontStyles.Bold, raycastTarget: false);
                labelTmp.overflowMode = TextOverflowModes.Overflow;
                labelTmp.rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
                labelTmp.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
                labelTmp.rectTransform.pivot = new Vector2(0.5f, 1f);
                labelTmp.rectTransform.anchoredPosition = new Vector2(0f, -22f);
                labelTmp.rectTransform.sizeDelta = new Vector2(220f, 44f);
            }

            Image[] tintImages = blipGo.GetComponentsInChildren<Image>(true);
            blipGo.SetActive(false);
            return new HudTrackerBlipWidget
            {
                Root = blipGo,
                Rect = blipRt,
                Label = labelTmp,
                TintImages = tintImages
            };
        }

        private static bool HasMapRoomHudChipEquipped()
        {
            try
            {
                return Inventory.main != null &&
                       Inventory.main.equipment != null &&
                       Inventory.main.equipment.GetCount(TechType.MapRoomHUDChip) > 0;
            }
            catch
            {
                return false;
            }
        }

        private bool IsPlayerPilotingOrInExtCam()
        {
            if (_subController == null)
            {
                _subController = GetComponent<AlfaSubController>();
            }
            if (_subController == null) return false;
            return _subController.IsPiloting ||
                   (_subController.ExternalCameras != null && _subController.ExternalCameras.IsViewingCamera);
        }

        /// <summary>
        /// [B2-06] Mothership Umbilical Data Link: enables live ocean resource HUD markers when the player
        /// is piloting an Exosuit or SeaMoth within 350m of this submarine!
        /// </summary>
        private bool IsPlayerInUmbilicalVehicleInRange()
        {
            Player p = Player.main;
            if (p == null) return false;
            Vehicle v = p.GetVehicle();
            if (v == null) return false;
            if (!(v is Exosuit) && !(v is SeaMoth)) return false;
            return (p.transform.position - transform.position).sqrMagnitude <= 350f * 350f;
        }

        private Camera ResolveActiveViewerCamera()
        {
            if (_subController != null && _subController.ExternalCameras != null && _subController.ExternalCameras.IsViewingCamera)
            {
                int idx = _subController.ExternalCameras.ActiveCameraIndex;
                var mounts = _subController.ExternalCameras.CameraMounts;
                if (mounts != null && idx >= 0 && idx < mounts.Length && mounts[idx]?.CameraComponent != null && mounts[idx].CameraComponent.isActiveAndEnabled)
                {
                    return mounts[idx].CameraComponent;
                }
            }
            return MainCamera.camera != null ? MainCamera.camera : Camera.main;
        }

        private void UpdateHudTrackerOverlay()
        {
            bool pdaOpen = false;
            try
            {
                Player p = Player.main;
                PDA pda = p != null ? p.GetPDA() : null;
                pdaOpen = pda != null && pda.isOpen;
            }
            catch { }

            bool shouldShow =
                HasSubPower &&
                !AlfaSubController.SuppressHudForScreenshots &&
                !ARDomeCockpitController.AnyShowcasePilotHudActive &&
                IsScanningActive &&
                !pdaOpen &&
                (HasMapRoomHudChipEquipped() || IsPlayerPilotingOrInExtCam() || IsPlayerInUmbilicalVehicleInRange() || ShowcaseScannerHud);

            if (!shouldShow || _scanNodes.Count == 0)
            {
                if (_hudOverlayGo != null && _hudOverlayGo.activeSelf)
                {
                    _hudOverlayGo.SetActive(false);
                }
                return;
            }

            Camera cam = ResolveActiveViewerCamera();
            if (cam == null)
            {
                if (_hudOverlayGo != null && _hudOverlayGo.activeSelf)
                {
                    _hudOverlayGo.SetActive(false);
                }
                return;
            }

            Vector3 viewerPos = cam.transform.position;
            float maxViewerRange = Mathf.Max(360f, ScanRadiusMeters + 65f);
            if (!ShowcaseScannerHud && (viewerPos - transform.position).sqrMagnitude > maxViewerRange * maxViewerRange)
            {
                if (_hudOverlayGo != null && _hudOverlayGo.activeSelf)
                {
                    _hudOverlayGo.SetActive(false);
                }
                return;
            }

            EnsureHudTrackerOverlay();
            if (!_hudOverlayGo.activeSelf)
            {
                _hudOverlayGo.SetActive(true);
            }

            _hudSortedNodes.Clear();
            for (int i = 0; i < _scanNodes.Count; i++)
            {
                _hudSortedNodes.Add(_scanNodes[i]);
            }
            _hudSortedNodes.Sort((a, b) =>
                (a.position - viewerPos).sqrMagnitude.CompareTo((b.position - viewerPos).sqrMagnitude));

            string targetName = GetFriendlyTechName(SelectedScanTarget);
            int maxCandidates = Mathf.Min(_hudSortedNodes.Count, MaxHudTrackerBlips);
            int activeWidgets = 0;
            float scrW = Screen.width;
            float scrH = Screen.height;
            float maxBlipDist = Mathf.Max(360f, ScanRadiusMeters + 50f);

            for (int i = 0; i < maxCandidates && activeWidgets < _hudBlipPool.Count; i++)
            {
                ResourceTrackerDatabase.ResourceInfo nodeInfo = _hudSortedNodes[i];
                Vector3 wp = nodeInfo.position;
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0.5f) continue;
                if (sp.x < -36f || sp.x > scrW + 36f || sp.y < -36f || sp.y > scrH + 36f) continue;

                float dist = Vector3.Distance(viewerPos, wp);
                if (dist > maxBlipDist) continue;

                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        _hudOverlayRect, new Vector2(sp.x, sp.y), null, out Vector2 localPt))
                {
                    bool isLargeVein = IsNodeDrillable(nodeInfo);
                    HudTrackerBlipWidget w = _hudBlipPool[activeWidgets++];
                    if (!w.Root.activeSelf) w.Root.SetActive(true);
                    w.Rect.anchoredPosition = localPt;
                    float baseScale = isLargeVein ? 1.16f : 1.06f;
                    float scale = Mathf.Clamp(baseScale - dist * 0.0014f, isLargeVein ? 0.84f : 0.76f, baseScale);
                    w.Rect.localScale = new Vector3(scale, scale, 1f);

                    if (w.TintImages != null)
                    {
                        Color ringTint = isLargeVein ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.RimCyan;
                        for (int k = 0; k < w.TintImages.Length; k++)
                        {
                            Image img = w.TintImages[k];
                            if (img == null) continue;
                            if (string.Equals(img.gameObject.name, "CenterDot", StringComparison.Ordinal))
                            {
                                img.color = isLargeVein ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextBright;
                            }
                            else
                            {
                                img.color = ringTint;
                            }
                        }
                    }

                    if (w.Label != null)
                    {
                        w.Label.color = isLargeVein ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextCyan;
                        w.Label.text = isLargeVein
                            ? AlfaLoc.Pick($"{targetName} [VEIN]\n{dist:0}m", $"{targetName} [大矿脉]\n{dist:0}m", $"{targetName} [ЖИЛА]\n{dist:0} м")
                            : $"{targetName}\n{dist:0}m";
                    }
                }
            }

            for (int i = activeWidgets; i < _hudBlipPool.Count; i++)
            {
                if (_hudBlipPool[i].Root.activeSelf)
                {
                    _hudBlipPool[i].Root.SetActive(false);
                }
            }

            if (IsScanningActive)
            {
                ActiveBlipCount = Mathf.Max(ActiveBlipCount, activeWidgets);
            }
        }

        // =====================================================================
        // 3D SEABED TOPOGRAPHY HOLOMAP & 4-SLOT UPGRADE RACK
        // =====================================================================

        private static Material CreateUnlitHoloMaterial(Color color)
        {
            Shader s = Shader.Find("Sprites/Default") ?? Shader.Find("Particles/Alpha Blended") ?? Shader.Find("UI/Default");
            var m = new Material(s);
            m.color = color;
            m.renderQueue = 3100;
            return m;
        }

        private void BuildLive3DTopographyHolomap(Transform tableMount, Material miniWorldHoloMat, bool hasCinemaS01 = false)
        {
            if (_topoMeshTransform != null || tableMount == null) return;

            var holoGo = new GameObject("MobileScanner_Live3DTopography");
            holoGo.transform.SetParent(tableMount, false);
            holoGo.transform.localPosition = new Vector3(0f, hasCinemaS01 ? 0.82f : 0.86f, 0f);
            holoGo.transform.localRotation = Quaternion.identity;
            holoGo.transform.localScale = hasCinemaS01 ? new Vector3(0.96f, 1.0f, 0.96f) : Vector3.one;
            _topoMeshTransform = holoGo.transform;

            var meshGo = new GameObject("TopographySurfaceMesh");
            meshGo.transform.SetParent(holoGo.transform, false);
            var mf = meshGo.AddComponent<MeshFilter>();
            var mr = meshGo.AddComponent<MeshRenderer>();
            _topoMesh = new Mesh { name = "MobileScanner_3DSeabedMesh" };
            mf.sharedMesh = _topoMesh;
            _topoMat = CreateUnlitHoloMaterial(new Color(0.05f, 0.62f, 0.95f, 0.36f));
            mr.sharedMaterial = _topoMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            var wireGo = new GameObject("TopographyWireframeGrid");
            wireGo.transform.SetParent(holoGo.transform, false);
            wireGo.transform.localPosition = new Vector3(0f, 0.008f, 0f);
            var wmf = wireGo.AddComponent<MeshFilter>();
            var wmr = wireGo.AddComponent<MeshRenderer>();
            _topoWireMesh = new Mesh { name = "MobileScanner_3DSeabedWire" };
            wmf.sharedMesh = _topoWireMesh;
            _topoWireMat = CreateUnlitHoloMaterial(new Color(0.18f, 0.94f, 1.0f, 0.92f));
            wmr.sharedMaterial = _topoWireMat;
            wmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            wmr.receiveShadows = false;

            _ringMat = CreateUnlitHoloMaterial(new Color(0.16f, 0.92f, 1.0f, 0.88f));

            float[] ringRadii = { 0.24f, 0.48f, 0.72f, 0.96f };
            for (int rIdx = 0; rIdx < ringRadii.Length; rIdx++)
            {
                CreateHoloRing(holoGo.transform, $"ScannerRangeRing_{(rIdx + 1) * 50}m", ringRadii[rIdx], 0.011f, 0.05f, _ringMat);
            }

            var centerPin = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            centerPin.name = "ScannerCenterSubMarker";
            centerPin.transform.SetParent(holoGo.transform, false);
            centerPin.transform.localPosition = new Vector3(0f, 0.48f, 0f);
            centerPin.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            centerPin.transform.localScale = new Vector3(0.055f, 0.16f, 0.055f);
            var pinCol = centerPin.GetComponent<Collider>();
            if (pinCol != null) Destroy(pinCol);
            var pinR = centerPin.GetComponent<Renderer>();
            if (pinR != null) pinR.sharedMaterial = _ringMat;
            _centerSubMarker = centerPin.transform;

            var blipsRoot = new GameObject("Topography_GlowingOrangeBlips");
            blipsRoot.transform.SetParent(holoGo.transform, false);
            blipsRoot.transform.localPosition = Vector3.zero;
            _topoBlipContainer = blipsRoot.transform;
            _blipDiamondMat = CreateUnlitHoloMaterial(new Color(1.0f, 0.56f, 0.08f, 0.98f));
            _blipLargeVeinGoldMat = CreateUnlitHoloMaterial(new Color(1.0f, 0.82f, 0.14f, 1.00f));
            _blipStemMat = CreateUnlitHoloMaterial(new Color(1.0f, 0.68f, 0.20f, 0.72f));

        }

        private void BuildVisibleScannerUpgradeRack()
        {
            if (_scannerRoot == null || _scannerRoot.Find("Scanner_4Slot_UpgradeRack_Visual") != null) return;

            var rack = new GameObject("Scanner_4Slot_UpgradeRack_Visual");
            rack.transform.SetParent(_scannerRoot, false);
            rack.transform.localPosition = new Vector3(-1.90f, 1.28f, 17.78f);
            rack.transform.localRotation = Quaternion.identity;

            Material frameWhiteMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.84f, 0.87f, 0.90f), false);
            Material faceplateMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.14f, 0.18f, 0.22f), false);
            Material bezelMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.28f, 0.33f, 0.39f), false);
            Material chipMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(transform, new Color(0.10f, 0.42f, 0.52f), false);
            _slotActiveGlowMat = CreateUnlitHoloMaterial(new Color(0.14f, 0.98f, 0.84f, 0.98f));
            _slotIdleGlowMat = CreateUnlitHoloMaterial(new Color(0.10f, 0.44f, 0.58f, 0.85f));

            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "UpgradeRack_OuterFrame";
            body.transform.SetParent(rack.transform, false);
            body.transform.localPosition = Vector3.zero;
            body.transform.localScale = new Vector3(0.84f, 0.36f, 0.08f);
            var bc = body.GetComponent<Collider>(); if (bc != null) Destroy(bc);
            var br = body.GetComponent<Renderer>(); if (br != null) br.sharedMaterial = frameWhiteMat;

            var plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.name = "UpgradeRack_Faceplate";
            plate.transform.SetParent(rack.transform, false);
            plate.transform.localPosition = new Vector3(0f, -0.01f, -0.038f);
            plate.transform.localScale = new Vector3(0.76f, 0.27f, 0.02f);
            var pc = plate.GetComponent<Collider>(); if (pc != null) Destroy(pc);
            var pr = plate.GetComponent<Renderer>(); if (pr != null) pr.sharedMaterial = faceplateMat;

            var topBar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            topBar.name = "UpgradeRack_HeaderLED";
            topBar.transform.SetParent(rack.transform, false);
            topBar.transform.localPosition = new Vector3(0f, 0.145f, -0.044f);
            topBar.transform.localScale = new Vector3(0.74f, 0.018f, 0.012f);
            var tc = topBar.GetComponent<Collider>(); if (tc != null) Destroy(tc);
            var tr = topBar.GetComponent<Renderer>(); if (tr != null) tr.sharedMaterial = _slotActiveGlowMat;

            for (int i = 0; i < UpgradeSlotCount; i++)
            {
                float sx = (i - 1.5f) * 0.178f;

                var bayBezel = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bayBezel.name = $"ScannerUpgradeBay_{i + 1}";
                bayBezel.transform.SetParent(rack.transform, false);
                bayBezel.transform.localPosition = new Vector3(sx, -0.015f, -0.048f);
                bayBezel.transform.localScale = new Vector3(0.145f, 0.21f, 0.024f);
                var bzc = bayBezel.GetComponent<Collider>(); if (bzc != null) Destroy(bzc);
                var bzr = bayBezel.GetComponent<Renderer>(); if (bzr != null) bzr.sharedMaterial = bezelMat;

                var chip = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chip.name = $"ScannerUpgradeChip_{i + 1}";
                chip.transform.SetParent(rack.transform, false);
                chip.transform.localPosition = new Vector3(sx, -0.028f, -0.062f);
                chip.transform.localScale = new Vector3(0.105f, 0.145f, 0.022f);
                var cc = chip.GetComponent<Collider>(); if (cc != null) Destroy(cc);
                var cr = chip.GetComponent<Renderer>(); if (cr != null) cr.sharedMaterial = chipMat;
                _upgradeSlotChipTransforms[i] = chip.transform;

                var slotLed = GameObject.CreatePrimitive(PrimitiveType.Cube);
                slotLed.name = $"ScannerUpgradeSlotLED_{i + 1}";
                slotLed.transform.SetParent(rack.transform, false);
                slotLed.transform.localPosition = new Vector3(sx, 0.065f, -0.064f);
                slotLed.transform.localScale = new Vector3(0.105f, 0.020f, 0.012f);
                var sc = slotLed.GetComponent<Collider>(); if (sc != null) Destroy(sc);
                var sr = slotLed.GetComponent<Renderer>();
                if (sr != null)
                {
                    sr.sharedMaterial = _slotIdleGlowMat;
                    _upgradeSlotLedRenderers[i] = sr;
                }
            }

            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(rack, transform);
            UpdateUpgradeRackVisuals();
        }

        private int GetTotalInstalledUpgradeCount()
        {
            int containerCnt = UpgradeContainer != null ? UpgradeContainer.count : 0;
            return Mathf.Clamp(containerCnt + _programmaticScannerUpgrades.Count, 0, UpgradeSlotCount);
        }

        private void UpdateUpgradeRackVisuals()
        {
            int installed = GetTotalInstalledUpgradeCount();
            bool powered = HasSubPower;
            for (int i = 0; i < UpgradeSlotCount; i++)
            {
                bool occupied = i < installed;
                if (_upgradeSlotLedRenderers[i] != null)
                {
                    _upgradeSlotLedRenderers[i].sharedMaterial = (occupied && powered) ? _slotActiveGlowMat : _slotIdleGlowMat;
                }
                if (_upgradeSlotChipTransforms[i] != null)
                {
                    Vector3 p = _upgradeSlotChipTransforms[i].localPosition;
                    p.z = occupied ? -0.064f : -0.052f;
                    _upgradeSlotChipTransforms[i].localPosition = p;
                }
            }
        }

        private void UpdateTopographyDiamondBlips(Vector3 subPos)
        {
            if (_topoBlipContainer == null) return;

            var positions = new List<Vector3>(24);
            var isVeinFlags = new List<bool>(24);
            if (IsScanningActive)
            {
                float scale = 0.90f / Mathf.Max(1f, ScanRadiusMeters);
                for (int i = 0; i < _scanNodes.Count && positions.Count < 24; i++)
                {
                    Vector3 rel = _scanNodes[i].position - subPos;
                    Vector2 hz = new Vector2(rel.x * scale, rel.z * scale);
                    if (hz.magnitude > 0.88f) hz = hz.normalized * 0.88f;
                    float surfHy = SampleTopoSurfaceHeight(hz.x, hz.y);
                    float hy = surfHy + 0.045f;
                    positions.Add(new Vector3(hz.x, hy, hz.y));
                    isVeinFlags.Add(IsNodeDrillable(_scanNodes[i]));
                }

            }

            while (_topoDiamondBlips.Count < positions.Count)
            {
                var marker = new GameObject($"TopoDiamondBlip_{_topoDiamondBlips.Count + 1}");
                marker.transform.SetParent(_topoBlipContainer, false);

                var head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                head.name = "ResourceContact";
                head.transform.SetParent(marker.transform, false);
                head.transform.localPosition = Vector3.zero;
                head.transform.localRotation = Quaternion.Euler(45f, 45f, 0f);
                head.transform.localScale = Vector3.one * 0.056f;
                var hc = head.GetComponent<Collider>(); if (hc != null) Destroy(hc);
                var hr = head.GetComponent<Renderer>(); if (hr != null) hr.sharedMaterial = _blipDiamondMat;

                var stem = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                stem.name = "DropStem";
                stem.transform.SetParent(marker.transform, false);
                stem.transform.localPosition = new Vector3(0f, -0.021f, 0f);
                stem.transform.localScale = new Vector3(0.003f, 0.021f, 0.003f);
                var sc = stem.GetComponent<Collider>(); if (sc != null) Destroy(sc);
                var sr = stem.GetComponent<Renderer>(); if (sr != null) sr.sharedMaterial = _blipStemMat;

                _topoDiamondBlips.Add(marker);
                _topoDiamondHeadRenderers.Add(hr);
            }

            for (int i = 0; i < _topoDiamondBlips.Count; i++)
            {
                bool active = i < positions.Count;
                _topoDiamondBlips[i].SetActive(active);
                if (active)
                {
                    _topoDiamondBlips[i].transform.localPosition = positions[i];
                    bool isVein = i < isVeinFlags.Count && isVeinFlags[i];
                    if (i < _topoDiamondHeadRenderers.Count && _topoDiamondHeadRenderers[i] != null)
                    {
                        _topoDiamondHeadRenderers[i].sharedMaterial = (isVein && _blipLargeVeinGoldMat != null)
                            ? _blipLargeVeinGoldMat
                            : _blipDiamondMat;
                        _topoDiamondHeadRenderers[i].transform.localScale = Vector3.one * (isVein ? 0.034f : 0.022f);
                    }
                }
            }
            _activeTopoBlipCount = positions.Count;
            ActiveBlipCount = IsScanningActive ? Mathf.Max(ActiveBlipCount, _activeTopoBlipCount) : 0;
        }

        private static void CreateHoloRing(Transform parent, string name, float radius, float thickness, float yLocal, Material mat)
        {
            const int segs = 48;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, yLocal, 0f);
            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();

            var verts = new Vector3[segs * 2];
            var tris = new int[segs * 12];
            float rIn = Mathf.Max(0.01f, radius - thickness);
            float rOut = radius + thickness;
            for (int i = 0; i < segs; i++)
            {
                float a = (i / (float)segs) * Mathf.PI * 2f;
                float c = Mathf.Cos(a);
                float s = Mathf.Sin(a);
                verts[i * 2] = new Vector3(c * rIn, 0f, s * rIn);
                verts[i * 2 + 1] = new Vector3(c * rOut, 0f, s * rOut);
                int ni = (i + 1) % segs;
                int t = i * 12;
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
            var mesh = new Mesh { name = name };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mf.sharedMesh = mesh;
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private void UpdateProjectorVisibility()
        {
            // The game's terrain streaming coroutine tests GameObject.activeInHierarchy.
            // MiniWorld.active only fades the material; it does not suspend chunk requests.
            var viewer = MainCamera.camera;
            SetProjectorView(viewer ? viewer.transform.position : transform.position, viewer && Application.isFocused);
        }

        internal void SetProjectorView(Vector3 viewPosition, bool focused)
        {
            float radius = _projectorObserved ? 20f : 16f;
            _projectorObserved = focused && HasSubPower && _centerAnchor &&
                !IsPlayerPilotingOrInExtCam() &&
                (viewPosition - _centerAnchor.position).sqrMagnitude <= radius * radius;
            if (_liveMiniWorld && _liveMiniWorld.gameObject.activeSelf != _projectorObserved)
                _liveMiniWorld.gameObject.SetActive(_projectorObserved);
        }

        private IEnumerator BuildTopographySurface(Vector3 subWorldPos)
        {

            const int N = TopoGridN;
            const float maxR = 0.96f;
            if (_topoHeightGrid == null || _topoHeightGrid.Length != (N + 1) * (N + 1))
                _topoHeightGrid = new float[(N + 1) * (N + 1)];
            var verts = new Vector3[(N + 1) * (N + 1)];
            var uvs = new Vector2[(N + 1) * (N + 1)];
            var tris = new List<int>(N * N * 6);

            float minHitY = float.PositiveInfinity;
            float maxHitY = float.NegativeInfinity;
            var rawY = new float[(N + 1) * (N + 1)];
            var inside = new bool[(N + 1) * (N + 1)];

            for (int iz = 0; iz <= N; iz++)
            {
                for (int ix = 0; ix <= N; ix++)
                {
                    int idx = iz * (N + 1) + ix;
                    float nx = (ix / (float)N) * 2f - 1f;
                    float nz = (iz / (float)N) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + nz * nz);
                    inside[idx] = r <= 1.02f;

                    float wx = subWorldPos.x + nx * MaxMobileScanRangeMeters;
                    float wz = subWorldPos.z + nz * MaxMobileScanRangeMeters;

                    float seabedY = subWorldPos.y - 60f + 16f * Mathf.Sin(wx * 0.032f) * Mathf.Cos(wz * 0.028f) + 8f * Mathf.Sin((wx + wz) * 0.06f);
                    if (inside[idx])
                    {
                        Vector3 rayStart = new Vector3(wx, Mathf.Min(0f, subWorldPos.y + 40f), wz);
                        if (Physics.Raycast(rayStart, Vector3.down, out RaycastHit hit, 320f, ~0, QueryTriggerInteraction.Ignore))
                        {
                            if (!hit.collider.transform.IsChildOf(transform))
                            {
                                seabedY = hit.point.y;
                            }
                        }
                        if (seabedY < minHitY) minHitY = seabedY;
                        if (seabedY > maxHitY) maxHitY = seabedY;
                    }
                    rawY[idx] = seabedY;
                    uvs[idx] = new Vector2(ix / (float)N, iz / (float)N);
                }
                // Spread the mobile seabed sample across frames. Keep displaying the
                // last complete mesh until the new height field is ready.
                yield return null;
            }

            float span = Mathf.Max(18f, maxHitY - minHitY);
            for (int iz = 0; iz <= N; iz++)
            {
                for (int ix = 0; ix <= N; ix++)
                {
                    int idx = iz * (N + 1) + ix;
                    float nx = (ix / (float)N) * 2f - 1f;
                    float nz = (iz / (float)N) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + nz * nz);
                    float clampedScale = r > 1f ? (1f / r) : 1f;
                    float hx = nx * clampedScale * maxR;
                    float hz = nz * clampedScale * maxR;
                    float normH = Mathf.Clamp01((rawY[idx] - minHitY) / span);
                    float edgeFade = Mathf.Clamp01((1.02f - r) * 3.5f);
                    float hy = 0.08f + normH * 0.44f * edgeFade;
                    _topoHeightGrid[idx] = hy;
                    verts[idx] = new Vector3(hx, hy, hz);
                }
            }

            var wireIndices = new List<int>(N * N * 4);
            for (int iz = 0; iz < N; iz++)
            {
                for (int ix = 0; ix < N; ix++)
                {
                    int a = iz * (N + 1) + ix;
                    int b = a + 1;
                    int c = a + (N + 1);
                    int d = c + 1;
                    if (!inside[a] && !inside[b] && !inside[c] && !inside[d]) continue;
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                    wireIndices.Add(a); wireIndices.Add(b);
                    wireIndices.Add(a); wireIndices.Add(c);
                }
            }

            _topoMesh.Clear();
            _topoMesh.vertices = verts;
            _topoMesh.uv = uvs;
            _topoMesh.triangles = tris.ToArray();
            _topoMesh.RecalculateNormals();
            _topoMesh.RecalculateBounds();

            if (_topoWireMesh != null)
            {
                _topoWireMesh.Clear();
                _topoWireMesh.vertices = verts;
                _topoWireMesh.SetIndices(wireIndices.ToArray(), MeshTopology.Lines, 0);
                _topoWireMesh.RecalculateBounds();
            }
            _lastTopoWorldPos = subWorldPos;
            _hasBuiltTopo = true;
            UpdateTopographyDiamondBlips(transform.position);
        }

        private static void StripScannerPreserveMiniWorld(GameObject root)
        {
            if (root == null) return;

            for (int pass = 0; pass < 3; pass++)
            {
                var behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = behaviours.Length - 1; i >= 0; i--)
                {
                    MonoBehaviour mb = behaviours[i];
                    if (mb == null) continue;
                    if (mb is MiniWorld || mb is SkyApplier) continue;
                    if (mb is Graphic || mb is CanvasScaler || mb is LayoutGroup || mb is ContentSizeFitter || mb is AspectRatioFitter || mb is Mask || mb is RectMask2D)
                        continue;
                    DestroyImmediate(mb);
                }
            }

            // The mobile display uses the main camera. An inherited prefab camera
            // must never schedule another world render alongside the bridge portal.
            foreach (var camera in root.GetComponentsInChildren<Camera>(true))
                if (camera != null) camera.enabled = false;
            foreach (var col in root.GetComponentsInChildren<Collider>(true))
                if (col != null) DestroyImmediate(col);
            foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true))
                if (rb != null) DestroyImmediate(rb);
            foreach (var anim in root.GetComponentsInChildren<Animator>(true))
                if (anim != null) DestroyImmediate(anim);
            foreach (var aud in root.GetComponentsInChildren<AudioSource>(true))
                if (aud != null) DestroyImmediate(aud);
        }

        private void EnsureFallbackHologramPedestal()
        {
            if (_blipContainer != null) return;
            var holder = new GameObject("Fallback_ScannerHolomap");
            holder.transform.SetParent(_scannerRoot, false);
            holder.transform.localPosition = _centerAnchor.localPosition + new Vector3(0f, 1.05f, 0f);
            _blipContainer = holder.transform;
        }

        private void Update()
        {
            if (!_initialized) Initialize();
            if (_subController == null) _subController = GetComponent<AlfaSubController>();

            UpdateProjectorVisibility();
            if (_projectorObserved && _topoMesh != null)
            {
                Vector3 position = transform.position;
                if (_topographyBuild == null && Time.unscaledTime >= _nextTopographyBuildTime &&
                    (!_hasBuiltTopo || (position - _lastTopoWorldPos).sqrMagnitude >= 9f))
                {
                    _topographyBuild = BuildTopographySurface(position);
                    _nextTopographyBuildTime = Time.unscaledTime + ScanRefreshIntervalSeconds;
                }
                if (_topographyBuild != null && !_topographyBuild.MoveNext())
                    _topographyBuild = null;
            }
            else
                _topographyBuild = null;

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            bool poweredNow = HasSubPower;
            if (!poweredNow)
            {
                if (_hadSubPowerLastFrame)
                {
                    _hadSubPowerLastFrame = false;
                    _scanNodes.Clear();
                    LastScanContactCount = 0;
                    ActiveBlipCount = 0;
                    UpdateHologramBlips(transform.position);
                    UpdateTopographyDiamondBlips(transform.position);
                    if (_topoMeshTransform != null) _topoMeshTransform.gameObject.SetActive(false);
                    if (_liveMiniWorld != null && _liveMiniWorld.hologramHolder != null)
                        _liveMiniWorld.hologramHolder.gameObject.SetActive(false);
                    UpdateUpgradeRackVisuals();
                    UpdateLiveScreenStatusText();
                }
                return;
            }
            else if (!_hadSubPowerLastFrame)
            {
                _hadSubPowerLastFrame = true;
                if (_topoMeshTransform != null) _topoMeshTransform.gameObject.SetActive(true);
                if (_liveMiniWorld != null && _liveMiniWorld.hologramHolder != null)
                    _liveMiniWorld.hologramHolder.gameObject.SetActive(true);
                UpdateUpgradeRackVisuals();
                RefreshAvailableTechTypes(computeCounts: true);
                RefreshMobileScanContacts();
                return;
            }

            string currentLanguage = Language.main?.GetCurrentLanguage();
            if (currentLanguage != _lastSyncedLanguage)
            {
                UpdateLiveScreenStatusText();
            }

            _scanTimer += dt;
            if (_scanTimer >= ScanRefreshIntervalSeconds)
            {
                _scanTimer = 0f;
                if (_drillableUidCache.Count > 2048) _drillableUidCache.Clear();
                RefreshAvailableTechTypes(computeCounts: true);
                RefreshMobileScanContacts();
            }
        }

        private void LateUpdate()
        {
            if (_liveMiniWorld != null && _liveMiniWorld.hologramHolder != null)
            {
                _liveMiniWorld.hologramHolder.rotation = Quaternion.identity;
            }
            else if (_blipContainer != null)
            {
                _blipContainer.rotation = Quaternion.identity;
            }

            if (_topoMeshTransform != null)
            {
                _topoMeshTransform.rotation = Quaternion.identity;
            }
            if (_centerSubMarker != null)
            {
                _centerSubMarker.rotation = transform.rotation * Quaternion.Euler(90f, 0f, 0f);
            }

            UpdateHudTrackerOverlay();
        }

        /// <summary>
        /// Safe compatibility hook (no fullscreen modal — wall screens are directly interactive via WorldSpace uGUI!).
        /// </summary>
        public void OpenScannerControlUI()
        {
            if (!_initialized) Initialize();
            _controlUiOpen = false;
            RefreshAvailableTechTypes(computeCounts: true);
            if (!IsScanningActive)
            {
                StartScanOnPrimaryOrCycle();
            }
            else
            {
                UpdateLiveScreenStatusText();
            }
        }

        public void CloseScannerControlUI()
        {
            _controlUiOpen = false;
        }

        /// <summary>
        /// [B2-06] Toggles filtering for Large Drillable Resource Veins (Drillable component / Drillable* TechTypes).
        /// </summary>
        public void ToggleLargeVeinsOnlyFilter()
        {
            if (!HasSubPower)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick("[ALFA-705] Mobile Scanner Room offline: NO POWER.", "[阿尔法-705] 移动扫描室离线：全艇断电。", "[АЛЬФА-705] Сканерная отключена: нет питания."));
                return;
            }

            LargeVeinsOnlyFilter = !LargeVeinsOnlyFilter;
            _currentPage = 0;
            PlayScannerSfx(_sfxStartScan);
            RefreshAvailableTechTypes(computeCounts: true);

            if (LargeVeinsOnlyFilter && _selectableTargets.Count > 0 && !_selectableTargets.Contains(SelectedScanTarget))
            {
                SelectedScanTarget = _selectableTargets[0];
                IsScanningActive = true;
            }

            RefreshMobileScanContacts();
            AlfaSoundscapeHarvester.PostCustomSubtitle(
                LargeVeinsOnlyFilter
                    ? AlfaLoc.Pick("Scanner Filter: Showing Large Drillable Veins only.", "扫描室筛选：已切换为仅显示大型可钻探矿脉。", "Фильтр сканера: только крупные залежи.")
                    : AlfaLoc.Pick("Scanner Filter: Showing all resource nodes.", "扫描室筛选：已恢复显示全部矿石与矿脉。", "Фильтр сканера: все ресурсы."),
                1.0f);
        }

        /// <summary>
        /// [B3-08] Toggles Auto-Biome Smart Lock: when enabled, automatically locks onto the richest high-value
        /// biome mineral (Kyanite -> Nickel -> Sulphur -> Lithium -> Magnetite -> Gold -> Silver -> Quartz -> Titanium/Limestone)
        /// whenever current target has 0 contacts (and immediately evaluates best target when turned ON!).
        /// </summary>
        public void ToggleAutoBiomeSmartLock()
        {
            if (!HasSubPower)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick("[ALFA-705] Mobile Scanner Room offline: NO POWER.", "[阿尔法-705] 移动扫描室离线：全艇断电。", "[АЛЬФА-705] Сканерная отключена: нет питания."));
                return;
            }

            AutoBiomeSmartLock = !AutoBiomeSmartLock;
            PlayScannerSfx(AutoBiomeSmartLock ? _sfxStartScan : _sfxHover);
            RefreshAvailableTechTypes(computeCounts: true);

            if (AutoBiomeSmartLock)
            {
                if (TryPickBestAutoBiomeTarget(out TechType bestTarget) && bestTarget != TechType.None)
                {
                    SelectedScanTarget = bestTarget;
                    IsScanningActive = true;
                    int idx = _selectableTargets.IndexOf(bestTarget);
                    if (idx >= 0)
                    {
                        _selectedTargetIndex = idx;
                        _currentPage = idx / RowsPerPage;
                    }
                }
                RefreshMobileScanContacts();
                string tName = GetFriendlyTechName(SelectedScanTarget);
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick(
                        $"Auto-Biome Smart Lock ON — Locked {tName} ({LastScanContactCount} in {ScanRadiusMeters:0}m).",
                        $"生态优选智能锁定已开启 — 当前锁定：{tName}（{ScanRadiusMeters:0}米内 {LastScanContactCount} 处）。", $"Автопоиск по биому включён. Цель: {tName}, объектов: {LastScanContactCount}, радиус: {ScanRadiusMeters:0} м."),
                    1.0f);
            }
            else
            {
                UpdateLiveScreenStatusText();
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick("Auto-Biome Smart Lock OFF (Manual target hold).", "生态优选智能锁定已关闭（保持手动目标）。", "Автопоиск по биому выключен. Цель выбирается вручную."),
                    1.0f);
            }
        }

        private static bool IsDrillableTechType(TechType tt)
        {
            switch (tt)
            {
                case TechType.DrillableSalt:
                case TechType.DrillableQuartz:
                case TechType.DrillableCopper:
                case TechType.DrillableTitanium:
                case TechType.DrillableLead:
                case TechType.DrillableSilver:
                case TechType.DrillableDiamond:
                case TechType.DrillableGold:
                case TechType.DrillableMagnetite:
                case TechType.DrillableLithium:
                case TechType.DrillableMercury:
                case TechType.DrillableUranium:
                case TechType.DrillableAluminiumOxide:
                case TechType.DrillableNickel:
                case TechType.DrillableSulphur:
                case TechType.DrillableKyanite:
                    return true;
                default:
                    return false;
            }
        }

        private bool IsNodeDrillable(ResourceTrackerDatabase.ResourceInfo info)
        {
            if (IsDrillableTechType(info.techType))
            {
                return true;
            }
            if (string.IsNullOrEmpty(info.uniqueId))
            {
                return false;
            }
            if (_drillableUidCache.TryGetValue(info.uniqueId, out bool cached))
            {
                return cached;
            }
            try
            {
                if (UniqueIdentifier.TryGetIdentifier(info.uniqueId, out UniqueIdentifier uid) && uid != null && uid.gameObject != null)
                {
                    bool hasDrillable =
                        uid.GetComponent<Drillable>() != null ||
                        uid.GetComponentInChildren<Drillable>(true) != null ||
                        uid.GetComponentInParent<Drillable>() != null;
                    _drillableUidCache[info.uniqueId] = hasDrillable;
                    return hasDrillable;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// [B3-08] Exact priority hierarchy:
        /// Kyanite (9) -> Nickel (8) -> Crystalline Sulphur (7) -> Lithium (6) -> Magnetite (5) ->
        /// Gold (4) -> Silver (3) -> Quartz (2) -> Titanium / Limestone (1) -> Other (0).
        /// </summary>
        private static int GetBiomeOrePriorityTier(TechType tt)
        {
            switch (tt)
            {
                case TechType.Kyanite:
                case TechType.DrillableKyanite:
                    return 9;
                case TechType.Nickel:
                case TechType.DrillableNickel:
                    return 8;
                case TechType.Sulphur:
                case TechType.DrillableSulphur:
                    return 7;
                case TechType.Lithium:
                case TechType.DrillableLithium:
                    return 6;
                case TechType.Magnetite:
                case TechType.DrillableMagnetite:
                    return 5;
                case TechType.Gold:
                case TechType.DrillableGold:
                    return 4;
                case TechType.Silver:
                case TechType.DrillableSilver:
                    return 3;
                case TechType.Quartz:
                case TechType.DrillableQuartz:
                    return 2;
                case TechType.Titanium:
                case TechType.DrillableTitanium:
                case TechType.LimestoneChunk:
                case TechType.SandstoneChunk:
                case TechType.ShaleChunk:
                case TechType.Copper:
                case TechType.DrillableCopper:
                    return 1;
                default:
                    return 0;
            }
        }

        private bool TryPickBestAutoBiomeTarget(out TechType bestTarget)
        {
            bestTarget = TechType.None;
            int bestScore = -1;

            for (int i = 0; i < _selectableTargets.Count; i++)
            {
                TechType cand = _selectableTargets[i];
                int cnt = _targetContactCounts.TryGetValue(cand, out int c) ? c : 0;
                if (cnt <= 0) continue;

                int tier = GetBiomeOrePriorityTier(cand);
                int veinCnt = _targetDrillableCounts.TryGetValue(cand, out int vc) ? vc : 0;
                int score = tier * 10000 + Mathf.Min(cnt, 999) * 10 + Mathf.Min(veinCnt, 9);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = cand;
                }
            }

            return bestTarget != TechType.None;
        }

        public void StartScanForTarget(TechType target)
        {
            if (target == TechType.None) return;
            _userSelectedExplicitTarget = true;
            IsScanningActive = true;
            SelectedScanTarget = target;
            int idx = _selectableTargets.IndexOf(target);
            if (idx >= 0)
            {
                _selectedTargetIndex = idx;
                _currentPage = idx / RowsPerPage;
            }
            int found = TriggerMobileScan(target);
            AlfaSoundscapeHarvester.PostCustomSubtitle(
                AlfaLoc.Pick(
                    $"Mobile Scanner ({ScanRadiusMeters:F0}m): Tracking {GetFriendlyTechName(target)} — {found} contact(s).",
                    $"移动扫描室 ({ScanRadiusMeters:F0}m)：正在追踪 {GetFriendlyTechName(target)} — 锁定 {found} 处目标。", $"Сканер ({ScanRadiusMeters:F0} м): {GetFriendlyTechName(target)}, объектов: {found}."),
                1.0f);
        }

        public void StopScan()
        {
            _userSelectedExplicitTarget = true;
            IsScanningActive = false;
            _scanNodes.Clear();
            LastScanContactCount = 0;
            LastScanDrillableVeinCount = 0;
            ActiveBlipCount = 0;
            UpdateHologramBlips(transform.position);
            UpdateTopographyDiamondBlips(transform.position);
            UpdateLiveScreenStatusText();
            if (_hudOverlayGo != null && _hudOverlayGo.activeSelf)
            {
                _hudOverlayGo.SetActive(false);
            }
            AlfaSoundscapeHarvester.PostCustomSubtitle(
                AlfaLoc.Pick("Mobile Scanner Room: Scan stopped (Standby).", "移动扫描室：已停止扫描（待命就绪）。", "Поиск остановлен. Сканер в режиме ожидания."),
                1.0f);
        }

        public void CycleAndScanNextTarget()
        {
            RefreshAvailableTechTypes(computeCounts: true);
            if (_selectableTargets.Count > 0)
            {
                _selectedTargetIndex = (_selectedTargetIndex + 1) % _selectableTargets.Count;
                SelectedScanTarget = _selectableTargets[_selectedTargetIndex];
                _currentPage = _selectedTargetIndex / RowsPerPage;
            }
            _userSelectedExplicitTarget = true;
            IsScanningActive = true;
            int found = TriggerMobileScan(SelectedScanTarget);
            AlfaSoundscapeHarvester.PostCustomSubtitle(
                AlfaLoc.Pick(
                    $"Mobile Scanner ({ScanRadiusMeters:F0}m): Scanning {GetFriendlyTechName(SelectedScanTarget)} — {found} contact(s).",
                    $"移动扫描室 ({ScanRadiusMeters:F0}m)：正在扫描 {GetFriendlyTechName(SelectedScanTarget)} — {found} 处目标。", $"Сканер ({ScanRadiusMeters:F0} м): {GetFriendlyTechName(SelectedScanTarget)}, объектов: {found}."),
                1.0f);
        }

        public int TriggerMobileScan(TechType target = TechType.None)
        {
            if (!_initialized) Initialize();

            RefreshAvailableTechTypes(computeCounts: true);
            if (target != TechType.None)
            {
                SelectedScanTarget = target;
                IsScanningActive = true;
            }
            else if (IsScanningActive && _selectableTargets.Count > 0)
            {
                bool hasCurrentContacts = _targetContactCounts.TryGetValue(SelectedScanTarget, out int curCount) && curCount > 0;
                bool needAutoPick = (!hasCurrentContacts && (AutoBiomeSmartLock || !_userSelectedExplicitTarget)) || !_userSelectedExplicitTarget;
                if (needAutoPick && TryPickBestAutoBiomeTarget(out TechType best))
                {
                    SelectedScanTarget = best;
                }
            }

            RefreshMobileScanContacts();
            TotalScansExecuted++;
            return LastScanContactCount;
        }

        private void RefreshAvailableTechTypes(bool computeCounts = false)
        {
            _availableTechTypes.Clear();
            _selectableTargets.Clear();
            _targetContactCounts.Clear();
            _targetDrillableCounts.Clear();

            Vector3 subPos = transform.position;
            try
            {
                ResourceTrackerDatabase.GetTechTypesInRange(subPos, ScanRadiusMeters, _availableTechTypes);
            }
            catch { }

            var candidateTypes = new List<TechType>(_availableTechTypes.Count + 4);
            for (int i = 0; i < PriorityScanTargets.Length; i++)
            {
                if (_availableTechTypes.Contains(PriorityScanTargets[i]))
                {
                    candidateTypes.Add(PriorityScanTargets[i]);
                }
            }
            foreach (TechType tt in _availableTechTypes)
            {
                if (!candidateTypes.Contains(tt))
                {
                    candidateTypes.Add(tt);
                }
            }

            for (int i = 0; i < candidateTypes.Count; i++)
            {
                TechType tt = candidateTypes[i];
                _tempCountNodes.Clear();
                try
                {
                    ResourceTrackerDatabase.GetNodes(subPos, ScanRadiusMeters, tt, _tempCountNodes);
                }
                catch { }

                int totalCnt = _tempCountNodes.Count;
                int veinCnt = 0;
                for (int k = 0; k < totalCnt; k++)
                {
                    if (IsNodeDrillable(_tempCountNodes[k]))
                    {
                        veinCnt++;
                    }
                }

                if (LargeVeinsOnlyFilter)
                {
                    if (veinCnt <= 0) continue;
                    _selectableTargets.Add(tt);
                    _targetContactCounts[tt] = veinCnt;
                    _targetDrillableCounts[tt] = veinCnt;
                }
                else
                {
                    _selectableTargets.Add(tt);
                    _targetContactCounts[tt] = totalCnt;
                    _targetDrillableCounts[tt] = veinCnt;
                }
            }

            if (_selectableTargets.Count == 0 && !LargeVeinsOnlyFilter)
            {
                _selectableTargets.Add(TechType.LimestoneChunk);
                _selectableTargets.Add(TechType.Quartz);
                _selectableTargets.Add(TechType.Titanium);
                _targetContactCounts[TechType.LimestoneChunk] = 0;
                _targetContactCounts[TechType.Quartz] = 0;
                _targetContactCounts[TechType.Titanium] = 0;
            }
        }

        private void RefreshMobileScanContacts()
        {
            _scanNodes.Clear();
            _rawScanNodes.Clear();
            LastScanDrillableVeinCount = 0;
            Vector3 subPos = transform.position;

            if (IsScanningActive)
            {
                try
                {
                    PopulateFilteredScanNodesForTarget(subPos, SelectedScanTarget);

                    // [B3-08] Auto-Biome Smart Lock: if current target has 0 contacts in this sea zone,
                    // automatically lock onto the richest high-value biome vein in 200~500m!
                    if (_scanNodes.Count == 0 && (AutoBiomeSmartLock || !_userSelectedExplicitTarget) && _selectableTargets.Count > 0)
                    {
                        if (TryPickBestAutoBiomeTarget(out TechType autoAlt) && autoAlt != SelectedScanTarget)
                        {
                            SelectedScanTarget = autoAlt;
                            int idx = _selectableTargets.IndexOf(autoAlt);
                            if (idx >= 0)
                            {
                                _selectedTargetIndex = idx;
                                _currentPage = idx / RowsPerPage;
                            }
                            PopulateFilteredScanNodesForTarget(subPos, SelectedScanTarget);
                            if (_scanNodes.Count > 0 && AutoBiomeSmartLock && !AlfaSubController.SuppressHudForScreenshots)
                            {
                                string lockedName = GetFriendlyTechName(SelectedScanTarget);
                                AlfaSoundscapeHarvester.PostCustomSubtitle(
                                    AlfaLoc.Pick(
                                        $"Auto-Biome Smart Lock: Switched to {lockedName} ({_scanNodes.Count} contacts).",
                                        $"生态优选自动锁定：已切换至高价值矿脉【{lockedName}】（{_scanNodes.Count} 处）。", $"Автопоиск по биому: новая цель — {lockedName}, объектов: {_scanNodes.Count}."),
                                    3.5f);
                            }
                        }
                    }
                }
                catch { }
            }

            LastScanContactCount = _scanNodes.Count;
            UpdateHologramBlips(subPos);
            UpdateTopographyDiamondBlips(subPos);
            UpdateLiveScreenStatusText();
        }

        private void PopulateFilteredScanNodesForTarget(Vector3 subPos, TechType target)
        {
            _scanNodes.Clear();
            _rawScanNodes.Clear();
            LastScanDrillableVeinCount = 0;
            if (target == TechType.None) return;

            ResourceTrackerDatabase.GetNodes(subPos, ScanRadiusMeters, target, _rawScanNodes);
            for (int i = 0; i < _rawScanNodes.Count; i++)
            {
                ResourceTrackerDatabase.ResourceInfo info = _rawScanNodes[i];
                bool isVein = IsNodeDrillable(info);
                if (isVein) LastScanDrillableVeinCount++;
                if (!LargeVeinsOnlyFilter || isVein)
                {
                    _scanNodes.Add(info);
                }
            }
            _targetContactCounts[target] = _scanNodes.Count;
            _targetDrillableCounts[target] = LastScanDrillableVeinCount;
        }

        private float SampleTopoSurfaceHeight(float hx, float hz)
        {
            if (_topoHeightGrid == null || _topoHeightGrid.Length != (TopoGridN + 1) * (TopoGridN + 1))
                return 0.48f;
            float u = Mathf.Clamp01((hx / 0.96f) * 0.5f + 0.5f);
            float v = Mathf.Clamp01((hz / 0.96f) * 0.5f + 0.5f);
            int ix = Mathf.Clamp(Mathf.RoundToInt(u * TopoGridN), 0, TopoGridN);
            int iz = Mathf.Clamp(Mathf.RoundToInt(v * TopoGridN), 0, TopoGridN);
            return _topoHeightGrid[iz * (TopoGridN + 1) + ix];
        }

        private void UpdateHologramBlips(Vector3 subPos)
        {
            if (_blipContainer == null)
            {
                ActiveBlipCount = IsScanningActive ? Mathf.Min(_scanNodes.Count, MaxVisibleBlips) : 0;
                return;
            }

            float scale = HologramRadiusMeters / Mathf.Max(1f, ScanRadiusMeters);
            int count = IsScanningActive && _topoBlipContainer == null ? Mathf.Min(_scanNodes.Count, MaxVisibleBlips) : 0;
            EnsureBlipPoolSize(count);

            for (int i = 0; i < _blipPool.Count; i++)
            {
                GameObject blip = _blipPool[i];
                if (blip == null) continue;

                if (i < count)
                {
                    Vector3 relWorld = _scanNodes[i].position - subPos;
                    Vector3 holoPos = relWorld * scale;
                    Vector2 horiz = new Vector2(holoPos.x, holoPos.z);
                    if (horiz.magnitude > HologramRadiusMeters * 0.92f)
                    {
                        horiz = horiz.normalized * (HologramRadiusMeters * 0.92f);
                    }
                    holoPos = new Vector3(horiz.x, Mathf.Clamp(holoPos.y, -0.14f, 0.32f), horiz.y);
                    blip.transform.localPosition = holoPos;
                    blip.SetActive(true);
                }
                else
                {
                    blip.SetActive(false);
                }
            }

            ActiveBlipCount = count;
        }

        private void EnsureBlipPoolSize(int needed)
        {
            while (_blipPool.Count < needed)
            {
                GameObject blip;
                if (_blipTemplate != null)
                {
                    blip = Instantiate(_blipTemplate, _blipContainer, false);
                    blip.name = $"MobileScannerBlip_{_blipPool.Count}";
                    blip.transform.localScale = Vector3.one * 0.045f;
                }
                else
                {
                    blip = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    blip.name = $"MobileScannerBlip_{_blipPool.Count}";
                    blip.transform.SetParent(_blipContainer, false);
                    blip.transform.localScale = Vector3.one * 0.036f;
                    var col = blip.GetComponent<Collider>();
                    if (col != null) Destroy(col);
                    var r = blip.GetComponent<Renderer>();
                    if (r != null)
                    {
                        if (_fallbackBlipMat == null)
                        {
                            _fallbackBlipMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                                transform,
                                new Color(1.0f, 0.52f, 0.08f, 0.95f),
                                transparent: false,
                                glowColor: new Color(1.0f, 0.55f, 0.10f),
                                glowStrength: 2.2f);
                        }
                        r.sharedMaterial = _fallbackBlipMat;
                    }
                }
                blip.SetActive(false);
                _blipPool.Add(blip);
            }
        }

        private void RecalculateUpgradeSpeed()
        {
            int progSpeed = 0;
            int progRange = 0;
            for (int i = 0; i < _programmaticScannerUpgrades.Count; i++)
            {
                if (_programmaticScannerUpgrades[i] == TechType.MapRoomUpgradeScanSpeed) progSpeed++;
                else if (_programmaticScannerUpgrades[i] == TechType.MapRoomUpgradeScanRange) progRange++;
            }

            int speedModules = (UpgradeContainer != null ? UpgradeContainer.GetCount(TechType.MapRoomUpgradeScanSpeed) : 0) + progSpeed;
            int rangeModules = (UpgradeContainer != null ? UpgradeContainer.GetCount(TechType.MapRoomUpgradeScanRange) : 0) + progRange;

            _rangeUpgradeCount = Mathf.Clamp(rangeModules, 0, UpgradeSlotCount);
            ScanRefreshIntervalSeconds = Mathf.Clamp(3.0f - speedModules * 0.55f, 0.8f, 3.0f);

            if (_liveMiniWorld != null)
            {
                _liveMiniWorld.mapWorldRadius = Mathf.RoundToInt(ScanRadiusMeters);
            }

            UpdateUpgradeRackVisuals();
            UpdateLiveScreenStatusText();
        }

        public bool InstallScannerUpgrade(TechType upgradeTechType)
        {
            if (upgradeTechType != TechType.MapRoomUpgradeScanSpeed &&
                upgradeTechType != TechType.MapRoomUpgradeScanRange)
                return false;
            if (!_initialized) Initialize();
            if (GetTotalInstalledUpgradeCount() >= UpgradeSlotCount) return false;
            _programmaticScannerUpgrades.Add(upgradeTechType);
            RecalculateUpgradeSpeed();
            return true;
        }

        public List<string> GetInstalledUpgradeNames()
        {
            var list = new List<string>(UpgradeSlotCount);
            if (UpgradeContainer != null)
            {
                foreach (TechType tt in UpgradeContainer.GetItemTypes())
                {
                    int cnt = UpgradeContainer.GetCount(tt);
                    for (int i = 0; i < cnt && list.Count < UpgradeSlotCount; i++)
                    {
                        list.Add(tt.ToString());
                    }
                }
            }
            for (int i = 0; i < _programmaticScannerUpgrades.Count && list.Count < UpgradeSlotCount; i++)
            {
                list.Add(_programmaticScannerUpgrades[i].ToString());
            }
            return list;
        }

        public void RestoreScannerState(IEnumerable<TechType> upgrades, TechType selectedTarget, bool scanningActive)
        {
            if (!_initialized) Initialize();
            _programmaticScannerUpgrades.Clear();

            var containerCounts = new Dictionary<TechType, int>();
            int existingTotal = 0;
            if (UpgradeContainer != null)
            {
                foreach (TechType tt in UpgradeContainer.GetItemTypes())
                {
                    int cnt = UpgradeContainer.GetCount(tt);
                    if (cnt > 0)
                    {
                        containerCounts[tt] = cnt;
                        existingTotal += cnt;
                    }
                }
            }

            if (upgrades != null)
            {
                foreach (TechType tt in upgrades)
                {
                    if (tt != TechType.MapRoomUpgradeScanSpeed && tt != TechType.MapRoomUpgradeScanRange)
                        continue;
                    if (containerCounts.TryGetValue(tt, out int rem) && rem > 0)
                    {
                        containerCounts[tt] = rem - 1;
                        continue;
                    }
                    if (existingTotal + _programmaticScannerUpgrades.Count < UpgradeSlotCount)
                    {
                        _programmaticScannerUpgrades.Add(tt);
                    }
                }
            }

            if (selectedTarget != TechType.None)
            {
                SelectedScanTarget = selectedTarget;
                _userSelectedExplicitTarget = true;
                AutoBiomeSmartLock = false;
            }
            IsScanningActive = scanningActive;
            RecalculateUpgradeSpeed();
            if (HasSubPower)
            {
                RefreshAvailableTechTypes(computeCounts: true);
                RefreshMobileScanContacts();
            }
        }

        public void OpenScannerUpgradesUI()
        {
            CloseScannerControlUI();
            if (Player.main == null || Inventory.main == null || UpgradeContainer == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, UpgradeContainer, transform);
        }

        private static string GetFriendlyTechName(TechType tt)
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
            return $"TableMounted={IsVanillaScannerTableMounted}, MiniWorldActive={IsMiniWorldActive}, Scanning={IsScanningActive}, Range={ScanRadiusMeters:F0}m, Target={SelectedScanTarget}, TypesInRange={AvailableTargetTypeCount}, Contacts={LastScanContactCount}, Blips={ActiveBlipCount}, Scans={TotalScansExecuted}";
        }

        private void OnDestroy()
        {
            CloseScannerControlUI();
            if (_fallbackBlipMat != null) Destroy(_fallbackBlipMat);
            if (_darkScreenGlassMat != null) Destroy(_darkScreenGlassMat);
            if (_topoMat != null) Destroy(_topoMat);
            if (_topoWireMat != null) Destroy(_topoWireMat);
            if (_ringMat != null) Destroy(_ringMat);
            if (_blipDiamondMat != null) Destroy(_blipDiamondMat);
            if (_blipLargeVeinGoldMat != null) Destroy(_blipLargeVeinGoldMat);
            if (_blipStemMat != null) Destroy(_blipStemMat);
            if (_slotActiveGlowMat != null) Destroy(_slotActiveGlowMat);
            if (_slotIdleGlowMat != null) Destroy(_slotIdleGlowMat);
            if (_topoMesh != null) Destroy(_topoMesh);
            if (_topoWireMesh != null) Destroy(_topoWireMesh);
        }
    }
}
