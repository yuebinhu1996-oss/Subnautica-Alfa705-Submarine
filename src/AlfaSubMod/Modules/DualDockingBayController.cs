using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// [B2-08 + A2-06] 双载具专用对接舱控制器：
    /// - 腹部中后段独立海蛾号磁吸耐压对接舱（Ventral Seamoth Magnetic Cradle, Z=-6.50m, Y=-4.15m）
    /// - 深渊耐压壳体庇护（Docked Crush-Depth Immunity：锁紧期间禁用海蛾号 CrushDamage，出舱恢复）
    /// - 核电网自动快充（25 E/s，切伦科夫余热联产模块激活时 60 E/s）与自动维修
    /// - 下层走廊旁 (1.35f, -1.05f, -6.50f) WorldSpace uGUI 小屏 + Interact_SeamothBayLaunch 一键登机平稳脱钩释放
    /// - 与尾部球形海虾舱（PrawnSphericalBayController）协同同步 DockedPrawn 引用
    /// </summary>
    public class DualDockingBayController : MonoBehaviour
    {
        public enum SeamothBayState
        {
            IdleEmpty,
            MagneticCapturing,
            DockedShielded,
            ReleasingSeamoth
        }

        public const float SeamothCaptureRadius = 5.2f;
        public const float SeamothCaptureDurationSeconds = 1.5f;
        public const float UndockClearanceMeters = 5.5f;
        public const float UndockCooldownSeconds = 5.0f;
        public const float BaseRechargeRatePerSecond = 25f;
        public const float CogenRechargeRatePerSecond = 60f;
        public const float BaseRepairRatePerSecond = 18f;
        public const float CogenRepairRatePerSecond = 43.2f;

        public static readonly Vector3 VentralApproachLocal = new Vector3(0f, -4.55f, -6.50f);
        public static readonly Vector3 VentralCradleLockedLocal = new Vector3(0f, -4.15f, -6.50f);
        public static readonly Vector3 InteriorSafeCorridorSpawnLocal = new Vector3(0f, -1.05f, -5.50f);
        public static readonly Vector3 LaunchTerminalLocal = new Vector3(1.35f, -1.05f, -6.50f);

        [Header("Seamoth Dedicated Bay")]
        public Transform seamothDockPoint;
        public Collider seamothTriggerZone;

        [Header("Prawn Suit Dedicated Bay")]
        public Transform prawnDockPoint;
        public Collider prawnTriggerZone;

        public Vehicle DockedSeamoth { get; private set; }
        public Vehicle DockedPrawn { get; private set; }

        public SeamothBayState State { get; private set; } = SeamothBayState.IdleEmpty;
        public bool HasDockedSeamoth => DockedSeamoth != null;
        public bool IsCrushShieldingActive => _disabledCrushComponents.Count > 0 || (DockedSeamoth != null && State == SeamothBayState.DockedShielded);
        public float TotalEnergyTransferredToSeamoth { get; private set; }
        public float TotalHealthRepairedOnSeamoth { get; private set; }
        public int SeamothDockedCountTotal { get; private set; }
        public int SeamothUndockedCountTotal { get; private set; }

        private AlfaSubController _subController;
        private AlfaInteriorController _interiorController;
        private NuclearPowerGridSystem _powerGrid;
        private UpgradeConsoleSystem _upgradeConsole;
        private PrawnSphericalBayController _prawnBay;

        private Transform _seamothApproachPoint;
        private SeaMoth _capturingSeamoth;
        private SeaMoth _lastUndockedSeamoth;
        private Vector3 _captureStartLocalPos;
        private Quaternion _captureStartLocalRot = Quaternion.identity;
        private float _captureTimer;
        private float _approachScanTimer;
        private float _undockCooldownTimer;
        private float _hudRefreshTimer;
        private bool _initialized;
        private bool _lastSyncedLangZh;
        private bool _hasSyncedHudOnce;

        private readonly List<CrushDamage> _disabledCrushComponents = new List<CrushDamage>(2);
        private readonly RaycastHit[] _seabedCheckHits = new RaycastHit[16];
        private Material _cradleTitaniumMat;
        private Material _cradleDarkMat;
        private Material _cradleCyanGlowMat;
        private Renderer[] _cradleClampPadRenderers;

        // WorldSpace uGUI Launch Terminal widgets at (1.35f, -1.05f, -6.50f)
        private Collider _launchTerminalCollider;
        private TextMeshProUGUI _uiHeaderTitle;
        private Image _uiStatePillBg;
        private TextMeshProUGUI _uiStatePillText;
        private Image _uiSeamothIcon;
        private Image _uiIconRing;
        private TextMeshProUGUI _uiHullLabel;
        private Image _uiHullBarFill;
        private TextMeshProUGUI _uiPowerLabel;
        private Image _uiPowerBarFill;
        private TextMeshProUGUI _uiShieldBadgeText;
        private TextMeshProUGUI _uiFooterPromptText;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _subController = GetComponent<AlfaSubController>();
            _interiorController = GetComponent<AlfaInteriorController>();
            _powerGrid = GetComponent<NuclearPowerGridSystem>() ?? GetComponentInChildren<NuclearPowerGridSystem>(true);
            _upgradeConsole = GetComponent<UpgradeConsoleSystem>() ?? GetComponentInChildren<UpgradeConsoleSystem>(true);
            _prawnBay = GetComponent<PrawnSphericalBayController>() ?? GetComponentInChildren<PrawnSphericalBayController>(true);

            EnsureSeamothBayAnchorsAndTrigger();
            BuildVentralMagneticCradleVisual();
            BuildInteriorLaunchTerminalAndUgui();
            SyncSiblingPrawnReferences();
            RefreshLaunchTerminalHud(force: true);
        }

        private void EnsureSeamothBayAnchorsAndTrigger()
        {
            if (seamothDockPoint == null)
            {
                Transform existingDock = transform.Find("Pivot_Seamoth_VentralDockPoint");
                GameObject dockGo = existingDock != null ? existingDock.gameObject : new GameObject("Pivot_Seamoth_VentralDockPoint");
                dockGo.transform.SetParent(transform, false);
                seamothDockPoint = dockGo.transform;
            }
            seamothDockPoint.localPosition = VentralCradleLockedLocal;
            seamothDockPoint.localRotation = Quaternion.identity;

            Transform existingApproach = transform.Find("Pivot_Seamoth_VentralApproach");
            GameObject appGo = existingApproach != null ? existingApproach.gameObject : new GameObject("Pivot_Seamoth_VentralApproach");
            appGo.transform.SetParent(transform, false);
            appGo.transform.localPosition = VentralApproachLocal;
            appGo.transform.localRotation = Quaternion.identity;
            _seamothApproachPoint = appGo.transform;

            if (seamothTriggerZone == null)
            {
                Transform existingTrig = transform.Find("Trigger_Seamoth_VentralCaptureZone");
                GameObject trigGo = existingTrig != null ? existingTrig.gameObject : new GameObject("Trigger_Seamoth_VentralCaptureZone");
                trigGo.transform.SetParent(transform, false);
                trigGo.transform.localPosition = VentralApproachLocal;
                trigGo.transform.localRotation = Quaternion.identity;
                trigGo.layer = 2; // Ignore Raycast so trigger sphere never intercepts crosshair raycasts
                SphereCollider sc = trigGo.GetComponent<SphereCollider>() ?? trigGo.AddComponent<SphereCollider>();
                sc.isTrigger = true;
                sc.radius = SeamothCaptureRadius;
                seamothTriggerZone = sc;
            }
        }

        private void BuildVentralMagneticCradleVisual()
        {
            if (transform.Find("Alfa_HoloSeamothCradle_Root") != null) return;

            var root = new GameObject("Alfa_HoloSeamothCradle_Root");
            root.transform.SetParent(transform, false);
            root.transform.localPosition = new Vector3(0f, -3.76f, -6.50f);
            root.transform.localRotation = Quaternion.identity;

            _cradleTitaniumMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                transform, new Color(0.62f, 0.68f, 0.74f), transparent: false);
            _cradleDarkMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                transform, new Color(0.16f, 0.20f, 0.25f), transparent: false);
            _cradleCyanGlowMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                transform, new Color(0.12f, 0.86f, 0.98f), transparent: false,
                glowColor: new Color(0.14f, 0.90f, 1.0f), glowStrength: 1.45f);

            CreateVisualPart(root.transform, "HoloCradle_SpineBeam", PrimitiveType.Cube,
                new Vector3(0f, 0.08f, 0f), Vector3.zero, new Vector3(0.56f, 0.14f, 2.50f), _cradleDarkMat);
            CreateVisualPart(root.transform, "HoloCradle_PortSaddle", PrimitiveType.Cube,
                new Vector3(-0.92f, -0.10f, 0f), new Vector3(0f, 0f, 24f), new Vector3(0.22f, 0.12f, 2.20f), _cradleTitaniumMat);
            CreateVisualPart(root.transform, "HoloCradle_StbdSaddle", PrimitiveType.Cube,
                new Vector3(+0.92f, -0.10f, 0f), new Vector3(0f, 0f, -24f), new Vector3(0.22f, 0.12f, 2.20f), _cradleTitaniumMat);

            _cradleClampPadRenderers = new Renderer[2];
            _cradleClampPadRenderers[0] = CreateVisualPart(root.transform, "HoloCradle_MagRail_Port", PrimitiveType.Cube,
                new Vector3(-0.84f, -0.17f, 0f), new Vector3(0f, 0f, 24f), new Vector3(0.08f, 0.04f, 1.96f), _cradleCyanGlowMat);
            _cradleClampPadRenderers[1] = CreateVisualPart(root.transform, "HoloCradle_MagRail_Stbd", PrimitiveType.Cube,
                new Vector3(+0.84f, -0.17f, 0f), new Vector3(0f, 0f, -24f), new Vector3(0.08f, 0.04f, 1.96f), _cradleCyanGlowMat);

            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(root, transform);
        }

        private static Renderer CreateVisualPart(
            Transform parent,
            string name,
            PrimitiveType type,
            Vector3 localPos,
            Vector3 localEuler,
            Vector3 localScale,
            Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localEulerAngles = localEuler;
            go.transform.localScale = localScale;
            var col = go.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            return r;
        }

        private void BuildInteriorLaunchTerminalAndUgui()
        {
            // 1. LayerID.Useable interactable target at (1.35f, -1.05f, -6.50f) facing center aisle (-X)
            Transform existingInteract = transform.Find("Interact_SeamothBayLaunch");
            GameObject interactGo = existingInteract != null ? existingInteract.gameObject : new GameObject("Interact_SeamothBayLaunch");
            interactGo.transform.SetParent(transform, false);
            interactGo.transform.localPosition = LaunchTerminalLocal;
            interactGo.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);

            BoxCollider col = interactGo.GetComponent<BoxCollider>() ?? interactGo.AddComponent<BoxCollider>();
            col.size = new Vector3(0.56f, 0.42f, 0.14f);
            NuclearPowerGridSystem.ConfigureInteractableCollider(interactGo, col);
            _launchTerminalCollider = col;

            var handTarget = interactGo.GetComponent<AlfaActionHandTarget>() ?? interactGo.AddComponent<AlfaActionHandTarget>();
            handTarget.iconType = HandReticle.IconType.Interact;
            handTarget.dynamicHoverText = () =>
            {
                if (DockedSeamoth != null && State == SeamothBayState.DockedShielded)
                {
                    return AlfaLoc.Pick("Board & Launch Docked Seamoth", "登机并释放海蛾号");
                }
                if (_capturingSeamoth != null || State == SeamothBayState.MagneticCapturing)
                {
                    return AlfaLoc.Pick("Ventral Seamoth Cradle: Magnetic Locking...", "腹部海蛾号泊位：正在磁吸锁紧...");
                }
                return AlfaLoc.Pick("Ventral Seamoth Magnetic Bay (Empty)", "腹部海蛾号耐压对接舱（空置）");
            };
            handTarget.dynamicSubscript = () =>
            {
                if (DockedSeamoth != null)
                {
                    GetSeamothTelemetry01(DockedSeamoth, out float hp01, out float pwr01);
                    return AlfaLoc.Pick(
                        $"HP {Mathf.RoundToInt(hp01 * 100f)}%  •  Power {Mathf.RoundToInt(pwr01 * 100f)}%  •  Crush-Depth Shielding Active",
                        $"耐久 {Mathf.RoundToInt(hp01 * 100f)}%  •  电量 {Mathf.RoundToInt(pwr01 * 100f)}%  •  深渊耐压庇护已激活");
                }
                return AlfaLoc.Pick(
                    "Pilot Seamoth within 5.2m beneath mid-aft keel to auto-dock",
                    "驾驶海蛾号靠近艇腹中后段 5.2 米内自动磁吸停靠");
            };
            handTarget.onClickAction = OnLaunchTerminalClicked;

            // 2. Compact Alterra WorldSpace uGUI Console Screen (520x360px -> 0.52m x 0.36m)
            if (transform.Find("Alfa_SeamothBayWallHUD") != null) return;

            var mountGo = new GameObject("Alfa_SeamothBayWallHUD");
            mountGo.transform.SetParent(transform, false);
            mountGo.transform.localPosition = LaunchTerminalLocal;
            mountGo.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);

            var canvasGo = new GameObject("SeamothBay_WorldSpaceCanvas");
            canvasGo.transform.SetParent(mountGo.transform, false);
            canvasGo.transform.localPosition = new Vector3(0f, 0f, +0.012f);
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

            RectTransform canvasRt = canvasGo.GetComponent<RectTransform>();
            canvasRt.sizeDelta = new Vector2(520f, 360f);

            Image frameFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                canvasRt, "AlterraScreenFrame",
                new Color(0.018f, 0.090f, 0.145f, 0.98f), AlfaVanillaUiTheme.RimCyan,
                out _, raycastTarget: false);
            RectTransform frameRt = frameFill.rectTransform;
            frameRt.offsetMin = new Vector2(6f, 6f);
            frameRt.offsetMax = new Vector2(-6f, -6f);

            // Header bar
            Image hdrFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                frameRt, "HeaderBar",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform hdrRt = hdrFill.rectTransform;
            hdrRt.anchorMin = new Vector2(0f, 1f);
            hdrRt.anchorMax = new Vector2(1f, 1f);
            hdrRt.pivot = new Vector2(0.5f, 1f);
            hdrRt.anchoredPosition = new Vector2(0f, -8f);
            hdrRt.sizeDelta = new Vector2(-16f, 52f);

            _uiHeaderTitle = AlfaVanillaUiTheme.CreateTmpText(
                hdrRt, "Title", "VENTRAL SEAMOTH BAY",
                16.5f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            _uiHeaderTitle.rectTransform.offsetMin = new Vector2(14f, 0f);
            _uiHeaderTitle.rectTransform.offsetMax = new Vector2(-138f, 0f);

            var pillGo = new GameObject("StatePill");
            pillGo.transform.SetParent(hdrRt, false);
            RectTransform pillRt = pillGo.AddComponent<RectTransform>();
            pillRt.anchorMin = new Vector2(1f, 0.5f);
            pillRt.anchorMax = new Vector2(1f, 0.5f);
            pillRt.pivot = new Vector2(1f, 0.5f);
            pillRt.anchoredPosition = new Vector2(-10f, 0f);
            pillRt.sizeDelta = new Vector2(120f, 34f);
            _uiStatePillBg = pillGo.AddComponent<Image>();
            _uiStatePillBg.sprite = AlfaVanillaUiTheme.GetPillSprite();
            _uiStatePillBg.type = Image.Type.Sliced;
            _uiStatePillBg.color = AlfaVanillaUiTheme.CardIdleFill;
            _uiStatePillBg.raycastTarget = false;

            _uiStatePillText = AlfaVanillaUiTheme.CreateTmpText(
                pillRt, "PillLabel", "STANDBY",
                14f, AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);

            // Left Seamoth Icon Emblem
            var iconRoot = new GameObject("SeamothEmblem");
            iconRoot.transform.SetParent(frameRt, false);
            RectTransform iconRootRt = iconRoot.AddComponent<RectTransform>();
            iconRootRt.anchorMin = new Vector2(0f, 0.5f);
            iconRootRt.anchorMax = new Vector2(0f, 0.5f);
            iconRootRt.pivot = new Vector2(0f, 0.5f);
            iconRootRt.anchoredPosition = new Vector2(18f, -4f);
            iconRootRt.sizeDelta = new Vector2(142f, 142f);

            var ringGo = new GameObject("Ring");
            ringGo.transform.SetParent(iconRootRt, false);
            RectTransform ringRt = ringGo.AddComponent<RectTransform>();
            ringRt.anchorMin = Vector2.zero;
            ringRt.anchorMax = Vector2.one;
            ringRt.offsetMin = Vector2.zero;
            ringRt.offsetMax = Vector2.zero;
            _uiIconRing = ringGo.AddComponent<Image>();
            _uiIconRing.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _uiIconRing.color = AlfaVanillaUiTheme.RimDim;
            _uiIconRing.preserveAspect = true;
            _uiIconRing.raycastTarget = false;

            var mothGo = new GameObject("SeamothSprite");
            mothGo.transform.SetParent(iconRootRt, false);
            RectTransform mothRt = mothGo.AddComponent<RectTransform>();
            mothRt.anchorMin = new Vector2(0.5f, 0.5f);
            mothRt.anchorMax = new Vector2(0.5f, 0.5f);
            mothRt.sizeDelta = new Vector2(96f, 96f);
            _uiSeamothIcon = mothGo.AddComponent<Image>();
            _uiSeamothIcon.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.Seamoth);
            _uiSeamothIcon.preserveAspect = true;
            _uiSeamothIcon.raycastTarget = false;

            // Right telemetry bars (Hull + Power + Crush Shielding pill)
            BuildHorizontalBarRow(frameRt, "HullRow", new Vector2(176f, 38f), out _uiHullLabel, out _uiHullBarFill);
            BuildHorizontalBarRow(frameRt, "PowerRow", new Vector2(176f, -18f), out _uiPowerLabel, out _uiPowerBarFill);

            _uiShieldBadgeText = AlfaVanillaUiTheme.CreateTmpText(
                frameRt, "ShieldBadge", "CRUSH SHIELD STANDBY",
                14.5f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.MidlineLeft, FontStyles.Bold, raycastTarget: false);
            _uiShieldBadgeText.rectTransform.anchorMin = new Vector2(0f, 0.5f);
            _uiShieldBadgeText.rectTransform.anchorMax = new Vector2(1f, 0.5f);
            _uiShieldBadgeText.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            _uiShieldBadgeText.rectTransform.offsetMin = new Vector2(176f, -86f);
            _uiShieldBadgeText.rectTransform.offsetMax = new Vector2(-16f, -52f);

            // Footer bar
            Image ftrFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                frameRt, "FooterBar",
                AlfaVanillaUiTheme.HeaderBarFill, AlfaVanillaUiTheme.RimDim,
                out _, raycastTarget: false);
            RectTransform ftrRt = ftrFill.rectTransform;
            ftrRt.anchorMin = new Vector2(0f, 0f);
            ftrRt.anchorMax = new Vector2(1f, 0f);
            ftrRt.pivot = new Vector2(0.5f, 0f);
            ftrRt.anchoredPosition = new Vector2(0f, 8f);
            ftrRt.sizeDelta = new Vector2(-16f, 44f);

            _uiFooterPromptText = AlfaVanillaUiTheme.CreateTmpText(
                ftrRt, "FooterPrompt", "CLICK TO BOARD & LAUNCH SEAMOTH",
                15f, AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
        }

        private static void BuildHorizontalBarRow(
            RectTransform parent,
            string name,
            Vector2 leftOffset,
            out TextMeshProUGUI labelOut,
            out Image fillOut)
        {
            var holder = new GameObject(name);
            holder.transform.SetParent(parent, false);
            RectTransform rt = holder.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.offsetMin = new Vector2(leftOffset.x, leftOffset.y - 22f);
            rt.offsetMax = new Vector2(-16f, leftOffset.y + 22f);

            labelOut = AlfaVanillaUiTheme.CreateTmpText(
                rt, "Label", "HULL  --%",
                14.5f, AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.BottomLeft, FontStyles.Bold, raycastTarget: false);
            labelOut.rectTransform.anchorMin = new Vector2(0f, 0.48f);
            labelOut.rectTransform.anchorMax = new Vector2(1f, 1f);
            labelOut.rectTransform.offsetMin = Vector2.zero;
            labelOut.rectTransform.offsetMax = Vector2.zero;

            var trackGo = new GameObject("Track");
            trackGo.transform.SetParent(rt, false);
            RectTransform trackRt = trackGo.AddComponent<RectTransform>();
            trackRt.anchorMin = new Vector2(0f, 0f);
            trackRt.anchorMax = new Vector2(1f, 0.42f);
            trackRt.offsetMin = Vector2.zero;
            trackRt.offsetMax = Vector2.zero;
            Image trackImg = trackGo.AddComponent<Image>();
            trackImg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            trackImg.type = Image.Type.Sliced;
            trackImg.color = new Color(0.015f, 0.075f, 0.120f, 0.95f);
            trackImg.raycastTarget = false;

            var fillGo = new GameObject("Fill");
            fillGo.transform.SetParent(trackRt, false);
            RectTransform fillRt = fillGo.AddComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = new Vector2(2f, 2f);
            fillRt.offsetMax = new Vector2(-2f, -2f);
            fillOut = fillGo.AddComponent<Image>();
            fillOut.sprite = AlfaVanillaUiTheme.GetSceneProgressBarSprite();
            fillOut.type = Image.Type.Filled;
            fillOut.fillMethod = Image.FillMethod.Horizontal;
            fillOut.fillOrigin = (int)Image.OriginHorizontal.Left;
            fillOut.fillAmount = 0f;
            fillOut.color = AlfaVanillaUiTheme.AccentEmerald;
            fillOut.raycastTarget = false;
        }

        private void OnLaunchTerminalClicked()
        {
            if (DockedSeamoth != null && State == SeamothBayState.DockedShielded)
            {
                AlfaSoundscapeHarvester.PlayUiClick(transform.TransformPoint(LaunchTerminalLocal));
                UndockSeamoth(boardPlayer: true);
            }
            else
            {
                AlfaSoundscapeHarvester.PlayUiClick(transform.TransformPoint(LaunchTerminalLocal));
                AlfaSoundscapeHarvester.PostCustomSubtitle(
                    AlfaLoc.Pick("Ventral Seamoth Bay: No Seamoth currently docked.", "腹部海蛾号对接舱：当前未停靠海蛾号。"),
                    1.5f);
            }
        }

        private void Update()
        {
            if (!_initialized) Initialize();

            SyncSiblingPrawnReferences();

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            if (_undockCooldownTimer > 0f)
            {
                _undockCooldownTimer -= dt;
            }

            if (State == SeamothBayState.IdleEmpty && DockedSeamoth == null && _capturingSeamoth == null && _undockCooldownTimer <= 0f)
            {
                _approachScanTimer += dt;
                if (_approachScanTimer >= 0.12f)
                {
                    _approachScanTimer = 0f;
                    DetectApproachingPilotedSeamoth();
                }
            }
            else if (State == SeamothBayState.MagneticCapturing)
            {
                UpdateMagneticCaptureTransition(dt);
            }
            else if (State == SeamothBayState.DockedShielded && DockedSeamoth != null)
            {
                MaintainDockedSeamoth(dt);
            }

            _hudRefreshTimer += dt;
            bool curZh = AlfaLoc.IsChineseLanguage();
            if (!_hasSyncedHudOnce || curZh != _lastSyncedLangZh || _hudRefreshTimer >= 0.25f)
            {
                _hudRefreshTimer = 0f;
                RefreshLaunchTerminalHud(force: false);
            }
        }

        private void LateUpdate()
        {
            if (State == SeamothBayState.DockedShielded && DockedSeamoth != null)
            {
                LockSeamothToCradlePose(DockedSeamoth);
                EnforceCrushDamageImmunity(DockedSeamoth);
            }
        }

        private void SyncSiblingPrawnReferences()
        {
            if (_prawnBay == null)
            {
                _prawnBay = GetComponent<PrawnSphericalBayController>();
            }
            if (_prawnBay != null)
            {
                if (prawnDockPoint == null && _prawnBay.prawnDockCenter != null)
                {
                    prawnDockPoint = _prawnBay.prawnDockCenter;
                }
                DockedPrawn = _prawnBay.DockedPrawn;
            }
        }

        private void DetectApproachingPilotedSeamoth()
        {
            Player player = Player.main;
            if (player == null) return;

            SeaMoth pilotedMoth = player.GetVehicle() as SeaMoth;
            if (pilotedMoth == null) return;
            if (pilotedMoth == DockedSeamoth || pilotedMoth == _capturingSeamoth) return;
            if (pilotedMoth == _lastUndockedSeamoth && _undockCooldownTimer > 0f) return;

            Vector3 approachWorld = _seamothApproachPoint != null
                ? _seamothApproachPoint.position
                : transform.TransformPoint(VentralApproachLocal);

            if (Vector3.Distance(pilotedMoth.transform.position, approachWorld) <= SeamothCaptureRadius)
            {
                DockSeamoth(pilotedMoth);
            }
        }

        /// <summary>
        /// Initiates smooth 1.5s electromagnetic capture of a SeaMoth into the ventral pressure-shielded cradle.
        /// Safely sets ContinuousSpeculative + isKinematic, ignores hull collisions, transfers any seated player
        /// into the lower-deck safe corridor on the exact same frame, disables CrushDamage, and broadcasts Alfa_Sub_SeamothDocked.
        /// </summary>
        public bool DockSeamoth(SeaMoth seamoth)
        {
            if (!_initialized) Initialize();
            if (seamoth == null || DockedSeamoth != null || _capturingSeamoth != null) return false;

            _undockCooldownTimer = 0f;
            _capturingSeamoth = seamoth;

            // 1. If Player is piloting this SeaMoth, cleanly end pilot mode & enter dry submarine corridor on the SAME frame!
            Player player = Player.main;
            if (player != null && player.GetVehicle() == seamoth)
            {
                try
                {
                    seamoth.OnPilotModeEnd();
                    player.ToNormalMode(false);
                    player.transform.SetParent(null, true);
                }
                catch { }

                if (_interiorController == null) _interiorController = GetComponent<AlfaInteriorController>();
                if (_interiorController != null)
                {
                    _interiorController.EnterSubmarine(player, InteriorSafeCorridorSpawnLocal);
                }
                else
                {
                    player.SetPosition(transform.TransformPoint(InteriorSafeCorridorSpawnLocal));
                    player.SetPrecursorOutOfWater(true);
                    player.SetMotorMode(Player.MotorMode.Walk);
                    AlfaInteriorController.ApplyCameraDryState(true);
                }

                if (player.rigidBody != null && !player.rigidBody.isKinematic)
                {
                    player.rigidBody.velocity = Vector3.zero;
                    player.rigidBody.angularVelocity = Vector3.zero;
                }
            }

            // 2. Ignore collisions with submarine hull & set Rigidbody ContinuousSpeculative + isKinematic safely
            SetVehicleSubmarineCollisionIgnored(seamoth, true);
            MakeVehicleRigidbodyKinematicSafe(seamoth.GetComponent<Rigidbody>());

            // 3. Activate Docked Crush-Depth Immunity immediately upon capture [B2-08]
            ActivateCrushDamageImmunity(seamoth);
            SetVehicleDockedFlagSafe(seamoth, true);

            // 4. Record local start pose for smooth 1.5s magnetic pull-in
            _captureStartLocalPos = transform.InverseTransformPoint(seamoth.transform.position);
            _captureStartLocalRot = Quaternion.Inverse(transform.rotation) * seamoth.transform.rotation;
            _captureTimer = 0f;
            State = SeamothBayState.MagneticCapturing;

            AlfaSoundscapeHarvester.PlayBulkheadDoorSound(seamoth.transform.position);
            RefreshLaunchTerminalHud(force: true);
            return true;
        }

        private void UpdateMagneticCaptureTransition(float dt)
        {
            if (_capturingSeamoth == null)
            {
                State = SeamothBayState.IdleEmpty;
                RefreshLaunchTerminalHud(force: true);
                return;
            }

            _captureTimer += dt;
            float t = Mathf.Clamp01(_captureTimer / SeamothCaptureDurationSeconds);
            float smooth = t * t * (3f - 2f * t);

            Vector3 targetLocalPos = seamothDockPoint != null ? seamothDockPoint.localPosition : VentralCradleLockedLocal;
            Quaternion targetLocalRot = seamothDockPoint != null ? seamothDockPoint.localRotation : Quaternion.identity;

            Vector3 curLocalPos = Vector3.Lerp(_captureStartLocalPos, targetLocalPos, smooth);
            Quaternion curLocalRot = Quaternion.Slerp(_captureStartLocalRot, targetLocalRot, smooth);

            if (_capturingSeamoth.transform.parent != null)
            {
                _capturingSeamoth.transform.SetParent(null, true);
            }
            _capturingSeamoth.transform.position = transform.TransformPoint(curLocalPos);
            _capturingSeamoth.transform.rotation = transform.rotation * curLocalRot;
            MakeVehicleRigidbodyKinematicSafe(_capturingSeamoth.GetComponent<Rigidbody>());
            EnforceCrushDamageImmunity(_capturingSeamoth);

            if (t >= 1f)
            {
                DockedSeamoth = _capturingSeamoth;
                _capturingSeamoth = null;
                State = SeamothBayState.DockedShielded;
                SeamothDockedCountTotal++;
                LockSeamothToCradlePose(DockedSeamoth);

                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(seamothDockPoint != null ? seamothDockPoint.position : transform.position);
                AlfaSoundscapeHarvester.PostCustomSubtitle("Alfa_Sub_SeamothDocked", 2.0f);
                RefreshLaunchTerminalHud(force: true);
            }
        }

        private void MaintainDockedSeamoth(float dt)
        {
            if (DockedSeamoth == null)
            {
                _disabledCrushComponents.Clear();
                State = SeamothBayState.IdleEmpty;
                RefreshLaunchTerminalHud(force: true);
                return;
            }

            LockSeamothToCradlePose(DockedSeamoth);
            EnforceCrushDamageImmunity(DockedSeamoth);

            bool hasCogen = HasCherenkovCogenInstalled();
            float chargeRate = hasCogen ? CogenRechargeRatePerSecond : BaseRechargeRatePerSecond;
            float repairRate = hasCogen ? CogenRepairRatePerSecond : BaseRepairRatePerSecond;

            if (_powerGrid == null) _powerGrid = GetComponent<NuclearPowerGridSystem>();

            // 1. Auto-Recharge Seamoth energy cell from NuclearPowerGridSystem (25 E/s, or 60 E/s with CherenkovCogen)
            if (DockedSeamoth.energyInterface != null)
            {
                DockedSeamoth.energyInterface.GetValues(out float curE, out float maxE);
                float deficit = Mathf.Max(0f, maxE - curE);
                if (deficit > 0.05f)
                {
                    float want = Mathf.Min(deficit, chargeRate * dt);
                    float supplied = _powerGrid != null ? _powerGrid.ConsumeEnergy(want) : want;
                    if (supplied > 0f)
                    {
                        DockedSeamoth.energyInterface.AddEnergy(supplied);
                        TotalEnergyTransferredToSeamoth += supplied;
                    }
                }
            }

            // 2. Auto-Repair Seamoth hull while docked
            if (DockedSeamoth.liveMixin != null)
            {
                float missingHp = DockedSeamoth.liveMixin.maxHealth - DockedSeamoth.liveMixin.health;
                if (missingHp > 0.05f)
                {
                    float heal = Mathf.Min(missingHp, repairRate * dt);
                    float powerCost = heal * 0.4f;
                    if (_powerGrid == null || _powerGrid.ConsumeEnergy(powerCost) >= powerCost * 0.5f)
                    {
                        DockedSeamoth.liveMixin.AddHealth(heal);
                        TotalHealthRepairedOnSeamoth += heal;
                    }
                }
            }
        }

        /// <summary>
        /// Smoothly releases the docked SeaMoth downward with seabed height anti-clipping protection,
        /// restores CrushDamage, seats the player directly inside, and re-enables hull collisions only after >= 5.5m clearance.
        /// </summary>
        public bool UndockSeamoth(bool boardPlayer = true)
        {
            if (!_initialized) Initialize();
            if (DockedSeamoth == null) return false;

            Vehicle released = DockedSeamoth;
            SeaMoth releasedMoth = released as SeaMoth;
            DockedSeamoth = null;
            _capturingSeamoth = null;
            _lastUndockedSeamoth = releasedMoth;
            _undockCooldownTimer = UndockCooldownSeconds;
            State = SeamothBayState.ReleasingSeamoth;

            // 1. Compute seabed-safe release point below ventral cradle
            Vector3 safeDropWorld = ComputeSeabedSafeDropWorldPosition(released);
            Quaternion launchRot = seamothDockPoint != null ? seamothDockPoint.rotation : transform.rotation;

            // 2. Clear docked flag & restore CrushDamage component state [B2-08]
            SetVehicleDockedFlagSafe(released, false);
            RestoreCrushDamageAfterUndock(released);

            released.transform.position = safeDropWorld;
            released.transform.rotation = launchRot;

            // 3. Keep hull collisions ignored until >= 5.5m separation guard completes
            SetVehicleSubmarineCollisionIgnored(released, true);
            StartCoroutine(RestoreVehicleCollisionsAfterClearanceRoutine(released, 1.8f, UndockClearanceMeters));

            // 4. Restore live ocean Rigidbody physics with gentle downward release impulse
            Rigidbody rb = released.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.detectCollisions = true;
                rb.isKinematic = false;
                rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
                rb.velocity = -transform.up * 2.6f;
                rb.angularVelocity = Vector3.zero;
            }

            // 5. Seat player cleanly into released SeaMoth if requested
            Player player = Player.main;
            if (boardPlayer && player != null)
            {
                try
                {
                    if (_interiorController == null) _interiorController = GetComponent<AlfaInteriorController>();
                    if (_interiorController != null)
                    {
                        _interiorController.ExitSubmarine(player, safeDropWorld);
                    }
                    else
                    {
                        player.SetPrecursorOutOfWater(false);
                        AlfaInteriorController.ApplyCameraDryState(false);
                        if (player.GetCurrentSub() != null)
                        {
                            player.SetCurrentSub(null, true);
                        }
                        player.SetPosition(safeDropWorld);
                    }

                    released.EnterVehicle(player, true, false);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[DualDockingBay] UndockSeamoth boarding warning: {ex.Message}");
                }
            }

            AlfaSoundscapeHarvester.PlayBulkheadDoorSound(safeDropWorld);
            SeamothUndockedCountTotal++;
            State = SeamothBayState.IdleEmpty;
            RefreshLaunchTerminalHud(force: true);
            return true;
        }

        private Vector3 ComputeSeabedSafeDropWorldPosition(Vehicle releasingVehicle)
        {
            Vector3 defaultDropWorld = transform.TransformPoint(new Vector3(0f, -4.85f, -6.50f));
            Vector3 originWorld = seamothDockPoint != null
                ? seamothDockPoint.position
                : transform.TransformPoint(VentralCradleLockedLocal);

            int hitCount = Physics.RaycastNonAlloc(originWorld, Vector3.down, _seabedCheckHits, 9.0f, ~0, QueryTriggerInteraction.Ignore);
            float highestSeabedY = float.NegativeInfinity;
            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _seabedCheckHits[i].collider;
                if (col == null) continue;
                if (col.transform.IsChildOf(transform)) continue;
                if (releasingVehicle != null && col.transform.IsChildOf(releasingVehicle.transform)) continue;
                if (_lastUndockedSeamoth != null && col.transform.IsChildOf(_lastUndockedSeamoth.transform)) continue;
                if (Player.main != null && col.transform.IsChildOf(Player.main.transform)) continue;
                if (_seabedCheckHits[i].point.y > highestSeabedY)
                {
                    highestSeabedY = _seabedCheckHits[i].point.y;
                }
            }

            if (!float.IsNegativeInfinity(highestSeabedY))
            {
                float safeMinY = highestSeabedY + 1.45f;
                if (defaultDropWorld.y < safeMinY)
                {
                    defaultDropWorld.y = Mathf.Max(safeMinY, defaultDropWorld.y);
                }
            }
            return defaultDropWorld;
        }

        private IEnumerator RestoreVehicleCollisionsAfterClearanceRoutine(Vehicle vehicle, float minDelaySec, float minClearanceMeters)
        {
            yield return new WaitForSeconds(Mathf.Max(1.0f, minDelaySec));

            float elapsed = minDelaySec;
            const float maxTimeout = 8.5f;
            while (vehicle != null &&
                   vehicle != DockedSeamoth &&
                   vehicle != _capturingSeamoth &&
                   elapsed < maxTimeout)
            {
                Vector3 cradleWorld = seamothDockPoint != null
                    ? seamothDockPoint.position
                    : transform.TransformPoint(VentralCradleLockedLocal);
                if (Vector3.Distance(vehicle.transform.position, cradleWorld) >= minClearanceMeters)
                {
                    break;
                }
                yield return new WaitForSeconds(0.20f);
                elapsed += 0.20f;
            }

            if (vehicle != null && vehicle != DockedSeamoth && vehicle != _capturingSeamoth)
            {
                SetVehicleSubmarineCollisionIgnored(vehicle, false);
            }
        }

        private void LockSeamothToCradlePose(Vehicle seamoth)
        {
            if (seamoth == null) return;
            if (seamoth.transform.parent != null)
            {
                seamoth.transform.SetParent(null, true);
            }
            Vector3 worldPos = seamothDockPoint != null
                ? seamothDockPoint.position
                : transform.TransformPoint(VentralCradleLockedLocal);
            Quaternion worldRot = seamothDockPoint != null
                ? seamothDockPoint.rotation
                : transform.rotation;

            seamoth.transform.position = worldPos;
            seamoth.transform.rotation = worldRot;
            MakeVehicleRigidbodyKinematicSafe(seamoth.GetComponent<Rigidbody>());
        }

        private void ActivateCrushDamageImmunity(Vehicle vehicle)
        {
            _disabledCrushComponents.Clear();
            if (vehicle == null) return;

            CrushDamage[] crushes = vehicle.GetComponentsInChildren<CrushDamage>(true);
            for (int i = 0; i < crushes.Length; i++)
            {
                CrushDamage cd = crushes[i];
                if (cd != null && cd.enabled)
                {
                    cd.enabled = false;
                    _disabledCrushComponents.Add(cd);
                }
            }
        }

        private void EnforceCrushDamageImmunity(Vehicle vehicle)
        {
            if (vehicle == null) return;
            if (vehicle.crushDamage != null && vehicle.crushDamage.enabled)
            {
                if (!_disabledCrushComponents.Contains(vehicle.crushDamage))
                {
                    _disabledCrushComponents.Add(vehicle.crushDamage);
                }
                vehicle.crushDamage.enabled = false;
            }
            for (int i = 0; i < _disabledCrushComponents.Count; i++)
            {
                CrushDamage cd = _disabledCrushComponents[i];
                if (cd != null && cd.enabled)
                {
                    cd.enabled = false;
                }
            }
        }

        private void RestoreCrushDamageAfterUndock(Vehicle vehicle)
        {
            for (int i = 0; i < _disabledCrushComponents.Count; i++)
            {
                CrushDamage cd = _disabledCrushComponents[i];
                if (cd != null)
                {
                    cd.enabled = true;
                    try { cd.UpdateDepthClassification(); } catch { }
                }
            }
            _disabledCrushComponents.Clear();

            if (vehicle != null && vehicle.crushDamage != null && !vehicle.crushDamage.enabled)
            {
                vehicle.crushDamage.enabled = true;
                try { vehicle.crushDamage.UpdateDepthClassification(); } catch { }
            }
        }

        private bool HasCherenkovCogenInstalled()
        {
            TechType cogenTt = AlfaCustomModulesCraftable.CherenkovCogenTechType;
            if (cogenTt == TechType.None) return false;
            if (_upgradeConsole == null) _upgradeConsole = GetComponent<UpgradeConsoleSystem>();
            if (_upgradeConsole == null) return false;
            if (_upgradeConsole.HasModule(cogenTt)) return true;
            return _upgradeConsole.UpgradeContainer != null && _upgradeConsole.UpgradeContainer.GetCount(cogenTt) > 0;
        }

        private static void MakeVehicleRigidbodyKinematicSafe(Rigidbody rb)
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

        private void SetVehicleDockedFlagSafe(Vehicle vehicle, bool isDocked)
        {
            if (vehicle == null) return;
            try
            {
                if (isDocked)
                {
                    vehicle.transform.SetParent(transform, true);
                    vehicle.docked = true;
                    vehicle.transform.SetParent(null, true);
                }
                else
                {
                    vehicle.docked = false;
                    if (vehicle.transform.parent != null)
                    {
                        vehicle.transform.SetParent(null, true);
                    }
                }
            }
            catch { }
        }

        private void SetVehicleSubmarineCollisionIgnored(Vehicle vehicle, bool ignore)
        {
            if (vehicle == null) return;
            Collider[] subCols = GetComponentsInChildren<Collider>(true);
            Collider[] vehCols = vehicle.GetComponentsInChildren<Collider>(true);
            Transform playerTf = Player.main != null ? Player.main.transform : null;

            for (int i = 0; i < subCols.Length; i++)
            {
                Collider sc = subCols[i];
                if (sc == null || sc.gameObject.layer == LayerID.Useable) continue;
                for (int j = 0; j < vehCols.Length; j++)
                {
                    Collider vc = vehCols[j];
                    if (vc == null) continue;
                    if (playerTf != null && vc.transform.IsChildOf(playerTf)) continue;
                    Physics.IgnoreCollision(sc, vc, ignore);
                }
            }
        }

        private static void GetSeamothTelemetry01(Vehicle v, out float hp01, out float pwr01)
        {
            hp01 = 0f;
            pwr01 = 0f;
            if (v == null) return;
            hp01 = (v.liveMixin != null && v.liveMixin.maxHealth > 0.1f)
                ? Mathf.Clamp01(v.liveMixin.health / v.liveMixin.maxHealth)
                : 1f;
            if (v.energyInterface != null)
            {
                v.energyInterface.GetValues(out float curE, out float maxE);
                pwr01 = maxE > 0.1f ? Mathf.Clamp01(curE / maxE) : 0f;
            }
        }

        private void RefreshLaunchTerminalHud(bool force)
        {
            _lastSyncedLangZh = AlfaLoc.IsChineseLanguage();
            _hasSyncedHudOnce = true;

            bool docked = DockedSeamoth != null && State == SeamothBayState.DockedShielded;
            bool capturing = _capturingSeamoth != null || State == SeamothBayState.MagneticCapturing;
            bool cogen = HasCherenkovCogenInstalled();

            if (_uiHeaderTitle != null)
            {
                _uiHeaderTitle.text = AlfaLoc.Pick("VENTRAL SEAMOTH BAY", "腹部海蛾号耐压对接舱");
            }

            if (_uiStatePillBg != null)
            {
                _uiStatePillBg.color = docked
                    ? new Color(0.06f, 0.36f, 0.28f, 0.94f)
                    : (capturing ? new Color(0.32f, 0.22f, 0.05f, 0.94f) : AlfaVanillaUiTheme.CardIdleFill);
            }
            if (_uiStatePillText != null)
            {
                _uiStatePillText.text = docked
                    ? AlfaLoc.Pick("● DOCKED", "● 已锁紧")
                    : (capturing ? AlfaLoc.Pick("LOCKING", "磁吸中") : AlfaLoc.Pick("STANDBY", "待命空置"));
                _uiStatePillText.color = docked
                    ? AlfaVanillaUiTheme.AccentEmerald
                    : (capturing ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextMuted);
            }

            Vehicle activeVeh = DockedSeamoth != null ? DockedSeamoth : _capturingSeamoth;
            GetSeamothTelemetry01(activeVeh, out float hp01, out float pwr01);

            if (_uiIconRing != null)
            {
                _uiIconRing.color = docked ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.RimDim;
            }
            if (_uiSeamothIcon != null)
            {
                _uiSeamothIcon.color = activeVeh != null ? Color.white : new Color(0.55f, 0.78f, 0.88f, 0.42f);
            }

            if (_uiHullLabel != null)
            {
                _uiHullLabel.text = activeVeh != null
                    ? AlfaLoc.Pick($"HULL INTEGRITY  {Mathf.RoundToInt(hp01 * 100f)}%", $"艇体完整度  {Mathf.RoundToInt(hp01 * 100f)}%")
                    : AlfaLoc.Pick("HULL INTEGRITY  --%", "艇体完整度  --%");
            }
            if (_uiHullBarFill != null)
            {
                _uiHullBarFill.fillAmount = activeVeh != null ? hp01 : 0f;
                _uiHullBarFill.color = hp01 < 0.35f ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.AccentEmerald;
            }

            if (_uiPowerLabel != null)
            {
                float rate = cogen ? CogenRechargeRatePerSecond : BaseRechargeRatePerSecond;
                _uiPowerLabel.text = activeVeh != null
                    ? AlfaLoc.Pick($"POWER CELL  {Mathf.RoundToInt(pwr01 * 100f)}% (+{rate:0} E/s)", $"动力电池  {Mathf.RoundToInt(pwr01 * 100f)}% (+{rate:0}电/秒)")
                    : AlfaLoc.Pick("POWER CELL  --%", "动力电池  --%");
            }
            if (_uiPowerBarFill != null)
            {
                _uiPowerBarFill.fillAmount = activeVeh != null ? pwr01 : 0f;
                _uiPowerBarFill.color = AlfaVanillaUiTheme.RimCyan;
            }

            if (_uiShieldBadgeText != null)
            {
                _uiShieldBadgeText.text = docked
                    ? AlfaLoc.Pick("● CRUSH-DEPTH SHIELD ACTIVE", "● 深渊耐压壳体庇护已激活")
                    : AlfaLoc.Pick("MAGNETIC CRADLE ARMED (5.2m)", "腹部电磁牵引待命 (5.2m)");
                _uiShieldBadgeText.color = docked ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan;
            }

            if (_uiFooterPromptText != null)
            {
                _uiFooterPromptText.text = docked
                    ? AlfaLoc.Pick("CLICK SCREEN TO BOARD & LAUNCH SEAMOTH", "点击屏幕直接登机并向下释放海蛾号")
                    : AlfaLoc.Pick("APPROACH VENTRAL KEEL IN SEAMOTH TO DOCK", "驾驶海蛾号靠近艇腹中后段自动停靠");
                _uiFooterPromptText.color = docked ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan;
            }
        }

        private void OnDestroy()
        {
            if (DockedSeamoth != null)
            {
                RestoreCrushDamageAfterUndock(DockedSeamoth);
            }
            if (_cradleTitaniumMat != null) Destroy(_cradleTitaniumMat);
            if (_cradleDarkMat != null) Destroy(_cradleDarkMat);
            if (_cradleCyanGlowMat != null) Destroy(_cradleCyanGlowMat);
        }
    }
}
