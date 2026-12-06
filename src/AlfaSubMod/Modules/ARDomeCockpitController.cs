using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    public enum PilotChairDeckMode
    {
        LowerDeck = 0,
        UpperDeck = 1,
        SphereCenter = 2
    }

    public enum SonarContactCategory
    {
        Terrain,
        PassiveCreature,
        HostileLeviathan,
        ResourceNode,
        WreckOrPrecursor
    }

    public struct AesaSonarContact
    {
        public Vector3 WorldPosition;
        public float DistanceMeters;
        public SonarContactCategory Category;
        public Color HighlightColor;
        public string Label;
    }

    /// <summary>
    /// Interactive hand target mounted on the Dual-Deck Elevating Pilot Chair pod
    /// (plus deck-specific call/board anchors) so the player can board smoothly from
    /// EITHER the Upper Bridge Gangway or Lower AR Dome Deck with zero teleportation.
    /// </summary>
    public class AlfaPilotChairHandTarget : HandTarget, IHandTarget
    {
        public ARDomeCockpitController Cockpit;
        public bool IsRecallOnlyButton;
        public PilotChairDeckMode PreferredDeck = PilotChairDeckMode.SphereCenter;

        public void OnHandHover(GUIHand hand)
        {
            if (Cockpit == null) return;
            if (Cockpit.IsPlayerSeated || Cockpit.IsExitingPilotSeat || !Cockpit.CanTogglePilotSeatNow) return;
            try
            {
                if (IsRecallOnlyButton)
                {
                    HandReticle.main.SetText(
                        HandReticle.TextType.Hand,
                        AlfaLoc.Pick("Call / Board Pilot Chair (Upper Bridge)", "召唤 / 登上驾驶座椅（上层舰桥）", "Вызвать кресло пилота / сесть (верхний мостик)"),
                        false,
                        GameInput.Button.LeftHand);
                }
                else
                {
                    HandReticle.main.SetText(
                        HandReticle.TextType.Hand,
                        AlfaLoc.Pick("Pilot Project 705 Alfa-Class", "驾驶 705工程“阿尔法级”核潜艇", "Управлять подлодкой «Альфа» проекта 705"),
                        false,
                        GameInput.Button.LeftHand);
                }
                HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false, GameInput.Button.None);
                HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
            }
            catch { }
        }

        public void OnHandClick(GUIHand hand)
        {
            if (Cockpit == null) return;
            if (Cockpit.IsPlayerSeated)
            {
                Cockpit.RequestExitPilotSeat(PilotChairDeckMode.LowerDeck);
                return;
            }

            if (IsRecallOnlyButton && Plugin.IsAutomatedTestRunning)
            {
                Cockpit.ReleaseTestChairLock();
                Cockpit.MoveChairToDeck(PilotChairDeckMode.UpperDeck, immediate: false);
                return;
            }

            if (PreferredDeck == PilotChairDeckMode.UpperDeck || PreferredDeck == PilotChairDeckMode.LowerDeck)
            {
                Cockpit.RequestEnterPilotSeatFromDeck(PreferredDeck);
            }
            else
            {
                Cockpit.RequestEnterPilotSeat();
            }
        }
    }

    /// <summary>
    /// Controls the signature Project 705 Alfa-Class Double-Height Bridge (USER-FEAT-AR2X):
    ///   1. 2x Wide-Angle Spherical Hemispherical AR Panoramic Screen (AR_Dome_Screen):
    ///      - Remaps AR_Dome_Screen mesh UVs to seamless azimuthal-equidistant disk coordinates.
    ///      - Captures all 6 cubemap faces (360° surround) and projects with alpha_world = 2.0 * alpha_dome
    ///        (doubling BOTH horizontal & vertical viewing angles so the forward ±90° dome displays full ±180° surround!).
    ///   2. Distance-Based Full-Color Vision -> Smooth Gradient -> Monochrome AESA Sonar:
    ///      - Within normal visual range (d <= 45m): 100% vivid Full-Color live 4546B ocean imagery.
    ///      - Transition band (45m -> 85m): smooth Hermite gradient from color into monochrome sonar.
    ///      - Beyond visual range (85m -> 320m): crisp Monochrome Alterra Cyan-Blue AESA Sonar with
    ///        surface-normal ridge highlights, 25m bathymetry range contour rings, and deep dark-ocean backdrop.
    ///   3. Ultra-Long-Range Full-Color AESA Sonar Pulse Overlay + Dual-Deck Elevating Pilot Chair.
    /// </summary>
    public class ARDomeCockpitController : MonoBehaviour
    {
        // Precomputed 2x spherical projection LUT entry with exact bilinear coordinates (zero runtime allocations)
        private struct DomeLutEntry
        {
            public byte FaceIndex;       // 0..5, or 255 if outside circular disk
            public int ColorIdx00;       // 2x2 bilinear pixel indices in FaceColorSize x FaceColorSize
            public int ColorIdx10;
            public int ColorIdx01;
            public int ColorIdx11;
            public float ColorFracU;
            public float ColorFracV;
            public int DepthIdx00;       // 2x2 bilinear pixel indices in FaceDepthSize x FaceDepthSize
            public int DepthIdx10;
            public int DepthIdx01;
            public int DepthIdx11;
            public float DepthFracU;
            public float DepthFracV;
            public int RayGridIdx00;     // 2x2 bilinear raycast bathymetry indices
            public int RayGridIdx10;
            public int RayGridIdx01;
            public int RayGridIdx11;
            public float RayFracU;
            public float RayFracV;
            public float RNorm;          // 0 at bow apex, 0.5 at 90° world horizon, 1.0 at 180° stern rim
            public float DirY;           // world vertical direction for ocean/zenith depth cue
            public byte IsHorizonTick;   // razor-thin 2x 90° compass horizon indicator
        }

        private const int FaceCount = 6;
        private const int FaceColorSize = 512;
        private const int FaceDepthSize = 128;
        private const int RayGridSize = 36;
        private const int CompositeSize = 1408;

        [Header("1.5x Spherical AR Projection & Color-to-Sonar Settings (USER-FIX-13 / USER-FIX-07 / USER-FIX-18 / GI2-31a)")]
        public float FovMultiplier = 1.5f;
        public float FullColorRangeMeters = 58.0f;
        public float MonochromeSonarStartMeters = 115.0f;
        public float MaxSonarRangeMeters = 200.0f;
        public float SwimmerVisibilityMeters = 95.0f; // USER-FIX-69: Finite human swimmer underwater fog visibility range!
        public bool IsNaturalSwimmerFogMode => true;
        public float PilotingFaceInterval = 0.085f;   // Staggered 1 face + 8-slice composite keeps >= 120 FPS!
        public float IdleFaceInterval = 0.28f;

        [Header("Elevating Pilot Chair Settings (USER-FIX-22 / USER-FIX-25: Clamped >= 0.30m above Lower Airlock Hatch)")]
        public float LowerDeckLocalY = -1.60f;
        public float UpperDeckLocalY = 0.05f;
        public float SphereCenterLocalY = -0.55f;
        public float ChairMoveSpeed = 3.2f;
        public float LowerAirlockHatchTopLocalY = -2.22f;
        public float MinClearanceAboveHatchMeters = 0.32f;
        public float PilotChairClearanceAboveHatchMeters { get; private set; } = 0.32f;

        [Header("AESA Sonar Pulse Settings (NEXT-46: Authentic Cyclops Terrain Sonar)")]
        public float AesaSonarRange = 200f;
        public float SonarPulseDuration = 5.0f;
        public float SonarEnergyCost = 25f;

        // Runtime State & Telemetry (verified by InGameTestHarness & QA)
        public PilotChairDeckMode CurrentChairMode { get; private set; } = PilotChairDeckMode.SphereCenter;
        public bool IsPlayerSeated { get; private set; }
        public bool IsAutoRepairActive { get; private set; }
        public bool IsARDomeActive { get; private set; }
        public bool Is2xSphericalProjectionActive { get; private set; }
        public bool HasValidDepthSonarData { get; private set; }
        internal int PanoramaRevision { get; private set; }
        internal bool LastPanoramaUsedSonar { get; private set; }
        private bool _captureDepthFound, _lastFaceSonar;
        public float LastFullColorPixelRatio { get; private set; }
        public float LastGradientPixelRatio { get; private set; }
        public float LastMonochromeSonarPixelRatio { get; private set; }
        public float LastMinDistanceMeters { get; private set; } = 200f;
        public float LastMedianDistanceMeters { get; private set; } = 200f;
        public float LastMaxDistanceMeters { get; private set; } = 200f;
        public bool IsSonarPulseActive => _sonarPulseTimer > 0f;
        public float SonarPulseProgress => _sonarPulseTimer > 0f ? 1f - (_sonarPulseTimer / SonarPulseDuration) : 0f;
        public int LastSonarContactCount => _sonarContacts.Count;

        public RenderTexture ARRenderTexture { get; private set; }
        public Texture2D ARCompositeTexture => _arCompositeTexture;
        public Camera ARPanoramicCamera { get; private set; }
        public Camera OceanPortalCamera { get; private set; }
        public MeshRenderer ARDomeMeshRenderer { get; private set; }
        public Transform PilotChairPivot { get; private set; }
        public Transform PilotChairSwivelPivot { get; private set; }

        public float ChairNormalizedHeight
        {
            get
            {
                if (PilotChairPivot == null) return 0.5f;
                return Mathf.InverseLerp(LowerDeckLocalY, UpperDeckLocalY, PilotChairPivot.localPosition.y);
            }
        }

        // Canonical 6 cubemap face rotations in submarine local space (+Z=Bow, +X=Stbd, +Y=Up)
        private static readonly Quaternion[] FaceLocalRotations = new Quaternion[FaceCount]
        {
            Quaternion.LookRotation(Vector3.forward, Vector3.up),    // 0: +Z Bow
            Quaternion.LookRotation(Vector3.right, Vector3.up),      // 1: +X Starboard
            Quaternion.LookRotation(Vector3.left, Vector3.up),       // 2: -X Port
            Quaternion.LookRotation(Vector3.up, Vector3.back),       // 3: +Y Zenith
            Quaternion.LookRotation(Vector3.down, Vector3.forward),  // 4: -Y Nadir
            Quaternion.LookRotation(Vector3.back, Vector3.up)        // 5: -Z Stern
        };

        private AlfaSubController _sub;
        private AlfaSubRig _rig;
        private Material _arDomeRuntimeMaterial;
        private Vector3 _chairBaseLocalPos;
        private bool _chairBaseCaptured;
        private float _targetChairY;
        private bool _silentRunningTint;
        private bool _chairModeLockedByTest;
        private BoxCollider _pilotChairSolidCollider;
        private BoxCollider _pilotChairUseableCollider;
        private BoxCollider _upperBoardUseableCollider;
        private BoxCollider _lowerBoardUseableCollider;
        private BoxCollider _gangwaySafetyGateCollider;
        private MeshFilter _chairOrigMeshFilter;
        private Mesh _chairOrigSharedMesh;
        private Mesh _chairFixedYokeRuntimeMesh;
        private Mesh _chairSwivelSeatRuntimeMesh;
        private Vector3 _chairSwivelPivotLocalOffset = new Vector3(0f, 0f, 0.04f);
        private float _currentChairSwivelDeg;
        private float _chairSwivelAnimStartDeg;
        private float _chairSwivelAnimTargetDeg;
        private float _chairSwivelAnimElapsed;
        private float _chairSwivelAnimDuration = 0.42f;
        private bool _chairSwivelAnimActive;
        private bool _chairReturnParkPending;
        private float _chairReturnParkAfterTime = -10f;
        private bool _toolsSuppressedByPilot;
        private bool _pilotViewAnglesNormalized;
        private float _autoRepairTickTimer;
        private UpgradeConsoleSystem _upgradeSys;
        private float _seatToggleCooldownUntil = -10f;
        private bool _seatEnterInProgress;
        private Coroutine _seatEnterCoroutine;
        private bool _seatExitInProgress;
        private Coroutine _seatExitCoroutine;
        private bool _chairAnimActive;
        private float _chairAnimStartY;
        private float _chairAnimTargetY;
        private float _chairAnimElapsed;
        private float _chairAnimDuration = 1.30f;
        private float _suppressToolInteractUntil = -10f;
        private bool _seatedDirectOceanActive;
        private readonly Dictionary<Renderer, bool> _seatedHiddenBowRenderers = new Dictionary<Renderer, bool>(64);
        private readonly List<Renderer> _tempHiddenPlayerRenderers = new List<Renderer>(32);
        private readonly List<Renderer> _scratchRendererQuery = new List<Renderer>(64);
        private readonly List<MonoBehaviour> _scratchPortalBehaviours = new List<MonoBehaviour>(16);
        private readonly Collider[] _sonarOverlapBuffer = new Collider[256];
        private readonly HashSet<Transform> _sonarVisitedEntities = new HashSet<Transform>();
        public bool CanTogglePilotSeatNow => !_seatEnterInProgress && !_seatExitInProgress && Time.unscaledTime >= _seatToggleCooldownUntil;
        public bool IsExitingPilotSeat => _seatExitInProgress;
        public bool IsSeatTransitionActive => _seatEnterInProgress || _seatExitInProgress;
        public bool SuppressToolInteraction => IsPlayerSeated || _seatEnterInProgress || _seatExitInProgress || Time.unscaledTime < _suppressToolInteractUntil;
        private readonly float[] _raySmoothScratch = new float[RayGridSize * RayGridSize];

        // [B2-04] Semi-Active Acoustic Torpedo Lock-On Telemetry (read by RevolverTorpedoSystem)
        public const float TorpedoLockMaxRangeMeters = 150f;
        public const float TorpedoLockHoldSeconds = 0.9f;
        public Transform CurrentLockedTarget { get; private set; }
        public bool HasTorpedoLock => CurrentLockedTarget != null;
        public float CurrentLockProgress01 { get; private set; }

        // Live Full-Resolution GPU Ocean Portal Pipeline (USER-FIX-91) + [B2-01 / B1-06] Contour & Rim Vignette
        private RenderTexture _oceanPortalRT;
        private RenderTexture _reversePipRT;
        private Mesh _domeMesh;
        private Vector3[] _baseDomeVerts;
        private Vector2[] _azimuthalDomeUVs;
        private Vector2[] _viewportDomeUVs;
        private Matrix4x4 _lastPortalLocalToEye;
        private Vector3 _lastPortalLens;
        private bool _portalPerspectiveUvsValid;
        private readonly Plane[] _portalViewPlanes = new Plane[6];
        private AlfaCabinVisibility _portalBulkheads;
        private bool CanSeeDome(bool walking)
        {
            Camera camera = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (!camera || !ARDomeMeshRenderer || !ARDomeMeshRenderer.enabled) return false;
            // The monoscopic bounds test cannot conservatively represent both VR eyes.
            if (camera.stereoEnabled) return true;
            GeometryUtility.CalculateFrustumPlanes(camera, _portalViewPlanes);
            if (!GeometryUtility.TestPlanesAABB(_portalViewPlanes, ARDomeMeshRenderer.bounds)) return false;
            if (walking)
            {
                if (!_portalBulkheads) _portalBulkheads = GetComponent<AlfaCabinVisibility>();
                if (_portalBulkheads && _domeMesh && _portalBulkheads.OccludesDome(
                    camera, ARDomeMeshRenderer.transform, _domeMesh.bounds, _portalViewPlanes)) return false;
            }
            return true;
        }

        private Camera _scheduledEye;
        private bool _scheduledPassOpen, _manualPortalCapture, _portalPriorFog, _portalPriorWaterFog;
        private WaterscapeVolume _portalWater;
        private bool _wantPortalContour;
        internal int ScheduledOceanFrames { get; private set; }

        private void StopScheduledPass()
        {
            if (ReferenceEquals(_scheduledEye, null)) return;
            FinishScheduledPass(OceanPortalCamera);
            if (OceanPortalCamera)
            {
                OceanPortalCamera.enabled = false;
                OceanPortalCamera.targetTexture = null;
            }
            Camera.onPreCull -= BeginScheduledPass;
            Camera.onPostRender -= FinishScheduledPass;
            _scheduledEye = null;
        }

        private void BeginScheduledPass(Camera camera)
        {
            // If a scheduled ocean render was interrupted, restore UI layers before
            // the player camera culls the world. Its next frame must not inherit them.
            if (_scheduledPassOpen && camera == _scheduledEye)
            {
                FinishScheduledPass(OceanPortalCamera);
                return;
            }
            if (camera != OceanPortalCamera || !_scheduledEye || _scheduledPassOpen) return;
            _scheduledPassOpen = true;
            try { BeginPortalScene(); }
            catch
            {
                FinishScheduledPass(camera);
                throw;
            }
        }

        private void FinishScheduledPass(Camera camera)
        {
            if (camera != OceanPortalCamera || !_scheduledPassOpen) return;
            EndPortalScene(_scheduledEye);
            _scheduledPassOpen = false;
            ScheduledOceanFrames++;
        }

        private AlfaPortalVisibility _portalVisibility;
        private bool _portalVisibilityChecked;
        private OceanPortalTintEffect _portalTintEffect;
        private Light _portalAbyssContourLight;
        private bool _isShowingLivePortalFeed;
        private bool _lastCompositePowered = true;
        private bool _lastCompositeSilent;
        private bool _hasRenderedARComposite;
        private Coroutine _initialPanorama;
        private float _nextRendererCacheRefreshTime;
        private int _lastCachedConstructableCount = -1;
        private WaterscapeVolume _cachedWaterscapeVol;
        private Canvas[] _cachedSubWorldCanvases;
        private readonly List<Canvas> _captureHiddenCanvases = new List<Canvas>();
        private readonly List<GameObject> _portalUiNodes = new List<GameObject>();
        private readonly List<int> _portalUiLayers = new List<int>();
        private readonly HashSet<GameObject> _portalUiSeen = new HashSet<GameObject>();
        private readonly List<CanvasRenderer> _portalGraphics = new List<CanvasRenderer>();
        private readonly List<Canvas> _portalFallbackCanvases = new List<Canvas>();

        private WaterscapeVolume GetWaterscapeVolume()
        {
            if (_cachedWaterscapeVol == null)
            {
                _cachedWaterscapeVol = FindObjectOfType<WaterscapeVolume>();
            }
            return _cachedWaterscapeVol;
        }

        private sealed class OceanPortalTintEffect : MonoBehaviour
        {
            public Color TintColor = Color.white;
            public float EdgeVignetteAlpha = 0.24f;
            public bool SilentMode;

            private Material _tintMat;
            private Material _vignetteMat;
            private bool _usesInternalColored;

            private void EnsureMaterials()
            {
                if (_tintMat != null) return;

                Shader s = Shader.Find("Hidden/Internal-Colored");
                if (s != null && s.isSupported && !s.name.Contains("Error"))
                {
                    _tintMat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
                    _tintMat.SetInt("_SrcBlend", (int)BlendMode.DstColor);
                    _tintMat.SetInt("_DstBlend", (int)BlendMode.Zero);
                    _tintMat.SetInt("_Cull", (int)CullMode.Off);
                    _tintMat.SetInt("_ZWrite", 0);

                    _vignetteMat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
                    _vignetteMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    _vignetteMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    _vignetteMat.SetInt("_Cull", (int)CullMode.Off);
                    _vignetteMat.SetInt("_ZWrite", 0);
                    _usesInternalColored = true;
                }
                else
                {
                    Shader fallback = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                    if (fallback != null && fallback.isSupported && !fallback.name.Contains("Error"))
                    {
                        _tintMat = new Material(fallback) { hideFlags = HideFlags.HideAndDontSave };
                    }
                    _usesInternalColored = false;
                }
            }

            private void OnRenderImage(RenderTexture src, RenderTexture dst)
            {
                EnsureMaterials();

                bool needsColorTint = Mathf.Abs(TintColor.r - 1f) > 0.005f ||
                                      Mathf.Abs(TintColor.g - 1f) > 0.005f ||
                                      Mathf.Abs(TintColor.b - 1f) > 0.005f;

                if (_usesInternalColored && (_tintMat != null || _vignetteMat != null))
                {
                    Graphics.Blit(src, dst);
                    RenderTexture prev = RenderTexture.active;
                    RenderTexture.active = dst;
                    GL.PushMatrix();
                    GL.LoadOrtho();

                    if (needsColorTint && _tintMat != null)
                    {
                        _tintMat.SetColor("_Color", TintColor);
                        _tintMat.SetPass(0);
                        GL.Begin(GL.QUADS);
                        GL.Color(Color.white);
                        GL.Vertex3(0f, 0f, 0f);
                        GL.Vertex3(1f, 0f, 0f);
                        GL.Vertex3(1f, 1f, 0f);
                        GL.Vertex3(0f, 1f, 0f);
                        GL.End();
                    }

                    // [B1-06] Subtle hemispherical AR dome rim micro-vignette (NEXT-46: fake 2D sonar ring removed!)
                    if (_vignetteMat != null && EdgeVignetteAlpha > 0.005f)
                    {
                        _vignetteMat.SetColor("_Color", Color.white);
                        _vignetteMat.SetPass(0);

                        Color rimOuter = SilentMode
                            ? new Color(0.08f, 0.01f, 0.02f, EdgeVignetteAlpha * 1.15f)
                            : new Color(0.01f, 0.05f, 0.09f, EdgeVignetteAlpha);
                        Color rimInner = new Color(rimOuter.r, rimOuter.g, rimOuter.b, 0f);

                        const int segs = 32;
                        const float rIn = 0.39f;
                        const float rOut = 0.76f;
                        GL.Begin(GL.TRIANGLE_STRIP);
                        for (int i = 0; i <= segs; i++)
                        {
                            float ang = (i / (float)segs) * Mathf.PI * 2f;
                            float cx = Mathf.Cos(ang);
                            float cy = Mathf.Sin(ang);
                            GL.Color(rimInner);
                            GL.Vertex3(0.5f + cx * rIn, 0.5f + cy * rIn, 0f);
                            GL.Color(rimOuter);
                            GL.Vertex3(0.5f + cx * rOut, 0.5f + cy * rOut, 0f);
                        }
                        GL.End();
                    }

                    GL.PopMatrix();
                    RenderTexture.active = prev;
                }
                else if (needsColorTint && _tintMat != null)
                {
                    _tintMat.color = TintColor;
                    Graphics.Blit(src, dst, _tintMat);
                }
                else
                {
                    Graphics.Blit(src, dst);
                }
            }

            private void OnDestroy()
            {
                if (_tintMat != null) Destroy(_tintMat);
                if (_vignetteMat != null) Destroy(_vignetteMat);
            }
        }

        // 2x Spherical Capture & Color-to-Sonar Composite Buffers (preallocated once -> zero GC!)
        private RenderTexture _faceColorRT;
        private RenderTexture _faceDepthRT;
        private Texture2D _faceColorReadTex;
        private Texture2D _faceDepthReadTex;
        private Texture2D _arCompositeTexture;
        private Shader _depthNormalsShader;
        private Color32[][] _faceColorBuffers;
        private float[][] _faceGpuDepthMeters;
        private float[][] _faceGpuNdotV;
        private bool[] _faceGpuDepthValid;
        private float[][] _faceRayDistMeters;
        private float[][] _faceRayNdotV;
        private Vector3[][] _faceRayLocalDirs;
        private readonly RaycastHit[] _rayHitBuffer = new RaycastHit[12];
        private float _lastGpuMinDist = 200f;
        private float _lastRawGpuMinDist = 200f;
        private float _lastRayMinDist = 200f;
        private bool _gpuDepthGammaCorrected;
        private DomeLutEntry[] _domeLut;
        private Color32[] _compositePixels;
        private Renderer[] _cachedSubRenderers;
        private readonly List<Renderer> _captureHidden = new List<Renderer>(1024);
        private bool _pipelineInitialized;

        // AESA Sonar pulse timer & contacts (NEXT-46: uses vanilla Cyclops SonarScreenFX instead of custom cyan sphere!)
        private float _sonarPulseTimer;
        private readonly List<AesaSonarContact> _sonarContacts = new List<AesaSonarContact>();

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            _rig = GetComponent<AlfaSubRig>();
            _upgradeSys = GetComponent<UpgradeConsoleSystem>();
        }

        private void Start()
        {
            BindBridgeReferences();
            RemapARDomeHemisphereUVs();
            SetupARPanoramicPipeline();
            SetupPilotChairInteraction();
            EnsurePilotHelmUgui();
            if (_pipelineInitialized && ARPanoramicCamera) _initialPanorama = StartCoroutine(CaptureInitialPanorama());
        }

        private void ReleasePortalVisibility()
        {
            _portalVisibility?.Dispose();
            _portalVisibility = null;
            _portalVisibilityChecked = false;
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) StopScheduledPass();
        }

        private void OnDisable()
        {
            StopScheduledPass();
            ReleasePortalVisibility();
        }

        private void OnDestroy()
        {
            ReleasePortalVisibility();
            Canvas.willRenderCanvases -= UpdateBowReference;
            HolsterAndSuppressPlayerTools(false);
            AlfaExternalCameras.SuppressMainCameraScreenMotionBlur(false);
            try { Shader.SetGlobalFloat("_SonarPingDistance", 0f); } catch { }

            if (_pilotHudCanvasGo != null)
            {
                Destroy(_pilotHudCanvasGo);
                _pilotHudCanvasGo = null;
            }
            if (_seatEnterCoroutine != null)
            {
                StopCoroutine(_seatEnterCoroutine);
                _seatEnterCoroutine = null;
            }
            _seatEnterInProgress = false;
            if (_seatExitCoroutine != null)
            {
                StopCoroutine(_seatExitCoroutine);
                _seatExitCoroutine = null;
            }
            _seatExitInProgress = false;

            if (IsPlayerSeated)
            {
                IsPlayerSeated = false;
                EnableSeatedDirectOceanView(false);
                ReleasePlayerPilotLock(Player.main);
            }
            if (ARPanoramicCamera != null) ARPanoramicCamera.targetTexture = null;
            if (OceanPortalCamera != null) OceanPortalCamera.targetTexture = null;
            if (ARRenderTexture == _faceColorRT || ARRenderTexture == _oceanPortalRT)
            {
                ARRenderTexture = null;
            }
            ReleaseRT(ref _faceColorRT);
            ReleaseRT(ref _faceDepthRT);
            ReleaseRT(ref _oceanPortalRT);
            ReleaseRT(ref _reversePipRT);
            if (ARRenderTexture != null)
            {
                ARRenderTexture.Release();
                Destroy(ARRenderTexture);
                ARRenderTexture = null;
            }

            if (_arDomeRuntimeMaterial != null)
            {
                Destroy(_arDomeRuntimeMaterial);
                _arDomeRuntimeMaterial = null;
            }
            if (_domeMesh != null)
            {
                Destroy(_domeMesh);
                _domeMesh = null;
            }
            if (_chairOrigMeshFilter != null && _chairOrigSharedMesh != null)
            {
                _chairOrigMeshFilter.sharedMesh = _chairOrigSharedMesh;
            }
            if (_chairFixedYokeRuntimeMesh != null)
            {
                Destroy(_chairFixedYokeRuntimeMesh);
                _chairFixedYokeRuntimeMesh = null;
            }
            if (_chairSwivelSeatRuntimeMesh != null)
            {
                Destroy(_chairSwivelSeatRuntimeMesh);
                _chairSwivelSeatRuntimeMesh = null;
            }

            if (_faceColorReadTex != null) Destroy(_faceColorReadTex);
            if (_faceDepthReadTex != null) Destroy(_faceDepthReadTex);
            if (_arCompositeTexture != null) Destroy(_arCompositeTexture);
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                Destroy(rt);
                rt = null;
            }
        }

        public void BindBridgeReferences()
        {
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();

            if (ARDomeMeshRenderer == null)
            {
                if (_rig != null && _rig.ARDomeRenderer != null)
                    ARDomeMeshRenderer = _rig.ARDomeRenderer;
                else
                {
                    Transform t = FindDeepChild(transform, "AR_Dome_Screen");
                    if (t != null) ARDomeMeshRenderer = t.GetComponent<MeshRenderer>();
                }
            }

            if (PilotChairPivot == null)
            {
                if (_rig != null && _rig.PilotChairPivot != null)
                    PilotChairPivot = _rig.PilotChairPivot;
                else
                    PilotChairPivot = FindDeepChild(transform, "Pivot_Pilot_Chair_Elevating");
            }

            if (PilotChairPivot != null && !_chairBaseCaptured)
            {
                _chairBaseLocalPos = PilotChairPivot.localPosition;
                UpperDeckLocalY = Mathf.Clamp(_chairBaseLocalPos.y, -0.15f, 0.30f);

                // USER-FIX-25: Dynamically measure lowest chair geometry below pivot so LowerDeckLocalY
                // ALWAYS maintains >= +0.32m clearance above the lower orange airlock hatch (0.0mm clipping!)
                float bottomBelowPivot = MeasureChairBottomBelowPivot(PilotChairPivot);
                float minSafeLowerPivotY = LowerAirlockHatchTopLocalY + MinClearanceAboveHatchMeters + bottomBelowPivot;
                LowerDeckLocalY = Mathf.Clamp(Mathf.Max(_chairBaseLocalPos.y - 1.62f, minSafeLowerPivotY), minSafeLowerPivotY, UpperDeckLocalY - 0.55f);
                SphereCenterLocalY = Mathf.Clamp(_chairBaseLocalPos.y - 0.65f, LowerDeckLocalY + 0.25f, UpperDeckLocalY - 0.20f);
                PilotChairClearanceAboveHatchMeters = (LowerDeckLocalY - bottomBelowPivot) - LowerAirlockHatchTopLocalY;

                // [NEXT-37] Park chair in AR Dome SphereCenter by default so Upper Deck boarding rises + swivels 180°
                // and Lower Deck boarding descends smoothly to meet the player!
                CurrentChairMode = PilotChairDeckMode.SphereCenter;
                _targetChairY = SphereCenterLocalY;
                PilotChairPivot.localPosition = new Vector3(_chairBaseLocalPos.x, SphereCenterLocalY, _chairBaseLocalPos.z);
                _chairBaseCaptured = true;
                Debug.Log($"[AlfaChair] USER-FIX-25 travel clamped: UpperY={UpperDeckLocalY:F2}m, CenterY={SphereCenterLocalY:F2}m, LowerY={LowerDeckLocalY:F2}m, BottomOffset={bottomBelowPivot:F2}m, HatchClearance={PilotChairClearanceAboveHatchMeters:F2}m");
            }

            if (PilotChairPivot != null && PilotChairSwivelPivot == null)
            {
                EnsurePilotChairSwivelSplit();
            }

            ApplyNoMotionVectorsToBridgeDisplays();
        }

        /// <summary>
        /// [NEXT-45] Forces ForceNoMotion on the AR Dome and interior screen/display renderers so TAA / Motion Blur
        /// never smears display feeds during rapid yaw/pitch maneuvers.
        /// </summary>
        private void ApplyNoMotionVectorsToBridgeDisplays()
        {
            if (ARDomeMeshRenderer != null)
            {
                ARDomeMeshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            }
            Renderer[] allRends = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < allRends.Length; i++)
            {
                Renderer r = allRends[i];
                if (r == null) continue;
                string nm = r.gameObject.name;
                if (nm.IndexOf("Screen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nm.IndexOf("Display", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nm.IndexOf("Monitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nm.IndexOf("AR_Dome", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                }
            }
        }

        /// <summary>
        /// [NEXT-37] Splits Cinema_C02_Pilot_Pod_Chair by connected vertex shells at |X| = 0.50m in PilotChairPivot space:
        /// - Central seat shells (max |X| <= 0.50m) move onto PilotChairSwivelPivot so the chair swivels 0° <-> 180° smoothly.
        /// - Lateral yoke & roller-shoe carriage shells (max |X| > 0.50m) stay on PilotChairPivot gripping both guide rails!
        /// Reuses original sharedMaterials (0.00 Mat/s, zero material clones).
        /// </summary>
        private void EnsurePilotChairSwivelSplit()
        {
            if (PilotChairPivot == null || PilotChairSwivelPivot != null) return;

            Transform existingSwivel = PilotChairPivot.Find("PilotChairSwivelPivot");
            if (existingSwivel != null)
            {
                PilotChairSwivelPivot = existingSwivel;
                _chairSwivelPivotLocalOffset = PilotChairSwivelPivot.localPosition;
                return;
            }

            MeshFilter targetMf = null;
            MeshRenderer targetMr = null;
            MeshFilter[] mfs = PilotChairPivot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < mfs.Length; i++)
            {
                MeshFilter cand = mfs[i];
                if (cand == null || cand.sharedMesh == null) continue;
                if (cand.gameObject.name.IndexOf("Pilot_Pod_Chair", StringComparison.OrdinalIgnoreCase) >= 0 || targetMf == null)
                {
                    targetMf = cand;
                    targetMr = cand.GetComponent<MeshRenderer>();
                    if (cand.gameObject.name.IndexOf("Pilot_Pod_Chair", StringComparison.OrdinalIgnoreCase) >= 0)
                        break;
                }
            }

            GameObject swivelGo = new GameObject("PilotChairSwivelPivot");
            swivelGo.transform.SetParent(PilotChairPivot, false);
            PilotChairSwivelPivot = swivelGo.transform;

            if (targetMf == null || targetMr == null || targetMf.sharedMesh == null || !targetMf.sharedMesh.isReadable)
            {
                _chairSwivelPivotLocalOffset = new Vector3(0f, 0f, 0.04f);
                PilotChairSwivelPivot.localPosition = _chairSwivelPivotLocalOffset;
                PilotChairSwivelPivot.localRotation = Quaternion.identity;
                return;
            }

            Mesh src = targetMf.sharedMesh;
            Vector3[] verts = src.vertices;
            int vCount = verts != null ? verts.Length : 0;
            if (vCount < 12)
            {
                _chairSwivelPivotLocalOffset = new Vector3(0f, 0f, 0.04f);
                PilotChairSwivelPivot.localPosition = _chairSwivelPivotLocalOffset;
                PilotChairSwivelPivot.localRotation = Quaternion.identity;
                return;
            }

            Transform meshTf = targetMf.transform;
            Vector3[] pivotSpaceVerts = new Vector3[vCount];
            for (int i = 0; i < vCount; i++)
            {
                pivotSpaceVerts[i] = PilotChairPivot.InverseTransformPoint(meshTf.TransformPoint(verts[i]));
            }

            // Union-Find over welded 3D positions + triangle connectivity
            int[] ufParent = new int[vCount];
            for (int i = 0; i < vCount; i++) ufParent[i] = i;

            int FindRoot(int x)
            {
                while (ufParent[x] != x)
                {
                    ufParent[x] = ufParent[ufParent[x]];
                    x = ufParent[x];
                }
                return x;
            }

            void UnionNodes(int a, int b)
            {
                int ra = FindRoot(a);
                int rb = FindRoot(b);
                if (ra != rb) ufParent[rb] = ra;
            }

            Dictionary<long, int> spatialWeld = new Dictionary<long, int>(vCount);
            for (int i = 0; i < vCount; i++)
            {
                Vector3 pv = pivotSpaceVerts[i];
                long qx = (long)Mathf.RoundToInt(pv.x * 2000f) & 0x1FFFFFL;
                long qy = (long)Mathf.RoundToInt(pv.y * 2000f) & 0x1FFFFFL;
                long qz = (long)Mathf.RoundToInt(pv.z * 2000f) & 0x1FFFFFL;
                long key = (qx << 42) | (qy << 21) | qz;
                if (spatialWeld.TryGetValue(key, out int prevIdx))
                    UnionNodes(prevIdx, i);
                else
                    spatialWeld[key] = i;
            }

            int subMeshCount = Mathf.Max(1, src.subMeshCount);
            int[][] origTrisPerSub = new int[subMeshCount][];
            for (int s = 0; s < subMeshCount; s++)
            {
                int[] tris = src.GetTriangles(s);
                origTrisPerSub[s] = tris;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    UnionNodes(tris[t], tris[t + 1]);
                    UnionNodes(tris[t + 1], tris[t + 2]);
                }
            }

            float[] shellMaxAbsX = new float[vCount];
            for (int i = 0; i < vCount; i++)
            {
                int r = FindRoot(i);
                float ax = Mathf.Abs(pivotSpaceVerts[i].x);
                if (ax > shellMaxAbsX[r]) shellMaxAbsX[r] = ax;
            }

            const float seatSplitAbsX = 0.50f;
            float seatMinZ = float.MaxValue;
            float seatMaxZ = float.MinValue;
            int seatVertHits = 0;
            for (int i = 0; i < vCount; i++)
            {
                if (shellMaxAbsX[FindRoot(i)] <= seatSplitAbsX)
                {
                    float pz = pivotSpaceVerts[i].z;
                    if (pz < seatMinZ) seatMinZ = pz;
                    if (pz > seatMaxZ) seatMaxZ = pz;
                    seatVertHits++;
                }
            }

            if (seatVertHits < 12 || seatVertHits >= vCount)
            {
                _chairSwivelPivotLocalOffset = new Vector3(0f, 0f, 0.04f);
                PilotChairSwivelPivot.localPosition = _chairSwivelPivotLocalOffset;
                PilotChairSwivelPivot.localRotation = Quaternion.identity;
                return;
            }

            float seatCenterZ = Mathf.Clamp((seatMinZ + seatMaxZ) * 0.5f, -0.30f, 0.35f);
            _chairSwivelPivotLocalOffset = new Vector3(0f, 0f, seatCenterZ);
            PilotChairSwivelPivot.localPosition = _chairSwivelPivotLocalOffset;
            PilotChairSwivelPivot.localRotation = Quaternion.identity;

            List<int>[] yokeTris = new List<int>[subMeshCount];
            List<int>[] seatTris = new List<int>[subMeshCount];
            int totalYokeTris = 0;
            int totalSeatTris = 0;

            for (int s = 0; s < subMeshCount; s++)
            {
                int[] tris = origTrisPerSub[s];
                yokeTris[s] = new List<int>(tris.Length);
                seatTris[s] = new List<int>(tris.Length);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int i0 = tris[t];
                    int i1 = tris[t + 1];
                    int i2 = tris[t + 2];
                    if (shellMaxAbsX[FindRoot(i0)] <= seatSplitAbsX)
                    {
                        seatTris[s].Add(i0);
                        seatTris[s].Add(i1);
                        seatTris[s].Add(i2);
                        totalSeatTris += 3;
                    }
                    else
                    {
                        yokeTris[s].Add(i0);
                        yokeTris[s].Add(i1);
                        yokeTris[s].Add(i2);
                        totalYokeTris += 3;
                    }
                }
            }

            if (totalSeatTris == 0 || totalYokeTris == 0)
            {
                return;
            }

            Vector3[] srcNormals = src.normals;
            Vector4[] srcTangents = src.tangents;
            Vector2[] srcUv = src.uv;
            Vector2[] srcUv2 = src.uv2;
            Color32[] srcColors = src.colors32;

            // 1. Fixed rail carriage yoke mesh on original MeshFilter
            _chairOrigMeshFilter = targetMf;
            _chairOrigSharedMesh = src;
            _chairFixedYokeRuntimeMesh = new Mesh { name = src.name + "_RailYokeFixed" };
            if (vCount > 65535) _chairFixedYokeRuntimeMesh.indexFormat = IndexFormat.UInt32;
            _chairFixedYokeRuntimeMesh.vertices = verts;
            if (srcNormals != null && srcNormals.Length == vCount) _chairFixedYokeRuntimeMesh.normals = srcNormals;
            if (srcTangents != null && srcTangents.Length == vCount) _chairFixedYokeRuntimeMesh.tangents = srcTangents;
            if (srcUv != null && srcUv.Length == vCount) _chairFixedYokeRuntimeMesh.uv = srcUv;
            if (srcUv2 != null && srcUv2.Length == vCount) _chairFixedYokeRuntimeMesh.uv2 = srcUv2;
            if (srcColors != null && srcColors.Length == vCount) _chairFixedYokeRuntimeMesh.colors32 = srcColors;
            _chairFixedYokeRuntimeMesh.subMeshCount = subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                _chairFixedYokeRuntimeMesh.SetTriangles(yokeTris[s], s, false);
            }
            _chairFixedYokeRuntimeMesh.RecalculateBounds();
            targetMf.sharedMesh = _chairFixedYokeRuntimeMesh;

            // 2. Swiveling central seat mesh on PilotChairSwivelPivot (transformed into swivel-pivot local space)
            Vector3[] swivelVerts = new Vector3[vCount];
            for (int i = 0; i < vCount; i++)
            {
                swivelVerts[i] = pivotSpaceVerts[i] - _chairSwivelPivotLocalOffset;
            }

            Vector3[] swivelNormals = null;
            if (srcNormals != null && srcNormals.Length == vCount)
            {
                swivelNormals = new Vector3[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    swivelNormals[i] = PilotChairPivot.InverseTransformDirection(meshTf.TransformDirection(srcNormals[i]));
                }
            }

            Vector4[] swivelTangents = null;
            if (srcTangents != null && srcTangents.Length == vCount)
            {
                swivelTangents = new Vector4[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    Vector4 tg = srcTangents[i];
                    Vector3 td = PilotChairPivot.InverseTransformDirection(meshTf.TransformDirection(new Vector3(tg.x, tg.y, tg.z)));
                    swivelTangents[i] = new Vector4(td.x, td.y, td.z, tg.w);
                }
            }

            _chairSwivelSeatRuntimeMesh = new Mesh { name = src.name + "_SwivelSeat" };
            if (vCount > 65535) _chairSwivelSeatRuntimeMesh.indexFormat = IndexFormat.UInt32;
            _chairSwivelSeatRuntimeMesh.vertices = swivelVerts;
            if (swivelNormals != null) _chairSwivelSeatRuntimeMesh.normals = swivelNormals;
            if (swivelTangents != null) _chairSwivelSeatRuntimeMesh.tangents = swivelTangents;
            if (srcUv != null && srcUv.Length == vCount) _chairSwivelSeatRuntimeMesh.uv = srcUv;
            if (srcUv2 != null && srcUv2.Length == vCount) _chairSwivelSeatRuntimeMesh.uv2 = srcUv2;
            if (srcColors != null && srcColors.Length == vCount) _chairSwivelSeatRuntimeMesh.colors32 = srcColors;
            _chairSwivelSeatRuntimeMesh.subMeshCount = subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                _chairSwivelSeatRuntimeMesh.SetTriangles(seatTris[s], s, false);
            }
            _chairSwivelSeatRuntimeMesh.RecalculateBounds();

            GameObject seatMeshGo = new GameObject("PilotChair_SwivelSeatMesh");
            seatMeshGo.transform.SetParent(PilotChairSwivelPivot, false);
            seatMeshGo.layer = targetMf.gameObject.layer;
            MeshFilter seatMf = seatMeshGo.AddComponent<MeshFilter>();
            seatMf.sharedMesh = _chairSwivelSeatRuntimeMesh;
            MeshRenderer seatMr = seatMeshGo.AddComponent<MeshRenderer>();
            seatMr.sharedMaterials = targetMr.sharedMaterials;
            seatMr.shadowCastingMode = targetMr.shadowCastingMode;
            seatMr.receiveShadows = targetMr.receiveShadows;
            seatMr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            targetMr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(seatMeshGo, transform);
        }

        private float MeasureChairBottomBelowPivot(Transform chairPivot)
        {
            if (chairPivot == null) return 0.45f;
            float minRelY = 0f;
            bool found = false;
            float pivotSubY = transform.InverseTransformPoint(chairPivot.position).y;

            Renderer[] renderers = chairPivot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;
                Bounds b = r.bounds;
                Vector3 c = b.center;
                Vector3 e = b.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sy = -1; sy <= 1; sy += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 wp = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                            float subY = transform.InverseTransformPoint(wp).y;
                            float relY = subY - pivotSubY;
                            if (!found || relY < minRelY)
                            {
                                minRelY = relY;
                                found = true;
                            }
                        }
                    }
                }
            }

            return found ? Mathf.Clamp(-minRelY, 0.28f, 0.85f) : 0.45f;
        }

        /// <summary>
        /// USER-FEAT-AR2X: Remaps AR_Dome_Screen vertices to exact seamless azimuthal-equidistant disk UVs
        /// relative to the hemisphere center so the 2x spherical projection has zero seams, stretching, or flipping.
        /// </summary>
        private void RemapARDomeHemisphereUVs()
        {
            if (ARDomeMeshRenderer == null) return;
            MeshFilter mf = ARDomeMeshRenderer.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return;

            Mesh src = mf.sharedMesh;
            Mesh mesh = Instantiate(src);
            mesh.name = src.name + "_AR2xUV";

            Vector3[] verts = mesh.vertices;
            if (verts == null || verts.Length == 0) return;

            Transform domeTf = ARDomeMeshRenderer.transform;

            // Convert vertices to submarine local space (+Z = Bow, +X = Starboard, +Y = Up)
            // [NEXT-39] Clamp rear rim to Z_u >= 21.68f so _baseDomeVerts & _domeMesh never protrude aft of the dark titanium collar!
            Vector3[] subLocalVerts = new Vector3[verts.Length];
            bool trimmedRearRim = false;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 wp = domeTf.TransformPoint(verts[i]);
                Vector3 lp = transform.InverseTransformPoint(wp);
                if (lp.z < 21.68f)
                {
                    lp.z = 21.68f;
                    verts[i] = domeTf.InverseTransformPoint(transform.TransformPoint(lp));
                    trimmedRearRim = true;
                }
                subLocalVerts[i] = lp;
                if (lp.x < minX) minX = lp.x;
                if (lp.x > maxX) maxX = lp.x;
                if (lp.y < minY) minY = lp.y;
                if (lp.y > maxY) maxY = lp.y;
                if (lp.z < minZ) minZ = lp.z;
                if (lp.z > maxZ) maxZ = lp.z;
            }
            if (trimmedRearRim)
            {
                mesh.vertices = verts;
                mesh.RecalculateBounds();
            }

            // Rear equatorial sphere center of the forward-bulging AR hemisphere
            Vector3 domeCenter = new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, minZ);
            float maxAlpha = 0.01f;
            float[] alphas = new float[verts.Length];
            float[] phis = new float[verts.Length];

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 d = subLocalVerts[i] - domeCenter;
                float len = d.magnitude;
                if (len < 1e-4f)
                {
                    alphas[i] = 0f;
                    phis[i] = 0f;
                    continue;
                }
                d /= len;
                float alpha = Mathf.Acos(Mathf.Clamp(d.z, -1f, 1f));
                alphas[i] = alpha;
                phis[i] = Mathf.Atan2(d.y, d.x);
                if (alpha > maxAlpha) maxAlpha = alpha;
            }

            // Normalize to exact hemisphere angular extent (~pi/2)
            float normDenom = Mathf.Max(maxAlpha, Mathf.PI * 0.45f);
            Vector2[] uvs = new Vector2[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                float rNorm = Mathf.Clamp01(alphas[i] / normDenom) * 0.992f;
                float u = 0.5f + 0.5f * rNorm * Mathf.Cos(phis[i]);
                float v = 0.5f + 0.5f * rNorm * Mathf.Sin(phis[i]);
                uvs[i] = new Vector2(u, v);
            }

            mesh.uv = uvs;
            mf.sharedMesh = mesh;

            _domeMesh = mesh;
            _baseDomeVerts = verts;
            _portalPerspectiveUvsValid = false;
            _azimuthalDomeUVs = uvs;
            _viewportDomeUVs = new Vector2[verts.Length];
        }

        private void SetupARPanoramicPipeline()
        {
            if (_pipelineInitialized) return;

            _depthNormalsShader = Shader.Find("Hidden/Internal-DepthNormalsTexture");

            // CRITICAL (#237): Color RT must be sRGB for vivid optical color; DepthNormals RT MUST be Linear
            // so Unity's Linear->sRGB gamma curve NEVER warps EncodeFloatRG depth (e.g. 30m -> 109m)!
            _faceColorRT = new RenderTexture(FaceColorSize, FaceColorSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Alfa705_AR_FaceColor_RT",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 8
            };
            _faceColorRT.Create();
            ARRenderTexture = _faceColorRT;

            // IT10-02: MUST use ARGBFloat + RGBAFloat for DepthNormals so DX11 NEVER applies sRGB gamma conversion
            // to Unity's EncodeFloatRG depth bytes (guarantees exact linear meters: 16m = 16.0m, zero fake rings!)
            RenderTextureFormat depthFmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat)
                ? RenderTextureFormat.ARGBFloat
                : (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                    ? RenderTextureFormat.ARGBHalf
                    : RenderTextureFormat.ARGB32);
            _faceDepthRT = new RenderTexture(FaceDepthSize, FaceDepthSize, 16, depthFmt, RenderTextureReadWrite.Linear)
            {
                name = "Alfa705_AR_FaceDepth_RT",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            _faceDepthRT.Create();

            _faceColorReadTex = new Texture2D(FaceColorSize, FaceColorSize, TextureFormat.RGBA32, false, linear: false)
            {
                name = "Alfa705_AR_FaceColor_CPU"
            };
            TextureFormat depthCpuFmt = (depthFmt == RenderTextureFormat.ARGBFloat || depthFmt == RenderTextureFormat.ARGBHalf)
                ? TextureFormat.RGBAFloat
                : TextureFormat.RGBA32;
            _faceDepthReadTex = new Texture2D(FaceDepthSize, FaceDepthSize, depthCpuFmt, false, linear: true)
            {
                name = "Alfa705_AR_FaceDepth_CPU"
            };
            _arCompositeTexture = new Texture2D(CompositeSize, CompositeSize, TextureFormat.RGBA32, false, linear: false)
            {
                name = "Alfa705_AR_2xComposite_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 16
            };

            // Preallocate per-face color, GPU depth, and Physics.Raycast bathymetry buffers
            _faceColorBuffers = new Color32[FaceCount][];
            _faceGpuDepthMeters = new float[FaceCount][];
            _faceGpuNdotV = new float[FaceCount][];
            _faceGpuDepthValid = new bool[FaceCount];
            _faceRayDistMeters = new float[FaceCount][];
            _faceRayNdotV = new float[FaceCount][];
            _faceRayLocalDirs = new Vector3[FaceCount][];

            for (int f = 0; f < FaceCount; f++)
            {
                _faceColorBuffers[f] = new Color32[FaceColorSize * FaceColorSize];
                _faceGpuDepthMeters[f] = new float[FaceDepthSize * FaceDepthSize];
                _faceGpuNdotV[f] = new float[FaceDepthSize * FaceDepthSize];
                _faceRayDistMeters[f] = new float[RayGridSize * RayGridSize];
                _faceRayNdotV[f] = new float[RayGridSize * RayGridSize];
                _faceRayLocalDirs[f] = new Vector3[RayGridSize * RayGridSize];

                Quaternion fRot = FaceLocalRotations[f];
                for (int y = 0; y < RayGridSize; y++)
                {
                    float ny = ((y + 0.5f) / RayGridSize) * 2f - 1f;
                    for (int x = 0; x < RayGridSize; x++)
                    {
                        float nx = ((x + 0.5f) / RayGridSize) * 2f - 1f;
                        Vector3 camDir = new Vector3(nx, ny, 1f).normalized;
                        _faceRayLocalDirs[f][y * RayGridSize + x] = (fRot * camDir).normalized;
                        _faceRayDistMeters[f][y * RayGridSize + x] = MaxSonarRangeMeters;
                        _faceRayNdotV[f][y * RayGridSize + x] = 0.5f;
                    }
                }
            }

            _compositePixels = new Color32[CompositeSize * CompositeSize];
            Build2xSphericalLut();

            // Create panoramic capture camera at submarine optical center (hull renderers hidden during synchronous Render())
            if (ARPanoramicCamera == null)
            {
                GameObject camObj = new GameObject("Alfa_AR_Panoramic_Camera");
                camObj.transform.SetParent(transform, false);
                camObj.transform.localPosition = new Vector3(0f, 0.35f, 22.0f);
                camObj.transform.localRotation = Quaternion.identity;

                ARPanoramicCamera = camObj.AddComponent<Camera>();
                ARPanoramicCamera.enabled = false;
                ARPanoramicCamera.fieldOfView = 90f;
                ARPanoramicCamera.aspect = 1.0f;
                ARPanoramicCamera.nearClipPlane = 0.6f;
                ARPanoramicCamera.farClipPlane = Mathf.Max(SwimmerVisibilityMeters + 25f, 115f);
                AlfaExternalCameras.SyncNativeWaterComponentsToCamera(ARPanoramicCamera);
            }

            ApplyARMaterialToDome();
            StyleARDomeHairlineSeams();

            Is2xSphericalProjectionActive = true;
            _pipelineInitialized = true;
        }

        /// <summary>
        /// Precomputes the exact 2x Azimuthal-Equidistant Spherical LUT (alpha_world = FovMultiplier * alpha_dome)
        /// mapping every pixel of the 384x384 composite disk directly to its cubemap face, color/depth pixel, and ray grid.
        /// </summary>
        private void Build2xSphericalLut()
        {
            _domeLut = new DomeLutEntry[CompositeSize * CompositeSize];
            float halfPi = Mathf.PI * 0.5f;
            float fovMult = Mathf.Clamp(FovMultiplier, 1.0f, 2.0f);

            for (int py = 0; py < CompositeSize; py++)
            {
                float dy = ((py + 0.5f) / CompositeSize) * 2f - 1f;
                for (int px = 0; px < CompositeSize; px++)
                {
                    float dx = ((px + 0.5f) / CompositeSize) * 2f - 1f;
                    float rNorm = Mathf.Sqrt(dx * dx + dy * dy);
                    int idx = py * CompositeSize + px;

                    if (rNorm > 1.015f)
                    {
                        _domeLut[idx].FaceIndex = 255;
                        continue;
                    }

                    float clampedR = Mathf.Clamp01(rNorm);
                    // 2x wide-angle spherical mapping: alpha_world = 2 * alpha_dome (0° -> 180° full 360° surround!)
                    float alphaWorld = clampedR * halfPi * fovMult;
                    float sinA = Mathf.Sin(alphaWorld);
                    float cosA = Mathf.Cos(alphaWorld);
                    float cosPhi = clampedR > 1e-5f ? dx / rNorm : 1f;
                    float sinPhi = clampedR > 1e-5f ? dy / rNorm : 0f;

                    float wx = sinA * cosPhi;
                    float wy = sinA * sinPhi;
                    float wz = cosA;

                    float ax = Mathf.Abs(wx);
                    float ay = Mathf.Abs(wy);
                    float az = Mathf.Abs(wz);

                    byte face;
                    float fu, fv;
                    if (az >= ax && az >= ay)
                    {
                        if (wz >= 0f)
                        {
                            face = 0; // +Z Bow
                            fu = (wx / az) * 0.5f + 0.5f;
                            fv = (wy / az) * 0.5f + 0.5f;
                        }
                        else
                        {
                            face = 5; // -Z Stern
                            fu = (-wx / az) * 0.5f + 0.5f;
                            fv = (wy / az) * 0.5f + 0.5f;
                        }
                    }
                    else if (ax >= ay)
                    {
                        if (wx >= 0f)
                        {
                            face = 1; // +X Starboard
                            fu = (-wz / ax) * 0.5f + 0.5f;
                            fv = (wy / ax) * 0.5f + 0.5f;
                        }
                        else
                        {
                            face = 2; // -X Port
                            fu = (wz / ax) * 0.5f + 0.5f;
                            fv = (wy / ax) * 0.5f + 0.5f;
                        }
                    }
                    else
                    {
                        if (wy >= 0f)
                        {
                            face = 3; // +Y Zenith
                            fu = (wx / ay) * 0.5f + 0.5f;
                            fv = (-wz / ay) * 0.5f + 0.5f;
                        }
                        else
                        {
                            face = 4; // -Y Nadir
                            fu = (wx / ay) * 0.5f + 0.5f;
                            fv = (wz / ay) * 0.5f + 0.5f;
                        }
                    }

                    fu = Mathf.Clamp01(fu);
                    fv = Mathf.Clamp01(fv);

                    // Bilinear color face coordinates (256x256 -> silky smooth HD, zero blocky pixels!)
                    float cfU = fu * (FaceColorSize - 1);
                    float cfV = fv * (FaceColorSize - 1);
                    int cx0 = Mathf.Clamp((int)cfU, 0, FaceColorSize - 1);
                    int cy0 = Mathf.Clamp((int)cfV, 0, FaceColorSize - 1);
                    int cx1 = Mathf.Min(cx0 + 1, FaceColorSize - 1);
                    int cy1 = Mathf.Min(cy0 + 1, FaceColorSize - 1);

                    // Bilinear GPU depth coordinates (128x128)
                    float dfU = fu * (FaceDepthSize - 1);
                    float dfV = fv * (FaceDepthSize - 1);
                    int dx0 = Mathf.Clamp((int)dfU, 0, FaceDepthSize - 1);
                    int dy0 = Mathf.Clamp((int)dfV, 0, FaceDepthSize - 1);
                    int dx1 = Mathf.Min(dx0 + 1, FaceDepthSize - 1);
                    int dy1 = Mathf.Min(dy0 + 1, FaceDepthSize - 1);

                    // Bilinear raycast grid lookup (14x14)
                    float rgU = fu * (RayGridSize - 1);
                    float rgV = fv * (RayGridSize - 1);
                    int rx0 = Mathf.Clamp((int)rgU, 0, RayGridSize - 1);
                    int ry0 = Mathf.Clamp((int)rgV, 0, RayGridSize - 1);
                    int rx1 = Mathf.Min(rx0 + 1, RayGridSize - 1);
                    int ry1 = Mathf.Min(ry0 + 1, RayGridSize - 1);

                    // USER-FIX-13 / GI2-01: Ultra-delicate 1px 90° world-horizon orientation hairline at rNorm = 1 / fovMult
                    float horizonRNorm = 1.0f / fovMult;
                    byte tick = (Mathf.Abs(clampedR - horizonRNorm) < 0.0014f) ? (byte)1 : (byte)0;

                    _domeLut[idx] = new DomeLutEntry
                    {
                        FaceIndex = face,
                        ColorIdx00 = cy0 * FaceColorSize + cx0,
                        ColorIdx10 = cy0 * FaceColorSize + cx1,
                        ColorIdx01 = cy1 * FaceColorSize + cx0,
                        ColorIdx11 = cy1 * FaceColorSize + cx1,
                        ColorFracU = cfU - cx0,
                        ColorFracV = cfV - cy0,
                        DepthIdx00 = dy0 * FaceDepthSize + dx0,
                        DepthIdx10 = dy0 * FaceDepthSize + dx1,
                        DepthIdx01 = dy1 * FaceDepthSize + dx0,
                        DepthIdx11 = dy1 * FaceDepthSize + dx1,
                        DepthFracU = dfU - dx0,
                        DepthFracV = dfV - dy0,
                        RayGridIdx00 = ry0 * RayGridSize + rx0,
                        RayGridIdx10 = ry0 * RayGridSize + rx1,
                        RayGridIdx01 = ry1 * RayGridSize + rx0,
                        RayGridIdx11 = ry1 * RayGridSize + rx1,
                        RayFracU = rgU - rx0,
                        RayFracV = rgV - ry0,
                        RNorm = clampedR,
                        DirY = wy,
                        IsHorizonTick = tick
                    };
                }
            }
        }

        private void ApplyARMaterialToDome()
        {
            if (ARDomeMeshRenderer == null || _arCompositeTexture == null) return;

            Shader shader = Shader.Find("Unlit/Texture")
                            ?? Shader.Find("Sprites/Default")
                            ?? Shader.Find("UI/Default");

            _arDomeRuntimeMaterial = new Material(shader)
            {
                name = "MAT_AR_Dome_UnlitPortal_Runtime"
            };

            _arDomeRuntimeMaterial.mainTexture = _arCompositeTexture;
            if (_arDomeRuntimeMaterial.HasProperty("_MainTex")) _arDomeRuntimeMaterial.SetTexture("_MainTex", _arCompositeTexture);

            UpdateARDomeShaderTint();
            ARDomeMeshRenderer.sharedMaterial = _arDomeRuntimeMaterial;
            ARDomeMeshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            ARDomeMeshRenderer.receiveShadows = false;
            ARDomeMeshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            IsARDomeActive = true;
        }

        private void StyleARDomeHairlineSeams()
        {
            Transform bezels = FindDeepChild(transform, "AR_Dome_Micro_Bezels");
            if (bezels == null) return;
            Renderer r = bezels.GetComponent<Renderer>();
            if (r == null) return;
            // IA2-073: Hide faint diagonal X-wireframe lattice crossing center pilot vision (15/18/100) for pure panoramic clarity!
            r.enabled = false;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        private void UpdateARDomeShaderTint()
        {
            bool powered = _sub == null || _sub.HasPower;
            Color tint;
            float glow;

            if (!powered)
            {
                tint = new Color(0.03f, 0.06f, 0.10f, 1f);
                glow = 0.05f;
            }
            else
            {
                tint = Color.white;
                glow = 1.0f;
            }

            if (_portalTintEffect != null)
            {
                _portalTintEffect.TintColor = tint;
                _portalTintEffect.EdgeVignetteAlpha = powered ? 0.24f : 0.45f;
                _portalTintEffect.SilentMode = _silentRunningTint;
                _portalTintEffect.enabled = true;
            }

            if (_pipelineInitialized && !_isShowingLivePortalFeed && _hasRenderedARComposite &&
                (powered != _lastCompositePowered || _silentRunningTint != _lastCompositeSilent))
            {
                Composite2xColorToSonarTexture();
            }

            if (_arDomeRuntimeMaterial == null) return;
            if (_arDomeRuntimeMaterial.HasProperty("_Color")) _arDomeRuntimeMaterial.SetColor("_Color", tint);
            if (_arDomeRuntimeMaterial.HasProperty("_GlowColor")) _arDomeRuntimeMaterial.SetColor("_GlowColor", tint);
            if (_arDomeRuntimeMaterial.HasProperty("_EmissionColor")) _arDomeRuntimeMaterial.SetColor("_EmissionColor", tint * glow);
            if (_arDomeRuntimeMaterial.HasProperty("_GlowStrength")) _arDomeRuntimeMaterial.SetFloat("_GlowStrength", glow);
            if (_arDomeRuntimeMaterial.HasProperty("_GlowStrengthNight")) _arDomeRuntimeMaterial.SetFloat("_GlowStrengthNight", glow);
        }

        private void SetupPilotChairInteraction()
        {
            if (PilotChairPivot == null) return;

            Transform existingTarget = PilotChairPivot.Find("PilotChair_UseableTarget");
            GameObject targetObj = existingTarget != null ? existingTarget.gameObject : new GameObject("PilotChair_UseableTarget");
            targetObj.transform.SetParent(PilotChairPivot, false);
            targetObj.transform.localPosition = Vector3.zero;
            targetObj.transform.localRotation = Quaternion.identity;
            targetObj.layer = LayerID.Useable;

            AlfaPilotChairHandTarget ht = targetObj.GetComponent<AlfaPilotChairHandTarget>()
                                          ?? targetObj.AddComponent<AlfaPilotChairHandTarget>();
            ht.Cockpit = this;
            ht.IsRecallOnlyButton = false;
            ht.PreferredDeck = PilotChairDeckMode.SphereCenter;

            BoxCollider col = targetObj.GetComponent<BoxCollider>() ?? targetObj.AddComponent<BoxCollider>();
            col.isTrigger = false;
            col.size = new Vector3(1.8f, 2.2f, 1.8f);
            col.center = new Vector3(0f, 0.6f, 0f);
            col.enabled = !IsPlayerSeated && !_seatEnterInProgress;
            _pilotChairUseableCollider = col;
            // P1-05 (#543): Immediately ignore collision with Player colliders on active Useable target
            AlfaVanillaReuseLibrary.ConfigureUseableInteractable(targetObj, col);

            // Stationary Upper Bridge Gangway call/board target so crew can summon & board smoothly even when chair is at LowerDeck!
            Transform existingUpperCall = transform.Find("Interact_CallPilotChair");
            GameObject upperCallObj = existingUpperCall != null ? existingUpperCall.gameObject : new GameObject("Interact_CallPilotChair");
            upperCallObj.transform.SetParent(transform, false);
            upperCallObj.transform.localPosition = new Vector3(-0.64f, 0.92f, 21.62f);
            upperCallObj.transform.localRotation = Quaternion.identity;
            upperCallObj.layer = LayerID.Useable;

            AlfaPilotChairHandTarget upperHt = upperCallObj.GetComponent<AlfaPilotChairHandTarget>()
                                               ?? upperCallObj.AddComponent<AlfaPilotChairHandTarget>();
            upperHt.Cockpit = this;
            upperHt.IsRecallOnlyButton = true;
            upperHt.PreferredDeck = PilotChairDeckMode.UpperDeck;

            _upperBoardUseableCollider = upperCallObj.GetComponent<BoxCollider>() ?? upperCallObj.AddComponent<BoxCollider>();
            _upperBoardUseableCollider.isTrigger = false;
            _upperBoardUseableCollider.size = new Vector3(0.45f, 0.55f, 0.45f);
            _upperBoardUseableCollider.center = Vector3.zero;
            _upperBoardUseableCollider.enabled = !IsPlayerSeated && !_seatEnterInProgress;
            AlfaVanillaReuseLibrary.ConfigureUseableInteractable(upperCallObj, _upperBoardUseableCollider);

            // Stationary Lower AR Dome Deck boarding target (cleanly above -2.22m airlock hatch) so crew on Lower Deck can always click to summon & board!
            Transform existingLowerBoard = transform.Find("Interact_BoardPilotChair_Lower");
            GameObject lowerBoardObj = existingLowerBoard != null ? existingLowerBoard.gameObject : new GameObject("Interact_BoardPilotChair_Lower");
            lowerBoardObj.transform.SetParent(transform, false);
            lowerBoardObj.transform.localPosition = new Vector3(0f, -1.05f, 22.65f);
            lowerBoardObj.transform.localRotation = Quaternion.identity;
            lowerBoardObj.layer = LayerID.Useable;

            AlfaPilotChairHandTarget lowerHt = lowerBoardObj.GetComponent<AlfaPilotChairHandTarget>()
                                               ?? lowerBoardObj.AddComponent<AlfaPilotChairHandTarget>();
            lowerHt.Cockpit = this;
            lowerHt.IsRecallOnlyButton = false;
            lowerHt.PreferredDeck = PilotChairDeckMode.LowerDeck;

            _lowerBoardUseableCollider = lowerBoardObj.GetComponent<BoxCollider>() ?? lowerBoardObj.AddComponent<BoxCollider>();
            _lowerBoardUseableCollider.isTrigger = false;
            _lowerBoardUseableCollider.size = new Vector3(1.40f, 1.35f, 1.15f);
            _lowerBoardUseableCollider.center = Vector3.zero;
            _lowerBoardUseableCollider.enabled = !IsPlayerSeated && !_seatEnterInProgress;
            AlfaVanillaReuseLibrary.ConfigureUseableInteractable(lowerBoardObj, _lowerBoardUseableCollider);

            // P0-BOARD-05: Solid physical Layer 0 collider moving dynamically with C-02 Pilot Pod Chair
            // (disabled ONLY while player is seated or boarding/exiting so standing players can't ghost through the pilot chair!)
            Transform existingSolid = PilotChairPivot.Find("PilotChair_SolidBody");
            GameObject solidObj = existingSolid != null ? existingSolid.gameObject : new GameObject("PilotChair_SolidBody");
            solidObj.transform.SetParent(PilotChairPivot, false);
            solidObj.transform.localPosition = Vector3.zero;
            solidObj.transform.localRotation = Quaternion.identity;
            solidObj.layer = 0;

            _pilotChairSolidCollider = solidObj.GetComponent<BoxCollider>() ?? solidObj.AddComponent<BoxCollider>();
            _pilotChairSolidCollider.isTrigger = false;
            _pilotChairSolidCollider.size = new Vector3(1.06f, 1.32f, 1.12f);
            _pilotChairSolidCollider.center = new Vector3(0f, 0.66f, 0f);
            _pilotChairSolidCollider.enabled = !IsPlayerSeated && !_seatEnterInProgress && !_seatExitInProgress;

            // [A2-01 / B2-08] Bridge Gangway Safety Gate: blocks crew from falling 2.5m off the forward bridge catwalk
            // whenever the Elevating Pilot Chair is parked down below Upper Deck!
            Transform existingGate = transform.Find("Solid_BridgeGangwaySafetyGate");
            GameObject gateObj = existingGate != null ? existingGate.gameObject : new GameObject("Solid_BridgeGangwaySafetyGate");
            gateObj.transform.SetParent(transform, false);
            gateObj.transform.localPosition = new Vector3(0f, 0.50f, 21.79f);
            gateObj.transform.localRotation = Quaternion.identity;
            gateObj.layer = 0;

            _gangwaySafetyGateCollider = gateObj.GetComponent<BoxCollider>() ?? gateObj.AddComponent<BoxCollider>();
            _gangwaySafetyGateCollider.isTrigger = false;
            _gangwaySafetyGateCollider.center = Vector3.zero;
            _gangwaySafetyGateCollider.size = new Vector3(1.32f, 0.92f, 0.08f);
            SyncGangwaySafetyGateState();
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (IsPlayerSeated || _seatEnterInProgress || _seatExitInProgress)
            {
                HolsterAndSuppressPlayerTools(true);
            }
            else if (_toolsSuppressedByPilot)
            {
                HolsterAndSuppressPlayerTools(false);
            }

            UpdateElevatingPilotChair(dt);
            UpdateSonarPulse(dt);
            UpdateShipboardAutoRepair(dt);

            if (!_isShowingLivePortalFeed && _pipelineInitialized && _hasRenderedARComposite)
            {
                bool poweredNow = _sub == null || _sub.HasPower;
                if (poweredNow != _lastCompositePowered || _silentRunningTint != _lastCompositeSilent)
                {
                    UpdateARDomeShaderTint();
                }
            }

            if (IsPlayerSeated)
            {
                bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
                if (_seatedDirectOceanActive)
                {
                    EnableSeatedDirectOceanView(false);
                }
                if (ARDomeMeshRenderer != null && !viewingExtCam)
                {
                    ARDomeMeshRenderer.enabled = true;
                }
                KeepPlayerLockedInPilotSeat();
                UpdateTorpedoAcousticLock(dt, viewingExtCam);

                if (!viewingExtCam && !_seatEnterInProgress && !_seatExitInProgress)
                {
                    HandlePilotNumberedSystemHotkeys();
                }

                if (!viewingExtCam && CanTogglePilotSeatNow)
                {
                    // [NEXT-41] [E] is strictly Lateral Right Strafe while piloting — NEVER bind E or RightHand to seat exit!
                    bool eHeldOrPressed = Input.GetKey(KeyCode.E) || Input.GetKeyDown(KeyCode.E);
                    KeyCode leaveKey = Plugin.LeaveHelmKey?.Value ?? KeyCode.B;
                    bool exitPressed = (leaveKey != KeyCode.None && Input.GetKeyDown(leaveKey))
                        || Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1);
                    try
                    {
                        if (!eHeldOrPressed)
                        {
                            exitPressed |= GameInput.GetButtonDown(GameInput.Button.Exit);
                        }
                    }
                    catch { }

                    if (exitPressed)
                    {
                        bool exitToUpper = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                        RequestExitPilotSeat(exitToUpper ? PilotChairDeckMode.UpperDeck : PilotChairDeckMode.LowerDeck);
                    }
                }
            }
            else
            {
                if (_seatedDirectOceanActive)
                {
                    EnableSeatedDirectOceanView(false);
                }
                ClearTorpedoAcousticLock();
            }
        }

        private void LateUpdate()
        {
            using var perf = AlfaSubMod.Testing.WalkFrameProfile.Measure("ARDomeCockpitController.LateUpdate");
            UpdatePilotHelmUgui();

            bool playerInside = _sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside;
            bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
            AlfaExternalCameras.SuppressMainCameraScreenMotionBlur(IsPlayerSeated || playerInside || viewingExtCam);
            if (_scheduledEye && (!playerInside || viewingExtCam || !Application.isFocused)) StopScheduledPass();
            if (_portalVisibilityChecked && !IsPlayerSeated && !playerInside)
                ReleasePortalVisibility();

            if (IsPlayerSeated)
            {
                KeepPlayerLockedInPilotSeat();
                if (Application.isFocused && _pipelineInitialized && !viewingExtCam && CanSeeDome(false))
                {
                    PrepareOceanPortalFrame(true);
                }
                else StopScheduledPass();
                return;
            }

            if (!_pipelineInitialized) return;
            if (!playerInside || _sub.InteriorController.PlayerLocalPosition.z <= 6f ||
                !Application.isFocused || viewingExtCam || !CanSeeDome(true))
            {
                StopScheduledPass();
                return;
            }
            PrepareOceanPortalFrame(true);
        }

        /// <summary>
        /// [NEXT-01] Immediately holsters and extinguishes any handheld tool (Flashlight, Welder, Builder, Scanner, etc.)
        /// on seat entry and suppresses QuickSlots hotkeys/scroll while piloting so [1]~[9] & scroll exclusively drive the submarine.
        /// </summary>
        private void HolsterAndSuppressPlayerTools(bool suppress)
        {
            if (suppress)
            {
                try
                {
                    if (Builder.isPlacing)
                    {
                        Builder.End();
                    }
                }
                catch { }

                try
                {
                    Inventory inv = Inventory.main;
                    QuickSlots qs = inv != null ? inv.quickSlots : null;
                    if (qs != null)
                    {
                        qs.SetIgnoreHotkeyInput(true);
                        qs.SetIgnoreScrollInput(true);
                        bool holdingAnything = inv.GetHeld() != null ||
                                               inv.GetHeldObject() != null ||
                                               qs.heldItem != null ||
                                               qs.activeSlot >= 0;
                        if (holdingAnything)
                        {
                            qs.DeselectImmediate();
                        }
                    }
                }
                catch { }

                _toolsSuppressedByPilot = true;
            }
            else if (_toolsSuppressedByPilot)
            {
                _toolsSuppressedByPilot = false;
                try
                {
                    QuickSlots qs = Inventory.main != null ? Inventory.main.quickSlots : null;
                    if (qs != null)
                    {
                        qs.SetIgnoreHotkeyInput(false);
                        qs.SetIgnoreScrollInput(false);
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// [NEXT-44] Shipboard Damage-Control Auto-Repair ([5] toggle): repairs submarine hull integrity & seals breaches
        /// while consuming modest reactor energy only when actual damage exists (2x speed if Repair Module is installed).
        /// </summary>
        private void UpdateShipboardAutoRepair(float dt)
        {
            if (!IsAutoRepairActive || _sub == null || !_sub.HasPower) return;
            AlfaDamageFireSystem dmg = _sub.DamageFireSystem;
            if (dmg == null) return;

            bool needsHullRepair = dmg.HealthPercent < 0.999f;
            int breaches = dmg.ActiveBreachCount;
            if (!needsHullRepair && breaches <= 0) return;

            if (_upgradeSys == null) _upgradeSys = GetComponent<UpgradeConsoleSystem>();
            float rateMult = (_upgradeSys != null && _upgradeSys.HasDockingBayRepair) ? 2.0f : 1.0f;
            float energyCost = 4.5f * dt;
            if (_sub.CurrentEnergy < energyCost) return;

            _sub.ConsumeEnergy(energyCost);
            if (needsHullRepair)
            {
                dmg.RepairHull(42f * rateMult * dt);
            }

            if (breaches > 0)
            {
                _autoRepairTickTimer += dt * rateMult;
                if (_autoRepairTickTimer >= 3.0f)
                {
                    _autoRepairTickTimer = 0f;
                    for (int i = 0; i < dmg.BreachPoints.Count; i++)
                    {
                        AlfaHullBreachPoint bp = dmg.BreachPoints[i];
                        if (bp != null && bp.IsBreached)
                        {
                            bp.SetBreached(false);
                            dmg.RepairHull(120f);
                            break;
                        }
                    }
                }
            }
            else
            {
                _autoRepairTickTimer = 0f;
            }
        }

        public void ToggleAutoRepair(bool notify = true)
        {
            IsAutoRepairActive = !IsAutoRepairActive;
            _autoRepairTickTimer = 0f;
            if (notify)
            {
                AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                ErrorMessage.AddMessage(IsAutoRepairActive
                    ? AlfaLoc.Pick("Auto-Repair System: ONLINE", "全舰自动修理系统：已开启", "Авторемонт включён.")
                    : AlfaLoc.Pick("Auto-Repair System: STANDBY", "全舰自动修理系统：待命", "Авторемонт в режиме ожидания."));
            }
        }

        /// <summary>
        /// [NEXT-44] Handles [1]~[9] Left HUD quick-action hotkeys while seated in the AR Dome Cockpit:
        /// [1-3] Speed Gears • [4] Fire Suppression • [5] Auto-Repair • [6] Shield • [7] Sonar • [8] Decoy • [9] MHD Boost.
        /// </summary>
        private void HandlePilotNumberedSystemHotkeys()
        {
            if (_sub == null || AlfaSubController.IsAnyTextInputFocused()) return;
            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (altHeld) return;

            if (_upgradeSys == null) _upgradeSys = GetComponent<UpgradeConsoleSystem>();
            if (_decoySys == null) _decoySys = GetComponent<DecoyLauncherSystem>();

            // [1] Ahead Slow, [2] Ahead Standard, [3] Ahead Flank
            // Note: AlfaSubController.HandlePilotHotkeys() already calls SetSpeedMode on Alpha1..3 when IsPiloting;
            // here Alpha1..3 only auto-starts the engine if off, while Keypad1..3 (or !IsPiloting) calls SetSpeedMode directly!
            if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
            {
                if (_sub.HasPower && !_sub.EngineRunning) _sub.SetEngineRunning(true, playVoice: true);
                if (Input.GetKeyDown(KeyCode.Keypad1) || !_sub.IsPiloting)
                    _sub.SetSpeedMode(AlfaSpeedMode.AheadSlow);
            }
            else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
            {
                if (_sub.HasPower && !_sub.EngineRunning) _sub.SetEngineRunning(true, playVoice: true);
                if (Input.GetKeyDown(KeyCode.Keypad2) || !_sub.IsPiloting)
                    _sub.SetSpeedMode(AlfaSpeedMode.AheadStandard);
            }
            else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3))
            {
                if (_sub.HasPower && !_sub.EngineRunning) _sub.SetEngineRunning(true, playVoice: true);
                if (Input.GetKeyDown(KeyCode.Keypad3) || !_sub.IsPiloting)
                    _sub.SetSpeedMode(AlfaSpeedMode.AheadFlank);
            }
            // [4] Fire Suppression
            else if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4))
            {
                AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                if (_upgradeSys != null && _upgradeSys.HasFireSuppression)
                {
                    if (!_upgradeSys.TriggerFireSuppression())
                    {
                        ErrorMessage.AddMessage(AlfaLoc.Pick(
                            "Fire Suppression System cooling down.",
                            "全舰自动灭火系统冷却中。", "Система пожаротушения перезаряжается."));
                    }
                }
                else
                {
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "Fire Suppression Upgrade Module not installed.",
                        "未安装 全舰自动灭火升级模块。", "Модуль пожаротушения не установлен."));
                }
            }
            // [5] Auto-Repair Toggle
            else if (Input.GetKeyDown(KeyCode.Alpha5) || Input.GetKeyDown(KeyCode.Keypad5))
            {
                ToggleAutoRepair(notify: true);
            }
            // [6] Energy Shield Toggle
            else if (Input.GetKeyDown(KeyCode.Alpha6) || Input.GetKeyDown(KeyCode.Keypad6))
            {
                AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                if (_upgradeSys != null && _upgradeSys.HasShieldModule)
                {
                    _sub.ToggleShield();
                }
                else
                {
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "Hex Energy Shield Generator Module not installed.",
                        "未安装 六角能量护盾发生器模块。", "Модуль энергетического щита не установлен."));
                }
            }
            // [7] Cyclops Terrain Sonar Ping
            else if (Input.GetKeyDown(KeyCode.Alpha7) || Input.GetKeyDown(KeyCode.Keypad7))
            {
                TriggerAesaSonarPulse();
            }
            // [8] Launch Creature Decoy
            else if (Input.GetKeyDown(KeyCode.Alpha8) || Input.GetKeyDown(KeyCode.Keypad8))
            {
                AlfaSoundscapeHarvester.PlayUiClick(transform.position);
                if (_decoySys != null && _decoySys.LoadedDecoyCount > 0)
                {
                    if (_decoySys.LaunchDecoy())
                    {
                        _sub.PlayVoiceAlert(AlfaVoiceAlert.DecoyDeployed, true);
                    }
                }
                else
                {
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "Creature Decoy tube is empty.",
                        "声学诱饵发射管为空。", "Аппарат для приманок пуст."));
                }
            }
            // [9] MHD Supercavitation Overdrive Boost
            else if (Input.GetKeyDown(KeyCode.Alpha9) || Input.GetKeyDown(KeyCode.Keypad9))
            {
                _sub.PumpJetController?.TriggerSupercavitationBoost();
            }
        }

        public void StartSmoothChairElevation(float targetY, float duration = 1.30f)
        {
            if (PilotChairPivot == null) BindBridgeReferences();
            float clampedTarget = Mathf.Clamp(targetY, LowerDeckLocalY, UpperDeckLocalY);
            _targetChairY = clampedTarget;

            if (PilotChairPivot == null)
            {
                _chairAnimActive = false;
                return;
            }

            float curY = PilotChairPivot.localPosition.y;
            if (duration <= 0.001f || Mathf.Abs(clampedTarget - curY) <= 0.002f)
            {
                _chairAnimActive = false;
                PilotChairPivot.localPosition = new Vector3(_chairBaseLocalPos.x, clampedTarget, _chairBaseLocalPos.z);
                SyncGangwaySafetyGateState();
                return;
            }

            _chairAnimStartY = curY;
            _chairAnimTargetY = clampedTarget;
            _chairAnimElapsed = 0f;
            _chairAnimDuration = duration;
            _chairAnimActive = true;
            SyncGangwaySafetyGateState();
        }

        private void StartSmoothChairSwivel(float targetYawDeg, float duration = 0.40f)
        {
            if (PilotChairSwivelPivot == null) BindBridgeReferences();
            if (duration <= 0.001f || Mathf.Abs(Mathf.DeltaAngle(_currentChairSwivelDeg, targetYawDeg)) <= 0.1f)
            {
                _chairSwivelAnimActive = false;
                _currentChairSwivelDeg = targetYawDeg;
                if (PilotChairSwivelPivot != null)
                {
                    PilotChairSwivelPivot.localRotation = Quaternion.Euler(0f, _currentChairSwivelDeg, 0f);
                }
                return;
            }

            _chairSwivelAnimStartDeg = _currentChairSwivelDeg;
            _chairSwivelAnimTargetDeg = targetYawDeg;
            _chairSwivelAnimElapsed = 0f;
            _chairSwivelAnimDuration = duration;
            _chairSwivelAnimActive = true;
        }

        private Vector3 GetSeatSubLocalAnchor(float chairPivotLocalY, float swivelYawDeg)
        {
            Vector3 pivotOrigin = new Vector3(_chairBaseLocalPos.x, chairPivotLocalY, _chairBaseLocalPos.z) + _chairSwivelPivotLocalOffset;
            Vector3 cushionOffsetFromSwivel = new Vector3(0f, 0.82f, 0.34f - _chairSwivelPivotLocalOffset.z);
            return pivotOrigin + (Quaternion.Euler(0f, swivelYawDeg, 0f) * cushionOffsetFromSwivel);
        }

        private Vector3 GetCurrentSeatWorldAnchor()
        {
            if (PilotChairPivot == null) return transform.position;
            float curY = PilotChairPivot.localPosition.y;
            return transform.TransformPoint(GetSeatSubLocalAnchor(curY, _currentChairSwivelDeg));
        }

        private void SyncGangwaySafetyGateState()
        {
            if (_gangwaySafetyGateCollider == null || PilotChairPivot == null) return;
            bool enableSafetyGate = !IsPlayerSeated &&
                                    !_seatEnterInProgress &&
                                    !_seatExitInProgress &&
                                    PilotChairPivot.localPosition.y < (UpperDeckLocalY - 0.12f);
            if (_gangwaySafetyGateCollider.enabled != enableSafetyGate)
            {
                _gangwaySafetyGateCollider.enabled = enableSafetyGate;
            }
        }

        private void UpdateElevatingPilotChair(float dt)
        {
            if (PilotChairPivot == null) return;

            // [NEXT-37] After disembarking, once the player steps clear of the chair footprint, re-enable solid collider
            // and gently return the empty chair to neutral 0° forward orientation in AR Dome SphereCenter.
            if (_chairReturnParkPending && !IsPlayerSeated && !_seatEnterInProgress && !_seatExitInProgress && !_chairModeLockedByTest)
            {
                bool playerClear = true;
                if (_sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)
                {
                    Vector3 pl = _sub.InteriorController.PlayerLocalPosition;
                    float dx = pl.x - _chairBaseLocalPos.x;
                    float dz = pl.z - _chairBaseLocalPos.z;
                    if (dx * dx + dz * dz < 1.10f * 1.10f)
                    {
                        playerClear = false;
                    }
                }

                if (playerClear && Time.unscaledTime >= _chairReturnParkAfterTime)
                {
                    _chairReturnParkPending = false;
                    if (_pilotChairSolidCollider != null) _pilotChairSolidCollider.enabled = true;
                    CurrentChairMode = PilotChairDeckMode.SphereCenter;
                    StartSmoothChairSwivel(0f, 0.45f);
                    StartSmoothChairElevation(SphereCenterLocalY, 0.90f);
                }
            }

            _targetChairY = Mathf.Clamp(_targetChairY, LowerDeckLocalY, UpperDeckLocalY);
            if (_chairAnimActive)
            {
                _chairAnimElapsed += dt;
                float t = Mathf.Clamp01(_chairAnimElapsed / Mathf.Max(0.01f, _chairAnimDuration));
                float smoothT = Mathf.SmoothStep(0f, 1f, t);
                float nextY = Mathf.Clamp(Mathf.Lerp(_chairAnimStartY, _chairAnimTargetY, smoothT), LowerDeckLocalY, UpperDeckLocalY);
                PilotChairPivot.localPosition = new Vector3(_chairBaseLocalPos.x, nextY, _chairBaseLocalPos.z);
                if (t >= 1.0f)
                {
                    _chairAnimActive = false;
                }
            }
            else
            {
                Vector3 cur = PilotChairPivot.localPosition;
                float nextY = Mathf.Clamp(Mathf.MoveTowards(cur.y, _targetChairY, ChairMoveSpeed * dt), LowerDeckLocalY, UpperDeckLocalY);
                PilotChairPivot.localPosition = new Vector3(_chairBaseLocalPos.x, nextY, _chairBaseLocalPos.z);
            }

            if (_chairSwivelAnimActive)
            {
                _chairSwivelAnimElapsed += dt;
                float st = Mathf.Clamp01(_chairSwivelAnimElapsed / Mathf.Max(0.01f, _chairSwivelAnimDuration));
                float smoothSt = Mathf.SmoothStep(0f, 1f, st);
                _currentChairSwivelDeg = Mathf.LerpAngle(_chairSwivelAnimStartDeg, _chairSwivelAnimTargetDeg, smoothSt);
                if (st >= 1.0f)
                {
                    _currentChairSwivelDeg = _chairSwivelAnimTargetDeg;
                    _chairSwivelAnimActive = false;
                }
            }
            if (PilotChairSwivelPivot != null)
            {
                PilotChairSwivelPivot.localRotation = Quaternion.Euler(0f, _currentChairSwivelDeg, 0f);
            }

            SyncGangwaySafetyGateState();
        }

        private void KeepPlayerLockedInPilotSeat()
        {
            Player p = Player.main;
            if (p == null || PilotChairPivot == null) return;

            // USER-FIX-90: Lightweight seat lock without calling p.playerController.SetEnabled(false) or
            // MainCameraControl.main.SetEnabled(false). GroundMotor.canControl = false short-circuits
            // GroundMotor.UpdateFunction() immediately while native MainCameraControl handles mouse look.
            try
            {
                if (p.groundMotor != null)
                {
                    p.groundMotor.canControl = false;
                    CharacterController cc = p.groundMotor.GetComponent<CharacterController>();
                    if (cc != null && cc.enabled) cc.enabled = false;
                }
                if (p.playerController != null)
                {
                    p.playerController.inputEnabled = false;
                }
            }
            catch { }

            if (p.rigidBody != null)
            {
                if (!p.rigidBody.isKinematic)
                {
                    p.rigidBody.velocity = Vector3.zero;
                    p.rigidBody.angularVelocity = Vector3.zero;
                    p.rigidBody.isKinematic = true;
                }
                p.rigidBody.detectCollisions = false;
            }

            bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
            bool flightMode = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.IsFlightModeActive;
            try
            {
                MainCameraControl mcc = MainCameraControl.main;
                if (mcc != null)
                {
                    if (viewingExtCam)
                    {
                        mcc.ResetCamera();
                    }
                    else if (flightMode)
                    {
                        // [NEXT-42] Seamoth Flight Mode: submarine hull follows mouse directly; center head offset with subtle flight lead!
                        float relax = Mathf.Clamp01(Time.unscaledDeltaTime * 14f);
                        mcc.rotationX = Mathf.Lerp(mcc.rotationX, 0f, relax);
                        mcc.rotationY = Mathf.Lerp(mcc.rotationY, 0f, relax);
                        Vector2 lead = _sub.PumpJetController.FlightLookLeadDeg;
                        float effYaw = Mathf.Clamp(mcc.rotationX + lead.x, -88f, 88f);
                        float effPitch = Mathf.Clamp(mcc.rotationY + lead.y, -58f, 58f);
                        mcc.transform.localEulerAngles = new Vector3(Mathf.Max(0f, -effPitch + mcc.camShake), effYaw, 0f);
                        if (mcc.cameraUPTransform != null)
                        {
                            mcc.cameraUPTransform.localEulerAngles = new Vector3(Mathf.Min(0f, -effPitch + mcc.camShake), 0f, 0f);
                        }
                        if (mcc.cameraOffsetTransform != null)
                        {
                            mcc.cameraOffsetTransform.localRotation = Quaternion.identity;
                        }
                    }
                    else
                    {
                        // [NEXT-02] Pure smooth boundary clamp with ZERO forced recenter / spring-back!
                        // Never write clampedYaw to cameraOffsetTransform (which MainCameraControl lerps back to zero!).
                        if (!_pilotViewAnglesNormalized)
                        {
                            mcc.rotationX = Mathf.DeltaAngle(0f, mcc.rotationX);
                            _pilotViewAnglesNormalized = true;
                        }
                        float clampedYaw = Mathf.Clamp(mcc.rotationX, -88f, 88f);
                        float clampedPitch = Mathf.Clamp(mcc.rotationY, -58f, 58f);
                        mcc.rotationX = clampedYaw;
                        mcc.rotationY = clampedPitch;
                        mcc.transform.localEulerAngles = new Vector3(Mathf.Max(0f, -clampedPitch + mcc.camShake), clampedYaw, 0f);
                        if (mcc.cameraUPTransform != null)
                        {
                            mcc.cameraUPTransform.localEulerAngles = new Vector3(Mathf.Min(0f, -clampedPitch + mcc.camShake), 0f, 0f);
                        }
                        if (mcc.cameraOffsetTransform != null)
                        {
                            mcc.cameraOffsetTransform.localRotation = Quaternion.identity;
                        }
                    }
                }
            }
            catch { }

            p.transform.position = GetCurrentSeatWorldAnchor();
            p.transform.rotation = transform.rotation * Quaternion.Euler(0f, _currentChairSwivelDeg, 0f);
        }

        private static void GetCurrentFirstPersonWorldYawAndPitch(Player p, out float worldYawDeg, out float pitchDeg)
        {
            worldYawDeg = p != null ? p.transform.eulerAngles.y : 0f;
            pitchDeg = 0f;
            try
            {
                MainCameraControl mcc = MainCameraControl.main;
                if (mcc != null)
                {
                    worldYawDeg += mcc.rotationX;
                    pitchDeg = mcc.rotationY;
                }
            }
            catch { }
        }

        internal static void ApplyWalkingFirstPersonWorldYawAndPitch(Player p, float worldYawDeg, float pitchDeg)
        {
            if (p == null) return;
            try
            {
                MainCameraControl mcc = MainCameraControl.main;
                if (mcc != null)
                {
                    // Keep Player root upright at Quaternion.identity just like Subnautica's GroundMotor so mouse-look
                    // yaw (MainCameraControl.rotationX) never compounds onto a rotated root transform!
                    p.transform.rotation = Quaternion.identity;
                    mcc.rotationX = Mathf.Repeat(worldYawDeg + 180f, 360f) - 180f;
                    mcc.rotationY = Mathf.Clamp(pitchDeg, -80f, 80f);
                    mcc.transform.localEulerAngles = new Vector3(Mathf.Max(0f, -mcc.rotationY), mcc.rotationX, 0f);
                    if (mcc.cameraUPTransform != null)
                    {
                        mcc.cameraUPTransform.localEulerAngles = new Vector3(Mathf.Min(0f, -mcc.rotationY), 0f, 0f);
                    }
                    if (mcc.cameraOffsetTransform != null)
                    {
                        mcc.cameraOffsetTransform.localRotation = Quaternion.identity;
                    }
                    return;
                }
            }
            catch { }

            p.transform.rotation = Quaternion.Euler(0f, worldYawDeg, 0f);
        }

        private static void ReleasePlayerPilotLock(Player p, float? targetWorldYawDeg = null)
        {
            if (p == null) return;

            GetCurrentFirstPersonWorldYawAndPitch(p, out float curWorldYaw, out _);
            float desiredWorldYaw = targetWorldYawDeg ?? curWorldYaw;

            try
            {
                MainCameraControl mcc = MainCameraControl.main;
                if (mcc != null)
                {
                    mcc.ResetCamera();
                }
            }
            catch { }

            ApplyWalkingFirstPersonWorldYawAndPitch(p, desiredWorldYaw, 0f);

            if (p.rigidBody != null)
            {
                p.rigidBody.detectCollisions = true;
                if (!p.rigidBody.isKinematic)
                {
                    p.rigidBody.velocity = Vector3.zero;
                    p.rigidBody.angularVelocity = Vector3.zero;
                }
            }

            // CRITICAL: Restore dry-walking GroundMotor via canControl + CharacterController WITHOUT forcing
            // p.rigidBody.isKinematic = false! GroundMotor owns isKinematic=true + CharacterController; forcing
            // isKinematic=false caused 50Hz Rigidbody vs CharacterController rubber-banding ("PPT移动")!
            try
            {
                p.SetPrecursorOutOfWater(true);
                p.SetMotorMode(Player.MotorMode.Walk);
                if (p.playerController != null)
                {
                    // Native GroundMotor.SetEnabled clears the cached moving platform;
                    // enabling its capsule directly retains the pre-seat contact coordinates.
                    p.playerController.SetEnabled(true);
                    p.playerController.inputEnabled = true;
                }
                if (p.groundMotor != null)
                {
                    p.groundMotor.canControl = true;
                    p.groundMotor.SetVelocity(Vector3.zero);
                    p.groundMotor.movement.frameVelocity = Vector3.zero;
                    p.groundMotor.movingPlatform.platformVelocity = Vector3.zero;
                    p.groundMotor.movingPlatform.hitPlatform = null;
                }
            }
            catch { }
        }

        /// <summary>
        /// Enables 100% Direct Native MainCamera Crystal-Dome Ocean View while seated in the Pilot Chair:
        /// hides AR_Dome_Screen + bow nose hull meshes ahead of Z=22.05m and enables Subnautica's native
        /// WaterscapeVolumeOnCamera + WaterSurfaceOnCamera so the pilot's view has the EXACT same resolution,
        /// lighting, sun shafts, caustics, and anti-aliasing as swimming in person ("和人本身的画质一样")!
        /// </summary>
        private void EnableSeatedDirectOceanView(bool active)
        {
            if (_seatedDirectOceanActive == active) return;
            _seatedDirectOceanActive = active;

            if (active)
            {
                _seatedHiddenBowRenderers.Clear();
                Renderer[] allRends = GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < allRends.Length; i++)
                {
                    Renderer r = allRends[i];
                    if (r == null) continue;
                    if (PilotChairPivot != null && r.transform.IsChildOf(PilotChairPivot)) continue;

                    string gn = r.gameObject.name;
                    if (gn.IndexOf("Bulkhead_X08_AR_Portal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        gn.IndexOf("FloodlightBeamCone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        gn.IndexOf("Pilot_Elevator", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    bool isDomeScreen = (r == ARDomeMeshRenderer) || gn.IndexOf("AR_Dome", StringComparison.OrdinalIgnoreCase) >= 0;
                    Vector3 localCenter = transform.InverseTransformPoint(r.bounds.center);
                    Vector3 localMax = transform.InverseTransformPoint(r.bounds.max);
                    bool isBowInFrontOfPilot = localCenter.z > 22.02f || (localCenter.z > 19.5f && localMax.z > 22.45f);

                    if (isDomeScreen || isBowInFrontOfPilot)
                    {
                        _seatedHiddenBowRenderers[r] = r.enabled;
                        r.enabled = false;
                    }
                }
                AlfaInteriorController.ApplyCameraDryState(false);
            }
            else
            {
                foreach (var kv in _seatedHiddenBowRenderers)
                {
                    if (kv.Key != null)
                    {
                        kv.Key.enabled = kv.Value;
                    }
                }
                _seatedHiddenBowRenderers.Clear();
                if (_sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)
                {
                    AlfaInteriorController.ApplyCameraDryState(true);
                }
            }
        }

        /// <summary>
        /// USER-FIX-91 + NEXT-45 + NEXT-46: Renders full-resolution (Screen.width x Screen.height, 4x MSAA, zero motion blur)
        /// live ocean imagery + authentic Cyclops SonarScreenFX terrain grid directly to GPU RenderTexture every frame.
        /// </summary>
        public void RenderLiveOceanPortalFrame() => PrepareOceanPortalFrame(false);

        private void PrepareOceanPortalFrame(bool scheduled)
        {
            if (_scheduledPassOpen || _manualPortalCapture) return;
            bool walking = scheduled && !IsPlayerSeated;
            if (!scheduled) StopScheduledPass();
            using var perf = AlfaSubMod.Testing.WalkFrameProfile.Measure("RenderLiveOceanPortalFrame");
            if (ARDomeMeshRenderer == null || _domeMesh == null || _baseDomeVerts == null || _viewportDomeUVs == null || _arDomeRuntimeMaterial == null)
            {
                return;
            }

            Camera activeCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (activeCam == null || Screen.width <= 1 || Screen.height <= 1) return;

            int targetW = Mathf.Max(1, walking ? Screen.width / 2 : Screen.width);
            int targetH = Mathf.Max(1, walking ? Screen.height / 2 : Screen.height);
            if (_oceanPortalRT == null || _oceanPortalRT.width != targetW || _oceanPortalRT.height != targetH)
            {
                ReleaseRT(ref _oceanPortalRT);
                _oceanPortalRT = new RenderTexture(targetW, targetH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "Alfa705_OceanPortal_RT",
                    antiAliasing = walking ? 1 : 4,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                _oceanPortalRT.Create();
            }

            if (OceanPortalCamera == null)
            {
                GameObject portalObj = new GameObject("Alfa_Ocean_Portal_Camera");
                portalObj.transform.SetParent(transform, false);
                OceanPortalCamera = portalObj.AddComponent<Camera>();
                OceanPortalCamera.enabled = false;
            }
            // The live water and sonar effects request depth. The six-face bathymetry camera owns its separate normals pass.
            OceanPortalCamera.depthTextureMode = (OceanPortalCamera.depthTextureMode | DepthTextureMode.Depth) & ~DepthTextureMode.MotionVectors;
            EnsurePortalContourLights();

            bool powered = _sub == null || _sub.HasPower;
            bool sonarFxActive = powered && IsSonarPulseActive && !_silentRunningTint;

            AlfaExternalCameras.SyncNativeWaterComponentsToCamera(OceanPortalCamera);
            AlfaExternalCameras.SyncCyclopsSonarFxToCamera(OceanPortalCamera, sonarFxActive, SonarPulseProgress);
            EnsurePortalTintEffectLast();
            UpdateARDomeShaderTint();
            SampleLiveBiomeSwimmerWaterFog(out Color portalMidFog, out _, out _, out _, out _);
            OceanPortalCamera.clearFlags = CameraClearFlags.SolidColor;
            OceanPortalCamera.backgroundColor = portalMidFog;

            OceanPortalCamera.transform.SetPositionAndRotation(activeCam.transform.position, activeCam.transform.rotation);
            OceanPortalCamera.fieldOfView = activeCam.fieldOfView;
            OceanPortalCamera.aspect = activeCam.aspect;
            OceanPortalCamera.nearClipPlane = activeCam.nearClipPlane;
            OceanPortalCamera.farClipPlane = sonarFxActive ? Mathf.Max(activeCam.farClipPlane, 500f) : activeCam.farClipPlane;
            OceanPortalCamera.cullingMask = activeCam.cullingMask & ~(1 << LayerID.Player);
            OceanPortalCamera.targetTexture = _oceanPortalRT;

            WaterscapeVolumeOnCamera portalWvc = OceanPortalCamera.GetComponent<WaterscapeVolumeOnCamera>();
            WaterSurfaceOnCamera portalWsc = OceanPortalCamera.GetComponent<WaterSurfaceOnCamera>();
            if (portalWvc != null) { portalWvc.enabled = true; portalWvc.visible = true; }
            if (portalWsc != null) portalWsc.enabled = true;

            // [B2-01] Controlled deep-abyss contour illumination ONLY during synchronous OceanPortalCamera.Render()
            float depthM = Mathf.Max(0f, -transform.position.y);
            float sunScalar = 1f;
            try { if (DayNightCycle.main != null) sunScalar = DayNightCycle.main.GetLightScalar(); } catch { }
            bool deepOrDark = depthM > 180f || sunScalar < 0.28f;

            _wantPortalContour = powered && deepOrDark;
            if (_wantPortalContour && _portalAbyssContourLight != null)
            {
                float darkFactor = Mathf.Max(
                    Mathf.InverseLerp(180f, 420f, depthM),
                    Mathf.InverseLerp(0.32f, 0.08f, sunScalar) * 0.75f);
                _portalAbyssContourLight.transform.localPosition = new Vector3(0f, 1.8f, 29.0f);
                _portalAbyssContourLight.transform.localRotation = Quaternion.identity;
                _portalAbyssContourLight.color = new Color(0.16f, 0.68f, 0.88f);
                _portalAbyssContourLight.intensity = Mathf.Lerp(0.38f, 0.85f, darkFactor);
                _portalAbyssContourLight.cullingMask = OceanPortalCamera.cullingMask;
            }
            RefreshSubRendererCache();
            // Finding an unused render layer inspects every loaded Transform. A
            // person walking through a doorway can use the ordinary capture path.
            if (!_portalVisibilityChecked && IsPlayerSeated)
            {
                _portalVisibilityChecked = true;
                _portalVisibility = AlfaPortalVisibility.TryCreate(OceanPortalCamera, _cachedSubRenderers);
            }
            if (_portalVisibility != null) OceanPortalCamera.cullingMask &= ~_portalVisibility.CullingBit;
            if (scheduled)
            {
                if (ReferenceEquals(_scheduledEye, null))
                {
                    Camera.onPreCull += BeginScheduledPass;
                    Camera.onPostRender += FinishScheduledPass;
                }
                _scheduledEye = activeCam;
                OceanPortalCamera.depth = activeCam.depth - 1;
                OceanPortalCamera.enabled = true;
            }
            else
            {
                _manualPortalCapture = true;
                try
                {
                    BeginPortalScene();
                    using var renderTime = AlfaSubMod.Testing.WalkFrameProfile.Measure("OceanPortalCamera.Render");
                    OceanPortalCamera.Render();
                }
                finally
                {
                    EndPortalScene(activeCam);
                    _manualPortalCapture = false;
                    OceanPortalCamera.targetTexture = null;
                }
            }

            UpdatePortalProjection(activeCam);

            if (_arDomeRuntimeMaterial.mainTexture != _oceanPortalRT)
            {
                _arDomeRuntimeMaterial.mainTexture = _oceanPortalRT;
                if (_arDomeRuntimeMaterial.HasProperty("_MainTex")) _arDomeRuntimeMaterial.SetTexture("_MainTex", _oceanPortalRT);
            }
            ARRenderTexture = _oceanPortalRT;
            IsARDomeActive = true;
            _isShowingLivePortalFeed = true;
        }

        private void BeginPortalScene()
        {
            _portalWater = GetWaterscapeVolume();
            _portalPriorFog = RenderSettings.fog;
            _portalPriorWaterFog = _portalWater && _portalWater.fogEnabled;
            HideSubRenderersForPortalCapture();
            HidePlayerRenderersForPortalCapture();
            if (_portalWater) _portalWater.fogEnabled = true;
            RenderSettings.fog = true;
            if (_portalAbyssContourLight) _portalAbyssContourLight.enabled = _wantPortalContour;
        }

        private void EndPortalScene(Camera eye)
        {
            Shader.SetGlobalFloat("_SonarPingDistance", 0f);
            if (eye && _sub && _sub.InteriorController && _sub.InteriorController.IsPlayerInside)
            {
                var mainSonar = eye.GetComponent<SonarScreenFX>();
                if (mainSonar && mainSonar.enabled) mainSonar.enabled = false;
            }
            if (_portalAbyssContourLight) _portalAbyssContourLight.enabled = false;
            if (_portalWater) _portalWater.fogEnabled = _portalPriorWaterFog;
            RenderSettings.fog = _portalPriorFog;
            RestorePlayerRenderersAfterPortalCapture();
            RestoreSubRenderersAfterCapture();
        }

        // The image remains live every frame. UVs depend only on the lens and relative
        // eye-to-dome pose, including chair travel, head motion and deck transitions.
        private static bool SamePortalPose(Matrix4x4 a, Matrix4x4 b)
        {
            // A common boat/eye translation accumulates round-off across the two
            // world matrices. Compare to the uploaded pose so real motion accumulates.
            const float scaleOrRotation = 0.000003f;
            const float translation = 0.00007f;
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                    if (Mathf.Abs(a[row, col] - b[row, col]) > scaleOrRotation) return false;
                if (Mathf.Abs(a[row, 3] - b[row, 3]) > translation) return false;
            }
            return true;
        }

        private void UpdatePortalProjection(Camera camera)
        {
            Transform dome = ARDomeMeshRenderer.transform;
            Quaternion eyeRotation = Quaternion.Inverse(camera.transform.rotation);
            Matrix4x4 localToEye = Matrix4x4.Rotate(eyeRotation) * dome.localToWorldMatrix;
            // Subtract nearby positions before rotating to retain precision far from world origin.
            Vector3 delta = eyeRotation * (dome.position - camera.transform.position);
            localToEye.m03 = delta.x;
            localToEye.m13 = delta.y;
            localToEye.m23 = delta.z;
            float near = Mathf.Max(camera.nearClipPlane, 0.1f);
            Vector3 lens = new Vector3(camera.fieldOfView, camera.aspect, near);
            bool perspective = !camera.orthographic && lens.x > 0.1f && lens.y > 0.01f;
            if (perspective && _portalPerspectiveUvsValid && _lastPortalLens == lens
                && SamePortalPose(_lastPortalLocalToEye, localToEye)) return;

            float iy = perspective ? 0.5f / Mathf.Tan(lens.x * 0.5f * Mathf.Deg2Rad) : 0f;
            float ix = perspective ? iy / lens.y : 0f;
            for (int i = 0; i < _baseDomeVerts.Length; i++)
            {
                Vector3 eye = localToEye.MultiplyPoint3x4(_baseDomeVerts[i]);
                float u, v;
                if (perspective)
                {
                    // Eye coordinates use the transform forward direction as positive Z.
                    float depth = Mathf.Max(eye.z, near);
                    u = eye.x * ix / depth;
                    v = eye.y * iy / depth;
                }
                else
                {
                    Vector3 world = dome.TransformPoint(_baseDomeVerts[i]);
                    if (eye.z < near) world += camera.transform.forward * (near - eye.z);
                    Vector3 viewport = camera.WorldToViewportPoint(world);
                    u = viewport.x - 0.5f;
                    v = viewport.y - 0.5f;
                }
                float extent = Mathf.Max(Mathf.Abs(u), Mathf.Abs(v));
                if (extent > 1.35f)
                {
                    float scale = 1.35f / extent;
                    u *= scale;
                    v *= scale;
                }
                _viewportDomeUVs[i] = new Vector2(0.5f + u, 0.5f + v);
            }
            _domeMesh.uv = _viewportDomeUVs;
            _lastPortalLocalToEye = localToEye;
            _lastPortalLens = lens;
            _portalPerspectiveUvsValid = perspective;
        }

        private void EnsurePortalContourLights()
        {
            if (_portalAbyssContourLight == null)
            {
                GameObject abyssGo = new GameObject("Alfa_PortalAbyssContour_Light");
                abyssGo.transform.SetParent(transform, false);
                abyssGo.transform.localPosition = new Vector3(0f, 1.8f, 29f);
                abyssGo.transform.localRotation = Quaternion.identity;
                _portalAbyssContourLight = abyssGo.AddComponent<Light>();
                _portalAbyssContourLight.type = LightType.Spot;
                _portalAbyssContourLight.spotAngle = 142f;
                _portalAbyssContourLight.range = 148f;
                _portalAbyssContourLight.shadows = LightShadows.None;
                _portalAbyssContourLight.intensity = 0f;
                _portalAbyssContourLight.enabled = false;
            }
        }

        private void EnsurePortalTintEffectLast()
        {
            if (OceanPortalCamera == null) return;
            if (_portalTintEffect == null)
            {
                _portalTintEffect = OceanPortalCamera.gameObject.AddComponent<OceanPortalTintEffect>();
                _portalTintEffect.enabled = true;
                return;
            }

            _scratchPortalBehaviours.Clear();
            OceanPortalCamera.GetComponents(_scratchPortalBehaviours);
            int tintIdx = -1;
            int lastFxIdx = -1;
            for (int i = 0; i < _scratchPortalBehaviours.Count; i++)
            {
                MonoBehaviour mb = _scratchPortalBehaviours[i];
                if (mb == _portalTintEffect) tintIdx = i;
                else if (mb is WaterscapeVolumeOnCamera || mb is WaterSurfaceOnCamera || mb is SonarScreenFX) lastFxIdx = i;
            }
            _scratchPortalBehaviours.Clear();
            if (tintIdx >= 0 && lastFxIdx > tintIdx)
            {
                _portalTintEffect.enabled = false;
                Destroy(_portalTintEffect);
                _portalTintEffect = OceanPortalCamera.gameObject.AddComponent<OceanPortalTintEffect>();
                _portalTintEffect.enabled = true;
            }
        }

        private IEnumerator CaptureInitialPanorama()
        {
            yield return null;
            yield return CapturePanoramaOverFrames(true);
            _initialPanorama = null;
        }

        internal IEnumerator CaptureDiagnosticPanorama()
        {
            if (_initialPanorama != null)
            {
                StopCoroutine(_initialPanorama);
                _initialPanorama = null;
            }
            yield return CapturePanoramaOverFrames(false);
        }

        private void BeginPanoramaReadback()
        {
            _lastGpuMinDist = _lastRawGpuMinDist = _lastRayMinDist = MaxSonarRangeMeters;
            _gpuDepthGammaCorrected = false;
            _captureDepthFound = false;
        }

        private IEnumerator CapturePanoramaOverFrames(bool background)
        {
            if (!_pipelineInitialized) SetupARPanoramicPipeline();
            if (!ARPanoramicCamera) yield break;
            BeginPanoramaReadback();
            for (int face = 0; face < FaceCount; face++)
            {
                if (background && _isShowingLivePortalFeed) yield break;
                RefreshSubRendererCache();
                HideSubRenderersForCapture();
                try { CaptureSingleFaceInternal(face); }
                finally { RestoreSubRenderersAfterCapture(); }
                yield return null;
            }
            var stats = new PanoramaStats { Min = MaxSonarRangeMeters };
            for (int row = 0; row < CompositeSize; row += 32)
            {
                if (background && _isShowingLivePortalFeed) yield break;
                int end = Mathf.Min(row + 32, CompositeSize);
                Composite2xColorToSonarRange(row, end, end == CompositeSize, ref stats);
                if (end != CompositeSize) yield return null;
            }
            PresentPanorama();
        }

        public void RenderARFrameNow()
        {
            if (_scheduledPassOpen || _manualPortalCapture) return;
            if (_initialPanorama != null)
            {
                StopCoroutine(_initialPanorama);
                _initialPanorama = null;
            }
            StopScheduledPass();
            if (!_pipelineInitialized) SetupARPanoramicPipeline();
            if (ARPanoramicCamera == null) return;

            try
            {
                BeginPanoramaReadback();
                RefreshSubRendererCache(force: true);
                HideSubRenderersForCapture();
                try
                {
                    for (int f = 0; f < FaceCount; f++)
                    {
                        CaptureSingleFaceInternal(f);
                    }
                }
                finally
                {
                    RestoreSubRenderersAfterCapture();
                }

                Composite2xColorToSonarTexture();
                PresentPanorama();
                string gpuMode = _gpuDepthGammaCorrected ? "GammaCorrected" : "Linear";
                Debug.Log($"[AlfaAR2X] Full 768x768 6-face render (FOV={FovMultiplier:F1}x, MaxRange={MaxSonarRangeMeters:F0}m, GpuMode={gpuMode}): RawGpuMin={_lastRawGpuMinDist:F1}m, GpuMin={_lastGpuMinDist:F1}m, RayMin={_lastRayMinDist:F1}m | MinDist={LastMinDistanceMeters:F1}m, MedDist={LastMedianDistanceMeters:F1}m, MaxDist={LastMaxDistanceMeters:F1}m | Color={LastFullColorPixelRatio * 100f:F1}%, Grad={LastGradientPixelRatio * 100f:F1}%, MonoSonar={LastMonochromeSonarPixelRatio * 100f:F1}%");
            }
            catch
            {
                // Safe guard if called before rendering pipeline is ready
            }
        }

        private void PresentPanorama()
        {
            if (_domeMesh != null && _azimuthalDomeUVs != null)
            {
                _domeMesh.uv = _azimuthalDomeUVs;
                _portalPerspectiveUvsValid = false;
            }
            if (_arDomeRuntimeMaterial != null && _arCompositeTexture != null)
            {
                _arDomeRuntimeMaterial.mainTexture = _arCompositeTexture;
                if (_arDomeRuntimeMaterial.HasProperty("_MainTex")) _arDomeRuntimeMaterial.SetTexture("_MainTex", _arCompositeTexture);
            }
            ARRenderTexture = _faceColorRT;
            _isShowingLivePortalFeed = false;
            IsARDomeActive = true;
            UpdateARDomeShaderTint();
            HasValidDepthSonarData = _captureDepthFound;
            LastPanoramaUsedSonar = _lastFaceSonar;
            PanoramaRevision++;
        }

        private void RefreshSubRendererCache(bool force = false)
        {
            int constructableCount = (_sub != null && _sub.InteriorController != null && _sub.InteriorController.InteriorConstructablesRoot != null)
                ? _sub.InteriorController.InteriorConstructablesRoot.childCount
                : 0;
            if (force ||
                _cachedSubRenderers == null ||
                _cachedSubRenderers.Length == 0 ||
                constructableCount != _lastCachedConstructableCount ||
                Time.unscaledTime >= _nextRendererCacheRefreshTime)
            {
                _cachedSubRenderers = GetComponentsInChildren<Renderer>(true);
                _portalVisibility?.Rebuild(_cachedSubRenderers);
                _cachedSubWorldCanvases = GetComponentsInChildren<Canvas>(true);
                CachePortalCanvasNodes();
                _lastCachedConstructableCount = constructableCount;
                _nextRendererCacheRefreshTime = Time.unscaledTime + 1.0f;
            }
        }

        private void HidePlayerRenderersForPortalCapture()
        {
            _tempHiddenPlayerRenderers.Clear();
            Player p = Player.main;
            if (p != null)
            {
                _scratchRendererQuery.Clear();
                p.GetComponentsInChildren(false, _scratchRendererQuery);
                for (int i = 0; i < _scratchRendererQuery.Count; i++)
                {
                    Renderer r = _scratchRendererQuery[i];
                    if (r != null && r.enabled)
                    {
                        _tempHiddenPlayerRenderers.Add(r);
                        r.enabled = false;
                    }
                }
                _scratchRendererQuery.Clear();
            }

            try
            {
                GameObject held = Inventory.main != null ? Inventory.main.GetHeldObject() : null;
                if (held != null && (p == null || !held.transform.IsChildOf(p.transform)))
                {
                    _scratchRendererQuery.Clear();
                    held.GetComponentsInChildren(false, _scratchRendererQuery);
                    for (int i = 0; i < _scratchRendererQuery.Count; i++)
                    {
                        Renderer r = _scratchRendererQuery[i];
                        if (r != null && r.enabled)
                        {
                            _tempHiddenPlayerRenderers.Add(r);
                            r.enabled = false;
                        }
                    }
                    _scratchRendererQuery.Clear();
                }
            }
            catch { }
        }

        private void RestorePlayerRenderersAfterPortalCapture()
        {
            for (int i = 0; i < _tempHiddenPlayerRenderers.Count; i++)
            {
                Renderer r = _tempHiddenPlayerRenderers[i];
                if (r != null) r.enabled = true;
            }
            _tempHiddenPlayerRenderers.Clear();
        }

        // Route world UI to the camera's culled layer during the synchronous ocean draw.
        // This keeps the UI mesh batches alive instead of rebuilding every canvas.
        private void CachePortalCanvasNodes()
        {
            _portalUiNodes.Clear();
            _portalUiSeen.Clear();
            _portalFallbackCanvases.Clear();
            foreach (var canvas in _cachedSubWorldCanvases)
            {
                if (!canvas || canvas.renderMode != RenderMode.WorldSpace) continue;
                canvas.GetComponentsInChildren(true, _portalGraphics);
                bool hasPhysics = canvas.GetComponent<Collider>() || canvas.GetComponent<Rigidbody>();
                foreach (var graphic in _portalGraphics)
                    if (graphic && (graphic.GetComponent<Collider>() || graphic.GetComponent<Rigidbody>()))
                    { hasPhysics = true; break; }
                if (hasPhysics)
                {
                    _portalFallbackCanvases.Add(canvas);
                    continue;
                }
                if (_portalUiSeen.Add(canvas.gameObject)) _portalUiNodes.Add(canvas.gameObject);
                foreach (var graphic in _portalGraphics)
                    if (graphic && _portalUiSeen.Add(graphic.gameObject)) _portalUiNodes.Add(graphic.gameObject);
            }
        }

        private void HideSubRenderersForCapture() => HideCaptureRenderers(_cachedSubRenderers, false);

        private void HideSubRenderersForPortalCapture() => HideCaptureRenderers(_portalVisibility?.Fallback ?? _cachedSubRenderers, true);

        private void HideCaptureRenderers(Renderer[] renderers, bool portal)
        {
            // Keep the renderer registered; unregistering/re-registering every MeshRenderer
            // during a synchronous portal draw also invalidates the main camera's render state.
            _captureHidden.Clear();
            foreach (Renderer renderer in renderers)
            {
                if (!renderer || !renderer.enabled || renderer.forceRenderingOff) continue;
                renderer.forceRenderingOff = true;
                _captureHidden.Add(renderer);
            }
            _captureHiddenCanvases.Clear();
            _portalUiLayers.Clear();
            if (portal)
            {
                foreach (var node in _portalUiNodes)
                {
                    int prior = node ? node.layer : -1;
                    _portalUiLayers.Add(prior);
                    if (prior >= 0 && prior != LayerID.Player) node.layer = LayerID.Player;
                }
            }
            IReadOnlyList<Canvas> canvases = portal ? (IReadOnlyList<Canvas>)_portalFallbackCanvases : _cachedSubWorldCanvases;
            foreach (Canvas canvas in canvases)
            {
                if (!canvas || !canvas.enabled || canvas.renderMode != RenderMode.WorldSpace) continue;
                canvas.enabled = false;
                _captureHiddenCanvases.Add(canvas);
            }
        }

        private void RestoreSubRenderersAfterCapture()
        {
            foreach (Renderer renderer in _captureHidden)
                if (renderer) renderer.forceRenderingOff = false;
            foreach (Canvas canvas in _captureHiddenCanvases)
                if (canvas) canvas.enabled = true;
            for (int i = 0; i < _portalUiLayers.Count; i++)
            {
                int prior = _portalUiLayers[i];
                if (prior >= 0 && prior != LayerID.Player && _portalUiNodes[i])
                    _portalUiNodes[i].layer = prior;
            }
            _portalUiLayers.Clear();
            _captureHidden.Clear();
            _captureHiddenCanvases.Clear();
        }

        private void SampleLiveBiomeSwimmerWaterFog(out Color midFog, out Color zenithFog, out Color abyssFog, out float fogDensity, out float fogStartDist)
        {
            float sunScalar = 1.0f;
            try
            {
                if (DayNightCycle.main != null)
                    sunScalar = Mathf.Clamp(DayNightCycle.main.GetLightScalar(), 0.16f, 1.0f);
            }
            catch { }

            // Natural 4546B sunlit underwater swimmer fog defaults (Grassy Plateaus / Safe Shallows turquoise-azure)
            Color scatter = new Color(0.14f, 0.44f, 0.58f, 1f);
            float murk = 0.45f;
            fogStartDist = 4.0f;

            try
            {
                if (WaterBiomeManager.main != null)
                {
                    Vector3 samplePos = ARPanoramicCamera != null ? ARPanoramicCamera.transform.position : transform.position;
                    if (WaterBiomeManager.main.GetSettings(samplePos, false, out WaterscapeVolume.Settings ws))
                    {
                        Color sc = ws.scatteringColor;
                        float scMax = Mathf.Max(sc.r, Mathf.Max(sc.g, sc.b));
                        if (scMax > 0.05f)
                        {
                            // Keep natural biome hue while preventing blown-out white or pitch-black extremes
                            scatter = new Color(
                                Mathf.Clamp(sc.r, 0.04f, 0.45f),
                                Mathf.Clamp(sc.g, 0.18f, 0.68f),
                                Mathf.Clamp(sc.b, 0.28f, 0.78f),
                                1f);
                        }
                        murk = Mathf.Clamp(ws.murkiness, 0.15f, 1.40f);
                        fogStartDist = Mathf.Clamp(ws.startDistance, 2.0f, 10.0f);
                    }
                }
            }
            catch { }

            // Scale biome water scatter cleanly with depth (deeper = cooler/moodier) & live DayNightCycle sunlight
            float depthM = Mathf.Max(0f, -(ARPanoramicCamera != null ? ARPanoramicCamera.transform.position.y : transform.position.y));
            float depthAtten = Mathf.Clamp(1.0f - (depthM / 420f) * 0.55f, 0.32f, 1.0f);
            float lightMult = Mathf.Lerp(0.24f, 1.08f, sunScalar) * depthAtten;

            midFog = new Color(
                Mathf.Clamp01(scatter.r * lightMult),
                Mathf.Clamp01(scatter.g * lightMult),
                Mathf.Clamp01(scatter.b * lightMult),
                1f);
            zenithFog = new Color(
                Mathf.Clamp01(midFog.r * 1.45f + 0.06f * lightMult),
                Mathf.Clamp01(midFog.g * 1.38f + 0.14f * lightMult),
                Mathf.Clamp01(midFog.b * 1.28f + 0.16f * lightMult),
                1f);
            abyssFog = new Color(
                Mathf.Clamp01(midFog.r * 0.45f),
                Mathf.Clamp01(midFog.g * 0.58f),
                Mathf.Clamp01(midFog.b * 0.72f),
                1f);

            // Finite human swimmer visibility attenuation (~55-105m, crisp Subnautica Grassy Plateaus clarity, NEVER infinite!)
            fogDensity = Mathf.Clamp(0.011f + murk * 0.008f, 0.012f, 0.024f);
        }

        private void CaptureSingleFaceInternal(int faceIndex, bool skipDepthNormalsPass = false)
        {
            SampleLiveBiomeSwimmerWaterFog(out Color midFog, out _, out _, out _, out _);

            bool sonarFxActive = (_sub == null || _sub.HasPower) && IsSonarPulseActive && !_silentRunningTint;
            _lastFaceSonar = sonarFxActive;
            AlfaExternalCameras.SyncNativeWaterComponentsToCamera(ARPanoramicCamera);
            AlfaExternalCameras.SyncCyclopsSonarFxToCamera(ARPanoramicCamera, sonarFxActive, SonarPulseProgress);
            WaterscapeVolumeOnCamera wvc = ARPanoramicCamera.GetComponent<WaterscapeVolumeOnCamera>();
            WaterSurfaceOnCamera wsc = ARPanoramicCamera.GetComponent<WaterSurfaceOnCamera>();
            ARPanoramicCamera.clearFlags = CameraClearFlags.SolidColor;
            ARPanoramicCamera.backgroundColor = midFog;

            ARPanoramicCamera.transform.localRotation = FaceLocalRotations[faceIndex];
            ARPanoramicCamera.fieldOfView = 90f;
            ARPanoramicCamera.aspect = 1.0f;
            // USER-FIX-69 + NEXT-46: Finite human swimmer optical clip range, extended during Cyclops sonar sweep!
            ARPanoramicCamera.farClipPlane = sonarFxActive
                ? Mathf.Max(SwimmerVisibilityMeters + 25f, 450f)
                : Mathf.Max(SwimmerVisibilityMeters + 25f, 110f);

            RenderTexture prevActive = RenderTexture.active;

            // 1. Capture live Full-Color optical face using Subnautica's native WaterscapeVolumeOnCamera GPU pipeline!
            // Force WaterscapeVolume.fogEnabled & RenderSettings.fog temporarily so interior dry state NEVER turns ocean sky pitch-black!
            WaterscapeVolume wsVol = GetWaterscapeVolume();
            bool prevWsFog = wsVol != null && wsVol.fogEnabled;
            bool prevRenderFog = RenderSettings.fog;
            if (wsVol != null) wsVol.fogEnabled = true;
            RenderSettings.fog = true;
            if (wvc != null) { wvc.enabled = true; wvc.visible = true; }
            if (wsc != null) wsc.enabled = true;
            ARPanoramicCamera.targetTexture = _faceColorRT;
            try
            {
                ARPanoramicCamera.Render();
            }
            finally
            {
                try { Shader.SetGlobalFloat("_SonarPingDistance", 0f); } catch { }
                if (wvc != null) wvc.enabled = false;
                if (wsc != null) wsc.enabled = false;
                if (wsVol != null) wsVol.fogEnabled = prevWsFog;
                RenderSettings.fog = prevRenderFog;
            }
            RenderTexture.active = _faceColorRT;
            _faceColorReadTex.ReadPixels(new Rect(0, 0, FaceColorSize, FaceColorSize), 0, 0, false);
            Color32[] colPixels = _faceColorReadTex.GetPixels32();
            Array.Copy(colPixels, _faceColorBuffers[faceIndex], _faceColorBuffers[faceIndex].Length);

            // 2. Capture meter-accurate 36x36 Physics.RaycastNonAlloc TERRAIN-ONLY bathymetry sweep FIRST
            // (GI2-14 / VIS17-02a: skip submarine, Reefbacks, and all dynamic/living fauna so coarse ray cells NEVER stamp
            // dark quads onto mid-water creatures — while static Voxeland seabed hills & red-grass terrain render razor-sharp!)
            Vector3 worldOrigin = ARPanoramicCamera.transform.position;
            Vector3[] localDirs = _faceRayLocalDirs[faceIndex];
            float[] rayDists = _faceRayDistMeters[faceIndex];
            float[] rayNdotV = _faceRayNdotV[faceIndex];
            int hitCount = 0;

            int mask = ~((1 << LayerID.Player) | (1 << LayerID.Trigger) | (1 << LayerID.Useable));

            for (int i = 0; i < localDirs.Length; i++)
            {
                Vector3 wDir = transform.TransformDirection(localDirs[i]);
                int nHits = Physics.RaycastNonAlloc(worldOrigin, wDir, _rayHitBuffer, MaxSonarRangeMeters, mask, QueryTriggerInteraction.Ignore);
                float bestDist = MaxSonarRangeMeters;
                float bestNdotV = 1f;

                for (int h = 0; h < nHits; h++)
                {
                    RaycastHit rh = _rayHitBuffer[h];
                    if (rh.collider == null || rh.transform == null || rh.transform.IsChildOf(transform)) continue;
                    if (rh.distance < 3.0f) continue; // Skip any residual sub skin overlap
                    if (rh.rigidbody != null && !rh.rigidbody.isKinematic) continue;
                    if (rh.collider.GetComponentInParent<Creature>() != null || rh.collider.GetComponentInParent<LiveMixin>() != null) continue;
                    if (rh.distance < bestDist)
                    {
                        bestDist = rh.distance;
                        bestNdotV = Mathf.Abs(Vector3.Dot(rh.normal, -wDir));
                    }
                }

                rayDists[i] = bestDist;
                rayNdotV[i] = bestNdotV;
                if (bestDist < MaxSonarRangeMeters * 0.99f)
                {
                    hitCount++;
                    if (bestDist < _lastRayMinDist) _lastRayMinDist = bestDist;
                }
            }

            // GI2-31(a) + GI2-35: Dual-pass zero-alloc 3x3 Gaussian-weighted bilateral smoothing on terrain ray distances (<0.04ms)
            // so 36x36 red-grass hillsides feather silky-smooth across the 58..115m color-to-sonar transition (0 staircase blocks!)
            if (hitCount > 0)
            {
                float farCut = MaxSonarRangeMeters * 0.96f;
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int y = 0; y < RayGridSize; y++)
                    {
                        int y0 = y > 0 ? y - 1 : 0;
                        int y1 = y < RayGridSize - 1 ? y + 1 : RayGridSize - 1;
                        for (int x = 0; x < RayGridSize; x++)
                        {
                            int idx = y * RayGridSize + x;
                            float center = rayDists[idx];
                            if (center >= farCut)
                            {
                                _raySmoothScratch[idx] = center;
                                continue;
                            }
                            int x0 = x > 0 ? x - 1 : 0;
                            int x1 = x < RayGridSize - 1 ? x + 1 : RayGridSize - 1;
                            float sum = center * 4f;
                            float wSum = 4f;
                            for (int ny = y0; ny <= y1; ny++)
                            {
                                int row = ny * RayGridSize;
                                for (int nx = x0; nx <= x1; nx++)
                                {
                                    if (nx == x && ny == y) continue;
                                    float nd = rayDists[row + nx];
                                    if (nd < farCut && Mathf.Abs(nd - center) < 32f)
                                    {
                                        float w = (nx == x || ny == y) ? 2f : 1f;
                                        sum += nd * w;
                                        wSum += w;
                                    }
                                }
                            }
                            _raySmoothScratch[idx] = sum / wSum;
                        }
                    }
                    Array.Copy(_raySmoothScratch, rayDists, rayDists.Length);
                }
            }

            // 3. Capture GPU DepthNormals face using HDR Float RT (skipped during fast incremental live ticks -> 0 GetPixels() GC & 0 extra GPU flush!)
            bool gpuValid = false;
            if (!skipDepthNormalsPass && _depthNormalsShader != null)
            {
                ARPanoramicCamera.allowHDR = (_faceDepthRT.format == RenderTextureFormat.ARGBFloat || _faceDepthRT.format == RenderTextureFormat.ARGBHalf);
                ARPanoramicCamera.targetTexture = _faceDepthRT;
                ARPanoramicCamera.clearFlags = CameraClearFlags.SolidColor;
                ARPanoramicCamera.backgroundColor = new Color(0.5f, 0.5f, 1.0f, 1.0f);
                ARPanoramicCamera.RenderWithShader(_depthNormalsShader, "RenderType");
                ARPanoramicCamera.allowHDR = false;
                ARPanoramicCamera.backgroundColor = new Color(0.02f, 0.14f, 0.24f, 1f);

                RenderTexture.active = _faceDepthRT;
                _faceDepthReadTex.ReadPixels(new Rect(0, 0, FaceDepthSize, FaceDepthSize), 0, 0, false);
                Color[] dnPixels = _faceDepthReadTex.GetPixels();
                float[] dstDepth = _faceGpuDepthMeters[faceIndex];
                float[] dstNdotV = _faceGpuNdotV[faceIndex];

                // Self-calibrate linear vs gamma-warped GPU depth against co-located PhysX raycast hits
                int matchedSamples = 0;
                float sumErrLinear = 0f;
                float sumErrGamma = 0f;
                for (int ry = 0; ry < RayGridSize; ry++)
                {
                    int py = Mathf.Clamp(Mathf.RoundToInt(((ry + 0.5f) / RayGridSize) * (FaceDepthSize - 1)), 0, FaceDepthSize - 1);
                    for (int rx = 0; rx < RayGridSize; rx++)
                    {
                        float rDist = rayDists[ry * RayGridSize + rx];
                        if (rDist < 5f || rDist > MaxSonarRangeMeters * 0.75f) continue;

                        int px = Mathf.Clamp(Mathf.RoundToInt(((rx + 0.5f) / RayGridSize) * (FaceDepthSize - 1)), 0, FaceDepthSize - 1);
                        Color rp = dnPixels[py * FaceDepthSize + px];
                        float rawLin01 = Mathf.Clamp01(rp.b + rp.a * (1f / 255f));
                        if (rawLin01 <= 0.004f || rawLin01 >= 0.990f) continue;

                        float dLinear = rawLin01 * MaxSonarRangeMeters;
                        float dGamma = Mathf.GammaToLinearSpace(Mathf.Clamp01(rp.b)) * MaxSonarRangeMeters;
                        sumErrLinear += Mathf.Abs(dLinear - rDist);
                        sumErrGamma += Mathf.Abs(dGamma - rDist);
                        matchedSamples++;
                    }
                }

                bool useGammaFix = _gpuDepthGammaCorrected;
                if (matchedSamples >= 6)
                {
                    useGammaFix = (sumErrGamma < sumErrLinear * 0.45f);
                    if (useGammaFix) _gpuDepthGammaCorrected = true;
                }

                int validCount = 0;
                for (int i = 0; i < dnPixels.Length; i++)
                {
                    Color p = dnPixels[i];
                    float rawDepth01 = Mathf.Clamp01(p.b + p.a * (1f / 255f));
                    if (rawDepth01 > 0.004f && rawDepth01 < 0.992f)
                    {
                        float rawMeters = rawDepth01 * MaxSonarRangeMeters;
                        if (rawMeters < _lastRawGpuMinDist) _lastRawGpuMinDist = rawMeters;

                        float depth01 = useGammaFix
                            ? Mathf.GammaToLinearSpace(Mathf.Clamp01(p.b))
                            : rawDepth01;
                        float dMeters = depth01 * MaxSonarRangeMeters;
                        dstDepth[i] = dMeters;
                        if (dMeters < _lastGpuMinDist) _lastGpuMinDist = dMeters;
                        // Decode view-space normal Z (grazing angle) from stereographic RG
                        float nx = p.r * 3.5554f - 1.7777f;
                        float ny = p.g * 3.5554f - 1.7777f;
                        float g = 2f / (nx * nx + ny * ny + 1f);
                        dstNdotV[i] = Mathf.Clamp01(Mathf.Abs(g - 1f));
                        validCount++;
                    }
                    else
                    {
                        dstDepth[i] = MaxSonarRangeMeters;
                        dstNdotV[i] = 1f;
                    }
                }
                gpuValid = validCount > 12;
            }
            _faceGpuDepthValid[faceIndex] = gpuValid;

            RenderTexture.active = prevActive;
            ARPanoramicCamera.targetTexture = null;

            if (gpuValid || hitCount > 0)
            {
                _captureDepthFound = true;
            }
        }

        /// <summary>
        /// Synthesizes the full crisp 768x768 Bilinear 2x Wide-Angle Hemispherical Composite Texture:
        ///   - d <= FullColorRangeMeters (55m): 100% vivid Full-Color live ocean feed (saturation & contrast boosted!)
        ///   - 55m < d < MonochromeSonarStartMeters (105m): smooth Hermite gradient transition
        ///   - d >= 105m (to 320m): crisp Monochrome Alterra Cyan-Blue AESA Sonar (depth relief + ridge edges + 25m contours)
        /// </summary>
        private void Composite2xColorToSonarTexture()
        {
            var stats = new PanoramaStats { Min = MaxSonarRangeMeters };
            Composite2xColorToSonarRange(0, CompositeSize, true, ref stats);
        }

        private struct PanoramaStats
        {
            internal int Disk, Near, Gradient, Far, Samples;
            internal float Min, Max, Sum;
        }

        private void Composite2xColorToSonarRange(int startRow, int endRow, bool uploadTexture, ref PanoramaStats stats)
        {
            if (_domeLut == null || _compositePixels == null || _arCompositeTexture == null) return;

            float colorEnd = Mathf.Max(5f, FullColorRangeMeters);
            float sonarStart = Mathf.Max(colorEnd + 5f, MonochromeSonarStartMeters);
            float invBand = 1f / (sonarStart - colorEnd);
            float farThreshold = MaxSonarRangeMeters * 0.96f;

            // USER-FIX-69: Sample live Subnautica biome underwater swimmer water fog & finite attenuation!
            SampleLiveBiomeSwimmerWaterFog(out Color midFog, out Color zenithFog, out Color abyssFog, out float fogDensity, out float fogStartDist);
            float maxVisDist = Mathf.Max(45f, SwimmerVisibilityMeters);

            bool pulseActive = IsSonarPulseActive;
            float pulseRadius = pulseActive ? SonarPulseProgress * MaxSonarRangeMeters : -100f;
            bool powered = _sub == null || _sub.HasPower;
            bool silent = _silentRunningTint;

            // Active AESA Sonar Ping ring tint (ONLY visible when user explicitly triggers Sonar Pulse!)
            const float monoR = 0.08f;
            const float monoG = 0.86f;
            const float monoB = 1.00f;

            bool hasNativeGpuWater = ARPanoramicCamera != null && ARPanoramicCamera.GetComponent<WaterscapeVolumeOnCamera>() != null;

            int startIdx = Mathf.Clamp(startRow, 0, CompositeSize) * CompositeSize;
            int endIdx = Mathf.Clamp(endRow, 0, CompositeSize) * CompositeSize;

            for (int i = startIdx; i < endIdx; i++)
            {
                DomeLutEntry e = _domeLut[i];
                if (e.FaceIndex >= FaceCount)
                {
                    _compositePixels[i] = new Color32(4, 24, 42, 255);
                    continue;
                }

                stats.Disk++;
                int f = e.FaceIndex;
                Color32[] colBuf = _faceColorBuffers[f];

                // Smooth bilinear color sampling from 256x256 cubemap face (ZERO pixelation!)
                Color32 c00 = colBuf[e.ColorIdx00];
                Color32 c10 = colBuf[e.ColorIdx10];
                Color32 c01 = colBuf[e.ColorIdx01];
                Color32 c11 = colBuf[e.ColorIdx11];
                float cu = e.ColorFracU;
                float cv = e.ColorFracV;
                float iu = 1f - cu;
                float iv = 1f - cv;
                float w00 = iu * iv;
                float w10 = cu * iv;
                float w01 = iu * cv;
                float w11 = cu * cv;

                float cr = (c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11) * (1f / 255f);
                float cg = (c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11) * (1f / 255f);
                float cb = (c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11) * (1f / 255f);

                // GI2-01B: Pixel-exact 128x128 GPU DepthNormals fusion (NEVER smears coarse 20x20 ray hits onto empty ocean water!)
                float gpuDist = MaxSonarRangeMeters;
                float gpuNdotV = 1f;
                bool gpuHasFace = _faceGpuDepthValid[f];
                if (gpuHasFace)
                {
                    float[] gd = _faceGpuDepthMeters[f];
                    float[] gn = _faceGpuNdotV[f];
                    float g00 = gd[e.DepthIdx00];
                    float g10 = gd[e.DepthIdx10];
                    float g01 = gd[e.DepthIdx01];
                    float g11 = gd[e.DepthIdx11];
                    if (g00 < farThreshold && g10 < farThreshold && g01 < farThreshold && g11 < farThreshold)
                    {
                        float du = e.DepthFracU;
                        float dv = e.DepthFracV;
                        gpuDist = Mathf.Lerp(Mathf.Lerp(g00, g10, du), Mathf.Lerp(g01, g11, du), dv);
                        gpuNdotV = Mathf.Lerp(
                            Mathf.Lerp(gn[e.DepthIdx00], gn[e.DepthIdx10], du),
                            Mathf.Lerp(gn[e.DepthIdx01], gn[e.DepthIdx11], du),
                            dv);
                    }
                    else
                    {
                        // Razor-sharp silhouette boundary: use nearest pixel instead of smearing object depth onto empty water!
                        int nearIdx = (e.DepthFracU < 0.5f)
                            ? (e.DepthFracV < 0.5f ? e.DepthIdx00 : e.DepthIdx01)
                            : (e.DepthFracV < 0.5f ? e.DepthIdx10 : e.DepthIdx11);
                        gpuDist = gd[nearIdx];
                        gpuNdotV = gn[nearIdx];
                    }
                }

                float[] rDists = _faceRayDistMeters[f];
                float r00 = rDists[e.RayGridIdx00];
                float r10 = rDists[e.RayGridIdx10];
                float r01 = rDists[e.RayGridIdx01];
                float r11 = rDists[e.RayGridIdx11];
                float[] rNv = _faceRayNdotV[f];
                bool h00 = r00 < farThreshold;
                bool h10 = r10 < farThreshold;
                bool h01 = r01 < farThreshold;
                bool h11 = r11 < farThreshold;
                bool rayCellSolidTerrain = (h00 && h10 && h01 && h11);
                float rayDist = MaxSonarRangeMeters;
                float rayNdotV = 1f;

                if (rayCellSolidTerrain)
                {
                    rayDist = Mathf.Lerp(Mathf.Lerp(r00, r10, e.RayFracU), Mathf.Lerp(r01, r11, e.RayFracU), e.RayFracV);
                    rayNdotV = Mathf.Lerp(
                        Mathf.Lerp(rNv[e.RayGridIdx00], rNv[e.RayGridIdx10], e.RayFracU),
                        Mathf.Lerp(rNv[e.RayGridIdx01], rNv[e.RayGridIdx11], e.RayFracU),
                        e.RayFracV);
                }
                else
                {
                    // GI2-14 + GI2-35: On static terrain-only 36x36 grid, bilinearly blend valid terrain corners when >=3
                    // corners hit continuous seabed (eliminating nearest-neighbor square staircase steps on hillside crests!)
                    int hitCorners = (h00 ? 1 : 0) + (h10 ? 1 : 0) + (h01 ? 1 : 0) + (h11 ? 1 : 0);
                    if (hitCorners >= 3)
                    {
                        float ru = e.RayFracU;
                        float rv = e.RayFracV;
                        float riu = 1f - ru;
                        float riv = 1f - rv;
                        float wSum = 0f;
                        float dSum = 0f;
                        float nSum = 0f;
                        if (h00) { float w = riu * riv; wSum += w; dSum += r00 * w; nSum += rNv[e.RayGridIdx00] * w; }
                        if (h10) { float w = ru * riv;  wSum += w; dSum += r10 * w; nSum += rNv[e.RayGridIdx10] * w; }
                        if (h01) { float w = riu * rv;  wSum += w; dSum += r01 * w; nSum += rNv[e.RayGridIdx01] * w; }
                        if (h11) { float w = ru * rv;   wSum += w; dSum += r11 * w; nSum += rNv[e.RayGridIdx11] * w; }
                        if (wSum > 0.35f)
                        {
                            rayCellSolidTerrain = true;
                            rayDist = dSum / wSum;
                            rayNdotV = nSum / wSum;
                        }
                    }
                }

                float dist;
                float ndotv;
                if (gpuDist < farThreshold)
                {
                    // Pixel-exact 128x128 hit on creature, coral, kelp, or rock!
                    dist = (rayCellSolidTerrain && rayDist < gpuDist) ? rayDist : gpuDist;
                    ndotv = (rayCellSolidTerrain && rayDist < gpuDist) ? rayNdotV : gpuNdotV;
                }
                else if (rayCellSolidTerrain)
                {
                    // Continuous solid seabed terrain (all 4 ray cell corners hit seabed -> zero floating-creature square halo!)
                    dist = rayDist;
                    ndotv = rayNdotV;
                }
                else
                {
                    // Confirmed empty open ocean water -> crisp monochrome sonar backdrop with 0.00% black square halo!
                    dist = MaxSonarRangeMeters;
                    ndotv = 1f;
                }

                if (dist < farThreshold)
                {
                    if (dist < stats.Min) stats.Min = dist;
                    if (dist > stats.Max) stats.Max = dist;
                    stats.Sum += dist;
                    stats.Samples++;
                }

                // USER-FIX-69: 100% REAL LIVE NATURAL SWIMMER-VIEW OCEAN CAMERA WITH FINITE UNDERWATER WATER FOG!
                // Compute natural vertical underwater water-column color (sunlit turquoise zenith -> biome mid-water -> deep abyss)
                float dirY = e.DirY;
                float fogR, fogG, fogB;
                if (dirY >= 0f)
                {
                    float zt = dirY * dirY * (3f - 2f * dirY);
                    fogR = Mathf.Lerp(midFog.r, zenithFog.r, zt);
                    fogG = Mathf.Lerp(midFog.g, zenithFog.g, zt);
                    fogB = Mathf.Lerp(midFog.b, zenithFog.b, zt);
                }
                else
                {
                    float ad = -dirY;
                    float at = ad * ad * (3f - 2f * ad);
                    fogR = Mathf.Lerp(midFog.r, abyssFog.r, at);
                    fogG = Mathf.Lerp(midFog.g, abyssFog.g, at);
                    fogB = Mathf.Lerp(midFog.b, abyssFog.b, at);
                }

                // Natural swimmer optical color (rich Subnautica underwater saturation, zero monochrome cyan wireframe!)
                float optLum = cr * 0.299f + cg * 0.587f + cb * 0.114f;
                float satBoost = 1.18f;
                float natR = Mathf.Clamp01((optLum + (cr - optLum) * satBoost) * 1.12f);
                float natG = Mathf.Clamp01((optLum + (cg - optLum) * satBoost) * 1.10f);
                float natB = Mathf.Clamp01((optLum + (cb - optLum) * satBoost) * 1.08f);

                float outR, outG, outB;
                if (hasNativeGpuWater)
                {
                    // Preserve 100% genuine Subnautica WaterscapeVolumeOnCamera GPU pixel colors without synthetic fog wash-out!
                    outR = cr;
                    outG = cg;
                    outB = cb;
                    if (dist < colorEnd) stats.Near++;
                    else if (dist < maxVisDist) stats.Gradient++;
                    else stats.Far++;
                }
                else if (dist < maxVisDist)
                {
                    // Physical Beer-Lambert exponential underwater fog matching a real swimming player (~55-105m finite visibility!)
                    float dEff = Mathf.Max(0f, dist - fogStartDist);
                    float trans = Mathf.Exp(-fogDensity * dEff);
                    // Smooth finite horizon rolloff so distant ridges dissolve organically into biome water fog (NEVER infinite view!)
                    float horizonFade = 1f - Mathf.SmoothStep(maxVisDist * 0.65f, maxVisDist, dist);
                    trans *= horizonFade;

                    // Subtle underwater red-channel absorption (red light attenuates faster underwater than blue/green!)
                    float redTrans = trans * Mathf.Exp(-0.010f * dEff);
                    float grnTrans = trans * Mathf.Exp(-0.0025f * dEff);

                    outR = Mathf.Lerp(fogR, natR, redTrans);
                    outG = Mathf.Lerp(fogG, natG, grnTrans);
                    outB = Mathf.Lerp(fogB, natB, trans);

                    // #520 AR2X-01: Count clearly visible natural underwater terrain/creature pixels toward FullColor/Grad cleanly
                    if (trans > 0.22f) stats.Near++;
                    else if (trans > 0.04f) stats.Gradient++;
                    else stats.Far++;
                }
                else
                {
                    // Open ocean water beyond swimmer visibility range: preserve sunlit sky/surface shafts lightly blended into biome water fog
                    float skyPreserve = dirY > 0.15f ? Mathf.SmoothStep(0.15f, 0.85f, dirY) * 0.44f : 0.08f;
                    outR = Mathf.Lerp(fogR, natR, skyPreserve);
                    outG = Mathf.Lerp(fogG, natG, skyPreserve);
                    outB = Mathf.Lerp(fogB, natB, skyPreserve);
                    if (skyPreserve > 0.20f) stats.Near++;
                    else stats.Far++;
                }

                // [B2-01 + B1-06] Deep-abyss (>180m) & active AESA Sonar Pulse true normal-grazing terrain contour relief + rim vignette
                if (dist < farThreshold)
                {
                    float grazing = Mathf.Clamp01(1f - ndotv);
                    float contourLine = Mathf.Abs((dist % 25f) - 12.5f) < 0.85f ? 0.25f : 0f;
                    float depthNow = Mathf.Max(0f, -transform.position.y);
                    float abyssEdgeWeight = depthNow > 180f ? Mathf.InverseLerp(180f, 380f, depthNow) * 0.34f : 0f;
                    if (pulseActive)
                    {
                        float dPulse = Mathf.Abs(dist - pulseRadius);
                        if (dPulse < 9f)
                        {
                            float pw = 1f - (dPulse / 9f);
                            float ringGlow = pw * pw * 0.72f + grazing * pw * 0.38f;
                            outR = Mathf.Clamp01(outR + monoR * ringGlow);
                            outG = Mathf.Clamp01(outG + monoG * ringGlow);
                            outB = Mathf.Clamp01(outB + monoB * ringGlow);
                        }
                    }
                    if (abyssEdgeWeight > 0.01f)
                    {
                        float edgeGlow = (grazing * grazing * 0.85f + contourLine) * abyssEdgeWeight;
                        outR = Mathf.Clamp01(outR + monoR * edgeGlow);
                        outG = Mathf.Clamp01(outG + monoG * edgeGlow);
                        outB = Mathf.Clamp01(outB + monoB * edgeGlow);
                    }
                }

                if (e.RNorm > 0.78f)
                {
                    float vig = 1f - Mathf.SmoothStep(0.78f, 1.0f, e.RNorm) * 0.22f;
                    outR *= vig;
                    outG *= vig;
                    outB *= vig;
                }

                // Unpowered dimming directly in composite texture (Unlit/Texture has no _Color)
                if (!powered)
                {
                    outR *= 0.03f;
                    outG *= 0.06f;
                    outB *= 0.10f;
                }

                _compositePixels[i] = new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(outR * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(outG * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(outB * 255f), 0, 255),
                    255);
            }

            if (uploadTexture && stats.Disk > 0)
            {
                float inv = 1f / stats.Disk;
                LastFullColorPixelRatio = stats.Near * inv;
                LastGradientPixelRatio = stats.Gradient * inv;
                LastMonochromeSonarPixelRatio = stats.Far * inv;
                LastMinDistanceMeters = stats.Samples > 0 ? stats.Min : MaxSonarRangeMeters;
                LastMedianDistanceMeters = stats.Samples > 0 ? (stats.Sum / stats.Samples) : MaxSonarRangeMeters;
                LastMaxDistanceMeters = stats.Samples > 0 ? stats.Max : MaxSonarRangeMeters;
            }

            if (uploadTexture)
            {
                _arCompositeTexture.SetPixels32(_compositePixels);
                _arCompositeTexture.Apply(false, false);
                _lastCompositePowered = powered;
                _lastCompositeSilent = silent;
                _hasRenderedARComposite = true;
            }
        }

        private void UpdateSonarPulse(float dt)
        {
            if (_sonarPulseTimer <= 0f) return;

            _sonarPulseTimer -= dt;
            if (_sonarPulseTimer <= 0f)
            {
                _sonarPulseTimer = 0f;
                try { Shader.SetGlobalFloat("_SonarPingDistance", 0f); } catch { }
            }
            UpdateARDomeShaderTint();
        }

        public void CancelSonarPulseVisual()
        {
            _sonarPulseTimer = 0f;
            try { Shader.SetGlobalFloat("_SonarPingDistance", 0f); } catch { }
            UpdateARDomeShaderTint();
        }

        // ==================== PUBLIC API (Piloting, Chair, AESA Sonar & InGameTestHarness) ====================

        public void EnterPilotSeat()
        {
            RequestEnterPilotSeat();
        }

        public void RequestEnterPilotSeat()
        {
            RequestEnterPilotSeatFromDeck(PilotChairDeckMode.SphereCenter);
        }

        public void RequestEnterPilotSeatFromDeck(PilotChairDeckMode requestedDeck)
        {
            if (IsPlayerSeated || _seatEnterInProgress || !CanTogglePilotSeatNow) return;
            _seatEnterInProgress = true;
            _chairReturnParkPending = false;
            _seatToggleCooldownUntil = Time.unscaledTime + 0.50f;
            SetChairUseableCollidersEnabled(false);
            HolsterAndSuppressPlayerTools(true);
            ClearHandReticleSafe();
            _seatEnterCoroutine = StartCoroutine(EnterPilotSeatRoutine(requestedDeck));
        }

        private void SetChairUseableCollidersEnabled(bool enabled)
        {
            if (_pilotChairUseableCollider != null) _pilotChairUseableCollider.enabled = enabled;
            if (_upperBoardUseableCollider != null) _upperBoardUseableCollider.enabled = enabled;
            if (_lowerBoardUseableCollider != null) _lowerBoardUseableCollider.enabled = enabled;
        }

        private static void ClearHandReticleSafe()
        {
            try
            {
                if (HandReticle.main != null)
                {
                    HandReticle.main.SetText(HandReticle.TextType.Hand, string.Empty, false, GameInput.Button.None);
                    HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false, GameInput.Button.None);
                }
            }
            catch { }
        }

        private void LockPlayerMotorForChoreography(Player p)
        {
            if (p == null) return;
            HolsterAndSuppressPlayerTools(true);
            try
            {
                if (p.groundMotor != null)
                {
                    p.groundMotor.canControl = false;
                    CharacterController cc = p.groundMotor.GetComponent<CharacterController>();
                    if (cc != null && cc.enabled) cc.enabled = false;
                }
                if (p.playerController != null)
                {
                    p.playerController.inputEnabled = false;
                }
            }
            catch { }

            if (p.rigidBody != null)
            {
                if (!p.rigidBody.isKinematic)
                {
                    p.rigidBody.velocity = Vector3.zero;
                    p.rigidBody.angularVelocity = Vector3.zero;
                    p.rigidBody.isKinematic = true;
                }
                p.rigidBody.detectCollisions = false;
            }
        }

        private IEnumerator SmoothMovePlayerSubLocalRoutine(
            Player p,
            Vector3 startSubPos,
            Vector3 endSubPos,
            float startLocalYawDeg,
            float endLocalYawDeg,
            float duration,
            float startPitchDeg = 0f,
            float endPitchDeg = 0f)
        {
            if (p == null) yield break;
            float dur = Mathf.Max(0.02f, duration);
            float elapsed = 0f;
            while (elapsed < dur && p != null)
            {
                LockPlayerMotorForChoreography(p);
                elapsed += Mathf.Min(Time.deltaTime, 0.05f);
                float t = Mathf.Clamp01(elapsed / dur);
                float st = Mathf.SmoothStep(0f, 1f, t);

                Vector3 curLocal = Vector3.Lerp(startSubPos, endSubPos, st);
                float curYaw = Mathf.LerpAngle(startLocalYawDeg, endLocalYawDeg, st);
                float curPitch = Mathf.Lerp(startPitchDeg, endPitchDeg, st);
                p.transform.position = transform.TransformPoint(curLocal);
                ApplyWalkingFirstPersonWorldYawAndPitch(p, transform.eulerAngles.y + curYaw, curPitch);

                yield return null;
            }

            if (p != null)
            {
                p.transform.position = transform.TransformPoint(endSubPos);
                ApplyWalkingFirstPersonWorldYawAndPitch(p, transform.eulerAngles.y + endLocalYawDeg, endPitchDeg);
            }
        }

        /// <summary>
        /// [NEXT-37] Continuous zero-teleport Pilot Chair boarding sequence from EITHER deck:
        /// - Lower Deck: player walks smoothly into position -> chair descends to LowerDeckLocalY -> player sits -> chair rises to SphereCenterLocalY.
        /// - Upper Deck: chair rises to UpperDeckLocalY -> swivels 180° toward bridge gangway -> player walks & sits -> chair swivels 180° forward & descends into SphereCenterLocalY.
        /// </summary>
        private IEnumerator EnterPilotSeatRoutine(PilotChairDeckMode requestedDeck)
        {
            bool completedSeating = false;
            try
            {
                HolsterAndSuppressPlayerTools(true);
                yield return null;

                Player p = Player.main;
                if (IsPlayerSeated || _sub == null) yield break;

                BindBridgeReferences();
                if (_pilotChairSolidCollider != null) _pilotChairSolidCollider.enabled = false;
                SetChairUseableCollidersEnabled(false);
                ClearHandReticleSafe();
                _chairModeLockedByTest = false;
                _chairReturnParkPending = false;

                // Headless / screenshot instant path only when no live player walk is active
                if (p == null || AlfaSubController.SuppressHudForScreenshots)
                {
                    StartSmoothChairSwivel(0f, 0f);
                    StartSmoothChairElevation(SphereCenterLocalY, 0f);
                    EngageSeatedPilotState(p);
                    completedSeating = true;
                    yield break;
                }

                LockPlayerMotorForChoreography(p);
                Vector3 startLocalPos = transform.InverseTransformPoint(p.transform.position);
                GetCurrentFirstPersonWorldYawAndPitch(p, out float startWorldYaw, out float startPitch);
                float startLocalYaw = Mathf.DeltaAngle(transform.eulerAngles.y, startWorldYaw);

                PilotChairDeckMode boardDeck = (requestedDeck == PilotChairDeckMode.UpperDeck || requestedDeck == PilotChairDeckMode.LowerDeck)
                    ? requestedDeck
                    : (startLocalPos.y >= -0.35f ? PilotChairDeckMode.UpperDeck : PilotChairDeckMode.LowerDeck);

                if (boardDeck == PilotChairDeckMode.UpperDeck)
                {
                    // 1. Walk player smoothly to Upper Bridge Gangway boarding mark while chair elevates from below!
                    // Player.main origin is ~1.31m above boot soles -> Upper Deck (+0.06m) standing origin Y ≈ +1.38f.
                    float upperStandY = Mathf.Clamp(startLocalPos.y, 1.30f, 1.48f);
                    Vector3 gangwayReadyPos = new Vector3(0f, upperStandY, 21.52f);
                    float chairDistToUpper = PilotChairPivot != null ? Mathf.Abs(PilotChairPivot.localPosition.y - UpperDeckLocalY) : 0f;
                    float riseDur = chairDistToUpper > 0.08f ? 0.62f : 0.06f;

                    CurrentChairMode = PilotChairDeckMode.UpperDeck;
                    if (chairDistToUpper > 0.04f)
                    {
                        AlfaSubController.PlayFmodEventOneShot(
                            "event:/sub/cyclops/docking_doors_open",
                            PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                            0.38f);
                    }
                    StartSmoothChairSwivel(0f, Mathf.Min(0.25f, riseDur));
                    StartSmoothChairElevation(UpperDeckLocalY, riseDur);

                    float walkDur = Mathf.Clamp(Vector3.Distance(startLocalPos, gangwayReadyPos) / 3.4f, 0.06f, Mathf.Max(0.28f, riseDur));
                    yield return SmoothMovePlayerSubLocalRoutine(p, startLocalPos, gangwayReadyPos, startLocalYaw, 0f, walkDur, startPitch, 0f);

                    float waitRiseDeadline = Time.unscaledTime + riseDur + 0.25f;
                    while (_chairAnimActive && Time.unscaledTime < waitRiseDeadline)
                    {
                        LockPlayerMotorForChoreography(p);
                        p.transform.position = transform.TransformPoint(gangwayReadyPos);
                        ApplyWalkingFirstPersonWorldYawAndPitch(p, transform.eulerAngles.y, 0f);
                        yield return null;
                    }

                    // 2. Swivel Pilot Chair 180° to face the Bridge Gangway!
                    StartSmoothChairSwivel(180f, 0.36f);
                    float waitSwivelDeadline = Time.unscaledTime + 0.42f;
                    while (_chairSwivelAnimActive && Time.unscaledTime < waitSwivelDeadline)
                    {
                        LockPlayerMotorForChoreography(p);
                        p.transform.position = transform.TransformPoint(gangwayReadyPos);
                        ApplyWalkingFirstPersonWorldYawAndPitch(p, transform.eulerAngles.y, 0f);
                        yield return null;
                    }

                    // 3. Open gangway gate, walk forward onto the 180°-facing chair & sit down smoothly!
                    if (_gangwaySafetyGateCollider != null) _gangwaySafetyGateCollider.enabled = false;
                    Vector3 upperSeat180 = GetSeatSubLocalAnchor(UpperDeckLocalY, 180f);
                    yield return SmoothMovePlayerSubLocalRoutine(p, gangwayReadyPos, upperSeat180, 0f, 180f, 0.36f, 0f, 0f);

                    // 4. Engage seated pilot state, then swivel 180° -> 0° back forward while descending into AR Dome SphereCenter!
                    EngageSeatedPilotState(p);
                    completedSeating = true;

                    CurrentChairMode = PilotChairDeckMode.SphereCenter;
                    AlfaSubController.PlayFmodEventOneShot(
                        "event:/sub/cyclops/docking_doors_close",
                        PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                        0.45f);
                    StartSmoothChairSwivel(0f, 0.66f);
                    StartSmoothChairElevation(SphereCenterLocalY, 0.66f);

                    float settleDeadline = Time.unscaledTime + 0.72f;
                    while (IsPlayerSeated && (_chairAnimActive || _chairSwivelAnimActive) && Time.unscaledTime < settleDeadline)
                    {
                        yield return null;
                    }
                }
                else
                {
                    // Lower Deck Boarding:
                    // 1. Smoothly walk around airlock/chair if behind Z=22.45m, arriving at (0, standY, 23.08) facing chair (180°)!
                    // Lower Deck (-2.44m) standing origin Y ≈ -1.10f (1.31m above boot soles).
                    float lowerStandY = Mathf.Clamp(startLocalPos.y, -1.18f, -1.00f);
                    Vector3 curWalkStart = startLocalPos;
                    float curYaw = startLocalYaw;
                    float curPitch = startPitch;
                    if (startLocalPos.z < 22.45f && Mathf.Abs(startLocalPos.x) < 0.72f)
                    {
                        float sideSign = startLocalPos.x >= 0f ? 1f : -1f;
                        Vector3 detourPt = new Vector3(sideSign * 0.88f, lowerStandY, 22.38f);
                        float detourYaw = Mathf.Atan2(detourPt.x - startLocalPos.x, detourPt.z - startLocalPos.z) * Mathf.Rad2Deg;
                        float detourDur = Mathf.Clamp(Vector3.Distance(startLocalPos, detourPt) / 3.4f, 0.16f, 0.48f);
                        yield return SmoothMovePlayerSubLocalRoutine(p, startLocalPos, detourPt, startLocalYaw, detourYaw, detourDur, curPitch, 0f);
                        curWalkStart = detourPt;
                        curYaw = detourYaw;
                        curPitch = 0f;
                    }

                    Vector3 lowerReadyPos = new Vector3(0f, lowerStandY, 23.08f);
                    float approachDur = Mathf.Clamp(Vector3.Distance(curWalkStart, lowerReadyPos) / 3.4f, 0.14f, 0.48f);
                    yield return SmoothMovePlayerSubLocalRoutine(p, curWalkStart, lowerReadyPos, curYaw, 180f, approachDur, curPitch, 0f);

                    // 2. Smoothly lower Pilot Chair down to LowerDeckLocalY (0° forward) so it meets the waiting player!
                    CurrentChairMode = PilotChairDeckMode.LowerDeck;
                    float distToLower = PilotChairPivot != null ? Mathf.Abs(PilotChairPivot.localPosition.y - LowerDeckLocalY) : 0f;
                    float lowerDur = distToLower > 0.06f ? 0.54f : 0.08f;
                    if (distToLower > 0.04f)
                    {
                        AlfaSubController.PlayFmodEventOneShot(
                            "event:/sub/cyclops/docking_doors_open",
                            PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                            0.38f);
                    }
                    StartSmoothChairSwivel(0f, Mathf.Min(0.25f, lowerDur));
                    StartSmoothChairElevation(LowerDeckLocalY, lowerDur);

                    float waitLowerDeadline = Time.unscaledTime + lowerDur + 0.20f;
                    while (_chairAnimActive && Time.unscaledTime < waitLowerDeadline)
                    {
                        LockPlayerMotorForChoreography(p);
                        p.transform.position = transform.TransformPoint(lowerReadyPos);
                        ApplyWalkingFirstPersonWorldYawAndPitch(p, transform.eulerAngles.y + 180f, 0f);
                        yield return null;
                    }

                    // 3. Player sits smoothly onto lowered chair while turning forward (180° -> 0°) toward the AR Dome!
                    Vector3 lowerSeat0 = GetSeatSubLocalAnchor(LowerDeckLocalY, 0f);
                    yield return SmoothMovePlayerSubLocalRoutine(p, lowerReadyPos, lowerSeat0, 180f, 0f, 0.38f, 0f, 0f);

                    // 4. Engage seated pilot state and smoothly elevate chair up to AR Dome SphereCenter!
                    EngageSeatedPilotState(p);
                    completedSeating = true;

                    CurrentChairMode = PilotChairDeckMode.SphereCenter;
                    AlfaSubController.PlayFmodEventOneShot(
                        "event:/sub/cyclops/docking_doors_close",
                        PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                        0.45f);
                    StartSmoothChairElevation(SphereCenterLocalY, 0.78f);

                    float riseToCenterDeadline = Time.unscaledTime + 0.85f;
                    while (IsPlayerSeated && _chairAnimActive && Time.unscaledTime < riseToCenterDeadline)
                    {
                        yield return null;
                    }
                }
            }
            finally
            {
                _seatEnterInProgress = false;
                _seatEnterCoroutine = null;
                if (!completedSeating && !IsPlayerSeated)
                {
                    HolsterAndSuppressPlayerTools(false);
                    ReleasePlayerPilotLock(Player.main);
                    if (_pilotChairSolidCollider != null) _pilotChairSolidCollider.enabled = true;
                    SetChairUseableCollidersEnabled(true);
                    SyncGangwaySafetyGateState();
                }
            }
        }

        private void EngageSeatedPilotState(Player p)
        {
            _pilotViewAnglesNormalized = false;
            IsPlayerSeated = true;
            HolsterAndSuppressPlayerTools(true);

            if (_pilotChairSolidCollider != null) _pilotChairSolidCollider.enabled = false;
            SetChairUseableCollidersEnabled(false);
            ClearHandReticleSafe();

            if (_sub != null)
            {
                _sub.IsPiloting = true;
                if (_sub.HasPower && !_sub.EngineRunning)
                {
                    _sub.SetEngineRunning(true, playVoice: true);
                }
            }

            try
            {
                MainCameraControl mcc = MainCameraControl.main;
                if (mcc != null)
                {
                    mcc.rotationX = 0f;
                    mcc.rotationY = 0f;
                    mcc.ResetCamera();
                }
            }
            catch { }

            if (_seatedDirectOceanActive)
            {
                EnableSeatedDirectOceanView(false);
            }
            bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
            if (ARDomeMeshRenderer != null && !viewingExtCam)
            {
                ARDomeMeshRenderer.enabled = true;
            }

            if (p != null)
            {
                KeepPlayerLockedInPilotSeat();
            }
            UpdateARDomeShaderTint();
        }

        public void RequestExitPilotSeat(PilotChairDeckMode returnDeck = PilotChairDeckMode.LowerDeck)
        {
            if (!IsPlayerSeated) return;

            // Immediately stop accepting throttle inputs on frame 0 of exit so the submarine NEVER surges during chair movement!
            if (_sub != null)
            {
                _sub.IsPiloting = false;
                _sub.PumpJetController?.ClearControlInputs();
            }
            ClearTorpedoAcousticLock();

            if (AlfaSubController.SuppressHudForScreenshots || !gameObject.activeInHierarchy)
            {
                ExitPilotSeat(returnDeck);
                return;
            }
            if (_seatExitInProgress) return;
            _seatExitInProgress = true;
            _seatExitCoroutine = StartCoroutine(ExitPilotSeatSmoothRoutine(returnDeck));
        }

        /// <summary>
        /// [NEXT-37] Zero-teleport continuous disembarking sequence:
        /// - Lower Deck (default): chair lowers to LowerDeckLocalY -> player stands & steps forward onto AR Dome deck (0, -1.38, 23.18).
        /// - Upper Deck: chair rises to UpperDeckLocalY + swivels 180° -> player stands & steps onto Bridge Gangway (0, 1.05, 21.35).
        /// Releases GroundMotor IN-PLACE without calling Player.SetPosition(19.6m)!
        /// </summary>
        private IEnumerator ExitPilotSeatSmoothRoutine(PilotChairDeckMode returnDeck)
        {
            _seatExitInProgress = true;
            _seatToggleCooldownUntil = Time.unscaledTime + 1.25f;
            bool finishedCleanly = false;
            try
            {
                if (_sub != null)
                {
                    _sub.IsPiloting = false;
                    _sub.PumpJetController?.ClearControlInputs();
                    if (_sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera)
                    {
                        _sub.ExternalCameras.ExitCameraView();
                    }
                    if (_sub.SubRigidbody != null && !_sub.SubRigidbody.isKinematic)
                    {
                        _sub.SubRigidbody.velocity = Vector3.zero;
                        _sub.SubRigidbody.angularVelocity = Vector3.zero;
                    }
                }

                bool toUpper = returnDeck == PilotChairDeckMode.UpperDeck;
                float targetY = toUpper ? UpperDeckLocalY : LowerDeckLocalY;
                float targetSwivel = toUpper ? 180f : 0f;
                CurrentChairMode = toUpper ? PilotChairDeckMode.UpperDeck : PilotChairDeckMode.LowerDeck;

                AlfaSubController.PlayFmodEventOneShot(
                    "event:/sub/cyclops/docking_doors_open",
                    PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                    0.45f);

                if (toUpper && _gangwaySafetyGateCollider != null)
                {
                    _gangwaySafetyGateCollider.enabled = false;
                }

                StartSmoothChairSwivel(targetSwivel, 0.65f);
                StartSmoothChairElevation(targetY, 0.68f);

                float chairDeadline = Time.unscaledTime + 0.78f;
                while (IsPlayerSeated && (_chairAnimActive || _chairSwivelAnimActive) && Time.unscaledTime < chairDeadline)
                {
                    yield return null;
                }

                Player p = Player.main;
                if (p == null)
                {
                    ExitPilotSeat(returnDeck);
                    finishedCleanly = true;
                    yield break;
                }

                // Transition from seated anchor to smooth stand-up step onto deck (ZERO teleport, ZERO root rotation pollution, P0-09 exact boot height!)
                Vector3 seatLocal = GetSeatSubLocalAnchor(targetY, targetSwivel);
                Vector3 standLocal = GetExitDeckLanding(p, returnDeck);
                float standYaw = toUpper ? 180f : 0f;
                GetCurrentFirstPersonWorldYawAndPitch(p, out float curSeatWorldYaw, out float curSeatPitch);
                float startStandLocalYaw = Mathf.DeltaAngle(transform.eulerAngles.y, curSeatWorldYaw);

                IsPlayerSeated = false;
                EnableSeatedDirectOceanView(false);

                yield return SmoothMovePlayerSubLocalRoutine(p, seatLocal, standLocal, startStandLocalYaw, standYaw, 0.38f, curSeatPitch, 0f);

                if (_sub != null && _sub.SubRigidbody != null)
                {
                    if (!_sub.SubRigidbody.isKinematic)
                    {
                        _sub.SubRigidbody.velocity = Vector3.zero;
                        _sub.SubRigidbody.angularVelocity = Vector3.zero;
                    }
                    _sub.SubRigidbody.constraints = RigidbodyConstraints.FreezeAll;
                }

                // Release player walking control in-place with upright Quaternion.identity root + exact camera yaw!
                float finalWorldYaw = transform.eulerAngles.y + standYaw;
                HolsterAndSuppressPlayerTools(false);
                ReleasePlayerPilotLock(p, finalWorldYaw);
                PlacePlayerOnExitDeck(p, standLocal);

                _seatToggleCooldownUntil = Time.unscaledTime + 0.30f;
                _suppressToolInteractUntil = Time.unscaledTime + 0.15f;
                _chairModeLockedByTest = false;
                SetChairUseableCollidersEnabled(true);
                ClearHandReticleSafe();

                // Re-enable chair solid collider & park chair back at SphereCenter once player steps clear
                _chairReturnParkPending = true;
                _chairReturnParkAfterTime = Time.unscaledTime + 0.85f;
                SyncGangwaySafetyGateState();

                if (_sub != null && _sub.InteriorController != null)
                {
                    _sub.InteriorController.IgnoreAllUseableCollidersWithPlayer(p, force: true);
                    Physics.SyncTransforms();
                }

                UpdateARDomeShaderTint();
                finishedCleanly = true;
            }
            finally
            {
                _seatExitInProgress = false;
                _seatExitCoroutine = null;
            }

            if (!finishedCleanly && IsPlayerSeated)
            {
                ExitPilotSeat(returnDeck);
            }
        }

        private Vector3 GetExitDeckLanding(Player player, PilotChairDeckMode deck)
        {
            bool upper = deck == PilotChairDeckMode.UpperDeck;
            Vector3 landing = upper ? new Vector3(0f, 1.42f, 20.55f) : new Vector3(0f, -1.08f, 22.65f);
            var capsule = player.groundMotor?.GetComponent<CharacterController>();
            if (capsule == null) return landing;
            Vector3 origin = transform.TransformPoint(landing);
            string floorPrefix = upper ? "Walk_UpperDeck" : "Walk_LowerDeck";
            float nearest = float.MaxValue;
            foreach (var hit in Physics.RaycastAll(origin, -transform.up, 2.6f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance >= nearest || !hit.collider.transform.IsChildOf(transform) ||
                    !hit.collider.name.StartsWith(floorPrefix, StringComparison.Ordinal)) continue;
                nearest = hit.distance;
                Vector3 scale = capsule.transform.lossyScale;
                float halfHeight = Mathf.Max(capsule.height * Mathf.Abs(scale.y) * 0.5f,
                    capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z)));
                float centerOffset = Vector3.Dot(capsule.transform.TransformPoint(capsule.center) - player.transform.position, transform.up);
                landing.y = transform.InverseTransformPoint(hit.point).y + halfHeight - centerOffset + 0.035f;
            }
            return landing;
        }

        private void PlacePlayerOnExitDeck(Player player, Vector3 landing)
        {
            Vector3 world = transform.TransformPoint(landing);
            if (_sub != null && _sub.InteriorController != null) _sub.InteriorController.EnterSubmarine(player, landing);
            else player.SetPosition(world);
            if (player.rigidBody != null) player.rigidBody.position = world;
            Physics.SyncTransforms();
        }

        public void ExitPilotSeat(PilotChairDeckMode returnDeck = PilotChairDeckMode.LowerDeck)
        {
            if (_seatEnterCoroutine != null)
            {
                StopCoroutine(_seatEnterCoroutine);
                _seatEnterCoroutine = null;
            }
            _seatEnterInProgress = false;
            if (_seatExitCoroutine != null)
            {
                StopCoroutine(_seatExitCoroutine);
                _seatExitCoroutine = null;
            }
            _seatExitInProgress = false;

            if (!IsPlayerSeated) return;
            _seatToggleCooldownUntil = Time.unscaledTime + 0.35f;
            _suppressToolInteractUntil = Time.unscaledTime + 0.15f;
            IsPlayerSeated = false;
            ClearTorpedoAcousticLock();

            if (_sub != null)
            {
                _sub.IsPiloting = false;
                _sub.PumpJetController?.ClearControlInputs();
                if (_sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera)
                    _sub.ExternalCameras.ExitCameraView();

                if (_sub.SubRigidbody != null)
                {
                    if (!_sub.SubRigidbody.isKinematic)
                    {
                        _sub.SubRigidbody.velocity = Vector3.zero;
                        _sub.SubRigidbody.angularVelocity = Vector3.zero;
                    }
                    _sub.SubRigidbody.constraints = RigidbodyConstraints.FreezeAll;
                }
            }

            EnableSeatedDirectOceanView(false);

            bool toUpper = returnDeck == PilotChairDeckMode.UpperDeck;
            float exitYaw = toUpper ? 180f : 0f;
            float finalWorldYaw = transform.eulerAngles.y + exitYaw;
            Player p = Player.main;
            HolsterAndSuppressPlayerTools(false);
            ReleasePlayerPilotLock(p, finalWorldYaw);
            if (p != null && _sub != null && _sub.InteriorController != null)
                PlacePlayerOnExitDeck(p, GetExitDeckLanding(p, returnDeck));

            SetChairUseableCollidersEnabled(true);
            ClearHandReticleSafe();
            _chairModeLockedByTest = false;
            CurrentChairMode = toUpper ? PilotChairDeckMode.UpperDeck : PilotChairDeckMode.LowerDeck;
            float returnTargetY = toUpper ? UpperDeckLocalY : LowerDeckLocalY;
            StartSmoothChairSwivel(0f, 0.25f);
            StartSmoothChairElevation(returnTargetY, 0.45f);
            _chairReturnParkPending = true;
            _chairReturnParkAfterTime = Time.unscaledTime + 0.85f;

            if (p != null && _sub != null && _sub.InteriorController != null)
            {
                _sub.InteriorController.IgnoreAllUseableCollidersWithPlayer(p, force: true);
                Physics.SyncTransforms();
            }

            UpdateARDomeShaderTint();
        }

        public void MoveChairToDeck(PilotChairDeckMode mode, bool immediate = false)
        {
            BindBridgeReferences();
            _chairModeLockedByTest = true;
            _chairReturnParkPending = false;
            CurrentChairMode = mode;
            _targetChairY = Mathf.Clamp(
                mode == PilotChairDeckMode.LowerDeck ? LowerDeckLocalY
                : mode == PilotChairDeckMode.SphereCenter ? SphereCenterLocalY
                : UpperDeckLocalY,
                LowerDeckLocalY,
                UpperDeckLocalY);

            if (immediate)
            {
                _chairAnimActive = false;
                StartSmoothChairSwivel(0f, 0f);
                if (PilotChairPivot != null)
                {
                    PilotChairPivot.localPosition = new Vector3(_chairBaseLocalPos.x, _targetChairY, _chairBaseLocalPos.z);
                }
                SyncGangwaySafetyGateState();
            }
            else
            {
                StartSmoothChairSwivel(0f, 0.35f);
                StartSmoothChairElevation(_targetChairY, 1.30f);
            }
        }

        public void ReleaseTestChairLock()
        {
            _chairModeLockedByTest = false;
        }

        public void SetSilentRunningTint(bool crimson)
        {
            _silentRunningTint = crimson;
            if (crimson)
            {
                _sonarPulseTimer = 0f;
                try { Shader.SetGlobalFloat("_SonarPingDistance", 0f); } catch { }
            }
            if (_pipelineInitialized && !_isShowingLivePortalFeed)
            {
                Composite2xColorToSonarTexture();
            }
            UpdateARDomeShaderTint();
        }

        /// <summary>
        /// [NEXT-46] Triggers authentic vanilla Subnautica Cyclops SonarScreenFX terrain contour pulse
        /// across the AR Dome OceanPortalCamera and External Cameras (zero solid cyan sphere / white ring!).
        /// </summary>
        public int TriggerAesaSonarPulse()
        {
            if (_sub != null && !_sub.HasPower) return 0;
            if (_upgradeSys == null) _upgradeSys = GetComponent<UpgradeConsoleSystem>();

            float energyCost = (_upgradeSys != null && _upgradeSys.HasSonarModule)
                ? SonarEnergyCost * 0.5f
                : SonarEnergyCost;
            _sub?.ConsumeEnergy(energyCost);
            _sub?.InjectTransientNoise(0.35f, 2.5f);
            _sub?.PlayVoiceAlert(AlfaVoiceAlert.SonarActive);
            AlfaSoundscapeHarvester.PlayCyclopsSonarPing(transform.position);

            _sonarPulseTimer = SonarPulseDuration;

            if (!_silentRunningTint)
            {
                try
                {
                    SNCameraRoot.main?.SonarPing();
                    // Keep indoor dry MainCamera clean so SonarScreenFX only sweeps exterior ocean on AR Dome & ExtCams!
                    if (_sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)
                    {
                        Camera mc = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                        SonarScreenFX mainFx = mc != null ? mc.GetComponent<SonarScreenFX>() : null;
                        if (mainFx != null) mainFx.enabled = false;
                        Shader.SetGlobalFloat("_SonarPingDistance", 0f);
                    }
                }
                catch { }
            }

            ScanAesaSonarContacts();
            UpdateARDomeShaderTint();
            return _sonarContacts.Count;
        }

        private void ScanAesaSonarContacts()
        {
            _sonarContacts.Clear();
            _sonarVisitedEntities.Clear();
            Vector3 bowOrigin = transform.TransformPoint(new Vector3(0f, 0f, 28.5f));

            if (_upgradeSys == null) _upgradeSys = GetComponent<UpgradeConsoleSystem>();
            float rangeBonus = (_upgradeSys != null && _upgradeSys.HasSonarModule) ? 60f : 0f;
            float effectiveSonarRange = Mathf.Min(AesaSonarRange + rangeBonus, MaxSonarRangeMeters + rangeBonus);
            int overlapMask = ~((1 << LayerID.Player) | (1 << LayerID.Useable));
            int hitCount = Physics.OverlapSphereNonAlloc(bowOrigin, effectiveSonarRange, _sonarOverlapBuffer, overlapMask, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < hitCount && _sonarContacts.Count < 48; i++)
            {
                Collider col = _sonarOverlapBuffer[i];
                if (col == null) continue;
                Transform colTf = col.transform;
                if (colTf == transform || colTf.IsChildOf(transform)) continue;

                float dist = Vector3.Distance(bowOrigin, colTf.position);
                if (dist < 8f) continue;

                Creature creature = col.GetComponentInParent<Creature>();
                if (creature)
                {
                    if (!_sonarVisitedEntities.Add(creature.transform)) continue;
                    if (creature.liveMixin && !creature.liveMixin.IsAlive()) continue;
                    bool attacking = ShipDiagnosticsController.IsLeviathanAttackingShip(creature.GetComponent<AttackCyclops>(), _sub);
                    _sonarContacts.Add(new AesaSonarContact
                    {
                        WorldPosition = colTf.position,
                        DistanceMeters = dist,
                        Category = attacking ? SonarContactCategory.HostileLeviathan : SonarContactCategory.PassiveCreature,
                        HighlightColor = attacking ? new Color(1.0f, 0.15f, 0.25f) : new Color(0.15f, 1.0f, 0.55f),
                        Label = attacking
                            ? AlfaLoc.Pick($"HOSTILE ({dist:0}m)", $"敌对目标 ({dist:0}m)", $"УГРОЗА ({dist:0} м)")
                            : AlfaLoc.Pick($"FAUNA ({dist:0}m)", $"海洋生物 ({dist:0}m)", $"ФАУНА ({dist:0} м)")
                    });
                    continue;
                }

                Transform root = colTf.root;
                if (root == transform || !_sonarVisitedEntities.Add(root)) continue;
                string checkName = root.name;
                string colName = colTf.name;

                if (checkName.IndexOf("Outcrop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    checkName.IndexOf("Drillable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    checkName.IndexOf("Deposit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    colName.IndexOf("Outcrop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    colName.IndexOf("Drillable", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _sonarContacts.Add(new AesaSonarContact
                    {
                        WorldPosition = colTf.position,
                        DistanceMeters = dist,
                        Category = SonarContactCategory.ResourceNode,
                        HighlightColor = new Color(1.0f, 0.82f, 0.15f),
                        Label = AlfaLoc.Pick($"RESOURCE ({dist:0}m)", $"矿产资源 ({dist:0}m)", $"РЕСУРС ({dist:0} м)")
                    });
                }
                else if (checkName.IndexOf("Wreck", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         checkName.IndexOf("Precursor", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _sonarContacts.Add(new AesaSonarContact
                    {
                        WorldPosition = colTf.position,
                        DistanceMeters = dist,
                        Category = SonarContactCategory.WreckOrPrecursor,
                        HighlightColor = new Color(0.85f, 0.30f, 1.0f),
                        Label = AlfaLoc.Pick($"STRUCTURE ({dist:0}m)", $"结构/残骸 ({dist:0}m)", $"ОБЪЕКТ ({dist:0} м)")
                    });
                }
            }

            int rays = 12;
            for (int r = 0; r < rays; r++)
            {
                float az = Mathf.Lerp(-60f, 60f, r / (float)(rays - 1));
                Vector3 dir = transform.TransformDirection(Quaternion.Euler(14f, az, 0f) * Vector3.forward);
                int nRayHits = Physics.RaycastNonAlloc(bowOrigin, dir, _rayHitBuffer, effectiveSonarRange, overlapMask, QueryTriggerInteraction.Ignore);
                float bestDist = float.MaxValue;
                Vector3 bestPt = Vector3.zero;
                for (int h = 0; h < nRayHits; h++)
                {
                    RaycastHit rh = _rayHitBuffer[h];
                    if (rh.collider == null || rh.transform.IsChildOf(transform)) continue;
                    if (rh.distance < bestDist)
                    {
                        bestDist = rh.distance;
                        bestPt = rh.point;
                    }
                }
                if (bestDist < effectiveSonarRange)
                {
                    _sonarContacts.Add(new AesaSonarContact
                    {
                        WorldPosition = bestPt,
                        DistanceMeters = bestDist,
                        Category = SonarContactCategory.Terrain,
                        HighlightColor = new Color(0.08f, 0.90f, 1.0f),
                        Label = AlfaLoc.Pick($"TERRAIN {bestDist:0}m", $"海底地形 {bestDist:0}m", $"РЕЛЬЕФ {bestDist:0} м")
                    });
                }
            }
        }

        public List<AesaSonarContact> GetLastSonarContacts()
        {
            return new List<AesaSonarContact>(_sonarContacts);
        }

        public bool ShowcasePilotHud { get; set; }
        public static bool AnyShowcasePilotHudActive { get; private set; }

        // ==================== USER-FIX-110 + [B2-03 / B2-04 / B2-05 / B3-02 / B3-03]: PILOT HELM uGUI ====================

        private const int MaxSonarContactWidgets = 16;
        private const int MaxThreatRoseBlips = 12;
        private const int ChambersPerMiniDrum = 8;
        private static readonly string[] CompassCardinals = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        private static readonly string[] RussianCompassCardinals = { "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };
        private static Sprite _diamondSolidSprite;
        private static Sprite _diamondOutlineSprite;

        private sealed class SonarContactWidget
        {
            public GameObject Root;
            public RectTransform Rt;
            public Image RingImg;
            public TextMeshProUGUI LabelText;
        }

        private sealed class ThreatRoseBlipWidget
        {
            public GameObject Root;
            public RectTransform Rt;
            public Image Img;
        }

        private const int LeftHotkeyRowCount = 9;
        private const int RightControlCellCount = 10;

        private sealed class LeftHotkeyRowWidget
        {
            public Image RowBg;
            public Image RowRim;
            public Image KeyBadgeBg;
            public TextMeshProUGUI KeyBadgeText;
            public Image IconImg;
            public TextMeshProUGUI LabelText;
            public TextMeshProUGUI StateText;
        }

        private sealed class RightControlCellWidget
        {
            public Image CellBg;
            public TextMeshProUGUI KeyText;
            public TextMeshProUGUI DescText;
        }

        private GameObject _pilotHudCanvasGo;
        private RectTransform _pilotHudRootRt;
        private RectTransform _bowReference;
        private GameObject _pilotHelmPodsRootGo;
        private RectTransform _sonarContactsLayerRt;
        private bool _cyclopsHelmSpritesApplied;

        // Top-Center Compass & Reticle refs + [B2-04] Dual 8-Chamber Revolver Boresight & Lock-On Diamond
        private Image _topCompassRimImg;
        private TextMeshProUGUI _topCompassText;
        private readonly List<Image> _boresightTicks = new List<Image>(6);
        private readonly Image[] _portMiniDrumDots = new Image[ChambersPerMiniDrum];
        private readonly Image[] _stbdMiniDrumDots = new Image[ChambersPerMiniDrum];
        private TextMeshProUGUI _boresightAmmoText;
        private int _cachedTorpStateHash = int.MinValue;
        private TechType[] _cachedLeftDrumTypes;
        private TechType[] _cachedRightDrumTypes;

        private GameObject _torpLockWidgetRoot;
        private RectTransform _torpLockWidgetRt;
        private RectTransform _torpLockDiamondRt;
        private Image _torpLockDiamondImg;
        private TextMeshProUGUI _torpLockLabelText;
        private Transform _acquiringTarget;
        private float _acquireTimer;
        private float _lockGraceTimer;
        private readonly RaycastHit[] _lockCastHits = new RaycastHit[16];

        // Left Pod refs (Telemetry Header + [1]~[9] Numbered Systems & Upgrades + Installed Modules Strip)
        private Image _leftPodRimImg;
        private TextMeshProUGUI _leftHeaderText;
        private TextMeshProUGUI _leftDepthTagText;
        private TextMeshProUGUI _leftDepthValueText;
        private Image _leftSpeedPillBg;
        private TextMeshProUGUI _leftSpeedPillText;
        private TextMeshProUGUI _leftSpeedMsText;
        private Image _leftHullBarFill;
        private Image _leftHullTrackRing;
        private Image _leftHullArcBadge;
        private TextMeshProUGUI _leftHullPctText;
        private Image _leftFireWarnBg;
        private Image _leftFireWarnIcon;
        private TextMeshProUGUI _leftFireWarnText;
        private Image _leftCreatureWarnBg;
        private Image _leftCreatureWarnIcon;
        private TextMeshProUGUI _leftCreatureWarnText;
        private readonly LeftHotkeyRowWidget[] _leftHotkeyRows = new LeftHotkeyRowWidget[LeftHotkeyRowCount];
        private TextMeshProUGUI _leftPassiveUpgradesHeaderText;
        private TextMeshProUGUI _leftPassiveUpgradesListText;
        private readonly List<string> _scratchUpgradeBadges = new List<string>(12);
        private int _cachedUpgradeHudHash = int.MinValue;
        private string _cachedUpgradeHudHeader = string.Empty;
        private string _cachedUpgradeHudSummary = string.Empty;

        // Right Pod refs (Power, Acoustic Noise, 4 Mode Pills, and Relocated Helm Controls Grid)
        private Image _rightPodRimImg;
        private TextMeshProUGUI _rightHeaderText;
        private Image _rightPowerBarFill;
        private TextMeshProUGUI _rightPowerPctText;
        private Image _rightNoiseBarFill;
        private Image _rightNoiseTrackRing;
        private Image _rightNoiseArcBadge;
        private TextMeshProUGUI _rightNoiseValueText;
        private Image _pillFlightModeBg;
        private TextMeshProUGUI _pillFlightModeText;
        private Image _pillSilentBg;
        private TextMeshProUGUI _pillSilentText;
        private Image _pillAutoLevelBg;
        private TextMeshProUGUI _pillAutoLevelText;
        private Image _pillFloodlightsBg;
        private TextMeshProUGUI _pillFloodlightsText;
        private TextMeshProUGUI _rightControlsSubheaderText;
        private readonly RightControlCellWidget[] _rightControlCells = new RightControlCellWidget[RightControlCellCount];

        // [B2-03] 128x128px Dual-Ring Acoustic Threat Rose (above Right Pod, 0 GC pooled blips)
        private GameObject _threatRoseHolderGo;
        private Image _threatRoseOuterRingImg;
        private RectTransform _threatRoseInnerNoiseRt;
        private Image _threatRoseInnerNoiseImg;
        private TextMeshProUGUI _threatRoseCaptionText;
        private readonly ThreatRoseBlipWidget[] _threatRoseBlipPool = new ThreatRoseBlipWidget[MaxThreatRoseBlips];

        // [B2-05] Auto Reverse CAM-03 Picture-in-Picture (320x180px top-right, 256x144 RT, 0 overhead when idle)
        private GameObject _reversePipHolderGo;
        private CanvasGroup _reversePipCanvasGroup;
        private RawImage _reversePipRawImg;
        private Image _reversePipRimImg;
        private TextMeshProUGUI _reversePipTitleText;
        private TextMeshProUGUI _reversePipClearanceText;
        private float _reversePipAlpha;

        // 6-Way Proximity Clearance & Ordnance (Torpedo / [J] Decoy) HUD Capsules
        private Image _proximityPillBg;
        private Image _proximityPillRim;
        private TextMeshProUGUI _proximityPillText;
        private Image _ordnancePillBg;
        private Image _ordnancePillRim;
        private TextMeshProUGUI _ordnancePillText;
        private RevolverTorpedoSystem _torpedoSys;
        private DecoyLauncherSystem _decoySys;
        private float _nextProximitySample;
        private float _nextHelmReadout;
        public float ProximityBowMeters { get; private set; } = 99f;
        public float ProximitySternMeters { get; private set; } = 99f;
        public float ProximityKeelMeters { get; private set; } = 99f;
        public float ProximityDorsalMeters { get; private set; } = 99f;
        public float ProximityPortMeters { get; private set; } = 99f;
        public float ProximityStbdMeters { get; private set; } = 99f;
        public bool IsProximityAlertActive { get; private set; }

        private readonly SonarContactWidget[] _sonarContactPool = new SonarContactWidget[MaxSonarContactWidgets];

        private static Sprite GetDiamondSprite(bool outlineOnly)
        {
            if (outlineOnly && _diamondOutlineSprite != null) return _diamondOutlineSprite;
            if (!outlineOnly && _diamondSolidSprite != null) return _diamondSolidSprite;

            const int sz = 64;
            Texture2D tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
            {
                name = outlineOnly ? "Alfa_DiamondOutline_64" : "Alfa_DiamondSolid_64",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            Color32[] px = new Color32[sz * sz];
            float half = sz * 0.5f;
            float outer = half * 0.88f;
            float inner = half * 0.66f;
            for (int y = 0; y < sz; y++)
            {
                float dy = Mathf.Abs((y + 0.5f) - half);
                for (int x = 0; x < sz; x++)
                {
                    float dx = Mathf.Abs((x + 0.5f) - half);
                    float manhattan = dx + dy;
                    float a = Mathf.Clamp01((outer - manhattan) * 0.85f + 0.5f);
                    if (outlineOnly)
                    {
                        float inA = Mathf.Clamp01((inner - manhattan) * 0.85f + 0.5f);
                        a = Mathf.Clamp01(a - inA);
                    }
                    px[y * sz + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, sz, sz), new Vector2(0.5f, 0.5f), 100f);
            sp.hideFlags = HideFlags.HideAndDontSave;
            if (outlineOnly) _diamondOutlineSprite = sp;
            else _diamondSolidSprite = sp;
            return sp;
        }

        private void ClearTorpedoAcousticLock()
        {
            CurrentLockedTarget = null;
            CurrentLockProgress01 = 0f;
            _acquiringTarget = null;
            _acquireTimer = 0f;
            _lockGraceTimer = 0f;
        }

        /// <summary>
        /// [B2-04] 0.9s Semi-Active Acoustic Boresight Lock-On against hostile creatures within 150m.
        /// Populates CurrentLockedTarget for RevolverTorpedoSystem homing guidance.
        /// </summary>
        private void UpdateTorpedoAcousticLock(float dt, bool viewingExtCam)
        {
            if (viewingExtCam || ShowcasePilotHud || (_sub != null && !_sub.HasPower))
            {
                ClearTorpedoAcousticLock();
                return;
            }

            Camera cam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (cam == null)
            {
                ClearTorpedoAcousticLock();
                return;
            }

            Vector3 camPos = cam.transform.position;
            Vector3 camFwd = cam.transform.forward;
            Transform bestCandidate = null;
            float bestScore = float.MaxValue;

            // 1. Check DiagnosticsController cached hostile contacts (0 GC via ThreatContactsReadOnly)
            if (_sub != null && _sub.DiagnosticsController != null)
            {
                IReadOnlyList<ThreatRadarContact> contacts = _sub.DiagnosticsController.ThreatContactsReadOnly;
                for (int i = 0; i < contacts.Count; i++)
                {
                    // Resolve live Transform via center cone SphereCast below, or retain existing locked target
                    _ = contacts[i];
                }
            }

            // 2. Boresight cone SphereCastNonAlloc (0 GC) up to 150m for AggressiveWhenSeeTarget / hostile Leviathans
            int mask = ~((1 << LayerID.Player) | (1 << LayerID.Useable) | (1 << LayerID.Trigger));
            int nHits = Physics.SphereCastNonAlloc(camPos, 4.2f, camFwd, _lockCastHits, TorpedoLockMaxRangeMeters, mask, QueryTriggerInteraction.Collide);
            for (int i = 0; i < nHits; i++)
            {
                Collider col = _lockCastHits[i].collider;
                if (col == null || col.transform.IsChildOf(transform)) continue;

                AggressiveWhenSeeTarget agg = col.GetComponentInParent<AggressiveWhenSeeTarget>();
                Creature cr = agg != null ? (agg.creature != null ? agg.creature : agg.GetComponent<Creature>()) : col.GetComponentInParent<Creature>();
                if ((agg == null && cr == null) || cr is Reefback) continue;

                Transform candTf = agg != null ? agg.transform : cr.transform;
                string nm = candTf.name;
                bool isHostile = agg != null ||
                                 nm.IndexOf("Leviathan", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 nm.IndexOf("Reaper", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 nm.IndexOf("Ghost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 nm.IndexOf("SeaDragon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 nm.IndexOf("Warper", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isHostile) continue;

                LiveMixin lm = candTf.GetComponent<LiveMixin>();
                if (lm != null && !lm.IsAlive()) continue;

                Vector3 toTarget = candTf.position - camPos;
                float dist = toTarget.magnitude;
                if (dist < 4f || dist > TorpedoLockMaxRangeMeters) continue;
                float ang = Vector3.Angle(camFwd, toTarget / dist);
                if (ang > 10.5f) continue;

                float score = ang * 4f + dist * 0.15f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestCandidate = candTf;
                }
            }

            // 3. Retain an already-locked target within a forgiving 22° / 165m gimbal cone
            if (CurrentLockedTarget != null)
            {
                LiveMixin lockLm = CurrentLockedTarget.GetComponent<LiveMixin>();
                bool alive = CurrentLockedTarget.gameObject.activeInHierarchy && (lockLm == null || lockLm.IsAlive());
                Vector3 toLock = CurrentLockedTarget.position - camPos;
                float distLock = toLock.magnitude;
                float angLock = distLock > 0.1f ? Vector3.Angle(camFwd, toLock / distLock) : 0f;

                if (alive && distLock <= TorpedoLockMaxRangeMeters * 1.10f && angLock <= 22f)
                {
                    _lockGraceTimer = 0.35f;
                    _acquiringTarget = CurrentLockedTarget;
                    _acquireTimer = TorpedoLockHoldSeconds;
                    CurrentLockProgress01 = 1f;
                    return;
                }

                _lockGraceTimer -= dt;
                if (!alive || _lockGraceTimer <= 0f)
                {
                    CurrentLockedTarget = null;
                }
                else
                {
                    CurrentLockProgress01 = 1f;
                    return;
                }
            }

            if (bestCandidate != null)
            {
                if (_acquiringTarget == bestCandidate)
                {
                    _acquireTimer += dt;
                }
                else
                {
                    _acquiringTarget = bestCandidate;
                    _acquireTimer = dt;
                }

                CurrentLockProgress01 = Mathf.Clamp01(_acquireTimer / TorpedoLockHoldSeconds);
                if (_acquireTimer >= TorpedoLockHoldSeconds)
                {
                    if (CurrentLockedTarget != bestCandidate)
                    {
                        CurrentLockedTarget = bestCandidate;
                        _lockGraceTimer = 0.35f;
                        AlfaSoundscapeHarvester.PlaySonarPingUi(transform.position);
                    }
                }
            }
            else
            {
                _acquireTimer = Mathf.MoveTowards(_acquireTimer, 0f, dt * 2.2f);
                CurrentLockProgress01 = Mathf.Clamp01(_acquireTimer / TorpedoLockHoldSeconds);
                if (_acquireTimer <= 0.001f)
                {
                    _acquiringTarget = null;
                }
            }
        }

        private void EnsurePilotHelmUgui()
        {
            if (_pilotHudCanvasGo != null) return;

            // Parented to transform (NOT uGUI.main.hud) so InGameTestHarness Shot 18 pilot_hud renders it cleanly!
            _pilotHudCanvasGo = new GameObject("Alfa_PilotHelm_uGUI");
            _pilotHudCanvasGo.transform.SetParent(transform, false);

            Canvas canvas = _pilotHudCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 8;

            CanvasScaler scaler = _pilotHudCanvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _pilotHudRootRt = _pilotHudCanvasGo.GetComponent<RectTransform>();

            var bowDot = new GameObject("HullForwardReference", typeof(RectTransform), typeof(Image));
            _bowReference = bowDot.GetComponent<RectTransform>();
            _bowReference.SetParent(_pilotHudRootRt, false);
            _bowReference.anchorMin = _bowReference.anchorMax = new Vector2(0.5f, 0.5f);
            Canvas.willRenderCanvases += UpdateBowReference;
            _bowReference.sizeDelta = new Vector2(9f, 9f);
            Image dot = bowDot.GetComponent<Image>();
            dot.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            dot.color = new Color(0.70f, 1f, 0.90f, 1f);
            dot.raycastTarget = false;

            // 1. AESA Sonar Contact Reticle Projection Layer (full 1920x1080 overlay)
            GameObject sonarLayerGo = new GameObject("SonarContactsLayer");
            sonarLayerGo.transform.SetParent(_pilotHudCanvasGo.transform, false);
            _sonarContactsLayerRt = sonarLayerGo.AddComponent<RectTransform>();
            _sonarContactsLayerRt.anchorMin = Vector2.zero;
            _sonarContactsLayerRt.anchorMax = Vector2.one;
            _sonarContactsLayerRt.offsetMin = Vector2.zero;
            _sonarContactsLayerRt.offsetMax = Vector2.zero;

            Sprite pingSprite = AlfaVanillaUiTheme.GetPingRingSprite();
            for (int i = 0; i < MaxSonarContactWidgets; i++)
            {
                GameObject wGo = new GameObject($"SonarContact_{i}");
                wGo.transform.SetParent(_sonarContactsLayerRt, false);
                RectTransform wrt = wGo.AddComponent<RectTransform>();
                wrt.anchorMin = new Vector2(0.5f, 0.5f);
                wrt.anchorMax = new Vector2(0.5f, 0.5f);
                wrt.pivot = new Vector2(0.5f, 0.5f);
                wrt.sizeDelta = new Vector2(160f, 58f);

                GameObject ringGo = new GameObject("Ring");
                ringGo.transform.SetParent(wGo.transform, false);
                RectTransform rrt = ringGo.AddComponent<RectTransform>();
                rrt.anchorMin = new Vector2(0.5f, 0.5f);
                rrt.anchorMax = new Vector2(0.5f, 0.5f);
                rrt.pivot = new Vector2(0.5f, 0.5f);
                rrt.anchoredPosition = new Vector2(0f, 8f);
                rrt.sizeDelta = new Vector2(30f, 30f);
                Image ringImg = ringGo.AddComponent<Image>();
                ringImg.sprite = pingSprite;
                ringImg.preserveAspect = true;
                ringImg.raycastTarget = false;

                TextMeshProUGUI tagTmp = AlfaVanillaUiTheme.CreateTmpText(
                    wGo.transform,
                    "Tag",
                    "",
                    13.5f,
                    AlfaVanillaUiTheme.TextCyan,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold,
                    raycastTarget: false);
                tagTmp.rectTransform.anchorMin = new Vector2(0f, 0f);
                tagTmp.rectTransform.anchorMax = new Vector2(1f, 0f);
                tagTmp.rectTransform.pivot = new Vector2(0.5f, 0f);
                tagTmp.rectTransform.anchoredPosition = new Vector2(0f, -4f);
                tagTmp.rectTransform.sizeDelta = new Vector2(0f, 20f);

                wGo.SetActive(false);
                _sonarContactPool[i] = new SonarContactWidget
                {
                    Root = wGo,
                    Rt = wrt,
                    RingImg = ringImg,
                    LabelText = tagTmp
                };
            }

            // 2. Seated Pilot Helm Pods Container
            _pilotHelmPodsRootGo = new GameObject("HelmPodsRoot");
            _pilotHelmPodsRootGo.transform.SetParent(_pilotHudCanvasGo.transform, false);
            RectTransform podsRt = _pilotHelmPodsRootGo.AddComponent<RectTransform>();
            podsRt.anchorMin = Vector2.zero;
            podsRt.anchorMax = Vector2.one;
            podsRt.offsetMin = Vector2.zero;
            podsRt.offsetMax = Vector2.zero;

            BuildBoresightAndTopCompass(podsRt);
            BuildLeftTelemetryPod(podsRt);
            BuildRightTelemetryPod(podsRt);
            BuildProximityAndOrdnanceCapsules(podsRt);
            BuildRightThreatRose(podsRt);
            BuildAutoReversePipWindow(podsRt);
            // [NEXT-44] Bottom-center legend bar permanently removed; controls now live cleanly inside Right Panel!

            TryApplyCyclopsHelmSprites();
            _pilotHudCanvasGo.SetActive(false);
        }

        private Image CreateSlicedPill(Transform parent, string name, Color fillColor, out RectTransform rt)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            rt = go.AddComponent<RectTransform>();
            Image img = go.AddComponent<Image>();
            img.sprite = AlfaVanillaUiTheme.GetPillSprite();
            img.type = Image.Type.Sliced;
            img.color = fillColor;
            img.raycastTarget = false;
            return img;
        }

        private void BuildBoresightAndTopCompass(RectTransform parent)
        {
            _boresightTicks.Clear();
            Color tickMain = new Color(AlfaVanillaUiTheme.RimCyan.r, AlfaVanillaUiTheme.RimCyan.g, AlfaVanillaUiTheme.RimCyan.b, 0.72f);
            Color tickSoft = new Color(AlfaVanillaUiTheme.RimCyan.r, AlfaVanillaUiTheme.RimCyan.g, AlfaVanillaUiTheme.RimCyan.b, 0.28f);

            void AddCenterTick(string name, Vector2 pos, Vector2 size, Color col)
            {
                Image tick = CreateSlicedPill(parent, name, col, out RectTransform trt);
                trt.anchorMin = new Vector2(0.5f, 0.5f);
                trt.anchorMax = new Vector2(0.5f, 0.5f);
                trt.pivot = new Vector2(0.5f, 0.5f);
                trt.anchoredPosition = pos;
                trt.sizeDelta = size;
                _boresightTicks.Add(tick);
            }

            AddCenterTick("Boresight_L", new Vector2(-24f, 0f), new Vector2(16f, 2f), tickMain);
            AddCenterTick("Boresight_R", new Vector2(24f, 0f), new Vector2(16f, 2f), tickMain);
            AddCenterTick("Boresight_T", new Vector2(0f, 20f), new Vector2(2f, 12f), tickMain);
            AddCenterTick("Boresight_B", new Vector2(0f, -20f), new Vector2(2f, 12f), tickMain);
            AddCenterTick("Horizon_WingL", new Vector2(-118f, 0f), new Vector2(54f, 1.5f), tickSoft);
            AddCenterTick("Horizon_WingR", new Vector2(118f, 0f), new Vector2(54f, 1.5f), tickSoft);

            // [B2-04] Dual 8-Chamber Revolver Mini-Drums flanking center boresight (-60px Port / +60px Starboard)
            Sprite discSprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            void BuildMiniDrum(string rootName, Vector2 centerOffset, Image[] outDots)
            {
                GameObject drumGo = new GameObject(rootName);
                drumGo.transform.SetParent(parent, false);
                RectTransform drt = drumGo.AddComponent<RectTransform>();
                drt.anchorMin = new Vector2(0.5f, 0.5f);
                drt.anchorMax = new Vector2(0.5f, 0.5f);
                drt.pivot = new Vector2(0.5f, 0.5f);
                drt.anchoredPosition = centerOffset;
                drt.sizeDelta = new Vector2(34f, 34f);

                Image ringBg = drumGo.AddComponent<Image>();
                ringBg.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
                ringBg.color = new Color(0.08f, 0.42f, 0.54f, 0.28f);
                ringBg.raycastTarget = false;

                const float r = 12.5f;
                for (int i = 0; i < ChambersPerMiniDrum; i++)
                {
                    float ang = (90f - i * 45f) * Mathf.Deg2Rad;
                    GameObject dotGo = new GameObject($"Ch_{i}");
                    dotGo.transform.SetParent(drt, false);
                    RectTransform cRt = dotGo.AddComponent<RectTransform>();
                    cRt.anchorMin = new Vector2(0.5f, 0.5f);
                    cRt.anchorMax = new Vector2(0.5f, 0.5f);
                    cRt.pivot = new Vector2(0.5f, 0.5f);
                    cRt.anchoredPosition = new Vector2(Mathf.Cos(ang) * r, Mathf.Sin(ang) * r);
                    cRt.sizeDelta = new Vector2(5.2f, 5.2f);
                    Image cImg = dotGo.AddComponent<Image>();
                    cImg.sprite = discSprite;
                    cImg.color = new Color(0.22f, 0.92f, 1.0f, 0.85f);
                    cImg.raycastTarget = false;
                    outDots[i] = cImg;
                }
            }

            BuildMiniDrum("MiniDrum_Port", new Vector2(-60f, 0f), _portMiniDrumDots);
            BuildMiniDrum("MiniDrum_Stbd", new Vector2(+60f, 0f), _stbdMiniDrumDots);

            _boresightAmmoText = AlfaVanillaUiTheme.CreateTmpText(
                parent,
                "BoresightAmmoText",
                "",
                11.5f,
                new Color(0.45f, 0.92f, 1.0f, 0.78f),
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _boresightAmmoText.rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
            _boresightAmmoText.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            _boresightAmmoText.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            _boresightAmmoText.rectTransform.anchoredPosition = new Vector2(0f, -36f);
            _boresightAmmoText.rectTransform.sizeDelta = new Vector2(220f, 18f);

            // [B2-04] Projected Semi-Active Torpedo Lock-On Diamond Reticle ("LOCKED")
            _torpLockWidgetRoot = new GameObject("TorpedoAcousticLockReticle");
            _torpLockWidgetRoot.transform.SetParent(parent, false);
            _torpLockWidgetRt = _torpLockWidgetRoot.AddComponent<RectTransform>();
            _torpLockWidgetRt.anchorMin = new Vector2(0.5f, 0.5f);
            _torpLockWidgetRt.anchorMax = new Vector2(0.5f, 0.5f);
            _torpLockWidgetRt.pivot = new Vector2(0.5f, 0.5f);
            _torpLockWidgetRt.sizeDelta = new Vector2(180f, 80f);

            GameObject lockDiaGo = new GameObject("LockDiamond");
            lockDiaGo.transform.SetParent(_torpLockWidgetRt, false);
            _torpLockDiamondRt = lockDiaGo.AddComponent<RectTransform>();
            _torpLockDiamondRt.anchorMin = new Vector2(0.5f, 0.5f);
            _torpLockDiamondRt.anchorMax = new Vector2(0.5f, 0.5f);
            _torpLockDiamondRt.pivot = new Vector2(0.5f, 0.5f);
            _torpLockDiamondRt.anchoredPosition = new Vector2(0f, 8f);
            _torpLockDiamondRt.sizeDelta = new Vector2(44f, 44f);
            _torpLockDiamondImg = lockDiaGo.AddComponent<Image>();
            _torpLockDiamondImg.sprite = GetDiamondSprite(outlineOnly: true);
            _torpLockDiamondImg.color = AlfaVanillaUiTheme.AccentRed;
            _torpLockDiamondImg.raycastTarget = false;

            _torpLockLabelText = AlfaVanillaUiTheme.CreateTmpText(
                _torpLockWidgetRt,
                "LockLabel",
                AlfaLoc.Pick("LOCKED", "已锁定", "ЗАХВАТ"),
                13f,
                AlfaVanillaUiTheme.AccentRed,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _torpLockLabelText.rectTransform.anchorMin = new Vector2(0f, 0f);
            _torpLockLabelText.rectTransform.anchorMax = new Vector2(1f, 0f);
            _torpLockLabelText.rectTransform.pivot = new Vector2(0.5f, 0f);
            _torpLockLabelText.rectTransform.anchoredPosition = new Vector2(0f, -2f);
            _torpLockLabelText.rectTransform.sizeDelta = new Vector2(0f, 20f);
            _torpLockWidgetRoot.SetActive(false);

            // [B3-03] Top-Center Compass Pill lowered cleanly to y = -106px to clear Subnautica's top depth semicircle!
            Image compBg = CreateSlicedPill(parent, "TopCompassPill", AlfaVanillaUiTheme.PanelGlassFill, out RectTransform compRt);
            compRt.anchorMin = new Vector2(0.5f, 1f);
            compRt.anchorMax = new Vector2(0.5f, 1f);
            compRt.pivot = new Vector2(0.5f, 1f);
            compRt.anchoredPosition = new Vector2(0f, -106f);
            compRt.sizeDelta = new Vector2(520f, 44f);
            _ = compBg;

            GameObject compRimGo = new GameObject("Rim");
            compRimGo.transform.SetParent(compRt, false);
            RectTransform compRimRt = compRimGo.AddComponent<RectTransform>();
            compRimRt.anchorMin = Vector2.zero;
            compRimRt.anchorMax = Vector2.one;
            compRimRt.offsetMin = Vector2.zero;
            compRimRt.offsetMax = Vector2.zero;
            _topCompassRimImg = compRimGo.AddComponent<Image>();
            _topCompassRimImg.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            _topCompassRimImg.type = Image.Type.Sliced;
            _topCompassRimImg.color = AlfaVanillaUiTheme.RimCyan;
            _topCompassRimImg.raycastTarget = false;

            _topCompassText = AlfaVanillaUiTheme.CreateTmpText(
                compRt,
                "CompassText",
                AlfaLoc.Pick("ALFA-705 HELM  •  HDG 000° N  •  AR DOME 1.5×", "阿尔法-705 舰桥 • 航向 000° 北 • 全景球幕 1.5×", "АЛЬФА-705 • КУРС 000° С • ПАНОРАМА 1,5×"),
                16f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _topCompassText.rectTransform.offsetMin = new Vector2(16f, 0f);
            _topCompassText.rectTransform.offsetMax = new Vector2(-16f, 0f);
        }

        /// <summary>
        /// [NEXT-44] Left HUD Panel (anchored cleanly above Subnautica's bottom-left Health/O2 rings):
        ///   1. Compact Depth / Speed / Hull Integrity / Fire & Threat Alerts header
        ///   2. [1]~[9] Numbered Quick-Action Rows:
        ///      [1] Ahead Slow • [2] Ahead Standard • [3] Ahead Flank • [4] Fire Suppression • [5] Auto-Repair
        ///      [6] Energy Shield • [7] Cyclops Sonar • [8] Launch Decoy • [9] MHD Supercavitation Overdrive
        ///   3. Live Installed Upgrade Modules summary box (8-slot console status)
        /// </summary>
        private void BuildLeftTelemetryPod(RectTransform parent)
        {
            GameObject holder = new GameObject("LeftTelemetryPod_Holder");
            holder.transform.SetParent(parent, false);
            RectTransform hrt = holder.AddComponent<RectTransform>();
            hrt.anchorMin = new Vector2(0f, 0.5f);
            hrt.anchorMax = new Vector2(0f, 0.5f);
            hrt.pivot = new Vector2(0f, 0.5f);
            hrt.anchoredPosition = new Vector2(28f, 34f);
            hrt.sizeDelta = new Vector2(376f, 560f);

            Image card = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                holder.transform,
                "LeftTelemetryPod",
                AlfaVanillaUiTheme.PanelGlassFill,
                AlfaVanillaUiTheme.RimCyan,
                out _leftPodRimImg,
                raycastTarget: false);

            // Header
            _leftHeaderText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "Header",
                AlfaLoc.Pick("PROPULSION, HULL & [1-9] SYSTEMS", "推进、船体与 [1-9] 系统快捷面板", "ХОД, КОРПУС И СИСТЕМЫ [1–9]"),
                12f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold,
                raycastTarget: false);
            _leftHeaderText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftHeaderText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftHeaderText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _leftHeaderText.rectTransform.anchoredPosition = new Vector2(0f, -8f);
            _leftHeaderText.rectTransform.sizeDelta = new Vector2(-24f, 18f);

            // Depth readout
            _leftDepthTagText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "DepthTag",
                AlfaLoc.Pick("DEPTH", "当前水深", "ГЛУБИНА"),
                12f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftDepthTagText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftDepthTagText.rectTransform.anchorMax = new Vector2(0f, 1f);
            _leftDepthTagText.rectTransform.pivot = new Vector2(0f, 1f);
            _leftDepthTagText.rectTransform.anchoredPosition = new Vector2(12f, -29f);
            _leftDepthTagText.rectTransform.sizeDelta = new Vector2(68f, 22f);

            _leftDepthValueText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "DepthValue",
                AlfaLoc.Pick("0m / 1700m", "0m / 1700m", "0 м / 1700 м"),
                18.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Right,
                FontStyles.Bold);
            _leftDepthValueText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftDepthValueText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftDepthValueText.rectTransform.pivot = new Vector2(1f, 1f);
            _leftDepthValueText.rectTransform.anchoredPosition = new Vector2(-12f, -27f);
            _leftDepthValueText.rectTransform.sizeDelta = new Vector2(-84f, 24f);

            // Speed Mode capsule + m/s readout
            _leftSpeedPillBg = CreateSlicedPill(card.transform, "SpeedModePill", AlfaVanillaUiTheme.CardActiveFill, out RectTransform spRt);
            spRt.anchorMin = new Vector2(0f, 1f);
            spRt.anchorMax = new Vector2(0f, 1f);
            spRt.pivot = new Vector2(0f, 1f);
            spRt.anchoredPosition = new Vector2(12f, -54f);
            spRt.sizeDelta = new Vector2(182f, 24f);

            _leftSpeedPillText = AlfaVanillaUiTheme.CreateTmpText(
                spRt,
                "ModeLabel",
                AlfaLoc.Pick("AHEAD STANDARD", "标准巡航 2/3", "СРЕДНИЙ ВПЕРЁД"),
                12.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center,
                FontStyles.Bold);

            _leftSpeedMsText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "SpeedMs",
                AlfaLoc.Pick("SPD 0.0 m/s", "航速 0.0 m/s", "ХОД 0,0 м/с"),
                14f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Right,
                FontStyles.Bold);
            _leftSpeedMsText.rectTransform.anchorMin = new Vector2(1f, 1f);
            _leftSpeedMsText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftSpeedMsText.rectTransform.pivot = new Vector2(1f, 1f);
            _leftSpeedMsText.rectTransform.anchoredPosition = new Vector2(-12f, -54f);
            _leftSpeedMsText.rectTransform.sizeDelta = new Vector2(148f, 24f);

            // Hull Integrity radial arc badge + progress bar
            GameObject hullTrackRingGo = new GameObject("HullArcTrackRing");
            hullTrackRingGo.transform.SetParent(card.transform, false);
            RectTransform htrRt = hullTrackRingGo.AddComponent<RectTransform>();
            htrRt.anchorMin = new Vector2(0f, 1f);
            htrRt.anchorMax = new Vector2(0f, 1f);
            htrRt.pivot = new Vector2(0f, 0.5f);
            htrRt.anchoredPosition = new Vector2(12f, -92f);
            htrRt.sizeDelta = new Vector2(22f, 22f);
            _leftHullTrackRing = hullTrackRingGo.AddComponent<Image>();
            _leftHullTrackRing.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _leftHullTrackRing.preserveAspect = true;
            _leftHullTrackRing.color = new Color(0.06f, 0.28f, 0.38f, 0.68f);
            _leftHullTrackRing.raycastTarget = false;

            GameObject hullArcGo = new GameObject("HullArcBadge");
            hullArcGo.transform.SetParent(card.transform, false);
            RectTransform haRt = hullArcGo.AddComponent<RectTransform>();
            haRt.anchorMin = new Vector2(0f, 1f);
            haRt.anchorMax = new Vector2(0f, 1f);
            haRt.pivot = new Vector2(0f, 0.5f);
            haRt.anchoredPosition = new Vector2(12f, -92f);
            haRt.sizeDelta = new Vector2(22f, 22f);
            _leftHullArcBadge = hullArcGo.AddComponent<Image>();
            _leftHullArcBadge.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _leftHullArcBadge.type = Image.Type.Filled;
            _leftHullArcBadge.fillMethod = Image.FillMethod.Radial360;
            _leftHullArcBadge.fillOrigin = 2;
            _leftHullArcBadge.fillAmount = 1f;
            _leftHullArcBadge.preserveAspect = true;
            _leftHullArcBadge.color = AlfaVanillaUiTheme.AccentEmerald;
            _leftHullArcBadge.raycastTarget = false;

            _leftHullPctText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "HullPct",
                AlfaLoc.Pick("HULL 100%", "船体 100%", "КОРПУС 100%"),
                12.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftHullPctText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftHullPctText.rectTransform.anchorMax = new Vector2(0f, 1f);
            _leftHullPctText.rectTransform.pivot = new Vector2(0f, 0.5f);
            _leftHullPctText.rectTransform.anchoredPosition = new Vector2(40f, -86f);
            _leftHullPctText.rectTransform.sizeDelta = new Vector2(118f, 18f);

            Image hullTrack = CreateSlicedPill(card.transform, "HullBarTrack", new Color(0.02f, 0.08f, 0.13f, 0.92f), out RectTransform htRt);
            htRt.anchorMin = new Vector2(0f, 1f);
            htRt.anchorMax = new Vector2(1f, 1f);
            htRt.pivot = new Vector2(0f, 0.5f);
            htRt.anchoredPosition = new Vector2(40f, -100f);
            htRt.sizeDelta = new Vector2(-52f, 8f);
            _ = hullTrack;

            GameObject hullFillGo = new GameObject("HullBarFill");
            hullFillGo.transform.SetParent(htRt, false);
            RectTransform hfRt = hullFillGo.AddComponent<RectTransform>();
            hfRt.anchorMin = Vector2.zero;
            hfRt.anchorMax = Vector2.one;
            hfRt.offsetMin = Vector2.zero;
            hfRt.offsetMax = Vector2.zero;
            _leftHullBarFill = hullFillGo.AddComponent<Image>();
            _leftHullBarFill.sprite = AlfaVanillaUiTheme.GetSceneProgressBarSprite();
            _leftHullBarFill.type = Image.Type.Filled;
            _leftHullBarFill.fillMethod = Image.FillMethod.Horizontal;
            _leftHullBarFill.fillOrigin = 0;
            _leftHullBarFill.fillAmount = 1f;
            _leftHullBarFill.color = AlfaVanillaUiTheme.AccentEmerald;
            _leftHullBarFill.raycastTarget = false;

            // Compact warning capsules (FIRE + CREATURE/BREACH)
            _leftFireWarnBg = CreateSlicedPill(card.transform, "FireWarnPill", AlfaVanillaUiTheme.CardIdleFill, out RectTransform fwRt);
            fwRt.anchorMin = new Vector2(0f, 1f);
            fwRt.anchorMax = new Vector2(0f, 1f);
            fwRt.pivot = new Vector2(0f, 1f);
            fwRt.anchoredPosition = new Vector2(12f, -112f);
            fwRt.sizeDelta = new Vector2(172f, 24f);

            GameObject fwIconGo = new GameObject("Icon");
            fwIconGo.transform.SetParent(fwRt, false);
            RectTransform fwiRt = fwIconGo.AddComponent<RectTransform>();
            fwiRt.anchorMin = new Vector2(0f, 0.5f);
            fwiRt.anchorMax = new Vector2(0f, 0.5f);
            fwiRt.pivot = new Vector2(0f, 0.5f);
            fwiRt.anchoredPosition = new Vector2(7f, 0f);
            fwiRt.sizeDelta = new Vector2(16f, 16f);
            _leftFireWarnIcon = fwIconGo.AddComponent<Image>();
            _leftFireWarnIcon.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.FireExtinguisher);
            _leftFireWarnIcon.preserveAspect = true;
            _leftFireWarnIcon.raycastTarget = false;

            _leftFireWarnText = AlfaVanillaUiTheme.CreateTmpText(
                fwRt,
                "Label",
                AlfaLoc.Pick("FIRE CLEAR", "无火情", "ПОЖАРОВ НЕТ"),
                11.5f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftFireWarnText.rectTransform.offsetMin = new Vector2(28f, 0f);
            _leftFireWarnText.rectTransform.offsetMax = new Vector2(-6f, 0f);

            _leftCreatureWarnBg = CreateSlicedPill(card.transform, "CreatureWarnPill", AlfaVanillaUiTheme.CardIdleFill, out RectTransform cwRt);
            cwRt.anchorMin = new Vector2(1f, 1f);
            cwRt.anchorMax = new Vector2(1f, 1f);
            cwRt.pivot = new Vector2(1f, 1f);
            cwRt.anchoredPosition = new Vector2(-12f, -112f);
            cwRt.sizeDelta = new Vector2(172f, 24f);

            GameObject cwIconGo = new GameObject("Icon");
            cwIconGo.transform.SetParent(cwRt, false);
            RectTransform cwiRt = cwIconGo.AddComponent<RectTransform>();
            cwiRt.anchorMin = new Vector2(0f, 0.5f);
            cwiRt.anchorMax = new Vector2(0f, 0.5f);
            cwiRt.pivot = new Vector2(0f, 0.5f);
            cwiRt.anchoredPosition = new Vector2(7f, 0f);
            cwiRt.sizeDelta = new Vector2(16f, 16f);
            _leftCreatureWarnIcon = cwIconGo.AddComponent<Image>();
            _leftCreatureWarnIcon.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.CyclopsShieldModule);
            _leftCreatureWarnIcon.preserveAspect = true;
            _leftCreatureWarnIcon.raycastTarget = false;

            _leftCreatureWarnText = AlfaVanillaUiTheme.CreateTmpText(
                cwRt,
                "Label",
                AlfaLoc.Pick("THREAT CLEAR", "周边安全", "УГРОЗ НЕТ"),
                11.5f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftCreatureWarnText.rectTransform.offsetMin = new Vector2(28f, 0f);
            _leftCreatureWarnText.rectTransform.offsetMax = new Vector2(-6f, 0f);

            // [NEXT-44] 9 Dedicated [1]~[9] Hotkey Rows (Speed 1-3, Fire Supp, Auto-Repair, Shield, Sonar, Decoy, MHD Boost)
            TechType[] rowIconTypes =
            {
                TechType.PowerUpgradeModule,
                TechType.Cyclops,
                TechType.ReactorRod,
                TechType.CyclopsFireSuppressionModule,
                TechType.Welder,
                TechType.CyclopsShieldModule,
                TechType.CyclopsSonarModule,
                TechType.CyclopsDecoy,
                TechType.PrecursorIonPowerCell
            };

            for (int i = 0; i < LeftHotkeyRowCount; i++)
            {
                float rowTopY = -144f - i * 36.5f;
                Image rowBg = CreateSlicedPill(card.transform, $"HotkeyRow_{i + 1}", new Color(0.02f, 0.11f, 0.17f, 0.72f), out RectTransform rrt);
                rrt.anchorMin = new Vector2(0f, 1f);
                rrt.anchorMax = new Vector2(1f, 1f);
                rrt.pivot = new Vector2(0.5f, 1f);
                rrt.anchoredPosition = new Vector2(0f, rowTopY);
                rrt.sizeDelta = new Vector2(-24f, 33f);

                GameObject rimGo = new GameObject("Rim");
                rimGo.transform.SetParent(rrt, false);
                RectTransform rimRt = rimGo.AddComponent<RectTransform>();
                rimRt.anchorMin = Vector2.zero;
                rimRt.anchorMax = Vector2.one;
                rimRt.offsetMin = Vector2.zero;
                rimRt.offsetMax = Vector2.zero;
                Image rowRim = rimGo.AddComponent<Image>();
                rowRim.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
                rowRim.type = Image.Type.Sliced;
                rowRim.color = new Color(0.10f, 0.42f, 0.54f, 0.36f);
                rowRim.raycastTarget = false;

                Image keyBg = CreateSlicedPill(rrt, "KeyCap", new Color(0.05f, 0.24f, 0.34f, 0.94f), out RectTransform krt);
                krt.anchorMin = new Vector2(0f, 0.5f);
                krt.anchorMax = new Vector2(0f, 0.5f);
                krt.pivot = new Vector2(0f, 0.5f);
                krt.anchoredPosition = new Vector2(6f, 0f);
                krt.sizeDelta = new Vector2(26f, 22f);

                TextMeshProUGUI keyTxt = AlfaVanillaUiTheme.CreateTmpText(
                    krt,
                    "KeyText",
                    $"{i + 1}",
                    12.5f,
                    AlfaVanillaUiTheme.TextBright,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold);

                GameObject iconGo = new GameObject("TechIcon");
                iconGo.transform.SetParent(rrt, false);
                RectTransform irt = iconGo.AddComponent<RectTransform>();
                irt.anchorMin = new Vector2(0f, 0.5f);
                irt.anchorMax = new Vector2(0f, 0.5f);
                irt.pivot = new Vector2(0f, 0.5f);
                irt.anchoredPosition = new Vector2(37f, 0f);
                irt.sizeDelta = new Vector2(20f, 20f);
                Image iconImg = iconGo.AddComponent<Image>();
                iconImg.sprite = AlfaVanillaUiTheme.GetTechSprite(rowIconTypes[i]) ?? AlfaVanillaUiTheme.GetSolidDiscSprite();
                iconImg.preserveAspect = true;
                iconImg.raycastTarget = false;

                TextMeshProUGUI lblTxt = AlfaVanillaUiTheme.CreateTmpText(
                    rrt,
                    "ActionLabel",
                    "",
                    12.2f,
                    AlfaVanillaUiTheme.TextBright,
                    TextAlignmentOptions.Left,
                    FontStyles.Bold);
                lblTxt.rectTransform.offsetMin = new Vector2(62f, 0f);
                lblTxt.rectTransform.offsetMax = new Vector2(-94f, 0f);

                TextMeshProUGUI stTxt = AlfaVanillaUiTheme.CreateTmpText(
                    rrt,
                    "StateLabel",
                    "",
                    11.2f,
                    AlfaVanillaUiTheme.TextCyan,
                    TextAlignmentOptions.Right,
                    FontStyles.Bold);
                stTxt.rectTransform.anchorMin = new Vector2(1f, 0f);
                stTxt.rectTransform.anchorMax = new Vector2(1f, 1f);
                stTxt.rectTransform.pivot = new Vector2(1f, 0.5f);
                stTxt.rectTransform.anchoredPosition = new Vector2(-8f, 0f);
                stTxt.rectTransform.sizeDelta = new Vector2(88f, 0f);

                _leftHotkeyRows[i] = new LeftHotkeyRowWidget
                {
                    RowBg = rowBg,
                    RowRim = rowRim,
                    KeyBadgeBg = keyBg,
                    KeyBadgeText = keyTxt,
                    IconImg = iconImg,
                    LabelText = lblTxt,
                    StateText = stTxt
                };
            }

            // Bottom strip inside Left Pod: Live Installed Passive / Console Upgrade Modules overview
            Image upgBoxBg = CreateSlicedPill(card.transform, "InstalledUpgradesBox", new Color(0.02f, 0.09f, 0.14f, 0.86f), out RectTransform uRt);
            uRt.anchorMin = new Vector2(0f, 0f);
            uRt.anchorMax = new Vector2(1f, 0f);
            uRt.pivot = new Vector2(0.5f, 0f);
            uRt.anchoredPosition = new Vector2(0f, 10f);
            uRt.sizeDelta = new Vector2(-24f, 70f);
            _ = upgBoxBg;

            _leftPassiveUpgradesHeaderText = AlfaVanillaUiTheme.CreateTmpText(
                uRt,
                "UpgradesHeader",
                AlfaLoc.Pick("INSTALLED UPGRADES (0/8)", "已安装升级模块 (0/8)", "МОДУЛИ УЛУЧШЕНИЯ (0/8)"),
                10.8f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftPassiveUpgradesHeaderText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftPassiveUpgradesHeaderText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftPassiveUpgradesHeaderText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _leftPassiveUpgradesHeaderText.rectTransform.anchoredPosition = new Vector2(0f, -5f);
            _leftPassiveUpgradesHeaderText.rectTransform.sizeDelta = new Vector2(-18f, 16f);

            _leftPassiveUpgradesListText = AlfaVanillaUiTheme.CreateTmpText(
                uRt,
                "UpgradesList",
                "—",
                11.2f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.TopLeft,
                FontStyles.Bold);
            _leftPassiveUpgradesListText.enableWordWrapping = true;
            _leftPassiveUpgradesListText.rectTransform.offsetMin = new Vector2(9f, 5f);
            _leftPassiveUpgradesListText.rectTransform.offsetMax = new Vector2(-9f, -22f);
        }

        /// <summary>
        /// [NEXT-44] Right HUD Panel:
        ///   1. Reactor Power & Thermal Load + Acoustic Noise Radius bars
        ///   2. 2x2 Mode Pills: [F] Flight Mode, [X] Silent Running, [Z] Depth Hold, [L] Floodlights
        ///   3. Relocated Helm & Weapons Controls Grid (freeing bottom-center 100% clear!)
        /// </summary>
        private void BuildRightTelemetryPod(RectTransform parent)
        {
            GameObject holder = new GameObject("RightTelemetryPod_Holder");
            holder.transform.SetParent(parent, false);
            RectTransform hrt = holder.AddComponent<RectTransform>();
            hrt.anchorMin = new Vector2(1f, 0f);
            hrt.anchorMax = new Vector2(1f, 0f);
            hrt.pivot = new Vector2(1f, 0f);
            hrt.anchoredPosition = new Vector2(-28f, 28f);
            hrt.sizeDelta = new Vector2(396f, 398f);

            Image card = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                holder.transform,
                "RightTelemetryPod",
                AlfaVanillaUiTheme.PanelGlassFill,
                AlfaVanillaUiTheme.RimCyan,
                out _rightPodRimImg,
                raycastTarget: false);

            // Header
            _rightHeaderText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "Header",
                AlfaLoc.Pick("REACTOR, ACOUSTICS & HELM CONTROLS", "核反应堆、声学与操控总览", "РЕАКТОР, АКУСТИКА И УПРАВЛЕНИЕ"),
                12f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightHeaderText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightHeaderText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightHeaderText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _rightHeaderText.rectTransform.anchoredPosition = new Vector2(0f, -8f);
            _rightHeaderText.rectTransform.sizeDelta = new Vector2(-24f, 18f);

            // Power Bar + %
            _rightPowerPctText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "PowerPct",
                AlfaLoc.Pick("PWR 100%", "电力 100%", "ЭНЕРГИЯ 100%"),
                13.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightPowerPctText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightPowerPctText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightPowerPctText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _rightPowerPctText.rectTransform.anchoredPosition = new Vector2(0f, -29f);
            _rightPowerPctText.rectTransform.sizeDelta = new Vector2(-24f, 18f);

            CreateSlicedPill(card.transform, "PowerBarTrack", new Color(0.02f, 0.08f, 0.13f, 0.92f), out RectTransform ptRt);
            ptRt.anchorMin = new Vector2(0f, 1f);
            ptRt.anchorMax = new Vector2(1f, 1f);
            ptRt.pivot = new Vector2(0.5f, 1f);
            ptRt.anchoredPosition = new Vector2(0f, -49f);
            ptRt.sizeDelta = new Vector2(-24f, 9f);

            GameObject pwrFillGo = new GameObject("PowerBarFill");
            pwrFillGo.transform.SetParent(ptRt, false);
            RectTransform pfRt = pwrFillGo.AddComponent<RectTransform>();
            pfRt.anchorMin = Vector2.zero;
            pfRt.anchorMax = Vector2.one;
            pfRt.offsetMin = Vector2.zero;
            pfRt.offsetMax = Vector2.zero;
            _rightPowerBarFill = pwrFillGo.AddComponent<Image>();
            _rightPowerBarFill.sprite = AlfaVanillaUiTheme.GetSceneProgressBarSprite();
            _rightPowerBarFill.type = Image.Type.Filled;
            _rightPowerBarFill.fillMethod = Image.FillMethod.Horizontal;
            _rightPowerBarFill.fillOrigin = 0;
            _rightPowerBarFill.fillAmount = 1f;
            _rightPowerBarFill.color = AlfaVanillaUiTheme.TextCyan;
            _rightPowerBarFill.raycastTarget = false;

            // Acoustic Noise radial arc badge + progress bar
            GameObject noiseTrackRingGo = new GameObject("NoiseArcTrackRing");
            noiseTrackRingGo.transform.SetParent(card.transform, false);
            RectTransform ntrRt = noiseTrackRingGo.AddComponent<RectTransform>();
            ntrRt.anchorMin = new Vector2(0f, 1f);
            ntrRt.anchorMax = new Vector2(0f, 1f);
            ntrRt.pivot = new Vector2(0f, 0.5f);
            ntrRt.anchoredPosition = new Vector2(12f, -78f);
            ntrRt.sizeDelta = new Vector2(22f, 22f);
            _rightNoiseTrackRing = noiseTrackRingGo.AddComponent<Image>();
            _rightNoiseTrackRing.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _rightNoiseTrackRing.preserveAspect = true;
            _rightNoiseTrackRing.color = new Color(0.06f, 0.28f, 0.38f, 0.68f);
            _rightNoiseTrackRing.raycastTarget = false;

            GameObject noiseArcGo = new GameObject("NoiseArcBadge");
            noiseArcGo.transform.SetParent(card.transform, false);
            RectTransform naRt = noiseArcGo.AddComponent<RectTransform>();
            naRt.anchorMin = new Vector2(0f, 1f);
            naRt.anchorMax = new Vector2(0f, 1f);
            naRt.pivot = new Vector2(0f, 0.5f);
            naRt.anchoredPosition = new Vector2(12f, -78f);
            naRt.sizeDelta = new Vector2(22f, 22f);
            _rightNoiseArcBadge = noiseArcGo.AddComponent<Image>();
            _rightNoiseArcBadge.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _rightNoiseArcBadge.type = Image.Type.Filled;
            _rightNoiseArcBadge.fillMethod = Image.FillMethod.Radial360;
            _rightNoiseArcBadge.fillOrigin = 2;
            _rightNoiseArcBadge.fillAmount = 0.25f;
            _rightNoiseArcBadge.preserveAspect = true;
            _rightNoiseArcBadge.color = AlfaVanillaUiTheme.TextCyan;
            _rightNoiseArcBadge.raycastTarget = false;

            _rightNoiseValueText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "NoiseValue",
                AlfaLoc.Pick("NOISE  15m", "噪声半径 15m", "ШУМ 15 м"),
                13f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightNoiseValueText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightNoiseValueText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightNoiseValueText.rectTransform.pivot = new Vector2(0f, 0.5f);
            _rightNoiseValueText.rectTransform.anchoredPosition = new Vector2(40f, -72f);
            _rightNoiseValueText.rectTransform.sizeDelta = new Vector2(-52f, 18f);

            CreateSlicedPill(card.transform, "NoiseBarTrack", new Color(0.02f, 0.08f, 0.13f, 0.92f), out RectTransform ntRt);
            ntRt.anchorMin = new Vector2(0f, 1f);
            ntRt.anchorMax = new Vector2(1f, 1f);
            ntRt.pivot = new Vector2(0f, 0.5f);
            ntRt.anchoredPosition = new Vector2(40f, -86f);
            ntRt.sizeDelta = new Vector2(-52f, 8f);

            GameObject noiseFillGo = new GameObject("NoiseBarFill");
            noiseFillGo.transform.SetParent(ntRt, false);
            RectTransform nfRt = noiseFillGo.AddComponent<RectTransform>();
            nfRt.anchorMin = Vector2.zero;
            nfRt.anchorMax = Vector2.one;
            nfRt.offsetMin = Vector2.zero;
            nfRt.offsetMax = Vector2.zero;
            _rightNoiseBarFill = noiseFillGo.AddComponent<Image>();
            _rightNoiseBarFill.sprite = AlfaVanillaUiTheme.GetSceneProgressBarSprite();
            _rightNoiseBarFill.type = Image.Type.Filled;
            _rightNoiseBarFill.fillMethod = Image.FillMethod.Horizontal;
            _rightNoiseBarFill.fillOrigin = 0;
            _rightNoiseBarFill.fillAmount = 0.25f;
            _rightNoiseBarFill.color = AlfaVanillaUiTheme.TextCyan;
            _rightNoiseBarFill.raycastTarget = false;

            // 2x2 Mode Pills ([F] FLIGHT MODE, [X] SILENT RUN, [Z] DEPTH HOLD, [L] FLOODLIGHTS)
            void MakeModePill(string name, string label, Vector2 topLeftOffset, out Image bg, out TextMeshProUGUI txt)
            {
                bg = CreateSlicedPill(card.transform, name, AlfaVanillaUiTheme.CardIdleFill, out RectTransform prt);
                prt.anchorMin = new Vector2(0f, 1f);
                prt.anchorMax = new Vector2(0f, 1f);
                prt.pivot = new Vector2(0f, 1f);
                prt.anchoredPosition = topLeftOffset;
                prt.sizeDelta = new Vector2(182f, 26f);
                txt = AlfaVanillaUiTheme.CreateTmpText(
                    prt,
                    "Label",
                    label,
                    11.8f,
                    AlfaVanillaUiTheme.TextMuted,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold);
                txt.rectTransform.offsetMin = new Vector2(6f, 0f);
                txt.rectTransform.offsetMax = new Vector2(-6f, 0f);
            }

            MakeModePill("Pill_FlightMode",  AlfaLoc.Pick("[F] FLIGHT MODE", "[F] 海蛾飞行", "[F] ПОЛЁТ"), new Vector2(12f,  -102f), out _pillFlightModeBg,  out _pillFlightModeText);
            MakeModePill("Pill_Silent",      AlfaLoc.Pick("[X] SILENT RUN", "[X] 静默潜航", "[X] ТИХИЙ ХОД"),  new Vector2(202f, -102f), out _pillSilentBg,      out _pillSilentText);
            MakeModePill("Pill_AutoLevel",   AlfaLoc.Pick("[Z] DEPTH HOLD", "[Z] 定深巡航", "[Z] ДЕРЖАТЬ ГЛУБИНУ"),  new Vector2(12f,  -134f), out _pillAutoLevelBg,   out _pillAutoLevelText);
            MakeModePill("Pill_Floodlights", AlfaLoc.Pick("[L] FLOODLIGHTS", "[L] 探照大灯", "[L] ПРОЖЕКТОРЫ"), new Vector2(202f, -134f), out _pillFloodlightsBg, out _pillFloodlightsText);

            // Divider + Subheader for relocated Helm & Weapons Controls Grid
            CreateSlicedPill(card.transform, "ControlsDivider", new Color(0.12f, 0.52f, 0.66f, 0.28f), out RectTransform divRt);
            divRt.anchorMin = new Vector2(0f, 1f);
            divRt.anchorMax = new Vector2(1f, 1f);
            divRt.pivot = new Vector2(0.5f, 1f);
            divRt.anchoredPosition = new Vector2(0f, -168f);
            divRt.sizeDelta = new Vector2(-24f, 1.5f);

            _rightControlsSubheaderText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "ControlsSubheader",
                AlfaLoc.Pick("HELM & WEAPONS CONTROLS", "常规潜航与武器操控键位", "УПРАВЛЕНИЕ ЛОДКОЙ И ОРУЖИЕМ"),
                11.2f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightControlsSubheaderText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightControlsSubheaderText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightControlsSubheaderText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _rightControlsSubheaderText.rectTransform.anchoredPosition = new Vector2(0f, -174f);
            _rightControlsSubheaderText.rectTransform.sizeDelta = new Vector2(-24f, 16f);

            // 2-Column x 5-Row Controls Grid (10 cells)
            for (int i = 0; i < RightControlCellCount; i++)
            {
                int col = i % 2;
                int row = i / 2;
                float cellX = col == 0 ? 12f : 202f;
                float cellY = -194f - row * 38.5f;

                Image cBg = CreateSlicedPill(card.transform, $"CtrlCell_{i}", new Color(0.02f, 0.10f, 0.16f, 0.72f), out RectTransform crt);
                crt.anchorMin = new Vector2(0f, 1f);
                crt.anchorMax = new Vector2(0f, 1f);
                crt.pivot = new Vector2(0f, 1f);
                crt.anchoredPosition = new Vector2(cellX, cellY);
                crt.sizeDelta = new Vector2(182f, 34f);

                Image kBg = CreateSlicedPill(crt, "KeyPill", new Color(0.05f, 0.24f, 0.34f, 0.92f), out RectTransform krt);
                krt.anchorMin = new Vector2(0f, 0.5f);
                krt.anchorMax = new Vector2(0f, 0.5f);
                krt.pivot = new Vector2(0f, 0.5f);
                krt.anchoredPosition = new Vector2(5f, 0f);
                krt.sizeDelta = new Vector2(62f, 23f);
                _ = kBg;

                TextMeshProUGUI kTxt = AlfaVanillaUiTheme.CreateTmpText(
                    krt,
                    "Key",
                    "",
                    10.8f,
                    AlfaVanillaUiTheme.TextCyan,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold);

                TextMeshProUGUI dTxt = AlfaVanillaUiTheme.CreateTmpText(
                    crt,
                    "Desc",
                    "",
                    11.2f,
                    AlfaVanillaUiTheme.TextBright,
                    TextAlignmentOptions.Left,
                    FontStyles.Bold);
                dTxt.rectTransform.offsetMin = new Vector2(72f, 0f);
                dTxt.rectTransform.offsetMax = new Vector2(-6f, 0f);

                _rightControlCells[i] = new RightControlCellWidget
                {
                    CellBg = cBg,
                    KeyText = kTxt,
                    DescText = dTxt
                };
            }
        }

        private void BuildProximityAndOrdnanceCapsules(RectTransform parent)
        {
            // Left Lower Capsule (just below Left Panel, cleanly above Subnautica Health/O2 rings): 6-Way Proximity Clearance
            _proximityPillBg = CreateSlicedPill(parent, "ProximityClearancePill", AlfaVanillaUiTheme.PanelGlassFill, out RectTransform proxRt);
            proxRt.anchorMin = new Vector2(0f, 0.5f);
            proxRt.anchorMax = new Vector2(0f, 0.5f);
            proxRt.pivot = new Vector2(0f, 1f);
            proxRt.anchoredPosition = new Vector2(28f, -252f);
            proxRt.sizeDelta = new Vector2(376f, 36f);

            GameObject proxRimGo = new GameObject("Rim");
            proxRimGo.transform.SetParent(proxRt, false);
            RectTransform proxRimRt = proxRimGo.AddComponent<RectTransform>();
            proxRimRt.anchorMin = Vector2.zero;
            proxRimRt.anchorMax = Vector2.one;
            proxRimRt.offsetMin = Vector2.zero;
            proxRimRt.offsetMax = Vector2.zero;
            _proximityPillRim = proxRimGo.AddComponent<Image>();
            _proximityPillRim.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            _proximityPillRim.type = Image.Type.Sliced;
            _proximityPillRim.color = AlfaVanillaUiTheme.RimCyan;
            _proximityPillRim.raycastTarget = false;

            _proximityPillText = AlfaVanillaUiTheme.CreateTmpText(
                proxRt,
                "ProximityText",
                AlfaLoc.Pick("CLR   BOW >12m  •  KEEL >12m  •  STERN >12m", "净空 艏 >12m • 龙骨 >12m • 艉 >12m", "ЗАЗОР НОС >12 м • КИЛЬ >12 м • КОРМА >12 м"),
                12f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _proximityPillText.rectTransform.offsetMin = new Vector2(10f, 0f);
            _proximityPillText.rectTransform.offsetMax = new Vector2(-10f, 0f);

            // Right Upper Capsule (just above Right Panel): Live Torpedo ([T]) & Creature Decoy ([J]) Ordnance Counter
            _ordnancePillBg = CreateSlicedPill(parent, "OrdnanceAmmoPill", AlfaVanillaUiTheme.PanelGlassFill, out RectTransform ordRt);
            ordRt.anchorMin = new Vector2(1f, 0f);
            ordRt.anchorMax = new Vector2(1f, 0f);
            ordRt.pivot = new Vector2(1f, 0f);
            ordRt.anchoredPosition = new Vector2(-28f, 434f);
            ordRt.sizeDelta = new Vector2(396f, 36f);

            GameObject ordRimGo = new GameObject("Rim");
            ordRimGo.transform.SetParent(ordRt, false);
            RectTransform ordRimRt = ordRimGo.AddComponent<RectTransform>();
            ordRimRt.anchorMin = Vector2.zero;
            ordRimRt.anchorMax = Vector2.one;
            ordRimRt.offsetMin = Vector2.zero;
            ordRimRt.offsetMax = Vector2.zero;
            _ordnancePillRim = ordRimGo.AddComponent<Image>();
            _ordnancePillRim.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            _ordnancePillRim.type = Image.Type.Sliced;
            _ordnancePillRim.color = AlfaVanillaUiTheme.RimCyan;
            _ordnancePillRim.raycastTarget = false;

            _ordnancePillText = AlfaVanillaUiTheme.CreateTmpText(
                ordRt,
                "OrdnanceText",
                AlfaLoc.Pick("[T] TORP 0/16   •   [J] DECOY 0/1", "[T] 鱼雷 • [J] 诱饵", "[T] ТОРПЕДЫ • [J] ПРИМАНКИ"),
                12.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _ordnancePillText.rectTransform.offsetMin = new Vector2(12f, 0f);
            _ordnancePillText.rectTransform.offsetMax = new Vector2(-12f, 0f);
        }

        /// <summary>
        /// [B2-03] Builds the 128x128px Dual-Ring Acoustic Threat Rose above the Right Ordnance Capsule (0 GC pooled blips).
        /// Inner ring scales with own-ship noise radius; outer ring projects 150m relative bearings & red Leviathan diamonds.
        /// </summary>
        private void BuildRightThreatRose(RectTransform parent)
        {
            _threatRoseHolderGo = new GameObject("HelmAcousticThreatRose");
            _threatRoseHolderGo.transform.SetParent(parent, false);
            RectTransform rt = _threatRoseHolderGo.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(1f, 0f);
            rt.anchoredPosition = new Vector2(-28f, 480f);
            rt.sizeDelta = new Vector2(128f, 128f);

            Image bgDisc = _threatRoseHolderGo.AddComponent<Image>();
            bgDisc.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            bgDisc.color = new Color(0.02f, 0.11f, 0.17f, 0.86f);
            bgDisc.raycastTarget = false;

            // Mid 75m reference hairline ring
            GameObject midRingGo = new GameObject("MidRangeRing");
            midRingGo.transform.SetParent(rt, false);
            RectTransform mrt = midRingGo.AddComponent<RectTransform>();
            mrt.anchorMin = mrt.anchorMax = new Vector2(0.5f, 0.5f);
            mrt.pivot = new Vector2(0.5f, 0.5f);
            mrt.sizeDelta = new Vector2(68f, 68f);
            Image midRingImg = midRingGo.AddComponent<Image>();
            midRingImg.sprite = AlfaVanillaUiTheme.GetPingRingSprite();
            midRingImg.color = new Color(0.14f, 0.56f, 0.70f, 0.26f);
            midRingImg.raycastTarget = false;

            // Crosshair hairlines
            CreateSlicedPill(rt, "AxisH", new Color(0.14f, 0.56f, 0.70f, 0.22f), out RectTransform axH);
            axH.anchorMin = axH.anchorMax = axH.pivot = new Vector2(0.5f, 0.5f);
            axH.sizeDelta = new Vector2(114f, 1.4f);
            CreateSlicedPill(rt, "AxisV", new Color(0.14f, 0.56f, 0.70f, 0.22f), out RectTransform axV);
            axV.anchorMin = axV.anchorMax = axV.pivot = new Vector2(0.5f, 0.5f);
            axV.sizeDelta = new Vector2(1.4f, 114f);

            // Dynamic Inner Own-Ship Acoustic Noise Ring
            GameObject innerNoiseGo = new GameObject("InnerOwnNoiseRing");
            innerNoiseGo.transform.SetParent(rt, false);
            _threatRoseInnerNoiseRt = innerNoiseGo.AddComponent<RectTransform>();
            _threatRoseInnerNoiseRt.anchorMin = _threatRoseInnerNoiseRt.anchorMax = new Vector2(0.5f, 0.5f);
            _threatRoseInnerNoiseRt.pivot = new Vector2(0.5f, 0.5f);
            _threatRoseInnerNoiseRt.sizeDelta = new Vector2(116f, 116f);
            _threatRoseInnerNoiseRt.localScale = Vector3.one * 0.25f;
            _threatRoseInnerNoiseImg = innerNoiseGo.AddComponent<Image>();
            _threatRoseInnerNoiseImg.sprite = AlfaVanillaUiTheme.GetPingRingSprite();
            _threatRoseInnerNoiseImg.color = new Color(0.22f, 0.92f, 1.0f, 0.72f);
            _threatRoseInnerNoiseImg.raycastTarget = false;

            // Outer 150m tactical ring
            GameObject outerRingGo = new GameObject("OuterRadarRing");
            outerRingGo.transform.SetParent(rt, false);
            RectTransform ort = outerRingGo.AddComponent<RectTransform>();
            ort.anchorMin = Vector2.zero;
            ort.anchorMax = Vector2.one;
            ort.offsetMin = Vector2.zero;
            ort.offsetMax = Vector2.zero;
            _threatRoseOuterRingImg = outerRingGo.AddComponent<Image>();
            _threatRoseOuterRingImg.sprite = AlfaVanillaUiTheme.GetRadialRingSprite();
            _threatRoseOuterRingImg.color = AlfaVanillaUiTheme.RimCyan;
            _threatRoseOuterRingImg.raycastTarget = false;

            // Center own-ship dot
            GameObject shipDotGo = new GameObject("OwnShipCenterDot");
            shipDotGo.transform.SetParent(rt, false);
            RectTransform sdt = shipDotGo.AddComponent<RectTransform>();
            sdt.anchorMin = sdt.anchorMax = sdt.pivot = new Vector2(0.5f, 0.5f);
            sdt.sizeDelta = new Vector2(7f, 7f);
            Image sdi = shipDotGo.AddComponent<Image>();
            sdi.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
            sdi.color = AlfaVanillaUiTheme.AccentEmerald;
            sdi.raycastTarget = false;

            _threatRoseCaptionText = AlfaVanillaUiTheme.CreateTmpText(
                rt,
                "RoseCaption",
                AlfaLoc.Pick("SONAR 150m", "声呐 150m", "СОНАР 150 м"),
                10.5f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _threatRoseCaptionText.rectTransform.anchorMin = new Vector2(0f, 0f);
            _threatRoseCaptionText.rectTransform.anchorMax = new Vector2(1f, 0f);
            _threatRoseCaptionText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _threatRoseCaptionText.rectTransform.anchoredPosition = new Vector2(0f, -2f);
            _threatRoseCaptionText.rectTransform.sizeDelta = new Vector2(40f, 16f);

            // Pooled contact blips (0 GC)
            for (int i = 0; i < MaxThreatRoseBlips; i++)
            {
                GameObject bGo = new GameObject($"ThreatRoseBlip_{i}");
                bGo.transform.SetParent(rt, false);
                RectTransform brt = bGo.AddComponent<RectTransform>();
                brt.anchorMin = brt.anchorMax = brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(10f, 10f);
                Image bImg = bGo.AddComponent<Image>();
                bImg.sprite = AlfaVanillaUiTheme.GetSolidDiscSprite();
                bImg.raycastTarget = false;
                bGo.SetActive(false);
                _threatRoseBlipPool[i] = new ThreatRoseBlipWidget
                {
                    Root = bGo,
                    Rt = brt,
                    Img = bImg
                };
            }
        }

        /// <summary>
        /// [B2-05] Builds the 320x180px rounded Alterra Auto Reverse CAM-03 Picture-in-Picture window at top-right.
        /// </summary>
        private void BuildAutoReversePipWindow(RectTransform parent)
        {
            _reversePipHolderGo = new GameObject("AutoReverseCam03_PiP");
            _reversePipHolderGo.transform.SetParent(parent, false);
            RectTransform rt = _reversePipHolderGo.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-28f, -106f);
            rt.sizeDelta = new Vector2(320f, 180f);

            _reversePipCanvasGroup = _reversePipHolderGo.AddComponent<CanvasGroup>();
            _reversePipCanvasGroup.alpha = 0f;
            _reversePipCanvasGroup.interactable = false;
            _reversePipCanvasGroup.blocksRaycasts = false;

            Image cardBg = _reversePipHolderGo.AddComponent<Image>();
            cardBg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            cardBg.type = Image.Type.Sliced;
            cardBg.color = AlfaVanillaUiTheme.PanelDeepBg;
            cardBg.raycastTarget = false;

            GameObject maskGo = new GameObject("ViewportMask");
            maskGo.transform.SetParent(rt, false);
            RectTransform maskRt = maskGo.AddComponent<RectTransform>();
            maskRt.anchorMin = Vector2.zero;
            maskRt.anchorMax = Vector2.one;
            maskRt.offsetMin = new Vector2(4f, 4f);
            maskRt.offsetMax = new Vector2(-4f, -4f);
            Image maskImg = maskGo.AddComponent<Image>();
            maskImg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            maskImg.type = Image.Type.Sliced;
            maskImg.color = Color.white;
            maskImg.raycastTarget = false;
            Mask uiMask = maskGo.AddComponent<Mask>();
            uiMask.showMaskGraphic = false;

            GameObject rawGo = new GameObject("FeedRawImage");
            rawGo.transform.SetParent(maskRt, false);
            RectTransform rawRt = rawGo.AddComponent<RectTransform>();
            rawRt.anchorMin = Vector2.zero;
            rawRt.anchorMax = Vector2.one;
            rawRt.offsetMin = Vector2.zero;
            rawRt.offsetMax = Vector2.zero;
            _reversePipRawImg = rawGo.AddComponent<RawImage>();
            _reversePipRawImg.color = Color.white;
            _reversePipRawImg.raycastTarget = false;

            GameObject rimGo = new GameObject("Rim");
            rimGo.transform.SetParent(rt, false);
            RectTransform rimRt = rimGo.AddComponent<RectTransform>();
            rimRt.anchorMin = Vector2.zero;
            rimRt.anchorMax = Vector2.one;
            rimRt.offsetMin = Vector2.zero;
            rimRt.offsetMax = Vector2.zero;
            _reversePipRimImg = rimGo.AddComponent<Image>();
            _reversePipRimImg.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            _reversePipRimImg.type = Image.Type.Sliced;
            _reversePipRimImg.color = AlfaVanillaUiTheme.RimCyan;
            _reversePipRimImg.raycastTarget = false;

            Image topBar = CreateSlicedPill(rt, "TopLabelPill", new Color(0.02f, 0.10f, 0.16f, 0.84f), out RectTransform tbRt);
            tbRt.anchorMin = new Vector2(0f, 1f);
            tbRt.anchorMax = new Vector2(1f, 1f);
            tbRt.pivot = new Vector2(0.5f, 1f);
            tbRt.anchoredPosition = new Vector2(0f, -6f);
            tbRt.sizeDelta = new Vector2(-14f, 24f);
            _ = topBar;

            _reversePipTitleText = AlfaVanillaUiTheme.CreateTmpText(
                tbRt,
                "Title",
                AlfaLoc.Pick("CAM-03 • AFT REVERSE", "CAM-03 • 倒车尾视", "КАМ-03 • ВИД НАЗАД"),
                11.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _reversePipTitleText.rectTransform.offsetMin = new Vector2(10f, 0f);
            _reversePipTitleText.rectTransform.offsetMax = new Vector2(-110f, 0f);

            _reversePipClearanceText = AlfaVanillaUiTheme.CreateTmpText(
                tbRt,
                "SternClearance",
                AlfaLoc.Pick("STERN >12m", "尾距 >12m", "КОРМА >12 м"),
                11.5f,
                AlfaVanillaUiTheme.AccentEmerald,
                TextAlignmentOptions.Right,
                FontStyles.Bold);
            _reversePipClearanceText.rectTransform.offsetMin = new Vector2(140f, 0f);
            _reversePipClearanceText.rectTransform.offsetMax = new Vector2(-10f, 0f);

            _reversePipHolderGo.SetActive(false);
        }

        private float CastSingleHullClearanceRay(Vector3 localOrigin, Vector3 localDir, float maxRange)
        {
            Vector3 worldOrigin = transform.TransformPoint(localOrigin);
            Vector3 worldDir = transform.TransformDirection(localDir);
            int hits = Physics.RaycastNonAlloc(worldOrigin, worldDir, _rayHitBuffer, maxRange, ~0, QueryTriggerInteraction.Ignore);
            float nearest = maxRange + 1f;
            Player p = Player.main;
            Vehicle pv = p != null ? p.GetVehicle() : null;

            for (int i = 0; i < hits; i++)
            {
                Collider c = _rayHitBuffer[i].collider;
                if (c == null) continue;
                if (c.transform.IsChildOf(transform)) continue;
                if (p != null && c.transform.IsChildOf(p.transform)) continue;
                if (pv != null && c.transform.IsChildOf(pv.transform)) continue;
                // Small fish crossing the clearance ray are not grounding hazards.
                var body = c.attachedRigidbody;
                if (body && body.mass < AlfaHullContact.MinImpactMass && body.GetComponentInParent<Creature>()) continue;
                if (_rayHitBuffer[i].distance < nearest)
                {
                    nearest = _rayHitBuffer[i].distance;
                }
            }
            return nearest;
        }

        private void SampleSixWayProximityClearance()
        {
            const float probeMaxMeters = 24f;
            ProximityBowMeters    = CastSingleHullClearanceRay(new Vector3(0f,  0.0f,  30.1f), Vector3.forward, probeMaxMeters);
            ProximitySternMeters  = CastSingleHullClearanceRay(new Vector3(0f,  0.0f, -30.1f), Vector3.back,    probeMaxMeters);
            ProximityKeelMeters   = CastSingleHullClearanceRay(new Vector3(0f, -4.15f,  0.0f), Vector3.down,    probeMaxMeters);
            ProximityDorsalMeters = CastSingleHullClearanceRay(new Vector3(0f,  5.35f,  8.0f), Vector3.up,      probeMaxMeters);
            ProximityPortMeters   = CastSingleHullClearanceRay(new Vector3(-4.15f, 0f,  0.0f), Vector3.left,    probeMaxMeters);
            ProximityStbdMeters   = CastSingleHullClearanceRay(new Vector3( 4.15f, 0f,  0.0f), Vector3.right,   probeMaxMeters);

            float minAny = Mathf.Min(
                Mathf.Min(ProximityBowMeters, ProximitySternMeters),
                Mathf.Min(Mathf.Min(ProximityKeelMeters, ProximityDorsalMeters), Mathf.Min(ProximityPortMeters, ProximityStbdMeters)));
            IsProximityAlertActive = minAny < 12.0f;
        }

        private static string FormatClearanceValue(float meters)
        {
            string unit = AlfaLoc.IsRussianLanguage() ? " м" : "m";
            return meters < 12.0f ? $"{meters:0.0}{unit}" : (meters <= 24.0f ? $"{meters:0}{unit}" : $">12{unit}");
        }

        private float _nextHelmSpriteSearch;

        private void TryApplyCyclopsHelmSprites()
        {
            if (_cyclopsHelmSpritesApplied || Time.unscaledTime < _nextHelmSpriteSearch) return;
            _nextHelmSpriteSearch = Time.unscaledTime + 2f;
            CyclopsHelmHUDManager tpl = AlfaVanillaUiTheme.GetCyclopsHelmHudTemplate();
            if (tpl == null) return;

            _cyclopsHelmSpritesApplied = true;
            try
            {
                if (tpl.fireWarningSprite != null && tpl.fireWarningSprite.sprite != null && _leftFireWarnIcon != null)
                {
                    _leftFireWarnIcon.sprite = tpl.fireWarningSprite.sprite;
                }

                if (tpl.creatureAttackSprite != null && tpl.creatureAttackSprite.sprite != null && _leftCreatureWarnIcon != null)
                {
                    _leftCreatureWarnIcon.sprite = tpl.creatureAttackSprite.sprite;
                }
            }
            catch { }
        }

        private void UpdatePilotHelmUgui()
        {
            AnyShowcasePilotHudActive = ShowcasePilotHud;

            bool viewingExtCam = _sub != null && _sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera;
            bool pdaOpen = false;
            try
            {
                Player p = Player.main;
                PDA pda = p != null ? p.GetPDA() : null;
                pdaOpen = pda != null && pda.isOpen;
            }
            catch { }
            bool shouldShowHelm = !AlfaSubController.SuppressHudForScreenshots &&
                                  (IsPlayerSeated || ShowcasePilotHud) &&
                                  !viewingExtCam &&
                                  !pdaOpen;
            bool shouldShowSonarOnly = !AlfaSubController.SuppressHudForScreenshots &&
                                       IsSonarPulseActive &&
                                       !viewingExtCam &&
                                       !pdaOpen &&
                                       (_sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside);

            bool shouldShowAny = shouldShowHelm || shouldShowSonarOnly;
            if (!shouldShowAny)
            {
                if (_pilotHudCanvasGo != null && _pilotHudCanvasGo.activeSelf)
                {
                    _pilotHudCanvasGo.SetActive(false);
                }
                _reversePipAlpha = 0f;
                _nextHelmReadout = 0f;
                return;
            }

            EnsurePilotHelmUgui();
            if (_pilotHudCanvasGo == null) return;
            if (!_pilotHudCanvasGo.activeSelf)
            {
                _pilotHudCanvasGo.SetActive(true);
            }
            if (!_cyclopsHelmSpritesApplied)
            {
                TryApplyCyclopsHelmSprites();
            }

            if (_pilotHelmPodsRootGo != null && _pilotHelmPodsRootGo.activeSelf != shouldShowHelm)
            {
                _pilotHelmPodsRootGo.SetActive(shouldShowHelm);
            }

            // Projected markers, reticles and the stern camera follow every rendered frame.
            // Instrument text reports physical state at 10 Hz; recreating hundreds of
            // localized strings between physics samples merely dirties the same UI batches.
            if (shouldShowHelm)
            {
                UpdateDualRevolverBoresightAndLockHud();
                UpdateAutoReversePipWindow(_sub != null && _sub.SilentRunning);
                if (Time.unscaledTime >= _nextProximitySample)
                {
                    _nextProximitySample = Time.unscaledTime + 0.125f;
                    SampleSixWayProximityClearance();
                }
            }
            UpdateSonarContactReticles(IsSonarPulseActive);
            if (shouldShowHelm && Time.unscaledTime >= _nextHelmReadout)
            {
                _nextHelmReadout = Time.unscaledTime + 0.1f;
                if (_upgradeSys == null) _upgradeSys = GetComponent<UpgradeConsoleSystem>();
                if (_torpedoSys == null) _torpedoSys = GetComponent<RevolverTorpedoSystem>();
                if (_decoySys == null) _decoySys = GetComponent<DecoyLauncherSystem>();

                bool silent = _sub != null && _sub.SilentRunning;
                bool flightMode = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.IsFlightModeActive;
                bool depthHold = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.CruiseHoldActive;
                bool floodlights = _sub != null && _sub.FloodlightsOn && !silent;
                bool mhdBoost = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.IsSupercavitationBoostActive;
                bool crashBack = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.IsCrashBackBraking;
                Color activeRim = silent ? AlfaVanillaUiTheme.AccentRed : (flightMode ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.RimCyan);
                if (_leftPodRimImg != null) _leftPodRimImg.color = activeRim;
                if (_rightPodRimImg != null) _rightPodRimImg.color = activeRim;
                if (_topCompassRimImg != null) _topCompassRimImg.color = activeRim;

                if (_leftHeaderText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftHeaderText);
                    _leftHeaderText.text = AlfaLoc.Pick("PROPULSION, HULL & [1-9] SYSTEMS", "推进、船体与 [1-9] 系统快捷面板", "ХОД, КОРПУС И СИСТЕМЫ [1–9]");
                }
                if (_leftDepthTagText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftDepthTagText);
                    _leftDepthTagText.text = AlfaLoc.Pick("DEPTH", "当前水深", "ГЛУБИНА");
                }
                if (_rightHeaderText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_rightHeaderText);
                    _rightHeaderText.text = AlfaLoc.Pick("REACTOR, ACOUSTICS & HELM CONTROLS", "核反应堆、声学与操控总览", "РЕАКТОР, АКУСТИКА И УПРАВЛЕНИЕ");
                }

                // 1. Top-Center Compass
                float hdg = transform.eulerAngles.y % 360f;
                if (hdg < 0f) hdg += 360f;
                string[] cardinals = AlfaLoc.IsRussianLanguage() ? RussianCompassCardinals : CompassCardinals;
                string card = cardinals[Mathf.RoundToInt(hdg / 45f) % 8];
                if (_topCompassText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_topCompassText);
                    string modeBadge = flightMode
                        ? AlfaLoc.Pick("  •  FLIGHT MODE", "  •  海蛾飞行模式", "  •  РЕЖИМ ПОЛЁТА")
                        : AlfaLoc.Pick("  •  AR DOME 1.5×", "  •  全景球幕 1.5×", "  •  ПАНОРАМА 1,5×");
                    string boostSuffix = mhdBoost ? AlfaLoc.Pick("  •  MHD 2.1×", "  •  超空泡 2.1×", "  •  МГД 2,1×") : string.Empty;
                    _topCompassText.text = AlfaLoc.Pick(
                        $"ALFA-705 HELM  •  HDG {hdg:000}° {card}{modeBadge}{boostSuffix}",
                        $"阿尔法-705 舰桥  •  航向 {hdg:000}° {card}{modeBadge}{boostSuffix}", $"АЛЬФА-705  •  КУРС {hdg:000}° {card}{modeBadge}{boostSuffix}");
                    _topCompassText.color = silent ? AlfaVanillaUiTheme.AccentRed : ((mhdBoost || flightMode) ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan);
                }

                // 2. Left Pod: Depth, Speed Mode, Hull Integrity, Warnings
                float depthM = Mathf.Max(0f, -transform.position.y);
                float crushM = (_sub != null && _sub.DamageFireSystem != null) ? Mathf.Max(1f, _sub.DamageFireSystem.MaxCrushDepth) : 1700f;
                float crushRatio = depthM / crushM;
                if (_leftDepthValueText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftDepthValueText);
                    string depthUnit = AlfaLoc.IsRussianLanguage() ? " м" : "m";
                    _leftDepthValueText.text = $"{depthM:0}{depthUnit} / {crushM:0}{depthUnit}";
                    _leftDepthValueText.color = crushRatio >= 0.85f
                        ? AlfaVanillaUiTheme.AccentRed
                        : (crushRatio >= 0.70f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextBright);
                }

                bool engineOn = _sub == null || (_sub.EngineRunning && _sub.HasPower);
                float speedMs = (_sub != null && _sub.SubRigidbody != null) ? _sub.SubRigidbody.velocity.magnitude : 0f;
                if (_leftSpeedMsText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftSpeedMsText);
                    _leftSpeedMsText.text = AlfaLoc.Pick($"SPD {speedMs:0.0} m/s", $"航速 {speedMs:0.0} m/s", $"ХОД {speedMs:0.0} м/с");
                }

                AlfaSpeedMode curSpeedMode = _sub != null ? _sub.SpeedMode : AlfaSpeedMode.AheadStandard;
                if (_leftSpeedPillBg != null && _leftSpeedPillText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftSpeedPillText);
                    if (!engineOn)
                    {
                        _leftSpeedPillText.text = AlfaLoc.Pick("ENGINE OFF", "引擎停机", "ДВИГАТЕЛЬ ВЫКЛ.");
                        _leftSpeedPillText.color = AlfaVanillaUiTheme.AccentAmber;
                        _leftSpeedPillBg.color = new Color(0.32f, 0.14f, 0.04f, 0.92f);
                    }
                    else if (crashBack)
                    {
                        _leftSpeedPillText.text = AlfaLoc.Pick("CRASH-BACK", "紧急反推制动", "ЭКСТРЕННЫЙ РЕВЕРС");
                        _leftSpeedPillText.color = AlfaVanillaUiTheme.TextBright;
                        _leftSpeedPillBg.color = new Color(0.52f, 0.10f, 0.08f, 0.96f);
                    }
                    else if (mhdBoost)
                    {
                        _leftSpeedPillText.text = AlfaLoc.Pick("MHD OVERDRIVE", "超空泡过载", "МГД-ФОРСАЖ");
                        _leftSpeedPillText.color = AlfaVanillaUiTheme.AccentEmerald;
                        _leftSpeedPillBg.color = new Color(0.06f, 0.38f, 0.32f, 0.96f);
                    }
                    else
                    {
                        switch (curSpeedMode)
                        {
                            case AlfaSpeedMode.AheadSlow:
                                _leftSpeedPillText.text = AlfaLoc.Pick("AHEAD SLOW", "低速静音 1/3", "МАЛЫЙ ВПЕРЁД");
                                _leftSpeedPillText.color = AlfaVanillaUiTheme.TextCyan;
                                _leftSpeedPillBg.color = AlfaVanillaUiTheme.CardIdleFill;
                                break;
                            case AlfaSpeedMode.AheadFlank:
                                _leftSpeedPillText.text = AlfaLoc.Pick("AHEAD FLANK", "全速突防 MAX", "ПОЛНЫЙ ВПЕРЁД");
                                _leftSpeedPillText.color = (_sub != null && _sub.EngineHeat > 70f)
                                    ? AlfaVanillaUiTheme.AccentRed
                                    : AlfaVanillaUiTheme.AccentAmber;
                                _leftSpeedPillBg.color = new Color(0.36f, 0.12f, 0.06f, 0.94f);
                                break;
                            default:
                                _leftSpeedPillText.text = AlfaLoc.Pick("AHEAD STANDARD", "标准巡航 2/3", "СРЕДНИЙ ВПЕРЁД");
                                _leftSpeedPillText.color = AlfaVanillaUiTheme.AccentEmerald;
                                _leftSpeedPillBg.color = AlfaVanillaUiTheme.CardActiveFill;
                                break;
                        }
                    }
                }

                float hull01 = (_sub != null && _sub.DamageFireSystem != null) ? Mathf.Clamp01(_sub.DamageFireSystem.HealthPercent) : 1f;
                Color hullCol = hull01 < 0.35f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (hull01 < 0.70f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald);
                if (_leftHullBarFill != null)
                {
                    _leftHullBarFill.fillAmount = hull01;
                    _leftHullBarFill.color = hullCol;
                }
                if (_leftHullArcBadge != null)
                {
                    _leftHullArcBadge.fillAmount = hull01;
                    _leftHullArcBadge.color = hullCol;
                }
                if (_leftHullPctText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftHullPctText);
                    _leftHullPctText.text = AlfaLoc.Pick($"HULL {hull01 * 100f:0}%", $"船体 {hull01 * 100f:0}%", $"КОРПУС {hull01 * 100f:0}%");
                    _leftHullPctText.color = hull01 < 0.70f ? hullCol : AlfaVanillaUiTheme.TextBright;
                }

                float warnPulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 6.5f));
                bool fireActive = _sub != null && _sub.DamageFireSystem != null && _sub.DamageFireSystem.ActiveFireCount > 0;
                bool leviathanNear = _sub != null && _sub.DiagnosticsController != null && _sub.DiagnosticsController.HasHostileLeviathanInRange;
                bool breachOrAbandon = _sub != null && _sub.DamageFireSystem != null &&
                                       (_sub.DamageFireSystem.ActiveBreachCount > 0 || _sub.DamageFireSystem.IsAbandonShipActive);
                bool threatActive = leviathanNear || breachOrAbandon;

                if (_leftFireWarnBg != null && _leftFireWarnText != null && _leftFireWarnIcon != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftFireWarnText);
                    if (fireActive)
                    {
                        _leftFireWarnBg.color = new Color(0.55f, 0.08f, 0.06f, 0.95f * warnPulse);
                        _leftFireWarnIcon.color = AlfaVanillaUiTheme.AccentRed;
                        _leftFireWarnText.text = AlfaLoc.Pick("FIRE ALERT", "火灾警报", "ПОЖАР");
                        _leftFireWarnText.color = AlfaVanillaUiTheme.TextBright;
                    }
                    else
                    {
                        _leftFireWarnBg.color = new Color(0.03f, 0.13f, 0.20f, 0.55f);
                        _leftFireWarnIcon.color = new Color(0.50f, 0.72f, 0.80f, 0.40f);
                        _leftFireWarnText.text = AlfaLoc.Pick("FIRE CLEAR", "无火情", "ПОЖАРОВ НЕТ");
                        _leftFireWarnText.color = new Color(0.52f, 0.75f, 0.82f, 0.58f);
                    }
                }

                if (_leftCreatureWarnBg != null && _leftCreatureWarnText != null && _leftCreatureWarnIcon != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftCreatureWarnText);
                    if (threatActive)
                    {
                        _leftCreatureWarnBg.color = leviathanNear
                            ? new Color(0.56f, 0.08f, 0.10f, 0.95f * warnPulse)
                            : new Color(0.52f, 0.18f, 0.04f, 0.95f * warnPulse);
                        _leftCreatureWarnIcon.color = leviathanNear ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.AccentAmber;
                        _leftCreatureWarnText.text = (leviathanNear && breachOrAbandon)
                            ? AlfaLoc.Pick("LEVIATHAN + BREACH", "利维坦 + 裂口", "ЛЕВИАФАН И ПРОБОИНА")
                            : (leviathanNear
                                ? AlfaLoc.Pick("LEVIATHAN THREAT", "利维坦威胁", "УГРОЗА ЛЕВИАФАНА")
                                : AlfaLoc.Pick("HULL BREACH", "船体裂口", "ПРОБОИНА"));
                        _leftCreatureWarnText.color = AlfaVanillaUiTheme.TextBright;
                    }
                    else
                    {
                        _leftCreatureWarnBg.color = new Color(0.03f, 0.13f, 0.20f, 0.55f);
                        _leftCreatureWarnIcon.color = new Color(0.50f, 0.72f, 0.80f, 0.40f);
                        _leftCreatureWarnText.text = AlfaLoc.Pick("THREAT CLEAR", "周边安全", "УГРОЗ НЕТ");
                        _leftCreatureWarnText.color = new Color(0.52f, 0.75f, 0.82f, 0.58f);
                    }
                }

                // 2a-bis. [NEXT-44] Refresh Left [1]~[9] Hotkey Rows + Installed Upgrade Modules Summary
                UpdateLeftHotkeyRowsAndUpgrades(engineOn, curSpeedMode, fireActive, hull01, mhdBoost);

                // 2b. 6-Way Proximity Collision Clearance Capsule (8 Hz raycasts, <12m Bow/Stern/Keel/Flank Alert)

                if (_proximityPillText != null && _proximityPillBg != null && _proximityPillRim != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_proximityPillText);
                    float minAll = Mathf.Min(
                        Mathf.Min(ProximityBowMeters, ProximitySternMeters),
                        Mathf.Min(Mathf.Min(ProximityKeelMeters, ProximityDorsalMeters), Mathf.Min(ProximityPortMeters, ProximityStbdMeters)));
                    float minFlank = Mathf.Min(ProximityDorsalMeters, Mathf.Min(ProximityPortMeters, ProximityStbdMeters));
                    string flankSuffix = minFlank < 12.0f
                        ? (ProximityPortMeters <= minFlank + 0.05f ? AlfaLoc.Pick($" • PORT {ProximityPortMeters:0.0}m", $" • 左舷 {ProximityPortMeters:0.0}m", $" • ЛБ {ProximityPortMeters:0.0} м")
                            : ProximityStbdMeters <= minFlank + 0.05f ? AlfaLoc.Pick($" • STBD {ProximityStbdMeters:0.0}m", $" • 右舷 {ProximityStbdMeters:0.0}m", $" • ПБ {ProximityStbdMeters:0.0} м")
                            : AlfaLoc.Pick($" • TOP {ProximityDorsalMeters:0.0}m", $" • 背脊 {ProximityDorsalMeters:0.0}m", $" • СВЕРХУ {ProximityDorsalMeters:0.0} м"))
                        : string.Empty;

                    if (minAll < 12.0f)
                    {
                        bool criticalClose = minAll < 5.0f;
                        Color alertCol = criticalClose ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.AccentAmber;
                        _proximityPillBg.color = criticalClose
                            ? new Color(0.48f, 0.07f, 0.08f, 0.94f * warnPulse)
                            : new Color(0.42f, 0.18f, 0.04f, 0.92f * warnPulse);
                        _proximityPillRim.color = alertCol;
                        _proximityPillText.text = AlfaLoc.Pick(
                            $"PROX <12m  BOW {FormatClearanceValue(ProximityBowMeters)} • KEEL {FormatClearanceValue(ProximityKeelMeters)} • STERN {FormatClearanceValue(ProximitySternMeters)}{flankSuffix}",
                            $"近距 <12m  艏 {FormatClearanceValue(ProximityBowMeters)} • 龙骨 {FormatClearanceValue(ProximityKeelMeters)} • 艉 {FormatClearanceValue(ProximitySternMeters)}{flankSuffix}", $"БЛИЗКО <12 м  НОС {FormatClearanceValue(ProximityBowMeters)} • КИЛЬ {FormatClearanceValue(ProximityKeelMeters)} • КОРМА {FormatClearanceValue(ProximitySternMeters)}{flankSuffix}");
                        _proximityPillText.color = AlfaVanillaUiTheme.TextBright;
                    }
                    else
                    {
                        _proximityPillBg.color = AlfaVanillaUiTheme.PanelGlassFill;
                        _proximityPillRim.color = activeRim;
                        _proximityPillText.text = AlfaLoc.Pick(
                            $"CLR   BOW {FormatClearanceValue(ProximityBowMeters)}  •  KEEL {FormatClearanceValue(ProximityKeelMeters)}  •  STERN {FormatClearanceValue(ProximitySternMeters)}",
                            $"净空   艏 {FormatClearanceValue(ProximityBowMeters)}  •  龙骨 {FormatClearanceValue(ProximityKeelMeters)}  •  艉 {FormatClearanceValue(ProximitySternMeters)}", $"ЗАЗОР  НОС {FormatClearanceValue(ProximityBowMeters)} • КИЛЬ {FormatClearanceValue(ProximityKeelMeters)} • КОРМА {FormatClearanceValue(ProximitySternMeters)}");
                        _proximityPillText.color = silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.TextCyan;
                    }
                }

                // 2c. Live Torpedo ([T]) & Creature Decoy ([J]) Ordnance Capsule + [B2-04] Dual Revolver Boresight & Lock Reticle
                if (_ordnancePillText != null && _ordnancePillBg != null && _ordnancePillRim != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_ordnancePillText);
                    int torpLoaded = _torpedoSys != null ? _torpedoSys.TotalLoadedTorpedoes : 0;
                    int decoyLoaded = _decoySys != null ? _decoySys.LoadedDecoyCount : 0;
                    int decoyMax = _decoySys != null ? _decoySys.MaxDecoyCapacity : 1;
                    _ordnancePillBg.color = AlfaVanillaUiTheme.PanelGlassFill;
                    _ordnancePillRim.color = activeRim;
                    _ordnancePillText.text = AlfaLoc.Pick(
                        $"[T] TORPEDO {torpLoaded}/18   •   [J] DECOY {decoyLoaded}/{decoyMax}",
                        $"[T] 左轮鱼雷 {torpLoaded}/18   •   [J] 声学诱饵 {decoyLoaded}/{decoyMax}", $"[T] ТОРПЕДЫ {torpLoaded}/18   •   [J] ПРИМАНКИ {decoyLoaded}/{decoyMax}");
                    _ordnancePillText.color = (torpLoaded == 0 && decoyLoaded == 0)
                        ? AlfaVanillaUiTheme.AccentAmber
                        : AlfaVanillaUiTheme.TextBright;
                }



                // 3. Right Pod: Power, Acoustic Noise, 4 Mode Pills & Relocated Helm Controls Grid
                float pwr01 = _sub != null ? Mathf.Clamp01(_sub.PowerPercent) : 1f;
                Color pwrCol = pwr01 < 0.18f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (pwr01 < 0.40f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextCyan);
                if (_rightPowerBarFill != null)
                {
                    _rightPowerBarFill.fillAmount = pwr01;
                    _rightPowerBarFill.color = pwrCol;
                }
                if (_rightPowerPctText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_rightPowerPctText);
                    float heat = _sub != null ? _sub.EngineHeat : 0f;
                    _rightPowerPctText.text = heat >= 2f
                        ? AlfaLoc.Pick($"PWR {pwr01 * 100f:0}%   •   HEAT {heat:0}%", $"电力 {pwr01 * 100f:0}%   •   热负荷 {heat:0}%", $"ЭНЕРГИЯ {pwr01 * 100f:0}%  •  НАГРЕВ {heat:0}%")
                        : AlfaLoc.Pick($"PWR {pwr01 * 100f:0}%", $"电力 {pwr01 * 100f:0}%", $"ЭНЕРГИЯ {pwr01 * 100f:0}%");
                    _rightPowerPctText.color = pwr01 < 0.40f ? pwrCol : AlfaVanillaUiTheme.TextBright;
                }

                float noise01 = _sub != null ? Mathf.Clamp01(_sub.GetCurrentNoiseLevel()) : 0.15f;
                float noiseM = _sub != null ? _sub.GetNoiseRadiusMeters() : 15f;
                Color noiseCol = noise01 > 0.82f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (noise01 > 0.52f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextCyan);
                if (_rightNoiseBarFill != null)
                {
                    _rightNoiseBarFill.fillAmount = noise01;
                    _rightNoiseBarFill.color = noiseCol;
                }
                if (_rightNoiseArcBadge != null)
                {
                    _rightNoiseArcBadge.fillAmount = Mathf.Max(0.08f, noise01);
                    _rightNoiseArcBadge.color = noiseCol;
                }
                if (_rightNoiseValueText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_rightNoiseValueText);
                    _rightNoiseValueText.text = AlfaLoc.Pick($"NOISE  {noiseM:0}m", $"噪声半径  {noiseM:0}m", $"ШУМ {noiseM:0} м");
                    _rightNoiseValueText.color = noiseCol;
                }

                if (_pillFlightModeText != null) _pillFlightModeText.text = AlfaLoc.Pick("[F] FLIGHT MODE", "[F] 海蛾飞行", "[F] ПОЛЁТ");
                if (_pillSilentText != null) _pillSilentText.text = AlfaLoc.Pick("[X] SILENT RUN", "[X] 静默潜航", "[X] ТИХИЙ ХОД");
                if (_pillAutoLevelText != null) _pillAutoLevelText.text = AlfaLoc.Pick("[Z] DEPTH HOLD", "[Z] 定深巡航", "[Z] ДЕРЖАТЬ ГЛУБИНУ");
                if (_pillFloodlightsText != null) _pillFloodlightsText.text = AlfaLoc.Pick("[L] FLOODLIGHTS", "[L] 探照大灯", "[L] ПРОЖЕКТОРЫ");

                SetStatusPillState(_pillFlightModeBg, _pillFlightModeText, flightMode,
                    new Color(0.06f, 0.36f, 0.28f, 0.94f), AlfaVanillaUiTheme.AccentEmerald);
                SetStatusPillState(_pillSilentBg, _pillSilentText, silent,
                    new Color(0.48f, 0.07f, 0.09f, 0.94f), AlfaVanillaUiTheme.AccentRed);
                SetStatusPillState(_pillAutoLevelBg, _pillAutoLevelText, depthHold,
                    AlfaVanillaUiTheme.CardActiveFill, AlfaVanillaUiTheme.TextCyan);
                SetStatusPillState(_pillFloodlightsBg, _pillFloodlightsText, floodlights,
                    new Color(0.08f, 0.28f, 0.38f, 0.90f), AlfaVanillaUiTheme.RimHoverBright);

                UpdateRightHelmControlsGrid(flightMode);

                // 3b. [B2-03] Update 128x128px Dual-Ring Acoustic Threat Rose (0 GC)
                UpdateRightThreatRose(noiseM, noiseCol, silent, warnPulse);


            }


        }

        private void SetLeftHotkeyRowVisual(
            int index,
            string label,
            string stateText,
            bool isActive,
            bool isAvailable,
            Color activeAccent)
        {
            if (index < 0 || index >= LeftHotkeyRowCount) return;
            LeftHotkeyRowWidget row = _leftHotkeyRows[index];
            if (row == null) return;

            if (row.KeyBadgeText != null) AlfaVanillaUiTheme.ApplyTmpFont(row.KeyBadgeText);
            if (row.LabelText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(row.LabelText);
                row.LabelText.text = label;
            }
            if (row.StateText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(row.StateText);
                row.StateText.text = stateText;
            }

            if (isActive)
            {
                if (row.RowBg != null) row.RowBg.color = new Color(activeAccent.r * 0.24f, activeAccent.g * 0.26f, activeAccent.b * 0.30f, 0.94f);
                if (row.RowRim != null) row.RowRim.color = activeAccent;
                if (row.KeyBadgeBg != null) row.KeyBadgeBg.color = new Color(activeAccent.r * 0.45f, activeAccent.g * 0.48f, activeAccent.b * 0.52f, 0.96f);
                if (row.IconImg != null) row.IconImg.color = Color.white;
                if (row.LabelText != null) row.LabelText.color = AlfaVanillaUiTheme.TextBright;
                if (row.StateText != null) row.StateText.color = activeAccent;
            }
            else if (isAvailable)
            {
                if (row.RowBg != null) row.RowBg.color = new Color(0.02f, 0.11f, 0.17f, 0.74f);
                if (row.RowRim != null) row.RowRim.color = new Color(0.12f, 0.44f, 0.56f, 0.40f);
                if (row.KeyBadgeBg != null) row.KeyBadgeBg.color = new Color(0.05f, 0.24f, 0.34f, 0.92f);
                if (row.IconImg != null) row.IconImg.color = new Color(0.82f, 0.96f, 1.0f, 0.92f);
                if (row.LabelText != null) row.LabelText.color = AlfaVanillaUiTheme.TextBright;
                if (row.StateText != null) row.StateText.color = AlfaVanillaUiTheme.TextCyan;
            }
            else
            {
                if (row.RowBg != null) row.RowBg.color = new Color(0.02f, 0.07f, 0.11f, 0.52f);
                if (row.RowRim != null) row.RowRim.color = new Color(0.08f, 0.24f, 0.32f, 0.22f);
                if (row.KeyBadgeBg != null) row.KeyBadgeBg.color = new Color(0.04f, 0.13f, 0.19f, 0.65f);
                if (row.IconImg != null) row.IconImg.color = new Color(0.45f, 0.62f, 0.70f, 0.42f);
                if (row.LabelText != null) row.LabelText.color = new Color(0.52f, 0.70f, 0.78f, 0.55f);
                if (row.StateText != null) row.StateText.color = new Color(0.46f, 0.62f, 0.70f, 0.52f);
            }
        }

        private void UpdateLeftHotkeyRowsAndUpgrades(
            bool engineOn,
            AlfaSpeedMode speedMode,
            bool fireActive,
            float hull01,
            bool mhdBoost)
        {
            var propulsion = _sub?.PumpJetController;
            string SpeedLabel(float metersPerSecond) => propulsion == null || !propulsion.HasCyclopsCruiseReference
                ? "—" : AlfaLoc.IsRussianLanguage() ? $"{metersPerSecond:0.0} м/с" : $"{metersPerSecond:0.0} m/s";
            // [1] Ahead Slow
            bool slowOn = engineOn && speedMode == AlfaSpeedMode.AheadSlow;
            SetLeftHotkeyRowVisual(
                0,
                AlfaLoc.Pick("Ahead Slow (1/3)", "低速静音档 (1/3)", "Малый ход (1/3)"),
                slowOn ? AlfaLoc.Pick("ACTIVE", "当前档位", "ВКЛ.") : SpeedLabel(propulsion?.AheadSlowMaxSpeed ?? 0f),
                slowOn,
                true,
                AlfaVanillaUiTheme.TextCyan);

            // [2] Ahead Standard
            bool stdOn = engineOn && speedMode == AlfaSpeedMode.AheadStandard;
            SetLeftHotkeyRowVisual(
                1,
                AlfaLoc.Pick("Ahead Standard (2/3)", "标准巡航档 (2/3)", "Средний ход (2/3)"),
                stdOn ? AlfaLoc.Pick("ACTIVE", "当前档位", "ВКЛ.") : SpeedLabel(propulsion?.AheadStandardMaxSpeed ?? 0f),
                stdOn,
                true,
                AlfaVanillaUiTheme.AccentEmerald);

            // [3] Ahead Flank
            bool flankOn = engineOn && speedMode == AlfaSpeedMode.AheadFlank;
            SetLeftHotkeyRowVisual(
                2,
                AlfaLoc.Pick("Ahead Flank (MAX)", "全速突防档 (MAX)", "Полный ход (макс.)"),
                flankOn ? AlfaLoc.Pick("ACTIVE", "当前档位", "ВКЛ.") : SpeedLabel(propulsion?.AheadFlankMaxSpeed ?? 0f),
                flankOn,
                true,
                AlfaVanillaUiTheme.AccentAmber);

            // [4] Fire Suppression
            bool hasFireMod = _upgradeSys != null && _upgradeSys.HasFireSuppression;
            float fireCdRem = (_sub != null && _sub.DamageFireSystem != null)
                ? Mathf.Max(0f, _sub.DamageFireSystem.FireSuppressionCooldown - (Time.time - _sub.DamageFireSystem.LastFireSuppressionTime))
                : 0f;
            string fireState = !hasFireMod
                ? AlfaLoc.Pick("NO MOD", "未装模块", "НЕТ МОДУЛЯ")
                : (fireCdRem > 0.2f
                    ? AlfaLoc.Pick($"CD {fireCdRem:0}s", $"冷却 {fireCdRem:0}s", $"ЖДАТЬ {fireCdRem:0} с")
                    : (fireActive ? AlfaLoc.Pick("FIRE! PRESS", "按4灭火!", "ПОЖАР! [4]") : AlfaLoc.Pick("READY", "待命就绪", "ГОТОВО")));
            SetLeftHotkeyRowVisual(
                3,
                AlfaLoc.Pick("Fire Suppression", "全舰自动灭火", "Пожаротушение"),
                fireState,
                hasFireMod && fireActive && fireCdRem <= 0.2f,
                hasFireMod,
                AlfaVanillaUiTheme.AccentRed);

            // [5] Auto-Repair
            bool hasRepairBoost = _upgradeSys != null && _upgradeSys.HasDockingBayRepair;
            bool repairingNow = IsAutoRepairActive && (hull01 < 0.999f || (_sub != null && _sub.DamageFireSystem != null && _sub.DamageFireSystem.ActiveBreachCount > 0));
            string repairState = IsAutoRepairActive
                ? (repairingNow
                    ? AlfaLoc.Pick(hasRepairBoost ? "FIX 2×" : "REPAIRING", hasRepairBoost ? "双倍修复" : "正在修复", hasRepairBoost ? "РЕМОНТ ×2" : "РЕМОНТ")
                    : AlfaLoc.Pick("ONLINE", "已开启", "ВКЛ."))
                : AlfaLoc.Pick("STANDBY", "待命", "ОЖИДАНИЕ");
            SetLeftHotkeyRowVisual(
                4,
                AlfaLoc.Pick("Auto-Repair System", "全舰自动修理", "Авторемонт"),
                repairState,
                IsAutoRepairActive,
                true,
                AlfaVanillaUiTheme.AccentEmerald);

            // [6] Energy Shield
            bool hasShieldMod = _upgradeSys != null && _upgradeSys.HasShieldModule;
            bool shieldOn = _sub != null && _sub.ShieldActive;
            string shieldState = !hasShieldMod
                ? AlfaLoc.Pick("NO MOD", "未装模块", "НЕТ МОДУЛЯ")
                : (shieldOn ? AlfaLoc.Pick("ONLINE", "护盾激活", "ВКЛ.") : AlfaLoc.Pick("READY", "就绪", "ГОТОВО"));
            SetLeftHotkeyRowVisual(
                5,
                AlfaLoc.Pick("Hex Energy Shield", "六角能量护盾", "Энергощит"),
                shieldState,
                shieldOn,
                hasShieldMod,
                AlfaVanillaUiTheme.TextCyan);

            // [7] Terrain Contour Sonar
            bool hasSonarMod = _upgradeSys != null && _upgradeSys.HasSonarModule;
            string sonarState = IsSonarPulseActive
                ? AlfaLoc.Pick("SCANNING", "等高扫描", "СКАНИРОВАНИЕ")
                : (hasSonarMod ? AlfaLoc.Pick("MOD 260m", "增程就绪", "ДО 260 м") : AlfaLoc.Pick("READY", "就绪", "ГОТОВО"));
            SetLeftHotkeyRowVisual(
                6,
                AlfaLoc.Pick("Terrain Sonar", "主动地形声呐", "Сонар рельефа"),
                sonarState,
                IsSonarPulseActive,
                true,
                AlfaVanillaUiTheme.RimHoverBright);

            // [8] Creature Decoy
            int decLoaded = _decoySys != null ? _decoySys.LoadedDecoyCount : 0;
            int decMax = _decoySys != null ? _decoySys.MaxDecoyCapacity : 1;
            string decoyState = decLoaded > 0
                ? $"{decLoaded}/{decMax}"
                : AlfaLoc.Pick("EMPTY", "弹管空", "ПУСТО");
            SetLeftHotkeyRowVisual(
                7,
                AlfaLoc.Pick("Launch Decoy", "投放生物诱饵", "Выпуск приманки"),
                decoyState,
                false,
                decLoaded > 0,
                AlfaVanillaUiTheme.TextCyan);

            // [9] MHD Supercavitation Overdrive
            bool hasMhd = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.HasMhdOverdriveInstalled;
            float mhdCd = (_sub != null && _sub.PumpJetController != null) ? _sub.PumpJetController.SupercavitationCooldownRemaining : 0f;
            string mhdState = !hasMhd
                ? AlfaLoc.Pick("NO MOD", "未装模块", "НЕТ МОДУЛЯ")
                : (mhdBoost
                    ? AlfaLoc.Pick("2.1× ON", "2.1× 激发", "2,1× ВКЛ.")
                    : (mhdCd > 0.2f ? AlfaLoc.Pick($"CD {mhdCd:0}s", $"冷却 {mhdCd:0}s", $"ЖДАТЬ {mhdCd:0} с") : AlfaLoc.Pick("READY", "就绪", "ГОТОВО")));
            SetLeftHotkeyRowVisual(
                8,
                AlfaLoc.Pick("MHD Overdrive", "超空泡过载冲刺", "МГД-форсаж"),
                mhdState,
                mhdBoost,
                hasMhd,
                AlfaVanillaUiTheme.AccentEmerald);

            // Bottom summary of all installed 8-slot console upgrades (cached by state + language hash -> 0 B/frame GC!)
            int slotCount = _upgradeSys != null ? _upgradeSys.InstalledSlotCount : 0;
            int depthTier = (_sub != null && _sub.DamageFireSystem != null) ? _sub.DamageFireSystem.DepthModuleTier : 0;
            int mask = 0;
            if (_upgradeSys != null)
            {
                if (_upgradeSys.EngineEfficiencyMultiplier < 0.99f) mask |= 1 << 0;
                if (_upgradeSys.HasThermalReactor) mask |= 1 << 1;
                if (_upgradeSys.HasDockingBayRepair) mask |= 1 << 2;
                if (_upgradeSys.HasDecoyTubeUpgrade) mask |= 1 << 3;
                if (_upgradeSys.HasAnechoicCoating) mask |= 1 << 4;
                if (_upgradeSys.HasCherenkovCogen) mask |= 1 << 5;
                if (_upgradeSys.HasShieldModule) mask |= 1 << 6;
                if (_upgradeSys.HasSonarModule) mask |= 1 << 7;
                if (_upgradeSys.HasFireSuppression) mask |= 1 << 8;
                if (_upgradeSys.HasMhdOverdrive) mask |= 1 << 9;
            }
            int language = AlfaLoc.IsChineseLanguage() ? 1 : AlfaLoc.IsRussianLanguage() ? 2 : 0;
            string navigation = _upgradeSys != null ? _upgradeSys.NavigationReadout : "";
            int upgHash = navigation.GetHashCode() ^ (slotCount * 7919) ^ (depthTier * 397) ^ (mask << 4) ^ language;
            if (upgHash != _cachedUpgradeHudHash)
            {
                _cachedUpgradeHudHash = upgHash;
                _cachedUpgradeHudHeader = AlfaLoc.Pick(
                    $"INSTALLED UPGRADE MODULES ({slotCount}/{UpgradeConsoleSystem.MaxUpgradeSlots})",
                    $"已安装升级模块 ({slotCount}/{UpgradeConsoleSystem.MaxUpgradeSlots})", $"МОДУЛИ УЛУЧШЕНИЯ ({slotCount}/{UpgradeConsoleSystem.MaxUpgradeSlots})");

                if (_upgradeSys == null || slotCount <= 0)
                {
                    _cachedUpgradeHudSummary = AlfaLoc.Pick(
                        "None installed (Load modules in 8-Slot Console)",
                        "暂无已安装模块（可在8槽升级台装配）", "Нет модулей. Установите их в консоль на 8 ячеек.");
                }
                else
                {
                    _scratchUpgradeBadges.Clear();
                    if (depthTier > 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick($"Depth MK{depthTier}", $"抗压MK{depthTier}", $"Глубина МК{depthTier}"));
                    if ((mask & (1 << 0)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Efficiency", "引擎节能", "Экономичность"));
                    if ((mask & (1 << 1)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Thermal", "热能发电", "Термогенератор"));
                    if ((mask & (1 << 2)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Dock Repair", "机库维修", "Ремонт в доке"));
                    if ((mask & (1 << 3)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Decoy 5×", "五联诱饵", "Приманки ×5"));
                    if ((mask & (1 << 4)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Anechoic", "消声瓦", "Шумопоглощение"));
                    if ((mask & (1 << 5)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Cherenkov", "切伦科夫联产", "Излучение Черенкова"));
                    if ((mask & (1 << 6)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Shield", "护盾", "Щит"));
                    if ((mask & (1 << 7)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("Sonar", "声呐", "Сонар"));
                    if ((mask & (1 << 8)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("FireSupp", "自动灭火", "Пожаротушение"));
                    if ((mask & (1 << 9)) != 0) _scratchUpgradeBadges.Add(AlfaLoc.Pick("MHD 2.1×", "磁流体超空泡", "МГД 2,1×"));

                    _cachedUpgradeHudSummary = _scratchUpgradeBadges.Count > 0
                        ? string.Join("  •  ", _scratchUpgradeBadges)
                        : AlfaLoc.Pick("Active console modules online", "升级台模块在线", "Модули консоли включены");
                }
            }

            if (_leftPassiveUpgradesHeaderText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_leftPassiveUpgradesHeaderText);
                if (!ReferenceEquals(_leftPassiveUpgradesHeaderText.text, _cachedUpgradeHudHeader))
                {
                    _leftPassiveUpgradesHeaderText.text = _cachedUpgradeHudHeader;
                }
            }

            if (_leftPassiveUpgradesListText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_leftPassiveUpgradesListText);
                if (!string.IsNullOrEmpty(navigation) && !_cachedUpgradeHudSummary.EndsWith(navigation, StringComparison.Ordinal))
                    _cachedUpgradeHudSummary += "\n" + navigation;
                if (!ReferenceEquals(_leftPassiveUpgradesListText.text, _cachedUpgradeHudSummary))
                {
                    _leftPassiveUpgradesListText.text = _cachedUpgradeHudSummary;
                }
                _leftPassiveUpgradesListText.color = (_upgradeSys == null || slotCount <= 0)
                    ? AlfaVanillaUiTheme.TextMuted
                    : AlfaVanillaUiTheme.TextCyan;
            }
        }

        internal string VisibleLeaveSeatKey
        {
            get
            {
                var text = _rightControlCells[9]?.KeyText;
                return text && text.isActiveAndEnabled ? text.text : null;
            }
        }
        private void UpdateRightHelmControlsGrid(bool flightMode)
        {
            if (_rightControlsSubheaderText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_rightControlsSubheaderText);
                _rightControlsSubheaderText.text = flightMode
                    ? AlfaLoc.Pick("SEAMOTH FLIGHT CONTROLS", "海蛾飞行模式操控键位", "УПРАВЛЕНИЕ В РЕЖИМЕ «МОТЫЛЬКА»")
                    : AlfaLoc.Pick("HELM & WEAPONS CONTROLS", "常规潜航与武器操控键位", "УПРАВЛЕНИЕ ЛОДКОЙ И ОРУЖИЕМ");
                _rightControlsSubheaderText.color = flightMode ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextMuted;
            }

            void SetCtrl(int idx, string keyCap, string desc, bool highlight = false)
            {
                if (idx < 0 || idx >= RightControlCellCount) return;
                RightControlCellWidget c = _rightControlCells[idx];
                if (c == null) return;
                if (c.KeyText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(c.KeyText);
                    c.KeyText.text = keyCap;
                    c.KeyText.color = highlight ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan;
                }
                if (c.DescText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(c.DescText);
                    c.DescText.text = desc;
                    c.DescText.color = highlight ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextBright;
                }
            }

            SetCtrl(0, "W / S", flightMode
                ? AlfaLoc.Pick("Nose Fly", "指向潜航", "Ход по курсу")
                : AlfaLoc.Pick("Ahead / Back", "前进 / 倒车", "Вперёд / назад"), flightMode);
            SetCtrl(1, "A / D", flightMode
                ? AlfaLoc.Pick("Strafe L/R", "左右横移", "Вбок")
                : AlfaLoc.Pick("Turn Yaw", "左右转向", "Поворот"), flightMode);
            SetCtrl(2, "Q / E", AlfaLoc.Pick("Strafe L/R", "左右平移", "Вбок"));
            SetCtrl(3, AlfaLoc.Pick("Spc / C", "空格 / C", "Пробел / C"), AlfaLoc.Pick("Ascend / Dive", "上浮 / 下潜", "Вверх / вниз"));
            SetCtrl(4, AlfaLoc.Pick("Mouse", "鼠标", "Мышь"), flightMode
                ? AlfaLoc.Pick("Pitch & Yaw", "自由俯仰转向", "Тангаж и курс")
                : AlfaLoc.Pick("Free Look", "球幕自由环视", "Обзор"), flightMode);
            SetCtrl(5, "Shift", AlfaLoc.Pick("MHD Boost", "超空泡冲刺", "МГД-форсаж"));
            SetCtrl(6, "T", AlfaLoc.Pick("Fire Torpedo", "发射左轮鱼雷", "Пуск торпеды"));
            SetCtrl(7, "J", AlfaLoc.Pick("Drop Decoy", "投放声学诱饵", "Выпуск приманки"));
            SetCtrl(8, "V / H", AlfaLoc.Pick("Cam / Horn", "外摄 / 汽笛", "Камера / гудок"));
            var leaveKey = Plugin.LeaveHelmKey?.Value ?? KeyCode.B;
            SetCtrl(9, leaveKey == KeyCode.None ? "Esc" : leaveKey.ToString(),
                AlfaLoc.Pick("Leave pilot seat", "离开驾驶座", "Покинуть кресло"), true);
        }

        private void UpdateBowReference()
        {
            if (_bowReference == null || !_pilotHudCanvasGo.activeInHierarchy) return;
            Camera cam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            bool show = IsPlayerSeated && cam != null && _sub != null && (_sub.ExternalCameras == null || !_sub.ExternalCameras.IsViewingCamera);
            if (show)
            {
                Vector3 point = cam.WorldToScreenPoint(cam.transform.position + transform.forward * 100f);
                show = point.z > 0f && cam.pixelRect.Contains(new Vector2(point.x, point.y));
                if (show)
                {
                    // Overlay canvas coordinates are screen pixels. Use normalized canvas anchors,
                    // independent of the ship's world transform and CanvasScaler resolution.
                    Rect pixelRect = _pilotHudCanvasGo.GetComponent<Canvas>().pixelRect;
                    Vector2 anchor = Rect.PointToNormalized(pixelRect, point);
                    if (_bowReference.anchorMin != anchor || _bowReference.anchorMax != anchor)
                    {
                        _bowReference.anchorMin = _bowReference.anchorMax = anchor;
                        _bowReference.anchoredPosition = Vector2.zero;
                    }
                }
            }
            if (_bowReference.gameObject.activeSelf != show) _bowReference.gameObject.SetActive(show);
        }

        private void UpdateDualRevolverBoresightAndLockHud()
        {
            if (_torpedoSys != null)
            {
                int stateHash = (_torpedoSys.AmmoRevision * 397) ^ (_torpedoSys.LeftDrumIndex * 17) ^ _torpedoSys.RightDrumIndex;
                if (stateHash != _cachedTorpStateHash || _cachedLeftDrumTypes == null || _cachedRightDrumTypes == null)
                {
                    _cachedTorpStateHash = stateHash;
                    _cachedLeftDrumTypes = _torpedoSys.GetChamberSnapshot(true);
                    _cachedRightDrumTypes = _torpedoSys.GetChamberSnapshot(false);
                }

                void RefreshDrumDots(Image[] dots, TechType[] chambers, int activeIdx)
                {
                    for (int i = 0; i < ChambersPerMiniDrum; i++)
                    {
                        Image d = dots[i];
                        if (d == null) continue;
                        TechType tt = (chambers != null && i < chambers.Length) ? chambers[i] : TechType.None;
                        bool isActive = (i == activeIdx) && tt != TechType.None;
                        if (tt == TechType.WhirlpoolTorpedo)
                        {
                            d.color = isActive ? Color.white : new Color(0.20f, 0.92f, 1.0f, 0.88f);
                        }
                        else if (tt != TechType.None && tt == AlfaCustomModulesCraftable.ExplosiveRound)
                        {
                            d.color = isActive ? Color.white : new Color(1f, 0.53f, 0.2f, 0.95f);
                        }
                        else if (tt == TechType.GasTorpedo)
                        {
                            d.color = isActive ? new Color(0.75f, 1.0f, 0.72f, 1f) : new Color(0.32f, 0.96f, 0.44f, 0.88f);
                        }
                        else
                        {
                            d.color = new Color(0.14f, 0.32f, 0.40f, 0.30f);
                        }
                        Vector3 scale = isActive ? Vector3.one * 1.28f : Vector3.one;
                        if (d.rectTransform.localScale != scale) d.rectTransform.localScale = scale;
                    }
                }

                RefreshDrumDots(_portMiniDrumDots, _cachedLeftDrumTypes, _torpedoSys.LeftDrumIndex);
                RefreshDrumDots(_stbdMiniDrumDots, _cachedRightDrumTypes, _torpedoSys.RightDrumIndex);

                if (_boresightAmmoText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_boresightAmmoText);
                    if (ShowcasePilotHud)
                    {
                        _boresightAmmoText.text = string.Empty;
                    }
                    else
                    {
                        TechType nextType = _torpedoSys.NextTubeRound;
                        if (nextType == TechType.None && _cachedLeftDrumTypes != null)
                        {
                            for (int o = 0; o < ChambersPerMiniDrum; o++)
                            {
                                TechType cand = _cachedLeftDrumTypes[(_torpedoSys.LeftDrumIndex + o) % ChambersPerMiniDrum];
                                if (cand != TechType.None) { nextType = cand; break; }
                            }
                        }
                        if (nextType == TechType.None && _cachedRightDrumTypes != null)
                        {
                            for (int o = 0; o < ChambersPerMiniDrum; o++)
                            {
                                TechType cand = _cachedRightDrumTypes[(_torpedoSys.RightDrumIndex + o) % ChambersPerMiniDrum];
                                if (cand != TechType.None) { nextType = cand; break; }
                            }
                        }

                        string ammoLabel = nextType == TechType.WhirlpoolTorpedo
                            ? AlfaLoc.Pick("VORTEX", "涡流弹", "ВИХРЕВАЯ")
                            : nextType == TechType.GasTorpedo
                                ? AlfaLoc.Pick("GAS", "毒气弹", "ГАЗОВАЯ")
                                : nextType != TechType.None && nextType == AlfaCustomModulesCraftable.ExplosiveRound
                                    ? AlfaLoc.Pick("EXPLOSIVE", "爆炸弹", "ФУГАСНАЯ") : AlfaLoc.Pick("EMPTY", "弹仓空", "ПУСТО");
                        _boresightAmmoText.text = $"{ammoLabel}  •  {_torpedoSys.LeftLoadedCount}|{_torpedoSys.RightLoadedCount}";
                        _boresightAmmoText.color = nextType == TechType.None
                            ? new Color(1f, 0.72f, 0.22f, 0.68f)
                            : new Color(0.38f, 0.92f, 1.0f, 0.72f);
                    }
                }
            }

            // Project 0.9s Semi-Active Acoustic Lock Diamond
            if (_torpLockWidgetRoot == null || _pilotHudRootRt == null) return;
            Transform trackTf = CurrentLockedTarget != null ? CurrentLockedTarget : (CurrentLockProgress01 > 0.08f ? _acquiringTarget : null);
            Camera cam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (trackTf != null && cam != null)
            {
                Vector3 screen = cam.WorldToScreenPoint(trackTf.position);
                if (screen.z > 1f &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        _pilotHudRootRt,
                        new Vector2(screen.x, screen.y),
                        null,
                        out Vector2 localPt))
                {
                    if (!_torpLockWidgetRoot.activeSelf) _torpLockWidgetRoot.SetActive(true);
                    _torpLockWidgetRt.anchoredPosition = localPt;
                    bool isLocked = CurrentLockedTarget != null;
                    float distM = Vector3.Distance(cam.transform.position, trackTf.position);
                    float diaSize = isLocked ? 44f : Mathf.Lerp(68f, 44f, CurrentLockProgress01);
                    if (_torpLockDiamondRt != null)
                    {
                        _torpLockDiamondRt.sizeDelta = new Vector2(diaSize, diaSize);
                    }
                    Color lockCol = isLocked ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.AccentAmber;
                    if (_torpLockDiamondImg != null) _torpLockDiamondImg.color = lockCol;
                    if (_torpLockLabelText != null)
                    {
                        AlfaVanillaUiTheme.ApplyTmpFont(_torpLockLabelText);
                        _torpLockLabelText.color = lockCol;
                        _torpLockLabelText.text = isLocked
                            ? AlfaLoc.Pick($"LOCKED • {distM:0}m", $"已锁定 • {distM:0}m", $"ЗАХВАТ • {distM:0} м")
                            : AlfaLoc.Pick($"LOCKING {CurrentLockProgress01 * 100f:0}%", $"声学截获 {CurrentLockProgress01 * 100f:0}%", $"ЗАХВАТ {CurrentLockProgress01 * 100f:0}%");
                    }
                    return;
                }
            }

            if (_torpLockWidgetRoot.activeSelf)
            {
                _torpLockWidgetRoot.SetActive(false);
            }
        }

        private void UpdateRightThreatRose(float noiseMeters, Color noiseColor, bool silent, float warnPulse)
        {
            if (_threatRoseHolderGo == null) return;
            const float radarRangeM = 150f;
            const float maxPlotRadiusPx = 54f;

            if (_threatRoseInnerNoiseRt != null && _threatRoseInnerNoiseImg != null)
            {
                float normNoise = Mathf.Clamp(noiseMeters / radarRangeM, 0.14f, 0.92f);
                _threatRoseInnerNoiseRt.localScale = Vector3.one * normNoise;
                _threatRoseInnerNoiseImg.color = silent
                    ? new Color(1.0f, 0.24f, 0.24f, 0.72f)
                    : new Color(noiseColor.r, noiseColor.g, noiseColor.b, 0.72f);
            }

            bool hasLeviathan = _sub != null && _sub.DiagnosticsController != null && _sub.DiagnosticsController.HasHostileLeviathanInRange;
            if (_threatRoseOuterRingImg != null)
            {
                _threatRoseOuterRingImg.color = hasLeviathan
                    ? new Color(1.0f, 0.22f, 0.22f, 0.75f + 0.25f * warnPulse)
                    : (silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.RimCyan);
            }
            if (_threatRoseCaptionText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_threatRoseCaptionText);
                _threatRoseCaptionText.text = AlfaLoc.Pick($"THREAT 150m", $"声学罗盘 150m", $"УГРОЗЫ 150 м");
                _threatRoseCaptionText.color = hasLeviathan ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.TextMuted;
            }

            int used = 0;
            if (_sub != null && _sub.DiagnosticsController != null)
            {
                IReadOnlyList<ThreatRadarContact> contacts = _sub.DiagnosticsController.ThreatContactsReadOnly;
                Sprite diaSprite = GetDiamondSprite(outlineOnly: false);
                Sprite dotSprite = AlfaVanillaUiTheme.GetSolidDiscSprite();

                for (int i = 0; i < contacts.Count && used < MaxThreatRoseBlips; i++)
                {
                    ThreatRadarContact tc = contacts[i];
                    ThreatRoseBlipWidget slot = _threatRoseBlipPool[used++];
                    if (slot == null || slot.Root == null) continue;

                    Vector2 relXZ = new Vector2(tc.LocalRelativePosition.x, tc.LocalRelativePosition.z);
                    float planarMag = relXZ.magnitude;
                    Vector2 dir2D = planarMag > 0.01f ? (relXZ / planarMag) : Vector2.up;
                    float dist01 = Mathf.Clamp01(tc.DistanceMeters / radarRangeM);
                    slot.Rt.anchoredPosition = dir2D * (dist01 * maxPlotRadiusPx);

                    bool isLev = tc.Severity == ThreatSeverity.HostileLeviathan;
                    slot.Img.sprite = isLev ? diaSprite : dotSprite;
                    slot.Rt.sizeDelta = isLev ? new Vector2(11.5f, 11.5f) : new Vector2(7.5f, 7.5f);
                    slot.Img.color = isLev
                        ? new Color(1.0f, 0.18f, 0.22f, 0.75f + 0.25f * warnPulse)
                        : AlfaVanillaUiTheme.AccentAmber;
                    if (!slot.Root.activeSelf) slot.Root.SetActive(true);
                }
            }

            for (int i = used; i < MaxThreatRoseBlips; i++)
            {
                ThreatRoseBlipWidget slot = _threatRoseBlipPool[i];
                if (slot != null && slot.Root != null && slot.Root.activeSelf)
                {
                    slot.Root.SetActive(false);
                }
            }
        }

        private void UpdateAutoReversePipWindow(bool silent)
        {
            if (_reversePipHolderGo == null || _reversePipCanvasGroup == null) return;

            float localVelZ = 0f;
            if (_sub != null && _sub.SubRigidbody != null && !_sub.SubRigidbody.isKinematic)
            {
                localVelZ = transform.InverseTransformDirection(_sub.SubRigidbody.velocity).z;
            }

            bool reversingNow = IsPlayerSeated && !ShowcasePilotHud && localVelZ < -0.6f && (_sub == null || _sub.HasPower);
            float targetAlpha = reversingNow ? 1f : 0f;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _reversePipAlpha = Mathf.MoveTowards(_reversePipAlpha, targetAlpha, (reversingNow ? 5.5f : 6.5f) * dt);

            if (_reversePipAlpha <= 0.015f)
            {
                if (_reversePipHolderGo.activeSelf)
                {
                    _reversePipHolderGo.SetActive(false);
                }
                return;
            }

            if (!_reversePipHolderGo.activeSelf)
            {
                _reversePipHolderGo.SetActive(true);
            }
            _reversePipCanvasGroup.alpha = _reversePipAlpha;

            if (_reversePipRT == null)
            {
                _reversePipRT = new RenderTexture(256, 144, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "Alfa705_ReverseCam03_PiP_RT",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                _reversePipRT.Create();
            }
            if (_reversePipRawImg != null && _reversePipRawImg.texture != _reversePipRT)
            {
                _reversePipRawImg.texture = _reversePipRT;
            }

            if (_reversePipRimImg != null)
            {
                _reversePipRimImg.color = ProximitySternMeters < 8f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.RimCyan);
            }
            if (_reversePipTitleText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_reversePipTitleText);
                _reversePipTitleText.text = AlfaLoc.Pick("CAM-03 • AFT REVERSE", "CAM-03 • 倒车尾视", "КАМ-03 • ВИД НАЗАД");
                _reversePipTitleText.color = silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.TextCyan;
            }
            if (_reversePipClearanceText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_reversePipClearanceText);
                _reversePipClearanceText.text = AlfaLoc.Pick(
                    $"STERN {FormatClearanceValue(ProximitySternMeters)}",
                    $"尾距 {FormatClearanceValue(ProximitySternMeters)}", $"КОРМА {FormatClearanceValue(ProximitySternMeters)}");
                _reversePipClearanceText.color = ProximitySternMeters < 8f
                    ? AlfaVanillaUiTheme.AccentRed
                    : (ProximitySternMeters < 12f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.AccentEmerald);
            }

            // Render lightweight 256x144 stern CAM-03 feed ONLY while PiP is visible, then immediately sleep camera!
            Camera sternCam = (_sub != null && _sub.ExternalCameras != null) ? _sub.ExternalCameras.GetCamera(2) : null;
            if (sternCam != null && (_sub.ExternalCameras == null || !_sub.ExternalCameras.IsViewingCamera))
            {
                Light sternSpot = (_sub.ExternalCameras.CameraMounts != null && _sub.ExternalCameras.CameraMounts.Length > 2)
                    ? _sub.ExternalCameras.CameraMounts[2]?.Spotlight
                    : null;
                bool prevCamEnabled = sternCam.enabled;
                RenderTexture prevTarget = sternCam.targetTexture;
                bool prevSpot = sternSpot != null && sternSpot.enabled;

                WaterscapeVolume wsVol = GetWaterscapeVolume();
                bool prevWsFog = wsVol != null && wsVol.fogEnabled;
                bool prevRenderFog = RenderSettings.fog;

                try
                {
                    AlfaExternalCameras.SyncNativeWaterComponentsToCamera(sternCam);
                    sternCam.enabled = false;
                    sternCam.targetTexture = _reversePipRT;
                    if (sternSpot != null && !silent && (_sub == null || _sub.FloodlightsOn))
                    {
                        sternSpot.enabled = true;
                    }
                    if (wsVol != null) wsVol.fogEnabled = true;
                    RenderSettings.fog = true;
                    sternCam.Render();
                }
                catch { }
                finally
                {
                    if (wsVol != null) wsVol.fogEnabled = prevWsFog;
                    RenderSettings.fog = prevRenderFog;
                    if (sternSpot != null) sternSpot.enabled = prevSpot;
                    sternCam.targetTexture = prevTarget;
                    sternCam.enabled = prevCamEnabled;
                }
            }
        }

        private static void SetStatusPillState(Image bg, TextMeshProUGUI txt, bool active, Color activeBg, Color activeTextCol)
        {
            if (bg == null || txt == null) return;
            AlfaVanillaUiTheme.ApplyTmpFont(txt);
            if (active)
            {
                bg.color = activeBg;
                txt.color = activeTextCol;
            }
            else
            {
                bg.color = new Color(0.03f, 0.12f, 0.19f, 0.62f);
                txt.color = new Color(0.48f, 0.70f, 0.78f, 0.58f);
            }
        }

        private void UpdateSonarContactReticles(bool pulseActive)
        {
            int shown = 0;
            if (pulseActive && _pilotHudRootRt != null && _sonarContacts.Count > 0)
            {
                Camera cam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                if (cam != null)
                {
                    for (int i = 0; i < _sonarContacts.Count && shown < MaxSonarContactWidgets; i++)
                    {
                        AesaSonarContact c = _sonarContacts[i];
                        if (c.Category == SonarContactCategory.Terrain) continue;

                        Vector3 screen = cam.WorldToScreenPoint(c.WorldPosition);
                        if (screen.z <= 1f) continue;
                        if (screen.x < 24f || screen.x > Screen.width - 24f || screen.y < 24f || screen.y > Screen.height - 24f)
                            continue;

                        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                                _pilotHudRootRt,
                                new Vector2(screen.x, screen.y),
                                null,
                                out Vector2 localPt))
                        {
                            SonarContactWidget w = _sonarContactPool[shown];
                            if (w == null || w.Root == null) continue;
                            if (!w.Root.activeSelf) w.Root.SetActive(true);
                            w.Rt.anchoredPosition = localPt;
                            if (w.RingImg != null) w.RingImg.color = c.HighlightColor;
                            if (w.LabelText != null)
                            {
                                AlfaVanillaUiTheme.ApplyTmpFont(w.LabelText);
                                w.LabelText.text = c.Label;
                                w.LabelText.color = c.HighlightColor;
                            }
                            shown++;
                        }
                    }
                }
            }

            for (int i = shown; i < MaxSonarContactWidgets; i++)
            {
                SonarContactWidget w = _sonarContactPool[i];
                if (w != null && w.Root != null && w.Root.activeSelf)
                {
                    w.Root.SetActive(false);
                }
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
