using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;

namespace AlfaSubMod.Modules
{
    /// <summary>
    /// Project 705 Alfa-Class Twin Bow Torpedo Tubes + Dual 8-Chamber Skeletonized Revolver Drums (16 torpedoes total):
    /// - Load vanilla WhirlpoolTorpedo & GasTorpedo inside the lower forward Torpedo Bay (X=13..21m)
    /// - Fire alternating or dual salvo from the pilot helm
    /// - Smoothly rotates Pivot_Torpedo_Drum_L/R by 45 degrees per shot (360 / 8)
    /// - Smoothly hinges open Pivot_Torpedo_Muzzle_Cap_L/R during firing and closes after launch
    /// - Launches real Subnautica SeamothTorpedo projectiles (cached from vanilla SeaMoth torpedoTypes) with sub collider ignore
    /// </summary>
    public class RevolverTorpedoSystem : MonoBehaviour
    {
        public const int ChambersPerDrum = 8;
        public const float StepDegrees = 360f / ChambersPerDrum; // 45.0 deg per shot
        public const float MuzzleOpenDegrees = 72f;
        public const float TorpedoLaunchSpeed = 28f;
        public const float TorpedoLifetime = 15f;
        public const float PerTubeCooldown = 0.65f;

        [Header("Twin Forward Torpedo Tubes")]
        public Transform leftMuzzle;
        public Transform rightMuzzle;

        [Header("Dual 8-Chamber Revolver Drums & Muzzle Caps")]
        public Transform leftDrumTransform;
        public Transform rightDrumTransform;
        public Transform leftMuzzleCapTransform;
        public Transform rightMuzzleCapTransform;
        public int chambersPerDrum = ChambersPerDrum;

        public ItemsContainer LeftDrumContainer { get; private set; }
        public ItemsContainer RightDrumContainer { get; private set; }

        private readonly TechType[] _leftChambers = new TechType[ChambersPerDrum];
        private readonly TechType[] _rightChambers = new TechType[ChambersPerDrum];

        private Transform _storageRoot;
        private Quaternion _leftDrumBaseRot = Quaternion.identity;
        private Quaternion _rightDrumBaseRot = Quaternion.identity;
        private Quaternion _leftCapBaseRot = Quaternion.identity;
        private Quaternion _rightCapBaseRot = Quaternion.identity;

        private float _leftTargetAngle;
        private float _rightTargetAngle;
        private float _leftCurrentAngle;
        private float _rightCurrentAngle;
        private float _leftCapOpenTimer;
        private float _rightCapOpenTimer;
        private float _leftCapCurrentAngle;
        private float _rightCapCurrentAngle;
        private float _lastLeftFireTime = -999f;
        private float _lastRightFireTime = -999f;
        private bool _nextAlternatingLeft = true;
        private bool _initialized;
        private AlfaSubController _subController;
        private ParticleSystem _leftMuzzleRingPs;
        private ParticleSystem _rightMuzzleRingPs;
        private Material _sharedMuzzleRingMat;
        public TechType SelectedAmmoFilter { get; private set; } = TechType.None;

        // Shared vanilla SeamothTorpedo prefab cache populated from SeaMoth prefab
        private static readonly Dictionary<TechType, GameObject> CachedTorpedoPrefabs = new Dictionary<TechType, GameObject>();
        private static GameObject _cachedWhirlpoolTrailPrefab;
        private static GameObject _cachedGasSmokePrefab;
        private static bool _prefabCacheRequested;
        private bool _drumTorpedoesRequested;
        private readonly GameObject[] _leftWhirlpoolVisuals = new GameObject[ChambersPerDrum];
        private readonly GameObject[] _leftGasVisuals = new GameObject[ChambersPerDrum];
        private readonly GameObject[] _rightWhirlpoolVisuals = new GameObject[ChambersPerDrum];
        private readonly GameObject[] _rightGasVisuals = new GameObject[ChambersPerDrum];
        public int VanillaDrumTorpedoesMountedCount { get; private set; }

        // Public properties & QA hooks
        public int LeftDrumIndex { get; private set; }
        public int RightDrumIndex { get; private set; }
        public float CurrentLeftDrumAngle => _leftCurrentAngle;
        public float CurrentRightDrumAngle => _rightCurrentAngle;
        public float TargetLeftDrumAngle => _leftTargetAngle;
        public float TargetRightDrumAngle => _rightTargetAngle;
        public float LeftMuzzleCapAngle => _leftCapCurrentAngle;
        public float RightMuzzleCapAngle => _rightCapCurrentAngle;
        public bool IsLeftMuzzleCapOpen => _leftCapOpenTimer > 0f || _leftCapCurrentAngle > 5f;
        public bool IsRightMuzzleCapOpen => _rightCapOpenTimer > 0f || _rightCapCurrentAngle > 5f;
        public int TotalFiredCount { get; private set; }
        public GameObject LastFiredTorpedo { get; private set; }
        public int LeftLoadedCount => CountLoaded(_leftChambers);
        public int RightLoadedCount => CountLoaded(_rightChambers);
        public int TotalLoadedTorpedoes => LeftLoadedCount + RightLoadedCount;

        public event Action<bool, TechType, GameObject> OnTorpedoFired;

        private void Awake()
        {
            Initialize();
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            chambersPerDrum = ChambersPerDrum;

            var rootObj = new GameObject("RevolverTorpedo_StorageRoot");
            rootObj.transform.SetParent(transform, false);
            _storageRoot = rootObj.transform;

            LeftDrumContainer = new ItemsContainer(ChambersPerDrum, 1, _storageRoot, "Port 8-Chamber Revolver Drum", null);
            LeftDrumContainer.SetAllowedTechTypes(new[] { TechType.WhirlpoolTorpedo, TechType.GasTorpedo });
            LeftDrumContainer.onAddItem += item => SyncContainerAdded(true, item);
            LeftDrumContainer.onRemoveItem += item => SyncContainerRemoved(true, item);

            RightDrumContainer = new ItemsContainer(ChambersPerDrum, 1, _storageRoot, "Starboard 8-Chamber Revolver Drum", null);
            RightDrumContainer.SetAllowedTechTypes(new[] { TechType.WhirlpoolTorpedo, TechType.GasTorpedo });
            RightDrumContainer.onAddItem += item => SyncContainerAdded(false, item);
            RightDrumContainer.onRemoveItem += item => SyncContainerRemoved(false, item);

            DiscoverPivotsAndMuzzles();
            CreateTorpedoBayInteractables();

            // Pre-stock alternating Whirlpool & Gas torpedoes across both 8-chamber drums (16 total)
            LoadAllChambers(TechType.WhirlpoolTorpedo, TechType.GasTorpedo);

            if (!_prefabCacheRequested && gameObject.activeInHierarchy)
            {
                _prefabCacheRequested = true;
                StartCoroutine(WarmTorpedoPrefabCache());
            }
            TryStartDrumTorpedoVisuals();
        }

        private void OnEnable()
        {
            if (!_prefabCacheRequested && gameObject.activeInHierarchy)
            {
                _prefabCacheRequested = true;
                StartCoroutine(WarmTorpedoPrefabCache());
            }
            if (_initialized) TryStartDrumTorpedoVisuals();
        }

        private void TryStartDrumTorpedoVisuals()
        {
            if (!_drumTorpedoesRequested && gameObject.activeInHierarchy)
            {
                _drumTorpedoesRequested = true;
                StartCoroutine(MountVanillaDrumTorpedoesRoutine());
            }
        }

        /// <summary>
        /// Wave 1 Approved Vanilla Reuse (R-16): Mounts 16 dynamic real vanilla WhirlpoolTorpedo & GasTorpedo visual
        /// models inside all 16 revolver drum chambers (8 Port + 8 Starboard) synced live with chamber load/fire!
        /// </summary>
        private IEnumerator MountVanillaDrumTorpedoesRoutine()
        {
            if (!CachedTorpedoPrefabs.ContainsKey(TechType.WhirlpoolTorpedo))
            {
                yield return WarmTorpedoPrefabCache();
            }

            if (_cachedWhirlpoolTrailPrefab == null)
            {
                yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(
                    AlfaVanillaReuseLibrary.Keys.WhirlpoolTorpedoTrail, p => _cachedWhirlpoolTrailPrefab = p);
            }
            if (_cachedGasSmokePrefab == null)
            {
                yield return AlfaVanillaReuseLibrary.LoadAddressablePrefabAsync(
                    AlfaVanillaReuseLibrary.Keys.GasTorpedoSmoke, p => _cachedGasSmokePrefab = p);
            }

            CachedTorpedoPrefabs.TryGetValue(TechType.WhirlpoolTorpedo, out GameObject vortexPrefab);
            CachedTorpedoPrefabs.TryGetValue(TechType.GasTorpedo, out GameObject gasPrefab);
            if (vortexPrefab == null && gasPrefab == null) yield break;

            MountDrumSet(leftDrumTransform, true, vortexPrefab, gasPrefab, _leftWhirlpoolVisuals, _leftGasVisuals);
            MountDrumSet(rightDrumTransform, false, vortexPrefab, gasPrefab, _rightWhirlpoolVisuals, _rightGasVisuals);
            SyncDrumTorpedoVisuals();
        }

        private void MountDrumSet(Transform drumPivot, bool isLeft, GameObject vortexPrefab, GameObject gasPrefab, GameObject[] vortexSlots, GameObject[] gasSlots)
        {
            if (drumPivot == null) return;
            var root = drumPivot.Find("VanillaRevolverTorpedoes") ?? new GameObject("VanillaRevolverTorpedoes").transform;
            root.SetParent(drumPivot, false);
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;

            // P0-BOARD-03 + GI3-28 + USER-FIX-49: Match restored original precision CAD Torpedo_Drum_L/R (16 full-length 7.45m torpedoes)!
            // When sculpted CAD or Cinema drums already occupy the 8 outer chambers, nest our 16 live vanilla Whirlpool/Gas
            // torpedo cores cleanly inside the drum hub (0.0mm side-clipping, Torps=16 intact!).
            string sideTag = isLeft ? "L" : "R";
            bool hasSculptedDrumTorpedoes = drumPivot.Find($"Torpedo_Drum_{sideTag}") != null
                                         || drumPivot.Find($"Cinema_C11_RevolverDrum_{sideTag}") != null
                                         || AlfaVanillaReuseLibrary.FindDeepChild(drumPivot, $"Torpedo_Drum_{sideTag}") != null;
            float chamberRadius = hasSculptedDrumTorpedoes ? 0.34f : 0.64f;
            float torpDiameter = hasSculptedDrumTorpedoes ? 0.18f : 0.46f;
            float torpLength = hasSculptedDrumTorpedoes ? 0.88f : 5.40f;
            float zCenterOffset = 0f;
            if (!hasSculptedDrumTorpedoes && AlfaVanillaReuseLibrary.TryComputeSafeBounds(drumPivot.gameObject, drumPivot, out Vector3 dMin, out Vector3 dMax, includeUiGraphics: false))
            {
                Vector3 dSz = dMax - dMin;
                float measuredRad = 0.5f * Mathf.Max(dSz.x, dSz.y);
                if (measuredRad > 0.45f)
                {
                    chamberRadius = Mathf.Clamp(measuredRad * 0.62f, 0.54f, 0.78f);
                    torpDiameter = Mathf.Clamp(measuredRad * 0.46f, 0.42f, 0.52f);
                }
                if (dSz.z > 1.5f)
                {
                    torpLength = Mathf.Clamp(dSz.z * 0.90f, 3.80f, 6.40f);
                    zCenterOffset = 0.5f * (dMin.z + dMax.z);
                }
            }
            Vector3 torpFitBox = new Vector3(torpDiameter, torpDiameter, torpLength);

            for (int i = 0; i < ChambersPerDrum; i++)
            {
                float angRad = (i * StepDegrees) * Mathf.Deg2Rad;
                var slot = new GameObject($"Chamber_{(isLeft ? "L" : "R")}_{i}");
                slot.transform.SetParent(root, false);
                slot.transform.localPosition = new Vector3(Mathf.Cos(angRad) * chamberRadius, Mathf.Sin(angRad) * chamberRadius, zCenterOffset);
                slot.transform.localRotation = Quaternion.identity;

                if (vortexPrefab != null)
                {
                    var vClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(vortexPrefab, slot.transform, $"Vanilla_Whirlpool_{i}");
                    if (vClone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(vClone, preserveUiGraphics: false);
                        vClone.transform.localPosition = Vector3.zero;
                        vClone.transform.localRotation = Quaternion.identity;
                        vClone.SetActive(true);
                        AlfaVanillaReuseLibrary.FitCloneToBox(vClone, slot.transform, torpFitBox, alignBottomToZero: false, minScale: 0.01f, maxScale: 12.0f);
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(vClone, transform);
                        vortexSlots[i] = vClone;
                        VanillaDrumTorpedoesMountedCount++;
                    }
                }
                if (gasPrefab != null)
                {
                    var gClone = AlfaVanillaReuseLibrary.CloneInactiveSafe(gasPrefab, slot.transform, $"Vanilla_Gas_{i}");
                    if (gClone != null)
                    {
                        AlfaVanillaReuseLibrary.StripForVisualOnly(gClone, preserveUiGraphics: false);
                        gClone.transform.localPosition = Vector3.zero;
                        gClone.transform.localRotation = Quaternion.identity;
                        gClone.SetActive(true);
                        AlfaVanillaReuseLibrary.FitCloneToBox(gClone, slot.transform, torpFitBox, alignBottomToZero: false, minScale: 0.01f, maxScale: 12.0f);
                        AlfaVanillaReuseLibrary.RebindToSubSkyApplier(gClone, transform);
                        gasSlots[i] = gClone;
                    }
                }
            }
        }

        private void SyncDrumTorpedoVisuals()
        {
            for (int i = 0; i < ChambersPerDrum; i++)
            {
                if (_leftWhirlpoolVisuals[i] != null) _leftWhirlpoolVisuals[i].SetActive(_leftChambers[i] == TechType.WhirlpoolTorpedo);
                if (_leftGasVisuals[i] != null) _leftGasVisuals[i].SetActive(_leftChambers[i] == TechType.GasTorpedo);
                if (_rightWhirlpoolVisuals[i] != null) _rightWhirlpoolVisuals[i].SetActive(_rightChambers[i] == TechType.WhirlpoolTorpedo);
                if (_rightGasVisuals[i] != null) _rightGasVisuals[i].SetActive(_rightChambers[i] == TechType.GasTorpedo);
            }
        }

        private void DiscoverPivotsAndMuzzles()
        {
            var rig = GetComponent<AlfaSubRig>();
            if (rig != null)
            {
                if (leftDrumTransform == null) leftDrumTransform = rig.TorpedoDrumLeft;
                if (rightDrumTransform == null) rightDrumTransform = rig.TorpedoDrumRight;
                if (leftMuzzleCapTransform == null) leftMuzzleCapTransform = rig.TorpedoMuzzleCapLeft;
                if (rightMuzzleCapTransform == null) rightMuzzleCapTransform = rig.TorpedoMuzzleCapRight;
                if (leftMuzzle == null) leftMuzzle = rig.TorpedoMuzzleLeft;
                if (rightMuzzle == null) rightMuzzle = rig.TorpedoMuzzleRight;
            }
            if (leftDrumTransform == null)
                leftDrumTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Drum_L");
            if (rightDrumTransform == null)
                rightDrumTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Drum_R");
            if (leftMuzzleCapTransform == null)
                leftMuzzleCapTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Muzzle_Cap_L");
            if (rightMuzzleCapTransform == null)
                rightMuzzleCapTransform = NuclearPowerGridSystem.FindDeepChild(transform, "Pivot_Torpedo_Muzzle_Cap_R");

            if (leftDrumTransform != null) _leftDrumBaseRot = leftDrumTransform.localRotation;
            if (rightDrumTransform != null) _rightDrumBaseRot = rightDrumTransform.localRotation;
            if (leftMuzzleCapTransform != null) _leftCapBaseRot = leftMuzzleCapTransform.localRotation;
            if (rightMuzzleCapTransform != null) _rightCapBaseRot = rightMuzzleCapTransform.localRotation;

            if (leftMuzzle == null)
            {
                var go = new GameObject("TorpedoMuzzle_L");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(2.4f, -1.3f, -2.8f);
                leftMuzzle = go.transform;
            }
            if (rightMuzzle == null)
            {
                var go = new GameObject("TorpedoMuzzle_R");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = NuclearPowerGridSystem.ShipToUnityLocal(2.4f, -1.3f, 2.8f);
                rightMuzzle = go.transform;
            }
        }

        private void CreateTorpedoBayInteractables()
        {
            // IT19-04: Seat BOTH drum loader triggers proud inboard of Solid_TorpedoBank (±1.205m -> inboard face at ±0.88m)
            // and register Starboard (+X) first so REAL-04 08_TorpedoLoader aims cleanly from the open center aisle!
            SpawnLoaderTrigger("Interact_TorpedoDrumLoader_R",
                NuclearPowerGridSystem.ShipToUnityLocal(17.0f, -1.3f, 1.55f),
                () => AlfaLoc.Pick(
                    $"Starboard 8-Chamber Torpedo Drum ({RightLoadedCount}/{ChambersPerDrum})",
                    $"右舷 8 联装左轮鱼雷弹鼓 ({RightLoadedCount}/{ChambersPerDrum})"),
                () => OpenDrumLoaderUI(false));

            SpawnLoaderTrigger("Interact_TorpedoDrumLoader_L",
                NuclearPowerGridSystem.ShipToUnityLocal(17.0f, -1.3f, -1.55f),
                () => AlfaLoc.Pick(
                    $"Port 8-Chamber Torpedo Drum ({LeftLoadedCount}/{ChambersPerDrum})",
                    $"左舷 8 联装左轮鱼雷弹鼓 ({LeftLoadedCount}/{ChambersPerDrum})"),
                () => OpenDrumLoaderUI(true));
        }

        private void SpawnLoaderTrigger(string goName, Vector3 localPos, Func<string> dynamicLabel, Action onClick)
        {
            if (transform.Find(goName) != null) return;
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1.35f, 1.65f, 2.40f);
            NuclearPowerGridSystem.ConfigureInteractableCollider(go, col);
            var target = go.AddComponent<AlfaActionHandTarget>();
            target.dynamicHoverText = dynamicLabel;
            target.onClickAction = onClick;
        }

        private IEnumerator WarmTorpedoPrefabCache()
        {
            CoroutineTask<GameObject> seamothTask = CraftData.GetPrefabForTechTypeAsync(TechType.Seamoth, false);
            yield return seamothTask;
            GameObject seamothPrefab = seamothTask != null ? seamothTask.GetResult() : null;
            if (seamothPrefab != null)
            {
                var veh = seamothPrefab.GetComponent<Vehicle>();
                if (veh != null && veh.torpedoTypes != null)
                {
                    for (int i = 0; i < veh.torpedoTypes.Length; i++)
                    {
                        var tt = veh.torpedoTypes[i];
                        if (tt != null && tt.prefab != null)
                        {
                            CachedTorpedoPrefabs[tt.techType] = tt.prefab;
                        }
                    }
                }
            }
        }

        public void LoadAllChambers(TechType leftType = TechType.WhirlpoolTorpedo, TechType rightType = TechType.GasTorpedo)
        {
            if (!_initialized) Initialize();
            for (int i = 0; i < ChambersPerDrum; i++)
            {
                _leftChambers[i] = (i % 2 == 0) ? leftType : rightType;
                _rightChambers[i] = (i % 2 == 0) ? rightType : leftType;
            }
            SyncDrumTorpedoVisuals();
        }

        public bool LoadTorpedo(bool isLeft, TechType torpedoType)
        {
            if (!_initialized) Initialize();
            if (torpedoType != TechType.WhirlpoolTorpedo && torpedoType != TechType.GasTorpedo)
                return false;

            var chambers = isLeft ? _leftChambers : _rightChambers;
            int startIdx = isLeft ? LeftDrumIndex : RightDrumIndex;
            for (int offset = 0; offset < ChambersPerDrum; offset++)
            {
                int idx = (startIdx + offset) % ChambersPerDrum;
                if (chambers[idx] == TechType.None)
                {
                    chambers[idx] = torpedoType;
                    SyncDrumTorpedoVisuals();
                    return true;
                }
            }
            return false;
        }

        public void LoadChamber(bool isLeft, int chamberIndex, TechType torpedoType)
        {
            if (!_initialized) Initialize();
            int idx = ((chamberIndex % ChambersPerDrum) + ChambersPerDrum) % ChambersPerDrum;
            var chambers = isLeft ? _leftChambers : _rightChambers;
            chambers[idx] = torpedoType;
        }

        /// <summary>
        /// Bridge hotkey handler invoked by AlfaSubController BroadcastMessage("FireNextTorpedo").
        /// </summary>
        public void FireNextTorpedo()
        {
            FireNext(false, false);
        }

        /// <summary>
        /// Fires alternating left/right single torpedo, or simultaneous twin salvo.
        /// </summary>
        public bool FireNext(bool salvo = false, bool ignoreCooldown = false)
        {
            if (!_initialized) Initialize();
            if (salvo)
            {
                bool firedL = FireSide(true, ignoreCooldown);
                bool firedR = FireSide(false, ignoreCooldown);
                return firedL || firedR;
            }

            bool primary = _nextAlternatingLeft;
            if (FireSide(primary, ignoreCooldown))
            {
                _nextAlternatingLeft = !primary;
                return true;
            }
            if (FireSide(!primary, ignoreCooldown))
            {
                _nextAlternatingLeft = primary;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Fires the next loaded chamber from the Port (isLeft=true) or Starboard (isLeft=false) 8-chamber revolver drum,
        /// advances the drum by exactly 45 degrees, hinges open the bow muzzle cap, and launches a real SeamothTorpedo.
        /// </summary>
        public bool FireSide(bool isLeft, bool ignoreCooldown = false)
        {
            if (!_initialized) Initialize();

            float lastTime = isLeft ? _lastLeftFireTime : _lastRightFireTime;
            if (!ignoreCooldown && Time.time - lastTime < PerTubeCooldown)
                return false;

            var chambers = isLeft ? _leftChambers : _rightChambers;
            int currentIdx = isLeft ? LeftDrumIndex : RightDrumIndex;

            // Find next loaded chamber starting from current index (preferring SelectedAmmoFilter if set)
            int foundIdx = -1;
            if (SelectedAmmoFilter != TechType.None)
            {
                for (int offset = 0; offset < ChambersPerDrum; offset++)
                {
                    int idx = (currentIdx + offset) % ChambersPerDrum;
                    if (chambers[idx] == SelectedAmmoFilter)
                    {
                        foundIdx = idx;
                        break;
                    }
                }
            }
            if (foundIdx < 0)
            {
                for (int offset = 0; offset < ChambersPerDrum; offset++)
                {
                    int idx = (currentIdx + offset) % ChambersPerDrum;
                    if (chambers[idx] != TechType.None)
                    {
                        foundIdx = idx;
                        break;
                    }
                }
            }

            if (foundIdx < 0)
            {
                ErrorMessage.AddMessage(isLeft
                    ? AlfaLoc.Pick("Port torpedo revolver drum empty!", "左舷鱼雷左轮弹鼓已空！")
                    : AlfaLoc.Pick("Starboard torpedo revolver drum empty!", "右舷鱼雷左轮弹鼓已空！"));
                return false;
            }

            TechType torpedoType = chambers[foundIdx];
            chambers[foundIdx] = TechType.None;

            // Also remove 1 matching item from PDA ItemsContainer if player manually loaded it
            var container = isLeft ? LeftDrumContainer : RightDrumContainer;
            if (container != null && container.GetCount(torpedoType) > 0)
            {
                var items = container.GetItems(torpedoType);
                if (items != null && items.Count > 0)
                {
                    var item = items[0];
                    container.RemoveItem(item.item);
                    if (item.item != null) Destroy(item.item.gameObject);
                }
            }

            if (isLeft)
            {
                _lastLeftFireTime = Time.time;
                _leftCapOpenTimer = 1.6f;
            }
            else
            {
                _lastRightFireTime = Time.time;
                _rightCapOpenTimer = 1.6f;
            }

            // Advance drum by 45 degrees (exact 1/8 revolution)
            AdvanceDrum(isLeft);
            SyncDrumTorpedoVisuals();

            TotalFiredCount++;
            TriggerMuzzleShockwaveBubbleRing(isLeft);
            StartCoroutine(LaunchVanillaTorpedoRoutine(isLeft, torpedoType));
            string ammoLabel = torpedoType == TechType.WhirlpoolTorpedo
                ? AlfaLoc.Pick("Vortex Torpedo", "漩涡鱼雷")
                : AlfaLoc.Pick("Gas Torpedo", "毒气鱼雷");
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                $"Fired {ammoLabel} ({(isLeft ? "PORT" : "STBD")} Tube) | Remaining: {TotalLoadedTorpedoes}/16",
                $"发射{ammoLabel}（{(isLeft ? "左舷" : "右舷")}发射管）| 剩余备弹: {TotalLoadedTorpedoes}/16"));
            return true;
        }

        /// <summary>
        /// [B2-04] Cycles revolver drums between WhirlpoolTorpedo and GasTorpedo (`[Y]` hotkey while piloting).
        /// </summary>
        public bool CycleNextAmmoType()
        {
            if (!_initialized) Initialize();

            TechType nextType = SelectedAmmoFilter == TechType.WhirlpoolTorpedo
                ? TechType.GasTorpedo
                : TechType.WhirlpoolTorpedo;

            bool hasNext = false;
            for (int i = 0; i < ChambersPerDrum; i++)
            {
                if (_leftChambers[i] == nextType || _rightChambers[i] == nextType)
                {
                    hasNext = true;
                    break;
                }
            }
            if (!hasNext)
            {
                nextType = nextType == TechType.WhirlpoolTorpedo ? TechType.GasTorpedo : TechType.WhirlpoolTorpedo;
            }

            SelectedAmmoFilter = nextType;
            AlignDrumToAmmoType(true, nextType);
            AlignDrumToAmmoType(false, nextType);
            AlfaSoundscapeHarvester.PlayUiClick(transform.position);

            string name = nextType == TechType.WhirlpoolTorpedo
                ? AlfaLoc.Pick("Whirlpool Vortex Torpedo", "引力漩涡鱼雷")
                : AlfaLoc.Pick("Neurotoxin Gas Torpedo", "浓缩毒气鱼雷");
            ErrorMessage.AddMessage(AlfaLoc.Pick(
                $"[ALFA-705] Revolver drums indexed to: {name}",
                $"[阿尔法-705] 左轮鱼雷弹鼓已切弹就位：{name}"));
            return true;
        }

        private void AlignDrumToAmmoType(bool isLeft, TechType want)
        {
            var chambers = isLeft ? _leftChambers : _rightChambers;
            int cur = isLeft ? LeftDrumIndex : RightDrumIndex;
            for (int offset = 0; offset < ChambersPerDrum; offset++)
            {
                int idx = (cur + offset) % ChambersPerDrum;
                if (chambers[idx] == want)
                {
                    float stepAngle = 360f / Mathf.Max(1, chambersPerDrum);
                    if (isLeft)
                    {
                        LeftDrumIndex = idx;
                        _leftTargetAngle += offset * stepAngle;
                    }
                    else
                    {
                        RightDrumIndex = idx;
                        _rightTargetAngle += offset * stepAngle;
                    }
                    return;
                }
            }
        }

        private void TriggerMuzzleShockwaveBubbleRing(bool isLeft)
        {
            EnsureMuzzleBubbleRings();
            ParticleSystem ps = isLeft ? _leftMuzzleRingPs : _rightMuzzleRingPs;
            if (ps != null)
            {
                ps.Clear(true);
                ps.Play(true);
            }
        }

        private void EnsureMuzzleBubbleRings()
        {
            if (_sharedMuzzleRingMat == null)
            {
                _sharedMuzzleRingMat = AlfaSubController.CreateSafeParticleMaterial(
                    "Alfa_TorpedoMuzzleShockRing_Mat", new Color(0.75f, 0.95f, 1.0f, 0.72f), true);
            }
            if (_leftMuzzleRingPs == null && leftMuzzle != null)
                _leftMuzzleRingPs = BuildMuzzleBubbleRing("TorpedoShockRing_L", leftMuzzle);
            if (_rightMuzzleRingPs == null && rightMuzzle != null)
                _rightMuzzleRingPs = BuildMuzzleBubbleRing("TorpedoShockRing_R", rightMuzzle);
        }

        private ParticleSystem BuildMuzzleBubbleRing(string name, Transform muzzleParent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(muzzleParent, false);
            go.transform.localPosition = new Vector3(0f, 0f, 0.45f);
            go.transform.localRotation = Quaternion.identity;

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.duration = 0.65f;
            main.maxParticles = 36;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.90f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2.4f, 4.2f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.22f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.72f, 0.96f, 1.0f, 0.80f),
                new Color(0.92f, 0.99f, 1.0f, 0.50f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 28) });

            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Donut;
            sh.radius = 0.42f;
            sh.donutRadius = 0.08f;

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(new Color(0.75f, 0.96f, 1f), 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0f, 1f) });
            colLife.color = new ParticleSystem.MinMaxGradient(grad);

            var psr = go.GetComponent<ParticleSystemRenderer>();
            if (psr != null) psr.sharedMaterial = _sharedMuzzleRingMat;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        /// <summary>
        /// Advances the specified revolver drum by 1 chamber (45 degrees).
        /// </summary>
        public void AdvanceDrum(bool isLeft)
        {
            float stepAngle = 360f / Mathf.Max(1, chambersPerDrum);
            if (isLeft)
            {
                LeftDrumIndex = (LeftDrumIndex + 1) % chambersPerDrum;
                _leftTargetAngle += stepAngle;
            }
            else
            {
                RightDrumIndex = (RightDrumIndex + 1) % chambersPerDrum;
                _rightTargetAngle += stepAngle;
            }
        }

        private IEnumerator LaunchVanillaTorpedoRoutine(bool isLeft, TechType torpedoType)
        {
            if (!CachedTorpedoPrefabs.ContainsKey(torpedoType))
            {
                yield return WarmTorpedoPrefabCache();
            }

            Transform muzzle = isLeft ? leftMuzzle : rightMuzzle;
            Vector3 launchPos = muzzle != null
                ? muzzle.position + transform.forward * 1.2f
                : transform.TransformPoint(NuclearPowerGridSystem.ShipToUnityLocal(1.8f, -1.3f, isLeft ? -2.8f : 2.8f));
            Quaternion launchRot = muzzle != null ? muzzle.rotation : transform.rotation;

            GameObject torpedoObj;
            if (CachedTorpedoPrefabs.TryGetValue(torpedoType, out GameObject prefab) && prefab != null)
            {
                torpedoObj = Instantiate(prefab, launchPos, launchRot);
                torpedoObj.SetActive(true);
            }
            else
            {
                // Clean runtime fallback with real SeamothTorpedo component
                torpedoObj = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                torpedoObj.name = $"Alfa_{torpedoType}_Projectile";
                torpedoObj.transform.SetPositionAndRotation(launchPos, launchRot * Quaternion.Euler(90f, 0f, 0f));
                torpedoObj.transform.localScale = new Vector3(0.26f, 0.85f, 0.26f);
                var tr = torpedoObj.GetComponent<Renderer>();
                if (tr != null)
                {
                    tr.sharedMaterial = NuclearPowerGridSystem.CreateSafeRuntimeMaterial(
                        transform, new Color(0.85f, 0.22f, 0.14f), false, new Color(0.2f, 0.9f, 1f), 1.0f);
                }
                var rb = torpedoObj.AddComponent<Rigidbody>();
                rb.useGravity = false;
                var st = torpedoObj.AddComponent<SeamothTorpedo>();
                st.speed = TorpedoLaunchSpeed;
                st.lifeTime = TorpedoLifetime;
            }

            IgnoreSubmarineCollisions(torpedoObj);

            var torpedo = torpedoObj.GetComponent<SeamothTorpedo>();
            if (torpedo != null)
            {
                torpedo.Shoot(launchPos, launchRot, TorpedoLaunchSpeed, TorpedoLifetime);
            }
            else
            {
                var rb = torpedoObj.GetComponent<Rigidbody>();
                if (rb != null) rb.velocity = launchRot * Vector3.forward * TorpedoLaunchSpeed;
            }

            // [B2-04] Attach semi-active acoustic homing guidance (+ decoy acoustic resonance boost)
            Transform homingTarget = AcquireAcousticHomingTarget(launchPos, launchRot * Vector3.forward, out bool decoyResonance);
            if (homingTarget != null)
            {
                var guidance = torpedoObj.AddComponent<AlfaAcousticTorpedoGuidance>();
                guidance.Initialize(homingTarget, TorpedoLaunchSpeed * (decoyResonance ? 1.18f : 1.0f), decoyResonance ? 44f : 32f, 4.5f);
            }

            LastFiredTorpedo = torpedoObj;
            OnTorpedoFired?.Invoke(isLeft, torpedoType, torpedoObj);
        }

        private Transform AcquireAcousticHomingTarget(Vector3 origin, Vector3 forward, out bool decoyResonance)
        {
            decoyResonance = false;
            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            if (_subController != null && _subController.ARDomeController != null && _subController.ARDomeController.HasTorpedoLock)
            {
                Transform domeLocked = _subController.ARDomeController.CurrentLockedTarget;
                if (domeLocked != null)
                {
                    return domeLocked;
                }
            }
            Transform best = null;
            float bestScore = float.MaxValue;

            // Scan 150m forward sector (±16 deg normal, ±30 deg if lured near a CyclopsDecoy)
            Collider[] hits = Physics.OverlapSphere(origin + forward * 68f, 92f);
            List<Vector3> activeDecoys = null;
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i];
                if (c == null) continue;
                var decoy = c.GetComponentInParent<CyclopsDecoy>();
                if (decoy != null)
                {
                    if (activeDecoys == null) activeDecoys = new List<Vector3>(4);
                    activeDecoys.Add(decoy.transform.position);
                }
            }

            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i];
                if (c == null) continue;
                Creature creature = c.GetComponentInParent<Creature>();
                if (creature == null) continue;
                LiveMixin lm = creature.GetComponent<LiveMixin>();
                if (lm != null && !lm.IsAlive()) continue;

                // Prioritize hostile / large threats (AggressiveWhenSeeTarget or high HP Leviathans)
                bool isHostile = creature.GetComponent<AggressiveWhenSeeTarget>() != null || (lm != null && lm.maxHealth >= 350f);
                if (!isHostile) continue;

                Vector3 toTarget = creature.transform.position - origin;
                float dist = toTarget.magnitude;
                if (dist < 4f || dist > 155f) continue;

                bool nearDecoy = false;
                if (activeDecoys != null)
                {
                    for (int d = 0; d < activeDecoys.Count; d++)
                    {
                        if ((creature.transform.position - activeDecoys[d]).sqrMagnitude <= 65f * 65f)
                        {
                            nearDecoy = true;
                            break;
                        }
                    }
                }

                float maxConeDeg = nearDecoy ? 30f : 16f;
                float angle = Vector3.Angle(forward, toTarget / dist);
                if (angle > maxConeDeg) continue;

                float score = angle * 2.5f + dist * 0.25f - (nearDecoy ? 25f : 0f);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = creature.transform;
                    decoyResonance = nearDecoy;
                }
            }
            return best;
        }

        private void IgnoreSubmarineCollisions(GameObject torpedoObj)
        {
            if (torpedoObj == null) return;
            var subCols = GetComponentsInChildren<Collider>(true);
            var torpCols = torpedoObj.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < subCols.Length; i++)
            {
                if (subCols[i] == null) continue;
                for (int j = 0; j < torpCols.Length; j++)
                {
                    if (torpCols[j] == null) continue;
                    Physics.IgnoreCollision(subCols[i], torpCols[j], true);
                }
            }
        }

        private void Update()
        {
            if (!_initialized) Initialize();

            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            if (_subController == null) _subController = GetComponent<AlfaSubController>();
            if (_subController != null && _subController.IsPiloting && !AlfaSubController.IsAnyTextInputFocused())
            {
                if (Input.GetKeyDown(KeyCode.Y))
                {
                    CycleNextAmmoType();
                }
                else if (Input.GetMouseButtonDown(2) ||
                         ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.T)))
                {
                    FireNext(salvo: true, ignoreCooldown: false);
                }
            }

            // Smooth 45-degree drum indexing rotation around longitudinal ship axis (Unity local Z)
            float drumSpinSpeed = 160f;
            _leftCurrentAngle = Mathf.MoveTowards(_leftCurrentAngle, _leftTargetAngle, drumSpinSpeed * dt);
            _rightCurrentAngle = Mathf.MoveTowards(_rightCurrentAngle, _rightTargetAngle, drumSpinSpeed * dt);

            if (leftDrumTransform != null)
            {
                leftDrumTransform.localRotation = _leftDrumBaseRot * Quaternion.Euler(0f, 0f, _leftCurrentAngle);
            }
            if (rightDrumTransform != null)
            {
                rightDrumTransform.localRotation = _rightDrumBaseRot * Quaternion.Euler(0f, 0f, -_rightCurrentAngle);
            }

            // [A1-03] Smooth outward-tangent bow muzzle cap hinge animation so caps open flush along the outer hull cheek!
            if (_leftCapOpenTimer > 0f) _leftCapOpenTimer -= dt;
            if (_rightCapOpenTimer > 0f) _rightCapOpenTimer -= dt;

            float targetLeftCap = _leftCapOpenTimer > 0f ? MuzzleOpenDegrees : 0f;
            float targetRightCap = _rightCapOpenTimer > 0f ? MuzzleOpenDegrees : 0f;

            _leftCapCurrentAngle = Mathf.MoveTowards(_leftCapCurrentAngle, targetLeftCap, 240f * dt);
            _rightCapCurrentAngle = Mathf.MoveTowards(_rightCapCurrentAngle, targetRightCap, 240f * dt);

            if (leftMuzzleCapTransform != null)
            {
                leftMuzzleCapTransform.localRotation = _leftCapBaseRot * Quaternion.Euler(-_leftCapCurrentAngle * 0.25f, -_leftCapCurrentAngle * 0.88f, 0f);
            }
            if (rightMuzzleCapTransform != null)
            {
                rightMuzzleCapTransform.localRotation = _rightCapBaseRot * Quaternion.Euler(-_rightCapCurrentAngle * 0.25f, _rightCapCurrentAngle * 0.88f, 0f);
            }
        }

        public void OpenDrumLoaderUI(bool isLeft)
        {
            var container = isLeft ? LeftDrumContainer : RightDrumContainer;
            if (Player.main == null || Inventory.main == null || container == null) return;
            AlfaSafePdaHelper.OpenStorageDeferred(this, container, transform);
        }

        private void SyncContainerAdded(bool isLeft, InventoryItem item)
        {
            if (item == null || item.item == null) return;
            LoadTorpedo(isLeft, item.item.GetTechType());
        }

        private void SyncContainerRemoved(bool isLeft, InventoryItem item)
        {
            if (item == null || item.item == null) return;
            TechType tt = item.item.GetTechType();
            var chambers = isLeft ? _leftChambers : _rightChambers;
            for (int i = ChambersPerDrum - 1; i >= 0; i--)
            {
                if (chambers[i] == tt)
                {
                    chambers[i] = TechType.None;
                    break;
                }
            }
        }

        private static int CountLoaded(TechType[] chambers)
        {
            int c = 0;
            for (int i = 0; i < chambers.Length; i++)
                if (chambers[i] != TechType.None) c++;
            return c;
        }

        public TechType[] GetChamberSnapshot(bool isLeft)
        {
            var copy = new TechType[ChambersPerDrum];
            Array.Copy(isLeft ? _leftChambers : _rightChambers, copy, ChambersPerDrum);
            return copy;
        }

        public void RestoreChambers(TechType[] left, TechType[] right, int leftIdx, int rightIdx)
        {
            if (left != null)
                for (int i = 0; i < ChambersPerDrum && i < left.Length; i++) _leftChambers[i] = left[i];
            if (right != null)
                for (int i = 0; i < ChambersPerDrum && i < right.Length; i++) _rightChambers[i] = right[i];
            LeftDrumIndex = ((leftIdx % ChambersPerDrum) + ChambersPerDrum) % ChambersPerDrum;
            RightDrumIndex = ((rightIdx % ChambersPerDrum) + ChambersPerDrum) % ChambersPerDrum;
            _leftTargetAngle = _leftCurrentAngle = LeftDrumIndex * StepDegrees;
            _rightTargetAngle = _rightCurrentAngle = RightDrumIndex * StepDegrees;
        }

        public string GetDiagnosticsSummary()
        {
            return $"Loaded={TotalLoadedTorpedoes}/16 (L={LeftLoadedCount}, R={RightLoadedCount}), Fired={TotalFiredCount}, Filter={SelectedAmmoFilter}, DrumAngles=(L:{CurrentLeftDrumAngle:F1}deg, R:{CurrentRightDrumAngle:F1}deg), MuzzleCaps=(L:{LeftMuzzleCapAngle:F1}deg, R:{RightMuzzleCapAngle:F1}deg)";
        }

        private void OnDestroy()
        {
            if (_sharedMuzzleRingMat != null)
            {
                Destroy(_sharedMuzzleRingMat);
                _sharedMuzzleRingMat = null;
            }
        }
    }

    /// <summary>
    /// [B2-04] Lightweight semi-active acoustic torpedo homing controller (steers up to 32-44 deg/s for first 4.5s).
    /// </summary>
    public sealed class AlfaAcousticTorpedoGuidance : MonoBehaviour
    {
        private Transform _target;
        private Rigidbody _rb;
        private float _speed = 28f;
        private float _maxTurnDegPerSec = 32f;
        private float _guidanceDuration = 4.5f;
        private float _elapsed;

        public void Initialize(Transform target, float speed, float maxTurnDegPerSec, float duration)
        {
            _target = target;
            _speed = Mathf.Max(14f, speed);
            _maxTurnDegPerSec = Mathf.Clamp(maxTurnDegPerSec, 8f, 65f);
            _guidanceDuration = Mathf.Clamp(duration, 0.5f, 8.0f);
            _rb = GetComponent<Rigidbody>();
        }

        private void FixedUpdate()
        {
            if (_target == null)
            {
                enabled = false;
                return;
            }
            float dt = Time.fixedDeltaTime;
            _elapsed += dt;
            if (_elapsed > _guidanceDuration)
            {
                enabled = false;
                return;
            }

            Vector3 toTarget = _target.position - transform.position;
            if (toTarget.sqrMagnitude < 1.0f) return;

            Vector3 curDir = (_rb != null && _rb.velocity.sqrMagnitude > 1.0f)
                ? _rb.velocity.normalized
                : transform.forward;
            float maxRad = _maxTurnDegPerSec * Mathf.Deg2Rad * dt;
            Vector3 nextDir = Vector3.RotateTowards(curDir, toTarget.normalized, maxRad, 0f).normalized;
            transform.rotation = Quaternion.LookRotation(nextDir, Vector3.up);
            if (_rb != null)
            {
                _rb.velocity = nextDir * _speed;
            }
        }
    }
}
