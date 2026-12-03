using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Nautilus.Utility;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    /// <summary>
    /// Root rig component attached to every Project 705 Alfa-Class Submarine instance.
    /// Exposes all core Subnautica components, articulated <c>Pivot_*</c> transforms, named mounts,
    /// hero renderers, light rigs, audio sources, and live visual control helpers for
    /// <c>Core\*.cs</c> and <c>Modules\*.cs</c>.
    /// </summary>
    public class AlfaSubRig : MonoBehaviour
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
        private static readonly int GlowStrengthId = Shader.PropertyToID("_GlowStrength");
        private static readonly int GlowStrengthNightId = Shader.PropertyToID("_GlowStrengthNight");

        // Core Components
        public Transform ModelRoot;
        public Rigidbody Rigidbody;
        public WorldForces WorldForces;
        public LiveMixin LiveMixin;
        public SubRoot SubRoot;
        public RespawnPoint RespawnPoint;
        public PowerRelay PowerRelay;
        public SkyApplier SkyApplier;
        public PingInstance PingInstance;
        public Collider ExteriorCollider;
        [SerializeField] internal Collider[] ExteriorColliders = Array.Empty<Collider>();
        public Collider[] InteriorWalkColliders = Array.Empty<Collider>();
        public Collider InteriorDryTrigger;
        public Transform InteriorBuildRoot;

        // Articulated Pivots (exact Unity LH transforms from AlfaSubAssets.bin)
        public Transform PilotChairPivot;
        public Transform[] PumpJetRoots = new Transform[6];
        public Transform[] PumpJetNozzles = new Transform[6];
        public Transform[] PumpJetRotors = new Transform[6];
        public Transform TorpedoDrumLeft;
        public Transform TorpedoDrumRight;
        public Transform TorpedoMuzzleCapLeft;
        public Transform TorpedoMuzzleCapRight;
        public Transform LogisticsArmFwd;
        public Transform LogisticsArmAft;
        public Transform LogisticsArmFwdTurret;
        public Transform LogisticsArmAftTurret;
        public Transform PrawnOuterPetalLeft;
        public Transform PrawnOuterPetalRight;
        public Transform PrawnInnerBlastGate;
        public Transform ReactorTunnelVaultGate;
        public Transform AirlockC09FwdLeft;
        public Transform AirlockC09FwdRight;
        public Transform AirlockC09AftRight;

        // Hero Renderers
        public MeshRenderer ARDomeRenderer;
        public MeshRenderer BowGlassExteriorRenderer;
        public MeshRenderer BowGlassInteriorRenderer;
        public Renderer[] HullPrimaryRenderers = Array.Empty<Renderer>();
        public Renderer[] HullStripe1Renderers = Array.Empty<Renderer>();
        public Renderer[] HullStripe2Renderers = Array.Empty<Renderer>();
        public Renderer[] EmissiveCoveRenderers = Array.Empty<Renderer>();
        public Renderer[] SilentRunningAlertRenderers = Array.Empty<Renderer>();
        public Renderer[] BatteryGreenRenderers = Array.Empty<Renderer>();
        public Renderer[] CherenkovCoreRenderers = Array.Empty<Renderer>();
        public Renderer[] PumpJetPlasmaRenderers = Array.Empty<Renderer>();
        public Renderer[] HologramRenderers = Array.Empty<Renderer>();

        // Named Interactive / Camera / Spawn Mounts (Unity LH local space)
        public Transform CamDorsalMount;
        public Transform CamVentralMount;
        public Transform CamSternMount;
        public Transform ARCameraMount;
        public Transform ForwardAirlockMount;
        public Transform ForwardAirlockExteriorExit;
        public Transform ConningHatchExteriorExit;
        public Transform TorpedoMuzzleLeft;
        public Transform TorpedoMuzzleRight;
        public Transform DecoyDropMount;
        public Transform DecoyConsoleMount;
        public Transform ReactorCoreMount;
        public Transform UpgradeConsoleMount;
        public Transform PrawnDockCenter;
        public Transform PrawnDropEntryZone;
        public Transform ChuteTopHatchMount;
        public Transform ChuteBottomHatchMount;
        public Transform ChuteInteriorDoorMount;
        public Transform HoloPedestalMount;
        public Transform CustomizationTerminalMount;
        public Transform UpperHallCenterMount;
        public Transform WarehouseCenterMount;
        public Transform[] LadderMounts = Array.Empty<Transform>();
        public Transform[] DamagePointMounts = Array.Empty<Transform>();
        public Transform[] LockerSlotMounts = Array.Empty<Transform>();

        // Lights & Audio
        public Light[] Floodlights = Array.Empty<Light>();
        internal Renderer[] FloodlightBeamCones = Array.Empty<Renderer>();
        public Light[] InteriorLights = Array.Empty<Light>();
        public Light[] SilentRunningLights = Array.Empty<Light>();
        public Light ReactorCherenkovLight;
        public Light PrawnBayCausticLight;
        public AudioSource HornAudioSource;
        public AudioSource EngineAudioSource;
        public AudioSource AlarmAudioSource;

        // Runtime Lookup & Metrics
        public Dictionary<string, Transform> NamedNodes = new Dictionary<string, Transform>(StringComparer.Ordinal);
        internal Dictionary<string, Material> SharedMaterials = new Dictionary<string, Material>(StringComparer.Ordinal);
        internal bool SystemsAssembled;
        public int LoadedMeshCount;
        public int LoadedMaterialCount;
        public int MarmosetMaterialCount;
        public float AssetLoadSeconds;

        private bool _interiorLightsDesiredOn = true;
        private bool _silentRunningActive;
        private bool _playerIgnoringExterior;
        private Player _contactPlayer;
        internal readonly AlfaInteriorWorldContacts InteriorContacts = new AlfaInteriorWorldContacts();

        private void OnDisable()
        {
            InteriorContacts.Clear();
            _contactPlayer = null;
        }

        internal void InitializePlayerContacts(bool inside)
        {
            if (_contactPlayer != Player.main) SetExteriorCollisionWithPlayer(inside, force: true);
        }
        private Color[] _baseInteriorLightColors;
        private float[] _baseInteriorLightIntensities;

        internal void CacheBaseInteriorLighting()
        {
            if (InteriorLights == null) return;
            _baseInteriorLightColors = new Color[InteriorLights.Length];
            _baseInteriorLightIntensities = new float[InteriorLights.Length];
            for (int i = 0; i < InteriorLights.Length; i++)
            {
                if (InteriorLights[i] != null)
                {
                    _baseInteriorLightColors[i] = InteriorLights[i].color;
                    _baseInteriorLightIntensities[i] = InteriorLights[i].intensity;
                }
            }
        }

        public Transform FindNode(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (NamedNodes != null && NamedNodes.TryGetValue(name, out var tf) && tf != null)
            {
                return tf;
            }
            if (ModelRoot != null)
            {
                return FindChildRecursive(ModelRoot, name);
            }
            return null;
        }

        public Material GetSharedMaterial(string matName)
        {
            if (string.IsNullOrEmpty(matName) || SharedMaterials == null) return null;
            return SharedMaterials.TryGetValue(matName, out var mat) ? mat : null;
        }

        public void SetSilentRunningVisuals(bool enabled)
        {
            _silentRunningActive = enabled;
            if (_baseInteriorLightColors == null && InteriorLights != null && InteriorLights.Length > 0)
            {
                CacheBaseInteriorLighting();
            }

            Color crimsonLight = new Color(0.90f, 0.08f, 0.06f, 1f);
            if (InteriorLights != null)
            {
                for (int i = 0; i < InteriorLights.Length; i++)
                {
                    Light l = InteriorLights[i];
                    if (l == null) continue;
                    l.enabled = enabled || _interiorLightsDesiredOn;
                    if (enabled)
                    {
                        l.color = crimsonLight;
                        l.intensity = (_baseInteriorLightIntensities != null && i < _baseInteriorLightIntensities.Length)
                            ? _baseInteriorLightIntensities[i] * 1.15f
                            : 0.95f;
                    }
                    else if (_baseInteriorLightColors != null && i < _baseInteriorLightColors.Length)
                    {
                        l.color = _baseInteriorLightColors[i];
                        l.intensity = _baseInteriorLightIntensities[i];
                    }
                }
            }

            if (SilentRunningLights != null)
            {
                for (int i = 0; i < SilentRunningLights.Length; i++)
                {
                    if (SilentRunningLights[i] != null)
                    {
                        SilentRunningLights[i].enabled = enabled;
                    }
                }
            }

            // NEXT-17: Switch interior cove LEDs & alert strips cleanly between cozy warm-gold and deep crimson
            Material coveMat = GetSharedMaterial("MAT_Emissive_Interior_Cove");
            if (coveMat != null)
            {
                Color coveGlow = enabled ? new Color(0.88f, 0.08f, 0.06f, 1f) : new Color(1.00f, 0.87f, 0.66f, 1f);
                Color coveBase = enabled ? new Color(0.60f, 0.05f, 0.04f, 1f) : new Color(1.00f, 0.90f, 0.74f, 1f);
                if (coveMat.HasProperty(GlowColorId)) coveMat.SetColor(GlowColorId, coveGlow);
                if (coveMat.HasProperty(ColorId)) coveMat.SetColor(ColorId, coveBase);
                if (coveMat.HasProperty(GlowStrengthId)) coveMat.SetFloat(GlowStrengthId, enabled ? 1.45f : 0.80f);
                if (coveMat.HasProperty(GlowStrengthNightId)) coveMat.SetFloat(GlowStrengthNightId, enabled ? 1.65f : 0.90f);
            }

            Material alertMat = GetSharedMaterial("MAT_Emissive_SilentRunning_Red");
            if (alertMat != null)
            {
                if (enabled) alertMat.EnableKeyword("MARMO_EMISSION");
                else alertMat.DisableKeyword("MARMO_EMISSION");
                if (alertMat.HasProperty(GlowStrengthId)) alertMat.SetFloat(GlowStrengthId, enabled ? 2.0f : 0.0f);
                if (alertMat.HasProperty(GlowStrengthNightId)) alertMat.SetFloat(GlowStrengthNightId, enabled ? 2.2f : 0.0f);
            }

            // Switch standby AR dome texture when in Silent Running if not overwritten by live RT
            Material arMat = GetSharedMaterial("MAT_Emissive_AR_Dome");
            if (arMat != null && arMat.mainTexture is Texture2D)
            {
                string texDir = Path.Combine(AlfaPrefabBuilder.AssetRootDirectory, "textures_marmoset");
                string targetTexName = enabled ? "ui_ar_dome_standby_red.png" : "ui_ar_dome_standby_cyan.png";
                var tex = AlfaMaterialApplier.LoadTextureCached(Path.Combine(texDir, targetTexName));
                if (tex != null)
                {
                    arMat.mainTexture = tex;
                    if (arMat.HasProperty("_Illum")) arMat.SetTexture("_Illum", tex);
                }
            }
        }

        public void SetFloodlightsEnabled(bool enabled)
        {
            if (Floodlights != null)
            {
                for (int i = 0; i < Floodlights.Length; i++)
                {
                    if (Floodlights[i] != null) Floodlights[i].enabled = enabled;
                }
            }

            if (FloodlightBeamCones != null)
            {
                for (int i = 0; i < FloodlightBeamCones.Length; i++)
                {
                    if (FloodlightBeamCones[i] != null) FloodlightBeamCones[i].enabled = enabled;
                }
            }

            Material flMat = GetSharedMaterial("MAT_Emissive_Floodlight");
            if (flMat != null)
            {
                if (flMat.HasProperty(GlowStrengthId)) flMat.SetFloat(GlowStrengthId, enabled ? 2.8f : 0.20f);
                if (flMat.HasProperty(GlowStrengthNightId)) flMat.SetFloat(GlowStrengthNightId, enabled ? 3.2f : 0.25f);
            }
        }

        public void SetInteriorLightsEnabled(bool enabled)
        {
            _interiorLightsDesiredOn = enabled;
            if (!_silentRunningActive && InteriorLights != null)
            {
                for (int i = 0; i < InteriorLights.Length; i++)
                {
                    if (InteriorLights[i] != null) InteriorLights[i].enabled = enabled;
                }
            }
        }

        public void SetBatteryGlowLevel(float normalizedCharge)
        {
            float t = Mathf.Clamp01(normalizedCharge);
            Material batMat = GetSharedMaterial("MAT_Emissive_Battery_Green");
            if (batMat == null) return;

            Color low = new Color(0.85f, 0.12f, 0.06f, 1f);
            Color mid = new Color(0.88f, 0.64f, 0.08f, 1f);
            Color high = new Color(0.03f, 0.86f, 0.35f, 1f);
            Color col = t < 0.5f ? Color.Lerp(low, mid, t * 2f) : Color.Lerp(mid, high, (t - 0.5f) * 2f);

            // #174-2: Halved 4680 battery glow strength for refined deep-emerald industrial look
            if (batMat.HasProperty(GlowColorId)) batMat.SetColor(GlowColorId, col);
            if (batMat.HasProperty(ColorId)) batMat.SetColor(ColorId, col * 0.55f);
            if (batMat.HasProperty(GlowStrengthId)) batMat.SetFloat(GlowStrengthId, Mathf.Lerp(0.18f, 0.80f, t));
            if (batMat.HasProperty(GlowStrengthNightId)) batMat.SetFloat(GlowStrengthNightId, Mathf.Lerp(0.22f, 0.90f, t));
        }

        public void SetHullColors(Color primary, Color stripe1, Color stripe2, Color nameColor)
        {
            Material mPrimary = GetSharedMaterial("MAT_Alterra_Hull_White");
            if (mPrimary != null && mPrimary.HasProperty(ColorId)) mPrimary.SetColor(ColorId, primary);

            Material mStripe1 = GetSharedMaterial("MAT_Alterra_Navy");
            if (mStripe1 != null && mStripe1.HasProperty(ColorId)) mStripe1.SetColor(ColorId, stripe1);

            Material mStripe2 = GetSharedMaterial("MAT_Alterra_Safety_Orange");
            if (mStripe2 != null && mStripe2.HasProperty(ColorId)) mStripe2.SetColor(ColorId, stripe2);

            Material mName = GetSharedMaterial("MAT_Decal_ALFA705");
            if (mName != null && mName.HasProperty(ColorId)) mName.SetColor(ColorId, nameColor);
        }

        // P0-10 (#543): Include Player.mainCollider + groundMotor.CharacterController + optional force re-apply
        // so Prawn undock, airlock transit & re-boarding NEVER allow Exterior_Collider to catapult the player!
        public void SetExteriorCollisionWithPlayer(bool ignorePlayer, bool force = false)
        {
            if (Player.main == null) return;
            if (!force && _contactPlayer == Player.main && _playerIgnoringExterior == ignorePlayer) return;

            var playerColSet = new HashSet<Collider>();
            var childCols = Player.main.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < childCols.Length; i++)
            {
                if (childCols[i] != null) playerColSet.Add(childCols[i]);
            }
            if (Player.mainCollider != null) playerColSet.Add(Player.mainCollider);
            if (Player.main.groundMotor != null)
            {
                var cc = Player.main.groundMotor.GetComponent<CharacterController>();
                if (cc != null) playerColSet.Add(cc);
            }

            Collider[] extList = (ExteriorColliders != null && ExteriorColliders.Length > 0)
                ? ExteriorColliders
                : (ExteriorCollider != null ? new[] { ExteriorCollider } : Array.Empty<Collider>());

            for (int e = 0; e < extList.Length; e++)
            {
                Collider ext = extList[e];
                if (ext == null) continue;
                foreach (var pCol in playerColSet)
                {
                    if (pCol != null && pCol != ext)
                    {
                        Physics.IgnoreCollision(ext, pCol, ignorePlayer);
                    }
                }
            }
            InteriorContacts.SetPlayerOutside(this, playerColSet, !ignorePlayer);
            _playerIgnoringExterior = ignorePlayer;
            _contactPlayer = Player.main;
        }

        private static Transform FindChildRecursive(Transform parent, string name)
        {
            if (parent.name == name) return parent;
            for (int i = 0; i < parent.childCount; i++)
            {
                var found = FindChildRecursive(parent.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }
    }

    /// <summary>
    /// Assembles the complete playable Project 705 Alfa-Class Submarine <c>GameObject</c> prefab:
    /// binary mesh hierarchy, native <c>MarmosetUBER</c> &amp; vanilla Cyclops glass materials,
    /// <c>Rigidbody</c>, <c>WorldForces</c>, <c>LiveMixin</c>, <c>SubRoot</c>-compatible dry interior
    /// &amp; power bus, Habitat Builder floor support, lighting rigs, audio emitters, and <c>AlfaSubRig</c>.
    /// </summary>
    public static class AlfaPrefabBuilder
    {
        private static string _cachedAssetRoot;

        /// <summary>
        /// Invoked whenever a submarine prefab or live instance has finished assembling its <c>AlfaSubRig</c>.
        /// <c>Plugin.cs</c> subscribes to attach all <c>Core\*.cs</c> and <c>Modules\*.cs</c> controllers cleanly.
        /// </summary>
        public static Action<GameObject, AlfaSubRig> OnSubmarineInstanceAssembled;

        public static string AssetRootDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(_cachedAssetRoot) && Directory.Exists(_cachedAssetRoot))
                {
                    return _cachedAssetRoot;
                }

                string dllDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;
                string[] candidates =
                {
                    dllDir,
                    Path.Combine(dllDir, "Assets"),
                    Path.Combine(dllDir, "assets_ready"),
                    @"C:\gemini2\AlfaSubMod_Next\unity\assets_ready"
                };

                for (int i = 0; i < candidates.Length; i++)
                {
                    if (!string.IsNullOrEmpty(candidates[i]) &&
                        File.Exists(Path.Combine(candidates[i], "AlfaSubAssets.bin")))
                    {
                        _cachedAssetRoot = candidates[i];
                        return _cachedAssetRoot;
                    }
                }

                _cachedAssetRoot = dllDir;
                return _cachedAssetRoot;
            }
        }

        /// <summary>
        /// Triggers <see cref="AlfaPrefabBuilder.OnSubmarineInstanceAssembled"/> once on the first
        /// active <c>OnEnable()</c> for Nautilus-cloned prefabs so controllers never call
        /// <c>StartCoroutine</c> while the submarine GameObject is inactive.
        /// </summary>
        private sealed class AlfaDeferredAssembler : MonoBehaviour
        {
            private void OnEnable()
            {
                var rig = GetComponent<AlfaSubRig>();
                if (rig == null || rig.SystemsAssembled) return;
                rig.SystemsAssembled = true;
                try
                {
                    OnSubmarineInstanceAssembled?.Invoke(gameObject, rig);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[AlfaPrefabBuilder] Deferred OnSubmarineInstanceAssembled error: {ex}");
                }
            }
        }

        private static GameObject _subDamageSoundsTemplate;
        private static GameObject _powerPreviewTemplate;
        private static GameObject _powerFxTemplate;

        private static GameObject GetOrCreateSubDamageSoundsTemplate()
        {
            if (_subDamageSoundsTemplate != null) return _subDamageSoundsTemplate;
            var go = new GameObject("Alfa_SubDamageSoundsTemplate");
            go.SetActive(false);
            go.hideFlags = HideFlags.HideAndDontSave;
            var sds = go.AddComponent<SubDamageSounds>();
            sds.distFromPlayer = 40f;
            sds.subStrengthLightDamageLimit = 0.7f;
            sds.subStrengthMediumDamageLimit = 0.35f;
            _subDamageSoundsTemplate = go;
            return go;
        }

        private static GameObject GetOrCreatePowerPreviewTemplate()
        {
            if (_powerPreviewTemplate != null) return _powerPreviewTemplate;
            var go = new GameObject("Alfa_PowerPreviewTemplate");
            go.SetActive(false);
            go.hideFlags = HideFlags.HideAndDontSave;
            _powerPreviewTemplate = go;
            return go;
        }

        private static GameObject GetOrCreatePowerFxTemplate()
        {
            if (_powerFxTemplate != null) return _powerFxTemplate;
            var go = new GameObject("Alfa_PowerFXTemplate");
            go.SetActive(false);
            go.hideFlags = HideFlags.HideAndDontSave;
            _powerFxTemplate = go;
            return go;
        }

        public static IEnumerator BuildPrefabAsync(IOut<GameObject> result)
        {
            // Wait briefly for Nautilus MaterialUtils glass materials if initializing at scene startup
            float waited = 0f;
            while (!MaterialUtils.IsReady && waited < 3.0f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            GameObject prefab = BuildSubmarineInternal(null, null, active: false);
            result.Set(prefab);
        }

        public static GameObject BuildPrefabSync(bool active = false)
        {
            return BuildSubmarineInternal(null, null, active);
        }

        internal static GameObject BuildSubmarineInternal(Vector3? worldPosition, Quaternion? worldRotation, bool active)
        {
            var root = new GameObject("AlfaSubmarine");
            root.SetActive(false);
            if (worldPosition.HasValue) root.transform.position = worldPosition.Value;
            if (worldRotation.HasValue) root.transform.rotation = worldRotation.Value;

            // 1. Core Subnautica Identity & World Entity components
            PrefabUtils.AddBasicComponents(
                root,
                AlfaSubCraftable.ClassId,
                AlfaSubCraftable.TechType != TechType.None ? AlfaSubCraftable.TechType : TechType.Cyclops,
                LargeWorldEntity.CellLevel.Global);

            // 2. Load 60m binary model hierarchy (466 meshes, 29 pivots, compound Exterior_Collider, walkable decks)
            string assetRoot = AssetRootDirectory;
            var loaded = AlfaAssetLoader.InstantiateModelHierarchy(root.transform, assetRoot);

            // 3. Apply native MarmosetUBER + vanilla Cyclops glass + all 12 4K decals + SkyApplier
            var matResult = AlfaMaterialApplier.ApplyAllMaterials(root, loaded.RendererMaterialNames, assetRoot);

            // 4. Physics: Rigidbody + WorldForces (buoyant neutral underwater balance)
            var rb = root.AddComponent<Rigidbody>();
            rb.mass = 24000f;
            rb.drag = 1.15f;
            rb.angularDrag = 2.4f;
            rb.useGravity = false;
            rb.isKinematic = false;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

            var wf = root.AddComponent<WorldForces>();
            wf.useRigidbody = rb;
            wf.handleGravity = true;
            wf.underwaterGravity = 0f;
            wf.aboveWaterGravity = 9.81f;
            wf.handleDrag = true;
            wf.underwaterDrag = 1.1f;
            wf.aboveWaterDrag = 0.25f;
            wf.waterDepth = 0f;

            // 5. LiveMixin (3500 HP hull integrity, weldable externally)
            var live = root.AddComponent<LiveMixin>();
            var liveData = ScriptableObject.CreateInstance<LiveMixinData>();
            liveData.name = "AlfaSubmarine_LiveMixinData";
            liveData.maxHealth = 3500f;
            liveData.weldable = true;
            liveData.knifeable = false;
            liveData.destroyOnDeath = false;
            liveData.passDamageDataOnDeath = true;
            liveData.broadcastKillOnDeath = true;
            liveData.invincibleInCreative = true;
            live.data = liveData;
            live.health = 3500f;

            // 6. Power Bus (PowerRelay + internal PowerSource + non-null preview/FX templates so PowerRelay.Start() has 0 exceptions)
            var powerSource = root.AddComponent<PowerSource>();
            powerSource.maxPower = 12000f;
            powerSource.power = 12000f;

            var powerFx = root.AddComponent<PowerFX>();
            powerFx.vfxPrefab = GetOrCreatePowerFxTemplate();
            powerFx.attachPoint = root.transform;
            powerFx.vfxVisible = false;

            var powerRelay = root.AddComponent<PowerRelay>();
            powerRelay.internalPowerSource = powerSource;
            powerRelay.dontConnectToRelays = true;
            powerRelay.powerFX = powerFx;
            powerRelay.powerSystemPreviewPrefab = GetOrCreatePowerPreviewTemplate();
            powerRelay.powerPreview = powerRelay.powerSystemPreviewPrefab;
            powerSource.connectedRelay = powerRelay;

            // 7. SubRoot-compatible infrastructure (with non-null subDamageSoundsPrefab so SubRoot.Awake() has 0 exceptions!)
            var oxygenMgr = root.AddComponent<OxygenManager>();

            var lightCtrl = root.AddComponent<LightingController>();
            lightCtrl.skies = Array.Empty<LightingController.MultiStatesSky>();
            lightCtrl.lights = Array.Empty<MultiStatesLight>();

            var behaviourLod = root.AddComponent<BehaviourLOD>();
            behaviourLod.visibilityRendererRoot = loaded.ModelRoot;
            behaviourLod.veryCloseThreshold = 60f;
            behaviourLod.closeThreshold = 140f;
            behaviourLod.farThreshold = 320f;

            var impactDmg = root.AddComponent<DealDamageOnImpact>();
            impactDmg.damageBases = false;
            impactDmg.allowDamageToPlayer = false;
            impactDmg.speedMinimumForDamage = 5f;
            impactDmg.speedMinimumForSelfDamage = 8f;
            impactDmg.minimumMassForDamage = 500f;

            var centerOfMassTf = CreateMount(root.transform, "CenterOfMass", new Vector3(0f, -0.45f, 0f));
            var subAxisTf = CreateMount(root.transform, "SubAxis", Vector3.zero);
            var modulesRootTf = CreateMount(root.transform, "InteriorBuildRoot", Vector3.zero);
            var insideSoundsGo = new GameObject("InsideSoundsRoot");
            insideSoundsGo.transform.SetParent(root.transform, false);
            var outsideSoundsGo = new GameObject("OutsideSoundsRoot");
            outsideSoundsGo.transform.SetParent(root.transform, false);

            // Safe interior death-respawn point on Upper Crew Hall center spine (Y=+1.45m waist -> boots +0.14m above +0.06m deck, clear of Z=8.0m bulkhead seal!)
            var respawnGo = new GameObject("RespawnPoint");
            respawnGo.transform.SetParent(root.transform, false);
            respawnGo.transform.localPosition = new Vector3(0f, 1.45f, 6.50f);
            var respawnPoint = respawnGo.AddComponent<RespawnPoint>();

            var subRoot = root.AddComponent<SubRoot>();
            subRoot.isCyclops = true;
            subRoot.isBase = false;
            subRoot.rb = rb;
            subRoot.rigidbody = rb;
            subRoot.worldForces = wf;
            subRoot.live = live;
            subRoot.powerRelay = powerRelay;
            subRoot.oxygenMgr = oxygenMgr;
            subRoot.lightControl = lightCtrl;
            subRoot.LOD = behaviourLod;
            subRoot.dmg = impactDmg;
            subRoot.centerOfMass = centerOfMassTf;
            subRoot.subAxis = subAxisTf;
            subRoot.modulesRoot = modulesRootTf;
            subRoot.insideSoundsRoot = insideSoundsGo;
            subRoot.outsideSoundsRoot = outsideSoundsGo;
            subRoot.subDamageSoundsPrefab = GetOrCreateSubDamageSoundsTemplate();
            subRoot.subName = "ALFA-705";
            subRoot.subColors = new Vector3[4];
            subRoot.dimFloodlightsOnEnter = Array.Empty<VFXVolumetricLight>();
            subRoot.targetingTechTypeExcludeList = new List<TechType>();
            subRoot.subLightsOn = true;

            // 8. Map Ping (Cyclops beacon icon so player can always locate their 60m flagship)
            var ping = root.AddComponent<PingInstance>();
            ping.origin = root.transform;
            ping.pingType = PingType.Cyclops;
            ping.displayPingInManager = true;
            ping.visible = true;
            ping.SetLabel("ALFA-705 Submarine");

            // 9. Populate AlfaSubRig component (canonical interface contract!)
            var rig = root.AddComponent<AlfaSubRig>();
            rig.ModelRoot = loaded.ModelRoot.transform;
            rig.Rigidbody = rb;
            rig.WorldForces = wf;
            rig.LiveMixin = live;
            rig.SubRoot = subRoot;
            rig.RespawnPoint = respawnPoint;
            rig.PowerRelay = powerRelay;
            rig.SkyApplier = matResult.SkyApplier;
            rig.PingInstance = ping;
            rig.ExteriorCollider = loaded.ExteriorCollider;
            rig.ExteriorColliders = loaded.ExteriorColliders ?? Array.Empty<Collider>();
            rig.InteriorWalkColliders = loaded.InteriorWalkColliders;
            rig.InteriorDryTrigger = loaded.InteriorDryTrigger;
            rig.InteriorBuildRoot = modulesRootTf;
            rig.NamedNodes = loaded.NamedNodes;
            rig.SharedMaterials = matResult.SharedMaterials;
            rig.LoadedMeshCount = loaded.MeshCount;
            rig.LoadedMaterialCount = matResult.TotalMaterialCount;
            rig.MarmosetMaterialCount = matResult.MarmosetMaterialCount;
            rig.AssetLoadSeconds = loaded.LoadSeconds;

            WireArticulatedPivots(rig);
            WireHeroRenderers(rig, loaded.RendererMaterialNames);
            BuildNamedMounts(rig, root.transform);
            BuildLightRigs(rig, root.transform);
            BuildAudioSources(rig, root.transform);
            BuildConstructorBotPaths(root.transform);

            subRoot.entranceHatch = rig.ForwardAirlockMount != null ? rig.ForwardAirlockMount.gameObject : root;
            subRoot.seamothLaunchBay = rig.PrawnDockCenter != null ? rig.PrawnDockCenter.gameObject : root;

            if (active)
            {
                // Activate FIRST so SubRoot.Awake() runs cleanly and every attached controller can safely StartCoroutine()!
                root.SetActive(true);
                rig.SystemsAssembled = true;
                try
                {
                    OnSubmarineInstanceAssembled?.Invoke(root, rig);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[AlfaPrefabBuilder] Exception in OnSubmarineInstanceAssembled: {ex}");
                }
            }
            else
            {
                // For inactive Nautilus prefab templates, defer controller assembly until first active OnEnable()
                root.AddComponent<AlfaDeferredAssembler>();
            }

            return root;
        }

        private static void WireArticulatedPivots(AlfaSubRig rig)
        {
            rig.PilotChairPivot = rig.FindNode("Pivot_Pilot_Chair_Elevating");

            for (int i = 0; i < 6; i++)
            {
                string idx = (i + 1).ToString("D2");
                Transform podRoot = rig.FindNode($"Pivot_PumpJet_Pod_{idx}") ?? rig.FindNode($"Pivot_PumpJet_{idx}");
                rig.PumpJetRoots[i] = podRoot;
                rig.PumpJetNozzles[i] = FindDescendantEndingWith(podRoot, "_Nozzle") ?? rig.FindNode($"Pivot_PumpJet_{idx}_Nozzle");
                rig.PumpJetRotors[i] = FindDescendantEndingWith(podRoot, "_Rotor") ?? rig.FindNode($"Pivot_PumpJet_{idx}_Rotor");
            }

            rig.TorpedoDrumLeft = rig.FindNode("Pivot_Torpedo_Drum_L");
            rig.TorpedoDrumRight = rig.FindNode("Pivot_Torpedo_Drum_R");
            rig.TorpedoMuzzleCapLeft = rig.FindNode("Pivot_Torpedo_Muzzle_Cap_L");
            rig.TorpedoMuzzleCapRight = rig.FindNode("Pivot_Torpedo_Muzzle_Cap_R");

            rig.LogisticsArmFwd = rig.FindNode("Pivot_Logistics_Arm_Fwd");
            rig.LogisticsArmAft = rig.FindNode("Pivot_Logistics_Arm_Aft");
            rig.LogisticsArmFwdTurret = rig.FindNode("Pivot_Logistics_Arm_Fwd_Turret");
            rig.LogisticsArmAftTurret = rig.FindNode("Pivot_Logistics_Arm_Aft_Turret");

            rig.PrawnOuterPetalLeft = rig.FindNode("Pivot_Prawn_Drop_Hatch_Petal_L");
            rig.PrawnOuterPetalRight = rig.FindNode("Pivot_Prawn_Drop_Hatch_Petal_R");
            rig.PrawnInnerBlastGate = rig.FindNode("Pivot_Prawn_Inner_Blast_Gate");
            rig.ReactorTunnelVaultGate = rig.FindNode("Pivot_Reactor_Tunnel_Vault_Gate");
            rig.AirlockC09FwdLeft = rig.FindNode("Pivot_Airlock_C09_Fwd_L");
            rig.AirlockC09FwdRight = rig.FindNode("Pivot_Airlock_ReactorPrawn_Fwd");
            rig.AirlockC09AftRight = rig.FindNode("Pivot_Airlock_C09_Aft_R");
        }

        private static Transform FindDescendantEndingWith(Transform root, string suffix)
        {
            if (root == null) return null;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform c = root.GetChild(i);
                if (c.name.EndsWith(suffix, StringComparison.Ordinal)) return c;
                Transform nested = FindDescendantEndingWith(c, suffix);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void WireHeroRenderers(AlfaSubRig rig, Dictionary<Renderer, string[]> rendererMatNames)
        {
            var arTf = rig.FindNode("AR_Dome_Screen");
            if (arTf != null) rig.ARDomeRenderer = arTf.GetComponent<MeshRenderer>();

            var bowExtTf = rig.FindNode("BowGlass_Exterior");
            if (bowExtTf != null) rig.BowGlassExteriorRenderer = bowExtTf.GetComponent<MeshRenderer>();

            var bowIntTf = rig.FindNode("BowGlass_Interior");
            if (bowIntTf != null) rig.BowGlassInteriorRenderer = bowIntTf.GetComponent<MeshRenderer>();

            var primary = new List<Renderer>();
            var stripe1 = new List<Renderer>();
            var stripe2 = new List<Renderer>();
            var cove = new List<Renderer>();
            var silentRed = new List<Renderer>();
            var batGreen = new List<Renderer>();
            var cherenkov = new List<Renderer>();
            var plasma = new List<Renderer>();
            var holo = new List<Renderer>();

            foreach (var kv in rendererMatNames)
            {
                Renderer r = kv.Key;
                string[] mats = kv.Value;
                if (r == null || mats == null) continue;

                for (int i = 0; i < mats.Length; i++)
                {
                    switch (mats[i])
                    {
                        case "MAT_Alterra_Hull_White": primary.Add(r); break;
                        case "MAT_Alterra_Navy": stripe1.Add(r); break;
                        case "MAT_Alterra_Safety_Orange": stripe2.Add(r); break;
                        case "MAT_Emissive_Interior_Cove": cove.Add(r); break;
                        case "MAT_Emissive_SilentRunning_Red": silentRed.Add(r); break;
                        case "MAT_Emissive_Battery_Green": batGreen.Add(r); break;
                        case "MAT_Emissive_Cherenkov_Core": cherenkov.Add(r); break;
                        case "MAT_Emissive_PumpJet_Plasma": plasma.Add(r); break;
                        case "MAT_Emissive_Hologram_Blue":
                        case "MAT_Hologram_Sub_Core": holo.Add(r); break;
                    }
                }
            }

            rig.HullPrimaryRenderers = primary.ToArray();
            rig.HullStripe1Renderers = stripe1.ToArray();
            rig.HullStripe2Renderers = stripe2.ToArray();
            rig.EmissiveCoveRenderers = cove.ToArray();
            rig.SilentRunningAlertRenderers = silentRed.ToArray();
            rig.BatteryGreenRenderers = batGreen.ToArray();
            rig.CherenkovCoreRenderers = cherenkov.ToArray();
            rig.PumpJetPlasmaRenderers = plasma.ToArray();
            rig.HologramRenderers = holo.ToArray();
        }

        private static void BuildNamedMounts(AlfaSubRig rig, Transform root)
        {
            var mountsRoot = CreateMount(root, "Alfa_NamedMounts", Vector3.zero);

            // External Cameras & Bow AR Panoramic Camera (Unity LH: Z = 30 - X_b, Y = Z_b, X = Y_b)
            rig.CamDorsalMount = CreateMount(mountsRoot, "CamDorsalMount", new Vector3(0f, 5.25f, 11.2f));
            rig.CamVentralMount = CreateMount(mountsRoot, "CamVentralMount", new Vector3(0f, -4.35f, 3.0f));
            rig.CamSternMount = CreateMount(mountsRoot, "CamSternMount", new Vector3(0f, 4.25f, -26.0f), Quaternion.Euler(18f, 180f, 0f));
            rig.ARCameraMount = CreateMount(mountsRoot, "ARCameraMount", new Vector3(0f, 0.0f, 30.25f));

            // Entry/Exit Hatches & Airlock ([A2-07] ConningHatchExteriorExit aligned 1:1 with Z=+9.90m dorsal sail hatch!)
            rig.ForwardAirlockMount = CreateMount(mountsRoot, "ForwardAirlockMount", new Vector3(0f, -2.42f, 22.0f));
            rig.ForwardAirlockExteriorExit = CreateMount(mountsRoot, "ForwardAirlockExteriorExit", new Vector3(0f, -4.85f, 22.0f));
            rig.ConningHatchExteriorExit = CreateMount(mountsRoot, "ConningHatchExteriorExit", new Vector3(0f, 5.45f, 9.90f));

            // Bow Torpedo Muzzles & Decoy Launcher
            rig.TorpedoMuzzleLeft = CreateMount(mountsRoot, "TorpedoMuzzleLeft", new Vector3(2.80f, -1.30f, 27.9f));
            rig.TorpedoMuzzleRight = CreateMount(mountsRoot, "TorpedoMuzzleRight", new Vector3(-2.80f, -1.30f, 27.9f));
            rig.DecoyDropMount = CreateMount(mountsRoot, "DecoyDropMount", new Vector3(0f, -4.30f, 16.4f));
            rig.DecoyConsoleMount = CreateMount(mountsRoot, "DecoyConsoleMount", new Vector3(2.45f, 1.15f, 16.4f));

            // Nuclear Reactor, 8-Slot Upgrade Console, Prawn Spherical Bay
            rig.ReactorCoreMount = CreateMount(mountsRoot, "ReactorCoreMount", new Vector3(0f, -0.35f, -16.0f));
            rig.UpgradeConsoleMount = CreateMount(mountsRoot, "UpgradeConsoleMount", new Vector3(0.15f, -0.75f, -12.4f));
            rig.PrawnDockCenter = CreateMount(mountsRoot, "PrawnDockCenter", new Vector3(0f, -0.55f, -23.0f));
            rig.PrawnDropEntryZone = CreateMount(mountsRoot, "PrawnDropEntryZone", new Vector3(0f, -5.0f, -23.0f));

            // Transparent Vertical Dual-Hatch Pressurized Logistics Chute (X_b = 41.25 -> Z = -11.25)
            rig.ChuteTopHatchMount = CreateMount(mountsRoot, "ChuteTopHatchMount", new Vector3(0f, 4.10f, -11.25f));
            rig.ChuteBottomHatchMount = CreateMount(mountsRoot, "ChuteBottomHatchMount", new Vector3(0f, -4.10f, -11.25f));
            rig.ChuteInteriorDoorMount = CreateMount(mountsRoot, "ChuteInteriorDoorMount", new Vector3(0f, -1.25f, -10.55f));

            // Bridge Diagnostics, Customization Terminal & Main Hall Centers (IT14-03: CustomizationTerminalMount +8cm proud in front of Solid_TacticalConsole Z_front=18.96 -> 16/16 REAL-04 HIT!)
            rig.HoloPedestalMount = CreateMount(mountsRoot, "HoloPedestalMount", new Vector3(-2.75f, 1.45f, 19.75f));
            rig.CustomizationTerminalMount = CreateMount(mountsRoot, "CustomizationTerminalMount", new Vector3(2.02f, 1.25f, 19.04f));
            rig.UpperHallCenterMount = CreateMount(mountsRoot, "UpperHallCenterMount", new Vector3(0f, 1.25f, -2.0f));
            rig.WarehouseCenterMount = CreateMount(mountsRoot, "WarehouseCenterMount", new Vector3(0f, -1.25f, -2.0f));

            // 6 Vertical Ladders (5 inter-deck/compartment ladders + Conning Tower trunk ladder)
            rig.LadderMounts = new[]
            {
                CreateMount(mountsRoot, "Ladder_01_FwdBridge", new Vector3(-1.85f, -1.20f, 18.45f)),
                CreateMount(mountsRoot, "Ladder_02_MidFwd", new Vector3(+1.85f, -1.20f, 8.20f)),
                CreateMount(mountsRoot, "Ladder_03_AftWarehouse", new Vector3(-2.37f, -1.20f, -9.50f)),
                CreateMount(mountsRoot, "Ladder_04_ReactorBulkhead", new Vector3(-1.70f, -1.20f, -12.55f)),
                CreateMount(mountsRoot, "Ladder_05_PrawnCatwalk", new Vector3(0.00f, -1.78f, -24.76f)),
                CreateMount(mountsRoot, "Ladder_06_ConningTower", new Vector3(-0.52f, 2.00f, 9.70f)),
            };

            // 10 Exterior Hull Damage Weld Points (distributed bow-to-stern, port & starboard)
            rig.DamagePointMounts = new[]
            {
                CreateMount(mountsRoot, "DamagePoint_01_BowPort", new Vector3(3.65f, 0.50f, 22.0f)),
                CreateMount(mountsRoot, "DamagePoint_02_BowStbd", new Vector3(-3.65f, 0.50f, 22.0f)),
                CreateMount(mountsRoot, "DamagePoint_03_MidFwdPort", new Vector3(4.02f, 0.20f, 10.0f)),
                CreateMount(mountsRoot, "DamagePoint_04_MidFwdStbd", new Vector3(-4.02f, 0.20f, 10.0f)),
                CreateMount(mountsRoot, "DamagePoint_05_HallPort", new Vector3(4.02f, -0.40f, -2.0f)),
                CreateMount(mountsRoot, "DamagePoint_06_HallStbd", new Vector3(-4.02f, -0.40f, -2.0f)),
                CreateMount(mountsRoot, "DamagePoint_07_ReactorPort", new Vector3(3.92f, 0.00f, -15.5f)),
                CreateMount(mountsRoot, "DamagePoint_08_ReactorStbd", new Vector3(-3.92f, 0.00f, -15.5f)),
                CreateMount(mountsRoot, "DamagePoint_09_SailSide", new Vector3(1.68f, 4.20f, 8.0f)),
                CreateMount(mountsRoot, "DamagePoint_10_SternKeel", new Vector3(0.00f, -3.65f, -21.0f)),
            };

            // 28 Lower Warehouse Super-Deep Alterra Locker Mounts (14 Port + 14 Starboard along X_b=23.4..38.8 -> Z=+6.6..-8.8)
            var lockers = new Transform[28];
            for (int row = 0; row < 14; row++)
            {
                float z = 6.40f - row * 1.12f;
                lockers[row] = CreateMount(mountsRoot, $"LockerSlot_Port_{row + 1:D2}", new Vector3(1.55f, -1.25f, z), Quaternion.Euler(0f, -90f, 0f));
                lockers[row + 14] = CreateMount(mountsRoot, $"LockerSlot_Stbd_{row + 1:D2}", new Vector3(-1.55f, -1.25f, z), Quaternion.Euler(0f, 90f, 0f));
            }
            rig.LockerSlotMounts = lockers;
        }

        private static void BuildLightRigs(AlfaSubRig rig, Transform root)
        {
            var lightsRoot = CreateMount(root, "Alfa_LightsRig", Vector3.zero);

            // 1. Twin High-Lumen Bow Cheek Floodlights (exact V4 lens coordinates X_b=3.56, Y_b=±3.17, Z_b=1.35)
            Light AddSpot(string name, Vector3 pos, Quaternion rot, Color col, float intensity, float range, float angle)
            {
                var go = new GameObject(name);
                go.transform.SetParent(lightsRoot, false);
                go.transform.localPosition = pos;
                go.transform.localRotation = rot;
                var l = go.AddComponent<Light>();
                l.type = LightType.Spot;
                l.color = col;
                l.intensity = intensity;
                l.range = range;
                l.spotAngle = angle;
                l.shadows = LightShadows.None;
                return l;
            }

            Light AddPoint(string name, Vector3 pos, Color col, float intensity, float range, bool enabledByDefault = true)
            {
                var go = new GameObject(name);
                go.transform.SetParent(lightsRoot, false);
                go.transform.localPosition = pos;
                var l = go.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = col;
                l.intensity = intensity;
                l.range = range;
                l.shadows = LightShadows.None;
                l.enabled = enabledByDefault;
                return l;
            }

            // USER-FIX-34 + GI1-10: Aligned cleanly to recessed LED lens center tucked INSIDE white bow cheek fairing hood,
            // angled +5° outward away from bow nose cheek so volumetric cones NEVER scorch the bow hull in 02/12!
            var flPort = AddSpot("Floodlight_Bow_Port", new Vector3(3.22f, 1.35f, 26.10f), Quaternion.Euler(3f, +5f, 0f), new Color(0.88f, 0.96f, 1.0f), 3.6f, 155f, 56f);
            var flStbd = AddSpot("Floodlight_Bow_Stbd", new Vector3(-3.22f, 1.35f, 26.10f), Quaternion.Euler(3f, -5f, 0f), new Color(0.88f, 0.96f, 1.0f), 3.6f, 155f, 56f);
            rig.Floodlights = new[] { flPort, flStbd };

            // Subtle volumetric underwater searchlight beam cones starting right at the bow cheek twin lenses!
            rig.FloodlightBeamCones = new[]
            {
                CreateFloodlightBeamCone(flPort.transform, "FloodlightBeamCone_Port"),
                CreateFloodlightBeamCone(flStbd.transform, "FloodlightBeamCone_Stbd"),
            };

            // 2. NEXT-17: Cozy Warm-White / Warm-Gold Alterra Interior Lighting (~3350K across all compartments!)
            //    Silent Running dynamically transitions these exact lights to deep crimson #E61410.
            Color alterraWhite = new Color(1.00f, 0.89f, 0.74f);
            Color bridgeCyan = new Color(1.00f, 0.91f, 0.78f);
            Color warehouseWhite = new Color(1.00f, 0.88f, 0.72f);
            Color emeraldKeel = new Color(0.06f, 0.85f, 0.38f);

            rig.InteriorLights = new[]
            {
                AddPoint("IntLight_Bridge_Upper", new Vector3(0f, 2.02f, 21.6f), bridgeCyan, 0.96f, 9.2f),
                AddPoint("IntLight_Bridge_CeilingWash", new Vector3(0f, 1.98f, 19.6f), alterraWhite, 0.88f, 8.6f),
                AddPoint("IntLight_Bridge_Lower", new Vector3(0f, -1.10f, 22.5f), bridgeCyan, 0.78f, 8.2f),
                AddPoint("IntLight_Tactical_Upper", new Vector3(0f, 2.15f, 14.2f), alterraWhite, 0.85f, 9.5f),
                AddPoint("IntLight_TorpedoBay_Lower", new Vector3(0f, -0.95f, 13.8f), warehouseWhite, 0.92f, 9.8f),
                AddPoint("IntLight_20mHall_Fwd", new Vector3(0f, 2.25f, 4.5f), alterraWhite, 0.88f, 9.5f),
                AddPoint("IntLight_20mHall_Mid", new Vector3(0f, 2.25f, -2.0f), alterraWhite, 0.88f, 9.5f),
                AddPoint("IntLight_20mHall_Aft", new Vector3(0f, 2.25f, -8.5f), alterraWhite, 0.88f, 9.5f),
                AddPoint("IntLight_Warehouse_Fwd", new Vector3(0f, -0.60f, 4.2f), warehouseWhite, 0.96f, 9.8f),
                AddPoint("IntLight_Warehouse_Mid", new Vector3(0f, -0.60f, -2.0f), warehouseWhite, 0.96f, 9.8f),
                AddPoint("IntLight_Warehouse_Aft", new Vector3(0f, -0.60f, -8.2f), warehouseWhite, 0.96f, 9.8f),
                AddPoint("IntLight_Keel4680_Fwd", new Vector3(0f, -3.05f, 2.5f), emeraldKeel, 0.36f, 6.5f),
                AddPoint("IntLight_Keel4680_Aft", new Vector3(0f, -3.05f, -5.0f), emeraldKeel, 0.36f, 6.5f),
                AddPoint("IntLight_Reactor_Upper", new Vector3(0f, 2.10f, -14.8f), alterraWhite, 0.82f, 9.0f),
                AddPoint("IntLight_PrawnBay_Upper", new Vector3(0f, 2.10f, -23.0f), alterraWhite, 0.85f, 8.8f),
            };
            rig.SilentRunningLights = Array.Empty<Light>();
            rig.CacheBaseInteriorLighting();

            // 3. Dedicated Hero Compartment Accent Lights (Restrained Reactor Cherenkov Cobalt & Prawn Moonpool Caustics)
            rig.ReactorCherenkovLight = AddPoint("HeroLight_ReactorCherenkov", new Vector3(0f, -0.25f, -16.0f), new Color(0.18f, 0.52f, 0.85f), 0.45f, 2.50f, enabledByDefault: true);
            rig.PrawnBayCausticLight = AddPoint("HeroLight_PrawnMoonpoolCaustics", new Vector3(0f, -1.95f, -23.0f), new Color(0.08f, 0.86f, 0.94f), 1.6f, 8.5f, enabledByDefault: true);
        }

        private static Texture2D _floodlightSoftBeamTex;

        private static Texture2D GetOrCreateFloodlightBeamTexture()
        {
            if (_floodlightSoftBeamTex != null) return _floodlightSoftBeamTex;
            const int w = 64;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true)
            {
                name = "Alfa_FloodlightSoftBeamTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                // v = 0 at lens, v = 1 at far tip: smooth fade-in near lens, silky cubic falloff to 0
                float v = (float)y / (h - 1);
                float lensFade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(v / 0.08f));
                float distFade = Mathf.Pow(1f - v, 2.3f);
                float alpha = lensFade * distFade;
                for (int x = 0; x < w; x++)
                {
                    pixels[y * w + x] = new Color(0.74f, 0.94f, 1.0f, alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(true, true);
            _floodlightSoftBeamTex = tex;
            return tex;
        }

        private static Renderer CreateFloodlightBeamCone(Transform parentLight, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parentLight, false);
            go.transform.localPosition = new Vector3(0f, 0f, 0.08f);
            go.transform.localRotation = Quaternion.identity;

            // Build 3 concentric feathered nested open cones (inner core, mid scatter, outer soft halo)
            // with additive blending so silhouette edges dissolve smoothly into 4546B underwater volume!
            const int segs = 24;
            const int rings = 6; // axial subdivisions for smooth nonlinear falloff
            float[] layerRadiusMult = { 0.48f, 0.78f, 1.10f };
            float[] layerPeakAlpha = { 0.068f, 0.042f, 0.020f };
            float[] layerLengths = { 17.5f, 15.5f, 13.0f };
            const float nearR = 0.20f;
            const float farR = 2.85f;

            var verts = new List<Vector3>(3 * rings * (segs + 1));
            var colors = new List<Color>(3 * rings * (segs + 1));
            var uvs = new List<Vector2>(3 * rings * (segs + 1));
            var tris = new List<int>(3 * (rings - 1) * segs * 12);

            for (int layer = 0; layer < 3; layer++)
            {
                int baseV = verts.Count;
                float rMult = layerRadiusMult[layer];
                float peakA = layerPeakAlpha[layer];
                float len = layerLengths[layer];

                for (int r = 0; r < rings; r++)
                {
                    float t = (float)r / (rings - 1);
                    float z = t * len;
                    float rad = Mathf.Lerp(nearR, farR, t) * rMult;
                    float lensIn = r == 0 ? 0.35f : 1f;
                    float falloff = Mathf.Pow(1f - t, 2.2f) * lensIn;
                    float aVal = peakA * falloff;
                    Color c = new Color(0.76f, 0.95f, 1.0f, aVal);

                    for (int s = 0; s <= segs; s++)
                    {
                        float u = (float)s / segs;
                        float ang = u * Mathf.PI * 2f;
                        verts.Add(new Vector3(Mathf.Cos(ang) * rad, Mathf.Sin(ang) * rad, z));
                        colors.Add(c);
                        uvs.Add(new Vector2(u, t));
                    }
                }

                int stride = segs + 1;
                for (int r = 0; r < rings - 1; r++)
                {
                    for (int s = 0; s < segs; s++)
                    {
                        int a = baseV + r * stride + s;
                        int b = a + stride;
                        int c = a + 1;
                        int d = b + 1;
                        // Double-sided additive soft beam
                        tris.Add(a); tris.Add(b); tris.Add(d);
                        tris.Add(a); tris.Add(d); tris.Add(c);
                        tris.Add(a); tris.Add(d); tris.Add(b);
                        tris.Add(a); tris.Add(c); tris.Add(d);
                    }
                }
            }

            var mesh = new Mesh { name = name + "_Mesh" };
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            Shader shader = Shader.Find("Legacy Shaders/Particles/Additive")
                ?? Shader.Find("Particles/Additive")
                ?? Shader.Find("Particles/Alpha Blended")
                ?? Shader.Find("Sprites/Default")
                ?? MaterialUtils.Shaders.MarmosetUBER;
            var mat = new Material(shader) { name = name + "_Mat" };
            mat.mainTexture = GetOrCreateFloodlightBeamTexture();
            if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", new Color(0.75f, 0.94f, 1.0f, 0.55f));
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.75f, 0.94f, 1.0f, 0.45f));
            mat.renderQueue = 3102;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return mr;
        }

        private static void BuildAudioSources(AlfaSubRig rig, Transform root)
        {
            var audioRoot = CreateMount(root, "Alfa_AudioSources", Vector3.zero);

            AudioSource AddAudio(string name, Vector3 pos, float maxDist, bool loop)
            {
                var go = new GameObject(name);
                go.transform.SetParent(audioRoot, false);
                go.transform.localPosition = pos;
                var src = go.AddComponent<AudioSource>();
                src.spatialBlend = 0.85f;
                src.minDistance = 4f;
                src.maxDistance = maxDist;
                src.loop = loop;
                src.playOnAwake = false;
                return src;
            }

            rig.HornAudioSource = AddAudio("Audio_SubmarineHorn", new Vector3(0f, 3.5f, 16.0f), 180f, loop: false);
            rig.EngineAudioSource = AddAudio("Audio_PumpJetEngine", new Vector3(0f, 0f, -26.0f), 110f, loop: true);
            rig.AlarmAudioSource = AddAudio("Audio_EmergencyAlarm", new Vector3(0f, 1.5f, 10.0f), 65f, loop: true);
        }

        /// <summary>
        /// USER-FIX-103: Attaches 4 BuildBotPath child objects (Alfa_BuildBotPath_0..3) spanning Bow (Z=+28m) to Stern (Z=-28m)
        /// at Port/Starboard Upper/Lower (|X|=4.6m, Y=±2.6m) so all 4 Mobile Vehicle Bay ConstructorBuildBot drones fly out
        /// and weld along the 60m hull during construction.
        /// </summary>
        private static void BuildConstructorBotPaths(Transform root)
        {
            var offsets = new (float x, float y)[]
            {
                (+4.6f, +2.6f), // 0: Starboard Upper
                (-4.6f, +2.6f), // 1: Port Upper
                (+4.6f, -2.6f), // 2: Starboard Lower
                (-4.6f, -2.6f)  // 3: Port Lower
            };

            float[] zStations = { +28f, +21f, +14f, +7f, 0f, -7f, -14f, -21f, -28f };

            for (int p = 0; p < offsets.Length; p++)
            {
                var pathGo = new GameObject($"Alfa_BuildBotPath_{p}");
                pathGo.transform.SetParent(root, false);
                pathGo.transform.localPosition = Vector3.zero;
                pathGo.transform.localRotation = Quaternion.identity;

                var pathComp = pathGo.AddComponent<BuildBotPath>();
                var pts = new Transform[zStations.Length];
                for (int w = 0; w < zStations.Length; w++)
                {
                    var wpGo = new GameObject($"Point_{w}");
                    wpGo.transform.SetParent(pathGo.transform, false);
                    wpGo.transform.localPosition = new Vector3(offsets[p].x, offsets[p].y, zStations[w]);
                    wpGo.transform.localRotation = Quaternion.identity;
                    pts[w] = wpGo.transform;
                }
                pathComp.points = pts;
            }
        }

        private static Transform CreateMount(Transform parent, string name, Vector3 localPos, Quaternion? localRot = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot ?? Quaternion.identity;
            return go.transform;
        }
    }
}
