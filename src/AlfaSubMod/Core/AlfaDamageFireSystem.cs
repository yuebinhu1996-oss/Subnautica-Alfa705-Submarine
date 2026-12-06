using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// Individual exterior hull breach point weldable from outside with the vanilla Subnautica Repair Tool (Welder)
    /// or via direct interaction/test API.
    /// </summary>
    public class AlfaHullBreachPoint : MonoBehaviour
    {
        private static Material _sharedBreachFractureMat;
        private static Material _sharedLeakBubbleMat;

        public int Index;
        public string ZoneName;
        public AlfaDamageFireSystem Owner;
        public LiveMixin BreachLiveMixin;
        public ParticleSystem LeakBubbles;
        public Light BreachGlowLight;
        public GameObject FractureVisual;
        public GameObject VanillaCrackVisual;
        public GameObject VanillaSparksVisual;
        public bool IsBreached { get; private set; }

        public void Initialize(AlfaDamageFireSystem owner, int index, string zoneName)
        {
            Owner = owner;
            Index = index;
            ZoneName = zoneName;

            SphereCollider col = GetComponent<SphereCollider>() ?? gameObject.AddComponent<SphereCollider>();
            col.radius = 0.85f;
            col.isTrigger = false;

            BreachLiveMixin = GetComponent<LiveMixin>() ?? gameObject.AddComponent<LiveMixin>();
            if (BreachLiveMixin.data == null)
            {
                LiveMixinData data = ScriptableObject.CreateInstance<LiveMixinData>();
                data.maxHealth = 100f;
                data.weldable = true;
                data.destroyOnDeath = false;
                data.canResurrect = true;
                data.invincibleInCreative = false;
                BreachLiveMixin.data = data;
            }
            BreachLiveMixin.health = 100f;

            // Visual fracture marker (shared material -> zero per-breach Material leak!)
            FractureVisual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            FractureVisual.name = "BreachFractureMarker";
            FractureVisual.transform.SetParent(transform, false);
            FractureVisual.transform.localScale = new Vector3(0.55f, 0.14f, 0.55f);
            Collider visCol = FractureVisual.GetComponent<Collider>();
            if (visCol != null) Destroy(visCol);
            Renderer r = FractureVisual.GetComponent<Renderer>();
            if (r != null)
            {
                if (_sharedBreachFractureMat == null)
                {
                    _sharedBreachFractureMat = AlfaSubController.CreateSafeMeshMaterial(
                        "Alfa_BreachFracture_SharedMat", new Color(1.0f, 0.25f, 0.08f, 1f), false, 1.4f);
                }
                r.sharedMaterial = _sharedBreachFractureMat;
            }

            // Leak warning glow
            GameObject lightGo = new GameObject("BreachGlowLight");
            lightGo.transform.SetParent(transform, false);
            BreachGlowLight = lightGo.AddComponent<Light>();
            BreachGlowLight.type = LightType.Point;
            BreachGlowLight.color = new Color(1f, 0.25f, 0.1f);
            BreachGlowLight.intensity = 1.6f;
            BreachGlowLight.range = 4.5f;
            BreachGlowLight.shadows = LightShadows.None;

            // Exterior pressure-leak bubble jet (shared particle material -> 0.00 Mat/s!)
            GameObject fxGo = new GameObject("LeakBubblesFX");
            fxGo.transform.SetParent(transform, false);
            LeakBubbles = fxGo.AddComponent<ParticleSystem>();
            var main = LeakBubbles.main;
            main.playOnAwake = false;
            main.startLifetime = 1.4f;
            main.startSpeed = 2.2f;
            main.startSize = 0.14f;
            main.startColor = new Color(0.8f, 0.95f, 1f, 0.65f);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var emission = LeakBubbles.emission;
            emission.rateOverTime = 24f;
            var shape = LeakBubbles.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 18f;
            shape.radius = 0.15f;
            ParticleSystemRenderer psr = fxGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                if (_sharedLeakBubbleMat == null)
                {
                    _sharedLeakBubbleMat = AlfaSubController.CreateSafeParticleMaterial(
                        "Alfa_LeakBubble_SharedMat", new Color(0.80f, 0.95f, 1.0f, 0.65f), false);
                }
                psr.sharedMaterial = _sharedLeakBubbleMat;
            }

            SetBreached(false);
        }

        public void AttachVanillaBreachVfx(GameObject crackPrefab, GameObject sparksPrefab, Transform subRoot)
        {
            if (crackPrefab != null && VanillaCrackVisual == null)
            {
                GameObject crack = AlfaVanillaReuseLibrary.CloneInactiveSafe(crackPrefab, transform, $"VanillaHullCrack_{Index + 1}");
                if (crack != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(crack, preserveUiGraphics: false, preserveParticles: true, preserveLights: false);
                    crack.transform.localPosition = Vector3.zero;
                    crack.transform.localRotation = Quaternion.identity;
                    crack.transform.localScale = Vector3.one;
                    crack.SetActive(true);
                    AlfaVanillaReuseLibrary.FitCloneToBox(crack, transform, new Vector3(1.15f, 0.55f, 1.15f), includeUiGraphics: false);
                    AlfaVanillaReuseLibrary.RebindToSubSkyApplier(crack, subRoot);
                    VanillaCrackVisual = crack;
                    // R-31: Permanently replace placeholder PrimitiveType.Cube once official hull crack is mounted!
                    if (FractureVisual != null)
                    {
                        Destroy(FractureVisual);
                        FractureVisual = null;
                    }
                    VanillaCrackVisual.SetActive(IsBreached);
                }
            }

            if (sparksPrefab != null && VanillaSparksVisual == null)
            {
                GameObject sparks = AlfaVanillaReuseLibrary.CloneInactiveSafe(sparksPrefab, transform, $"VanillaBreachSparks_{Index + 1}");
                if (sparks != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(sparks, preserveUiGraphics: false, preserveParticles: true, preserveLights: true);
                    sparks.transform.localPosition = Vector3.zero;
                    sparks.transform.localRotation = Quaternion.identity;
                    sparks.transform.localScale = Vector3.one * 0.85f;
                    VanillaSparksVisual = sparks;
                    VanillaSparksVisual.SetActive(IsBreached);
                }
            }
        }

        public void SetBreached(bool breached)
        {
            IsBreached = breached;
            if (BreachLiveMixin != null)
            {
                BreachLiveMixin.health = breached ? 10f : 100f;
            }
            if (FractureVisual != null) FractureVisual.SetActive(breached);
            if (VanillaCrackVisual != null) VanillaCrackVisual.SetActive(breached);
            if (VanillaSparksVisual != null)
            {
                if (!breached && VanillaSparksVisual.activeSelf)
                {
                    foreach (var ps in VanillaSparksVisual.GetComponentsInChildren<ParticleSystem>(true))
                        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
                VanillaSparksVisual.SetActive(breached);
                if (breached)
                {
                    foreach (var ps in VanillaSparksVisual.GetComponentsInChildren<ParticleSystem>(true))
                        if (ps != null) ps.Play(true);
                }
            }
            if (BreachGlowLight != null) BreachGlowLight.enabled = breached;
            if (LeakBubbles != null)
            {
                if (breached) LeakBubbles.Play();
                else LeakBubbles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            Collider col = GetComponent<Collider>();
            if (col != null) col.enabled = breached;
        }

        /// <summary>
        /// Repairs/welds this hull breach point (called by vanilla Repair Tool via LiveMixin or test hooks).
        /// </summary>
        public bool WeldRepair(float amount)
        {
            if (!IsBreached) return true;
            if (BreachLiveMixin != null)
            {
                BreachLiveMixin.AddHealth(amount);
                if (BreachLiveMixin.health >= BreachLiveMixin.maxHealth - 0.5f)
                {
                    SetBreached(false);
                    Owner?.OnBreachSealed(this);
                    return true;
                }
            }
            return false;
        }

        private void Update()
        {
            // Detect when the vanilla Subnautica Welder finishes welding our BreachLiveMixin to 100%
            if (IsBreached && BreachLiveMixin != null && BreachLiveMixin.health >= BreachLiveMixin.maxHealth - 0.5f)
            {
                SetBreached(false);
                Owner?.OnBreachSealed(this);
            }
        }
    }

    /// <summary>
    /// Individual interior fire node with flickering flame light, smoke/fire particles,
    /// hull damage over time, and interactive extinguish / Fire Extinguisher dousing.
    /// </summary>
    public class AlfaInteriorFireNode : HandTarget, IHandTarget
    {
        private static Material _sharedFlameCoreMat;
        private static Material _sharedFireSmokeMat;

        public int Index;
        public string RoomName;
        public AlfaDamageFireSystem Owner;
        public bool IsBurning { get; private set; }
        public float FireHealth { get; private set; } // 100 = full blaze, 0 = extinguished

        private Light _fireLight;
        private ParticleSystem _fireParticles;
        private GameObject _flameCoreVisual;
        private GameObject _vanillaFireVisual;
        private GameObject _vanillaSmokeVisual;

        public void Initialize(AlfaDamageFireSystem owner, int index, string roomName)
        {
            Owner = owner;
            Index = index;
            RoomName = roomName;

            gameObject.layer = LayerID.Useable;
            SphereCollider col = GetComponent<SphereCollider>() ?? gameObject.AddComponent<SphereCollider>();
            col.radius = 0.95f;
            col.isTrigger = false;

            GameObject lightGo = new GameObject("FireLight");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            _fireLight = lightGo.AddComponent<Light>();
            _fireLight.type = LightType.Point;
            // IA2-111: Restrained warm amber flame light (zero pink-white glass silo blowout!)
            _fireLight.color = new Color(1.0f, 0.42f, 0.12f);
            _fireLight.intensity = 1.05f;
            _fireLight.range = 5.4f;
            _fireLight.shadows = LightShadows.None;

            _flameCoreVisual = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _flameCoreVisual.name = "FlameCore";
            _flameCoreVisual.transform.SetParent(transform, false);
            _flameCoreVisual.transform.localPosition = new Vector3(0f, 0.35f, 0f);
            _flameCoreVisual.transform.localScale = new Vector3(0.45f, 0.65f, 0.45f);
            Collider vc = _flameCoreVisual.GetComponent<Collider>();
            if (vc != null) Destroy(vc);
            Renderer r = _flameCoreVisual.GetComponent<Renderer>();
            if (r != null)
            {
                if (_sharedFlameCoreMat == null)
                {
                    _sharedFlameCoreMat = AlfaSubController.CreateSafeMeshMaterial(
                        "Alfa_FlameCore_SharedMat", new Color(1.0f, 0.44f, 0.08f, 0.9f), false, 1.8f);
                }
                r.sharedMaterial = _sharedFlameCoreMat;
            }

            GameObject fxGo = new GameObject("FireSmokeFX");
            fxGo.transform.SetParent(transform, false);
            _fireParticles = fxGo.AddComponent<ParticleSystem>();
            var main = _fireParticles.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.65f, 1.05f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.95f, 1.75f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.18f, 0.36f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.96f, 0.34f, 0.06f, 0.72f), new Color(0.78f, 0.16f, 0.04f, 0.68f));
            main.gravityModifier = -0.38f;
            var emission = _fireParticles.emission;
            emission.rateOverTime = 18f;
            var shape = _fireParticles.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 15f;
            shape.radius = 0.18f;
            var colOverLife = _fireParticles.colorOverLifetime;
            colOverLife.enabled = true;
            Gradient flameGrad = new Gradient();
            flameGrad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.98f, 0.42f, 0.10f), 0.0f),
                    new GradientColorKey(new Color(0.72f, 0.18f, 0.05f), 0.35f),
                    new GradientColorKey(new Color(0.15f, 0.16f, 0.18f), 0.78f)
                },
                new[]
                {
                    new GradientAlphaKey(0.68f, 0.0f),
                    new GradientAlphaKey(0.55f, 0.40f),
                    new GradientAlphaKey(0.0f, 1.0f)
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(flameGrad);
            ParticleSystemRenderer psr = fxGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                // IA2-111: Non-additive alpha-blended flame/smoke prevents radioactive neon-yellow-green color sum against cyan Cherenkov core!
                if (_sharedFireSmokeMat == null)
                {
                    _sharedFireSmokeMat = AlfaSubController.CreateSafeParticleMaterial(
                        "Alfa_FireSmoke_SharedMat", new Color(0.95f, 0.36f, 0.08f, 0.72f), false);
                }
                psr.sharedMaterial = _sharedFireSmokeMat;
            }

            SetBurning(false);
        }

        public void AttachVanillaFireVfx(GameObject firePrefab, GameObject smokePrefab)
        {
            if (firePrefab != null && _vanillaFireVisual == null)
            {
                GameObject fire = AlfaVanillaReuseLibrary.CloneInactiveSafe(firePrefab, transform, $"VanillaAuroraFire_{Index + 1}");
                if (fire != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(fire, preserveUiGraphics: false, preserveParticles: true, preserveLights: true);
                    fire.transform.localPosition = Vector3.zero;
                    fire.transform.localRotation = Quaternion.identity;
                    fire.transform.localScale = Vector3.one * 0.85f;
                    _vanillaFireVisual = fire;

                    // R-31: Permanently remove placeholder PrimitiveType.Sphere once official Aurora/Cyclops fire VFX loads!
                    if (_flameCoreVisual != null)
                    {
                        Destroy(_flameCoreVisual);
                        _flameCoreVisual = null;
                    }
                    _vanillaFireVisual.SetActive(IsBurning);
                    if (IsBurning)
                    {
                        foreach (var ps in _vanillaFireVisual.GetComponentsInChildren<ParticleSystem>(true))
                            if (ps != null) ps.Play(true);
                    }
                }
            }

            if (smokePrefab != null && _vanillaSmokeVisual == null)
            {
                GameObject smoke = AlfaVanillaReuseLibrary.CloneInactiveSafe(smokePrefab, transform, $"VanillaFireSmoke_{Index + 1}");
                if (smoke != null)
                {
                    AlfaVanillaReuseLibrary.StripForVisualOnly(smoke, preserveUiGraphics: false, preserveParticles: true, preserveLights: false);
                    AlfaVanillaReuseLibrary.SanitizeNullMaterials(smoke);
                    smoke.transform.localPosition = new Vector3(0f, 0.55f, 0f);
                    smoke.transform.localRotation = Quaternion.identity;
                    smoke.transform.localScale = Vector3.one * 0.65f;
                    _vanillaSmokeVisual = smoke;
                    _vanillaSmokeVisual.SetActive(IsBurning);
                }
            }
        }

        public void SetBurning(bool burning)
        {
            IsBurning = burning;
            FireHealth = burning ? 100f : 0f;
            if (_fireLight != null) _fireLight.enabled = burning;
            if (_flameCoreVisual != null) _flameCoreVisual.SetActive(burning);
            if (_vanillaFireVisual != null)
            {
                // IA2-111: Compact 0.58x scale & restrained warm amber child lights so flame tongues stay crisp with ZERO neon-yellow fog or pink-white silo blowout!
                _vanillaFireVisual.transform.localScale = Vector3.one * 0.58f;
                if (!burning)
                {
                    // GI2-17: Explicitly clear all world-space fire/ember sub-particles BEFORE deactivating so zero red orbs linger!
                    foreach (var ps in _vanillaFireVisual.GetComponentsInChildren<ParticleSystem>(true))
                    {
                        if (ps != null) ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    }
                }
                _vanillaFireVisual.SetActive(burning);
                if (burning)
                {
                    // GI4-14a: Ensure all Aurora/Cyclops fire sub-emitters are active & enabled even with Fire MonoBehaviour stripped!
                    foreach (Transform t in _vanillaFireVisual.GetComponentsInChildren<Transform>(true))
                    {
                        if (t != null && !t.gameObject.activeSelf) t.gameObject.SetActive(true);
                    }
                    foreach (var vl in _vanillaFireVisual.GetComponentsInChildren<Light>(true))
                    {
                        if (vl != null)
                        {
                            vl.color = new Color(1.0f, 0.42f, 0.12f);
                            vl.intensity = Mathf.Min(vl.intensity, 0.75f);
                            vl.range = Mathf.Min(vl.range, 4.8f);
                        }
                    }
                    foreach (var ps in _vanillaFireVisual.GetComponentsInChildren<ParticleSystem>(true))
                    {
                        if (ps == null) continue;
                        var em = ps.emission;
                        em.enabled = true;
                        var psr = ps.GetComponent<ParticleSystemRenderer>();
                        if (psr != null) psr.enabled = true;
                        ps.Simulate(1.35f, true, false);
                        ps.Play(true);
                    }
                }
            }
            if (_vanillaSmokeVisual != null)
            {
                if (!burning)
                {
                    foreach (var ps in _vanillaSmokeVisual.GetComponentsInChildren<ParticleSystem>(true))
                    {
                        if (ps != null) ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    }
                }
                _vanillaSmokeVisual.SetActive(burning);
                if (burning)
                {
                    foreach (var ps in _vanillaSmokeVisual.GetComponentsInChildren<ParticleSystem>(true))
                    {
                        if (ps == null) continue;
                        ps.Simulate(0.85f, true, false);
                        ps.Play(true);
                    }
                }
            }
            if (_fireParticles != null)
            {
                if (burning && !_fireParticles.gameObject.activeSelf) _fireParticles.gameObject.SetActive(true);
                if (burning)
                {
                    _fireParticles.Simulate(0.95f, true, false);
                    _fireParticles.Play();
                }
                else
                {
                    _fireParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    _fireParticles.gameObject.SetActive(false);
                }
            }
            Collider col = GetComponent<Collider>();
            if (col != null)
            {
                col.enabled = burning;
                // P1-05 (#543): PhysX drops IgnoreCollision on disabled colliders — re-apply immediately on ignition!
                if (burning)
                {
                    AlfaVanillaReuseLibrary.ConfigureUseableInteractable(gameObject, col);
                }
            }
        }

        public bool Douse(float amount)
        {
            if (!IsBurning) return true;
            FireHealth = Mathf.Max(0f, FireHealth - amount);
            float s = Mathf.Lerp(0.18f, 1.0f, FireHealth / 100f);
            if (_flameCoreVisual != null)
            {
                _flameCoreVisual.transform.localScale = new Vector3(0.45f * s, 0.65f * s, 0.45f * s);
            }
            if (_vanillaFireVisual != null)
            {
                _vanillaFireVisual.transform.localScale = Vector3.one * (0.85f * s);
            }
            if (FireHealth <= 0.1f)
            {
                SetBurning(false);
                Owner?.OnFireExtinguished(this);
                return true;
            }
            return false;
        }

        private void Update()
        {
            if (!IsBurning) return;
            if (_fireLight != null)
            {
                _fireLight.intensity = 1.45f + 0.75f * Mathf.PerlinNoise(Time.time * 9f, Index * 3.7f);
            }
        }

        public void OnHandHover(GUIHand hand)
        {
            if (!IsBurning) return;
            try
            {
                string room = RoomName switch
                {
                    "Bridge Console" => "пульт на мостике",
                    "Upper Hall Forward" => "носовая часть верхнего коридора",
                    "Upper Hall Aft" => "кормовая часть верхнего коридора",
                    "Reactor Front Port Catwalk" => "левый передний трап реакторного отсека",
                    "Reactor Front Stbd Catwalk" => "правый передний трап реакторного отсека",
                    "Prawn Bay Catwalk" => "площадка дока «КРАБа»",
                    _ => RoomName
                };
                string label = AlfaLoc.Pick(
                    $"Extinguish {RoomName} Fire",
                    $"扑灭舱内起火点（{RoomName}）", $"Потушить пожар: {room}");
                HandReticle.main.SetText(HandReticle.TextType.Hand, label, false, GameInput.Button.LeftHand);
                HandReticle.main.SetIcon(HandReticle.IconType.Interact, 1f);
            }
            catch { }
        }

        public void OnHandClick(GUIHand hand)
        {
            if (!IsBurning) return;
            Douse(45f);
        }
    }

    /// <summary>
    /// Clickable LayerID.Useable Fire Suppression Pull-Lever on the bridge port wall.
    /// </summary>
    public class AlfaFireSuppressionLeverTarget : HandTarget, IHandTarget
    {
        public AlfaDamageFireSystem DamageSystem;

        public void OnHandHover(GUIHand hand)
        {
            if (DamageSystem == null) return;
            try
            {
                string status = DamageSystem.ActiveFireCount > 0
                    ? AlfaLoc.Pick(
                        $"Pull Fire Suppression Lever ({DamageSystem.ActiveFireCount} Fires Active)",
                        $"拉下全舰灭火拉杆（当前 {DamageSystem.ActiveFireCount} 处火情）", $"Потянуть рычаг пожаротушения • очагов: {DamageSystem.ActiveFireCount}")
                    : AlfaLoc.Pick(
                        "Pull Fire Suppression System Lever",
                        "拉下全舰气体灭火系统拉杆", "Потянуть рычаг пожаротушения");
                HandReticle.main.SetText(HandReticle.TextType.Hand, status, false, GameInput.Button.LeftHand);
                HandReticle.main.SetIcon(HandReticle.IconType.Hand, 1f);
            }
            catch { }
        }

        public void OnHandClick(GUIHand hand)
        {
            DamageSystem?.TriggerFireSuppression(true);
        }
    }

    /// <summary>
    /// Full Cyclops-grade hull integrity, crush depth scaling (500 -> 900 -> 1300 -> 1700m),
    /// weldable exterior hull breaches, interior fire spawning/extinguishing,
    /// Fire Suppression pull-lever mist burst, and Abandon Ship alarm sequence.
    /// </summary>
    public class AlfaDamageFireSystem : MonoBehaviour, IOnTakeDamage
    {
        [Header("Hull Integrity & Crush Depth")]
        public float MaxHullHealth = 3000f;
        public float BaseCrushDepth = 500f;
        public int DepthModuleTier { get; private set; } = 0; // 0=500m, 1=900m, 2=1300m, 3=1700m
        public float ExtraCrushDepth { get; private set; } = 0f;
        public float MaxCrushDepth => BaseCrushDepth + ExtraCrushDepth;

        [Header("Fire Suppression")]
        public bool FireSuppressionInstalled = false;
        public float FireSuppressionCooldown = 30f;
        public float LastFireSuppressionTime { get; private set; } = -100f;

        // Abandon Ship State
        public bool IsAbandonShipActive { get; private set; }
        public float AbandonShipCountdown { get; private set; }

        public LiveMixin SubLiveMixin { get; private set; }
        public readonly List<AlfaHullBreachPoint> BreachPoints = new List<AlfaHullBreachPoint>();
        public readonly List<AlfaInteriorFireNode> FireNodes = new List<AlfaInteriorFireNode>();

        public float CurrentHealth => SubLiveMixin != null ? SubLiveMixin.health : MaxHullHealth;
        public float HealthPercent => MaxHullHealth > 0.01f ? Mathf.Clamp01(CurrentHealth / MaxHullHealth) : 1f;

        public int ActiveBreachCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < BreachPoints.Count; i++)
                    if (BreachPoints[i] != null && BreachPoints[i].IsBreached) c++;
                return c;
            }
        }

        public int ActiveFireCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < FireNodes.Count; i++)
                    if (FireNodes[i] != null && FireNodes[i].IsBurning) c++;
                return c;
            }
        }

        private AlfaSubController _sub;
        private AlfaSubRig _rig;
        private float _crushTickTimer;
        private float _fireTickTimer;
        private float _lastDamageAlertTime = -100f;
        private bool _inTakeDamage;
        private bool _initialized;
        private bool _vanillaVfxRequested;
        public int VanillaFireVfxLoadedCount { get; private set; }
        public int VanillaCrackVfxLoadedCount { get; private set; }

        public event Action<float, DamageType> OnHullDamaged;
        public event Action OnDamageStateChanged;

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            _rig = GetComponent<AlfaSubRig>();
            InitializeLiveMixin();
            InitializeDamageAndFireNodes();
        }

        private void Start()
        {
            AttachFireSuppressionLeverInteractable();
            TryStartVanillaDamageAndFireVfx();
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaDamageAndFireVfx();
        }

        private void OnDisable()
        {
            if (!gameObject.activeInHierarchy && (VanillaFireVfxLoadedCount < FireNodes.Count || VanillaCrackVfxLoadedCount < BreachPoints.Count))
                _vanillaVfxRequested = false;
        }

        private void TryStartVanillaDamageAndFireVfx()
        {
            if (!_vanillaVfxRequested && gameObject.activeInHierarchy)
            {
                _vanillaVfxRequested = true;
                StartCoroutine(LoadOfficialVanillaDamageAndFireVfxRoutine());
            }
        }

        /// <summary>
        /// R-31 (Wave 1 Approved): Loads official Subnautica Aurora/Cyclops fire VFX, base_hull_crack_01..03,
        /// xSeamoth_SparksElec_3s_Small, and interior smoke VFX via AlfaVanillaReuseLibrary, permanently
        /// replacing legacy PrimitiveType.Cube/Sphere placeholders with AAA official VFX!
        /// </summary>
        private IEnumerator LoadOfficialVanillaDamageAndFireVfxRoutine()
        {
            yield return new WaitForSeconds(0.45f);

            // 1. Load official hull cracks (01..03) & electrical sparks
            GameObject[] crackPrefabs = new GameObject[3];
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.BaseHullCrack01, go => crackPrefabs[0] = go);
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.BaseHullCrack02, go => crackPrefabs[1] = go);
            yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(AlfaVanillaReuseLibrary.Keys.BaseHullCrack03, go => crackPrefabs[2] = go);

            GameObject sparksPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                new[] { AlfaVanillaReuseLibrary.Keys.SparksElecSmall, AlfaVanillaReuseLibrary.Keys.SparksBlueSmall },
                (go, _) => sparksPrefab = go);

            int cracksMounted = 0;
            for (int i = 0; i < BreachPoints.Count; i++)
            {
                var bp = BreachPoints[i];
                if (bp == null) continue;
                GameObject crack = crackPrefabs[i % 3] ?? crackPrefabs[0] ?? crackPrefabs[1] ?? crackPrefabs[2];
                if (crack != null || sparksPrefab != null)
                {
                    bp.AttachVanillaBreachVfx(crack, sparksPrefab, transform);
                    if (bp.VanillaCrackVisual != null) cracksMounted++;
                }
            }
            VanillaCrackVfxLoadedCount = cracksMounted;

            // 2. Load official Aurora fire (preferred) or Cyclops SubFire.firePrefab fallback + smoke VFX
            GameObject firePrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadFirstAvailableAddressableAsync(
                new[] { AlfaVanillaReuseLibrary.Keys.AuroraFireSmall, AlfaVanillaReuseLibrary.Keys.AuroraFireMedium },
                (go, _) => firePrefab = go);

            GameObject smokePrefab = null;
            GameObject cyclopsPrefab = AlfaVanillaReuseLibrary.CachedCyclopsPrefab;
            if (cyclopsPrefab == null)
            {
                yield return AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(go => cyclopsPrefab = go, timeoutSeconds: 8f);
            }
            if (cyclopsPrefab != null)
            {
                var subFire = cyclopsPrefab.GetComponentInChildren<SubFire>(true);
                if (firePrefab == null && subFire != null && subFire.firePrefab != null)
                    firePrefab = subFire.firePrefab;
                var smokeFx = cyclopsPrefab.GetComponentInChildren<CyclopsSmokeScreenFX>(true);
                if (smokeFx != null)
                    smokePrefab = smokeFx.gameObject;
            }
            // [A1-04] Never fall back to GasTorpedoSmoke (yellow acid cloud that clips outside the hull); AuroraFireSmall already emits authentic dark fire smoke!

            int firesMounted = 0;
            for (int i = 0; i < FireNodes.Count; i++)
            {
                var fn = FireNodes[i];
                if (fn == null) continue;
                if (firePrefab != null || smokePrefab != null)
                {
                    fn.AttachVanillaFireVfx(firePrefab, smokePrefab);
                    firesMounted++;
                }
            }
            VanillaFireVfxLoadedCount = firesMounted;

            Debug.Log($"[AlfaDamageFire] R-31 complete: mounted {cracksMounted}/{BreachPoints.Count} official hull cracks + {firesMounted}/{FireNodes.Count} official Aurora/Cyclops fires (sparks={(sparksPrefab != null)}, smoke={(smokePrefab != null)}).");
        }

        private void AttachFireSuppressionLeverInteractable()
        {
            // P1-03 (#543): Removed overlapping Bridge Interact_FireSuppressionLever (which collided with Port Wing
            // Pedestal at -3.08, 1.38, 20.90 & duplicated UpgradeConsoleSystem's lever name).
            // Bridge fire suppression is handled cleanly by Port Wall Btn_FireSuppression; Reactor has Interact_ReactorFireSuppressionLever.
        }

        private void InitializeLiveMixin()
        {
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            SubLiveMixin = (_rig != null && _rig.LiveMixin != null) ? _rig.LiveMixin : (GetComponent<LiveMixin>() ?? gameObject.AddComponent<LiveMixin>());
            if (SubLiveMixin.data == null)
            {
                LiveMixinData data = ScriptableObject.CreateInstance<LiveMixinData>();
                data.maxHealth = MaxHullHealth;
                data.weldable = true;
                data.destroyOnDeath = false;
                data.canResurrect = true;
                data.invincibleInCreative = false;
                SubLiveMixin.data = data;
            }
            else
            {
                SubLiveMixin.data.maxHealth = MaxHullHealth;
                SubLiveMixin.data.destroyOnDeath = false;
                SubLiveMixin.data.weldable = true;
            }

            if (SubLiveMixin.health <= 0f || SubLiveMixin.health > MaxHullHealth)
            {
                SubLiveMixin.health = MaxHullHealth;
            }
        }

        private void InitializeDamageAndFireNodes()
        {
            if (_initialized) return;

            Transform breachRoot = transform.Find("Alfa_HullBreachPoints");
            if (breachRoot == null)
            {
                GameObject go = new GameObject("Alfa_HullBreachPoints");
                go.transform.SetParent(transform, false);
                breachRoot = go.transform;
            }

            var breachSpecs = new (string name, Vector3 pos)[]
            {
                ("Bow_Port_Hull", new Vector3(-3.35f, 0.2f, 20.0f)),
                ("Bow_Stbd_Hull", new Vector3(3.35f, 0.2f, 20.0f)),
                ("Mid_Port_Upper", new Vector3(-3.95f, 0.8f, 6.0f)),
                ("Mid_Stbd_Upper", new Vector3(3.95f, 0.8f, 6.0f)),
                ("Mid_Port_Lower", new Vector3(-3.80f, -1.6f, -4.0f)),
                ("Mid_Stbd_Lower", new Vector3(3.80f, -1.6f, -4.0f)),
                ("Sail_Port_Flank", new Vector3(-1.55f, 3.8f, 10.0f)),
                ("Reactor_Port_Wall", new Vector3(-3.90f, 0.0f, -15.5f)),
                ("Reactor_Stbd_Wall", new Vector3(3.90f, 0.0f, -15.5f)),
                ("Keel_Ventral_Plate", new Vector3(0.0f, -3.95f, 0.0f))
            };

            BreachPoints.Clear();
            Transform[] rigMounts = _rig != null ? _rig.DamagePointMounts : null;
            for (int i = 0; i < breachSpecs.Length; i++)
            {
                var spec = breachSpecs[i];
                GameObject bpObj = new GameObject($"HullBreach_{i + 1}_{spec.name}");
                if (rigMounts != null && i < rigMounts.Length && rigMounts[i] != null)
                {
                    bpObj.transform.SetParent(rigMounts[i], false);
                    bpObj.transform.localPosition = Vector3.zero;
                }
                else
                {
                    bpObj.transform.SetParent(breachRoot, false);
                    bpObj.transform.localPosition = spec.pos;
                }
                AlfaHullBreachPoint bp = bpObj.AddComponent<AlfaHullBreachPoint>();
                bp.Initialize(this, i, spec.name);
                BreachPoints.Add(bp);
            }

            Transform fireRoot = transform.Find("Alfa_InteriorFireNodes");
            if (fireRoot == null)
            {
                GameObject go = new GameObject("Alfa_InteriorFireNodes");
                go.transform.SetParent(transform, false);
                fireRoot = go.transform;
            }

            var fireSpecs = new (string name, Vector3 pos)[]
            {
                ("Bridge Console", new Vector3(0.9f, 0.1f, 20.2f)),
                ("Upper Hall Forward", new Vector3(-1.2f, 0.1f, 4.0f)),
                ("Upper Hall Aft", new Vector3(1.2f, 0.1f, -6.5f)),
                // GI4-14a: FireNodes[3] & [4] sit cleanly on the front-port & front-stbd Reactor catwalk right inside Shot 76!
                ("Reactor Front Port Catwalk", new Vector3(-1.45f, 0.25f, -14.30f)),
                ("Reactor Front Stbd Catwalk", new Vector3(+1.42f, 0.28f, -14.35f)),
                ("Prawn Bay Catwalk", new Vector3(-1.4f, 0.1f, -22.5f))
            };

            FireNodes.Clear();
            for (int i = 0; i < fireSpecs.Length; i++)
            {
                var spec = fireSpecs[i];
                GameObject fnObj = new GameObject($"InteriorFire_{i + 1}_{spec.name.Replace(" ", "_")}");
                fnObj.transform.SetParent(fireRoot, false);
                fnObj.transform.localPosition = spec.pos;
                AlfaInteriorFireNode fn = fnObj.AddComponent<AlfaInteriorFireNode>();
                fn.Initialize(this, i, spec.name);
                FireNodes.Add(fn);
            }

            _initialized = true;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            UpdateCrushDepthCheck(dt);
            UpdateFireDamage(dt);
            UpdateAbandonShipSequence(dt);
            UpdateFireSuppressionLeverAnimation(dt);
            UpdateExteriorFullWeldSync();
        }

        private Transform _fireLeverVisualPivot;
        private Quaternion _fireLeverBaseLocalRot = Quaternion.identity;
        private float _fireLeverPullHoldTimer;
        private float _fireLeverAngleDeg;
        private Material _sharedHalonFoamMat;
        private Material _fireLeverHandleMat;

        public void TriggerLeverPullAnimation()
        {
            EnsureFireSuppressionLeverPivot();
            _fireLeverPullHoldTimer = 1.15f;
        }

        private void EnsureFireSuppressionLeverPivot()
        {
            if (_fireLeverVisualPivot != null) return;
            Transform station = transform.Find("Alfa_FireSuppressionLever_Pivot");
            if (station == null)
            {
                Transform anchor = transform.Find("Interact_ReactorFireSuppressionLever");
                Vector3 basePos = anchor != null ? anchor.localPosition : new Vector3(-3.1f, 1.2f, -11.2f);
                var pivotGo = new GameObject("Alfa_FireSuppressionLever_Pivot");
                pivotGo.transform.SetParent(transform, false);
                pivotGo.transform.localPosition = basePos + new Vector3(0f, 0.14f, 0f);
                pivotGo.transform.localRotation = Quaternion.identity;

                // Tactile red-and-chrome emergency pull handle bar so the -65 deg pull is unmistakably visible
                var barGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                barGo.name = "Alfa_FireSuppressionLever_Handle";
                barGo.transform.SetParent(pivotGo.transform, false);
                barGo.transform.localPosition = new Vector3(0f, -0.14f, 0.08f);
                barGo.transform.localScale = new Vector3(0.16f, 0.28f, 0.05f);
                var barCol = barGo.GetComponent<Collider>();
                if (barCol != null) Destroy(barCol);
                var barRend = barGo.GetComponent<Renderer>();
                if (barRend != null)
                {
                    if (_fireLeverHandleMat == null)
                    {
                        _fireLeverHandleMat = AlfaSubController.CreateSafeParticleMaterial(
                            "Alfa_FireLeverHandle_Mat", new Color(0.92f, 0.16f, 0.12f, 1f), false);
                    }
                    barRend.sharedMaterial = _fireLeverHandleMat;
                }
                station = pivotGo.transform;
            }
            _fireLeverVisualPivot = station;
            _fireLeverBaseLocalRot = station.localRotation;
        }

        private void UpdateFireSuppressionLeverAnimation(float dt)
        {
            if (_fireLeverVisualPivot == null) return;
            if (_fireLeverPullHoldTimer > 0f)
            {
                _fireLeverPullHoldTimer -= dt;
                _fireLeverAngleDeg = Mathf.MoveTowards(_fireLeverAngleDeg, -65f, 260f * dt);
            }
            else if (Mathf.Abs(_fireLeverAngleDeg) > 0.05f)
            {
                _fireLeverAngleDeg = Mathf.MoveTowards(_fireLeverAngleDeg, 0f, 140f * dt);
            }
            _fireLeverVisualPivot.localRotation = _fireLeverBaseLocalRot * Quaternion.Euler(_fireLeverAngleDeg, 0f, 0f);
        }

        /// <summary>
        /// [SCEN-22] If the player welds the submarine's main exterior hull back to 100% HP with a Welder,
        /// automatically clear any lingering hull breach bubble/spark nodes so hull state stays 100% consistent!
        /// </summary>
        private void UpdateExteriorFullWeldSync()
        {
            if (SubLiveMixin == null || BreachPoints.Count == 0) return;
            if (SubLiveMixin.health >= MaxHullHealth * 0.995f && ActiveBreachCount > 0)
            {
                RepairAllBreaches();
                try
                {
                    ErrorMessage.AddMessage(AlfaLoc.Pick(
                        "[ALFA-705] All hull breaches sealed — pressure integrity 100%.",
                        "[阿尔法-705] 全舰耐压壳裂口已焊合封闭 — 水密完整性 100%。", "[АЛЬФА-705] Все пробоины заделаны. Герметичность корпуса — 100%."));
                }
                catch { }
            }
        }

        private void UpdateCrushDepthCheck(float dt)
        {
            float depth = Mathf.Max(0f, -transform.position.y);
            if (depth > MaxCrushDepth)
            {
                _crushTickTimer += dt;
                if (_crushTickTimer >= 3.0f)
                {
                    _crushTickTimer = 0f;
                    float excess = depth - MaxCrushDepth;
                    float crushDmg = Mathf.Clamp(45f + excess * 0.35f, 45f, 240f);
                    ApplyHullDamage(crushDmg, DamageType.Pressure, true);
                    _sub?.PlayVoiceAlert(AlfaVoiceAlert.CrushDepthWarning);
                }
            }
            else
            {
                _crushTickTimer = 0f;
            }
        }

        private void UpdateFireDamage(float dt)
        {
            int fires = ActiveFireCount;
            if (fires <= 0) return;

            // [SCEN-21] Support real handheld FireExtinguisher right-click / left-click spray extinguishing!
            try
            {
                if (Player.main != null && Inventory.main != null && Camera.main != null)
                {
                    PlayerTool held = Inventory.main.GetHeldTool();
                    if (held is FireExtinguisher fe && fe.fuel > 0f &&
                        (GameInput.GetButtonHeld(GameInput.Button.RightHand) || GameInput.GetButtonHeld(GameInput.Button.LeftHand)))
                    {
                        Transform camTf = Camera.main.transform;
                        for (int i = 0; i < FireNodes.Count; i++)
                        {
                            var fn = FireNodes[i];
                            if (fn == null || !fn.IsBurning) continue;
                            Vector3 toFire = fn.transform.position - camTf.position;
                            float dist = toFire.magnitude;
                            if (dist < 4.5f && (dist < 0.8f || Vector3.Dot(camTf.forward, toFire / dist) > 0.65f))
                            {
                                fn.Douse(45f * dt);
                            }
                        }
                    }
                }
            }
            catch { }

            _fireTickTimer += dt;
            if (_fireTickTimer >= 2.0f)
            {
                _fireTickTimer = 0f;
                ApplyHullDamage(fires * 18f, DamageType.Fire, false);
            }
        }

        private void UpdateAbandonShipSequence(float dt)
        {
            if (!IsAbandonShipActive) return;

            AbandonShipCountdown = Mathf.Max(0f, AbandonShipCountdown - dt);
            _sub?.ApplyLightingState();

            if (MainCameraControl.main != null && _sub != null && _sub.InteriorController != null && _sub.InteriorController.IsPlayerInside)
            {
                try
                {
                    MainCameraControl.main.ShakeCamera(0.35f, 0.25f, MainCameraControl.ShakeMode.Linear, 1.0f);
                }
                catch { }
            }
        }

        // ==================== PUBLIC API (Upgrade Console, Weapons, Welder & InGameTestHarness) ====================

        /// <summary>
        /// Sets Depth Module Tier: 0=500m, 1=900m (MK1), 2=1300m (MK2), 3=1700m (MK3).
        /// </summary>
        public void SetDepthModuleTier(int tier)
        {
            DepthModuleTier = Mathf.Clamp(tier, 0, 3);
            switch (DepthModuleTier)
            {
                case 0: ExtraCrushDepth = 0f; break;
                case 1: ExtraCrushDepth = 400f; break;   // 900m
                case 2: ExtraCrushDepth = 800f; break;   // 1300m
                case 3: ExtraCrushDepth = 1200f; break;  // 1700m
            }

            CrushDamage nativeCrush = GetComponent<CrushDamage>();
            if (nativeCrush != null)
            {
                nativeCrush.SetExtraCrushDepth(ExtraCrushDepth);
            }
        }

        public void SetExtraCrushDepth(float extraMeters)
        {
            ExtraCrushDepth = Mathf.Max(0f, extraMeters);
            if (ExtraCrushDepth >= 1150f) DepthModuleTier = 3;
            else if (ExtraCrushDepth >= 750f) DepthModuleTier = 2;
            else if (ExtraCrushDepth >= 350f) DepthModuleTier = 1;
            else DepthModuleTier = 0;

            CrushDamage nativeCrush = GetComponent<CrushDamage>();
            if (nativeCrush != null)
            {
                nativeCrush.SetExtraCrushDepth(ExtraCrushDepth);
            }
        }

        /// <summary>
        /// Broadcast receiver invoked by UpgradeConsoleSystem when Depth MK1/MK2/MK3 modules change.
        /// </summary>
        public void OnCrushDepthUpdated(float newMaxCrushDepth)
        {
            SetExtraCrushDepth(Mathf.Max(0f, newMaxCrushDepth - BaseCrushDepth));
        }

        /// <summary>
        /// [A4-06] Vanilla Subnautica IOnTakeDamage callback invoked by LiveMixin.TakeDamage
        /// on Leviathan bites, DealDamageOnImpact reef collisions, explosions, and electrical/heat hazards.
        /// Guarded by _inTakeDamage against re-entrancy and 100% immune while Hull Shield is active!
        /// </summary>
        public void OnTakeDamage(DamageInfo damageInfo)
        {
            if (_inTakeDamage || damageInfo == null || damageInfo.damage <= 0f) return;
            if (_sub == null) _sub = GetComponent<AlfaSubController>();

            InitializeLiveMixin();

            if ((_sub != null && _sub.ShieldActive) ||
                (SubLiveMixin != null && (SubLiveMixin.shielded || SubLiveMixin.invincible)))
            {
                return;
            }

            _inTakeDamage = true;
            try
            {
                if (SubLiveMixin != null)
                {
                    SubLiveMixin.health = Mathf.Clamp(SubLiveMixin.health, 0f, MaxHullHealth);
                }

                InitializeDamageAndFireNodes();

                Vector3 hitWorldPos = damageInfo.position.sqrMagnitude > 0.01f
                    ? damageInfo.position
                    : transform.position;

                // Trigger hull breach near the impact/bite point
                if (damageInfo.damage >= 40f || (HealthPercent < 0.85f && ActiveBreachCount == 0))
                {
                    int nearestBreach = FindNearestUnbreachedIndex(hitWorldPos);
                    SpawnHullBreach(nearestBreach);
                }

                // Trigger interior fire on heavy Leviathan bite / severe collision or compromised hull
                if (damageInfo.damage >= 110f || (damageInfo.damage >= 55f && HealthPercent < 0.65f && ActiveFireCount == 0))
                {
                    int nearestFire = FindNearestUnlitFireIndex(hitWorldPos);
                    SpawnInteriorFire(nearestFire);
                }

                var attacker = damageInfo.dealer ? damageInfo.dealer.GetComponentInParent<Creature>() : null;
                bool fromCreature = attacker && !(attacker is Reefback) &&
                    damageInfo.damage >= AlfaHullContact.MinAttackDamage &&
                    (damageInfo.type == DamageType.Normal || damageInfo.type == DamageType.Puncture) &&
                    attacker.GetComponent<MeleeAttack>();

                if (Time.time - _lastDamageAlertTime > 3.5f)
                {
                    _lastDamageAlertTime = Time.time;
                    if (HealthPercent <= 0.25f)
                        _sub?.PlayVoiceAlert(AlfaVoiceAlert.HullCritical, true);
                    else if (fromCreature)
                        _sub?.PlayVoiceAlert(AlfaVoiceAlert.CreatureAttack, true);
                    else
                        _sub?.PlayVoiceAlert(AlfaVoiceAlert.HullDamage);
                }

                if (SubLiveMixin != null && SubLiveMixin.health <= 0.01f && !IsAbandonShipActive)
                {
                    TriggerAbandonShip();
                }

                OnHullDamaged?.Invoke(damageInfo.damage, damageInfo.type);
                OnDamageStateChanged?.Invoke();
            }
            finally
            {
                _inTakeDamage = false;
            }
        }

        private int FindNearestUnbreachedIndex(Vector3 worldPos)
        {
            int bestIdx = -1;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < BreachPoints.Count; i++)
            {
                var bp = BreachPoints[i];
                if (bp == null || bp.IsBreached) continue;
                float dSq = (bp.transform.position - worldPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private int FindNearestUnlitFireIndex(Vector3 worldPos)
        {
            int bestIdx = -1;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < FireNodes.Count; i++)
            {
                var fn = FireNodes[i];
                if (fn == null || fn.IsBurning) continue;
                float dSq = (fn.transform.position - worldPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        public bool ApplyHullDamage(float amount, DamageType type = DamageType.Normal, bool canSpawnBreach = true)
        {
            if (_inTakeDamage || amount <= 0f) return false;
            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            if ((_sub != null && _sub.ShieldActive) ||
                (SubLiveMixin != null && (SubLiveMixin.shielded || SubLiveMixin.invincible)))
            {
                // Active Cyclops Shield absorbs 100% hull impact / creature damage
                return false;
            }

            _inTakeDamage = true;
            try
            {
                InitializeLiveMixin();
                float before = SubLiveMixin.health;
                SubLiveMixin.health = Mathf.Max(0f, SubLiveMixin.health - amount);

                if (canSpawnBreach && amount >= 60f)
                {
                    SpawnHullBreach(-1);
                }

                if (Time.time - _lastDamageAlertTime > 4.0f)
                {
                    _lastDamageAlertTime = Time.time;
                    if (HealthPercent <= 0.25f)
                        _sub?.PlayVoiceAlert(AlfaVoiceAlert.HullCritical);
                    else
                        _sub?.PlayVoiceAlert(AlfaVoiceAlert.HullDamage);
                }

                if (SubLiveMixin.health <= 0.01f && !IsAbandonShipActive)
                {
                    TriggerAbandonShip();
                }

                OnHullDamaged?.Invoke(amount, type);
                OnDamageStateChanged?.Invoke();
                return SubLiveMixin.health < before;
            }
            finally
            {
                _inTakeDamage = false;
            }
        }

        public void RepairHull(float amount)
        {
            InitializeLiveMixin();
            SubLiveMixin.health = Mathf.Min(MaxHullHealth, SubLiveMixin.health + Mathf.Max(0f, amount));
            if (SubLiveMixin.health > 0f && IsAbandonShipActive)
            {
                IsAbandonShipActive = false;
                _sub?.ApplyLightingState();
            }
            OnDamageStateChanged?.Invoke();
        }

        public AlfaHullBreachPoint SpawnHullBreach(int index = -1)
        {
            InitializeDamageAndFireNodes();
            if (BreachPoints.Count == 0) return null;

            AlfaHullBreachPoint target = null;
            if (index >= 0 && index < BreachPoints.Count)
            {
                target = BreachPoints[index];
            }
            else
            {
                // Pick first unbreached point
                for (int i = 0; i < BreachPoints.Count; i++)
                {
                    if (!BreachPoints[i].IsBreached)
                    {
                        target = BreachPoints[i];
                        break;
                    }
                }
            }

            if (target != null && !target.IsBreached)
            {
                target.SetBreached(true);
                OnDamageStateChanged?.Invoke();
            }
            return target;
        }

        public bool RepairAllBreaches()
        {
            bool any = false;
            for (int i = 0; i < BreachPoints.Count; i++)
            {
                if (BreachPoints[i] != null && BreachPoints[i].IsBreached)
                {
                    BreachPoints[i].SetBreached(false);
                    any = true;
                }
            }
            if (any)
            {
                RepairHull(MaxHullHealth);
                OnDamageStateChanged?.Invoke();
            }
            return any;
        }

        internal void OnBreachSealed(AlfaHullBreachPoint bp)
        {
            RepairHull(350f);
            OnDamageStateChanged?.Invoke();
        }

        public AlfaInteriorFireNode SpawnInteriorFire(int zoneIndex = -1)
        {
            InitializeDamageAndFireNodes();
            if (FireNodes.Count == 0) return null;

            AlfaInteriorFireNode target = null;
            if (zoneIndex >= 0 && zoneIndex < FireNodes.Count)
            {
                target = FireNodes[zoneIndex];
            }
            else
            {
                for (int i = 0; i < FireNodes.Count; i++)
                {
                    if (!FireNodes[i].IsBurning)
                    {
                        target = FireNodes[i];
                        break;
                    }
                }
            }

            if (target != null && !target.IsBurning)
            {
                target.SetBurning(true);
                _sub?.PlayVoiceAlert(AlfaVoiceAlert.FireDetected, true);
                OnDamageStateChanged?.Invoke();
            }
            return target;
        }

        public bool ExtinguishFire(int index)
        {
            if (index < 0 || index >= FireNodes.Count) return false;
            var node = FireNodes[index];
            if (node == null || !node.IsBurning) return false;
            node.SetBurning(false);
            OnFireExtinguished(node);
            return true;
        }

        public int ExtinguishAllFires()
        {
            int count = 0;
            for (int i = 0; i < FireNodes.Count; i++)
            {
                if (FireNodes[i] != null && FireNodes[i].IsBurning)
                {
                    FireNodes[i].SetBurning(false);
                    count++;
                }
            }
            if (count > 0)
            {
                _sub?.PlayVoiceAlert(AlfaVoiceAlert.FireExtinguished, true);
                OnDamageStateChanged?.Invoke();
            }
            return count;
        }

        internal void OnFireExtinguished(AlfaInteriorFireNode node)
        {
            if (ActiveFireCount == 0)
            {
                _sub?.PlayVoiceAlert(AlfaVoiceAlert.FireExtinguished);
            }
            OnDamageStateChanged?.Invoke();
        }

        private readonly List<ParticleSystem> _suppressionFoamJets = new List<ParticleSystem>();

        private void EnsureSuppressionFoamJets()
        {
            if (_suppressionFoamJets.Count > 0) return;

            Transform root = transform.Find("Alfa_SuppressionFoamJets");
            if (root == null)
            {
                var go = new GameObject("Alfa_SuppressionFoamJets");
                go.transform.SetParent(transform, false);
                root = go.transform;
            }

            // IA2-111: 4 pressurized ceiling sprinkler nozzles spraying crisp cool-white Halon/CO2 mist inward-downward into Reactor compartment!
            var jetSpecs = new (Vector3 pos, Vector3 aimTarget)[]
            {
                (new Vector3( 1.72f, 2.28f, -14.55f), new Vector3( 0.45f, -0.35f, -15.65f)),
                (new Vector3(-1.72f, 2.28f, -14.55f), new Vector3(-0.45f, -0.35f, -15.65f)),
                (new Vector3( 1.72f, 2.28f, -17.35f), new Vector3( 0.45f, -0.35f, -16.25f)),
                (new Vector3(-1.72f, 2.28f, -17.35f), new Vector3(-0.45f, -0.35f, -16.25f))
            };

            if (_sharedHalonFoamMat == null)
            {
                _sharedHalonFoamMat = AlfaSubController.CreateSafeParticleMaterial(
                    "Alfa_HalonCO2Foam_Mat", new Color(0.90f, 0.96f, 1.0f, 0.46f), false);
            }
            Material foamMat = _sharedHalonFoamMat;

            for (int i = 0; i < jetSpecs.Length; i++)
            {
                var jetGo = new GameObject($"HalonSuppressionJet_{i + 1}");
                jetGo.transform.SetParent(root, false);
                jetGo.transform.localPosition = jetSpecs[i].pos;
                Vector3 localDir = (jetSpecs[i].aimTarget - jetSpecs[i].pos).normalized;
                jetGo.transform.localRotation = Quaternion.LookRotation(localDir, Vector3.up);

                var ps = jetGo.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.loop = false;
                main.duration = 4.5f;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.85f, 1.35f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(2.2f, 3.4f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.14f, 0.34f);
                main.startColor = new ParticleSystem.MinMaxGradient(
                    new Color(0.92f, 0.97f, 1.0f, 0.55f),
                    new Color(0.80f, 0.92f, 0.98f, 0.40f));
                main.gravityModifier = 0.14f;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;

                var em = ps.emission;
                em.rateOverTime = 42f;
                var sh = ps.shape;
                sh.shapeType = ParticleSystemShapeType.Cone;
                sh.angle = 13f;
                sh.radius = 0.06f;

                var sizeOverLife = ps.sizeOverLifetime;
                sizeOverLife.enabled = true;
                sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.45f, 1f, 2.15f));

                var colOverLife = ps.colorOverLifetime;
                colOverLife.enabled = true;
                var grad = new Gradient();
                grad.SetKeys(
                    new[] { new GradientColorKey(new Color(0.95f, 0.98f, 1.0f), 0f), new GradientColorKey(new Color(0.84f, 0.94f, 1.0f), 1f) },
                    new[] { new GradientAlphaKey(0.62f, 0f), new GradientAlphaKey(0.45f, 0.55f), new GradientAlphaKey(0f, 1f) });
                colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

                var psr = jetGo.GetComponent<ParticleSystemRenderer>();
                if (psr != null) psr.sharedMaterial = foamMat;
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                _suppressionFoamJets.Add(ps);
            }
        }

        public void StopSuppressionFoamJets()
        {
            for (int i = 0; i < _suppressionFoamJets.Count; i++)
            {
                if (_suppressionFoamJets[i] != null)
                {
                    _suppressionFoamJets[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    _suppressionFoamJets[i].Clear(true);
                }
            }
        }

        /// <summary>
        /// Cyclops Fire Suppression Pull-Lever trigger: extinguishes all interior fires with pressurized cool-white Halon/CO2 mist jets.
        /// </summary>
        public bool TriggerFireSuppression(bool bypassUpgradeCheck = false)
        {
            TriggerLeverPullAnimation();
            if (!bypassUpgradeCheck && !FireSuppressionInstalled)
            {
                try { ErrorMessage.AddMessage(AlfaLoc.Pick("[ALFA-705] Fire Suppression Upgrade Module not installed.", "[阿尔法-705] 未安装全舰气体灭火升级模块。", "[АЛЬФА-705] Модуль пожаротушения не установлен.")); } catch { }
                return false;
            }
            if (!bypassUpgradeCheck && Time.time - LastFireSuppressionTime < FireSuppressionCooldown)
            {
                return false;
            }

            LastFireSuppressionTime = Time.time;
            int extinguished = ExtinguishAllFires();
            EnsureSuppressionFoamJets();
            for (int i = 0; i < _suppressionFoamJets.Count; i++)
            {
                if (_suppressionFoamJets[i] != null)
                {
                    _suppressionFoamJets[i].Clear(true);
                    _suppressionFoamJets[i].Play(true);
                }
            }
            AlfaSubController.PlayFmodEventOneShot("event:/sub/cyclops/fire_suppression", transform.position, 1.0f);
            try
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick(
                    $"[ALFA-705] Fire Suppression engaged ({extinguished} fires extinguished).",
                    $"[阿尔法-705] 全舰惰性气体灭火已喷射（扑灭 {extinguished} 处火情）。", $"[АЛЬФА-705] Система пожаротушения сработала. Потушено очагов: {extinguished}."));
            }
            catch { }
            return true;
        }

        public void TriggerAbandonShip()
        {
            IsAbandonShipActive = true;
            AbandonShipCountdown = 15f;
            _sub?.ApplyLightingState();
            _sub?.PlayVoiceAlert(AlfaVoiceAlert.AbandonShip, true);
            OnDamageStateChanged?.Invoke();
        }

        /// <summary>
        /// Cleanly resets hull HP, seals all breaches, extinguishes all fires, and aborts Abandon Ship.
        /// </summary>
        public void ResetHullAndAbortAbandonShip()
        {
            IsAbandonShipActive = false;
            AbandonShipCountdown = 0f;
            RepairAllBreaches();
            ExtinguishAllFires();
            StopSuppressionFoamJets();
            InitializeLiveMixin();
            SubLiveMixin.health = MaxHullHealth;
            _sub?.ApplyLightingState();
            OnDamageStateChanged?.Invoke();
        }

        public List<int> GetActiveBreachIndices()
        {
            var list = new List<int>();
            for (int i = 0; i < BreachPoints.Count; i++)
                if (BreachPoints[i] != null && BreachPoints[i].IsBreached) list.Add(i);
            return list;
        }

        public void RestoreBreachIndices(IEnumerable<int> indices)
        {
            RepairAllBreaches();
            if (indices == null) return;
            foreach (int idx in indices)
            {
                if (idx >= 0 && idx < BreachPoints.Count)
                    BreachPoints[idx].SetBreached(true);
            }
            OnDamageStateChanged?.Invoke();
        }

        private void OnDestroy()
        {
            if (_sharedHalonFoamMat != null)
            {
                Destroy(_sharedHalonFoamMat);
                _sharedHalonFoamMat = null;
            }
            if (_fireLeverHandleMat != null)
            {
                Destroy(_fireLeverHandleMat);
                _fireLeverHandleMat = null;
            }
        }
    }
}
