using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// USER-FIX-103: Drives the 60-second progressive bow-to-stern (Z = +30.5m -> -30.5m) Alterra holographic
    /// fabrication animation when Project 705 Alfa-Class is built via the Mobile Vehicle Bay (ConstructorInput).
    /// Direct spawns (spawnalfa, LIVE_SPAWN_TRIGGER, alfatest) never activate this director.
    /// </summary>
    public class AlfaSubConstructionDirector : MonoBehaviour
    {
        private struct TrackedRendererState
        {
            public bool InitialEnabled;
            public float ZCenter;
        }

        private static readonly List<AlfaSubConstructionDirector> ActiveDirectors = new List<AlfaSubConstructionDirector>();
        private static Constructor _pendingConstructor;
        private static float _pendingDuration = AlfaSubCraftable.ConstructorBuildDurationSeconds;
        private static float _pendingExpiresRealtime = -1f;

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
        private static readonly int GlowStrengthId = Shader.PropertyToID("_GlowStrength");
        private static readonly int GlowStrengthNightId = Shader.PropertyToID("_GlowStrengthNight");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private const int RingSegments = 48;
        private const float HullRingRadius = 4.35f;
        private const float FabricationBandLength = 5.0f;
        private const float BowStartZ = 30.5f;
        private const float SternEndZ = -30.5f;

        private AlfaSubController _sub;
        private Constructor _constructor;
        private float _duration = 60.0f;
        private float _elapsed;
        private bool _active;
        private bool _finished;
        private float _nextRendererScanTime;

        private readonly Dictionary<Renderer, TrackedRendererState> _trackedRenderers = new Dictionary<Renderer, TrackedRendererState>(512);
        private readonly List<Renderer> _rendererKeys = new List<Renderer>(512);
        private MaterialPropertyBlock _fabMpb;

        private GameObject _laserEffectsRoot;
        private LineRenderer _scanRingLine;
        private LineRenderer _ctorBeamLeft;
        private LineRenderer _ctorBeamRight;
        private Material _laserLineMat;
        private readonly Vector3[] _ringPoints = new Vector3[RingSegments];

        private GameObject _hudCanvasGo;
        private TextMeshProUGUI _hudTitleText;
        private TextMeshProUGUI _hudStageText;
        private Image _hudProgressFillImg;
        private bool _showcasePreviewActive;

        public bool IsConstructing => _active && !_finished;
        public float Progress01 => _duration > 0.01f ? Mathf.Clamp01(_elapsed / _duration) : 1f;

        public static void NotifyConstructorCraftStarted(Constructor constructor, float duration)
        {
            _pendingConstructor = constructor;
            _pendingDuration = Mathf.Clamp(duration, 1.0f, 75.0f);
            _pendingExpiresRealtime = Time.realtimeSinceStartup + 12.0f;
        }

        public static void NotifyConstructorCraftEnded(Constructor constructor)
        {
            _pendingConstructor = null;
            _pendingExpiresRealtime = -1f;

            for (int i = ActiveDirectors.Count - 1; i >= 0; i--)
            {
                AlfaSubConstructionDirector dir = ActiveDirectors[i];
                if (dir == null)
                {
                    ActiveDirectors.RemoveAt(i);
                    continue;
                }
                if (constructor == null || dir._constructor == null || dir._constructor == constructor)
                {
                    dir.FinishConstruction();
                }
            }
        }

        public static AlfaSubConstructionDirector TryBeginOnSubmarine(GameObject subObj, float fallbackHoldSeconds)
        {
            if (subObj == null || Plugin.IsAutomatedTestRunning)
            {
                return null;
            }

            bool hasFreshPending = _pendingExpiresRealtime > Time.realtimeSinceStartup;
            Constructor ctor = hasFreshPending ? _pendingConstructor : null;
            float dur = hasFreshPending
                ? _pendingDuration
                : Mathf.Clamp(fallbackHoldSeconds - 1.5f, 2.0f, AlfaSubCraftable.ConstructorBuildDurationSeconds);

            _pendingConstructor = null;
            _pendingExpiresRealtime = -1f;

            if (ctor == null)
            {
                Constructor[] ctors = FindObjectsOfType<Constructor>();
                float bestDistSq = float.MaxValue;
                if (ctors != null)
                {
                    for (int i = 0; i < ctors.Length; i++)
                    {
                        if (ctors[i] == null) continue;
                        float dSq = (ctors[i].transform.position - subObj.transform.position).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            ctor = ctors[i];
                        }
                    }
                }
            }

            AlfaSubConstructionDirector director = subObj.GetComponent<AlfaSubConstructionDirector>()
                                                   ?? subObj.AddComponent<AlfaSubConstructionDirector>();
            director.BeginConstruction(ctor, dur);
            return director;
        }

        public void BeginConstruction(Constructor constructor, float durationSeconds)
        {
            if (!ActiveDirectors.Contains(this))
            {
                ActiveDirectors.Add(this);
            }

            _sub = GetComponent<AlfaSubController>();
            _constructor = constructor;
            _duration = Mathf.Clamp(durationSeconds, 1.0f, 75.0f);
            _elapsed = 0f;
            _finished = false;
            _active = true;
            _fabMpb = new MaterialPropertyBlock();

            EnsureLaserVisuals();
            EnrollSubmarineRenderers();
            ApplyFabricationFront(0f);

            Plugin.Log?.LogInfo($"[AlfaConstruction] USER-FIX-103 started {_duration:F1}s bow-to-stern progressive fabrication (renderers={_rendererKeys.Count}, ctor={(_constructor != null ? _constructor.name : "none")}).");
        }

        private void Update()
        {
            if (!_active || _finished) return;

            if (_sub != null && (_sub.IsPiloting || (_sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)))
            {
                FinishConstruction();
                return;
            }

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            _elapsed += dt;
            if (Time.unscaledTime >= _nextRendererScanTime)
            {
                _nextRendererScanTime = Time.unscaledTime + 0.25f;
                EnrollSubmarineRenderers();
            }

            float progress = Mathf.Clamp01(_elapsed / _duration);
            if (progress >= 1.0f)
            {
                FinishConstruction();
                return;
            }

            ApplyFabricationFront(progress);
            UpdateConstructionHud(progress);
        }

        private void EnrollSubmarineRenderers()
        {
            Renderer[] all = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Renderer r = all[i];
                if (r == null) continue;
                if (_laserEffectsRoot != null && r.transform.IsChildOf(_laserEffectsRoot.transform)) continue;
                if (_trackedRenderers.ContainsKey(r)) continue;

                string gn = r.gameObject.name;
                if (gn.IndexOf("OfficialHexShield", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    gn.IndexOf("EnergyShieldDome", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    gn.IndexOf("SonarPulse", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                Vector3 localCenter = transform.InverseTransformPoint(r.bounds.center);
                if (r.bounds.extents.sqrMagnitude < 1e-6f)
                {
                    localCenter = transform.InverseTransformPoint(r.transform.position);
                }

                _trackedRenderers[r] = new TrackedRendererState
                {
                    InitialEnabled = r.enabled,
                    ZCenter = localCenter.z
                };
                _rendererKeys.Add(r);
            }
        }

        private void ApplyFabricationFront(float progress)
        {
            float frontZ = Mathf.Lerp(BowStartZ, SternEndZ, progress);
            float bandMinZ = frontZ - FabricationBandLength;
            float shimmer = 0.85f + 0.15f * Mathf.Sin(Time.time * 18.0f);

            for (int i = 0; i < _rendererKeys.Count; i++)
            {
                Renderer r = _rendererKeys[i];
                if (r == null) continue;
                if (!_trackedRenderers.TryGetValue(r, out TrackedRendererState info)) continue;

                float zCenter = info.ZCenter;
                if (zCenter > frontZ)
                {
                    // Completed zone behind frontZ: solid final Alterra materials
                    if (r.enabled != info.InitialEnabled) r.enabled = info.InitialEnabled;
                    r.SetPropertyBlock(null);
                }
                else if (zCenter >= bandMinZ)
                {
                    // Active 5.0m holographic fabrication band
                    if (r.enabled != info.InitialEnabled) r.enabled = info.InitialEnabled;
                    if (info.InitialEnabled)
                    {
                        float bandT = 1.0f - Mathf.Clamp01((frontZ - zCenter) / FabricationBandLength);
                        float glowStrength = Mathf.Lerp(2.4f, 0.95f, bandT) * shimmer;
                        Color holoTint = Color.Lerp(new Color(0.08f, 0.88f, 1.00f, 0.85f), new Color(0.35f, 0.96f, 1.00f, 0.96f), bandT);
                        Color holoGlow = new Color(0.12f, 0.92f, 1.00f, 1.00f);

                        _fabMpb.Clear();
                        _fabMpb.SetColor(ColorId, holoTint);
                        _fabMpb.SetColor(GlowColorId, holoGlow);
                        _fabMpb.SetFloat(GlowStrengthId, glowStrength);
                        _fabMpb.SetFloat(GlowStrengthNightId, glowStrength);
                        _fabMpb.SetColor(EmissionColorId, holoGlow * glowStrength);
                        r.SetPropertyBlock(_fabMpb);
                    }
                }
                else
                {
                    // Unbuilt zone ahead of (frontZ - 5.0m): hidden until fabrication front arrives
                    if (r.enabled) r.enabled = false;
                }
            }

            UpdateLaserRingAndBeams(frontZ, progress);
        }

        private void EnsureLaserVisuals()
        {
            if (_laserEffectsRoot != null) return;

            _laserEffectsRoot = new GameObject("Alfa_ConstructionLaserEffects");
            _laserEffectsRoot.transform.SetParent(transform, false);
            _laserEffectsRoot.transform.localPosition = Vector3.zero;
            _laserEffectsRoot.transform.localRotation = Quaternion.identity;

            _laserLineMat = AlfaSubController.CreateSafeParticleMaterial(
                "Alfa_ConstructionLaser_Mat",
                new Color(0.16f, 0.95f, 1.00f, 0.92f),
                additive: true);

            // 1. Sweeping R=4.35m cyan laser scan-ring in submarine local space
            GameObject ringGo = new GameObject("Alfa_ConstructionScanRing");
            ringGo.transform.SetParent(_laserEffectsRoot.transform, false);
            _scanRingLine = ringGo.AddComponent<LineRenderer>();
            _scanRingLine.useWorldSpace = false;
            _scanRingLine.loop = true;
            _scanRingLine.positionCount = RingSegments;
            _scanRingLine.startWidth = 0.14f;
            _scanRingLine.endWidth = 0.14f;
            _scanRingLine.sharedMaterial = _laserLineMat;
            _scanRingLine.shadowCastingMode = ShadowCastingMode.Off;
            _scanRingLine.receiveShadows = false;
            _scanRingLine.startColor = new Color(0.20f, 0.96f, 1.00f, 0.95f);
            _scanRingLine.endColor = new Color(0.20f, 0.96f, 1.00f, 0.95f);

            // 2. Twin Constructor-to-Hull dynamic fabrication laser beams in world space
            _ctorBeamLeft = CreateWorldBeam("Alfa_ConstructorLaserBeam_Port");
            _ctorBeamRight = CreateWorldBeam("Alfa_ConstructorLaserBeam_Stbd");
        }

        private LineRenderer CreateWorldBeam(string name)
        {
            GameObject beamGo = new GameObject(name);
            beamGo.transform.SetParent(_laserEffectsRoot.transform, false);
            LineRenderer lr = beamGo.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = false;
            lr.positionCount = 2;
            lr.startWidth = 0.11f;
            lr.endWidth = 0.20f;
            lr.sharedMaterial = _laserLineMat;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.startColor = new Color(0.35f, 0.98f, 1.00f, 0.95f);
            lr.endColor = new Color(0.10f, 0.88f, 1.00f, 0.85f);
            return lr;
        }

        private void UpdateLaserRingAndBeams(float frontZ, float progress)
        {
            if (_scanRingLine == null) return;

            float ringZ = Mathf.Clamp(frontZ - 1.2f, SternEndZ, BowStartZ);
            float zNorm = Mathf.Abs(ringZ) / 30.5f;
            float profileScale = Mathf.Lerp(0.45f, 1.0f, Mathf.Sqrt(Mathf.Clamp01(1.02f - zNorm * zNorm * 0.85f)));
            float radius = HullRingRadius * profileScale * (0.97f + 0.03f * Mathf.Sin(Time.time * 14f));
            float spinOffset = Time.time * 2.4f;

            for (int s = 0; s < RingSegments; s++)
            {
                float ang = (s / (float)RingSegments) * Mathf.PI * 2f + spinOffset;
                _ringPoints[s] = new Vector3(Mathf.Cos(ang) * radius, Mathf.Sin(ang) * radius, ringZ);
            }
            _scanRingLine.SetPositions(_ringPoints);

            bool hasCtor = _constructor != null;
            if (_ctorBeamLeft != null) _ctorBeamLeft.enabled = hasCtor;
            if (_ctorBeamRight != null) _ctorBeamRight.enabled = hasCtor;

            if (hasCtor)
            {
                Vector3 ctorOrigin = _constructor.transform.position + Vector3.up * 0.65f;
                float sweepA = Mathf.Sin(Time.time * 3.1f) * 1.15f;
                float sweepB = Mathf.Cos(Time.time * 2.7f + 1.4f) * 1.15f;

                Vector3 weldA = transform.TransformPoint(new Vector3(Mathf.Cos(sweepA) * radius * 0.92f, Mathf.Sin(sweepA) * radius * 0.92f, ringZ));
                Vector3 weldB = transform.TransformPoint(new Vector3(-Mathf.Cos(sweepB) * radius * 0.92f, Mathf.Sin(sweepB) * radius * 0.92f, Mathf.Clamp(ringZ - 1.6f, SternEndZ, BowStartZ)));

                if (_ctorBeamLeft != null)
                {
                    _ctorBeamLeft.SetPosition(0, ctorOrigin);
                    _ctorBeamLeft.SetPosition(1, weldA);
                }
                if (_ctorBeamRight != null)
                {
                    _ctorBeamRight.SetPosition(0, ctorOrigin);
                    _ctorBeamRight.SetPosition(1, weldB);
                }
            }
            _ = progress;
        }

        public void FinishConstruction()
        {
            if (_finished) return;
            _finished = true;
            _active = false;

            // Restore all renderer enabled states and clear temporary fabrication MPBs
            for (int i = 0; i < _rendererKeys.Count; i++)
            {
                Renderer r = _rendererKeys[i];
                if (r == null) continue;
                if (_trackedRenderers.TryGetValue(r, out TrackedRendererState info))
                {
                    r.SetPropertyBlock(null);
                    r.enabled = info.InitialEnabled;
                }
            }
            _trackedRenderers.Clear();
            _rendererKeys.Clear();

            if (_laserEffectsRoot != null)
            {
                Destroy(_laserEffectsRoot);
                _laserEffectsRoot = null;
            }
            if (_laserLineMat != null)
            {
                Destroy(_laserLineMat);
                _laserLineMat = null;
            }
            DestroyConstructionHud();

            // Re-sync submarine lighting/emissives cleanly
            if (_sub != null)
            {
                _sub.ApplyLightingState();
            }

            // Recall Mobile Vehicle Bay build bots cleanly
            if (_constructor != null)
            {
                try
                {
                    _constructor.SendMessage("OnConstructionDone", gameObject, SendMessageOptions.DontRequireReceiver);
                }
                catch { }
            }

            // Release aerial construction hold so completed submarine splashes smoothly into the sea
            if (_sub != null && _sub.PumpJetController != null)
            {
                _sub.PumpJetController.ReleaseConstructionHoldNow();
            }
            else
            {
                var pj = GetComponent<Modules.VectoredPumpJetController>();
                pj?.ReleaseConstructionHoldNow();
            }

            ActiveDirectors.Remove(this);
            Plugin.Log?.LogInfo("[AlfaConstruction] USER-FIX-103 construction complete — all MPBs cleared, build bots recalled, releasing for splashdown!");
            Destroy(this);
        }

        private void EnsureConstructionHudCanvas()
        {
            if (_hudCanvasGo != null) return;

            _hudCanvasGo = new GameObject("Alfa_ConstructionProgress_uGUI");
            _hudCanvasGo.transform.SetParent(transform, false);

            Canvas canvas = _hudCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 12;

            CanvasScaler scaler = _hudCanvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            GameObject holder = new GameObject("ProgressCardHolder");
            holder.transform.SetParent(_hudCanvasGo.transform, false);
            RectTransform hrt = holder.AddComponent<RectTransform>();
            hrt.anchorMin = new Vector2(0.5f, 1f);
            hrt.anchorMax = new Vector2(0.5f, 1f);
            hrt.pivot = new Vector2(0.5f, 1f);
            hrt.anchoredPosition = new Vector2(0f, -106f);
            hrt.sizeDelta = new Vector2(560f, 74f);

            Image card = AlfaVanillaUiTheme.CreateAlterraGlassCard(
                holder.transform,
                "Card",
                AlfaVanillaUiTheme.PanelGlassFill,
                AlfaVanillaUiTheme.RimCyan,
                out _,
                raycastTarget: false);

            _hudTitleText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "Title",
                AlfaLoc.Pick("CONSTRUCTING PROJECT 705 ALFA-CLASS  —  0%", "正在建造 705工程“阿尔法级”核潜艇  —  0%", "СТРОИТЕЛЬСТВО ПОДЛОДКИ ПРОЕКТА 705 — 0%"),
                15.5f,
                AlfaVanillaUiTheme.TextBright,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _hudTitleText.rectTransform.anchorMin = new Vector2(0f, 1f);
            _hudTitleText.rectTransform.anchorMax = new Vector2(1f, 1f);
            _hudTitleText.rectTransform.pivot = new Vector2(0.5f, 1f);
            _hudTitleText.rectTransform.anchoredPosition = new Vector2(0f, -8f);
            _hudTitleText.rectTransform.sizeDelta = new Vector2(-28f, 22f);

            GameObject trackGo = new GameObject("ProgressTrack");
            trackGo.transform.SetParent(card.transform, false);
            RectTransform trt = trackGo.AddComponent<RectTransform>();
            trt.anchorMin = new Vector2(0f, 0.5f);
            trt.anchorMax = new Vector2(1f, 0.5f);
            trt.pivot = new Vector2(0.5f, 0.5f);
            trt.anchoredPosition = new Vector2(0f, -1f);
            trt.sizeDelta = new Vector2(-36f, 10f);
            Image trackImg = trackGo.AddComponent<Image>();
            trackImg.sprite = AlfaVanillaUiTheme.GetRoundedPanelSprite();
            trackImg.type = Image.Type.Sliced;
            trackImg.color = new Color(0.02f, 0.09f, 0.14f, 0.94f);
            trackImg.raycastTarget = false;

            GameObject fillGo = new GameObject("ProgressFill");
            fillGo.transform.SetParent(trt, false);
            RectTransform frt = fillGo.AddComponent<RectTransform>();
            frt.anchorMin = Vector2.zero;
            frt.anchorMax = Vector2.one;
            frt.offsetMin = Vector2.zero;
            frt.offsetMax = Vector2.zero;
            _hudProgressFillImg = fillGo.AddComponent<Image>();
            _hudProgressFillImg.sprite = AlfaVanillaUiTheme.GetSceneProgressBarSprite();
            _hudProgressFillImg.type = Image.Type.Filled;
            _hudProgressFillImg.fillMethod = Image.FillMethod.Horizontal;
            _hudProgressFillImg.fillOrigin = 0;
            _hudProgressFillImg.fillAmount = 0f;
            _hudProgressFillImg.color = AlfaVanillaUiTheme.RimCyan;
            _hudProgressFillImg.raycastTarget = false;

            _hudStageText = AlfaVanillaUiTheme.CreateTmpText(
                card.transform,
                "StageSubtitle",
                GetFabricationStageLabel(0f),
                12.5f,
                AlfaVanillaUiTheme.TextCyan,
                TextAlignmentOptions.Center,
                FontStyles.Bold,
                raycastTarget: false);
            _hudStageText.rectTransform.anchorMin = new Vector2(0f, 0f);
            _hudStageText.rectTransform.anchorMax = new Vector2(1f, 0f);
            _hudStageText.rectTransform.pivot = new Vector2(0.5f, 0f);
            _hudStageText.rectTransform.anchoredPosition = new Vector2(0f, 7f);
            _hudStageText.rectTransform.sizeDelta = new Vector2(-28f, 18f);

            _hudCanvasGo.SetActive(false);
        }

        private void UpdateConstructionHud(float progress)
        {
            bool shouldShow = _showcasePreviewActive ||
                              (IsConstructing &&
                               !AlfaSubController.SuppressHudForScreenshots &&
                               Player.main != null &&
                               (Player.main.transform.position - transform.position).sqrMagnitude <= (120f * 120f));

            if (!shouldShow)
            {
                if (_hudCanvasGo != null && _hudCanvasGo.activeSelf)
                {
                    _hudCanvasGo.SetActive(false);
                }
                return;
            }

            EnsureConstructionHudCanvas();
            if (_hudCanvasGo == null) return;
            if (!_hudCanvasGo.activeSelf)
            {
                _hudCanvasGo.SetActive(true);
            }

            float pct = Mathf.Clamp(progress * 100f, 0f, 100f);
            if (_hudTitleText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_hudTitleText);
                _hudTitleText.text = AlfaLoc.Pick(
                    $"CONSTRUCTING PROJECT 705 ALFA-CLASS  —  {pct:0}%",
                    $"正在建造 705工程“阿尔法级”核潜艇  —  {pct:0}%", $"СТРОИТЕЛЬСТВО ПОДЛОДКИ ПРОЕКТА 705 — {pct:0}%");
            }
            if (_hudProgressFillImg != null)
            {
                _hudProgressFillImg.fillAmount = Mathf.Clamp01(progress);
            }
            if (_hudStageText != null)
            {
                AlfaVanillaUiTheme.ApplyTmpFont(_hudStageText);
                _hudStageText.text = GetFabricationStageLabel(progress);
            }
        }

        private void DestroyConstructionHud()
        {
            if (_hudCanvasGo != null)
            {
                Destroy(_hudCanvasGo);
                _hudCanvasGo = null;
            }
            _hudTitleText = null;
            _hudStageText = null;
            _hudProgressFillImg = null;
        }

        /// <summary>
        /// [A1-06] QA showcase preview for Shot 102: renders Alfa_ConstructionProgress_uGUI and the identical
        /// progressive bow-to-stern 3D holographic laser-scan fabrication front, cleanly restoring 100% when disabled.
        /// </summary>
        public void SetShowcaseHudPreview(bool active, float progress = 0.42f)
        {
            _showcasePreviewActive = active;
            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            if (_fabMpb == null) _fabMpb = new MaterialPropertyBlock();

            if (active)
            {
                float p = Mathf.Clamp01(progress);
                EnsureLaserVisuals();
                if (_laserEffectsRoot != null && !_laserEffectsRoot.activeSelf)
                {
                    _laserEffectsRoot.SetActive(true);
                }
                EnrollSubmarineRenderers();
                ApplyFabricationFront(p);
                UpdateConstructionHud(p);
            }
            else if (!IsConstructing)
            {
                if (_rendererKeys.Count > 0)
                {
                    ApplyFabricationFront(1f);
                    for (int i = 0; i < _rendererKeys.Count; i++)
                    {
                        Renderer r = _rendererKeys[i];
                        if (r == null) continue;
                        if (_trackedRenderers.TryGetValue(r, out TrackedRendererState info))
                        {
                            r.SetPropertyBlock(null);
                            r.enabled = info.InitialEnabled;
                        }
                    }
                    _trackedRenderers.Clear();
                    _rendererKeys.Clear();
                }

                if (_laserEffectsRoot != null)
                {
                    Destroy(_laserEffectsRoot);
                    _laserEffectsRoot = null;
                    _scanRingLine = null;
                    _ctorBeamLeft = null;
                    _ctorBeamRight = null;
                }
                if (_laserLineMat != null)
                {
                    Destroy(_laserLineMat);
                    _laserLineMat = null;
                }
                DestroyConstructionHud();
                _sub?.ApplyLightingState();
            }
        }

        private static string GetFabricationStageLabel(float progress)
        {
            if (progress < 0.25f)
            {
                return AlfaLoc.Pick(
                    "HULL TITANIUM FRAMES  •  BOW SAPPHIRE DOME & AESA SONAR",
                    "钛合金耐压肋骨成型  •  舰首蓝宝石球幕与相控阵声呐", "ТИТАНОВЫЙ НАБОР КОРПУСА • САПФИРОВЫЙ КУПОЛ И НОСОВОЙ СОНАР");
            }
            if (progress < 0.55f)
            {
                return AlfaLoc.Pick(
                    "HULL TITANIUM FRAMES  •  CONNING SAIL & 20M KUKA WAREHOUSE",
                    "中部双层船体合拢  •  指挥塔围壳与20米KUKA智能物流仓", "СМЫКАНИЕ КОРПУСА • ОГРАЖДЕНИЕ РУБКИ И 20-МЕТРОВЫЙ СКЛАД KUKA");
            }
            if (progress < 0.85f)
            {
                return AlfaLoc.Pick(
                    "REACTOR & PUMP-JET  •  LIQUID-METAL CORE & 6× VECTORED NOZZLES",
                    "动力舱段总装  •  液态金属核反应堆与6组全向矢量泵喷", "ЭНЕРГООТСЕК • ЖИДКОМЕТАЛЛИЧЕСКИЙ РЕАКТОР И ШЕСТЬ ВОДОМЁТОВ");
            }
            return AlfaLoc.Pick(
                "FINALIZING SYSTEMS  •  SPHERICAL PRAWN BAY & OPTICAL CALIBRATION",
                "全艇系统终检  •  球形海虾船坞密封与光学火控校准", "ПРОВЕРКА СИСТЕМ • СФЕРИЧЕСКИЙ ДОК «КРАБА» И КАЛИБРОВКА ОПТИКИ");
        }

        private void OnDestroy()
        {
            ActiveDirectors.Remove(this);
            if (!_finished)
            {
                for (int i = 0; i < _rendererKeys.Count; i++)
                {
                    Renderer r = _rendererKeys[i];
                    if (r == null) continue;
                    if (_trackedRenderers.TryGetValue(r, out TrackedRendererState info))
                    {
                        r.SetPropertyBlock(null);
                        r.enabled = info.InitialEnabled;
                    }
                }
                if (_laserEffectsRoot != null) Destroy(_laserEffectsRoot);
                if (_laserLineMat != null) Destroy(_laserLineMat);
            }
            DestroyConstructionHud();
        }
    }
}
