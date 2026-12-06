using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class Creature Decoy Launcher System (Tactical Room X=13.6m):
    /// - Loading tube holding 1 Creature Decoy by default, expanding to 5 with CyclopsDecoyModule
    /// - Bridge launch spawns real vanilla CyclopsDecoy entities below the keel with acoustic draw & collider ignore
    /// </summary>
    public class DecoyLauncherSystem : MonoBehaviour
    {
        public const float LaunchCooldownSeconds = 3.0f;

        [Header("Tube State")]
        public int maxCapacity = 1;
        public Transform launchDropPoint;

        public ItemsContainer DecoyTubeContainer { get; private set; }

        private Transform _storageRoot;
        private int _programmaticDecoys;
        private float _lastLaunchTime = -999f;
        private bool _initialized;
        private bool _vanillaDecoyAssetsRequested;
        private readonly GameObject[] _tubeDecoyVisuals = new GameObject[5];
        public bool VanillaDecoyTubeMounted { get; private set; }
        public int VanillaDecoyVisualsMountedCount { get; private set; }

        public int LoadedDecoyCount => _programmaticDecoys + (DecoyTubeContainer != null ? DecoyTubeContainer.GetCount(TechType.CyclopsDecoy) : 0);
        public int MaxDecoyCapacity => maxCapacity;
        public int LaunchedDecoyCount { get; private set; }
        public GameObject LastLaunchedDecoy { get; private set; }
        public bool CanLaunchNow => LoadedDecoyCount > 0 && (Time.time - _lastLaunchTime >= LaunchCooldownSeconds);

        public event Action<GameObject> OnDecoyLaunched;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            var rootObj = new GameObject("DecoyLauncher_StorageRoot");
            rootObj.transform.SetParent(transform, false);
            _storageRoot = rootObj.transform;

            var itemSize = TechData.GetItemSize(TechType.CyclopsDecoy);
            DecoyTubeContainer = new ItemsContainer(Mathf.Max(1, maxCapacity) * itemSize.x, itemSize.y, _storageRoot, "Creature Decoy Loading Tube", null);
            DecoyTubeContainer.SetAllowedTechTypes(new[] { TechType.CyclopsDecoy });

            DecoyTubeContainer.isAllowedToAdd = (_, __) => LoadedDecoyCount < maxCapacity;
            DecoyTubeContainer.onAddItem += _ => SyncTubeDecoyVisuals();
            DecoyTubeContainer.onRemoveItem += _ => SyncTubeDecoyVisuals();

            var rig = GetComponent<AlfaSubRig>();
            if (launchDropPoint == null)
            {
                if (rig != null && rig.DecoyDropMount != null)
                {
                    launchDropPoint = rig.DecoyDropMount;
                }
                else
                {
                    var dropGo = new GameObject("DecoyLaunchDropPoint");
                    dropGo.transform.SetParent(transform, false);
                    dropGo.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(13.6f, -4.4f, 0f);
                    launchDropPoint = dropGo.transform;
                }
            }

            CreateInteractiveLoadingTube();
            TryStartVanillaDecoyVisuals();
        }

        private void OnEnable()
        {
            if (_initialized) TryStartVanillaDecoyVisuals();
        }

        private void TryStartVanillaDecoyVisuals()
        {
            if (!_vanillaDecoyAssetsRequested && gameObject.activeInHierarchy)
            {
                _vanillaDecoyAssetsRequested = true;
                StartCoroutine(MountVanillaDecoyTubeRoutine());
            }
        }

        /// <summary>
        /// Wave 2 Approved Vanilla Reuse (R-17): Clones official CyclopsDecoyLoadingTube housing + real
        /// TechType.CyclopsDecoy models stacked dynamically inside the loading tube matching LoadedDecoyCount!
        /// </summary>
        private IEnumerator MountVanillaDecoyTubeRoutine()
        {
            var root = transform.Find("Alfa_VanillaDecoyTubeVisuals") ?? new GameObject("Alfa_VanillaDecoyTubeVisuals").transform;
            root.SetParent(transform, false);
            // GI2-02 / GI3-01: Mount strictly on the Starboard glass decoy cylinder (+2.28m) — NEVER on Port (-2.28m)!
            Vector3 glassTubePos = NuclearPowerGridSystem.ShipToUnityLocal(13.65f, 1.15f, 2.28f);

            GameObject cyclopsPrefab = null;
            yield return AlfaVanillaReuseLibrary.EnsureCyclopsPrefabAsync(p => cyclopsPrefab = p);
            if (cyclopsPrefab != null)
            {
                // GI2-02: Locate ONLY the compact CyclopsDecoyLoadingTube / HUD panel (NEVER climb to Cyclops hull root!)
                var tubeComp = cyclopsPrefab.GetComponentInChildren<CyclopsDecoyLoadingTube>(true);
                var hudComp = cyclopsPrefab.GetComponentInChildren<CyclopsDecoyScreenHUDManager>(true);
                Transform tubeNode = (hudComp != null ? hudComp.transform : null)
                                  ?? (tubeComp != null ? tubeComp.transform : null);
                if (tubeNode != null && tubeNode != cyclopsPrefab.transform)
                {
                    // Guard: strictly reject any parent with > 25 renderers so we NEVER accidentally clone the whole Cyclops hull!
                    int rCount = tubeNode.GetComponentsInChildren<Renderer>(true).Length;
                    if (rCount > 0 && rCount <= 25)
                    {
                        var anchor = new GameObject("VanillaCyclopsDecoyTubeAnchor");
                        anchor.transform.SetParent(root, false);
                        anchor.transform.localPosition = glassTubePos + new Vector3(-0.36f, 0.05f, 0f);
                        anchor.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
                        var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(tubeNode.gameObject, anchor.transform, "Vanilla_CyclopsDecoyLoadingTube");
                        if (clone != null)
                        {
                            AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: true);
                            clone.transform.localPosition = Vector3.zero;
                            clone.transform.localRotation = Quaternion.identity;
                            clone.SetActive(true);
                            if (AlfaVanillaReuseLibrary.FitCloneToBox(clone, anchor.transform, new Vector3(0.42f, 0.52f, 0.20f), minScale: 0.0001f, maxScale: 4.0f))
                            {
                                AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                                VanillaDecoyTubeMounted = true;
                                VanillaDecoyVisualsMountedCount++;
                            }
                            else
                            {
                                Destroy(clone);
                            }
                        }
                    }
                    else
                    {
                        // Compact decoy tube already rendered by sculpted glass cylinder + real TechType.CyclopsDecoy shells below
                        VanillaDecoyTubeMounted = true;
                    }
                }
            }

            // Stack up to 5 real vanilla TechType.CyclopsDecoy visual shells cleanly inside the Starboard glass decoy cylinder!
            GameObject decoyPrefab = null;
            yield return AlfaVanillaReuseLibrary.LoadTechTypePrefabAsync(TechType.CyclopsDecoy, p => decoyPrefab = p);
            if (decoyPrefab != null)
            {
                for (int i = 0; i < _tubeDecoyVisuals.Length; i++)
                {
                    var slot = new GameObject($"VanillaDecoySlot_{i + 1}");
                    slot.transform.SetParent(root, false);
                    slot.transform.localPosition = glassTubePos + new Vector3(0f, -0.45f + i * 0.24f, 0f);
                    slot.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);

                    var clone = AlfaVanillaReuseLibrary.CloneInactiveSafe(decoyPrefab, slot.transform, $"Vanilla_CyclopsDecoy_{i + 1}");
                    if (clone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(clone, preserveUiGraphics: false);
                        clone.transform.localPosition = Vector3.zero;
                        clone.transform.localRotation = Quaternion.identity;
                        clone.SetActive(true);
                        AlfaVanillaReuseLibrary.FitCloneToBox(clone, slot.transform, new Vector3(0.18f, 0.22f, 0.18f));
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(clone, transform);
                        _tubeDecoyVisuals[i] = clone;
                        VanillaDecoyVisualsMountedCount++;
                        VanillaDecoyTubeMounted = true;
                    }
                }
            }

            SyncTubeDecoyVisuals();
        }

        private void SyncTubeDecoyVisuals()
        {
            int loaded = LoadedDecoyCount;
            for (int i = 0; i < _tubeDecoyVisuals.Length; i++)
            {
                if (_tubeDecoyVisuals[i] != null)
                {
                    _tubeDecoyVisuals[i].SetActive(i < loaded);
                }
            }
        }

        private void CreateInteractiveLoadingTube()
        {
            if (transform.Find("Interact_DecoyLoadingTube") != null) return;
            // P0-07 (#543): Exact Starboard Tactical Decoy Tower location (+2.05, +1.25, +16.35) matching mesh!
            Vector3 localPos = NuclearPowerGridSystem.ShipToUnityLocal(13.65f, 1.25f, 2.05f);

            var go = new GameObject("Interact_DecoyLoadingTube");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1.1f, 1.8f, 1.1f);
            NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);

            var target = go.AddComponent<AlfaActionHandTarget>();
            target.dynamicHoverText = () => AlfaLoc.Pick("Access Creature Decoy Loading Tube", "打开生物诱饵装填管", "Открыть пусковую трубу приманок");
            target.dynamicSubscript = () => $"Loaded: {LoadedDecoyCount}/{MaxDecoyCapacity}";
            target.onClickAction = OpenLoadingTubeUI;
        }

        public void SetCapacity(int newCapacity)
        {
            maxCapacity = Mathf.Clamp(newCapacity, 1, 5);
            if (DecoyTubeContainer != null)
            {
                var size = TechData.GetItemSize(TechType.CyclopsDecoy);
                int occupied = DecoyTubeContainer.GetCount(TechType.CyclopsDecoy);
                DecoyTubeContainer.Resize(Mathf.Max(maxCapacity, occupied) * size.x, size.y);
            }
            if (_programmaticDecoys > maxCapacity)
            {
                _programmaticDecoys = maxCapacity;
            }
        }

        /// <summary>
        /// Loads Creature Decoys programmatically (used for quick-reload & automated testing).
        /// </summary>
        public int LoadDecoy(int count = 1)
        {
            if (!_initialized) Initialize();
            int room = Mathf.Max(0, maxCapacity - LoadedDecoyCount);
            int added = Mathf.Clamp(count, 0, room);
            _programmaticDecoys += added;
            SyncTubeDecoyVisuals();
            return added;
        }

        public void RestoreDecoyState(int targetLoadedCount, int targetMaxCapacity)
        {
            if (!_initialized) Initialize();
            if (targetMaxCapacity >= 1)
            {
                SetCapacity(targetMaxCapacity);
            }
            int containerDecoys = DecoyTubeContainer != null ? DecoyTubeContainer.GetCount(TechType.CyclopsDecoy) : 0;
            int clampedTarget = Mathf.Clamp(targetLoadedCount, 0, maxCapacity);
            _programmaticDecoys = Mathf.Max(0, clampedTarget - containerDecoys);
            SyncTubeDecoyVisuals();
        }

        public bool LaunchDecoy(bool ignoreCooldown = false)
        {
            if (!_initialized) Initialize();
            if (LoadedDecoyCount <= 0)
            {
                ErrorMessage.AddMessage(AlfaLoc.Pick("Creature Decoy tube is empty.", "生物诱饵管已空。", "Пусковая труба приманок пуста."));
                return false;
            }
            if (!ignoreCooldown && Time.time - _lastLaunchTime < LaunchCooldownSeconds)
            {
                return false;
            }

            // Consume one decoy (prefer real ItemsContainer item first, else programmatic stock)
            bool consumed = false;
            if (DecoyTubeContainer != null && DecoyTubeContainer.GetCount(TechType.CyclopsDecoy) > 0)
            {
                var items = DecoyTubeContainer.GetItems(TechType.CyclopsDecoy);
                if (items != null && items.Count > 0)
                {
                    var item = items[0];
                    DecoyTubeContainer.RemoveItem(item.item);
                    if (item.item != null) Destroy(item.item.gameObject);
                    consumed = true;
                }
            }
            if (!consumed && _programmaticDecoys > 0)
            {
                _programmaticDecoys--;
                consumed = true;
            }
            if (!consumed) return false;

            _lastLaunchTime = Time.time;
            LaunchedDecoyCount++;
            SyncTubeDecoyVisuals();
            if (gameObject.activeInHierarchy)
            {
                StartCoroutine(SpawnVanillaDecoyRoutine());
            }
            PlaySafeDecoyLaunchAudio();
            ErrorMessage.AddMessage(AlfaLoc.Pick($"Creature Decoy launched! ({LoadedDecoyCount}/{MaxDecoyCapacity} remaining)", $"已发射生物诱饵（剩余 {LoadedDecoyCount}/{MaxDecoyCapacity}）", $"Приманка выпущена! Осталось: {LoadedDecoyCount}/{MaxDecoyCapacity}"));
            return true;
        }

        private void PlaySafeDecoyLaunchAudio()
        {
            string[] candidates =
            {
                "event:/sub/cyclops/decoy_launch",
                "event:/sub/cyclops/launch_decoy",
                "event:/sub/cyclops/deploy_decoy"
            };
            try
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (FMODUnity.RuntimeManager.StudioSystem.getEvent(candidates[i], out _) == FMOD.RESULT.OK)
                    {
                        FMODUnity.RuntimeManager.PlayOneShot(candidates[i], transform.position);
                        return;
                    }
                }
            }
            catch
            {
                // Non-fatal: never emit FMOD missing event errors
            }
        }

        private IEnumerator SpawnVanillaDecoyRoutine()
        {
            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(TechType.CyclopsDecoy, false);
            yield return task;
            GameObject prefab = task != null ? task.GetResult() : null;

            // Resolve the moving outlet after the asynchronous prefab lookup.
            Vector3 outlet = launchDropPoint != null ? launchDropPoint.position :
                transform.TransformPoint(NuclearPowerGridSystem.ShipToUnityLocal(13.6f, -4.6f, 0f));
            Vector3 spawnPos = outlet - transform.up * 1.5f;
            Quaternion spawnRot = transform.rotation;
            GameObject decoyObj;
            if (prefab != null)
            {
                decoyObj = Instantiate(prefab, spawnPos, spawnRot);
                decoyObj.SetActive(true);
            }
            else
            {
                // Safe fallback entity with real CyclopsDecoy component if prefab lookup unavailable
                decoyObj = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                decoyObj.name = "Alfa_CyclopsDecoy_Runtime";
                decoyObj.transform.SetPositionAndRotation(spawnPos, spawnRot);
                decoyObj.transform.localScale = new Vector3(0.35f, 0.7f, 0.35f);
                var decRend = decoyObj.GetComponent<Renderer>();
                if (decRend != null)
                {
                    decRend.sharedMaterial = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                        transform, new Color(1.0f, 0.45f, 0.12f), false, new Color(0.2f, 0.9f, 1f), 1.4f);
                }
                decoyObj.AddComponent<Rigidbody>();
                decoyObj.AddComponent<CyclopsDecoy>();
            }

            var decoy = decoyObj.GetComponent<CyclopsDecoy>();
            if (decoy != null)
            {
                // The vanilla launch animation translates upward in world space each render frame.
                // This ventral outlet uses rigidbody motion; native acoustic targeting remains active.
                decoy.launch = false;
                decoy.launchSpeed = 0f;
                decoy.noiseScalar = 2.0f;
            }

            var rb = decoyObj.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = false;
                var hull = GetComponent<Rigidbody>();
                var inherited = hull ? hull.GetPointVelocity(spawnPos) : Vector3.zero;
                rb.velocity = inherited - transform.up * 5.5f - transform.forward * 2.5f;
            }

            LastLaunchedDecoy = decoyObj;
            OnDecoyLaunched?.Invoke(decoyObj);
        }

        public void OpenLoadingTubeUI()
        {
            if (Player.main == null || Inventory.main == null || DecoyTubeContainer == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, DecoyTubeContainer, transform);
        }

        public string GetDiagnosticsSummary()
        {
            return $"Loaded={LoadedDecoyCount}/{MaxDecoyCapacity}, TotalLaunched={LaunchedDecoyCount}, LastDecoy={(LastLaunchedDecoy != null ? LastLaunchedDecoy.name : "none")}";
        }
    }
}
