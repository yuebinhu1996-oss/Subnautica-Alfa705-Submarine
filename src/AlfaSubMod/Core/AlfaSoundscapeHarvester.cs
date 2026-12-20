using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// [B3-01 / B1-08 / NEXT-07 / NEXT-46] Harvests genuine Unknown Worlds Cyclops SubRoot VoiceNotifications,
    /// active Cyclops sonar ping SFX, propulsion EngineRpmSFXManager FMOD loop + seamless hydrodynamic hull water-flow
    /// soundscape, camera shutter sounds, door/docking hydraulics, and routes shipboard AI callouts through
    /// Subnautica's native cyan Subtitles bar (with priority anti-spam cooldowns) + hydrostatic hull creaks.
    /// </summary>
    public static class AlfaSoundscapeHarvester
    {
        public enum VoicePriority
        {
            Routine = 0,
            Tactical = 1,
            Warning = 2,
            CriticalEmergency = 3
        }

        private sealed class SubmarinePropulsionRig
        {
            public Transform SubTransform;
            public GameObject AudioAnchorGo;
            public AudioSource TurbineSource;
            public AudioSource WaterFlowSource;
            public FMOD.Studio.EventInstance FmodRpmInstance;
            public bool HasFmodRpmInstance;
            public bool FmodRpmPlaying;
            public float SmoothedRpm01;
            public float SmoothedFlow01;
            public float SmoothedVolumeScale;
            public float LastSpoolWhooshTime = -20f;
            public bool WasThrusting;
        }

        private static bool _harvested;
        private static bool _propulsionFmodChecked;
        private static SubRoot _cyclopsSubRoot;
        private static readonly Dictionary<string, VoiceNotification> _vnFields = new Dictionary<string, VoiceNotification>(StringComparer.OrdinalIgnoreCase);
        private static FMODAsset _uiClickAsset;
        private static FMODAsset _pingAsset;
        private static FMODAsset _cyclopsSonarAsset;
        private static FMODAsset _doorOpenAsset;
        private static FMODAsset _camSwitchAsset;
        private static FMODAsset _engineStartWhooshAsset;
        private static string _fmodRpmLoopPath;

        private static AudioClip _sharedPumpJetHumClip;
        private static AudioClip _sharedWaterFlowClip;
        private static readonly Dictionary<int, SubmarinePropulsionRig> _propulsionRigs = new Dictionary<int, SubmarinePropulsionRig>(4);

        private static float _activeVoiceEndTime;
        private static VoicePriority _activePriority = VoicePriority.Routine;
        private static readonly Dictionary<string, float> _cooldownUntil = new Dictionary<string, float>(StringComparer.Ordinal);

        public static void EnsureHarvested()
        {
            try
            {
                if ((!_harvested || _cyclopsSubRoot == null) && AlfaVanillaReuseLibrary.CachedCyclopsPrefab != null)
                {
                    GameObject cycPrefab = AlfaVanillaReuseLibrary.CachedCyclopsPrefab;
                    _cyclopsSubRoot = cycPrefab.GetComponent<SubRoot>() ?? cycPrefab.GetComponentInChildren<SubRoot>(true);
                    if (_cyclopsSubRoot != null)
                    {
                        _vnFields.Clear();
                        FieldInfo[] fields = typeof(SubRoot).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        for (int i = 0; i < fields.Length; i++)
                        {
                            if (typeof(VoiceNotification).IsAssignableFrom(fields[i].FieldType))
                            {
                                var val = fields[i].GetValue(_cyclopsSubRoot) as VoiceNotification;
                                if (val != null) _vnFields[fields[i].Name] = val;
                            }
                        }
                        _harvested = true;
                    }

                    // Harvest authentic Cyclops active sonar ping FMODAsset from CyclopsSonarButton
                    if (_cyclopsSonarAsset == null)
                    {
                        CyclopsSonarButton sonarBtn = cycPrefab.GetComponentInChildren<CyclopsSonarButton>(true);
                        if (sonarBtn != null && sonarBtn.soundFX != null && sonarBtn.soundFX.asset != null)
                        {
                            _cyclopsSonarAsset = sonarBtn.soundFX.asset;
                        }
                    }

                    // Harvest authentic Cyclops EngineRpmSFXManager looping propulsion FMOD path & start whoosh
                    SubControl subCtrl = cycPrefab.GetComponent<SubControl>() ?? cycPrefab.GetComponentInChildren<SubControl>(true);
                    if (subCtrl != null)
                    {
                        if (_engineStartWhooshAsset == null && subCtrl.engineStartSound != null)
                        {
                            _engineStartWhooshAsset = subCtrl.engineStartSound;
                        }
                        if (string.IsNullOrEmpty(_fmodRpmLoopPath) && subCtrl.engineRPMManager != null)
                        {
                            EngineRpmSFXManager rpmMgr = subCtrl.engineRPMManager;
                            if (rpmMgr.engineRpmSFX != null && rpmMgr.engineRpmSFX.asset != null && !string.IsNullOrEmpty(rpmMgr.engineRpmSFX.asset.path))
                            {
                                _fmodRpmLoopPath = rpmMgr.engineRpmSFX.asset.path;
                                _propulsionFmodChecked = false;
                            }
                            if (_engineStartWhooshAsset == null && rpmMgr.engineRevUp != null && rpmMgr.engineRevUp.asset != null)
                            {
                                _engineStartWhooshAsset = rpmMgr.engineRevUp.asset;
                            }
                        }
                    }
                }

                if (_camSwitchAsset == null && uGUI_CameraCyclops.main != null)
                {
                    var aud = uGUI_CameraCyclops.main.GetComponentInChildren<FMOD_CustomEmitter>(true);
                    if (aud != null && aud.asset != null) _camSwitchAsset = aud.asset;
                }

                if (_pingAsset == null)
                {
                    _pingAsset = CreateFmodAsset("event:/interface/ping");
                    _uiClickAsset = CreateFmodAsset("event:/interface/on_long");
                    _doorOpenAsset = CreateFmodAsset("event:/sub/base/door_open");
                }

                if (_cyclopsSonarAsset == null)
                {
                    _cyclopsSonarAsset = CreateValidatedFmodAsset("event:/sub/cyclops/sonar") ?? _pingAsset;
                }
            }
            catch { }
        }

        private static FMODAsset CreateFmodAsset(string path)
        {
            var asset = ScriptableObject.CreateInstance<FMODAsset>();
            asset.path = path;
            asset.name = path;
            asset.hideFlags = HideFlags.HideAndDontSave;
            return asset;
        }

        private static FMODAsset CreateValidatedFmodAsset(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                FMOD.RESULT res = FMODUnity.RuntimeManager.StudioSystem.getEvent(path, out FMOD.Studio.EventDescription desc);
                if (res == FMOD.RESULT.OK && desc.isValid())
                {
                    return CreateFmodAsset(path);
                }
            }
            catch { }
            return null;
        }

        public static void PlayUiClick(Vector3 worldPos)
        {
            EnsureHarvested();
            TryPlayFmodAsset(_uiClickAsset, worldPos);
        }

        public static void PlaySonarPingUi(Vector3 worldPos)
        {
            EnsureHarvested();
            TryPlayFmodAsset(_pingAsset, worldPos);
        }

        /// <summary>
        /// [NEXT-46] Plays the genuine Cyclops bridge active sonar ping FMOD event.
        /// </summary>
        public static void PlayCyclopsSonarPing(Vector3 worldPos)
        {
            EnsureHarvested();
            if (!TryPlayFmodAsset(_cyclopsSonarAsset, worldPos, 1.0f))
            {
                TryPlayFmodAsset(_pingAsset, worldPos, 0.95f);
            }
        }

        public static void PlayBulkheadDoorSound(Vector3 worldPos)
        {
            EnsureHarvested();
            TryPlayFmodAsset(_doorOpenAsset, worldPos);
        }

        public static void PlayCameraSwitchSound(Vector3 worldPos)
        {
            EnsureHarvested();
            TryPlayFmodAsset(_camSwitchAsset ?? _uiClickAsset, worldPos);
        }

        /// <summary>
        /// [NEXT-07] Updates the submarine's continuous propulsion &amp; hydrodynamic hull water-flow soundscape.
        /// Combines harvested vanilla Cyclops EngineRpmSFXManager FMOD loop (when available) with a zero-seam
        /// periodic low-frequency 6-pump-jet turbine + underwater water-flow layer. Automatically attenuates
        /// during Silent Running and fades out smoothly to zero when coasting to a stop (0 GC, 0.00 Mat/s).
        /// </summary>
        public static void UpdateSubmarinePropulsionAudio(
            Transform subTransform,
            bool engineRunning,
            bool hasPower,
            bool silentRunning,
            bool activelyPilotingOrCam,
            AlfaSpeedMode speedMode,
            float throttle01,
            float hullSpeedMs,
            bool boostActive,
            float dt)
        {
            if (subTransform == null || dt <= 0f) return;
            EnsureHarvested();

            int id = subTransform.GetInstanceID();
            if (!_propulsionRigs.TryGetValue(id, out SubmarinePropulsionRig rig) || rig == null || rig.SubTransform == null)
            {
                rig = CreatePropulsionRig(subTransform);
                _propulsionRigs[id] = rig;
            }

            // Lazily bind FMOD Cyclops RPM EventInstance if Cyclops prefab finished loading later in the session
            if (!rig.HasFmodRpmInstance && (!_propulsionFmodChecked || !string.IsNullOrEmpty(_fmodRpmLoopPath)))
            {
                TryBindFmodRpmInstance(rig);
            }

            bool poweredEngine = engineRunning && hasPower;
            float clampedThrottle = poweredEngine ? Mathf.Clamp01(throttle01) : 0f;
            float speedNorm = Mathf.Clamp01(hullSpeedMs / 16.5f);

            float gearCeiling = speedMode == AlfaSpeedMode.AheadSlow ? 0.42f
                : speedMode == AlfaSpeedMode.AheadFlank ? 1.00f
                : 0.72f;
            if (boostActive) gearCeiling = 1.15f;

            // Target RPM combines commanded throttle and actual hull hydrodynamic motion so coasting fades organically
            bool thrustCommanded = poweredEngine && clampedThrottle > 0.03f;
            float targetRpm = 0f;
            if (thrustCommanded)
            {
                targetRpm = Mathf.Clamp(Mathf.Lerp(0.22f, gearCeiling, clampedThrottle), 0f, 1.15f);
            }
            else if (poweredEngine && activelyPilotingOrCam && speedNorm > 0.02f)
            {
                targetRpm = speedNorm * gearCeiling * 0.65f;
            }

            float targetFlow = (hullSpeedMs > 0.14f)
                ? Mathf.Clamp01((hullSpeedMs - 0.12f) / 15.0f)
                : (thrustCommanded ? clampedThrottle * 0.35f : 0f);

            float targetSilentScale = silentRunning ? 0.28f : 1.0f;
            if (rig.SmoothedVolumeScale <= 0.001f) rig.SmoothedVolumeScale = targetSilentScale;
            rig.SmoothedVolumeScale = Mathf.MoveTowards(rig.SmoothedVolumeScale, targetSilentScale, dt * 1.8f);

            float rpmRampRate = targetRpm > rig.SmoothedRpm01 ? 1.35f : 0.95f;
            rig.SmoothedRpm01 = Mathf.MoveTowards(rig.SmoothedRpm01, targetRpm, rpmRampRate * dt);

            float flowRampRate = targetFlow > rig.SmoothedFlow01 ? 1.50f : 0.85f;
            rig.SmoothedFlow01 = Mathf.MoveTowards(rig.SmoothedFlow01, targetFlow, flowRampRate * dt);

            // Position audio emitter near listener when piloting (prevents 60m bow-to-stern FMOD falloff silence)
            Vector3 anchorWorldPos;
            Camera mainCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (activelyPilotingOrCam && mainCam != null)
            {
                anchorWorldPos = Vector3.Lerp(subTransform.position, mainCam.transform.position, 0.82f);
            }
            else
            {
                anchorWorldPos = subTransform.TransformPoint(new Vector3(0f, 0f, -14.0f));
            }

            if (rig.AudioAnchorGo != null)
            {
                rig.AudioAnchorGo.transform.position = anchorWorldPos;
            }

            // Subtle Cyclops throttle spool-up whoosh when transitioning from stationary idle into thrust
            if (thrustCommanded && !rig.WasThrusting && !silentRunning && rig.SmoothedRpm01 < 0.18f &&
                Time.unscaledTime - rig.LastSpoolWhooshTime > 4.5f)
            {
                rig.LastSpoolWhooshTime = Time.unscaledTime;
                if (_engineStartWhooshAsset != null)
                {
                    TryPlayFmodAsset(_engineStartWhooshAsset, anchorWorldPos, 0.55f);
                }
            }
            rig.WasThrusting = thrustCommanded;

            // 1. Update harvested vanilla Cyclops FMOD RPM loop if valid
            bool fmodActive = false;
            if (rig.HasFmodRpmInstance && rig.FmodRpmInstance.isValid())
            {
                try
                {
                    if (rig.SmoothedRpm01 > 0.008f)
                    {
                        if (!rig.FmodRpmPlaying)
                        {
                            rig.FmodRpmInstance.start();
                            rig.FmodRpmPlaying = true;
                        }
                        rig.FmodRpmInstance.set3DAttributes(FMODUnity.RuntimeUtils.To3DAttributes(anchorWorldPos));
                        rig.FmodRpmInstance.setParameterByName("rpm", Mathf.Clamp01(rig.SmoothedRpm01));
                        float fmodVol = Mathf.Clamp01(rig.SmoothedRpm01 * 1.15f) * rig.SmoothedVolumeScale * 0.88f;
                        rig.FmodRpmInstance.setVolume(fmodVol);
                        fmodActive = true;
                    }
                    else if (rig.FmodRpmPlaying)
                    {
                        rig.FmodRpmInstance.setVolume(0f);
                        rig.FmodRpmInstance.stop(FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
                        rig.FmodRpmPlaying = false;
                    }
                }
                catch
                {
                    ReleaseFmodRpmInstance(rig);
                }
            }

            // 2. Update deep 6-pump-jet low-frequency turbine hum & underwater hull water-flow AudioSources
            float masterGameVol = 1.0f;
            try { masterGameVol = Mathf.Clamp01(SoundSystem.GetMasterVolume() * SoundSystem.GetAmbientVolume()); } catch { }

            if (rig.TurbineSource != null)
            {
                if (rig.SmoothedRpm01 > 0.006f)
                {
                    // When vanilla FMOD loop is active, keep sub-bass pump-jet hum as a warm low-end foundation (0.30f);
                    // otherwise let it carry the full rich submarine propulsion signature (0.62f).
                    float baseGain = fmodActive ? 0.28f : 0.62f;
                    float vol = Mathf.Clamp01(rig.SmoothedRpm01) * baseGain * rig.SmoothedVolumeScale * masterGameVol;
                    float pitch = Mathf.Lerp(0.74f, boostActive ? 1.34f : 1.18f, Mathf.Clamp01(rig.SmoothedRpm01))
                                  * (silentRunning ? 0.88f : 1.0f);
                    rig.TurbineSource.volume = vol;
                    rig.TurbineSource.pitch = pitch;
                    if (!rig.TurbineSource.isPlaying && vol > 0.002f)
                    {
                        rig.TurbineSource.Play();
                    }
                }
                else if (rig.TurbineSource.isPlaying)
                {
                    rig.TurbineSource.volume = 0f;
                    rig.TurbineSource.Pause();
                }
            }

            if (rig.WaterFlowSource != null)
            {
                if (rig.SmoothedFlow01 > 0.006f)
                {
                    float flowVol = Mathf.Clamp01(rig.SmoothedFlow01) * (boostActive ? 0.54f : 0.42f) * rig.SmoothedVolumeScale * masterGameVol;
                    float flowPitch = Mathf.Lerp(0.76f, boostActive ? 1.28f : 1.12f, Mathf.Clamp01(rig.SmoothedFlow01));
                    rig.WaterFlowSource.volume = flowVol;
                    rig.WaterFlowSource.pitch = flowPitch;
                    if (!rig.WaterFlowSource.isPlaying && flowVol > 0.002f)
                    {
                        rig.WaterFlowSource.Play();
                    }
                }
                else if (rig.WaterFlowSource.isPlaying)
                {
                    rig.WaterFlowSource.volume = 0f;
                    rig.WaterFlowSource.Pause();
                }
            }
        }

        public static void ReleaseSubmarinePropulsionAudio(Transform subTransform)
        {
            if (subTransform == null) return;
            int id = subTransform.GetInstanceID();
            if (!_propulsionRigs.TryGetValue(id, out SubmarinePropulsionRig rig) || rig == null) return;
            _propulsionRigs.Remove(id);
            ReleaseFmodRpmInstance(rig);

            if (rig.AudioAnchorGo != null)
            {
                UnityEngine.Object.Destroy(rig.AudioAnchorGo);
                rig.AudioAnchorGo = null;
            }
        }

        private static void ReleaseFmodRpmInstance(SubmarinePropulsionRig rig)
        {
            try
            {
                if (rig.HasFmodRpmInstance && rig.FmodRpmInstance.isValid())
                {
                    rig.FmodRpmInstance.stop(FMOD.Studio.STOP_MODE.IMMEDIATE);
                    rig.FmodRpmInstance.release();
                }
            }
            catch { }
            rig.HasFmodRpmInstance = false;
            rig.FmodRpmPlaying = false;
            rig.FmodRpmInstance = default;
        }

        private static SubmarinePropulsionRig CreatePropulsionRig(Transform subTransform)
        {
            EnsureSharedPropulsionClips();

            GameObject anchor = new GameObject("Alfa_PropulsionSoundscape_Anchor");
            anchor.transform.SetParent(subTransform, false);
            anchor.transform.localPosition = new Vector3(0f, 0f, -14.0f);

            AudioSource ConfigureLoopSource(AudioClip clip)
            {
                AudioSource src = anchor.AddComponent<AudioSource>();
                src.clip = clip;
                src.loop = true;
                src.playOnAwake = false;
                src.spatialBlend = 0.65f; // Rich stereo presence inside helm while retaining 3D exterior falloff
                src.rolloffMode = AudioRolloffMode.Logarithmic;
                src.minDistance = 8.0f;
                src.maxDistance = 95.0f;
                src.dopplerLevel = 0.0f;  // Zero Doppler warble when moving with hull!
                src.volume = 0f;
                return src;
            }

            var rig = new SubmarinePropulsionRig
            {
                SubTransform = subTransform,
                AudioAnchorGo = anchor,
                TurbineSource = ConfigureLoopSource(_sharedPumpJetHumClip),
                WaterFlowSource = ConfigureLoopSource(_sharedWaterFlowClip)
            };

            TryBindFmodRpmInstance(rig);
            return rig;
        }

        private static void TryBindFmodRpmInstance(SubmarinePropulsionRig rig)
        {
            if (rig == null || rig.HasFmodRpmInstance) return;

            string[] candidates = !string.IsNullOrEmpty(_fmodRpmLoopPath)
                ? new[] { _fmodRpmLoopPath, "event:/sub/cyclops/cyclops_loop_rpm", "event:/sub/seamoth/seamoth_loop_rpm" }
                : new[] { "event:/sub/cyclops/cyclops_loop_rpm", "event:/sub/seamoth/seamoth_loop_rpm" };

            for (int i = 0; i < candidates.Length; i++)
            {
                string path = candidates[i];
                if (string.IsNullOrEmpty(path)) continue;
                try
                {
                    FMOD.RESULT res = FMODUnity.RuntimeManager.StudioSystem.getEvent(path, out FMOD.Studio.EventDescription desc);
                    if (res == FMOD.RESULT.OK && desc.isValid())
                    {
                        if (desc.createInstance(out FMOD.Studio.EventInstance inst) == FMOD.RESULT.OK && inst.isValid())
                        {
                            rig.FmodRpmInstance = inst;
                            rig.HasFmodRpmInstance = true;
                            _fmodRpmLoopPath = path;
                            _propulsionFmodChecked = true;
                            return;
                        }
                    }
                }
                catch { }
            }

            _propulsionFmodChecked = true;
        }

        /// <summary>
        /// Synthesizes two mathematically periodic (T = 4.0s, exact integer harmonics -> 0.000 loop click!)
        /// low-frequency submarine acoustic clips once per session:
        ///   1. 7-blade shrouded pump-jet / nuclear turbine hum (warm 40..140 Hz harmonic stack)
        ///   2. Deep-ocean boundary-layer hull water rush (smoothly band-limited 18..240 Hz Fourier pink/brown spectrum)
        /// </summary>
        private static void EnsureSharedPropulsionClips()
        {
            if (_sharedPumpJetHumClip != null && _sharedWaterFlowClip != null) return;

            const int sampleRate = 22050;
            const float durationSec = 4.0f;
            const int sampleCount = 88200; // Exact 4.0s * 22050
            float twoPiOverT = (Mathf.PI * 2f) / durationSec;

            if (_sharedPumpJetHumClip == null)
            {
                float[] hum = new float[sampleCount];
                // Integer cycles over 4.0s: 168 (42Hz), 252 (63Hz), 336 (84Hz), 420 (105Hz), 504 (126Hz)
                for (int n = 0; n < sampleCount; n++)
                {
                    float t = n / (float)sampleRate;
                    float w = twoPiOverT * t;
                    // Gentle 0.5 Hz (2 cycles / 4s) twin-shaft acoustic beat
                    float beat = 0.88f + 0.12f * Mathf.Sin(2f * w);
                    float s =
                        0.46f * Mathf.Sin(168f * w) +
                        0.28f * Mathf.Sin(252f * w + 0.7f) +
                        0.18f * Mathf.Sin(336f * w + 1.4f) +
                        0.09f * Mathf.Sin(420f * w + 2.1f) +
                        0.05f * Mathf.Sin(504f * w + 0.4f);
                    hum[n] = Mathf.Clamp(s * beat * 0.72f, -0.95f, 0.95f);
                }

                _sharedPumpJetHumClip = AudioClip.Create("Alfa705_PumpJetTurbine_Loop", sampleCount, 1, sampleRate, false);
                _sharedPumpJetHumClip.hideFlags = HideFlags.HideAndDontSave;
                _sharedPumpJetHumClip.SetData(hum, 0);
            }

            if (_sharedWaterFlowClip == null)
            {
                float[] flow = new float[sampleCount];
                // Deterministic Fourier synthesis of underwater hull boundary-layer turbulence:
                // Exact integer modes m = 64..920 (16 Hz .. 230 Hz) with 1/f^1.15 brown-pink hydrodynamic roll-off!
                const int minMode = 64;
                const int maxMode = 920;
                const int stepMode = 3;
                uint seed = 0x705A1FA5u;
                for (int m = minMode; m <= maxMode; m += stepMode)
                {
                    seed = seed * 1664525u + 1013904223u;
                    float phase = ((seed & 0xFFFFu) / 65536f) * Mathf.PI * 2f;
                    float freqHz = m / durationSec;
                    // Smooth underwater resonance peak around 55..95 Hz, steep low-pass above 160 Hz (zero harsh hiss!)
                    float env = 1.0f / Mathf.Pow(freqHz / 45f, 1.12f);
                    if (freqHz < 38f) env *= (freqHz / 38f);
                    if (freqHz > 145f) env *= Mathf.Exp(-(freqHz - 145f) * 0.022f);
                    float amp = env * 0.042f;
                    float omega = twoPiOverT * m;

                    for (int n = 0; n < sampleCount; n++)
                    {
                        float t = n / (float)sampleRate;
                        flow[n] += amp * Mathf.Sin(omega * t + phase);
                    }
                }

                // Gentle 0.25 Hz (1 cycle / 4s) ocean swell modulation & soft normalization
                float peak = 0.001f;
                for (int n = 0; n < sampleCount; n++)
                {
                    float a = Mathf.Abs(flow[n]);
                    if (a > peak) peak = a;
                }
                float norm = 0.78f / peak;
                for (int n = 0; n < sampleCount; n++)
                {
                    float t = n / (float)sampleRate;
                    float swell = 0.90f + 0.10f * Mathf.Sin(twoPiOverT * t);
                    flow[n] = Mathf.Clamp(flow[n] * norm * swell, -0.95f, 0.95f);
                }

                _sharedWaterFlowClip = AudioClip.Create("Alfa705_HydroWaterFlow_Loop", sampleCount, 1, sampleRate, false);
                _sharedWaterFlowClip.hideFlags = HideFlags.HideAndDontSave;
                _sharedWaterFlowClip.SetData(flow, 0);
            }
        }

        public static bool PlayCyclopsVoice(
            AlfaVoiceAlert alert,
            Vector3 worldPos,
            string customSubtitleKey = null,
            VoicePriority priority = VoicePriority.Routine,
            float cooldownSec = 3.5f)
        {
            EnsureHarvested();

            float now = Time.unscaledTime;
            string cdKey = customSubtitleKey ?? alert.ToString();
            if (_cooldownUntil.TryGetValue(cdKey, out float nextOk) && now < nextOk)
            {
                return false;
            }

            if (now < _activeVoiceEndTime && priority < _activePriority)
            {
                return false;
            }

            _cooldownUntil[cdKey] = now + Mathf.Max(0.6f, cooldownSec);
            _activePriority = priority;
            _activeVoiceEndTime = now + 2.2f;

            VoiceNotification vn = ResolveVanillaNotification(alert);
            bool playedAudio = false;
            if (vn != null && vn.sound != null)
            {
                playedAudio = TryPlayFmodAsset(vn.sound, worldPos);
            }

            // Route subtitle cleanly to Subnautica's bottom cyan Subtitles bar!
            try
            {
                if (!string.IsNullOrEmpty(customSubtitleKey))
                {
                    Subtitles.Add(customSubtitleKey);
                }
                else if (vn != null && !string.IsNullOrEmpty(vn.text))
                {
                    Subtitles.Add(vn.text);
                }
            }
            catch { }

            return playedAudio;
        }

        public static void PostCustomSubtitle(string locKey, float cooldownSec = 2.5f)
        {
            if (string.IsNullOrEmpty(locKey)) return;
            float now = Time.unscaledTime;
            if (_cooldownUntil.TryGetValue(locKey, out float nextOk) && now < nextOk) return;
            _cooldownUntil[locKey] = now + cooldownSec;
            try { Subtitles.Add(locKey); } catch { }
        }

        /// <summary>
        /// [B1-08] Spatialized 3D titanium pressure-hull creak &amp; subtle camera micro-tremor during deep dives (&gt;250m).
        /// </summary>
        public static void PlayHydrostaticHullCreak(Transform subTransform, float depthRatio01)
        {
            if (subTransform == null) return;
            EnsureHarvested();

            float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            float zOff = UnityEngine.Random.Range(-18f, 18f);
            Vector3 ribWorldPos = subTransform.TransformPoint(new Vector3(Mathf.Cos(angle) * 3.6f, Mathf.Sin(angle) * 2.8f, zOff));

            TryPlayFmodAsset(_doorOpenAsset, ribWorldPos);

            if (depthRatio01 >= 0.78f && MainCameraControl.main != null)
            {
                try
                {
                    MainCameraControl.main.ShakeCamera(Mathf.Lerp(0.03f, 0.08f, depthRatio01), 0.40f, MainCameraControl.ShakeMode.Linear, 0.9f);
                }
                catch { }
            }
        }

        private static VoiceNotification FindNotification(params string[] candidateNames)
        {
            for (int i = 0; i < candidateNames.Length; i++)
            {
                if (_vnFields.TryGetValue(candidateNames[i], out VoiceNotification vn) && vn != null)
                    return vn;
            }
            return null;
        }

        private static VoiceNotification ResolveVanillaNotification(AlfaVoiceAlert alert)
        {
            if (_vnFields.Count == 0) return null;
            switch (alert)
            {
                case AlfaVoiceAlert.WelcomeAboard: return FindNotification("welcomeNotification");
                case AlfaVoiceAlert.NoPower: return FindNotification("noPowerNotification", "powerDepletedNotification");
                case AlfaVoiceAlert.LowPower: return FindNotification("lowPowerNotification", "noPowerNotification");
                case AlfaVoiceAlert.EnginePowerUp: return FindNotification("enginePowerUpNotification");
                case AlfaVoiceAlert.EnginePowerDown: return FindNotification("enginePowerDownNotification");
                case AlfaVoiceAlert.AheadSlow: return FindNotification("aheadSlowNotification");
                case AlfaVoiceAlert.AheadStandard: return FindNotification("aheadStandardNotification");
                case AlfaVoiceAlert.AheadFlank: return FindNotification("aheadFlankNotification");
                case AlfaVoiceAlert.SilentRunning: return FindNotification("silentRunningNotification");
                case AlfaVoiceAlert.OverheatWarning: return FindNotification("engineOverheatNotification", "engineOverheatCriticalNotification");
                case AlfaVoiceAlert.CrushDepthWarning: return FindNotification("hullLowNotification", "hullDamageNotification");
                case AlfaVoiceAlert.FireDetected: return FindNotification("fireNotification");
                case AlfaVoiceAlert.FireExtinguished: return FindNotification("fireExtinguishedNotification", "fireSupressionNotification");
                case AlfaVoiceAlert.HullDamage: return FindNotification("hullDamageNotification");
                case AlfaVoiceAlert.HullCritical: return FindNotification("hullCriticalNotification");
                case AlfaVoiceAlert.CreatureAttack: return FindNotification("creatureAttackNotification", "cavitatingNotification");
                case AlfaVoiceAlert.AbandonShip: return FindNotification("abandonShipNotification");
                case AlfaVoiceAlert.DecoyDeployed: return FindNotification("decoyNotification");
                default: return null;
            }
        }

        private static bool TryPlayFmodAsset(FMODAsset asset, Vector3 pos, float volume = 0.9f)
        {
            if (asset == null || string.IsNullOrEmpty(asset.path)) return false;
            try
            {
                FMODUWE.PlayOneShot(asset, pos, volume);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
