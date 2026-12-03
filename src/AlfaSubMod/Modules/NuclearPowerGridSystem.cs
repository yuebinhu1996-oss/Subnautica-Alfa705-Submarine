using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class Hybrid Power Grid:
    /// - Giant Nuclear Reactor (X=42..50m) accepting up to 6 vanilla ReactorRod fuel rods
    /// - 1,113 Tesla-4680 Keel Battery Bank with real-time emerald/amber/red MaterialPropertyBlock glow sync
    /// - 6 Backup PowerCell / PrecursorIonPowerCell sockets
    /// - Thermal Reactor module charging (samples WaterTemperatureSimulation)
    /// - Unified power bus with PowerRelay synchronization for Habitat Builder interior appliances
    /// </summary>
    internal sealed class AlfaReactorRodChargeTag : MonoBehaviour
    {
        public float RemainingCharge = NuclearPowerGridSystem.EnergyPerReactorRod;
    }

    public class NuclearPowerGridSystem : MonoBehaviour, IPowerInterface
    {
        public const int MaxReactorRods = 6;
        public const int MaxBackupPowerCells = 6;
        public const float EnergyPerReactorRod = 20000f;
        public const float PowerPerRodPerSecond = 25f;
        public const float Keel4680BaseCapacity = 12000f;
        public const int Keel4680CellCount = 1113;

        [Header("Core Grid State")]
        public float keel4680Capacity = Keel4680BaseCapacity;
        public float keel4680Energy = Keel4680BaseCapacity;
        public float engineEfficiencyMultiplier = 1f;
        public bool thermalReactorInstalled;
        public bool cherenkovCogenInstalled;
        public float simulatedTemperatureOverride = -1f;

        [Header("Visual Glow Renderers (auto-discovered if null)")]
        public List<Renderer> battery4680GlowRenderers = new List<Renderer>();
        public List<Renderer> reactorCherenkovRenderers = new List<Renderer>();
        public List<Renderer> reactorFuelRingRenderers = new List<Renderer>();
        public List<Renderer> backupCellIndicatorRenderers = new List<Renderer>();

        [Header("Optional PowerRelay Bridge")]
        public PowerRelay linkedPowerRelay;

        private AlfaSubRig _rig;

        // Containers (native Subnautica ItemsContainer for clean PDA UI + drag-and-drop)
        public ItemsContainer ReactorRodContainer { get; private set; }
        public ItemsContainer BackupPowerCellContainer { get; private set; }

        // Per-rod remaining nuclear charge (for both real InventoryItems and programmatic test/save rods)
        private readonly float[] _rodCharges = new float[MaxReactorRods];
        private readonly bool[] _rodOccupied = new bool[MaxReactorRods];
        private readonly InventoryItem[] _rodItems = new InventoryItem[MaxReactorRods];
        private readonly TechType[] _backupCellTypes = new TechType[MaxBackupPowerCells];
        private readonly float[] _backupCellCharges = new float[MaxBackupPowerCells];
        private readonly float[] _backupCellCapacities = new float[MaxBackupPowerCells];
        private readonly InventoryItem[] _backupCellItems = new InventoryItem[MaxBackupPowerCells];
        private bool _suppressContainerCallbacks;
        private GameObject _cachedDepletedRodPrefab;
        private PowerSource _bridgedInternalPowerSource;

        private Transform _storageRoot;
        private MaterialPropertyBlock _batteryMpb;
        private MaterialPropertyBlock _reactorMpb;
        private float _visualUpdateTimer;
        private float _frameConsumptionAccumulator;
        private float _cherenkovPhase;
        private ParticleSystem _cherenkovMicroBubblePs;
        private Material _cherenkovBubbleMat;
        private AlfaSubController _subController;
        private bool _initialized;
        private bool _vanillaPowerAssetsRequested;
        private readonly GameObject[] _vanillaActiveRods = new GameObject[MaxReactorRods];
        private readonly GameObject[] _vanillaDepletedRods = new GameObject[MaxReactorRods];
        private readonly GameObject[] _vanillaStdPowerCells = new GameObject[MaxBackupPowerCells];
        private readonly GameObject[] _vanillaIonPowerCells = new GameObject[MaxBackupPowerCells];
        public int VanillaPowerReuseMountedCount { get; private set; }

        // Diagnostics & Telemetry
        public float CurrentEnergy => keel4680Energy + GetBackupCellsEnergy();
        public float MaxEnergy => keel4680Capacity + GetBackupCellsCapacity();
        public float PowerPercent => MaxEnergy > 0.01f ? Mathf.Clamp01(CurrentEnergy / MaxEnergy) : 0f;
        public bool IsPowered => CurrentEnergy > 0.1f;
        public int ActiveRodCount { get; private set; }
        public int BackupCellCount { get; private set; }
        public float ReactorOutputPerSec { get; private set; }
        public float ThermalChargeRate { get; private set; }
        public float CogenRecoveryRate { get; private set; }
        public float CurrentLoadRatio { get; private set; }
        public float CurrentCherenkovPulseHz { get; private set; } = 0.45f;
        public float AmbientWaterTemperature { get; private set; }
        public bool IsThermalCharging => ThermalChargeRate > 0.01f;
        public float TotalEnergyGenerated { get; private set; }
        public float TotalEnergyConsumed { get; private set; }
        public Color LastBatteryGlowColor { get; private set; } = new Color(0.031f, 0.910f, 0.376f);

        public event Action<float> OnPowerPercentChanged;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _batteryMpb = new MaterialPropertyBlock();
            _reactorMpb = new MaterialPropertyBlock();

            var rootObj = new GameObject("NuclearPowerGrid_StorageRoot");
            rootObj.transform.SetParent(transform, false);
            _storageRoot = rootObj.transform;

            // 6-slot Reactor Rod container
            AlfaLoc.Reg("Alfa_ReactorFuelStorage", "Alfa Nuclear Reactor (6 Fuel Rods)", "阿尔法核反应堆（6 根燃料棒）", "Реактор «Альфы» (6 стержней)");
            ReactorRodContainer = new ItemsContainer(MaxReactorRods, 1, _storageRoot, "Alfa_ReactorFuelStorage", null);
            ReactorRodContainer.SetAllowedTechTypes(new[] { TechType.ReactorRod, TechType.DepletedReactorRod });
            ReactorRodContainer.onAddItem += OnReactorRodAdded;
            ReactorRodContainer.onRemoveItem += OnReactorRodRemoved;

            // 6-slot Backup PowerCell container
            AlfaLoc.Reg("Alfa_BackupCellStorage", "Alfa Backup Power Cell Rack (6x)", "阿尔法备用动力电池柜（6 槽）", "Резервные энергоячейки «Альфы» (6 гнёзд)");
            BackupPowerCellContainer = new ItemsContainer(MaxBackupPowerCells, 1, _storageRoot, "Alfa_BackupCellStorage", null);
            BackupPowerCellContainer.SetAllowedTechTypes(new[] { TechType.PowerCell, TechType.PrecursorIonPowerCell });
            BackupPowerCellContainer.onAddItem += OnBackupCellAdded;
            BackupPowerCellContainer.onRemoveItem += OnBackupCellRemoved;

            // Start with 2 pre-installed fuel rods + 6 charged backup PowerCells so a newly built Alfa Sub is battle-ready
            _rodOccupied[0] = true;
            _rodCharges[0] = EnergyPerReactorRod;
            _rodOccupied[1] = true;
            _rodCharges[1] = EnergyPerReactorRod;

            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                _backupCellTypes[i] = TechType.PowerCell;
                _backupCellCharges[i] = 200f;
                _backupCellCapacities[i] = 200f;
            }

            _rig = GetComponent<AlfaSubRig>();
            if (linkedPowerRelay == null)
            {
                linkedPowerRelay = (_rig != null && _rig.PowerRelay != null)
                    ? _rig.PowerRelay
                    : (GetComponent<PowerRelay>() ?? GetComponentInChildren<PowerRelay>(true));
            }
            BindPowerRelayInboundInterface();

            AutoDiscoverVisuals();
            EnsureCherenkovMicroBubbles();
            CreateInteractiveConsoles();
            RecalculateCounts();
            UpdateVisualGlow(true);
            TryStartVanillaPowerVisuals();
        }

        private void EnsureCherenkovMicroBubbles()
        {
            if (_cherenkovMicroBubblePs != null) return;
            Transform existing = transform.Find("Alfa_CherenkovIonMicroBubbles");
            if (existing != null)
            {
                _cherenkovMicroBubblePs = existing.GetComponent<ParticleSystem>();
                return;
            }

            var bubbleGo = new GameObject("Alfa_CherenkovIonMicroBubbles");
            bubbleGo.transform.SetParent(transform, false);
            // Inside the reactor core glass shroud (R = 0.62m < 0.95m, X_cad = 45.65m -> Z_u = -15.65m)
            bubbleGo.transform.localPosition = new Vector3(0f, -0.95f, -15.65f);
            bubbleGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);

            var ps = bubbleGo.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.maxParticles = 48;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 2.6f);
            // Keep the ion effects inside the core instead of shooting up through the shroud.
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.12f, 0.25f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.058f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.35f, 0.85f, 1.0f, 0.72f),
                new Color(0.75f, 0.96f, 1.0f, 0.45f));
            main.simulationSpace = ParticleSystemSimulationSpace.Local;

            var em = ps.emission;
            em.rateOverTime = 12f;

            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Circle;
            sh.radius = 0.62f;

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(new Color(0.28f, 0.80f, 1.0f), 0f), new GradientColorKey(new Color(0.82f, 0.96f, 1.0f), 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.70f, 0.2f), new GradientAlphaKey(0f, 1f) });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            var psr = bubbleGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                _cherenkovBubbleMat = AlfaSubController.CreateSafeParticleMaterial(
                    "Alfa_CherenkovMicroBubble_Mat", new Color(0.35f, 0.86f, 1.0f, 0.68f), true);
                psr.sharedMaterial = _cherenkovBubbleMat;
            }
            _cherenkovMicroBubblePs = ps;
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaPowerVisuals();
        }

        private void TryStartVanillaPowerVisuals()
        {
            if (!_vanillaPowerAssetsRequested && gameObject.activeInHierarchy)
            {
                _vanillaPowerAssetsRequested = true;
                StartCoroutine(MountVanillaPowerGridVisualsRoutine());
            }
        }

        /// <summary>
        /// Wave 1 & 2 Approved Vanilla Reuse (R-22, R-23, R-24, R-25 Option A):
        /// - R-22: 6 dynamic real vanilla ReactorRod / DepletedReactorRod clones inside the 6 core silos
        /// - R-23: BaseNuclearReactor cooling shroud crown collar cleanly trimmed onto core top (R <= 1.70m)
        /// - R-24 & R-25 (Option A): Cyclops 3+3 BatterySource wall slots + 6 dynamic real vanilla PowerCell / PrecursorIonPowerCell!
        /// </summary>
        private IEnumerator MountVanillaPowerGridVisualsRoutine()
        {
            var root = transform.Find("Alfa_VanillaPowerGridVisuals") ?? new GameObject("Alfa_VanillaPowerGridVisuals").transform;
            root.SetParent(transform, false);

            // 1. R-22: Real ReactorRod + DepletedReactorRod inside 6 radial reactor core silos (X=46.0m -> Z=-16.0m)
            GameObject rodPrefab = null;
            GameObject depPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.ReactorRod, p => rodPrefab = p);
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.DepletedReactorRod, p =>
            {
                depPrefab = p;
                if (p != null) _cachedDepletedRodPrefab = p;
            });

            if (rodPrefab != null || depPrefab != null)
            {
                // GI4-03 + USER-FIX-76 (#527): Align all 6 real vanilla ReactorRod / DepletedReactorRod models dead-center
                // inside the shifted & enlarged Reactor Core crown silos (X_b=45.65m -> Z_u=-15.65m)!
                Vector3 crownBase = ShipToUnityLocal(45.65f, 2.38f, 0f);
                for (int i = 0; i < MaxReactorRods; i++)
                {
                    float angDeg = i * 60f + 30f;
                    float ang = angDeg * Mathf.Deg2Rad;
                    // CAD X = 46 + R*cos(ang) -> Unity Z = -16 - R*cos(ang); CAD Z = R*sin(ang) -> Unity X = R*sin(ang)
                    Vector3 radialDir = new Vector3(Mathf.Sin(ang), 0f, -Mathf.Cos(ang));
                    Vector3 siloPos = crownBase + radialDir * 1.12f;
                    Vector3 tiltedAxis = (Vector3.up * Mathf.Cos(12f * Mathf.Deg2Rad) + radialDir * Mathf.Sin(12f * Mathf.Deg2Rad)).normalized;

                    var slotAnchor = new GameObject($"VanillaReactorRodSlot_{i + 1}");
                    slotAnchor.transform.SetParent(root, false);
                    slotAnchor.transform.localPosition = siloPos;
                    slotAnchor.transform.localRotation = Quaternion.FromToRotation(Vector3.up, tiltedAxis);

                    if (rodPrefab != null)
                    {
                        var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(rodPrefab, slotAnchor.transform, $"Vanilla_ReactorRod_{i + 1}");
                        if (clone != null)
                        {
                            AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: false);
                            clone.transform.localPosition = Vector3.zero;
                            clone.transform.localRotation = Quaternion.identity;
                            clone.SetActive(true);
                            AlfaVanillaReuseLibrary.FitCloneToBox(clone, slotAnchor.transform, new Vector3(0.20f, 0.72f, 0.20f), alignBottomToZero: false);
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                            _vanillaActiveRods[i] = clone;
                            VanillaPowerReuseMountedCount++;
                        }
                    }
                    if (depPrefab != null)
                    {
                        var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(depPrefab, slotAnchor.transform, $"Vanilla_DepletedRod_{i + 1}");
                        if (clone != null)
                        {
                            AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: false);
                            clone.transform.localPosition = Vector3.zero;
                            clone.transform.localRotation = Quaternion.identity;
                            clone.SetActive(true);
                            AlfaVanillaReuseLibrary.FitCloneToBox(clone, slotAnchor.transform, new Vector3(0.20f, 0.72f, 0.20f), alignBottomToZero: false);
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                            _vanillaDepletedRods[i] = clone;
                        }
                    }
                }
            }

            // 2. R-23: BaseNuclearReactor upper cooling shroud & radiation ring accent on our 6-rod core crown
            GameObject reactorPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                new[] { AlfaVanillaReuseLibrary.Keys.BaseNuclearReactorModule, AlfaVanillaReuseLibrary.Keys.BaseRoomNuclearReactor },
                (p, _) => reactorPrefab = p);
            if (reactorPrefab != null)
            {
                var crownAnchor = new GameObject("VanillaReactorCrownAnchor");
                crownAnchor.transform.SetParent(root, false);
                crownAnchor.transform.localPosition = ShipToUnityLocal(45.65f, -0.95f, 0f);
                var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(reactorPrefab, crownAnchor.transform, "Vanilla_NuclearReactor_Shroud");
                if (clone != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true);
                    clone.transform.localPosition = Vector3.zero;
                    clone.transform.localRotation = Quaternion.identity;
                    clone.SetActive(true);
                    if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, crownAnchor.transform, new Vector3(2.35f, 2.25f, 2.35f), alignBottomToZero: true, minScale: 0.25f, maxScale: 1.35f))
                    {
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                        VanillaPowerReuseMountedCount++;
                    }
                    else
                    {
                        Destroy(clone);
                    }
                }
            }

            // 3. R-25 Option A + USER-FIX-39/40: Slimmed C-14 Left Cabinet exact coordinates (#452):
            //   X_u = (-0.725, -0.460, -0.195) [pitch 0.265m], Y_u = (-1.160 [top], -1.820 [bot]) [pitch 0.660m], Z_u = -12.63m
            //   Cradle interior height = 0.50m -> PowerCell height Z=0.48m fills 96% floor-to-top-contact cleanly!
            GameObject cyclopsPrefab = null;
            yield return AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(p => cyclopsPrefab = p);
            Vector3 rackCenter = ShipToUnityLocal(42.55f, -1.490f, -0.460f);

            if (cyclopsPrefab != null)
            {
                var batComp = cyclopsPrefab.GetComponentInChildren<BatterySource>(true);
                Transform batBay = (batComp != null ? batComp.transform : null)
                                ?? AlfaVanillaReuseLibrary.FindDeepChild(cyclopsPrefab.transform, "BatterySource")
                                ?? AlfaVanillaReuseLibrary.FindDeepChild(cyclopsPrefab.transform, "CyclopsPowerCells");
                if (batBay != null)
                {
                    var rackAnchor = new GameObject("VanillaCyclopsPowerCellRackAnchor");
                    rackAnchor.transform.SetParent(root, false);
                    rackAnchor.transform.localPosition = rackCenter;
                    rackAnchor.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                    var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(batBay.gameObject, rackAnchor.transform, "Vanilla_Cyclops_PowerCellRack");
                    if (clone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true);
                        clone.transform.localPosition = Vector3.zero;
                        clone.transform.localRotation = Quaternion.identity;
                        clone.SetActive(true);
                        if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, rackAnchor.transform, new Vector3(0.76f, 0.96f, 0.20f), alignBottomToZero: false))
                        {
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                            VanillaPowerReuseMountedCount++;
                        }
                        else
                        {
                            Destroy(clone);
                        }
                    }
                }
            }

            // 4. R-24 + USER-FIX-39/40: 6 Real Official Vanilla PowerCell & PrecursorIonPowerCell models seated FLUSH bottom-to-top inside slimmed C-14!
            GameObject cellPrefab = null;
            GameObject ionPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.PowerCell, p => cellPrefab = p);
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.PrecursorIonPowerCell, p => ionPrefab = p);

            if (cellPrefab != null || ionPrefab != null)
            {
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Reactor_PowerCell_Bodies", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Reactor_PowerCell_Indicators", false);
                AlfaVanillaReuseLibrary.SetPlaceholderVisible(transform, "Reactor_Backup_PowerCells", false);

                for (int i = 0; i < MaxBackupPowerCells; i++)
                {
                    int col = i % 3; // 0..2 -> Unity X_u = -0.725, -0.460, -0.195 (exact #452 0.265m pitch!)
                    int row = i / 3; // 0=top (-1.160m), 1=bottom (-1.820m) (exact #452 0.660m row pitch!)
                    Vector3 slotPos = new Vector3(-0.725f + col * 0.265f, row == 0 ? -1.160f : -1.820f, -12.63f);

                    var cellAnchor = new GameObject($"VanillaPowerCellSlot_{i + 1}");
                    cellAnchor.transform.SetParent(root, false);
                    cellAnchor.transform.localPosition = slotPos;
                    // USER-FIX-61: Stand PowerCells cleanly upright & centered inside the 6 vertical C-14 cradles,
                    // shrunk ~18% (0.48m -> 0.39m height) so there is crisp top & bottom clearance from both white cradle caps!
                    cellAnchor.transform.localRotation = Quaternion.Euler(90f, 180f, 0f);

                    if (cellPrefab != null)
                    {
                        var cClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(cellPrefab, cellAnchor.transform, $"Vanilla_PowerCell_{i + 1}");
                        if (cClone != null)
                        {
                            AlfaVanillaReuseLibrary.StripForVisualOnly(cClone, preserveUiGraphics: false);
                            cClone.transform.localPosition = Vector3.zero;
                            cClone.transform.localRotation = Quaternion.identity;
                            cClone.SetActive(true);
                            AlfaVanillaReuseLibrary.FitCloneToBox(cClone, cellAnchor.transform, new Vector3(0.20f, 0.20f, 0.39f));
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(cClone, transform);
                            _vanillaStdPowerCells[i] = cClone;
                            VanillaPowerReuseMountedCount++;
                        }
                    }
                    if (ionPrefab != null)
                    {
                        var iClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(ionPrefab, cellAnchor.transform, $"Vanilla_IonPowerCell_{i + 1}");
                        if (iClone != null)
                        {
                            AlfaVanillaReuseLibrary.StripForVisualOnly(iClone, preserveUiGraphics: false);
                            iClone.transform.localPosition = Vector3.zero;
                            iClone.transform.localRotation = Quaternion.identity;
                            iClone.SetActive(true);
                            AlfaVanillaReuseLibrary.FitCloneToBox(iClone, cellAnchor.transform, new Vector3(0.20f, 0.20f, 0.39f));
                            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(iClone, transform);
                            _vanillaIonPowerCells[i] = iClone;
                        }
                    }
                }
            }

            SyncVanillaPowerVisualSlots();
        }

        private void SyncVanillaPowerVisualSlots()
        {
            for (int i = 0; i < MaxReactorRods; i++)
            {
                bool active = _rodOccupied[i] && _rodCharges[i] > 1f;
                bool depleted = _rodOccupied[i] && _rodCharges[i] <= 1f;
                if (_vanillaActiveRods[i] != null) _vanillaActiveRods[i].SetActive(active);
                if (_vanillaDepletedRods[i] != null) _vanillaDepletedRods[i].SetActive(depleted);
            }

            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                TechType tt = _backupCellTypes[i];
                if (_vanillaStdPowerCells[i] != null) _vanillaStdPowerCells[i].SetActive(tt == TechType.PowerCell);
                if (_vanillaIonPowerCells[i] != null) _vanillaIonPowerCells[i].SetActive(tt == TechType.PrecursorIonPowerCell);
            }
        }

        private void AutoDiscoverVisuals()
        {
            battery4680GlowRenderers.Clear();
            reactorCherenkovRenderers.Clear();
            reactorFuelRingRenderers.Clear();
            backupCellIndicatorRenderers.Clear();

            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            if (_rig != null)
            {
                if (_rig.BatteryGreenRenderers != null)
                {
                    for (int i = 0; i < _rig.BatteryGreenRenderers.Length; i++)
                        if (_rig.BatteryGreenRenderers[i] != null) battery4680GlowRenderers.Add(_rig.BatteryGreenRenderers[i]);
                }
                if (_rig.CherenkovCoreRenderers != null)
                {
                    for (int i = 0; i < _rig.CherenkovCoreRenderers.Length; i++)
                        if (_rig.CherenkovCoreRenderers[i] != null) reactorCherenkovRenderers.Add(_rig.CherenkovCoreRenderers[i]);
                }
            }

            var renderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                string n = r.gameObject.name;

                if (n.IndexOf("Keel_4680_Top_Charge_Rings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Keel_4680_Cell_Collars", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!battery4680GlowRenderers.Contains(r)) battery4680GlowRenderers.Add(r);
                }
                else if (n.IndexOf("Reactor_Cherenkov", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!reactorCherenkovRenderers.Contains(r)) reactorCherenkovRenderers.Add(r);
                }
                else if (n.IndexOf("Reactor_Fuel_Status_Rings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         n.IndexOf("Reactor_Coolant_Flow_Sights", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!reactorFuelRingRenderers.Contains(r)) reactorFuelRingRenderers.Add(r);
                }
                else if (n.IndexOf("Reactor_PowerCell_Indicators", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!backupCellIndicatorRenderers.Contains(r)) backupCellIndicatorRenderers.Add(r);
                }
            }
        }

        private TMPro.TextMeshProUGUI _reactorPanelText;
        private ARDomeCockpitController _panelCockpit;
        private float _nextPanelRefresh;
        private int _shownOutputTenths = int.MinValue, _shownPowerPercent, _shownRodCount;
        private bool _shownRepair;
        private string _shownPanelLanguage;

        private void CreateReactorPanel()
        {
            var go = new GameObject("ReactorServicePanel", typeof(RectTransform), typeof(Canvas), typeof(UnityEngine.UI.Image));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var panel = go.GetComponent<RectTransform>();
            panel.SetParent(transform, false);
            panel.localPosition = ShipToUnityLocal(42.96f, -0.40f, 0f);
            panel.localRotation = Quaternion.identity;
            panel.localScale = Vector3.one * 0.002f;
            panel.sizeDelta = new Vector2(440f, 240f);
            var background = go.GetComponent<UnityEngine.UI.Image>();
            background.color = new Color(0.02f, 0.12f, 0.18f, 1f);
            background.raycastTarget = false;
            _reactorPanelText = AlfaVanillaUiTheme.CreateTmpText(panel, "ReactorReadout", "", 26f, Color.white);

            SpawnInteractTrigger("Interact_ReactorServiceFuel", panel.localPosition + new Vector3(0f, 0.09f, -0.04f),
                new Vector3(0.88f, 0.28f, 0.045f), () => AlfaLoc.Pick("Service reactor fuel rods", "维护反应堆燃料棒", "Обслужить стержни реактора"), OpenReactorUI);
            SpawnInteractTrigger("Interact_ReactorServiceRepair", panel.localPosition + new Vector3(0f, -0.16f, -0.04f),
                new Vector3(0.88f, 0.18f, 0.045f), () => AlfaLoc.Pick("Toggle hull damage control", "切换舰体自动维修", "Переключить автоматический ремонт корпуса"),
                () => { var cockpit = GetComponent<ARDomeCockpitController>(); if (cockpit != null) cockpit.ToggleAutoRepair(); });
        }

        private void RefreshReactorPanel()
        {
            if (_reactorPanelText == null || Time.unscaledTime < _nextPanelRefresh) return;
            _nextPanelRefresh = Time.unscaledTime + 0.5f;
            if (_panelCockpit == null) _panelCockpit = GetComponent<ARDomeCockpitController>();
            bool repair = _panelCockpit != null && _panelCockpit.IsAutoRepairActive;
            int outputTenths = Mathf.RoundToInt(ReactorOutputPerSec * 10f);
            int powerPercent = Mathf.RoundToInt(PowerPercent * 100f);
            string language = Language.main?.GetCurrentLanguage();
            if (_shownOutputTenths == outputTenths && _shownPowerPercent == powerPercent &&
                _shownRodCount == ActiveRodCount && _shownRepair == repair && _shownPanelLanguage == language) return;
            _shownOutputTenths = outputTenths;
            _shownPowerPercent = powerPercent;
            _shownRodCount = ActiveRodCount;
            _shownRepair = repair;
            _shownPanelLanguage = language;
            _reactorPanelText.text = AlfaLoc.Pick(
                $"REACTOR   {ReactorOutputPerSec:F1} E/s\nGRID   {PowerPercent:P0}\nFUEL RODS   {ActiveRodCount}/{MaxReactorRods}\n\nHULL REPAIR   {(repair ? "ON" : "OFF")}",
                $"反应堆   {ReactorOutputPerSec:F1} 电/秒\n电网   {PowerPercent:P0}\n燃料棒   {ActiveRodCount}/{MaxReactorRods}\n\n舰体自动维修   {(repair ? "开启" : "关闭")}", $"РЕАКТОР   {ReactorOutputPerSec:F1} ед./с\nЭНЕРГИЯ   {PowerPercent:P0}\nСТЕРЖНИ   {ActiveRodCount}/{MaxReactorRods}\n\nРЕМОНТ КОРПУСА   {(repair ? "ВКЛ." : "ВЫКЛ.")}");
        }

        private void CreateInteractiveConsoles()
        {
            // P0-06 + Iter 27: Span Reactor Fuel Console across both Lower (-1.8m) & Upper (+0.9m) approach heights at X=43.25m
            // so crew & REAL-04 can access the 6 Fuel Rod Slots effortlessly from BOTH Upper EntryBridge AND Lower Reactor Deck!
            Vector3 fuelLocalPos = ShipToUnityLocal(43.45f, 1.19f, 0f);
            SpawnInteractTrigger("Interact_NuclearReactorConsole", fuelLocalPos, new Vector3(1.00f, 0.36f, 0.35f),
                () => AlfaLoc.Pick(
                    $"Nuclear Reactor Core ({ActiveRodCount}/{MaxReactorRods} Fuel Rods | {ReactorOutputPerSec:F0} E/s)",
                    $"液态金属核反应堆 ({ActiveRodCount}/{MaxReactorRods} 核燃料棒 | {ReactorOutputPerSec:F0} 电/秒)", $"Активная зона реактора • стержни {ActiveRodCount}/{MaxReactorRods} • {ReactorOutputPerSec:F0} ед./с"),
                OpenReactorUI);

            CreateReactorPanel();

            // Backup PowerCell Rack interactable (proud of aft face of Bulkhead_X42 at X=42.80m)
            Vector3 cellLocalPos = ShipToUnityLocal(42.84f, -1.49f, -0.46f);
            SpawnInteractTrigger("Interact_BackupPowerCellRack", cellLocalPos, new Vector3(0.75f, 0.68f, 0.10f),
                () => AlfaLoc.Pick(
                    $"Backup Power Cell Rack ({BackupCellCount}/{MaxBackupPowerCells} Cells)",
                    $"6 槽备用动力电池柜 ({BackupCellCount}/{MaxBackupPowerCells} 块)", $"Резервные энергоячейки ({BackupCellCount}/{MaxBackupPowerCells})"),
                OpenBackupPowerCellsUI);
        }

        private void SpawnInteractTrigger(string goName, Vector3 localPos, Vector3 boxSize, Func<string> dynamicLabel, Action onClick)
        {
            if (transform.Find(goName) != null) return;
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            var col = go.AddComponent<BoxCollider>();
            col.size = boxSize;
            ConfigureInteractableCollider(go, col);
            var target = go.AddComponent<AlfaActionHandTarget>();
            target.dynamicHoverText = dynamicLabel;
            target.onClickAction = onClick;
        }

        /// <summary>
        /// Configures an interactable GameObject + Collider for Subnautica's Targeting.GetTarget raycast:
        /// non-trigger collider on LayerID.Useable (hittable by crosshair without blocking Player movement!).
        /// </summary>
        internal static void ConfigureInteractableCollider(GameObject go, Collider col)
        {
            if (go != null)
            {
                go.layer = LayerID.Useable;
            }
            if (col != null)
            {
                col.isTrigger = false;
                IgnorePlayerAllColliders(col);
            }
        }

        /// <summary>
        /// IT11-02 (#260): Ignores collision between an interactable collider and EVERY Collider on Player.main
        /// (including swimming Player.mainCollider AND dry-walking groundMotor CharacterController!) so the player
        /// can never physically vault onto invisible LayerID.Useable interaction boxes while keeping crosshair raycasts 100% active.
        /// </summary>
        internal static void IgnorePlayerAllColliders(Collider interactableCol)
        {
            if (interactableCol == null) return;
            if (Player.mainCollider != null)
            {
                Physics.IgnoreCollision(Player.mainCollider, interactableCol, true);
            }
            if (Player.main != null)
            {
                var playerCols = Player.main.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < playerCols.Length; i++)
                {
                    if (playerCols[i] != null && playerCols[i] != interactableCol)
                    {
                        Physics.IgnoreCollision(playerCols[i], interactableCol, true);
                    }
                }
                // P1-05 (#543): Also explicitly ignore dry-walking groundMotor CharacterController!
                if (Player.main.groundMotor != null)
                {
                    var cc = Player.main.groundMotor.GetComponent<CharacterController>();
                    if (cc != null && cc != interactableCol)
                    {
                        Physics.IgnoreCollision(cc, interactableCol, true);
                    }
                }
            }
        }

        private void Update()
        {
            if (!_initialized) Initialize();

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            RefreshReactorPanel();

            // 1. Nuclear Reactor continuous power generation
            RecalculateCounts();
            float nuclearGenerated = 0f;
            if (ActiveRodCount > 0)
            {
                float maxPossible = ActiveRodCount * PowerPerRodPerSecond * dt;
                float deficit = Mathf.Max(0f, MaxEnergy - CurrentEnergy);
                // Maintain active standby baseline + recharge grid deficit
                float draw = Mathf.Min(maxPossible, deficit + 1.5f * dt);
                if (draw > 0f)
                {
                    float perRodDraw = draw / ActiveRodCount;
                    for (int i = 0; i < MaxReactorRods; i++)
                    {
                        if (_rodOccupied[i] && _rodCharges[i] > 0f)
                        {
                            float taken = Mathf.Min(_rodCharges[i], perRodDraw);
                            _rodCharges[i] -= taken;
                            nuclearGenerated += taken;
                            if (_rodItems[i]?.item != null)
                            {
                                var tag = _rodItems[i].item.GetComponent<AlfaReactorRodChargeTag>();
                                if (tag != null) tag.RemainingCharge = Mathf.Max(0f, _rodCharges[i]);
                            }
                            if (_rodCharges[i] <= 0.001f)
                            {
                                _rodCharges[i] = 0f;
                                HandleReactorRodDepleted(i);
                            }
                        }
                    }
                    AddEnergy(nuclearGenerated);
                }
                ReactorOutputPerSec = ActiveRodCount * PowerPerRodPerSecond;
            }
            else
            {
                ReactorOutputPerSec = 0f;
            }

            // 2. Thermal Reactor Module charging
            ThermalChargeRate = 0f;
            if (thermalReactorInstalled)
            {
                float temp = simulatedTemperatureOverride >= 0f
                    ? simulatedTemperatureOverride
                    : (WaterTemperatureSimulation.main != null
                        ? WaterTemperatureSimulation.main.GetTemperature(transform.position)
                        : 15f);
                AmbientWaterTemperature = temp;
                if (temp > 25f)
                {
                    ThermalChargeRate = Mathf.Clamp((temp - 25f) * 1.4f, 0f, 80f);
                    float thermalEnergy = ThermalChargeRate * dt;
                    AddEnergy(thermalEnergy);
                    TotalEnergyGenerated += thermalEnergy;
                }
            }

            TotalEnergyGenerated += nuclearGenerated;

            // 2b. [B2-07] Cherenkov Waste-Heat Cogeneration recovery + load-coupled pulse phase integration
            CogenRecoveryRate = 0f;
            if (cherenkovCogenInstalled)
            {
                if (_subController == null) _subController = GetComponent<AlfaSubController>();
                if (_subController != null && _subController.EngineHeat > 8f)
                {
                    float heatFactor = Mathf.Clamp01((_subController.EngineHeat - 8f) / 85f);
                    CogenRecoveryRate = Mathf.Lerp(4f, 32f, heatFactor);
                    float cogenEnergy = CogenRecoveryRate * dt;
                    AddEnergy(cogenEnergy);
                    TotalEnergyGenerated += cogenEnergy;
                    _subController.EngineHeat = Mathf.Max(0f, _subController.EngineHeat - (4.2f * heatFactor * dt));
                }
            }

            float instDrainPerSec = _frameConsumptionAccumulator / Mathf.Max(0.001f, dt);
            _frameConsumptionAccumulator = 0f;
            float targetLoad = Mathf.Clamp01(instDrainPerSec / 65f);
            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            if (_subController != null && _subController.IsPiloting)
            {
                float speedLoad = _subController.SpeedMode == AlfaSpeedMode.AheadFlank ? 0.92f
                                : _subController.SpeedMode == AlfaSpeedMode.AheadStandard ? 0.48f : 0.22f;
                float currentSpeedMps = _subController.SubRigidbody != null ? _subController.SubRigidbody.velocity.magnitude : 0f;
                targetLoad = Mathf.Max(targetLoad, speedLoad * Mathf.Clamp01(currentSpeedMps / 14f));
            }
            CurrentLoadRatio = Mathf.MoveTowards(CurrentLoadRatio, targetLoad, 1.35f * dt);
            CurrentCherenkovPulseHz = ActiveRodCount > 0 ? Mathf.Lerp(0.45f, 1.80f, CurrentLoadRatio) : 0.20f;
            _cherenkovPhase = (_cherenkovPhase + dt * CurrentCherenkovPulseHz * Mathf.PI * 2f) % (Mathf.PI * 200f);

            // 3. Sync linked PowerRelay (if any Habitat Builder appliances are connected)
            SyncLinkedPowerRelay();

            // 4. Periodic 4680 Battery & Cherenkov visual glow sync (20 Hz smooth pulse)
            _visualUpdateTimer += dt;
            if (_visualUpdateTimer >= 0.05f)
            {
                _visualUpdateTimer = 0f;
                UpdateVisualGlow(false);
            }
        }

        private void BindPowerRelayInboundInterface()
        {
            if (linkedPowerRelay == null) return;

            // [B4-04] Bridge internalPowerSource onto NuclearPowerGridSystem (IPowerInterface) via AddInboundPower(this)
            // so interior Battery Chargers, Power Cell Chargers, Fabricators & Modification Stations draw/read real grid power!
            if (linkedPowerRelay.internalPowerSource != null)
            {
                _bridgedInternalPowerSource = linkedPowerRelay.internalPowerSource;
                linkedPowerRelay.RemoveInboundPower(_bridgedInternalPowerSource);
                linkedPowerRelay.internalPowerSource = null;
                _bridgedInternalPowerSource.connectedRelay = null;
                _bridgedInternalPowerSource.enabled = false;
            }

            if (linkedPowerRelay.inboundPowerSources == null || !linkedPowerRelay.inboundPowerSources.Contains(this))
            {
                linkedPowerRelay.AddInboundPower(this);
            }

            SyncLinkedPowerRelay();
        }

        private void SyncLinkedPowerRelay()
        {
            if (linkedPowerRelay == null) return;

            if (linkedPowerRelay.internalPowerSource != null ||
                linkedPowerRelay.inboundPowerSources == null ||
                !linkedPowerRelay.inboundPowerSources.Contains(this))
            {
                BindPowerRelayInboundInterface();
            }

            if (_bridgedInternalPowerSource != null)
            {
                _bridgedInternalPowerSource.maxPower = MaxEnergy;
                _bridgedInternalPowerSource.power = CurrentEnergy;
            }

            bool poweredNow = IsPowered;
            linkedPowerRelay.isPowered = poweredNow;
            linkedPowerRelay.powerStatus = poweredNow ? PowerSystem.Status.Normal : PowerSystem.Status.Offline;
        }

        private void OnDestroy()
        {
            if (linkedPowerRelay != null)
            {
                try { linkedPowerRelay.RemoveInboundPower(this); } catch { }
            }
            if (_cherenkovBubbleMat != null)
            {
                Destroy(_cherenkovBubbleMat);
                _cherenkovBubbleMat = null;
            }
        }

        // ==================== IPowerInterface IMPLEMENTATION ====================

        public float GetPower() => CurrentEnergy;

        public float GetMaxPower() => MaxEnergy;

        public bool ModifyPower(float amount, out float modified)
        {
            modified = 0f;
            if (Mathf.Approximately(amount, 0f)) return true;

            if (amount > 0f)
            {
                modified = AddEnergy(amount);
                return modified > 0f;
            }

            float needed = -amount;
            if (CurrentEnergy < needed)
            {
                try
                {
                    if (!GameModeUtils.RequiresPower())
                    {
                        modified = amount;
                        return true;
                    }
                }
                catch { }
            }

            float consumed = ConsumeEnergy(needed, false);
            modified = -consumed;
            return consumed >= needed - 0.001f;
        }

        public bool HasInboundPower(IPowerInterface powerInterface) => false;

        public bool GetInboundHasSource(IPowerInterface powerInterface) => ReferenceEquals(powerInterface, this);

        // ==================== REACTOR ROD DEPLETION CLOSED LOOP ====================

        private void HandleReactorRodDepleted(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= MaxReactorRods) return;
            _rodOccupied[slotIndex] = true;
            _rodCharges[slotIndex] = 0f;

            // Locate physical ReactorRod in ReactorRodContainer (slot's bound item or any remaining ReactorRod) and swap to DepletedReactorRod
            InventoryItem rodItem = _rodItems[slotIndex];
            if ((rodItem == null || rodItem.item == null || rodItem.item.GetTechType() != TechType.ReactorRod) && ReactorRodContainer != null)
            {
                var rodList = ReactorRodContainer.GetItems(TechType.ReactorRod);
                if (rodList != null && rodList.Count > 0)
                {
                    rodItem = rodList[0];
                }
            }

            if (rodItem != null && rodItem.item != null && ReactorRodContainer != null)
            {
                bool prevSuppress = _suppressContainerCallbacks;
                _suppressContainerCallbacks = true;
                try
                {
                    Pickupable oldPickup = rodItem.item;
                    ReactorRodContainer.RemoveItem(oldPickup, true);
                    _rodItems[slotIndex] = null;
                    if (oldPickup != null)
                    {
                        Destroy(oldPickup.gameObject);
                    }

                    if (_cachedDepletedRodPrefab != null)
                    {
                        TryInstantiateDepletedRodIntoContainer(_cachedDepletedRodPrefab, slotIndex);
                    }
                    else if (gameObject.activeInHierarchy)
                    {
                        StartCoroutine(SpawnDepletedRodAsyncRoutine(slotIndex));
                    }
                }
                finally
                {
                    _suppressContainerCallbacks = prevSuppress;
                }
            }

            RecalculateCounts();
            UpdateVisualGlow(true);
        }

        private IEnumerator SpawnDepletedRodAsyncRoutine(int slotIndex)
        {
            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(TechType.DepletedReactorRod, false);
            yield return task;
            GameObject prefab = task != null ? task.GetResult() : null;
            if (prefab == null || ReactorRodContainer == null) yield break;
            _cachedDepletedRodPrefab = prefab;

            bool prevSuppress = _suppressContainerCallbacks;
            _suppressContainerCallbacks = true;
            try
            {
                TryInstantiateDepletedRodIntoContainer(prefab, slotIndex);
            }
            finally
            {
                _suppressContainerCallbacks = prevSuppress;
            }
        }

        private void TryInstantiateDepletedRodIntoContainer(GameObject depletedPrefab, int slotIndex)
        {
            if (depletedPrefab == null || ReactorRodContainer == null) return;
            GameObject depObj = Instantiate(depletedPrefab);
            Pickupable pickup = depObj.GetComponent<Pickupable>();
            if (pickup == null)
            {
                Destroy(depObj);
                return;
            }
            pickup.Initialize();
            InventoryItem added = ReactorRodContainer.AddItem(pickup);
            if (added != null)
            {
                if (slotIndex >= 0 && slotIndex < MaxReactorRods)
                {
                    _rodItems[slotIndex] = added;
                }
            }
            else
            {
                Destroy(depObj);
            }
        }

        public float ConsumePower(float amount) => ConsumeEnergy(amount, false);

        public float ConsumeEnergy(float amount) => ConsumeEnergy(amount, false);

        public float ConsumeEnergy(float amount, bool isPropulsion)
        {
            if (amount <= 0f) return 0f;
            float effective = isPropulsion ? amount * Mathf.Clamp(engineEfficiencyMultiplier, 0.25f, 2f) : amount;
            float consumed = 0f;

            // Priority 1: Draw from 1,113 Tesla-4680 Keel Battery Bank
            if (keel4680Energy > 0f)
            {
                float fromKeel = Mathf.Min(keel4680Energy, effective);
                keel4680Energy -= fromKeel;
                consumed += fromKeel;
                effective -= fromKeel;
            }

            // Priority 2: Draw from 6 Backup PowerCells
            if (effective > 0f)
            {
                for (int i = 0; i < MaxBackupPowerCells && effective > 0f; i++)
                {
                    if (_backupCellTypes[i] != TechType.None && _backupCellCharges[i] > 0f)
                    {
                        float fromCell = Mathf.Min(_backupCellCharges[i], effective);
                        _backupCellCharges[i] -= fromCell;
                        SyncSlotItemBatteryCharge(i);
                        consumed += fromCell;
                        effective -= fromCell;
                    }
                }
            }

            TotalEnergyConsumed += consumed;
            _frameConsumptionAccumulator += consumed;
            SyncLinkedPowerRelay();
            OnPowerPercentChanged?.Invoke(PowerPercent);
            return consumed;
        }

        public float AddPower(float amount) => AddEnergy(amount);

        public float AddEnergy(float amount)
        {
            if (amount <= 0f) return 0f;
            float remaining = amount;

            // Priority 1: Charge 1,113 Tesla-4680 Keel Battery Bank
            float keelSpace = Mathf.Max(0f, keel4680Capacity - keel4680Energy);
            if (keelSpace > 0f)
            {
                float addKeel = Mathf.Min(keelSpace, remaining);
                keel4680Energy += addKeel;
                remaining -= addKeel;
            }

            // Priority 2: Trickle-charge Backup PowerCells (honoring real IBattery.capacity, e.g. 1000f Ion Power Cell)
            if (remaining > 0f)
            {
                for (int i = 0; i < MaxBackupPowerCells && remaining > 0f; i++)
                {
                    if (_backupCellTypes[i] == TechType.None) continue;
                    float cap = GetSlotCellCapacity(i);
                    float space = Mathf.Max(0f, cap - _backupCellCharges[i]);
                    if (space > 0f)
                    {
                        float addCell = Mathf.Min(space, remaining);
                        _backupCellCharges[i] += addCell;
                        SyncSlotItemBatteryCharge(i);
                        remaining -= addCell;
                    }
                }
            }

            float added = amount - remaining;
            if (added > 0f)
            {
                SyncLinkedPowerRelay();
                OnPowerPercentChanged?.Invoke(PowerPercent);
            }
            return added;
        }

        private void SyncSlotItemBatteryCharge(int slot)
        {
            if (slot < 0 || slot >= MaxBackupPowerCells) return;
            InventoryItem inv = _backupCellItems[slot];
            if (inv?.item == null) return;
            IBattery bat = inv.item.GetComponent<IBattery>();
            if (bat != null)
            {
                bat.charge = Mathf.Clamp(_backupCellCharges[slot], 0f, bat.capacity);
            }
        }

        private float GetSlotCellCapacity(int slot)
        {
            if (slot < 0 || slot >= MaxBackupPowerCells || _backupCellTypes[slot] == TechType.None)
                return 0f;
            if (_backupCellItems[slot]?.item != null)
            {
                IBattery bat = _backupCellItems[slot].item.GetComponent<IBattery>();
                if (bat != null && bat.capacity > 0.1f)
                {
                    _backupCellCapacities[slot] = bat.capacity;
                    return bat.capacity;
                }
            }
            return _backupCellCapacities[slot] > 0.1f
                ? _backupCellCapacities[slot]
                : GetCellCapacity(_backupCellTypes[slot]);
        }

        public float GetPowerPercent() => PowerPercent;

        /// <summary>
        /// Programmatically installs a vanilla ReactorRod into the next available slot (used by UI quick-load & InGameTestHarness).
        /// </summary>
        public bool InstallReactorRod(float initialCharge = EnergyPerReactorRod)
        {
            for (int i = 0; i < MaxReactorRods; i++)
            {
                if (!_rodOccupied[i] || _rodCharges[i] <= 0f)
                {
                    _rodOccupied[i] = true;
                    _rodCharges[i] = Mathf.Clamp(initialCharge, 0f, EnergyPerReactorRod);
                    RecalculateCounts();
                    UpdateVisualGlow(true);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Programmatically installs a backup PowerCell or PrecursorIonPowerCell into the first free or standard slot.
        /// </summary>
        public bool InstallBackupPowerCell(TechType cellType = TechType.PrecursorIonPowerCell, float? chargeOverride = null, float? capacityOverride = null)
        {
            if (cellType != TechType.PowerCell && cellType != TechType.PrecursorIonPowerCell) return false;
            float cap = (capacityOverride.HasValue && capacityOverride.Value > 0.1f)
                ? capacityOverride.Value
                : GetCellCapacity(cellType);
            float charge = chargeOverride.HasValue ? Mathf.Clamp(chargeOverride.Value, 0f, cap) : cap;

            // Prefer empty slot first, otherwise upgrade standard PowerCell slot to Ion cell
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (_backupCellTypes[i] == TechType.None)
                {
                    _backupCellTypes[i] = cellType;
                    _backupCellCapacities[i] = cap;
                    _backupCellCharges[i] = charge;
                    RecalculateCounts();
                    SyncLinkedPowerRelay();
                    UpdateVisualGlow(true);
                    return true;
                }
            }
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (_backupCellTypes[i] != cellType)
                {
                    _backupCellTypes[i] = cellType;
                    _backupCellCapacities[i] = cap;
                    _backupCellCharges[i] = charge;
                    RecalculateCounts();
                    SyncLinkedPowerRelay();
                    UpdateVisualGlow(true);
                    return true;
                }
            }
            return false;
        }

        public void OpenReactorUI()
        {
            if (Player.main == null || Inventory.main == null || ReactorRodContainer == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, ReactorRodContainer, transform);
        }

        public void OpenBackupPowerCellsUI()
        {
            if (Player.main == null || Inventory.main == null || BackupPowerCellContainer == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, BackupPowerCellContainer, transform);
        }

        private void OnReactorRodAdded(InventoryItem item)
        {
            if (_suppressContainerCallbacks || item == null || item.item == null) return;
            TechType tt = item.item.GetTechType();
            if (tt == TechType.ReactorRod)
            {
                var tag = item.item.GetComponent<AlfaReactorRodChargeTag>() ?? item.item.gameObject.AddComponent<AlfaReactorRodChargeTag>();
                float remainingCharge = Mathf.Clamp(tag.RemainingCharge, 0f, EnergyPerReactorRod);
                if (remainingCharge <= 0.001f)
                {
                    // Guard: exhausted ReactorRod cannot be re-inserted for free energy!
                    int depSlot = FindSlotForNewRodItem();
                    if (depSlot >= 0)
                    {
                        _rodItems[depSlot] = item;
                        HandleReactorRodDepleted(depSlot);
                    }
                    return;
                }

                int slot = FindSlotForNewRodItem();
                if (slot >= 0)
                {
                    _rodOccupied[slot] = true;
                    _rodCharges[slot] = remainingCharge;
                    _rodItems[slot] = item;
                    RecalculateCounts();
                    UpdateVisualGlow(true);
                }
            }
            else if (tt == TechType.DepletedReactorRod)
            {
                int slot = FindSlotForNewRodItem();
                if (slot >= 0)
                {
                    _rodOccupied[slot] = true;
                    _rodCharges[slot] = 0f;
                    _rodItems[slot] = item;
                    RecalculateCounts();
                    UpdateVisualGlow(true);
                }
            }
        }

        private int FindSlotForNewRodItem()
        {
            for (int i = 0; i < MaxReactorRods; i++)
            {
                if (!_rodOccupied[i]) return i;
            }
            for (int i = 0; i < MaxReactorRods; i++)
            {
                if (_rodItems[i] == null) return i;
            }
            return -1;
        }

        private void OnReactorRodRemoved(InventoryItem item)
        {
            if (_suppressContainerCallbacks || item == null || item.item == null) return;

            int matchedSlot = -1;
            for (int i = 0; i < MaxReactorRods; i++)
            {
                if (ReferenceEquals(_rodItems[i], item))
                {
                    matchedSlot = i;
                    break;
                }
            }
            if (matchedSlot < 0)
            {
                for (int i = MaxReactorRods - 1; i >= 0; i--)
                {
                    if (_rodOccupied[i])
                    {
                        matchedSlot = i;
                        break;
                    }
                }
            }

            if (matchedSlot >= 0)
            {
                if (item.item.GetTechType() == TechType.ReactorRod)
                {
                    var tag = item.item.GetComponent<AlfaReactorRodChargeTag>() ?? item.item.gameObject.AddComponent<AlfaReactorRodChargeTag>();
                    tag.RemainingCharge = Mathf.Max(0f, _rodCharges[matchedSlot]);
                }
                _rodItems[matchedSlot] = null;
                _rodOccupied[matchedSlot] = false;
                _rodCharges[matchedSlot] = 0f;
            }

            RecalculateCounts();
            UpdateVisualGlow(true);
        }

        private void OnBackupCellAdded(InventoryItem item)
        {
            if (_suppressContainerCallbacks || item == null || item.item == null) return;
            TechType tt = item.item.GetTechType();

            // [A4-11] Read real IBattery.capacity & IBattery.charge (supports PrecursorIonPowerCell 1000f & modded cells!)
            IBattery battery = item.item.GetComponent<IBattery>();
            float capacity = (battery != null && battery.capacity > 0.1f) ? battery.capacity : GetCellCapacity(tt);
            float charge = battery != null ? Mathf.Clamp(battery.charge, 0f, capacity) : capacity;

            int slot = -1;
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (_backupCellTypes[i] == TechType.None) { slot = i; break; }
            }
            if (slot < 0)
            {
                for (int i = 0; i < MaxBackupPowerCells; i++)
                {
                    if (_backupCellItems[i] == null) { slot = i; break; }
                }
            }
            if (slot < 0) slot = MaxBackupPowerCells - 1;

            _backupCellTypes[slot] = tt;
            _backupCellCapacities[slot] = capacity;
            _backupCellCharges[slot] = charge;
            _backupCellItems[slot] = item;
            RecalculateCounts();
            SyncLinkedPowerRelay();
            UpdateVisualGlow(true);
        }

        private void OnBackupCellRemoved(InventoryItem item)
        {
            if (_suppressContainerCallbacks || item == null || item.item == null) return;

            int matchedSlot = -1;
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (ReferenceEquals(_backupCellItems[i], item))
                {
                    matchedSlot = i;
                    break;
                }
            }
            if (matchedSlot < 0)
            {
                for (int i = MaxBackupPowerCells - 1; i >= 0; i--)
                {
                    if (_backupCellTypes[i] != TechType.None)
                    {
                        matchedSlot = i;
                        break;
                    }
                }
            }

            if (matchedSlot >= 0)
            {
                IBattery battery = item.item.GetComponent<IBattery>();
                if (battery != null)
                {
                    battery.charge = Mathf.Clamp(_backupCellCharges[matchedSlot], 0f, battery.capacity);
                }
                _backupCellItems[matchedSlot] = null;
                _backupCellTypes[matchedSlot] = TechType.None;
                _backupCellCharges[matchedSlot] = 0f;
                _backupCellCapacities[matchedSlot] = 0f;
            }
            RecalculateCounts();
            SyncLinkedPowerRelay();
            UpdateVisualGlow(true);
        }

        private void RecalculateCounts()
        {
            int rods = 0;
            for (int i = 0; i < MaxReactorRods; i++)
            {
                if (_rodOccupied[i] && _rodCharges[i] > 0.01f) rods++;
            }
            ActiveRodCount = rods;

            int cells = 0;
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (_backupCellTypes[i] != TechType.None) cells++;
            }
            BackupCellCount = cells;
        }

        private float GetBackupCellsEnergy()
        {
            float sum = 0f;
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (_backupCellTypes[i] != TechType.None) sum += _backupCellCharges[i];
            }
            return sum;
        }

        private float GetBackupCellsCapacity()
        {
            float sum = 0f;
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                if (_backupCellTypes[i] != TechType.None) sum += GetSlotCellCapacity(i);
            }
            return sum;
        }

        public static float GetCellCapacity(TechType tt)
        {
            return tt == TechType.PrecursorIonPowerCell ? 1000f : 200f;
        }

        public void UpdateVisualGlow(bool force)
        {
            float pct = PowerPercent;
            Color emerald = new Color(0.031f, 0.910f, 0.376f); // #08E860 jewel emerald
            Color amber = new Color(1.0f, 0.68f, 0.05f);
            Color crimson = new Color(1.0f, 0.14f, 0.12f);

            Color batteryColor;
            float glowStrength;
            if (pct <= 0.001f)
            {
                batteryColor = Color.black;
                glowStrength = 0f;
            }
            else if (pct >= 0.5f)
            {
                batteryColor = Color.Lerp(amber, emerald, (pct - 0.5f) * 2f);
                // Halved 4680 emerald glow intensity per user Iter 5 directive (#174) for refined deep-emerald realism
                glowStrength = Mathf.Lerp(0.50f, 0.82f, pct);
            }
            else if (pct >= 0.2f)
            {
                batteryColor = Color.Lerp(crimson, amber, (pct - 0.2f) / 0.3f);
                glowStrength = 0.58f;
            }
            else
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
                batteryColor = crimson;
                glowStrength = Mathf.Lerp(0.25f, 0.80f, pulse);
            }

            LastBatteryGlowColor = batteryColor;
            ApplyGlowList(battery4680GlowRenderers, _batteryMpb, batteryColor, glowStrength);
            ApplyGlowList(backupCellIndicatorRenderers, _batteryMpb, batteryColor, glowStrength);
            // [B1-07] Real-time grid load coupled Cherenkov breathing pulse (0.45 Hz idle -> 1.80 Hz flank load, 0.65f -> 1.35f light)
            float rodFactor = Mathf.Clamp01(ActiveRodCount / (float)MaxReactorRods);
            float pulseWave = 0.5f + 0.5f * Mathf.Sin(_cherenkovPhase);
            float pulseAmp = Mathf.Lerp(0.10f, 0.28f, CurrentLoadRatio);
            float corePulse = (1.0f - pulseAmp * 0.5f) + pulseAmp * pulseWave;

            if (_rig != null)
            {
                _rig.SetBatteryGlowLevel(pct);
                if (_rig.ReactorCherenkovLight != null)
                {
                    float baseLight = Mathf.Lerp(0.65f, 1.35f, Mathf.Clamp01(rodFactor * 0.45f + CurrentLoadRatio * 0.55f));
                    _rig.ReactorCherenkovLight.intensity = ActiveRodCount > 0 ? baseLight * corePulse : 0.05f;
                }
            }

            if (_cherenkovMicroBubblePs != null)
            {
                var em = _cherenkovMicroBubblePs.emission;
                em.rateOverTime = ActiveRodCount > 0 ? Mathf.Lerp(8f, 32f, CurrentLoadRatio) : 0f;
            }

            Color cherenkov = Color.Lerp(new Color(0.10f, 0.68f, 1.0f), new Color(0.28f, 0.84f, 1.0f), CurrentLoadRatio);
            float coreStrength = ActiveRodCount > 0 ? Mathf.Lerp(0.50f, 1.15f, Mathf.Clamp01(rodFactor * 0.5f + CurrentLoadRatio * 0.5f)) * corePulse : 0.08f;
            ApplyGlowList(reactorCherenkovRenderers, _reactorMpb, cherenkov, coreStrength);
            ApplyGlowList(reactorFuelRingRenderers, _reactorMpb, ActiveRodCount > 0 ? cherenkov : amber, ActiveRodCount > 0 ? 0.35f : 0.10f);
            SyncVanillaPowerVisualSlots();
        }

        private static void ApplyGlowList(List<Renderer> renderers, MaterialPropertyBlock mpb, Color color, float strength)
        {
            if (renderers == null || renderers.Count == 0 || mpb == null) return;
            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(mpb);
                mpb.SetColor("_GlowColor", color);
                mpb.SetFloat("_GlowStrength", strength);
                mpb.SetColor("_EmissionColor", color * strength);
                r.SetPropertyBlock(mpb);
            }
        }

        public float[] GetFuelRodCharges() => GetRodChargesSnapshot();

        public float[] GetRodChargesSnapshot()
        {
            var copy = new float[MaxReactorRods];
            Array.Copy(_rodCharges, copy, MaxReactorRods);
            return copy;
        }

        public bool[] GetRodOccupiedSnapshot()
        {
            var copy = new bool[MaxReactorRods];
            Array.Copy(_rodOccupied, copy, MaxReactorRods);
            return copy;
        }

        public TechType[] GetBackupCellTypesSnapshot()
        {
            var copy = new TechType[MaxBackupPowerCells];
            Array.Copy(_backupCellTypes, copy, MaxBackupPowerCells);
            return copy;
        }

        public float[] GetBackupCellChargesSnapshot()
        {
            var copy = new float[MaxBackupPowerCells];
            Array.Copy(_backupCellCharges, copy, MaxBackupPowerCells);
            return copy;
        }

        public float[] GetBackupCellCapacitiesSnapshot()
        {
            var copy = new float[MaxBackupPowerCells];
            for (int i = 0; i < MaxBackupPowerCells; i++)
            {
                copy[i] = GetSlotCellCapacity(i);
            }
            return copy;
        }

        public void RestoreState(float savedKeelEnergy, float[] savedRodCharges)
        {
            RestoreFullState(savedKeelEnergy, null, savedRodCharges, null, null, null);
        }

        public void RestoreFullState(
            float savedKeelEnergy,
            bool[] savedRodOccupied,
            float[] savedRodCharges,
            TechType[] savedCellTypes,
            float[] savedCellCharges,
            float[] savedCellCapacities)
        {
            if (!_initialized) Initialize();

            keel4680Energy = Mathf.Clamp(savedKeelEnergy, 0f, keel4680Capacity);

            if (savedRodCharges != null)
            {
                for (int i = 0; i < MaxReactorRods; i++)
                {
                    float charge = i < savedRodCharges.Length
                        ? Mathf.Clamp(savedRodCharges[i], 0f, EnergyPerReactorRod)
                        : 0f;
                    bool occupied = (savedRodOccupied != null && i < savedRodOccupied.Length)
                        ? savedRodOccupied[i]
                        : (charge > 0f);
                    _rodCharges[i] = occupied ? charge : 0f;
                    _rodOccupied[i] = occupied;
                    if (_rodItems[i]?.item != null && _rodItems[i].item.GetTechType() == TechType.ReactorRod)
                    {
                        var tag = _rodItems[i].item.GetComponent<AlfaReactorRodChargeTag>()
                               ?? _rodItems[i].item.gameObject.AddComponent<AlfaReactorRodChargeTag>();
                        tag.RemainingCharge = _rodCharges[i];
                    }
                }
            }

            if (savedCellTypes != null)
            {
                for (int i = 0; i < MaxBackupPowerCells; i++)
                {
                    TechType tt = i < savedCellTypes.Length ? savedCellTypes[i] : TechType.None;
                    _backupCellTypes[i] = tt;
                    if (tt == TechType.None)
                    {
                        _backupCellCapacities[i] = 0f;
                        _backupCellCharges[i] = 0f;
                    }
                    else
                    {
                        float cap = (savedCellCapacities != null && i < savedCellCapacities.Length && savedCellCapacities[i] > 0.1f)
                            ? savedCellCapacities[i]
                            : GetCellCapacity(tt);
                        float chg = (savedCellCharges != null && i < savedCellCharges.Length)
                            ? Mathf.Clamp(savedCellCharges[i], 0f, cap)
                            : cap;
                        _backupCellCapacities[i] = cap;
                        _backupCellCharges[i] = chg;
                        SyncSlotItemBatteryCharge(i);
                    }
                }
            }

            RecalculateCounts();
            SyncLinkedPowerRelay();
            UpdateVisualGlow(true);
        }

        public string GetDiagnosticsSummary()
        {
            return $"Energy={CurrentEnergy:F0}/{MaxEnergy:F0} ({PowerPercent * 100f:F1}%), Rods={ActiveRodCount}/{MaxReactorRods} ({ReactorOutputPerSec:F0}/s), BackupCells={BackupCellCount}/{MaxBackupPowerCells}, Thermal={ThermalChargeRate:F1}/s, 4680GlowRenderers={battery4680GlowRenderers.Count}";
        }

        internal static Vector3 ShipToUnityLocal(float shipX, float shipYUp, float shipZStarboard)
        {
            return new Vector3(shipZStarboard, shipYUp, 30f - shipX);
        }

        internal static Transform FindDeepChild(Transform parent, string exactOrContainsName)
        {
            if (parent == null || string.IsNullOrEmpty(exactOrContainsName)) return null;
            var stack = new Stack<Transform>();
            stack.Push(parent);
            Transform partialMatch = null;
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                if (string.Equals(t.name, exactOrContainsName, StringComparison.OrdinalIgnoreCase))
                    return t;
                if (partialMatch == null && t.name.IndexOf(exactOrContainsName, StringComparison.OrdinalIgnoreCase) >= 0)
                    partialMatch = t;
                for (int i = 0; i < t.childCount; i++)
                    stack.Push(t.GetChild(i));
            }
            return partialMatch;
        }

        /// <summary>
        /// Creates a guaranteed non-null Material with a verified valid Subnautica shader
        /// (never leaves null materials or Unity Hidden/InternalErrorShader).
        /// </summary>
        internal static Material CreateSafeRuntimeMaterial(Transform subRoot, Color color, bool transparent = false, Color? glowColor = null, float glowStrength = 0f)
        {
            Shader shader = transparent
                ? (Shader.Find("MarmosetUBER") ?? Shader.Find("Particles/Alpha Blended") ?? Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default"))
                : (Shader.Find("MarmosetUBER") ?? Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default"));

            if ((shader == null || shader.name.Contains("Error")) && subRoot != null)
            {
                var renderers = subRoot.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var sm = renderers[i] != null ? renderers[i].sharedMaterial : null;
                    if (sm != null && sm.shader != null && !sm.shader.name.Contains("Error"))
                    {
                        shader = sm.shader;
                        break;
                    }
                }
            }

            Material mat = shader != null ? new Material(shader) : new Material(Shader.Find("UI/Default"));
            mat.color = color;

            if (transparent)
            {
                if (mat.HasProperty("_Mode")) mat.SetFloat("_Mode", 3f);
                if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
                if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
                mat.renderQueue = 3100;
            }

            if (glowColor.HasValue && glowStrength > 0f)
            {
                if (mat.HasProperty("_GlowColor")) mat.SetColor("_GlowColor", glowColor.Value);
                if (mat.HasProperty("_GlowStrength")) mat.SetFloat("_GlowStrength", glowStrength);
                if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", glowColor.Value * glowStrength);
            }

            return mat;
        }
    }

    /// <summary>
    /// Reusable Subnautica HandTarget for Alfa-Class interactive consoles, doors, hatches, ladders, and racks.
    /// </summary>
    public class AlfaActionHandTarget : HandTarget, IHandTarget
    {
        public string hoverText = "Interact";
        public string hoverSubscript = "";
        public HandReticle.IconType iconType = HandReticle.IconType.Hand;
        public Func<string> dynamicHoverText;
        public Func<string> dynamicSubscript;
        public Action onClickAction;

        public override void Awake()
        {
            base.Awake();
            isValidHandTarget = true;
        }

        public void OnHandHover(GUIHand hand)
        {
            if (HandReticle.main == null) return;
            string mainText = dynamicHoverText != null ? dynamicHoverText() : hoverText;
            string subText = dynamicSubscript != null ? dynamicSubscript() : hoverSubscript;
            HandReticle.main.SetText(HandReticle.TextType.Hand, mainText, false, GameInput.Button.LeftHand);
            HandReticle.main.SetText(HandReticle.TextType.HandSubscript, subText ?? string.Empty, false, GameInput.Button.None);
            HandReticle.main.SetIcon(iconType, 1f);
        }

        public void OnHandClick(GUIHand hand)
        {
            onClickAction?.Invoke();
        }
    }
}
