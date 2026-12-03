using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    public enum ThreatSeverity
    {
        Ambient = 0,
        Caution = 1,
        HostileLeviathan = 2
    }

    public struct ThreatRadarContact
    {
        public string CreatureName;
        public Vector3 WorldPosition;
        public Vector3 LocalRelativePosition;
        public float DistanceMeters;
        public ThreatSeverity Severity;
    }

    /// <summary>
    /// 1:64 3D Holographic Ship Status & Damage Projector + Acoustic Noise Sphere & Leviathan Threat Radar.
    /// Features:
    ///   - Live 1:64 scale holographic status tint (Cyan healthy -> Amber damaged -> Crimson critical/Silent Running)
    ///   - Dynamic 3D breach & fire markers positioned accurately on the 1:64 hologram
    ///   - Live translucent 3D Acoustic Noise Sphere scaling directly with engine speed & Silent Running
    ///   - Periodic 150m Leviathan / aggressive predator radar scanner with 3D threat blips & attack alerts
    /// </summary>
    public class ShipDiagnosticsController : MonoBehaviour
    {
        public const float HologramScale = 1f / 64f; // 60m sub -> ~0.94m tabletop 3D hologram
        public const float MaxSonarRadarRangeMeters = 200f; // USER-FIX-18: Cap all sonar/radar radii <= 200m
        private const int ThreatBlipPoolSize = 10;
        private const int MaxDamageMarkerPoolSize = 32;

        private struct PooledThreatBlip
        {
            public GameObject Root;
            public Renderer SphereRenderer;
            public LineRenderer HaloLine;
            public LineRenderer StemLine;
        }

        [Header("Radar Settings (USER-FIX-18: Capped <= 200m)")]
        public float RadarScanRadius = 150f;
        public float RadarScanInterval = 0.6f;

        // Runtime Telemetry
        public float CurrentNoiseSphereRadius { get; private set; }
        public int ActiveDamageMarkerCount { get; private set; }
        public int ActiveThreatCount => _threatContacts.Count;
        public IReadOnlyList<ThreatRadarContact> ThreatContactsReadOnly => _threatContacts;
        public bool HasHostileLeviathanInRange { get; private set; }
        public bool IsBreachRepairHudPinned { get; private set; }

        private sealed class BreachRepairHudWidget
        {
            public GameObject Root;
            public RectTransform Rt;
            public Image RingImg;
            public TextMeshProUGUI LabelText;
        }

        private const int MaxBreachHudWidgets = 12;
        private GameObject _breachHudCanvasGo;
        private RectTransform _breachHudRootRt;
        private readonly BreachRepairHudWidget[] _breachHudPool = new BreachRepairHudWidget[MaxBreachHudWidgets];

        private AlfaSubController _sub;
        private AlfaSubRig _rig;
        private Transform _holoRoot;          // Left Table: 1:64 ALFA-705 Ship Status & Damage Hologram
        private Transform _noiseRadarRoot;    // Right Table: Geodesic Acoustic Noise Sphere & Leviathan Threat Radar
        private Transform _noiseSphereVisual;
        private Transform _statusScanPulse;
        private Material _noiseSphereMat;
        private Material _holoRingMat;
        private Material _holoHairlineMat;
        private Material _miniCoreMat;
        private Material _threatHostileRedMat;
        private Material _threatCautionAmberMat;
        private Material _breachMarkerRedMat;
        private Material _fireMarkerOrangeMat;
        private Transform _ringEquator;
        private Transform _ringMeridianA;
        private Transform _ringMeridianB;
        private Transform _ringTropicN;
        private Transform _ringTropicS;
        private Transform _ringSweep;
        private readonly List<Material> _hologramMaterials = new List<Material>();
        private readonly List<Material> _ownedMaterials = new List<Material>();
        private readonly List<GameObject> _damageMarkerPool = new List<GameObject>(MaxDamageMarkerPoolSize);
        private readonly List<Renderer> _damageMarkerRenderers = new List<Renderer>(MaxDamageMarkerPoolSize);
        private readonly PooledThreatBlip[] _threatBlipPool = new PooledThreatBlip[ThreatBlipPoolSize];
        private bool _threatBlipPoolCreated;
        private readonly Collider[] _radarOverlapBuffer = new Collider[512];
        private readonly HashSet<AggressiveWhenSeeTarget> _visitedAggressors = new HashSet<AggressiveWhenSeeTarget>();
        private readonly List<ThreatRadarContact> _threatContacts = new List<ThreatRadarContact>(32);
        private static readonly Comparison<ThreatRadarContact> ThreatContactSorter = CompareThreatContacts;

        private float _scanTimer;
        private bool _initialized;

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            _rig = GetComponent<AlfaSubRig>();
        }

        private void Start()
        {
            InitializeHologramAndRadar();
            RefreshDiagnosticsNow();
        }

        public void InitializeHologramAndRadar()
        {
            if (_initialized) return;
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();

            // 1. Locate Left Bridge Table Ship Status Hologram center ([B3-04] nudged +0.10m inboard & -0.08m aft to clear FLOODLIGHTS sightline!)
            Vector3 statusHoloLocalPos = new Vector3(-2.65f, 1.44f, 19.67f);
            Transform holoTableAnchor = FindDeepChild(transform, "Anchor_Bridge_HoloStatus_Table");
            if (holoTableAnchor != null)
            {
                statusHoloLocalPos = transform.InverseTransformPoint(holoTableAnchor.position) + new Vector3(0.10f, 1.38f, -0.08f);
            }
            else if (_rig != null && _rig.HoloPedestalMount != null)
            {
                statusHoloLocalPos = transform.InverseTransformPoint(_rig.HoloPedestalMount.position) + new Vector3(0.10f, -0.02f, -0.08f);
            }

            Transform existingHolo = transform.Find("Alfa_ShipDiagnostics_Hologram");
            if (existingHolo != null)
            {
                _holoRoot = existingHolo;
            }
            else
            {
                GameObject go = new GameObject("Alfa_ShipDiagnostics_Hologram");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = statusHoloLocalPos;
                _holoRoot = go.transform;
            }

            // 2. Locate Right Bridge Table Acoustic Noise Sphere & Leviathan Radar center (USER-FIX-26 + USER-FIX-67: raised +0.18m for 2.0x projection!)
            Vector3 noiseRadarLocalPos = new Vector3(+2.75f, 1.66f, 19.75f);
            Transform noiseTableAnchor = FindDeepChild(transform, "Anchor_Bridge_NoiseRadar_Table");
            if (noiseTableAnchor != null)
            {
                noiseRadarLocalPos = transform.InverseTransformPoint(noiseTableAnchor.position) + new Vector3(0f, 1.60f, 0f);
            }
            else
            {
                Transform legacyNoiseSphere = FindDeepChild(transform, "Cyclops_NoiseRadar_Acoustic_Sphere");
                if (legacyNoiseSphere != null)
                {
                    Renderer lr = legacyNoiseSphere.GetComponent<Renderer>();
                    if (lr != null)
                    {
                        noiseRadarLocalPos = transform.InverseTransformPoint(lr.bounds.center);
                    }
                }
            }

            Transform existingNoise = transform.Find("Alfa_NoiseRadar_Hologram");
            if (existingNoise != null)
            {
                _noiseRadarRoot = existingNoise;
            }
            else
            {
                GameObject go = new GameObject("Alfa_NoiseRadar_Hologram");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = noiseRadarLocalPos;
                _noiseRadarRoot = go.transform;
            }

            // USER-FIX-24 & USER-FIX-26: Hide ANY opaque legacy NoiseRadar_Acoustic_Sphere mesh anywhere in the hierarchy
            // and tune our 1:64 ALFA-705 Status Hologram meshes for ultra-crisp translucent Fresnel contour contrast!
            _hologramMaterials.Clear();
            _lastHealthTint = null;
            Color crispCyanHolo = new Color(0.05f, 0.78f, 0.98f, 0.50f);
            Renderer[] allSubRenderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < allSubRenderers.Length; i++)
            {
                Renderer r = allSubRenderers[i];
                if (r == null) continue;
                string rName = r.gameObject.name;

                if (rName.IndexOf("Noise_Sphere", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rName.IndexOf("NoiseSphere", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rName.IndexOf("Acoustic_Sphere", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.enabled = false;
                    continue;
                }

                // NEXT-05: Hide legacy static hazard-yellow blips & fake Cyclops_NoiseRadar_* threat markers inside the
                // Right Bridge Noise Sphere (strictly preserving Pedestal, Center_Sub / MiniCore, Wireframe_Rings, and runtime _threatBlipPool!).
                bool isRuntimeRadarOrHoloChild = (_noiseRadarRoot != null && r.transform.IsChildOf(_noiseRadarRoot)) ||
                                                 (_holoRoot != null && r.transform.IsChildOf(_holoRoot));
                bool isProtectedNoisePart = rName.IndexOf("Pedestal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            rName.IndexOf("Center_Sub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            rName.IndexOf("MiniSub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            rName.IndexOf("MiniAlfaCore", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            rName.IndexOf("MiniCore", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            rName.IndexOf("Wireframe_Rings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            rName.IndexOf("Beam_Lens", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isRuntimeRadarOrHoloChild && !isProtectedNoisePart)
                {
                    bool isLegacyNoiseBlipByName =
                        rName.IndexOf("NoiseRadar_Fauna", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rName.IndexOf("NoiseRadar_Leviathan", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rName.IndexOf("NoiseRadar_Slow_Indicator", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rName.IndexOf("NoiseRadar_Threat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rName.IndexOf("NoiseRadar_Blip", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rName.StartsWith("Cyclops_NoiseRadar_", StringComparison.OrdinalIgnoreCase);

                    bool isHazardBlipInNoiseSphere = false;
                    if (!isLegacyNoiseBlipByName)
                    {
                        Vector3 rcSub = transform.InverseTransformPoint(r.bounds.center);
                        if (rcSub.x > 1.85f && rcSub.x < 3.55f &&
                            rcSub.y > 1.05f && rcSub.y < 2.35f &&
                            rcSub.z > 19.00f && rcSub.z < 22.15f)
                        {
                            Material[] sMats = r.sharedMaterials;
                            if (sMats != null)
                            {
                                for (int mIdx = 0; mIdx < sMats.Length; mIdx++)
                                {
                                    if (sMats[mIdx] != null &&
                                        sMats[mIdx].name.IndexOf("Hazard_Yellow", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        isHazardBlipInNoiseSphere = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }

                    if (isLegacyNoiseBlipByName || isHazardBlipInNoiseSphere)
                    {
                        r.enabled = false;
                        continue;
                    }
                }

                bool isHoloSub = rName.IndexOf("HoloStatus_MiniSub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rName.IndexOf("Holo_MiniSub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 (r.sharedMaterial != null && r.sharedMaterial.name.IndexOf("Hologram_Sub_Core", StringComparison.OrdinalIgnoreCase) >= 0);

                if (!isHoloSub) continue;

                // USER-FIX-67 (#511): Guard against double-scaling if Blender already baked the 1.95x scale on HoloStatus_MiniSub!
                if (rName.IndexOf("HoloStatus_MiniSub", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Vector3 origCenterSub = transform.InverseTransformPoint(r.bounds.center);
                    bool alreadyScaledInBlender = r.bounds.size.magnitude > 1.35f;
                    if (!alreadyScaledInBlender)
                    {
                        Vector3 raisedCenterSub = origCenterSub + new Vector3(0f, 0.16f, 0f);
                        Transform scalePivot = transform.Find("Alfa_HoloStatus_2xScalePivot");
                        if (scalePivot == null)
                        {
                            var pivGo = new GameObject("Alfa_HoloStatus_2xScalePivot");
                            pivGo.transform.SetParent(transform, false);
                            pivGo.transform.localPosition = origCenterSub;
                            pivGo.transform.localRotation = Quaternion.identity;
                            scalePivot = pivGo.transform;
                        }
                        r.transform.SetParent(scalePivot, worldPositionStays: true);
                        scalePivot.localScale = Vector3.one * 1.95f;
                        scalePivot.localPosition = raisedCenterSub;
                        _holoRoot.localPosition = raisedCenterSub;
                    }
                    else
                    {
                        _holoRoot.localPosition = origCenterSub;
                    }
                    _holoRoot.localScale = Vector3.one * 1.95f;
                }

                Material existingMat = r.sharedMaterial;
                if (existingMat != null && existingMat.name.IndexOf("Hologram_Sub_Core", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Material inst = RegisterOwnedMaterial(new Material(existingMat) { name = existingMat.name + "_HoloInst" });
                    if (inst.HasProperty("_GlowStrength")) inst.SetFloat("_GlowStrength", 0.56f);
                    if (inst.HasProperty("_GlowStrengthNight")) inst.SetFloat("_GlowStrengthNight", 0.64f);
                    if (inst.HasProperty("_Fresnel")) inst.SetFloat("_Fresnel", 0.96f);
                    if (inst.HasProperty("_SpecInt")) inst.SetFloat("_SpecInt", 0.62f);
                    r.sharedMaterial = inst;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    _hologramMaterials.Add(inst);
                }
                else
                {
                    Material holoMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                        $"Alfa_HoloCore_{i}_Mat", crispCyanHolo, false, 0.56f));
                    if (holoMat.HasProperty("_SpecInt")) holoMat.SetFloat("_SpecInt", 0.62f);
                    if (holoMat.HasProperty("_Fresnel")) holoMat.SetFloat("_Fresnel", 0.96f);
                    r.sharedMaterial = holoMat;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    _hologramMaterials.Add(holoMat);
                }
            }

            // Shared razor-sharp hologram materials (2.2mm glowing lines + ultra-delicate hairline)
            _holoRingMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                "Alfa_Holo_ScanRing_Mat", new Color(0.12f, 0.96f, 1.0f, 0.88f), true, 0f));
            _holoHairlineMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                "Alfa_Holo_Hairline_Mat", new Color(0.08f, 0.86f, 1.0f, 0.48f), true, 0f));

            // [A4-03 / B4-01] Shared materials for pooled threat radar blips (ONLY 2 materials: Red & Amber) & damage markers!
            Shader unlitBlipShader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            _threatHostileRedMat = RegisterOwnedMaterial(new Material(unlitBlipShader)
            {
                name = "Alfa_ThreatBlip_HostileRed_SharedMat",
                color = new Color(1.0f, 0.14f, 0.22f, 1.0f)
            });
            _threatCautionAmberMat = RegisterOwnedMaterial(new Material(unlitBlipShader)
            {
                name = "Alfa_ThreatBlip_CautionAmber_SharedMat",
                color = new Color(1.0f, 0.72f, 0.10f, 1.0f)
            });
            _breachMarkerRedMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                "Alfa_HoloBreach_SharedMat", new Color(1.0f, 0.12f, 0.12f, 1.0f), true, 0f));
            _fireMarkerOrangeMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                "Alfa_HoloFire_SharedMat", new Color(1.0f, 0.55f, 0.05f, 1.0f), true, 0f));

            // 3. USER-FIX-24: Finer-Than-Vanilla 1:64 Status Hologram Framing (3 transverse wireframe bulkhead rings + gliding scan pulse!)
            CreateHoloScanRing("Holo_Status_EmitterHalo", _holoRoot, 0.26f, 0.0024f, Quaternion.identity, _holoHairlineMat, new Vector3(0f, -0.26f, 0f));
            CreateHoloScanRing("Holo_Status_Frame_Bow", _holoRoot, 0.095f, 0.0020f, Quaternion.Euler(90f, 0f, 0f), _holoHairlineMat, new Vector3(0f, 0f, +0.28f));
            CreateHoloScanRing("Holo_Status_Frame_Mid", _holoRoot, 0.110f, 0.0020f, Quaternion.Euler(90f, 0f, 0f), _holoHairlineMat, new Vector3(0f, 0f, 0.00f));
            CreateHoloScanRing("Holo_Status_Frame_Aft", _holoRoot, 0.090f, 0.0020f, Quaternion.Euler(90f, 0f, 0f), _holoHairlineMat, new Vector3(0f, 0f, -0.28f));
            _statusScanPulse = CreateHoloScanRing("Holo_Status_ScanPulse", _holoRoot, 0.122f, 0.0032f, Quaternion.Euler(90f, 0f, 0f), _holoRingMat, Vector3.zero);

            // 4. USER-FIX-26 + USER-FIX-67: Doubled (2.0x) Geodesic Acoustic Noise Sphere + Mini ALFA-705 Core on the RIGHT Bridge Table!
            GameObject noiseContainer = new GameObject("Holo_Acoustic_NoiseSphere");
            noiseContainer.transform.SetParent(_noiseRadarRoot, false);
            noiseContainer.transform.localPosition = Vector3.zero;
            noiseContainer.transform.localScale = Vector3.one * 0.96f;
            _noiseSphereVisual = noiseContainer.transform;

            // Ultra-delicate crystal-clear translucent Fresnel shell (alpha 0.055 -> NEVER an opaque teal ball!)
            GameObject shellGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            shellGo.name = "Holo_NoiseShell_Smooth";
            shellGo.transform.SetParent(_noiseSphereVisual, false);
            shellGo.transform.localPosition = Vector3.zero;
            shellGo.transform.localScale = Vector3.one;
            Collider col = shellGo.GetComponent<Collider>();
            if (col != null) Destroy(col);
            Renderer nr = shellGo.GetComponent<Renderer>();
            if (nr != null)
            {
                _noiseSphereMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                    "Alfa_Holo_NoiseSphere_Mat", new Color(0.05f, 0.90f, 1.0f, 0.055f), true, 0f));
                nr.sharedMaterial = _noiseSphereMat;
                nr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                nr.receiveShadows = false;
            }

            // 5 razor-sharp 64-segment geodesic latitude/longitude wireframe rings + counter-rotating sonar sweep ring!
            _ringEquator = CreateHoloScanRing("Holo_Ring_Equator", _noiseSphereVisual, 0.504f, 0.0030f, Quaternion.identity, _holoRingMat, Vector3.zero);
            _ringMeridianA = CreateHoloScanRing("Holo_Ring_MeridianA", _noiseSphereVisual, 0.504f, 0.0022f, Quaternion.Euler(90f, 0f, 0f), _holoHairlineMat, Vector3.zero);
            _ringMeridianB = CreateHoloScanRing("Holo_Ring_MeridianB", _noiseSphereVisual, 0.504f, 0.0022f, Quaternion.Euler(90f, 90f, 0f), _holoHairlineMat, Vector3.zero);
            float tropicR = 0.504f * Mathf.Cos(35f * Mathf.Deg2Rad);
            float tropicY = 0.504f * Mathf.Sin(35f * Mathf.Deg2Rad);
            _ringTropicN = CreateHoloScanRing("Holo_Ring_TropicN", _noiseSphereVisual, tropicR, 0.0020f, Quaternion.identity, _holoHairlineMat, new Vector3(0f, +tropicY, 0f));
            _ringTropicS = CreateHoloScanRing("Holo_Ring_TropicS", _noiseSphereVisual, tropicR, 0.0020f, Quaternion.identity, _holoHairlineMat, new Vector3(0f, -tropicY, 0f));
            _ringSweep = CreateHoloScanRing("Holo_Ring_Sweep", _noiseSphereVisual, 0.514f, 0.0036f, Quaternion.Euler(90f, 45f, 0f), _holoRingMat, Vector3.zero);

            // Miniature glowing ALFA-705 core suspended at the center of the Right Noise Sphere!
            BuildMiniSubNoiseCore(_noiseRadarRoot);

            // Pre-build 10 persistent Threat Radar Blip slots (Sphere + Halo + Stem + Hover Target) so runtime radar refreshes allocate 0 objects/materials!
            InitializeThreatBlipPool();
            SetupHologramCompartmentInteractables();

            // NEXT-04: Dynamically read the actual cyan holographic emitter ring stack ("圈圈", MAT_Emissive_Hologram_Blue)
            // on Cinema_C03_Bridge_Tactical_Desk so Tactical_Holo_MiniSub_Alfa705_Replica hovers coaxially right above the top ring
            // without hardcoding tabletop coordinates or clipping into any of the 3 curved tactical monitors!
            Vector3 c03RingTopSub = ResolveC03HologramRingTopSubLocal(out float clearMonitorSpanZ);
            StartCoroutine(Assets.AlfaWorkshop.Mount(transform, c03RingTopSub));
            for (int i = 0; i < allSubRenderers.Length; i++)
            {
                Renderer r = allSubRenderers[i];
                if (r == null || !r.enabled) continue;
                if ((_noiseRadarRoot != null && r.transform.IsChildOf(_noiseRadarRoot)) ||
                    (_holoRoot != null && r.transform.IsChildOf(_holoRoot)))
                {
                    continue;
                }
                bool isTacReplica = r.gameObject.name.IndexOf("Tactical_Holo_MiniSub", StringComparison.OrdinalIgnoreCase) >= 0;
                Vector3 cSub = transform.InverseTransformPoint(r.bounds.center);
                bool inOldDeskHoloZone = cSub.x > 1.75f && cSub.x < 3.45f && cSub.y > 0.85f && cSub.y < 1.55f && cSub.z > 18.80f && cSub.z < 20.40f;
                if (!isTacReplica && !inOldDeskHoloZone) continue;
                bool isHoloMat = r.sharedMaterial != null && r.sharedMaterial.name.IndexOf("Holo", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isSmallMesh = r.bounds.size.magnitude < 1.35f;
                if (isTacReplica || (isHoloMat && isSmallMesh))
                {
                    // Rotate 90 deg around Y if an older mesh was still wider in X than Z
                    Vector3 localSpan = transform.InverseTransformVector(r.bounds.size);
                    if (Mathf.Abs(localSpan.x) > Mathf.Abs(localSpan.z) * 1.35f)
                    {
                        r.transform.RotateAround(r.bounds.center, transform.up, 90f);
                    }

                    // Measure exact submarine-local bounds of the mini-sub mesh
                    Vector3 bMinSub, bMaxSub;
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                    {
                        Matrix4x4 toSub = transform.worldToLocalMatrix * r.transform.localToWorldMatrix;
                        Vector3[] mv = mf.sharedMesh.vertices;
                        if (mv != null && mv.Length > 0)
                        {
                            bMinSub = toSub.MultiplyPoint3x4(mv[0]);
                            bMaxSub = bMinSub;
                            for (int vi = 1; vi < mv.Length; vi++)
                            {
                                Vector3 sp = toSub.MultiplyPoint3x4(mv[vi]);
                                if (sp.x < bMinSub.x) bMinSub.x = sp.x;
                                if (sp.y < bMinSub.y) bMinSub.y = sp.y;
                                if (sp.z < bMinSub.z) bMinSub.z = sp.z;
                                if (sp.x > bMaxSub.x) bMaxSub.x = sp.x;
                                if (sp.y > bMaxSub.y) bMaxSub.y = sp.y;
                                if (sp.z > bMaxSub.z) bMaxSub.z = sp.z;
                            }
                        }
                        else
                        {
                            bMinSub = transform.InverseTransformPoint(r.bounds.min);
                            bMaxSub = transform.InverseTransformPoint(r.bounds.max);
                        }
                    }
                    else
                    {
                        bMinSub = transform.InverseTransformPoint(r.bounds.min);
                        bMaxSub = transform.InverseTransformPoint(r.bounds.max);
                    }

                    Vector3 origCenterSub = 0.5f * (bMinSub + bMaxSub);
                    float curLenZ = Mathf.Abs(bMaxSub.z - bMinSub.z);
                    float curHeightY = Mathf.Abs(bMaxSub.y - bMinSub.y);

                    // Proportionally fit within the clear central monitor span (~0.51m) so bow/stern tips never clip the side wing monitors
                    float fitScale = 1.0f;
                    if (curLenZ > clearMonitorSpanZ && curLenZ > 0.05f)
                    {
                        fitScale = Mathf.Clamp(clearMonitorSpanZ / curLenZ, 0.42f, 1.0f);
                    }

                    const float hoverGapAboveTopRing = 0.014f; // 14mm crisp悬浮间隙 directly above top cyan ring
                    float scaledHalfHeight = 0.5f * curHeightY * fitScale;
                    Vector3 targetSub = new Vector3(
                        c03RingTopSub.x,
                        c03RingTopSub.y + hoverGapAboveTopRing + scaledHalfHeight,
                        c03RingTopSub.z);

                    Transform c03Pivot = transform.Find("Alfa_C03_TacticalHolo_Pivot");
                    if (c03Pivot == null)
                    {
                        var pivGo = new GameObject("Alfa_C03_TacticalHolo_Pivot");
                        pivGo.transform.SetParent(transform, false);
                        pivGo.transform.localPosition = origCenterSub;
                        pivGo.transform.localRotation = Quaternion.identity;
                        pivGo.transform.localScale = Vector3.one;
                        c03Pivot = pivGo.transform;
                    }
                    if (r.transform.parent != c03Pivot)
                    {
                        c03Pivot.localScale = Vector3.one;
                        c03Pivot.localPosition = origCenterSub;
                        r.transform.SetParent(c03Pivot, worldPositionStays: true);
                    }
                    c03Pivot.localScale = Vector3.one * fitScale;
                    c03Pivot.localPosition = targetSub;

                    Debug.Log($"[AlfaDiagnostics] NEXT-04 aligned C-03 hologram '{r.gameObject.name}' coaxially above cyan rings at {targetSub:F3} (ringTop={c03RingTopSub:F3}, scale={fitScale:F2}).");
                }
            }

            if (_sub != null && _sub.DamageFireSystem != null)
            {
                _sub.DamageFireSystem.OnDamageStateChanged += RebuildDamageMarkers;
            }

            _initialized = true;
        }

        /// <summary>
        /// NEXT-04: Dynamically resolves the top-ring center (X, Y_top, Z) of the cyan holographic projector ring stack
        /// (`MAT_Emissive_Hologram_Blue`) on `Cinema_C03_Bridge_Tactical_Desk` in submarine-local space, plus the clear Z span
        /// between the Left and Right wing monitors so the hovering mini-sub never clips any screen bezel.
        /// </summary>
        private Vector3 ResolveC03HologramRingTopSubLocal(out float clearMonitorSpanZ)
        {
            // Verified baseline fallback from Cinema_C03_Bridge_Tactical_Desk submesh[9] MAT_Emissive_Hologram_Blue
            Vector3 fallbackRingTop = new Vector3(2.8251f, 1.2810f, 19.6500f);
            clearMonitorSpanZ = 0.515f;

            try
            {
                Transform c03Tf = FindDeepChild(transform, "Cinema_C03_Bridge_Tactical_Desk")
                               ?? FindDeepChild(transform, "Cinema_C03_Tactical_Desk");
                if (c03Tf == null) return fallbackRingTop;

                MeshFilter mf = c03Tf.GetComponent<MeshFilter>() ?? c03Tf.GetComponentInChildren<MeshFilter>(true);
                MeshRenderer mr = mf != null ? mf.GetComponent<MeshRenderer>() : null;
                if (mf == null || mr == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable)
                {
                    return fallbackRingTop;
                }

                Mesh m = mf.sharedMesh;
                Vector3[] verts = m.vertices;
                Material[] mats = mr.sharedMaterials;
                if (verts == null || verts.Length == 0 || mats == null || mats.Length == 0)
                {
                    return fallbackRingTop;
                }

                Matrix4x4 toSub = transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                int subCount = Mathf.Min(m.subMeshCount, mats.Length);

                float ringMaxY = float.MinValue;
                int holoSubIdx = -1;
                float leftWingMaxZ = float.MinValue;
                float rightWingMinZ = float.MaxValue;

                for (int s = 0; s < subCount; s++)
                {
                    Material sm = mats[s];
                    if (sm == null) continue;
                    string mn = sm.name;

                    if (mn.IndexOf("Hologram_Blue", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int[] tris = m.GetTriangles(s);
                        if (tris != null && tris.Length >= 3)
                        {
                            holoSubIdx = s;
                            for (int ti = 0; ti < tris.Length; ti++)
                            {
                                Vector3 sp = toSub.MultiplyPoint3x4(verts[tris[ti]]);
                                if (sp.y > ringMaxY) ringMaxY = sp.y;
                            }
                        }
                    }
                    else if (mn.IndexOf("Tactical_Left", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int[] tris = m.GetTriangles(s);
                        if (tris != null)
                        {
                            for (int ti = 0; ti < tris.Length; ti++)
                            {
                                Vector3 sp = toSub.MultiplyPoint3x4(verts[tris[ti]]);
                                if (sp.z > leftWingMaxZ) leftWingMaxZ = sp.z;
                            }
                        }
                    }
                    else if (mn.IndexOf("Tactical_Right", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int[] tris = m.GetTriangles(s);
                        if (tris != null)
                        {
                            for (int ti = 0; ti < tris.Length; ti++)
                            {
                                Vector3 sp = toSub.MultiplyPoint3x4(verts[tris[ti]]);
                                if (sp.z < rightWingMinZ) rightWingMinZ = sp.z;
                            }
                        }
                    }
                }

                if (rightWingMinZ > leftWingMaxZ + 0.25f && rightWingMinZ < 999f && leftWingMaxZ > -999f)
                {
                    clearMonitorSpanZ = Mathf.Clamp((rightWingMinZ - leftWingMaxZ) - 0.025f, 0.38f, 0.90f);
                }

                if (holoSubIdx >= 0 && ringMaxY > -999f)
                {
                    int[] tris = m.GetTriangles(holoSubIdx);
                    float minX = float.MaxValue, maxX = float.MinValue;
                    float minZ = float.MaxValue, maxZ = float.MinValue;
                    int topVertCount = 0;
                    for (int ti = 0; ti < tris.Length; ti++)
                    {
                        Vector3 sp = toSub.MultiplyPoint3x4(verts[tris[ti]]);
                        if (sp.y >= ringMaxY - 0.025f)
                        {
                            if (sp.x < minX) minX = sp.x;
                            if (sp.x > maxX) maxX = sp.x;
                            if (sp.z < minZ) minZ = sp.z;
                            if (sp.z > maxZ) maxZ = sp.z;
                            topVertCount++;
                        }
                    }
                    if (topVertCount > 0)
                    {
                        return new Vector3(0.5f * (minX + maxX), ringMaxY, 0.5f * (minZ + maxZ));
                    }
                }
            }
            catch { }

            return fallbackRingTop;
        }

        private Material RegisterOwnedMaterial(Material mat)
        {
            if (mat != null && !_ownedMaterials.Contains(mat))
            {
                _ownedMaterials.Add(mat);
            }
            return mat;
        }

        private void InitializeThreatBlipPool()
        {
            if (_threatBlipPoolCreated) return;
            Transform radarParent = _noiseRadarRoot != null ? _noiseRadarRoot : _holoRoot;
            if (radarParent == null) return;

            for (int i = 0; i < ThreatBlipPoolSize; i++)
            {
                GameObject blip = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                blip.name = $"ThreatBlip_{i}";
                blip.transform.SetParent(radarParent, false);
                blip.transform.localPosition = Vector3.zero;
                blip.transform.localScale = Vector3.one * 0.026f;
                SphereCollider blipCol = blip.GetComponent<SphereCollider>() ?? blip.AddComponent<SphereCollider>();
                blipCol.radius = 0.95f;
                NuclearPowerGridSystem.ConfigureInteractableCollider(blip, blipCol);
                var blipHover = blip.AddComponent<AlfaRadarBlipHandTarget>();
                blipHover.Owner = this;
                blipHover.BlipIndex = i;

                Renderer sphereRen = blip.GetComponent<Renderer>();
                if (sphereRen != null)
                {
                    sphereRen.sharedMaterial = _threatCautionAmberMat;
                    sphereRen.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    sphereRen.receiveShadows = false;
                }

                Transform haloTr = CreateHoloScanRing("BlipHalo", blip.transform, 1.55f, 0.0022f, Quaternion.identity, _threatCautionAmberMat, Vector3.zero);
                LineRenderer haloLr = haloTr != null ? haloTr.GetComponent<LineRenderer>() : null;

                GameObject stemGo = new GameObject("DropStem");
                stemGo.transform.SetParent(blip.transform, false);
                LineRenderer stem = stemGo.AddComponent<LineRenderer>();
                stem.useWorldSpace = false;
                stem.positionCount = 2;
                stem.startWidth = 0.0022f;
                stem.endWidth = 0.0014f;
                stem.sharedMaterial = _threatCautionAmberMat;
                stem.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                stem.receiveShadows = false;
                stem.SetPosition(0, Vector3.zero);
                stem.SetPosition(1, Vector3.zero);

                blip.SetActive(false);

                _threatBlipPool[i] = new PooledThreatBlip
                {
                    Root = blip,
                    SphereRenderer = sphereRen,
                    HaloLine = haloLr,
                    StemLine = stem
                };
            }

            _threatBlipPoolCreated = true;
        }

        private void BuildMiniSubNoiseCore(Transform parent)
        {
            GameObject core = new GameObject("Holo_NoiseRadar_MiniAlfaCore");
            core.transform.SetParent(parent, false);
            core.transform.localPosition = Vector3.zero;
            // USER-FIX-67: Double (1.95x) the center ALFA-705 core inside the doubled Noise Sphere!
            core.transform.localScale = Vector3.one * 1.95f;

            _miniCoreMat = RegisterOwnedMaterial(AlfaSubController.CreateSafeMeshMaterial(
                "Alfa_Holo_MiniCore_Mat", new Color(0.14f, 0.96f, 1.0f, 0.85f), true, 0f));

            GameObject hull = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            hull.name = "MiniCore_Hull";
            hull.transform.SetParent(core.transform, false);
            hull.transform.localPosition = Vector3.zero;
            hull.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            hull.transform.localScale = new Vector3(0.036f, 0.115f, 0.036f);
            Collider hc = hull.GetComponent<Collider>();
            if (hc != null) Destroy(hc);
            Renderer hr = hull.GetComponent<Renderer>();
            if (hr != null)
            {
                hr.sharedMaterial = _miniCoreMat;
                hr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            GameObject sail = GameObject.CreatePrimitive(PrimitiveType.Cube);
            sail.name = "MiniCore_Sail";
            sail.transform.SetParent(core.transform, false);
            sail.transform.localPosition = new Vector3(0f, 0.022f, 0.032f);
            sail.transform.localScale = new Vector3(0.014f, 0.024f, 0.048f);
            Collider sc = sail.GetComponent<Collider>();
            if (sc != null) Destroy(sc);
            Renderer sr = sail.GetComponent<Renderer>();
            if (sr != null)
            {
                sr.sharedMaterial = _miniCoreMat;
                sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            CreateHoloScanRing("MiniCore_PumpJetRing", core.transform, 0.024f, 0.0022f, Quaternion.Euler(90f, 0f, 0f), _holoRingMat, new Vector3(0f, 0f, -0.098f));
        }

        private Transform CreateHoloScanRing(string ringName, Transform parent, float radius, float width, Quaternion localRot, Material mat, Vector3 localOffset)
        {
            GameObject go = new GameObject(ringName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localOffset;
            go.transform.localRotation = localRot;

            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = true;
            const int segments = 64;
            lr.positionCount = segments;
            lr.startWidth = width;
            lr.endWidth = width;
            lr.sharedMaterial = mat != null ? mat : _holoRingMat;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;

            for (int i = 0; i < segments; i++)
            {
                float a = (i / (float)segments) * Mathf.PI * 2f;
                lr.SetPosition(i, new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius));
            }
            return go.transform;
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

        private void OnDestroy()
        {
            if (_sub != null && _sub.DamageFireSystem != null)
            {
                _sub.DamageFireSystem.OnDamageStateChanged -= RebuildDamageMarkers;
            }
            if (_breachHudCanvasGo != null)
            {
                Destroy(_breachHudCanvasGo);
                _breachHudCanvasGo = null;
            }

            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                if (_ownedMaterials[i] != null)
                {
                    Destroy(_ownedMaterials[i]);
                }
            }
            _ownedMaterials.Clear();
            _hologramMaterials.Clear();
            _lastHealthTint = null;
        }

        private void Update()
        {
            if (!_initialized) InitializeHologramAndRadar();

            float dt = Time.deltaTime;
            UpdateAcousticNoiseSphere(dt);
            UpdateHologramHealthTint();
            UpdateBreachRepairHudOverlay();

            _scanTimer += dt;
            if (_scanTimer >= RadarScanInterval)
            {
                _scanTimer = 0f;
                ScanThreatRadar();
            }
        }

        private void UpdateAcousticNoiseSphere(float dt)
        {
            float noiseRadiusMeters = _sub != null ? _sub.GetNoiseRadiusMeters() : 20f;
            CurrentNoiseSphereRadius = noiseRadiusMeters;

            if (_noiseSphereVisual != null)
            {
                // USER-FIX-67: Doubled (2.0x) geodesic noise sphere cleanly hovering above the C-04 emitter bowl (0.56m..1.12m, 0 wall clip!)
                float targetDiam = Mathf.Clamp(noiseRadiusMeters * HologramScale * 1.80f, 0.56f, 1.12f);
                Vector3 targetScale = Vector3.one * targetDiam;
                _noiseSphereVisual.localScale = Vector3.Lerp(_noiseSphereVisual.localScale, targetScale, Mathf.Clamp01(dt * 6f));

                if (_noiseSphereMat != null)
                {
                    bool silent = _sub != null && _sub.SilentRunning;
                    Color sphereCol = silent
                        ? new Color(1.0f, 0.14f, 0.14f, 0.065f)
                        : HasHostileLeviathanInRange
                            ? new Color(1.0f, 0.62f, 0.08f, 0.075f)
                            : new Color(0.05f, 0.90f, 1.0f, 0.055f);
                    _noiseSphereMat.color = sphereCol;

                    Color ringCol = silent
                        ? new Color(1.0f, 0.18f, 0.18f, 0.88f)
                        : HasHostileLeviathanInRange
                            ? new Color(1.0f, 0.72f, 0.12f, 0.88f)
                            : new Color(0.12f, 0.96f, 1.0f, 0.88f);
                    if (_holoRingMat != null) _holoRingMat.color = ringCol;
                    if (_holoHairlineMat != null) _holoHairlineMat.color = new Color(ringCol.r, ringCol.g, ringCol.b, 0.46f);
                }

                // Smooth sci-fi counter-rotation of the geodesic radar rings + bow-to-stern scan pulse on Left Status Hologram
                if (_ringEquator != null) _ringEquator.Rotate(Vector3.up, 16f * dt, Space.Self);
                if (_ringMeridianA != null) _ringMeridianA.Rotate(Vector3.forward, 8f * dt, Space.Self);
                if (_ringSweep != null) _ringSweep.Rotate(Vector3.up, -48f * dt, Space.Self);
            }

            if (_statusScanPulse != null)
            {
                float scanZ = Mathf.Sin(Time.time * 1.15f) * 0.42f;
                _statusScanPulse.localPosition = new Vector3(0f, 0f, scanZ);
            }
        }

        private Color? _lastHealthTint;

        private void UpdateHologramHealthTint()
        {
            if (_hologramMaterials.Count == 0) return;

            float hpPct = (_sub != null && _sub.DamageFireSystem != null) ? _sub.DamageFireSystem.HealthPercent : 1f;
            bool silent = _sub != null && _sub.SilentRunning;

            Color holoCol = (silent || hpPct < 0.30f)
                ? new Color(1.0f, 0.14f, 0.14f, 0.52f)
                : hpPct < 0.65f
                    ? new Color(1.0f, 0.70f, 0.10f, 0.52f)
                    : new Color(0.05f, 0.78f, 0.98f, 0.50f);

            if (_lastHealthTint.HasValue && _lastHealthTint.Value == holoCol) return;
            _lastHealthTint = holoCol;

            for (int i = 0; i < _hologramMaterials.Count; i++)
            {
                Material m = _hologramMaterials[i];
                if (m == null) continue;
                if (m.HasProperty("_GlowColor")) m.SetColor("_GlowColor", holoCol);
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", holoCol * 0.60f);
                if (m.HasProperty("_GlowStrength")) m.SetFloat("_GlowStrength", 0.56f);
                if (m.HasProperty("_GlowStrengthNight")) m.SetFloat("_GlowStrengthNight", 0.64f);
                if (m.HasProperty("_Fresnel")) m.SetFloat("_Fresnel", 0.96f);
                if (m.HasProperty("_Color")) m.SetColor("_Color", holoCol);
            }
        }

        /// <summary>
        /// Rebuilds 3D glowing breach (red) & fire (orange) markers on the 1:64 ship hologram.
        /// [A4-03] Pooled GameObjects + ONLY 2 shared materials (0 runtime Material leaks, 0 Destroy churn).
        /// </summary>
        public void RebuildDamageMarkers()
        {
            if (_holoRoot == null || _sub == null || _sub.DamageFireSystem == null)
            {
                for (int i = 0; i < _damageMarkerPool.Count; i++)
                {
                    if (_damageMarkerPool[i] != null) _damageMarkerPool[i].SetActive(false);
                }
                ActiveDamageMarkerCount = 0;
                return;
            }

            int usedCount = 0;

            // Active hull breach markers (red)
            var breaches = _sub.DamageFireSystem.BreachPoints;
            for (int i = 0; i < breaches.Count && usedCount < MaxDamageMarkerPoolSize; i++)
            {
                var bp = breaches[i];
                if (bp == null || !bp.IsBreached) continue;
                Vector3 localInSub = transform.InverseTransformPoint(bp.transform.position);
                ActivatePooledHoloMarker(usedCount++, $"HoloBreach_{i}", localInSub * HologramScale, _breachMarkerRedMat, 0.055f);
            }

            // Active interior fire markers (bright orange-yellow)
            var fires = _sub.DamageFireSystem.FireNodes;
            for (int i = 0; i < fires.Count && usedCount < MaxDamageMarkerPoolSize; i++)
            {
                var fn = fires[i];
                if (fn == null || !fn.IsBurning) continue;
                Vector3 localInSub = transform.InverseTransformPoint(fn.transform.position);
                ActivatePooledHoloMarker(usedCount++, $"HoloFire_{i}", localInSub * HologramScale, _fireMarkerOrangeMat, 0.065f);
            }

            for (int i = usedCount; i < _damageMarkerPool.Count; i++)
            {
                if (_damageMarkerPool[i] != null) _damageMarkerPool[i].SetActive(false);
            }

            ActiveDamageMarkerCount = usedCount;
        }

        private void ActivatePooledHoloMarker(int poolIndex, string markerName, Vector3 holoLocalPos, Material sharedMat, float scale)
        {
            while (_damageMarkerPool.Count <= poolIndex)
            {
                GameObject m = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                m.name = $"HoloDamageMarker_{_damageMarkerPool.Count}";
                m.transform.SetParent(_holoRoot, false);
                Collider c = m.GetComponent<Collider>();
                if (c != null) Destroy(c);
                Renderer r = m.GetComponent<Renderer>();
                if (r != null)
                {
                    r.sharedMaterial = sharedMat;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                }
                m.SetActive(false);
                _damageMarkerPool.Add(m);
                _damageMarkerRenderers.Add(r);
            }

            GameObject markerGo = _damageMarkerPool[poolIndex];
            if (markerGo == null) return;

            markerGo.name = markerName;
            markerGo.transform.localPosition = holoLocalPos;
            markerGo.transform.localScale = Vector3.one * scale;
            Renderer mr = _damageMarkerRenderers[poolIndex];
            if (mr != null && sharedMat != null)
            {
                mr.sharedMaterial = sharedMat;
            }
            if (!markerGo.activeSelf) markerGo.SetActive(true);
        }

        private static int CompareThreatContacts(ThreatRadarContact a, ThreatRadarContact b)
        {
            int sevCmp = ((int)b.Severity).CompareTo((int)a.Severity);
            if (sevCmp != 0) return sevCmp;
            return a.DistanceMeters.CompareTo(b.DistanceMeters);
        }

        /// <summary>
        /// Scans 150m radius for aggressive predators & Leviathans using Physics.OverlapSphereNonAlloc
        /// (0 FindObjectsOfType, 0 GC array allocations), updating 3D pooled hologram radar blips
        /// and raising AI Creature Attack voice warnings when a hostile closes within noise radius.
        /// </summary>
        public void ScanThreatRadar()
        {
            _threatContacts.Clear();
            _visitedAggressors.Clear();
            HasHostileLeviathanInRange = false;

            float noiseRadius = _sub != null ? _sub.GetNoiseRadiusMeters() : 35f;
            bool silentRunning = _sub != null && _sub.SilentRunning;
            float subSpeed = (_sub != null && _sub.SubRigidbody != null) ? _sub.SubRigidbody.velocity.magnitude : 0f;
            bool hostileInsideNoise = false;

            // [B2-03] Broadcast genuine Subnautica NoiseManager ping when running loud propulsion so nearby predators react authentically
            if (!silentRunning && _sub != null && _sub.EngineRunning && subSpeed > 1.2f)
            {
                try
                {
                    FMODUWE.PlayOneShotImpl("event:/sub/cyclops/sonar", transform.position, 0.0f);
                }
                catch { }
            }

            float effectiveRadarRadius = Mathf.Min(RadarScanRadius, MaxSonarRadarRangeMeters);
            Vector3 subPos = transform.position;
            int hitCount = Physics.OverlapSphereNonAlloc(
                subPos, effectiveRadarRadius, _radarOverlapBuffer, ~0, QueryTriggerInteraction.Collide);

            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _radarOverlapBuffer[i];
                if (col == null) continue;

                AggressiveWhenSeeTarget agg = col.GetComponentInParent<AggressiveWhenSeeTarget>();
                if (agg == null || !agg.gameObject.activeInHierarchy) continue;
                if (!_visitedAggressors.Add(agg)) continue;

                Vector3 aggPos = agg.transform.position;
                float dist = Vector3.Distance(subPos, aggPos);
                if (dist > effectiveRadarRadius) continue;

                // [B2-03] Silent Running stealth de-aggro for distant predators (> 28m) when creeping slowly or stopped
                if (silentRunning && subSpeed < 4.5f && dist > 28f && agg.creature != null && agg.creature.Aggression != null)
                {
                    agg.creature.Aggression.Value = Mathf.Max(0f, agg.creature.Aggression.Value - 0.14f);
                }
                else if (!silentRunning && dist <= noiseRadius && subSpeed > 3.5f && agg.creature != null && agg.creature.Aggression != null)
                {
                    agg.creature.Aggression.Value = Mathf.Min(1f, agg.creature.Aggression.Value + 0.08f);
                }

                string cname = agg.gameObject.name;
                bool isLeviathan = cname.IndexOf("Leviathan", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   cname.IndexOf("Reaper", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   cname.IndexOf("Ghost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   cname.IndexOf("SeaDragon", StringComparison.OrdinalIgnoreCase) >= 0;

                ThreatSeverity sev = (isLeviathan || dist <= noiseRadius)
                    ? ThreatSeverity.HostileLeviathan
                    : ThreatSeverity.Caution;

                if (sev == ThreatSeverity.HostileLeviathan)
                {
                    HasHostileLeviathanInRange = true;
                    if (dist <= noiseRadius) hostileInsideNoise = true;
                }

                _threatContacts.Add(new ThreatRadarContact
                {
                    CreatureName = cname,
                    WorldPosition = aggPos,
                    LocalRelativePosition = transform.InverseTransformPoint(aggPos),
                    DistanceMeters = dist,
                    Severity = sev
                });
            }

            if (_threatContacts.Count > 1)
            {
                _threatContacts.Sort(ThreatContactSorter);
            }

            UpdateThreatRadarBlips();

            if (hostileInsideNoise && _sub != null)
            {
                _sub.PlayVoiceAlert(AlfaVoiceAlert.CreatureAttack);
            }
        }

        /// <summary>
        /// [A4-03 / B4-01] Updates 10 persistent pooled threat blips:
        /// 0 new Material, 0 Destroy, 0 CreatePrimitive!
        /// </summary>
        private void UpdateThreatRadarBlips()
        {
            if (!_threatBlipPoolCreated)
            {
                InitializeThreatBlipPool();
                if (!_threatBlipPoolCreated) return;
            }

            int maxBlips = Mathf.Min(_threatContacts.Count, ThreatBlipPoolSize);
            for (int i = 0; i < ThreatBlipPoolSize; i++)
            {
                PooledThreatBlip slot = _threatBlipPool[i];
                if (slot.Root == null) continue;

                if (i >= maxBlips)
                {
                    if (slot.Root.activeSelf) slot.Root.SetActive(false);
                    continue;
                }

                var tc = _threatContacts[i];
                Vector3 scaled = Vector3.ClampMagnitude(tc.LocalRelativePosition * HologramScale * 0.42f, 0.34f);
                scaled.y = Mathf.Clamp(scaled.y, -0.18f, 0.22f);

                bool isHostile = tc.Severity == ThreatSeverity.HostileLeviathan;
                float blipScale = isHostile ? 0.036f : 0.026f;
                Material targetMat = isHostile ? _threatHostileRedMat : _threatCautionAmberMat;

                slot.Root.transform.localPosition = scaled;
                slot.Root.transform.localScale = Vector3.one * blipScale;

                if (slot.SphereRenderer != null && targetMat != null)
                {
                    slot.SphereRenderer.sharedMaterial = targetMat;
                }
                if (slot.HaloLine != null && targetMat != null)
                {
                    slot.HaloLine.sharedMaterial = targetMat;
                }
                if (slot.StemLine != null)
                {
                    if (targetMat != null) slot.StemLine.sharedMaterial = targetMat;
                    float invScale = blipScale > 0.001f ? (1f / blipScale) : 1f;
                    slot.StemLine.SetPosition(0, Vector3.zero);
                    slot.StemLine.SetPosition(1, new Vector3(0f, -scaled.y * invScale, 0f));
                }

                if (!slot.Root.activeSelf) slot.Root.SetActive(true);
            }
        }

        public void RefreshDiagnosticsNow()
        {
            InitializeHologramAndRadar();
            RebuildDamageMarkers();
            ScanThreatRadar();
            UpdateAcousticNoiseSphere(1f);
            UpdateHologramHealthTint();
        }

        public List<ThreatRadarContact> GetThreatContacts()
        {
            return new List<ThreatRadarContact>(_threatContacts);
        }

        // ==================== [B3-04] 6-COMPARTMENT INTERACTIVE HOLOGRAM & BREACH REPAIR HUD ====================

        private struct HoloZoneSpec
        {
            public string enTitle;
            public string ruTitle;
            public string zhTitle;
            public Vector3 holoLocalCenter;
            public Vector3 holoLocalSize;
            public int[] doorIndices;
            public int fireNodeStart;
            public int fireNodeEnd;
        }

        private static readonly HoloZoneSpec[] HoloZoneSpecs =
        {
            new HoloZoneSpec { ruTitle = "Отсек 1: Мостик и носовой отсек", enTitle = "Sec 1: AR Bridge & Bow",     zhTitle = "1号舱：全景舰桥与艏部",   holoLocalCenter = new Vector3(0f,  0.00f,  0.34f), holoLocalSize = new Vector3(0.13f, 0.12f, 0.14f), doorIndices = new[] { 0, 1 },       fireNodeStart = 0, fireNodeEnd = 0 },
            new HoloZoneSpec { ruTitle = "Отсек 2: Сканерная и торпедный отсек", enTitle = "Sec 2: Scanner & Torpedoes", zhTitle = "2号舱：扫描室与鱼雷舱",   holoLocalCenter = new Vector3(0f,  0.00f,  0.20f), holoLocalSize = new Vector3(0.13f, 0.12f, 0.13f), doorIndices = new[] { 0, 1 },       fireNodeStart = 0, fireNodeEnd = 0 },
            new HoloZoneSpec { ruTitle = "Отсек 3: Верхняя жилая палуба", enTitle = "Sec 3: 20m Upper Crew Hall", zhTitle = "3号舱：20m 上层生活大厅", holoLocalCenter = new Vector3(0f,  0.03f,  0.00f), holoLocalSize = new Vector3(0.13f, 0.06f, 0.24f), doorIndices = new[] { 2 },          fireNodeStart = 1, fireNodeEnd = 2 },
            new HoloZoneSpec { ruTitle = "Отсек 4: Склад KUKA", enTitle = "Sec 4: 20m KUKA Warehouse",  zhTitle = "4号舱：20m 智能物流仓",   holoLocalCenter = new Vector3(0f, -0.03f,  0.00f), holoLocalSize = new Vector3(0.13f, 0.06f, 0.24f), doorIndices = new[] { 3 },          fireNodeStart = 1, fireNodeEnd = 2 },
            new HoloZoneSpec { ruTitle = "Отсек 5: Реакторный отсек", enTitle = "Sec 5: Nuclear Reactor",     zhTitle = "5号舱：液态金属核反应堆", holoLocalCenter = new Vector3(0f,  0.00f, -0.24f), holoLocalSize = new Vector3(0.13f, 0.12f, 0.14f), doorIndices = new[] { 4, 5, 6, 7 }, fireNodeStart = 3, fireNodeEnd = 4 },
            new HoloZoneSpec { ruTitle = "Отсек 6: Сферический док «КРАБа»", enTitle = "Sec 6: Prawn Spherical Bay", zhTitle = "6号舱：海虾球形机库",     holoLocalCenter = new Vector3(0f,  0.00f, -0.37f), holoLocalSize = new Vector3(0.12f, 0.11f, 0.12f), doorIndices = Array.Empty<int>(),   fireNodeStart = 5, fireNodeEnd = 5 }
        };

        private void SetupHologramCompartmentInteractables()
        {
            if (_holoRoot == null) return;
            for (int i = 0; i < HoloZoneSpecs.Length; i++)
            {
                string goName = $"Interact_HoloZone_{i + 1}";
                if (_holoRoot.Find(goName) != null) continue;
                var spec = HoloZoneSpecs[i];
                var go = new GameObject(goName);
                go.transform.SetParent(_holoRoot, false);
                go.transform.localPosition = spec.holoLocalCenter;
                var box = go.AddComponent<BoxCollider>();
                box.size = spec.holoLocalSize;
                NuclearPowerGridSystem.ConfigureInteractableCollider(go, box);

                var ht = go.AddComponent<AlfaHoloZoneHandTarget>();
                ht.Owner = this;
                ht.ZoneIndex = i;
            }
        }

        internal string GetHoloZoneHoverText(int zoneIdx)
        {
            if (zoneIdx < 0 || zoneIdx >= HoloZoneSpecs.Length) return AlfaLoc.Pick("Ship Diagnostics", "全舰损管诊断", "Диагностика корабля");
            var spec = HoloZoneSpecs[zoneIdx];
            string title = AlfaLoc.Pick(spec.enTitle, spec.zhTitle, spec.ruTitle);

            int zoneFires = 0;
            int totalBreaches = 0;
            if (_sub != null && _sub.DamageFireSystem != null)
            {
                totalBreaches = _sub.DamageFireSystem.ActiveBreachCount;
                var fns = _sub.DamageFireSystem.FireNodes;
                for (int f = spec.fireNodeStart; f <= spec.fireNodeEnd && f < fns.Count; f++)
                {
                    if (fns[f] != null && fns[f].IsBurning) zoneFires++;
                }
            }

            var ladders = GetComponent<LadderAirlockSystem>();
            bool anyOpen = false;
            if (ladders != null && spec.doorIndices.Length > 0)
            {
                for (int d = 0; d < spec.doorIndices.Length; d++)
                {
                    if (ladders.IsBulkheadDoorOpen(spec.doorIndices[d])) anyOpen = true;
                }
            }

            string status = zoneFires > 0
                ? AlfaLoc.Pick($"FIRE ({zoneFires})!", $"火情告警({zoneFires})!", $"ПОЖАР! Очагов: {zoneFires}")
                : (anyOpen ? AlfaLoc.Pick("Doors Open", "水密门开启", "Двери открыты") : AlfaLoc.Pick("Bulkhead Sealed", "水密隔离闭锁", "Отсек герметичен"));
            string breachHint = totalBreaches > 0
                ? AlfaLoc.Pick($" | [F] Mark {totalBreaches} Breaches", $" | 按[F]标出 {totalBreaches} 处裂口", $" | [F] Отметить пробоины: {totalBreaches}")
                : AlfaLoc.Pick(" | [F] Breach HUD", " | 按[F]裂口导航", " | [F] Метки пробоин");
            string suppression = zoneFires > 0 && GetComponent<UpgradeConsoleSystem>()?.HasFireSuppression == true
                ? AlfaLoc.Pick(" | [Shift+click] Suppress fire", " | [Shift+点击] 分舱灭火", " | [Shift+ЛКМ] Потушить отсек") : "";
            return $"{title} ({status}{breachHint}){suppression}";
        }

        internal void SuppressHoloZoneFire(int zoneIdx)
        {
            if (zoneIdx < 0 || zoneIdx >= HoloZoneSpecs.Length) return;
            var spec = HoloZoneSpecs[zoneIdx];
            GetComponent<UpgradeConsoleSystem>()?.SuppressCompartment(spec.fireNodeStart, spec.fireNodeEnd);
        }

        internal void ToggleHoloZoneBulkheads(int zoneIdx)
        {
            if (zoneIdx < 0 || zoneIdx >= HoloZoneSpecs.Length) return;
            var spec = HoloZoneSpecs[zoneIdx];
            string title = AlfaLoc.Pick(spec.enTitle, spec.zhTitle, spec.ruTitle);

            if (spec.doorIndices.Length == 0)
            {
                var prawnBay = GetComponent<PrawnSphericalBayController>();
                if (prawnBay != null)
                {
                    bool openNow = prawnBay.ReactorAirlockFwdGateOpen01 > 0.5f;
                    prawnBay.SetAirlockVestibuleDoors(openNow ? 0f : 1f, openNow ? 0f : 1f);
                    AlfaSoundscapeHarvester.PlayBulkheadDoorSound(transform.position);
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        $"[ALFA-705] {title}: C-09 Airlock {(openNow ? "ISOLATED" : "OPENED")}.",
                        $"[阿尔法-705] {title}：C-09 过渡气闸已{(openNow ? "远程闭锁隔离" : "远程开启")}。", $"[АЛЬФА-705] {title}: шлюз C-09 {(openNow ? "изолирован" : "открыт")}."));
                }
                return;
            }

            var ladders = GetComponent<LadderAirlockSystem>();
            if (ladders == null) return;

            bool anyOpen = false;
            for (int i = 0; i < spec.doorIndices.Length; i++)
            {
                if (ladders.IsBulkheadDoorOpen(spec.doorIndices[i])) anyOpen = true;
            }
            bool targetOpen = !anyOpen;
            for (int i = 0; i < spec.doorIndices.Length; i++)
            {
                ladders.SetBulkheadDoorOpen(spec.doorIndices[i], targetOpen, immediate: false);
            }
            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                $"[ALFA-705] {title}: Watertight doors {(targetOpen ? "OPENED" : "SEALED FOR ISOLATION")}.",
                $"[阿尔法-705] {title}：水密隔舱门已{(targetOpen ? "远程开启" : "远程闭锁隔离")}。", $"[АЛЬФА-705] {title}: гермодвери {(targetOpen ? "открыты" : "задраены")}."));
        }

        public void ToggleBreachRepairHudPinned()
        {
            IsBreachRepairHudPinned = !IsBreachRepairHudPinned;
            AlfaSoundscapeHarvester.PlaySonarPingUi(transform.position);
            ErrorMessage.AddMessage(IsBreachRepairHudPinned
                ? AlfaLoc.Pick("[ALFA-705] Exterior hull breach HUD markers ENABLED.", "[阿尔法-705] 船体外部裂口维修 HUD 导航已开启。", "Метки наружных пробоин включены.")
                : AlfaLoc.Pick("[ALFA-705] Exterior hull breach HUD markers HIDDEN.", "[阿尔法-705] 船体外部裂口维修 HUD 导航已关闭。", "Метки наружных пробоин скрыты."));
        }

        internal string GetRadarBlipHoverText(int blipIdx)
        {
            if (blipIdx < 0 || blipIdx >= _threatContacts.Count) return string.Empty;
            var tc = _threatContacts[blipIdx];
            string cleanName = tc.CreatureName.Replace("(Clone)", "").Trim();
            string sevTag = tc.Severity == ThreatSeverity.HostileLeviathan
                ? AlfaLoc.Pick("LEVIATHAN THREAT", "高危利维坦", "ОПАСНОСТЬ: ЛЕВИАФАН")
                : AlfaLoc.Pick("ACOUSTIC CONTACT", "声学接触", "АКУСТИЧЕСКИЙ КОНТАКТ");
            return $"{sevTag}: {cleanName} • {tc.DistanceMeters:0}m";
        }

        private void EnsureBreachHudCanvas()
        {
            if (_breachHudCanvasGo != null) return;
            _breachHudCanvasGo = new GameObject("Alfa_BreachRepair_uGUI");
            _breachHudCanvasGo.transform.SetParent(transform, false);

            var canvas = _breachHudCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 7;

            var scaler = _breachHudCanvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _breachHudRootRt = _breachHudCanvasGo.GetComponent<RectTransform>();
            Sprite ringSprite = AlfaVanillaUiTheme.GetPingRingSprite();

            for (int i = 0; i < MaxBreachHudWidgets; i++)
            {
                var wGo = new GameObject($"BreachWaypoint_{i}");
                wGo.transform.SetParent(_breachHudRootRt, false);
                var wrt = wGo.AddComponent<RectTransform>();
                wrt.anchorMin = wrt.anchorMax = wrt.pivot = new Vector2(0.5f, 0.5f);
                wrt.sizeDelta = new Vector2(180f, 60f);

                var ringGo = new GameObject("Ring");
                ringGo.transform.SetParent(wrt, false);
                var rrt = ringGo.AddComponent<RectTransform>();
                rrt.anchorMin = rrt.anchorMax = rrt.pivot = new Vector2(0.5f, 0.5f);
                rrt.anchoredPosition = new Vector2(0f, 9f);
                rrt.sizeDelta = new Vector2(32f, 32f);
                var ringImg = ringGo.AddComponent<Image>();
                ringImg.sprite = ringSprite;
                ringImg.color = AlfaVanillaUiTheme.AccentAmber;
                ringImg.preserveAspect = true;
                ringImg.raycastTarget = false;

                var lbl = AlfaVanillaUiTheme.CreateTmpText(
                    wrt, "Label", "", 13.5f, AlfaVanillaUiTheme.AccentAmber,
                    TextAlignmentOptions.Center, FontStyles.Bold, raycastTarget: false);
                lbl.rectTransform.anchorMin = new Vector2(0f, 0f);
                lbl.rectTransform.anchorMax = new Vector2(1f, 0f);
                lbl.rectTransform.pivot = new Vector2(0.5f, 0f);
                lbl.rectTransform.anchoredPosition = new Vector2(0f, -4f);
                lbl.rectTransform.sizeDelta = new Vector2(0f, 20f);

                wGo.SetActive(false);
                _breachHudPool[i] = new BreachRepairHudWidget
                {
                    Root = wGo,
                    Rt = wrt,
                    RingImg = ringImg,
                    LabelText = lbl
                };
            }
            _breachHudCanvasGo.SetActive(false);
        }

        private void UpdateBreachRepairHudOverlay()
        {
            int activeBreaches = (_sub != null && _sub.DamageFireSystem != null) ? _sub.DamageFireSystem.ActiveBreachCount : 0;
            if (activeBreaches <= 0 || AlfaSubController.SuppressHudForScreenshots || Player.main == null)
            {
                if (_breachHudCanvasGo != null && _breachHudCanvasGo.activeSelf)
                    _breachHudCanvasGo.SetActive(false);
                return;
            }

            bool holdingWelderOutside = false;
            try
            {
                bool outsideNearSub = (_sub.InteriorController == null || !_sub.InteriorController.IsPlayerInside) &&
                                      (Player.main.transform.position - transform.position).sqrMagnitude <= 85f * 85f;
                if (outsideNearSub && Inventory.main != null && Inventory.main.GetHeldTool() is Welder)
                {
                    holdingWelderOutside = true;
                }
            }
            catch { }

            if (!IsBreachRepairHudPinned && !holdingWelderOutside)
            {
                if (_breachHudCanvasGo != null && _breachHudCanvasGo.activeSelf)
                    _breachHudCanvasGo.SetActive(false);
                return;
            }

            EnsureBreachHudCanvas();
            Camera cam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (cam == null || _breachHudRootRt == null) return;

            if (!_breachHudCanvasGo.activeSelf) _breachHudCanvasGo.SetActive(true);

            int shown = 0;
            var breaches = _sub.DamageFireSystem.BreachPoints;
            for (int i = 0; i < breaches.Count && shown < MaxBreachHudWidgets; i++)
            {
                var bp = breaches[i];
                if (bp == null || !bp.IsBreached) continue;

                Vector3 screen = cam.WorldToScreenPoint(bp.transform.position);
                if (screen.z <= 0.5f) continue;
                screen.x = Mathf.Clamp(screen.x, 42f, Screen.width - 42f);
                screen.y = Mathf.Clamp(screen.y, 42f, Screen.height - 42f);

                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        _breachHudRootRt, new Vector2(screen.x, screen.y), null, out Vector2 localPt))
                {
                    var w = _breachHudPool[shown++];
                    if (!w.Root.activeSelf) w.Root.SetActive(true);
                    w.Rt.anchoredPosition = localPt;
                    float dist = Vector3.Distance(Player.main.transform.position, bp.transform.position);
                    w.LabelText.text = AlfaLoc.Pick($"HULL BREACH • {dist:0}m", $"船体裂口 • {dist:0}m", $"ПРОБОИНА • {dist:0} м");
                }
            }

            for (int i = shown; i < MaxBreachHudWidgets; i++)
            {
                if (_breachHudPool[i]?.Root != null && _breachHudPool[i].Root.activeSelf)
                    _breachHudPool[i].Root.SetActive(false);
            }
        }
    }

    public sealed class AlfaHoloZoneHandTarget : HandTarget, IHandTarget
    {
        public ShipDiagnosticsController Owner;
        public int ZoneIndex;

        public override void Awake()
        {
            base.Awake();
            isValidHandTarget = true;
        }

        public void OnHandHover(GUIHand hand)
        {
            if (Owner == null || HandReticle.main == null) return;
            if (Input.GetKeyDown(KeyCode.F) && !AlfaSubController.IsAnyTextInputFocused())
            {
                Owner.ToggleBreachRepairHudPinned();
            }
            HandReticle.main.SetText(HandReticle.TextType.Hand, Owner.GetHoloZoneHoverText(ZoneIndex), false, GameInput.Button.LeftHand);
            HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false, GameInput.Button.None);
            HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
        }

        public void OnHandClick(GUIHand hand)
        {
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                Owner?.SuppressHoloZoneFire(ZoneIndex);
            else Owner?.ToggleHoloZoneBulkheads(ZoneIndex);
        }
    }

    public sealed class AlfaRadarBlipHandTarget : HandTarget, IHandTarget
    {
        public ShipDiagnosticsController Owner;
        public int BlipIndex;

        public override void Awake()
        {
            base.Awake();
            isValidHandTarget = true;
        }

        public void OnHandHover(GUIHand hand)
        {
            if (Owner == null || HandReticle.main == null) return;
            string txt = Owner.GetRadarBlipHoverText(BlipIndex);
            if (string.IsNullOrEmpty(txt)) return;
            HandReticle.main.SetText(HandReticle.TextType.Hand, txt, false, GameInput.Button.None);
            HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false, GameInput.Button.None);
            HandReticle.main.SetIcon(HandReticle.IconType.Info, 1f);
        }

        public void OnHandClick(GUIHand hand) { }
    }
}
