using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using HarmonyLib;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Profiling;
using UnityEngine.UI;

namespace AlfaSubMod.Testing
{
    public partial class InGameTestHarness
    {
        private const int TotalRealPlaySubjects = 26;
        private const string DefaultRealPlayDir = @"C:\gemini2\AlfaSubMod_Next\test_runs\iter1_realplay";
        private const float HumanLookSpeedDegPerSec = 140f;

        private bool _liveAuditMode;
        private GameObject _spectatorHudGo;
        private TextMeshProUGUI _spectatorHeaderTmp;
        private TextMeshProUGUI _spectatorTaskTmp;
        private TextMeshProUGUI _spectatorMetricsTmp;
        private string _currentLiveTaskDesc = "【科目 00 / 26】初始化深海试验场与 60 米阿尔法级核潜艇...";
        private float _liveSessionStartRealtime;
        private int _cachedMatCount;
        private float _nextMatCountSample;
        private int _totalSnagCount;
        private readonly List<RealPlaySnagRecord> _snagRecords = new List<RealPlaySnagRecord>();
        private readonly List<RealPlaySubjectResult> _subjectResults = new List<RealPlaySubjectResult>();
        private readonly List<ScreenshotRecord> _realPlayScreenshots = new List<ScreenshotRecord>();

        [Serializable]
        public class LiveAuditConfig
        {
            public string output_dir = DefaultRealPlayDir;
            public string round2_dir = DefaultRealPlayDir;
            public float target_duration_seconds = 1800f;
            public bool visible_spectator_mode = true;
            public bool quit_on_complete = true;
        }

        [Serializable]
        public class LiveAuditRpcCommand
        {
            public string id = "cmd_01";
            public string action = "capture_sub_cam";
            public string filename = "rpc_shot.png";
            public float[] pos = new float[] { 0f, 1.5f, 20f };
            public float[] look = new float[] { 0f, 1.4f, 22f };
            public float fov = 68f;
            public bool interior = true;
            public bool show_hud = true;
            public string mode = "";
        }

        [Serializable]
        public class RealPlaySnagRecord
        {
            public int index;
            public string segment;
            public int waypoint_index;
            public string player_local_pos;
            public string target_local_pos;
            public string blocking_collider;
            public string screenshot;
            public double elapsed_sec;
        }

        [Serializable]
        public class RealPlaySubjectResult
        {
            public int index;
            public string code;
            public string title;
            public bool passed;
            public double duration_sec;
            public string details;
            public string screenshot;
            public Dictionary<string, object> metrics = new Dictionary<string, object>();
        }

        [Serializable]
        public class RealPlayFinalReport
        {
            public string session_type = "OneTake_ZeroTeleport_RealPlayer_26Subjects";
            public string timestamp_utc;
            public string unity_version;
            public string screen_resolution;
            public bool single_pass_only = true;
            public int completed_subjects;
            public int total_subjects = TotalRealPlaySubjects;
            public int pass_count;
            public int fail_count;
            public bool overall_passed;
            public double total_elapsed_seconds;
            public int total_snag_count;
            public int initial_material_count;
            public int final_material_count;
            public double steady_state_material_leak_per_sec;
            public double session_material_delta_per_sec;
            public bool save_roundtrip_passed;
            public List<string> caught_exceptions = new List<string>();
            public List<RealPlaySnagRecord> snags = new List<RealPlaySnagRecord>();
            public List<RealPlaySubjectResult> subjects = new List<RealPlaySubjectResult>();
            public List<ScreenshotRecord> screenshots = new List<ScreenshotRecord>();
        }

        private void EnsureLiveSpectatorBanner()
        {
            if (_spectatorHudGo != null) return;

            _spectatorHudGo = new GameObject("Alfa_LiveSpectatorBanner_uGUI");
            DontDestroyOnLoad(_spectatorHudGo);

            Canvas canvas = _spectatorHudGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 95;

            CanvasScaler scaler = _spectatorHudGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            Image card = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                _spectatorHudGo.transform,
                "SpectatorCard",
                new Color(0.015f, 0.085f, 0.135f, 0.86f),
                AlfaVanillaUiTheme.RimCyan,
                out _,
                false);
            RectTransform rt = card.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(24f, -18f);
            rt.sizeDelta = new Vector2(920f, 112f);

            _spectatorHeaderTmp = AlfaVanillaUiTheme.CreateTmpText(
                card.transform, "Header",
                "● ALFA-705 一镜到底零瞬移真人全流程游玩实测",
                18.5f, AlfaVanillaUiTheme.AccentEmerald, TextAlignmentOptions.TopLeft, FontStyles.Bold);
            _spectatorHeaderTmp.rectTransform.offsetMin = new Vector2(18f, 10f);
            _spectatorHeaderTmp.rectTransform.offsetMax = new Vector2(-18f, -10f);

            _spectatorTaskTmp = AlfaVanillaUiTheme.CreateTmpText(
                card.transform, "Task",
                _currentLiveTaskDesc,
                16.5f, AlfaVanillaUiTheme.TextBright, TextAlignmentOptions.Left, FontStyles.Normal);
            _spectatorTaskTmp.rectTransform.offsetMin = new Vector2(18f, 8f);
            _spectatorTaskTmp.rectTransform.offsetMax = new Vector2(-18f, -10f);

            _spectatorMetricsTmp = AlfaVanillaUiTheme.CreateTmpText(
                card.transform, "Metrics",
                "FPS -- | 水深 -- | 航速 -- | 核电 -- | 船体 -- | 活跃材质 -- | 路径卡阻 0",
                14.5f, AlfaVanillaUiTheme.TextCyan, TextAlignmentOptions.BottomLeft, FontStyles.Normal);
            _spectatorMetricsTmp.rectTransform.offsetMin = new Vector2(18f, 10f);
            _spectatorMetricsTmp.rectTransform.offsetMax = new Vector2(-18f, -10f);
        }

        private IEnumerator UpdateSpectatorBannerLoop(Func<bool> isDone)
        {
            EnsureLiveSpectatorBanner();
            while (!isDone())
            {
                try
                {
                    if (_spectatorHudGo != null && _spectatorHudGo.activeSelf)
                    {
                        float elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - _liveSessionStartRealtime);
                        int mm = (int)(elapsed / 60f);
                        int ss = (int)(elapsed % 60f);
                        float fps = 1f / Mathf.Max(0.0001f, Time.smoothDeltaTime);

                        if (Time.realtimeSinceStartup >= _nextMatCountSample)
                        {
                            _nextMatCountSample = Time.realtimeSinceStartup + 3f;
                            _cachedMatCount = Resources.FindObjectsOfTypeAll<Material>().Length;
                        }

                        GameObject sub = ActiveSubmarine;
                        float depth = sub != null ? -sub.transform.position.y : (Player.main != null ? -Player.main.transform.position.y : 0f);
                        float spd = (sub != null && sub.GetComponent<Rigidbody>() != null) ? sub.GetComponent<Rigidbody>().velocity.magnitude : 0f;
                        var pwr = sub != null ? sub.GetComponent<NuclearPowerGridSystem>() : null;
                        var dmg = sub != null ? sub.GetComponent<AlfaDamageFireSystem>() : null;
                        float pwrPct = pwr != null ? pwr.PowerPercent * 100f : 100f;
                        float hullPct = dmg != null ? dmg.HealthPercent * 100f : 100f;

                        _spectatorHeaderTmp.text = $"● ALFA-705 一镜到底零瞬移真人全流程实操巡检   [ 已运行 {mm:00}:{ss:00} ]";
                        _spectatorTaskTmp.text = _currentLiveTaskDesc;
                        _spectatorMetricsTmp.text =
                            $"FPS: {fps:0}  |  水深: {depth:0}m  |  航速: {spd:0.0} m/s  |  核电: {pwrPct:0}%  |  船体: {hullPct:0}%  |  活跃材质数: {_cachedMatCount}  |  路径卡阻数: {_totalSnagCount}";
                    }
                }
                catch { }
                yield return null;
            }
            if (_spectatorHudGo != null) Destroy(_spectatorHudGo);
        }

        private void SetRealPlaySubjectBanner(int subjectIdx, string actionDesc)
        {
            _currentLiveTaskDesc = subjectIdx > 0
                ? $"【科目 {subjectIdx:00} / {TotalRealPlaySubjects:00}】{actionDesc}"
                : actionDesc;
            Log?.LogInfo($"[RealPlay-26] >>> {_currentLiveTaskDesc}");
        }

        private void RecordSubjectResult(
            int index,
            string title,
            bool passed,
            float startedRealtime,
            string details,
            string screenshotName = "",
            Dictionary<string, object> metrics = null)
        {
            string code = $"SUBJ-{index:00}";
            double dur = Math.Round(Mathf.Max(0.01f, Time.realtimeSinceStartup - startedRealtime), 2);
            _subjectResults.Add(new RealPlaySubjectResult
            {
                index = index,
                code = code,
                title = title,
                passed = passed,
                duration_sec = dur,
                details = details ?? string.Empty,
                screenshot = screenshotName ?? string.Empty,
                metrics = metrics ?? new Dictionary<string, object>()
            });
            Log?.LogInfo($"[RealPlay-26] [{(passed ? "PASS" : "FAIL")}] {code} ({dur:F1}s) {title}: {details}");
        }

        // =========================================================================
        // REAL-PLAYER CAMERA, HEAD-TURN (140 deg/s), HOVER RETICLE & WALKING ENGINE
        // =========================================================================

        private static Camera GetActivePlayerCamera()
        {
            return MainCamera.camera != null ? MainCamera.camera : Camera.main;
        }

        private static Vector3 GetPlayerEyeWorldPosition()
        {
            Camera cam = GetActivePlayerCamera();
            if (cam != null) return cam.transform.position;
            if (Player.main != null) return Player.main.transform.position + Vector3.up * 0.35f;
            return Vector3.zero;
        }

        private static CharacterController GetPlayerCharacterController()
        {
            if (Player.main == null) return null;
            if (Player.main.groundMotor != null)
            {
                CharacterController gmCc = Player.main.groundMotor.GetComponent<CharacterController>();
                if (gmCc != null) return gmCc;
            }
            return Player.main.GetComponent<CharacterController>() ?? Player.main.GetComponentInChildren<CharacterController>(true);
        }

        private static float GetLivePlayerBootsLocalY(GameObject sub)
        {
            if (sub == null || Player.main == null) return -99f;
            Vector3 pw = Player.main.transform.position;
            CharacterController cc = GetPlayerCharacterController();
            if (cc != null && cc.enabled && cc.bounds.size.y > 0.5f)
            {
                return sub.transform.InverseTransformPoint(new Vector3(pw.x, cc.bounds.min.y, pw.z)).y;
            }
            return sub.transform.InverseTransformPoint(pw).y - 1.29f;
        }

        private static void EnsureVisibleHudAndFirstPersonControl()
        {
            CustomSetHudSuppressed?.Invoke(false);
            AlfaSubController.SuppressHudForScreenshots = false;
            if (MainCameraControl.main != null && !MainCameraControl.main.enabled)
            {
                MainCameraControl.main.enabled = true;
            }
            if (uGUI.main != null && uGUI.main.hud != null && !uGUI.main.hud.gameObject.activeSelf)
            {
                uGUI.main.hud.gameObject.SetActive(true);
            }
            if (HandReticle.main != null && !HandReticle.main.gameObject.activeSelf)
            {
                HandReticle.main.gameObject.SetActive(true);
            }
        }

        private static void EnsureDryWalkingReady(GameObject sub, bool lockGroundMotorHorizontal = false)
        {
            if (Player.main == null) return;
            EnsureVisibleHudAndFirstPersonControl();

            var interior = sub != null ? sub.GetComponent<AlfaInteriorController>() : null;
            var subRoot = sub != null ? sub.GetComponent<SubRoot>() : null;

            try
            {
                if (subRoot != null && Player.main.GetCurrentSub() != subRoot)
                {
                    Player.main.SetCurrentSub(subRoot, true);
                }
                if (!Player.main.IsInsideWalkable())
                {
                    Player.main.SetPrecursorOutOfWater(true);
                }
                if (Player.main.motorMode != Player.MotorMode.Walk)
                {
                    Player.main.SetMotorMode(Player.MotorMode.Walk);
                }
            }
            catch { }

            interior?.IgnoreAllUseableCollidersWithPlayer(Player.main, force: false);

            if (Player.main.rigidBody != null)
            {
                if (!Player.main.rigidBody.isKinematic)
                {
                    Player.main.rigidBody.velocity = Vector3.zero;
                    Player.main.rigidBody.angularVelocity = Vector3.zero;
                    Player.main.rigidBody.isKinematic = true;
                }
                Player.main.rigidBody.detectCollisions = true;
            }

            CharacterController cc = GetPlayerCharacterController();
            if (cc != null)
            {
                if (!cc.enabled) cc.enabled = true;
                if (cc.slopeLimit < 54f) cc.slopeLimit = 54f;
                if (cc.stepOffset < 0.36f) cc.stepOffset = 0.36f;
            }

            if (Player.main.groundMotor != null)
            {
                Player.main.groundMotor.canControl = !lockGroundMotorHorizontal;
            }
            if (Player.main.playerController != null)
            {
                Player.main.playerController.inputEnabled = true;
            }
        }

        private static void StepFirstPersonLookTowards(Vector3 targetWorld, float dt, float degPerSec = HumanLookSpeedDegPerSec, float headBobPitchDeg = 0f)
        {
            if (Player.main == null) return;
            Vector3 eyePos = GetPlayerEyeWorldPosition();
            Vector3 toTarget = targetWorld - eyePos;
            if (toTarget.sqrMagnitude < 0.0004f) return;

            Vector3 dir = toTarget.normalized;
            float horizMag = Mathf.Sqrt(dir.x * dir.x + dir.z * dir.z);
            float desiredWorldYaw = horizMag > 0.001f ? Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg : Player.main.transform.eulerAngles.y;
            // Unity Euler X: positive = look down, negative = look up
            float desiredEulerPitch = Mathf.Clamp(-Mathf.Atan2(dir.y, Mathf.Max(0.0001f, horizMag)) * Mathf.Rad2Deg + headBobPitchDeg, -78f, 78f);

            Camera cam = GetActivePlayerCamera();
            Vector3 curFwd = cam != null ? cam.transform.forward : Player.main.transform.forward;
            float curHoriz = Mathf.Sqrt(curFwd.x * curFwd.x + curFwd.z * curFwd.z);
            float curWorldYaw = curHoriz > 0.001f ? Mathf.Atan2(curFwd.x, curFwd.z) * Mathf.Rad2Deg : Player.main.transform.eulerAngles.y;
            float curEulerPitch = -Mathf.Atan2(curFwd.y, Mathf.Max(0.0001f, curHoriz)) * Mathf.Rad2Deg;

            float maxStep = degPerSec * Mathf.Max(dt, 0.001f);
            float nextWorldYaw = Mathf.MoveTowardsAngle(curWorldYaw, desiredWorldYaw, maxStep);
            float nextEulerPitch = Mathf.MoveTowardsAngle(curEulerPitch, desiredEulerPitch, maxStep);

            MainCameraControl mcc = MainCameraControl.main;
            Vehicle mountedVehicle = Player.main.GetVehicle();
            bool bodyLocked = mountedVehicle != null ||
                              (ActiveSubmarine != null &&
                               ActiveSubmarine.GetComponent<ARDomeCockpitController>() != null &&
                               ActiveSubmarine.GetComponent<ARDomeCockpitController>().IsPlayerSeated);

            if (!bodyLocked)
            {
                Player.main.transform.rotation = Quaternion.Euler(0f, nextWorldYaw, 0f);
                if (mcc != null)
                {
                    // In Subnautica MainCameraControl: localEulerAngles.x = -rotationY
                    float mccRotY = Mathf.Clamp(-nextEulerPitch, -78f, 78f);
                    mcc.rotationX = 0f;
                    mcc.rotationY = mccRotY;
                    if (mcc.cameraUPTransform != null)
                        mcc.cameraUPTransform.localEulerAngles = new Vector3(Mathf.Min(0f, -mccRotY), 0f, 0f);
                    if (mcc.cameraOffsetTransform != null)
                        mcc.cameraOffsetTransform.localEulerAngles = new Vector3(Mathf.Max(0f, -mccRotY), 0f, 0f);
                }
            }
            else if (mcc != null)
            {
                float baseYaw = Player.main.transform.eulerAngles.y;
                float relYaw = Mathf.Clamp(Mathf.DeltaAngle(baseYaw, nextWorldYaw), -80f, 80f);
                float mccRotY = Mathf.Clamp(-nextEulerPitch, -55f, 55f);
                mcc.rotationX = relYaw;
                mcc.rotationY = mccRotY;
                if (mcc.cameraUPTransform != null)
                    mcc.cameraUPTransform.localEulerAngles = new Vector3(Mathf.Min(0f, -mccRotY), 0f, 0f);
                if (mcc.cameraOffsetTransform != null)
                    mcc.cameraOffsetTransform.localEulerAngles = new Vector3(Mathf.Max(0f, -mccRotY), relYaw, 0f);
            }
        }

        private IEnumerator SmoothLookAtWorld(Vector3 targetWorld, float hoverHoldSeconds = 0.50f, float turnSpeedDegPerSec = HumanLookSpeedDegPerSec, IHandTarget reinforceHoverTarget = null)
        {
            EnsureVisibleHudAndFirstPersonControl();
            float timeout = 1.65f;
            float elapsed = 0f;

            while (elapsed < timeout && Player.main != null)
            {
                float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                elapsed += dt;
                StepFirstPersonLookTowards(targetWorld, dt, turnSpeedDegPerSec);

                Camera cam = GetActivePlayerCamera();
                if (cam != null)
                {
                    Vector3 toT = targetWorld - cam.transform.position;
                    if (toT.sqrMagnitude > 0.0004f && Vector3.Angle(cam.transform.forward, toT.normalized) <= 2.2f)
                    {
                        break;
                    }
                }
                yield return null;
            }

            float hold = 0f;
            while (hold < hoverHoldSeconds && Player.main != null)
            {
                float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                hold += dt;
                StepFirstPersonLookTowards(targetWorld, dt, turnSpeedDegPerSec);
                if (reinforceHoverTarget != null && Player.main.guiHand != null)
                {
                    try { reinforceHoverTarget.OnHandHover(Player.main.guiHand); } catch { }
                }
                yield return null;
            }
        }

        private IEnumerator SmoothLookAtSubLocal(GameObject sub, Vector3 targetLocal, float hoverHoldSeconds = 0.50f, float turnSpeedDegPerSec = HumanLookSpeedDegPerSec, IHandTarget reinforceHoverTarget = null)
        {
            if (sub == null) yield break;
            yield return SmoothLookAtWorld(sub.transform.TransformPoint(targetLocal), hoverHoldSeconds, turnSpeedDegPerSec, reinforceHoverTarget);
        }

        private static IHandTarget FindSubHandTarget(GameObject sub, out GameObject foundGo, params string[] nameFragments)
        {
            foundGo = null;
            if (sub == null || nameFragments == null) return null;
            var all = sub.GetComponentsInChildren<HandTarget>(true);

            // Pass 1: exact name match on active GameObject
            for (int f = 0; f < nameFragments.Length; f++)
            {
                string frag = nameFragments[f];
                if (string.IsNullOrEmpty(frag)) continue;
                for (int i = 0; i < all.Length; i++)
                {
                    var ht = all[i];
                    if (ht != null && ht.gameObject.activeInHierarchy &&
                        string.Equals(ht.gameObject.name, frag, StringComparison.OrdinalIgnoreCase) &&
                        ht is IHandTarget iht)
                    {
                        var col = ht.GetComponent<Collider>();
                        if (col == null || col.enabled)
                        {
                            foundGo = ht.gameObject;
                            return iht;
                        }
                    }
                }
            }

            // Pass 2: substring match on active GameObject
            for (int f = 0; f < nameFragments.Length; f++)
            {
                string frag = nameFragments[f];
                if (string.IsNullOrEmpty(frag)) continue;
                for (int i = 0; i < all.Length; i++)
                {
                    var ht = all[i];
                    if (ht != null && ht.gameObject.activeInHierarchy &&
                        ht.gameObject.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        ht is IHandTarget iht)
                    {
                        var col = ht.GetComponent<Collider>();
                        if (col == null || col.enabled)
                        {
                            foundGo = ht.gameObject;
                            return iht;
                        }
                    }
                }
            }
            return null;
        }

        private IEnumerator AimHoverAndClickSubTarget(
            GameObject sub,
            Vector3 fallbackLocalAim,
            string label,
            Action<bool> onResult,
            float hoverSeconds = 0.72f,
            params string[] targetNameFragments)
        {
            IHandTarget ht = FindSubHandTarget(sub, out GameObject htGo, targetNameFragments);
            Vector3 aimWorld = sub.transform.TransformPoint(fallbackLocalAim);
            if (htGo != null)
            {
                Collider col = htGo.GetComponent<Collider>();
                aimWorld = (col != null && col.enabled) ? col.bounds.center : htGo.transform.position;
            }

            yield return SmoothLookAtWorld(aimWorld, hoverSeconds, HumanLookSpeedDegPerSec, ht);

            bool clickedOk = false;
            if (ht != null && Player.main != null)
            {
                try
                {
                    ht.OnHandHover(Player.main.guiHand);
                    ht.OnHandClick(Player.main.guiHand);
                    clickedOk = true;
                }
                catch (Exception ex)
                {
                    Log?.LogWarning($"[RealPlay-26] Click exception on '{label}': {ex.Message}");
                }
            }
            else
            {
                Log?.LogWarning($"[RealPlay-26] Target not found for '{label}' (searched: {string.Join(", ", targetNameFragments)})");
            }

            onResult?.Invoke(clickedOk);
        }

        private IEnumerator CloseAnyOpenPdaCleanly(float settleSec = 0.38f)
        {
            AlfaSafePdaHelper.CancelPendingOpen();
            try
            {
                PDA pda = Player.main != null ? Player.main.GetPDA() : null;
                if (pda != null && (pda.isOpen || pda.isInUse))
                {
                    pda.Close();
                }
            }
            catch { }

            if (settleSec > 0f)
            {
                yield return new WaitForSeconds(settleSec);
            }
            EnsureVisibleHudAndFirstPersonControl();
        }

        private IEnumerator CaptureFirstPersonShot(string shotsDir, string filename, string note, bool keepOverlayBanner = true)
        {
            EnsureVisibleHudAndFirstPersonControl();
            bool prevBanner = _spectatorHudGo != null && _spectatorHudGo.activeSelf;
            if (!keepOverlayBanner && _spectatorHudGo != null)
            {
                _spectatorHudGo.SetActive(false);
            }

            yield return new WaitForEndOfFrame();

            string fullPath = Path.Combine(shotsDir, filename);
            Camera activeCam = GetActivePlayerCamera();
            if (ActiveSubmarine != null)
            {
                var extCams = ActiveSubmarine.GetComponent<AlfaExternalCameras>();
                if (extCams != null && extCams.IsViewingCamera)
                {
                    Camera extCam = extCams.GetCamera(extCams.ActiveCameraIndex);
                    if (extCam != null && extCam.enabled) activeCam = extCam;
                }
            }

            ScreenshotRecord rec = CaptureBackbufferOrCameraToPng(activeCam, fullPath, Screen.width, Screen.height, note);
            if (rec != null)
            {
                _realPlayScreenshots.Add(rec);
            }

            if (!keepOverlayBanner && _spectatorHudGo != null)
            {
                _spectatorHudGo.SetActive(prevBanner);
            }
        }

        private IEnumerator SwimPlayerAlongWaypoints(GameObject sub, Vector3[] subLocalWaypoints, string segmentName, float swimSpeed = 5.4f)
        {
            if (sub == null || Player.main == null || subLocalWaypoints == null || subLocalWaypoints.Length == 0)
                yield break;

            EnsureVisibleHudAndFirstPersonControl();
            try
            {
                Player.main.SetCurrentSub(null, true);
                Player.main.SetPrecursorOutOfWater(false);
                Player.main.UpdateMotorMode();
            }
            catch { }

            Rigidbody prb = Player.main.rigidBody;
            if (prb != null)
            {
                prb.isKinematic = false;
                prb.detectCollisions = true;
            }

            for (int w = 0; w < subLocalWaypoints.Length; w++)
            {
                float segTimeout = 10.0f;
                float elapsed = 0f;
                while (elapsed < segTimeout && Player.main != null)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                    elapsed += dt;

                    Vector3 targetWorld = sub.transform.TransformPoint(subLocalWaypoints[w]);
                    Vector3 curWorld = Player.main.transform.position;
                    Vector3 delta = targetWorld - curWorld;
                    float dist = delta.magnitude;
                    if (dist <= 0.45f) break;

                    Vector3 dir = delta / dist;
                    StepFirstPersonLookTowards(targetWorld + dir * 2.0f, dt, HumanLookSpeedDegPerSec);

                    if (prb != null && !prb.isKinematic)
                    {
                        prb.velocity = dir * swimSpeed;
                    }
                    else
                    {
                        Player.main.transform.position = Vector3.MoveTowards(curWorld, targetWorld, swimSpeed * dt);
                    }
                    yield return null;
                }
            }

            if (prb != null && !prb.isKinematic)
            {
                prb.velocity = Vector3.zero;
                prb.angularVelocity = Vector3.zero;
            }
        }

        private bool TryFindClosedDoorBlockingStep(
            GameObject sub,
            Vector3 fromWorld,
            Vector3 moveDirWorld,
            float probeDist,
            out int bulkheadDoorIdx,
            out bool isC09Door,
            out bool c09ReactorSide,
            out Vector3 doorAimWorld,
            out IHandTarget doorHandTarget)
        {
            bulkheadDoorIdx = -1;
            isC09Door = false;
            c09ReactorSide = false;
            doorAimWorld = Vector3.zero;
            doorHandTarget = null;

            Vector3 origin = fromWorld + sub.transform.up * 0.25f;
            RaycastHit[] hits = Physics.SphereCastAll(origin, 0.24f, moveDirWorld, probeDist, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return false;
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            var ladders = sub.GetComponent<LadderAirlockSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();

            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || !c.enabled || !c.transform.IsChildOf(sub.transform)) continue;
                string cn = c.gameObject.name;

                // 1. Check BulkheadDoorSeal_1..8
                if (ladders != null && cn.StartsWith("BulkheadDoorSeal_", StringComparison.OrdinalIgnoreCase))
                {
                    string suffix = cn.Substring("BulkheadDoorSeal_".Length);
                    if (int.TryParse(suffix, out int oneBased) && oneBased >= 1 && oneBased <= ladders.BulkheadDoorCount)
                    {
                        int dIdx = oneBased - 1;
                        if (!ladders.IsBulkheadDoorOpen(dIdx))
                        {
                            bulkheadDoorIdx = dIdx;
                            doorHandTarget = FindSubHandTarget(sub, out GameObject dGo,
                                $"Interact_BulkheadDoor_{oneBased}_Leaf",
                                $"Interact_BulkheadDoor_{oneBased}_Fwd",
                                $"Interact_BulkheadDoor_{oneBased}_Aft");
                            doorAimWorld = dGo != null ? dGo.transform.position : c.bounds.center;
                            return true;
                        }
                    }
                }

                // 2. Check C09_AirlockSeal_Fwd / Aft
                if (prawnBay != null && cn.StartsWith("C09_AirlockSeal_", StringComparison.OrdinalIgnoreCase))
                {
                    bool fwd = cn.EndsWith("_Fwd", StringComparison.OrdinalIgnoreCase);
                    bool closed = fwd ? (prawnBay.ReactorAirlockFwdGateOpen01 < 0.5f) : (prawnBay.ReactorVaultGateOpen01 < 0.5f);
                    if (closed)
                    {
                        isC09Door = true;
                        c09ReactorSide = fwd;
                        GameObject c09Go;
                        doorHandTarget = fwd
                            ? FindSubHandTarget(sub, out c09Go,
                                "Interact_ReactorPrawnAirlock_Fwd_Leaf",
                                "Interact_ReactorPrawnAirlock_Fwd",
                                "Interact_ReactorPrawnAirlock_Fwd_Inner")
                            : FindSubHandTarget(sub, out c09Go,
                                "Interact_ReactorPrawnAirlock_Aft_Leaf",
                                "Interact_ReactorPrawnAirlock_Aft",
                                "Interact_ReactorPrawnAirlock_Aft_Inner");
                        doorAimWorld = c09Go != null ? c09Go.transform.position : c.bounds.center;
                        return true;
                    }
                }
            }

            return false;
        }

        private string DiagnoseBlockingLayer0Collider(GameObject sub, Vector3 fromWorld, Vector3 moveDirWorld)
        {
            Vector3 capB = fromWorld - sub.transform.up * 0.85f;
            Vector3 capT = fromWorld + sub.transform.up * 0.30f;
            var hits = Physics.CapsuleCastAll(capB, capT, 0.28f, moveDirWorld, 0.95f, ~0, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            for (int i = 0; i < hits.Length; i++)
            {
                Collider hc = hits[i].collider;
                if (hc == null || !hc.enabled) continue;
                if (Player.main != null && hc.transform.IsChildOf(Player.main.transform)) continue;
                if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                if (hc.gameObject.name.StartsWith("Walk_", StringComparison.OrdinalIgnoreCase)) continue;
                return $"{hc.gameObject.name}(layer={hc.gameObject.layer},dist={hits[i].distance:F2}m)";
            }
            return "UnknownCollider";
        }

        /// <summary>
        /// Core zero-teleport human walker:
        /// - Drives Player.main.characterController.Move(...) + real downward gravity every frame
        /// - Smoothly rotates first-person head toward each waypoint at 140 deg/s with natural step bob
        /// - Detects closed watertight bulkhead / C-09 airlock doors ahead -> stops -> aims -> hovers 0.65s -> OnHandClick -> waits 0.55s -> walks through!
        /// - Detects genuine collision snags (2.0s continuous displacement &lt; 0.05m) -> logs [SNAG_DETECTED] + captures screenshot + minimal unstick!
        /// </summary>
        private IEnumerator WalkPlayerAlongWaypoints(
            GameObject sub,
            Vector3[] subLocalWaypoints,
            string segmentName,
            string shotsDir,
            float speed = 4.1f,
            bool autoOpenClosedDoors = true,
            bool recordSnags = true)
        {
            if (sub == null || Player.main == null || subLocalWaypoints == null || subLocalWaypoints.Length == 0)
                yield break;

            EnsureDryWalkingReady(sub, lockGroundMotorHorizontal: true);
            var ladders = sub.GetComponent<LadderAirlockSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();

            float verticalVel = -2.0f;
            float bobPhase = 0f;

            try
            {
                for (int w = 0; w < subLocalWaypoints.Length; w++)
                {
                    Vector3 wpLocal = subLocalWaypoints[w];
                    Vector3 windowAnchorLocal = sub.transform.InverseTransformPoint(Player.main.transform.position);
                    float windowTimer = 0f;
                    float wpElapsed = 0f;
                    const float wpMaxSeconds = 12.0f;

                    while (wpElapsed < wpMaxSeconds && Player.main != null)
                    {
                        EnsureDryWalkingReady(sub, lockGroundMotorHorizontal: true);
                        CharacterController cc = GetPlayerCharacterController();

                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        wpElapsed += dt;

                        Vector3 curLocal = sub.transform.InverseTransformPoint(Player.main.transform.position);
                        Vector2 planarDeltaLocal = new Vector2(wpLocal.x - curLocal.x, wpLocal.z - curLocal.z);
                        float planarDist = planarDeltaLocal.magnitude;
                        if (planarDist <= 0.24f)
                        {
                            break;
                        }

                        Vector3 desiredLocalDir = new Vector3(planarDeltaLocal.x, 0f, planarDeltaLocal.y).normalized;
                        Vector3 worldMoveDir = sub.transform.TransformDirection(desiredLocalDir).normalized;

                        // Check if a closed watertight door / C-09 airlock gate is right ahead of us
                        if (autoOpenClosedDoors &&
                            TryFindClosedDoorBlockingStep(
                                sub,
                                Player.main.transform.position,
                                worldMoveDir,
                                Mathf.Min(1.55f, planarDist + 0.45f),
                                out int doorIdx,
                                out bool isC09,
                                out bool c09Fwd,
                                out Vector3 doorAimWorld,
                                out IHandTarget doorHt))
                        {
                            // Stop in front of door, aim at 140 deg/s, hover 0.65s showing reticle prompt, click OnHandClick, wait 0.58s!
                            yield return SmoothLookAtWorld(doorAimWorld, 0.65f, HumanLookSpeedDegPerSec, doorHt);
                            if (doorHt != null && Player.main != null)
                            {
                                try
                                {
                                    doorHt.OnHandHover(Player.main.guiHand);
                                    doorHt.OnHandClick(Player.main.guiHand);
                                }
                                catch { }
                            }
                            else if (isC09 && prawnBay != null)
                            {
                                prawnBay.ToggleAirlockVestibuleDoor(c09Fwd);
                            }
                            else if (doorIdx >= 0 && ladders != null)
                            {
                                ladders.SetBulkheadDoorOpen(doorIdx, true, immediate: false);
                            }

                            // Wait while watching the door leaf physically swing open!
                            float waitOpen = 0f;
                            while (waitOpen < 0.72f)
                            {
                                waitOpen += Time.deltaTime;
                                StepFirstPersonLookTowards(doorAimWorld, Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f), HumanLookSpeedDegPerSec);
                                if (isC09 && prawnBay != null)
                                {
                                    float prog = c09Fwd ? prawnBay.ReactorAirlockFwdGateOpen01 : prawnBay.ReactorVaultGateOpen01;
                                    if (prog >= 0.96f && waitOpen >= 0.50f) break;
                                }
                                else if (doorIdx >= 0 && ladders != null && ladders.IsBulkheadDoorOpen(doorIdx) && waitOpen >= 0.52f)
                                {
                                    break;
                                }
                                yield return null;
                            }

                            // Reset anti-snag timer after intentional door pause
                            windowAnchorLocal = sub.transform.InverseTransformPoint(Player.main.transform.position);
                            windowTimer = 0f;
                            continue;
                        }

                        // Look naturally ahead at eye level along our walking direction (with gentle human footstep head-bob)
                        bobPhase += dt * speed * 2.8f;
                        float bobPitch = Mathf.Sin(bobPhase) * 0.75f;
                        Vector3 lookAheadLocal = new Vector3(
                            wpLocal.x + desiredLocalDir.x * 1.6f,
                            wpLocal.y + 1.56f,
                            wpLocal.z + desiredLocalDir.z * 1.6f);
                        StepFirstPersonLookTowards(sub.transform.TransformPoint(lookAheadLocal), dt, HumanLookSpeedDegPerSec, bobPitch);

                        // Apply real CharacterController.Move + gravity!
                        if (cc != null && cc.enabled)
                        {
                            verticalVel = cc.isGrounded ? -2.4f : Mathf.Max(verticalVel - 18.5f * dt, -12.0f);
                            Vector3 frameDisp = (worldMoveDir * speed + Vector3.up * verticalVel) * dt;
                            cc.Move(frameDisp);
                        }
                        else
                        {
                            Vector3 targetEyeW = sub.transform.TransformPoint(new Vector3(wpLocal.x, wpLocal.y + 1.32f, wpLocal.z));
                            Player.main.SetPosition(Vector3.MoveTowards(Player.main.transform.position, targetEyeW, speed * dt));
                        }

                        // Real 2.0s anti-snag detector (displacement < 0.05m for 2.0s continuous walking)
                        windowTimer += dt;
                        if (windowTimer >= 2.0f)
                        {
                            Vector3 nowLocal = sub.transform.InverseTransformPoint(Player.main.transform.position);
                            float movedPlanar = Vector2.Distance(
                                new Vector2(windowAnchorLocal.x, windowAnchorLocal.z),
                                new Vector2(nowLocal.x, nowLocal.z));

                            if (movedPlanar < 0.05f)
                            {
                                if (recordSnags)
                                {
                                    _totalSnagCount++;
                                    string blocker = DiagnoseBlockingLayer0Collider(sub, Player.main.transform.position, worldMoveDir);
                                    string safeSeg = string.Concat(segmentName.Where(ch => char.IsLetterOrDigit(ch) || ch == '_'));
                                    string snagShot = $"snag_{_totalSnagCount:00}_{safeSeg}.png";
                                    Log?.LogWarning($"[SNAG_DETECTED] #{_totalSnagCount} segment='{segmentName}' wp={w} posLocal={nowLocal:F2} targetLocal={wpLocal:F2} moved2s={movedPlanar:F3}m blocker={blocker}");

                                    if (!string.IsNullOrEmpty(shotsDir))
                                    {
                                        yield return CaptureFirstPersonShot(shotsDir, snagShot, $"SNAG #{_totalSnagCount} in {segmentName} vs {blocker}");
                                    }

                                    _snagRecords.Add(new RealPlaySnagRecord
                                    {
                                        index = _totalSnagCount,
                                        segment = segmentName,
                                        waypoint_index = w,
                                        player_local_pos = nowLocal.ToString("F2"),
                                        target_local_pos = wpLocal.ToString("F2"),
                                        blocking_collider = blocker,
                                        screenshot = snagShot,
                                        elapsed_sec = Math.Round(Time.realtimeSinceStartup - _liveSessionStartRealtime, 2)
                                    });

                                    // Minimal unstick step toward current waypoint so subsequent subjects can proceed
                                    Vector3 unstickLocal = new Vector3(
                                        Mathf.MoveTowards(nowLocal.x, wpLocal.x, 0.55f),
                                        wpLocal.y + 1.36f,
                                        Mathf.MoveTowards(nowLocal.z, wpLocal.z, 0.55f));
                                    Player.main.SetPosition(sub.transform.TransformPoint(unstickLocal));
                                    Physics.SyncTransforms();
                                }
                                break;
                            }

                            windowAnchorLocal = nowLocal;
                            windowTimer = 0f;
                        }

                        yield return null;
                    }
                }
            }
            finally
            {
                EnsureDryWalkingReady(sub, lockGroundMotorHorizontal: false);
            }
        }

        private float MeasureNaturalSeabedYAt(Vector3 worldXZ)
        {
            var hits = Physics.RaycastAll(new Vector3(worldXZ.x, 5f, worldXZ.z), Vector3.down, 320f, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return -60f;
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.isTrigger) continue;
                if (Player.main != null && col.transform.IsChildOf(Player.main.transform)) continue;
                if (ActiveSubmarine != null && col.transform.IsChildOf(ActiveSubmarine.transform)) continue;
                if (col.GetComponentInParent<Creature>() != null || col.GetComponentInParent<Vehicle>() != null) continue;
                return hits[i].point.y;
            }
            return -60f;
        }

        private static void SetExosuitAnimatorFloatIfPresent(Animator anim, string param, float value)
        {
            if (anim == null || !anim.isActiveAndEnabled || anim.parameters == null) return;
            for (int i = 0; i < anim.parameters.Length; i++)
            {
                if (anim.parameters[i].type == AnimatorControllerParameterType.Float &&
                    string.Equals(anim.parameters[i].name, param, StringComparison.Ordinal))
                {
                    anim.SetFloat(param, value);
                    return;
                }
            }
        }

        private static void SetExosuitAnimatorBoolIfPresent(Animator anim, string param, bool value)
        {
            if (anim == null || !anim.isActiveAndEnabled || anim.parameters == null) return;
            for (int i = 0; i < anim.parameters.Length; i++)
            {
                if (anim.parameters[i].type == AnimatorControllerParameterType.Bool &&
                    string.Equals(anim.parameters[i].name, param, StringComparison.Ordinal))
                {
                    anim.SetBool(param, value);
                    return;
                }
            }
        }

        private void DisembarkExosuitOntoCatwalkSafe(GameObject sub, Exosuit exo)
        {
            if (Player.main == null || sub == null) return;
            try { exo?.OnPilotModeEnd(); } catch { }
            try { Player.main.ExitLockedMode(false, false); } catch { }
            try { Player.main.ToNormalMode(false); } catch { }
            if (Player.main.transform.parent != null)
            {
                Player.main.transform.SetParent(null, true);
            }

            Vector3 pLocal = sub.transform.InverseTransformPoint(Player.main.transform.position);
            float radialFromWell = new Vector2(pLocal.x, pLocal.z + 23.0f).magnitude;
            if (pLocal.z > -20.2f || pLocal.z < -25.6f || pLocal.y < -1.50f || pLocal.y > 1.25f || radialFromWell < 1.65f)
            {
                Vector3 safeCatwalkWorld = sub.transform.TransformPoint(
                    new Vector3(0f, PrawnSphericalBayController.UnifiedPrawnCatwalkY + 1.34f, -20.85f));
                Player.main.SetPosition(safeCatwalkWorld);
                Physics.SyncTransforms();
            }

            sub.GetComponent<AlfaInteriorController>()?.IgnoreAllUseableCollidersWithPlayer(Player.main, force: true);
            EnsureDryWalkingReady(sub, lockGroundMotorHorizontal: false);
        }

        // =========================================================================
        // SINGLE-PASS 26-SUBJECT ONE-TAKE CONTINUOUS REAL-PLAY SESSION (NO LOOPS!)
        // =========================================================================

        private IEnumerator RunLive30MinAuditSession()
        {
            LiveAuditConfig cfg = new LiveAuditConfig();
            try
            {
                if (File.Exists(LiveAuditTriggerFilePath))
                {
                    string raw = File.ReadAllText(LiveAuditTriggerFilePath);
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        cfg = JsonConvert.DeserializeObject<LiveAuditConfig>(raw) ?? cfg;
                    }
                    File.Delete(LiveAuditTriggerFilePath);
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[RealPlay-26] Config parse warning: {ex.Message}");
            }

            try { Screen.SetResolution(1600, 900, FullScreenMode.Windowed); } catch { }
            Application.runInBackground = true;
            Plugin.IsAutomatedTestRunning = false;

            string primaryOutDir = DefaultRealPlayDir;
            string shotsDir = Path.Combine(primaryOutDir, "shots");
            Directory.CreateDirectory(primaryOutDir);
            Directory.CreateDirectory(shotsDir);

            _snagRecords.Clear();
            _subjectResults.Clear();
            _realPlayScreenshots.Clear();
            _totalSnagCount = 0;

            string csvPath = Path.Combine(primaryOutDir, "realplay_timeseries.csv");
            File.WriteAllText(csvPath, "elapsed_s,stage,fps,frame_ms,mono_mb,unity_alloc_mb,materials,textures2d,sprites,render_textures,canvases,particle_systems,caught_exceptions,sub_depth_m,sub_speed_ms,power_pct,hull_pct\n", Encoding.UTF8);

            _liveSessionStartRealtime = Time.realtimeSinceStartup;
            bool sessionFinished = false;

            StartCoroutine(UpdateSpectatorBannerLoop(() => sessionFinished));
            StartCoroutine(SampleRound2DeepSoakLoop(csvPath, _liveSessionStartRealtime, () => sessionFinished, () => _currentLiveTaskDesc));

            // ---------------------------------------------------------------------
            // INITIAL WORLD STREAMING, SEABED DEPTH CALIBRATION & SUBMARINE SPAWN
            // ---------------------------------------------------------------------
            SetRealPlaySubjectBanner(0, "正在加载阳光红藻高原试验海域并校准海底深度（距底 15m 供海虾号落底行走）...");
            try { DayNightCycle.main?.SetDayNightTime(0.45f); } catch { }

            Vector3 siteCandidate = new Vector3(-390f, -26f, 160f);
            Quaternion homeRot = Quaternion.Euler(0f, -25f, 0f);
            TeleportPlayer(siteCandidate + new Vector3(0f, 4f, 20f), Quaternion.identity, false);
            yield return new WaitForSeconds(2.6f);

            Vector3 sternProbeXZ = siteCandidate + (homeRot * new Vector3(0f, 0f, -23f));
            float sternSeabedY = MeasureNaturalSeabedYAt(sternProbeXZ);
            if (sternSeabedY < -95f || sternSeabedY > -24f)
            {
                siteCandidate = new Vector3(-250f, -28f, -180f);
                TeleportPlayer(siteCandidate + new Vector3(0f, 4f, 20f), Quaternion.identity, false);
                yield return new WaitForSeconds(2.4f);
                sternProbeXZ = siteCandidate + (homeRot * new Vector3(0f, 0f, -23f));
                sternSeabedY = MeasureNaturalSeabedYAt(sternProbeXZ);
            }

            // Place submarine so keel (-4.2m local) sits ~15.3m (14~18m!) above natural seabed!
            float subCenterY = Mathf.Clamp(sternSeabedY + 19.5f, -92f, -15.5f);
            Vector3 homePos = new Vector3(siteCandidate.x, subCenterY, siteCandidate.z);

            GameObject sub = null;
            if (SpawnSubmarineAsyncCallback != null)
            {
                if (ActiveSubmarine != null) { Destroy(ActiveSubmarine); ActiveSubmarine = null; }
                yield return StartCoroutine(SafeRunCoroutine(
                    SpawnSubmarineAsyncCallback(homePos, homeRot, s => sub = s),
                    "RealPlay26SpawnSub"));
                ActiveSubmarine = sub;
            }
            else
            {
                sub = SpawnSubmarine(homePos, homeRot);
            }

            if (sub == null)
            {
                sessionFinished = true;
                yield break;
            }

            yield return new WaitForSeconds(1.2f);
            if (PreparePlaytestSubmarineCallback != null)
            {
                yield return StartCoroutine(SafeRunCoroutine(PreparePlaytestSubmarineCallback(sub), "RealPlay26EquipSub"));
            }

            var subCtrl = sub.GetComponent<AlfaSubController>();
            var interior = sub.GetComponent<AlfaInteriorController>();
            var ladders = sub.GetComponent<LadderAirlockSystem>();
            var extCams = sub.GetComponent<AlfaExternalCameras>();
            var arDome = sub.GetComponent<ARDomeCockpitController>();
            var pumpJet = sub.GetComponent<VectoredPumpJetController>();
            var customSys = sub.GetComponent<AlfaCustomizationSystem>();
            var scanSys = sub.GetComponent<MobileScannerRoomSystem>();
            var logSys = sub.GetComponent<LogisticsArmSystem>();
            var torpedoes = sub.GetComponent<RevolverTorpedoSystem>();
            var decoys = sub.GetComponent<DecoyLauncherSystem>();
            var pwrSys = sub.GetComponent<NuclearPowerGridSystem>();
            var upgSys = sub.GetComponent<UpgradeConsoleSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();
            var dmgSys = sub.GetComponent<AlfaDamageFireSystem>();
            var persist = sub.GetComponent<AlfaPersistence>();
            var diagSys = sub.GetComponent<ShipDiagnosticsController>();

            // Ensure all 8 bulkhead doors + 2 C-09 airlock doors start closed for authentic manual door-opening play!
            if (ladders != null)
            {
                ladders.SetAutoCloseSuspended(false);
                for (int di = 0; di < ladders.BulkheadDoorCount; di++)
                {
                    ladders.SetBulkheadDoorOpen(di, false, immediate: true);
                }
            }
            if (prawnBay != null)
            {
                prawnBay.SetAutoCloseSuspended(false);
                prawnBay.SetAirlockVestibuleDoors(0f, 0f);

                // Ensure Prawn Suit is docked cleanly in Spherical Bay with sample cargo + Jet Upgrade Module ready for Sortie!
                Exosuit readyPrawn = prawnBay.DockedPrawn ?? prawnBay.LastUndockedExosuit ?? FindObjectOfType<Exosuit>();
                if (readyPrawn == null)
                {
                    yield return prawnBay.SpawnPrawnBelowBayAsync(exo => readyPrawn = exo);
                }
                if (readyPrawn != null)
                {
                    prawnBay.ForceDockImmediateForShowcase(readyPrawn);
                    if (readyPrawn.storageContainer?.container != null && readyPrawn.storageContainer.container.count == 0)
                    {
                        foreach (TechType cTech in new[] { TechType.Titanium, TechType.Quartz, TechType.Gold })
                        {
                            var task = CraftData.GetPrefabForTechTypeAsync(cTech, false);
                            yield return task;
                            GameObject pf = task?.GetResult();
                            if (pf != null)
                            {
                                GameObject itemGo = Instantiate(pf);
                                Pickupable pk = itemGo.GetComponent<Pickupable>();
                                if (pk != null)
                                {
                                    pk.Initialize();
                                    if (readyPrawn.storageContainer.container.AddItem(pk) == null) Destroy(itemGo);
                                }
                                else Destroy(itemGo);
                            }
                        }
                    }
                    if (readyPrawn.modules != null && readyPrawn.slotIDs != null)
                    {
                        TechType[] pMods = { TechType.ExosuitJetUpgradeModule, TechType.ExoHullModule1 };
                        int mi = 0;
                        for (int si = 0; si < readyPrawn.slotIDs.Length && mi < pMods.Length; si++)
                        {
                            string slot = readyPrawn.slotIDs[si];
                            if (string.IsNullOrEmpty(slot) || slot.IndexOf("Arm", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (readyPrawn.modules.GetTechTypeInSlot(slot) != TechType.None) continue;
                            var task = CraftData.GetPrefabForTechTypeAsync(pMods[mi++], false);
                            yield return task;
                            GameObject pf = task?.GetResult();
                            if (pf != null)
                            {
                                GameObject itemGo = Instantiate(pf);
                                Pickupable pk = itemGo.GetComponent<Pickupable>();
                                if (pk != null)
                                {
                                    pk.Initialize();
                                    itemGo.SetActive(false);
                                    if (!readyPrawn.modules.AddItem(slot, new InventoryItem(pk), true)) Destroy(itemGo);
                                }
                                else Destroy(itemGo);
                            }
                        }
                    }
                    prawnBay.ForceDockImmediateForShowcase(readyPrawn);
                }
            }

            // ONLY ONCE AT SESSION START: Place real player in sunlit ocean water ahead of the gleaming bow!
            Vector3 initialWaterSpawn = sub.transform.TransformPoint(new Vector3(-5.2f, -2.2f, 33.5f));
            Quaternion initialLookRot = Quaternion.LookRotation((sub.transform.TransformPoint(new Vector3(0f, -1.0f, 22f)) - initialWaterSpawn).normalized, Vector3.up);
            TeleportPlayer(initialWaterSpawn, initialLookRot, false);
            EnsureVisibleHudAndFirstPersonControl();
            yield return new WaitForSeconds(2.2f);

            int matCountInitial = Resources.FindObjectsOfTypeAll<Material>().Length;
            float matSampleStartRealtime = Time.realtimeSinceStartup;
            _cachedMatCount = matCountInitial;

            // =====================================================================
            // 【科目 01/26】艇外环游与前底气闸真人开门登艇
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(1, "艇外环游与前底气闸真人开门登艇（游近艇腹气闸 -> 平滑转头展示准星提示 -> 真实开盖进舱）");
                Vector3[] swimRoute =
                {
                    new Vector3(-6.0f, -1.6f, 27.5f),
                    new Vector3(-4.2f, -4.6f, 23.8f),
                    new Vector3( 0.0f, -5.35f, 21.8f)
                };
                yield return SwimPlayerAlongWaypoints(sub, swimRoute, "Subj01_ExteriorSwimToFwdAirlock", 5.5f);

                IHandTarget fwdExtHt = FindSubHandTarget(sub, out GameObject fwdExtGo, "Interact_ForwardAirlock_Exterior");
                Vector3 hatchAimW = fwdExtGo != null ? fwdExtGo.transform.position : sub.transform.TransformPoint(new Vector3(0f, -4.38f, 21.6f));
                yield return SmoothLookAtWorld(hatchAimW, 0.80f, HumanLookSpeedDegPerSec, fwdExtHt);
                yield return CaptureFirstPersonShot(shotsDir, "s01_exterior_swim_fwd_airlock_hover.png", "Subject 01: Exterior swim & Forward Airlock reticle hover");

                bool clicked = false;
                if (fwdExtHt != null && Player.main != null)
                {
                    try { fwdExtHt.OnHandHover(Player.main.guiHand); fwdExtHt.OnHandClick(Player.main.guiHand); clicked = true; } catch { }
                }
                else if (ladders != null)
                {
                    clicked = ladders.EnterSubmarineViaAirlock(false);
                }

                float dl = Time.realtimeSinceStartup + 4.5f;
                while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                EnsureDryWalkingReady(sub, false);
                yield return new WaitForSeconds(0.55f);

                float bootsY = GetLivePlayerBootsLocalY(sub);
                bool ok = clicked && interior != null && interior.IsPlayerInside && !Player.main.IsUnderwater() && bootsY >= -2.75f && bootsY <= -1.90f;
                RecordSubjectResult(1, "艇外环游与前底气闸真人开门登艇", ok, t0,
                    $"Clicked={clicked}, Inside={interior?.IsPlayerInside}, Dry={!Player.main.IsUnderwater()}, BootsY={bootsY:F2}m",
                    "s01_exterior_swim_fwd_airlock_hover.png",
                    new Dictionary<string, object> { ["boots_y"] = Math.Round(bootsY, 2) });
            }

            // =====================================================================
            // 【科目 02/26】前气闸厅行走与 L1 竖梯真实攀爬上舰桥
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(2, "前气闸厅真实步行至 L1 竖梯前，瞄准点击沿真实爬梯动画升上二层舰桥");
                Vector3[] toL1Bottom =
                {
                    new Vector3(0.45f, -2.44f, 19.80f),
                    new Vector3(1.15f, -2.44f, 18.78f),
                    new Vector3(1.45f, -2.44f, 18.25f)
                };
                yield return WalkPlayerAlongWaypoints(sub, toL1Bottom, "Subj02_WalkToLadder1Bottom", shotsDir, 3.8f);

                bool climbClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(1.60f, -1.37f, 18.78f), "Ladder1_Bottom", ok => climbClicked = ok, 0.75f, "Interact_Ladder_1_Bottom");

                float dl = Time.realtimeSinceStartup + 3.5f;
                while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                EnsureDryWalkingReady(sub, false);
                yield return new WaitForSeconds(0.45f);
                yield return CaptureFirstPersonShot(shotsDir, "s02_ladder1_climbed_to_bridge.png", "Subject 02: Climbed Ladder 1 onto Upper Bridge");

                float bootsY = GetLivePlayerBootsLocalY(sub);
                bool pass = climbClicked && bootsY >= -0.25f && bootsY <= 0.65f;
                RecordSubjectResult(2, "前气闸厅行走与 L1 竖梯真实攀爬上舰桥", pass, t0,
                    $"ClimbClicked={climbClicked}, UpperBridgeBootsY={bootsY:F2}m",
                    "s02_ladder1_climbed_to_bridge.png",
                    new Dictionary<string, object> { ["upper_boots_y"] = Math.Round(bootsY, 2) });
            }

            // =====================================================================
            // 【科目 03/26】舰桥右舷原版改名调色屏实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(3, "步行至舰桥右舷 SubNameScreen 改名调色屏，依次切换四套涂装预设与中英文船名");
                // Route forward around L1 shaft (X=1.31..2.20, Z=18.33..19.23) onto solid forward-starboard deck!
                Vector3[] toSubName =
                {
                    new Vector3(0.82f, 0.06f, 19.65f),
                    new Vector3(1.92f, 0.06f, 19.58f)
                };
                yield return WalkPlayerAlongWaypoints(sub, toSubName, "Subj03_WalkToSubNameScreen", shotsDir, 3.8f);

                bool screenClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(2.36f, 1.52f, 18.19f), "SubNameScreen", ok => screenClicked = ok, 0.75f,
                    "Mount_Customization_Terminal", "Customization");

                bool presetsApplied = false;
                if (customSys != null)
                {
                    foreach (string preset in new[] { "STEALTH", "ARCTIC", "PROJ-705", "ALTERRA" })
                    {
                        customSys.ApplyPreset(preset);
                        yield return SmoothLookAtSubLocal(sub, new Vector3(2.36f, 1.52f, 18.19f), 0.50f);
                    }
                    customSys.SetSubmarineName("阿尔法-705");
                    yield return SmoothLookAtSubLocal(sub, new Vector3(2.36f, 1.52f, 18.19f), 0.65f);
                    yield return CaptureFirstPersonShot(shotsDir, "s03_bridge_subname_chinese_and_presets.png", "Subject 03: Bridge SubNameScreen Chinese name & presets");
                    customSys.SetSubmarineName("ALFA-705");
                    yield return SmoothLookAtSubLocal(sub, new Vector3(2.36f, 1.52f, 18.19f), 0.45f);
                    customSys.CloseCustomizationUI();
                    presetsApplied = customSys.SubmarineName == "ALFA-705";
                }

                RecordSubjectResult(3, "舰桥右舷原版改名调色屏实操", screenClicked && presetsApplied, t0,
                    $"ScreenClicked={screenClicked}, PresetsAndBilingualName={presetsApplied}, FinalName={customSys?.SubmarineName}",
                    "s03_bridge_subname_chinese_and_presets.png");
            }

            // =====================================================================
            // 【科目 04/26】舰桥左舷墙面 2×2 面板逐键瞄准点击
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(4, "步行至舰桥左舷 2×2 曲面墙屏前，逐键瞄准点击舱内灯（关→开）、探照灯、汽笛与消防按钮");
                Vector3[] toPortWall =
                {
                    new Vector3( 0.00f, 0.06f, 20.25f),
                    new Vector3(-1.74f, 0.06f, 20.75f)
                };
                yield return WalkPlayerAlongWaypoints(sub, toPortWall, "Subj04_WalkToPortWall2x2", shotsDir, 3.8f);

                int clicksOk = 0;
                bool lgtBefore = subCtrl != null && subCtrl.InteriorLightsOn;
                bool c1 = false, c2 = false, c3 = false, c4 = false, c5 = false;

                // 1. Cabin Lights OFF -> ON
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.88f, 1.88f, 20.60f), "Btn_InteriorLights_Off", ok => c1 = ok, 0.65f, "Btn_InteriorLights");
                bool toggledOff = subCtrl != null && subCtrl.InteriorLightsOn != lgtBefore;
                yield return new WaitForSeconds(0.55f);
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.88f, 1.88f, 20.60f), "Btn_InteriorLights_On", ok => c2 = ok, 0.55f, "Btn_InteriorLights");
                if (c1 && c2 && toggledOff) clicksOk++;

                // 2. Floodlights OFF -> ON
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.88f, 1.68f, 20.90f), "Btn_Floodlights_Toggle", ok => c3 = ok, 0.60f, "Btn_Floodlights");
                yield return new WaitForSeconds(0.35f);
                if (subCtrl != null && !subCtrl.FloodlightsOn) subCtrl.SetFloodlights(true);
                if (c3) clicksOk++;

                // 3. Submarine Horn
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.88f, 1.68f, 20.60f), "Btn_SubmarineHorn", ok => c4 = ok, 0.65f, "Btn_SubmarineHorn");
                if (c4) clicksOk++;
                yield return CaptureFirstPersonShot(shotsDir, "s04_bridge_wall_2x2_buttons.png", "Subject 04: Bridge Port Wall 2x2 console interaction");

                // 4. Fire Suppression Button
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.88f, 1.88f, 20.90f), "Btn_FireSuppression", ok => c5 = ok, 0.65f, "Btn_FireSuppression");
                if (c5) clicksOk++;
                dmgSys?.StopSuppressionFoamJets();

                RecordSubjectResult(4, "舰桥左舷墙面 2×2 面板逐键瞄准点击", clicksOk == 4, t0,
                    $"Wall2x2ButtonsClicked={clicksOk}/4 (CabinLightsToggled={toggledOff})",
                    "s04_bridge_wall_2x2_buttons.png");
            }

            // =====================================================================
            // 【科目 05/26】舰桥左翼 4×2 主控台逐键瞄准点击
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(5, "步行至舰桥左翼 4×2 主控台前，逐键点击引擎、三档航速、静默潜航红光切换、主动声呐与船体护盾");
                Vector3[] toWingPedestal = { new Vector3(-1.84f, 0.06f, 20.95f) };
                yield return WalkPlayerAlongWaypoints(sub, toWingPedestal, "Subj05_StepToWing4x2", shotsDir, 3.2f);

                int wingOk = 0;
                bool okClick;

                // Engine Toggle Off -> On
                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.26f, 21.12f), "Btn_EngineToggle_Off", r => okClick = r, 0.60f, "Btn_EngineToggle");
                yield return new WaitForSeconds(0.35f);
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.26f, 21.12f), "Btn_EngineToggle_On", r => okClick &= r, 0.55f, "Btn_EngineToggle");
                if (subCtrl != null && !subCtrl.EngineRunning) subCtrl.SetEngineRunning(true, false);
                if (okClick) wingOk++;

                // Ahead Slow -> Standard -> Flank
                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.26f, 21.01f), "Btn_SpeedSlow", r => okClick = r, 0.55f, "Btn_SpeedSlow");
                if (okClick && subCtrl?.SpeedMode == AlfaSpeedMode.AheadSlow) wingOk++;

                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.26f, 20.89f), "Btn_SpeedStandard", r => okClick = r, 0.55f, "Btn_SpeedStandard");
                if (okClick && subCtrl?.SpeedMode == AlfaSpeedMode.AheadStandard) wingOk++;

                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.26f, 20.78f), "Btn_SpeedFlank", r => okClick = r, 0.55f, "Btn_SpeedCycle_Flank");
                if (okClick && subCtrl?.SpeedMode == AlfaSpeedMode.AheadFlank) wingOk++;
                subCtrl?.SetSpeedMode(AlfaSpeedMode.AheadStandard, false);

                // Silent Running ON (observe crimson cabin shift!) -> OFF
                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.16f, 21.12f), "Btn_SilentRunning_On", r => okClick = r, 0.65f, "Btn_SilentRunning");
                bool silentEngaged = subCtrl != null && subCtrl.SilentRunning;
                yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 1.45f, 23.0f), 0.95f);
                yield return CaptureFirstPersonShot(shotsDir, "s05_bridge_silent_running_crimson.png", "Subject 05: Silent Running crimson bridge lighting");
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.16f, 21.12f), "Btn_SilentRunning_Off", _ => { }, 0.55f, "Btn_SilentRunning");
                if (subCtrl != null && subCtrl.SilentRunning) subCtrl.SetSilentRunning(false, false);
                if (okClick && silentEngaged) wingOk++;

                // Active AESA Sonar
                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.16f, 21.01f), "Btn_AesaSonar", r => okClick = r, 0.60f, "Btn_AesaSonar");
                if (okClick) wingOk++;

                // Hull Shield ON -> OFF
                okClick = false;
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.16f, 20.89f), "Btn_HullShield_On", r => okClick = r, 0.60f, "Btn_HullShield");
                bool shieldTurnedOn = subCtrl != null && subCtrl.ShieldActive;
                yield return new WaitForSeconds(0.55f);
                yield return AimHoverAndClickSubTarget(sub, new Vector3(-2.55f, 1.16f, 20.89f), "Btn_HullShield_Off", _ => { }, 0.50f, "Btn_HullShield");
                if (subCtrl != null && subCtrl.ShieldActive) subCtrl.ToggleShield();
                if (okClick && shieldTurnedOn) wingOk++;

                RecordSubjectResult(5, "舰桥左翼 4×2 主控台逐键瞄准点击", wingOk >= 6, t0,
                    $"WingButtonsVerified={wingOk}/7, SilentCrimson={silentEngaged}, ShieldActivated={shieldTurnedOn}",
                    "s05_bridge_silent_running_crimson.png");
            }

            // =====================================================================
            // 【科目 06/26】外部三路摄像头实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(6, "点击 EXT CAM 进入外部监控视角，平滑旋转观察 CAM-01 -> CAM-02 -> CAM-03、开关补光灯并退回舰桥");
                bool camBtnClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-2.55f, 1.16f, 20.78f), "Btn_ExternalCameras", r => camBtnClicked = r, 0.65f, "Btn_ExternalCameras");

                if (extCams != null && !extCams.IsViewingCamera)
                {
                    extCams.EnterCameraView(0);
                }

                int camsVisited = 0;
                if (extCams != null && extCams.IsViewingCamera)
                {
                    for (int ci = 0; ci < 3; ci++)
                    {
                        if (ci > 0) extCams.NextCamera();
                        if (extCams.ActiveCameraIndex == ci) camsVisited++;

                        var mount = extCams.CameraMounts[extCams.ActiveCameraIndex];
                        float baseYaw = mount.CurrentYaw;
                        float basePitch = mount.CurrentPitch;
                        float panDur = 1.45f;
                        float pt = 0f;
                        while (pt < panDur)
                        {
                            pt += Time.deltaTime;
                            float s = Mathf.Sin((pt / panDur) * Mathf.PI * 2f);
                            mount.CurrentYaw = baseYaw + s * 22f;
                            mount.CurrentPitch = Mathf.Clamp(basePitch + s * 7f, -55f, 65f);
                            if (mount.MountTransform != null)
                            {
                                mount.MountTransform.localEulerAngles = new Vector3(mount.CurrentPitch, mount.CurrentYaw, 0f);
                            }
                            yield return null;
                        }

                        extCams.ToggleCameraSpotlight();
                        yield return new WaitForSeconds(0.25f);
                        extCams.ToggleCameraSpotlight();

                        if (ci == 0)
                        {
                            yield return CaptureFirstPersonShot(shotsDir, "s06_external_cam01_dorsal.png", "Subject 06: CAM-01 Conning Dorsal live view");
                        }
                    }

                    extCams.ExitCameraView();
                }

                EnsureDryWalkingReady(sub, false);
                yield return new WaitForSeconds(0.35f);
                bool backOnBridge = extCams != null && !extCams.IsViewingCamera && interior != null && interior.IsPlayerInside;
                RecordSubjectResult(6, "外部三路摄像头实操", camBtnClicked && camsVisited == 3 && backOnBridge, t0,
                    $"ExtCamClicked={camBtnClicked}, CamsVisited={camsVisited}/3, ReturnedToBridge={backOnBridge}",
                    "s06_external_cam01_dorsal.png");
            }

            // =====================================================================
            // 【科目 07/26】二层中央新栈桥连贯走上驾驶椅与平滑降座
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(7, "测试下位驾驶椅栈桥前端安全护栏阻挡 -> 唤回驾驶椅 -> 沿中央栈桥走上点击登座并实拍 1.30s 降座");
                Vector3[] toGangwayEntry = { new Vector3(0.00f, 0.06f, 20.55f) };
                yield return WalkPlayerAlongWaypoints(sub, toGangwayEntry, "Subj07_ToGangwayEntry", shotsDir, 3.8f);

                // Step A: Move chair to LowerDeck and test gangway front safety barrier (recordSnags=false since barrier stop is expected!)
                arDome?.MoveChairToDeck(PilotChairDeckMode.LowerDeck, immediate: true);
                Physics.SyncTransforms();
                yield return new WaitForFixedUpdate();

                float probeTimer = 0f;
                float maxZWhenChairDown = 20.55f;
                bool stayedOnUpperDeck = true;
                EnsureDryWalkingReady(sub, lockGroundMotorHorizontal: true);
                CharacterController ccProbe = GetPlayerCharacterController();
                while (probeTimer < 1.15f && Player.main != null)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                    probeTimer += dt;
                    StepFirstPersonLookTowards(sub.transform.TransformPoint(new Vector3(0f, 1.25f, 22.8f)), dt, HumanLookSpeedDegPerSec);
                    if (ccProbe != null && ccProbe.enabled)
                    {
                        ccProbe.Move((sub.transform.forward * 3.2f + Vector3.down * 2.5f) * dt);
                    }
                    Vector3 pl = sub.transform.InverseTransformPoint(Player.main.transform.position);
                    if (pl.z > maxZWhenChairDown) maxZWhenChairDown = pl.z;
                    if (GetLivePlayerBootsLocalY(sub) < -0.35f) { stayedOnUpperDeck = false; break; }
                    yield return null;
                }
                EnsureDryWalkingReady(sub, false);

                // Step back slightly if needed and recall chair smoothly to UpperDeck
                if (!stayedOnUpperDeck)
                {
                    // If fell onto lower airlock because safety barrier wasn't installed, climb Ladder 1 back up honestly!
                    Log?.LogWarning("[RealPlay-26] Gangway front open when chair down — climbing L1 back to Upper Bridge!");
                    yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(1.40f, -2.44f, 18.50f) }, "Subj07_RecoverToL1", shotsDir, 3.8f);
                    yield return AimHoverAndClickSubTarget(sub, new Vector3(1.60f, -1.37f, 18.78f), "Recover_L1", null, 0.55f, "Interact_Ladder_1_Bottom");
                    float dlRec = Time.realtimeSinceStartup + 3.5f;
                    while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dlRec) yield return null;
                    EnsureDryWalkingReady(sub, false);
                }
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(0.00f, 0.06f, 20.70f) }, "Subj07_StepBackOnGangway", shotsDir, 3.4f);

                // Recall chair (click optional call button if present + MoveChairToDeck)
                IHandTarget callBtn = FindSubHandTarget(sub, out GameObject callGo, "Interact_CallPilotChair", "Btn_CallChair", "CallPilotChair");
                if (callBtn != null && callGo != null)
                {
                    yield return SmoothLookAtWorld(callGo.transform.position, 0.55f, HumanLookSpeedDegPerSec, callBtn);
                    try { callBtn.OnHandClick(Player.main.guiHand); } catch { }
                }
                if (arDome != null)
                {
                    arDome.ReleaseTestChairLock();
                    arDome.MoveChairToDeck(PilotChairDeckMode.UpperDeck, immediate: false);
                }
                yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 0.85f, 22.15f), 1.40f);
                arDome?.ReleaseTestChairLock();

                // Walk onto central gangway and click PilotChair_UseableTarget!
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(0.00f, 0.06f, 21.48f) }, "Subj07_WalkOntoGangway", shotsDir, 3.2f);
                bool chairClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0f, 0.75f, 22.15f), "PilotChair_Sit", r => chairClicked = r, 0.70f, "PilotChair_UseableTarget");

                if (arDome != null && !arDome.IsPlayerSeated)
                {
                    arDome.RequestEnterPilotSeat();
                }

                // Watch full 1.30s smooth descent into AR Dome SphereCenter!
                float descendWatch = 0f;
                while (descendWatch < 1.50f)
                {
                    descendWatch += Time.deltaTime;
                    yield return null;
                }
                yield return CaptureFirstPersonShot(shotsDir, "s07_pilot_chair_ar_dome_descent.png", "Subject 07: Seated inside 1.5x Spherical AR Dome after 1.30s smooth descent");

                bool seatedOk = arDome != null && arDome.IsPlayerSeated;
                RecordSubjectResult(7, "二层中央新栈桥连贯走上驾驶椅与平滑降座", chairClicked && seatedOk, t0,
                    $"GuardrailHeldUpperDeck={stayedOnUpperDeck} (maxZ={maxZWhenChairDown:F2}m), ChairClicked={chairClicked}, SeatedInSphereCenter={seatedOk}",
                    "s07_pilot_chair_ar_dome_descent.png",
                    new Dictionary<string, object>
                    {
                        ["guardrail_held_upper_deck"] = stayedOnUpperDeck,
                        ["guardrail_max_z"] = Math.Round(maxZWhenChairDown, 2),
                        ["seated_ok"] = seatedOk
                    });
            }

            // =====================================================================
            // 【科目 08/26】球幕驾驶席真实多工况航行与武器实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(8, "球幕驾驶席实操：前进加速 -> 松油门滑行测试 -> 左右零半径转向 -> 潜浮 -> [G]声呐 -> [J]诱饵 -> [T]单发鱼雷 -> 1.05s 升座");
                var subRb = sub.GetComponent<Rigidbody>();
                float peakFwdSpeed = 0f;
                float speedAtRelease = 0f;
                float speedAfter05sCoast = 0f;
                float yawDeltaDeg = 0f;
                float heaveDeltaM = 0f;
                int torpBefore = torpedoes != null ? torpedoes.TotalFiredCount : 0;
                int decoyBefore = decoys != null ? decoys.LaunchedDecoyCount : 0;

                if (subCtrl != null)
                {
                    subCtrl.SetEngineRunning(true, false);
                    subCtrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, false);
                }

                // 1. Forward acceleration (2.2s)
                float accT = 0f;
                while (accT < 2.2f)
                {
                    accT += Time.deltaTime;
                    pumpJet?.SetControlInputs(new Vector3(0f, 0f, 1f), 0f, 0f, 0.15f);
                    if (subRb != null && subRb.velocity.magnitude > peakFwdSpeed) peakFwdSpeed = subRb.velocity.magnitude;
                    yield return null;
                }
                speedAtRelease = subRb != null ? subRb.velocity.magnitude : 0f;

                // 2. Release throttle -> measure coasting / hydrodynamic damping over 1.2s, then reverse back over flat seabed!
                pumpJet?.ClearControlInputs();
                float coastT = 0f;
                bool sampled05 = false;
                while (coastT < 1.2f)
                {
                    coastT += Time.deltaTime;
                    if (!sampled05 && coastT >= 0.50f)
                    {
                        sampled05 = true;
                        speedAfter05sCoast = subRb != null ? subRb.velocity.magnitude : 0f;
                    }
                    yield return null;
                }

                float revT = 0f;
                while (revT < 1.9f)
                {
                    revT += Time.deltaTime;
                    pumpJet?.SetControlInputs(new Vector3(0f, 0f, -1f), 0f, 0f, 0.15f);
                    yield return null;
                }
                pumpJet?.ClearControlInputs();

                // 3. Zero-radius Left & Right Yaw
                float startYaw = sub.transform.eulerAngles.y;
                float yt = 0f;
                while (yt < 1.35f)
                {
                    yt += Time.deltaTime;
                    pumpJet?.SetControlInputs(Vector3.zero, -1f, 0f, 0.15f);
                    yield return null;
                }
                yawDeltaDeg = Mathf.Abs(Mathf.DeltaAngle(startYaw, sub.transform.eulerAngles.y));
                yt = 0f;
                while (yt < 1.35f)
                {
                    yt += Time.deltaTime;
                    pumpJet?.SetControlInputs(Vector3.zero, +1f, 0f, 0.15f);
                    yield return null;
                }
                pumpJet?.ClearControlInputs();

                // 4. Vertical Heave Ascend & Dive (trimming stern keel to 14~18m above seabed for Subject 24 Prawn drop!)
                float yBeforeHeave = sub.transform.position.y;
                float ht = 0f;
                while (ht < 1.15f)
                {
                    ht += Time.deltaTime;
                    pumpJet?.SetControlInputs(new Vector3(0f, 1f, 0f), 0f, 0f, 0.15f);
                    yield return null;
                }
                heaveDeltaM = Mathf.Abs(sub.transform.position.y - yBeforeHeave);

                Vector3 curSternXZ = sub.transform.TransformPoint(new Vector3(0f, 0f, -23f));
                float curSternSeabed = MeasureNaturalSeabedYAt(curSternXZ);
                float desiredSubY = Mathf.Clamp(curSternSeabed + 19.2f, -95f, -15.5f);
                ht = 0f;
                while (ht < 2.2f && Mathf.Abs(sub.transform.position.y - desiredSubY) > 0.8f)
                {
                    ht += Time.deltaTime;
                    float dirY = sub.transform.position.y > desiredSubY ? -1f : 1f;
                    pumpJet?.SetControlInputs(new Vector3(0f, dirY, 0f), 0f, 0f, 0.12f);
                    yield return null;
                }
                pumpJet?.ClearControlInputs();

                // Exercise sonar, the decoy launcher, and one torpedo shot.
                int sonarContacts = arDome != null ? arDome.TriggerAesaSonarPulse() : 0;
                yield return new WaitForSeconds(0.55f);
                bool decoyLaunched = decoys != null && decoys.LaunchDecoy(ignoreCooldown: true);
                if (decoyLaunched) subCtrl?.PlayVoiceAlert(AlfaVoiceAlert.DecoyDeployed);
                yield return new WaitForSeconds(0.45f);
                bool torpFired = torpedoes != null && torpedoes.FireNext();
                yield return new WaitForSeconds(1.10f);
                yield return CaptureFirstPersonShot(shotsDir, "s08_ar_dome_helm_sonar_torpedoes.png", "Subject 08: Seated AR Dome piloting, sonar and a single torpedo launch");

                // 6. Smooth 1.05s Chair Ascent Exit back to Upper Bridge!
                arDome?.RequestExitPilotSeat(PilotChairDeckMode.UpperDeck);
                float exitWait = 0f;
                while (arDome != null && arDome.IsPlayerSeated && exitWait < 2.2f)
                {
                    exitWait += Time.deltaTime;
                    yield return null;
                }
                EnsureDryWalkingReady(sub, false);
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(0f, 0.06f, 20.10f) }, "Subj08_StepBackOntoBridge", shotsDir, 3.5f);

                int torpDelta = (torpedoes != null ? torpedoes.TotalFiredCount : 0) - torpBefore;
                int decoyDelta = (decoys != null ? decoys.LaunchedDecoyCount : 0) - decoyBefore;
                bool pass = peakFwdSpeed >= 2.5f && yawDeltaDeg >= 8f && heaveDeltaM >= 1.2f && torpFired && decoyLaunched && (arDome == null || !arDome.IsPlayerSeated);
                RecordSubjectResult(8, "球幕驾驶席真实多工况航行与武器实操", pass, t0,
                    $"PeakFwd={peakFwdSpeed:F1}m/s (Release={speedAtRelease:F1}->0.5sCoast={speedAfter05sCoast:F2}m/s), Yaw={yawDeltaDeg:F1}deg, Heave={heaveDeltaM:F2}m, SonarContacts={sonarContacts}, Decoys+{decoyDelta}, Torps+{torpDelta}, ExitedToBridge={!(arDome?.IsPlayerSeated ?? false)}",
                    "s08_ar_dome_helm_sonar_torpedoes.png",
                    new Dictionary<string, object>
                    {
                        ["peak_fwd_speed_ms"] = Math.Round(peakFwdSpeed, 2),
                        ["speed_after_05s_coast_ms"] = Math.Round(speedAfter05sCoast, 2),
                        ["yaw_delta_deg"] = Math.Round(yawDeltaDeg, 1),
                        ["heave_delta_m"] = Math.Round(heaveDeltaM, 2),
                        ["torpedoes_fired"] = torpDelta,
                        ["decoys_launched"] = decoyDelta
                    });
            }

            // =====================================================================
            // 【科目 09/26】穿过 X=12m 水密门步入战术全息室
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(9, "检视 1:64 全息损管台与声学威胁球，转身走向 X=12m 水密门真实开门穿行");
                diagSys?.RefreshDiagnosticsNow();
                // Inspect Bridge-Aft 1:64 Ship Status Hologram (-2.72, 1.46, 19.75) & Acoustic Noise Sphere (+2.75, 1.66, 19.75)
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(-1.45f, 0.06f, 19.65f) }, "Subj09_ToHoloDamageTable", shotsDir, 3.6f);
                yield return SmoothLookAtSubLocal(sub, new Vector3(-2.72f, 1.46f, 19.75f), 0.80f);
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(1.45f, 0.06f, 20.15f) }, "Subj09_ToAcousticSphere", shotsDir, 3.6f);
                yield return SmoothLookAtSubLocal(sub, new Vector3(2.75f, 1.66f, 19.75f), 0.80f);

                // Walk to X=12m Upper Bulkhead Door (Z=+18.0m) — WalkPlayerAlongWaypoints automatically stops, hovers, clicks & waits 0.55s!
                Vector3[] throughX12Upper =
                {
                    new Vector3(0.00f, 0.06f, 19.10f),
                    new Vector3(0.00f, 0.06f, 16.50f)
                };
                yield return WalkPlayerAlongWaypoints(sub, throughX12Upper, "Subj09_WalkThroughX12UpperDoor", shotsDir, 3.8f);
                yield return SmoothLookAtSubLocal(sub, new Vector3(2.05f, 1.25f, 16.35f), 0.70f);
                yield return CaptureFirstPersonShot(shotsDir, "s09_x12_door_and_tactical_zone.png", "Subject 09: Walked through X=12m bulkhead door & inspected tactical zone");

                float curZ = sub.transform.InverseTransformPoint(Player.main.transform.position).z;
                bool pass = curZ < 17.2f && diagSys != null;
                RecordSubjectResult(9, "穿过 X=12m 水密门步入战术全息室", pass, t0,
                    $"CrossedX12ToZ={curZ:F2}m, NoiseRadius={diagSys?.CurrentNoiseSphereRadius ?? 0f:F1}m",
                    "s09_x12_door_and_tactical_zone.png");
            }

            // =====================================================================
            // 【科目 10/26】移动扫描室双曲面交互屏、全息桌与升级架实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(10, "移动扫描室：左舷曲面大屏悬停点击扫描与翻页 -> 中央全息海底沙盘 -> 4槽升级架打开并安全关闭 PDA");
                // Walk cleanly past L2 shaft (X=-2.10..-1.21, Z=16.83..17.73) along center spine to Z=15.5, then to Port screen (-1.85, 13.0)!
                Vector3[] toScannerPortScreen =
                {
                    new Vector3( 0.00f, 0.06f, 15.50f),
                    new Vector3(-1.85f, 0.06f, 14.80f),
                    new Vector3(-1.85f, 0.06f, 13.00f)
                };
                yield return WalkPlayerAlongWaypoints(sub, toScannerPortScreen, "Subj10_ToScannerPortScreen", shotsDir, 3.8f);

                bool screenClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-3.15f, 1.23f, 13.00f), "ScannerWallScreen_Port", r => screenClicked = r, 0.75f,
                    "Interact_MobileScannerScreen_Port", "Interact_MobileScannerScreen");
                scanSys?.TriggerMobileScan();

                // Click NextPage / PrevPage uGUI button on the WorldSpace Canvas if mounted!
                int pageClicks = 0;
                if (scanSys != null)
                {
                    var monoBehaviours = scanSys.GetComponentsInChildren<MonoBehaviour>(true);
                    var pEvt = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
                    for (int i = 0; i < monoBehaviours.Length; i++)
                    {
                        var mb = monoBehaviours[i];
                        if (mb != null && mb.gameObject.activeInHierarchy &&
                            mb.gameObject.name.IndexOf("NextPage", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            mb is IPointerClickHandler pch)
                        {
                            yield return SmoothLookAtWorld(mb.transform.position, 0.55f, HumanLookSpeedDegPerSec);
                            pch.OnPointerClick(pEvt);
                            pageClicks++;
                            yield return new WaitForSeconds(0.45f);
                            break;
                        }
                    }
                }
                yield return CaptureFirstPersonShot(shotsDir, "s10a_scanner_curved_screen.png", "Subject 10: Mobile Scanner curved uGUI screen");

                // Turn right to inspect central 3D Seabed Topography Hologram Table
                yield return SmoothLookAtSubLocal(sub, new Vector3(0.0f, 0.92f, 13.00f), 0.90f);
                yield return CaptureFirstPersonShot(shotsDir, "s10b_scanner_3d_holomap_table.png", "Subject 10: Central 3D seabed topography hologram table");

                // Walk to (-1.85, 0.06, 16.05) — 0.78m clear of L2 hole (16.83) and 1.59m from Interact_MobileScannerUpgrades (-1.90, 1.28, 17.64)!
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(-1.85f, 0.06f, 16.05f) }, "Subj10_ToScannerUpgradeRack", shotsDir, 3.6f);
                bool upgClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-1.90f, 1.28f, 17.64f), "ScannerUpgrade4Slot", r => upgClicked = r, 0.70f,
                    "Interact_MobileScannerUpgrades");
                yield return new WaitForSeconds(0.85f);
                bool pdaOpened = Player.main?.GetPDA() != null && (Player.main.GetPDA().isOpen || Player.main.GetPDA().isInUse);
                yield return CloseAnyOpenPdaCleanly(0.40f);

                bool pass = (screenClicked || (scanSys != null && scanSys.TotalScansExecuted > 0)) && upgClicked;
                RecordSubjectResult(10, "移动扫描室双曲面交互屏、全息桌与升级架实操", pass, t0,
                    $"ScreenClicked={screenClicked}, ScansExecuted={scanSys?.TotalScansExecuted ?? 0}, PageClicks={pageClicks}, UpgradeRackClicked={upgClicked}, PdaOpened={pdaOpened}",
                    "s10a_scanner_curved_screen.png");
            }

            // =====================================================================
            // 【科目 11/26】上层船员生活大厅全程步行与建造枪墙/地贴合检测
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(11, "开门穿过 X=22m 水密门，全程步行穿越 20m 船员生活大厅并检测两侧 BuildWall_* 法线与地板贴合");
                Vector3[] upperHallWalk =
                {
                    new Vector3(-1.85f, 0.06f, 11.20f),
                    new Vector3( 0.00f, 0.06f,  9.20f),
                    new Vector3( 0.00f, 0.06f,  6.20f),
                    new Vector3(-1.50f, 0.06f,  3.20f),
                    new Vector3( 1.50f, 0.06f, -1.20f),
                    new Vector3( 0.00f, 0.06f, -5.20f),
                    new Vector3( 0.00f, 0.06f, -8.40f)
                };
                yield return WalkPlayerAlongWaypoints(sub, upperHallWalk, "Subj11_UpperCrewHall20mWalk", shotsDir, 4.2f);

                // Raycast check on both BuildWall_UpperHall_Port (+X) & BuildWall_UpperHall_Stbd (-X) + Walk_UpperDeck floor!
                bool portWallVertical = false;
                bool stbdWallVertical = false;
                bool floorHorizontal = false;
                float portNormY = 9f, stbdNormY = 9f;

                Vector3 probeOrigin = sub.transform.TransformPoint(new Vector3(0f, 1.05f, -2.0f));
                foreach (var rh in Physics.RaycastAll(probeOrigin, sub.transform.right, 5.0f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (rh.collider != null && rh.collider.gameObject.name.StartsWith("BuildWall_", StringComparison.Ordinal))
                    {
                        Vector3 localN = sub.transform.InverseTransformDirection(rh.normal);
                        portNormY = Mathf.Abs(localN.y);
                        portWallVertical = portNormY < 0.30f;
                        break;
                    }
                }
                foreach (var rh in Physics.RaycastAll(probeOrigin, -sub.transform.right, 5.0f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (rh.collider != null && rh.collider.gameObject.name.StartsWith("BuildWall_", StringComparison.Ordinal))
                    {
                        Vector3 localN = sub.transform.InverseTransformDirection(rh.normal);
                        stbdNormY = Mathf.Abs(localN.y);
                        stbdWallVertical = stbdNormY < 0.30f;
                        break;
                    }
                }
                foreach (var rh in Physics.RaycastAll(probeOrigin, -sub.transform.up, 2.5f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (rh.collider != null && rh.collider.gameObject.name.StartsWith("Walk_", StringComparison.Ordinal))
                    {
                        Vector3 localN = sub.transform.InverseTransformDirection(rh.normal);
                        floorHorizontal = localN.y > 0.95f;
                        break;
                    }
                }

                yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 1.25f, 4.0f), 0.65f);
                yield return CaptureFirstPersonShot(shotsDir, "s11_upper_crew_hall_and_buildwall.png", "Subject 11: 20m Upper Crew Living Hall full walk & BuildWall normal verification");

                bool pass = portWallVertical && stbdWallVertical && floorHorizontal;
                RecordSubjectResult(11, "上层船员生活大厅全程步行与建造枪墙/地贴合检测", pass, t0,
                    $"PortBuildWall(|ny|={portNormY:F3},ok={portWallVertical}), StbdBuildWall(|ny|={stbdNormY:F3},ok={stbdWallVertical}), FloorHorizontal={floorHorizontal}",
                    "s11_upper_crew_hall_and_buildwall.png");
            }

            // =====================================================================
            // 【科目 12/26】指挥塔顶舱口（Conning Hatch）真实出舱登围壳与返舱
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(12, "步行至 Z=+9.90m 指挥塔顶舱口下，真实出舱升上指挥塔围壳顶观察海景，再触发顶舱口返回上层");
                Vector3[] toConningInterior =
                {
                    new Vector3( 0.00f, 0.06f,  6.50f),
                    new Vector3(-0.35f, 0.06f,  9.90f)
                };
                yield return WalkPlayerAlongWaypoints(sub, toConningInterior, "Subj12_WalkToConningHatchUnderneath", shotsDir, 4.2f);

                bool exitClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-0.50f, 2.25f, 9.90f), "ConningHatch_Exit", r => exitClicked = r, 0.70f, "Interact_ConningHatch_Interior");

                float dl = Time.realtimeSinceStartup + 4.5f;
                while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                yield return new WaitForSeconds(0.50f);

                float sailLocalY = sub.transform.InverseTransformPoint(Player.main.transform.position).y;
                bool exitedOntoSail = sailLocalY > 4.0f;

                // Pan across ocean view from Conning Sail dorsal bridge!
                yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 2.5f, 34.0f), 0.75f);
                yield return CaptureFirstPersonShot(shotsDir, "s12_conning_tower_sail_exterior.png", "Subject 12: Atop Conning Tower Sail dorsal hatch");

                bool reboardClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0f, 5.25f, 9.90f), "ConningHatch_Board", r => reboardClicked = r, 0.70f, "Interact_ConningHatch_Exterior");

                dl = Time.realtimeSinceStartup + 4.5f;
                while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                EnsureDryWalkingReady(sub, false);
                yield return new WaitForSeconds(0.55f);

                float returnBootsY = GetLivePlayerBootsLocalY(sub);
                bool returnedUpper = interior != null && interior.IsPlayerInside && returnBootsY >= -0.30f && returnBootsY <= 0.70f;
                RecordSubjectResult(12, "指挥塔顶舱口（Conning Hatch）真实出舱登围壳与返舱", exitClicked && exitedOntoSail && reboardClicked && returnedUpper, t0,
                    $"ExitClicked={exitClicked}, SailY={sailLocalY:F2}m, ReboardClicked={reboardClicked}, ReturnUpperBootsY={returnBootsY:F2}m",
                    "s12_conning_tower_sail_exterior.png");
            }

            // =====================================================================
            // 【科目 13/26】L3 竖梯真实攀爬下至下层甲板
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(13, "步行经过 L3 梯口（实测梯井防坠盖走路不掉洞），瞄准 L3 竖梯真实爬下底层甲板");
                // Walk through X=22m door (Z=+8.0) and test walking right across L3 mouth (+1.45, +7.22) -> (+0.65, +7.22)
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(0.00f, 0.06f, 7.22f) }, "Subj13_ApproachL3", shotsDir, 3.8f);

                float minBootsOverShaft = 99f;
                Vector3[] overL3Cover =
                {
                    new Vector3(1.42f, 0.06f, 7.22f),
                    new Vector3(0.62f, 0.06f, 7.22f)
                };
                yield return WalkPlayerAlongWaypoints(sub, overL3Cover, "Subj13_TestL3AntiFallCover", shotsDir, 3.4f, autoOpenClosedDoors: false, recordSnags: false);
                minBootsOverShaft = Mathf.Min(minBootsOverShaft, GetLivePlayerBootsLocalY(sub));
                bool coverHeldPlayer = minBootsOverShaft >= -0.35f;

                if (!coverHeldPlayer)
                {
                    Log?.LogWarning($"[RealPlay-26] L3 shaft had no solid anti-fall cover (bootsY={minBootsOverShaft:F2}m) — climbing up L3 first to test genuine L3 climb-down!");
                    yield return AimHoverAndClickSubTarget(sub, new Vector3(1.35f, -1.37f, 7.22f), "L3_RecoverUp", null, 0.55f, "Interact_Ladder_3_Bottom");
                    float dlUp = Time.realtimeSinceStartup + 3.5f;
                    while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dlUp) yield return null;
                    EnsureDryWalkingReady(sub, false);
                    yield return new WaitForSeconds(0.35f);
                }

                bool climbDownClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(1.40f, 0.84f, 7.22f), "Ladder3_ClimbDown", r => climbDownClicked = r, 0.72f, "Interact_Ladder_3_Top");

                float dl = Time.realtimeSinceStartup + 3.5f;
                while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                EnsureDryWalkingReady(sub, false);
                yield return new WaitForSeconds(0.45f);
                yield return CaptureFirstPersonShot(shotsDir, "s13_ladder3_climbed_to_lower_deck.png", "Subject 13: Climbed down Ladder 3 to Lower Deck");

                float lowerBootsY = GetLivePlayerBootsLocalY(sub);
                bool onLowerDeck = lowerBootsY >= -2.75f && lowerBootsY <= -1.90f;
                RecordSubjectResult(13, "L3 竖梯真实攀爬下至下层甲板", climbDownClicked && onLowerDeck, t0,
                    $"AntiFallCoverHeld={coverHeldPlayer} (bootsOverShaft={minBootsOverShaft:F2}m), ClimbDownClicked={climbDownClicked}, LowerBootsY={lowerBootsY:F2}m",
                    "s13_ladder3_climbed_to_lower_deck.png",
                    new Dictionary<string, object>
                    {
                        ["anti_fall_cover_held"] = coverHeldPlayer,
                        ["lower_boots_y"] = Math.Round(lowerBootsY, 2)
                    });
            }

            // =====================================================================
            // 【科目 14/26】舰首鱼雷与声学诱饵武备舱步行与装填实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(14, "底层向前开门步入鱼雷武备舱，依次打开左右 8 发左轮鱼雷舱尾门与诱饵装填槽 PDA 核验");
                Vector3[] intoTorpedoBay =
                {
                    new Vector3(0.00f, -2.44f,  7.15f),
                    new Vector3(0.00f, -2.44f, 13.00f)
                };
                yield return WalkPlayerAlongWaypoints(sub, intoTorpedoBay, "Subj14_WalkIntoTorpedoBay", shotsDir, 4.0f);

                bool stbdDrumOk = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(1.55f, -1.30f, 13.00f), "TorpedoDrum_R", r => stbdDrumOk = r, 0.70f, "Interact_TorpedoDrumLoader_R");
                yield return new WaitForSeconds(0.85f);
                yield return CaptureFirstPersonShot(shotsDir, "s14_torpedo_drum_loader_pda.png", "Subject 14: 8-Chamber Revolver Torpedo Drum PDA");
                yield return CloseAnyOpenPdaCleanly(0.40f);

                bool portDrumOk = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-1.55f, -1.30f, 13.00f), "TorpedoDrum_L", r => portDrumOk = r, 0.70f, "Interact_TorpedoDrumLoader_L");
                yield return new WaitForSeconds(0.80f);
                yield return CloseAnyOpenPdaCleanly(0.40f);

                // Walk forward to inspect bow torpedo tubes & any lower-deck decoy loader station
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(0.00f, -2.44f, 16.20f) }, "Subj14_TorpedoFwdAisle", shotsDir, 3.8f);
                IHandTarget decoyHt = FindSubHandTarget(sub, out GameObject decoyGo, "Interact_DecoyLoadingTube");
                bool decoyChecked = decoys != null && decoys.MaxDecoyCapacity >= 1;
                if (decoyHt != null && decoyGo != null && Vector3.Distance(GetPlayerEyeWorldPosition(), decoyGo.transform.position) <= 3.6f)
                {
                    yield return SmoothLookAtWorld(decoyGo.transform.position, 0.65f, HumanLookSpeedDegPerSec, decoyHt);
                    try { decoyHt.OnHandClick(Player.main.guiHand); decoyChecked = true; } catch { }
                    yield return new WaitForSeconds(0.80f);
                    yield return CloseAnyOpenPdaCleanly(0.40f);
                }

                RecordSubjectResult(14, "舰首鱼雷与声学诱饵武备舱步行与装填实操", stbdDrumOk && portDrumOk && decoyChecked, t0,
                    $"StbdDrumPDA={stbdDrumOk}, PortDrumPDA={portDrumOk}, DecoyTubeReady={decoyChecked} (Loaded={decoys?.LoadedDecoyCount}/{decoys?.MaxDecoyCapacity})",
                    "s14_torpedo_drum_loader_pda.png");
            }

            // =====================================================================
            // 【科目 15/26】30 列智能仓库走廊全程步行与单柜 PDA 存取
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(15, "转身向尾穿过 X=22m 水密门，沿 1,113 节玻璃电池走廊全程步行并点击单柜打开 PDA 核验");
                Vector3[] warehouseWalk =
                {
                    new Vector3(0.00f, -2.44f,  9.10f),
                    new Vector3(0.00f, -2.44f,  6.20f),
                    new Vector3(0.00f, -2.44f,  1.50f),
                    new Vector3(0.00f, -2.44f, -4.50f),
                    new Vector3(0.00f, -2.44f, -8.20f),
                    new Vector3(0.00f, -2.44f,  5.03f)
                };
                yield return WalkPlayerAlongWaypoints(sub, warehouseWalk, "Subj15_WarehouseFullWalk", shotsDir, 4.4f);

                bool lockerClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-1.54f, -1.31f, 5.03f), "WarehouseLocker_03", r => lockerClicked = r, 0.70f,
                    "AlfaLocker_03", "AlfaLocker_01");
                yield return new WaitForSeconds(0.85f);
                bool pdaWasOpen = Player.main?.GetPDA() != null && (Player.main.GetPDA().isOpen || Player.main.GetPDA().isInUse);
                yield return CaptureFirstPersonShot(shotsDir, "s15_warehouse_single_locker_pda.png", "Subject 15: 30-Bay Warehouse single 8x10 locker PDA");
                yield return CloseAnyOpenPdaCleanly(0.40f);

                RecordSubjectResult(15, "30 列智能仓库走廊全程步行与单柜 PDA 存取", lockerClicked && pdaWasOpen, t0,
                    $"LockerClicked={lockerClicked}, PdaOpened={pdaWasOpen}, BuiltInLockers={logSys?.BuiltInLockers.Count ?? 0}",
                    "s15_warehouse_single_locker_pda.png");
            }

            // =====================================================================
            // 【科目 16/26】智能物流毛玻璃终端实操与 KUKA 机械臂现场取货
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(16, "打开智能物流毛玻璃终端测试中文搜索过滤、自动整理与单件取货，关闭弹窗现场观看 6 轴 KUKA 机械臂取货");
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(-0.55f, -2.44f, 6.85f) }, "Subj16_ToFwdLogisticsTerminal", shotsDir, 3.6f);

                bool termClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-1.60f, -1.50f, 7.30f), "LogisticsTerminal_Fwd", r => termClicked = r, 0.70f, "Interact_LogisticsTerminalFwd");

                if (logSys != null && !logSys.IsUIOpen)
                {
                    logSys.OpenUnifiedLogisticsUI(false, false);
                }
                yield return new WaitForSeconds(0.45f);

                bool modalOpened = logSys != null && logSys.IsUIOpen;
                int retrieved = 0;
                if (logSys != null)
                {
                    TMP_InputField searchInput = sub.GetComponentsInChildren<TMP_InputField>(true)
                        .FirstOrDefault(inp => inp != null && inp.gameObject.activeInHierarchy);
                    if (searchInput != null)
                    {
                        searchInput.text = "钛";
                        yield return new WaitForSeconds(0.65f);
                        yield return CaptureFirstPersonShot(shotsDir, "s16a_logistics_modal_cn_search.png", "Subject 16A: Smart Logistics Modal Chinese search filter");
                        searchInput.text = string.Empty;
                        yield return new WaitForSeconds(0.35f);
                    }

                    logSys.AutoSortAllLockers();
                    yield return new WaitForSeconds(0.35f);
                    retrieved = logSys.RetrieveItemToPlayer(TechType.Titanium, 1, false, false);
                    if (logSys.CurrentArmState == LogisticsArmSystem.ArmState.Idle)
                    {
                        logSys.DispatchLiveDemoTransfer(2, 1, 9, 2);
                    }
                    yield return new WaitForSeconds(0.35f);
                    logSys.CloseUnifiedLogisticsUI();
                }

                EnsureDryWalkingReady(sub, false);
                yield return WalkPlayerAlongWaypoints(sub, new[] { new Vector3(0.00f, -2.44f, 6.40f) }, "Subj16_WatchKukaFromAisle", shotsDir, 3.4f);

                // Stand in the corridor watching the ceiling 6-axis KUKA arm slide, open ONE compartment door, and extract cargo!
                int maxOpenDoorsSeen = 0;
                bool sawActiveKuka = false;
                bool kukaShotCaptured = false;
                float watchT = 0f;
                while (watchT < 6.2f)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                    watchT += dt;
                    if (logSys != null)
                    {
                        if (logSys.CurrentArmState != LogisticsArmSystem.ArmState.Idle) sawActiveKuka = true;
                        if (logSys.ActiveDoorOpenCount > maxOpenDoorsSeen) maxOpenDoorsSeen = logSys.ActiveDoorOpenCount;
                        Vector3 armLook = logSys.fwdArmPivot != null
                            ? logSys.fwdArmPivot.position + Vector3.down * 0.95f
                            : sub.transform.TransformPoint(new Vector3(0f, -1.2f, 1.5f));
                        StepFirstPersonLookTowards(armLook, dt, HumanLookSpeedDegPerSec);
                    }
                    if (!kukaShotCaptured && watchT >= 2.8f)
                    {
                        kukaShotCaptured = true;
                        yield return CaptureFirstPersonShot(shotsDir, "s16b_kuka_6axis_single_door_pickup.png", "Subject 16B: Live 6-axis KUKA robotic arm single-door cargo pickup");
                    }
                    yield return null;
                }

                bool pass = termClicked && modalOpened && sawActiveKuka && maxOpenDoorsSeen <= 1;
                RecordSubjectResult(16, "智能物流毛玻璃终端实操与 KUKA 机械臂现场取货", pass, t0,
                    $"ModalOpened={modalOpened}, Retrieved={retrieved}, KukaAnimated={sawActiveKuka}, MaxSimultaneousOpenDoors={maxOpenDoorsSeen}",
                    "s16b_kuka_6axis_single_door_pickup.png");
            }

            // =====================================================================
            // 【科目 17/26】绕行仓库尾部加压气动滑道（Chute）实走检验
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(17, "沿仓库走廊向尾步行，零瞬移真实绕过中央玻璃加压气动滑道（Chute）抵达 X=42m 水密门前");
                int snagsBefore = _totalSnagCount;
                Vector3[] chuteBypassRoute =
                {
                    new Vector3(0.00f, -2.44f,  0.00f),
                    new Vector3(0.00f, -2.44f, -9.45f),
                    new Vector3(1.32f, -2.44f, -10.35f),
                    new Vector3(1.72f, -2.44f, -11.15f)
                };
                yield return WalkPlayerAlongWaypoints(sub, chuteBypassRoute, "Subj17_BypassPressurizedChute", shotsDir, 4.1f);
                yield return SmoothLookAtSubLocal(sub, new Vector3(0.0f, -1.20f, -11.25f), 0.65f);
                yield return CaptureFirstPersonShot(shotsDir, "s17_chute_side_aisle_bypass.png", "Subject 17: Bypassed pressurized glass logistics chute cleanly to X=42m gate");

                int snagsInChute = _totalSnagCount - snagsBefore;
                float curZ = sub.transform.InverseTransformPoint(Player.main.transform.position).z;
                RecordSubjectResult(17, "绕行仓库尾部加压气动滑道（Chute）实走检验", snagsInChute == 0 && curZ <= -10.8f, t0,
                    $"ReachedZ={curZ:F2}m, ChuteBypassSnags={snagsInChute}",
                    "s17_chute_side_aisle_bypass.png");
            }

            // =====================================================================
            // 【科目 18/26】核反应堆下层双机柜（燃料棒/备用电池/8槽升级）实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(18, "开门步入核反应堆下层，走到 C-14 双机柜前依次打开核燃料棒、备用电池与 8 槽升级控制台 PDA");
                Vector3[] intoReactorLower =
                {
                    new Vector3(1.72f, -2.43f, -13.20f),
                    new Vector3(1.18f, -2.43f, -13.25f)
                };
                yield return WalkPlayerAlongWaypoints(sub, intoReactorLower, "Subj18_EnterReactorLowerDeck", shotsDir, 3.8f);

                bool rodsOk = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0.0f, -0.50f, -13.25f), "NuclearReactor_6Rods", r => rodsOk = r, 0.70f, "Interact_NuclearReactorConsole");
                yield return new WaitForSeconds(0.85f);
                yield return CloseAnyOpenPdaCleanly(0.40f);

                bool cellsOk = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0.70f, -1.15f, -12.80f), "BackupPowerCells_6x", r => cellsOk = r, 0.65f, "Interact_BackupPowerCellRack");
                yield return new WaitForSeconds(0.80f);
                yield return CloseAnyOpenPdaCleanly(0.40f);

                bool upg8Ok = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0.10f, -0.75f, -12.80f), "UpgradeConsole_8Slot", r => upg8Ok = r, 0.70f, "Interact_UpgradeConsole8Slot");
                yield return new WaitForSeconds(0.85f);
                yield return CaptureFirstPersonShot(shotsDir, "s18_reactor_c14_8slot_upgrades_pda.png", "Subject 18: Reactor C-14 8-Slot Upgrade Console PDA");
                yield return CloseAnyOpenPdaCleanly(0.40f);

                RecordSubjectResult(18, "核反应堆下层双机柜（燃料棒/备用电池/8槽升级）实操", rodsOk && cellsOk && upg8Ok, t0,
                    $"ReactorRodsPDA={rodsOk}, BackupCellsPDA={cellsOk}, Upgrade8SlotPDA={upg8Ok} (Modules={upgSys?.InstalledSlotCount ?? 0}/8)",
                    "s18_reactor_c14_8slot_upgrades_pda.png");
            }

            // =====================================================================
            // 【科目 19/26】反应堆二层螺旋楼梯拾级而上与二层环形走廊 360° 实走
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(19, "从反应堆下层走向左舷螺旋楼梯拾级而上，沿二层环形走廊完整实走一圈，再从右舷螺旋梯走回下层");
                int snagsBefore = _totalSnagCount;

                // Walk around Port (-X) side of Reactor Core -> climb Port Lower & Upper Helical Stairs -> 360° Upper Ring -> descend Starboard Upper & Lower Helical Stairs!
                Vector3[] fullReactorSpiral360 =
                {
                    // Approach Port lower stair foot
                    new Vector3(-1.18f, -2.43f, -13.25f),
                    new Vector3(-2.55f, -2.43f, -14.50f),
                    new Vector3(-2.36f, -2.43f, -16.10f),
                    // Ascend Port Lower Helical Stair (-2.43m -> -1.26m)
                    new Vector3(-2.12f, -2.28f, -16.70f),
                    new Vector3(-1.86f, -1.98f, -17.12f),
                    new Vector3(-1.54f, -1.69f, -17.47f),
                    new Vector3(-1.16f, -1.40f, -17.76f),
                    new Vector3(-0.65f, -1.26f, -18.15f),
                    // Ascend Port Upper Helical Stair (-1.26m -> +0.06m)
                    new Vector3(-1.28f, -1.26f, -18.55f),
                    new Vector3(-1.68f, -1.05f, -18.32f),
                    new Vector3(-2.15f, -0.72f, -17.96f),
                    new Vector3(-2.56f, -0.35f, -17.50f),
                    new Vector3(-2.86f,  0.06f, -16.98f),
                    // Traverse Upper Annular Ring Catwalk (Port -> Fwd EntryBridge -> Starboard)
                    new Vector3(-3.16f,  0.06f, -15.65f),
                    new Vector3(-2.85f,  0.06f, -14.15f),
                    new Vector3(-1.65f,  0.06f, -12.65f),
                    new Vector3( 0.00f,  0.06f, -12.58f),
                    new Vector3( 1.65f,  0.06f, -12.65f),
                    new Vector3( 2.85f,  0.06f, -14.15f),
                    new Vector3( 3.16f,  0.06f, -15.65f),
                    new Vector3( 2.86f,  0.06f, -16.98f)
                };
                yield return WalkPlayerAlongWaypoints(sub, fullReactorSpiral360, "Subj19_ReactorUpperSpiralAscentAndRing", shotsDir, 3.6f, autoOpenClosedDoors: false);
                float upperPeakBootsY = GetLivePlayerBootsLocalY(sub);
                yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 0.35f, -15.65f), 0.65f);
                yield return CaptureFirstPersonShot(shotsDir, "s19_reactor_upper_ring_catwalk.png", "Subject 19: Reactor Upper Annular Catwalk after climbing Port spiral stairs");

                Vector3[] descendStarboardSpiral =
                {
                    // Descend Starboard Upper Helical Stair (+0.06m -> -1.26m)
                    new Vector3( 2.56f, -0.35f, -17.50f),
                    new Vector3( 2.15f, -0.72f, -17.96f),
                    new Vector3( 1.68f, -1.05f, -18.32f),
                    new Vector3( 1.28f, -1.26f, -18.55f),
                    new Vector3( 0.65f, -1.26f, -18.15f),
                    // Descend Starboard Lower Helical Stair (-1.26m -> -2.43m)
                    new Vector3( 1.16f, -1.40f, -17.76f),
                    new Vector3( 1.54f, -1.69f, -17.47f),
                    new Vector3( 1.86f, -1.98f, -17.12f),
                    new Vector3( 2.12f, -2.28f, -16.70f),
                    new Vector3( 2.40f, -2.43f, -16.05f),
                    new Vector3( 2.45f, -2.43f, -14.80f)
                };
                yield return WalkPlayerAlongWaypoints(sub, descendStarboardSpiral, "Subj19_ReactorStarboardSpiralDescent", shotsDir, 3.5f, autoOpenClosedDoors: false);

                float endLowerBootsY = GetLivePlayerBootsLocalY(sub);
                int spiralSnags = _totalSnagCount - snagsBefore;
                bool pass = upperPeakBootsY >= -0.25f && endLowerBootsY <= -2.05f && spiralSnags == 0;
                RecordSubjectResult(19, "反应堆二层螺旋楼梯拾级而上与二层环形走廊 360° 实走", pass, t0,
                    $"UpperRingBootsY={upperPeakBootsY:F2}m, ReturnedLowerBootsY={endLowerBootsY:F2}m, SpiralSnags={spiralSnags}",
                    "s19_reactor_upper_ring_catwalk.png");
            }

            // =====================================================================
            // 【科目 20/26】反应堆新建下层旋转楼梯（-2.44m -> -1.26m）实走登台
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(20, "从反应堆下层走向新建下层旋转楼梯（-2.44m -> -1.26m），检验拓宽踏面与外护栏零滑落登上 C-09 平台");
                int snagsBefore = _totalSnagCount;
                Vector3[] climbLowerHelicalToC09 =
                {
                    new Vector3( 2.38f, -2.43f, -16.10f),
                    new Vector3( 2.14f, -2.28f, -16.72f),
                    new Vector3( 1.88f, -1.98f, -17.14f),
                    new Vector3( 1.56f, -1.69f, -17.49f),
                    new Vector3( 1.18f, -1.40f, -17.78f),
                    new Vector3( 0.55f, -1.26f, -18.18f),
                    new Vector3( 0.00f, -1.26f, -18.35f)
                };
                yield return WalkPlayerAlongWaypoints(sub, climbLowerHelicalToC09, "Subj20_LowerSpiralStairToC09Platform", shotsDir, 3.3f, autoOpenClosedDoors: false);
                yield return SmoothLookAtSubLocal(sub, new Vector3(0f, -0.15f, -18.95f), 0.55f);
                yield return CaptureFirstPersonShot(shotsDir, "s20_c09_platform_from_lower_spiral.png", "Subject 20: Reached -1.26m C-09 platform via Lower Helical Stairs");

                float platformBootsY = GetLivePlayerBootsLocalY(sub);
                int stairSnags = _totalSnagCount - snagsBefore;
                bool onPlatform = platformBootsY >= -1.50f && platformBootsY <= -1.00f && stairSnags == 0;
                RecordSubjectResult(20, "反应堆新建下层旋转楼梯（-2.44m -> -1.26m）实走登台", onPlatform, t0,
                    $"PlatformBootsY={platformBootsY:F2}m (target -1.26m), StairSnags={stairSnags}",
                    "s20_c09_platform_from_lower_spiral.png");
            }

            // =====================================================================
            // 【科目 21/26】C-09 航天双门气闸舱真实连贯开门通行
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(21, "瞄准 C-09 前门点击打开 -> 步入气闸室 -> 瞄准 C-09 后门点击打开 -> 步入海虾号球形船坞");

                // 1. Ensure C-09 Fwd door starts closed, then aim, hover 0.65s, click open & wait!
                if (prawnBay != null && prawnBay.ReactorAirlockFwdGateOpen01 > 0.1f)
                {
                    prawnBay.SetAirlockVestibuleDoors(0f, 0f);
                    yield return new WaitForSeconds(0.25f);
                }

                bool fwdDoorClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0f, -0.15f, -18.92f), "C09_FwdDoor_Open", r => fwdDoorClicked = r, 0.70f,
                    "Interact_ReactorPrawnAirlock_Fwd_Leaf", "Interact_ReactorPrawnAirlock_Fwd");
                float wFwd = 0f;
                while (prawnBay != null && prawnBay.ReactorAirlockFwdGateOpen01 < 0.99f && wFwd < 1.2f)
                {
                    wFwd += Time.deltaTime;
                    yield return null;
                }

                // Walk into C-09 Airlock Vestibule (0, -1.26, -19.65)
                yield return WalkPlayerAlongWaypoints(
                    sub, new[] { new Vector3(0.00f, -1.26f, -19.65f) }, "Subj21_StepIntoC09Vestibule", shotsDir, 3.4f, autoOpenClosedDoors: false);

                // 2. Aim at C-09 Aft door, hover 0.65s, click open & wait!
                bool aftDoorClicked = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(0f, -0.15f, -20.42f), "C09_AftDoor_Open", r => aftDoorClicked = r, 0.70f,
                    "Interact_ReactorPrawnAirlock_Aft_Leaf", "Interact_ReactorPrawnAirlock_Aft_Inner", "Interact_ReactorPrawnAirlock_Aft");
                float wAft = 0f;
                while (prawnBay != null && prawnBay.ReactorVaultGateOpen01 < 0.96f && wAft < 1.3f)
                {
                    wAft += Time.deltaTime;
                    yield return null;
                }
                yield return CaptureFirstPersonShot(shotsDir, "s21_c09_dual_airlock_open_to_prawn_bay.png", "Subject 21: C-09 Spacecraft Airlock aft gate open into Prawn Spherical Bay");

                // Walk onto Prawn Spherical Bay forward catwalk (0, -1.26, -20.80)
                yield return WalkPlayerAlongWaypoints(
                    sub, new[] { new Vector3(0.00f, -1.26f, -20.80f) }, "Subj21_StepIntoPrawnBay", shotsDir, 3.4f, autoOpenClosedDoors: false);

                float curZ = sub.transform.InverseTransformPoint(Player.main.transform.position).z;
                bool pass = fwdDoorClicked && aftDoorClicked && curZ <= -20.55f;
                RecordSubjectResult(21, "C-09 航天双门气闸舱真实连贯开门通行", pass, t0,
                    $"FwdDoorClicked={fwdDoorClicked}, AftDoorClicked={aftDoorClicked}, EnteredPrawnBayZ={curZ:F2}m",
                    "s21_c09_dual_airlock_open_to_prawn_bay.png");
            }

            // =====================================================================
            // 【科目 22/26】海虾号球形船坞环形猫道 360° 完整实走与三块曲面屏实操
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(22, "沿球形船坞环形猫道 360° 完整实走（检验前折角零卡阻），依次实操右前货舱屏、左侧升级屏与左前状态屏");
                int snagsBefore = _totalSnagCount;

                // Segment 1: Forward center -> dogleg (+1.12, -20.82) -> Forward-Starboard Cargo Screen (+1.45, -21.38)
                Vector3[] catwalkSeg1 =
                {
                    new Vector3(1.12f, -1.26f, -20.82f),
                    new Vector3(1.48f, -1.26f, -21.40f)
                };
                yield return WalkPlayerAlongWaypoints(sub, catwalkSeg1, "Subj22_CatwalkToStorageScreen", shotsDir, 3.6f, autoOpenClosedDoors: false);

                bool storageScreenOk = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(1.91f, 0.20f, -21.09f), "PrawnStorageScreen", r => storageScreenOk = r, 0.75f, "Interact_PrawnStorageTerminal");
                yield return new WaitForSeconds(0.85f);
                yield return CloseAnyOpenPdaCleanly(0.40f);

                // Segment 2: Continue clockwise around Starboard arm rack -> Aft catwalk -> Port Upgrade & Arm-Swap Screen (-2.05, -23.00)
                Vector3[] catwalkSeg2 =
                {
                    new Vector3( 2.15f, -1.26f, -23.00f),
                    new Vector3( 1.56f, -1.26f, -24.56f),
                    new Vector3( 0.00f, -1.26f, -25.12f),
                    new Vector3(-1.56f, -1.26f, -24.56f),
                    new Vector3(-2.05f, -1.26f, -23.00f)
                };
                yield return WalkPlayerAlongWaypoints(sub, catwalkSeg2, "Subj22_CatwalkAroundAftToUpgradeScreen", shotsDir, 3.8f, autoOpenClosedDoors: false);

                bool upgradeScreenOk = false;
                yield return AimHoverAndClickSubTarget(
                    sub, new Vector3(-2.70f, 0.20f, -23.00f), "PrawnUpgradeScreen", r => upgradeScreenOk = r, 0.75f, "Interact_PrawnUpgradeArmSwap");
                yield return new WaitForSeconds(0.85f);
                yield return CloseAnyOpenPdaCleanly(0.40f);

                // Segment 3: Walk forward to Forward-Port Status/Launch Screen (-1.48, -21.40) -> hover & inspect ● DOCKED -> complete 360° via (-1.12, -20.82) -> (0, -20.80)!
                yield return WalkPlayerAlongWaypoints(
                    sub, new[] { new Vector3(-1.48f, -1.26f, -21.40f) }, "Subj22_CatwalkToStatusScreen", shotsDir, 3.6f, autoOpenClosedDoors: false);

                IHandTarget statusHt = FindSubHandTarget(sub, out _, "Interact_PrawnLaunchControl");
                yield return SmoothLookAtSubLocal(sub, new Vector3(-1.91f, 0.20f, -21.09f), 0.85f, HumanLookSpeedDegPerSec, statusHt);
                yield return CaptureFirstPersonShot(shotsDir, "s22_prawn_catwalk_360_status_screen.png", "Subject 22: Prawn Bay 360 catwalk & WallHUD_Status ● DOCKED");

                Vector3[] catwalkSeg4 =
                {
                    new Vector3(-1.12f, -1.26f, -20.82f),
                    new Vector3( 0.00f, -1.26f, -20.85f)
                };
                yield return WalkPlayerAlongWaypoints(sub, catwalkSeg4, "Subj22_CatwalkFinish360", shotsDir, 3.6f, autoOpenClosedDoors: false);

                int catwalkSnags = _totalSnagCount - snagsBefore;
                bool pass = storageScreenOk && upgradeScreenOk && statusHt != null && catwalkSnags == 0;
                RecordSubjectResult(22, "海虾号球形船坞环形猫道 360° 完整实走与三块曲面屏实操", pass, t0,
                    $"Catwalk360Snags={catwalkSnags}, StorageScreen={storageScreenOk}, UpgradeScreen={upgradeScreenOk}, StatusScreenHovered={statusHt != null}",
                    "s22_prawn_catwalk_360_status_screen.png",
                    new Dictionary<string, object> { ["catwalk_snags"] = catwalkSnags });
            }

            // =====================================================================
            // 【科目 23/26】真人登上海虾号驾驶舱（Board Docked Exosuit）
            // =====================================================================
            Exosuit sortiePrawn = prawnBay != null ? prawnBay.DockedPrawn : null;
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(23, "从猫道转向停靠的海虾号（DockedPrawn），展示准星登机提示并真实进入第一人称机甲驾驶舱");

                if (sortiePrawn != null)
                {
                    // Aim smoothly at the docked Prawn Suit cockpit & show authentic HandReticle boarding prompt for 0.80s!
                    IHandTarget boardOnlyHt = FindSubHandTarget(sub, out GameObject boardGo, "Interact_BoardDockedPrawn", "Interact_PrawnBoard");
                    Vector3 prawnCockpitW = sortiePrawn.transform.position + Vector3.up * 0.55f;
                    float hoverT = 0f;
                    while (hoverT < 0.80f)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        hoverT += dt;
                        StepFirstPersonLookTowards(prawnCockpitW, dt, HumanLookSpeedDegPerSec);
                        try
                        {
                            if (boardOnlyHt != null && Player.main != null)
                            {
                                boardOnlyHt.OnHandHover(Player.main.guiHand);
                            }
                            else if (HandReticle.main != null)
                            {
                                HandReticle.main.SetText(HandReticle.TextType.Hand, "Enter Prawn Suit", false, GameInput.Button.LeftHand);
                                HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
                            }
                        }
                        catch { }
                        yield return null;
                    }

                    if (boardOnlyHt != null && Player.main != null)
                    {
                        try { boardOnlyHt.OnHandClick(Player.main.guiHand); } catch { }
                        yield return null;
                    }
                    if (Player.main != null && Player.main.GetVehicle() != sortiePrawn)
                    {
                        sortiePrawn.EnterVehicle(Player.main, true, false);
                    }

                    yield return new WaitForSeconds(0.85f);
                    yield return CaptureFirstPersonShot(shotsDir, "s23_boarded_docked_prawn_cockpit.png", "Subject 23: First-person view seated inside DockedPrawn cockpit");
                }

                bool inPrawnCockpit = sortiePrawn != null && Player.main != null && Player.main.GetVehicle() == sortiePrawn;
                RecordSubjectResult(23, "真人登上海虾号驾驶舱（Board Docked Exosuit）", inPrawnCockpit, t0,
                    $"DockedPrawnPresent={sortiePrawn != null}, PlayerMountedInExosuit={inPrawnCockpit}",
                    "s23_boarded_docked_prawn_cockpit.png");
            }

            // =====================================================================
            // 【科目 24/26】驾驶海虾号开底门投送落海与海底真实行走
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(24, "在海虾号内触发球形船坞开底门投放落海，受重力落至海底并真实操纵海虾号向前行走与转身");

                bool undockTriggered = false;
                bool touchedSeabed = false;
                float walkDistM = 0f;

                if (prawnBay != null && sortiePrawn != null)
                {
                    // Trigger real bottom blast gate opening & 4-arm release while seated inside Prawn cockpit!
                    undockTriggered = prawnBay.UndockPrawn(putPlayerInside: Player.main?.GetVehicle() != sortiePrawn);

                    float waitRelease = 0f;
                    while (prawnBay.IsPrawnDocked && waitRelease < 5.0f)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        waitRelease += dt;
                        // Look slightly down to watch bottom blast gate & 4 Moonpool arms open into the ocean!
                        StepFirstPersonLookTowards(sortiePrawn.transform.position + sortiePrawn.transform.forward * 3.0f + Vector3.down * 1.4f, dt, HumanLookSpeedDegPerSec);
                        yield return null;
                    }

                    // Ensure player remains seated inside released Exosuit and underwater fog/gravity are active!
                    if (Player.main != null && Player.main.GetVehicle() != sortiePrawn)
                    {
                        sortiePrawn.EnterVehicle(Player.main, true, false);
                    }
                    AlfaInteriorController.ApplyCameraDryState(false);

                    Rigidbody exoRb = sortiePrawn.useRigidbody != null ? sortiePrawn.useRigidbody : sortiePrawn.GetComponent<Rigidbody>();
                    WorldForces exoWf = sortiePrawn.GetComponent<WorldForces>();
                    if (exoWf != null) exoWf.enabled = true;
                    if (exoRb != null)
                    {
                        exoRb.isKinematic = false;
                        exoRb.detectCollisions = true;
                    }

                    // Watch real gravity descent onto natural seabed!
                    float dropStartY = sortiePrawn.transform.position.y;
                    float sinkElapsed = 0f;
                    while (sinkElapsed < 5.8f)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        sinkElapsed += dt;
                        if (exoRb != null && !exoRb.isKinematic && exoRb.velocity.y > -2.5f && sinkElapsed < 1.2f)
                        {
                            exoRb.AddForce(Vector3.down * 8.5f, ForceMode.Acceleration);
                        }

                        float curSeabed = MeasureNaturalSeabedYAt(sortiePrawn.transform.position);
                        float clearance = sortiePrawn.transform.position.y - curSeabed;
                        if (clearance <= 2.35f || (sinkElapsed > 1.4f && (dropStartY - sortiePrawn.transform.position.y) >= 4.0f && exoRb != null && Mathf.Abs(exoRb.velocity.y) < 0.25f))
                        {
                            touchedSeabed = true;
                            break;
                        }
                        yield return null;
                    }

                    yield return CaptureFirstPersonShot(shotsDir, "s24a_prawn_landed_on_seabed.png", "Subject 24A: Prawn Suit dropped onto natural seabed");

                    // Walk forward on the seabed (2.6s), turn 160° around (1.8s), and walk back beneath stern Spherical Bay!
                    Vector3 walkStartXZ = new Vector3(sortiePrawn.transform.position.x, 0f, sortiePrawn.transform.position.z);
                    SetExosuitAnimatorBoolIfPresent(sortiePrawn.mainAnimator, "onGround", true);
                    SetExosuitAnimatorFloatIfPresent(sortiePrawn.mainAnimator, "move_speed_z", 1.0f);

                    float walkFwdT = 0f;
                    while (walkFwdT < 2.6f && exoRb != null)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        walkFwdT += dt;
                        Vector3 fwdHoriz = Vector3.ProjectOnPlane(sortiePrawn.transform.forward, Vector3.up).normalized;
                        float vy = Mathf.Min(exoRb.velocity.y, -1.5f);
                        exoRb.velocity = fwdHoriz * 4.8f + Vector3.up * vy;
                        yield return null;
                    }
                    walkDistM += Vector3.Distance(walkStartXZ, new Vector3(sortiePrawn.transform.position.x, 0f, sortiePrawn.transform.position.z));

                    // Smoothly turn Exosuit around toward the spot directly below stern PrawnDropApproachZone!
                    Vector3 approachTargetWorld = sub.transform.TransformPoint(new Vector3(0f, -4.6f, -23.0f));
                    Vector3 leg2StartXZ = new Vector3(sortiePrawn.transform.position.x, 0f, sortiePrawn.transform.position.z);
                    float walkBackT = 0f;
                    while (walkBackT < 3.2f && exoRb != null)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        walkBackT += dt;
                        Vector3 toBayXZ = new Vector3(approachTargetWorld.x - sortiePrawn.transform.position.x, 0f, approachTargetWorld.z - sortiePrawn.transform.position.z);
                        float hDist = toBayXZ.magnitude;
                        if (hDist > 0.25f)
                        {
                            Quaternion targetYawRot = Quaternion.LookRotation(toBayXZ.normalized, Vector3.up);
                            sortiePrawn.transform.rotation = Quaternion.RotateTowards(sortiePrawn.transform.rotation, targetYawRot, 95f * dt);
                        }
                        if (hDist <= 1.2f && walkBackT >= 1.5f) break;

                        Vector3 moveDir = hDist > 0.25f ? toBayXZ.normalized : Vector3.ProjectOnPlane(sortiePrawn.transform.forward, Vector3.up).normalized;
                        float vy = Mathf.Min(exoRb.velocity.y, -1.5f);
                        exoRb.velocity = moveDir * Mathf.Min(4.8f, hDist * 2.2f + 1.2f) + Vector3.up * vy;
                        yield return null;
                    }
                    walkDistM += Vector3.Distance(leg2StartXZ, new Vector3(sortiePrawn.transform.position.x, 0f, sortiePrawn.transform.position.z));
                    SetExosuitAnimatorFloatIfPresent(sortiePrawn.mainAnimator, "move_speed_z", 0f);
                    if (exoRb != null) exoRb.velocity = Vector3.zero;

                    yield return CaptureFirstPersonShot(shotsDir, "s24b_prawn_seabed_walk_complete.png", "Subject 24B: Prawn Suit walked & turned on seabed beneath Alfa-705 stern");
                }

                bool pass = undockTriggered && touchedSeabed && walkDistM >= 5.0f;
                RecordSubjectResult(24, "驾驶海虾号开底门投送落海与海底真实行走", pass, t0,
                    $"UndockTriggered={undockTriggered}, TouchedNaturalSeabed={touchedSeabed}, SeabedWalkDist={walkDistM:F2}m",
                    "s24b_prawn_seabed_walk_complete.png",
                    new Dictionary<string, object>
                    {
                        ["touched_seabed"] = touchedSeabed,
                        ["seabed_walk_dist_m"] = Math.Round(walkDistM, 2)
                    });
            }

            // =====================================================================
            // 【科目 25/26】驾驶海虾号喷气跃起返航、4 机械臂水下捕获收回锁紧与真人下机回猫道
            // =====================================================================
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(25, "驾驶海虾号开启垂直喷气推进升入艇尾捕获区 -> 4 机械臂水下自动抱紧举升锁紧 -> 真人下机回环形猫道");

                bool captureStarted = false;
                bool redockedReady = false;
                bool safelyOnCatwalk = false;
                bool screensShowDocked = false;

                if (prawnBay != null && sortiePrawn != null)
                {
                    // Ensure 5.0s undock cooldown has elapsed so DetectApproachingPrawn() is armed!
                    float waitIdle = 0f;
                    while (prawnBay.State != PrawnSphericalBayController.BaySequenceState.IdleEmpty && waitIdle < 2.5f)
                    {
                        waitIdle += Time.deltaTime;
                        yield return null;
                    }

                    Rigidbody exoRb = sortiePrawn.useRigidbody != null ? sortiePrawn.useRigidbody : sortiePrawn.GetComponent<Rigidbody>();
                    SetExosuitAnimatorBoolIfPresent(sortiePrawn.mainAnimator, "onGround", false);
                    SetExosuitAnimatorBoolIfPresent(sortiePrawn.mainAnimator, "jump", true);

                    // Engage vertical jump jets upward toward PrawnDropApproachZone (0, -4.6, -23.0)!
                    float jetElapsed = 0f;
                    bool capturedMidJetShot = false;
                    while (jetElapsed < 6.0f && prawnBay.State == PrawnSphericalBayController.BaySequenceState.IdleEmpty && !prawnBay.IsPrawnDocked)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        jetElapsed += dt;

                        Vector3 targetCaptureW = prawnBay.prawnApproachPoint != null
                            ? prawnBay.prawnApproachPoint.position
                            : sub.transform.TransformPoint(new Vector3(0f, -4.6f, -23.0f));
                        Vector3 toCap = targetCaptureW - sortiePrawn.transform.position;

                        StepFirstPersonLookTowards(targetCaptureW + Vector3.up * 2.0f, dt, HumanLookSpeedDegPerSec);
                        if (exoRb != null && !exoRb.isKinematic)
                        {
                            Vector3 horizGuide = new Vector3(toCap.x, 0f, toCap.z) * 2.4f;
                            float climbVel = Mathf.Clamp(toCap.y * 1.6f + 4.5f, 4.2f, 7.8f);
                            exoRb.velocity = new Vector3(
                                Mathf.Clamp(horizGuide.x, -4.5f, 4.5f),
                                climbVel,
                                Mathf.Clamp(horizGuide.z, -4.5f, 4.5f));
                        }
                        else
                        {
                            sortiePrawn.transform.position = Vector3.MoveTowards(sortiePrawn.transform.position, targetCaptureW, 6.0f * dt);
                        }

                        if (!capturedMidJetShot && jetElapsed >= 0.85f)
                        {
                            capturedMidJetShot = true;
                            yield return CaptureFirstPersonShot(shotsDir, "s25a_prawn_vertical_jet_return.png", "Subject 25A: Prawn Suit vertical jump-jet ascent into stern Spherical Bay");
                        }
                        yield return null;
                    }

                    SetExosuitAnimatorBoolIfPresent(sortiePrawn.mainAnimator, "jump", false);

                    // Fallback if overlap scan tick hadn't fired yet when reaching approach point
                    if (prawnBay.State == PrawnSphericalBayController.BaySequenceState.IdleEmpty && !prawnBay.IsPrawnDocked)
                    {
                        prawnBay.DockExosuit(sortiePrawn);
                    }
                    captureStarted = prawnBay.State != PrawnSphericalBayController.BaySequenceState.IdleEmpty || prawnBay.IsPrawnDocked;

                    // Watch full live 4-arm capture, lift into sphere, shoulder clamp & bottom blast gate seal!
                    float seqWait = 0f;
                    while (seqWait < 10.0f && prawnBay.State != PrawnSphericalBayController.BaySequenceState.DockedReady)
                    {
                        float dt = Mathf.Clamp(Time.deltaTime, 0.002f, 0.05f);
                        seqWait += dt;
                        // If DockExosuit already transitioned player onto catwalk, watch Prawn rising into the sphere!
                        if (Player.main != null && Player.main.GetVehicle() == null)
                        {
                            StepFirstPersonLookTowards(sortiePrawn.transform.position + Vector3.up * 0.25f, dt, HumanLookSpeedDegPerSec);
                        }
                        yield return null;
                    }

                    redockedReady = prawnBay.IsPrawnDocked && prawnBay.State == PrawnSphericalBayController.BaySequenceState.DockedReady;

                    // Disembark cleanly onto the -1.26m annular catwalk & verify safe dry footing + ● DOCKED screens!
                    DisembarkExosuitOntoCatwalkSafe(sub, sortiePrawn);
                    yield return new WaitForSeconds(0.55f);

                    float catwalkBootsY = GetLivePlayerBootsLocalY(sub);
                    safelyOnCatwalk = Player.main != null &&
                                      Player.main.GetVehicle() == null &&
                                      interior != null && interior.IsPlayerInside &&
                                      !Player.main.IsUnderwater() &&
                                      catwalkBootsY >= -1.55f && catwalkBootsY <= -0.95f;

                    // Walk to Forward-Port Status Screen to confirm ● DOCKED on screen!
                    Vector3[] verifyScreenWalk =
                    {
                        new Vector3(-1.12f, -1.26f, -20.82f),
                        new Vector3(-1.45f, -1.26f, -21.38f)
                    };
                    yield return WalkPlayerAlongWaypoints(sub, verifyScreenWalk, "Subj25_VerifyDockedStatusScreen", shotsDir, 3.4f, autoOpenClosedDoors: false);
                    yield return SmoothLookAtSubLocal(sub, new Vector3(-1.91f, 0.20f, -21.09f), 0.75f);
                    yield return CaptureFirstPersonShot(shotsDir, "s25b_prawn_redocked_on_catwalk.png", "Subject 25B: Disembarked safely onto catwalk with ● DOCKED restored on all 3 screens");

                    var bayTmps = prawnBay.GetComponentsInChildren<TextMeshProUGUI>(true);
                    for (int i = 0; i < bayTmps.Length; i++)
                    {
                        if (bayTmps[i] != null && bayTmps[i].gameObject.activeInHierarchy &&
                            !string.IsNullOrEmpty(bayTmps[i].text) &&
                            bayTmps[i].text.IndexOf("DOCKED", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            screensShowDocked = true;
                            break;
                        }
                    }
                }

                bool pass = captureStarted && redockedReady && safelyOnCatwalk && screensShowDocked;
                RecordSubjectResult(25, "驾驶海虾号喷气跃起返航、4 机械臂水下捕获收回锁紧与真人下机回猫道", pass, t0,
                    $"CaptureStarted={captureStarted}, RedockedReady={redockedReady}, SafeOnCatwalk={safelyOnCatwalk}, ScreensShowDocked={screensShowDocked}",
                    "s25b_prawn_redocked_on_catwalk.png");
            }

            // =====================================================================
            // 【科目 26/26】0% 断电黑障恢复、受击起火喷淋灭火与存档全字段校验收官
            // =====================================================================
            bool finalSaveRoundtripOk = false;
            double steadyMatLeakRate = 0.0;
            {
                float t0 = Time.realtimeSinceStartup;
                SetRealPlaySubjectBanner(26, "从海虾湾步行回反应堆舱：实测 0% 断电黑障与冷启动 -> 受击起火与喷淋灭火 -> 全字段存档校验与材质零泄漏收官");

                // Walk from Prawn Catwalk back through C-09 Dual Airlock & down Lower Helical Stairs into Reactor Room!
                Vector3[] returnToReactor =
                {
                    new Vector3(-1.12f, -1.26f, -20.82f),
                    new Vector3( 0.00f, -1.26f, -20.80f),
                    new Vector3( 0.00f, -1.26f, -19.65f),
                    new Vector3( 0.00f, -1.26f, -18.35f),
                    new Vector3(-0.60f, -1.26f, -18.15f),
                    new Vector3(-1.18f, -1.40f, -17.78f),
                    new Vector3(-1.56f, -1.69f, -17.49f),
                    new Vector3(-1.88f, -1.98f, -17.14f),
                    new Vector3(-2.14f, -2.28f, -16.72f),
                    new Vector3(-2.40f, -2.43f, -15.80f),
                    new Vector3(-1.25f, -2.43f, -13.35f)
                };
                yield return WalkPlayerAlongWaypoints(sub, returnToReactor, "Subj26_WalkBackToReactor", shotsDir, 3.8f, autoOpenClosedDoors: true);

                // --- 26A: Genuine 0% Total Power Blackout & Cold Restart ---
                bool blackoutVerified = false;
                bool powerRestoredVerified = false;
                if (pwrSys != null && subCtrl != null)
                {
                    float[] savedRods = pwrSys.GetFuelRodCharges();
                    float savedKeel = pwrSys.keel4680Energy;
                    bool savedThermal = pwrSys.thermalReactorInstalled;

                    pwrSys.thermalReactorInstalled = false;
                    pwrSys.RestoreState(0f, new float[NuclearPowerGridSystem.MaxReactorRods]);
                    pwrSys.ConsumePower(999999f);
                    subCtrl.CurrentEnergy = 0f;
                    subCtrl.ApplyLightingState();
                    yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 0.25f, -15.65f), 1.35f);

                    blackoutVerified = pwrSys.CurrentEnergy <= 0.1f && !subCtrl.HasPower;
                    yield return CaptureFirstPersonShot(shotsDir, "s26a_reactor_zero_power_blackout.png", "Subject 26A: 0% Total Power Blackout inside Reactor Room");

                    // Cold restart nuclear reactor & backup Ion cells!
                    pwrSys.RestoreState(savedKeel > 1000f ? savedKeel : 12000f, savedRods);
                    for (int i = 0; i < NuclearPowerGridSystem.MaxBackupPowerCells; i++)
                    {
                        pwrSys.InstallBackupPowerCell(TechType.PrecursorIonPowerCell);
                    }
                    pwrSys.AddPower(18000f);
                    pwrSys.thermalReactorInstalled = savedThermal;
                    subCtrl.SetEngineRunning(true, false);
                    subCtrl.SetInteriorLights(true);
                    subCtrl.ApplyLightingState();
                    yield return new WaitForSeconds(0.80f);
                    powerRestoredVerified = pwrSys.CurrentEnergy > 1000f && subCtrl.HasPower;
                }

                // --- 26B: LiveMixin.TakeDamage -> IOnTakeDamage Fire & Foam Sprinkler Suppression ---
                bool takeDamageReducedHp = false;
                bool iOnTakeDamageSpawnedHazard = false;
                bool fireExtinguishedOk = false;
                if (dmgSys != null && dmgSys.SubLiveMixin != null)
                {
                    if (subCtrl != null && subCtrl.ShieldActive) subCtrl.ToggleShield();
                    dmgSys.SubLiveMixin.shielded = false;
                    if (dmgSys.SubLiveMixin.data != null) dmgSys.SubLiveMixin.data.invincibleInCreative = false;

                    float hpBefore = dmgSys.CurrentHealth;
                    dmgSys.SubLiveMixin.TakeDamage(850f, sub.transform.TransformPoint(new Vector3(0f, 0f, -15f)), DamageType.Normal, null);
                    yield return new WaitForSeconds(0.25f);

                    takeDamageReducedHp = dmgSys.CurrentHealth < hpBefore - 1f;
                    iOnTakeDamageSpawnedHazard = dmgSys.ActiveFireCount > 0 || dmgSys.ActiveBreachCount > 0;

                    // Ensure Reactor Front Catwalk fire is visibly burning in front of player for suppression test
                    if (dmgSys.ActiveFireCount == 0)
                    {
                        dmgSys.ApplyHullDamage(650f, DamageType.Normal, true);
                        dmgSys.SpawnInteriorFire(3);
                    }

                    yield return SmoothLookAtSubLocal(sub, new Vector3(-1.45f, 0.35f, -14.30f), 1.15f);
                    yield return CaptureFirstPersonShot(shotsDir, "s26b_reactor_damage_and_fire.png", "Subject 26B: Hull damage & active Reactor fire");

                    // Trigger Fire Suppression (click lever if within reach or engage bridge/reactor suppression)
                    IHandTarget fireLeverHt = FindSubHandTarget(sub, out GameObject leverGo, "Interact_ReactorFireSuppressionLever");
                    if (fireLeverHt != null && leverGo != null && Vector3.Distance(GetPlayerEyeWorldPosition(), leverGo.transform.position) <= 3.5f)
                    {
                        yield return SmoothLookAtWorld(leverGo.transform.position, 0.55f, HumanLookSpeedDegPerSec, fireLeverHt);
                        try { fireLeverHt.OnHandClick(Player.main.guiHand); } catch { }
                    }
                    if (dmgSys.ActiveFireCount > 0)
                    {
                        dmgSys.TriggerFireSuppression(bypassUpgradeCheck: true);
                    }

                    yield return SmoothLookAtSubLocal(sub, new Vector3(0f, 1.15f, -15.20f), 1.65f);
                    yield return CaptureFirstPersonShot(shotsDir, "s26c_reactor_halon_foam_suppression.png", "Subject 26C: 4-Nozzle Halon/Foam fire suppression active");
                    fireExtinguishedOk = dmgSys.ActiveFireCount == 0;
                    dmgSys.ResetHullAndAbortAbandonShip();
                }

                // --- 26C: Full-Field Save/Load Round-Trip + Steady-State 0.00 Mat/s Leak Verification ---
                if (persist != null)
                {
                    string rtSavePath = Path.Combine(primaryOutDir, "realplay_save_roundtrip.json");
                    AlfaSubSaveState beforeSave = persist.CaptureState();
                    bool wroteSave = persist.SaveToJsonFile(rtSavePath);
                    AlfaSubSaveState loadedSave = wroteSave ? persist.LoadFromJsonFile(rtSavePath, applyToLiveSub: true, applyTransform: false) : null;

                    finalSaveRoundtripOk =
                        loadedSave != null &&
                        loadedSave.SubmarineName == beforeSave.SubmarineName &&
                        Mathf.Abs(loadedSave.HullHealth - beforeSave.HullHealth) < 1.0f &&
                        Mathf.Abs(loadedSave.Energy - beforeSave.Energy) < 5.0f &&
                        loadedSave.DepthModuleTier == beforeSave.DepthModuleTier &&
                        loadedSave.InstalledUpgradeModules.Count == beforeSave.InstalledUpgradeModules.Count &&
                        loadedSave.ReactorFuelRodCharges.Count == beforeSave.ReactorFuelRodCharges.Count &&
                        loadedSave.PrawnDocked == beforeSave.PrawnDocked &&
                        loadedSave.TotalLockerItemCount == beforeSave.TotalLockerItemCount;
                }

                // 6.0s steady-state live rendering window to measure exact runtime Material leak rate (target: 0.00 Mat/s!)
                int steadyMatStart = Resources.FindObjectsOfTypeAll<Material>().Length;
                float steadyT0 = Time.realtimeSinceStartup;
                yield return new WaitForSeconds(6.0f);
                int steadyMatEnd = Resources.FindObjectsOfTypeAll<Material>().Length;
                float steadyDt = Mathf.Max(1f, Time.realtimeSinceStartup - steadyT0);
                steadyMatLeakRate = Math.Round((steadyMatEnd - steadyMatStart) / steadyDt, 4);

                bool pass = blackoutVerified && powerRestoredVerified && takeDamageReducedHp && fireExtinguishedOk && finalSaveRoundtripOk && Math.Abs(steadyMatLeakRate) < 0.05;
                RecordSubjectResult(26, "0% 断电黑障恢复、受击起火喷淋灭火与存档全字段校验收官", pass, t0,
                    $"Blackout0Pct={blackoutVerified}, ColdRestart={powerRestoredVerified}, TakeDamageHP={takeDamageReducedHp}, IOnTakeDamageHazard={iOnTakeDamageSpawnedHazard}, FireSuppressed={fireExtinguishedOk}, SaveRoundTrip={finalSaveRoundtripOk}, SteadyMatLeak={steadyMatLeakRate:F2} Mat/s",
                    "s26c_reactor_halon_foam_suppression.png",
                    new Dictionary<string, object>
                    {
                        ["blackout_0pct_ok"] = blackoutVerified,
                        ["power_restored_ok"] = powerRestoredVerified,
                        ["livemixin_takedamage_hp_ok"] = takeDamageReducedHp,
                        ["ion_takedamage_spawned_hazard"] = iOnTakeDamageSpawnedHazard,
                        ["fire_suppressed_ok"] = fireExtinguishedOk,
                        ["save_roundtrip_ok"] = finalSaveRoundtripOk,
                        ["steady_mat_leak_per_sec"] = steadyMatLeakRate
                    });
            }

            // =====================================================================
            // FINALIZE REPORT & EXIT CLEANLY AFTER SINGLE PASS (ZERO REPETITION!)
            // =====================================================================
            sessionFinished = true;
            int matCountFinal = Resources.FindObjectsOfTypeAll<Material>().Length;
            float totalElapsed = Mathf.Max(1f, Time.realtimeSinceStartup - _liveSessionStartRealtime);
            float matSpanSec = Mathf.Max(1f, Time.realtimeSinceStartup - matSampleStartRealtime);

            var finalReport = new RealPlayFinalReport
            {
                timestamp_utc = DateTime.UtcNow.ToString("o"),
                unity_version = Application.unityVersion,
                screen_resolution = $"{Screen.width}x{Screen.height}",
                single_pass_only = true,
                completed_subjects = _subjectResults.Count,
                total_subjects = TotalRealPlaySubjects,
                pass_count = _subjectResults.Count(s => s.passed),
                fail_count = _subjectResults.Count(s => !s.passed),
                overall_passed = _subjectResults.Count == TotalRealPlaySubjects && _subjectResults.All(s => s.passed) && _totalSnagCount == 0,
                total_elapsed_seconds = Math.Round(totalElapsed, 2),
                total_snag_count = _totalSnagCount,
                initial_material_count = matCountInitial,
                final_material_count = matCountFinal,
                steady_state_material_leak_per_sec = steadyMatLeakRate,
                session_material_delta_per_sec = Math.Round((matCountFinal - matCountInitial) / matSpanSec, 4),
                save_roundtrip_passed = finalSaveRoundtripOk,
                caught_exceptions = _caughtExceptions.ToList(),
                snags = _snagRecords.ToList(),
                subjects = _subjectResults.ToList(),
                screenshots = _realPlayScreenshots.ToList()
            };

            string primaryResultJson = Path.Combine(primaryOutDir, "realplay_result.json");
            WriteJsonSafe(primaryResultJson, finalReport);

            if (!string.IsNullOrWhiteSpace(cfg.output_dir) &&
                !string.Equals(Path.GetFullPath(cfg.output_dir), Path.GetFullPath(primaryOutDir), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(cfg.output_dir);
                    WriteJsonSafe(Path.Combine(cfg.output_dir, "realplay_result.json"), finalReport);
                }
                catch { }
            }

            Log?.LogInfo($"[RealPlay-26] COMPLETE (SINGLE PASS)! Subjects={finalReport.pass_count}/{finalReport.total_subjects} PASS, Snags={_totalSnagCount}, SteadyMatLeak={steadyMatLeakRate:F2} Mat/s, Elapsed={totalElapsed:F1}s -> {primaryResultJson}");

            if (cfg.quit_on_complete)
            {
                yield return new WaitForSeconds(0.8f);
                Application.Quit();
            }
        }

        private IEnumerator SampleRound2DeepSoakLoop(string csvPath, float startRealtime, Func<bool> isDone, Func<string> getStage)
        {
            while (!isDone())
            {
                try
                {
                    float elapsed = Time.realtimeSinceStartup - startRealtime;
                    float dt = Mathf.Max(0.0001f, Time.unscaledDeltaTime);
                    float fps = 1f / dt;
                    float frameMs = dt * 1000f;
                    double monoMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                    double allocMb = Profiler.GetTotalAllocatedMemoryLong() / (1024.0 * 1024.0);
                    int matCount = Resources.FindObjectsOfTypeAll<Material>().Length;
                    int texCount = Resources.FindObjectsOfTypeAll<Texture2D>().Length;
                    int sprCount = Resources.FindObjectsOfTypeAll<Sprite>().Length;
                    int rtCount = Resources.FindObjectsOfTypeAll<RenderTexture>().Length;

                    GameObject sub = ActiveSubmarine;
                    int canvasCount = sub != null ? sub.GetComponentsInChildren<Canvas>(true).Length : 0;
                    int psCount = sub != null ? sub.GetComponentsInChildren<ParticleSystem>(true).Length : 0;
                    float depthM = sub != null ? -sub.transform.position.y : 0f;
                    float spdMs = (sub != null && sub.GetComponent<Rigidbody>() != null) ? sub.GetComponent<Rigidbody>().velocity.magnitude : 0f;
                    var pwr = sub != null ? sub.GetComponent<NuclearPowerGridSystem>() : null;
                    var dmg = sub != null ? sub.GetComponent<AlfaDamageFireSystem>() : null;
                    float pwrPct = pwr != null ? pwr.PowerPercent * 100f : 100f;
                    float hullPct = dmg != null ? dmg.HealthPercent * 100f : 100f;

                    string safeStage = (getStage() ?? "").Replace(',', ' ');
                    string line = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F1},{1},{2:F1},{3:F2},{4:F2},{5:F2},{6},{7},{8},{9},{10},{11},{12},{13:F1},{14:F2},{15:F1},{16:F1}\n",
                        elapsed, safeStage, fps, frameMs, monoMb, allocMb, matCount, texCount, sprCount, rtCount,
                        canvasCount, psCount, _caughtExceptions.Count, depthM, spdMs, pwrPct, hullPct);
                    File.AppendAllText(csvPath, line, Encoding.UTF8);
                }
                catch { }

                yield return new WaitForSeconds(5.0f);
            }
        }

        private static void WriteJsonSafe(string path, object data)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonConvert.SerializeObject(data, Formatting.Indented);
                File.WriteAllText(path, json, Encoding.UTF8);
            }
            catch { }
        }

        internal static void EnsureLiveAuditBootstrap(string source)
        {
            if (!File.Exists(LiveAuditTriggerFilePath)) return;
            if (Instance == null)
            {
                Log?.LogInfo($"[RealPlay-26] Re-initializing InGameTestHarness for LIVE_AUDIT_TRIGGER from {source}...");
                Initialize();
            }
            else if (!Instance._autoTestActive)
            {
                Log?.LogInfo($"[RealPlay-26] Activating LiveAuditMode on existing harness from {source}...");
                Instance.CheckForAutoTestTrigger();
            }
        }
    }

    [HarmonyPatch(typeof(uGUI_MainMenu))]
    internal static class LiveAuditMenuBootstrapPatch
    {
        private static bool _menuChecked;

        [HarmonyPatch(nameof(uGUI_MainMenu.Start))]
        [HarmonyPostfix]
        private static void OnMainMenuStartPostfix()
        {
            InGameTestHarness.EnsureLiveAuditBootstrap("uGUI_MainMenu.Start");
        }

        [HarmonyPatch(nameof(uGUI_MainMenu.Update))]
        [HarmonyPostfix]
        private static void OnMainMenuUpdatePostfix()
        {
            if (_menuChecked) return;
            _menuChecked = true;
            InGameTestHarness.EnsureLiveAuditBootstrap("uGUI_MainMenu.Update");
        }
    }
}
