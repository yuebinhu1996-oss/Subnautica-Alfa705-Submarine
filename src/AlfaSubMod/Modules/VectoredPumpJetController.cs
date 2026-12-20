using System;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// USER-FIX-05: 6x 60-degree Radial 360-Degree Full-Pod Azimuth-Rudder Pump-Jet Controller.
    ///   - Rear nozzle rings are 100% RIGIDLY FIXED to each white pump-jet nacelle (NEVER gimbal separately!).
    ///   - Each ENTIRE rigid pump-jet pod (white cowling + stator + 7-blade rotor + fixed rear ring + slipstream)
    ///     rotates continuously 0..360 deg around its radial hull mounting pylon axis (like a marine azimuth thruster / rudder!).
    ///   - Provides 6DOF thrust allocation, native PhysX zero-radius 0.00m in-place yaw/pitch turning,
    ///     7-blade rotor spin, and cohesive 3.5-5.5m translucent cyan-white cavitation slipstream plumes.
    /// </summary>
    public class VectoredPumpJetController : MonoBehaviour
    {
        public const int PumpJetCount = 6;

        [Header("6 Full-Pod Azimuth Pivots (Auto-bound from AlfaSubRig — Rear Rings Stay FIXED!)")]
        public Transform[] PodPivots = new Transform[PumpJetCount];
        public Transform[] NozzleTransforms = new Transform[PumpJetCount]; // Rigid exhaust anchors ONLY (never independently rotated!)
        public Transform[] RotorTransforms = new Transform[PumpJetCount];

        [Header("6DOF Thrust & 360° Azimuth-Rudder Tuning")]
        public float AheadSlowMaxSpeed = 6.0f;
        public float AheadStandardMaxSpeed = 11.5f;
        public float AheadFlankMaxSpeed = 16.5f;
        public float MaxReverseSpeed = 7.5f;
        public float MaxForwardAccel = 12.5f;
        public float MaxReverseAccel = 9.5f;
        public float MaxVerticalAccel = 9.5f;
        public float MaxStrafeAccel = 7.5f;
        public float MaxZeroRadiusYawDegPerSec = 16.0f;
        public float MaxZeroRadiusPitchDegPerSec = 12.0f;
        public float YawResponseGain = 8.5f;
        public float PodAzimuthSlewDegPerSec = 195f;
        public float MaxRotorRpm = 880f;

        [Header("Stabilization, Hydrodynamic Coasting & Pitch Trim")]
        public float UprightSpringAccel = 4.5f;
        public float UprightDampingAccel = 3.0f;
        public float LinearHoverDamping = 1.45f;
        public float CoastStopSpeedThreshold = 0.12f;
        public float AngularHoverDamping = 4.2f;
        public float MaxPitchTrimDeg = 20.0f;
        public float PitchTrimRateDegPerSec = 14.0f;

        [Header("Seamoth-Style 3D Flight Mode Settings (NEXT-42)")]
        public float MaxFlightPitchDeg = 55.0f;
        public float FlightMaxYawDegPerSec = 42.0f;
        public float FlightMaxPitchDegPerSec = 36.0f;
        public float FlightMouseSensitivity = 0.55f;
        public float MaxStrafeSpeed = 9.5f;

        // Live Telemetry
        public Vector3 MoveInput { get; private set; }
        public float YawInput { get; private set; }
        public float PitchInput { get; private set; }
        public float PitchTrimDeg { get; private set; }
        public bool CruiseHoldActive { get; private set; }
        public bool IsFlightModeActive { get; private set; }
        public float FlightPitchDeg { get; private set; }
        public Vector2 FlightLookLeadDeg { get; private set; }
        public float HoldTargetDepthY { get; private set; }
        public float CurrentThrottleMagnitude { get; private set; }
        public float CurrentMaxPodAzimuthDeg { get; private set; }
        public float CurrentMaxGimbalAngle => CurrentMaxPodAzimuthDeg; // Back-compat property for FEAT-04 telemetry
        public float CurrentAverageRotorRpm { get; private set; }
        public bool IsZeroRadiusTurning { get; private set; }
        public bool ManualOverrideActive { get; private set; }
        public bool IsCrashBackBraking { get; private set; }

        // [B2-07] MHD Supercavitation Overdrive ([LeftShift] 2.8s 2.1x Thrust & Lateral Dodge Burst)
        public const float SupercavitationBoostDuration = 2.8f;
        public const float SupercavitationBoostMultiplier = 2.1f;
        public const float SupercavitationBoostEnergyCost = 120.0f;
        public const float SupercavitationBoostCooldown = 12.0f;
        public const float CrashBackBrakingDecel = 18.5f;
        public bool IsSupercavitationBoostActive => _supercavBoostTimer > 0f;
        public float SupercavitationBoostRemaining => Mathf.Max(0f, _supercavBoostTimer);
        public float SupercavitationCooldownRemaining => Mathf.Max(0f, _supercavCooldownTimer);
        public bool HasMhdOverdriveInstalled => GetInstalledMhdModuleCount() > 0;
        public bool HasCyclopsCruiseReference => _calibratedCyclops != null;

        // Per-pod computed 360° azimuth outputs
        public readonly float[] JetThrustNormalized = new float[PumpJetCount];
        public readonly float[] JetTargetPodAzimuthDeg = new float[PumpJetCount];
        public readonly float[] JetCurrentPodAzimuthDeg = new float[PumpJetCount];
        public readonly float[] JetRotorRpm = new float[PumpJetCount];

        // Radial pylon angles in degrees around hull centerline (+Z forward, +X starboard, +Y up)
        // 0°=Stbd, 60°=Stbd-Upper, 120°=Port-Upper, 180°=Port, 240°=Port-Lower, 300°=Stbd-Lower
        private static readonly float[] RadialAnglesDeg = { 0f, 60f, 120f, 180f, 240f, 300f };
        private readonly Vector2[] _radialUnitXY = new Vector2[PumpJetCount];
        private readonly Vector3[] _podLocalPylonAxis = new Vector3[PumpJetCount];
        private readonly Quaternion[] _podBaseLocalRot = new Quaternion[PumpJetCount];
        private readonly Quaternion[] _nozzleFixedLocalRot = new Quaternion[PumpJetCount];
        private readonly ParticleSystem[] _cavitationFX = new ParticleSystem[PumpJetCount];

        private AlfaSubController _sub;
        private AlfaSubRig _rig;
        private Rigidbody _rb;
        private UpgradeConsoleSystem _upgradeConsole;
        private bool _pivotsBound;
        private Vector3 _overrideMoveInput;
        private float _overrideYawInput;
        private float _overridePitchInput;
        private float _overrideTimer;
        private float _lastPitchTrimNotifyDeg;
        private float _lastPitchTrimNotifyTime = -10f;
        private float _supercavBoostTimer;
        private float _supercavCooldownTimer;
        private float _lastBoostWarnTime = -10f;
        private float _lastCrashBackNotifyTime = -10f;
        private bool _crashBackLatched;
        private float _flightTargetYawDeg;
        private bool _flightTargetAnglesSynced;
        private Material _sharedCavitationMat;
        internal readonly AlfaTerrainGuard TerrainGuard = new AlfaTerrainGuard();
        private GameObject _calibratedCyclops;
        private float _calibratedTimeStep;
        private float _nextParkedContactCheck;

        // USER-FIX-98: Mobile Vehicle Bay aerial construction hold & gravity splashdown into ocean
        internal static float PendingConstructHoldUntilRealtime = -1f;
        private bool _splashdownActive;
        private bool _splashdownCompleted;
        private bool _splashDropAnnounced;
        private bool _splashSoundPlayed;
        private float _constructHoldUntilRealtime = -1f;
        private float _splashVerticalVel;
        private float _splashTargetSettleY = -4.20f;
        private Vector3 _splashTargetXZ;
        private bool _hasSplashHorizontalAdjust;
        private float _splashElapsed;

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            _rig = GetComponent<AlfaSubRig>();
            _rb = GetComponent<Rigidbody>();

            for (int i = 0; i < PumpJetCount; i++)
            {
                float rad = RadialAnglesDeg[i] * Mathf.Deg2Rad;
                _radialUnitXY[i] = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                _podLocalPylonAxis[i] = new Vector3(_radialUnitXY[i].x, _radialUnitXY[i].y, 0f).normalized;
            }
        }

        private void Start()
        {
            BindPumpJetPivots();
            var hull = GetComponent<AlfaHullContact>();
            if (hull) TerrainGuard.OnImpact = (obstacle, speed, point) =>
            {
                if (speed < AlfaHullContact.MinImpactSpeed || !obstacle || obstacle.GetComponentInParent<Creature>()) return;
                if (obstacle.attachedRigidbody && obstacle.attachedRigidbody.mass < AlfaHullContact.MinImpactMass) return;
                hull.ReportImpact(speed, point);
            };
            StartCoroutine(AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(CalibrateCruise));
        }

        private void CalibrateCruise(GameObject prefab)
        {
            if (!prefab) return;
            var engine = prefab.GetComponentInChildren<CyclopsMotorMode>(true);
            var control = prefab.GetComponentInChildren<SubControl>(true);
            var referenceBody = control ? control.GetComponent<Rigidbody>() : null;
            if (!engine || !referenceBody || engine.motorModeSpeeds == null || engine.motorModeSpeeds.Length < 3) return;
            var forces = referenceBody.GetComponent<WorldForces>();
            float drag = forces && forces.handleDrag ? forces.underwaterDrag : referenceBody.drag;
            float dt = Time.fixedDeltaTime;
            if (drag <= 0f || referenceBody.angularDrag <= 0f || dt <= 0f) return;
            // Vanilla SubControl adds acceleration before PhysX applies its discrete drag factor.
            float forwardScale = control.accelScale * Mathf.Max(0f, 1f - dt * drag) / drag;
            float angularDrag = referenceBody.angularDrag;
            float turn = control.BaseTurningTorque * control.turnScale * Mathf.Max(0f, 1f - dt * angularDrag) / angularDrag;
            float yaw = Mathf.Min(referenceBody.maxAngularVelocity, turn) * Mathf.Rad2Deg * 1.5f;
            if (forwardScale <= 0f || yaw <= 0f) return;
            AheadSlowMaxSpeed = engine.motorModeSpeeds[0] * forwardScale;
            AheadStandardMaxSpeed = engine.motorModeSpeeds[1] * forwardScale;
            AheadFlankMaxSpeed = engine.motorModeSpeeds[2] * forwardScale;
            MaxZeroRadiusYawDegPerSec = FlightMaxYawDegPerSec = yaw;
            _calibratedCyclops = prefab;
            _calibratedTimeStep = dt;
            Plugin.Log?.LogInfo($"[AlfaCruise] Cyclops reference {AheadSlowMaxSpeed:F2}/{AheadStandardMaxSpeed:F2}/{AheadFlankMaxSpeed:F2} m/s, Alfa yaw {yaw:F2} deg/s.");
        }

        public void BindPumpJetPivots()
        {
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            if (_rb == null) _rb = GetComponent<Rigidbody>();

            int boundCount = 0;
            for (int i = 0; i < PumpJetCount; i++)
            {
                string idx2 = (i + 1).ToString("00");
                string idx1 = (i + 1).ToString();

                // USER-FIX-05: Prefer dedicated full-pod azimuth pivot (Pivot_PumpJet_Pod_01..06 / Pod_1..6),
                // falling back cleanly to Rig.PumpJetRoots[i] / Pivot_PumpJet_01..06!
                if (PodPivots[i] == null)
                {
                    Transform podPivot = FindDeepChild(transform, $"Pivot_PumpJet_Pod_{idx2}")
                                      ?? FindDeepChild(transform, $"Pivot_PumpJet_Pod_{idx1}");
                    if (podPivot == null && _rig != null && _rig.PumpJetRoots != null && i < _rig.PumpJetRoots.Length)
                        podPivot = _rig.PumpJetRoots[i];
                    if (podPivot == null)
                        podPivot = FindDeepChild(transform, $"Pivot_PumpJet_{idx2}");

                    PodPivots[i] = podPivot;
                }

                if (NozzleTransforms[i] == null)
                {
                    if (_rig != null && _rig.PumpJetNozzles != null && i < _rig.PumpJetNozzles.Length && _rig.PumpJetNozzles[i] != null)
                        NozzleTransforms[i] = _rig.PumpJetNozzles[i];
                    else
                        NozzleTransforms[i] = FindDeepChild(transform, $"Pivot_PumpJet_{idx2}_Nozzle");
                }

                if (RotorTransforms[i] == null)
                {
                    if (_rig != null && _rig.PumpJetRotors != null && i < _rig.PumpJetRotors.Length && _rig.PumpJetRotors[i] != null)
                        RotorTransforms[i] = _rig.PumpJetRotors[i];
                    else
                        RotorTransforms[i] = FindDeepChild(transform, $"Pivot_PumpJet_{idx2}_Rotor");
                }

                if (PodPivots[i] != null)
                {
                    _podBaseLocalRot[i] = PodPivots[i].localRotation;

                    // #221: Compute exact radial pylon vector directly from each pod's real Unity (X, Y) station!
                    Vector3 podInSubLocal = transform.InverseTransformPoint(PodPivots[i].position);
                    Vector2 realRadialXY = new Vector2(podInSubLocal.x, podInSubLocal.y);
                    if (realRadialXY.sqrMagnitude > 0.01f)
                    {
                        _radialUnitXY[i] = realRadialXY.normalized;
                    }

                    Vector3 subRadialAxis = new Vector3(_radialUnitXY[i].x, _radialUnitXY[i].y, 0f).normalized;
                    if (PodPivots[i].parent != null)
                    {
                        Vector3 worldRadial = transform.TransformDirection(subRadialAxis);
                        _podLocalPylonAxis[i] = PodPivots[i].parent.InverseTransformDirection(worldRadial).normalized;
                    }
                    else
                    {
                        _podLocalPylonAxis[i] = subRadialAxis;
                    }

                    // Mount cavitation plume onto the fixed rear nozzle anchor (or pod pivot) so it turns rigidly WITH the entire pod!
                    Transform fxAnchor = NozzleTransforms[i] != null ? NozzleTransforms[i] : PodPivots[i];
                    EnsureCavitationFX(i, fxAnchor);
                    boundCount++;
                }

                if (NozzleTransforms[i] != null)
                {
                    // Lock rear ring rigidly to its base rotation (USER-FIX-05: rear ring NEVER moves independently!)
                    _nozzleFixedLocalRot[i] = NozzleTransforms[i].localRotation;
                }
            }

            _pivotsBound = boundCount > 0;
        }

        private void EnsureCavitationFX(int index, Transform anchor)
        {
            if (_cavitationFX[index] != null || anchor == null) return;

            Transform existing = anchor.Find($"PumpJet_Cavitation_{index + 1}");
            if (existing != null)
            {
                ParticleSystem existingPs = existing.GetComponent<ParticleSystem>();
                if (existingPs != null)
                {
                    CalibrateHelicalCavitationFX(index, existingPs);
                    _cavitationFX[index] = existingPs;
                    return;
                }
            }

            GameObject fxGo = new GameObject($"PumpJet_Cavitation_{index + 1}");
            fxGo.transform.SetParent(anchor, false);
            // [B1-05 + A1-09] Offset strictly aft of metal shroud rear exit plane (-Z) so zero particles spawn inside cowling!
            fxGo.transform.localPosition = new Vector3(0f, 0f, -0.84f);
            fxGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

            ParticleSystem ps = fxGo.AddComponent<ParticleSystem>();
            CalibrateHelicalCavitationFX(index, ps);

            ParticleSystemRenderer psr = fxGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                psr.renderMode = ParticleSystemRenderMode.Stretch;
                psr.velocityScale = 0.085f;
                psr.lengthScale = 1.45f;
                if (_sharedCavitationMat == null)
                {
                    _sharedCavitationMat = AlfaSubController.CreateSafeParticleMaterial(
                        "Alfa_PumpJet_Cavitation_Mat", new Color(0.76f, 0.97f, 1.0f, 0.62f), true);
                }
                psr.sharedMaterial = _sharedCavitationMat;
            }

            _cavitationFX[index] = ps;
        }

        private void OnDisable()
        {
            AlfaSoundscapeHarvester.ReleaseSubmarinePropulsionAudio(transform);
        }

        private void OnDestroy()
        {
            if (_sharedCavitationMat != null)
            {
                Destroy(_sharedCavitationMat);
                _sharedCavitationMat = null;
            }
        }

        /// <summary>
        /// [B1-05 + A1-09] Calibrates helical tip-vortex cavitation emission strictly behind the metal duct exit plane:
        ///   - shape.radius = 0.20f (&lt;= 0.23f) + tight 1.6° cone strictly parallel to nozzle axis (0% radial duct piercing!)
        ///   - velocityOverLifetime.orbitalZ = ±18 rad/s alternating counter-rotation across adjacent pods!
        /// </summary>
        private static void CalibrateHelicalCavitationFX(int index, ParticleSystem ps)
        {
            if (ps == null) return;
            ps.transform.localPosition = new Vector3(0f, 0f, -0.84f);
            ps.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

            var main = ps.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.55f, 0.85f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(6.0f, 8.8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.17f);
            main.startColor = new Color(0.76f, 0.97f, 1.0f, 0.62f);
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 144;

            var emission = ps.emission;
            emission.rateOverTime = 0f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 1.6f;          // Strictly axial aft cone -> zero radial splay into metal shroud wall!
            shape.radius = 0.20f;        // <= 0.23f inner bore clearance!
            shape.radiusThickness = 0.34f; // Concentrates bubbles along the 7-blade rotor tip-vortex annulus!

            var velOverLife = ps.velocityOverLifetime;
            velOverLife.enabled = true;
            velOverLife.space = ParticleSystemSimulationSpace.Local;
            velOverLife.x = 0f;
            velOverLife.y = 0f;
            velOverLife.z = 0f;
            float spinSign = (index % 2 == 0) ? 1f : -1f;
            velOverLife.orbitalX = 0f;
            velOverLife.orbitalY = 0f;
            velOverLife.orbitalZ = spinSign * 18.0f;
            velOverLife.radial = -0.06f; // Slight vena-contracta inward convergence prevents any wall graze

            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.92f, 1f, 0.16f));
        }

        public int GetInstalledMhdModuleCount()
        {
            TechType mhdTt = AlfaCustomModulesCraftable.MhdOverdriveTechType;
            if (_upgradeConsole == null)
            {
                _upgradeConsole = GetComponent<UpgradeConsoleSystem>() ?? GetComponentInChildren<UpgradeConsoleSystem>(true);
            }
            if (_upgradeConsole == null) return 0;

            int Installed(TechType type) => type == TechType.None ? 0 : Mathf.Max(
                _upgradeConsole.UpgradeContainer?.GetCount(type) ?? 0, _upgradeConsole.HasModule(type) ? 1 : 0);
            int count = Installed(mhdTt);
            if (AlfaWorkshop.Modules.TryGetValue(21, out TechType workshopType) && workshopType != mhdTt)
                count += Installed(workshopType);
            return count;
        }

        /// <summary>
        /// [B2-07] Ignites a 2.8s 2.1x MHD Supercavitation forward/lateral dodge propulsion burst (costs 120 E, 12s cooldown).
        /// </summary>
        public bool TriggerSupercavitationBoost(bool bypassModuleCheck = false)
        {
            if (!bypassModuleCheck && GetInstalledMhdModuleCount() <= 0)
            {
                if (Time.unscaledTime - _lastBoostWarnTime > 1.5f)
                {
                    _lastBoostWarnTime = Time.unscaledTime;
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "MHD Supercavitation Overdrive Module required.",
                        "未安装 阿尔法-705 磁流体超空泡过载增压模块。", "Требуется модуль МГД-форсажа."));
                }
                return false;
            }

            if (_supercavCooldownTimer > 0.01f)
            {
                if (Time.unscaledTime - _lastBoostWarnTime > 1.0f)
                {
                    _lastBoostWarnTime = Time.unscaledTime;
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        $"MHD Supercavitation cooling down ({_supercavCooldownTimer:0.0}s)",
                        $"磁流体超空泡过载冷却中 ({_supercavCooldownTimer:0.0}秒)", $"МГД-форсаж остывает ({_supercavCooldownTimer:0.0} с)"));
                }
                return false;
            }

            if (_sub != null)
            {
                if (!_sub.HasPower || _sub.CurrentEnergy < SupercavitationBoostEnergyCost * 0.5f)
                {
                    _sub.PlayVoiceAlert(AlfaVoiceAlert.LowPower);
                    return false;
                }
                _sub.ConsumeEnergy(SupercavitationBoostEnergyCost);
                if (!_sub.EngineRunning)
                {
                    _sub.SetEngineRunning(true, playVoice: false);
                }
                _sub.EngineSpool = 1.0f;
                _sub.InjectTransientNoise(0.42f, 2.2f);
            }

            _supercavBoostTimer = SupercavitationBoostDuration;
            _supercavCooldownTimer = SupercavitationBoostCooldown;
            _crashBackLatched = false;
            IsCrashBackBraking = false;

            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            AlfaSubController.PlayFmodEventOneShot("event:/sub/cyclops/shield_on", transform.position, 0.75f);
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                "MHD SUPERCAVITATION OVERDRIVE — 2.1× THRUST (2.8s)",
                "磁流体超空泡过载激发 — 2.1× 突防/闪避冲刺 (2.8秒)", "МГД-ФОРСАЖ — ТЯГА ×2,1 НА 2,8 с"));
            return true;
        }

        private void Update()
        {
            if (!_pivotsBound) BindPumpJetPivots();

            ClampAngularVelocitySafe();

            float dt = Time.deltaTime;
            if (_supercavCooldownTimer > 0f)
            {
                _supercavCooldownTimer = Mathf.Max(0f, _supercavCooldownTimer - dt);
            }
            if (_supercavBoostTimer > 0f)
            {
                _supercavBoostTimer = Mathf.Max(0f, _supercavBoostTimer - dt);
                if (_sub != null && (!_sub.HasPower || !_sub.EngineRunning))
                {
                    _supercavBoostTimer = 0f;
                }
            }

            ReadPilotOrOverrideInputs(dt);
            SolveSixPodAzimuthAllocation(MoveInput, YawInput, PitchInput);
            UpdateFullPodAzimuthVisuals(dt);
            UpdateRotorsAndCavitation(dt);

            // [NEXT-07] Drive authentic submarine propulsion & hydrodynamic hull water-flow soundscape
            bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
            bool seatExiting = _sub != null && _sub.ARDomeController != null && _sub.ARDomeController.IsExitingPilotSeat;
            bool activelyPilotingOrCam = _overrideTimer > 0f || (!seatExiting && _sub != null && (_sub.IsPiloting || viewingExtCam));
            float liveSpeedMs = (_rb != null && !_rb.isKinematic) ? _rb.velocity.magnitude : 0f;
            AlfaSoundscapeHarvester.UpdateSubmarinePropulsionAudio(
                transform,
                _sub == null || _sub.EngineRunning,
                _sub == null || _sub.HasPower,
                _sub != null && _sub.SilentRunning,
                activelyPilotingOrCam,
                _sub != null ? _sub.SpeedMode : AlfaSpeedMode.AheadStandard,
                CurrentThrottleMagnitude,
                liveSpeedMs,
                IsSupercavitationBoostActive,
                dt);
        }

        private void LateUpdate()
        {
            ClampAngularVelocitySafe();
        }

        private void SetConstraints(RigidbodyConstraints constraints)
        {
            if (_rb.constraints != constraints) _rb.constraints = constraints;
        }

        private void FixedUpdate()
        {
            if (_rb == null) _rb = GetComponent<Rigidbody>();
            if (_rb == null) return;

            var reference = AlfaVanillaReuseLibrary.CachedCyclopsPrefab;
            if (reference && (reference != _calibratedCyclops || Time.fixedDeltaTime != _calibratedTimeStep))
                CalibrateCruise(reference);

            WorldForces wf = GetComponent<WorldForces>();
            if (wf != null && wf.enabled)
            {
                wf.underwaterGravity = 0f;
                wf.aboveWaterGravity = 0f;
                wf.handleGravity = false;
                wf.enabled = false;
            }

            bool seatExiting = _sub != null && _sub.ARDomeController != null && _sub.ARDomeController.IsExitingPilotSeat;
            bool activelyDriving = _overrideTimer > 0f ||
                                   (!seatExiting && _sub != null && (_sub.IsPiloting || (_sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera)));

            if (activelyDriving && _splashdownActive)
            {
                _splashdownActive = false;
                _splashdownCompleted = true;
            }

            // USER-FIX-98: If spawned airborne by Mobile Vehicle Bay (or loaded from a save where it was stuck in mid-air
            // above ocean surface), hold during active Constructor beam and then splash down smoothly into the sea!
            if (!activelyDriving)
            {
                float oceanY = GetSafeOceanLevel();
                bool playerInside = _sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside;
                if (!_splashdownActive && !_splashdownCompleted && !playerInside && transform.position.y > oceanY + 0.75f)
                {
                    BeginAerialSplashdown(oceanY);
                }

                if (_splashdownActive)
                {
                    StepAerialSplashdownFixedUpdate(oceanY);
                    return;
                }

                // [A2-03] Smooth hydrodynamic coast-to-stop if pilot stood up while the 60m hull still carried momentum;
                // once speed < 0.12 m/s, lock FreezeAll for 0.000mm parked cabin walking!
                if (!_rb.isKinematic && _rb.velocity.sqrMagnitude > CoastStopSpeedThreshold * CoastStopSpeedThreshold)
                {
                    if (_rb.useGravity) _rb.useGravity = false;
                    SetConstraints(RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ);
                    ApplyHydrodynamicCoastDamping(Mathf.Max(Time.fixedDeltaTime, 0.005f));
                    _rb.angularVelocity = Vector3.Lerp(_rb.angularVelocity, Vector3.zero, Mathf.Clamp01(Time.fixedDeltaTime * AngularHoverDamping));
                    TerrainGuard.Constrain(_rb, _rig, Time.fixedDeltaTime);
                    return;
                }

                // Lock parked submarine 100% motionless (0.000mm/0.000° drift) whenever nobody is piloting so crew
                // walking inside NEVER experiences post-piloting LateUpdate/Rigidbody micro-teleports ("PPT移动")!
                if (!_rb.isKinematic)
                {
                    _rb.velocity = Vector3.zero;
                    _rb.angularVelocity = Vector3.zero;
                }
                if (_rb.useGravity) _rb.useGravity = false;
                SetConstraints(RigidbodyConstraints.FreezeAll);
                if (Time.fixedTime >= _nextParkedContactCheck)
                {
                    _nextParkedContactCheck = Time.fixedTime + 0.2f;
                    TerrainGuard.RefreshParkedContacts(_rb, _rig);
                }
                return;
            }

            if (_rb.isKinematic)
            {
                _rb.isKinematic = false;
            }

            if (_rb.useGravity) _rb.useGravity = false;
            if (!_rb.centerOfMass.Equals(Vector3.zero)) _rb.centerOfMass = Vector3.zero;

            ApplySixDofPropulsionPhysics();
            ApplyStabilizationAndHoverDamping();
            ClampAngularVelocitySafe();
            TerrainGuard.Constrain(_rb, _rig, Time.fixedDeltaTime);
        }

        /// <summary>
        /// IT11-03b (FEAT-04) + [A2-03]: Suppresses any single-frame PhysX collision angular velocity impulse
        /// across FixedUpdate / Update / LateUpdate so zero-radius yaw turns remain a dignified 16 deg/s!
        /// </summary>
        private void ClampAngularVelocitySafe()
        {
            if (_rb == null || _rb.isKinematic) return;
            float maxYawDeg = IsFlightModeActive ? FlightMaxYawDegPerSec : MaxZeroRadiusYawDegPerSec;
            float maxAngRad = maxYawDeg * Mathf.Deg2Rad * 1.15f;
            if (_rb.angularVelocity.sqrMagnitude > maxAngRad * maxAngRad)
            {
                _rb.angularVelocity = _rb.angularVelocity.normalized * maxAngRad;
            }

            float trimErrDeg = GetPitchTrimEulerErrorDeg();
            bool pitchActive = IsFlightModeActive || Mathf.Abs(PitchInput) >= 0.01f || Mathf.Abs(trimErrDeg) > 0.08f;
            Vector3 localAng = transform.InverseTransformDirection(_rb.angularVelocity);
            bool modified = false;
            if (!pitchActive && Mathf.Abs(localAng.x) > 0.001f)
            {
                localAng.x = 0f;
                modified = true;
            }
            if (Mathf.Abs(localAng.z) > 0.001f)
            {
                localAng.z = 0f;
                modified = true;
            }
            if (modified)
            {
                _rb.angularVelocity = transform.TransformDirection(localAng);
            }
        }

        private float GetPitchTrimEulerErrorDeg()
        {
            float desiredPitchDeg = IsFlightModeActive ? FlightPitchDeg : PitchTrimDeg;
            float targetEulerX = -desiredPitchDeg;
            float curEulerX = Mathf.DeltaAngle(0f, transform.eulerAngles.x);
            return Mathf.DeltaAngle(curEulerX, targetEulerX);
        }

        public void SetFlightMode(bool enabled, bool notify = true)
        {
            if (IsFlightModeActive == enabled) return;
            IsFlightModeActive = enabled;

            if (enabled)
            {
                CruiseHoldActive = false;
                _flightTargetYawDeg = transform.eulerAngles.y;
                FlightPitchDeg = Mathf.Clamp(-Mathf.DeltaAngle(0f, transform.eulerAngles.x), -MaxFlightPitchDeg, MaxFlightPitchDeg);
                _flightTargetAnglesSynced = true;
                FlightLookLeadDeg = Vector2.zero;
                if (notify)
                {
                    AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "FLIGHT MODE: ON (Seamoth Controls — Mouse Pitch/Yaw • W/S Fly • A/D & Q/E Strafe • Space/C Heave)",
                        "飞行模式：已开启（海蛾号同款操控 — 鼠标自由俯仰/转向 • W/S指向潜航 • A/D与Q/E横移 • 空格/C潜浮）", "Свободное маневрирование: мышь — курс и дифферент, W/S — ход, A/D или Q/E — вбок, пробел/C — вверх/вниз."));
                }
            }
            else
            {
                _flightTargetAnglesSynced = false;
                FlightPitchDeg = 0f;
                FlightLookLeadDeg = Vector2.zero;
                PitchTrimDeg = 0f;
                YawInput = 0f;
                PitchInput = 0f;
                if (notify)
                {
                    AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "FLIGHT MODE: OFF (Standard Submarine Helm — Level Keel Restored)",
                        "飞行模式：已关闭（恢复常规大型潜艇定深稳平操控）", "Режим свободного маневрирования выключен. Лодка выровнена."));
                }
            }
        }

        public void ToggleFlightMode(bool notify = true) => SetFlightMode(!IsFlightModeActive, notify);

        private float GetGearMaxForwardSpeed()
        {
            if (_sub == null) return AheadStandardMaxSpeed;
            if (!_sub.EngineRunning || !_sub.HasPower) return 0f;
            float spool = Mathf.Clamp01(_sub.EngineSpool);
            switch (_sub.SpeedMode)
            {
                case AlfaSpeedMode.AheadSlow: return AheadSlowMaxSpeed * spool;
                case AlfaSpeedMode.AheadStandard: return AheadStandardMaxSpeed * spool;
                case AlfaSpeedMode.AheadFlank: return AheadFlankMaxSpeed * spool;
                default: return AheadStandardMaxSpeed * spool;
            }
        }

        private void ApplyHydrodynamicCoastDamping(float dtFixed)
        {
            if (_rb == null || _rb.isKinematic) return;
            Vector3 vel = _rb.velocity;
            float speed = vel.magnitude;
            if (speed <= CoastStopSpeedThreshold)
            {
                _rb.velocity = Vector3.zero;
                return;
            }

            // Smooth hydrodynamic drag + gentle viscous finish -> ~1.2..1.5s graceful coast-to-stop (zero 110G slam!)
            float postViscousSpeed = Mathf.Max(0f, speed - (speed * LinearHoverDamping + 0.65f) * dtFixed);
            if (postViscousSpeed <= CoastStopSpeedThreshold)
            {
                _rb.velocity = Vector3.zero;
            }
            else
            {
                _rb.velocity = vel * (postViscousSpeed / speed);
            }
        }

        private void ReadPilotOrOverrideInputs(float dt)
        {
            if (_overrideTimer > 0f)
            {
                _overrideTimer -= dt;
                MoveInput = _overrideMoveInput;
                YawInput = _overrideYawInput;
                PitchInput = _overridePitchInput;
                ManualOverrideActive = true;
                if (_overrideTimer <= 0f)
                {
                    ManualOverrideActive = false;
                    _overrideMoveInput = Vector3.zero;
                    _overrideYawInput = 0f;
                    _overridePitchInput = 0f;
                }
                return;
            }

            ManualOverrideActive = false;
            bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
            bool seatExiting = _sub != null && _sub.ARDomeController != null && _sub.ARDomeController.IsExitingPilotSeat;
            bool canDrive = !seatExiting && _sub != null && (_sub.IsPiloting || viewingExtCam);
            if (!canDrive)
            {
                if (CruiseHoldActive) CruiseHoldActive = false;
                if (IsFlightModeActive)
                {
                    IsFlightModeActive = false;
                    _flightTargetAnglesSynced = false;
                    FlightPitchDeg = 0f;
                    PitchTrimDeg = 0f;
                }
                FlightLookLeadDeg = Vector2.zero;
                _supercavBoostTimer = 0f;
                _crashBackLatched = false;
                IsCrashBackBraking = false;
                MoveInput = Vector3.zero;
                YawInput = 0f;
                PitchInput = 0f;
                return;
            }

            // [NEXT-47] CRITICAL FIX: Subnautica binds [X] to GameInput.Button.AutoMove by default!
            // Pressing [X] for Silent Running toggled GameInput.AutoMove = true, forcing GameInput.GetMoveDirection().z = +1.0f
            // and causing sudden unintended forward acceleration! Always clear AutoMove while piloting and read raw non-AutoMove axes.
            try
            {
                if (GameInput.AutoMove)
                {
                    GameInput.AutoMove = false;
                }
            }
            catch { }

            bool textFocused = AlfaSubController.IsAnyTextInputFocused();
            if (textFocused)
            {
                MoveInput = Vector3.zero;
                YawInput = 0f;
                PitchInput = 0f;
                FlightLookLeadDeg = Vector2.Lerp(FlightLookLeadDeg, Vector2.zero, Mathf.Clamp01(dt * 10f));
                return;
            }

            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

            // [NEXT-42] [F] toggles Seamoth-style 3D Flight Mode while seated in AR Dome cockpit
            if (!altHeld && !viewingExtCam && _sub.IsPiloting && Input.GetKeyDown(KeyCode.F))
            {
                ToggleFlightMode(notify: true);
            }

            // [B2-07] [LeftShift] ignites 2.8s 2.1x MHD Supercavitation forward/lateral dodge burst when module is installed
            if (!altHeld && Input.GetKeyDown(KeyCode.LeftShift) && HasMhdOverdriveInstalled)
            {
                TriggerSupercavitationBoost();
            }

            // [B2-05] [Z] toggles Depth & Cruise Hold while piloting (exits Flight Mode if engaged)
            if (!altHeld && Input.GetKeyDown(KeyCode.Z))
            {
                if (IsFlightModeActive)
                {
                    SetFlightMode(false, notify: false);
                }
                CruiseHoldActive = !CruiseHoldActive;
                if (CruiseHoldActive)
                {
                    HoldTargetDepthY = transform.position.y;
                    if (_sub != null && _sub.HasPower && !_sub.EngineRunning)
                    {
                        _sub.SetEngineRunning(true, playVoice: true);
                    }
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        $"Depth & Cruise Hold ENGAGED (Depth {Mathf.Max(0f, -HoldTargetDepthY):F0}m, Trim {PitchTrimDeg:+0;-0;0}°)",
                        $"定深巡航保持 已开启（水深 {Mathf.Max(0f, -HoldTargetDepthY):F0}m，俯仰配平 {PitchTrimDeg:+0;-0;0}°）", $"Удержание глубины и хода включено. Глубина: {Mathf.Max(0f, -HoldTargetDepthY):F0} м, дифферент: {PitchTrimDeg:+0;-0;0}°."));
                }
                else
                {
                    ErrorMessage.AddMessage(AlfaLoc.Pick("Depth & Cruise Hold DISENGAGED", "定深巡航保持 已解除", "Удержание глубины и хода отключено"));
                }
            }

            // Read raw non-AutoMove GameInput axes (for gamepad / custom rebinds) + direct KeyCode fallbacks (IME-immune)
            Vector2 rawPlanarMove = Vector2.zero;
            float rawHeave = 0f;
            try
            {
                rawPlanarMove = GameInput.GetVector2(GameInput.Button.Move);
                if (GameInput.GetButtonHeld(GameInput.Button.MoveForward)) rawPlanarMove.y = 1f;
                else if (GameInput.GetButtonHeld(GameInput.Button.MoveBackward)) rawPlanarMove.y = -1f;

                if (GameInput.GetButtonHeld(GameInput.Button.MoveRight)) rawPlanarMove.x = 1f;
                else if (GameInput.GetButtonHeld(GameInput.Button.MoveLeft)) rawPlanarMove.x = -1f;

                if (GameInput.GetButtonHeld(GameInput.Button.MoveUp)) rawHeave += 1f;
                if (GameInput.GetButtonHeld(GameInput.Button.MoveDown)) rawHeave -= 1f;
            }
            catch { }

            float surge = altHeld ? 0f : Mathf.Clamp(rawPlanarMove.y, -1f, 1f);
            float strafe = 0f;
            float heave = Mathf.Clamp(rawHeave, -1f, 1f);
            float yaw = 0f;
            float pitch = 0f;

            bool wKey = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow);
            bool sKey = Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow);
            bool aKey = Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow);
            bool dKey = Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow);

            // [B2-05] [LeftAlt] + W/S adjusts Pitch Trim in [-20°, +20°] (+Bow Up / -Bow Down for Lost River slopes!);
            // [LeftAlt] + X or [LeftAlt] + W+S resets Pitch Trim cleanly to 0°!
            if (altHeld && !IsFlightModeActive)
            {
                if ((wKey && sKey) || Input.GetKeyDown(KeyCode.X) || Input.GetKeyDown(KeyCode.Backspace))
                {
                    PitchTrimDeg = 0f;
                    _lastPitchTrimNotifyDeg = 0f;
                    _lastPitchTrimNotifyTime = Time.unscaledTime;
                    ErrorMessage.AddMessage(AlfaLoc.Pick("Pitch Trim Reset: 0° (Level Keel)", "俯仰配平已归零：0°（水平龙骨）", "Дифферент сброшен: 0° (ровный киль)"));
                }
                else if (wKey || sKey)
                {
                    float deltaTrim = (wKey ? 1f : -1f) * PitchTrimRateDegPerSec * dt;
                    PitchTrimDeg = Mathf.Clamp(PitchTrimDeg + deltaTrim, -MaxPitchTrimDeg, MaxPitchTrimDeg);
                    if (Mathf.Abs(PitchTrimDeg - _lastPitchTrimNotifyDeg) >= 2.5f && Time.unscaledTime - _lastPitchTrimNotifyTime >= 0.35f)
                    {
                        _lastPitchTrimNotifyDeg = PitchTrimDeg;
                        _lastPitchTrimNotifyTime = Time.unscaledTime;
                        string attitude = PitchTrimDeg > 0.4f
                            ? AlfaLoc.Pick("Bow Up", "昂首", "Нос вверх")
                            : (PitchTrimDeg < -0.4f ? AlfaLoc.Pick("Bow Down", "俯冲", "Нос вниз") : AlfaLoc.Pick("Level", "水平", "Ровный киль"));
                        ErrorMessage.AddMessage(AlfaLoc.Pick(
                            $"Pitch Trim: {PitchTrimDeg:+0.0;-0.0;0.0}° ({attitude})",
                            $"俯仰配平：{PitchTrimDeg:+0.0;-0.0;0.0}°（{attitude}）", $"Дифферент: {PitchTrimDeg:+0.0;-0.0;0.0}° ({attitude})"));
                    }
                }
            }
            else
            {
                if (wKey) surge = 1f;
                else if (sKey) surge = -1f;
            }

            if (CruiseHoldActive && !IsFlightModeActive)
            {
                if (!altHeld && surge < -0.1f)
                {
                    CruiseHoldActive = false;
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "Depth & Cruise Hold DISENGAGED (Manual Brake)",
                        "定深巡航保持 已解除（手动制动）", "Удержание глубины и хода отключено торможением"));
                }
                else if (_sub == null || !_sub.HasPower || !_sub.EngineRunning)
                {
                    CruiseHoldActive = false;
                }
                else
                {
                    surge = 1f;
                }
            }

            if (Input.GetKey(KeyCode.Space)) heave = 1f;
            else if (Input.GetKey(KeyCode.LeftControl) || (!viewingExtCam && Input.GetKey(KeyCode.C))) heave = -1f;

            if (IsFlightModeActive && !viewingExtCam)
            {
                // [NEXT-42] Seamoth Flight Mode:
                //   - A / D (plus Q / E) strafe Left / Right (identical to Seamoth!)
                //   - Mouse LookDelta freely steers Submarine Yaw & Pitch ("指哪往哪潜航")
                strafe = Mathf.Clamp(rawPlanarMove.x, -1f, 1f);
                if (dKey) strafe = 1f;
                else if (aKey) strafe = -1f;

                if (Input.GetKey(KeyCode.Q)) strafe -= 1f;
                if (Input.GetKey(KeyCode.E)) strafe += 1f;
                strafe = Mathf.Clamp(strafe, -1f, 1f);

                if (!_flightTargetAnglesSynced)
                {
                    _flightTargetYawDeg = transform.eulerAngles.y;
                    FlightPitchDeg = Mathf.Clamp(-Mathf.DeltaAngle(0f, transform.eulerAngles.x), -MaxFlightPitchDeg, MaxFlightPitchDeg);
                    _flightTargetAnglesSynced = true;
                }

                bool pdaOpen = Player.main != null && Player.main.GetPDA() != null && Player.main.GetPDA().isOpen;
                Vector2 lookDelta = Vector2.zero;
                if (!pdaOpen)
                {
                    try { lookDelta = GameInput.GetLookDelta(); } catch { }
                    if (lookDelta.sqrMagnitude < 1e-6f)
                    {
                        try
                        {
                            lookDelta = new Vector2(Input.GetAxisRaw("Mouse X") * 1.6f, Input.GetAxisRaw("Mouse Y") * 1.6f);
                        }
                        catch { }
                    }
                }

                if (lookDelta.sqrMagnitude > 1e-5f)
                {
                    _flightTargetYawDeg = Mathf.Repeat(_flightTargetYawDeg + lookDelta.x * FlightMouseSensitivity, 360f);
                    FlightPitchDeg = Mathf.Clamp(FlightPitchDeg + lookDelta.y * FlightMouseSensitivity, -MaxFlightPitchDeg, MaxFlightPitchDeg);
                }

                FlightLookLeadDeg = Vector2.Lerp(
                    FlightLookLeadDeg,
                    new Vector2(Mathf.Clamp(lookDelta.x * 1.4f, -7.5f, 7.5f), Mathf.Clamp(lookDelta.y * 1.2f, -6.0f, 6.0f)),
                    Mathf.Clamp01(dt * 12f));

                float yawErr = Mathf.DeltaAngle(transform.eulerAngles.y, _flightTargetYawDeg);
                float curPitchDeg = -Mathf.DeltaAngle(0f, transform.eulerAngles.x);
                float pitchErr = FlightPitchDeg - curPitchDeg;

                yaw = Mathf.Clamp(yawErr / 10.0f, -1f, 1f);
                pitch = Mathf.Clamp(-pitchErr / 10.0f, -1f, 1f); // Note: +localAng.x pitches nose DOWN (+EulerX), so bow-up (+pitchErr) -> negative PitchInput!
                if (Mathf.Abs(yawErr) < 0.08f) yaw = 0f;
                if (Mathf.Abs(pitchErr) < 0.08f) pitch = 0f;
            }
            else
            {
                FlightLookLeadDeg = Vector2.Lerp(FlightLookLeadDeg, Vector2.zero, Mathf.Clamp01(dt * 10f));

                yaw = Mathf.Clamp(rawPlanarMove.x, -1f, 1f);
                if (dKey) yaw = 1f;
                else if (aKey) yaw = -1f;

                // [NEXT-41] [Q] / [E] smooth left / right lateral strafe while piloting!
                if (_sub.IsPiloting && !viewingExtCam)
                {
                    if (Input.GetKey(KeyCode.Q)) strafe -= 1f;
                    if (Input.GetKey(KeyCode.E)) strafe += 1f;
                }
            }

            // [B2-07] Sustain forward burst during active MHD Supercavitation Overdrive unless braking or dodging purely laterally
            if (_supercavBoostTimer > 0f)
            {
                if (surge < -0.1f)
                {
                    _supercavBoostTimer = 0f;
                }
                else if (Mathf.Abs(surge) < 0.05f && Mathf.Abs(strafe) < 0.1f)
                {
                    surge = 1f;
                }
            }

            // Auto-engage engine if the seated Captain commands thrust while main power is available
            bool anyCommand = Mathf.Abs(surge) > 0.05f || Mathf.Abs(heave) > 0.05f || Mathf.Abs(yaw) > 0.05f || Mathf.Abs(strafe) > 0.05f ||
                              (IsFlightModeActive && Mathf.Abs(pitch) > 0.05f);
            if (anyCommand && _sub != null && _sub.HasPower)
            {
                if (!_sub.EngineRunning)
                {
                    _sub.SetEngineRunning(true, playVoice: true);
                }
                if (_sub.EngineSpool < 0.45f)
                {
                    _sub.EngineSpool = 0.45f;
                }
            }

            MoveInput = new Vector3(Mathf.Clamp(strafe, -1f, 1f), Mathf.Clamp(heave, -1f, 1f), Mathf.Clamp(surge, -1f, 1f));
            YawInput = Mathf.Clamp(yaw, -1f, 1f);
            PitchInput = Mathf.Clamp(pitch, -1f, 1f);
        }

        /// <summary>
        /// USER-FIX-05: 360° Full-Pod Azimuth-Rudder Thrust Allocation Matrix.
        /// Computes exact continuous [-180°, +180°] azimuth rotation around each pod's radial pylon axis
        /// (0° = full ahead, ±90° = pure rudder/lateral/heave azimuth thrust, 180° = full reverse).
        /// </summary>
        private void SolveSixPodAzimuthAllocation(Vector3 move, float yaw, float pitch)
        {
            float speedScale = _sub != null ? _sub.GetSpeedMultiplier() : 1f;
            bool powered = speedScale > 0.001f;
            float boostMult = IsSupercavitationBoostActive ? SupercavitationBoostMultiplier : 1.0f;

            IsZeroRadiusTurning = powered && Mathf.Abs(move.z) < 0.1f && (Mathf.Abs(yaw) > 0.05f || Mathf.Abs(pitch) > 0.05f);
            CurrentThrottleMagnitude = powered
                ? Mathf.Clamp01(Mathf.Max(move.magnitude, Mathf.Max(Mathf.Abs(yaw), Mathf.Abs(pitch))) * (IsSupercavitationBoostActive ? 1.15f : 1.0f))
                : 0f;

            float maxAzSeen = 0f;
            float rpmSum = 0f;

            // Desired stern tangential forces from yaw/sway and pitch/heave
            float sternForceX = -yaw * 0.95f + move.x * 0.85f;
            float sternForceY = move.y * 0.95f - pitch * 0.80f;

            for (int i = 0; i < PumpJetCount; i++)
            {
                if (!powered)
                {
                    JetThrustNormalized[i] = 0f;
                    JetTargetPodAzimuthDeg[i] = 0f;
                    JetRotorRpm[i] = 0f;
                    continue;
                }

                if (IsCrashBackBraking)
                {
                    // [B2-05] Crash-Back full 180° reverse water-curtain azimuth across all 6 pump-jet pods!
                    JetTargetPodAzimuthDeg[i] = 180f;
                    JetThrustNormalized[i] = 1.0f;
                    maxAzSeen = 180f;
                    JetRotorRpm[i] = MaxRotorRpm * 1.12f;
                    rpmSum += JetRotorRpm[i];
                    continue;
                }

                Vector2 radial = _radialUnitXY[i]; // (+X=Stbd, +Y=Up)

                // Axial (+Z) component: forward/reverse surge + differential yaw/pitch couple
                float fz = move.z - radial.x * yaw * 0.95f - radial.y * pitch * 0.80f;

                // Tangential component perpendicular to radial pylon: t = radial x (0,0,1) = (radial.y, -radial.x)
                float ft = sternForceX * radial.y + sternForceY * (-radial.x);

                float vecMag = Mathf.Sqrt(fz * fz + ft * ft);
                if (vecMag > 0.04f)
                {
                    // Full continuous 360° (-180°..+180°) rudder/azimuth angle around radial pylon!
                    // GI1-03B: Enforce clean 38°..142° pod-to-pod anti-interference deadband so ALL 6 adjacent 60° pods
                    // keep >=0.50m physical clearance & plumes NEVER pierce neighbor pods/tailcone, while keeping 180° reverse!
                    float rawAz = Mathf.Atan2(ft, fz) * Mathf.Rad2Deg;
                    float absRaw = Mathf.Abs(rawAz);
                    if (absRaw > 38f && absRaw < 142f)
                    {
                        float sign = rawAz >= 0f ? 1f : -1f;
                        rawAz = (absRaw <= 90f) ? (sign * 38f) : (sign * 142f);
                    }
                    JetTargetPodAzimuthDeg[i] = rawAz;
                    JetThrustNormalized[i] = Mathf.Clamp(vecMag * speedScale * (IsSupercavitationBoostActive ? 1.25f : 1.0f), 0f, 1.35f);
                }
                else
                {
                    // Return cleanly to streamlined 0° when idle
                    JetTargetPodAzimuthDeg[i] = 0f;
                    JetThrustNormalized[i] = 0f;
                }

                float absAz = Mathf.Abs(JetTargetPodAzimuthDeg[i]);
                if (absAz > maxAzSeen) maxAzSeen = absAz;

                float spinMag = Mathf.Max(0.18f * speedScale, JetThrustNormalized[i]);
                JetRotorRpm[i] = Mathf.Clamp(spinMag, 0f, boostMult > 1.01f ? 1.35f : 1.0f) * MaxRotorRpm;
                rpmSum += JetRotorRpm[i];
            }

            CurrentMaxPodAzimuthDeg = maxAzSeen;
            CurrentAverageRotorRpm = rpmSum / PumpJetCount;
        }

        private void ApplySixDofPropulsionPhysics()
        {
            float speedScale = _sub != null ? _sub.GetSpeedMultiplier() : 1f;
            float dtFixed = Mathf.Max(Time.fixedDeltaTime, 0.005f);
            if (speedScale <= 0.001f)
            {
                ApplyHydrodynamicCoastDamping(dtFixed);
                return;
            }

            float trimErrDeg = GetPitchTrimEulerErrorDeg();
            bool pitchCommanded = Mathf.Abs(PitchInput) >= 0.01f;
            bool pitchTrimSlewing = pitchCommanded || Mathf.Abs(trimErrDeg) > 0.08f;
            // [NEXT-42 P0-1 FIX]: NEVER use world-axis FreezeRotationZ during Flight Mode or non-zero Pitch, because at
            // Yaw = 90° (East) / 270° (West) world Z coincides with hull pitch axis (transform.right) and locks pitch dead!
            bool free3DRotation = IsFlightModeActive || pitchTrimSlewing || Mathf.Abs(PitchTrimDeg) > 0.05f;

            bool depthHoldCorrectionNeeded = CruiseHoldActive &&
                                             Mathf.Abs(MoveInput.y) < 0.05f &&
                                             Mathf.Abs(PitchTrimDeg) <= 0.5f &&
                                             Mathf.Abs(HoldTargetDepthY - transform.position.y) > 0.03f;
            bool linearCommanded = MoveInput.sqrMagnitude >= 0.01f || depthHoldCorrectionNeeded;

            // [A2-03] When linear keys are released while speed > 0.12 m/s, glide smoothly via LinearHoverDamping (~1.2..1.5s)
            // instead of locking FreezePosition at 110G; lock FreezePosition ONLY once speed <= 0.12 m/s!
            if (!linearCommanded)
            {
                _crashBackLatched = false;
                IsCrashBackBraking = false;
                if (_rb.velocity.sqrMagnitude > CoastStopSpeedThreshold * CoastStopSpeedThreshold)
                {
                    SetConstraints(free3DRotation
                        ? RigidbodyConstraints.None
                        : (RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ));
                    ApplyHydrodynamicCoastDamping(dtFixed);
                }
                else
                {
                    SetConstraints(free3DRotation
                        ? RigidbodyConstraints.FreezePosition
                        : (RigidbodyConstraints.FreezePosition | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ));
                    _rb.velocity = Vector3.zero;
                }
            }
            else
            {
                SetConstraints(free3DRotation
                    ? RigidbodyConstraints.None
                    : (RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ));

                float boostMult = IsSupercavitationBoostActive ? SupercavitationBoostMultiplier : 1.0f;
                float gearMaxFwd = GetGearMaxForwardSpeed() * boostMult;
                if (_overrideTimer > 0f && _sub == null) gearMaxFwd = AheadStandardMaxSpeed * boostMult;
                float gearMaxRev = Mathf.Min(MaxReverseSpeed, Mathf.Max(4.5f, GetGearMaxForwardSpeed() * 0.85f));
                float rbDrag = Mathf.Max(0.1f, _rb.drag);
                float dragCompFactor = rbDrag / Mathf.Max(0.5f, 1f - rbDrag * dtFixed);

                Vector3 localVel = transform.InverseTransformDirection(_rb.velocity);

                // [B2-05] Crash-Back Emergency Reverse Braking: when forward speed > 5.0 m/s and [S] is pressed,
                // engage 18.5 m/s² reverse water-curtain braking cleanly down to stop!
                if (MoveInput.z < -0.1f && localVel.z > 5.0f && !_crashBackLatched)
                {
                    _crashBackLatched = true;
                    if (Time.unscaledTime - _lastCrashBackNotifyTime > 2.0f)
                    {
                        _lastCrashBackNotifyTime = Time.unscaledTime;
                        _sub?.InjectTransientNoise(0.32f, 1.4f);
                        AlfaSubController.PlayFmodEventOneShot("event:/sub/cyclops/splash", transform.position - transform.forward * 26f, 0.65f);
                        try
                        {
                            MainCameraControl.main?.ShakeCamera(0.045f, 0.32f, MainCameraControl.ShakeMode.Linear, 1.0f);
                        }
                        catch { }
                        ErrorMessage.AddMessage(AlfaLoc.Pick(
                            "CRASH-BACK BRAKING — 18.5 m/s² WATER CURTAIN",
                            "紧急全速倒车反推水幕制动 — 18.5 m/s²", "АВАРИЙНОЕ ТОРМОЖЕНИЕ РЕВЕРСОМ — 18,5 м/с²"));
                    }
                }
                else if (MoveInput.z >= -0.05f || localVel.z <= 0.20f)
                {
                    _crashBackLatched = false;
                }

                IsCrashBackBraking = _crashBackLatched && MoveInput.z < -0.1f && localVel.z > 0.20f;

                // Counter-brake opposing surge axis or damp uncommanded surge/heave/sway smoothly
                if (Mathf.Abs(MoveInput.z) < 0.05f)
                {
                    localVel.z = Mathf.MoveTowards(localVel.z, 0f, LinearHoverDamping * Mathf.Abs(localVel.z) * dtFixed + 0.85f * dtFixed);
                }
                else if (IsCrashBackBraking)
                {
                    localVel.z = Mathf.MoveTowards(localVel.z, 0f, CrashBackBrakingDecel * dtFixed);
                }
                else if (MoveInput.z * localVel.z < -0.15f)
                {
                    localVel.z = Mathf.MoveTowards(localVel.z, 0f, 12.0f * dtFixed);
                }

                if (Mathf.Abs(MoveInput.y) < 0.05f && !depthHoldCorrectionNeeded)
                {
                    localVel.y = Mathf.MoveTowards(localVel.y, 0f, 7.5f * dtFixed);
                }
                else if (MoveInput.y * localVel.y < -0.15f)
                {
                    localVel.y = Mathf.MoveTowards(localVel.y, 0f, 11.0f * dtFixed);
                }

                if (Mathf.Abs(MoveInput.x) < 0.05f)
                {
                    localVel.x = Mathf.MoveTowards(localVel.x, 0f, 7.5f * dtFixed);
                }
                else if (MoveInput.x * localVel.x < -0.15f)
                {
                    localVel.x = Mathf.MoveTowards(localVel.x, 0f, 10.0f * boostMult * dtFixed);
                }

                // Smooth terminal speed clamping on forward gear, reverse ceiling, and lateral Q/E & A/D strafe
                float gearMaxStrafe = Mathf.Min(MaxStrafeSpeed, Mathf.Max(4.5f, gearMaxFwd * 0.78f)) * boostMult;
                if (localVel.z > gearMaxFwd)
                {
                    localVel.z = Mathf.MoveTowards(localVel.z, gearMaxFwd, 9.0f * dtFixed);
                }
                else if (localVel.z < -gearMaxRev)
                {
                    localVel.z = Mathf.MoveTowards(localVel.z, -gearMaxRev, 11.0f * dtFixed);
                }
                if (Mathf.Abs(localVel.x) > gearMaxStrafe)
                {
                    localVel.x = Mathf.MoveTowards(localVel.x, Mathf.Sign(localVel.x) * gearMaxStrafe, 10.0f * dtFixed);
                }
                _rb.velocity = transform.TransformDirection(localVel);

                float surgeAccel = 0f;
                if (MoveInput.z > 0.01f)
                {
                    float targetVelZ = MoveInput.z * gearMaxFwd;
                    float maxFwdAcc = MaxForwardAccel * boostMult;
                    float boost = Mathf.Clamp((targetVelZ - localVel.z) * 1.45f * boostMult, -maxFwdAcc, maxFwdAcc);
                    surgeAccel = targetVelZ * dragCompFactor + boost * (IsSupercavitationBoostActive ? 0.72f : 0.45f);
                }
                else if (MoveInput.z < -0.01f && !IsCrashBackBraking)
                {
                    float targetVelZ = MoveInput.z * gearMaxRev;
                    float boost = Mathf.Clamp((targetVelZ - localVel.z) * 1.45f, -MaxReverseAccel, MaxReverseAccel);
                    surgeAccel = targetVelZ * dragCompFactor + boost * 0.45f;
                }

                float heaveAccel = MoveInput.y * MaxVerticalAccel * Mathf.Clamp(speedScale, 0.55f, 1.15f);
                float swayAccel = 0f;
                if (Mathf.Abs(MoveInput.x) > 0.01f)
                {
                    float targetVelX = MoveInput.x * gearMaxStrafe;
                    float maxSwayAcc = MaxStrafeAccel * boostMult;
                    float swayBoost = Mathf.Clamp((targetVelX - localVel.x) * 1.55f * boostMult, -maxSwayAcc, maxSwayAcc);
                    swayAccel = targetVelX * dragCompFactor + swayBoost * 0.55f;
                }

                if (CruiseHoldActive)
                {
                    if (Mathf.Abs(MoveInput.y) > 0.05f || Mathf.Abs(PitchTrimDeg) > 0.5f)
                    {
                        HoldTargetDepthY = transform.position.y;
                    }
                    else
                    {
                        float depthErr = HoldTargetDepthY - transform.position.y;
                        float worldHoldAccelY = Mathf.Clamp(depthErr * 3.5f - _rb.velocity.y * 2.6f, -5.5f, 5.5f);
                        _rb.velocity += Vector3.up * (worldHoldAccelY * dtFixed);
                    }
                }

                Vector3 localAccel = new Vector3(swayAccel, heaveAccel, surgeAccel);
                if (localAccel.sqrMagnitude > 0.0001f)
                {
                    _rb.velocity += transform.TransformDirection(localAccel) * dtFixed;
                }

                // Final safety clamp on reverse terminal velocity (<= 7.5 m/s)
                Vector3 postVel = transform.InverseTransformDirection(_rb.velocity);
                if (postVel.z < -MaxReverseSpeed)
                {
                    postVel.z = -MaxReverseSpeed;
                    _rb.velocity = transform.TransformDirection(postVel);
                }
            }

            // Inertia-independent ZERO-RADIUS yaw & Pitch Trim / Seamoth Flight Mode 3D angular servo
            Vector3 localAngVel = transform.InverseTransformDirection(_rb.angularVelocity);
            float yawFactor = Mathf.Clamp(speedScale, 0.85f, 1.0f);
            float activeMaxYawDeg = IsFlightModeActive ? FlightMaxYawDegPerSec : MaxZeroRadiusYawDegPerSec;
            float activeMaxPitchDeg = IsFlightModeActive ? FlightMaxPitchDegPerSec : MaxZeroRadiusPitchDegPerSec;
            float servoGain = IsFlightModeActive ? (YawResponseGain * 1.35f) : YawResponseGain;

            float yawAngularAccel = 0f;
            if (Mathf.Abs(YawInput) > 0.01f)
            {
                float targetYawRad = YawInput * activeMaxYawDeg * Mathf.Deg2Rad;
                float angularDrag = _rb.angularDrag;
                yawAngularAccel = (targetYawRad - localAngVel.y) * servoGain
                    + targetYawRad * angularDrag / Mathf.Max(0.01f, 1f - angularDrag * dtFixed);
            }

            float pitchAngularAccel = 0f;
            if (IsFlightModeActive)
            {
                if (Mathf.Abs(trimErrDeg) > 0.06f)
                {
                    float targetPitchRad = Mathf.Clamp(trimErrDeg * 4.2f, -activeMaxPitchDeg, activeMaxPitchDeg) * Mathf.Deg2Rad * yawFactor;
                    pitchAngularAccel = (targetPitchRad - localAngVel.x) * servoGain;
                }
                else
                {
                    Vector3 eul = transform.eulerAngles;
                    float targetX = -FlightPitchDeg;
                    if (Mathf.Abs(Mathf.DeltaAngle(eul.x, targetX)) > 0.005f || Mathf.Abs(Mathf.DeltaAngle(eul.z, 0f)) > 0.005f)
                    {
                        _rb.MoveRotation(Quaternion.Euler(targetX, eul.y, 0f));
                    }
                }
            }
            else if (pitchCommanded)
            {
                float targetPitchRad = PitchInput * activeMaxPitchDeg * Mathf.Deg2Rad * yawFactor;
                pitchAngularAccel = (targetPitchRad - localAngVel.x) * servoGain;
                PitchTrimDeg = Mathf.Clamp(-Mathf.DeltaAngle(0f, transform.eulerAngles.x), -MaxPitchTrimDeg, MaxPitchTrimDeg);
            }
            else if (Mathf.Abs(trimErrDeg) > 0.08f)
            {
                float targetPitchRad = Mathf.Clamp(trimErrDeg * 3.0f, -activeMaxPitchDeg, activeMaxPitchDeg) * Mathf.Deg2Rad;
                pitchAngularAccel = (targetPitchRad - localAngVel.x) * servoGain;
            }
            else
            {
                // Snap cleanly onto target pitch trim & 0° roll once within 0.08°
                Vector3 eul = transform.eulerAngles;
                float targetX = -PitchTrimDeg;
                if (Mathf.Abs(Mathf.DeltaAngle(eul.x, targetX)) > 0.005f || Mathf.Abs(Mathf.DeltaAngle(eul.z, 0f)) > 0.005f)
                {
                    _rb.MoveRotation(Quaternion.Euler(targetX, eul.y, 0f));
                }
            }

            float rollErrDeg = Mathf.DeltaAngle(transform.eulerAngles.z, 0f);
            float rollAngularAccel = free3DRotation
                ? (rollErrDeg * 4.5f * Mathf.Deg2Rad - localAngVel.z) * servoGain
                : 0f;

            if (Mathf.Abs(yawAngularAccel) > 0.0001f || Mathf.Abs(pitchAngularAccel) > 0.0001f || Mathf.Abs(rollAngularAccel) > 0.0001f)
            {
                _rb.angularVelocity += transform.TransformDirection(new Vector3(pitchAngularAccel, yawAngularAccel, rollAngularAccel)) * dtFixed;
            }

            float maxAngRad = activeMaxYawDeg * Mathf.Deg2Rad * 1.15f;
            if (_rb.angularVelocity.sqrMagnitude > maxAngRad * maxAngRad)
            {
                _rb.angularVelocity = _rb.angularVelocity.normalized * maxAngRad;
            }

            if (linearCommanded && transform.position.y > 0.5f && _rb.velocity.y > 0f)
            {
                Vector3 vel = _rb.velocity;
                vel.y = Mathf.Min(vel.y, 0f);
                _rb.velocity = vel;
            }
        }

        private void ApplyStabilizationAndHoverDamping()
        {
            float trimErrDeg = GetPitchTrimEulerErrorDeg();
            bool pitchActive = IsFlightModeActive || Mathf.Abs(PitchInput) >= 0.01f || Mathf.Abs(trimErrDeg) > 0.08f;
            bool free3DRotation = pitchActive || Mathf.Abs(PitchTrimDeg) > 0.05f;
            bool depthHoldActive = CruiseHoldActive &&
                                   Mathf.Abs(MoveInput.y) < 0.05f &&
                                   Mathf.Abs(PitchTrimDeg) <= 0.5f &&
                                   Mathf.Abs(HoldTargetDepthY - transform.position.y) > 0.03f;
            bool linearCommanded = MoveInput.sqrMagnitude >= 0.01f || depthHoldActive;
            bool stoppedLinear = !linearCommanded && _rb.velocity.sqrMagnitude <= CoastStopSpeedThreshold * CoastStopSpeedThreshold;

            if (stoppedLinear)
            {
                _rb.velocity = Vector3.zero;
                SetConstraints(free3DRotation
                    ? RigidbodyConstraints.FreezePosition
                    : (RigidbodyConstraints.FreezePosition | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ));
            }

            if (Mathf.Abs(YawInput) < 0.01f && !pitchActive)
            {
                _rb.angularVelocity = Vector3.Lerp(_rb.angularVelocity, Vector3.zero, Mathf.Clamp01(Time.fixedDeltaTime * AngularHoverDamping));
                if (_rb.angularVelocity.sqrMagnitude < 1e-4f)
                {
                    _rb.angularVelocity = Vector3.zero;
                    if (stoppedLinear)
                    {
                        SetConstraints(RigidbodyConstraints.FreezeAll);
                    }
                }
            }
        }

        /// <summary>
        /// USER-FIX-05: Rotates EACH ENTIRE RIGID PUMP-JET POD smoothly around its radial hull pylon axis (0..360°),
        /// while keeping every dark rear nozzle ring 100% FIXED to its white cowling!
        /// </summary>
        private void UpdateFullPodAzimuthVisuals(float dt)
        {
            float maxStep = PodAzimuthSlewDegPerSec * Mathf.Max(dt, 0.001f);
            float maxLiveDeg = 0f;

            for (int i = 0; i < PumpJetCount; i++)
            {
                Transform pod = PodPivots[i];
                if (pod == null) continue;

                // Shortest-path continuous 360° angular slew around the radial pylon axis
                float previousAngle = JetCurrentPodAzimuthDeg[i];
                JetCurrentPodAzimuthDeg[i] = Mathf.MoveTowardsAngle(JetCurrentPodAzimuthDeg[i], JetTargetPodAzimuthDeg[i], maxStep);
                Quaternion azimuthRot = Quaternion.AngleAxis(JetCurrentPodAzimuthDeg[i], _podLocalPylonAxis[i]);
                Quaternion targetRotation = azimuthRot * _podBaseLocalRot[i];
                // The pump shares a transform with its hull collider. Do not dirty it between steering changes.
                if (previousAngle != JetCurrentPodAzimuthDeg[i] || pod.localRotation != targetRotation)
                    pod.localRotation = targetRotation;

                // Guarantee rear nozzle ring NEVER rotates independently of the pod cowling!
                if (NozzleTransforms[i] != null && NozzleTransforms[i] != pod && NozzleTransforms[i].localRotation != _nozzleFixedLocalRot[i])
                {
                    NozzleTransforms[i].localRotation = _nozzleFixedLocalRot[i];
                }

                float absDeg = Mathf.Abs(Mathf.DeltaAngle(0f, JetCurrentPodAzimuthDeg[i]));
                if (absDeg > maxLiveDeg) maxLiveDeg = absDeg;
            }

            if (maxLiveDeg > 0.01f)
            {
                CurrentMaxPodAzimuthDeg = Mathf.Max(CurrentMaxPodAzimuthDeg, maxLiveDeg);
            }
        }

        private void UpdateRotorsAndCavitation(float dt)
        {
            bool boostOn = IsSupercavitationBoostActive;
            bool crashBack = IsCrashBackBraking;

            for (int i = 0; i < PumpJetCount; i++)
            {
                Transform rotor = RotorTransforms[i];
                if (rotor != null && JetRotorRpm[i] > 1f)
                {
                    float degPerSec = (JetRotorRpm[i] / 60f) * 360f;
                    float dirSign = (i % 2 == 0) ? 1f : -1f;
                    rotor.Rotate(Vector3.forward, degPerSec * dirSign * dt, Space.Self);
                }

                ParticleSystem ps = _cavitationFX[i];
                if (ps != null)
                {
                    // IA2-007 + GI1-03 + [B1-05]: Orient all 6 exhaust plumes strictly parallel to nozzle/propulsion axis,
                    // with alternating ±18 rad/s helical tip-vortex orbitalZ scaled dynamically by thrust!
                    bool reversingPod = crashBack || Mathf.Abs(Mathf.DeltaAngle(0f, JetCurrentPodAzimuthDeg[i])) > 115f;
                    ps.transform.rotation = Quaternion.LookRotation(
                        reversingPod ? transform.forward : -transform.forward,
                        transform.up);

                    float mag = Mathf.Max(Mathf.Abs(JetThrustNormalized[i]), CurrentThrottleMagnitude * 0.85f);
                    float spinSign = (i % 2 == 0) ? 1f : -1f;
                    float orbitalScale = Mathf.Clamp(mag, 0.25f, 1.35f) * (boostOn ? 1.45f : 1.0f);

                    var velOverLife = ps.velocityOverLifetime;
                    if (!velOverLife.enabled) velOverLife.enabled = true;
                    velOverLife.orbitalZ = spinSign * 18.0f * orbitalScale;
                    velOverLife.radial = -0.06f;

                    var main = ps.main;
                    main.startLifetime = reversingPod
                        ? new ParticleSystem.MinMaxCurve(crashBack ? 0.34f : 0.24f, crashBack ? 0.50f : 0.36f)
                        : new ParticleSystem.MinMaxCurve(boostOn ? 0.62f : 0.50f, boostOn ? 0.92f : 0.75f);
                    main.startSpeed = reversingPod
                        ? new ParticleSystem.MinMaxCurve(crashBack ? 6.2f : 4.0f, crashBack ? 8.8f : 5.5f)
                        : new ParticleSystem.MinMaxCurve(boostOn ? 9.5f : 5.8f, boostOn ? 13.5f : 8.2f);

                    var emission = ps.emission;
                    float maxRate = (boostOn || crashBack) ? 108f : 68f;
                    emission.rateOverTime = mag > 0.06f ? Mathf.Lerp(26f, maxRate, Mathf.Clamp01(mag)) : 0f;
                    if (mag > 0.06f && !ps.isPlaying) ps.Play();
                }
            }
        }

        // ==================== PUBLIC TEST & EXTERNAL CONTROL HOOKS ====================

        public void SetControlInputs(Vector3 moveInput, float yawInput, float pitchInput = 0f, float durationSeconds = 1.5f)
        {
            _overrideMoveInput = moveInput;
            _overrideYawInput = Mathf.Clamp(yawInput, -1f, 1f);
            _overridePitchInput = Mathf.Clamp(pitchInput, -1f, 1f);
            _overrideTimer = Mathf.Max(0.05f, durationSeconds);
            ManualOverrideActive = true;

            MoveInput = _overrideMoveInput;
            YawInput = _overrideYawInput;
            PitchInput = _overridePitchInput;
            if (MoveInput.sqrMagnitude < 0.01f && _rb != null)
            {
                bool free3D = IsFlightModeActive || Mathf.Abs(PitchInput) >= 0.01f || Mathf.Abs(PitchTrimDeg) > 0.05f;
                SetConstraints(free3D
                    ? RigidbodyConstraints.FreezePosition
                    : (RigidbodyConstraints.FreezePosition | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ));
                _rb.velocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
            }
            else if (_rb != null && !_rb.isKinematic)
            {
                // Clear opposing/orthogonal residual inertia when switching thrust vector axes cleanly
                Vector3 lv = transform.InverseTransformDirection(_rb.velocity);
                if (Mathf.Abs(MoveInput.z) < 0.05f || MoveInput.z * lv.z < 0f) lv.z = 0f;
                if (Mathf.Abs(MoveInput.y) < 0.05f || MoveInput.y * lv.y < 0f) lv.y = 0f;
                if (Mathf.Abs(MoveInput.x) < 0.05f || MoveInput.x * lv.x < 0f) lv.x = 0f;
                _rb.velocity = transform.TransformDirection(lv);
                ClampAngularVelocitySafe();
            }
            SolveSixPodAzimuthAllocation(MoveInput, YawInput, PitchInput);
            PrewarmCavitationWakesIfThrusting();
        }

        /// <summary>
        /// Immediately sets all 6 full pump-jet pods to their target 360° azimuth angles (useful for Shot 03 showcase).
        /// </summary>
        public void SnapPodsToTargetAzimuth()
        {
            if (!_pivotsBound) BindPumpJetPivots();
            for (int i = 0; i < PumpJetCount; i++)
            {
                Transform pod = PodPivots[i];
                if (pod == null) continue;
                JetCurrentPodAzimuthDeg[i] = JetTargetPodAzimuthDeg[i];
                Quaternion azimuthRot = Quaternion.AngleAxis(JetCurrentPodAzimuthDeg[i], _podLocalPylonAxis[i]);
                Quaternion targetRotation = azimuthRot * _podBaseLocalRot[i];
                // The pump shares a transform with its hull collider. Do not dirty it between steering changes.
                if (pod.localRotation != targetRotation)
                    pod.localRotation = targetRotation;
                if (NozzleTransforms[i] != null && NozzleTransforms[i] != pod && NozzleTransforms[i].localRotation != _nozzleFixedLocalRot[i])
                {
                    NozzleTransforms[i].localRotation = _nozzleFixedLocalRot[i];
                }
            }
        }

        public void PrewarmCavitationWakesIfThrusting()
        {
            if (!_pivotsBound) BindPumpJetPivots();
            for (int i = 0; i < PumpJetCount; i++)
            {
                ParticleSystem ps = _cavitationFX[i];
                if (ps == null) continue;
                bool reversingPod = Mathf.Abs(Mathf.DeltaAngle(0f, JetCurrentPodAzimuthDeg[i])) > 115f;
                ps.transform.rotation = Quaternion.LookRotation(
                    reversingPod ? transform.forward : -transform.forward,
                    transform.up);
                float mag = Mathf.Max(Mathf.Abs(JetThrustNormalized[i]), CurrentThrottleMagnitude);
                float spinSign = (i % 2 == 0) ? 1f : -1f;
                var velOverLife = ps.velocityOverLifetime;
                if (!velOverLife.enabled) velOverLife.enabled = true;
                velOverLife.orbitalZ = spinSign * 18.0f * Mathf.Clamp(mag, 0.25f, 1.25f);
                if (mag > 0.06f)
                {
                    var emission = ps.emission;
                    emission.rateOverTime = Mathf.Lerp(32f, 76f, Mathf.Clamp01(mag));
                    ps.Clear(true);
                    ps.Simulate(0.75f, true, true);
                    ps.Play();
                }
            }
        }

        public void ClearControlInputs()
        {
            _overrideTimer = 0f;
            ManualOverrideActive = false;
            CruiseHoldActive = false;
            if (IsFlightModeActive)
            {
                IsFlightModeActive = false;
                _flightTargetAnglesSynced = false;
                FlightPitchDeg = 0f;
                PitchTrimDeg = 0f;
            }
            FlightLookLeadDeg = Vector2.zero;
            _supercavBoostTimer = 0f;
            _crashBackLatched = false;
            IsCrashBackBraking = false;
            MoveInput = Vector3.zero;
            YawInput = 0f;
            PitchInput = 0f;
            try
            {
                if (GameInput.AutoMove) GameInput.AutoMove = false;
            }
            catch { }
        }

        public void SetPitchTrimDegrees(float trimDegrees)
        {
            PitchTrimDeg = Mathf.Clamp(trimDegrees, -MaxPitchTrimDeg, MaxPitchTrimDeg);
        }

        public void SetCruiseHold(bool enabled)
        {
            CruiseHoldActive = enabled;
            if (enabled)
            {
                HoldTargetDepthY = transform.position.y;
            }
        }

        /// <summary>
        /// Back-compat visual helper signature (called by Plugin.cs Shot 03 preparer):
        /// computes full 360° pod azimuth angles and deflects ALL 6 ENTIRE rigid pods visibly!
        /// </summary>
        public void UpdateNozzleVisuals(Vector3 moveInput, float yawInput, float deltaTime)
        {
            SolveSixPodAzimuthAllocation(moveInput, yawInput, 0f);
            UpdateFullPodAzimuthVisuals(Mathf.Max(deltaTime, 0.35f));
        }

        public Vector3 GetCurrentAngularVelocityDegPerSec()
        {
            ClampAngularVelocitySafe();
            return _rb != null ? _rb.angularVelocity * Mathf.Rad2Deg : Vector3.zero;
        }

        public int BoundPumpJetCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < PumpJetCount; i++)
                    if (PodPivots[i] != null) c++;
                return c;
            }
        }

        internal static float GetSafeOceanLevel()
        {
            try
            {
                return Ocean.GetOceanLevel();
            }
            catch
            {
                return 0f;
            }
        }

        internal void ReleaseConstructionHoldNow()
        {
            _constructHoldUntilRealtime = -1f;
        }

        internal static float SampleWorstHullSeabedY(Vector3 worldCenterXZ, Quaternion hullRotation, Transform ignoreSubRoot, float oceanY)
        {
            Vector3 fwd = hullRotation * Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
            fwd.Normalize();

            float[] stations = { -24f, -12f, 0f, 12f, 24f };
            float highestSeabed = -80f;
            bool anyHit = false;
            Transform playerRoot = Player.main != null ? Player.main.transform : null;

            for (int s = 0; s < stations.Length; s++)
            {
                Vector3 origin = new Vector3(
                    worldCenterXZ.x + fwd.x * stations[s],
                    oceanY + 6.0f,
                    worldCenterXZ.z + fwd.z * stations[s]);

                RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 260f, ~0, QueryTriggerInteraction.Ignore);
                if (hits == null || hits.Length == 0) continue;

                float stationTop = -80f;
                bool stationHit = false;
                for (int i = 0; i < hits.Length; i++)
                {
                    Collider col = hits[i].collider;
                    if (col == null) continue;
                    Transform ct = col.transform;
                    if (ignoreSubRoot != null && ct.IsChildOf(ignoreSubRoot)) continue;
                    if (playerRoot != null && ct.IsChildOf(playerRoot)) continue;
                    if (col.GetComponentInParent<Constructor>() != null) continue;
                    if (col.GetComponentInParent<AlfaSubController>() != null) continue;
                    if (col.GetComponentInParent<Vehicle>() != null) continue;
                    if (col.GetComponentInParent<Creature>() != null) continue;

                    if (!stationHit || hits[i].point.y > stationTop)
                    {
                        stationTop = hits[i].point.y;
                        stationHit = true;
                    }
                }

                if (stationHit)
                {
                    if (!anyHit || stationTop > highestSeabed)
                    {
                        highestSeabed = stationTop;
                        anyHit = true;
                    }
                }
            }

            return anyHit ? highestSeabed : -60f;
        }

        private void BeginAerialSplashdown(float oceanY)
        {
            _splashdownActive = true;
            _splashDropAnnounced = false;
            _splashSoundPlayed = false;
            _splashVerticalVel = 0f;
            _splashElapsed = 0f;

            if (PendingConstructHoldUntilRealtime > Time.realtimeSinceStartup)
            {
                _constructHoldUntilRealtime = PendingConstructHoldUntilRealtime;
                PendingConstructHoldUntilRealtime = -1f;
                AlfaSubConstructionDirector.TryBeginOnSubmarine(gameObject, _constructHoldUntilRealtime - Time.realtimeSinceStartup);
            }
            else
            {
                _constructHoldUntilRealtime = -1f;
            }

            Quaternion levelYaw = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            Vector3 curPos = transform.position;
            Vector3 bestXZ = new Vector3(curPos.x, 0f, curPos.z);

            // Check whether an already-spawned airborne submarine is directly overlapping a Mobile Vehicle Bay
            // (e.g. from legacy defaultSpawnPoint) or sitting over ultra-shallow reef, and pick safe adjacent water if needed.
            Constructor[] ctors = FindObjectsOfType<Constructor>();
            bool overlapsConstructor = false;
            Vector3 pushFromCtor = Vector3.zero;
            if (ctors != null)
            {
                for (int i = 0; i < ctors.Length; i++)
                {
                    if (ctors[i] == null) continue;
                    Vector3 rel = Quaternion.Inverse(levelYaw) * (ctors[i].transform.position - curPos);
                    if (Mathf.Abs(rel.x) < 8.5f && Mathf.Abs(rel.z) < 34.0f)
                    {
                        overlapsConstructor = true;
                        Vector3 away = curPos - ctors[i].transform.position;
                        away.y = 0f;
                        if (away.sqrMagnitude < 0.01f) away = ctors[i].transform.forward;
                        away.Normalize();
                        pushFromCtor = away;
                        break;
                    }
                }
            }

            float curSeabed = SampleWorstHullSeabedY(curPos, levelYaw, transform, oceanY);
            if (overlapsConstructor || curSeabed > oceanY - 8.5f)
            {
                float bestScore = overlapsConstructor ? -9999f : -curSeabed;
                float[] radii = { 24f, 34f };
                for (int r = 0; r < radii.Length; r++)
                {
                    for (int a = 0; a < 12; a++)
                    {
                        float angRad = (a * 30f) * Mathf.Deg2Rad;
                        Vector3 dir = new Vector3(Mathf.Cos(angRad), 0f, Mathf.Sin(angRad));
                        Vector3 candXZ = new Vector3(curPos.x + dir.x * radii[r], 0f, curPos.z + dir.z * radii[r]);

                        bool candClearOfCtor = true;
                        if (ctors != null)
                        {
                            for (int c = 0; c < ctors.Length; c++)
                            {
                                if (ctors[c] == null) continue;
                                Vector3 relC = Quaternion.Inverse(levelYaw) * (ctors[c].transform.position - candXZ);
                                if (Mathf.Abs(relC.x) < 9.5f && Mathf.Abs(relC.z) < 35.0f)
                                {
                                    candClearOfCtor = false;
                                    break;
                                }
                            }
                        }
                        if (!candClearOfCtor) continue;

                        float sb = SampleWorstHullSeabedY(candXZ, levelYaw, transform, oceanY);
                        float alignBonus = (pushFromCtor.sqrMagnitude > 0.01f) ? Vector3.Dot(dir, pushFromCtor) * 2.5f : 0f;
                        float score = -sb + alignBonus;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestXZ = candXZ;
                            curSeabed = sb;
                        }
                    }
                }
            }

            _splashTargetXZ = bestXZ;
            _hasSplashHorizontalAdjust = (new Vector2(bestXZ.x - curPos.x, bestXZ.z - curPos.z)).sqrMagnitude > 0.04f;
            float idealDraftY = oceanY - 4.20f;
            float floorSafeY = curSeabed + 4.95f;
            _splashTargetSettleY = Mathf.Min(oceanY - 1.50f, Mathf.Max(idealDraftY, floorSafeY));

            Plugin.Log?.LogInfo(
                $"[AlfaPumpJet] USER-FIX-98 Aerial splashdown armed from Y={curPos.y:F2}m -> settleY={_splashTargetSettleY:F2}m " +
                $"(seabed={curSeabed:F1}m, hold={Mathf.Max(0f, _constructHoldUntilRealtime - Time.realtimeSinceStartup):F1}s, horizShift={_hasSplashHorizontalAdjust}).");
        }

        private void StepAerialSplashdownFixedUpdate(float oceanY)
        {
            Quaternion levelYaw = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            if (!_rb.isKinematic)
            {
                _rb.velocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
                _rb.isKinematic = true;
            }
            if (_rb.useGravity) _rb.useGravity = false;

            // Hold airborne while Mobile Vehicle Bay laser beam is actively constructing
            if (Time.realtimeSinceStartup < _constructHoldUntilRealtime)
            {
                _rb.MoveRotation(levelYaw);
                return;
            }

            if (!_splashDropAnnounced)
            {
                _splashDropAnnounced = true;
                AlfaSubController.PlayFmodEventOneShot("event:/tools/constructor/spawn", transform.position, 1.0f);
            }

            float dt = Mathf.Clamp(Time.fixedDeltaTime, 0.005f, 0.05f);
            _splashElapsed += dt;

            Vector3 curPos = transform.position;

            // Live seabed check in case terrain chunks streamed in after scene load
            float liveSeabed = SampleWorstHullSeabedY(new Vector3(_splashTargetXZ.x, 0f, _splashTargetXZ.z), levelYaw, transform, oceanY);
            _splashTargetSettleY = Mathf.Min(oceanY - 1.50f, Mathf.Max(oceanY - 4.20f, liveSeabed + 4.95f));

            if (curPos.y > oceanY + 0.50f)
            {
                // Free-fall under gravity above ocean surface
                _splashVerticalVel = Mathf.Max(_splashVerticalVel - 9.81f * dt, -14.0f);
            }
            else
            {
                // Hydrodynamic buoyancy cushion once entering the sea
                float rem = Mathf.Max(0f, curPos.y - _splashTargetSettleY);
                float desiredVel = -Mathf.Clamp(rem * 2.35f + 0.28f, 0.28f, 12.0f);
                _splashVerticalVel = Mathf.MoveTowards(_splashVerticalVel, desiredVel, 19.0f * dt);
            }

            if (!_splashSoundPlayed && curPos.y <= oceanY + 3.5f)
            {
                _splashSoundPlayed = true;
                Vector3 splashPos = new Vector3(curPos.x, oceanY, curPos.z);
                AlfaSubController.PlayFmodEventOneShot("event:/sub/cyclops/splash", splashPos, 1.0f);
                AlfaSubController.PlayFmodEventOneShot("event:/sub/seamoth/splash", splashPos, 1.0f);
                AlfaSubController.PlayFmodEventOneShot("event:/tools/constructor/spawn", splashPos, 1.0f);
            }

            float nextX = curPos.x;
            float nextZ = curPos.z;
            if (_hasSplashHorizontalAdjust)
            {
                Vector2 curXZ = new Vector2(curPos.x, curPos.z);
                Vector2 dstXZ = new Vector2(_splashTargetXZ.x, _splashTargetXZ.z);
                Vector2 moved = Vector2.MoveTowards(curXZ, dstXZ, 14.0f * dt);
                nextX = moved.x;
                nextZ = moved.y;
                if ((dstXZ - moved).sqrMagnitude <= 0.0025f)
                {
                    nextX = dstXZ.x;
                    nextZ = dstXZ.y;
                    _hasSplashHorizontalAdjust = false;
                }
            }

            float nextY = Mathf.Max(_splashTargetSettleY, curPos.y + _splashVerticalVel * dt);
            _rb.MovePosition(new Vector3(nextX, nextY, nextZ));
            _rb.MoveRotation(levelYaw);

            if ((nextY <= _splashTargetSettleY + 0.015f && !_hasSplashHorizontalAdjust) || _splashElapsed >= 8.0f)
            {
                Vector3 settledPos = new Vector3(_splashTargetXZ.x, _splashTargetSettleY, _splashTargetXZ.z);
                transform.position = settledPos;
                transform.rotation = levelYaw;

                _splashdownActive = false;
                _splashdownCompleted = true;
                _rb.isKinematic = false;
                _rb.velocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
                if (_rb.useGravity) _rb.useGravity = false;
                SetConstraints(RigidbodyConstraints.FreezeAll);

                Plugin.Log?.LogInfo($"[AlfaPumpJet] USER-FIX-98 Aerial splashdown complete: ALFA-705 settled in ocean at {settledPos:F2}.");
            }
        }

        private static Transform FindDeepChild(Transform parent, string name)
        {
            if (parent == null) return null;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform c = parent.GetChild(i);
                if (c.name == name) return c;
                Transform found = FindDeepChild(c, name);
                if (found != null) return found;
            }
            return null;
        }
    }
}
