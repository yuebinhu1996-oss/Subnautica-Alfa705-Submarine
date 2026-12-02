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
    /// so the player can board directly from EITHER the Upper Deck or Lower Deck.
    /// </summary>
    public class AlfaPilotChairHandTarget : HandTarget, IHandTarget
    {
        public ARDomeCockpitController Cockpit;

        public void OnHandHover(GUIHand hand)
        {
            if (Cockpit != null && (Cockpit.IsPlayerSeated || Cockpit.IsExitingPilotSeat)) return;
            if (Cockpit == null) return;
            try
            {
                HandReticle.main.SetText(
                    HandReticle.TextType.Hand,
                    AlfaLoc.Pick("Pilot Project 705 Alfa-Class", "驾驶 705工程“阿尔法级”核潜艇"),
                    false,
                    GameInput.Button.LeftHand);
                HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false, GameInput.Button.None);
                HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
            }
            catch { }
        }

        public void OnHandClick(GUIHand hand)
        {
            if (Cockpit == null) return;
            if (Cockpit.IsPlayerSeated) Cockpit.RequestExitPilotSeat(PilotChairDeckMode.UpperDeck);
            else Cockpit.RequestEnterPilotSeat();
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

        [Header("AESA Sonar Pulse Settings (USER-FIX-18: 200m Cap)")]
        public float AesaSonarRange = 200f;
        public float SonarPulseDuration = 4.5f;
        public float SonarEnergyCost = 25f;

        // Runtime State & Telemetry (verified by InGameTestHarness & QA)
        public PilotChairDeckMode CurrentChairMode { get; private set; } = PilotChairDeckMode.UpperDeck;
        public bool IsPlayerSeated { get; private set; }
        public bool IsARDomeActive { get; private set; }
        public bool Is2xSphericalProjectionActive { get; private set; }
        public bool HasValidDepthSonarData { get; private set; }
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
        private BoxCollider _gangwaySafetyGateCollider;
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
        private OceanPortalTintEffect _portalTintEffect;
        private Light _portalSonarWaveLight;
        private Light _portalAbyssContourLight;
        private bool _isShowingLivePortalFeed;
        private bool _lastCompositePowered = true;
        private bool _lastCompositeSilent;
        private bool _hasRenderedARComposite;
        private float _nextRendererCacheRefreshTime;
        private int _lastCachedConstructableCount = -1;
        private WaterscapeVolume _cachedWaterscapeVol;
        private Canvas[] _cachedSubWorldCanvases;
        private bool[] _cachedCanvasStates;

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
            public float SonarSweepProgress = -1f;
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

                    // [B1-06 + B2-01] Subtle hemispherical AR dome rim micro-vignette + active AESA sonar sweep rim accent
                    if (_vignetteMat != null && (EdgeVignetteAlpha > 0.005f || SonarSweepProgress >= 0f))
                    {
                        _vignetteMat.SetColor("_Color", Color.white);
                        _vignetteMat.SetPass(0);

                        if (EdgeVignetteAlpha > 0.005f)
                        {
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

                        if (SonarSweepProgress >= 0f && SonarSweepProgress <= 1f)
                        {
                            float sweepR = Mathf.Lerp(0.04f, 0.68f, SonarSweepProgress);
                            float bandHalf = 0.024f;
                            float pulseAlpha = (1f - SonarSweepProgress) * 0.22f;
                            Color waveCol = SilentMode
                                ? new Color(0.95f, 0.20f, 0.22f, pulseAlpha)
                                : new Color(0.10f, 0.92f, 1.00f, pulseAlpha);
                            Color waveZero = new Color(waveCol.r, waveCol.g, waveCol.b, 0f);

                            const int segs = 36;
                            GL.Begin(GL.TRIANGLE_STRIP);
                            for (int i = 0; i <= segs; i++)
                            {
                                float ang = (i / (float)segs) * Mathf.PI * 2f;
                                float cx = Mathf.Cos(ang);
                                float cy = Mathf.Sin(ang);
                                GL.Color(waveZero);
                                GL.Vertex3(0.5f + cx * Mathf.Max(0f, sweepR - bandHalf), 0.5f + cy * Mathf.Max(0f, sweepR - bandHalf), 0f);
                                GL.Color(waveCol);
                                GL.Vertex3(0.5f + cx * sweepR, 0.5f + cy * sweepR, 0f);
                            }
                            GL.End();

                            GL.Begin(GL.TRIANGLE_STRIP);
                            for (int i = 0; i <= segs; i++)
                            {
                                float ang = (i / (float)segs) * Mathf.PI * 2f;
                                float cx = Mathf.Cos(ang);
                                float cy = Mathf.Sin(ang);
                                GL.Color(waveCol);
                                GL.Vertex3(0.5f + cx * sweepR, 0.5f + cy * sweepR, 0f);
                                GL.Color(waveZero);
                                GL.Vertex3(0.5f + cx * (sweepR + bandHalf), 0.5f + cy * (sweepR + bandHalf), 0f);
                            }
                            GL.End();
                        }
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
        private bool[] _cachedRendererStates;
        private bool _pipelineInitialized;

        // AESA Sonar pulse visuals & contacts
        private float _sonarPulseTimer;
        private GameObject _sonarPulseSphere;
        private Material _sonarPulseMat;
        private readonly List<AesaSonarContact> _sonarContacts = new List<AesaSonarContact>();

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            _rig = GetComponent<AlfaSubRig>();
        }

        private void Start()
        {
            BindBridgeReferences();
            RemapARDomeHemisphereUVs();
            SetupARPanoramicPipeline();
            SetupPilotChairInteraction();
            SetupSonarPulseVisual();
            EnsurePilotHelmUgui();
            RenderARFrameNow();
        }

        private void OnDestroy()
        {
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

                _targetChairY = UpperDeckLocalY;
                _chairBaseCaptured = true;
                Debug.Log($"[AlfaChair] USER-FIX-25 travel clamped: UpperY={UpperDeckLocalY:F2}m, CenterY={SphereCenterLocalY:F2}m, LowerY={LowerDeckLocalY:F2}m, BottomOffset={bottomBelowPivot:F2}m, HatchClearance={PilotChairClearanceAboveHatchMeters:F2}m");
            }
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
            Vector3[] subLocalVerts = new Vector3[verts.Length];
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 wp = domeTf.TransformPoint(verts[i]);
                Vector3 lp = transform.InverseTransformPoint(wp);
                subLocalVerts[i] = lp;
                if (lp.x < minX) minX = lp.x;
                if (lp.x > maxX) maxX = lp.x;
                if (lp.y < minY) minY = lp.y;
                if (lp.y > maxY) maxY = lp.y;
                if (lp.z < minZ) minZ = lp.z;
                if (lp.z > maxZ) maxZ = lp.z;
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
            ARDomeMeshRenderer.material = _arDomeRuntimeMaterial;
            ARDomeMeshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            ARDomeMeshRenderer.receiveShadows = false;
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
            else if (_silentRunningTint)
            {
                // Moody crimson-slate tint preserving near full-color / far crimson-sonar contrast
                tint = new Color(0.76f, 0.22f, 0.24f, 1f);
                glow = IsPlayerSeated ? 0.85f : 0.76f;
            }
            else
            {
                tint = Color.white;
                glow = 1.0f;
            }

            if (_portalTintEffect != null)
            {
                _portalTintEffect.TintColor = (!powered || _silentRunningTint) ? tint : Color.white;
                _portalTintEffect.EdgeVignetteAlpha = powered ? 0.24f : 0.45f;
                _portalTintEffect.SonarSweepProgress = IsSonarPulseActive ? SonarPulseProgress : -1f;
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

            BoxCollider col = targetObj.GetComponent<BoxCollider>() ?? targetObj.AddComponent<BoxCollider>();
            col.isTrigger = false;
            col.size = new Vector3(1.8f, 2.2f, 1.8f);
            col.center = new Vector3(0f, 0.6f, 0f);
            col.enabled = !IsPlayerSeated;
            _pilotChairUseableCollider = col;
            // P1-05 (#543): Immediately ignore collision with Player colliders on active Useable target
            AlfaVanillaReuseLibrary.ConfigureUseableInteractable(targetObj, col);

            // P0-BOARD-05: Solid physical Layer 0 collider moving dynamically with C-02 Pilot Pod Chair
            // (disabled ONLY while player is seated so standing players can't ghost through the pilot chair!)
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
            _pilotChairSolidCollider.enabled = !IsPlayerSeated;

            // [A2-01 / B2-08] Bridge Gangway Safety Gate: blocks crew from falling 2.5m off the forward bridge catwalk
            // whenever the Elevating Pilot Chair is parked down on the Lower Deck!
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
            _gangwaySafetyGateCollider.enabled = !IsPlayerSeated &&
                                                 !_seatEnterInProgress &&
                                                 PilotChairPivot.localPosition.y < (UpperDeckLocalY - 0.12f);
        }

        private void SetupSonarPulseVisual()
        {
            if (_sonarPulseSphere != null) return;

            _sonarPulseSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _sonarPulseSphere.name = "Alfa_AESA_SonarPulse_Wave";
            _sonarPulseSphere.transform.SetParent(transform, false);
            _sonarPulseSphere.transform.localPosition = new Vector3(0f, 0f, 34.0f);
            _sonarPulseSphere.transform.localScale = Vector3.one * 2f;

            Collider col = _sonarPulseSphere.GetComponent<Collider>();
            if (col != null) Destroy(col);

            Renderer r = _sonarPulseSphere.GetComponent<Renderer>();
            if (r != null)
            {
                _sonarPulseMat = AlfaSubController.CreateSafeMeshMaterial(
                    "Alfa_AESA_SonarWave_Mat", new Color(0.05f, 0.92f, 1.0f, 0.045f), true, 0f);
                r.sharedMaterial = _sonarPulseMat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }

            _sonarPulseSphere.SetActive(false);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            UpdateElevatingPilotChair(dt);
            UpdateSonarPulse(dt);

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

                if (!viewingExtCam && CanTogglePilotSeatNow)
                {
                    bool exitPressed = Input.GetKeyDown(KeyCode.E) ||
                                       Input.GetKeyDown(KeyCode.Escape) ||
                                       Input.GetMouseButtonDown(1);
                    try
                    {
                        exitPressed |= GameInput.GetButtonDown(GameInput.Button.Exit);
                        exitPressed |= GameInput.GetButtonDown(GameInput.Button.RightHand);
                    }
                    catch { }

                    if (exitPressed)
                    {
                        RequestExitPilotSeat(PilotChairDeckMode.UpperDeck);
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
            UpdatePilotHelmUgui();

            if (IsPlayerSeated)
            {
                KeepPlayerLockedInPilotSeat();
                if (_pipelineInitialized && (_sub == null || _sub.ExternalCameras == null || !_sub.ExternalCameras.IsViewingCamera))
                {
                    RenderLiveOceanPortalFrame();
                }
                return;
            }

            if (!_pipelineInitialized) return;
            if (_sub == null || _sub.InteriorController == null || !_sub.InteriorController.IsPlayerInside) return;
            if (_sub.InteriorController.PlayerLocalPosition.z <= 6.0f) return;
            if (_sub.ExternalCameras != null && _sub.ExternalCameras.IsViewingCamera) return;

            RenderLiveOceanPortalFrame();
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

        private void SyncGangwaySafetyGateState()
        {
            if (_gangwaySafetyGateCollider == null || PilotChairPivot == null) return;
            bool enableSafetyGate = !IsPlayerSeated &&
                                    !_seatEnterInProgress &&
                                    PilotChairPivot.localPosition.y < (UpperDeckLocalY - 0.12f);
            if (_gangwaySafetyGateCollider.enabled != enableSafetyGate)
            {
                _gangwaySafetyGateCollider.enabled = enableSafetyGate;
            }
        }

        private void UpdateElevatingPilotChair(float dt)
        {
            if (PilotChairPivot == null) return;

            if (!IsPlayerSeated && !_seatExitInProgress && !_chairModeLockedByTest && _sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)
            {
                Vector3 pLocal = _sub.InteriorController.PlayerLocalPosition;
                if (_sub.InteriorController.CurrentPlayerDeck == AlfaDeckLevel.UpperDeck)
                {
                    if (CurrentChairMode != PilotChairDeckMode.UpperDeck || Mathf.Abs(_targetChairY - UpperDeckLocalY) > 0.01f)
                    {
                        CurrentChairMode = PilotChairDeckMode.UpperDeck;
                        StartSmoothChairElevation(UpperDeckLocalY, 1.30f);
                    }
                }
                else if (pLocal.z > 12.0f)
                {
                    if (CurrentChairMode != PilotChairDeckMode.LowerDeck || Mathf.Abs(_targetChairY - LowerDeckLocalY) > 0.01f)
                    {
                        CurrentChairMode = PilotChairDeckMode.LowerDeck;
                        StartSmoothChairElevation(LowerDeckLocalY, 1.30f);
                    }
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

            if (_gangwaySafetyGateCollider != null)
            {
                bool enableSafetyGate = !IsPlayerSeated &&
                                        !_seatEnterInProgress &&
                                        PilotChairPivot.localPosition.y < (UpperDeckLocalY - 0.12f);
                if (_gangwaySafetyGateCollider.enabled != enableSafetyGate)
                {
                    _gangwaySafetyGateCollider.enabled = enableSafetyGate;
                }
            }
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
            try
            {
                MainCameraControl mcc = MainCameraControl.main;
                if (mcc != null)
                {
                    if (viewingExtCam)
                    {
                        mcc.ResetCamera();
                    }
                    else
                    {
                        float clampedYaw = Mathf.Clamp(Mathf.DeltaAngle(0f, mcc.rotationX), -82f, 82f);
                        float clampedPitch = Mathf.Clamp(mcc.rotationY, -50f, 50f);
                        bool changed = Mathf.Abs(Mathf.DeltaAngle(clampedYaw, mcc.rotationX)) > 0.001f ||
                                       Mathf.Abs(clampedPitch - mcc.rotationY) > 0.001f;
                        mcc.rotationX = clampedYaw;
                        mcc.rotationY = clampedPitch;
                        if (changed)
                        {
                            if (mcc.cameraUPTransform != null)
                            {
                                mcc.cameraUPTransform.localEulerAngles = new Vector3(Mathf.Min(0f, -clampedPitch), 0f, 0f);
                            }
                            if (mcc.cameraOffsetTransform != null)
                            {
                                mcc.cameraOffsetTransform.localEulerAngles = new Vector3(Mathf.Max(0f, -clampedPitch), clampedYaw, 0f);
                            }
                        }
                    }
                }
            }
            catch { }

            Vector3 seatWorldPos = PilotChairPivot.TransformPoint(new Vector3(0f, 0.82f, 0.34f));
            p.transform.position = seatWorldPos;
            p.transform.rotation = transform.rotation;
        }

        private static void ReleasePlayerPilotLock(Player p)
        {
            if (p == null) return;

            try
            {
                MainCameraControl.main?.ResetCamera();
            }
            catch { }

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
                if (p.groundMotor != null)
                {
                    CharacterController cc = p.groundMotor.GetComponent<CharacterController>();
                    if (cc != null) cc.enabled = true;
                    p.groundMotor.canControl = true;
                }
                if (p.playerController != null)
                {
                    p.playerController.inputEnabled = true;
                }
                p.SetPrecursorOutOfWater(true);
                p.SetMotorMode(Player.MotorMode.Walk);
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
                    if (_sonarPulseSphere != null && r.gameObject == _sonarPulseSphere) continue;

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
        /// USER-FIX-91: Renders full-resolution (Screen.width x Screen.height, 4x MSAA) live ocean imagery
        /// directly to GPU RenderTexture every frame via OceanPortalCamera and projects AR_Dome_Screen UVs
        /// onto the active MainCamera viewport for 1:1 native display clarity with zero CPU ReadPixels stalls.
        /// </summary>
        public void RenderLiveOceanPortalFrame()
        {
            if (ARDomeMeshRenderer == null || _domeMesh == null || _baseDomeVerts == null || _viewportDomeUVs == null || _arDomeRuntimeMaterial == null)
            {
                return;
            }

            Camera activeCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (activeCam == null) return;

            int targetW = Mathf.Max(1, Screen.width);
            int targetH = Mathf.Max(1, Screen.height);
            if (_oceanPortalRT == null || _oceanPortalRT.width != targetW || _oceanPortalRT.height != targetH)
            {
                ReleaseRT(ref _oceanPortalRT);
                _oceanPortalRT = new RenderTexture(targetW, targetH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "Alfa705_OceanPortal_RT",
                    antiAliasing = 4,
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
            OceanPortalCamera.depthTextureMode |= DepthTextureMode.DepthNormals;
            EnsurePortalContourLights();

            AlfaExternalCameras.SyncNativeWaterComponentsToCamera(OceanPortalCamera);
            EnsurePortalTintEffectLast();
            UpdateARDomeShaderTint();
            SampleLiveBiomeSwimmerWaterFog(out Color portalMidFog, out _, out _, out _, out _);
            OceanPortalCamera.clearFlags = CameraClearFlags.SolidColor;
            OceanPortalCamera.backgroundColor = portalMidFog;

            OceanPortalCamera.transform.SetPositionAndRotation(activeCam.transform.position, activeCam.transform.rotation);
            OceanPortalCamera.fieldOfView = activeCam.fieldOfView;
            OceanPortalCamera.aspect = activeCam.aspect;
            OceanPortalCamera.nearClipPlane = activeCam.nearClipPlane;
            OceanPortalCamera.farClipPlane = activeCam.farClipPlane;
            OceanPortalCamera.cullingMask = activeCam.cullingMask & ~(1 << LayerID.Player);
            OceanPortalCamera.targetTexture = _oceanPortalRT;

            WaterscapeVolumeOnCamera portalWvc = OceanPortalCamera.GetComponent<WaterscapeVolumeOnCamera>();
            WaterSurfaceOnCamera portalWsc = OceanPortalCamera.GetComponent<WaterSurfaceOnCamera>();
            if (portalWvc != null) { portalWvc.enabled = true; portalWvc.visible = true; }
            if (portalWsc != null) portalWsc.enabled = true;

            // [B2-01] Zero-noise controlled terrain contour illumination ONLY during synchronous OceanPortalCamera.Render()
            bool powered = _sub == null || _sub.HasPower;
            float depthM = Mathf.Max(0f, -transform.position.y);
            float sunScalar = 1f;
            try { if (DayNightCycle.main != null) sunScalar = DayNightCycle.main.GetLightScalar(); } catch { }
            bool deepOrDark = depthM > 180f || sunScalar < 0.28f;

            if (powered && IsSonarPulseActive && _portalSonarWaveLight != null)
            {
                float prog = SonarPulseProgress;
                _portalSonarWaveLight.transform.localPosition = new Vector3(0f, 1.5f, Mathf.Lerp(32f, 178f, prog));
                _portalSonarWaveLight.color = _silentRunningTint
                    ? new Color(0.96f, 0.22f, 0.24f)
                    : new Color(0.14f, 0.94f, 1.00f);
                _portalSonarWaveLight.range = Mathf.Lerp(58f, 118f, prog);
                _portalSonarWaveLight.intensity = Mathf.Lerp(2.35f, 0.65f, prog);
                _portalSonarWaveLight.cullingMask = OceanPortalCamera.cullingMask;
                _portalSonarWaveLight.enabled = true;
            }
            if (powered && (deepOrDark || IsSonarPulseActive) && _portalAbyssContourLight != null)
            {
                float darkFactor = Mathf.Max(
                    Mathf.InverseLerp(180f, 420f, depthM),
                    Mathf.InverseLerp(0.32f, 0.08f, sunScalar) * 0.75f);
                if (IsSonarPulseActive) darkFactor = Mathf.Max(darkFactor, 0.55f);
                _portalAbyssContourLight.transform.localPosition = new Vector3(0f, 1.8f, 29.0f);
                _portalAbyssContourLight.transform.localRotation = Quaternion.identity;
                _portalAbyssContourLight.color = _silentRunningTint
                    ? new Color(0.64f, 0.16f, 0.18f)
                    : new Color(0.16f, 0.68f, 0.88f);
                _portalAbyssContourLight.intensity = Mathf.Lerp(0.38f, 0.92f, darkFactor);
                _portalAbyssContourLight.cullingMask = OceanPortalCamera.cullingMask;
                _portalAbyssContourLight.enabled = true;
            }

            WaterscapeVolume wsVol = GetWaterscapeVolume();
            bool prevWsFog = wsVol != null && wsVol.fogEnabled;
            RefreshSubRendererCache();
            HideSubRenderersForCapture();
            HidePlayerRenderersForPortalCapture();
            bool prevFog = RenderSettings.fog;
            if (wsVol != null) wsVol.fogEnabled = true;
            RenderSettings.fog = true;
            try
            {
                OceanPortalCamera.Render();
            }
            catch
            {
                // Safe guard during camera transitions
            }
            finally
            {
                if (_portalSonarWaveLight != null) _portalSonarWaveLight.enabled = false;
                if (_portalAbyssContourLight != null) _portalAbyssContourLight.enabled = false;
                if (wsVol != null) wsVol.fogEnabled = prevWsFog;
                RenderSettings.fog = prevFog;
                RestorePlayerRenderersAfterPortalCapture();
                RestoreSubRenderersAfterCapture();
                OceanPortalCamera.targetTexture = null;
            }

            Transform camTf = activeCam.transform;
            Vector3 camPos = camTf.position;
            Vector3 camFwd = camTf.forward;
            Vector3 camRight = camTf.right;
            Vector3 camUp = camTf.up;
            Transform domeTf = ARDomeMeshRenderer.transform;

            bool useDirectPerspective = !activeCam.orthographic && activeCam.fieldOfView > 0.1f && activeCam.aspect > 0.01f;
            float tanHalfY = useDirectPerspective ? Mathf.Tan(activeCam.fieldOfView * 0.5f * Mathf.Deg2Rad) : 1f;
            float tanHalfX = tanHalfY * activeCam.aspect;
            float inv2TanX = 0.5f / tanHalfX;
            float inv2TanY = 0.5f / tanHalfY;
            float minForwardDist = Mathf.Max(activeCam.nearClipPlane, 0.10f);
            const float maxViewportOffset = 1.35f; // USER-FIX-99: Zero inward edge warping on peripheral dome triangles when seated at Z≈22.3m

            for (int i = 0; i < _baseDomeVerts.Length; i++)
            {
                Vector3 wp = domeTf.TransformPoint(_baseDomeVerts[i]);
                float du, dv;
                if (useDirectPerspective)
                {
                    Vector3 rel = wp - camPos;
                    float cx = Vector3.Dot(rel, camRight);
                    float cy = Vector3.Dot(rel, camUp);
                    float cz = Vector3.Dot(rel, camFwd);
                    float effFwd = cz > minForwardDist ? cz : minForwardDist;
                    du = (cx * inv2TanX) / effFwd;
                    dv = (cy * inv2TanY) / effFwd;
                }
                else
                {
                    float fwdDot = Vector3.Dot(wp - camPos, camFwd);
                    if (fwdDot < minForwardDist)
                    {
                        wp += camFwd * (minForwardDist - fwdDot);
                    }
                    Vector3 vp = activeCam.WorldToViewportPoint(wp);
                    du = vp.x - 0.5f;
                    dv = vp.y - 0.5f;
                }

                float maxAbs = Mathf.Max(Mathf.Abs(du), Mathf.Abs(dv));
                if (maxAbs > maxViewportOffset)
                {
                    float scale = maxViewportOffset / maxAbs;
                    du *= scale;
                    dv *= scale;
                }
                _viewportDomeUVs[i] = new Vector2(0.5f + du, 0.5f + dv);
            }
            _domeMesh.uv = _viewportDomeUVs;

            if (_arDomeRuntimeMaterial.mainTexture != _oceanPortalRT)
            {
                _arDomeRuntimeMaterial.mainTexture = _oceanPortalRT;
                if (_arDomeRuntimeMaterial.HasProperty("_MainTex")) _arDomeRuntimeMaterial.SetTexture("_MainTex", _oceanPortalRT);
            }
            ARRenderTexture = _oceanPortalRT;
            IsARDomeActive = true;
            _isShowingLivePortalFeed = true;
        }

        private void EnsurePortalContourLights()
        {
            if (_portalSonarWaveLight == null)
            {
                GameObject waveGo = new GameObject("Alfa_PortalSonarWave_Light");
                waveGo.transform.SetParent(transform, false);
                waveGo.transform.localPosition = new Vector3(0f, 1.5f, 36f);
                _portalSonarWaveLight = waveGo.AddComponent<Light>();
                _portalSonarWaveLight.type = LightType.Point;
                _portalSonarWaveLight.shadows = LightShadows.None;
                _portalSonarWaveLight.range = 85f;
                _portalSonarWaveLight.intensity = 0f;
                _portalSonarWaveLight.enabled = false;
            }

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
            int lastWaterIdx = -1;
            for (int i = 0; i < _scratchPortalBehaviours.Count; i++)
            {
                MonoBehaviour mb = _scratchPortalBehaviours[i];
                if (mb == _portalTintEffect) tintIdx = i;
                else if (mb is WaterscapeVolumeOnCamera || mb is WaterSurfaceOnCamera) lastWaterIdx = i;
            }
            _scratchPortalBehaviours.Clear();
            if (tintIdx >= 0 && lastWaterIdx > tintIdx)
            {
                _portalTintEffect.enabled = false;
                Destroy(_portalTintEffect);
                _portalTintEffect = OceanPortalCamera.gameObject.AddComponent<OceanPortalTintEffect>();
                _portalTintEffect.enabled = true;
            }
        }

        /// <summary>
        /// Synchronously captures ALL 6 cubemap faces (color + depth + bathymetry raycasts) and composites
        /// the 2x wide-angle Full-Color -> Monochrome Sonar panorama onto AR_Dome_Screen immediately.
        /// </summary>
        public void RenderARFrameNow()
        {
            if (!_pipelineInitialized) SetupARPanoramicPipeline();
            if (ARPanoramicCamera == null) return;

            try
            {
                _lastGpuMinDist = MaxSonarRangeMeters;
                _lastRawGpuMinDist = MaxSonarRangeMeters;
                _lastRayMinDist = MaxSonarRangeMeters;
                _gpuDepthGammaCorrected = false;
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
                if (_domeMesh != null && _azimuthalDomeUVs != null)
                {
                    _domeMesh.uv = _azimuthalDomeUVs;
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
                string gpuMode = _gpuDepthGammaCorrected ? "GammaCorrected" : "Linear";
                Debug.Log($"[AlfaAR2X] Full 768x768 6-face render (FOV={FovMultiplier:F1}x, MaxRange={MaxSonarRangeMeters:F0}m, GpuMode={gpuMode}): RawGpuMin={_lastRawGpuMinDist:F1}m, GpuMin={_lastGpuMinDist:F1}m, RayMin={_lastRayMinDist:F1}m | MinDist={LastMinDistanceMeters:F1}m, MedDist={LastMedianDistanceMeters:F1}m, MaxDist={LastMaxDistanceMeters:F1}m | Color={LastFullColorPixelRatio * 100f:F1}%, Grad={LastGradientPixelRatio * 100f:F1}%, MonoSonar={LastMonochromeSonarPixelRatio * 100f:F1}%");
            }
            catch
            {
                // Safe guard if called before rendering pipeline is ready
            }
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
                _cachedRendererStates = new bool[_cachedSubRenderers.Length];
                _cachedSubWorldCanvases = GetComponentsInChildren<Canvas>(true);
                _cachedCanvasStates = new bool[_cachedSubWorldCanvases.Length];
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

        private void HideSubRenderersForCapture()
        {
            if (_cachedSubRenderers != null)
            {
                for (int i = 0; i < _cachedSubRenderers.Length; i++)
                {
                    Renderer r = _cachedSubRenderers[i];
                    if (r != null)
                    {
                        if (_sonarPulseSphere != null && r.gameObject == _sonarPulseSphere) continue;
                        _cachedRendererStates[i] = r.enabled;
                        r.enabled = false;
                    }
                    else
                    {
                        _cachedRendererStates[i] = false;
                    }
                }
            }

            if (_cachedSubWorldCanvases != null)
            {
                for (int i = 0; i < _cachedSubWorldCanvases.Length; i++)
                {
                    Canvas cv = _cachedSubWorldCanvases[i];
                    if (cv != null && cv.renderMode == RenderMode.WorldSpace)
                    {
                        _cachedCanvasStates[i] = cv.enabled;
                        cv.enabled = false;
                    }
                    else
                    {
                        _cachedCanvasStates[i] = false;
                    }
                }
            }
        }

        private void RestoreSubRenderersAfterCapture()
        {
            if (_cachedSubRenderers != null)
            {
                for (int i = 0; i < _cachedSubRenderers.Length; i++)
                {
                    Renderer r = _cachedSubRenderers[i];
                    if (r != null)
                    {
                        if (_sonarPulseSphere != null && r.gameObject == _sonarPulseSphere) continue;
                        r.enabled = _cachedRendererStates[i];
                    }
                }
            }

            if (_cachedSubWorldCanvases != null)
            {
                for (int i = 0; i < _cachedSubWorldCanvases.Length; i++)
                {
                    Canvas cv = _cachedSubWorldCanvases[i];
                    if (cv != null && cv.renderMode == RenderMode.WorldSpace)
                    {
                        cv.enabled = _cachedCanvasStates[i];
                    }
                }
            }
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

            AlfaExternalCameras.SyncNativeWaterComponentsToCamera(ARPanoramicCamera);
            WaterscapeVolumeOnCamera wvc = ARPanoramicCamera.GetComponent<WaterscapeVolumeOnCamera>();
            WaterSurfaceOnCamera wsc = ARPanoramicCamera.GetComponent<WaterSurfaceOnCamera>();
            ARPanoramicCamera.clearFlags = CameraClearFlags.SolidColor;
            ARPanoramicCamera.backgroundColor = midFog;

            ARPanoramicCamera.transform.localRotation = FaceLocalRotations[faceIndex];
            ARPanoramicCamera.fieldOfView = 90f;
            ARPanoramicCamera.aspect = 1.0f;
            // USER-FIX-69: Finite human swimmer optical clip range (NOT infinite view distance!)
            ARPanoramicCamera.farClipPlane = Mathf.Max(SwimmerVisibilityMeters + 25f, 110f);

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
                HasValidDepthSonarData = true;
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
            Composite2xColorToSonarRange(0, CompositeSize, uploadTexture: true);
        }

        private void Composite2xColorToSonarRange(int startRow, int endRow, bool uploadTexture)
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
            float monoR = silent ? 0.92f : 0.08f;
            float monoG = silent ? 0.18f : 0.86f;
            float monoB = silent ? 0.20f : 1.00f;

            bool fullPass = (startRow == 0 && endRow == CompositeSize);
            int totalDisk = 0;
            int fullColorCount = 0;
            int gradientCount = 0;
            int monoSonarCount = 0;
            float minDistSeen = MaxSonarRangeMeters;
            float maxDistSeen = 0f;
            float distSum = 0f;
            int validDistSamples = 0;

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

                totalDisk++;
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

                if (fullPass && dist < farThreshold)
                {
                    if (dist < minDistSeen) minDistSeen = dist;
                    if (dist > maxDistSeen) maxDistSeen = dist;
                    distSum += dist;
                    validDistSamples++;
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
                    if (dist < colorEnd) fullColorCount++;
                    else if (dist < maxVisDist) gradientCount++;
                    else monoSonarCount++;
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
                    if (trans > 0.22f) fullColorCount++;
                    else if (trans > 0.04f) gradientCount++;
                    else monoSonarCount++;
                }
                else
                {
                    // Open ocean water beyond swimmer visibility range: preserve sunlit sky/surface shafts lightly blended into biome water fog
                    float skyPreserve = dirY > 0.15f ? Mathf.SmoothStep(0.15f, 0.85f, dirY) * 0.44f : 0.08f;
                    outR = Mathf.Lerp(fogR, natR, skyPreserve);
                    outG = Mathf.Lerp(fogG, natG, skyPreserve);
                    outB = Mathf.Lerp(fogB, natB, skyPreserve);
                    if (skyPreserve > 0.20f) fullColorCount++;
                    else monoSonarCount++;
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

                // Unpowered dimming or Silent Running tactical crimson tint directly in composite texture (Unlit/Texture has no _Color)
                if (!powered)
                {
                    outR *= 0.03f;
                    outG *= 0.06f;
                    outB *= 0.10f;
                }
                else if (silent)
                {
                    float l = outR * 0.30f + outG * 0.59f + outB * 0.11f;
                    outR = Mathf.Lerp(outR, Mathf.Clamp01(l * 1.15f + 0.12f), 0.38f);
                    outG = Mathf.Lerp(outG, l * 0.24f, 0.48f);
                    outB = Mathf.Lerp(outB, l * 0.26f, 0.48f);
                }

                _compositePixels[i] = new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(outR * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(outG * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(outB * 255f), 0, 255),
                    255);
            }

            if (fullPass && totalDisk > 0)
            {
                float inv = 1f / totalDisk;
                LastFullColorPixelRatio = fullColorCount * inv;
                LastGradientPixelRatio = gradientCount * inv;
                LastMonochromeSonarPixelRatio = monoSonarCount * inv;
                LastMinDistanceMeters = validDistSamples > 0 ? minDistSeen : MaxSonarRangeMeters;
                LastMedianDistanceMeters = validDistSamples > 0 ? (distSum / validDistSamples) : MaxSonarRangeMeters;
                LastMaxDistanceMeters = validDistSamples > 0 ? maxDistSeen : MaxSonarRangeMeters;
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
            float progress = Mathf.Clamp01(1f - (_sonarPulseTimer / SonarPulseDuration));

            if (_sonarPulseSphere != null)
            {
                bool hideForSilent = _silentRunningTint;
                _sonarPulseSphere.SetActive(!hideForSilent);
                if (!hideForSilent)
                {
                    float radius = Mathf.Lerp(2.5f, 65f, progress);
                    _sonarPulseSphere.transform.localPosition = new Vector3(0f, 0f, 33.0f + radius + progress * 20f);
                    _sonarPulseSphere.transform.localScale = new Vector3(radius * 1.4f, radius * 1.1f, radius * 0.45f);
                    if (_sonarPulseMat != null)
                    {
                        float alpha = (1f - progress) * 0.14f;
                        _sonarPulseMat.color = new Color(0.05f, 0.94f, 1.0f, alpha);
                    }
                }
            }

            UpdateARDomeShaderTint();

            if (_sonarPulseTimer <= 0f)
            {
                _sonarPulseTimer = 0f;
                if (_sonarPulseSphere != null) _sonarPulseSphere.SetActive(false);
                UpdateARDomeShaderTint();
            }
        }

        public void CancelSonarPulseVisual()
        {
            _sonarPulseTimer = 0f;
            if (_sonarPulseSphere != null) _sonarPulseSphere.SetActive(false);
            UpdateARDomeShaderTint();
        }

        // ==================== PUBLIC API (Piloting, Chair, AESA Sonar & InGameTestHarness) ====================

        public void EnterPilotSeat()
        {
            RequestEnterPilotSeat();
        }

        public void RequestEnterPilotSeat()
        {
            if (IsPlayerSeated || _seatEnterInProgress || !CanTogglePilotSeatNow) return;
            _seatEnterInProgress = true;
            _seatToggleCooldownUntil = Time.unscaledTime + 0.50f;
            if (_pilotChairUseableCollider != null) _pilotChairUseableCollider.enabled = false;
            ClearHandReticleSafe();
            _seatEnterCoroutine = StartCoroutine(EnterPilotSeatRoutine());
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

        private IEnumerator EnterPilotSeatRoutine()
        {
            try
            {
                if (Builder.isPlacing)
                {
                    try
                    {
                        Builder.End();
                    }
                    catch { }
                }

                yield return null;

                if (IsPlayerSeated || _sub == null) yield break;

                BindBridgeReferences();
                IsPlayerSeated = true;

                if (_pilotChairSolidCollider != null) _pilotChairSolidCollider.enabled = false;
                if (_pilotChairUseableCollider != null) _pilotChairUseableCollider.enabled = false;
                ClearHandReticleSafe();
                _chairModeLockedByTest = false;
                CurrentChairMode = PilotChairDeckMode.SphereCenter;

                _sub.IsPiloting = true;
                if (_sub.HasPower && !_sub.EngineRunning)
                {
                    _sub.SetEngineRunning(true, playVoice: true);
                }

                try
                {
                    MainCameraControl.main?.ResetCamera();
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

                // USER-FIX-106: Seat player immediately at chair's current Y and smoothly lower into AR Dome center over 1.30s!
                KeepPlayerLockedInPilotSeat();
                StartSmoothChairElevation(SphereCenterLocalY, 1.30f);
                AlfaSubController.PlayFmodEventOneShot(
                    "event:/sub/cyclops/docking_doors_close",
                    PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                    0.45f);
                UpdateARDomeShaderTint();
            }
            finally
            {
                _seatEnterInProgress = false;
                _seatEnterCoroutine = null;
            }
        }

        public void RequestExitPilotSeat(PilotChairDeckMode returnDeck = PilotChairDeckMode.UpperDeck)
        {
            if (!IsPlayerSeated) return;

            // [SCEN-33] Immediately stop accepting throttle inputs on frame 0 of [E] exit so the submarine NEVER surges during the 1.05s chair ascent!
            if (_sub != null)
            {
                _sub.IsPiloting = false;
                _sub.PumpJetController?.ClearControlInputs();
            }
            ClearTorpedoAcousticLock();

            if (AlfaSubController.SuppressHudForScreenshots || Plugin.IsAutomatedTestRunning || !gameObject.activeInHierarchy)
            {
                ExitPilotSeat(returnDeck);
                return;
            }
            if (_seatExitInProgress) return;
            _seatExitInProgress = true;
            _seatExitCoroutine = StartCoroutine(ExitPilotSeatSmoothRoutine(returnDeck));
        }

        private IEnumerator ExitPilotSeatSmoothRoutine(PilotChairDeckMode returnDeck)
        {
            _seatExitInProgress = true;
            _seatToggleCooldownUntil = Time.unscaledTime + 1.25f;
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

                float targetY = returnDeck == PilotChairDeckMode.UpperDeck ? UpperDeckLocalY : LowerDeckLocalY;
                CurrentChairMode = returnDeck;
                AlfaSubController.PlayFmodEventOneShot(
                    "event:/sub/cyclops/docking_doors_open",
                    PilotChairPivot != null ? PilotChairPivot.position : transform.position,
                    0.45f);
                StartSmoothChairElevation(targetY, 1.05f);

                float deadline = Time.unscaledTime + 1.35f;
                while (IsPlayerSeated && _chairAnimActive && Time.unscaledTime < deadline)
                {
                    yield return null;
                }
            }
            finally
            {
                _seatExitInProgress = false;
                _seatExitCoroutine = null;
            }

            if (IsPlayerSeated)
            {
                ExitPilotSeat(returnDeck);
            }
        }

        public void ExitPilotSeat(PilotChairDeckMode returnDeck = PilotChairDeckMode.UpperDeck)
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

            Player p = Player.main;
            if (p != null && _sub != null && _sub.InteriorController != null)
            {
                Vector3 safeLocal = returnDeck == PilotChairDeckMode.UpperDeck
                    ? new Vector3(0f, 1.38f, 19.6f)
                    : new Vector3(0f, -1.10f, 19.6f);
                Vector3 safeWorld = transform.TransformPoint(safeLocal);
                Quaternion levelYaw = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
                p.SetPosition(safeWorld, levelYaw);
            }

            ReleasePlayerPilotLock(p);

            if (_pilotChairSolidCollider != null) _pilotChairSolidCollider.enabled = true;
            if (_pilotChairUseableCollider != null) _pilotChairUseableCollider.enabled = true;
            ClearHandReticleSafe();
            _chairModeLockedByTest = false;
            CurrentChairMode = returnDeck;
            float returnTargetY = returnDeck == PilotChairDeckMode.UpperDeck ? UpperDeckLocalY : LowerDeckLocalY;
            StartSmoothChairElevation(returnTargetY, 1.30f);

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
                if (PilotChairPivot != null)
                {
                    PilotChairPivot.localPosition = new Vector3(_chairBaseLocalPos.x, _targetChairY, _chairBaseLocalPos.z);
                }
                SyncGangwaySafetyGateState();
            }
            else
            {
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
            if (crimson && _sonarPulseSphere != null)
            {
                _sonarPulseSphere.SetActive(false);
                _sonarPulseTimer = 0f;
            }
            if (_pipelineInitialized && !_isShowingLivePortalFeed)
            {
                Composite2xColorToSonarTexture();
            }
            UpdateARDomeShaderTint();
        }

        public int TriggerAesaSonarPulse()
        {
            if (_sub != null && !_sub.HasPower) return 0;
            _sub?.ConsumeEnergy(SonarEnergyCost);
            _sub?.InjectTransientNoise(0.35f, 2.5f);
            _sub?.PlayVoiceAlert(AlfaVoiceAlert.SonarActive);

            SetupSonarPulseVisual();
            _sonarPulseTimer = SonarPulseDuration;
            if (_sonarPulseSphere != null)
            {
                bool hideForSilent = _silentRunningTint;
                _sonarPulseSphere.SetActive(!hideForSilent);
                if (!hideForSilent)
                {
                    _sonarPulseSphere.transform.localPosition = new Vector3(0f, 0f, 35.5f);
                    _sonarPulseSphere.transform.localScale = new Vector3(3.5f, 2.75f, 1.125f);
                    if (_sonarPulseMat != null)
                    {
                        _sonarPulseMat.color = new Color(0.05f, 0.94f, 1.0f, 0.14f);
                    }
                }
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

            // USER-FIX-18 & USER-FIX-102: Cap AESA active sonar at 200m and scan via zero-GC OverlapSphereNonAlloc + GetComponentInParent!
            float effectiveSonarRange = Mathf.Min(AesaSonarRange, MaxSonarRangeMeters);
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

                AggressiveWhenSeeTarget agg = col.GetComponentInParent<AggressiveWhenSeeTarget>();
                if (agg != null)
                {
                    if (!_sonarVisitedEntities.Add(agg.transform)) continue;
                    _sonarContacts.Add(new AesaSonarContact
                    {
                        WorldPosition = colTf.position,
                        DistanceMeters = dist,
                        Category = SonarContactCategory.HostileLeviathan,
                        HighlightColor = new Color(1.0f, 0.15f, 0.25f),
                        Label = AlfaLoc.Pick($"HOSTILE ({dist:0}m)", $"敌对目标 ({dist:0}m)")
                    });
                    continue;
                }

                Creature creature = col.GetComponentInParent<Creature>();
                if (creature != null)
                {
                    if (!_sonarVisitedEntities.Add(creature.transform)) continue;
                    _sonarContacts.Add(new AesaSonarContact
                    {
                        WorldPosition = colTf.position,
                        DistanceMeters = dist,
                        Category = SonarContactCategory.PassiveCreature,
                        HighlightColor = new Color(0.15f, 1.0f, 0.55f),
                        Label = AlfaLoc.Pick($"FAUNA ({dist:0}m)", $"海洋生物 ({dist:0}m)")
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
                        Label = AlfaLoc.Pick($"RESOURCE ({dist:0}m)", $"矿产资源 ({dist:0}m)")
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
                        Label = AlfaLoc.Pick($"STRUCTURE ({dist:0}m)", $"结构/残骸 ({dist:0}m)")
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
                        Label = AlfaLoc.Pick($"TERRAIN {bestDist:0}m", $"海底地形 {bestDist:0}m")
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

        private GameObject _pilotHudCanvasGo;
        private RectTransform _pilotHudRootRt;
        private GameObject _pilotHelmPodsRootGo;
        private GameObject _pilotBottomLegendGo;
        private TextMeshProUGUI _pilotBottomLegendText;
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

        // Left Pod refs (Depth, Speed Mode, Hull Integrity + TrackRing, Fire & Creature Warnings)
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

        // Right Pod refs (Power, Acoustic Noise + TrackRing, 4 Tactical Status Pills)
        private Image _rightPodRimImg;
        private TextMeshProUGUI _rightHeaderText;
        private Image _rightPowerBarFill;
        private TextMeshProUGUI _rightPowerPctText;
        private Image _rightNoiseBarFill;
        private Image _rightNoiseTrackRing;
        private Image _rightNoiseArcBadge;
        private TextMeshProUGUI _rightNoiseValueText;
        private Image _pillSilentBg;
        private TextMeshProUGUI _pillSilentText;
        private Image _pillShieldBg;
        private TextMeshProUGUI _pillShieldText;
        private Image _pillSonarBg;
        private TextMeshProUGUI _pillSonarText;
        private Image _pillAutoLevelBg;
        private TextMeshProUGUI _pillAutoLevelText;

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
        private float _proximitySampleTimer;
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
                if (agg == null && cr == null) continue;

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
            BuildBottomLegendPill(podsRt);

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
                "LOCKED",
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
                "ALFA-705 HELM  •  HDG 000° N  •  AR DOME 1.5×",
                16f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _topCompassText.rectTransform.offsetMin = new Vector2(16f, 0f);
            _topCompassText.rectTransform.offsetMax = new Vector2(-16f, 0f);
        }

        private void BuildLeftTelemetryPod(RectTransform parent)
        {
            GameObject holder = new GameObject("LeftTelemetryPod_Holder");
            holder.transform.SetParent(parent, false);
            RectTransform hrt = holder.AddComponent<RectTransform>();
            hrt.anchorMin = new Vector2(0f, 0f);
            hrt.anchorMax = new Vector2(0f, 0f);
            hrt.pivot = new Vector2(0f, 0f);
            hrt.anchoredPosition = new Vector2(48f, 48f);
            hrt.sizeDelta = new Vector2(360f, 190f);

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
                "PROPULSION & DEPTH  •  6× PUMP-JET",
                12.5f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold,
                raycastTarget: false);
            _leftHeaderText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftHeaderText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftHeaderText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _leftHeaderText.rectTransform.anchoredPosition = new Vector2(0f, -10f);
            _leftHeaderText.rectTransform.sizeDelta = new Vector2(-32f, 18f);

            // Depth readout
            _leftDepthTagText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "DepthTag",
                "DEPTH",
                12.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftDepthTagText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftDepthTagText.rectTransform.anchorMax = new Vector2(0f, 1f);
            _leftDepthTagText.rectTransform.pivot = new Vector2(0f, 1f);
            _leftDepthTagText.rectTransform.anchoredPosition = new Vector2(16f, -34f);
            _leftDepthTagText.rectTransform.sizeDelta = new Vector2(68f, 26f);

            _leftDepthValueText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "DepthValue",
                "0m / 1700m",
                21f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Right,
                FontStyles.Bold);
            _leftDepthValueText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftDepthValueText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftDepthValueText.rectTransform.pivot = new Vector2(1f, 1f);
            _leftDepthValueText.rectTransform.anchoredPosition = new Vector2(-16f, -31f);
            _leftDepthValueText.rectTransform.sizeDelta = new Vector2(-90f, 28f);

            // Speed Mode capsule + m/s readout
            _leftSpeedPillBg = CreateSlicedPill(card.transform, "SpeedModePill", AlfaVanillaUiTheme.CardActiveFill, out RectTransform spRt);
            spRt.anchorMin = new Vector2(0f, 1f);
            spRt.anchorMax = new Vector2(0f, 1f);
            spRt.pivot = new Vector2(0f, 1f);
            spRt.anchoredPosition = new Vector2(16f, -66f);
            spRt.sizeDelta = new Vector2(182f, 28f);

            _leftSpeedPillText = AlfaVanillaUiTheme.CreateTmpText(
                spRt,
                "ModeLabel",
                "AHEAD STANDARD",
                13.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center,
                FontStyles.Bold);

            _leftSpeedMsText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "SpeedMs",
                "SPD 0.0 m/s",
                15f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Right,
                FontStyles.Bold);
            _leftSpeedMsText.rectTransform.anchorMin = new Vector2(1f, 1f);
            _leftSpeedMsText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _leftSpeedMsText.rectTransform.pivot = new Vector2(1f, 1f);
            _leftSpeedMsText.rectTransform.anchoredPosition = new Vector2(-16f, -66f);
            _leftSpeedMsText.rectTransform.sizeDelta = new Vector2(138f, 28f);

            // [B3-03] Dark-cyan 100% TrackRing behind Hull Integrity radial arc badge
            GameObject hullTrackRingGo = new GameObject("HullArcTrackRing");
            hullTrackRingGo.transform.SetParent(card.transform, false);
            RectTransform htrRt = hullTrackRingGo.AddComponent<RectTransform>();
            htrRt.anchorMin = new Vector2(0f, 1f);
            htrRt.anchorMax = new Vector2(0f, 1f);
            htrRt.pivot = new Vector2(0f, 0.5f);
            htrRt.anchoredPosition = new Vector2(16f, -116f);
            htrRt.sizeDelta = new Vector2(26f, 26f);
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
            haRt.anchoredPosition = new Vector2(16f, -116f);
            haRt.sizeDelta = new Vector2(26f, 26f);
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
                "HULL 100%",
                13.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftHullPctText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _leftHullPctText.rectTransform.anchorMax = new Vector2(0f, 1f);
            _leftHullPctText.rectTransform.pivot = new Vector2(0f, 0.5f);
            _leftHullPctText.rectTransform.anchoredPosition = new Vector2(48f, -110f);
            _leftHullPctText.rectTransform.sizeDelta = new Vector2(110f, 20f);

            Image hullTrack = CreateSlicedPill(card.transform, "HullBarTrack", new Color(0.02f, 0.08f, 0.13f, 0.92f), out RectTransform htRt);
            htRt.anchorMin = new Vector2(0f, 1f);
            htRt.anchorMax = new Vector2(1f, 1f);
            htRt.pivot = new Vector2(0f, 0.5f);
            htRt.anchoredPosition = new Vector2(48f, -126f);
            htRt.sizeDelta = new Vector2(-64f, 10f);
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

            // Bottom warning capsules (FIRE + CREATURE ATTACK)
            _leftFireWarnBg = CreateSlicedPill(card.transform, "FireWarnPill", AlfaVanillaUiTheme.CardIdleFill, out RectTransform fwRt);
            fwRt.anchorMin = new Vector2(0f, 0f);
            fwRt.anchorMax = new Vector2(0f, 0f);
            fwRt.pivot = new Vector2(0f, 0f);
            fwRt.anchoredPosition = new Vector2(16f, 12f);
            fwRt.sizeDelta = new Vector2(158f, 30f);

            GameObject fwIconGo = new GameObject("Icon");
            fwIconGo.transform.SetParent(fwRt, false);
            RectTransform fwiRt = fwIconGo.AddComponent<RectTransform>();
            fwiRt.anchorMin = new Vector2(0f, 0.5f);
            fwiRt.anchorMax = new Vector2(0f, 0.5f);
            fwiRt.pivot = new Vector2(0f, 0.5f);
            fwiRt.anchoredPosition = new Vector2(8f, 0f);
            fwiRt.sizeDelta = new Vector2(20f, 20f);
            _leftFireWarnIcon = fwIconGo.AddComponent<Image>();
            _leftFireWarnIcon.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.FireExtinguisher);
            _leftFireWarnIcon.preserveAspect = true;
            _leftFireWarnIcon.raycastTarget = false;

            _leftFireWarnText = AlfaVanillaUiTheme.CreateTmpText(
                fwRt,
                "Label",
                "FIRE CLEAR",
                12f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftFireWarnText.rectTransform.offsetMin = new Vector2(33f, 0f);
            _leftFireWarnText.rectTransform.offsetMax = new Vector2(-8f, 0f);

            _leftCreatureWarnBg = CreateSlicedPill(card.transform, "CreatureWarnPill", AlfaVanillaUiTheme.CardIdleFill, out RectTransform cwRt);
            cwRt.anchorMin = new Vector2(1f, 0f);
            cwRt.anchorMax = new Vector2(1f, 0f);
            cwRt.pivot = new Vector2(1f, 0f);
            cwRt.anchoredPosition = new Vector2(-16f, 12f);
            cwRt.sizeDelta = new Vector2(162f, 30f);

            GameObject cwIconGo = new GameObject("Icon");
            cwIconGo.transform.SetParent(cwRt, false);
            RectTransform cwiRt = cwIconGo.AddComponent<RectTransform>();
            cwiRt.anchorMin = new Vector2(0f, 0.5f);
            cwiRt.anchorMax = new Vector2(0f, 0.5f);
            cwiRt.pivot = new Vector2(0f, 0.5f);
            cwiRt.anchoredPosition = new Vector2(8f, 0f);
            cwiRt.sizeDelta = new Vector2(20f, 20f);
            _leftCreatureWarnIcon = cwIconGo.AddComponent<Image>();
            _leftCreatureWarnIcon.sprite = AlfaVanillaUiTheme.GetTechSprite(TechType.CyclopsShieldModule);
            _leftCreatureWarnIcon.preserveAspect = true;
            _leftCreatureWarnIcon.raycastTarget = false;

            _leftCreatureWarnText = AlfaVanillaUiTheme.CreateTmpText(
                cwRt,
                "Label",
                "THREAT CLEAR",
                12f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _leftCreatureWarnText.rectTransform.offsetMin = new Vector2(33f, 0f);
            _leftCreatureWarnText.rectTransform.offsetMax = new Vector2(-8f, 0f);
        }

        private void BuildRightTelemetryPod(RectTransform parent)
        {
            GameObject holder = new GameObject("RightTelemetryPod_Holder");
            holder.transform.SetParent(parent, false);
            RectTransform hrt = holder.AddComponent<RectTransform>();
            hrt.anchorMin = new Vector2(1f, 0f);
            hrt.anchorMax = new Vector2(1f, 0f);
            hrt.pivot = new Vector2(1f, 0f);
            hrt.anchoredPosition = new Vector2(-48f, 48f);
            hrt.sizeDelta = new Vector2(360f, 190f);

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
                "REACTOR, ACOUSTICS & TACTICAL",
                12.5f,
                AlfaVanillaUiTheme.TextMuted,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightHeaderText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightHeaderText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightHeaderText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _rightHeaderText.rectTransform.anchoredPosition = new Vector2(0f, -10f);
            _rightHeaderText.rectTransform.sizeDelta = new Vector2(-32f, 18f);

            // Power Bar + %
            _rightPowerPctText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "PowerPct",
                "PWR 100%",
                14f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightPowerPctText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightPowerPctText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightPowerPctText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _rightPowerPctText.rectTransform.anchoredPosition = new Vector2(0f, -33f);
            _rightPowerPctText.rectTransform.sizeDelta = new Vector2(-32f, 20f);

            CreateSlicedPill(card.transform, "PowerBarTrack", new Color(0.02f, 0.08f, 0.13f, 0.92f), out RectTransform ptRt);
            ptRt.anchorMin = new Vector2(0f, 1f);
            ptRt.anchorMax = new Vector2(1f, 1f);
            ptRt.pivot = new Vector2(0.5f, 1f);
            ptRt.anchoredPosition = new Vector2(0f, -55f);
            ptRt.sizeDelta = new Vector2(-32f, 10f);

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

            // [B3-03] Dark-cyan 100% TrackRing behind Acoustic Noise radial arc badge
            GameObject noiseTrackRingGo = new GameObject("NoiseArcTrackRing");
            noiseTrackRingGo.transform.SetParent(card.transform, false);
            RectTransform ntrRt = noiseTrackRingGo.AddComponent<RectTransform>();
            ntrRt.anchorMin = new Vector2(0f, 1f);
            ntrRt.anchorMax = new Vector2(0f, 1f);
            ntrRt.pivot = new Vector2(0f, 0.5f);
            ntrRt.anchoredPosition = new Vector2(16f, -86f);
            ntrRt.sizeDelta = new Vector2(24f, 24f);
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
            naRt.anchoredPosition = new Vector2(16f, -86f);
            naRt.sizeDelta = new Vector2(24f, 24f);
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
                "NOISE  15m",
                13.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _rightNoiseValueText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _rightNoiseValueText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _rightNoiseValueText.rectTransform.pivot = new Vector2(0f, 0.5f);
            _rightNoiseValueText.rectTransform.anchoredPosition = new Vector2(46f, -80f);
            _rightNoiseValueText.rectTransform.sizeDelta = new Vector2(-62f, 18f);

            CreateSlicedPill(card.transform, "NoiseBarTrack", new Color(0.02f, 0.08f, 0.13f, 0.92f), out RectTransform ntRt);
            ntRt.anchorMin = new Vector2(0f, 1f);
            ntRt.anchorMax = new Vector2(1f, 1f);
            ntRt.pivot = new Vector2(0f, 0.5f);
            ntRt.anchoredPosition = new Vector2(46f, -94f);
            ntRt.sizeDelta = new Vector2(-62f, 9f);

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

            // 2x2 Tactical Status Pills (SILENT RUNNING, SHIELD, AESA SONAR, AUTO-LEVEL)
            void MakeStatusPill(string name, string label, Vector2 anchoredPos, out Image bg, out TextMeshProUGUI txt)
            {
                bg = CreateSlicedPill(card.transform, name, AlfaVanillaUiTheme.CardIdleFill, out RectTransform prt);
                prt.anchorMin = new Vector2(0f, 0f);
                prt.anchorMax = new Vector2(0f, 0f);
                prt.pivot = new Vector2(0f, 0f);
                prt.anchoredPosition = anchoredPos;
                prt.sizeDelta = new Vector2(159f, 28f);
                txt = AlfaVanillaUiTheme.CreateTmpText(
                    prt,
                    "Label",
                    label,
                    12f,
                    AlfaVanillaUiTheme.TextMuted,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold);
                txt.rectTransform.offsetMin = new Vector2(8f, 0f);
                txt.rectTransform.offsetMax = new Vector2(-8f, 0f);
            }

            MakeStatusPill("Pill_Silent",    "SILENT RUNNING", new Vector2(16f, 46f),  out _pillSilentBg,    out _pillSilentText);
            MakeStatusPill("Pill_Shield",    "SHIELD",         new Vector2(185f, 46f), out _pillShieldBg,    out _pillShieldText);
            MakeStatusPill("Pill_Sonar",     "AESA SONAR",     new Vector2(16f, 12f),  out _pillSonarBg,     out _pillSonarText);
            MakeStatusPill("Pill_AutoLevel", "AUTO-LEVEL",     new Vector2(185f, 12f), out _pillAutoLevelBg, out _pillAutoLevelText);
        }

        private void BuildProximityAndOrdnanceCapsules(RectTransform parent)
        {
            // Left Upper Capsule: 6-Way Proximity Clearance Readout & <12m Collision Alert (Bow / Stern / Keel + Flanks)
            _proximityPillBg = CreateSlicedPill(parent, "ProximityClearancePill", AlfaVanillaUiTheme.PanelGlassFill, out RectTransform proxRt);
            proxRt.anchorMin = new Vector2(0f, 0f);
            proxRt.anchorMax = new Vector2(0f, 0f);
            proxRt.pivot = new Vector2(0f, 0f);
            proxRt.anchoredPosition = new Vector2(48f, 248f);
            proxRt.sizeDelta = new Vector2(360f, 38f);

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
                "CLR   BOW >12m  •  KEEL >12m  •  STERN >12m",
                12.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _proximityPillText.rectTransform.offsetMin = new Vector2(12f, 0f);
            _proximityPillText.rectTransform.offsetMax = new Vector2(-12f, 0f);

            // Right Upper Capsule: Live Torpedo ([T]) & Creature Decoy ([J]) Ordnance Counter
            _ordnancePillBg = CreateSlicedPill(parent, "OrdnanceAmmoPill", AlfaVanillaUiTheme.PanelGlassFill, out RectTransform ordRt);
            ordRt.anchorMin = new Vector2(1f, 0f);
            ordRt.anchorMax = new Vector2(1f, 0f);
            ordRt.pivot = new Vector2(1f, 0f);
            ordRt.anchoredPosition = new Vector2(-48f, 248f);
            ordRt.sizeDelta = new Vector2(360f, 38f);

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
                "[T] TORP 0/16   •   [J] DECOY 0/1",
                12.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _ordnancePillText.rectTransform.offsetMin = new Vector2(12f, 0f);
            _ordnancePillText.rectTransform.offsetMax = new Vector2(-12f, 0f);
        }

        /// <summary>
        /// [B2-03] Builds the 128x128px Dual-Ring Acoustic Threat Rose above the Right Telemetry Pod (0 GC pooled blips).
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
            rt.anchoredPosition = new Vector2(-48f, 298f);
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
                "SONAR 150m",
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
            rt.anchoredPosition = new Vector2(-48f, -106f);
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
                "CAM-03 • AFT REVERSE",
                11.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            _reversePipTitleText.rectTransform.offsetMin = new Vector2(10f, 0f);
            _reversePipTitleText.rectTransform.offsetMax = new Vector2(-110f, 0f);

            _reversePipClearanceText = AlfaVanillaUiTheme.CreateTmpText(
                tbRt,
                "SternClearance",
                "STERN >12m",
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
            return meters < 12.0f ? $"{meters:0.0}m" : (meters <= 24.0f ? $"{meters:0}m" : ">12m");
        }

        private void BuildBottomLegendPill(RectTransform parent)
        {
            // [B3-03] Raised to y = +126px so it sits cleanly above Subnautica's bottom 5-slot QuickSlots bar!
            Image legBg = CreateSlicedPill(parent, "BottomControlLegendPill", AlfaVanillaUiTheme.PanelDeepBg, out RectTransform legRt);
            legRt.anchorMin = new Vector2(0.5f, 0f);
            legRt.anchorMax = new Vector2(0.5f, 0f);
            legRt.pivot = new Vector2(0.5f, 0f);
            legRt.anchoredPosition = new Vector2(0f, 126f);
            legRt.sizeDelta = new Vector2(1020f, 38f);
            _pilotBottomLegendGo = legBg.gameObject;

            GameObject rimGo = new GameObject("Rim");
            rimGo.transform.SetParent(legRt, false);
            RectTransform rimRt = rimGo.AddComponent<RectTransform>();
            rimRt.anchorMin = Vector2.zero;
            rimRt.anchorMax = Vector2.one;
            rimRt.offsetMin = Vector2.zero;
            rimRt.offsetMax = Vector2.zero;
            Image rimImg = rimGo.AddComponent<Image>();
            rimImg.sprite = AlfaVanillaUiTheme.GetRoundedOutlineSprite();
            rimImg.type = Image.Type.Sliced;
            rimImg.color = AlfaVanillaUiTheme.RimDim;
            rimImg.raycastTarget = false;

            _pilotBottomLegendText = AlfaVanillaUiTheme.CreateTmpText(
                legRt,
                "LegendText",
                "[WASD] Thrust  [Shift] Boost  [Space/C] Dive  [1-3] Speed  [X] Silent  [G] Sonar  [K] Shield  [T] Torp  [J] Decoy  [V] Cam  [E] Exit",
                12.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _pilotBottomLegendText.rectTransform.offsetMin = new Vector2(18f, 0f);
            _pilotBottomLegendText.rectTransform.offsetMax = new Vector2(-18f, 0f);
        }

        private void TryApplyCyclopsHelmSprites()
        {
            if (_cyclopsHelmSpritesApplied) return;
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

            if (shouldShowHelm)
            {
                // Strictly hide Bottom Control Legend Pill during ShowcasePilotHud (Shot 18)!
                if (_pilotBottomLegendGo != null)
                {
                    bool showLegend = !ShowcasePilotHud;
                    if (_pilotBottomLegendGo.activeSelf != showLegend)
                    {
                        _pilotBottomLegendGo.SetActive(showLegend);
                    }
                    if (showLegend && _pilotBottomLegendText != null)
                    {
                        AlfaVanillaUiTheme.ApplyTmpFont(_pilotBottomLegendText);
                        _pilotBottomLegendText.text = AlfaLoc.Pick(
                            "[WASD] Thrust  [Shift] Boost  [Space/C] Dive  [1-3] Speed  [X] Silent  [G] Sonar  [K] Shield  [T] Torp  [J] Decoy  [V] Cam  [E] Exit",
                            "[WASD] 推进  [Shift] 超空泡  [空格/C] 潜浮  [1-3] 档位  [X] 静默  [G] 声呐  [K] 护盾  [T] 鱼雷  [J] 诱饵  [V] 外摄  [E] 离座");
                    }
                }

                bool silent = _sub != null && _sub.SilentRunning;
                bool mhdBoost = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.IsSupercavitationBoostActive;
                bool crashBack = _sub != null && _sub.PumpJetController != null && _sub.PumpJetController.IsCrashBackBraking;
                Color activeRim = silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.RimCyan;
                if (_leftPodRimImg != null) _leftPodRimImg.color = activeRim;
                if (_rightPodRimImg != null) _rightPodRimImg.color = activeRim;
                if (_topCompassRimImg != null) _topCompassRimImg.color = activeRim;

                if (_leftHeaderText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftHeaderText);
                    _leftHeaderText.text = AlfaLoc.Pick("PROPULSION & DEPTH  •  6× PUMP-JET", "推进与水深遥测  •  六组矢量泵喷");
                }
                if (_leftDepthTagText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftDepthTagText);
                    _leftDepthTagText.text = AlfaLoc.Pick("DEPTH", "当前水深");
                }
                if (_rightHeaderText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_rightHeaderText);
                    _rightHeaderText.text = AlfaLoc.Pick("REACTOR, ACOUSTICS & TACTICAL", "核反应堆、声学特征与战术状态");
                }

                // 1. Top-Center Compass
                float hdg = transform.eulerAngles.y % 360f;
                if (hdg < 0f) hdg += 360f;
                string card = CompassCardinals[Mathf.RoundToInt(hdg / 45f) % 8];
                if (_topCompassText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_topCompassText);
                    string boostSuffix = mhdBoost ? AlfaLoc.Pick("  •  MHD 2.1×", "  •  超空泡 2.1×") : string.Empty;
                    _topCompassText.text = AlfaLoc.Pick(
                        $"ALFA-705 HELM  •  HDG {hdg:000}° {card}  •  AR DOME 1.5×{boostSuffix}",
                        $"阿尔法-705 舰桥  •  航向 {hdg:000}° {card}  •  全景球幕 1.5×{boostSuffix}");
                    _topCompassText.color = silent ? AlfaVanillaUiTheme.AccentRed : (mhdBoost ? AlfaVanillaUiTheme.AccentEmerald : AlfaVanillaUiTheme.TextCyan);
                }

                // 2. Left Pod: Depth, Speed Mode, Hull Integrity, Warnings
                float depthM = Mathf.Max(0f, -transform.position.y);
                float crushM = (_sub != null && _sub.DamageFireSystem != null) ? Mathf.Max(1f, _sub.DamageFireSystem.MaxCrushDepth) : 1700f;
                float crushRatio = depthM / crushM;
                if (_leftDepthValueText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftDepthValueText);
                    _leftDepthValueText.text = $"{depthM:0}m / {crushM:0}m";
                    _leftDepthValueText.color = crushRatio >= 0.85f
                        ? AlfaVanillaUiTheme.AccentRed
                        : (crushRatio >= 0.70f ? AlfaVanillaUiTheme.AccentAmber : AlfaVanillaUiTheme.TextBright);
                }

                bool engineOn = _sub == null || (_sub.EngineRunning && _sub.HasPower);
                float speedMs = (_sub != null && _sub.SubRigidbody != null) ? _sub.SubRigidbody.velocity.magnitude : 0f;
                if (_leftSpeedMsText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftSpeedMsText);
                    _leftSpeedMsText.text = AlfaLoc.Pick($"SPD {speedMs:0.0} m/s", $"航速 {speedMs:0.0} m/s");
                }

                if (_leftSpeedPillBg != null && _leftSpeedPillText != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_leftSpeedPillText);
                    if (!engineOn)
                    {
                        _leftSpeedPillText.text = AlfaLoc.Pick("ENGINE OFF", "引擎停机");
                        _leftSpeedPillText.color = AlfaVanillaUiTheme.AccentAmber;
                        _leftSpeedPillBg.color = new Color(0.32f, 0.14f, 0.04f, 0.92f);
                    }
                    else if (crashBack)
                    {
                        _leftSpeedPillText.text = AlfaLoc.Pick("CRASH-BACK", "紧急反推制动");
                        _leftSpeedPillText.color = AlfaVanillaUiTheme.TextBright;
                        _leftSpeedPillBg.color = new Color(0.52f, 0.10f, 0.08f, 0.96f);
                    }
                    else if (mhdBoost)
                    {
                        _leftSpeedPillText.text = AlfaLoc.Pick("MHD OVERDRIVE", "超空泡过载");
                        _leftSpeedPillText.color = AlfaVanillaUiTheme.AccentEmerald;
                        _leftSpeedPillBg.color = new Color(0.06f, 0.38f, 0.32f, 0.96f);
                    }
                    else
                    {
                        AlfaSpeedMode mode = _sub != null ? _sub.SpeedMode : AlfaSpeedMode.AheadStandard;
                        switch (mode)
                        {
                            case AlfaSpeedMode.AheadSlow:
                                _leftSpeedPillText.text = AlfaLoc.Pick("AHEAD SLOW", "低速静音 1/3");
                                _leftSpeedPillText.color = AlfaVanillaUiTheme.TextCyan;
                                _leftSpeedPillBg.color = AlfaVanillaUiTheme.CardIdleFill;
                                break;
                            case AlfaSpeedMode.AheadFlank:
                                _leftSpeedPillText.text = AlfaLoc.Pick("AHEAD FLANK", "全速突防 MAX");
                                _leftSpeedPillText.color = (_sub != null && _sub.EngineHeat > 70f)
                                    ? AlfaVanillaUiTheme.AccentRed
                                    : AlfaVanillaUiTheme.AccentAmber;
                                _leftSpeedPillBg.color = new Color(0.36f, 0.12f, 0.06f, 0.94f);
                                break;
                            default:
                                _leftSpeedPillText.text = AlfaLoc.Pick("AHEAD STANDARD", "标准巡航 2/3");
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
                    _leftHullPctText.text = AlfaLoc.Pick($"HULL {hull01 * 100f:0}%", $"船体 {hull01 * 100f:0}%");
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
                        _leftFireWarnText.text = AlfaLoc.Pick("FIRE ALERT", "火灾警报");
                        _leftFireWarnText.color = AlfaVanillaUiTheme.TextBright;
                    }
                    else
                    {
                        _leftFireWarnBg.color = new Color(0.03f, 0.13f, 0.20f, 0.55f);
                        _leftFireWarnIcon.color = new Color(0.50f, 0.72f, 0.80f, 0.40f);
                        _leftFireWarnText.text = AlfaLoc.Pick("FIRE CLEAR", "无火情");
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
                            ? AlfaLoc.Pick("LEVIATHAN + BREACH", "利维坦 + 裂口")
                            : (leviathanNear
                                ? AlfaLoc.Pick("LEVIATHAN THREAT", "利维坦威胁")
                                : AlfaLoc.Pick("HULL BREACH", "船体裂口"));
                        _leftCreatureWarnText.color = AlfaVanillaUiTheme.TextBright;
                    }
                    else
                    {
                        _leftCreatureWarnBg.color = new Color(0.03f, 0.13f, 0.20f, 0.55f);
                        _leftCreatureWarnIcon.color = new Color(0.50f, 0.72f, 0.80f, 0.40f);
                        _leftCreatureWarnText.text = AlfaLoc.Pick("THREAT CLEAR", "周边安全");
                        _leftCreatureWarnText.color = new Color(0.52f, 0.75f, 0.82f, 0.58f);
                    }
                }

                // 2b. 6-Way Proximity Collision Clearance Capsule (8 Hz raycasts, <12m Bow/Stern/Keel/Flank Alert)
                _proximitySampleTimer += Time.unscaledDeltaTime;
                if (_proximitySampleTimer >= 0.125f)
                {
                    _proximitySampleTimer = 0f;
                    SampleSixWayProximityClearance();
                }
                if (_proximityPillText != null && _proximityPillBg != null && _proximityPillRim != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_proximityPillText);
                    float minAll = Mathf.Min(
                        Mathf.Min(ProximityBowMeters, ProximitySternMeters),
                        Mathf.Min(Mathf.Min(ProximityKeelMeters, ProximityDorsalMeters), Mathf.Min(ProximityPortMeters, ProximityStbdMeters)));
                    float minFlank = Mathf.Min(ProximityDorsalMeters, Mathf.Min(ProximityPortMeters, ProximityStbdMeters));
                    string flankSuffix = minFlank < 12.0f
                        ? (ProximityPortMeters <= minFlank + 0.05f ? AlfaLoc.Pick($" • PORT {ProximityPortMeters:0.0}m", $" • 左舷 {ProximityPortMeters:0.0}m")
                            : ProximityStbdMeters <= minFlank + 0.05f ? AlfaLoc.Pick($" • STBD {ProximityStbdMeters:0.0}m", $" • 右舷 {ProximityStbdMeters:0.0}m")
                            : AlfaLoc.Pick($" • TOP {ProximityDorsalMeters:0.0}m", $" • 背脊 {ProximityDorsalMeters:0.0}m"))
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
                            $"近距 <12m  艏 {FormatClearanceValue(ProximityBowMeters)} • 龙骨 {FormatClearanceValue(ProximityKeelMeters)} • 艉 {FormatClearanceValue(ProximitySternMeters)}{flankSuffix}");
                        _proximityPillText.color = AlfaVanillaUiTheme.TextBright;
                    }
                    else
                    {
                        _proximityPillBg.color = AlfaVanillaUiTheme.PanelGlassFill;
                        _proximityPillRim.color = activeRim;
                        _proximityPillText.text = AlfaLoc.Pick(
                            $"CLR   BOW {FormatClearanceValue(ProximityBowMeters)}  •  KEEL {FormatClearanceValue(ProximityKeelMeters)}  •  STERN {FormatClearanceValue(ProximitySternMeters)}",
                            $"净空   艏 {FormatClearanceValue(ProximityBowMeters)}  •  龙骨 {FormatClearanceValue(ProximityKeelMeters)}  •  艉 {FormatClearanceValue(ProximitySternMeters)}");
                        _proximityPillText.color = silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.TextCyan;
                    }
                }

                // 2c. Live Torpedo ([T]) & Creature Decoy ([J]) Ordnance Capsule + [B2-04] Dual Revolver Boresight & Lock Reticle
                if (_torpedoSys == null) _torpedoSys = GetComponent<RevolverTorpedoSystem>();
                if (_decoySys == null) _decoySys = GetComponent<DecoyLauncherSystem>();
                if (_ordnancePillText != null && _ordnancePillBg != null && _ordnancePillRim != null)
                {
                    AlfaVanillaUiTheme.ApplyTmpFont(_ordnancePillText);
                    int torpLoaded = _torpedoSys != null ? _torpedoSys.TotalLoadedTorpedoes : 0;
                    int decoyLoaded = _decoySys != null ? _decoySys.LoadedDecoyCount : 0;
                    int decoyMax = _decoySys != null ? _decoySys.MaxDecoyCapacity : 1;
                    _ordnancePillBg.color = AlfaVanillaUiTheme.PanelGlassFill;
                    _ordnancePillRim.color = activeRim;
                    _ordnancePillText.text = AlfaLoc.Pick(
                        $"[T] TORPEDO {torpLoaded}/16   •   [J] DECOY {decoyLoaded}/{decoyMax}",
                        $"[T] 左轮鱼雷 {torpLoaded}/16   •   [J] 声学诱饵 {decoyLoaded}/{decoyMax}");
                    _ordnancePillText.color = (torpLoaded == 0 && decoyLoaded == 0)
                        ? AlfaVanillaUiTheme.AccentAmber
                        : AlfaVanillaUiTheme.TextBright;
                }

                UpdateDualRevolverBoresightAndLockHud();

                // 3. Right Pod: Power, Acoustic Noise, 4 Tactical Status Pills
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
                        ? AlfaLoc.Pick($"PWR {pwr01 * 100f:0}%   •   HEAT {heat:0}%", $"电力 {pwr01 * 100f:0}%   •   热负荷 {heat:0}%")
                        : AlfaLoc.Pick($"PWR {pwr01 * 100f:0}%", $"电力 {pwr01 * 100f:0}%");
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
                    _rightNoiseValueText.text = AlfaLoc.Pick($"NOISE  {noiseM:0}m", $"噪声半径  {noiseM:0}m");
                    _rightNoiseValueText.color = noiseCol;
                }

                if (_pillSilentText != null) _pillSilentText.text = AlfaLoc.Pick("SILENT RUNNING", "静默潜航");
                if (_pillShieldText != null) _pillShieldText.text = AlfaLoc.Pick("SHIELD", "能量护盾");
                if (_pillSonarText != null) _pillSonarText.text = AlfaLoc.Pick("AESA SONAR", "相控阵声呐");
                if (_pillAutoLevelText != null) _pillAutoLevelText.text = AlfaLoc.Pick("AUTO-LEVEL", "自动配平");

                SetStatusPillState(_pillSilentBg, _pillSilentText, silent,
                    new Color(0.48f, 0.07f, 0.09f, 0.94f), AlfaVanillaUiTheme.AccentRed);
                SetStatusPillState(_pillShieldBg, _pillShieldText, _sub != null && _sub.ShieldActive,
                    AlfaVanillaUiTheme.CardActiveFill, AlfaVanillaUiTheme.TextCyan);
                SetStatusPillState(_pillSonarBg, _pillSonarText, IsSonarPulseActive,
                    AlfaVanillaUiTheme.CardActiveFill, AlfaVanillaUiTheme.RimHoverBright);
                SetStatusPillState(_pillAutoLevelBg, _pillAutoLevelText, _sub == null || _sub.HasPower,
                    new Color(0.05f, 0.30f, 0.24f, 0.88f), AlfaVanillaUiTheme.AccentEmerald);

                // 3b. [B2-03] Update 128x128px Dual-Ring Acoustic Threat Rose (0 GC)
                UpdateRightThreatRose(noiseM, noiseCol, silent, warnPulse);

                // 3c. [B2-05] Update Auto Reverse CAM-03 PiP window (zero camera cost when not reversing!)
                UpdateAutoReversePipWindow(silent);
            }

            // 4. Project up to 16 AESA Sonar Contact Reticles onto 1920x1080 Canvas RectTransform
            UpdateSonarContactReticles(IsSonarPulseActive);
        }

        private void UpdateDualRevolverBoresightAndLockHud()
        {
            if (_torpedoSys != null)
            {
                int stateHash = (_torpedoSys.TotalLoadedTorpedoes * 397) ^ (_torpedoSys.LeftDrumIndex * 17) ^ _torpedoSys.RightDrumIndex;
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
                        else if (tt == TechType.GasTorpedo)
                        {
                            d.color = isActive ? new Color(0.75f, 1.0f, 0.72f, 1f) : new Color(0.32f, 0.96f, 0.44f, 0.88f);
                        }
                        else
                        {
                            d.color = new Color(0.14f, 0.32f, 0.40f, 0.30f);
                        }
                        d.rectTransform.localScale = isActive ? Vector3.one * 1.28f : Vector3.one;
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
                        TechType nextType = TechType.None;
                        if (_cachedLeftDrumTypes != null)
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
                            ? AlfaLoc.Pick("VORTEX", "涡流弹")
                            : nextType == TechType.GasTorpedo
                                ? AlfaLoc.Pick("GAS", "毒气弹")
                                : AlfaLoc.Pick("EMPTY", "弹仓空");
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
                            ? AlfaLoc.Pick($"LOCKED • {distM:0}m", $"已锁定 • {distM:0}m")
                            : AlfaLoc.Pick($"LOCKING {CurrentLockProgress01 * 100f:0}%", $"声学截获 {CurrentLockProgress01 * 100f:0}%");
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
                _threatRoseCaptionText.text = AlfaLoc.Pick($"THREAT 150m", $"声学罗盘 150m");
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
                _reversePipTitleText.text = AlfaLoc.Pick("CAM-03 • AFT REVERSE", "CAM-03 • 倒车尾视");
                _reversePipTitleText.color = silent ? AlfaVanillaUiTheme.AccentRed : AlfaVanillaUiTheme.TextCyan;
            }
            if (_reversePipClearanceText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_reversePipClearanceText);
                _reversePipClearanceText.text = AlfaLoc.Pick(
                    $"STERN {FormatClearanceValue(ProximitySternMeters)}",
                    $"尾距 {FormatClearanceValue(ProximitySternMeters)}");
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
