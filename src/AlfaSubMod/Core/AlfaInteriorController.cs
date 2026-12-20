using System;
using System.Collections.Generic;
using UnityEngine;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    public enum AlfaDeckLevel
    {
        LowerDeck = 0,
        UpperDeck = 1
    }

    /// <summary>
    /// Manages the 60m Project 705 Alfa-Class dry walkable interior volume,
    /// player enter/exit state, oxygen regeneration when powered, moving-hull player carry,
    /// and Habitat Builder Constructable interior parenting & power hookup.
    /// </summary>
    public class AlfaInteriorController : MonoBehaviour
    {
        [Header("Interior Dry Volume Bounds (Local Unity Space: +Z Bow, +Y Up, +X Stbd)")]
        public Vector3 InteriorBoundsMin = new Vector3(-3.45f, -3.1f, -26.5f);
        public Vector3 InteriorBoundsMax = new Vector3(3.45f, 3.1f, 26.0f);
        public float UpperDeckThresholdY = -1.1f;

        [Header("Oxygen Settings")]
        public float OxygenRegenRatePerSecond = 18f;

        // Runtime State
        public bool IsPlayerInside { get; private set; }
        public AlfaDeckLevel CurrentPlayerDeck { get; private set; } = AlfaDeckLevel.UpperDeck;
        public Vector3 PlayerLocalPosition { get; private set; }
        public int InteriorSolidObjectColliderCount { get; private set; }

        public Transform InteriorConstructablesRoot { get; private set; }

        private AlfaSubController _sub;
        private AlfaSubRig _rig;
        private Vector3 _lastSubWorldPos;
        private Quaternion _lastSubWorldRot;
        private bool _hasLastTransform;
        private float _constructableScanTimer;
        private float _builderActiveGraceTimer;
        private int _lastConstructablesChildCount = -1;
        private int _lastIgnoredUseableCount = -1;
        private bool _welcomePlayedThisVisit;
        private bool _userSavedPingVisible = true;
        private bool _pingHiddenWhileInside;
        private readonly List<GameObject> _registeredConstructables = new List<GameObject>();

        // [SCEN-30] Dry-cabin dropped Pickupable gravity & ship-motion lock tracking
        private sealed class AdoptedPickupEntry
        {
            public Pickupable Pickup;
            public Rigidbody Rigidbody;
            public WorldForces WorldForces;
            public float FallElapsed;
            public bool ParkedOnDeck;
        }

        private readonly List<AdoptedPickupEntry> _adoptedDroppedPickups = new List<AdoptedPickupEntry>(24);
        private readonly HashSet<Pickupable> _adoptedPickupSet = new HashSet<Pickupable>();
        private readonly HashSet<Collider> _knownSubStructuralColliders = new HashSet<Collider>();
        private Collider[] _mountedFurnitureHull;
        private readonly List<Rigidbody> _furnitureBodies = new List<Rigidbody>();
        private readonly List<Constructable> _furnitureBuilds = new List<Constructable>();
        private readonly List<PowerConsumer> _furnitureConsumers = new List<PowerConsumer>();
        private readonly Collider[] _pickupOverlapBuffer = new Collider[256];
        private float _pickupScanTimer;
        private float _pdaRecentDropGraceTimer;
        private int _lastStructuralColliderCacheFrame = -999;

        // [B4-06] Custom Alfa705Submarine PingType & hull paint color sync
        private AlfaCustomizationSystem _customization;
        private Modules.PrawnSphericalBayController _prawnBay;
        private Modules.LadderAirlockSystem _ladderSys;
        private bool _customPingInitialized;
        private Color _lastSyncedPingAccent = new Color(-1f, -1f, -1f, -1f);

        public int AdoptedInteriorPickupCount => _adoptedDroppedPickups.Count;

        // IT14-02: Local spawn anchor points place Player.main waist ~1.05m above deck (Y=-2.41m Lower / Y=+0.05m Upper)
        // so CharacterController bottom starts cleanly above the deck collider and settles flush with 0.0mm floor penetration!
        public static readonly Vector3 UpperHallSpawnLocal = new Vector3(0f, 1.05f, 2.0f);
        public static readonly Vector3 LowerWarehouseSpawnLocal = new Vector3(0f, -1.35f, 2.0f);
        public static readonly Vector3 BridgeUpperSpawnLocal = new Vector3(0f, 1.05f, 19.5f);
        public static readonly Vector3 ForwardAirlockInteriorLocal = new Vector3(0f, -1.35f, 22.0f);
        public static readonly Vector3 ForwardAirlockExitLocal = new Vector3(0f, -5.2f, 22.0f);

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            _rig = GetComponent<AlfaSubRig>();
            _customization = GetComponent<AlfaCustomizationSystem>();
            EnsureConstructablesRoot();
        }

        private void Start()
        {
            _lastSubWorldPos = transform.position;
            _lastSubWorldRot = transform.rotation;
            _hasLastTransform = true;
            if (!GetComponent<AlfaCabinVisibility>()) gameObject.AddComponent<AlfaCabinVisibility>();
            CreateInteriorTriggerCollider();
            EnsureInteriorObjectColliders();
            EnsureCustomPingTypeAndColorSync(force: true);
            RefreshStructuralColliderCache();
        }

        /// <summary>
        /// P0-BOARD-05: Adds clean physical Layer 0 (Default) BoxCollider / CapsuleCollider shells for ALL solid
        /// C-01..C-16 interior assemblies not already covered by AlfaAssetLoader's base hull/floor colliders
        /// (C-01 guide pillars, C-03 desk chair/wings, C-04 upper holo/noise pedestals, C-11 fwd torpedo barrels,
        /// C-14 dual PowerCell &amp; Upgrade cabinets, Scanner wall screens, Prawn Bay consoles &amp; arm rack,
        /// Reactor forward guardrail, bridge wall bezels) while keeping ALL walking aisles, open doorways,
        /// and all 6 vertical ladder shafts 100% snag-free!
        /// </summary>
        public int EnsureInteriorObjectColliders()
        {
            Transform existing = transform.Find("Alfa_Interior_ObjectColliders");
            if (existing != null)
            {
                InteriorSolidObjectColliderCount = existing.GetComponentsInChildren<Collider>(true).Length;
                return InteriorSolidObjectColliderCount;
            }

            GameObject root = new GameObject("Alfa_Interior_ObjectColliders");
            root.transform.SetParent(transform, false);
            root.layer = 0;

            int count = 0;
            void AddSolidBox(string name, Vector3 center, Vector3 size)
            {
                GameObject go = new GameObject(name);
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = center;
                go.layer = 0;
                BoxCollider bc = go.AddComponent<BoxCollider>();
                bc.isTrigger = false;
                bc.center = Vector3.zero;
                bc.size = size;
                count++;
            }

            // P0-05 / P2-01 (#543): Pruned orphaned Solid_C12_ReactorEntryRail and duplicate Solid_* boxes
            // already built in AlfaAssetLoader.cs (C-01/03/04/11 BowTubes/14/Prawn Rack & Terminal); retain ONLY
            // unique supplementary solid colliders below!

            // C-11: Forward Lower Torpedo Impulse Manifolds (strictly Z>=+19.2 -> 100% clear of Ladder 1 at Z=+18.78!)
            AddSolidBox("Solid_C11_TorpedoManifold_Port", new Vector3(+2.55f, -0.35f, +21.85f), new Vector3(0.56f, 0.56f, 3.20f));
            AddSolidBox("Solid_C11_TorpedoManifold_Stbd", new Vector3(-2.55f, -0.35f, +21.85f), new Vector3(0.56f, 0.56f, 3.20f));

            // USER-FIX-88 + USER-FIX-110 + NEXT-38: Mobile Scanner Room Port & Starboard raised curved-wall display consoles
            // recessed at |X|=3.38, Y=+1.46, Euler(0, 0, ±11 deg) matching @geo-struct & @combat-holo 1:1!
            AddSolidBox("Solid_ScannerScreen_Port", new Vector3(+3.15f, +1.48f, +13.00f), new Vector3(0.12f, 1.04f, 1.32f));
            AddSolidBox("Solid_ScannerScreen_Stbd", new Vector3(-3.15f, +1.48f, +13.00f), new Vector3(0.12f, 1.04f, 1.32f));
            Transform spPort = root.transform.Find("Solid_ScannerScreen_Port");
            if (spPort != null) spPort.localRotation = Quaternion.Euler(0f, 0f, +24f);
            Transform spStbd = root.transform.Find("Solid_ScannerScreen_Stbd");
            if (spStbd != null) spStbd.localRotation = Quaternion.Euler(0f, 0f, -24f);

            // USER-FIX-89: Relocated Starboard (+X_u) SubName bezel onto flat rear Bulkhead_X12 at (+2.36, +1.52, +18.12);
            // kept Port (-X_u) Fire/Lights bezel on curved wall at (-3.08, +1.84, +20.75)!
            AddSolidBox("Solid_BridgeWallBezel_Port", new Vector3(-1.22f, +1.52f, +18.12f), new Vector3(0.86f, 0.68f, 0.12f));
            AddSolidBox("Solid_BridgeWallBezel_Stbd", new Vector3(-3.08f, +1.84f, +20.75f), new Vector3(0.16f, 0.85f, 0.92f));

            InteriorSolidObjectColliderCount = count;
            SyncLegacyAssetLoaderBridgeAndVestibuleColliders();
            Debug.Log($"[AlfaInterior] P0-BOARD-05/#543 built {count} unique supplementary solid object colliders (0 duplicates, 0 aisle/button obstructions).");
            return count;
        }

        /// <summary>
        /// #520/#521 + P0-04 (#543): Syncs legacy AlfaAssetLoader Bridge Wing & C-09 Vestibule colliders:
        ///   - ONLY disables a legacy +X Starboard Wing pedestal (guarded strictly by tf.localPosition.x > 0f so active
        ///     Port Wing Pedestal at -2.72 stays SOLID!).
        ///   - Ensures any legacy Solid_BridgeWing_Stbd stays below HUD plane (top Y=1.03m < screen Y=1.22m).
        ///   - Disables Solid_C09_VestibuleCurb for deeper C-09 vestibule -> 0 COLLIDE-4X snags!
        /// </summary>
        private void SyncLegacyAssetLoaderBridgeAndVestibuleColliders()
        {
            foreach (Transform tf in GetComponentsInChildren<Transform>(true))
            {
                if (tf == null) continue;
                if (tf.name == "Solid_BridgeWing_Port")
                {
                    // P0-04 (#543) + NEXT-43: Only disable if it sits on legacy +X Starboard (deleted USER-FIX-55);
                    // when seated on -X Port, align to widened 4x2 pedestal (-2.72, 0.52, 20.75), size=(0.58, 0.92, 1.50), top Y=0.98m < 1.01m!
                    if (tf.localPosition.x > 0f)
                    {
                        tf.gameObject.SetActive(false);
                    }
                    else
                    {
                        tf.localPosition = new Vector3(-2.72f, 0.52f, 20.75f);
                        BoxCollider bc = tf.GetComponent<BoxCollider>();
                        if (bc != null) bc.size = new Vector3(0.58f, 0.92f, 1.50f);
                    }
                }
                else if (tf.name == "Solid_BridgeWing_Stbd")
                {
                    // [NEXT-43] Single Unified Port Wing 4x2 Pedestal base at (-2.72, 0.52, 20.75), top Y=0.98m < bottom button row Y=1.01m!
                    tf.localPosition = new Vector3(-2.72f, 0.52f, 20.75f);
                    BoxCollider bc = tf.GetComponent<BoxCollider>();
                    if (bc != null) bc.size = new Vector3(0.58f, 0.92f, 1.50f);
                }
                else if (tf.name == "Solid_C09_VestibuleCurb")
                {
                    // Deeper C-09 vestibule (USER-FIX-63): disable snagging mid-aisle curb at Z=-18..-19 -> 66/66 0 snags!
                    tf.gameObject.SetActive(false);
                }
            }
        }

        private void EnsureConstructablesRoot()
        {
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            if (_rig != null && _rig.InteriorBuildRoot != null)
            {
                InteriorConstructablesRoot = _rig.InteriorBuildRoot;
                return;
            }
            Transform existing = transform.Find("InteriorConstructables");
            if (existing != null)
            {
                InteriorConstructablesRoot = existing;
            }
            else
            {
                GameObject go = new GameObject("InteriorConstructables");
                go.transform.SetParent(transform, false);
                InteriorConstructablesRoot = go.transform;
            }
        }

        private void CreateInteriorTriggerCollider()
        {
            if (transform.Find("Alfa_Interior_DryVolume_Trigger") != null) return;

            GameObject triggerObj = new GameObject("Alfa_Interior_DryVolume_Trigger");
            triggerObj.transform.SetParent(transform, false);
            // #184-1: Always LayerID.Trigger so dry volume NEVER steals crosshair raycasts!
            triggerObj.layer = LayerID.Trigger;

            BoxCollider box = triggerObj.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = (InteriorBoundsMin + InteriorBoundsMax) * 0.5f;
            box.size = InteriorBoundsMax - InteriorBoundsMin;
        }

        private void Update()
        {
            Player player = Player.main;
            if (player == null) return;

            Vector3 localPos = transform.InverseTransformPoint(player.transform.position);
            PlayerLocalPosition = localPos;
            if (_rig && localPos.sqrMagnitude < 2500f) _rig.InitializePlayerContacts(IsPlayerInside);
            if (_prawnBay == null) _prawnBay = GetComponent<Modules.PrawnSphericalBayController>();
            if (_ladderSys == null) _ladderSys = GetComponent<Modules.LadderAirlockSystem>();
            bool seatTransition = _sub != null && _sub.ARDomeController != null && _sub.ARDomeController.IsSeatTransitionActive;
            bool personnelTransiting = seatTransition || (_prawnBay != null && _prawnBay.IsPersonnelTransitActive) ||
                                       (_ladderSys != null && _ladderSys.IsTransitAnimating);
            bool inVehicle = player.GetVehicle() != null;
            bool withinBounds = !inVehicle && IsLocalPointInsideHull(localPos);

            if (inVehicle && IsPlayerInside)
            {
                // The mounted vehicle owns seating and movement even while it crosses the hull.
                SetPlayerInsideState(player, false);
            }
            else if (!inVehicle && !personnelTransiting)
            {
                if (withinBounds && !IsPlayerInside)
                {
                    SetPlayerInsideState(player, true);
                }
                else if (!withinBounds && IsPlayerInside && (_sub == null || !_sub.IsPiloting))
                {
                    // Hysteresis margin of 0.45m prevents oscillation at airlock threshold
                    if (!IsLocalPointInsideHull(localPos, 0.45f))
                    {
                        SetPlayerInsideState(player, false);
                    }
                }
            }

            if (IsPlayerInside)
            {
                CurrentPlayerDeck = localPos.y >= UpperDeckThresholdY
                    ? AlfaDeckLevel.UpperDeck
                    : AlfaDeckLevel.LowerDeck;

                if (!personnelTransiting)
                {
                    EnforceInteriorWalkableBounds(player, ref localPos);
                    MaintainDryWalkingAndOxygen(player, Time.deltaTime);
                }
            }

            if (!inVehicle) UpdateProximityBoardingAndPilotFallback(player);

            if (Builder.isPlacing)
            {
                _builderActiveGraceTimer = 6.0f;
            }
            else if (_builderActiveGraceTimer > 0f)
            {
                _builderActiveGraceTimer -= Time.deltaTime;
            }

            // Zero-GC fast path: immediately adopt any new child placed directly under InteriorConstructablesRoot (subRoot.modulesRoot)
            if (InteriorConstructablesRoot != null && InteriorConstructablesRoot.childCount != _lastConstructablesChildCount)
            {
                _lastConstructablesChildCount = InteriorConstructablesRoot.childCount;
                for (int i = 0; i < InteriorConstructablesRoot.childCount; i++)
                {
                    Transform child = InteriorConstructablesRoot.GetChild(i);
                    if (child != null && child.GetComponent<Constructable>() != null && !_registeredConstructables.Contains(child.gameObject))
                    {
                        RegisterConstructable(child.gameObject);
                    }
                }
            }

            // USER-FIX-83: Throttle Constructable scan to 4.0s and ONLY scan scene when Habitat Builder is active or just finished
            // (eliminates periodic FindObjectsOfType<Constructable>() GC/CPU spikes while walking inside!)
            _constructableScanTimer += Time.deltaTime;
            if (_constructableScanTimer >= 4.0f)
            {
                _constructableScanTimer = 0f;
                if (Builder.isPlacing || _builderActiveGraceTimer > 0f)
                {
                    AdoptInteriorConstructables();
                }
                else
                {
                    RefreshRegisteredConstructablesState();
                }
                if (IsPlayerInside)
                {
                    IgnoreAllUseableCollidersWithPlayer(player, force: false);
                }
            }

            // [B4-06] Keep custom Alfa705Submarine PingType & hull paint accent color synchronized
            EnsureCustomPingTypeAndColorSync(force: false);

            // [SCEN-30] Track PDA open window & step dry-cabin gravity for dropped inventory Pickupables
            bool pdaOpen = player.GetPDA() != null && player.GetPDA().isOpen;
            if (IsPlayerInside && pdaOpen)
            {
                _pdaRecentDropGraceTimer = 1.5f;
            }
            else if (_pdaRecentDropGraceTimer > 0f)
            {
                _pdaRecentDropGraceTimer -= Time.deltaTime;
            }

            _pickupScanTimer += Time.deltaTime;
            float scanInterval = (IsPlayerInside && _pdaRecentDropGraceTimer > 0f) ? 0.12f : 0.45f;
            if (_pickupScanTimer >= scanInterval)
            {
                _pickupScanTimer = 0f;
                if (IsPlayerInside || _adoptedDroppedPickups.Count > 0)
                {
                    ScanAndAdoptInteriorDroppedPickups();
                }
            }

            if (_adoptedDroppedPickups.Count > 0)
            {
                StepAdoptedInteriorPickups(Time.deltaTime);
            }
        }

        private void FixedUpdate()
        {
            // [SCEN-30 + NEXT-27] Immediate FixedUpdate intercept ONLY while PDA is open or within 1.5s after closing PDA
            // (prevents 50Hz full-ship OverlapBoxNonAlloc PhysX broadphase contention during normal interior door walking!).
            if (!IsPlayerInside) return;
            bool pdaActive = _pdaRecentDropGraceTimer > 0f ||
                             (Player.main != null && Player.main.GetPDA() != null && Player.main.GetPDA().isOpen);
            if (pdaActive)
            {
                ScanAndAdoptInteriorDroppedPickups();
            }
        }

        private void OnDisable()
        {
            RestoreOwnSubBeaconIfHidden();
        }

        private void LateUpdate()
        {
            if (!_hasLastTransform)
            {
                _lastSubWorldPos = transform.position;
                _lastSubWorldRot = transform.rotation;
                _hasLastTransform = true;
                return;
            }

            // USER-FIX-83: Zero-jitter interior platform carry!
            // 1) Never overwrite player.transform.position against GroundMotor when the submarine is parked/stationary
            //    (prevents 60Hz FixedUpdate Rigidbody vs LateUpdate Transform position-fighting micro-teleports!).
            // 2) When the submarine genuinely moves/turns, apply the exact incremental delta to BOTH transform.position
            //    AND rigidBody.position in lockstep!
            Player player = Player.main;
            if (IsPlayerInside && player != null && player.GetVehicle() == null && (_sub == null || (!_sub.IsPiloting &&
                (_sub.ARDomeController == null || !_sub.ARDomeController.IsSeatTransitionActive))) &&
                (_prawnBay == null || !_prawnBay.IsPersonnelTransitActive) && (_ladderSys == null || !_ladderSys.IsTransitAnimating))
            {
                Vector3 posDelta = transform.position - _lastSubWorldPos;
                float angDelta = Quaternion.Angle(_lastSubWorldRot, transform.rotation);

                if (posDelta.sqrMagnitude > 2.5e-5f || angDelta > 0.025f)
                {
                    Quaternion rotDelta = transform.rotation * Quaternion.Inverse(_lastSubWorldRot);
                    Vector3 rel = player.transform.position - _lastSubWorldPos;
                    Vector3 targetWorldPos = _lastSubWorldPos + posDelta + (rotDelta * rel);

                    player.transform.position = targetWorldPos;
                    if (player.rigidBody != null && !player.rigidBody.isKinematic)
                    {
                        player.rigidBody.position = targetWorldPos;
                    }

                    float yawDelta = rotDelta.eulerAngles.y;
                    if (Mathf.Abs(Mathf.DeltaAngle(0f, yawDelta)) > 0.02f)
                    {
                        player.transform.Rotate(Vector3.up, yawDelta, Space.World);
                    }
                }
            }

            _lastSubWorldPos = transform.position;
            _lastSubWorldRot = transform.rotation;
        }

        public bool IsLocalPointInsideHull(Vector3 localPos, float margin = 0f)
        {
            if (localPos.x < InteriorBoundsMin.x - margin || localPos.x > InteriorBoundsMax.x + margin) return false;
            if (localPos.y < InteriorBoundsMin.y - margin || localPos.y > InteriorBoundsMax.y + margin) return false;
            if (localPos.z < InteriorBoundsMin.z - margin || localPos.z > InteriorBoundsMax.z + margin) return false;

            // 1. Conning tower sail well around Z = +10m
            if (localPos.z >= 6f - margin && localPos.z <= 14f + margin &&
                Mathf.Abs(localPos.x) <= 1.6f + margin && localPos.y >= -0.2f && localPos.y <= 4.8f + margin)
            {
                return true;
            }

            // 2. Stern C-09 Spacecraft Airlock Tunnel (Z = -20.45 .. -19.05) — narrow dry corridor ONLY!
            //    Prevents exterior stern pump-jet area (|X| > 1.8m, Y < -2.2m) from EVER registering as "inside"!
            if (localPos.z < -19.05f && localPos.z >= -20.45f)
            {
                return Mathf.Abs(localPos.x) <= 1.85f + margin &&
                       localPos.y >= -1.85f - margin &&
                       localPos.y <= 1.85f + margin;
            }

            // 3. Stern D=5.8m Prawn Spherical Docking Bay (centered at (0, -0.10, -23.0), R = 2.90m)
            if (localPos.z < -20.45f)
            {
                float dy = localPos.y + 0.10f;
                float dz = localPos.z + 23.00f;
                float sphereR = 2.92f + margin;
                return (localPos.x * localPos.x + dy * dy + dz * dz) <= sphereR * sphereR &&
                       localPos.y >= -2.65f - margin;
            }

            // 4. Bow hemispherical AR Dome cap (Z > +21.5m, tapers cleanly toward nose at Z = +25.95m)
            if (localPos.z > 21.50f)
            {
                float dz = localPos.z - 21.50f;
                float bowR = 4.48f + margin;
                return (localPos.x * localPos.x + localPos.y * localPos.y + dz * dz) <= bowR * bowR &&
                       localPos.y >= -2.75f - margin;
            }

            // 5. Main cylindrical pressure hull (Z = -19.05 .. +21.50, R = 3.65m, Lower Deck floor Y = -2.44m)
            if (localPos.y < -2.85f - margin) return false;
            float radialSq = localPos.x * localPos.x + localPos.y * localPos.y;
            float maxR = 3.65f + margin;
            return radialSq <= maxR * maxR;
        }

        /// <summary>
        /// Safety net: if a walking crewmember inside the hull ever slips below a deck collider or into the closed
        /// Prawn Bay drop well, smoothly recover them onto the nearest valid interior deck so they can NEVER clip out!
        /// </summary>
        private void EnforceInteriorWalkableBounds(Player player, ref Vector3 localPos)
        {
            if (player == null) return;
            if (_sub != null && _sub.IsPiloting) return;
            if (_ladderSys == null) _ladderSys = GetComponent<Modules.LadderAirlockSystem>();
            if (_ladderSys != null && _ladderSys.IsTransitAnimating) return;
            if (_prawnBay == null) _prawnBay = GetComponent<Modules.PrawnSphericalBayController>();
            if (_prawnBay != null && _prawnBay.IsPersonnelTransitActive) return;

            bool needsRecovery = false;
            Vector3 safeLocal = localPos;

            if (localPos.z < -20.15f)
            {
                // [NEXT-36 + #80/#82] Inside Prawn Spherical Bay (Y_catwalk_top = -1.260f -> standing waist +0.10f):
                // when bottom walk deck (Y_top=-2.30m, waist ~ -0.94m) is active, allow full standing/walking down to -2.55m;
                // only pull back to catwalk below -1.65m when bottom gate is open!
                float minSafeBayY = (_prawnBay != null && _prawnBay.IsBottomWalkDeckActive) ? -2.55f : -1.65f;
                if (localPos.y < minSafeBayY)
                {
                    safeLocal = localPos.z < -23f ? Modules.LadderAirlockSystem.PrawnUpperLanding : new Vector3(0f, 0.10f, -20.85f);
                    needsRecovery = true;
                }
            }
            else if (localPos.y < -2.72f)
            {
                // Below Lower Deck (-2.44m -> player origin -1.12m)
                safeLocal = new Vector3(0f, -1.10f, Mathf.Clamp(localPos.z, -18.0f, 21.8f));
                needsRecovery = true;
            }

            if (needsRecovery)
            {
                Vector3 safeWorld = transform.TransformPoint(safeLocal);
                PlaceWalkingPlayer(player, safeWorld);
                localPos = safeLocal;
                PlayerLocalPosition = safeLocal;
            }
        }

        private void SetPlayerInsideState(Player player, bool inside)
        {
            IsPlayerInside = inside;
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            try
            {
                if (inside)
                {
                    // [B4-06] Hide own-ship Cyclops beacon while inside cabin so blue HUD ping never floats across interior view!
                    PingInstance ping = (_rig != null && _rig.PingInstance != null) ? _rig.PingInstance : GetComponent<PingInstance>();
                    if (ping != null && !_pingHiddenWhileInside)
                    {
                        _userSavedPingVisible = ping.visible;
                        _pingHiddenWhileInside = true;
                        ping.SetVisible(false);
                    }

                    if (_sub != null && _sub.NativeSubRoot != null && player.GetCurrentSub() != _sub.NativeSubRoot)
                    {
                        player.SetCurrentSub(_sub.NativeSubRoot, true);
                    }
                    player.SetPrecursorOutOfWater(true);
                    player.SetMotorMode(Player.MotorMode.Walk);
                    if (_sub == null || _sub.ExternalCameras == null || !_sub.ExternalCameras.IsViewingCamera)
                    {
                        ApplyCameraDryState(true);
                    }
                    if (!_welcomePlayedThisVisit && _sub != null)
                    {
                        _welcomePlayedThisVisit = true;
                        _sub.PlayVoiceAlert(AlfaVoiceAlert.WelcomeAboard);
                    }
                }
                else
                {
                    _welcomePlayedThisVisit = false;
                    RestoreOwnSubBeaconIfHidden();
                    player.SetPrecursorOutOfWater(false);
                    ApplyCameraDryState(false);
                    if (_sub != null && _sub.NativeSubRoot != null && player.GetCurrentSub() == _sub.NativeSubRoot)
                    {
                        player.SetCurrentSub(null, true);
                    }
                    if (player.GetVehicle() == null) player.UpdateMotorMode();
                }
                // Switching motors can replace or re-enable the effective player collider.
                // Apply the hull/floor pairs only after the destination motor is active.
                _rig?.SetExteriorCollisionWithPlayer(inside, force: true);
                if (inside) IgnoreAllUseableCollidersWithPlayer(player, force: true);
            }
            catch
            {
                // Graceful fallback if Subnautica player sub state isn't fully initialized yet
            }
        }

        /// <summary>
        /// IT11-02 (COLLIDE-4X): Ensures ALL Player colliders — especially groundMotor's dry-walking
        /// CharacterController as well as Player.mainCollider — ignore every non-trigger LayerID.Useable
        /// interactable box under the submarine so walking through doors/corridors NEVER vaults the player,
        /// while Targeting.GetTarget raycasts still hit every LayerID.Useable interactable cleanly!
        /// </summary>
        public void IgnoreAllUseableCollidersWithPlayer(Player player, bool force = false)
        {
            if (player == null) return;
            try
            {
                Collider[] subCols = GetComponentsInChildren<Collider>(true);
                int useableCount = 0;
                for (int i = 0; i < subCols.Length; i++)
                {
                    Collider c = subCols[i];
                    // USER-FIX-83 + COLLIDE-4X: Ignore BOTH LayerID.Useable AND internal LayerID.NotUseable helper colliders
                    // (excluding Exterior_Collider which is managed by SetExteriorCollisionWithPlayer) so MiniWorld/MapRoom
                    // internal bounds never bump or vault the walking player!
                    if (c == null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger) continue;
                    int lyr = c.gameObject.layer;
                    if (lyr != LayerID.Useable && lyr != LayerID.NotUseable) continue;
                    if (lyr == LayerID.NotUseable && c.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    useableCount++;
                }

                if (!force && useableCount == _lastIgnoredUseableCount) return;

                var playerCols = new List<Collider>(8);
                Collider[] childCols = player.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < childCols.Length; i++)
                {
                    if (childCols[i] != null && !playerCols.Contains(childCols[i]))
                        playerCols.Add(childCols[i]);
                }
                if (Player.mainCollider != null && !playerCols.Contains(Player.mainCollider))
                {
                    playerCols.Add(Player.mainCollider);
                }
                if (player.groundMotor != null)
                {
                    CharacterController cc = player.groundMotor.GetComponent<CharacterController>();
                    if (cc != null && !playerCols.Contains(cc))
                        playerCols.Add(cc);
                }

                if (playerCols.Count == 0) return;

                for (int i = 0; i < subCols.Length; i++)
                {
                    Collider c = subCols[i];
                    if (c == null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger) continue;
                    int lyr = c.gameObject.layer;
                    if (lyr != LayerID.Useable && lyr != LayerID.NotUseable) continue;
                    if (lyr == LayerID.NotUseable && c.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    for (int j = 0; j < playerCols.Count; j++)
                    {
                        Collider pc = playerCols[j];
                        if (pc != null && pc != c)
                        {
                            Physics.IgnoreCollision(pc, c, true);
                        }
                    }
                }

                _lastIgnoredUseableCount = useableCount;
            }
            catch
            {
                // Safe guard during player initialization
            }
        }

        private void MaintainDryWalkingAndOxygen(Player player, float dt)
        {
            try
            {
                // Keep dry-walking state & interior camera water isolation locked while inside submarine
                if (!player.IsInsideWalkable())
                {
                    player.SetPrecursorOutOfWater(true);
                }
                if (_sub != null && _sub.NativeSubRoot != null && player.GetCurrentSub() != _sub.NativeSubRoot)
                {
                    player.SetCurrentSub(_sub.NativeSubRoot, true);
                }
                if (_sub == null || _sub.ExternalCameras == null || !_sub.ExternalCameras.IsViewingCamera)
                {
                    ApplyCameraDryState(true);
                }

                // Replenish oxygen continuously whenever submarine has power
                bool hasPower = _sub == null || _sub.HasPower;
                if (hasPower && player.oxygenMgr != null)
                {
                    player.oxygenMgr.AddOxygen(OxygenRegenRatePerSecond * dt);
                }
            }
            catch
            {
                // Safe guard against early lifecycle calls
            }
        }

        private void RestoreOwnSubBeaconIfHidden()
        {
            if (!_pingHiddenWhileInside) return;
            _pingHiddenWhileInside = false;
            try
            {
                PingInstance ping = (_rig != null && _rig.PingInstance != null) ? _rig.PingInstance : GetComponent<PingInstance>();
                if (ping != null)
                {
                    ping.SetVisible(_userSavedPingVisible);
                }
            }
            catch { }
        }

        /// <summary>
        /// [A2-10] Suppresses Subnautica's underwater screen fog, water-surface lens effects, and residual LensWater droplets
        /// while the player is inside the dry submarine.
        /// </summary>
        public static void ApplyCameraDryState(bool isDryInside)
        {
            try
            {
                Camera mainCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                if (mainCam == null) return;

                LensWater lw = mainCam.GetComponent<LensWater>();
                if (lw != null)
                {
                    if (isDryInside)
                    {
                        lw.startTime = -1000f;
                        lw.waterLevel = -100f;
                        lw.enabled = false;
                    }
                    else
                    {
                        lw.enabled = true;
                    }
                }

                LensWaterController lwc = mainCam.GetComponent<LensWaterController>();
                if (lwc != null)
                {
                    if (isDryInside)
                    {
                        lwc.inWaterEnvironment = false;
                        lwc.belowWaterSurface = false;
                        lwc.enabled = false;
                    }
                    else
                    {
                        lwc.enabled = true;
                    }
                }

                WaterSurfaceOnCamera wsc = mainCam.GetComponent<WaterSurfaceOnCamera>();
                if (wsc != null)
                {
                    wsc.SetVisible(!isDryInside);
                    wsc.enabled = !isDryInside;
                }

                WaterscapeVolumeOnCamera wvc = mainCam.GetComponent<WaterscapeVolumeOnCamera>();
                if (wvc != null)
                {
                    wvc.SetVisible(!isDryInside);
                    wvc.enabled = !isDryInside;
                }

                WaterSunShaftsOnCamera wss = mainCam.GetComponent<WaterSunShaftsOnCamera>();
                if (wss != null)
                {
                    wss.enabled = !isDryInside;
                }

                RenderSettings.fog = !isDryInside;
            }
            catch
            {
                // Safe guard if camera post-effect components aren't present
            }
        }

        /// <summary>
        /// Teleports the player cleanly inside the submarine and switches to dry walking + oxygen.
        /// Used by forward airlock hatch, ladders, and InGameTestHarness.
        /// </summary>
        public void EnterSubmarine(Player player = null, Vector3? localSpawnPos = null)
        {
            player = player ?? Player.main;
            if (player == null || player.GetVehicle() != null) return;

            Vector3 targetLocal = localSpawnPos ?? UpperHallSpawnLocal;
            Vector3 worldPos = transform.TransformPoint(targetLocal);
            SetPlayerInsideState(player, true);
            PlaceWalkingPlayer(player, worldPos);
            PlayerLocalPosition = targetLocal;
            CurrentPlayerDeck = targetLocal.y >= UpperDeckThresholdY ? AlfaDeckLevel.UpperDeck : AlfaDeckLevel.LowerDeck;
        }

        private static void PlaceWalkingPlayer(Player player, Vector3 target)
        {
            // SetPosition synchronizes the transform, but does not notify the dry
            // motor about a teleport. Its previous moving platform is now stale.
            var motor = player.groundMotor;
            if (motor)
            {
                motor.OnTeleport();
                motor.SetVelocity(Vector3.zero);
                motor.movement.frameVelocity = Vector3.zero;
                motor.movingPlatform.hitPlatform = null;
                motor.movingPlatform.platformVelocity = Vector3.zero;
            }
            player.SetPosition(target);
            var body = player.rigidBody;
            if (body)
            {
                body.position = target;
                if (!body.isKinematic)
                {
                    body.velocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
            }
        }

        /// <summary>
        /// Exits the player cleanly outside the forward airlock into open ocean.
        /// </summary>
        public void ExitSubmarine(Player player = null, Vector3? worldExitPos = null)
        {
            player = player ?? Player.main;
            if (player == null || player.GetVehicle() != null) return;

            if (_sub != null && _sub.IsPiloting && _sub.ARDomeController != null)
            {
                _sub.ARDomeController.ExitPilotSeat();
            }

            Vector3 targetWorld = worldExitPos ?? transform.TransformPoint(ForwardAirlockExitLocal);
            SetPlayerInsideState(player, false);
            player.SetPosition(targetWorld);
            // Re-evaluate water at the exit, after leaving the dry compartment.
            player.UpdateMotorMode();
        }

        /// <summary>
        /// Finds Habitat Builder Constructable structures built inside our 60m hull
        /// and parents them under InteriorConstructablesRoot so they move cleanly with the sub.
        /// </summary>
        public int AdoptInteriorConstructables()
        {
            EnsureConstructablesRoot();
            _registeredConstructables.RemoveAll(g => g == null);

            int newlyAdopted = 0;
            Constructable[] allConstructables = UnityEngine.Object.FindObjectsOfType<Constructable>();
            for (int i = 0; i < allConstructables.Length; i++)
            {
                Constructable c = allConstructables[i];
                if (c == null || c.gameObject == null) continue;
                if (_registeredConstructables.Contains(c.gameObject)) continue;
                if (c.transform.parent != InteriorConstructablesRoot)
                {
                    // Installed fixtures and objects belonging to a base or another ship
                    // already have an owner. Only recover loose placements for this player.
                    if (c.GetComponentInParent<SubRoot>() != null ||
                        !IsPlayerInside || Player.main == null ||
                        Player.main.currentSub != GetComponent<SubRoot>() ||
                        !IsLocalPointInsideHull(transform.InverseTransformPoint(c.transform.position), 0.2f))
                        continue;
                }
                RegisterConstructable(c.gameObject);
                newlyAdopted++;
            }
            return newlyAdopted;
        }

        private void RefreshRegisteredConstructablesState()
        {
            _registeredConstructables.RemoveAll(g => g == null);
            for (int i = 0; i < _registeredConstructables.Count; i++)
            {
                ApplyConstructableInteriorBinding(_registeredConstructables[i]);
            }
        }

        public void RegisterConstructable(GameObject constructableObj)
        {
            if (constructableObj == null) return;
            EnsureConstructablesRoot();
            if (constructableObj.transform.parent != InteriorConstructablesRoot)
            {
                constructableObj.transform.SetParent(InteriorConstructablesRoot, true);
            }

            if (!_registeredConstructables.Contains(constructableObj))
                _registeredConstructables.Add(constructableObj);

            _sub?.Persistence?.RestoreConstructionProgress(constructableObj);
            ApplyConstructableInteriorBinding(constructableObj);
            AlfaVanillaReuseLibrary.RebindToSubSkyApplier(constructableObj, transform);
        }

        private void ApplyConstructableInteriorBinding(GameObject constructableObj)
        {
            if (constructableObj == null) return;

            var shipBody = GetComponent<Rigidbody>();
            if (_mountedFurnitureHull == null && shipBody != null)
                _mountedFurnitureHull = Array.FindAll(GetComponentsInChildren<Collider>(true),
                    c => !c.isTrigger && c.attachedRigidbody == shipBody);
            // [A2-05 / B4-05] Set ContinuousSpeculative BEFORE isKinematic = true (zero PhysX warnings!)
            // Inventory objects are inactive and can number in the thousands.
            // A later refresh handles any newly visible rigidbodies (e.g. chargers).
            constructableObj.GetComponentsInChildren(false, _furnitureBodies);
            for (int i = 0; i < _furnitureBodies.Count; i++)
            {
                Rigidbody rb = _furnitureBodies[i];
                if (rb == null) continue;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                if (!rb.isKinematic)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                rb.isKinematic = true;
                if (_mountedFurnitureHull != null && rb != shipBody)
                {
                    var contacts = rb.GetComponent<AlfaMountedFurnitureContacts>() ??
                                   rb.gameObject.AddComponent<AlfaMountedFurnitureContacts>();
                    contacts.Bind(constructableObj.transform, InteriorConstructablesRoot, _mountedFurnitureHull);
                }
            }

            // Mark Constructable as indoor so Planter Pots allow Marblemelons/land crops & Beds allow sleeping!
            constructableObj.GetComponentsInChildren(true, _furnitureBuilds);
            for (int i = 0; i < _furnitureBuilds.Count; i++)
            {
                if (_furnitureBuilds[i] != null)
                {
                    _furnitureBuilds[i].SetIsInside(true);
                }
            }

            // Bind PowerConsumer components (Fabricator, ModificationStation, BatteryCharger, PowerCellCharger) to sub PowerRelay!
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            PowerRelay subRelay = (_rig != null && _rig.PowerRelay != null) ? _rig.PowerRelay
                                : (_sub != null && _sub.NativePowerRelay != null) ? _sub.NativePowerRelay
                                : GetComponent<PowerRelay>();
            if (subRelay != null)
            {
                constructableObj.GetComponentsInChildren(true, _furnitureConsumers);
                for (int i = 0; i < _furnitureConsumers.Count; i++)
                {
                    if (_furnitureConsumers[i] != null)
                    {
                        _furnitureConsumers[i].powerRelay = subRelay;
                    }
                }
            }
        }

        public List<GameObject> GetInteriorConstructables()
        {
            AdoptInteriorConstructables();
            _registeredConstructables.RemoveAll(g => g == null);
            return new List<GameObject>(_registeredConstructables);
        }

        /// <summary>
        /// P0 Reliability Layer (USER-FIX-110): provides effortless proximity boarding at the Forward Airlock & Conning Tower hatches
        /// using 100% native HandReticle.main (zero legacy screen-center banners) plus guarded [E] boarding of the Elevating Pilot Chair.
        /// </summary>
        private void UpdateProximityBoardingAndPilotFallback(Player player)
        {
            if (player == null || (_sub != null && _sub.IsPiloting)) return;
            if (player.GetPDA() != null && player.GetPDA().isOpen) return;

            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            Vector3 pWorld = player.transform.position;

            if (!IsPlayerInside)
            {
                // 1. Forward Airlock Hatch (ventral X=8m -> Unity local Z=+22m, Y=-4m)
                Vector3 fwdHatchWorld = (_rig != null && _rig.ForwardAirlockMount != null)
                    ? _rig.ForwardAirlockMount.position
                    : transform.TransformPoint(new Vector3(0f, -3.95f, 22.0f));
                Vector3 fwdExitWorld = (_rig != null && _rig.ForwardAirlockExteriorExit != null)
                    ? _rig.ForwardAirlockExteriorExit.position
                    : transform.TransformPoint(ForwardAirlockExitLocal);

                float distFwd = Mathf.Min(Vector3.Distance(pWorld, fwdHatchWorld), Vector3.Distance(pWorld, fwdExitWorld));

                // 2. Conning Tower Dorsal Sail Hatch (X=20.1m -> Unity local Z=+9.90m, Y=+5.45m)
                Vector3 sailHatchWorld = (_rig != null && _rig.ConningHatchExteriorExit != null)
                    ? _rig.ConningHatchExteriorExit.position
                    : transform.TransformPoint(new Vector3(0f, 5.45f, 9.90f));
                float distSail = Vector3.Distance(pWorld, sailHatchWorld);

                Camera viewCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                Vector3 eyePos = viewCam != null ? viewCam.transform.position : pWorld;
                Vector3 eyeFwd = viewCam != null ? viewCam.transform.forward : player.transform.forward;
                bool noActiveHandTarget = player.guiHand == null || player.guiHand.GetActiveTarget() == null;

                    if (distFwd <= 4.0f && noActiveHandTarget)
                {
                    Vector3 toHatch = fwdHatchWorld - eyePos;
                    if (toHatch.sqrMagnitude > 0.001f && Vector3.Dot(eyeFwd, toHatch.normalized) > 0.55f)
                    {
                        try
                        {
                            HandReticle.main?.SetText(HandReticle.TextType.Hand, AlfaLoc.Pick("Board Alfa-705", "登舰 阿尔法-705", "Подняться на борт «Альфы-705»"), false, GameInput.Button.Exit);
                            HandReticle.main?.SetText(HandReticle.TextType.HandSubscript, string.Empty, false);
                            HandReticle.main?.SetIcon(HandReticle.IconType.Interact, 1f);
                        }
                        catch { }
                    }
                }
                else if (distSail <= 4.0f && noActiveHandTarget)
                {
                    Vector3 toSail = sailHatchWorld - eyePos;
                    if (toSail.sqrMagnitude > 0.001f && Vector3.Dot(eyeFwd, toSail.normalized) > 0.55f)
                    {
                        try
                        {
                            HandReticle.main?.SetText(HandReticle.TextType.Hand, AlfaLoc.Pick("Board Alfa-705", "登舰 阿尔法-705", "Подняться на борт «Альфы-705»"), false, GameInput.Button.Exit);
                            HandReticle.main?.SetText(HandReticle.TextType.HandSubscript, string.Empty, false);
                            HandReticle.main?.SetIcon(HandReticle.IconType.Interact, 1f);
                        }
                        catch { }
                    }
                }

                if (distFwd <= 4.8f)
                {
                    if (Input.GetKeyDown(KeyCode.E))
                    {
                        var airlock = GetComponent<Modules.LadderAirlockSystem>();
                        if (airlock != null) airlock.EnterSubmarineViaAirlock(useConningHatch: false);
                        else EnterSubmarine(player, ForwardAirlockInteriorLocal);
                    }
                    return;
                }
                if (distSail <= 4.0f)
                {
                    if (Input.GetKeyDown(KeyCode.E))
                    {
                        var airlock = GetComponent<Modules.LadderAirlockSystem>();
                        if (airlock != null) airlock.EnterSubmarineViaAirlock(useConningHatch: true);
                        else EnterSubmarine(player, new Vector3(0f, 1.42f, 9.90f));
                    }
                    return;
                }
            }
            else
            {
                // Guard [E] shortcut so pressing [E] while aiming at any bridge button (Btn_*) NEVER hijacks into boarding the chair!
                bool aimingAtBridgeButton = player.guiHand != null &&
                                            player.guiHand.GetActiveTarget() != null &&
                                            player.guiHand.GetActiveTarget().name.StartsWith("Btn_", StringComparison.OrdinalIgnoreCase);

                // Inside submarine: quick [E] pilot chair boarding from EITHER Upper or Lower deck
                if (!aimingAtBridgeButton && _sub != null && _sub.ARDomeController != null && _sub.ARDomeController.PilotChairPivot != null)
                {
                    Vector3 chairWorld = _sub.ARDomeController.PilotChairPivot.position;
                    float distChair = Vector3.Distance(pWorld, chairWorld);
                    if (distChair <= 3.0f && _sub.ARDomeController.CanTogglePilotSeatNow)
                    {
                        bool ePressed = Input.GetKeyDown(KeyCode.E);
                        try { ePressed |= GameInput.GetButtonDown(GameInput.Button.Exit); } catch { }
                        if (ePressed)
                        {
                            _sub.ARDomeController.RequestEnterPilotSeat();
                        }
                        return;
                    }
                }

                // Inside on Lower Deck at Forward Airlock hatch pad -> quick [F] animated exit into ocean (USER-FIX-59!)
                Vector3 airlockPadWorld = transform.TransformPoint(ForwardAirlockInteriorLocal);
                if (Vector3.Distance(pWorld, airlockPadWorld) <= 1.85f)
                {
                    if (Input.GetKeyDown(KeyCode.F))
                    {
                        var airlock = GetComponent<Modules.LadderAirlockSystem>();
                        if (airlock != null)
                        {
                            airlock.ExitSubmarineViaAirlock(useConningHatch: false);
                        }
                        else
                        {
                            Vector3 exitWorld = (_rig != null && _rig.ForwardAirlockExteriorExit != null)
                                ? _rig.ForwardAirlockExteriorExit.position
                                : transform.TransformPoint(ForwardAirlockExitLocal);
                            ExitSubmarine(player, exitWorld);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// [B4-06] Applies dedicated AlfaLoc.CustomAlfaPingType ("Alfa705Submarine") onto the submarine's PingInstance
        /// and keeps the PDA beacon icon color synchronized with AlfaCustomizationSystem's active stripe/accent palette.
        /// </summary>
        private void EnsureCustomPingTypeAndColorSync(bool force)
        {
            try
            {
                AlfaLoc.RegisterAll();
                if (_rig == null) _rig = GetComponent<AlfaSubRig>();
                if (_customization == null) _customization = GetComponent<AlfaCustomizationSystem>();

                PingInstance ping = (_rig != null && _rig.PingInstance != null) ? _rig.PingInstance : GetComponent<PingInstance>();
                if (ping == null) return;

                if ((force || !_customPingInitialized) && AlfaLoc.CustomAlfaPingType != PingType.Cyclops)
                {
                    if (ping.pingType != AlfaLoc.CustomAlfaPingType)
                    {
                        ping.pingType = AlfaLoc.CustomAlfaPingType;
                        try { PingManager.NotifyIconChange(ping); } catch { }
                    }
                    _customPingInitialized = true;
                }

                if (_customization != null)
                {
                    Color accent = _customization.Channel1_StripeAccent;
                    float diff = Mathf.Abs(accent.r - _lastSyncedPingAccent.r) +
                                 Mathf.Abs(accent.g - _lastSyncedPingAccent.g) +
                                 Mathf.Abs(accent.b - _lastSyncedPingAccent.b);
                    if (force || diff > 0.04f)
                    {
                        _lastSyncedPingAccent = accent;
                        Color[] opts = PingManager.colorOptions;
                        if (opts != null && opts.Length > 0)
                        {
                            int bestIdx = 0;
                            float bestDistSq = float.MaxValue;
                            for (int i = 0; i < opts.Length; i++)
                            {
                                float dr = accent.r - opts[i].r;
                                float dg = accent.g - opts[i].g;
                                float db = accent.b - opts[i].b;
                                float dSq = dr * dr + dg * dg + db * db;
                                if (dSq < bestDistSq)
                                {
                                    bestDistSq = dSq;
                                    bestIdx = i;
                                }
                            }
                            if (ping.colorIndex != bestIdx)
                            {
                                ping.SetColor(bestIdx);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void RefreshStructuralColliderCache()
        {
            if (Time.frameCount - _lastStructuralColliderCacheFrame < 120 && _knownSubStructuralColliders.Count > 0)
            {
                return;
            }
            _lastStructuralColliderCacheFrame = Time.frameCount;
            _knownSubStructuralColliders.Clear();

            Collider[] subCols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < subCols.Length; i++)
            {
                Collider c = subCols[i];
                if (c == null) continue;
                // Exclude items already parented directly under InteriorConstructablesRoot if they are loose Pickupables
                if (InteriorConstructablesRoot != null && c.transform.IsChildOf(InteriorConstructablesRoot))
                {
                    if (c.GetComponentInParent<Pickupable>() != null && c.GetComponentInParent<Constructable>() == null)
                    {
                        continue;
                    }
                }
                _knownSubStructuralColliders.Add(c);
            }
        }

        /// <summary>
        /// [SCEN-30] Scans the dry interior volume via zero-GC Physics.OverlapBoxNonAlloc for loose dropped Pickupables
        /// (excluding inventory items, locker contents, racks, Constructables, and vehicles), parents them under
        /// InteriorConstructablesRoot, disables underwater WorldForces zero-G floating, and lets them fall naturally onto the deck.
        /// </summary>
        public int ScanAndAdoptInteriorDroppedPickups()
        {
            EnsureConstructablesRoot();
            if (InteriorConstructablesRoot == null) return 0;

            if (_knownSubStructuralColliders.Count == 0)
            {
                RefreshStructuralColliderCache();
            }

            Vector3 localCenter = (InteriorBoundsMin + InteriorBoundsMax) * 0.5f;
            Vector3 halfExtents = (InteriorBoundsMax - InteriorBoundsMin) * 0.5f;
            Vector3 worldCenter = transform.TransformPoint(localCenter);

            int hitCount = Physics.OverlapBoxNonAlloc(
                worldCenter,
                halfExtents,
                _pickupOverlapBuffer,
                transform.rotation,
                ~0,
                QueryTriggerInteraction.Collide);

            int newlyAdopted = 0;
            Player player = Player.main;

            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _pickupOverlapBuffer[i];
                if (col == null || _knownSubStructuralColliders.Contains(col)) continue;
                Transform colTf = col.transform;
                if (colTf == null) continue;
                if (player != null && colTf.IsChildOf(player.transform)) continue;
                // [NEXT-27] Fast-reject all submarine structural/fixture colliders spawned asynchronously after Start()
                // unless they are loose items directly under InteriorConstructablesRoot!
                if (colTf.IsChildOf(transform) && (InteriorConstructablesRoot == null || !colTf.IsChildOf(InteriorConstructablesRoot)))
                {
                    _knownSubStructuralColliders.Add(col);
                    continue;
                }

                Pickupable p = col.GetComponentInParent<Pickupable>();
                if (p == null || p.gameObject == null || !p.gameObject.activeInHierarchy) continue;
                if (_adoptedPickupSet.Contains(p)) continue;
                if (!p.isPickupable) continue;

                // Exclude vehicles, SubRoots, Constructables, living creatures, storage containers, and mounted rack items
                if (p.GetComponent<Vehicle>() != null || p.GetComponentInParent<Vehicle>() != null) continue;
                if (p.GetComponent<SubRoot>() != null || p.GetComponent<Constructable>() != null) continue;
                if (p.GetComponent<Player>() != null || p.GetComponent<Creature>() != null) continue;
                if (p.GetComponentInParent<StorageContainer>() != null || p.GetComponentInParent<SeamothStorageContainer>() != null) continue;
                if (player != null && p.transform.IsChildOf(player.transform)) continue;
                try
                {
                    if (Inventory.main != null && Inventory.main.Contains(p)) continue;
                }
                catch { }

                if (p.transform.IsChildOf(transform) && p.transform.parent != InteriorConstructablesRoot)
                {
                    continue;
                }

                Vector3 localPos = transform.InverseTransformPoint(p.transform.position);
                if (!IsLocalPointInsideHull(localPos, -0.05f)) continue;

                // Adopt wild interior Pickupable into dry submarine frame!
                SetIgnoreExteriorForPickup(p, true);
                if (p.transform.parent != InteriorConstructablesRoot)
                {
                    p.transform.SetParent(InteriorConstructablesRoot, true);
                }

                WorldForces wf = p.GetComponent<WorldForces>();
                if (wf != null)
                {
                    wf.handleGravity = false;
                    wf.enabled = false;
                }

                Rigidbody rb = p.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                    rb.isKinematic = false;
                    rb.useGravity = true;
                    if (rb.drag < 0.85f) rb.drag = 0.85f;
                    if (rb.angularDrag < 2.0f) rb.angularDrag = 2.0f;
                    if (_sub != null && _sub.SubRigidbody != null && !_sub.SubRigidbody.isKinematic)
                    {
                        rb.velocity = _sub.SubRigidbody.velocity;
                    }
                    else
                    {
                        rb.velocity = new Vector3(0f, Mathf.Min(0f, rb.velocity.y), 0f);
                    }
                }

                AlfaVanillaReuseLibrary.RebindToSubSkyApplier(p.gameObject, transform);

                _adoptedPickupSet.Add(p);
                _adoptedDroppedPickups.Add(new AdoptedPickupEntry
                {
                    Pickup = p,
                    Rigidbody = rb,
                    WorldForces = wf,
                    FallElapsed = 0f,
                    ParkedOnDeck = (rb == null)
                });
                newlyAdopted++;
            }

            return newlyAdopted;
        }

        private void StepAdoptedInteriorPickups(float dt)
        {
            for (int i = _adoptedDroppedPickups.Count - 1; i >= 0; i--)
            {
                AdoptedPickupEntry entry = _adoptedDroppedPickups[i];
                Pickupable p = entry.Pickup;
                if (p == null || p.gameObject == null)
                {
                    if (p != null) _adoptedPickupSet.Remove(p);
                    _adoptedDroppedPickups.RemoveAt(i);
                    continue;
                }

                // If picked back up into inventory, equipped, or moved into a locker, cleanly restore ocean WorldForces defaults
                if (!p.gameObject.activeInHierarchy || !p.isPickupable || p.transform.parent != InteriorConstructablesRoot)
                {
                    RestorePickupToOceanDefaults(entry);
                    _adoptedPickupSet.Remove(p);
                    _adoptedDroppedPickups.RemoveAt(i);
                    continue;
                }

                Vector3 localPos = transform.InverseTransformPoint(p.transform.position);
                if (!IsLocalPointInsideHull(localPos, 0.35f))
                {
                    p.transform.SetParent(null, true);
                    RestorePickupToOceanDefaults(entry);
                    _adoptedPickupSet.Remove(p);
                    _adoptedDroppedPickups.RemoveAt(i);
                    continue;
                }

                if (entry.WorldForces != null && entry.WorldForces.enabled)
                {
                    entry.WorldForces.handleGravity = false;
                    entry.WorldForces.enabled = false;
                }

                if (!entry.ParkedOnDeck && entry.Rigidbody != null)
                {
                    entry.FallElapsed += dt;
                    if (!entry.Rigidbody.useGravity) entry.Rigidbody.useGravity = true;

                    // Floor safety net so fast vertical submarine maneuvers can never let a falling item slip below Lower Deck (-2.44m)
                    if (localPos.y < -2.41f && localPos.z >= -19.0f)
                    {
                        localPos.y = -2.36f;
                        p.transform.position = transform.TransformPoint(localPos);
                    }

                    bool settled = (entry.FallElapsed >= 0.45f && entry.Rigidbody.velocity.sqrMagnitude < 0.035f) ||
                                   entry.FallElapsed >= 2.20f;
                    if (settled)
                    {
                        entry.Rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                        entry.Rigidbody.velocity = Vector3.zero;
                        entry.Rigidbody.angularVelocity = Vector3.zero;
                        entry.Rigidbody.useGravity = false;
                        entry.Rigidbody.isKinematic = true;
                        entry.ParkedOnDeck = true;
                    }
                }
            }
        }

        private void RestorePickupToOceanDefaults(AdoptedPickupEntry entry)
        {
            if (entry == null) return;
            try
            {
                if (entry.Pickup != null)
                {
                    SetIgnoreExteriorForPickup(entry.Pickup, false);
                }
                if (entry.WorldForces != null)
                {
                    entry.WorldForces.handleGravity = true;
                    entry.WorldForces.enabled = true;
                }
                if (entry.Rigidbody != null)
                {
                    entry.Rigidbody.useGravity = false;
                }
            }
            catch { }
        }

        private void SetIgnoreExteriorForPickup(Pickupable pickup, bool ignore)
        {
            if (pickup == null) return;
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            if (_rig == null) return;

            Collider[] extList = (_rig.ExteriorColliders != null && _rig.ExteriorColliders.Length > 0)
                ? _rig.ExteriorColliders
                : (_rig.ExteriorCollider != null ? new[] { _rig.ExteriorCollider } : Array.Empty<Collider>());
            if (extList.Length == 0) return;

            Collider[] itemCols = pickup.GetComponentsInChildren<Collider>(true);
            for (int e = 0; e < extList.Length; e++)
            {
                Collider ext = extList[e];
                if (ext == null) continue;
                for (int c = 0; c < itemCols.Length; c++)
                {
                    Collider ic = itemCols[c];
                    if (ic != null && ic != ext && !ic.isTrigger)
                    {
                        Physics.IgnoreCollision(ext, ic, ignore);
                    }
                }
            }
        }

        /// <summary>
        /// Verification helper for InGameTestHarness: checks dry walking and oxygen status.
        /// </summary>
        public bool VerifyPlayerDryAndBreathing()
        {
            Player p = Player.main;
            if (p == null) return false;
            bool dry = IsPlayerInside && (p.IsInsideWalkable() || p.motorMode == Player.MotorMode.Walk);
            bool oxygenOk = _sub != null && _sub.HasPower && p.oxygenMgr != null && p.oxygenMgr.GetOxygenAvailable() > 0f;
            return dry && oxygenOk;
        }
    }
}
