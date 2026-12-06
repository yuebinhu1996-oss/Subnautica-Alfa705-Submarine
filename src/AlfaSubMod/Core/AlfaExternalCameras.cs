using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// [B3-07] Zero-aggro Low-Light Night Vision camera driver:
    /// Amplifies ambient underwater light + camera-local wide fill ONLY between OnPreCull and OnPostRender
    /// (0 external spotlight emission during AI ticks, 100% Silent Running compatible!) and applies a soft
    /// cyan-emerald night-vision phosphor filter with 100% safe shader fallback.
    /// </summary>
    internal sealed class AlfaExtCamNightVisionDriver : MonoBehaviour
    {
        private bool _nightVisionActive;
        public bool NightVisionActive
        {
            get => _nightVisionActive;
            set
            {
                _nightVisionActive = value;
                // A disabled image effect avoids allocating/blitting an intermediate
                // frame for CAM-03 when the reverse feed is using natural light.
                if (enabled != value) enabled = value;
            }
        }
        public Light CameraFillLight;

        private Color _savedAmbientLight;
        private float _savedAmbientIntensity;
        private Color _savedFogColor;
        private bool _stateCaptured;
        private Material _nvgOverlayMat;
        private bool _shaderChecked;

        private void OnPreCull()
        {
            if (!NightVisionActive) return;
            _savedAmbientLight = RenderSettings.ambientLight;
            _savedAmbientIntensity = RenderSettings.ambientIntensity;
            _savedFogColor = RenderSettings.fogColor;
            _stateCaptured = true;

            RenderSettings.ambientLight = new Color(
                Mathf.Max(_savedAmbientLight.r, 0.24f),
                Mathf.Max(_savedAmbientLight.g, 0.56f),
                Mathf.Max(_savedAmbientLight.b, 0.42f),
                1f);
            RenderSettings.ambientIntensity = Mathf.Max(_savedAmbientIntensity, 1.45f);
            RenderSettings.fogColor = new Color(
                Mathf.Max(_savedFogColor.r, 0.04f),
                Mathf.Max(_savedFogColor.g, 0.19f),
                Mathf.Max(_savedFogColor.b, 0.15f),
                1f);

            if (CameraFillLight != null)
            {
                CameraFillLight.enabled = true;
            }
        }

        private void OnPostRender()
        {
            if (CameraFillLight != null && CameraFillLight.enabled)
            {
                CameraFillLight.enabled = false;
            }
            if (_stateCaptured)
            {
                RenderSettings.ambientLight = _savedAmbientLight;
                RenderSettings.ambientIntensity = _savedAmbientIntensity;
                RenderSettings.fogColor = _savedFogColor;
                _stateCaptured = false;
            }
        }

        private void OnDisable()
        {
            if (CameraFillLight != null) CameraFillLight.enabled = false;
            if (_stateCaptured)
            {
                RenderSettings.ambientLight = _savedAmbientLight;
                RenderSettings.ambientIntensity = _savedAmbientIntensity;
                RenderSettings.fogColor = _savedFogColor;
                _stateCaptured = false;
            }
        }

        private void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (!NightVisionActive)
            {
                Graphics.Blit(src, dst);
                return;
            }

            if (!_shaderChecked)
            {
                _shaderChecked = true;
                Shader s = Shader.Find("Hidden/Internal-Colored");
                if (s != null && s.isSupported && !s.name.Contains("Error"))
                {
                    _nvgOverlayMat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
                    _nvgOverlayMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    _nvgOverlayMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    _nvgOverlayMat.SetInt("_Cull", (int)CullMode.Off);
                    _nvgOverlayMat.SetInt("_ZWrite", 0);
                }
            }

            Graphics.Blit(src, dst);
            if (_nvgOverlayMat != null)
            {
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = dst;
                GL.PushMatrix();
                GL.LoadOrtho();
                _nvgOverlayMat.SetColor("_Color", Color.white);
                _nvgOverlayMat.SetPass(0);

                // Soft cyan-green low-light phosphor veil
                GL.Begin(GL.QUADS);
                GL.Color(new Color(0.08f, 0.92f, 0.60f, 0.11f));
                GL.Vertex3(0f, 0f, 0f);
                GL.Vertex3(1f, 0f, 0f);
                GL.Vertex3(1f, 1f, 0f);
                GL.Vertex3(0f, 1f, 0f);
                GL.End();

                GL.PopMatrix();
                RenderTexture.active = prev;
            }
        }

        private void OnDestroy()
        {
            if (_nvgOverlayMat != null) Destroy(_nvgOverlayMat);
        }
    }

    /// <summary>
    /// 3 Exterior Surveillance Cameras matching Cyclops camera workflow:
    ///   0: Conning Tower Dorsal Sail (forward view over bow AESA sonar dome)
    ///   1: Ventral Keel (seabed, logistics chute bottom hatch & terrain clearance)
    ///   2: Stern 6-Pump-Jet (vectored nozzles + Prawn spherical bay drop zone)
    /// Supports pan/tilt gimbal, [C] smooth recenter, SmoothDamp 1.0x-3.0x FOV zoom, [N] low-light night vision,
    /// laser rangefinder (RNG XXm), [M]/MMB tactical recon PingInstance, per-camera spotlight toggle, and bilingual HUD.
    /// </summary>
    public class AlfaExternalCameras : MonoBehaviour
    {
        [Serializable]
        public class ExternalCameraMount
        {
            public string DisplayName;
            public Vector3 LocalPosition;
            public Vector3 DefaultLocalEuler;
            public Transform MountTransform;
            public GameObject HousingObject;
            public Camera CameraComponent;
            public Light Spotlight;
            public bool SpotlightOn = true;
            public float CurrentYaw;
            public float CurrentPitch;
            public float CurrentFov = 65f;
            public float TargetFov = 65f;
            public float FovVelocity;
            public bool IsRecentering;
            public float YawVelocity;
            public float PitchVelocity;
            internal AlfaExtCamNightVisionDriver NvgDriver;
        }

        public ExternalCameraMount[] CameraMounts = new ExternalCameraMount[3];
        public int ActiveCameraIndex { get; private set; } = -1;
        public bool IsViewingCamera => ActiveCameraIndex >= 0 && ActiveCameraIndex < CameraMounts.Length;

        [Header("Camera Controls ([B3-07] 1.0x ~ 3.0x SmoothDamp Optical Zoom)")]
        public float MinFov = 21.6667f; // 65 / 3.0 = exact 3.0x optical zoom
        public float MaxFov = 85f;
        public float DefaultFov = 65f;
        public float ZoomSpeed = 25f;

        // [B3-07] Tactical Night Vision, Laser Rangefinder & Recon Beacon Telemetry
        public bool IsNightVisionEnabled { get; private set; }
        public bool HasValidLaserHit { get; private set; }
        public float CurrentLaserRangeMeters { get; private set; } = -1f;
        public Vector3 CurrentLaserHitPoint { get; private set; }
        public PingInstance ActiveReconPing => _reconPingInstance;

        private AlfaSubController _sub;
        private AlfaSubRig _rig;
        private GameObject _worldHudRoot;
        private Camera _worldHudAttachedCamera;
        private Image _worldHudVignetteImg;
        private Image _worldHudCompassRingImg;
        private Image _worldHudCompassArrowImg;
        private RectTransform _worldHudCompassArrowRt;
        private TextMeshProUGUI _worldHudTitleText;
        private TextMeshProUGUI _worldHudMetaText;
        private TextMeshProUGUI _worldHudFooterText;
        private bool _cyclopsCamHudHarvested;
        private bool _initialized;
        private bool _cameraHousingsRequested;
        private readonly RaycastHit[] _laserHitBuffer = new RaycastHit[16];
        private GameObject _reconPingGo;
        private PingInstance _reconPingInstance;
        public int VanillaCameraHousingsMountedCount { get; private set; }

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            InitializeCameraMounts();
        }

        private void Start()
        {
            TryStartVanillaCameraHousings();
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaCameraHousings();
        }

        private void TryStartVanillaCameraHousings()
        {
            if (!_cameraHousingsRequested && gameObject.activeInHierarchy)
            {
                _cameraHousingsRequested = true;
                StartCoroutine(MountVanillaMapRoomCameraHousingsRoutine());
            }
        }

        /// <summary>
        /// R-33 (Wave 3 Approved): Clones official vanilla TechType.MapRoomCamera drone housings onto all 3
        /// exterior camera mounts (positioned cleanly behind each camera lens so the lens never sees inside!).
        /// </summary>
        private IEnumerator MountVanillaMapRoomCameraHousingsRoutine()
        {
            yield return new WaitForSeconds(0.55f);
            InitializeCameraMounts();

            GameObject camPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.MapRoomCamera, go => camPrefab = go);
            if (camPrefab == null || CameraMounts == null) yield break;

            // GI1-14: Seat all 3 official vanilla MapRoomCamera drone pods 0.0mm DEAD-FLUSH inside the 3 exact
            // GI1-01b titanium aerodynamic gimbal cradles in submarine local space (zero floating pods in 03/08/10!)
            var podCradleSpecs = new (Vector3 localPos, Vector3 localEuler)[]
            {
                (new Vector3(0f,  5.27f,  11.20f), new Vector3( 6f,   0f, 0f)),  // Dorsal Sail Brow Cradle (top Y=5.14)
                (new Vector3(0f, -4.29f,   3.00f), new Vector3(16f,   0f, 0f)),  // Ventral Keel Cradle (top Y=-4.16)
                (new Vector3(0f,  3.98f, -25.80f), new Vector3(14f, 180f, 0f))   // Stern Mast Cradle (top Y=3.85)
            };

            Transform podsParent = transform.Find("Alfa_ExternalCameras") ?? transform;

            int mounted = 0;
            for (int i = 0; i < CameraMounts.Length && i < podCradleSpecs.Length; i++)
            {
                if (i == 2) continue; // USER-FIX-104: Stern camera mast & MapRoomCamera pod housing removed; CAM-03 camera & spotlight remain 100% active!
                var m = CameraMounts[i];
                if (m == null || m.MountTransform == null) continue;
                string podName = $"Vanilla_MapRoomCamera_Housing_{i + 1}";
                if (podsParent.Find(podName) != null) continue;

                GameObject anchor = new GameObject(podName);
                anchor.transform.SetParent(podsParent, false);
                anchor.transform.localPosition = podCradleSpecs[i].localPos;
                anchor.transform.localEulerAngles = podCradleSpecs[i].localEuler;

                GameObject clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(camPrefab, anchor.transform, $"MapRoomCamera_Pod_{i + 1}");
                if (clone == null)
                {
                    Destroy(anchor);
                    continue;
                }

                AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: false, preserveParticles: false, preserveLights: false);
                clone.transform.localPosition = Vector3.zero;
                clone.transform.localRotation = Quaternion.identity;
                clone.transform.localScale = Vector3.one;
                clone.SetActive(true);

                if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, anchor.transform, new Vector3(0.36f, 0.36f, 0.36f), includeUiGraphics: false))
                {
                    AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                    m.HousingObject = anchor;
                    SetHousingRenderersVisible(anchor, ActiveCameraIndex != i);
                    if (m.CameraComponent != null) m.CameraComponent.nearClipPlane = 0.25f;
                    mounted++;
                }
                else
                {
                    Destroy(anchor);
                }
            }

            VanillaCameraHousingsMountedCount = mounted;
            Debug.Log($"[AlfaExtCams] R-33/USER-FIX-104 complete: mounted {mounted}/2 official vanilla MapRoomCamera pod housings (CAM-03 stern housing omitted).");
        }

        public void InitializeCameraMounts()
        {
            if (_initialized && CameraMounts != null && CameraMounts.Length == 3 && CameraMounts[0] != null && CameraMounts[0].CameraComponent != null)
                return;

            var specs = new (string name, Vector3 pos, Vector3 euler)[]
            {
                // GI1-04: Raise dorsal conning camera +0.35m & gentler 6° pitch so dorsal hull occupies <25% of Shot 74!
                ("CAM-01 CONNING TOWER DORSAL", new Vector3(0f, 5.80f, 10.2f), new Vector3(6f, 0f, 0f)),
                ("CAM-02 VENTRAL KEEL", new Vector3(0f, -4.45f, 3.0f), new Vector3(22f, 0f, 0f)),
                // IA2-132: Raise stern camera cleanly above top 2 pump-jet shrouds (Y=5.18, Z=-26.85, pitch 10 deg)
                // for an unobstructed sweeping aft tactical ocean & pump-jet wake view in Shot 75!
                ("CAM-03 STERN 6-PUMP-JET", new Vector3(0f, 5.18f, -26.85f), new Vector3(10f, 180f, 0f))
            };

            Transform parentRoot = transform.Find("Alfa_ExternalCameras");
            if (parentRoot == null)
            {
                GameObject rootObj = new GameObject("Alfa_ExternalCameras");
                rootObj.transform.SetParent(transform, false);
                parentRoot = rootObj.transform;
            }

            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            // IA2-132: Sync empty CamSternMount to the elevated unobstructed stern vantage so both live CAM-03
            // and InGameTestHarness Shot 75 frame cleanly over the top pump-jet shrouds!
            if (_rig != null && _rig.CamSternMount != null && _rig.CamSternMount.GetComponentInChildren<Renderer>(true) == null)
            {
                _rig.CamSternMount.localPosition = new Vector3(0f, 5.18f, -26.85f);
                _rig.CamSternMount.localEulerAngles = new Vector3(10f, 180f, 0f);
            }
            Transform[] rigMounts = new Transform[]
            {
                _rig != null ? _rig.CamDorsalMount : null,
                _rig != null ? _rig.CamVentralMount : null,
                _rig != null ? _rig.CamSternMount : null
            };

            CameraMounts = new ExternalCameraMount[specs.Length];
            for (int i = 0; i < specs.Length; i++)
            {
                var spec = specs[i];
                GameObject mountObj = new GameObject($"ExtCamMount_{i + 1}_{spec.name.Replace(" ", "_")}");
                if (rigMounts[i] != null)
                {
                    mountObj.transform.SetParent(rigMounts[i], false);
                    mountObj.transform.localPosition = (i == 0) ? new Vector3(0f, 0.35f, 0f) : Vector3.zero;
                    mountObj.transform.localEulerAngles = spec.euler;
                }
                else
                {
                    mountObj.transform.SetParent(parentRoot, false);
                    mountObj.transform.localPosition = spec.pos;
                    mountObj.transform.localEulerAngles = spec.euler;
                }

                Camera cam = mountObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.fieldOfView = DefaultFov;
                cam.nearClipPlane = 0.2f;
                cam.farClipPlane = 600f;
                cam.depth = 12f; // Renders over main player camera when active

                SyncNativeWaterComponentsToCamera(cam);

                // Per-camera gimbaled spotlight
                GameObject spotObj = new GameObject($"CamSpot_{i + 1}");
                spotObj.transform.SetParent(mountObj.transform, false);
                spotObj.transform.localPosition = Vector3.zero;
                spotObj.transform.localRotation = Quaternion.identity;

                Light spot = spotObj.AddComponent<Light>();
                spot.type = LightType.Spot;
                spot.color = new Color(0.82f, 0.96f, 1.0f);
                spot.intensity = 3.0f;
                spot.range = 105f;
                spot.spotAngle = 58f;
                spot.shadows = LightShadows.None;
                spot.enabled = false;

                // [B3-07] Camera-local zero-aggro night-vision fill light (enabled ONLY inside OnPreCull..OnPostRender!)
                GameObject nvgLightObj = new GameObject($"CamNvgFill_{i + 1}");
                nvgLightObj.transform.SetParent(mountObj.transform, false);
                nvgLightObj.transform.localPosition = Vector3.zero;
                nvgLightObj.transform.localRotation = Quaternion.identity;
                Light nvgFill = nvgLightObj.AddComponent<Light>();
                nvgFill.type = LightType.Spot;
                nvgFill.color = new Color(0.32f, 0.96f, 0.68f);
                nvgFill.intensity = 2.2f;
                nvgFill.range = 135f;
                nvgFill.spotAngle = 118f;
                nvgFill.shadows = LightShadows.None;
                nvgFill.enabled = false;

                var nvgDriver = mountObj.AddComponent<AlfaExtCamNightVisionDriver>();
                nvgDriver.CameraFillLight = nvgFill;
                nvgDriver.NightVisionActive = false;

                CameraMounts[i] = new ExternalCameraMount
                {
                    DisplayName = spec.name,
                    LocalPosition = spec.pos,
                    DefaultLocalEuler = spec.euler,
                    MountTransform = mountObj.transform,
                    CameraComponent = cam,
                    Spotlight = spot,
                    SpotlightOn = true,
                    CurrentYaw = spec.euler.y,
                    CurrentPitch = spec.euler.x,
                    CurrentFov = DefaultFov,
                    TargetFov = DefaultFov,
                    NvgDriver = nvgDriver
                };
            }

            _initialized = true;
        }

        private void Update()
        {
            if (!IsViewingCamera) return;

            ExternalCameraMount active = CameraMounts[ActiveCameraIndex];
            if (active == null || active.CameraComponent == null)
            {
                ExitCameraView();
                return;
            }

            // Camera switching hotkeys
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                ExitCameraView();
                return;
            }
            if (Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.LeftArrow))
            {
                PreviousCamera();
                return;
            }
            if (Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.RightArrow))
            {
                NextCamera();
                return;
            }
            if (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.F))
            {
                ToggleCameraSpotlight();
            }
            if (Input.GetKeyDown(KeyCode.C))
            {
                active.IsRecentering = true;
                AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            }
            if (Input.GetKeyDown(KeyCode.N))
            {
                ToggleNightVision();
            }
            if (Input.GetKeyDown(KeyCode.M) || Input.GetMouseButtonDown(2))
            {
                PlaceTacticalReconPing(active.CameraComponent);
            }
            if (Input.GetKeyDown(KeyCode.G) && _sub != null && _sub.ARDomeController != null)
            {
                _sub.ARDomeController.TriggerAesaSonarPulse();
            }

            // [NEXT-45 + NEXT-46] Keep external camera free of motion blur & synced with vanilla Cyclops SonarScreenFX
            SuppressMainCameraScreenMotionBlur(true);
            DisableCameraMotionBlurAndGhosting(active.CameraComponent);
            bool subSonarActive = _sub != null && _sub.ARDomeController != null && _sub.ARDomeController.IsSonarPulseActive;
            float subSonarProg = (_sub != null && _sub.ARDomeController != null) ? _sub.ARDomeController.SonarPulseProgress : -1f;
            SyncCyclopsSonarFxToCamera(active.CameraComponent, subSonarActive, subSonarProg);

            // Smooth mouse pan & tilt (cancels recentering if moved manually)
            float zoomScale = Mathf.Tan(active.CurrentFov * Mathf.Deg2Rad * 0.5f) / Mathf.Tan(DefaultFov * Mathf.Deg2Rad * 0.5f);
            Vector2 look = GameInput.GetLookDelta() * Mathf.Min(1f, zoomScale);
            if (Player.main != null) look *= Player.main.mesmerizedSpeedMultiplier;
            float mx = look.x;
            float my = look.y;
            if (Mathf.Abs(mx) > 0.001f || Mathf.Abs(my) > 0.001f)
            {
                active.IsRecentering = false;
                active.CurrentYaw += mx;
                active.CurrentPitch = Mathf.Clamp(active.CurrentPitch - my, -65f, 75f);
                active.MountTransform.localEulerAngles = new Vector3(active.CurrentPitch, active.CurrentYaw, 0f);
            }
            else if (active.IsRecentering)
            {
                active.CurrentYaw = Mathf.SmoothDampAngle(active.CurrentYaw, active.DefaultLocalEuler.y, ref active.YawVelocity, 0.14f);
                active.CurrentPitch = Mathf.SmoothDampAngle(active.CurrentPitch, active.DefaultLocalEuler.x, ref active.PitchVelocity, 0.14f);
                active.MountTransform.localEulerAngles = new Vector3(active.CurrentPitch, active.CurrentYaw, 0f);
                if (Mathf.Abs(Mathf.DeltaAngle(active.CurrentYaw, active.DefaultLocalEuler.y)) < 0.15f &&
                    Mathf.Abs(Mathf.DeltaAngle(active.CurrentPitch, active.DefaultLocalEuler.x)) < 0.15f)
                {
                    active.CurrentYaw = active.DefaultLocalEuler.y;
                    active.CurrentPitch = active.DefaultLocalEuler.x;
                    active.MountTransform.localEulerAngles = new Vector3(active.CurrentPitch, active.CurrentYaw, 0f);
                    active.IsRecentering = false;
                }
            }

            // [B3-07] Spring-damped 1.0x ~ 3.0x optical FOV zoom
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
            {
                active.TargetFov = Mathf.Clamp(active.TargetFov - scroll * ZoomSpeed, MinFov, MaxFov);
            }
            if (Mathf.Abs(active.CurrentFov - active.TargetFov) > 0.02f)
            {
                active.CurrentFov = Mathf.SmoothDamp(active.CurrentFov, active.TargetFov, ref active.FovVelocity, 0.10f);
                active.CameraComponent.fieldOfView = active.CurrentFov;
            }

            // Sync spotlight & night vision state (Silent Running disables external floodlight!)
            bool powered = _sub == null || _sub.HasPower;
            bool silent = _sub != null && _sub.SilentRunning;
            if (active.Spotlight != null)
            {
                active.Spotlight.enabled = powered && !silent && active.SpotlightOn;
            }
            if (active.NvgDriver != null)
            {
                active.NvgDriver.NightVisionActive = powered && IsNightVisionEnabled;
            }

            UpdateLaserRangefinder(active.CameraComponent);

            // USER-FIX-110: Keep live uGUI_CameraCyclops overlay continuously synced during live camera viewing
            if (AlfaSubController.SuppressHudForScreenshots)
            {
                if (_worldHudRoot != null && _worldHudRoot.activeSelf && _worldHudAttachedCamera == active.CameraComponent)
                {
                    HideScreenshotHudOverlay();
                }
            }
            else
            {
                ShowScreenshotHudOverlay(active.CameraComponent, ActiveCameraIndex);
            }
        }

        private void LateUpdate()
        {
            // IT15-01 & GI1-14: Automatically hide ANY MapRoomCamera pod housing (GameObject + all child Renderers)
            // whenever ANY active rendering camera (MainCamera, harness capture camera, or external camera) is within 2.2m
            // of that pod -> 0.00% lens bezel clipping in Shots 73/74/75 GUARANTEED!
            if (CameraMounts == null) return;
            Camera activeCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            Vector3 camPos = activeCam != null ? activeCam.transform.position : Vector3.zero;
            bool hasCam = activeCam != null;

            for (int i = 0; i < CameraMounts.Length; i++)
            {
                var m = CameraMounts[i];
                if (m == null || m.HousingObject == null) continue;
                bool viewingThis = (ActiveCameraIndex == i);
                bool cameraNearPod = hasCam && Vector3.SqrMagnitude(camPos - m.HousingObject.transform.position) < (2.20f * 2.20f);
                bool shouldShow = !viewingThis && !cameraNearPod;
                if (m.HousingObject.activeSelf != shouldShow)
                {
                    SetHousingRenderersVisible(m.HousingObject, shouldShow);
                }
            }
        }

        public void SetCameraHousingsVisible(bool visible)
        {
            if (CameraMounts == null) return;
            for (int i = 0; i < CameraMounts.Length; i++)
            {
                if (CameraMounts[i] != null && CameraMounts[i].HousingObject != null)
                {
                    SetHousingRenderersVisible(CameraMounts[i].HousingObject, visible && ActiveCameraIndex != i);
                }
            }
        }

        private static void SetHousingRenderersVisible(GameObject housing, bool visible)
        {
            if (housing == null) return;
            housing.SetActive(visible);
            var rends = housing.GetComponentsInChildren<Renderer>(true);
            for (int r = 0; r < rends.Length; r++)
            {
                if (rends[r] != null) rends[r].enabled = visible;
            }
        }

        // ==================== PUBLIC API (Usable by UI, Pilot Hotkeys & InGameTestHarness) ====================

        public bool EnterCameraView(int index = 0)
        {
            InitializeCameraMounts();
            if (CameraMounts == null || CameraMounts.Length == 0) return false;
            return SwitchCamera(Mathf.Clamp(index, 0, CameraMounts.Length - 1));
        }

        public bool SwitchCamera(int index)
        {
            InitializeCameraMounts();
            if (CameraMounts == null || index < 0 || index >= CameraMounts.Length) return false;

            for (int i = 0; i < CameraMounts.Length; i++)
            {
                var m = CameraMounts[i];
                if (m == null) continue;
                bool enable = (i == index);
                // VIS13-01: Hide ONLY the active camera's own MapRoomCamera housing while looking through its lens (0% bezel clipping!)
                if (m.HousingObject != null)
                {
                    m.HousingObject.SetActive(!enable);
                }
                if (m.CameraComponent != null)
                {
                    if (enable)
                    {
                        SyncNativeWaterComponentsToCamera(m.CameraComponent);
                    }
                    m.CameraComponent.enabled = enable;
                }
                if (m.Spotlight != null)
                {
                    bool powered = _sub == null || _sub.HasPower;
                    bool silent = _sub != null && _sub.SilentRunning;
                    m.Spotlight.enabled = enable && powered && !silent && m.SpotlightOn;
                }
                if (m.NvgDriver != null)
                {
                    bool powered = _sub == null || _sub.HasPower;
                    m.NvgDriver.NightVisionActive = enable && powered && IsNightVisionEnabled;
                }
            }

            ActiveCameraIndex = index;
            AlfaSoundscapeHarvester.PlayCameraSwitchSound(transform.position);
            if (!AlfaSubController.SuppressHudForScreenshots &&
                CameraMounts[index] != null &&
                CameraMounts[index].CameraComponent != null)
            {
                ShowScreenshotHudOverlay(CameraMounts[index].CameraComponent, index);
            }
            return true;
        }

        public void NextCamera()
        {
            if (CameraMounts == null || CameraMounts.Length == 0) return;
            int next = (ActiveCameraIndex + 1) % CameraMounts.Length;
            SwitchCamera(next);
        }

        public void PreviousCamera()
        {
            if (CameraMounts == null || CameraMounts.Length == 0) return;
            int prev = (ActiveCameraIndex - 1 + CameraMounts.Length) % CameraMounts.Length;
            SwitchCamera(prev);
        }

        public void ExitCameraView()
        {
            if (CameraMounts != null)
            {
                for (int i = 0; i < CameraMounts.Length; i++)
                {
                    var m = CameraMounts[i];
                    if (m == null) continue;
                    if (m.CameraComponent != null) m.CameraComponent.enabled = false;
                    if (m.Spotlight != null) m.Spotlight.enabled = false;
                    if (m.NvgDriver != null) m.NvgDriver.NightVisionActive = false;
                    if (m.HousingObject != null) m.HousingObject.SetActive(true);
                }
            }
            HideScreenshotHudOverlay();
            ActiveCameraIndex = -1;
        }

        public void SetZoom(float targetFov)
        {
            if (!IsViewingCamera) return;
            ExternalCameraMount active = CameraMounts[ActiveCameraIndex];
            active.TargetFov = Mathf.Clamp(targetFov, MinFov, MaxFov);
            active.CurrentFov = active.TargetFov;
            active.FovVelocity = 0f;
            if (active.CameraComponent != null)
                active.CameraComponent.fieldOfView = active.CurrentFov;
        }

        public void ToggleNightVision()
        {
            IsNightVisionEnabled = !IsNightVisionEnabled;
            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            if (IsViewingCamera)
            {
                var active = CameraMounts[ActiveCameraIndex];
                if (active != null && active.NvgDriver != null)
                {
                    active.NvgDriver.NightVisionActive = (_sub == null || _sub.HasPower) && IsNightVisionEnabled;
                }
            }
        }

        private void UpdateLaserRangefinder(Camera cam)
        {
            HasValidLaserHit = false;
            CurrentLaserRangeMeters = -1f;
            if (cam == null) return;

            int mask = ~((1 << LayerID.Player) | (1 << LayerID.Useable) | (1 << LayerID.Trigger));
            int hits = Physics.RaycastNonAlloc(cam.transform.position, cam.transform.forward, _laserHitBuffer, 450f, mask, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            Vector3 bestPt = Vector3.zero;
            for (int i = 0; i < hits; i++)
            {
                Collider c = _laserHitBuffer[i].collider;
                if (c == null || c.transform.IsChildOf(transform)) continue;
                if (_laserHitBuffer[i].distance < bestDist)
                {
                    bestDist = _laserHitBuffer[i].distance;
                    bestPt = _laserHitBuffer[i].point;
                }
            }

            if (bestDist < 450f)
            {
                HasValidLaserHit = true;
                CurrentLaserRangeMeters = bestDist;
                CurrentLaserHitPoint = bestPt;
            }
        }

        public bool PlaceTacticalReconPing(Camera cam)
        {
            if (cam == null) return false;
            UpdateLaserRangefinder(cam);
            Vector3 targetPt = HasValidLaserHit
                ? CurrentLaserHitPoint
                : (cam.transform.position + cam.transform.forward * 80f);
            float dist = Vector3.Distance(cam.transform.position, targetPt);

            if (_reconPingGo == null)
            {
                _reconPingGo = new GameObject("Alfa_TacticalReconPing");
                _reconPingInstance = _reconPingGo.AddComponent<PingInstance>();
                _reconPingInstance.origin = _reconPingGo.transform;
                _reconPingInstance.pingType = PingType.Signal;
                _reconPingInstance.visible = true;
                _reconPingInstance.SetColor(1);
            }

            _reconPingGo.transform.position = targetPt;
            _reconPingInstance.SetLabel(AlfaLoc.Pick(
                $"ALFA-705 RECON WAYPOINT ({Mathf.Max(0, Mathf.RoundToInt(-targetPt.y))}m)",
                $"阿尔法-705 光学侦察信标 ({Mathf.Max(0, Mathf.RoundToInt(-targetPt.y))}m)", $"РАЗВЕДМАЯК «АЛЬФА-705» ({Mathf.Max(0, Mathf.RoundToInt(-targetPt.y))} м)"));
            _reconPingInstance.visible = true;
            try { PingManager.NotifyRename(_reconPingInstance); } catch { }

            AlfaSoundscapeHarvester.PlaySonarPingUi(transform.position);
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                $"[ALFA-705] Tactical recon beacon placed at {dist:0}m (Depth {Mathf.Max(0, Mathf.RoundToInt(-targetPt.y))}m).",
                $"[阿尔法-705] 已在前方 {dist:0}m 处投放战术侦察信标（水深 {Mathf.Max(0, Mathf.RoundToInt(-targetPt.y))}m）。", $"[АЛЬФА-705] Разведывательный маяк установлен в {dist:0} м. Глубина: {Mathf.Max(0, Mathf.RoundToInt(-targetPt.y))} м."));
            return true;
        }

        public void SetCameraSpotlight(bool on, int camIndex = -1)
        {
            int idx = camIndex >= 0 ? camIndex : ActiveCameraIndex;
            if (CameraMounts == null || idx < 0 || idx >= CameraMounts.Length) return;
            var m = CameraMounts[idx];
            if (m == null) return;
            m.SpotlightOn = on;
            if (m.Spotlight != null)
            {
                bool powered = _sub == null || _sub.HasPower;
                m.Spotlight.enabled = (idx == ActiveCameraIndex) && powered && on;
            }
        }

        public void ToggleCameraSpotlight()
        {
            if (!IsViewingCamera) return;
            SetCameraSpotlight(!CameraMounts[ActiveCameraIndex].SpotlightOn, ActiveCameraIndex);
        }

        public Camera GetCamera(int index)
        {
            InitializeCameraMounts();
            if (CameraMounts == null || index < 0 || index >= CameraMounts.Length) return null;
            return CameraMounts[index]?.CameraComponent;
        }

        public static void SyncNativeWaterComponentsToCamera(Camera targetCam)
        {
            if (targetCam == null) return;
            try
            {
                Camera mainCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                if (mainCam == null) return;

                targetCam.cullingMask = mainCam.cullingMask & ~(1 << LayerID.Player);
                targetCam.renderingPath = mainCam.renderingPath;
                targetCam.clearFlags = mainCam.clearFlags;
                targetCam.backgroundColor = mainCam.backgroundColor;
                targetCam.allowHDR = mainCam.allowHDR;
                targetCam.allowMSAA = mainCam.allowMSAA;
                float[] distances = mainCam.layerCullDistances;
                if (distances != null && distances.Length == 32)
                {
                    targetCam.layerCullDistances = distances;
                    targetCam.layerCullSpherical = mainCam.layerCullSpherical;
                }

                WaterscapeVolumeOnCamera mainWvc = mainCam.GetComponent<WaterscapeVolumeOnCamera>();
                if (mainWvc != null && mainWvc.settings != null)
                {
                    WaterscapeVolumeOnCamera wvc = targetCam.GetComponent<WaterscapeVolumeOnCamera>();
                    if (wvc == null)
                    {
                        targetCam.gameObject.SetActive(false);
                        wvc = targetCam.gameObject.AddComponent<WaterscapeVolumeOnCamera>();
                        wvc.settings = mainWvc.settings;
                        targetCam.gameObject.SetActive(true);
                    }
                    else
                    {
                        wvc.settings = mainWvc.settings;
                    }
                    wvc.SetVisible(true);
                    wvc.enabled = true;
                }

                WaterSurfaceOnCamera mainWsc = mainCam.GetComponent<WaterSurfaceOnCamera>();
                if (mainWsc != null && mainWsc.waterSurface != null)
                {
                    WaterSurfaceOnCamera wsc = targetCam.GetComponent<WaterSurfaceOnCamera>();
                    if (wsc == null)
                    {
                        targetCam.gameObject.SetActive(false);
                        wsc = targetCam.gameObject.AddComponent<WaterSurfaceOnCamera>();
                        wsc.waterSurface = mainWsc.waterSurface;
                        targetCam.gameObject.SetActive(true);
                    }
                    else
                    {
                        wsc.waterSurface = mainWsc.waterSurface;
                    }
                    wsc.SetVisible(true);
                    wsc.enabled = true;
                }

                // [NEXT-45] Ensure all secondary RenderTexture / Surveillance cameras NEVER inherit MotionBlur or TAA ghosting
                DisableCameraMotionBlurAndGhosting(targetCam);
            }
            catch { }
        }

        private static bool _savedPostFxCaptured;
        private static bool _postFxCurrentlySuppressed;
        private static bool _origMotionBlurEnabled;
        private static bool _origAaEnabled;
        private static UnityEngine.PostProcessing.AntialiasingModel.Settings _origAaSettings;
        private static UnityEngine.PostProcessing.PostProcessingProfile _trackedMainProfile;

        /// <summary>
        /// [NEXT-45] Eliminates Motion Blur, DepthMotionVectors smearing, and TAA history-buffer ghosting
        /// on any secondary RenderTexture or surveillance camera (AR Dome Portal, Panoramic, External Cameras, Reverse PiP).
        /// </summary>
        public static void DisableCameraMotionBlurAndGhosting(Camera targetCam)
        {
            if (targetCam == null) return;
            try
            {
                targetCam.allowDynamicResolution = false;
                targetCam.depthTextureMode &= ~DepthTextureMode.MotionVectors;

                var uwePp = targetCam.GetComponent<UwePostProcessingManager>();
                if (uwePp != null && uwePp.enabled)
                {
                    uwePp.enabled = false;
                }

                var ppBeh = targetCam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
                if (ppBeh != null && ppBeh.enabled)
                {
                    ppBeh.enabled = false;
                }
            }
            catch { }
        }

        /// <summary>
        /// [NEXT-45] Suppresses shutter Motion Blur &amp; TAA temporal ghosting on MainCamera while the player is inside
        /// or piloting ALFA-705 so the AR Dome panoramic screen and all cabin WorldSpace displays remain razor-sharp
        /// during high-speed maneuvers and rapid mouse look, restoring user settings cleanly when exiting outside.
        /// </summary>
        public static void SuppressMainCameraScreenMotionBlur(bool suppress)
        {
            try
            {
                Camera mainCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                if (mainCam == null) return;

                var ppBeh = mainCam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
                var profile = ppBeh != null ? ppBeh.profile : UwePostProcessingManager.currentProfile;
                if (profile == null) return;

                if (suppress)
                {
                    if (!_savedPostFxCaptured || _trackedMainProfile != profile)
                    {
                        _trackedMainProfile = profile;
                        _origMotionBlurEnabled = profile.motionBlur != null && profile.motionBlur.enabled;
                        _origAaEnabled = profile.antialiasing != null && profile.antialiasing.enabled;
                        if (profile.antialiasing != null)
                        {
                            _origAaSettings = profile.antialiasing.settings;
                        }
                        _savedPostFxCaptured = true;
                    }

                    if (profile.motionBlur != null && profile.motionBlur.enabled)
                    {
                        profile.motionBlur.enabled = false;
                    }

                    if (profile.antialiasing != null && profile.antialiasing.enabled)
                    {
                        var aa = profile.antialiasing.settings;
                        if (aa.method == UnityEngine.PostProcessing.AntialiasingModel.Method.Taa)
                        {
                            aa.method = UnityEngine.PostProcessing.AntialiasingModel.Method.Fxaa;
                            profile.antialiasing.settings = aa;
                        }
                    }

                    mainCam.depthTextureMode &= ~DepthTextureMode.MotionVectors;
                    _postFxCurrentlySuppressed = true;
                }
                else if (_postFxCurrentlySuppressed && _savedPostFxCaptured && _trackedMainProfile == profile)
                {
                    if (profile.motionBlur != null)
                    {
                        profile.motionBlur.enabled = _origMotionBlurEnabled;
                    }
                    if (profile.antialiasing != null)
                    {
                        profile.antialiasing.enabled = _origAaEnabled;
                        profile.antialiasing.settings = _origAaSettings;
                    }
                    _postFxCurrentlySuppressed = false;
                }
            }
            catch { }
        }

        /// <summary>
        /// [NEXT-46] Synchronizes Subnautica's genuine Cyclops <see cref="SonarScreenFX"/> topographic contour wireframe
        /// shader &amp; live <c>_SonarPingDistance</c> parameter from <see cref="SNCameraRoot"/>/<see cref="MainCamera"/>
        /// onto any secondary ocean rendering camera (AR Dome <c>OceanPortalCamera</c>, <c>ARPanoramicCamera</c>, or External Cameras).
        /// </summary>
        public static void SyncCyclopsSonarFxToCamera(Camera targetCam, bool sonarActive, float normalizedProgress)
        {
            if (targetCam == null) return;
            try
            {
                Camera mainCam = (SNCameraRoot.main != null && SNCameraRoot.main.mainCamera != null)
                    ? SNCameraRoot.main.mainCamera
                    : (MainCamera.camera != null ? MainCamera.camera : Camera.main);
                SonarScreenFX mainFx = mainCam != null ? mainCam.GetComponent<SonarScreenFX>() : null;
                SonarScreenFX targetFx = targetCam.GetComponent<SonarScreenFX>();

                bool mainPinging = mainFx != null && mainFx.enabled && mainFx.pingDistance <= 1.0f;
                bool wantActive = (sonarActive && normalizedProgress >= 0f && normalizedProgress <= 1.0f) || mainPinging;

                if (!wantActive)
                {
                    if (targetFx != null && targetFx.enabled)
                    {
                        targetFx.enabled = false;
                    }
                    return;
                }

                Shader sonarShader = (mainFx != null && mainFx._shader != null)
                    ? mainFx._shader
                    : Shader.Find("Hidden/SonarScreenFX");
                if (sonarShader == null) return;

                if (targetFx == null)
                {
                    bool wasGoActive = targetCam.gameObject.activeSelf;
                    if (wasGoActive) targetCam.gameObject.SetActive(false);
                    targetFx = targetCam.gameObject.AddComponent<SonarScreenFX>();
                    targetFx._shader = sonarShader;
                    targetFx.waveDuration = mainFx != null && mainFx.waveDuration > 0.1f ? mainFx.waveDuration : 5.0f;
                    targetFx.pingDistanceShaderID = Shader.PropertyToID("_SonarPingDistance");
                    targetFx.enabled = false;
                    if (wasGoActive) targetCam.gameObject.SetActive(true);
                }
                else
                {
                    if (targetFx._shader == null) targetFx._shader = sonarShader;
                    if (targetFx.pingDistanceShaderID == 0) targetFx.pingDistanceShaderID = Shader.PropertyToID("_SonarPingDistance");
                }

                targetCam.depthTextureMode |= DepthTextureMode.Depth;
                if (targetCam.farClipPlane < 450f)
                {
                    targetCam.farClipPlane = 450f;
                }

                float pingDist = mainPinging ? Mathf.Clamp01(mainFx.pingDistance) : Mathf.Clamp01(normalizedProgress);
                // Enable BEFORE assigning pingDistance because SonarScreenFX.OnEnable() resets pingDistance = 0f!
                if (!targetFx.enabled)
                {
                    targetFx.enabled = true;
                }
                targetFx.pingDistance = pingDist;
                Shader.SetGlobalFloat(targetFx.pingDistanceShaderID, pingDist);
                WaterscapeVolumeOnCamera.doWaterFogCullingAdjustments = false;
            }
            catch { }
        }

        public string GetActiveCameraName()
        {
            if (!IsViewingCamera) return "NONE";
            return CameraMounts[ActiveCameraIndex].DisplayName;
        }

        /// <summary>
        /// IA2-131 + USER-FIX-110: Attaches a crisp 100% vanilla uGUI_CameraCyclops-styled World-Space Canvas HUD
        /// (Aller SDF TextMeshProUGUI, 9-slice Alterra capsules, harvested lens vignette & rotating submarine compass arrow)
        /// directly in front of targetCam for BOTH live gameplay and Camera.Render() screenshots 73-75!
        /// </summary>
        public void ShowScreenshotHudOverlay(Camera targetCam, int camIndex)
        {
            if (targetCam == null) return;
            InitializeCameraMounts();
            int idx = Mathf.Clamp(camIndex, 0, CameraMounts != null && CameraMounts.Length > 0 ? CameraMounts.Length - 1 : 0);
            ExternalCameraMount m = (CameraMounts != null && idx < CameraMounts.Length) ? CameraMounts[idx] : null;
            string camName = m != null ? m.DisplayName : $"CAM-{idx + 1:00}";
            float fov = m != null ? m.CurrentFov : targetCam.fieldOfView;
            float zoomFactor = DefaultFov / Mathf.Max(1f, fov);
            bool spotOn = m == null || m.SpotlightOn;

            EnsureWorldHudCanvas();
            if (_worldHudRoot == null) return;
            if (!_cyclopsCamHudHarvested)
            {
                TryHarvestCyclopsCameraSprites();
            }

            if (_worldHudRoot.transform.parent != targetCam.transform)
            {
                _worldHudRoot.transform.SetParent(targetCam.transform, false);
            }
            _worldHudAttachedCamera = targetCam;

            float dist = Mathf.Max(targetCam.nearClipPlane + 0.28f, 0.42f);
            float halfH = Mathf.Tan(targetCam.fieldOfView * 0.5f * Mathf.Deg2Rad) * dist;
            float aspect = targetCam.aspect > 0.1f ? targetCam.aspect : (16f / 9f);
            float halfW = halfH * aspect;

            _worldHudRoot.transform.localPosition = new Vector3(0f, 0f, dist);
            _worldHudRoot.transform.localRotation = Quaternion.identity;
            // Canvas is 1920x1080 -> scale cleanly to fill target camera frustum at 'dist'
            _worldHudRoot.transform.localScale = new Vector3((halfW * 2f) / 1920f, (halfH * 2f) / 1080f, 0.001f);

            int depthM = Mathf.Max(0, Mathf.RoundToInt(-transform.position.y));
            int hdgDeg = Mathf.RoundToInt((transform.eulerAngles.y % 360f + 360f) % 360f);
            bool silent = _sub != null && _sub.SilentRunning;
            bool spotActuallyOn = spotOn && !silent;

            string locCamName = idx == 0
                ? AlfaLoc.Pick("CAM-01 CONNING TOWER DORSAL", "CAM-01 指挥围壳背脊全景", "КАМ-01 • ВЕРХ РУБКИ")
                : idx == 1
                    ? AlfaLoc.Pick("CAM-02 VENTRAL KEEL", "CAM-02 舰腹龙骨与补给井", "КАМ-02 • ПОД КИЛЕМ")
                    : AlfaLoc.Pick("CAM-03 STERN 6-PUMP-JET", "CAM-03 舰尾六组矢量泵喷", "КАМ-03 • КОРМОВЫЕ ВОДОМЁТЫ");

            string rngStr = HasValidLaserHit
                ? AlfaLoc.Pick($"RNG {CurrentLaserRangeMeters:0}m", $"测距 {CurrentLaserRangeMeters:0}m", $"ДАЛЬН. {CurrentLaserRangeMeters:0} м")
                : AlfaLoc.Pick("RNG ---", "测距 ---", "ДАЛЬН. ---");
            string nvgStr = IsNightVisionEnabled
                ? AlfaLoc.Pick("  •  NVG ON", "  •  微光夜视", "  •  НОЧНОЕ ВИДЕНИЕ")
                : string.Empty;

            if (_worldHudTitleText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_worldHudTitleText);
                _worldHudTitleText.text = locCamName + nvgStr;
                _worldHudTitleText.color = IsNightVisionEnabled ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextBright;
            }
            if (_worldHudMetaText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_worldHudMetaText);
                _worldHudMetaText.text = AlfaLoc.Pick(
                    $"DEPTH {depthM}m  •  HDG {hdgDeg:000}°  •  {rngStr}  •  ZOOM {zoomFactor:0.0}×  •  LIGHT {(spotActuallyOn ? "ON" : "OFF")}",
                    $"水深 {depthM}m  •  航向 {hdgDeg:000}°  •  {rngStr}  •  变焦 {zoomFactor:0.0}×  •  补光 {(spotActuallyOn ? "开" : "关")}", $"ГЛУБ. {depthM} м  •  КУРС {hdgDeg:000}°  •  {rngStr}  •  ЗУМ {zoomFactor:0.0}×  •  СВЕТ {(spotActuallyOn ? "ВКЛ." : "ВЫКЛ.")}");
            }
            if (_worldHudFooterText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_worldHudFooterText);
                _worldHudFooterText.text = AlfaLoc.Pick(
                    "[Q/E] Cam  •  [Scroll] Zoom  •  [C] Center  •  [N] Night Vision  •  [M/MMB] Ping  •  [F] Light  •  [ESC] Exit",
                    "[Q/E] 切机位  •  [滚轮] 阻尼变焦  •  [C] 云台回中  •  [N] 微光夜视  •  [M/中键] 侦察标点  •  [F] 探照灯  •  [ESC] 退出", "[Q/E] Камера  •  [Колесо] Масштаб  •  [C] Центр  •  [N] Ночное зрение  •  [M/СКМ] Метка  •  [F] Свет  •  [Esc] Выход");
            }

            // Rotate compass arrow smoothly relative to submarine forward (-(camYaw - subYaw)), matching uGUI_CameraCyclops.SetDirection
            if (_worldHudCompassArrowRt != null)
            {
                float subYaw = transform.eulerAngles.y;
                float camYaw = targetCam.transform.eulerAngles.y;
                float relYaw = Mathf.DeltaAngle(subYaw, camYaw);
                _worldHudCompassArrowRt.localRotation = Quaternion.Euler(0f, 0f, -relYaw);
            }

            if (!_worldHudRoot.activeSelf)
            {
                _worldHudRoot.SetActive(true);
            }
        }

        public void HideScreenshotHudOverlay()
        {
            _worldHudAttachedCamera = null;
            if (_worldHudRoot != null)
            {
                _worldHudRoot.SetActive(false);
                if (this != null && transform != null)
                {
                    _worldHudRoot.transform.SetParent(transform, false);
                }
            }
        }

        private void OnDestroy()
        {
            if (_worldHudRoot != null)
            {
                Destroy(_worldHudRoot);
                _worldHudRoot = null;
            }
            if (_reconPingGo != null)
            {
                Destroy(_reconPingGo);
                _reconPingGo = null;
                _reconPingInstance = null;
            }
        }

        private void TryHarvestCyclopsCameraSprites()
        {
            if (_cyclopsCamHudHarvested) return;
            try
            {
                uGUI_CameraCyclops cycCam = uGUI_CameraCyclops.main;
                if (cycCam == null && uGUI.main != null)
                {
                    cycCam = uGUI.main.GetComponentInChildren<uGUI_CameraCyclops>(true);
                }
                if (cycCam == null) return;

                _cyclopsCamHudHarvested = true;

                if (cycCam.fader != null && cycCam.fader.sprite != null && _worldHudVignetteImg != null)
                {
                    _worldHudVignetteImg.sprite = cycCam.fader.sprite;
                    _worldHudVignetteImg.type = cycCam.fader.type;
                    _worldHudVignetteImg.color = new Color(0.01f, 0.08f, 0.14f, 0.24f);
                    _worldHudVignetteImg.gameObject.SetActive(true);
                }

                if (cycCam.arrow != null)
                {
                    Image arrowSrcImg = cycCam.arrow.GetComponent<Image>() ?? cycCam.arrow.GetComponentInChildren<Image>(true);
                    if (arrowSrcImg != null && arrowSrcImg.sprite != null && _worldHudCompassArrowImg != null)
                    {
                        _worldHudCompassArrowImg.sprite = arrowSrcImg.sprite;
                        _worldHudCompassArrowImg.preserveAspect = true;
                    }

                    if (cycCam.arrow.parent != null)
                    {
                        Image ringSrcImg = cycCam.arrow.parent.GetComponent<Image>();
                        if (ringSrcImg != null && ringSrcImg.sprite != null && _worldHudCompassRingImg != null)
                        {
                            _worldHudCompassRingImg.sprite = ringSrcImg.sprite;
                            _worldHudCompassRingImg.preserveAspect = true;
                        }
                    }
                }
            }
            catch { }
        }

        private void EnsureWorldHudCanvas()
        {
            if (_worldHudRoot != null) return;

            _worldHudRoot = new GameObject("Alfa_ExtCam_WorldHUD");
            _worldHudRoot.layer = 0;

            Canvas canvas = _worldHudRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 50;

            RectTransform rootRt = _worldHudRoot.GetComponent<RectTransform>();
            rootRt.sizeDelta = new Vector2(1920f, 1080f);
            rootRt.pivot = new Vector2(0.5f, 0.5f);

            // 1. Optional harvested uGUI_CameraCyclops lens vignette (inactive unless sprite harvested)
            GameObject vigGo = new GameObject("LensVignette");
            vigGo.transform.SetParent(_worldHudRoot.transform, false);
            RectTransform vigRt = vigGo.AddComponent<RectTransform>();
            vigRt.anchorMin = Vector2.zero;
            vigRt.anchorMax = Vector2.one;
            vigRt.offsetMin = Vector2.zero;
            vigRt.offsetMax = Vector2.zero;
            _worldHudVignetteImg = vigGo.AddComponent<Image>();
            _worldHudVignetteImg.color = new Color(0.01f, 0.08f, 0.14f, 0.20f);
            _worldHudVignetteImg.raycastTarget = false;
            vigGo.SetActive(false);

            Sprite pillSprite = AlfaVanillaUiTheme.GetPillSprite();
            Sprite rimSprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            Color bracketCol = new Color(AlfaVanillaUiTheme.RimCyan.r, AlfaVanillaUiTheme.RimCyan.g, AlfaVanillaUiTheme.RimCyan.b, 0.80f);
            Color reticleSoft = new Color(AlfaVanillaUiTheme.RimCyan.r, AlfaVanillaUiTheme.RimCyan.g, AlfaVanillaUiTheme.RimCyan.b, 0.45f);

            Image AddRoundedTick(Transform parent, string name, Vector2 pos, Vector2 size, Color col)
            {
                GameObject go = new GameObject(name);
                go.transform.SetParent(parent, false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = pos;
                rt.sizeDelta = size;
                Image img = go.AddComponent<Image>();
                img.sprite = pillSprite;
                img.type = Image.Type.Sliced;
                img.color = col;
                img.raycastTarget = false;
                return img;
            }

            RectTransform MakeGlassCapsule(string name, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size, Color fillCol, Color rimCol)
            {
                GameObject go = new GameObject(name);
                go.transform.SetParent(_worldHudRoot.transform, false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = anchor;
                rt.anchorMax = anchor;
                rt.pivot = pivot;
                rt.anchoredPosition = pos;
                rt.sizeDelta = size;

                Image bg = go.AddComponent<Image>();
                bg.sprite = pillSprite;
                bg.type = Image.Type.Sliced;
                bg.color = fillCol;
                bg.raycastTarget = false;

                GameObject rimGo = new GameObject("Rim");
                rimGo.transform.SetParent(rt, false);
                RectTransform rrt = rimGo.AddComponent<RectTransform>();
                rrt.anchorMin = Vector2.zero;
                rrt.anchorMax = Vector2.one;
                rrt.offsetMin = Vector2.zero;
                rrt.offsetMax = Vector2.zero;
                Image rim = rimGo.AddComponent<Image>();
                rim.sprite = rimSprite;
                rim.type = Image.Type.Sliced;
                rim.color = rimCol;
                rim.raycastTarget = false;

                return rt;
            }

            // 2. 4 sleek Alterra optical corner framing brackets
            const float bx = 896f, by = 486f, bLen = 62f, bThk = 4.5f;
            AddRoundedTick(_worldHudRoot.transform, "Brk_TL_H", new Vector2(-bx + bLen * 0.5f, by), new Vector2(bLen, bThk), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_TL_V", new Vector2(-bx, by - bLen * 0.5f), new Vector2(bThk, bLen), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_TR_H", new Vector2(bx - bLen * 0.5f, by), new Vector2(bLen, bThk), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_TR_V", new Vector2(bx, by - bLen * 0.5f), new Vector2(bThk, bLen), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_BL_H", new Vector2(-bx + bLen * 0.5f, -by), new Vector2(bLen, bThk), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_BL_V", new Vector2(-bx, -by + bLen * 0.5f), new Vector2(bThk, bLen), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_BR_H", new Vector2(bx - bLen * 0.5f, -by), new Vector2(bLen, bThk), bracketCol);
            AddRoundedTick(_worldHudRoot.transform, "Brk_BR_V", new Vector2(bx, -by + bLen * 0.5f), new Vector2(bThk, bLen), bracketCol);

            // 3. Open-center optical crosshair ticks
            AddRoundedTick(_worldHudRoot.transform, "Ret_L", new Vector2(-34f, 0f), new Vector2(24f, 2.5f), reticleSoft);
            AddRoundedTick(_worldHudRoot.transform, "Ret_R", new Vector2(34f, 0f), new Vector2(24f, 2.5f), reticleSoft);
            AddRoundedTick(_worldHudRoot.transform, "Ret_T", new Vector2(0f, 30f), new Vector2(2.5f, 18f), reticleSoft);
            AddRoundedTick(_worldHudRoot.transform, "Ret_B", new Vector2(0f, -30f), new Vector2(2.5f, 18f), reticleSoft);

            // 4. Top-Left Title Capsule (CAM-01 CONNING TOWER DORSAL) with live emerald status disc
            RectTransform titleCap = MakeGlassCapsule(
                "TopTitleCapsule",
                new Vector2(0f, 1f),
                new Vector2(0f, 1f),
                new Vector2(84f, -54f),
                new Vector2(530f, 50f),
                AlfaVanillaUiTheme.PanelGlassFill,
                AlfaVanillaUiTheme.RimCyan);

            GameObject liveDotGo = new GameObject("LiveDot");
            liveDotGo.transform.SetParent(titleCap, false);
            RectTransform dotRt = liveDotGo.AddComponent<RectTransform>();
            dotRt.anchorMin = new Vector2(0f, 0.5f);
            dotRt.anchorMax = new Vector2(0f, 0.5f);
            dotRt.pivot = new Vector2(0f, 0.5f);
            dotRt.anchoredPosition = new Vector2(20f, 0f);
            dotRt.sizeDelta = new Vector2(14f, 14f);
            Image dotImg = liveDotGo.AddComponent<Image>();
            dotImg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            dotImg.color = AlfaVanillaUiTheme.AccentEmerald;
            dotImg.raycastTarget = false;

            _worldHudTitleText = AlfaVanillaUiTheme.CreateTmpText(
                titleCap,
                "TitleText",
                string.Empty,
                22f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Left,
                FontStyles.Bold,
                raycastTarget: false);
            _worldHudTitleText.rectTransform.offsetMin = new Vector2(46f, 0f);
            _worldHudTitleText.rectTransform.offsetMax = new Vector2(-20f, 0f);

            // 5. Top-Right Telemetry Pill + Rotating Cyclops Camera Compass Ring
            RectTransform metaCap = MakeGlassCapsule(
                "TopTelemetryCapsule",
                new Vector2(1f, 1f),
                new Vector2(1f, 1f),
                new Vector2(-178f, -54f),
                new Vector2(690f, 50f),
                AlfaVanillaUiTheme.PanelGlassFill,
                AlfaVanillaUiTheme.RimCyan);

            _worldHudMetaText = AlfaVanillaUiTheme.CreateTmpText(
                metaCap,
                "MetaText",
                string.Empty,
                19f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _worldHudMetaText.rectTransform.offsetMin = new Vector2(18f, 0f);
            _worldHudMetaText.rectTransform.offsetMax = new Vector2(-18f, 0f);

            // Compass Housing (top-right corner beside telemetry capsule)
            GameObject compRoot = new GameObject("CompassHousing");
            compRoot.transform.SetParent(_worldHudRoot.transform, false);
            RectTransform compRt = compRoot.AddComponent<RectTransform>();
            compRt.anchorMin = new Vector2(1f, 1f);
            compRt.anchorMax = new Vector2(1f, 1f);
            compRt.pivot = new Vector2(1f, 1f);
            compRt.anchoredPosition = new Vector2(-84f, -40f);
            compRt.sizeDelta = new Vector2(78f, 78f);

            Image compDisc = compRoot.AddComponent<Image>();
            compDisc.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            compDisc.color = AlfaVanillaUiTheme.PanelGlassFill;
            compDisc.raycastTarget = false;

            GameObject compRingGo = new GameObject("CompassRing");
            compRingGo.transform.SetParent(compRt, false);
            RectTransform crrt = compRingGo.AddComponent<RectTransform>();
            crrt.anchorMin = Vector2.zero;
            crrt.anchorMax = Vector2.one;
            crrt.offsetMin = Vector2.zero;
            crrt.offsetMax = Vector2.zero;
            _worldHudCompassRingImg = compRingGo.AddComponent<Image>();
            _worldHudCompassRingImg.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _worldHudCompassRingImg.color = AlfaVanillaUiTheme.RimCyan;
            _worldHudCompassRingImg.preserveAspect = true;
            _worldHudCompassRingImg.raycastTarget = false;

            GameObject arrowPivot = new GameObject("CompassArrow");
            arrowPivot.transform.SetParent(compRt, false);
            _worldHudCompassArrowRt = arrowPivot.AddComponent<RectTransform>();
            _worldHudCompassArrowRt.anchorMin = new Vector2(0.5f, 0.5f);
            _worldHudCompassArrowRt.anchorMax = new Vector2(0.5f, 0.5f);
            _worldHudCompassArrowRt.pivot = new Vector2(0.5f, 0.5f);
            _worldHudCompassArrowRt.anchoredPosition = Vector2.zero;
            _worldHudCompassArrowRt.sizeDelta = new Vector2(46f, 46f);
            _worldHudCompassArrowImg = arrowPivot.AddComponent<Image>();
            _worldHudCompassArrowImg.sprite = BuildFallbackCompassPointerSprite();
            _worldHudCompassArrowImg.color = AlfaVanillaUiTheme.AccentEmerald;
            _worldHudCompassArrowImg.preserveAspect = true;
            _worldHudCompassArrowImg.raycastTarget = false;

            // 6. Bottom Legend Pill
            RectTransform footerCap = MakeGlassCapsule(
                "BottomLegendCapsule",
                new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f),
                new Vector2(0f, 48f),
                new Vector2(960f, 42f),
                AlfaVanillaUiTheme.PanelDeepBg,
                AlfaVanillaUiTheme.RimDim);

            _worldHudFooterText = AlfaVanillaUiTheme.CreateTmpText(
                footerCap,
                "FooterText",
                string.Empty,
                17f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _worldHudFooterText.rectTransform.offsetMin = new Vector2(22f, 0f);
            _worldHudFooterText.rectTransform.offsetMax = new Vector2(-22f, 0f);

            TryHarvestCyclopsCameraSprites();
            _worldHudRoot.SetActive(false);
        }

        private static Sprite _fallbackPointerSprite;
        private static Sprite BuildFallbackCompassPointerSprite()
        {
            if (_fallbackPointerSprite != null) return _fallbackPointerSprite;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Alfa_ExtCamCompassPointer_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2f - 1f;
                    // Sleek upward-pointing chevron/arrow for submarine heading relative indicator
                    float halfWidthAtY = Mathf.Lerp(0.42f, 0.02f, Mathf.InverseLerp(-0.55f, 0.72f, ny));
                    bool inTriangle = ny >= -0.55f && ny <= 0.72f && Mathf.Abs(nx) <= halfWidthAtY;
                    bool inNotch = ny < -0.22f && Mathf.Abs(nx) < Mathf.Lerp(0.24f, 0.0f, Mathf.InverseLerp(-0.55f, -0.22f, ny));
                    float edgeDist = halfWidthAtY - Mathf.Abs(nx);
                    float alpha = (inTriangle && !inNotch) ? Mathf.Clamp01(edgeDist * 16f) : 0f;
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            _fallbackPointerSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            _fallbackPointerSprite.name = "Alfa_ExtCamCompassPointer";
            _fallbackPointerSprite.hideFlags = HideFlags.HideAndDontSave;
            return _fallbackPointerSprite;
        }
    }
}
