using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// [B3-01 / B1-08] Harvests genuine Unknown Worlds Cyclops SubRoot VoiceNotifications,
    /// camera shutter sounds, door/docking hydraulics, and routes shipboard AI callouts through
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

        private static bool _harvested;
        private static SubRoot _cyclopsSubRoot;
        private static readonly Dictionary<string, VoiceNotification> _vnFields = new Dictionary<string, VoiceNotification>(StringComparer.OrdinalIgnoreCase);
        private static FMODAsset _uiClickAsset;
        private static FMODAsset _pingAsset;
        private static FMODAsset _doorOpenAsset;
        private static FMODAsset _camSwitchAsset;

        private static float _activeVoiceEndTime;
        private static VoicePriority _activePriority = VoicePriority.Routine;
        private static readonly Dictionary<string, float> _cooldownUntil = new Dictionary<string, float>(StringComparer.Ordinal);

        public static void EnsureHarvested()
        {
            if (_harvested && _cyclopsSubRoot != null) return;

            try
            {
                if (AlfaVanillaReuseLibrary.CachedCyclopsPrefab != null)
                {
                    _cyclopsSubRoot = AlfaVanillaReuseLibrary.CachedCyclopsPrefab.GetComponent<SubRoot>();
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
        /// [B1-08] Spatialized 3D titanium pressure-hull creak & subtle camera micro-tremor during deep dives (>250m).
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

        private static bool TryPlayFmodAsset(FMODAsset asset, Vector3 pos)
        {
            if (asset == null || string.IsNullOrEmpty(asset.path)) return false;
            try
            {
                FMODUWE.PlayOneShot(asset, pos, 0.9f);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
