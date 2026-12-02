using System;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class 8-Slot Cyclops-Compatible Upgrade Console (X=42.4m):
    /// Supports ALL 10 vanilla Cyclops upgrade modules:
    /// - Depth MK1 (900m) / MK2 (1300m) / MK3 (1700m)
    /// - Engine Efficiency (PowerUpgradeModule)
    /// - Shield Generator (active invulnerability dome + LavaLarva shock/repel)
    /// - Sonar Upgrade
    /// - Thermal Reactor Module
    /// - Fire Suppression System
    /// - Docking Bay Repair Module
    /// - Decoy Tube Upgrade (1 -> 5 capacity)
    /// </summary>
    public class UpgradeConsoleSystem : MonoBehaviour
    {
        public const int MaxUpgradeSlots = 8;
        public const float BaseCrushDepth = 500f;
        public const float ShieldEnergyPerSecond = 50f;
        public const float FireSuppressionCooldown = 30f;

        public static readonly TechType[] SupportedCyclopsModules =
        {
            TechType.CyclopsHullModule1,
            TechType.CyclopsHullModule2,
            TechType.CyclopsHullModule3,
            TechType.PowerUpgradeModule,
            TechType.CyclopsShieldModule,
            TechType.CyclopsSonarModule,
            TechType.CyclopsThermalReactorModule,
            TechType.CyclopsFireSuppressionModule,
            TechType.CyclopsSeamothRepairModule,
            TechType.CyclopsDecoyModule
        };

        public ItemsContainer UpgradeContainer { get; private set; }

        // Installed module tracking (supports both PDA ItemsContainer & programmatic test installation)
        private readonly List<TechType> _installedModules = new List<TechType>(MaxUpgradeSlots);
        private readonly List<TechType> _programmaticModules = new List<TechType>(MaxUpgradeSlots);

        private Transform _storageRoot;
        private AlfaSubRig _rig;
        private AlfaSubController _subController;
        private AlfaDamageFireSystem _damageFire;
        private NuclearPowerGridSystem _powerGrid;
        private DecoyLauncherSystem _decoyLauncher;
        private LiveMixin _liveMixin;
        private CrushDamage _crushDamage;

        private GameObject _shieldDomeObj;
        private Renderer _shieldDomeRenderer;
        private Material _shieldDomeMat;
        private float _lavaLarvaPulseTimer;
        private float _lastFireSuppressionTime = -999f;
        private bool _initialized;
        private bool _vanillaUpgradeAssetsRequested;
        private readonly Transform[] _chipSlotAnchors = new Transform[MaxUpgradeSlots];
        private readonly Dictionary<TechType, GameObject> _chipPrefabs = new Dictionary<TechType, GameObject>();
        private readonly GameObject[] _mountedSlotChips = new GameObject[MaxUpgradeSlots];
        private readonly TechType[] _mountedSlotTypes = new TechType[MaxUpgradeSlots];
        public int VanillaUpgradeVisualsMountedCount { get; private set; }
        public bool HasVanillaHexShieldMaterial { get; private set; }

        // Public computed capabilities
        public float CurrentCrushDepth { get; private set; } = BaseCrushDepth;
        public float EngineEfficiencyMultiplier { get; private set; } = 1f;
        public bool HasShieldModule { get; private set; }
        public bool IsShieldActive { get; private set; }
        public bool HasSonarModule { get; private set; }
        public bool HasThermalReactor { get; private set; }
        public bool HasFireSuppression { get; private set; }
        public bool HasDockingBayRepair { get; private set; }
        public bool HasDecoyTubeUpgrade { get; private set; }
        public bool HasMhdOverdrive { get; private set; }
        public bool HasAnechoicCoating { get; private set; }
        public bool HasCherenkovCogen { get; private set; }
        public int InstalledSlotCount => _installedModules.Count;
        public int LastFireSuppressionDousedCount { get; private set; }
        public int LavaLarvaRepelCount { get; private set; }

        public event Action OnUpgradesRecalculated;
        public event Action<bool> OnShieldStateChanged;

        private void Awake()
        {
            Initialize();
        }

        public static TechType[] GetAllAllowedModules()
        {
            var list = new List<TechType>(SupportedCyclopsModules.Length + 3);
            list.AddRange(SupportedCyclopsModules);
            if (AlfaCustomModulesCraftable.MhdOverdriveTechType != TechType.None)
                list.Add(AlfaCustomModulesCraftable.MhdOverdriveTechType);
            if (AlfaCustomModulesCraftable.AnechoicCoatingTechType != TechType.None)
                list.Add(AlfaCustomModulesCraftable.AnechoicCoatingTechType);
            if (AlfaCustomModulesCraftable.CherenkovCogenTechType != TechType.None)
                list.Add(AlfaCustomModulesCraftable.CherenkovCogenTechType);
            return list.ToArray();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _rig = GetComponent<AlfaSubRig>();
            _subController = GetComponent<AlfaSubController>();
            _damageFire = GetComponent<AlfaDamageFireSystem>();
            _powerGrid = GetComponent<NuclearPowerGridSystem>() ?? GetComponentInChildren<NuclearPowerGridSystem>(true);
            _decoyLauncher = GetComponent<DecoyLauncherSystem>() ?? GetComponentInChildren<DecoyLauncherSystem>(true);
            _liveMixin = (_rig != null && _rig.LiveMixin != null) ? _rig.LiveMixin : GetComponent<LiveMixin>();
            _crushDamage = GetComponent<CrushDamage>();

            var rootObj = new GameObject("UpgradeConsole_StorageRoot");
            rootObj.transform.SetParent(transform, false);
            _storageRoot = rootObj.transform;

            UpgradeContainer = new ItemsContainer(MaxUpgradeSlots, 1, _storageRoot, "Alfa 8-Slot Cyclops Upgrade Console", null);
            UpgradeContainer.SetAllowedTechTypes(GetAllAllowedModules());
            UpgradeContainer.onAddItem += _ => RecalculateUpgrades();
            UpgradeContainer.onRemoveItem += _ => RecalculateUpgrades();

            CreateShieldDomeVisual();
            CreateInteractiveConsoles();
            RecalculateUpgrades();
            TryStartVanillaUpgradeAssets();
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaUpgradeAssets();
        }

        private void TryStartVanillaUpgradeAssets()
        {
            if (!_vanillaUpgradeAssetsRequested && gameObject.activeInHierarchy)
            {
                _vanillaUpgradeAssetsRequested = true;
                StartCoroutine(MountVanillaUpgradeAndShieldAssetsRoutine());
            }
        }

        /// <summary>
        /// Wave 1 & 2 Approved Vanilla Reuse (R-26 & R-32):
        /// - R-26: Official Cyclops UpgradeConsole housing + 8 dynamic physical Cyclops*Module chips mounted live
        /// - R-32: Official Cyclops SubRoot.shieldFX hexagonal honeycomb energy shield shader on our 60m dome!
        /// </summary>
        private System.Collections.IEnumerator MountVanillaUpgradeAndShieldAssetsRoutine()
        {
            var root = transform.Find("Alfa_VanillaUpgradeConsoleVisuals") ?? new GameObject("Alfa_VanillaUpgradeConsoleVisuals").transform;
            root.SetParent(transform, false);

            GameObject cyclopsPrefab = null;
            yield return AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(p => cyclopsPrefab = p);
            // Right-side 8-Slot Upgrade Console cabinet (GI4-06B: X_u = +0.60m dead-center on all 8 cyan slots, Row 2 lowered -0.09m!)
            Vector3 consolePos = NuclearPowerGridSystem.ShipToUnityLocal(42.54f, -1.42f, 0.60f);

            if (cyclopsPrefab != null)
            {
                // R-32: Extract official Cyclops SubRoot.shieldFX hexagonal shield shader material onto _shieldDomeRenderer
                var subRoot = cyclopsPrefab.GetComponent<SubRoot>() ?? cyclopsPrefab.GetComponentInChildren<SubRoot>(true);
                if (subRoot != null && subRoot.shieldFX != null && _shieldDomeRenderer != null)
                {
                    var fxRend = subRoot.shieldFX.GetComponentInChildren<Renderer>(true);
                    if (fxRend != null && fxRend.sharedMaterial != null)
                    {
                        if (_shieldDomeMat != null) Destroy(_shieldDomeMat);
                        _shieldDomeMat = new Material(fxRend.sharedMaterial);
                        _shieldDomeRenderer.sharedMaterial = _shieldDomeMat;
                        HasVanillaHexShieldMaterial = true;
                        VanillaUpgradeVisualsMountedCount++;
                    }
                }

                // R-26: Official Cyclops UpgradeConsole chip bay housing
                var upgComp = cyclopsPrefab.GetComponentInChildren<UpgradeConsole>(true);
                Transform upgNode = (upgComp != null ? upgComp.transform : null)
                                 ?? AlfaVanillaReuseLibrary.FindDeepChild(cyclopsPrefab.transform, "UpgradeConsole");
                if (upgNode != null)
                {
                    var anchor = new GameObject("VanillaCyclopsUpgradeConsoleAnchor");
                    anchor.transform.SetParent(root, false);
                    anchor.transform.localPosition = consolePos;
                    anchor.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                    var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(upgNode.gameObject, anchor.transform, "Vanilla_Cyclops_UpgradeConsole");
                    if (clone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true);
                        clone.transform.localPosition = Vector3.zero;
                        clone.transform.localRotation = Quaternion.identity;
                        clone.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, anchor.transform, new Vector3(0.76f, 0.60f, 0.20f), alignBottomToZero: false))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                            VanillaUpgradeVisualsMountedCount++;
                        }
                        else
                        {
                            Destroy(clone);
                        }
                    }
                }
            }

            // Create 8 physical module chip anchors (2 rows x 4 cols) locked to slimmed C-14 bay centers (USER-FIX-40 #452):
            // X_u = 0.180 + col * 0.190 (0.180, 0.370, 0.560, 0.750m), Y_u = -1.560 (top) / -1.930 (bottom), Z_u = -12.63m!
            for (int i = 0; i < MaxUpgradeSlots; i++)
            {
                int col = i % 4;
                int row = i / 4;
                var slotGo = new GameObject($"UpgradeChipSlot_{i + 1}");
                slotGo.transform.SetParent(root, false);
                slotGo.transform.localPosition = new Vector3(0.180f + col * 0.190f, row == 0 ? -1.560f : -1.930f, -12.63f);
                slotGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                _chipSlotAnchors[i] = slotGo.transform;
            }

            // Preload real vanilla Cyclops upgrade chip prefabs + custom module fallback visual chips
            TechType[] allMods = GetAllAllowedModules();
            for (int i = 0; i < allMods.Length; i++)
            {
                TechType tt = allMods[i];
                GameObject p = null;
                yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(tt, loaded => p = loaded);
                if (p == null && _chipPrefabs.TryGetValue(TechType.CyclopsShieldModule, out GameObject fallbackChip))
                {
                    p = fallbackChip;
                }
                if (p != null) _chipPrefabs[tt] = p;
            }

            SyncVanillaUpgradeChipVisuals();
        }

        private void SyncVanillaUpgradeChipVisuals()
        {
            if (_chipSlotAnchors[0] == null) return;
            for (int i = 0; i < MaxUpgradeSlots; i++)
            {
                TechType want = i < _installedModules.Count ? _installedModules[i] : TechType.None;
                if (_mountedSlotTypes[i] == want && (want == TechType.None || _mountedSlotChips[i] != null))
                    continue;

                if (_mountedSlotChips[i] != null)
                {
                    Destroy(_mountedSlotChips[i]);
                    _mountedSlotChips[i] = null;
                }
                _mountedSlotTypes[i] = want;

                if (want != TechType.None && _chipPrefabs.TryGetValue(want, out GameObject prefab) && prefab != null && _chipSlotAnchors[i] != null)
                {
                    var chip = AlfaVanillaReuseLibrary.CloneInactiveSafe(prefab, _chipSlotAnchors[i], $"VanillaChip_{i + 1}_{want}");
                    if (chip != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(chip, preserveUiGraphics: false);
                        chip.transform.localPosition = Vector3.zero;
                        chip.transform.localRotation = Quaternion.identity;
                        chip.SetActive(true);
                        // USER-FIX-62: Double (~2.0x) the scale of all 8 cylindrical upgrade modules inside the 8 C-14 slots
                        // (0.095x0.095x0.075 -> 0.165x0.165x0.145m, centered cleanly inside each 0.19m-pitch slot with 0 clipping!)
                        AlfaVanillaReuseLibrary.FitCloneToBox(chip, _chipSlotAnchors[i], new Vector3(0.165f, 0.165f, 0.145f));
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(chip, transform);
                        _mountedSlotChips[i] = chip;
                        VanillaUpgradeVisualsMountedCount++;
                    }
                }
            }
        }

        private void CreateInteractiveConsoles()
        {
            // Proud on the Reactor-side aft face of Bulkhead_X42 (X=42.80m -> Unity Z=-12.80m) clear of bulkhead colliders!
            Vector3 consolePos = NuclearPowerGridSystem.ShipToUnityLocal(42.80f, -0.75f, 0.10f);

            if (transform.Find("Interact_UpgradeConsole8Slot") == null)
            {
                var go = new GameObject("Interact_UpgradeConsole8Slot");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = consolePos;
                var col = go.AddComponent<BoxCollider>();
                col.size = new Vector3(2.0f, 1.6f, 1.0f);
                NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
                var target = go.AddComponent<AlfaActionHandTarget>();
                target.dynamicHoverText = () => AlfaLoc.Pick(
                    $"8-Slot Upgrade Console ({InstalledSlotCount}/{MaxUpgradeSlots} | {CurrentCrushDepth:F0}m)",
                    $"8 槽潜艇升级模块柜 ({InstalledSlotCount}/{MaxUpgradeSlots} | 极限深度 {CurrentCrushDepth:F0}m)");
                target.onClickAction = OpenUpgradeConsoleUI;
            }

            // Fire Suppression Pull Lever in Reactor Sector (X=41.2m)
            var fireAnchor = NuclearPowerGridSystem.FindDeepChild(transform, "Reactor_Fire_Suppression_Station")
                          ?? NuclearPowerGridSystem.FindDeepChild(transform, "Cyclops_FireSuppression_Hazard_Trim");
            Vector3 firePos = fireAnchor != null
                ? transform.InverseTransformPoint(fireAnchor.position)
                : NuclearPowerGridSystem.ShipToUnityLocal(41.2f, 1.2f, -3.1f);

            // P1-03 (#543): Distinct Reactor fire suppression lever name (0 collision with Bridge fire suppression button)
            if (transform.Find("Interact_ReactorFireSuppressionLever") == null)
            {
                var go = new GameObject("Interact_ReactorFireSuppressionLever");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = firePos;
                var col = go.AddComponent<BoxCollider>();
                col.size = new Vector3(0.6f, 0.8f, 0.6f);
                NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
                var target = go.AddComponent<AlfaActionHandTarget>();
                target.dynamicHoverText = () => HasFireSuppression
                    ? AlfaLoc.Pick("Pull Fire Suppression Lever", "拉下全舰气体灭火总闸")
                    : AlfaLoc.Pick("Fire Suppression (Requires Upgrade Module)", "全舰灭火总闸（需安装灭火模块）");
                target.onClickAction = () => TriggerFireSuppression();
            }
        }

        private void CreateShieldDomeVisual()
        {
            if (_shieldDomeObj != null) return;
            _shieldDomeObj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _shieldDomeObj.name = "Alfa_EnergyShieldDome";
            _shieldDomeObj.transform.SetParent(transform, false);
            _shieldDomeObj.transform.localPosition = Vector3.zero;
            // Wraps the 60m hull cleanly (length along Z=63m, width X=10m, height Y=11m)
            _shieldDomeObj.transform.localScale = new Vector3(10.5f, 11.2f, 63.5f);

            var col = _shieldDomeObj.GetComponent<Collider>();
            if (col != null) Destroy(col);

            _shieldDomeRenderer = _shieldDomeObj.GetComponent<Renderer>();
            if (_shieldDomeRenderer != null)
            {
                _shieldDomeMat = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                    transform,
                    new Color(0.15f, 0.78f, 1.0f, 0.22f),
                    transparent: true,
                    glowColor: new Color(0.2f, 0.85f, 1f),
                    glowStrength: 1.8f);
                _shieldDomeRenderer.sharedMaterial = _shieldDomeMat;
                _shieldDomeRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _shieldDomeRenderer.receiveShadows = false;
            }
            _shieldDomeObj.SetActive(false);
        }

        private void Update()
        {
            if (!_initialized) Initialize();

            if (IsShieldActive)
            {
                if (_powerGrid == null) _powerGrid = GetComponent<NuclearPowerGridSystem>();
                if (_subController == null) _subController = GetComponent<AlfaSubController>();
                float drain = ShieldEnergyPerSecond * Time.deltaTime;
                bool hasEnergy = _powerGrid != null
                    ? (_powerGrid.ConsumeEnergy(drain) >= drain * 0.5f)
                    : (_subController == null || _subController.ConsumeEnergy(drain));
                if (!HasShieldModule || !hasEnergy)
                {
                    SetShieldActive(false);
                    return;
                }

                // Hide fallback sphere if AlfaSubController already mounted the official Cyclops Hex Shield shell
                if (_shieldDomeObj != null)
                {
                    bool useFallbackSphere = _subController == null || !_subController.HasOfficialHexShieldShell;
                    if (_shieldDomeObj.activeSelf != useFallbackSphere)
                        _shieldDomeObj.SetActive(useFallbackSphere);
                }

                // Animate shield pulse
                if (_shieldDomeMat != null)
                {
                    float pulse = 0.16f + 0.08f * Mathf.Sin(Time.time * 5.5f);
                    _shieldDomeMat.color = new Color(0.15f, 0.82f, 1.0f, pulse);
                }

                // Periodically repel & detach Lava Larvae from the 60m hull
                _lavaLarvaPulseTimer += Time.deltaTime;
                if (_lavaLarvaPulseTimer >= 0.5f)
                {
                    _lavaLarvaPulseTimer = 0f;
                    RepelNearbyLavaLarvae();
                }
            }
        }

        public void RecalculateUpgrades()
        {
            _installedModules.Clear();

            if (UpgradeContainer != null)
            {
                foreach (TechType tt in UpgradeContainer.GetItemTypes())
                {
                    int count = UpgradeContainer.GetCount(tt);
                    for (int i = 0; i < count && _installedModules.Count < MaxUpgradeSlots; i++)
                    {
                        _installedModules.Add(tt);
                    }
                }
            }

            for (int i = 0; i < _programmaticModules.Count && _installedModules.Count < MaxUpgradeSlots; i++)
            {
                _installedModules.Add(_programmaticModules[i]);
            }

            // Compute highest Depth Module (like vanilla Cyclops: non-stacking max tier)
            float depth = BaseCrushDepth;
            bool efficiency = false;
            bool shield = false;
            bool sonar = false;
            bool thermal = false;
            bool fireSupp = false;
            bool repair = false;
            bool decoyCap = false;
            bool mhdOverdrive = false;
            bool anechoic = false;
            bool cherenkovCogen = false;

            for (int i = 0; i < _installedModules.Count; i++)
            {
                TechType mod = _installedModules[i];
                if (AlfaCustomModulesCraftable.MhdOverdriveTechType != TechType.None && mod == AlfaCustomModulesCraftable.MhdOverdriveTechType)
                {
                    mhdOverdrive = true;
                    continue;
                }
                if (AlfaCustomModulesCraftable.AnechoicCoatingTechType != TechType.None && mod == AlfaCustomModulesCraftable.AnechoicCoatingTechType)
                {
                    anechoic = true;
                    continue;
                }
                if (AlfaCustomModulesCraftable.CherenkovCogenTechType != TechType.None && mod == AlfaCustomModulesCraftable.CherenkovCogenTechType)
                {
                    cherenkovCogen = true;
                    continue;
                }

                switch (mod)
                {
                    case TechType.CyclopsHullModule1:
                        depth = Mathf.Max(depth, 900f);
                        break;
                    case TechType.CyclopsHullModule2:
                        depth = Mathf.Max(depth, 1300f);
                        break;
                    case TechType.CyclopsHullModule3:
                        depth = Mathf.Max(depth, 1700f);
                        break;
                    case TechType.PowerUpgradeModule:
                        efficiency = true;
                        break;
                    case TechType.CyclopsShieldModule:
                        shield = true;
                        break;
                    case TechType.CyclopsSonarModule:
                        sonar = true;
                        break;
                    case TechType.CyclopsThermalReactorModule:
                        thermal = true;
                        break;
                    case TechType.CyclopsFireSuppressionModule:
                        fireSupp = true;
                        break;
                    case TechType.CyclopsSeamothRepairModule:
                        repair = true;
                        break;
                    case TechType.CyclopsDecoyModule:
                        decoyCap = true;
                        break;
                }
            }

            CurrentCrushDepth = depth;
            EngineEfficiencyMultiplier = efficiency ? 0.333f : 1.0f;
            HasShieldModule = shield;
            HasSonarModule = sonar;
            HasThermalReactor = thermal;
            HasFireSuppression = fireSupp;
            HasDockingBayRepair = repair;
            HasDecoyTubeUpgrade = decoyCap;
            HasMhdOverdrive = mhdOverdrive;
            HasAnechoicCoating = anechoic;
            HasCherenkovCogen = cherenkovCogen;

            if (!HasShieldModule && IsShieldActive)
            {
                SetShieldActive(false);
            }

            // Push live effects to sibling subsystems
            if (_powerGrid == null) _powerGrid = GetComponent<NuclearPowerGridSystem>();
            if (_powerGrid != null)
            {
                _powerGrid.engineEfficiencyMultiplier = EngineEfficiencyMultiplier;
                _powerGrid.thermalReactorInstalled = HasThermalReactor;
                _powerGrid.cherenkovCogenInstalled = HasCherenkovCogen;
            }

            if (_decoyLauncher == null) _decoyLauncher = GetComponent<DecoyLauncherSystem>();
            if (_decoyLauncher != null)
            {
                _decoyLauncher.SetCapacity(HasDecoyTubeUpgrade ? 5 : 1);
            }

            if (_crushDamage == null) _crushDamage = GetComponent<CrushDamage>();
            if (_crushDamage != null)
            {
                _crushDamage.SetExtraCrushDepth(Mathf.Max(0f, CurrentCrushDepth - BaseCrushDepth));
            }

            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            if (_subController != null)
            {
                _subController.EngineEfficiencyMultiplier = EngineEfficiencyMultiplier;
            }

            if (_damageFire == null) _damageFire = GetComponent<AlfaDamageFireSystem>();
            if (_damageFire != null)
            {
                int depthTier = CurrentCrushDepth >= 1700f ? 3 : CurrentCrushDepth >= 1300f ? 2 : CurrentCrushDepth >= 900f ? 1 : 0;
                _damageFire.SetDepthModuleTier(depthTier);
                _damageFire.FireSuppressionInstalled = HasFireSuppression;
            }

            // Broadcast crush depth & upgrade changes to AlfaDamageFireSystem / AlfaSubController if present
            SyncVanillaUpgradeChipVisuals();
            gameObject.SendMessage("OnCrushDepthUpdated", CurrentCrushDepth, SendMessageOptions.DontRequireReceiver);
            OnUpgradesRecalculated?.Invoke();
        }

        public bool InstallModule(TechType module)
        {
            if (!IsSupportedModule(module)) return false;
            if (_installedModules.Count >= MaxUpgradeSlots) return false;
            _programmaticModules.Add(module);
            RecalculateUpgrades();
            return true;
        }

        public bool UninstallModule(TechType module)
        {
            if (_programmaticModules.Remove(module))
            {
                RecalculateUpgrades();
                return true;
            }
            return false;
        }

        public void ClearProgrammaticModules()
        {
            _programmaticModules.Clear();
            RecalculateUpgrades();
        }

        public bool HasModule(TechType module) => _installedModules.Contains(module);

        public float GetCrushDepth() => CurrentCrushDepth;

        public bool ToggleShield() => SetShieldActive(!IsShieldActive);

        public bool SetShieldActive(bool active)
        {
            if (_powerGrid == null) _powerGrid = GetComponent<NuclearPowerGridSystem>();
            if (_subController == null) _subController = GetComponent<AlfaSubController>();

            if (active && !HasShieldModule) return false;
            if (active && _powerGrid != null && !_powerGrid.IsPowered) return false;
            if (active && _subController != null && !_subController.HasPower) return false;

            IsShieldActive = active;
            bool showFallbackDome = active && (_subController == null || !_subController.HasOfficialHexShieldShell);
            if (_shieldDomeObj != null) _shieldDomeObj.SetActive(showFallbackDome);

            if (_liveMixin == null) _liveMixin = GetComponent<LiveMixin>();
            if (_liveMixin != null)
            {
                _liveMixin.shielded = active;
                _liveMixin.invincible = active;
            }

            if (_subController != null)
            {
                _subController.ShieldActive = active;
            }

            if (active)
            {
                RepelNearbyLavaLarvae();
                ErrorMessage.AddMessage("Alfa Shield Generator: ONLINE (Hull Invulnerable)");
            }

            OnShieldStateChanged?.Invoke(active);
            return IsShieldActive;
        }

        public int RepelNearbyLavaLarvae()
        {
            int repelled = 0;
            Collider[] hits = Physics.OverlapSphere(transform.position, 42f);
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i];
                if (c == null) continue;
                var larva = c.GetComponentInParent<LavaLarva>();
                if (larva == null) continue;

                var lm = larva.GetComponent<LiveMixin>();
                if (lm != null)
                {
                    lm.TakeDamage(12f, larva.transform.position, DamageType.Electrical, gameObject);
                }

                var rb = larva.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    Vector3 pushDir = (larva.transform.position - transform.position).normalized;
                    rb.AddForce(pushDir * 28f, ForceMode.VelocityChange);
                }
                repelled++;
            }
            LavaLarvaRepelCount += repelled;
            return repelled;
        }

        public bool TriggerFireSuppression(bool ignoreCooldown = false)
        {
            if (!HasFireSuppression)
            {
                ErrorMessage.AddMessage("Fire Suppression Module not installed.");
                return false;
            }

            if (!ignoreCooldown && Time.time - _lastFireSuppressionTime < FireSuppressionCooldown)
            {
                return false;
            }

            _lastFireSuppressionTime = Time.time;
            int doused = 0;

            // Douse all vanilla Fire components inside or attached to this submarine
            var localFires = GetComponentsInChildren<Fire>(true);
            for (int i = 0; i < localFires.Length; i++)
            {
                if (localFires[i] != null && !localFires[i].IsExtinguished())
                {
                    localFires[i].Douse(10000f);
                    doused++;
                }
            }

            var subFire = GetComponent<SubFire>() ?? GetComponentInChildren<SubFire>(true);
            if (subFire != null)
            {
                subFire.ActivateFireSuppressionSystem();
            }

            if (_damageFire == null) _damageFire = GetComponent<AlfaDamageFireSystem>();
            if (_damageFire != null)
            {
                _damageFire.TriggerLeverPullAnimation();
                _damageFire.TriggerFireSuppression(bypassUpgradeCheck: true);
                doused += _damageFire.ExtinguishAllFires();
            }
            else
            {
                // Notify AlfaDamageFireSystem if present
                gameObject.SendMessage("ExtinguishAllFires", SendMessageOptions.DontRequireReceiver);
            }

            LastFireSuppressionDousedCount = doused;
            ErrorMessage.AddMessage($"Alfa Fire Suppression System activated (doused {doused} fires).");
            return true;
        }

        public void OpenUpgradeConsoleUI()
        {
            if (Player.main == null || Inventory.main == null || UpgradeContainer == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, UpgradeContainer, transform);
        }

        public List<TechType> GetInstalledModulesSnapshot() => new List<TechType>(_installedModules);

        public List<string> GetInstalledModuleNames()
        {
            var names = new List<string>(_installedModules.Count);
            for (int i = 0; i < _installedModules.Count; i++)
                names.Add(_installedModules[i].ToString());
            return names;
        }

        public void RestoreModules(IEnumerable<TechType> modules)
        {
            if (!_initialized) Initialize();
            _programmaticModules.Clear();

            // Account for physical items already present in UpgradeContainer so live RoundTripVerify / deserialization never double-counts!
            var containerCounts = new Dictionary<TechType, int>();
            int existingContainerTotal = 0;
            if (UpgradeContainer != null)
            {
                foreach (TechType existingTt in UpgradeContainer.GetItemTypes())
                {
                    int cnt = UpgradeContainer.GetCount(existingTt);
                    if (cnt > 0)
                    {
                        containerCounts[existingTt] = cnt;
                        existingContainerTotal += cnt;
                    }
                }
            }

            if (modules != null)
            {
                foreach (var tt in modules)
                {
                    if (!IsSupportedModule(tt)) continue;
                    if (containerCounts.TryGetValue(tt, out int rem) && rem > 0)
                    {
                        containerCounts[tt] = rem - 1;
                        continue;
                    }
                    if (existingContainerTotal + _programmaticModules.Count < MaxUpgradeSlots)
                    {
                        _programmaticModules.Add(tt);
                    }
                }
            }
            RecalculateUpgrades();
        }

        public static bool IsSupportedModule(TechType tt)
        {
            if (tt == TechType.None) return false;
            for (int i = 0; i < SupportedCyclopsModules.Length; i++)
            {
                if (SupportedCyclopsModules[i] == tt) return true;
            }
            if (tt == AlfaCustomModulesCraftable.MhdOverdriveTechType ||
                tt == AlfaCustomModulesCraftable.AnechoicCoatingTechType ||
                tt == AlfaCustomModulesCraftable.CherenkovCogenTechType)
            {
                return true;
            }
            return false;
        }

        public string GetDiagnosticsSummary()
        {
            return $"Slots={InstalledSlotCount}/{MaxUpgradeSlots}, CrushDepth={CurrentCrushDepth:F0}m, Shield={HasShieldModule}(Active={IsShieldActive}), Thermal={HasThermalReactor}, Sonar={HasSonarModule}, FireSupp={HasFireSuppression}, Repair={HasDockingBayRepair}, Decoy5x={HasDecoyTubeUpgrade}, MHD={HasMhdOverdrive}, Anechoic={HasAnechoicCoating}, Cogen={HasCherenkovCogen}";
        }

        private void OnDestroy()
        {
            if (_shieldDomeMat != null) Destroy(_shieldDomeMat);
        }
    }
}
