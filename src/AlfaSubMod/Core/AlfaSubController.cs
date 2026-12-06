using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// Reusable clickable LayerID.Useable bridge console button (Engine, Speed, Silent Running,
    /// Floodlights, Interior Lights, Horn, External Cameras, AESA Sonar).
    /// </summary>
    public class AlfaBridgeButtonTarget : HandTarget, IHandTarget
    {
        public static string LastHoveredButtonId { get; private set; }
        public static string LastHoveredTileKey { get; private set; }
        public static float LastHoverTime { get; private set; } = -10f;

        public string TileKey = "";
        public string HoverLabel = "";
        public Func<string> DynamicLabelProvider;
        public Action OnActivated;

        public void OnHandHover(GUIHand hand)
        {
            LastHoveredButtonId = gameObject.name;
            LastHoveredTileKey = TileKey;
            LastHoverTime = Time.unscaledTime;
            try
            {
                string label = DynamicLabelProvider != null
                    ? DynamicLabelProvider()
                    : (!string.IsNullOrEmpty(HoverLabel) ? HoverLabel : AlfaLoc.Pick("Activate Control", "激活控制项", "Задействовать"));
                HandReticle.main.SetText(HandReticle.TextType.Hand, label, false, GameInput.Button.LeftHand);
                HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false);
                HandReticle.main.SetIcon(HandReticle.IconType.Hand, 1f);
            }
            catch { }
        }

        public void OnHandClick(GUIHand hand)
        {
            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            OnActivated?.Invoke();
        }
    }

    public enum AlfaSpeedMode
    {
        AheadSlow = 0,
        AheadStandard = 1,
        AheadFlank = 2
    }

    public enum AlfaVoiceAlert
    {
        WelcomeAboard,
        EnginePowerUp,
        EnginePowerDown,
        SilentRunning,
        AheadSlow,
        AheadStandard,
        AheadFlank,
        OverheatWarning,
        FireDetected,
        FireExtinguished,
        HullDamage,
        HullCritical,
        CrushDepthWarning,
        CreatureAttack,
        LowPower,
        NoPower,
        AbandonShip,
        DecoyDeployed,
        SonarActive,
        ShieldActivated,
        ShieldDeactivated
    }

    /// <summary>
    /// Master controller for the Project 705 Alfa-Class 60m Mobile Base Submarine.
    /// Integrates all 18 inherited Cyclops core systems: lifecycle, unified power bus,
    /// 3 speed modes + Flank overheat, engine spool, Silent Running deep crimson mode,
    /// floodlights, interior lighting, submarine horn, Cyclops AI voice alerts, and pilot HUD.
    /// </summary>
    public class AlfaSubController : MonoBehaviour
    {
        public static readonly List<AlfaSubController> ActiveSubmarines = new List<AlfaSubController>();
        public static AlfaSubController Main => ActiveSubmarines.Count > 0 ? ActiveSubmarines[ActiveSubmarines.Count - 1] : null;
        public static bool SuppressHudForScreenshots { get; set; }

        [Header("Core Submarine State")]
        public string SubId = "";
        public bool EngineRunning = true;
        public AlfaSpeedMode SpeedMode = AlfaSpeedMode.AheadStandard;
        public bool SilentRunning = false;
        public bool FloodlightsOn = true;
        public bool InteriorLightsOn = true;
        public bool IsPiloting = false;
        public bool ShieldActive = false;

        [Header("Power Bus")]
        public float MaxEnergy = 12000f;
        public float CurrentEnergy = 12000f;
        public float EngineEfficiencyMultiplier = 1.0f;
        public bool HasPower => CurrentEnergy > 0.1f;
        public float PowerPercent => MaxEnergy > 0.01f ? Mathf.Clamp01(CurrentEnergy / MaxEnergy) : 0f;

        [Header("Propulsion, Heat & Acoustics")]
        [Range(0f, 1f)] public float EngineSpool = 1f;
        [Range(0f, 100f)] public float EngineHeat = 0f;
        public float BaseNoiseRadius = 60f;
        public float FlankHeatRate = 4.5f; // [A4-06] ~22.2s continuous AheadFlank sprint before 100% overheat
        public float CoolRate = 7.5f;

        [Header("Lighting References (Auto-discovered if null)")]
        public List<Light> FloodlightSources = new List<Light>();
        public List<Light> InteriorLightSources = new List<Light>();
        public List<Renderer> SilentRunningEmissiveRenderers = new List<Renderer>();
        public List<Renderer> SilentRunningBeaconRenderers = new List<Renderer>();
        public List<Renderer> IntegrityBarRenderers = new List<Renderer>();
        private MaterialPropertyBlock _integrityCrimsonMpb;

        // Cached sibling controllers
        public AlfaInteriorController InteriorController { get; private set; }
        public AlfaExternalCameras ExternalCameras { get; private set; }
        public AlfaDamageFireSystem DamageFireSystem { get; private set; }
        public AlfaCustomizationSystem CustomizationSystem { get; private set; }
        public AlfaPersistence Persistence { get; private set; }
        public Modules.VectoredPumpJetController PumpJetController { get; private set; }
        public Modules.ARDomeCockpitController ARDomeController { get; private set; }
        public Modules.ShipDiagnosticsController DiagnosticsController { get; private set; }
        public Rigidbody SubRigidbody { get; private set; }
        public SubRoot NativeSubRoot { get; private set; }
        public PowerRelay NativePowerRelay { get; private set; }
        public AlfaSubRig Rig { get; private set; }

        // Original lighting colors/intensities for clean Silent Running toggle
        private readonly Dictionary<Light, Color> _originalLightColors = new Dictionary<Light, Color>();
        private readonly Dictionary<Light, float> _originalLightIntensities = new Dictionary<Light, float>();
        private readonly Dictionary<Material, Color> _originalEmissiveColors = new Dictionary<Material, Color>();
        private readonly Dictionary<AlfaVoiceAlert, float> _voiceCooldowns = new Dictionary<AlfaVoiceAlert, float>();

        // Acoustic transient (horn, weapons, impacts)
        private float _transientNoiseBoost = 0f;
        private float _transientNoiseTimer = 0f;
        private float _lastLowPowerWarnTime = -100f;
        private float _lastOverheatFireTime = -100f;
        private bool _hadPowerLastFrame = true;
        private bool _wasEngineRunningBeforeBlackout = true;
        private bool _wasInteriorLightsOnBeforeBlackout = true;
        private bool _syncingShield = false;
        private bool _rigInitialized = false;
        private bool _vanillaCyclopsPanelsRequested = false;
        private float _nextBridgeMountCheck;
        private const string BridgePanelRootName = "Alfa_OfficialVanillaCyclopsBridgePanels";
        // IT23-01 (Iter 24 Gold Master): Dedicated pure cool deep-ocean Sky + 64x64 procedural Cubemap + analytic L2 SH
        // (ZERO yellow/ochre sand bounce in -Y belly while preserving sunlit caustics + DayNight twilight!)
        // + dedicated Vanilla Cyclops SubRoot.interiorSky SkyApplier for interior ceilings/walls.
        private mset.Sky _deepOceanNeutralSky;
        private Cubemap _deepOceanNeutralCube;
        private bool _deepOceanCubeHdrEncoded;
        private mset.Sky _vanillaInteriorSkyTemplate;
        private SkyApplier _interiorSkyApplier;
        private float _skySyncTimer = 0f;
        private bool _loggedCoolOceanSky = false;
        private bool _loggedExosuitSkyDiff = false;
        public int OfficialCyclopsPanelsMountedCount { get; private set; }
        public int OfficialCyclopsTablesMountedCount { get; private set; }
        public int OfficialFloodAlarmsMountedCount { get; private set; }
        public int OfficialWallScreensMountedCount { get; private set; }
        public int OfficialTacticalAccentsMountedCount { get; private set; }
        public bool HasOfficialHexShieldMaterial { get; private set; }
        public bool HasOfficialHexShieldShell => _officialHexShieldShell != null;

        private GameObject _officialHexShieldShell;
        private readonly List<Light> _floodAlarmStrobeLights = new List<Light>();
        private readonly List<GameObject> _floodAlarmFixtures = new List<GameObject>();

        // Sibling special-module bridges (auto-discovered at Start)
        private Modules.NuclearPowerGridSystem _nuclearGrid;
        private Modules.UpgradeConsoleSystem _upgradeConsole;
        private Modules.LogisticsArmSystem _logisticsSystem;
        private Modules.DecoyLauncherSystem _decoyLauncher;
        private static AlfaSubController _imeGuardOwner;

        // USER-FIX-100 + USER-FIX-110: Bridge console dynamic state & procedural icon cache (100% TMP + 9-slice Alterra glass)
        private sealed class BridgeConsoleTileBinding
        {
            public string Key;
            public Image CardBg;
            public Image TopAccent;
            public Image BotAccent;
            public Image RimImg;
            public Image IconImg;
            public TMP_Text TitleText;
            public TMP_Text BadgeText;
            public Color ActiveBg;
            public Color ActiveAccent;
        }

        private readonly List<BridgeConsoleTileBinding> _bridgeConsoleTiles = new List<BridgeConsoleTileBinding>(16);
        private static readonly Dictionary<string, Sprite> _proceduralBridgeIcons = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private float _lastHornTime = -10f;
        private float _fireSuppressWarnUntil = -10f;
        private float _lastFireSuppressionUiTime = -10f;

        // [B1-06 + B3-02] Dynamic bilingual header & preset button bindings for live language + 0% blackout state
        private sealed class BridgeConsoleHeaderBinding
        {
            public string HeaderLocKey;
            public TMP_Text HeaderText;
            public Image HeaderBarBg;
        }

        private sealed class PresetBezelLabelBinding
        {
            public string LocKey;
            public TextMeshProUGUI LabelText;
        }

        private readonly List<BridgeConsoleHeaderBinding> _bridgeConsoleHeaders = new List<BridgeConsoleHeaderBinding>(4);
        private readonly List<PresetBezelLabelBinding> _presetBezelLabels = new List<PresetBezelLabelBinding>(4);

        // [B1-04 + A1-06] 40m volumetric searchlights, plankton dust motes & zero-leak stealth material caches
        private readonly List<Renderer> _volumetricBeamCones = new List<Renderer>(4);
        private readonly List<ParticleSystem> _floodlightPlanktonFX = new List<ParticleSystem>(4);
        private readonly List<Material> _floodlightEmissiveMats = new List<Material>(4);
        private readonly List<Material> _pumpJetPlasmaMats = new List<Material>(4);
        private readonly List<Material> _ownedRuntimeMaterials = new List<Material>(16);
        private static Material _sharedPanelBackingMaterial;
        private MaterialPropertyBlock _floodConeMpb;
        private Color _floodConeBaseTint = new Color(0.75f, 0.94f, 1.0f, 0.48f);
        public bool HasHarvestedCyclopsVolumetricMaterial { get; private set; }

        // [B1-06] Per-submarine interior sky instance for authentic 0% power blackout IBL darkening
        private mset.Sky _runtimeInteriorSkyInstance;
        private float _origInteriorMasterIntensity = 1.0f;
        private float _origInteriorDiffIntensity = 1.0f;
        private float _origInteriorSpecIntensity = 1.0f;
        private bool _interiorSkyBlackoutInitialized;
        private bool _lastInteriorSkyBlackoutState;

        // [B1-08] Deep-dive (>250m) titanium pressure-hull hydrostatic creaks & micro-tremors
        private int _lastHullCreakBand = -1;
        private float _lastHullCreakTime = -100f;
        private float _nextPeriodicHullCreakTime = -1f;

        // [B1-10] Conning Sail elevating optronic periscope / sensor mast
        private Transform _mastCameraPodTf;
        private Vector3 _mastCameraPodBaseLocalPos;
        private Vector3 _camDorsalBaseLocalPos;
        private bool _hasCamDorsalBase;
        private Transform _optronicMastAssemblyTf;
        private Transform _optronicRadarBarTf;
        private Renderer _optronicMastLensRenderer;
        private Transform _cameraPodCollarTf;
        private float _periscopeMastExtension01;
        public float PeriscopeMastExtension01 => _periscopeMastExtension01;

        // [B3-03] Pilot scroll-wheel gear shift debounce
        private float _lastScrollGearShiftTime = -10f;
        private static bool _extraSubtitleKeysRegistered;

        // Static FMOD event mapping to verified Subnautica Cyclops voices & SFX (runtime-checked via StudioSystem.getEvent)
        private static readonly Dictionary<AlfaVoiceAlert, string> VoiceEventPaths = new Dictionary<AlfaVoiceAlert, string>
        {
            { AlfaVoiceAlert.WelcomeAboard, "event:/sub/cyclops/AI_welcome" },
            { AlfaVoiceAlert.EnginePowerUp, "event:/sub/cyclops/AI_engine_power_up" },
            { AlfaVoiceAlert.EnginePowerDown, "event:/sub/cyclops/AI_engine_power_down" },
            { AlfaVoiceAlert.SilentRunning, "event:/sub/cyclops/AI_silent_running" },
            { AlfaVoiceAlert.AheadSlow, "event:/sub/cyclops/AI_ahead_slow" },
            { AlfaVoiceAlert.AheadStandard, "event:/sub/cyclops/AI_ahead_standard" },
            { AlfaVoiceAlert.AheadFlank, "event:/sub/cyclops/AI_ahead_flank" },
            { AlfaVoiceAlert.OverheatWarning, "event:/sub/cyclops/AI_overheat" },
            { AlfaVoiceAlert.FireDetected, "event:/sub/cyclops/AI_fire_detected" },
            { AlfaVoiceAlert.FireExtinguished, "event:/sub/cyclops/AI_fire_extinguished" },
            { AlfaVoiceAlert.HullDamage, "event:/sub/cyclops/hull_damage" },
            { AlfaVoiceAlert.HullCritical, "event:/sub/cyclops/AI_hull_critical" },
            { AlfaVoiceAlert.CrushDepthWarning, "event:/sub/cyclops/AI_crush_depth" },
            { AlfaVoiceAlert.CreatureAttack, "event:/sub/cyclops/creature_attack" },
            { AlfaVoiceAlert.LowPower, "event:/sub/cyclops/AI_low_power" },
            { AlfaVoiceAlert.NoPower, "event:/sub/cyclops/AI_no_power" },
            { AlfaVoiceAlert.AbandonShip, "event:/sub/cyclops/AI_abandon_ship" },
            { AlfaVoiceAlert.DecoyDeployed, "event:/sub/cyclops/decoy_launch" },
            { AlfaVoiceAlert.SonarActive, "event:/sub/cyclops/sonar" },
            { AlfaVoiceAlert.ShieldActivated, "event:/sub/cyclops/shield_on" },
            { AlfaVoiceAlert.ShieldDeactivated, "event:/sub/cyclops/shield_off" }
        };

        private static Texture2D _softParticleTexture;
        private static readonly Dictionary<string, bool> _fmodEventValidCache = new Dictionary<string, bool>();

        private static readonly Dictionary<AlfaVoiceAlert, string> VoiceSubtitles = new Dictionary<AlfaVoiceAlert, string>
        {
            { AlfaVoiceAlert.WelcomeAboard, "Welcome aboard, Captain. All systems online." },
            { AlfaVoiceAlert.EnginePowerUp, "Engine powering up." },
            { AlfaVoiceAlert.EnginePowerDown, "Engine powering down." },
            { AlfaVoiceAlert.SilentRunning, "Rigging for silent running." },
            { AlfaVoiceAlert.AheadSlow, "Ahead slow." },
            { AlfaVoiceAlert.AheadStandard, "Ahead standard." },
            { AlfaVoiceAlert.AheadFlank, "Ahead flank. Emergency speed." },
            { AlfaVoiceAlert.OverheatWarning, "Warning: Engine overheat!" },
            { AlfaVoiceAlert.FireDetected, "Warning: Fire detected!" },
            { AlfaVoiceAlert.FireExtinguished, "Fire extinguished." },
            { AlfaVoiceAlert.HullDamage, "Hull damage detected." },
            { AlfaVoiceAlert.HullCritical, "Warning: Hull integrity critical!" },
            { AlfaVoiceAlert.CrushDepthWarning, "Warning: Maximum depth reached. Hull damage imminent!" },
            { AlfaVoiceAlert.CreatureAttack, "Warning: Creature attack!" },
            { AlfaVoiceAlert.LowPower, "Warning: Emergency power only." },
            { AlfaVoiceAlert.NoPower, "Power depleted. Emergency reserves offline." },
            { AlfaVoiceAlert.AbandonShip, "Hull failure imminent. All hands abandon ship!" },
            { AlfaVoiceAlert.DecoyDeployed, "Creature decoy deployed." },
            { AlfaVoiceAlert.SonarActive, "AESA full-color sonar pulse active." },
            { AlfaVoiceAlert.ShieldActivated, "Hull shield activated." },
            { AlfaVoiceAlert.ShieldDeactivated, "Hull shield deactivated." }
        };

        public event Action<bool> OnSilentRunningChanged;
        public event Action<AlfaSpeedMode> OnSpeedModeChanged;
        public event Action<bool> OnEngineStateChanged;
        public event Action OnHornSounded;

        private static void EnsureExtraLocalizationKeys()
        {
            AlfaLoc.RegisterAll();
            if (_extraSubtitleKeysRegistered) return;
            _extraSubtitleKeysRegistered = true;

            AlfaLoc.Reg("Alfa_Sub_SonarActive", "AESA full-color sonar pulse active.", "相控阵全彩主动声呐脉冲已发射。", "Импульс активного сонара с ФАР отправлен.");
            AlfaLoc.Reg("Alfa_Sub_ShieldOn", "Conformal hull energy shield activated.", "共形船体能量护盾已激活。", "Щит корпуса включён.");
            AlfaLoc.Reg("Alfa_Sub_ShieldOff", "Hull energy shield deactivated.", "船体能量护盾已关闭。", "Щит корпуса выключен.");
            AlfaLoc.Reg("Alfa_Sub_EngineUp", "Main reactor propulsion online.", "主推进引擎正在启动。", "Главный двигатель запущен.");
            AlfaLoc.Reg("Alfa_Sub_EngineDown", "Main propulsion powering down.", "主推进引擎已关闭。", "Главный двигатель остановлен.");
            AlfaLoc.Reg("Alfa_Sub_Slow", "Ahead slow.", "慢速前进。", "Малый вперёд.");
            AlfaLoc.Reg("Alfa_Sub_Std", "Ahead standard.", "标准前进。", "Средний вперёд.");
            AlfaLoc.Reg("Alfa_Sub_Flank", "Ahead flank. Emergency speed.", "紧急全速前进，注意过载温升。", "Самый полный вперёд! Возможен перегрев.");
            AlfaLoc.Reg("Alfa_Sub_Overheat", "Warning: Engine overheat!", "警告：主推进器过热！", "Внимание! Перегрев двигателя!");
            AlfaLoc.Reg("Alfa_Sub_Fire", "Warning: Fire detected aboard!", "警告：舱内侦测到火情！", "Внимание! На борту пожар!");
            AlfaLoc.Reg("Alfa_Sub_FireOut", "Fire extinguished.", "舱内火情已扑灭。", "Пожар потушен.");
            AlfaLoc.Reg("Alfa_Sub_HullDmg", "Hull damage detected.", "警告：船体受损。", "Обнаружено повреждение корпуса.");
            AlfaLoc.Reg("Alfa_Sub_HullCrit", "Warning: Hull integrity critical!", "严重警告：船体结构濒临崩溃！", "Критическое повреждение прочного корпуса!");
            AlfaLoc.Reg("Alfa_Sub_Crush", "Warning: Maximum crush depth exceeded. Hull damage imminent!", "警告：已突破极限潜深，耐压壳正在受损！", "Превышена предельная глубина. Возможно повреждение корпуса!");
            AlfaLoc.Reg("Alfa_Sub_Attack", "Warning: Creature attack!", "警告：船体受到生物攻击！", "Внимание! Существо атакует корпус!");
            AlfaLoc.Reg("Alfa_Sub_LowPower", "Warning: Reserve battery power low.", "警告：全艇剩余电力不足 15%。", "Внимание! Осталось менее 15% энергии.");
            AlfaLoc.Reg("Alfa_Sub_Abandon", "Hull failure imminent. All hands abandon ship!", "船体即将解体，全员立即弃舰！", "Корпус разрушается! Всем покинуть лодку!");
            AlfaLoc.Reg("Alfa_Sub_Decoy", "Acoustic creature decoy deployed.", "声学诱饵已发射。", "Акустическая приманка выпущена.");
        }

        private void Awake()
        {
            EnsureExtraLocalizationKeys();

            if (!ActiveSubmarines.Contains(this))
                ActiveSubmarines.Add(this);

            if (string.IsNullOrEmpty(SubId))
            {
                var pid = GetComponent<PrefabIdentifier>();
                SubId = (pid != null && !string.IsNullOrEmpty(pid.Id)) ? pid.Id : Guid.NewGuid().ToString("N");
            }

            EnsureCoreComponents();
            ConfigurePhysics();
        }

        private void Start()
        {
            DiscoverLightingAndRig();
            DiscoverPowerBridge();
            SetupBridgeConsoleButtons();
            ApplyLightingState();
            SyncCoolOceanPorcelainSky(force: true);
            _rigInitialized = true;
            TryStartOfficialVanillaCyclopsBridgePanels();
        }

        private void OnEnable()
        {
            if (_rigInitialized)
            {
                TryStartOfficialVanillaCyclopsBridgePanels();
            }
        }

        private void OnDisable()
        {
            if (!gameObject.activeInHierarchy)
                _vanillaCyclopsPanelsRequested = false;
            ReleaseImeGuardIfOwned();
        }

        private void ReleaseImeGuardIfOwned()
        {
            if (_imeGuardOwner == this)
            {
                _imeGuardOwner = null;
                try
                {
                    Input.imeCompositionMode = IMECompositionMode.Auto;
                }
                catch { }
            }
        }

        private void TryStartOfficialVanillaCyclopsBridgePanels()
        {
            if (!_vanillaCyclopsPanelsRequested && gameObject.activeInHierarchy && !HasBridgeScreenContents())
            {
                _nextBridgeMountCheck = Time.unscaledTime + 5f;
                _vanillaCyclopsPanelsRequested = true;
                StartCoroutine(MountOfficialVanillaCyclopsBridgePanelsRoutine());
            }
        }

        internal bool HasBridgeScreenContents()
        {
            if (_bridgeConsoleHeaders.Count != 2 || _bridgeConsoleTiles.Count != 12) return false;
            foreach (var header in _bridgeConsoleHeaders)
                if (!header.HeaderText || !header.HeaderText.canvas) return false;
            foreach (var tile in _bridgeConsoleTiles)
                if (!tile.CardBg || !tile.TitleText || !tile.BadgeText) return false;
            return true;
        }

        /// <summary>
        /// #184-1 + USER-FIX-54/55/56: Creates real LayerID.Useable non-trigger clickable HandTarget buttons merged cleanly
        /// onto the SINGLE Unified Port Wing Control Pedestal (Starboard Wing Pedestal removed per USER-FIX-55!)
        /// PLUS the Raised Port Curved Wall Fire Suppression / Lights / Floodlights / Horn panel!
        /// </summary>
        private void SetupBridgeConsoleButtons()
        {
            if (transform.Find("Alfa_BridgeInteractiveButtons") != null) return;

            GameObject root = new GameObject("Alfa_BridgeInteractiveButtons");
            root.transform.SetParent(transform, false);

            // NEXT-43: Enlarged 4x2 Unified Port Wing Control Pedestal (1.426m x 0.560m, coaxial Z=+20.750f with Upper 2x2 Wall Screen)
            // so every single button measures 0.3283m x 0.2247m — 100.0% identical in physical world size to the Upper 2x2 Wall Screen!
            Vector3 unifiedWingPos = new Vector3(-2.557f, 1.223f, +20.750f);
            Quaternion wingRot = Quaternion.Euler(30f, -90f, 0f);
            const float wingW = 1.426f;
            const float wingH = 0.560f;

            void AddGridBtn(string btnName, string tileKey, Vector3 pPos, Quaternion pRot, float wM, float hM, int cols, int rows, int col, int row, Func<string> labelProvider, Action onClick)
            {
                ComputeBridgeConsoleTileColliderPose(pPos, pRot, wM, hM, cols, rows, col, row, out Vector3 btnPos, out Vector3 btnSize);
                CreateBridgeButton(root.transform, btnName, tileKey, btnPos, pRot, btnSize, labelProvider, onClick);
            }

            // Row 0 (Propulsion — 4 individual buttons aligned 1:1 with ENGINE / SLOW / STD / FLANK cards):
            AddGridBtn("Btn_EngineToggle", "ENGINE", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 0, 0,
                () => EngineRunning
                    ? AlfaLoc.Pick("Power Down Engine", "关闭主推进引擎", "Остановить двигатель")
                    : AlfaLoc.Pick("Start Engine", "启动主推进引擎", "Запустить двигатель"),
                () => ToggleEngine());

            AddGridBtn("Btn_SpeedSlow", "SLOW", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 1, 0,
                () => AlfaLoc.Pick("Set Speed: Ahead Slow (1/3)", "航速挂挡：慢速前进 (1/3)", "Дать малый ход (1/3)"),
                () => SetSpeedMode(AlfaSpeedMode.AheadSlow));

            AddGridBtn("Btn_SpeedStandard", "STD", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 2, 0,
                () => AlfaLoc.Pick("Set Speed: Ahead Standard (2/3)", "航速挂挡：标准前进 (2/3)", "Дать средний ход (2/3)"),
                () => SetSpeedMode(AlfaSpeedMode.AheadStandard));

            AddGridBtn("Btn_SpeedCycle_Flank", "FLANK", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 3, 0,
                () => SpeedMode == AlfaSpeedMode.AheadFlank
                    ? AlfaLoc.Pick("Cycle Speed: Ahead Slow", "切换航速：慢速前进", "Переключить на малый ход")
                    : AlfaLoc.Pick("Set Speed: Ahead Flank (Emergency Max)", "航速挂挡：紧急全速 (过载极速)", "Дать самый полный ход (аварийный режим)"),
                () =>
                {
                    if (SpeedMode == AlfaSpeedMode.AheadFlank)
                        SetSpeedMode(AlfaSpeedMode.AheadSlow);
                    else
                        SetSpeedMode(AlfaSpeedMode.AheadFlank);
                });

            // Row 1 (Tactical & Stealth — 4 individual buttons aligned 1:1 with SILENT / SONAR / SHIELD / EXT CAM cards):
            AddGridBtn("Btn_SilentRunning", "SILENT", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 0, 1,
                () => SilentRunning
                    ? AlfaLoc.Pick("Disable Silent Running", "解除静默潜航", "Отключить тихий ход")
                    : AlfaLoc.Pick("Rig for Silent Running", "开启静默潜航", "Включить тихий ход"),
                () => ToggleSilentRunning());

            AddGridBtn("Btn_AesaSonar", "SONAR", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 1, 1,
                () => AlfaLoc.Pick("Pulse Full-Color AESA Sonar", "激发全彩相控阵主动声呐", "Подать импульс сонара с ФАР"),
                () => ARDomeController?.TriggerAesaSonarPulse());

            AddGridBtn("Btn_HullShield", "SHIELD", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 2, 1,
                () => ShieldActive
                    ? AlfaLoc.Pick("Deactivate Hull Shield", "关闭船体能量护盾", "Выключить щит корпуса")
                    : AlfaLoc.Pick("Activate Hull Shield", "激活船体能量护盾", "Включить щит корпуса"),
                () => ToggleShield());

            AddGridBtn("Btn_ExternalCameras", "EXT CAM", unifiedWingPos, wingRot, wingW, wingH, 4, 2, 3, 1,
                () => AlfaLoc.Pick("Access 3 External Cameras", "接入 3 路舰外光学监控", "Включить внешние камеры (3)"),
                () => ExternalCameras?.EnterCameraView(0));

            // USER-FIX-56 (#511) + USER-FIX-100: Raised Port Curved-Wall Panel (2x2, 0.72m x 0.56m, 32 deg downward tilt)
            Vector3 portWallPos = new Vector3(-2.885f, 1.793f, 20.750f);
            Quaternion portWallRot = Quaternion.LookRotation(new Vector3(-0.8480f, 0.5299f, 0f), new Vector3(0.5299f, 0.8480f, 0f));
            const float wallW = 0.72f;
            const float wallH = 0.56f;

            AddGridBtn("Btn_FireSuppression", "FIRE SUPPRESS", portWallPos, portWallRot, wallW, wallH, 2, 2, 0, 0,
                () =>
                {
                    bool hasMod = (_upgradeConsole != null && _upgradeConsole.HasFireSuppression) ||
                                  (DamageFireSystem != null && DamageFireSystem.FireSuppressionInstalled);
                    return hasMod
                        ? AlfaLoc.Pick("Activate Bridge Fire Suppression", "启动全艇自动灭火系统", "Включить систему пожаротушения")
                        : AlfaLoc.Pick("Bridge Fire Suppression (Module Required)", "自动灭火系统（未安装模块）", "Пожаротушение (нужен модуль)");
                },
                () =>
                {
                    bool hasMod = (_upgradeConsole != null && _upgradeConsole.HasFireSuppression) ||
                                   (DamageFireSystem != null && DamageFireSystem.FireSuppressionInstalled);
                    if (!hasMod)
                    {
                        _fireSuppressWarnUntil = Time.unscaledTime + 1.6f;
                        try
                        {
                            ErrorMessage.AddMessage(AlfaLoc.Pick("Fire Suppression Module not installed.", "未安装自动灭火系统模块。", "Модуль пожаротушения не установлен."));
                        }
                        catch { }
                        return;
                    }
                    _lastFireSuppressionUiTime = Time.unscaledTime;
                    if (_upgradeConsole != null && _upgradeConsole.HasFireSuppression)
                        _upgradeConsole.TriggerFireSuppression();
                    else
                        DamageFireSystem?.TriggerFireSuppression();
                });

            AddGridBtn("Btn_InteriorLights", "CABIN LIGHTS", portWallPos, portWallRot, wallW, wallH, 2, 2, 1, 0,
                () => InteriorLightsOn
                    ? AlfaLoc.Pick("Dim Interior Cabin Lights", "关闭舱内主照明", "Приглушить освещение отсеков")
                    : AlfaLoc.Pick("Turn On Interior Cabin Lights", "开启舱内主照明", "Включить освещение отсеков"),
                () => ToggleInteriorLights());

            AddGridBtn("Btn_Floodlights", "FLOODLIGHTS", portWallPos, portWallRot, wallW, wallH, 2, 2, 0, 1,
                () => FloodlightsOn
                    ? AlfaLoc.Pick("Turn Off Bow Floodlights", "关闭舰首探照灯", "Выключить носовые прожекторы")
                    : AlfaLoc.Pick("Turn On Bow Floodlights", "开启舰首探照灯", "Включить носовые прожекторы"),
                () => ToggleFloodlights());

            AddGridBtn("Btn_SubmarineHorn", "SUB HORN", portWallPos, portWallRot, wallW, wallH, 2, 2, 1, 1,
                () => AlfaLoc.Pick("Sound Submarine Horn", "鸣响深海汽笛", "Подать звуковой сигнал"),
                () => SoundHorn());
        }

        private static void ComputeBridgeConsoleTileColliderPose(
            Vector3 panelPos,
            Quaternion panelRot,
            float widthMeters,
            float heightMeters,
            int cols,
            int rows,
            int col,
            int row,
            out Vector3 outSubLocalPos,
            out Vector3 outBoxSize)
        {
            // NEXT-43: Scale canvas pixel width proportionally for 4-column pedestal (1822px vs 920px at 0.7513 mm/px)
            // so pad, gap, header bar, and single-tile physical size (0.3283m x 0.2247m) match the 2x2 wall screen 1:1!
            float canvasW = cols >= 4 ? 1822f : 920f;
            float canvasH = Mathf.Round(canvasW * (heightMeters / Mathf.Max(0.05f, widthMeters)));
            float scaleX = (widthMeters * 0.96f) / canvasW;
            float scaleY = (heightMeters * 0.96f) / canvasH;

            float pad = 16f;
            float headerH = Mathf.Clamp(canvasH * 0.095f, 46f, 64f);
            float gap = 14f;
            float gridTopY = pad * 0.6f + headerH + gap;
            float gridBotY = pad;
            float availW = canvasW - pad * 2f - gap * (cols - 1);
            float availH = canvasH - gridTopY - gridBotY - gap * (rows - 1);
            float tileW = availW / Mathf.Max(1, cols);
            float tileH = availH / Mathf.Max(1, rows);

            float xLeft = pad + col * (tileW + gap);
            float yTop = gridTopY + row * (tileH + gap);

            float cxCanvas = -canvasW * 0.5f + xLeft + tileW * 0.5f;
            float cyCanvas = canvasH * 0.5f - yTop - tileH * 0.5f;

            Vector3 panelOffset = new Vector3(cxCanvas * scaleX, cyCanvas * scaleY, -0.018f);
            outSubLocalPos = panelPos + panelRot * panelOffset;
            outBoxSize = new Vector3(tileW * scaleX, tileH * scaleY, 0.045f);
        }

        private static void CreateBridgeButton(Transform parent, string name, string tileKey, Vector3 localPos, Quaternion localRot, Vector3 size, Func<string> labelProvider, Action onClick)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.layer = LayerID.Useable;

            BoxCollider col = go.AddComponent<BoxCollider>();
            col.isTrigger = false;
            col.size = size;
            // P1-05 (#543): Immediately ignore collision with Player colliders on active Useable button
            AlfaVanillaReuseLibrary.ConfigureUseableInteractable(go, col);

            AlfaBridgeButtonTarget btn = go.AddComponent<AlfaBridgeButtonTarget>();
            btn.TileKey = tileKey ?? string.Empty;
            btn.DynamicLabelProvider = labelProvider;
            btn.OnActivated = onClick;
        }

        private void OnDestroy()
        {
            ReleaseImeGuardIfOwned();
            if (_upgradeConsole != null)
            {
                _upgradeConsole.OnUpgradesRecalculated -= SyncUpgradesFromConsole;
                _upgradeConsole.OnShieldStateChanged -= OnExternalShieldChanged;
            }
            if (_deepOceanNeutralCube != null)
            {
                Destroy(_deepOceanNeutralCube);
                _deepOceanNeutralCube = null;
            }
            for (int i = 0; i < _ownedRuntimeMaterials.Count; i++)
            {
                if (_ownedRuntimeMaterials[i] != null)
                {
                    Destroy(_ownedRuntimeMaterials[i]);
                }
            }
            _ownedRuntimeMaterials.Clear();
            ActiveSubmarines.Remove(this);
        }

        /// <summary>
        /// Ensures all Core and Core-Module components are attached and cross-wired.
        /// Safe to call multiple times from AlfaPrefabBuilder or tests.
        /// </summary>
        public void EnsureCoreComponents()
        {
            Rig = GetComponent<AlfaSubRig>();
            SubRigidbody = (Rig != null && Rig.Rigidbody != null) ? Rig.Rigidbody : (GetComponent<Rigidbody>() ?? gameObject.AddComponent<Rigidbody>());
            NativeSubRoot = (Rig != null && Rig.SubRoot != null) ? Rig.SubRoot : GetComponent<SubRoot>();
            NativePowerRelay = (Rig != null && Rig.PowerRelay != null) ? Rig.PowerRelay : (GetComponent<PowerRelay>() ?? GetComponentInChildren<PowerRelay>(true));

            InteriorController = GetComponent<AlfaInteriorController>() ?? gameObject.AddComponent<AlfaInteriorController>();
            ExternalCameras = GetComponent<AlfaExternalCameras>() ?? gameObject.AddComponent<AlfaExternalCameras>();
            DamageFireSystem = GetComponent<AlfaDamageFireSystem>() ?? gameObject.AddComponent<AlfaDamageFireSystem>();
            CustomizationSystem = GetComponent<AlfaCustomizationSystem>() ?? gameObject.AddComponent<AlfaCustomizationSystem>();
            Persistence = GetComponent<AlfaPersistence>() ?? gameObject.AddComponent<AlfaPersistence>();

            PumpJetController = GetComponent<Modules.VectoredPumpJetController>() ?? gameObject.AddComponent<Modules.VectoredPumpJetController>();
            ARDomeController = GetComponent<Modules.ARDomeCockpitController>() ?? gameObject.AddComponent<Modules.ARDomeCockpitController>();
            DiagnosticsController = GetComponent<Modules.ShipDiagnosticsController>() ?? gameObject.AddComponent<Modules.ShipDiagnosticsController>();
        }

        private void ConfigurePhysics()
        {
            if (SubRigidbody != null)
            {
                if (SubRigidbody.mass < 1000f) SubRigidbody.mass = 24000f;
                SubRigidbody.useGravity = false;
                SubRigidbody.drag = 0.85f;
                SubRigidbody.angularDrag = 1.85f;
                SubRigidbody.interpolation = RigidbodyInterpolation.Interpolate;
                SubRigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                SubRigidbody.centerOfMass = Vector3.zero;
            }

            // IT5-01 / VIS5-01: Strictly lock neutral underwater buoyancy so WorldForces NEVER floats the 60m sub to surface!
            WorldForces wf = GetComponent<WorldForces>();
            if (wf != null)
            {
                wf.underwaterGravity = 0f;
                wf.aboveWaterGravity = 0f;
                wf.handleGravity = false;
                wf.enabled = false;
            }
        }

        public void DiscoverLightingAndRig()
        {
            if (Rig == null) Rig = GetComponent<AlfaSubRig>();
            TrimProtrudingBridgeArDomeRim();

            FloodlightSources.RemoveAll(l => l == null);
            InteriorLightSources.RemoveAll(l => l == null);
            SilentRunningEmissiveRenderers.RemoveAll(r => r == null);
            SilentRunningBeaconRenderers.RemoveAll(r => r == null);
            IntegrityBarRenderers.RemoveAll(r => r == null);

            if (Rig != null)
            {
                if (Rig.Floodlights != null)
                {
                    foreach (Light l in Rig.Floodlights)
                        if (l != null && !FloodlightSources.Contains(l)) FloodlightSources.Add(l);
                }
                if (Rig.InteriorLights != null)
                {
                    foreach (Light l in Rig.InteriorLights)
                    {
                        if (l != null && !InteriorLightSources.Contains(l))
                        {
                            InteriorLightSources.Add(l);
                            if (!_originalLightIntensities.ContainsKey(l)) _originalLightIntensities[l] = l.intensity;
                        }
                    }
                }
                if (Rig.PrawnBayCausticLight != null)
                {
                    // NEXT-17: Harmonize Prawn spherical bay ambient wash to soft warm ivory-amber so stern cabin is cozy warm too
                    Rig.PrawnBayCausticLight.color = new Color(1.00f, 0.89f, 0.74f);
                    Rig.PrawnBayCausticLight.intensity = Mathf.Min(Rig.PrawnBayCausticLight.intensity, 0.82f);
                }
                if (Rig.EmissiveCoveRenderers != null)
                {
                    foreach (Renderer r in Rig.EmissiveCoveRenderers)
                        if (r != null && !SilentRunningEmissiveRenderers.Contains(r)) SilentRunningEmissiveRenderers.Add(r);
                }
            }

            Light[] allLights = GetComponentsInChildren<Light>(true);
            foreach (Light l in allLights)
            {
                if (l == null) continue;
                if (Rig != null && (l == Rig.ReactorCherenkovLight || l == Rig.PrawnBayCausticLight)) continue;
                string n = l.gameObject.name.ToLowerInvariant();
                // NEXT-17: Strictly exclude localized Reactor Cherenkov cobalt core light, emergency strobes, camera & fire lights
                if (n.Contains("camspot") || n.Contains("firelight") || n.Contains("breach") ||
                    n.Contains("cherenkov") || n.Contains("caustic") || n.Contains("strobe") || n.Contains("floodalarm"))
                {
                    continue;
                }

                if (n.Contains("flood") || (l.type == LightType.Spot && l.transform.localPosition.z > 20f))
                {
                    if (!FloodlightSources.Contains(l))
                        FloodlightSources.Add(l);
                }
                else
                {
                    if (!InteriorLightSources.Contains(l))
                    {
                        InteriorLightSources.Add(l);
                        if (!_originalLightIntensities.ContainsKey(l)) _originalLightIntensities[l] = l.intensity;
                    }
                }
            }

            // Ensure bow floodlights exist even if prefab didn't spawn explicit Light objects
            if (FloodlightSources.Count == 0)
            {
                CreateDefaultFloodlights();
            }

            // [B1-04 + A1-06] Seat both bow cheek spotlights cleanly inside the cheek housings, angled slightly outward
            // (+2.4 deg) & downward (+3.0 deg) with majestic 40m volumetric deep-ocean light shafts + local suspended plankton motes!
            _volumetricBeamCones.Clear();
            _floodlightPlanktonFX.RemoveAll(p => p == null);
            _floodlightEmissiveMats.Clear();
            _pumpJetPlasmaMats.Clear();

            for (int i = 0; i < FloodlightSources.Count; i++)
            {
                Light fl = FloodlightSources[i];
                if (fl == null) continue;
                float sideSign = fl.transform.localPosition.x >= 0f ? 1f : -1f;
                fl.transform.localPosition = new Vector3(sideSign * 3.22f, 1.35f, 26.18f);
                fl.transform.localRotation = Quaternion.Euler(3.0f, sideSign * 2.4f, 0f);
                fl.spotAngle = 52f;
                fl.range = 165f;
                EnsureFloodlightPlanktonParticles(fl.transform, i);
            }
            if (Rig != null && Rig.FloodlightBeamCones != null)
            {
                for (int i = 0; i < Rig.FloodlightBeamCones.Length; i++)
                {
                    Renderer cone = Rig.FloodlightBeamCones[i];
                    if (cone != null)
                    {
                        cone.transform.localPosition = new Vector3(0f, 0f, 0.06f);
                        cone.transform.localRotation = Quaternion.identity;
                        // 17.5m base 3-shell feathered cone * 2.28f Z-scale = ~39.9m (right inside 36~44m!)
                        cone.transform.localScale = new Vector3(1.18f, 1.18f, 2.28f);
                        if (!_volumetricBeamCones.Contains(cone))
                        {
                            _volumetricBeamCones.Add(cone);
                        }
                    }
                }
            }

            if (Rig != null)
            {
                Material flShared = Rig.GetSharedMaterial("MAT_Emissive_Floodlight");
                if (flShared != null && !_floodlightEmissiveMats.Contains(flShared))
                {
                    _floodlightEmissiveMats.Add(flShared);
                }
                Material pjShared = Rig.GetSharedMaterial("MAT_Emissive_PumpJet_Plasma");
                if (pjShared != null && !_pumpJetPlasmaMats.Contains(pjShared))
                {
                    _pumpJetPlasmaMats.Add(pjShared);
                }
            }

            // [B1-10] Bind & construct the smooth-elevating Conning Sail Optronic Periscope Mast
            SetupConningPeriscopeMast();

            // Ensure warm Alterra interior deck lights exist so normal mode is cozy warm-gold & Silent Running crimson mode is dramatic
            if (InteriorLightSources.Count < 4)
            {
                CreateDefaultInteriorLights();
            }

            // NEXT-17: Unify all normal shipboard cabin runtime Light components to soft refined warm-white / warm-amber (~3350K-3500K),
            // harmonized 1:1 with MAT_Emissive_Interior_Cove while preserving Silent Running crimson & Reactor Cherenkov blue!
            for (int i = 0; i < InteriorLightSources.Count; i++)
            {
                Light il = InteriorLightSources[i];
                if (il == null) continue;
                Color warmCabinCol = ResolveWarmCabinLightColor(il);
                il.color = warmCabinCol;
                _originalLightColors[il] = warmCabinCol;
                if (!_originalLightIntensities.ContainsKey(il))
                {
                    _originalLightIntensities[il] = il.intensity;
                }
            }
            Rig?.CacheBaseInteriorLighting();

            // GI1-28 (#493): Rebind both Conning Tower nav lights BEFORE scanning SilentRunningBeaconRenderers so
            // true Port (-X_u, left) ALWAYS glows bright nautical RED (#FF2A2A) and true Starboard (+X_u, right)
            // ALWAYS glows bright nautical GREEN (#22FF66) and Silent Running NEVER dims them to 0.0!
            StyleConningTowerNavLights();

            // Discover interior cove, accent, bridge Integrity_Bar ONLY (NEVER white pedestal!), and dormant red beacons
            Renderer[] allRenderers = GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in allRenderers)
            {
                if (r == null) continue;
                string goName = r.gameObject.name;

                Vector3 boundsLocal = transform.InverseTransformPoint(r.bounds.center);
                bool inBridge = boundsLocal.z > 12.0f || transform.InverseTransformPoint(r.transform.position).z > 12.0f;
                bool isIntegrityBar = goName.IndexOf("Integrity_Bar", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isRedBeaconObj = goName.IndexOf("SilentRunning_Red_Beacon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      goName.IndexOf("Red_Beacon", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isIntegrityBar && !IntegrityBarRenderers.Contains(r))
                {
                    IntegrityBarRenderers.Add(r);
                }

                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                foreach (Material m in mats)
                {
                    if (m == null) continue;
                    string mn = m.name;

                    // GI4-11: Boost anisotropic filtering (anisoLevel = 8) on all UI/OLED/console textures so oblique angles stay crisp!
                    if (mn.IndexOf("UI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mn.IndexOf("Screen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mn.IndexOf("Console", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mn.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (m.HasProperty("_MainTex") && m.GetTexture("_MainTex") != null)
                            m.GetTexture("_MainTex").anisoLevel = Mathf.Max(m.GetTexture("_MainTex").anisoLevel, 8);
                        if (m.HasProperty("_Illum") && m.GetTexture("_Illum") != null)
                            m.GetTexture("_Illum").anisoLevel = Mathf.Max(m.GetTexture("_Illum").anisoLevel, 8);
                    }

                    if (mn.IndexOf("Emissive_Floodlight", StringComparison.OrdinalIgnoreCase) >= 0 && !_floodlightEmissiveMats.Contains(m))
                    {
                        _floodlightEmissiveMats.Add(m);
                    }
                    if (mn.IndexOf("Emissive_PumpJet_Plasma", StringComparison.OrdinalIgnoreCase) >= 0 && !_pumpJetPlasmaMats.Contains(m))
                    {
                        _pumpJetPlasmaMats.Add(m);
                    }

                    if (isRedBeaconObj || mn.IndexOf("SilentRunning_Red", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (!SilentRunningBeaconRenderers.Contains(r))
                            SilentRunningBeaconRenderers.Add(r);
                    }

                    // VIS5-05b: Any green emissive bar strictly in the bridge is tracked as IntegrityBar for crimson override
                    if (inBridge && mn.IndexOf("Battery_Green", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (!IntegrityBarRenderers.Contains(r))
                            IntegrityBarRenderers.Add(r);
                    }

                    // GI2-08 / GI2-15: Include bridge emissive cyan accents, Console_UI (KEEL POWER) & all 3 Emissive_Tactical
                    // curved monitors (incl. THRUST ROSE!) in Silent Running crimson shift while protecting white porcelain 100%!
                    bool match = isIntegrityBar ||
                                 mn.IndexOf("Interior_Cove", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mn.IndexOf("Cyan_Accent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mn.IndexOf("Bridge_Light", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 (inBridge && (mn.IndexOf("Console_UI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               mn.IndexOf("Emissive_Tactical", StringComparison.OrdinalIgnoreCase) >= 0));
                    if (match)
                    {
                        if (!SilentRunningEmissiveRenderers.Contains(r))
                            SilentRunningEmissiveRenderers.Add(r);
                    }
                }
            }
        }

        private void StyleConningTowerNavLights()
        {
            Renderer[] rends = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rends.Length; i++)
            {
                Renderer r = rends[i];
                if (r == null) continue;
                string n = r.gameObject.name;
                if (n.IndexOf("Conning_Tower_NavLight_Port", StringComparison.OrdinalIgnoreCase) < 0 &&
                    n.IndexOf("Conning_Tower_NavLight_Stbd", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                // Unity LH submarine local space: -X = true Port (nautical RED #FF2A2A), +X = true Starboard (GREEN #22FF66)
                Vector3 localCenter = transform.InverseTransformPoint(r.bounds.center);
                bool isTruePort = localCenter.x < 0f;

                Color baseCol = isTruePort ? new Color(1.00f, 0.165f, 0.165f, 1f) : new Color(0.133f, 1.00f, 0.40f, 1f);
                Color glowCol = isTruePort ? new Color(1.00f, 0.14f, 0.14f, 1f) : new Color(0.12f, 1.00f, 0.38f, 1f);
                Shader sh = Shader.Find("MarmosetUBER") ?? Shader.Find("Standard");
                Material navMat = new Material(sh)
                {
                    name = isTruePort ? "MAT_Alfa_NavLight_Port_Red" : "MAT_Alfa_NavLight_Stbd_Green"
                };
                if (navMat.HasProperty("_MainTex")) navMat.SetTexture("_MainTex", Texture2D.whiteTexture);
                if (navMat.HasProperty("_Color")) navMat.SetColor("_Color", baseCol);
                if (navMat.HasProperty("_SpecColor")) navMat.SetColor("_SpecColor", Color.white);
                if (navMat.HasProperty("_SpecInt")) navMat.SetFloat("_SpecInt", 0.6f);
                if (navMat.HasProperty("_Shininess")) navMat.SetFloat("_Shininess", 6.5f);
                if (navMat.HasProperty("_Illum")) navMat.SetTexture("_Illum", Texture2D.whiteTexture);
                if (navMat.HasProperty("_GlowColor")) navMat.SetColor("_GlowColor", glowCol);
                if (navMat.HasProperty("_GlowStrength")) navMat.SetFloat("_GlowStrength", 2.6f);
                if (navMat.HasProperty("_GlowStrengthNight")) navMat.SetFloat("_GlowStrengthNight", 3.0f);
                if (navMat.HasProperty("_EmissionColor")) navMat.SetColor("_EmissionColor", glowCol * 2.4f);
                navMat.EnableKeyword("MARMO_EMISSION");
                navMat.EnableKeyword("_EMISSION");
                _ownedRuntimeMaterials.Add(navMat);
                r.sharedMaterial = navMat;
            }
        }

        private void CreateDefaultFloodlights()
        {
            GameObject floodGroup = new GameObject("Alfa_Bow_Floodlights");
            floodGroup.transform.SetParent(transform, false);

            // USER-FIX-08: Aligned 1:1 with single exposed Port & Starboard bow cheek Alterra headlamps
            Vector3[] offsets = new[]
            {
                new Vector3(-3.36f, 1.35f, 26.38f),
                new Vector3(3.36f, 1.35f, 26.38f)
            };

            for (int i = 0; i < offsets.Length; i++)
            {
                GameObject go = new GameObject($"BowFloodlight_{i + 1}");
                go.transform.SetParent(floodGroup.transform, false);
                go.transform.localPosition = offsets[i];
                go.transform.localRotation = Quaternion.Euler(4f, i == 0 ? -5f : 5f, 0f);

                Light spot = go.AddComponent<Light>();
                spot.type = LightType.Spot;
                spot.color = new Color(0.84f, 0.96f, 1.0f);
                spot.intensity = 3.2f;
                spot.range = 140f;
                spot.spotAngle = 62f;
                spot.shadows = LightShadows.None;
                FloodlightSources.Add(spot);
            }
        }

        /// <summary>
        /// NEXT-39: Ensures AR_Dome_Screen's aft rim never pokes past the dark titanium transition collar
        /// (Z_u = 21.58..21.96 / Blender X = 8.04..8.42) onto the Port/Starboard Bridge wall edge (eliminates the Z=21.25 strip!).
        /// </summary>
        private void TrimProtrudingBridgeArDomeRim()
        {
            try
            {
                Transform domeTf = (Rig != null && Rig.ARDomeRenderer != null)
                    ? Rig.ARDomeRenderer.transform
                    : (Rig != null ? Rig.FindNode("AR_Dome_Screen") : transform.Find("AlfaSubModelRoot/AR_Dome_Screen"));
                if (domeTf == null) return;

                MeshFilter mf = domeTf.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) return;

                Vector3[] verts = mesh.vertices;
                if (verts == null || verts.Length == 0) return;

                Matrix4x4 toSub = transform.worldToLocalMatrix * domeTf.localToWorldMatrix;
                Matrix4x4 fromSub = toSub.inverse;
                bool modified = false;

                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 subPt = toSub.MultiplyPoint3x4(verts[i]);
                    if (subPt.z < 21.68f)
                    {
                        subPt.z = 21.68f;
                        verts[i] = fromSub.MultiplyPoint3x4(subPt);
                        modified = true;
                    }
                }

                if (modified)
                {
                    mesh.vertices = verts;
                    mesh.RecalculateBounds();
                }
            }
            catch { }
        }

        private Color ResolveWarmCabinLightColor(Light light)
        {
            if (light == null) return new Color(1.00f, 0.89f, 0.74f);
            string ln = light.gameObject.name.ToLowerInvariant();
            if (ln.Contains("keel4680"))
            {
                // Soft warm amber-gold accent matching 4680 gold collars without casting green spill into the warehouse
                return new Color(1.00f, 0.85f, 0.62f);
            }
            Vector3 subPos = transform.InverseTransformPoint(light.transform.position);
            if (subPos.z > 16.5f)
            {
                // Bridge Upper & Lower: soft warm ivory (~3500K)
                return new Color(1.00f, 0.91f, 0.78f);
            }
            if (subPos.y < -0.15f)
            {
                // Lower Torpedo Bay & KUKA Smart Warehouse: warm golden-white (~3350K)
                return new Color(1.00f, 0.88f, 0.72f);
            }
            // Scanner Room, 20m Living Hall, Reactor Bay, Airlock Vestibule & Prawn Bay: cozy Alterra warm white (~3400K)
            return new Color(1.00f, 0.89f, 0.74f);
        }

        private void CreateDefaultInteriorLights()
        {
            GameObject lightGroup = new GameObject("Alfa_Interior_LightingRig");
            lightGroup.transform.SetParent(transform, false);

            // NEXT-17: Unified cozy ~3350K-3500K Alterra warm-white / warm-amber cabin lighting across all compartments
            Color warmBridge = new Color(1.00f, 0.91f, 0.78f);
            Color warmCabin = new Color(1.00f, 0.89f, 0.74f);
            Color warmLower = new Color(1.00f, 0.88f, 0.72f);

            var specs = new (string name, Vector3 pos, Color col, float intensity, float range)[]
            {
                ("Light_Bridge_Upper", new Vector3(0f, 2.0f, 21.5f), warmBridge, 1.25f, 11f),
                ("Light_Bridge_Lower", new Vector3(0f, -0.8f, 21.5f), warmBridge, 1.08f, 10f),
                ("Light_Torpedo_Bay", new Vector3(0f, -0.5f, 13.0f), warmLower, 1.15f, 12f),
                ("Light_UpperHall_Fwd", new Vector3(0f, 2.2f, 3.0f), warmCabin, 1.35f, 14f),
                ("Light_UpperHall_Aft", new Vector3(0f, 2.2f, -7.0f), warmCabin, 1.35f, 14f),
                ("Light_Warehouse_Fwd", new Vector3(0f, -0.5f, 3.0f), warmLower, 1.28f, 14f),
                ("Light_Warehouse_Aft", new Vector3(0f, -0.5f, -7.0f), warmLower, 1.28f, 14f),
                ("Light_Reactor_Bay", new Vector3(0f, 1.45f, -15.6f), warmCabin, 1.12f, 13f),
                ("Light_Airlock_Vestibule", new Vector3(0f, 1.55f, -19.65f), warmCabin, 1.18f, 6.8f),
                ("Light_Prawn_Bay", new Vector3(0f, 1.4f, -23.0f), warmCabin, 1.25f, 12f)
            };

            foreach (var s in specs)
            {
                GameObject go = new GameObject(s.name);
                go.transform.SetParent(lightGroup.transform, false);
                go.transform.localPosition = s.pos;

                Light pt = go.AddComponent<Light>();
                pt.type = LightType.Point;
                pt.color = s.col;
                pt.intensity = s.intensity;
                pt.range = s.range;
                pt.shadows = LightShadows.None;

                InteriorLightSources.Add(pt);
                _originalLightColors[pt] = s.col;
                _originalLightIntensities[pt] = s.intensity;
            }
        }

        private void DiscoverPowerBridge()
        {
            _nuclearGrid = GetComponent<Modules.NuclearPowerGridSystem>() ?? GetComponentInChildren<Modules.NuclearPowerGridSystem>(true);
            _upgradeConsole = GetComponent<Modules.UpgradeConsoleSystem>() ?? GetComponentInChildren<Modules.UpgradeConsoleSystem>(true);
            _logisticsSystem = GetComponent<Modules.LogisticsArmSystem>() ?? GetComponentInChildren<Modules.LogisticsArmSystem>(true);
            _decoyLauncher = GetComponent<Modules.DecoyLauncherSystem>() ?? GetComponentInChildren<Modules.DecoyLauncherSystem>(true);
            if (_upgradeConsole != null)
            {
                _upgradeConsole.OnUpgradesRecalculated += SyncUpgradesFromConsole;
                _upgradeConsole.OnShieldStateChanged += OnExternalShieldChanged;
                SyncUpgradesFromConsole();
            }
        }

        private void SyncUpgradesFromConsole()
        {
            if (_upgradeConsole == null) return;
            EngineEfficiencyMultiplier = _upgradeConsole.EngineEfficiencyMultiplier;
            if (DamageFireSystem != null)
            {
                DamageFireSystem.FireSuppressionInstalled = _upgradeConsole.HasFireSuppression;
                DamageFireSystem.OnCrushDepthUpdated(_upgradeConsole.CurrentCrushDepth);
            }
        }

        private void OnExternalShieldChanged(bool active)
        {
            bool changed = ShieldActive != active;
            ShieldActive = active;
            if (DamageFireSystem != null && DamageFireSystem.SubLiveMixin != null)
            {
                DamageFireSystem.SubLiveMixin.shielded = active;
                DamageFireSystem.SubLiveMixin.invincible = active;
            }
            if (_officialHexShieldShell != null)
            {
                _officialHexShieldShell.SetActive(active);
            }
            if (!_syncingShield && changed)
            {
                PlayVoiceAlert(active ? AlfaVoiceAlert.ShieldActivated : AlfaVoiceAlert.ShieldDeactivated, true);
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            SyncPowerWithGridBridge();
            if (_rigInitialized && Time.unscaledTime >= _nextBridgeMountCheck)
            {
                _nextBridgeMountCheck = Time.unscaledTime + 5f;
                TryStartOfficialVanillaCyclopsBridgePanels();
            }
            UpdateEngineSpoolAndHeat(dt);
            UpdatePowerConsumption(dt);
            UpdateTransientNoise(dt);
            UpdateFloodAlarmStrobes();
            UpdateHydrostaticHullCreaks(dt);
            UpdateConningPeriscopeMast(dt);
            UpdateFloodlightVolumetricViewFade();
            UpdateSafeImeGuard();
            string hoveredTile = Time.unscaledTime - AlfaBridgeButtonTarget.LastHoverTime < 0.12f
                ? AlfaBridgeButtonTarget.LastHoveredTileKey : null;
            if (Time.unscaledTime >= _nextBridgeTileRefresh || hoveredTile != _lastBridgeHoveredTile)
            {
                _lastBridgeHoveredTile = hoveredTile;
                _nextBridgeTileRefresh = Time.unscaledTime + 0.05f;
                UpdateBridgeConsoleTilesVisuals();
            }
            _skySyncTimer += dt;
            if (_skySyncTimer >= 1.5f)
            {
                _skySyncTimer = 0f;
                SyncCoolOceanPorcelainSky(force: false);
            }
            HandlePilotHotkeys();
        }

        /// <summary>
        /// USER-FIX-102: Disables OS IME composition while the player is inside/piloting an Alfa submarine so
        /// WASD/hotkeys never get swallowed by Chinese/Japanese IME candidate windows, while immediately restoring
        /// IMECompositionMode.Auto whenever any text input field, Customization UI, Logistics UI, or DevConsole is open.
        /// </summary>
        private void UpdateSafeImeGuard()
        {
            if (_logisticsSystem == null)
            {
                _logisticsSystem = GetComponent<Modules.LogisticsArmSystem>();
            }

            bool playerInThisSub = Player.main != null &&
                                   (IsPiloting ||
                                    (InteriorController != null && InteriorController.IsPlayerInside) ||
                                    (ExternalCameras != null && ExternalCameras.IsViewingCamera));

            if (!playerInThisSub)
            {
                ReleaseImeGuardIfOwned();
                return;
            }

            bool textInputActive = (CustomizationSystem != null && CustomizationSystem.IsUIOpen) ||
                                   (_logisticsSystem != null && _logisticsSystem.IsUIOpen) ||
                                   GUIUtility.keyboardControl != 0 ||
                                   (DevConsole.instance != null && DevConsole.instance.state);

            if (!textInputActive)
            {
                try
                {
                    EventSystem es = EventSystem.current;
                    GameObject sel = es != null ? es.currentSelectedGameObject : null;
                    if (sel != null &&
                        (sel.GetComponent<InputField>() != null || sel.GetComponent<TMP_InputField>() != null))
                    {
                        textInputActive = true;
                    }
                }
                catch { }
            }

            if (textInputActive)
            {
                ReleaseImeGuardIfOwned();
            }
            else
            {
                _imeGuardOwner = this;
                try
                {
                    if (Input.imeCompositionMode != IMECompositionMode.Off)
                    {
                        Input.imeCompositionMode = IMECompositionMode.Off;
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Global text-input guard so tactical hotkeys ([F], [R], [Y], etc.) never fire while typing in SubName, Logistics search, DevConsole, or any TMP/uGUI InputField.
        /// </summary>
        public static bool IsAnyTextInputFocused()
        {
            if (GUIUtility.keyboardControl != 0 || (DevConsole.instance != null && DevConsole.instance.state))
            {
                return true;
            }
            for (int i = 0; i < ActiveSubmarines.Count; i++)
            {
                var sub = ActiveSubmarines[i];
                if (sub == null) continue;
                if ((sub.CustomizationSystem != null && sub.CustomizationSystem.IsUIOpen) ||
                    (sub._logisticsSystem != null && sub._logisticsSystem.IsUIOpen))
                {
                    return true;
                }
            }
            try
            {
                EventSystem es = EventSystem.current;
                GameObject sel = es != null ? es.currentSelectedGameObject : null;
                if (sel != null && (sel.GetComponent<InputField>() != null || sel.GetComponent<TMP_InputField>() != null))
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// GI1-16 / IT19-05 / GI4-20: Clones Subnautica's neutral cool-porcelain BaseInterior / Cyclops interiorSky
        /// (proven 10/10 cool Alterra silver-white on the -Y belly in iter_19/07 &amp; 64!) onto our exterior hull
        /// SkyApplier with Outdoors=true &amp; AffectedByDayNightCycle=true so:
        ///   - Top (+Y) preserves 100% underwater turquoise caustics &amp; directional sunlight (02/06/08),
        ///   - Belly (-Y) renders crisp cool Alterra porcelain matching vanilla Prawn Suit 1:1 (07/64/71, ZERO mustard!),
        ///   - Twilight/night (12) darkens authentically with DayNightCycle,
        ///   - Interior ceilings/walls stay on dedicated Alfa_InteriorSkyApplier (BaseInterior / SubRoot.interiorSky).
        /// </summary>
        private void SyncCoolOceanPorcelainSky(bool force)
        {
            try
            {
                SkyApplier sa = (Rig != null && Rig.SkyApplier != null) ? Rig.SkyApplier : GetComponent<SkyApplier>();
                if (sa == null) return;

                // Log live Exosuit vs MAT_Alterra_Hull_White full material & SkyApplier diff once Exosuit exists in scene
                if (!_loggedExosuitSkyDiff)
                {
                    Exosuit liveExo = FindObjectOfType<Exosuit>();
                    if (liveExo != null)
                    {
                        _loggedExosuitSkyDiff = true;
                        try
                        {
                            SkyApplier exoSa = liveExo.GetComponent<SkyApplier>() ?? liveExo.GetComponentInChildren<SkyApplier>(true);
                            string exoInfo = exoSa != null
                                ? $"anchor={exoSa.anchorSky},dyn={exoSa.dynamic},sky={(exoSa.applySky != null ? exoSa.applySky.name : "null")},cube={(exoSa.applySky != null && exoSa.applySky.SpecularCube != null ? exoSa.applySky.SpecularCube.name : "null")}"
                                : "noSkyApplier";
                            Renderer[] exoRends = liveExo.GetComponentsInChildren<Renderer>(true);
                            Material exoMat = null;
                            for (int ei = 0; ei < exoRends.Length && exoMat == null; ei++)
                            {
                                Material em = exoRends[ei] != null ? exoRends[ei].sharedMaterial : null;
                                if (em != null && em.shader != null && em.shader.name.IndexOf("Marmoset", StringComparison.OrdinalIgnoreCase) >= 0)
                                    exoMat = em;
                            }
                            string FmtMat(Material m) => m == null ? "null" :
                                $"name={m.name},kw=[{string.Join(",", m.shaderKeywords)}],col={(m.HasProperty("_Color") ? m.GetColor("_Color").ToString("F2") : "-")},spec={(m.HasProperty("_SpecColor") ? m.GetColor("_SpecColor").ToString("F2") : "-")},si={(m.HasProperty("_SpecInt") ? m.GetFloat("_SpecInt").ToString("F2") : "-")},sh={(m.HasProperty("_Shininess") ? m.GetFloat("_Shininess").ToString("F2") : "-")},fr={(m.HasProperty("_Fresnel") ? m.GetFloat("_Fresnel").ToString("F2") : "-")},iblN={(m.HasProperty("_IBLReductionAtNight") ? m.GetFloat("_IBLReductionAtNight").ToString("F2") : "-")},enL={(m.HasProperty("_EnableLighting") ? m.GetFloat("_EnableLighting").ToString("F2") : "-")}";
                            Material ourHull = null;
                            foreach (Renderer rr in GetComponentsInChildren<Renderer>(true))
                            {
                                if (rr == null || rr.sharedMaterials == null) continue;
                                foreach (Material mm in rr.sharedMaterials)
                                    if (mm != null && mm.name.IndexOf("Alterra_Hull_White", StringComparison.OrdinalIgnoreCase) >= 0) { ourHull = mm; break; }
                                if (ourHull != null) break;
                            }
                            Debug.Log($"[AlfaSky] IT21-05 Live Exosuit Diff: {exoInfo} | ExoMat({FmtMat(exoMat)}) || HullMat({FmtMat(ourHull)})");
                        }
                        catch { }
                    }
                }

                // USER-FIX-83: Fast zero-allocation exit once both SkyAppliers are bound (prevents scanning 900+ renderers
                // and calling RefreshDirtySky() every 1.5s while walking inside the submarine!)
                if (!force && _deepOceanNeutralSky != null && sa.applySky == _deepOceanNeutralSky &&
                    sa.anchorSky == Skies.Custom && _interiorSkyApplier != null &&
                    sa.renderers != null && sa.renderers.Length > 200 && Time.timeSinceLevelLoad > 12f)
                {
                    return;
                }

                // 1. Ensure dedicated Interior SkyApplier exists & resolves Subnautica's native BaseInterior / SubRoot.interiorSky
                Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
                var exteriorList = new List<Renderer>(renderers.Length);
                var interiorList = new List<Renderer>(renderers.Length);
                Color coolSpec = new Color(0.84f, 0.91f, 0.98f, 1f);

                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null) continue;
                    bool isInteriorMat = false;
                    Material[] mats = r.sharedMaterials;
                    if (mats != null)
                    {
                        for (int m = 0; m < mats.Length; m++)
                        {
                            Material mat = mats[m];
                            if (mat == null) continue;
                            string mn = mat.name;
                            if (mn.IndexOf("Alterra_Hull_White", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                // [A4-10] Respect CustomizationSystem.Channel0_PrimaryHull instead of overwriting back to default porcelain!
                                if (CustomizationSystem == null) CustomizationSystem = GetComponent<AlfaCustomizationSystem>();
                                Color primaryHullCol = CustomizationSystem != null
                                    ? CustomizationSystem.Channel0_PrimaryHull
                                    : new Color(0.76f, 0.82f, 0.89f, 1f);
                                if (mat.HasProperty("_Color")) mat.SetColor("_Color", primaryHullCol);
                                if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.88f, 0.94f, 1.00f, 1f));
                                if (mat.HasProperty("_SpecInt")) mat.SetFloat("_SpecInt", 0.72f);
                                if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 6.50f);
                                if (mat.HasProperty("_Fresnel")) mat.SetFloat("_Fresnel", 0.00f);
                                if (mat.HasProperty("_IBLReductionAtNight")) mat.SetFloat("_IBLReductionAtNight", 0.50f);
                            }
                            if (mn.IndexOf("Interior_White", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                mn.IndexOf("Deck_Grating", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                isInteriorMat = true;
                            }
                        }
                    }

                    string goName = r.gameObject.name;
                    bool forceExterior = goName.IndexOf("BlastGate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         goName.IndexOf("C16", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         goName.IndexOf("Prawn_Drop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         goName.IndexOf("Hull_Outer", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (isInteriorMat && !forceExterior) interiorList.Add(r);
                    else exteriorList.Add(r);
                }

                if (_interiorSkyApplier == null)
                {
                    Transform intSkyTf = transform.Find("Alfa_InteriorSkyApplier");
                    GameObject intSkyGo = intSkyTf != null ? intSkyTf.gameObject : new GameObject("Alfa_InteriorSkyApplier");
                    intSkyGo.transform.SetParent(transform, false);
                    _interiorSkyApplier = intSkyGo.GetComponent<SkyApplier>() ?? intSkyGo.AddComponent<SkyApplier>();
                }
                _interiorSkyApplier.renderers = interiorList.ToArray();
                _interiorSkyApplier.dynamic = false;
                if (_vanillaInteriorSkyTemplate != null)
                {
                    EnsureRuntimeInteriorSkyInstance(_vanillaInteriorSkyTemplate);
                }
                else
                {
                    _interiorSkyApplier.anchorSky = Skies.BaseInterior;
                    _interiorSkyApplier.SetSky(Skies.BaseInterior);
                    if (_interiorSkyApplier.applySky != null && _interiorSkyApplier.applySky != _runtimeInteriorSkyInstance)
                    {
                        EnsureRuntimeInteriorSkyInstance(_interiorSkyApplier.applySky);
                    }
                }
                if (_runtimeInteriorSkyInstance != null)
                {
                    _interiorSkyApplier.anchorSky = Skies.Custom;
                    _interiorSkyApplier.SetCustomSky(_runtimeInteriorSkyInstance);
                }
                _interiorSkyApplier.RefreshDirtySky();
                ApplyInteriorSkyBlackoutDimming(!HasPower, forceRefresh: true);

                // 2. IT23-01 (Iter 24 Gold Master): Bind dedicated Alfa705_DeepOceanNeutralSky backed by a procedurally
                //    synthesized 64x64 pure cool-ocean Cubemap + analytic L2 mset.SHEncoding (ZERO yellow/ochre sand in -Y!)
                //    with Outdoors=false (BiomeManager never overwrites it) & AffectedByDayNightCycle=true (Shot 12 twilight!).
                if (!force && _deepOceanNeutralSky != null && sa.applySky == _deepOceanNeutralSky &&
                    sa.anchorSky == Skies.Custom && sa.renderers != null && sa.renderers.Length == exteriorList.Count)
                {
                    return;
                }

                // Sample live outdoor biome sky strictly for Subnautica HDR/exposure/luminance calibration (NEVER its yellow SH/cube!)
                mset.Sky refSky = (sa.applySky != null && sa.applySky != _deepOceanNeutralSky)
                    ? sa.applySky
                    : FindReferenceOutdoorSky();

                bool hdrSpec = refSky != null ? refSky.HDRSpec : true;
                bool linearSpace = refSky != null ? refSky.LinearSpace : (QualitySettings.activeColorSpace == ColorSpace.Linear);
                EnsureDeepOceanNeutralCubemap(hdrSpec, linearSpace);

                if (_deepOceanNeutralSky == null)
                {
                    Transform existing = transform.Find("Alfa705_DeepOceanNeutralSky");
                    GameObject skyGo = existing != null ? existing.gameObject : new GameObject("Alfa705_DeepOceanNeutralSky");
                    skyGo.transform.SetParent(transform, false);
                    _deepOceanNeutralSky = skyGo.GetComponent<mset.Sky>() ?? skyGo.AddComponent<mset.Sky>();
                }

                _deepOceanNeutralSky.SpecularCube = _deepOceanNeutralCube;
                _deepOceanNeutralSky.SkyboxCube = _deepOceanNeutralCube;
                _deepOceanNeutralSky.Outdoors = false;
                _deepOceanNeutralSky.AffectedByDayNightCycle = true;
                _deepOceanNeutralSky.CustomSH = null;
                _deepOceanNeutralSky.HDRSky = refSky != null ? refSky.HDRSky : hdrSpec;
                _deepOceanNeutralSky.HDRSpec = hdrSpec;
                _deepOceanNeutralSky.LinearSpace = linearSpace;
                _deepOceanNeutralSky.AutoDetectColorSpace = refSky != null ? refSky.AutoDetectColorSpace : true;
                _deepOceanNeutralSky.MasterIntensity = refSky != null ? refSky.MasterIntensity : 1.0f;
                _deepOceanNeutralSky.SkyIntensity = refSky != null ? refSky.SkyIntensity : 1.0f;
                _deepOceanNeutralSky.DiffIntensity = refSky != null ? refSky.DiffIntensity : 1.0f;
                _deepOceanNeutralSky.SpecIntensity = refSky != null ? refSky.SpecIntensity : 1.0f;
                _deepOceanNeutralSky.CamExposure = refSky != null ? refSky.CamExposure : 1.0f;
                _deepOceanNeutralSky.DiffIntensityLM = refSky != null ? refSky.DiffIntensityLM : 1.0f;
                _deepOceanNeutralSky.SpecIntensityLM = refSky != null ? refSky.SpecIntensityLM : 1.0f;
                if (refSky != null)
                {
                    _deepOceanNeutralSky.exposures = refSky.exposures;
                    _deepOceanNeutralSky.exposuresLM = refSky.exposuresLM;
                    _deepOceanNeutralSky.skyMatrix = refSky.skyMatrix;
                    _deepOceanNeutralSky.invMatrix = refSky.invMatrix;
                }

                // Auto-calibrate SH brightness to Subnautica's active biome luminance while strictly locking pure cool ocean R<G<B!
                float lumScale = 1.0f;
                if (refSky != null && refSky.SH != null && refSky.SH.cBuffer != null && refSky.SH.cBuffer.Length > 0)
                {
                    Vector4 refC0 = refSky.SH.cBuffer[0];
                    float refLum = (refC0.x + refC0.y + refC0.z) / 3.0f;
                    if (refLum > 0.05f)
                    {
                        lumScale = Mathf.Clamp(refLum / 0.62f, 0.55f, 1.25f);
                    }
                }

                // Pure cool ocean vertical irradiance:
                //   +Y (dorsal): sunlit turquoise-white (0.76, 0.89, 0.99) -> preserves 0% blowout on Shot 06!
                //   -Y (belly):  cool deep-ocean slate-blue (0.42, 0.64, 0.78) -> ZERO yellow/ochre/olive forever!
                Vector3 eTop = new Vector3(0.76f, 0.89f, 0.99f) * lumScale;
                Vector3 eBot = new Vector3(0.42f, 0.64f, 0.78f) * lumScale;
                Vector3 eMid = 0.5f * (eTop + eBot);
                Vector3 eGrad = 0.5f * (eTop - eBot);

                if (_deepOceanNeutralSky.SH == null) _deepOceanNeutralSky.SH = new mset.SHEncoding();
                _deepOceanNeutralSky.SH.clearToBlack();
                // Divide by Marmoset's exact sEquationConstants[0]=0.2820948 (Y00) & [1]=0.4886025 (Y1,-1 = dir.y)
                const float invK0 = 1.0f / 0.2820948f;
                const float invK1 = 1.0f / 0.4886025f;
                _deepOceanNeutralSky.SH.c[0] = eMid.x * invK0;
                _deepOceanNeutralSky.SH.c[1] = eMid.y * invK0;
                _deepOceanNeutralSky.SH.c[2] = eMid.z * invK0;
                _deepOceanNeutralSky.SH.c[3] = eGrad.x * invK1;
                _deepOceanNeutralSky.SH.c[4] = eGrad.y * invK1;
                _deepOceanNeutralSky.SH.c[5] = eGrad.z * invK1;
                _deepOceanNeutralSky.SH.copyToBuffer();

                _deepOceanNeutralSky.Dirty = true;
                try { _deepOceanNeutralSky.ManagedUpdate(); } catch { }
                _deepOceanNeutralSky.SH.copyToBuffer();

                sa.renderers = exteriorList.ToArray();
                sa.dynamic = false;
                sa.anchorSky = Skies.Custom;
                sa.SetCustomSky(_deepOceanNeutralSky);
                sa.RefreshDirtySky();
                for (int i = 0; i < exteriorList.Count; i++)
                {
                    Renderer r = exteriorList[i];
                    if (r != null)
                    {
                        try { _deepOceanNeutralSky.Apply(r, 0); } catch { }
                    }
                }

                if (!_loggedCoolOceanSky)
                {
                    _loggedCoolOceanSky = true;
                    Vector4 b0 = _deepOceanNeutralSky.SH.cBuffer[0];
                    Vector4 b1 = _deepOceanNeutralSky.SH.cBuffer[1];
                    Debug.Log($"[AlfaSky] IT23-01 Alfa705_DeepOceanNeutralSky active (ref='{(refSky != null ? refSky.name : "default")}', HDRSpec={hdrSpec}, lumScale={lumScale:F2}, SH0=({b0.x:F2},{b0.y:F2},{b0.z:F2}), SH1=({b1.x:F2},{b1.y:F2},{b1.z:F2}), IntSplit={interiorList.Count}/{exteriorList.Count})");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AlfaSky] Non-fatal CoolOceanPorcelainSky sync warning: {ex.Message}");
            }
        }

        private mset.Sky FindReferenceOutdoorSky()
        {
            mset.Sky[] skies = FindObjectsOfType<mset.Sky>();
            mset.Sky fallback = null;
            for (int i = 0; i < skies.Length; i++)
            {
                mset.Sky sk = skies[i];
                if (sk == null || sk == _deepOceanNeutralSky || sk == _vanillaInteriorSkyTemplate) continue;
                if (fallback == null) fallback = sk;
                if (sk.Outdoors && sk.SpecularCube != null) return sk;
            }
            return fallback;
        }

        private void EnsureDeepOceanNeutralCubemap(bool hdrRgbM, bool linearSpace)
        {
            if (_deepOceanNeutralCube != null && _deepOceanCubeHdrEncoded == hdrRgbM) return;
            if (_deepOceanNeutralCube != null) Destroy(_deepOceanNeutralCube);

            const int size = 64;
            _deepOceanNeutralCube = new Cubemap(size, TextureFormat.RGBA32, true)
            {
                name = "Alfa705_DeepOceanNeutralCube",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _deepOceanCubeHdrEncoded = hdrRgbM;

            Color topCol = new Color(0.84f, 0.94f, 1.00f, 1f);
            Color eqCol  = new Color(0.56f, 0.78f, 0.88f, 1f);
            Color botCol = new Color(0.28f, 0.48f, 0.62f, 1f);

            CubemapFace[] faces = new[]
            {
                CubemapFace.PositiveX, CubemapFace.NegativeX,
                CubemapFace.PositiveY, CubemapFace.NegativeY,
                CubemapFace.PositiveZ, CubemapFace.NegativeZ
            };
            Color[] pixels = new Color[size * size];

            for (int fi = 0; fi < faces.Length; fi++)
            {
                CubemapFace face = faces[fi];
                for (int py = 0; py < size; py++)
                {
                    float v = ((py + 0.5f) / size) * 2f - 1f;
                    for (int px = 0; px < size; px++)
                    {
                        float u = ((px + 0.5f) / size) * 2f - 1f;
                        Vector3 dir;
                        switch (face)
                        {
                            case CubemapFace.PositiveX: dir = new Vector3( 1f, -v, -u); break;
                            case CubemapFace.NegativeX: dir = new Vector3(-1f, -v,  u); break;
                            case CubemapFace.PositiveY: dir = new Vector3( u,  1f,  v); break;
                            case CubemapFace.NegativeY: dir = new Vector3( u, -1f, -v); break;
                            case CubemapFace.PositiveZ: dir = new Vector3( u, -v,  1f); break;
                            default:                    dir = new Vector3(-u, -v, -1f); break;
                        }
                        dir.Normalize();

                        Color c = dir.y >= 0f
                            ? Color.Lerp(eqCol, topCol, Mathf.SmoothStep(0f, 1f, dir.y))
                            : Color.Lerp(eqCol, botCol, Mathf.SmoothStep(0f, 1f, -dir.y));

                        // Subtle sunlit zenith glint for crisp underwater specular highlights on top strakes
                        if (dir.y > 0.72f)
                        {
                            float g = Mathf.SmoothStep(0.72f, 1.0f, dir.y) * 0.14f;
                            c.r = Mathf.Clamp01(c.r + g * 0.85f);
                            c.g = Mathf.Clamp01(c.g + g * 0.95f);
                            c.b = Mathf.Clamp01(c.b + g * 1.00f);
                        }

                        if (hdrRgbM)
                        {
                            // Exact Marmoset RGBM encoding (maxRange = 6.0)
                            float r = linearSpace ? Mathf.LinearToGammaSpace(c.r) : c.r;
                            float g = linearSpace ? Mathf.LinearToGammaSpace(c.g) : c.g;
                            float b = linearSpace ? Mathf.LinearToGammaSpace(c.b) : c.b;
                            float maxCh = Mathf.Max(r, Mathf.Max(g, b));
                            float m = Mathf.Clamp(maxCh / 6.0f, 1f / 255f, 1.0f);
                            m = Mathf.Ceil(m * 255f) / 255f;
                            float denom = Mathf.Max(m * 6.0f, 1e-4f);
                            pixels[py * size + px] = new Color(r / denom, g / denom, b / denom, m);
                        }
                        else
                        {
                            pixels[py * size + px] = c;
                        }
                    }
                }
                _deepOceanNeutralCube.SetPixels(pixels, face, 0);
            }

            _deepOceanNeutralCube.Apply(updateMipmaps: true, makeNoLongerReadable: false);
        }

        private void UpdateFloodAlarmStrobes()
        {
            if (_floodAlarmStrobeLights.Count == 0) return;
            bool emergency = HasPower && (
                SilentRunning ||
                (DamageFireSystem != null && (DamageFireSystem.IsAbandonShipActive || DamageFireSystem.ActiveFireCount > 0 || DamageFireSystem.ActiveBreachCount > 0)));

            float pulse = emergency ? (0.45f + 0.55f * Mathf.Abs(Mathf.Sin(Time.time * 4.5f))) : 0f;
            for (int i = 0; i < _floodAlarmStrobeLights.Count; i++)
            {
                Light l = _floodAlarmStrobeLights[i];
                if (l == null) continue;
                l.enabled = emergency;
                if (emergency)
                {
                    l.color = new Color(1.0f, 0.08f, 0.08f);
                    l.intensity = 1.65f * pulse;
                }
            }
        }

        private void LateUpdate()
        {
            // VIS5-05b: Re-assert crimson MaterialPropertyBlock on Cyclops_HoloStatus_Integrity_Bar AFTER NuclearPowerGridSystem.Update()
            // so 100% of the horizontal bar stays deep crimson during Silent Running (never overwritten back to green!).
            bool redAlert = HasPower && (SilentRunning || (DamageFireSystem != null && DamageFireSystem.IsAbandonShipActive));
            if (redAlert && IntegrityBarRenderers.Count > 0)
            {
                ApplyIntegrityBarSilentOverride(true);
            }
        }

        private void ApplyIntegrityBarSilentOverride(bool redAlert)
        {
            if (IntegrityBarRenderers.Count == 0) return;
            if (redAlert)
            {
                if (_integrityCrimsonMpb == null) _integrityCrimsonMpb = new MaterialPropertyBlock();
                Color crimson = new Color(0.95f, 0.05f, 0.06f, 1f);
                _integrityCrimsonMpb.SetColor("_Color", crimson);
                _integrityCrimsonMpb.SetColor("_GlowColor", crimson);
                _integrityCrimsonMpb.SetColor("_EmissionColor", crimson * 1.45f);
                _integrityCrimsonMpb.SetFloat("_GlowStrength", 1.45f);
                _integrityCrimsonMpb.SetFloat("_GlowStrengthNight", 1.55f);

                for (int i = 0; i < IntegrityBarRenderers.Count; i++)
                {
                    Renderer r = IntegrityBarRenderers[i];
                    if (r != null) r.SetPropertyBlock(_integrityCrimsonMpb);
                }
            }
            else
            {
                for (int i = 0; i < IntegrityBarRenderers.Count; i++)
                {
                    Renderer r = IntegrityBarRenderers[i];
                    if (r != null) r.SetPropertyBlock(null);
                }
            }
        }

        private void SyncPowerWithGridBridge()
        {
            if (_nuclearGrid == null) return;
            if (_nuclearGrid.MaxEnergy > 1f)
            {
                CurrentEnergy = _nuclearGrid.CurrentEnergy;
                MaxEnergy = _nuclearGrid.MaxEnergy;
            }
        }

        private void UpdateEngineSpoolAndHeat(float dt)
        {
            float targetSpool = (EngineRunning && HasPower) ? 1f : 0f;
            EngineSpool = Mathf.MoveTowards(EngineSpool, targetSpool, dt * 0.5f);

            bool movingFast = PumpJetController != null && PumpJetController.CurrentThrottleMagnitude > 0.25f;
            if (EngineRunning && HasPower && SpeedMode == AlfaSpeedMode.AheadFlank && movingFast)
            {
                EngineHeat = Mathf.Clamp(EngineHeat + FlankHeatRate * dt, 0f, 100f);
                if (EngineHeat >= 75f && EngineHeat < 95f)
                {
                    PlayVoiceAlert(AlfaVoiceAlert.OverheatWarning);
                }
                else if (EngineHeat >= 99f && Time.time - _lastOverheatFireTime > 12f)
                {
                    _lastOverheatFireTime = Time.time;
                    if (DamageFireSystem != null)
                    {
                        DamageFireSystem.SpawnInteriorFire(4); // Reactor corridor fire
                    }
                }
            }
            else
            {
                EngineHeat = Mathf.Clamp(EngineHeat - CoolRate * dt, 0f, 100f);
            }
        }

        private void UpdatePowerConsumption(float dt)
        {
            float drain = 0f;

            if (SilentRunning)
            {
                float silentRate = (_upgradeConsole != null && _upgradeConsole.HasAnechoicCoating) ? 2.0f : 5.0f;
                drain += silentRate * dt;
            }
            // [A4-07] Single-track shield power drain: UpgradeConsoleSystem drains ShieldEnergyPerSecond (50/s);
            // only fall back to 28/s here if UpgradeConsoleSystem is absent (eliminates 28+50=78/s double drain!).
            if (ShieldActive && _upgradeConsole == null)
            {
                drain += 28.0f * dt;
            }
            if (EngineRunning && PumpJetController != null)
            {
                float throttle = PumpJetController.CurrentThrottleMagnitude;
                if (throttle > 0.02f)
                {
                    float modeRate = SpeedMode == AlfaSpeedMode.AheadSlow ? 1.2f
                        : SpeedMode == AlfaSpeedMode.AheadStandard ? 3.0f
                        : 9.5f;
                    drain += modeRate * throttle * Mathf.Clamp(EngineEfficiencyMultiplier, 0.25f, 2f) * dt;
                }
            }

            if (drain > 0f)
            {
                ConsumeEnergy(drain);
            }

            bool hasPowerNow = HasPower;
            if (!hasPowerNow && _hadPowerLastFrame)
            {
                // [A4-03 / B4-01] 0% total blackout: automatically shut down main cabin lighting & propulsion engine
                // (retaining faint emergency dim light inside the hull) and remember prior state for automatic recovery!
                _wasEngineRunningBeforeBlackout = EngineRunning;
                _wasInteriorLightsOnBeforeBlackout = InteriorLightsOn;
                if (SilentRunning) SetSilentRunning(false, false);
                if (ShieldActive) SetShieldActive(false);
                if (EngineRunning)
                {
                    EngineRunning = false;
                    OnEngineStateChanged?.Invoke(false);
                }
                if (InteriorLightsOn)
                {
                    InteriorLightsOn = false;
                }
                ApplyLightingState();
                PlayVoiceAlert(AlfaVoiceAlert.NoPower, true);
            }
            else if (hasPowerNow && !_hadPowerLastFrame)
            {
                if (_wasInteriorLightsOnBeforeBlackout && !InteriorLightsOn)
                {
                    InteriorLightsOn = true;
                }
                if (_wasEngineRunningBeforeBlackout && !EngineRunning)
                {
                    SetEngineRunning(true, false);
                }
                ApplyLightingState();
            }
            else if (hasPowerNow && PowerPercent < 0.15f && Time.time - _lastLowPowerWarnTime > 45f)
            {
                _lastLowPowerWarnTime = Time.time;
                PlayVoiceAlert(AlfaVoiceAlert.LowPower);
            }

            _hadPowerLastFrame = hasPowerNow;
        }

        private void UpdateTransientNoise(float dt)
        {
            if (_transientNoiseTimer > 0f)
            {
                _transientNoiseTimer -= dt;
                if (_transientNoiseTimer <= 0f)
                {
                    _transientNoiseBoost = 0f;
                }
            }
        }

        private void HandlePilotHotkeys()
        {
            if (!IsPiloting) return;

            bool inExtCam = ExternalCameras != null && ExternalCameras.IsViewingCamera;
            bool uiBlockingMouse = (Player.main != null && Player.main.GetPDA() != null && Player.main.GetPDA().isOpen) ||
                                   (DevConsole.instance != null && DevConsole.instance.state) ||
                                   (CustomizationSystem != null && CustomizationSystem.IsUIOpen) ||
                                   (_logisticsSystem != null && _logisticsSystem.IsUIOpen);

            // [B3-03] Smooth mouse scroll-wheel gear shifting (Slow <-> Standard <-> Flank, 0.25s debounce)
            // + middle-mouse quick active AESA sonar trigger when not viewing external cameras!
            if (!inExtCam && !uiBlockingMouse)
            {
                float scroll = Input.mouseScrollDelta.y;
                if (Mathf.Abs(scroll) < 0.01f)
                {
                    try { scroll = Input.GetAxisRaw("Mouse ScrollWheel"); } catch { }
                }

                if (Mathf.Abs(scroll) > 0.02f && Time.unscaledTime - _lastScrollGearShiftTime >= 0.25f)
                {
                    if (scroll > 0f && SpeedMode < AlfaSpeedMode.AheadFlank)
                    {
                        _lastScrollGearShiftTime = Time.unscaledTime;
                        AlfaSpeedMode nextMode = SpeedMode == AlfaSpeedMode.AheadSlow
                            ? AlfaSpeedMode.AheadStandard
                            : AlfaSpeedMode.AheadFlank;
                        AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                        SetSpeedMode(nextMode, true);
                    }
                    else if (scroll < 0f && SpeedMode > AlfaSpeedMode.AheadSlow)
                    {
                        _lastScrollGearShiftTime = Time.unscaledTime;
                        AlfaSpeedMode prevMode = SpeedMode == AlfaSpeedMode.AheadFlank
                            ? AlfaSpeedMode.AheadStandard
                            : AlfaSpeedMode.AheadSlow;
                        AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                        SetSpeedMode(prevMode, true);
                    }
                }

                if (Input.GetMouseButtonDown(2) && ARDomeController != null)
                {
                    ARDomeController.TriggerAesaSonarPulse();
                }
            }

            if (Input.GetKeyDown(KeyCode.Alpha1)) SetSpeedMode(AlfaSpeedMode.AheadSlow);
            else if (Input.GetKeyDown(KeyCode.Alpha2)) SetSpeedMode(AlfaSpeedMode.AheadStandard);
            else if (Input.GetKeyDown(KeyCode.Alpha3)) SetSpeedMode(AlfaSpeedMode.AheadFlank);
            else if (Input.GetKeyDown(KeyCode.R)) ToggleEngine();
            else if (Input.GetKeyDown(KeyCode.X)) ToggleSilentRunning();
            else if (Input.GetKeyDown(KeyCode.L)) ToggleFloodlights();
            else if (Input.GetKeyDown(KeyCode.I)) ToggleInteriorLights();
            else if (Input.GetKeyDown(KeyCode.H)) SoundHorn();
            else if (Input.GetKeyDown(KeyCode.G) && ARDomeController != null) ARDomeController.TriggerAesaSonarPulse();
            else if (Input.GetKeyDown(KeyCode.V) && ExternalCameras != null)
            {
                if (ExternalCameras.IsViewingCamera) ExternalCameras.ExitCameraView();
                else ExternalCameras.EnterCameraView(0);
            }
            else if (Input.GetKeyDown(KeyCode.K)) ToggleShield();
            else if (Input.GetKeyDown(KeyCode.J))
            {
                if (_decoyLauncher == null) _decoyLauncher = GetComponent<Modules.DecoyLauncherSystem>();
                if (_decoyLauncher != null && _decoyLauncher.LaunchDecoy())
                {
                    PlayVoiceAlert(AlfaVoiceAlert.DecoyDeployed, true);
                }
            }
            else if ((Input.GetKeyDown(KeyCode.T) || (!inExtCam && Input.GetMouseButtonDown(0))) && !uiBlockingMouse && !IsAnyTextInputFocused())
            {
                FirePilotTorpedo();
            }
        }

        internal void FirePilotTorpedo() => GetComponent<Modules.RevolverTorpedoSystem>()?.FireNext();

        // ==================== PUBLIC CONTROL API (Also callable by InGameTestHarness) ====================

        public void SetEngineRunning(bool running, bool playVoice = true)
        {
            if (running && !HasPower)
            {
                if (playVoice) PlayVoiceAlert(AlfaVoiceAlert.NoPower, true);
                return;
            }
            if (EngineRunning == running) return;
            EngineRunning = running;
            ApplyLightingState();
            OnEngineStateChanged?.Invoke(EngineRunning);
            if (playVoice)
            {
                PlayVoiceAlert(EngineRunning ? AlfaVoiceAlert.EnginePowerUp : AlfaVoiceAlert.EnginePowerDown, true);
            }
        }

        public void ToggleEngine() => SetEngineRunning(!EngineRunning);

        public void SetSpeedMode(AlfaSpeedMode mode, bool playVoice = true)
        {
            SpeedMode = mode;
            OnSpeedModeChanged?.Invoke(SpeedMode);
            if (playVoice)
            {
                AlfaVoiceAlert alert = mode == AlfaSpeedMode.AheadSlow ? AlfaVoiceAlert.AheadSlow
                    : mode == AlfaSpeedMode.AheadStandard ? AlfaVoiceAlert.AheadStandard
                    : AlfaVoiceAlert.AheadFlank;
                PlayVoiceAlert(alert, true);
            }
        }

        public float GetSpeedMultiplier()
        {
            if (!EngineRunning || !HasPower) return 0f;
            switch (SpeedMode)
            {
                case AlfaSpeedMode.AheadSlow: return 0.45f * EngineSpool;
                case AlfaSpeedMode.AheadStandard: return 1.0f * EngineSpool;
                case AlfaSpeedMode.AheadFlank: return 1.55f * EngineSpool;
                default: return 1.0f * EngineSpool;
            }
        }

        public void SetSilentRunning(bool enabled, bool playVoice = true)
        {
            if (enabled && !HasPower) return;
            bool wasSilent = SilentRunning;
            SilentRunning = enabled;
            if (enabled && ARDomeController != null)
            {
                ARDomeController.CancelSonarPulseVisual();
            }
            ApplyLightingState();
            if (InteriorController != null && InteriorController.IsPlayerInside &&
                (ExternalCameras == null || !ExternalCameras.IsViewingCamera))
            {
                AlfaInteriorController.ApplyCameraDryState(true);
            }
            OnSilentRunningChanged?.Invoke(SilentRunning);
            if (playVoice)
            {
                if (enabled)
                {
                    PlayVoiceAlert(AlfaVoiceAlert.SilentRunning, true);
                }
                else if (wasSilent)
                {
                    EnsureExtraLocalizationKeys();
                    AlfaSoundscapeHarvester.PostCustomSubtitle("Alfa_Sub_SilentOff", 1.5f);
                }
            }
        }

        public void ToggleSilentRunning() => SetSilentRunning(!SilentRunning);

        public void SetFloodlights(bool on)
        {
            FloodlightsOn = on;
            ApplyLightingState();
        }

        public void ToggleFloodlights() => SetFloodlights(!FloodlightsOn);

        public void SetInteriorLights(bool on)
        {
            if (!HasPower)
            {
                _wasInteriorLightsOnBeforeBlackout = on;
                InteriorLightsOn = false;
                ApplyLightingState();
                return;
            }
            InteriorLightsOn = on;
            ApplyLightingState();
        }

        public void ToggleInteriorLights() => SetInteriorLights(!InteriorLightsOn);

        public void SetShieldActive(bool active)
        {
            if (_upgradeConsole == null)
            {
                _upgradeConsole = GetComponent<Modules.UpgradeConsoleSystem>() ?? GetComponentInChildren<Modules.UpgradeConsoleSystem>(true);
            }

            if (active)
            {
                if (!HasPower)
                {
                    PlayVoiceAlert(AlfaVoiceAlert.NoPower, true);
                    return;
                }
                if (_upgradeConsole != null && !_upgradeConsole.HasShieldModule)
                {
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "Hull Shield requires Shield Generator Module.",
                        "船体能量护盾需要安装能量护盾发生器模块。", "Для защиты корпуса требуется модуль генератора щита."));
                    return;
                }
            }

            bool prevShield = ShieldActive;
            if (_upgradeConsole != null && !_syncingShield)
            {
                _syncingShield = true;
                try
                {
                    bool actual = _upgradeConsole.SetShieldActive(active);
                    ShieldActive = actual;
                }
                finally
                {
                    _syncingShield = false;
                }
            }
            else
            {
                ShieldActive = active;
                if (ShieldActive)
                {
                    _upgradeConsole?.RepelNearbyLavaLarvae();
                }
            }

            if (DamageFireSystem != null && DamageFireSystem.SubLiveMixin != null)
            {
                DamageFireSystem.SubLiveMixin.shielded = ShieldActive;
                DamageFireSystem.SubLiveMixin.invincible = ShieldActive;
            }
            if (_officialHexShieldShell != null)
            {
                _officialHexShieldShell.SetActive(ShieldActive);
            }
            if (prevShield != ShieldActive)
            {
                PlayVoiceAlert(ShieldActive ? AlfaVoiceAlert.ShieldActivated : AlfaVoiceAlert.ShieldDeactivated, true);
            }
        }

        public void ToggleShield() => SetShieldActive(!ShieldActive);

        public void SoundHorn()
        {
            _lastHornTime = Time.unscaledTime;
            InjectTransientNoise(0.85f, 3.0f);
            PlayFmodEventOneShot("event:/sub/cyclops/horn", transform.position, 1.0f);
            OnHornSounded?.Invoke();
        }

        internal static void PlayFmodEventOneShot(string eventPath, Vector3 position, float volume)
        {
            if (string.IsNullOrEmpty(eventPath)) return;
            try
            {
                if (!_fmodEventValidCache.TryGetValue(eventPath, out bool valid))
                {
                    FMOD.RESULT res = FMODUnity.RuntimeManager.StudioSystem.getEvent(eventPath, out FMOD.Studio.EventDescription desc);
                    valid = (res == FMOD.RESULT.OK && desc.isValid());
                    _fmodEventValidCache[eventPath] = valid;
                }
                if (!valid) return;

                FMODAsset asset = ScriptableObject.CreateInstance<FMODAsset>();
                asset.path = eventPath;
                FMODUWE.PlayOneShot(asset, position, volume);
                Destroy(asset);
            }
            catch
            {
                // Safe fallback if FMOD bank unavailable
            }
        }

        /// <summary>
        /// Generates a soft radial circle texture so runtime bubble/fire particles look organic (zero magenta squares).
        /// </summary>
        internal static Texture2D GetSoftParticleTexture()
        {
            if (_softParticleTexture != null) return _softParticleTexture;

            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Alfa705_SoftParticleTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            float half = (size - 1) * 0.5f;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float dy = (y - half) / half;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    // Smooth radial bubble falloff with subtle rim highlight
                    float alpha = a * a * (0.85f + 0.15f * Mathf.Sin(r * Mathf.PI));
                    byte ab = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255f), 0, 255);
                    pixels[y * size + x] = new Color32(255, 255, 255, ab);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            _softParticleTexture = tex;
            return _softParticleTexture;
        }

        /// <summary>
        /// Creates a guaranteed valid Subnautica-compatible particle material (never null, never magenta error shader).
        /// </summary>
        internal static Material CreateSafeParticleMaterial(string matName, Color tint, bool additive = false)
        {
            Shader shader = additive
                ? (Shader.Find("Particles/Additive")
                   ?? Shader.Find("Legacy Shaders/Particles/Additive")
                   ?? Shader.Find("Particles/Alpha Blended")
                   ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended")
                   ?? Shader.Find("Sprites/Default")
                   ?? Shader.Find("UI/Default")
                   ?? Shader.Find("MarmosetUBER"))
                : (Shader.Find("Particles/Alpha Blended")
                   ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended")
                   ?? Shader.Find("Sprites/Default")
                   ?? Shader.Find("UI/Default")
                   ?? Shader.Find("MarmosetUBER"));

            Material mat = new Material(shader) { name = matName };
            Texture2D tex = GetSoftParticleTexture();
            mat.mainTexture = tex;
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", tint);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            return mat;
        }

        /// <summary>
        /// Creates a guaranteed valid Subnautica-compatible solid/emissive mesh material (never null, never pink).
        /// </summary>
        internal static Material CreateSafeMeshMaterial(string matName, Color color, bool transparent = false, float glowStrength = 0f)
        {
            Shader shader = transparent
                ? (Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("MarmosetUBER"))
                : (Shader.Find("MarmosetUBER") ?? Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default"));

            Material mat = new Material(shader) { name = matName };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (glowStrength > 0.01f)
            {
                if (mat.HasProperty("_GlowColor")) mat.SetColor("_GlowColor", color);
                if (mat.HasProperty("_GlowStrength")) mat.SetFloat("_GlowStrength", glowStrength);
                if (mat.HasProperty("_GlowStrengthNight")) mat.SetFloat("_GlowStrengthNight", glowStrength);
                if (mat.HasProperty("_EmissionColor"))
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.SetColor("_EmissionColor", color * glowStrength);
                }
            }
            return mat;
        }

        public void InjectTransientNoise(float boost, float durationSeconds)
        {
            _transientNoiseBoost = Mathf.Max(_transientNoiseBoost, boost);
            _transientNoiseTimer = Mathf.Max(_transientNoiseTimer, durationSeconds);
        }

        /// <summary>
        /// Normalized acoustic noise level in [0..1.5], honoring engine state, speed mode,
        /// Silent Running 0.2x attenuation, and transient spikes (horn/weapons).
        /// </summary>
        public float GetCurrentNoiseLevel()
        {
            float baseNoise = 0f;
            if (EngineRunning && HasPower)
            {
                float throttle = PumpJetController != null ? Mathf.Max(0.15f, PumpJetController.CurrentThrottleMagnitude) : 0.25f;
                float modeFactor = SpeedMode == AlfaSpeedMode.AheadSlow ? 0.28f
                    : SpeedMode == AlfaSpeedMode.AheadStandard ? 0.60f
                    : 1.0f;
                baseNoise = modeFactor * throttle * EngineSpool;
            }

            if (SilentRunning)
            {
                baseNoise *= 0.2f;
            }

            return Mathf.Clamp(baseNoise + _transientNoiseBoost, 0f, 1.5f);
        }

        public float GetNoiseRadiusMeters()
        {
            float radius = Mathf.Lerp(6f, BaseNoiseRadius, Mathf.Clamp01(GetCurrentNoiseLevel()));
            if (_upgradeConsole != null && _upgradeConsole.HasAnechoicCoating)
            {
                radius *= 0.65f;
            }
            return radius;
        }

        public bool ConsumeEnergy(float amount)
        {
            if (amount <= 0f) return true;
            if (_nuclearGrid != null)
            {
                float consumed = _nuclearGrid.ConsumeEnergy(amount, false);
                SyncPowerWithGridBridge();
                return consumed > 0f || HasPower;
            }

            if (CurrentEnergy <= 0f) return false;
            CurrentEnergy = Mathf.Max(0f, CurrentEnergy - amount);
            return CurrentEnergy > 0f;
        }

        public float AddEnergy(float amount)
        {
            if (amount <= 0f) return 0f;
            if (_nuclearGrid != null)
            {
                float added = _nuclearGrid.AddEnergy(amount);
                SyncPowerWithGridBridge();
                return added;
            }

            float before = CurrentEnergy;
            CurrentEnergy = Mathf.Min(MaxEnergy, CurrentEnergy + amount);
            return CurrentEnergy - before;
        }

        public void ApplyLightingState()
        {
            if (!_rigInitialized && FloodlightSources.Count == 0 && InteriorLightSources.Count == 0)
            {
                DiscoverLightingAndRig();
            }

            bool powered = HasPower;
            bool abandonFlash = DamageFireSystem != null && DamageFireSystem.IsAbandonShipActive;
            bool floodActive = powered && FloodlightsOn && !SilentRunning;

            // Delegate to AlfaSubRig's native visual toggles first so MarmosetUBER emissives & rig light groups stay in sync
            if (Rig != null)
            {
                Rig.SetFloodlightsEnabled(floodActive);
                Rig.SetInteriorLightsEnabled(powered && InteriorLightsOn && !SilentRunning && !abandonFlash);
                Rig.SetSilentRunningVisuals(powered && (SilentRunning || abandonFlash));

                if (Rig.PrawnBayCausticLight != null)
                {
                    Rig.PrawnBayCausticLight.enabled = powered && !SilentRunning;
                }
                if (Rig.ReactorCherenkovLight != null)
                {
                    Rig.ReactorCherenkovLight.enabled = true;
                    Rig.ReactorCherenkovLight.intensity = !powered ? 0.06f : (SilentRunning ? 0.22f : 0.45f);
                }
            }

            // Exterior bow floodlights, 40m volumetric cones & suspended plankton motes
            foreach (Light fl in FloodlightSources)
            {
                if (fl == null) continue;
                fl.enabled = floodActive;
            }
            for (int i = 0; i < _volumetricBeamCones.Count; i++)
            {
                if (_volumetricBeamCones[i] != null) _volumetricBeamCones[i].enabled = floodActive;
            }
            for (int i = 0; i < _floodlightPlanktonFX.Count; i++)
            {
                ParticleSystem ps = _floodlightPlanktonFX[i];
                if (ps == null) continue;
                ParticleSystemRenderer psr = ps.GetComponent<ParticleSystemRenderer>();
                if (floodActive)
                {
                    if (psr != null) psr.enabled = true;
                    if (!ps.isPlaying) ps.Play(true);
                }
                else
                {
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    if (psr != null) psr.enabled = false;
                }
            }

            // [B1-04 + A1-06] Zero exterior white/cyan glow leak during Floodlights Off, Silent Running, or 0% Blackout!
            Color floodLensOnCol = new Color(0.95f, 0.98f, 1.0f, 1f);
            Color floodLensGlowCol = new Color(0.92f, 0.98f, 1.0f, 1f);
            Color floodLensOffCol = new Color(0.08f, 0.10f, 0.13f, 1f);
            for (int i = 0; i < _floodlightEmissiveMats.Count; i++)
            {
                Material fm = _floodlightEmissiveMats[i];
                if (fm == null) continue;
                if (floodActive)
                {
                    if (fm.HasProperty("_Color")) fm.SetColor("_Color", floodLensOnCol);
                    if (fm.HasProperty("_GlowColor")) fm.SetColor("_GlowColor", floodLensGlowCol);
                    if (fm.HasProperty("_GlowStrength")) fm.SetFloat("_GlowStrength", 2.4f);
                    if (fm.HasProperty("_GlowStrengthNight")) fm.SetFloat("_GlowStrengthNight", 2.8f);
                    if (fm.HasProperty("_EmissionColor")) fm.SetColor("_EmissionColor", floodLensGlowCol * 2.4f);
                }
                else
                {
                    if (fm.HasProperty("_Color")) fm.SetColor("_Color", floodLensOffCol);
                    if (fm.HasProperty("_GlowColor")) fm.SetColor("_GlowColor", Color.black);
                    if (fm.HasProperty("_GlowStrength")) fm.SetFloat("_GlowStrength", 0f);
                    if (fm.HasProperty("_GlowStrengthNight")) fm.SetFloat("_GlowStrengthNight", 0f);
                    if (fm.HasProperty("_EmissionColor")) fm.SetColor("_EmissionColor", Color.black);
                }
            }

            bool suppressPlasma = SilentRunning || !powered;
            float plasmaGlow = suppressPlasma ? (!powered ? 0.0f : 0.03f) : (EngineRunning ? 2.4f : 0.48f);
            Color plasmaBaseCol = suppressPlasma ? new Color(0.03f, 0.08f, 0.12f, 1f) : new Color(0.06f, 0.66f, 0.98f, 1f);
            Color plasmaGlowCol = suppressPlasma ? new Color(0.02f, 0.22f, 0.34f, 1f) : new Color(0.08f, 0.86f, 1.0f, 1f);
            for (int i = 0; i < _pumpJetPlasmaMats.Count; i++)
            {
                Material pm = _pumpJetPlasmaMats[i];
                if (pm == null) continue;
                if (pm.HasProperty("_Color")) pm.SetColor("_Color", plasmaBaseCol);
                if (pm.HasProperty("_GlowColor")) pm.SetColor("_GlowColor", plasmaGlow > 0.001f ? plasmaGlowCol : Color.black);
                if (pm.HasProperty("_GlowStrength")) pm.SetFloat("_GlowStrength", plasmaGlow);
                if (pm.HasProperty("_GlowStrengthNight")) pm.SetFloat("_GlowStrengthNight", suppressPlasma ? plasmaGlow : plasmaGlow * 1.10f);
                if (pm.HasProperty("_EmissionColor")) pm.SetColor("_EmissionColor", plasmaGlowCol * plasmaGlow);
            }

            // [B1-06] Darken cabin _interiorSkyApplier diffuse & specular intensity to 0.10f during 0% power blackout
            ApplyInteriorSkyBlackoutDimming(!powered, forceRefresh: false);

            // NEXT-17: Interior deck lighting — cozy ~3350K Alterra warm-white/warm-amber normally, moody deep burgundy-crimson
            // in Silent Running, and faint warm emergency dim light during 0% power blackout!
            Color emergencyBlackoutDim = new Color(0.45f, 0.18f, 0.10f);
            foreach (Light il in InteriorLightSources)
            {
                if (il == null) continue;
                if (!powered)
                {
                    il.enabled = true;
                    il.color = emergencyBlackoutDim;
                    il.intensity = 0.13f;
                    continue;
                }

                if (SilentRunning || abandonFlash)
                {
                    il.enabled = true;
                    // GI2-08: Moody deep crimson lighting across Bridge & corridors (zero cyan/olive-tan wash!)
                    il.color = new Color(0.88f, 0.06f, 0.08f);
                    float origInt = _originalLightIntensities.TryGetValue(il, out float oi) ? oi : 0.95f;
                    bool isBridgeLight = transform.InverseTransformPoint(il.transform.position).z > 12.0f;
                    float crimsonBase = isBridgeLight
                        ? Mathf.Clamp(origInt * 0.62f, 0.55f, 0.85f)
                        : Mathf.Clamp(origInt * 0.92f, 0.72f, 1.05f);
                    il.intensity = abandonFlash
                        ? crimsonBase * (0.45f + 0.70f * Mathf.Abs(Mathf.Sin(Time.time * 6f)))
                        : crimsonBase;
                }
                else
                {
                    il.enabled = InteriorLightsOn;
                    if (_originalLightColors.TryGetValue(il, out Color oc)) il.color = oc;
                    if (_originalLightIntensities.TryGetValue(il, out float oi)) il.intensity = Mathf.Min(oi, 1.15f);
                }
            }

            // [A4-03 / B4-01] NEVER access Renderer.materials getter (clones Material arrays)! Always use sharedMaterials!
            bool redAlertActive = powered && (SilentRunning || abandonFlash);
            Color dormantRuby = new Color(0.24f, 0.03f, 0.04f, 1f);
            Color activeBeaconRed = new Color(0.92f, 0.05f, 0.06f, 1f);
            foreach (Renderer br in SilentRunningBeaconRenderers)
            {
                if (br == null) continue;
                bool isDedicatedBeaconObj = br.gameObject.name.IndexOf("Red_Beacon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            br.gameObject.name.IndexOf("SilentRunning_Red", StringComparison.OrdinalIgnoreCase) >= 0;
                Material[] bmats = br.sharedMaterials;
                if (bmats == null) continue;
                for (int i = 0; i < bmats.Length; i++)
                {
                    Material bm = bmats[i];
                    if (bm == null) continue;
                    bool isBeaconSlot = isDedicatedBeaconObj ||
                                        bm.name.IndexOf("SilentRunning_Red", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isBeaconSlot) continue;

                    Color bCol = redAlertActive ? activeBeaconRed : dormantRuby;
                    float bGlow = redAlertActive ? 1.45f : 0f;
                    if (bm.HasProperty("_Color")) bm.SetColor("_Color", bCol);
                    if (bm.HasProperty("_GlowColor")) bm.SetColor("_GlowColor", redAlertActive ? activeBeaconRed : Color.black);
                    if (bm.HasProperty("_EmissionColor")) bm.SetColor("_EmissionColor", redAlertActive ? activeBeaconRed * bGlow : Color.black);
                    if (bm.HasProperty("_GlowStrength")) bm.SetFloat("_GlowStrength", bGlow);
                    if (bm.HasProperty("_GlowStrengthNight")) bm.SetFloat("_GlowStrengthNight", bGlow);
                }
            }

            // GI2-08: Emissive interior cove, wing cyan accents & bridge Console_UI swap cleanly to crimson in Silent Running
            // [A4-03 / B4-01] Strictly uses sharedMaterials (0 material cloning)!
            Color crimsonEmissive = new Color(0.92f, 0.05f, 0.06f, 1f);
            Color emergencyEmissive = new Color(0.16f, 0.04f, 0.04f, 1f);
            foreach (Renderer r in SilentRunningEmissiveRenderers)
            {
                if (r == null) continue;
                string goName = r.gameObject.name;
                bool isIntegrityBar = goName.IndexOf("Integrity_Bar", StringComparison.OrdinalIgnoreCase) >= 0;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    string mn = m.name;
                    if (mn.IndexOf("AR_Dome", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    bool isSwappable = isIntegrityBar ||
                                       mn.IndexOf("Interior_Cove", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       mn.IndexOf("Cyan_Accent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       mn.IndexOf("Bridge_Light", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isSwappable) continue;

                    if (!_originalEmissiveColors.ContainsKey(m))
                    {
                        bool isCabinFixture = mn.IndexOf("Interior_Cove", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              mn.IndexOf("Bridge_Light", StringComparison.OrdinalIgnoreCase) >= 0;
                        Color orig = m.HasProperty("_GlowColor") ? m.GetColor("_GlowColor")
                            : m.HasProperty("_EmissionColor") ? m.GetColor("_EmissionColor")
                            : m.HasProperty("_Color") ? m.GetColor("_Color")
                            : new Color(1.00f, 0.87f, 0.66f, 1f);
                        if (isCabinFixture && orig.b >= orig.r)
                        {
                            // NEXT-17: Ensure cabin luminaire/cove strips always default to cozy ~3350K warm-gold
                            orig = new Color(1.00f, 0.87f, 0.66f, 1f);
                        }
                        _originalEmissiveColors[m] = orig;
                    }

                    Color targetCol = !powered ? emergencyEmissive
                        : (SilentRunning || abandonFlash) ? crimsonEmissive
                        : InteriorLightsOn ? _originalEmissiveColors[m]
                        : _originalEmissiveColors[m] * 0.25f;

                    float glow = !powered ? 0.08f : (SilentRunning ? 1.45f : 0.95f);
                    if (m.HasProperty("_GlowColor")) m.SetColor("_GlowColor", targetCol);
                    if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", targetCol * glow);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", targetCol);
                    if (m.HasProperty("_GlowStrength")) m.SetFloat("_GlowStrength", glow);
                    if (m.HasProperty("_GlowStrengthNight")) m.SetFloat("_GlowStrengthNight", glow);
                }
            }

            ApplyIntegrityBarSilentOverride(redAlertActive);

            if (ARDomeController != null)
            {
                ARDomeController.SetSilentRunningTint(SilentRunning || abandonFlash);
            }
        }

        public void PlayVoiceAlert(AlfaVoiceAlert alert, bool force = false)
        {
            EnsureExtraLocalizationKeys();

            float now = Time.time;
            if (!force && _voiceCooldowns.TryGetValue(alert, out float lastTime) && now - lastTime < 6.5f)
                return;
            _voiceCooldowns[alert] = now;

            Vector3 pos = Player.main != null ? Player.main.transform.position : transform.position;
            AlfaSoundscapeHarvester.VoicePriority priority = AlfaSoundscapeHarvester.VoicePriority.Routine;
            string customSubtitleKey = null;

            switch (alert)
            {
                case AlfaVoiceAlert.WelcomeAboard:
                    customSubtitleKey = "Alfa_Sub_Welcome";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Routine;
                    break;
                case AlfaVoiceAlert.NoPower:
                    customSubtitleKey = "Alfa_Sub_NoPower";
                    priority = AlfaSoundscapeHarvester.VoicePriority.CriticalEmergency;
                    break;
                case AlfaVoiceAlert.LowPower:
                    customSubtitleKey = "Alfa_Sub_LowPower";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Warning;
                    break;
                case AlfaVoiceAlert.SilentRunning:
                    customSubtitleKey = "Alfa_Sub_SilentOn";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Tactical;
                    break;
                case AlfaVoiceAlert.EnginePowerUp:
                    customSubtitleKey = "Alfa_Sub_EngineUp";
                    break;
                case AlfaVoiceAlert.EnginePowerDown:
                    customSubtitleKey = "Alfa_Sub_EngineDown";
                    break;
                case AlfaVoiceAlert.AheadSlow:
                    customSubtitleKey = "Alfa_Sub_Slow";
                    break;
                case AlfaVoiceAlert.AheadStandard:
                    customSubtitleKey = "Alfa_Sub_Std";
                    break;
                case AlfaVoiceAlert.AheadFlank:
                    customSubtitleKey = "Alfa_Sub_Flank";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Tactical;
                    break;
                case AlfaVoiceAlert.OverheatWarning:
                    customSubtitleKey = "Alfa_Sub_Overheat";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Warning;
                    break;
                case AlfaVoiceAlert.FireDetected:
                    customSubtitleKey = "Alfa_Sub_Fire";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Warning;
                    break;
                case AlfaVoiceAlert.FireExtinguished:
                    customSubtitleKey = "Alfa_Sub_FireOut";
                    break;
                case AlfaVoiceAlert.HullDamage:
                    customSubtitleKey = "Alfa_Sub_HullDmg";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Warning;
                    break;
                case AlfaVoiceAlert.HullCritical:
                    customSubtitleKey = "Alfa_Sub_HullCrit";
                    priority = AlfaSoundscapeHarvester.VoicePriority.CriticalEmergency;
                    break;
                case AlfaVoiceAlert.CrushDepthWarning:
                    customSubtitleKey = "Alfa_Sub_Crush";
                    priority = AlfaSoundscapeHarvester.VoicePriority.CriticalEmergency;
                    break;
                case AlfaVoiceAlert.CreatureAttack:
                    customSubtitleKey = "Alfa_Sub_Attack";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Warning;
                    break;
                case AlfaVoiceAlert.AbandonShip:
                    customSubtitleKey = "Alfa_Sub_Abandon";
                    priority = AlfaSoundscapeHarvester.VoicePriority.CriticalEmergency;
                    break;
                case AlfaVoiceAlert.DecoyDeployed:
                    customSubtitleKey = "Alfa_Sub_Decoy";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Tactical;
                    break;
                case AlfaVoiceAlert.SonarActive:
                    customSubtitleKey = "Alfa_Sub_SonarActive";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Tactical;
                    break;
                case AlfaVoiceAlert.ShieldActivated:
                    customSubtitleKey = "Alfa_Sub_ShieldOn";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Tactical;
                    break;
                case AlfaVoiceAlert.ShieldDeactivated:
                    customSubtitleKey = "Alfa_Sub_ShieldOff";
                    priority = AlfaSoundscapeHarvester.VoicePriority.Tactical;
                    break;
            }

            // [B3-01] Prioritize genuine harvested Unknown Worlds Cyclops VoiceNotification + native cyan Subtitles.Add
            // (ZERO top-left debug white ErrorMessage.AddMessage spam!)
            bool playedVanillaVoice = AlfaSoundscapeHarvester.PlayCyclopsVoice(
                alert,
                pos,
                customSubtitleKey,
                priority,
                cooldownSec: force ? 0.65f : 5.5f);

            if (!playedVanillaVoice)
            {
                if (alert == AlfaVoiceAlert.SonarActive)
                {
                    AlfaSoundscapeHarvester.PlaySonarPingUi(pos);
                }
                if (VoiceEventPaths.TryGetValue(alert, out string fmodPath))
                {
                    PlayFmodEventOneShot(fmodPath, pos, 1.0f);
                }
            }
        }

        public float GetCurrentDepthMeters()
        {
            return Mathf.Max(0f, -transform.position.y);
        }

        public float GetHeadingDegrees()
        {
            float yaw = transform.eulerAngles.y % 360f;
            if (yaw < 0f) yaw += 360f;
            return yaw;
        }

        // ==================== USER-FIX-21: OFFICIAL VANILLA CYCLOPS BRIDGE ART REUSE ====================

        /// <summary>
        /// USER-FIX-21: Requests Subnautica's official vanilla "Cyclops" scene prefab via LightmappedPrefabs,
        /// safely clones its authentic Unknown Worlds Fire Suppression / Lighting Wall Panel, Left & Right
        /// Bridge Control Console Panels, and Submarine Customization Screen (preserving Canvas/Graphic/Mesh
        /// visuals while stripping gameplay scripts safely with zero IT11-01 errors), and mounts them flush
        /// onto our Port/Starboard Bridge Wing Pedestal Heads and Curved Bridge Wall Bezels!
        /// </summary>
        private IEnumerator MountOfficialVanillaCyclopsBridgePanelsRoutine()
        {
            yield return new WaitForSeconds(0.35f);

            GameObject cyclopsPrefab = null;
            yield return AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(go => cyclopsPrefab = go, timeoutSeconds: 12f);

            if (cyclopsPrefab != null)
            {
                try
                {
                    AlfaSoundscapeHarvester.EnsureHarvested();
                    TryExtractCyclopsVolumetricFloodlightStyle(cyclopsPrefab);
                    MountOfficialCyclopsBridgePanelsFromPrefab(cyclopsPrefab);
                    MountOfficialCyclopsShieldAndFloodAlarms(cyclopsPrefab);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AlfaVanillaCyclops] Non-fatal error mounting vanilla Cyclops assets: {ex.Message}");
                }
            }
            else
            {
                Debug.Log("[AlfaVanillaCyclops] Cyclops prefab not available yet; retaining clean Alterra fallback pedestals.");
            }

            if (!HasBridgeScreenContents())
            {
                try { MountOfficialCyclopsBridgePanelsFromPrefab(null); }
                catch (Exception ex) { Debug.LogWarning($"[AlfaVanillaCyclops] Bridge fallback failed: {ex}"); }
            }

            _vanillaCyclopsPanelsRequested = false;

            // R-14 (BaseStatus / Sign wall screens) & R-18 (Tactical desk console module accents)
            yield return MountOfficialWallScreensAndTacticalAccentsRoutine();

            // GI1-16: Re-sync CoolOceanPorcelainSky once all vanilla reused fixtures are registered on SkyApplier
            SyncCoolOceanPorcelainSky(force: true);
        }

        /// <summary>
        /// R-32 (Wave 1 Approved): Extracts official SubRoot.shieldFX hexagonal honeycomb shield material onto a
        /// streamlined 60m teardrop hull envelope; and R-05 (Wave 1 Approved): mounts 4 Cyclops SubFloodAlarm
        /// emergency ceiling strobe units across Bridge, Upper Hall, Lower Warehouse & Reactor Bay!
        /// </summary>
        private void MountOfficialCyclopsShieldAndFloodAlarms(GameObject cyclopsPrefab)
        {
            if (cyclopsPrefab == null) return;

            // R-32: Official Cyclops Hexagonal Energy Shield Material (SubRoot.shieldFX)
            SubRoot vanillaSubRoot = cyclopsPrefab.GetComponent<SubRoot>() ?? cyclopsPrefab.GetComponentInChildren<SubRoot>(true);
            if (vanillaSubRoot != null && vanillaSubRoot.interiorSky != null && _vanillaInteriorSkyTemplate == null)
            {
                _vanillaInteriorSkyTemplate = vanillaSubRoot.interiorSky;
            }
            if (vanillaSubRoot != null && vanillaSubRoot.shieldFX != null && vanillaSubRoot.shieldFX.sharedMaterial != null && _officialHexShieldShell == null)
            {
                Material hexMat = new Material(vanillaSubRoot.shieldFX.sharedMaterial)
                {
                    name = "Alfa705_OfficialCyclops_HexShield_Mat"
                };
                _ownedRuntimeMaterials.Add(hexMat);

                // [A1-03] True conformal 60m capsule + Conning Sail hull shield envelope:
                // guarantees R >= 4.52m across Z in [-24.5, +24.5] (never cuts into R=4.0m cylindrical hull at Z=±22m!),
                // clears all 6 stern pump-jet pods at Z=-28m, and clears the Y=+5.0m Conning Sail dorsal deck!
                _officialHexShieldShell = new GameObject("Alfa_OfficialHexShield_Shell");
                _officialHexShieldShell.transform.SetParent(transform, false);
                _officialHexShieldShell.transform.localPosition = Vector3.zero;
                _officialHexShieldShell.transform.localRotation = Quaternion.identity;
                _officialHexShieldShell.transform.localScale = Vector3.one;

                MeshFilter smf = _officialHexShieldShell.AddComponent<MeshFilter>();
                smf.sharedMesh = BuildConformalSubmarineShieldMesh();

                MeshRenderer sr = _officialHexShieldShell.AddComponent<MeshRenderer>();
                sr.sharedMaterial = hexMat;
                sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                sr.receiveShadows = false;

                _officialHexShieldShell.SetActive(ShieldActive);
                HasOfficialHexShieldMaterial = true;
                Debug.Log("[AlfaVanillaCyclops] A1-03 / R-32 complete: mounted conformal 60m capsule+sail hexagonal shield envelope.");
            }

            // R-05: Official Cyclops SubFloodAlarm Emergency Red/Blue Strobe Units
            SubFloodAlarm alarmSrc = cyclopsPrefab.GetComponentInChildren<SubFloodAlarm>(true);
            if (alarmSrc != null && transform.Find("Alfa_OfficialFloodAlarms") == null)
            {
                GameObject alarmsRoot = new GameObject("Alfa_OfficialFloodAlarms");
                alarmsRoot.transform.SetParent(transform, false);

                Vector3[] alarmPositions =
                {
                    // GI2-09: Seated cleanly flush on upper ceiling centerline (+1.8m clear of all glass railings!)
                    new Vector3(0f, 2.40f, +19.2f),  // Bridge Upper Ceiling Centerline
                    new Vector3(0f, 2.40f, +0.0f),   // Upper 20m Hall Midship Ceiling
                    new Vector3(0f, -0.06f, -2.0f),  // Lower 20m Warehouse Ceiling
                    new Vector3(0f, 2.34f, -15.6f)   // Nuclear Reactor Bay Ceiling
                };

                int mounted = 0;
                for (int i = 0; i < alarmPositions.Length; i++)
                {
                    GameObject anchor = new GameObject($"FloodAlarm_Mount_{i + 1}");
                    anchor.transform.SetParent(alarmsRoot.transform, false);
                    anchor.transform.localPosition = alarmPositions[i];
                    anchor.transform.localRotation = Quaternion.identity;

                    GameObject clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(alarmSrc.gameObject, anchor.transform, $"SubFloodAlarm_{i + 1}");
                    if (clone == null)
                    {
                        Destroy(anchor);
                        continue;
                    }

                    AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: false, preserveParticles: false, preserveLights: true);
                    clone.transform.localPosition = Vector3.zero;
                    clone.transform.localRotation = Quaternion.identity;
                    clone.transform.localScale = Vector3.one;
                    clone.SetActive(true);

                    AlfaVanillaReuseLibrary.FitCloneToBox(clone, anchor.transform, new Vector3(0.42f, 0.24f, 0.42f), includeUiGraphics: false);
                    AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);

                    Light[] lights = clone.GetComponentsInChildren<Light>(true);
                    if (lights.Length == 0)
                    {
                        GameObject lgo = new GameObject("StrobeLight");
                        lgo.transform.SetParent(anchor.transform, false);
                        lgo.transform.localPosition = new Vector3(0f, -0.18f, 0f);
                        Light pt = lgo.AddComponent<Light>();
                        pt.type = LightType.Point;
                        pt.color = new Color(1.0f, 0.08f, 0.08f);
                        pt.range = 9.5f;
                        pt.intensity = 0f;
                        pt.shadows = LightShadows.None;
                        pt.enabled = false;
                        _floodAlarmStrobeLights.Add(pt);
                    }
                    else
                    {
                        for (int k = 0; k < lights.Length; k++)
                        {
                            if (lights[k] == null) continue;
                            lights[k].shadows = LightShadows.None;
                            lights[k].enabled = false;
                            _floodAlarmStrobeLights.Add(lights[k]);
                        }
                    }

                    _floodAlarmFixtures.Add(anchor);
                    mounted++;
                }

                OfficialFloodAlarmsMountedCount = mounted;
                Debug.Log($"[AlfaVanillaCyclops] R-05 complete: mounted {mounted} official Cyclops SubFloodAlarm strobe fixtures.");
            }
        }

        /// <summary>
        /// R-14 (Wave 1 Approved): Mounts official BaseStatus / StarshipMonitor bulkhead telemetry screens & Sign
        /// compartment headers; and R-18 (Wave 3 Approved): mounts official control_terminal_01 module accents
        /// cleanly flanking the relocated Bridge Tactical 3-Screen Workstation (USER-FIX-27)!
        /// </summary>
        private IEnumerator MountOfficialWallScreensAndTacticalAccentsRoutine()
        {
            if (transform.Find("Alfa_OfficialWallScreensAndAccents") != null) yield break;

            GameObject root = new GameObject("Alfa_OfficialWallScreensAndAccents");
            root.transform.SetParent(transform, false);

            // 1. R-14: Official Bulkhead Status Screens (BaseStatus -> StarshipMonitor fallback)
            GameObject statusPrefab = null;
            string statusKey = null;
            yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                new[] { AlfaVanillaReuseLibrary.Keys.BaseStatus, AlfaVanillaReuseLibrary.Keys.StarshipMonitor },
                (go, key) => { statusPrefab = go; statusKey = key; });

            int screensMounted = 0;
            if (statusPrefab != null)
            {
                // IT20-04 + IA2-096 (#482): Removed both blank BaseStatus wall slabs (X=42 and X=22 Stbd) that overlapped
                // native Habitat_Status_Displays_* so Shots 39/51/86 stay 100% spotless!
                var screenSpecs = Array.Empty<(string name, Vector3 pos, Quaternion rot, Vector3 size)>();

                for (int i = 0; i < screenSpecs.Length; i++)
                {
                    var s = screenSpecs[i];
                    GameObject anchor = new GameObject(s.name);
                    anchor.transform.SetParent(root.transform, false);
                    anchor.transform.localPosition = s.pos;
                    anchor.transform.localRotation = s.rot;

                    GameObject clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(statusPrefab, anchor.transform, s.name + "_Clone");
                    if (clone == null) { Destroy(anchor); continue; }

                    AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true, preserveParticles: false, preserveLights: false);
                    clone.transform.localPosition = Vector3.zero;
                    clone.transform.localRotation = Quaternion.identity;
                    clone.transform.localScale = Vector3.one;
                    clone.SetActive(true);

                    if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, anchor.transform, s.size, includeUiGraphics: true))
                    {
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                        screensMounted++;
                    }
                    else
                    {
                        Destroy(anchor);
                    }
                }
            }

            // 2. R-14: Official Sign Compartment Header Plates above main bulkheads
            GameObject signPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.Sign, go => signPrefab = go);
            if (signPrefab != null)
            {
                var signSpecs = new (string name, Vector3 pos, Quaternion rot)[]
                {
                    ("CompartmentSign_BridgeHeader", new Vector3(0f, 2.22f, +17.84f), Quaternion.Euler(0f, 180f, 0f)),
                    ("CompartmentSign_LivingHallHeader", new Vector3(0f, 2.22f, +7.84f), Quaternion.Euler(0f, 180f, 0f)),
                    ("CompartmentSign_ReactorHeader", new Vector3(0f, 2.22f, -11.84f), Quaternion.Euler(0f, 180f, 0f))
                };
                for (int i = 0; i < signSpecs.Length; i++)
                {
                    var s = signSpecs[i];
                    GameObject anchor = new GameObject(s.name);
                    anchor.transform.SetParent(root.transform, false);
                    anchor.transform.localPosition = s.pos;
                    anchor.transform.localRotation = s.rot;

                    GameObject clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(signPrefab, anchor.transform, s.name + "_Clone");
                    if (clone == null) { Destroy(anchor); continue; }

                    AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true, preserveParticles: false, preserveLights: false);
                    clone.transform.localPosition = Vector3.zero;
                    clone.transform.localRotation = Quaternion.identity;
                    clone.transform.localScale = Vector3.one;
                    clone.SetActive(true);

                    if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, anchor.transform, new Vector3(0.88f, 0.24f, 0.08f), includeUiGraphics: true))
                    {
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                        screensMounted++;
                    }
                    else
                    {
                        Destroy(anchor);
                    }
                }
            }
            OfficialWallScreensMountedCount = screensMounted;

            // 3. GI2-25(c): Cinema-grade Scheme B V2 C-03 Tactical Desk already includes sculpted dual throttles, keyboards,
            //    trackball & micro-switches — skip legacy R-18 control_terminal_01 overlay so zero brown/cyan joysticks float off desk edges!
            OfficialTacticalAccentsMountedCount = 0;

            Debug.Log($"[AlfaVanillaCyclops] R-14 complete: mounted {screensMounted} wall screens/signs (src={statusKey}); legacy R-18 desk accents skipped cleanly for cinema-grade C-03.");
        }

        private void MountOfficialCyclopsBridgePanelsFromPrefab(GameObject cyclopsPrefab)
        {
            Transform existingRoot = transform.Find(BridgePanelRootName);
            if (HasBridgeScreenContents()) return;
            if (existingRoot != null)
            {
                existingRoot.gameObject.SetActive(false);
                existingRoot.SetParent(null, false);
                Destroy(existingRoot.gameObject);
            }

            GameObject panelsRoot = new GameObject(BridgePanelRootName);
            panelsRoot.transform.SetParent(transform, false);

            // Discover official Unknown Worlds Cyclops bridge panel components
            var fireBtn = cyclopsPrefab?.GetComponentInChildren<CyclopsFireSuppressionSystemButton>(true);
            var lightingPanel = cyclopsPrefab?.GetComponentInChildren<CyclopsLightingPanel>(true);
            var engineState = cyclopsPrefab?.GetComponentInChildren<CyclopsEngineChangeState>(true);
            var motorMode = cyclopsPrefab?.GetComponentInChildren<CyclopsMotorModeButton>(true);
            var extCamsPanel = cyclopsPrefab?.GetComponentInChildren<CyclopsExternalCamsPanel>(true);
            var extCamsBtn = cyclopsPrefab?.GetComponentInChildren<CyclopsExternalCamsButton>(true);
            var sonarBtn = cyclopsPrefab?.GetComponentInChildren<CyclopsSonarButton>(true);
            var subNameScreen = cyclopsPrefab?.GetComponentInChildren<CyclopsSubNameScreen>(true);
            var holoHud = cyclopsPrefab?.GetComponentInChildren<CyclopsHolographicHUD>(true);
            var sonarDisplay = cyclopsPrefab?.GetComponentInChildren<CyclopsSonarDisplay>(true);

            Debug.Log($"[AlfaVanillaCyclops] Discovered vanilla Cyclops bridge components: " +
                      $"FireBtn={GetHierarchyPath(fireBtn?.transform, cyclopsPrefab?.transform)}, " +
                      $"Lighting={GetHierarchyPath(lightingPanel?.transform, cyclopsPrefab?.transform)}, " +
                      $"Engine={GetHierarchyPath(engineState?.transform, cyclopsPrefab?.transform)}, " +
                      $"MotorMode={GetHierarchyPath(motorMode?.transform, cyclopsPrefab?.transform)}, " +
                      $"ExtCamsPanel={GetHierarchyPath(extCamsPanel?.transform, cyclopsPrefab?.transform)}, " +
                      $"SonarBtn={GetHierarchyPath(sonarBtn?.transform, cyclopsPrefab?.transform)}, " +
                      $"SubName={GetHierarchyPath(subNameScreen?.transform, cyclopsPrefab?.transform)}, " +
                      $"HoloHUD={GetHierarchyPath(holoHud?.transform, cyclopsPrefab?.transform)}, " +
                      $"SonarDisplay={GetHierarchyPath(sonarDisplay?.transform, cyclopsPrefab?.transform)}");

            int mounted = 0;
            _bridgeConsoleTiles.Clear();
            _bridgeConsoleHeaders.Clear();
            _presetBezelLabels.Clear();

            // Harvest official vanilla Cyclops UI sprites cleanly from cyclopsPrefab so our full-bleed 92% Alterra
            // touch consoles combine authentic Unknown Worlds iconography with edge-to-edge full-screen visual balance!
            // USER-FIX-100: When nameHints are provided, return null if no hint matches (NEVER return an unrelated fallback sprite!).
            Sprite FindVanillaIcon(Component comp, params string[] nameHints)
            {
                if (comp == null) return null;
                var imgs = comp.GetComponentsInChildren<Image>(true);
                Sprite fallback = null;
                for (int i = 0; i < imgs.Length; i++)
                {
                    Image im = imgs[i];
                    if (im == null || im.sprite == null) continue;
                    string sn = (im.sprite.name + " " + im.gameObject.name).ToLowerInvariant();
                    if (sn.Contains("bg") || sn.Contains("back") || sn.Contains("frame") || sn.Contains("border") || sn.Contains("line") || sn.Contains("shadow"))
                        continue;
                    if (fallback == null) fallback = im.sprite;
                    if (nameHints != null && nameHints.Length > 0)
                    {
                        for (int h = 0; h < nameHints.Length; h++)
                        {
                            if (sn.Contains(nameHints[h])) return im.sprite;
                        }
                    }
                    else
                    {
                        return im.sprite;
                    }
                }
                return (nameHints != null && nameHints.Length > 0) ? null : fallback;
            }

            // 1. NEXT-43: SINGLE Unified Port Wing Control Pedestal rotated 90 deg inward facing Bridge center (+X_u),
            //    coaxial Z=+20.750f with Upper 2x2 Wall Screen and enlarged to 1.426m x 0.560m so all 8 tiles equal 0.3283m x 0.2247m!
            {
                Vector3 unifiedPos = new Vector3(-2.557f, 1.223f, +20.750f);
                Quaternion unifiedRot = Quaternion.Euler(30f, -90f, 0f);
                var tiles = new (string title, string badge, Color bgCol, Color accentCol, Sprite icon)[]
                {
                    ("ENGINE",  "ONLINE",  new Color(0.05f, 0.28f, 0.36f, 0.98f), new Color(0.14f, 0.95f, 0.72f, 1f), FindVanillaIcon(engineState, "engine", "power", "prop") ?? GetOrCreateProceduralBridgeIcon("ENGINE")),
                    ("SLOW",    "1 / 3",   new Color(0.05f, 0.24f, 0.40f, 0.98f), new Color(0.28f, 0.86f, 1.00f, 1f), FindVanillaIcon(motorMode, "ahead_slow", "slow_icon") ?? GetOrCreateProceduralBridgeIcon("SLOW")),
                    ("STD",     "2 / 3",   new Color(0.28f, 0.19f, 0.04f, 0.98f), new Color(1.00f, 0.76f, 0.16f, 1f), FindVanillaIcon(motorMode, "ahead_standard", "standard_icon") ?? GetOrCreateProceduralBridgeIcon("STD")),
                    ("FLANK",   "MAX",     new Color(0.34f, 0.08f, 0.06f, 0.98f), new Color(1.00f, 0.32f, 0.18f, 1f), FindVanillaIcon(motorMode, "ahead_flank", "flank_icon") ?? GetOrCreateProceduralBridgeIcon("FLANK")),
                    ("SILENT",  "OFF",     new Color(0.32f, 0.05f, 0.08f, 0.98f), new Color(1.00f, 0.20f, 0.22f, 1f), FindVanillaIcon(extCamsPanel, "silent", "stealth") ?? GetOrCreateProceduralBridgeIcon("SILENT")),
                    ("SONAR",   "READY",   new Color(0.04f, 0.26f, 0.40f, 0.98f), new Color(0.14f, 0.94f, 1.00f, 1f), FindVanillaIcon(sonarBtn, "sonar", "ping", "wave") ?? GetOrCreateProceduralBridgeIcon("SONAR")),
                    ("SHIELD",  "OFF",     new Color(0.06f, 0.20f, 0.42f, 0.98f), new Color(0.36f, 0.70f, 1.00f, 1f), FindVanillaIcon(extCamsPanel, "shield", "hex") ?? GetOrCreateProceduralBridgeIcon("SHIELD")),
                    ("EXT CAM", "READY",   new Color(0.05f, 0.28f, 0.34f, 0.98f), new Color(0.22f, 0.96f, 0.88f, 1f), FindVanillaIcon(extCamsBtn ?? (Component)extCamsPanel, "cam", "eye") ?? GetOrCreateProceduralBridgeIcon("EXT CAM"))
                };
                BuildFullBleedBridgeTouchConsole(
                    "VanillaCyclops_PortWing_ControlPanel",
                    panelsRoot.transform,
                    unifiedPos,
                    unifiedRot,
                    1.426f, 0.560f,
                    cols: 4, rows: 2,
                    headerTitle: "Alfa_Helm_WingHeader",
                    tiles: tiles);
                mounted++;
            }

            // 2. USER-FIX-55: Starboard Wing Pedestal REMOVED completely (zero orphan HUD panel on Starboard!)

            // 3. USER-FIX-56 (#511) + USER-FIX-100: Raised Port Curved Bridge Wall: Fire Suppression / Interior Lights / Bow Floodlights / Horn
            //    Exact #511 plane: (-2.885, +1.793, +20.750), 32.0 deg downward tilt, 0.72m W x 0.56m H full-bleed 2x2 icon grid!
            {
                Quaternion portWallRot = Quaternion.LookRotation(new Vector3(-0.8480f, 0.5299f, 0f), new Vector3(0.5299f, 0.8480f, 0f));
                Vector3 portWallCenter = new Vector3(-2.885f, 1.793f, 20.750f);
                var wallTiles = new (string title, string badge, Color bgCol, Color accentCol, Sprite icon)[]
                {
                    ("FIRE SUPPRESS", "READY", new Color(0.06f, 0.32f, 0.18f, 0.98f), new Color(0.24f, 0.96f, 0.44f, 1f), FindVanillaIcon(fireBtn, "fire", "flame", "suppress") ?? GetOrCreateProceduralBridgeIcon("FIRE SUPPRESS")),
                    ("CABIN LIGHTS",  "ON",    new Color(0.32f, 0.20f, 0.04f, 0.98f), new Color(1.00f, 0.74f, 0.18f, 1f), FindVanillaIcon(lightingPanel, "int", "cabin", "bulb") ?? GetOrCreateProceduralBridgeIcon("CABIN LIGHTS")),
                    ("FLOODLIGHTS",   "ON",    new Color(0.05f, 0.26f, 0.42f, 0.98f), new Color(0.22f, 0.90f, 1.00f, 1f), FindVanillaIcon(lightingPanel, "flood", "beam", "ext") ?? GetOrCreateProceduralBridgeIcon("FLOODLIGHTS")),
                    ("SUB HORN",      "READY", new Color(0.34f, 0.15f, 0.04f, 0.98f), new Color(1.00f, 0.48f, 0.14f, 1f), FindVanillaIcon(lightingPanel, "horn", "klaxon", "siren") ?? GetOrCreateProceduralBridgeIcon("SUB HORN"))
                };
                BuildFullBleedBridgeTouchConsole(
                    "VanillaCyclops_Wall_FireAndLighting",
                    panelsRoot.transform,
                    portWallCenter,
                    portWallRot,
                    0.72f, 0.56f,
                    cols: 2, rows: 2,
                    headerTitle: "Alfa_Helm_WallHeader",
                    tiles: wallTiles);
                mounted++;

                // Hide legacy protruding placeholder red lever, yellow plate & glass guard on the bridge wall!
                HideBridgeLegacyPlaceholderObject("Cyclops_Bridge_Switch_Guards");
                HideBridgeLegacyPlaceholderObject("Cyclops_Bridge_Fire_Silent_Red");
                HideBridgeLegacyPlaceholderObject("Cyclops_Bridge_Floodlight_Yellow");
            }

            UpdateBridgeConsoleTilesVisuals();

            // 4. USER-FIX-89 + USER-FIX-110: Interactive Starboard SubName & Color Customization Screen on flat rear Bulkhead_X12
            //    at (+2.360, +1.520, +18.192) facing forward (+Z_u) into the Bridge with live SubNameInput + uGUI_ColorPicker + 4 presets!
            Component subNameAnchorComp = (subNameScreen != null && subNameScreen.GetComponentInChildren<SubNameInput>(true) != null)
                ? (Component)subNameScreen
                : (Component)cyclopsPrefab?.GetComponentInChildren<SubNameInput>(true) ?? subNameScreen;
            Transform subNameSrc = FindCleanCyclopsVisualRoot(subNameAnchorComp, cyclopsPrefab?.transform, maxDim: 1.5f);
            if (subNameSrc != null)
            {
                Quaternion stbdWallRot = Quaternion.LookRotation(Vector3.back, Vector3.up);
                Vector3 stbdWallCenter = new Vector3(-1.22f, 1.520f, 18.192f);
                if (MountInteractiveCyclopsSubNameScreen(
                    "VanillaCyclops_StbdWall_SubNameScreen",
                    subNameSrc,
                    panelsRoot.transform,
                    stbdWallCenter,
                    stbdWallRot,
                    0.69f,
                    0.53f,
                    0.08f,
                    backingW: 0.72f,
                    backingH: 0.56f))
                {
                    mounted++;
                }
            }

            OfficialCyclopsPanelsMountedCount = mounted;

            // 5. GI2-25(c): Cinema-grade Scheme A V2 C-04 Hologram & Noise Sphere Pedestals already include full CNC
            //    turret rings, cooling fins & laser collimators — skip legacy vanilla tabletop brick overlay so zero
            //    dark-brown blocks poke off the top rim of C-04 in Shots 22/93/94!
            int tablesMounted = 0;
            OfficialCyclopsTablesMountedCount = tablesMounted;
            Debug.Log($"[AlfaVanillaCyclops] USER-FIX-21/110 complete: mounted {mounted} interactive bridge panels (legacy C-04 tabletop bricks skipped cleanly for cinema-grade C-04).");
        }

        /// <summary>
        /// USER-FIX-110: Clones Subnautica's native Cyclops SubNameScreen interactively (preserving SubNameInput,
        /// uGUI_ColorPicker, TMP_InputField, uGUI_GraphicRaycaster & Selectables), wires AlfaSubNameAdapter, and adds
        /// 4 rounded Alterra preset uGUI Buttons (ALTERRA, STEALTH, ARCTIC, PROJ-705) along the bottom bezel.
        /// </summary>
        private bool MountInteractiveCyclopsSubNameScreen(
            string mountName,
            Transform sourceNode,
            Transform parentRoot,
            Vector3 localPos,
            Quaternion localRot,
            float targetW,
            float targetH,
            float maxDepth,
            float backingW,
            float backingH)
        {
            if (sourceNode == null) return false;

            GameObject mountAnchor = new GameObject(mountName);
            mountAnchor.transform.SetParent(parentRoot, false);
            mountAnchor.transform.localPosition = localPos;
            mountAnchor.transform.localRotation = localRot;

            if (backingW > 0.01f && backingH > 0.01f)
            {
                CreatePanelDarkBacking(mountName + "_Backing", mountAnchor.transform, Vector3.zero, Quaternion.identity, backingW, backingH, 0.020f);
            }

            GameObject clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(sourceNode.gameObject, mountAnchor.transform, sourceNode.name + "_InteractiveClone");
            if (clone == null)
            {
                Destroy(mountAnchor);
                return false;
            }

            // Capture CyclopsSubNameScreen.content reference before stripping gameplay wrapper
            GameObject screenContentRoot = null;
            var cycScreen = clone.GetComponentInChildren<CyclopsSubNameScreen>(true);
            if (cycScreen != null && cycScreen.content != null)
            {
                screenContentRoot = cycScreen.content;
            }

            StripGameplayOnlyKeepInteractiveUi(clone);

            SubNameInput subNameInput = clone.GetComponentInChildren<SubNameInput>(true);
            if (subNameInput != null)
            {
                // Prevent SubNameInput.Awake() from touching the Cyclops prefab's serialized SubName reference,
                // and immediately replace "CyclopsNameConsole" with bilingual "Alfa_SubNameConsole" (NEXT-03)!
                subNameInput.target = null;
                subNameInput.hoverTextKey = "Alfa_SubNameConsole";
                subNameInput.acceptedMouseButtonsForActivation = new[] { true, false, false };
            }

            if (screenContentRoot != null)
            {
                screenContentRoot.SetActive(true);
            }

            var canvases = clone.GetComponentsInChildren<Canvas>(true);
            Canvas primaryCanvas = null;
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas cv = canvases[i];
                if (cv == null) continue;
                cv.gameObject.SetActive(true);
                cv.renderMode = RenderMode.WorldSpace;
                cv.enabled = true;
                cv.transform.localRotation = Quaternion.identity;
                if (primaryCanvas == null) primaryCanvas = cv;
            }

            for (int i = 0; i < clone.transform.childCount; i++)
            {
                Transform child = clone.transform.GetChild(i);
                if (child != null && child.GetComponent<RectTransform>() != null)
                {
                    child.localRotation = Quaternion.identity;
                }
            }

            var groups = clone.GetComponentsInChildren<CanvasGroup>(true);
            for (int i = 0; i < groups.Length; i++)
            {
                CanvasGroup cg = groups[i];
                if (cg == null) continue;
                cg.alpha = 1f;
                cg.interactable = true;
                cg.blocksRaycasts = true;
            }

            static void ConfigureWorldUiRaycaster(GameObject canvasObj)
            {
                if (canvasObj == null) return;
                uGUI_GraphicRaycaster rc = canvasObj.GetComponent<uGUI_GraphicRaycaster>()
                                           ?? canvasObj.AddComponent<uGUI_GraphicRaycaster>();
                rc.guiCameraSpace = false;
                rc.interactionDistance = 5.0f;
                rc.blockingObjects = GraphicRaycaster.BlockingObjects.None;
            }

            if (primaryCanvas != null)
            {
                ConfigureWorldUiRaycaster(primaryCanvas.gameObject);
            }

            // NEXT-03: uGUI_InputGroup.Raycast calls this.GetComponentInChildren<BaseRaycaster>()!
            // Ensure SubNameInput ALWAYS has an active uGUI_GraphicRaycaster in its own subtree even when primaryCanvas is an ancestor!
            if (subNameInput != null && subNameInput.GetComponentInChildren<BaseRaycaster>(true) == null)
            {
                Canvas subCv = subNameInput.GetComponent<Canvas>() ?? subNameInput.gameObject.AddComponent<Canvas>();
                subCv.renderMode = RenderMode.WorldSpace;
                subCv.enabled = true;
                ConfigureWorldUiRaycaster(subNameInput.gameObject);
            }

            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;

            // Activate clone so uGUI_ColorPicker.Awake() generates textureSpectrum & textureGrayscale!
            clone.SetActive(true);

            if (subNameInput != null)
            {
                // NEXT-03: SubNameInput.Awake() hardcodes terminationSqrDistance = 9.0f (3.0m), causing instant Frame-1 Deselect()
                // when clicked from 2.7..4.5m! Override to 36.0f (6.0m radius > 5.0m raycaster range) so it stays cleanly open!
                subNameInput.hoverTextKey = "Alfa_SubNameConsole";
                subNameInput.terminationSqrDistance = 36f;
                subNameInput.acceptedMouseButtonsForActivation = new[] { true, false, false };
                if (subNameInput.uiActive != null) subNameInput.uiActive.SetActive(true);
                if (subNameInput.uiInactive != null) subNameInput.uiInactive.SetActive(false);
            }

            uGUI_ColorPicker picker = clone.GetComponentInChildren<uGUI_ColorPicker>(true);
            if (picker != null)
            {
                if (!uGUI_ColorPicker.initialized)
                {
                    try { uGUI_ColorPicker.Initialize(); } catch { }
                }
                if (picker.colorSpectrum != null && uGUI_ColorPicker.textureSpectrum != null)
                {
                    picker.colorSpectrum.texture = uGUI_ColorPicker.textureSpectrum;
                }
                if (picker.colorGrayscale != null && uGUI_ColorPicker.textureGrayscale != null)
                {
                    picker.colorGrayscale.texture = uGUI_ColorPicker.textureGrayscale;
                }
            }

            // NEXT-03: Apply crisp Aller SDF font & scrub any residual "Cyclops" / "独眼巨人" strings anywhere inside the cloned screen!
            string alfaTitle = AlfaLoc.Pick("Alfa-Class Customization", "阿尔法级自定义", "Настройка подлодки «Альфа»");
            TMP_Text[] tmps = clone.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                TMP_Text t = tmps[i];
                if (t == null) continue;
                AlfaVanillaUiTheme.ApplyTmpFont(t);
                if (!string.IsNullOrEmpty(t.text) &&
                    (t.text.IndexOf("Cyclops", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     t.text.IndexOf("Циклоп", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     t.text.IndexOf("独眼巨人", StringComparison.Ordinal) >= 0))
                {
                    t.text = alfaTitle;
                }
            }
            Text[] legacyTexts = clone.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < legacyTexts.Length; i++)
            {
                Text lt = legacyTexts[i];
                if (lt == null || string.IsNullOrEmpty(lt.text)) continue;
                if (lt.text.IndexOf("Cyclops", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    lt.text.IndexOf("Циклоп", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    lt.text.IndexOf("独眼巨人", StringComparison.Ordinal) >= 0)
                {
                    lt.text = alfaTitle;
                }
            }

            if (CustomizationSystem == null)
            {
                CustomizationSystem = GetComponent<AlfaCustomizationSystem>();
            }
            if (subNameInput != null && CustomizationSystem != null)
            {
                AlfaSubNameAdapter adapter = clone.GetComponent<AlfaSubNameAdapter>() ?? clone.AddComponent<AlfaSubNameAdapter>();
                adapter.Customization = CustomizationSystem;
                CustomizationSystem.BindInteractiveSubNameScreen(subNameInput, adapter);
            }

            // NEXT-03: Wire the panel's native "完成" / "Done" button (excluding the 4 color-channel tab buttons!)
            // so clicking "完成" / "Done" cleanly exits & unlocks movement just like Esc / Right-Click!
            WireSubNameScreenDoneButtons(clone, subNameInput);

            if (primaryCanvas != null)
            {
                AddInteractivePresetBezelButtons(primaryCanvas, subNameInput);
            }

            if (!TryComputeVisualAndUiBounds(clone, mountAnchor.transform, out Vector3 min1, out Vector3 max1))
            {
                Destroy(mountAnchor);
                return false;
            }

            Vector3 size1 = max1 - min1;
            if (size1.x < 0.005f && size1.y < 0.005f)
            {
                Destroy(mountAnchor);
                return false;
            }

            float scaleX = size1.x > 0.005f ? (targetW / size1.x) : 1f;
            float scaleY = size1.y > 0.005f ? (targetH / size1.y) : 1f;
            float uniformScale = Mathf.Min(scaleX, scaleY);
            if (size1.z > 0.01f && size1.z * uniformScale > maxDepth)
            {
                uniformScale = Mathf.Min(uniformScale, maxDepth / size1.z);
            }
            uniformScale = Mathf.Clamp(uniformScale, 0.00004f, 4.0f);
            clone.transform.localScale = Vector3.one * uniformScale;

            if (!TryComputeVisualAndUiBounds(clone, mountAnchor.transform, out Vector3 min2, out Vector3 max2))
            {
                Destroy(mountAnchor);
                return false;
            }

            Vector3 center2 = 0.5f * (min2 + max2);
            // Seat Canvas +22mm proud along -Z (z=+18.214f in sub space), strictly in front of Mount_Customization_Terminal
            // (z=+18.190f..+18.202f) so uGUI_GraphicRaycaster wins direct pointer clicks while Targeting.GetTarget still hits!
            float backZShift = max2.z + 0.022f;
            clone.transform.localPosition -= new Vector3(center2.x, center2.y, backZShift);
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);

            Debug.Log($"[AlfaVanillaCyclops] USER-FIX-110 mounted interactive {mountName} (hasInput={subNameInput != null}, hasPicker={picker != null}, scale={uniformScale:F5})");
            return true;
        }

        private static void StripGameplayOnlyKeepInteractiveUi(GameObject root)
        {
            if (root == null) return;

            for (int pass = 0; pass < 4; pass++)
            {
                MonoBehaviour[] mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < mbs.Length; i++)
                {
                    MonoBehaviour mb = mbs[i];
                    if (mb == null) continue;

                    if (mb is CyclopsSubNameScreen ||
                        mb is GenericHandTarget ||
                        mb is HandTarget ||
                        mb is SubName ||
                        mb is SubRoot ||
                        mb is LiveMixin ||
                        mb is SkyApplier ||
                        mb is LargeWorldEntity ||
                        mb is PrefabIdentifier ||
                        mb is UniqueIdentifier ||
                        mb is Constructable ||
                        mb is CyclopsDamagePoint ||
                        mb is WeldablePoint ||
                        mb is FMOD_CustomEmitter ||
                        mb is FMOD_StudioEventEmitter)
                    {
                        try { DestroyImmediate(mb); } catch { }
                    }
                }
            }

            Animator[] anims = root.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < anims.Length; i++)
            {
                if (anims[i] != null)
                {
                    try { DestroyImmediate(anims[i]); } catch { }
                }
            }

            Rigidbody[] rbs = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                if (rbs[i] != null)
                {
                    try { DestroyImmediate(rbs[i]); } catch { }
                }
            }

            Collider[] cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null)
                {
                    try { DestroyImmediate(cols[i]); } catch { }
                }
            }
        }

        private void WireSubNameScreenDoneButtons(GameObject clone, SubNameInput subNameInput)
        {
            if (clone == null) return;
            Button[] buttons = clone.GetComponentsInChildren<Button>(true);
            for (int i = 0; i < buttons.Length; i++)
            {
                Button b = buttons[i];
                if (b == null) continue;

                // Preserve the 4 color-channel tab buttons (wired to SubNameInput.SetSelected)
                bool isColorChannelTab = false;
                if (subNameInput != null && subNameInput.colorData != null)
                {
                    for (int c = 0; c < subNameInput.colorData.Length; c++)
                    {
                        Graphic cdImg = subNameInput.colorData[c].image;
                        if (cdImg != null && (cdImg.transform == b.transform || cdImg.transform.IsChildOf(b.transform)))
                        {
                            isColorChannelTab = true;
                            break;
                        }
                    }
                }
                int persistentCount = b.onClick.GetPersistentEventCount();
                bool hasNullTarget = false;
                for (int p = 0; p < persistentCount; p++)
                {
                    string mName = b.onClick.GetPersistentMethodName(p) ?? string.Empty;
                    if (mName.IndexOf("SetSelected", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isColorChannelTab = true;
                    }
                    if (b.onClick.GetPersistentTarget(p) == null)
                    {
                        hasNullTarget = true;
                    }
                }
                if (isColorChannelTab) continue;

                string bn = b.gameObject.name.ToLowerInvariant();
                TMP_Text bt = b.GetComponentInChildren<TMP_Text>(true);
                string lbl = bt != null && bt.text != null ? bt.text : string.Empty;
                bool looksLikeDoneBtn = hasNullTarget ||
                                        bn.Contains("done") || bn.Contains("submit") || bn.Contains("apply") ||
                                        bn.Contains("close") || bn.Contains("finish") || bn.Contains("button") ||
                                        lbl.IndexOf("Done", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        lbl.IndexOf("Готово", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        lbl.IndexOf("完成", StringComparison.Ordinal) >= 0;
                if (looksLikeDoneBtn)
                {
                    b.onClick.AddListener(() =>
                    {
                        AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                        CustomizationSystem?.CloseCustomizationUI();
                    });
                }
            }
        }

        private void AddInteractivePresetBezelButtons(Canvas primaryCanvas, SubNameInput subNameInput)
        {
            if (primaryCanvas == null) return;

            // NEXT-03: Parent preset row under subNameInput.transform when available so GetComponentInParent<uGUI_InputGroup>()
            // resolves to subNameInput and clicking any preset button NEVER deselects the active customization session!
            Transform rowParent = subNameInput != null ? subNameInput.transform : primaryCanvas.transform;
            Matrix4x4 worldToParent = rowParent.worldToLocalMatrix;
            Vector3 cMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 cMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            bool found = false;
            Vector3[] corners = new Vector3[4];

            Graphic[] existingGraphics = primaryCanvas.GetComponentsInChildren<Graphic>(true);
            for (int i = 0; i < existingGraphics.Length; i++)
            {
                Graphic g = existingGraphics[i];
                if (g == null || !g.enabled || !g.gameObject.activeInHierarchy || g.color.a < 0.05f) continue;
                RectTransform grt = g.rectTransform;
                if (grt == null) continue;
                grt.GetWorldCorners(corners);
                for (int c = 0; c < 4; c++)
                {
                    EncapsulateBoundsPoint(worldToParent.MultiplyPoint3x4(corners[c]), ref cMin, ref cMax);
                    found = true;
                }
            }

            if (!found)
            {
                RectTransform crt = rowParent.GetComponent<RectTransform>() ?? primaryCanvas.GetComponent<RectTransform>();
                if (crt != null && crt.rect.width > 0.001f && crt.rect.height > 0.001f)
                {
                    cMin = new Vector3(crt.rect.xMin, crt.rect.yMin, 0f);
                    cMax = new Vector3(crt.rect.xMax, crt.rect.yMax, 0f);
                }
                else
                {
                    cMin = new Vector3(-400f, -250f, 0f);
                    cMax = new Vector3(400f, 250f, 0f);
                }
            }

            float contentW = Mathf.Max(0.01f, cMax.x - cMin.x);
            float contentH = Mathf.Max(0.01f, cMax.y - cMin.y);

            const float refRowW = 880f;
            const float refRowH = 92f;
            float rowScale = contentW / refRowW;
            float actualRowH = refRowH * rowScale;
            float gapY = contentH * 0.04f;

            GameObject rowGo = new GameObject("Alfa_PresetBezelRow");
            rowGo.transform.SetParent(rowParent, false);
            RectTransform rowRt = rowGo.AddComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0.5f, 0.5f);
            rowRt.anchorMax = new Vector2(0.5f, 0.5f);
            rowRt.pivot = new Vector2(0.5f, 0.5f);
            rowRt.sizeDelta = new Vector2(refRowW, refRowH);
            rowRt.localScale = Vector3.one * rowScale;
            rowRt.localRotation = Quaternion.identity;
            rowRt.localPosition = new Vector3(0.5f * (cMin.x + cMax.x), cMin.y - gapY - actualRowH * 0.5f, 0f);

            var presets = new (string locKey, string presetKey, Color rimAccent)[]
            {
                ("Alfa_Preset_Alterra", "Alterra",    AlfaVanillaUiTheme.RimCyan),
                ("Alfa_Preset_Stealth", "Stealth",    AlfaVanillaUiTheme.AccentRed),
                ("Alfa_Preset_Arctic",  "Arctic",     AlfaVanillaUiTheme.TextBright),
                ("Alfa_Preset_Proj705", "Project705", AlfaVanillaUiTheme.AccentAmber)
            };

            const float btnGap = 14f;
            float btnW = (refRowW - btnGap * (presets.Length - 1)) / presets.Length;

            for (int i = 0; i < presets.Length; i++)
            {
                var p = presets[i];
                string presetId = p.presetKey;

                GameObject btnHolder = new GameObject($"BtnPreset_{p.presetKey}");
                btnHolder.transform.SetParent(rowGo.transform, false);
                RectTransform bRt = btnHolder.AddComponent<RectTransform>();
                bRt.anchorMin = new Vector2(0f, 0.5f);
                bRt.anchorMax = new Vector2(0f, 0.5f);
                bRt.pivot = new Vector2(0f, 0.5f);
                bRt.anchoredPosition = new Vector2(i * (btnW + btnGap), 0f);
                bRt.sizeDelta = new Vector2(btnW, refRowH);

                Image cardFill = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                    btnHolder.transform,
                    "Card",
                    Color.white,
                    p.rimAccent,
                    out _,
                    raycastTarget: true);

                Button btn = cardFill.gameObject.AddComponent<Button>();
                btn.targetGraphic = cardFill;
                ColorBlock cb = btn.colors;
                cb.normalColor = AlfaVanillaUiTheme.CardIdleFill;
                cb.highlightedColor = AlfaVanillaUiTheme.CardHoverFill;
                cb.pressedColor = AlfaVanillaUiTheme.CardActiveFill;
                cb.selectedColor = AlfaVanillaUiTheme.CardHoverFill;
                cb.disabledColor = AlfaVanillaUiTheme.PanelDeepBg;
                cb.colorMultiplier = 1f;
                cb.fadeDuration = 0.08f;
                btn.colors = cb;

                TextMeshProUGUI lbl = AlfaVanillaUiTheme.CreateTmpText(
                    cardFill.transform,
                    "Label",
                    AlfaLoc.Get(p.locKey),
                    AlfaLoc.IsChineseLanguage() ? 21f : 25f,
                    AlfaVanillaUiTheme.TextBright,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold,
                    raycastTarget: false);
                lbl.rectTransform.offsetMin = new Vector2(8f, 4f);
                lbl.rectTransform.offsetMax = new Vector2(-8f, -4f);

                _presetBezelLabels.Add(new PresetBezelLabelBinding
                {
                    LocKey = p.locKey,
                    LabelText = lbl
                });

                btn.onClick.AddListener(() =>
                {
                    CustomizationSystem?.ApplyPreset(presetId);
                    AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                });
            }
        }

        /// <summary>
        /// USER-FIX-54 / USER-FIX-56 / USER-FIX-110: Builds a crisp, full-bleed (~93% screen fill) Alterra WorldSpace Canvas
        /// touch console using native Subnautica Aller SDF TextMeshProUGUI and 9-slice rounded Alterra glass cards & rims.
        /// </summary>
        private void BuildFullBleedBridgeTouchConsole(
            string mountName,
            Transform parentRoot,
            Vector3 localPos,
            Quaternion localRot,
            float widthMeters,
            float heightMeters,
            int cols,
            int rows,
            string headerTitle,
            (string title, string badge, Color bgCol, Color accentCol, Sprite icon)[] tiles)
        {
            GameObject mountAnchor = new GameObject(mountName);
            mountAnchor.transform.SetParent(parentRoot, false);
            mountAnchor.transform.localPosition = localPos;
            mountAnchor.transform.localRotation = localRot;

            CreatePanelDarkBacking(mountName + "_Backing", mountAnchor.transform, Vector3.zero, Quaternion.identity, widthMeters, heightMeters, 0.018f);

            // NEXT-43: Scale canvas pixel width proportionally for 4-column pedestal (1822px vs 920px at 0.7513 mm/px)
            // so pad, gap, header bar, typography, and single-tile size (0.3283m x 0.2247m) match the 2x2 wall screen 1:1!
            float canvasW = cols >= 4 ? 1822f : 920f;
            float canvasH = Mathf.Round(canvasW * (heightMeters / Mathf.Max(0.05f, widthMeters)));

            GameObject canvasGo = new GameObject(mountName + "_FullBleedCanvas", typeof(RectTransform), typeof(Canvas));
            Canvas canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.overrideSorting = true;
            canvas.sortingOrder = 10;
            canvasGo.transform.SetParent(mountAnchor.transform, false);
            canvasGo.transform.localPosition = new Vector3(0f, 0f, -0.018f);
            canvasGo.transform.localRotation = Quaternion.identity;
            canvasGo.transform.localScale = new Vector3((widthMeters * 0.96f) / canvasW, (heightMeters * 0.96f) / canvasH, 0.001f);

            RectTransform rootRt = canvasGo.GetComponent<RectTransform>();
            rootRt.sizeDelta = new Vector2(canvasW, canvasH);
            rootRt.pivot = new Vector2(0.5f, 0.5f);

            // Deep Alterra rounded glass frame background + outer bezel rim
            Image rootBg = canvasGo.AddComponent<Image>();
            rootBg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            rootBg.type = Image.Type.Sliced;
            rootBg.color = AlfaVanillaUiTheme.PanelDeepBg;
            rootBg.raycastTarget = false;

            GameObject rootRimGo = new GameObject("ConsoleRim");
            rootRimGo.transform.SetParent(canvasGo.transform, false);
            RectTransform rootRimRt = rootRimGo.AddComponent<RectTransform>();
            rootRimRt.anchorMin = Vector2.zero;
            rootRimRt.anchorMax = Vector2.one;
            rootRimRt.offsetMin = Vector2.zero;
            rootRimRt.offsetMax = Vector2.zero;
            Image rootRimImg = rootRimGo.AddComponent<Image>();
            rootRimImg.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            rootRimImg.type = Image.Type.Sliced;
            rootRimImg.color = AlfaVanillaUiTheme.RimDim;
            rootRimImg.raycastTarget = false;

            // Slim top rounded header bar (9% height -> leaves 91% for full-bleed bold button tiles!)
            float pad = 16f;
            float headerH = Mathf.Clamp(canvasH * 0.095f, 46f, 64f);
            GameObject hdr = new GameObject("HeaderBar");
            hdr.transform.SetParent(canvasGo.transform, false);
            RectTransform hdrRt = hdr.AddComponent<RectTransform>();
            hdrRt.anchorMin = new Vector2(0f, 1f);
            hdrRt.anchorMax = new Vector2(1f, 1f);
            hdrRt.pivot = new Vector2(0.5f, 1f);
            hdrRt.anchoredPosition = new Vector2(0f, -pad * 0.6f);
            hdrRt.sizeDelta = new Vector2(-pad * 2f, headerH);
            Image hdrImg = hdr.AddComponent<Image>();
            hdrImg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            hdrImg.type = Image.Type.Sliced;
            hdrImg.color = AlfaVanillaUiTheme.HeaderBarFill;
            hdrImg.raycastTarget = false;

            TextMeshProUGUI hdrTxt = AlfaVanillaUiTheme.CreateTmpText(
                hdr.transform,
                "HeaderText",
                AlfaLoc.Get(headerTitle),
                26f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            hdrTxt.rectTransform.offsetMin = new Vector2(14f, 0f);
            hdrTxt.rectTransform.offsetMax = new Vector2(-14f, 0f);

            _bridgeConsoleHeaders.Add(new BridgeConsoleHeaderBinding
            {
                HeaderLocKey = headerTitle,
                HeaderText = hdrTxt,
                HeaderBarBg = hdrImg
            });

            // Compute full-bleed tile grid geometry filling remaining ~90% of screen edge-to-edge
            float gap = 14f;
            float gridTopY = pad * 0.6f + headerH + gap;
            float gridBotY = pad;
            float availW = canvasW - pad * 2f - gap * (cols - 1);
            float availH = canvasH - gridTopY - gridBotY - gap * (rows - 1);
            float tileW = availW / Mathf.Max(1, cols);
            float tileH = availH / Mathf.Max(1, rows);

            for (int i = 0; i < tiles.Length && i < cols * rows; i++)
            {
                int r = i / cols;
                int c = i % cols;
                var spec = tiles[i];

                float xLeft = pad + c * (tileW + gap);
                float yTop = gridTopY + r * (tileH + gap);

                GameObject card = new GameObject($"Tile_{i}_{spec.title.Replace(" ", "_")}");
                card.transform.SetParent(canvasGo.transform, false);
                RectTransform cardRt = card.AddComponent<RectTransform>();
                cardRt.anchorMin = new Vector2(0f, 1f);
                cardRt.anchorMax = new Vector2(0f, 1f);
                cardRt.pivot = new Vector2(0f, 1f);
                cardRt.anchoredPosition = new Vector2(xLeft, -yTop);
                cardRt.sizeDelta = new Vector2(tileW, tileH);

                Image cardBg = card.AddComponent<Image>();
                cardBg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
                cardBg.type = Image.Type.Sliced;
                cardBg.color = spec.bgCol;
                cardBg.raycastTarget = false;

                GameObject rimGo = new GameObject("Rim");
                rimGo.transform.SetParent(card.transform, false);
                RectTransform rimRt = rimGo.AddComponent<RectTransform>();
                rimRt.anchorMin = Vector2.zero;
                rimRt.anchorMax = Vector2.one;
                rimRt.offsetMin = Vector2.zero;
                rimRt.offsetMax = Vector2.zero;
                Image rimImg = rimGo.AddComponent<Image>();
                rimImg.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
                rimImg.type = Image.Type.Sliced;
                rimImg.color = new Color(spec.accentCol.r, spec.accentCol.g, spec.accentCol.b, 0.90f);
                rimImg.raycastTarget = false;

                // Bold top glowing capsule accent stripe tucked cleanly inside rounded corners
                GameObject topStrip = new GameObject("TopAccent");
                topStrip.transform.SetParent(card.transform, false);
                RectTransform tsRt = topStrip.AddComponent<RectTransform>();
                tsRt.anchorMin = new Vector2(0f, 1f);
                tsRt.anchorMax = new Vector2(1f, 1f);
                tsRt.pivot = new Vector2(0.5f, 1f);
                tsRt.anchoredPosition = new Vector2(0f, -4f);
                tsRt.sizeDelta = new Vector2(-24f, 8f);
                Image tsImg = topStrip.AddComponent<Image>();
                tsImg.sprite = AlfaVanillaUiTheme.GetPillSprite();
                tsImg.type = Image.Type.Sliced;
                tsImg.color = spec.accentCol;
                tsImg.raycastTarget = false;

                // Bottom subtle capsule glow line
                GameObject botStrip = new GameObject("BotAccent");
                botStrip.transform.SetParent(card.transform, false);
                RectTransform bsRt = botStrip.AddComponent<RectTransform>();
                bsRt.anchorMin = new Vector2(0f, 0f);
                bsRt.anchorMax = new Vector2(1f, 0f);
                bsRt.pivot = new Vector2(0.5f, 0f);
                bsRt.anchoredPosition = new Vector2(0f, 4f);
                bsRt.sizeDelta = new Vector2(-28f, 4f);
                Image bsImg = botStrip.AddComponent<Image>();
                bsImg.sprite = AlfaVanillaUiTheme.GetPillSprite();
                bsImg.type = Image.Type.Sliced;
                bsImg.color = new Color(spec.accentCol.r, spec.accentCol.g, spec.accentCol.b, 0.55f);
                bsImg.raycastTarget = false;

                // Large central icon emblem (harvested vanilla Cyclops sprite or crisp procedural Alterra emblem!)
                float iconSize = Mathf.Min(tileW * 0.56f, tileH * 0.48f);
                GameObject iconGo = new GameObject("Icon");
                iconGo.transform.SetParent(card.transform, false);
                RectTransform iconRt = iconGo.AddComponent<RectTransform>();
                iconRt.anchorMin = new Vector2(0.5f, 0.62f);
                iconRt.anchorMax = new Vector2(0.5f, 0.62f);
                iconRt.pivot = new Vector2(0.5f, 0.5f);
                iconRt.anchoredPosition = Vector2.zero;
                iconRt.sizeDelta = new Vector2(iconSize, iconSize);
                Image iconImg = iconGo.AddComponent<Image>();
                iconImg.preserveAspect = true;
                iconImg.raycastTarget = false;
                Sprite resolvedIcon = spec.icon ?? GetOrCreateProceduralBridgeIcon(spec.title);
                if (resolvedIcon != null)
                {
                    iconImg.sprite = resolvedIcon;
                    iconImg.color = Color.white;
                }
                else
                {
                    iconImg.color = new Color(spec.accentCol.r, spec.accentCol.g, spec.accentCol.b, 0.85f);
                }

                // Bold primary button title (Subnautica Aller SDF TextMeshProUGUI — 1:1 matched across 2x2 & enlarged 4x2!)
                TextMeshProUGUI lbl = AlfaVanillaUiTheme.CreateTmpText(
                    card.transform,
                    "Title",
                    spec.title,
                    38f,
                    AlfaVanillaUiTheme.TextBright,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold,
                    raycastTarget: false);
                lbl.rectTransform.anchorMin = new Vector2(0.04f, 0.16f);
                lbl.rectTransform.anchorMax = new Vector2(0.96f, 0.37f);
                lbl.rectTransform.offsetMin = Vector2.zero;
                lbl.rectTransform.offsetMax = Vector2.zero;

                // Crisp status badge subtitle (Subnautica Aller SDF TextMeshProUGUI — 1:1 matched across 2x2 & enlarged 4x2!)
                TextMeshProUGUI sub = AlfaVanillaUiTheme.CreateTmpText(
                    card.transform,
                    "Badge",
                    spec.badge,
                    25f,
                    spec.accentCol,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold,
                    raycastTarget: false);
                sub.rectTransform.anchorMin = new Vector2(0.04f, 0.04f);
                sub.rectTransform.anchorMax = new Vector2(0.96f, 0.18f);
                sub.rectTransform.offsetMin = Vector2.zero;
                sub.rectTransform.offsetMax = Vector2.zero;

                _bridgeConsoleTiles.Add(new BridgeConsoleTileBinding
                {
                    Key = spec.title,
                    CardBg = cardBg,
                    TopAccent = tsImg,
                    BotAccent = bsImg,
                    RimImg = rimImg,
                    IconImg = iconImg,
                    TitleText = lbl,
                    BadgeText = sub,
                    ActiveBg = new Color(spec.bgCol.r, spec.bgCol.g, spec.bgCol.b, 0.98f),
                    ActiveAccent = new Color(spec.accentCol.r, spec.accentCol.g, spec.accentCol.b, 1f)
                });
            }

            Debug.Log($"[AlfaVanillaCyclops] USER-FIX-110 built rounded TMP {cols}x{rows} console '{mountName}' ({widthMeters:F2}x{heightMeters:F2}m, {tiles.Length} tiles).");
        }

        private float _nextBridgeTileRefresh;
        private string _lastBridgeHoveredTile;

        private void UpdateBridgeConsoleTilesVisuals()
        {
            bool powered = HasPower;
            bool isZh = AlfaLoc.IsChineseLanguage();

            // [B1-06 + B3-02] Refresh console headers: amber "OFFLINE — 0% POWER" / "电力中断 — 0% 离线待机" during 0% blackout,
            // or live bilingual tactical header when powered!
            for (int h = 0; h < _bridgeConsoleHeaders.Count; h++)
            {
                BridgeConsoleHeaderBinding hdr = _bridgeConsoleHeaders[h];
                if (hdr == null || hdr.HeaderText == null) continue;
                AlfaVanillaUiTheme.ApplyTmpFont(hdr.HeaderText);
                if (!powered)
                {
                    hdr.HeaderText.text = AlfaLoc.Get("Alfa_Helm_Offline");
                    hdr.HeaderText.color = AlfaVanillaUiTheme.AccentAmber;
                    if (hdr.HeaderBarBg != null) hdr.HeaderBarBg.color = new Color(0.24f, 0.12f, 0.02f, 0.94f);
                }
                else
                {
                    hdr.HeaderText.text = AlfaLoc.Get(hdr.HeaderLocKey);
                    hdr.HeaderText.color = SilentRunning ? new Color(1.0f, 0.36f, 0.34f, 1f) : AlfaVanillaUiTheme.TextCyan;
                    if (hdr.HeaderBarBg != null) hdr.HeaderBarBg.color = AlfaVanillaUiTheme.HeaderBarFill;
                }
            }

            // [B3-02] Keep Starboard SubName Screen 4 preset buttons synced with active language
            for (int p = 0; p < _presetBezelLabels.Count; p++)
            {
                PresetBezelLabelBinding pb = _presetBezelLabels[p];
                if (pb == null || pb.LabelText == null) continue;
                AlfaVanillaUiTheme.ApplyTmpFont(pb.LabelText);
                pb.LabelText.fontSize = isZh ? 21f : 25f;
                pb.LabelText.text = AlfaLoc.Get(pb.LocKey);
            }

            if (_bridgeConsoleTiles.Count == 0) return;

            Color inactiveBg = new Color(0.03f, 0.06f, 0.10f, 0.94f);
            Color inactiveIconCol = new Color(0.48f, 0.58f, 0.68f, 0.65f);
            Color inactiveTitleCol = new Color(0.56f, 0.66f, 0.76f, 0.72f);
            Color inactiveBadgeCol = !powered ? new Color(0.88f, 0.58f, 0.18f, 0.78f) : new Color(0.48f, 0.58f, 0.68f, 0.65f);

            bool hasFireMod = (_upgradeConsole != null && _upgradeConsole.HasFireSuppression) ||
                              (DamageFireSystem != null && DamageFireSystem.FireSuppressionInstalled);
            bool fireWarnFlash = Time.unscaledTime < _fireSuppressWarnUntil;
            bool fireSuppressRunning = hasFireMod &&
                                       ((DamageFireSystem != null && DamageFireSystem.LastFireSuppressionTime > 0.01f && Time.time - DamageFireSystem.LastFireSuppressionTime < 4.5f) ||
                                        (Time.unscaledTime - _lastFireSuppressionUiTime < 4.5f));
            bool hoverFresh = (Time.unscaledTime - AlfaBridgeButtonTarget.LastHoverTime) < 0.12f;
            string hoveredKey = hoverFresh ? AlfaBridgeButtonTarget.LastHoveredTileKey : null;

            for (int i = 0; i < _bridgeConsoleTiles.Count; i++)
            {
                BridgeConsoleTileBinding t = _bridgeConsoleTiles[i];
                if (t == null || t.CardBg == null) continue;

                AlfaVanillaUiTheme.ApplyTmpFont(t.TitleText);
                AlfaVanillaUiTheme.ApplyTmpFont(t.BadgeText);

                bool isHovered = hoverFresh && !string.IsNullOrEmpty(hoveredKey) &&
                                 string.Equals(hoveredKey, t.Key, StringComparison.OrdinalIgnoreCase);

                bool isActive = false;
                string titleStr = t.Key;
                string badge = "OFF";
                bool useAmberWarn = false;

                switch (t.Key)
                {
                    case "ENGINE":
                        titleStr = AlfaLoc.Pick("ENGINE", "主引擎", "ДВИГАТЕЛЬ");
                        isActive = powered && EngineRunning;
                        badge = !powered
                            ? AlfaLoc.Pick("0% PWR", "断电", "НЕТ ПИТ.")
                            : (isActive ? AlfaLoc.Pick("ONLINE", "在线", "В СЕТИ") : AlfaLoc.Pick("OFFLINE", "停机", "ОТКЛ."));
                        break;
                    case "SLOW":
                        titleStr = AlfaLoc.Pick("SLOW", "慢速", "МАЛЫЙ");
                        isActive = powered && EngineRunning && SpeedMode == AlfaSpeedMode.AheadSlow;
                        badge = !powered ? "--" : (isActive ? AlfaLoc.Pick("ACTIVE", "当前", "АКТИВНО") : "1 / 3");
                        break;
                    case "STD":
                        titleStr = AlfaLoc.Pick("STD", "标准", "СРЕДНИЙ");
                        isActive = powered && EngineRunning && SpeedMode == AlfaSpeedMode.AheadStandard;
                        badge = !powered ? "--" : (isActive ? AlfaLoc.Pick("ACTIVE", "当前", "АКТИВНО") : "2 / 3");
                        break;
                    case "FLANK":
                        titleStr = AlfaLoc.Pick("FLANK", "全速", "ПОЛНЫЙ");
                        isActive = powered && EngineRunning && SpeedMode == AlfaSpeedMode.AheadFlank;
                        badge = !powered ? "--" : (isActive ? AlfaLoc.Pick("ACTIVE", "过载", "АКТИВНО") : AlfaLoc.Pick("MAX", "极速", "МАКС."));
                        break;
                    case "SILENT":
                        titleStr = AlfaLoc.Pick("SILENT", "静默", "ТИХИЙ ХОД");
                        isActive = powered && SilentRunning;
                        badge = isActive ? AlfaLoc.Pick("ACTIVE", "开启", "АКТИВНО") : AlfaLoc.Pick("OFF", "关闭", "ВЫКЛ.");
                        break;
                    case "SONAR":
                        titleStr = AlfaLoc.Pick("SONAR", "声呐", "СОНАР");
                        isActive = powered && ARDomeController != null && ARDomeController.IsSonarPulseActive;
                        badge = !powered
                            ? AlfaLoc.Pick("OFFLINE", "离线", "ОТКЛ.")
                            : (isActive ? AlfaLoc.Pick("PINGING", "扫描中", "ПОИСК") : AlfaLoc.Pick("READY", "就绪", "ГОТОВО"));
                        break;
                    case "SHIELD":
                        titleStr = AlfaLoc.Pick("SHIELD", "护盾", "ЩИТ");
                        isActive = powered && ShieldActive;
                        badge = isActive ? AlfaLoc.Pick("ON", "开启", "ВКЛ.") : AlfaLoc.Pick("OFF", "关闭", "ВЫКЛ.");
                        break;
                    case "EXT CAM":
                        titleStr = AlfaLoc.Pick("EXT CAM", "外摄", "КАМЕРЫ");
                        isActive = powered && ExternalCameras != null && ExternalCameras.IsViewingCamera;
                        if (!powered)
                        {
                            badge = AlfaLoc.Pick("OFFLINE", "离线", "ОТКЛ.");
                        }
                        else if (isActive)
                        {
                            int camNum = Mathf.Clamp(ExternalCameras.ActiveCameraIndex + 1, 1, 3);
                            badge = AlfaLoc.Pick($"CAM {camNum}", $"机位 {camNum}", $"КАМ {camNum}");
                        }
                        else
                        {
                            badge = AlfaLoc.Pick("READY", "就绪", "ГОТОВО");
                        }
                        break;
                    case "FIRE SUPPRESS":
                        titleStr = AlfaLoc.Pick("FIRE SUPPRESS", "自动灭火", "ПОЖАРОТУШЕНИЕ");
                        if (fireWarnFlash)
                        {
                            float blink = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 22f);
                            useAmberWarn = blink > 0.35f;
                            isActive = false;
                            badge = AlfaLoc.Pick("NO MOD", "缺模块", "НЕТ МОД.");
                        }
                        else
                        {
                            isActive = powered && fireSuppressRunning;
                            badge = isActive
                                ? AlfaLoc.Pick("ACTIVE", "喷淋中", "АКТИВНО")
                                : (hasFireMod ? AlfaLoc.Pick("READY", "就绪", "ГОТОВО") : AlfaLoc.Pick("NO MOD", "缺模块", "НЕТ МОД."));
                        }
                        break;
                    case "CABIN LIGHTS":
                        titleStr = AlfaLoc.Pick("CABIN LIGHTS", "舱内照明", "СВЕТ В ОТСЕКАХ");
                        isActive = powered && InteriorLightsOn;
                        badge = !powered
                            ? AlfaLoc.Pick("EMERG", "应急光", "АВАР.")
                            : (isActive ? AlfaLoc.Pick("ON", "开启", "ВКЛ.") : AlfaLoc.Pick("OFF", "关闭", "ВЫКЛ."));
                        break;
                    case "FLOODLIGHTS":
                        titleStr = AlfaLoc.Pick("FLOODLIGHTS", "探照灯", "ПРОЖЕКТОРЫ");
                        isActive = powered && FloodlightsOn && !SilentRunning;
                        badge = isActive ? AlfaLoc.Pick("ON", "开启", "ВКЛ.") : AlfaLoc.Pick("OFF", "关闭", "ВЫКЛ.");
                        break;
                    case "SUB HORN":
                        titleStr = AlfaLoc.Pick("SUB HORN", "深海汽笛", "ГУДОК");
                        isActive = Time.unscaledTime - _lastHornTime < 1.35f;
                        badge = isActive ? AlfaLoc.Pick("SOUNDING", "鸣笛中", "СИГНАЛ") : AlfaLoc.Pick("READY", "就绪", "ГОТОВО");
                        break;
                }

                if (t.TitleText != null)
                {
                    t.TitleText.text = titleStr;
                }

                if (useAmberWarn)
                {
                    Color warnBg = new Color(0.42f, 0.20f, 0.03f, 0.98f);
                    Color warnAcc = new Color(1.00f, 0.64f, 0.10f, 1.00f);
                    t.CardBg.color = isHovered ? Color.Lerp(warnBg, AlfaVanillaUiTheme.CardHoverFill, 0.40f) : warnBg;
                    if (t.TopAccent != null) t.TopAccent.color = warnAcc;
                    if (t.BotAccent != null) t.BotAccent.color = new Color(warnAcc.r, warnAcc.g, warnAcc.b, 0.85f);
                    if (t.RimImg != null) t.RimImg.color = isHovered ? AlfaVanillaUiTheme.RimHoverBright : warnAcc;
                    if (t.IconImg != null) t.IconImg.color = warnAcc;
                    if (t.TitleText != null) t.TitleText.color = AlfaVanillaUiTheme.TextBright;
                    if (t.BadgeText != null)
                    {
                        t.BadgeText.color = warnAcc;
                        t.BadgeText.text = badge;
                    }
                }
                else if (isActive)
                {
                    Color acc = t.ActiveAccent;
                    t.CardBg.color = isHovered ? Color.Lerp(t.ActiveBg, AlfaVanillaUiTheme.CardHoverFill, 0.45f) : t.ActiveBg;
                    if (t.TopAccent != null) t.TopAccent.color = isHovered ? AlfaVanillaUiTheme.RimHoverBright : acc;
                    if (t.BotAccent != null) t.BotAccent.color = new Color(acc.r, acc.g, acc.b, 0.85f);
                    if (t.RimImg != null) t.RimImg.color = isHovered ? AlfaVanillaUiTheme.RimHoverBright : new Color(acc.r, acc.g, acc.b, 0.96f);
                    if (t.IconImg != null) t.IconImg.color = Color.white;
                    if (t.TitleText != null) t.TitleText.color = AlfaVanillaUiTheme.TextBright;
                    if (t.BadgeText != null)
                    {
                        t.BadgeText.color = isHovered ? AlfaVanillaUiTheme.RimHoverBright : Color.Lerp(Color.white, acc, 0.55f);
                        t.BadgeText.text = badge;
                    }
                }
                else
                {
                    Color dimAcc = new Color(t.ActiveAccent.r * 0.25f, t.ActiveAccent.g * 0.25f, t.ActiveAccent.b * 0.25f, 0.75f);
                    Color dimRim = new Color(t.ActiveAccent.r * 0.25f, t.ActiveAccent.g * 0.25f, t.ActiveAccent.b * 0.25f, 0.42f);
                    t.CardBg.color = isHovered ? AlfaVanillaUiTheme.CardHoverFill : inactiveBg;
                    if (t.TopAccent != null) t.TopAccent.color = isHovered ? AlfaVanillaUiTheme.RimCyan : dimAcc;
                    if (t.BotAccent != null) t.BotAccent.color = isHovered ? new Color(AlfaVanillaUiTheme.RimCyan.r, AlfaVanillaUiTheme.RimCyan.g, AlfaVanillaUiTheme.RimCyan.b, 0.65f) : new Color(dimAcc.r, dimAcc.g, dimAcc.b, 0.35f);
                    if (t.RimImg != null) t.RimImg.color = isHovered ? AlfaVanillaUiTheme.RimHoverBright : dimRim;
                    if (t.IconImg != null) t.IconImg.color = isHovered ? AlfaVanillaUiTheme.TextBright : inactiveIconCol;
                    if (t.TitleText != null) t.TitleText.color = isHovered ? AlfaVanillaUiTheme.TextBright : inactiveTitleCol;
                    if (t.BadgeText != null)
                    {
                        t.BadgeText.color = isHovered ? AlfaVanillaUiTheme.TextCyan : inactiveBadgeCol;
                        t.BadgeText.text = badge;
                    }
                }
            }
        }

        public static Sprite GetOrCreateProceduralBridgeIcon(string key)
        {
            if (string.IsNullOrEmpty(key)) key = "DEFAULT";
            if (_proceduralBridgeIcons.TryGetValue(key, out Sprite cached) && cached != null)
            {
                return cached;
            }

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = $"Alfa705_ProcIcon_{key.Replace(" ", "_")}",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            Color32[] pixels = new Color32[size * size];
            string k = key.Trim().ToUpperInvariant();

            float DistSeg(Vector2 p, Vector2 a, Vector2 b)
            {
                Vector2 ab = b - a;
                float denom = Vector2.Dot(ab, ab);
                float t = denom > 1e-5f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / denom) : 0f;
                return Vector2.Distance(p, a + ab * t);
            }

            float DistChevron(Vector2 p, float xLeft, float xTip, float yBot, float yMid, float yTop, float halfThick)
            {
                float d1 = DistSeg(p, new Vector2(xLeft, yBot), new Vector2(xTip, yMid));
                float d2 = DistSeg(p, new Vector2(xTip, yMid), new Vector2(xLeft, yTop));
                return Mathf.Min(d1, d2) - halfThick;
            }

            float DistRightArc(Vector2 p, Vector2 center, float radius, float maxAngleDeg, float halfThick)
            {
                Vector2 rel = p - center;
                float ang = Mathf.Atan2(rel.y, rel.x) * Mathf.Rad2Deg;
                if (Mathf.Abs(ang) <= maxAngleDeg)
                {
                    return Mathf.Abs(rel.magnitude - radius) - halfThick;
                }
                float rad = maxAngleDeg * Mathf.Deg2Rad;
                Vector2 pTop = center + new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * radius;
                Vector2 pBot = center + new Vector2(Mathf.Cos(rad), -Mathf.Sin(rad)) * radius;
                return Mathf.Min(Vector2.Distance(p, pTop), Vector2.Distance(p, pBot)) - halfThick;
            }

            float DistHexOutline(Vector2 p, Vector2 center, float radius, float halfThick)
            {
                float best = float.MaxValue;
                for (int s = 0; s < 6; s++)
                {
                    float a0 = (s * 60f + 30f) * Mathf.Deg2Rad;
                    float a1 = ((s + 1) * 60f + 30f) * Mathf.Deg2Rad;
                    Vector2 v0 = center + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * radius;
                    Vector2 v1 = center + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * radius;
                    float d = DistSeg(p, v0, v1);
                    if (d < best) best = d;
                }
                return best - halfThick;
            }

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                    float sdf = 999f;

                    switch (k)
                    {
                        case "SLOW":
                            sdf = DistChevron(p, 22f, 42f, 13f, 32f, 51f, 3.6f);
                            break;

                        case "STD":
                            sdf = Mathf.Min(
                                DistChevron(p, 13f, 30f, 14f, 32f, 50f, 3.2f),
                                DistChevron(p, 31f, 48f, 14f, 32f, 50f, 3.2f));
                            break;

                        case "FLANK":
                            sdf = Mathf.Min(
                                DistChevron(p, 7f, 21f, 15f, 32f, 49f, 2.8f),
                                Mathf.Min(
                                    DistChevron(p, 23f, 37f, 15f, 32f, 49f, 2.8f),
                                    DistChevron(p, 39f, 53f, 15f, 32f, 49f, 2.8f)));
                            break;

                        case "SILENT":
                        {
                            // Acoustic emitter + 3 sound waves crossed out by a bold stealth mute slash
                            float cone = Mathf.Min(
                                DistSeg(p, new Vector2(10f, 26f), new Vector2(10f, 38f)) - 2.4f,
                                Mathf.Min(
                                    DistSeg(p, new Vector2(10f, 38f), new Vector2(22f, 46f)) - 2.4f,
                                    Mathf.Min(
                                        DistSeg(p, new Vector2(22f, 46f), new Vector2(22f, 18f)) - 2.4f,
                                        DistSeg(p, new Vector2(22f, 18f), new Vector2(10f, 26f)) - 2.4f)));
                            float waves = Mathf.Min(
                                DistRightArc(p, new Vector2(21f, 32f), 11f, 40f, 2.3f),
                                Mathf.Min(
                                    DistRightArc(p, new Vector2(21f, 32f), 19f, 42f, 2.3f),
                                    DistRightArc(p, new Vector2(21f, 32f), 27f, 44f, 2.3f)));
                            float baseShape = Mathf.Min(cone, waves);
                            float slashDist = DistSeg(p, new Vector2(12f, 52f), new Vector2(52f, 12f));
                            // Carve clean 2.2px dark separation gap around diagonal mute slash
                            float carved = Mathf.Max(baseShape, 5.4f - slashDist);
                            sdf = Mathf.Min(carved, slashDist - 3.0f);
                            break;
                        }

                        case "SHIELD":
                        {
                            Vector2 c = new Vector2(32f, 32f);
                            float outerHex = DistHexOutline(p, c, 23.5f, 3.0f);
                            float innerHex = DistHexOutline(p, c, 12.5f, 2.0f);
                            float core = Vector2.Distance(p, c) - 4.0f;
                            sdf = Mathf.Min(outerHex, Mathf.Min(innerHex, core));
                            break;
                        }

                        case "SUB HORN":
                        {
                            // Classic air-horn flaring cone + 3 concentric acoustic blast arcs
                            float throat = DistSeg(p, new Vector2(9f, 32f), new Vector2(16f, 32f)) - 4.2f;
                            float bellTop = DistSeg(p, new Vector2(14f, 35f), new Vector2(29f, 47f)) - 2.6f;
                            float bellBot = DistSeg(p, new Vector2(14f, 29f), new Vector2(29f, 17f)) - 2.6f;
                            float bellLip = DistSeg(p, new Vector2(29f, 16f), new Vector2(29f, 48f)) - 2.7f;
                            float hornBody = Mathf.Min(Mathf.Min(throat, bellLip), Mathf.Min(bellTop, bellBot));
                            float arcs = Mathf.Min(
                                DistRightArc(p, new Vector2(27f, 32f), 11f, 42f, 2.4f),
                                Mathf.Min(
                                    DistRightArc(p, new Vector2(27f, 32f), 18.5f, 44f, 2.4f),
                                    DistRightArc(p, new Vector2(27f, 32f), 26f, 46f, 2.4f)));
                            sdf = Mathf.Min(hornBody, arcs);
                            break;
                        }

                        case "ENGINE":
                        {
                            Vector2 c = new Vector2(32f, 30f);
                            Vector2 rel = p - c;
                            float ang = Mathf.Atan2(rel.x, rel.y) * Mathf.Rad2Deg;
                            float ring = (Mathf.Abs(ang) > 34f) ? (Mathf.Abs(rel.magnitude - 18f) - 3.1f) : 999f;
                            float bar = DistSeg(p, new Vector2(32f, 32f), new Vector2(32f, 53f)) - 3.2f;
                            sdf = Mathf.Min(ring, bar);
                            break;
                        }

                        case "SONAR":
                        {
                            Vector2 c = new Vector2(32f, 32f);
                            float r = Vector2.Distance(p, c);
                            float rings = Mathf.Min(Mathf.Abs(r - 23f) - 2.3f, Mathf.Abs(r - 13f) - 2.0f);
                            float dot = r - 3.8f;
                            float sweep = DistSeg(p, c, new Vector2(48f, 48f)) - 2.3f;
                            sdf = Mathf.Min(Mathf.Min(rings, dot), sweep);
                            break;
                        }

                        case "EXT CAM":
                        {
                            float box = Mathf.Max(Mathf.Abs(p.x - 29f) - 18f, Mathf.Abs(p.y - 32f) - 13f);
                            float boxStroke = Mathf.Abs(box) - 2.5f;
                            float lens = Mathf.Abs(Vector2.Distance(p, new Vector2(29f, 32f)) - 6.8f) - 2.3f;
                            float hood = Mathf.Min(
                                DistSeg(p, new Vector2(47f, 27f), new Vector2(56f, 21f)) - 2.4f,
                                Mathf.Min(
                                    DistSeg(p, new Vector2(47f, 37f), new Vector2(56f, 43f)) - 2.4f,
                                    DistSeg(p, new Vector2(56f, 21f), new Vector2(56f, 43f)) - 2.4f));
                            sdf = Mathf.Min(Mathf.Min(boxStroke, lens), hood);
                            break;
                        }

                        case "FIRE SUPPRESS":
                        {
                            float nozzle = DistSeg(p, new Vector2(24f, 50f), new Vector2(40f, 50f)) - 3.0f;
                            float stem = DistSeg(p, new Vector2(32f, 44f), new Vector2(32f, 50f)) - 2.8f;
                            float ray1 = DistSeg(p, new Vector2(28f, 40f), new Vector2(16f, 16f)) - 2.4f;
                            float ray2 = DistSeg(p, new Vector2(32f, 40f), new Vector2(32f, 14f)) - 2.4f;
                            float ray3 = DistSeg(p, new Vector2(36f, 40f), new Vector2(48f, 16f)) - 2.4f;
                            sdf = Mathf.Min(Mathf.Min(nozzle, stem), Mathf.Min(ray1, Mathf.Min(ray2, ray3)));
                            break;
                        }

                        case "CABIN LIGHTS":
                        {
                            float ceiling = DistSeg(p, new Vector2(14f, 48f), new Vector2(50f, 48f)) - 2.8f;
                            float dome = (p.y <= 48f) ? (Mathf.Abs(Vector2.Distance(p, new Vector2(32f, 48f)) - 12f) - 2.5f) : 999f;
                            float r1 = DistSeg(p, new Vector2(22f, 30f), new Vector2(15f, 15f)) - 2.3f;
                            float r2 = DistSeg(p, new Vector2(32f, 28f), new Vector2(32f, 13f)) - 2.3f;
                            float r3 = DistSeg(p, new Vector2(42f, 30f), new Vector2(49f, 15f)) - 2.3f;
                            sdf = Mathf.Min(Mathf.Min(ceiling, dome), Mathf.Min(r1, Mathf.Min(r2, r3)));
                            break;
                        }

                        case "FLOODLIGHTS":
                        {
                            float lampArc = (p.x <= 28f) ? (Mathf.Abs(Vector2.Distance(p, new Vector2(28f, 32f)) - 14f) - 2.8f) : 999f;
                            float lensBar = DistSeg(p, new Vector2(28f, 18f), new Vector2(28f, 46f)) - 2.6f;
                            float b1 = DistSeg(p, new Vector2(34f, 42f), new Vector2(55f, 47f)) - 2.4f;
                            float b2 = DistSeg(p, new Vector2(34f, 32f), new Vector2(56f, 32f)) - 2.4f;
                            float b3 = DistSeg(p, new Vector2(34f, 22f), new Vector2(55f, 17f)) - 2.4f;
                            sdf = Mathf.Min(Mathf.Min(lampArc, lensBar), Mathf.Min(b1, Mathf.Min(b2, b3)));
                            break;
                        }

                        default:
                            sdf = Mathf.Abs(Vector2.Distance(p, new Vector2(32f, 32f)) - 18f) - 3.0f;
                            break;
                    }

                    float alpha = Mathf.Clamp01(0.5f - sdf / 1.15f);
                    byte ab = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255f), 0, 255);
                    pixels[y * size + x] = new Color32(255, 255, 255, ab);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            sp.name = tex.name + "_Sprite";
            sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _proceduralBridgeIcons[key] = sp;
            return sp;
        }

        private Vector3 ResolveBridgeTableFloorAnchor(string anchorName, string legacyPedestalName, Vector3 fallbackFloorPos)
        {
            Transform anchor = Rig != null ? Rig.FindNode(anchorName) : null;
            if (anchor == null)
            {
                Transform[] all = GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].name == anchorName)
                    {
                        anchor = all[i];
                        break;
                    }
                }
            }
            if (anchor != null)
            {
                Vector3 lp = transform.InverseTransformPoint(anchor.position);
                return new Vector3(lp.x, 0.06f, lp.z);
            }

            Transform legacy = Rig != null ? Rig.FindNode(legacyPedestalName) : null;
            if (legacy != null)
            {
                Renderer r = legacy.GetComponentInChildren<Renderer>();
                if (r != null)
                {
                    Vector3 lp = transform.InverseTransformPoint(r.bounds.center);
                    return new Vector3(lp.x, 0.06f, lp.z);
                }
            }
            return fallbackFloorPos;
        }

        private static Transform FindCyclopsBridgeTableMeshRoot(Component comp, Transform prefabRoot)
        {
            if (comp == null || prefabRoot == null) return null;

            // 1. Check comp itself & direct ancestors (0..3 hops) for any physical console/emitter MeshRenderer
            Transform cur = comp.transform;
            for (int depth = 0; depth < 4 && cur != null && cur != prefabRoot; depth++)
            {
                if (HasSolidMeshInRange(cur, 0.08f, 2.20f))
                {
                    string cn = cur.name.ToLowerInvariant();
                    if (!cn.Contains("interior") && !cn.Contains("hull") && !cn.Contains("bridge_mesh") && !cn.Contains("cyclops_sub"))
                        return cur;
                }
                cur = cur.parent;
            }

            // 2. Fallback: find nearest bounded Cyclops console/holo/radar/projector/display mesh subtree near the HUD component
            Vector3 refPos = comp.transform.position;
            Transform best = null;
            float bestDist = 3.2f;
            var renderers = prefabRoot.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (mr == null) continue;
                string rn = mr.gameObject.name.ToLowerInvariant();
                bool nameHint = rn.Contains("holo") || rn.Contains("console") || rn.Contains("radar") ||
                                rn.Contains("sonar") || rn.Contains("projector") || rn.Contains("pedestal") ||
                                rn.Contains("table") || rn.Contains("display") || rn.Contains("helm");
                if (!nameHint) continue;
                if (rn.Contains("cyclops_mini") || rn.Contains("minimap") || rn.Contains("icon") || rn.Contains("glass")) continue;

                float dist = Vector3.Distance(refPos, mr.transform.position);
                if (dist < bestDist && HasSolidMeshInRange(mr.transform, 0.12f, 2.20f))
                {
                    bestDist = dist;
                    best = mr.transform;
                }
            }
            return best;
        }

        private static bool HasSolidMeshInRange(Transform root, float minSpan, float maxSpan)
        {
            if (root == null) return false;
            var mrs = root.GetComponentsInChildren<MeshRenderer>(true);
            if (mrs == null || mrs.Length == 0) return false;
            if (!TryComputeVisualAndUiBounds(root.gameObject, root, out Vector3 bMin, out Vector3 bMax))
                return false;
            Vector3 sz = bMax - bMin;
            float maxD = Mathf.Max(sz.x, Mathf.Max(sz.y, sz.z));
            return maxD >= minSpan && maxD <= maxSpan;
        }

        private bool CloneAndMountCyclopsBridgeTable(
            string mountName,
            Transform sourceNode,
            Transform parentRoot,
            Vector3 floorLocalPos,
            Quaternion localRot,
            float targetWidth,
            float targetHeight,
            float targetDepth,
            out bool isFullPedestal)
        {
            isFullPedestal = false;
            if (sourceNode == null) return false;

            GameObject mountAnchor = new GameObject(mountName);
            mountAnchor.transform.SetParent(parentRoot, false);
            mountAnchor.transform.localPosition = floorLocalPos;
            mountAnchor.transform.localRotation = localRot;

            GameObject srcGo = sourceNode.gameObject;
            bool prevActive = srcGo.activeSelf;
            srcGo.SetActive(false);
            GameObject clone = null;
            try
            {
                clone = Instantiate(srcGo, mountAnchor.transform, false);
            }
            finally
            {
                srcGo.SetActive(prevActive);
            }
            if (clone == null)
            {
                Destroy(mountAnchor);
                return false;
            }

            clone.name = srcGo.name + "_VanillaTableClone";
            StripCyclopsPanelGameplayComponents(clone);

            // Hide vanilla Cyclops mini-sub hologram / sphere / icon overlays inside the cloned table/emitter
            // so ONLY our custom ultra-fine ALFA-705 3D hologram & Geodesic Noise Sphere project above!
            var childRenderers = clone.GetComponentsInChildren<Renderer>(true);
            int remainingSolid = 0;
            for (int i = 0; i < childRenderers.Length; i++)
            {
                Renderer r = childRenderers[i];
                if (r == null) continue;
                string rn = r.gameObject.name.ToLowerInvariant();
                bool isVanillaHologramOverlay = rn.Contains("mini") || rn.Contains("hologram_mesh") ||
                                                rn.Contains("cyclops_holo") || rn.Contains("sub_hologram") ||
                                                rn.Contains("noiserange") || rn.Contains("sonarping") ||
                                                rn.Contains("decoyping") || rn.Contains("damageicon") ||
                                                rn.Contains("fireicon") || rn.Contains("lavalarva");
                if (isVanillaHologramOverlay)
                {
                    r.enabled = false;
                }
                else
                {
                    remainingSolid++;
                }
            }

            if (remainingSolid == 0)
            {
                Destroy(mountAnchor);
                return false;
            }

            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;
            clone.SetActive(true);

            if (!TryComputeVisualAndUiBounds(clone, mountAnchor.transform, out Vector3 min1, out Vector3 max1))
            {
                Destroy(mountAnchor);
                return false;
            }

            Vector3 size1 = max1 - min1;
            if (size1.x < 0.04f && size1.y < 0.04f && size1.z < 0.04f)
            {
                Destroy(mountAnchor);
                return false;
            }

            // Distinguish a full floor-to-top Cyclops console pedestal (tall >= 0.45m) vs a tabletop emitter ring/base!
            isFullPedestal = size1.y >= 0.45f;
            float fitW = isFullPedestal ? targetWidth : 0.48f;
            float fitH = isFullPedestal ? targetHeight : 0.16f;
            float fitD = isFullPedestal ? targetDepth : 0.48f;

            float sx = size1.x > 0.02f ? (fitW / size1.x) : 1f;
            float sy = size1.y > 0.02f ? (fitH / size1.y) : 1f;
            float sz = size1.z > 0.02f ? (fitD / size1.z) : 1f;
            float uniformScale = Mathf.Clamp(Mathf.Min(sy, Mathf.Min(sx, sz)), 0.15f, 2.5f);
            clone.transform.localScale = Vector3.one * uniformScale;

            if (!TryComputeVisualAndUiBounds(clone, mountAnchor.transform, out Vector3 min2, out Vector3 max2))
            {
                Destroy(mountAnchor);
                return false;
            }

            Vector3 center2 = 0.5f * (min2 + max2);
            // Full pedestal sits dead-flush on Upper Deck floor (Y=0.06); tabletop emitter ring seats cleanly on table deck (+0.96m)!
            float targetMinY = isFullPedestal ? 0f : 0.96f;
            clone.transform.localPosition -= new Vector3(center2.x, min2.y - targetMinY, center2.z);
            AlfaVanillaReuseLibrary.SanitizeNullMaterials(clone);
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);

            Debug.Log($"[AlfaVanillaCyclops] Mounted {mountName} (src={srcGo.name}, fullPedestal={isFullPedestal}, scale={uniformScale:F3}, fitSize=({(max2.x - min2.x):F2},{(max2.y - min2.y):F2},{(max2.z - min2.z):F2}))");
            return true;
        }

        private void HideBridgeLegacyPlaceholderObject(string objName)
        {
            Transform t = Rig != null ? Rig.FindNode(objName) : null;
            if (t == null)
            {
                Transform[] all = GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].name == objName)
                    {
                        t = all[i];
                        break;
                    }
                }
            }
            if (t != null) t.gameObject.SetActive(false);
        }

        private static Transform FindCleanCyclopsVisualRoot(Component comp, Transform prefabRoot, float maxDim)
        {
            if (comp == null) return null;
            Transform best = comp.transform;
            Transform cur = comp.transform;

            for (int depth = 0; depth < 3 && cur != null && cur != prefabRoot; depth++)
            {
                bool hasVisual = cur.GetComponentInChildren<Graphic>(true) != null ||
                                 cur.GetComponentInChildren<MeshRenderer>(true) != null ||
                                 cur.GetComponentInChildren<SkinnedMeshRenderer>(true) != null;
                if (hasVisual)
                {
                    best = cur;
                    // If this transform is already a self-contained Canvas or physical sub-panel housing, stop climbing!
                    if (cur.GetComponent<Canvas>() != null)
                        break;
                }

                Transform parent = cur.parent;
                if (parent == null || parent == prefabRoot) break;
                string pn = parent.name.ToLowerInvariant();
                if (pn.Contains("cyclops") && (pn.Contains("bridge") || pn.Contains("root") || pn.Contains("interior") || pn.Contains("helm")))
                    break;
                if (pn == "helmhud" || pn == "bridge" || pn == "interior")
                    break;

                // Stop climbing if parent already contains unrelated wide bridge geometry
                if (TryEstimateRawPrefabSize(parent, out float parentSpan) && parentSpan > maxDim)
                    break;

                cur = parent;
            }

            return best;
        }

        private static bool TryEstimateRawPrefabSize(Transform root, out float maxSpan)
        {
            maxSpan = 0f;
            if (!TryComputeVisualAndUiBounds(root.gameObject, root, out Vector3 bMin, out Vector3 bMax))
                return false;
            Vector3 sz = bMax - bMin;
            maxSpan = Mathf.Max(sz.x, Mathf.Max(sz.y, sz.z));
            return maxSpan > 0.001f;
        }

        private bool CloneAndMountCyclopsPanel(
            string mountName,
            Transform sourceNode,
            Transform parentRoot,
            Vector3 localPos,
            Quaternion localRot,
            float targetW,
            float targetH,
            float maxDepth,
            bool addDarkBackingPlate,
            float backingW,
            float backingH,
            bool hideEngineOffPrompts = false,
            bool activateHiddenUiChildren = false,
            bool flattenChildTilt = false)
        {
            if (sourceNode == null) return false;

            GameObject mountAnchor = new GameObject(mountName);
            mountAnchor.transform.SetParent(parentRoot, false);
            mountAnchor.transform.localPosition = localPos;
            mountAnchor.transform.localRotation = localRot;

            if (addDarkBackingPlate && backingW > 0.01f && backingH > 0.01f)
            {
                CreatePanelDarkBacking(mountName + "_Backing", mountAnchor.transform, Vector3.zero, Quaternion.identity, backingW, backingH, 0.020f);
            }

            GameObject srcGo = sourceNode.gameObject;
            bool prevActive = srcGo.activeSelf;
            srcGo.SetActive(false);
            GameObject clone = null;
            try
            {
                clone = Instantiate(srcGo, mountAnchor.transform, false);
            }
            finally
            {
                srcGo.SetActive(prevActive);
            }
            if (clone == null)
            {
                Destroy(mountAnchor);
                return false;
            }

            clone.name = srcGo.name + "_VanillaClone";
            StripCyclopsPanelGameplayComponents(clone);

            // IT12-03: Hide floating "Engine Offline" side text on LeftHUD so ONLY crisp control buttons center on pedestal!
            if (hideEngineOffPrompts)
            {
                Transform[] allTfs = clone.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < allTfs.Length; i++)
                {
                    Transform t = allTfs[i];
                    if (t == null || t == clone.transform) continue;
                    string tn = t.name.ToLowerInvariant();
                    if (tn.Contains("engineoff") || tn.Contains("engine_off") || tn.Contains("offline") || tn.Contains("warning"))
                    {
                        t.gameObject.SetActive(false);
                    }
                }
            }

            // IT12-03 & GI2-06: Activate default-hidden UI sub-panels while suppressing blank white ColorPicker/Input boxes!
            if (activateHiddenUiChildren)
            {
                Transform[] allTfs = clone.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < allTfs.Length; i++)
                {
                    Transform t = allTfs[i];
                    if (t == null || t == clone.transform) continue;
                    string tn = t.name.ToLowerInvariant();
                    if (tn.Contains("overlay") || tn.Contains("cooldown") || tn.Contains("disabled") || tn.Contains("offtext") ||
                        tn.Contains("colorpicker") || tn.Contains("picker") || tn.Contains("saturation") || tn.Contains("hue"))
                    {
                        t.gameObject.SetActive(false);
                        continue;
                    }
                    if (t.GetComponent<Canvas>() != null || t.GetComponent<Graphic>() != null || tn == "content" || tn.Contains("uipanel") || tn.Contains("canvas"))
                    {
                        t.gameObject.SetActive(true);
                    }
                }

                // GI2-06: Replace any uninitialized solid #FFFFFF spriteless RawImage/Image placeholder (e.g. SubName ColorPicker box!)
                // with sleek translucent dark Alterra navy glass so there is NEVER a blinding white square on SubNameScreen!
                var allGraphics = clone.GetComponentsInChildren<Graphic>(true);
                for (int i = 0; i < allGraphics.Length; i++)
                {
                    Graphic g = allGraphics[i];
                    if (g == null) continue;
                    bool isBlankWhite = (g is RawImage ri && ri.texture == null) ||
                                        (g is Image img && img.sprite == null && g.color.r > 0.82f && g.color.g > 0.82f && g.color.b > 0.82f && g.color.a > 0.6f);
                    if (isBlankWhite)
                    {
                        g.color = new Color(0.05f, 0.16f, 0.28f, 0.72f);
                    }
                }
            }

            // Align cloned Canvas / visual front (-Z) cleanly to mountAnchor (-Z faces viewer, +X right, +Y up)
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;
            clone.SetActive(true);

            // Force WorldSpace Canvas & full visibility on any Cyclops HUD CanvasGroups (which default alpha=0 when unpiloted!)
            var canvases = clone.GetComponentsInChildren<Canvas>(true);
            Canvas primaryCanvas = null;
            for (int i = 0; i < canvases.Length; i++)
            {
                if (canvases[i] == null) continue;
                canvases[i].renderMode = RenderMode.WorldSpace;
                canvases[i].enabled = true;
                if (flattenChildTilt)
                {
                    canvases[i].transform.localRotation = Quaternion.identity;
                }
                if (primaryCanvas == null) primaryCanvas = canvases[i];
            }
            if (flattenChildTilt)
            {
                for (int i = 0; i < clone.transform.childCount; i++)
                {
                    Transform child = clone.transform.GetChild(i);
                    if (child != null && child.GetComponent<RectTransform>() != null)
                    {
                        child.localRotation = Quaternion.identity;
                    }
                }
            }
            var groups = clone.GetComponentsInChildren<CanvasGroup>(true);
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i] == null) continue;
                groups[i].alpha = 1f;
                groups[i].interactable = false;
                groups[i].blocksRaycasts = false;
            }

            // Ensure primary Canvas faces mountAnchor's front (-Z) cleanly even if sub-child was rotated inside Cyclops
            if (!flattenChildTilt && primaryCanvas != null && primaryCanvas.transform != clone.transform)
            {
                Quaternion relRot = Quaternion.Inverse(clone.transform.rotation) * primaryCanvas.transform.rotation;
                clone.transform.localRotation = Quaternion.Inverse(relRot);
            }

            if (!TryComputeVisualAndUiBounds(clone, mountAnchor.transform, out Vector3 min1, out Vector3 max1))
            {
                Destroy(mountAnchor);
                return false;
            }

            Vector3 size1 = max1 - min1;
            if (size1.x < 0.005f && size1.y < 0.005f)
            {
                Destroy(mountAnchor);
                return false;
            }

            float scaleX = size1.x > 0.005f ? (targetW / size1.x) : 1f;
            float scaleY = size1.y > 0.005f ? (targetH / size1.y) : 1f;
            float uniformScale = Mathf.Min(scaleX, scaleY);
            if (size1.z > 0.01f && size1.z * uniformScale > maxDepth)
            {
                uniformScale = Mathf.Min(uniformScale, maxDepth / size1.z);
            }
            // IT12-03: Allow pixel-unit WorldSpace Canvases (800..1500px) to scale down cleanly to 0.32m x 0.21m!
            uniformScale = Mathf.Clamp(uniformScale, 0.00004f, 4.0f);
            clone.transform.localScale = Vector3.one * uniformScale;

            if (!TryComputeVisualAndUiBounds(clone, mountAnchor.transform, out Vector3 min2, out Vector3 max2))
            {
                Destroy(mountAnchor);
                return false;
            }

            Vector3 center2 = 0.5f * (min2 + max2);
            // Seat back face cleanly proud (-Z is forward toward viewer) by 14mm so zero z-fighting with dark glass plate!
            float backZShift = max2.z + 0.014f;
            clone.transform.localPosition -= new Vector3(center2.x, center2.y, backZShift);
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);

            Debug.Log($"[AlfaVanillaCyclops] Mounted {mountName} (src={srcGo.name}, scale={uniformScale:F5}, fitSize=({(max2.x - min2.x):F3},{(max2.y - min2.y):F3},{(max2.z - min2.z):F3}))");
            return true;
        }

        private static void CreatePanelDarkBacking(string name, Transform parent, Vector3 localPos, Quaternion localRot, float width, float height, float thickness)
        {
            GameObject plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.name = name;
            plate.transform.SetParent(parent, false);
            plate.transform.localPosition = localPos;
            plate.transform.localRotation = localRot;
            plate.transform.localScale = new Vector3(width, height, thickness);

            Collider c = plate.GetComponent<Collider>();
            if (c != null) DestroyImmediate(c);

            Renderer r = plate.GetComponent<Renderer>();
            if (r != null)
            {
                // GI4-09: Sleek backlit Cyclops deep-navy glass (#0D1E2E) shared across all bridge panel backings (0 duplicate mats!)
                if (_sharedPanelBackingMaterial == null)
                {
                    _sharedPanelBackingMaterial = CreateSafeMeshMaterial(
                        "Alfa_VanillaPanelBacking_Mat", new Color(0.055f, 0.125f, 0.195f, 1f), false, 0.24f);
                    if (_sharedPanelBackingMaterial.HasProperty("_SpecInt")) _sharedPanelBackingMaterial.SetFloat("_SpecInt", 0.42f);
                    if (_sharedPanelBackingMaterial.HasProperty("_Shininess")) _sharedPanelBackingMaterial.SetFloat("_Shininess", 5.5f);
                    _sharedPanelBackingMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
                }
                r.sharedMaterial = _sharedPanelBackingMaterial;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private static void StripCyclopsPanelGameplayComponents(GameObject root)
        {
            AlfaVanillaReuseLibrary.StripForVisualOnly(
                root,
                preserveUiGraphics: true,
                preserveParticles: false,
                preserveLights: false,
                preserveAudio: false);
        }

        private static bool TryComputeVisualAndUiBounds(GameObject clone, Transform anchor, out Vector3 outMin, out Vector3 outMax)
        {
            outMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            outMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            bool foundAny = false;

            Matrix4x4 worldToAnchor = anchor.worldToLocalMatrix;

            // 1. Measure all VISIBLE UI Graphics (skipping invisible zero-alpha spacer boxes so icons fill pedestals cleanly!)
            Vector3[] corners = new Vector3[4];
            var graphics = clone.GetComponentsInChildren<Graphic>(true);
            for (int i = 0; i < graphics.Length; i++)
            {
                var g = graphics[i];
                if (g == null || !g.enabled || !g.gameObject.activeInHierarchy) continue;
                if (g.color.a < 0.05f) continue;
                RectTransform rt = g.rectTransform;
                if (rt == null) continue;
                rt.GetWorldCorners(corners);
                for (int c = 0; c < 4; c++)
                {
                    EncapsulateBoundsPoint(worldToAnchor.MultiplyPoint3x4(corners[c]), ref outMin, ref outMax);
                    foundAny = true;
                }
            }

            // 2. Measure all solid 3D MeshRenderers / SkinnedMeshRenderers (strictly checking isReadable -> 0 Unity errors!)
            var renderers = clone.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                Mesh mesh = null;
                if (r is SkinnedMeshRenderer smr) mesh = smr.sharedMesh;
                else
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf != null) mesh = mf.sharedMesh;
                }
                if (mesh == null) continue;

                Matrix4x4 toAnchor = worldToAnchor * r.transform.localToWorldMatrix;
                Bounds mb = mesh.bounds;
                Vector3 bMin = mb.min;
                Vector3 bMax = mb.max;
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMin.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMin.y, bMax.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMin.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                EncapsulateBoundsPoint(toAnchor.MultiplyPoint3x4(new Vector3(bMax.x, bMax.y, bMax.z)), ref outMin, ref outMax);
                foundAny = true;
            }

            return foundAny;
        }

        private static void EncapsulateBoundsPoint(Vector3 p, ref Vector3 outMin, ref Vector3 outMax)
        {
            if (p.x < outMin.x) outMin.x = p.x;
            if (p.y < outMin.y) outMin.y = p.y;
            if (p.z < outMin.z) outMin.z = p.z;
            if (p.x > outMax.x) outMax.x = p.x;
            if (p.y > outMax.y) outMax.y = p.y;
            if (p.z > outMax.z) outMax.z = p.z;
        }

        // ==================== PHASE 2 ENGINEERING: VOLUMETRIC BEAMS, BLACKOUT SKY, HULL CREAKS, MAST & SHIELD ====================

        private void EnsureFloodlightPlanktonParticles(Transform floodLightTf, int index)
        {
            if (floodLightTf == null) return;
            Transform existing = floodLightTf.Find("Alfa_FloodlightPlanktonDust");
            if (existing != null)
            {
                ParticleSystem eps = existing.GetComponent<ParticleSystem>();
                if (eps != null && !_floodlightPlanktonFX.Contains(eps))
                {
                    _floodlightPlanktonFX.Add(eps);
                }
                return;
            }

            GameObject dustGo = new GameObject("Alfa_FloodlightPlanktonDust");
            dustGo.transform.SetParent(floodLightTf, false);
            dustGo.transform.localPosition = new Vector3(0f, 0f, 1.2f);
            dustGo.transform.localRotation = Quaternion.identity;

            ParticleSystem ps = dustGo.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 34;
            main.startLifetime = new ParticleSystem.MinMaxCurve(2.6f, 4.1f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(4.2f, 6.8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.032f, 0.068f);
            main.startColor = new Color(0.76f, 0.96f, 1.0f, 0.28f);

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 8.5f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 13.5f;
            shape.radius = 0.24f;

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            Gradient grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.80f, 0.97f, 1.0f), 0f),
                    new GradientColorKey(new Color(0.68f, 0.92f, 1.0f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.85f, 0.18f),
                    new GradientAlphaKey(0.55f, 0.65f),
                    new GradientAlphaKey(0f, 1f)
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            ParticleSystemRenderer psr = dustGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                Material planktonMat = CreateSafeParticleMaterial(
                    $"Alfa_FloodlightPlankton_Mat_{index}",
                    new Color(0.78f, 0.96f, 1.0f, 0.30f),
                    additive: false);
                _ownedRuntimeMaterials.Add(planktonMat);
                psr.sharedMaterial = planktonMat;
                psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                psr.receiveShadows = false;
            }

            _floodlightPlanktonFX.Add(ps);
        }

        private void TryExtractCyclopsVolumetricFloodlightStyle(GameObject cyclopsPrefab)
        {
            if (cyclopsPrefab == null || _volumetricBeamCones.Count == 0) return;

            Material extractedConeMat = null;
            Color extractedLightCol = new Color(0.76f, 0.95f, 1.0f, 1f);

            VFXVolumetricLight[] vfxLights = cyclopsPrefab.GetComponentsInChildren<VFXVolumetricLight>(true);
            if (vfxLights != null && vfxLights.Length > 0)
            {
                for (int i = 0; i < vfxLights.Length && extractedConeMat == null; i++)
                {
                    VFXVolumetricLight vfx = vfxLights[i];
                    if (vfx == null) continue;

                    Light srcLight = vfx.GetComponent<Light>() ?? vfx.GetComponentInChildren<Light>(true);
                    if (srcLight != null)
                    {
                        extractedLightCol = srcLight.color;
                    }

                    Renderer[] childRends = vfx.GetComponentsInChildren<Renderer>(true);
                    for (int r = 0; r < childRends.Length; r++)
                    {
                        if (childRends[r] != null && childRends[r].sharedMaterial != null && childRends[r].sharedMaterial.shader != null)
                        {
                            extractedConeMat = childRends[r].sharedMaterial;
                            break;
                        }
                    }

                    if (extractedConeMat == null)
                    {
                        FieldInfo[] fields = typeof(VFXVolumetricLight).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        for (int f = 0; f < fields.Length; f++)
                        {
                            if (typeof(Material).IsAssignableFrom(fields[f].FieldType))
                            {
                                Material cand = fields[f].GetValue(vfx) as Material;
                                if (cand != null && cand.shader != null)
                                {
                                    extractedConeMat = cand;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            if (extractedConeMat != null)
            {
                Color tint = extractedConeMat.HasProperty("_Color")
                    ? extractedConeMat.GetColor("_Color")
                    : (extractedConeMat.HasProperty("_TintColor") ? extractedConeMat.GetColor("_TintColor") : extractedLightCol);

                _floodConeBaseTint = new Color(
                    Mathf.Clamp(Mathf.Lerp(0.74f, tint.r, 0.45f), 0.62f, 0.92f),
                    Mathf.Clamp(Mathf.Lerp(0.94f, tint.g, 0.45f), 0.84f, 0.99f),
                    Mathf.Clamp(Mathf.Lerp(1.00f, tint.b, 0.45f), 0.92f, 1.00f),
                    0.46f);

                // Only adopt shader directly if it does not depend on per-frame VFXVolumetricLight custom cone uniform matrices
                bool needsCustomUniforms = extractedConeMat.HasProperty("_ConeAngle") ||
                                           extractedConeMat.HasProperty("_LightPos") ||
                                           extractedConeMat.shader.name.IndexOf("VolumetricLight", StringComparison.OrdinalIgnoreCase) >= 0;

                for (int i = 0; i < _volumetricBeamCones.Count; i++)
                {
                    Renderer cone = _volumetricBeamCones[i];
                    if (cone == null || cone.sharedMaterial == null) continue;
                    Material m = cone.sharedMaterial;
                    if (!needsCustomUniforms && extractedConeMat.shader != null)
                    {
                        m.shader = extractedConeMat.shader;
                    }
                    if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", _floodConeBaseTint);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", _floodConeBaseTint);
                }

                HasHarvestedCyclopsVolumetricMaterial = true;
                Debug.Log($"[AlfaVanillaCyclops] B1-04 harvested Cyclops VFXVolumetricLight style (srcShader='{extractedConeMat.shader.name}', customUniforms={needsCustomUniforms}).");
            }
        }

        private void UpdateFloodlightVolumetricViewFade()
        {
            if (!HasPower || !FloodlightsOn || SilentRunning || _volumetricBeamCones.Count == 0) return;

            Camera cam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (cam == null) return;

            if (_floodConeMpb == null) _floodConeMpb = new MaterialPropertyBlock();

            Vector3 camPos = cam.transform.position;
            Vector3 camFwd = cam.transform.forward;

            for (int i = 0; i < _volumetricBeamCones.Count; i++)
            {
                Renderer cone = _volumetricBeamCones[i];
                if (cone == null || !cone.enabled) continue;

                Vector3 beamFwd = cone.transform.forward;
                Vector3 toCam = camPos - cone.transform.position;
                float dist = toCam.magnitude;
                Vector3 toCamDir = dist > 0.001f ? (toCam / dist) : beamFwd;

                // Softly attenuate beam opacity when camera looks straight down the spotlight throat or sits right at the lens
                float axisAlign = Mathf.Clamp01((Vector3.Dot(toCamDir, beamFwd) - 0.76f) / 0.22f);
                float lookInto = Mathf.Clamp01((Vector3.Dot(-camFwd, beamFwd) - 0.60f) / 0.35f);
                float headOnFactor = axisAlign * lookInto;
                float nearLensFade = Mathf.SmoothStep(0.28f, 1.0f, Mathf.Clamp01((dist - 1.2f) / 4.2f));
                float viewFade = Mathf.Lerp(1.0f, 0.22f, headOnFactor) * nearLensFade;

                Color c = _floodConeBaseTint;
                c.a *= viewFade;
                _floodConeMpb.Clear();
                _floodConeMpb.SetColor("_TintColor", c);
                _floodConeMpb.SetColor("_Color", c);
                cone.SetPropertyBlock(_floodConeMpb);
            }
        }

        private void EnsureRuntimeInteriorSkyInstance(mset.Sky sourceTemplate)
        {
            if (sourceTemplate == null || _interiorSkyApplier == null) return;
            if (_runtimeInteriorSkyInstance != null) return;

            try
            {
                GameObject cloneGo = AlfaVanillaReuseLibrary.CloneInactiveSafe(
                    sourceTemplate.gameObject,
                    _interiorSkyApplier.transform,
                    "Alfa_RuntimeInteriorSkyInstance");
                if (cloneGo == null) return;

                MonoBehaviour[] mbs = cloneGo.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < mbs.Length; i++)
                {
                    if (mbs[i] != null && !(mbs[i] is mset.Sky))
                    {
                        try { DestroyImmediate(mbs[i]); } catch { }
                    }
                }
                cloneGo.SetActive(true);

                _runtimeInteriorSkyInstance = cloneGo.GetComponent<mset.Sky>();
                if (_runtimeInteriorSkyInstance != null)
                {
                    _origInteriorMasterIntensity = Mathf.Max(0.25f, _runtimeInteriorSkyInstance.MasterIntensity);
                    _origInteriorDiffIntensity = Mathf.Max(0.25f, _runtimeInteriorSkyInstance.DiffIntensity);
                    _origInteriorSpecIntensity = Mathf.Max(0.20f, _runtimeInteriorSkyInstance.SpecIntensity);
                    _interiorSkyBlackoutInitialized = false;
                }
            }
            catch { }
        }

        private void ApplyInteriorSkyBlackoutDimming(bool isBlackout, bool forceRefresh)
        {
            if (_interiorSkyApplier == null || _runtimeInteriorSkyInstance == null) return;
            if (!forceRefresh && _interiorSkyBlackoutInitialized && _lastInteriorSkyBlackoutState == isBlackout) return;

            _interiorSkyBlackoutInitialized = true;
            _lastInteriorSkyBlackoutState = isBlackout;

            try
            {
                if (isBlackout)
                {
                    _runtimeInteriorSkyInstance.MasterIntensity = _origInteriorMasterIntensity * 0.14f;
                    _runtimeInteriorSkyInstance.DiffIntensity = _origInteriorDiffIntensity * 0.10f;
                    _runtimeInteriorSkyInstance.SpecIntensity = _origInteriorSpecIntensity * 0.10f;
                }
                else
                {
                    _runtimeInteriorSkyInstance.MasterIntensity = _origInteriorMasterIntensity;
                    _runtimeInteriorSkyInstance.DiffIntensity = _origInteriorDiffIntensity;
                    _runtimeInteriorSkyInstance.SpecIntensity = _origInteriorSpecIntensity;
                }

                _runtimeInteriorSkyInstance.Dirty = true;
                try { _runtimeInteriorSkyInstance.ManagedUpdate(); } catch { }
                _interiorSkyApplier.RefreshDirtySky();

                Renderer[] intRends = _interiorSkyApplier.renderers;
                if (intRends != null)
                {
                    for (int i = 0; i < intRends.Length; i++)
                    {
                        if (intRends[i] != null)
                        {
                            try { _runtimeInteriorSkyInstance.Apply(intRends[i], 0); } catch { }
                        }
                    }
                }
            }
            catch { }
        }

        private void UpdateHydrostaticHullCreaks(float dt)
        {
            _ = dt;
            float depth = GetCurrentDepthMeters();
            bool playerAboard = IsPiloting ||
                                (InteriorController != null && InteriorController.IsPlayerInside) ||
                                (ExternalCameras != null && ExternalCameras.IsViewingCamera);

            if (depth <= 250f || !playerAboard)
            {
                _lastHullCreakBand = Mathf.FloorToInt(depth / 65f);
                return;
            }

            float maxCrush = (DamageFireSystem != null && DamageFireSystem.MaxCrushDepth > 100f)
                ? DamageFireSystem.MaxCrushDepth
                : 500f;
            float depthRatio = Mathf.Clamp01(depth / maxCrush);
            float now = Time.unscaledTime;

            int currentBand = Mathf.FloorToInt(depth / 65f);
            if (_lastHullCreakBand < 0)
            {
                _lastHullCreakBand = currentBand;
            }
            else if (currentBand != _lastHullCreakBand && now - _lastHullCreakTime >= 4.0f)
            {
                _lastHullCreakBand = currentBand;
                _lastHullCreakTime = now;
                _nextPeriodicHullCreakTime = now + UnityEngine.Random.Range(14f, 22f);
                AlfaSoundscapeHarvester.PlayHydrostaticHullCreak(transform, depthRatio);
                return;
            }

            if (depthRatio > 0.60f)
            {
                if (_nextPeriodicHullCreakTime <= 0f || _nextPeriodicHullCreakTime < now - 30f)
                {
                    _nextPeriodicHullCreakTime = now + UnityEngine.Random.Range(14f, 22f);
                }
                else if (now >= _nextPeriodicHullCreakTime)
                {
                    _lastHullCreakTime = now;
                    _nextPeriodicHullCreakTime = now + UnityEngine.Random.Range(14f, 22f);
                    AlfaSoundscapeHarvester.PlayHydrostaticHullCreak(transform, depthRatio);
                }
            }
        }

        private void SetupConningPeriscopeMast()
        {
            if (_mastCameraPodTf == null)
            {
                _mastCameraPodTf = (Rig != null ? Rig.FindNode("Conning_Tower_Camera_Lens") : null)
                                   ?? AlfaVanillaReuseLibrary.FindDeepChild(transform, "Conning_Tower_Camera_Lens");
                if (_mastCameraPodTf != null)
                {
                    _mastCameraPodBaseLocalPos = _mastCameraPodTf.localPosition;
                }
            }

            if (!_hasCamDorsalBase && Rig != null && Rig.CamDorsalMount != null)
            {
                _camDorsalBaseLocalPos = Rig.CamDorsalMount.localPosition;
                _hasCamDorsalBase = true;
            }

            Transform existing = transform.Find("Alfa_OptronicPeriscopeMast");
            if (existing != null)
            {
                _optronicMastAssemblyTf = existing;
                return;
            }

            Material sharedTi = Rig != null ? Rig.GetSharedMaterial("MAT_Brushed_Titanium") : null;
            Material tiMat = sharedTi ?? CreateSafeMeshMaterial("Alfa_Periscope_Titanium_Mat", new Color(0.80f, 0.85f, 0.90f, 1f), false, 0f);
            if (sharedTi == null) _ownedRuntimeMaterials.Add(tiMat);

            Material sharedDark = Rig != null ? Rig.GetSharedMaterial("MAT_Anodized_Charcoal") : null;
            Material darkMat = sharedDark ?? CreateSafeMeshMaterial("Alfa_Periscope_Charcoal_Mat", new Color(0.22f, 0.26f, 0.32f, 1f), false, 0f);
            if (sharedDark == null) _ownedRuntimeMaterials.Add(darkMat);

            Material lensMat = CreateSafeMeshMaterial("Alfa_Periscope_Lens_Mat", new Color(0.10f, 0.82f, 0.98f, 1f), false, 1.35f);
            _ownedRuntimeMaterials.Add(lensMat);

            static GameObject MakePart(string name, PrimitiveType prim, Transform parent, Vector3 pos, Vector3 scale, Material mat)
            {
                GameObject go = GameObject.CreatePrimitive(prim);
                go.name = name;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = pos;
                go.transform.localScale = scale;
                Collider col = go.GetComponent<Collider>();
                if (col != null) DestroyImmediate(col);
                Renderer r = go.GetComponent<Renderer>();
                if (r != null)
                {
                    r.sharedMaterial = mat;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                }
                return go;
            }

            // Retracted base sits at Y=3.52m inside Conning_Tower_Mast_Housing (Z=10.25m) so top cap at +1.44m sits flush at Y=4.96m!
            GameObject mastRoot = new GameObject("Alfa_OptronicPeriscopeMast");
            mastRoot.transform.SetParent(transform, false);
            mastRoot.transform.localPosition = new Vector3(0f, 3.52f, 10.25f);
            mastRoot.transform.localRotation = Quaternion.identity;
            _optronicMastAssemblyTf = mastRoot.transform;

            MakePart("Mast_LowerHydraulicTube", PrimitiveType.Cylinder, mastRoot.transform, new Vector3(0f, 0.62f, 0f), new Vector3(0.18f, 0.62f, 0.18f), tiMat);
            MakePart("Mast_UpperTelescopingTube", PrimitiveType.Cylinder, mastRoot.transform, new Vector3(0f, 1.05f, 0f), new Vector3(0.125f, 0.32f, 0.125f), darkMat);
            MakePart("Mast_OptronicHeadPod", PrimitiveType.Capsule, mastRoot.transform, new Vector3(0f, 1.32f, 0f), new Vector3(0.25f, 0.16f, 0.28f), darkMat);
            GameObject lensGo = MakePart("Mast_OptronicWindow", PrimitiveType.Sphere, mastRoot.transform, new Vector3(0f, 1.33f, 0.08f), new Vector3(0.16f, 0.11f, 0.16f), lensMat);
            _optronicMastLensRenderer = lensGo.GetComponent<Renderer>();

            GameObject radarPivot = new GameObject("Mast_SurfaceSearchRadarPivot");
            radarPivot.transform.SetParent(mastRoot.transform, false);
            radarPivot.transform.localPosition = new Vector3(0f, 1.45f, -0.02f);
            _optronicRadarBarTf = radarPivot.transform;
            MakePart("Mast_RadarCrossBar", PrimitiveType.Cube, radarPivot.transform, Vector3.zero, new Vector3(0.46f, 0.035f, 0.075f), tiMat);

            // Telescoping piston collar directly beneath Conning_Tower_Camera_Lens (X=0, Z=11.31) so raising the lens pod has solid support
            GameObject camCollarRoot = new GameObject("Alfa_CameraPodHydraulicCollar");
            camCollarRoot.transform.SetParent(transform, false);
            camCollarRoot.transform.localPosition = new Vector3(0f, 4.38f, 11.31f);
            _cameraPodCollarTf = camCollarRoot.transform;
            MakePart("CameraPod_PistonTube", PrimitiveType.Cylinder, camCollarRoot.transform, Vector3.zero, new Vector3(0.22f, 0.32f, 0.22f), tiMat);

            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(mastRoot, transform);
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(camCollarRoot, transform);
        }

        private void UpdateConningPeriscopeMast(float dt)
        {
            if (_optronicMastAssemblyTf == null && _mastCameraPodTf == null) return;

            bool viewCam = ExternalCameras != null && ExternalCameras.IsViewingCamera;
            bool sonarActive = ARDomeController != null && ARDomeController.IsSonarPulseActive;
            bool shallowPeriscopeDepth = GetCurrentDepthMeters() < 12f;
            bool flankRetract = EngineRunning && SpeedMode == AlfaSpeedMode.AheadFlank && !viewCam;

            float targetExt = 0f;
            if (HasPower && !SilentRunning && !flankRetract)
            {
                if (viewCam || sonarActive || shallowPeriscopeDepth)
                {
                    targetExt = 1f;
                }
            }

            _periscopeMastExtension01 = Mathf.MoveTowards(_periscopeMastExtension01, targetExt, dt * 0.68f);
            float smooth = Mathf.SmoothStep(0f, 1f, _periscopeMastExtension01);

            if (_optronicMastAssemblyTf != null)
            {
                _optronicMastAssemblyTf.localPosition = new Vector3(0f, 3.52f + smooth * 1.42f, 10.25f);
            }
            if (_optronicRadarBarTf != null)
            {
                if (_periscopeMastExtension01 > 0.25f && HasPower && !SilentRunning)
                {
                    _optronicRadarBarTf.Rotate(Vector3.up, 110f * dt, Space.Self);
                }
                else
                {
                    _optronicRadarBarTf.localRotation = Quaternion.RotateTowards(_optronicRadarBarTf.localRotation, Quaternion.identity, 160f * dt);
                }
            }
            if (_optronicMastLensRenderer != null && _optronicMastLensRenderer.sharedMaterial != null)
            {
                Material lm = _optronicMastLensRenderer.sharedMaterial;
                float lensGlow = (HasPower && !SilentRunning && _periscopeMastExtension01 > 0.1f) ? 1.35f : 0f;
                Color lc = lensGlow > 0f ? new Color(0.10f, 0.82f, 0.98f, 1f) : new Color(0.06f, 0.10f, 0.14f, 1f);
                if (lm.HasProperty("_Color")) lm.SetColor("_Color", lc);
                if (lm.HasProperty("_GlowColor")) lm.SetColor("_GlowColor", lensGlow > 0f ? lc : Color.black);
                if (lm.HasProperty("_GlowStrength")) lm.SetFloat("_GlowStrength", lensGlow);
                if (lm.HasProperty("_GlowStrengthNight")) lm.SetFloat("_GlowStrengthNight", lensGlow);
            }

            float podLift = smooth * 0.50f;
            if (_mastCameraPodTf != null)
            {
                _mastCameraPodTf.localPosition = _mastCameraPodBaseLocalPos + new Vector3(0f, podLift, 0f);
            }
            if (_cameraPodCollarTf != null)
            {
                _cameraPodCollarTf.localPosition = new Vector3(0f, 4.38f + podLift * 0.65f, 11.31f);
            }
            if (_hasCamDorsalBase && Rig != null && Rig.CamDorsalMount != null)
            {
                Rig.CamDorsalMount.localPosition = _camDorsalBaseLocalPos + new Vector3(0f, podLift, 0f);
            }
        }

        private static Mesh BuildConformalSubmarineShieldMesh()
        {
            const int zRings = 48;
            const int segs = 40;
            const float zMin = -31.8f;
            const float zMax = +31.2f;
            const float baseMidR = 4.54f; // > 4.00m cylindrical hull across entire [-24.5m, +24.5m] body!

            var verts = new List<Vector3>((zRings + 1) * (segs + 1));
            var uvs = new List<Vector2>((zRings + 1) * (segs + 1));
            var tris = new List<int>(zRings * segs * 6);

            for (int rz = 0; rz <= zRings; rz++)
            {
                float tz = (float)rz / zRings;
                float z = Mathf.Lerp(zMin, zMax, tz);

                float rHull;
                if (z > 24.5f)
                {
                    float u = Mathf.Clamp01((z - 24.5f) / (zMax - 24.5f));
                    rHull = baseMidR * Mathf.Pow(Mathf.Max(0f, 1f - u * u), 0.42f);
                }
                else if (z < -24.5f)
                {
                    float u = Mathf.Clamp01((-24.5f - z) / (-24.5f - zMin));
                    rHull = baseMidR * Mathf.Pow(Mathf.Max(0f, 1f - u * u), 0.38f);
                }
                else
                {
                    rHull = baseMidR;
                }

                // Smooth dorsal Conning Sail blister over Z in [-1.2m, +16.2m] reaching Y = +5.56m (> +5.00m sail deck)
                float sailFactorZ = 0f;
                if (z > -1.2f && z < 16.2f)
                {
                    float sNorm = (z - 7.5f) / 8.7f;
                    sailFactorZ = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(1f - sNorm * sNorm));
                }

                for (int s = 0; s <= segs; s++)
                {
                    float ts = (float)s / segs;
                    float ang = ts * Mathf.PI * 2f;
                    float cx = Mathf.Cos(ang);
                    float sy = Mathf.Sin(ang);

                    float x = cx * rHull;
                    float y = sy * rHull;

                    if (sailFactorZ > 0.001f && sy > 0.15f)
                    {
                        float crownWeight = Mathf.Pow(Mathf.Clamp01((sy - 0.15f) / 0.85f), 2.2f);
                        y += sailFactorZ * crownWeight * 1.12f;
                    }

                    verts.Add(new Vector3(x, y, z));
                    // Uniform equilateral honeycomb tiling along 63m length and 28.5m circumference
                    uvs.Add(new Vector2(ts * 4.5f, tz * 9.8f));
                }
            }

            int stride = segs + 1;
            for (int rz = 0; rz < zRings; rz++)
            {
                for (int s = 0; s < segs; s++)
                {
                    int a = rz * stride + s;
                    int b = a + stride;
                    int c = a + 1;
                    int d = b + 1;

                    tris.Add(a);
                    tris.Add(b);
                    tris.Add(d);

                    tris.Add(a);
                    tris.Add(d);
                    tris.Add(c);
                }
            }

            Mesh mesh = new Mesh { name = "Alfa705_ConformalHexShield_Mesh" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static string GetHierarchyPath(Transform t, Transform root)
        {
            if (t == null) return "<null>";
            string path = t.name;
            Transform cur = t.parent;
            int guard = 0;
            while (cur != null && cur != root && guard++ < 16)
            {
                path = cur.name + "/" + path;
                cur = cur.parent;
            }
            return path;
        }
    }
}
