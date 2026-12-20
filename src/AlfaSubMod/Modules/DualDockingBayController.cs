using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// [B2-08 + A2-06 + NEXT-35] 双载具专用对接舱控制器：
    /// - 腹部中后段独立海蛾号磁吸耐压对接舱（Ventral Seamoth Magnetic Cradle, Z=-6.50m, Y=-4.15m）
    /// - 深渊耐压壳体庇护（Docked Crush-Depth Immunity：锁紧期间禁用海蛾号 CrushDamage，出舱恢复）
    /// - 核电网自动快充（25 E/s，切伦科夫余热联产模块激活时 60 E/s）与自动维修
    /// - NEXT-35：彻底移除下层仓储区储物柜 #26 前方悬空穿插的旧版 `Alfa_SeamothBayWallHUD` / `Interact_SeamothBayLaunch` 悬浮小面板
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

        private AlfaInteriorController _interiorController;
        private NuclearPowerGridSystem _powerGrid;
        private UpgradeConsoleSystem _upgradeConsole;
        private PrawnSphericalBayController _prawnBay;

        private Transform _seamothApproachPoint;
        private BoxCollider _releaseTarget;
        private SeaMoth _capturingSeamoth;
        private SeaMoth _lastUndockedSeamoth;
        private Vector3 _captureStartLocalPos;
        private Quaternion _captureStartLocalRot = Quaternion.identity;
        private float _captureTimer;
        private float _approachScanTimer;
        private float _undockCooldownTimer;
        private bool _initialized;

        private readonly List<CrushDamage> _disabledCrushComponents = new List<CrushDamage>(2);
        private readonly RaycastHit[] _seabedCheckHits = new RaycastHit[16];
        private Material _cradleTitaniumMat;
        private Material _cradleDarkMat;
        private Material _cradleCyanGlowMat;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _interiorController = GetComponent<AlfaInteriorController>();
            _powerGrid = GetComponent<NuclearPowerGridSystem>() ?? GetComponentInChildren<NuclearPowerGridSystem>(true);
            _upgradeConsole = GetComponent<UpgradeConsoleSystem>() ?? GetComponentInChildren<UpgradeConsoleSystem>(true);
            _prawnBay = GetComponent<PrawnSphericalBayController>() ?? GetComponentInChildren<PrawnSphericalBayController>(true);

            EnsureSeamothBayAnchorsAndTrigger();
            BuildVentralMagneticCradleVisual();
            CleanupLegacyFloatingSeamothPanel();
            SyncSiblingPrawnReferences();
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

            // The docked vehicle's own rigidbody disables all collision queries,
            // including the swimmer's hand ray. The cradle owns this target instead.
            var release = new GameObject("Interact_DockedSeamoth");
            release.transform.SetParent(seamothDockPoint, false);
            _releaseTarget = release.AddComponent<BoxCollider>();
            _releaseTarget.size = new Vector3(2.8f, 2.0f, 4.4f);
            // Vanilla Targeting.Filter accepts trigger hits on LayerID.Useable.
            _releaseTarget.isTrigger = true;
            _releaseTarget.enabled = false;
            release.layer = LayerID.Useable;
            var hand = release.AddComponent<AlfaBridgeButtonTarget>();
            hand.isValidHandTarget = true;
            hand.DynamicLabelProvider = () => AlfaLoc.Pick("Undock and pilot Seamoth", "解锁并驾驶海蛾号", "Отстыковать и пилотировать «Мотылёк»");
            hand.OnActivated = () =>
            {
                if (Player.main && !Player.main.GetVehicle() && State == SeamothBayState.DockedShielded)
                    UndockSeamoth(true);
            };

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

            CreateVisualPart(root.transform, "HoloCradle_MagRail_Port", PrimitiveType.Cube,
                new Vector3(-0.84f, -0.17f, 0f), new Vector3(0f, 0f, 24f), new Vector3(0.08f, 0.04f, 1.96f), _cradleCyanGlowMat);
            CreateVisualPart(root.transform, "HoloCradle_MagRail_Stbd", PrimitiveType.Cube,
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

        /// <summary>
        /// NEXT-35: Completely removes the floating "Ventral Seamoth Magnetic Bay" WorldSpace uGUI panel
        /// and interactable box previously spawned at (1.35f, -1.05f, -6.50f) in front of Locker #26.
        /// </summary>
        private void CleanupLegacyFloatingSeamothPanel()
        {
            Transform legacyHud = transform.Find("Alfa_SeamothBayWallHUD");
            if (legacyHud != null)
            {
                Destroy(legacyHud.gameObject);
            }

            Transform legacyInteract = transform.Find("Interact_SeamothBayLaunch");
            if (legacyInteract != null)
            {
                Destroy(legacyInteract.gameObject);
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

            if (State == SeamothBayState.IdleEmpty && DockedSeamoth == null && _capturingSeamoth == null)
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
            else if (State == SeamothBayState.DockedShielded)
            {
                MaintainDockedSeamoth(dt);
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

            Vector3 approachWorld = _seamothApproachPoint != null
                ? _seamothApproachPoint.position
                : transform.TransformPoint(VentralApproachLocal);

            float distance = Vector3.Distance(pilotedMoth.transform.position, approachWorld);
            if (pilotedMoth == _lastUndockedSeamoth)
            {
                if (distance <= SeamothCaptureRadius + 1f) return;
                _lastUndockedSeamoth = null;
            }
            if (distance <= SeamothCaptureRadius && _undockCooldownTimer <= 0f)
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

            // 1. If Player is piloting this SeaMoth, cleanly end pilot mode & enter dry submarine corridor on the SAME frame!
            Player player = Player.main;
            if (player != null && player.GetVehicle() == seamoth)
            {
                // Vehicle.FixedUpdate dispatches OnPilotModeEnd once on the seat
                // transition. A second dispatch also exits physics sync twice.
                if (!player.ToNormalMode(false) || player.GetVehicle() == seamoth) return false;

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

            _undockCooldownTimer = 0f;
            _capturingSeamoth = seamoth;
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
            return true;
        }

        private void UpdateMagneticCaptureTransition(float dt)
        {
            if (_capturingSeamoth == null)
            {
                State = SeamothBayState.IdleEmpty;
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
                _releaseTarget.enabled = true;

                AlfaSoundscapeHarvester.PlayBulkheadDoorSound(seamothDockPoint != null ? seamothDockPoint.position : transform.position);
                AlfaSoundscapeHarvester.PostCustomSubtitle("Alfa_Sub_SeamothDocked", 2.0f);
            }
        }

        private void MaintainDockedSeamoth(float dt)
        {
            if (DockedSeamoth == null)
            {
                _releaseTarget.enabled = false;
                _disabledCrushComponents.Clear();
                State = SeamothBayState.IdleEmpty;
                return;
            }

            // If an exterior swimmer boards the docked Seamoth directly, release cleanly from the ventral cradle
            if (Player.main != null && Player.main.GetVehicle() == DockedSeamoth)
            {
                UndockSeamoth(boardPlayer: false);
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
            _releaseTarget.enabled = false;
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
            return true;
        }

        private Vector3 ComputeSeabedSafeDropWorldPosition(Vehicle releasingVehicle)
        {
            Vector3 originWorld = seamothDockPoint != null
                ? seamothDockPoint.position
                : transform.TransformPoint(VentralCradleLockedLocal);
            Vector3 defaultDropWorld = originWorld + Vector3.down * UndockClearanceMeters;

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

        private void OnDestroy()
        {
            Vehicle attached = DockedSeamoth != null ? DockedSeamoth : _capturingSeamoth;
            if (attached != null)
            {
                SetVehicleDockedFlagSafe(attached, false);
                RestoreCrushDamageAfterUndock(attached);
                SetVehicleSubmarineCollisionIgnored(attached, false);
                var body = attached.GetComponent<Rigidbody>();
                if (body)
                {
                    body.detectCollisions = true;
                    body.isKinematic = false;
                    body.collisionDetectionMode = CollisionDetectionMode.Continuous;
                }
            }
            if (_cradleTitaniumMat != null) Destroy(_cradleTitaniumMat);
            if (_cradleDarkMat != null) Destroy(_cradleDarkMat);
            if (_cradleCyanGlowMat != null) Destroy(_cradleCyanGlowMat);
        }
    }
}
