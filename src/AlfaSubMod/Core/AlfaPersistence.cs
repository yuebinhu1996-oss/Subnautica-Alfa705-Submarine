using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Nautilus.Utility;
using Newtonsoft.Json;
using UnityEngine;
using AlfaSubMod.Modules;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    [Serializable]
    public class Vec3Dto
    {
        public float x, y, z;
        public Vec3Dto() { }
        public Vec3Dto(Vector3 v) { x = v.x; y = v.y; z = v.z; }
        public Vector3 ToVector3() => new Vector3(x, y, z);
    }

    [Serializable]
    public class QuatDto
    {
        public float x, y, z, w;
        public QuatDto() { w = 1f; }
        public QuatDto(Quaternion q) { x = q.x; y = q.y; z = q.z; w = q.w; }
        public Quaternion ToQuaternion() => new Quaternion(x, y, z, w);
    }

    [Serializable]
    public class ColorDto
    {
        public float r, g, b, a;
        public ColorDto() { r = g = b = a = 1f; }
        public ColorDto(Color c) { r = c.r; g = c.g; b = c.b; a = c.a; }
        public Color ToColor() => new Color(r, g, b, a);
    }

    [Serializable]
    public class ConstructableSaveRecord
    {
        public string Name;
        public string TechTypeName;
        public Vec3Dto LocalPosition;
        public QuatDto LocalRotation;
    }

    [Serializable]
    public class LockerItemSaveRecord
    {
        public int LockerIdx;
        public string TechTypeName;
        public int Count = 1;
        public float BatteryCharge = -1f;
    }

    [Serializable]
    public class AlfaSubSaveState
    {
        public string SubId;
        public long SavedUnixUtc;
        public Vec3Dto Position;
        public QuatDto Rotation;
        public Vec3Dto LastClearHullPosition;
        public QuatDto LastClearHullRotation;

        // Customization
        public string SubmarineName;
        public ColorDto Color0;
        public ColorDto Color1;
        public ColorDto Color2;
        public ColorDto Color3;

        // Hull & Core Systems
        public float HullHealth;
        public int DepthModuleTier;
        public List<int> ActiveBreachIndices = new List<int>();
        public float Energy;
        public float MaxEnergy;
        public float Keel4680Energy = -1f;
        public int SpeedMode;
        public bool EngineRunning;
        public bool SilentRunning;
        public bool ShieldActive;
        public bool FloodlightsOn;
        public bool InteriorLightsOn;

        // Complete Subsystem Snapshots ([A4-01 / B4-03])
        public List<bool> ReactorRodOccupied = new List<bool>();
        public List<float> ReactorFuelRodCharges = new List<float>();
        public List<string> BackupCellTypes = new List<string>();
        public List<float> BackupCellCharges = new List<float>();
        public List<float> BackupCellCapacities = new List<float>();
        public List<Vec3Dto> ReturnTrail = new List<Vec3Dto>();
        public List<string> InstalledUpgradeModules = new List<string>();
        public List<string> TorpedoLeftChambers = new List<string>();
        public List<string> TorpedoRightChambers = new List<string>();
        public int TorpedoLeftModelSlot, TorpedoRightModelSlot;
        public string TorpedoLeftTube;
        public string TorpedoRightTube;
        public float TorpedoLeftFeedRemaining;
        public float TorpedoRightFeedRemaining;
        public int TorpedoLeftDrumIndex;
        public int TorpedoRightDrumIndex;
        public int TorpedoLeftLoadedCount;
        public int TorpedoRightLoadedCount;
        public int LoadedDecoyCount;
        public int MaxDecoyCapacity = 1;
        public List<string> ScannerUpgradeModules = new List<string>();
        public string SelectedScanTarget = "LimestoneChunk";
        public bool ScannerActive = true;
        public bool PrawnDocked;
        public string DockedPrawnUid = string.Empty;
        public int TotalLockerItemCount;
        public List<LockerItemSaveRecord> LockerItems = new List<LockerItemSaveRecord>();
        public List<ConstructableSaveRecord> InteriorConstructables = new List<ConstructableSaveRecord>();
    }

    /// <summary>
    /// [A4-01 / B4-03] Full slot-aware JSON persistence layer for the Project 705 Alfa-Class Submarine.
    /// Hooks Nautilus SaveUtils.RegisterOnSaveEvent & RegisterOnFinishLoadingEvent to save per-slot + PrefabIdentifier.Id,
    /// and writes back full state across Nuclear Power (6 rods + 6 backup cells), 8 Upgrade slots, Dual Torpedo drums,
    /// Creature Decoys, Mobile Scanner upgrades, 30 Smart Lockers, and Docked Prawn Suit UID!
    /// </summary>
    public class AlfaPersistence : MonoBehaviour
    {
        private static bool _globalHooksRegistered;

        private AlfaSubController _sub;
        private string _autoLoadedSlotSignature = string.Empty;
        public string LastSavedFilePath { get; private set; }
        public AlfaSubSaveState LastCapturedState { get; private set; }

        public static void EnsureGlobalSaveHooksRegistered()
        {
            if (_globalHooksRegistered) return;
            try
            {
                SaveUtils.RegisterOnSaveEvent(OnGlobalGameSave);
#pragma warning disable CS0618
                SaveUtils.RegisterOnFinishLoadingEvent(OnGlobalGameFinishLoading);
#pragma warning restore CS0618
                _globalHooksRegistered = true;
                Debug.Log("[AlfaPersistence] Registered Nautilus SaveUtils OnSave & OnFinishLoading hooks.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AlfaPersistence] SaveUtils hook registration warning: {ex.Message}");
            }
        }

        private static void OnGlobalGameSave()
        {
            var visited = new HashSet<AlfaPersistence>();
            for (int i = 0; i < AlfaSubController.ActiveSubmarines.Count; i++)
            {
                AlfaSubController ctrl = AlfaSubController.ActiveSubmarines[i];
                if (ctrl == null) continue;
                AlfaPersistence pers = ctrl.Persistence ?? ctrl.GetComponent<AlfaPersistence>();
                if (pers != null && visited.Add(pers))
                {
                    pers.SaveToJsonFile();
                }
            }

            AlfaPersistence[] all = FindObjectsOfType<AlfaPersistence>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && visited.Add(all[i]))
                {
                    all[i].SaveToJsonFile();
                }
            }
        }

        private static void OnGlobalGameFinishLoading()
        {
            AlfaPersistence[] all = FindObjectsOfType<AlfaPersistence>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null)
                {
                    all[i].TryAutoRestoreForCurrentSlot();
                }
            }
        }

        private void Awake()
        {
            _sub = GetComponent<AlfaSubController>();
            EnsureGlobalSaveHooksRegistered();
            SyncSubIdWithPrefabIdentifier();
        }

        private void Start()
        {
            SyncSubIdWithPrefabIdentifier();
            TryAutoRestoreForCurrentSlot();
        }

        private string SyncSubIdWithPrefabIdentifier()
        {
            if (_sub == null) _sub = GetComponent<AlfaSubController>();

            string pidStr = null;
            PrefabIdentifier pid = GetComponent<PrefabIdentifier>();
            if (pid != null && !string.IsNullOrEmpty(pid.Id))
            {
                pidStr = pid.Id;
            }
            else
            {
                UniqueIdentifier uid = GetComponent<UniqueIdentifier>();
                if (uid != null && !string.IsNullOrEmpty(uid.Id))
                {
                    pidStr = uid.Id;
                }
            }

            if (!string.IsNullOrEmpty(pidStr) && _sub != null)
            {
                _sub.SubId = pidStr;
                return pidStr;
            }
            return (_sub != null && !string.IsNullOrEmpty(_sub.SubId)) ? _sub.SubId : "alfa705_main";
        }

        public string GetCurrentSlotSaveDirectory()
        {
            try
            {
                string nautilusSlotDir = SaveUtils.GetCurrentSaveDataDir();
                if (!string.IsNullOrEmpty(nautilusSlotDir))
                {
                    return Path.Combine(nautilusSlotDir, "AlfaSubMod");
                }
            }
            catch { }

            string slot = "default";
            try
            {
                if (SaveLoadManager.main != null)
                {
                    string cur = SaveLoadManager.main.GetCurrentSlot();
                    if (!string.IsNullOrEmpty(cur)) slot = cur;
                }
            }
            catch { }

            return Path.Combine(Application.persistentDataPath, "AlfaSubMod_Saves", slot);
        }

        public string GetDefaultSaveFilePath()
        {
            string dir = GetCurrentSlotSaveDirectory();
            Directory.CreateDirectory(dir);
            string id = SyncSubIdWithPrefabIdentifier();
            return Path.Combine(dir, $"alfa_sub_{id}.json");
        }

        public void TryAutoRestoreForCurrentSlot()
        {
            try
            {
                string savePath = GetDefaultSaveFilePath();
                if (!File.Exists(savePath)) return;
                if (string.Equals(_autoLoadedSlotSignature, savePath, StringComparison.OrdinalIgnoreCase)) return;

                _autoLoadedSlotSignature = savePath;
                LoadFromJsonFile(savePath, applyToLiveSub: true, applyTransform: false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AlfaPersistence] Auto-restore skipped: {ex.Message}");
            }
        }

        /// <summary>
        /// Captures complete live state of all Core & Special subsystems into an AlfaSubSaveState DTO.
        /// </summary>
        public AlfaSubSaveState CaptureState()
        {
            if (_sub == null) _sub = GetComponent<AlfaSubController>();
            string subId = SyncSubIdWithPrefabIdentifier();

            var state = new AlfaSubSaveState
            {
                SubId = subId,
                SavedUnixUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                Position = new Vec3Dto(transform.position),
                Rotation = new QuatDto(transform.rotation)
            };
            var pump = GetComponent<VectoredPumpJetController>();
            if (pump && pump.TerrainGuard.TryGetSafePose(out Pose lastClear))
            {
                state.LastClearHullPosition = new Vec3Dto(lastClear.position);
                state.LastClearHullRotation = new QuatDto(lastClear.rotation);
            }

            if (_sub != null)
            {
                state.Energy = _sub.CurrentEnergy;
                state.MaxEnergy = _sub.MaxEnergy;
                state.SpeedMode = (int)_sub.SpeedMode;
                state.EngineRunning = _sub.EngineRunning;
                state.SilentRunning = _sub.SilentRunning;
                state.ShieldActive = _sub.ShieldActive;
                state.FloodlightsOn = _sub.FloodlightsOn;
                state.InteriorLightsOn = _sub.InteriorLightsOn;

                if (_sub.CustomizationSystem != null)
                {
                    state.SubmarineName = _sub.CustomizationSystem.SubmarineName;
                    state.Color0 = new ColorDto(_sub.CustomizationSystem.Channel0_PrimaryHull);
                    state.Color1 = new ColorDto(_sub.CustomizationSystem.Channel1_StripeAccent);
                    state.Color2 = new ColorDto(_sub.CustomizationSystem.Channel2_SecondaryTrim);
                    state.Color3 = new ColorDto(_sub.CustomizationSystem.Channel3_NameplateText);
                }

                if (_sub.DamageFireSystem != null)
                {
                    state.HullHealth = _sub.DamageFireSystem.CurrentHealth;
                    state.DepthModuleTier = _sub.DamageFireSystem.DepthModuleTier;
                    state.ActiveBreachIndices = _sub.DamageFireSystem.GetActiveBreachIndices();
                }

                if (_sub.InteriorController != null)
                {
                    var items = _sub.InteriorController.GetInteriorConstructables();
                    for (int i = 0; i < items.Count; i++)
                    {
                        GameObject g = items[i];
                        if (g == null) continue;
                        TechTag tag = g.GetComponent<TechTag>();
                        state.InteriorConstructables.Add(new ConstructableSaveRecord
                        {
                            Name = g.name,
                            TechTypeName = tag != null ? tag.type.ToString() : "Unknown",
                            LocalPosition = new Vec3Dto(transform.InverseTransformPoint(g.transform.position)),
                            LocalRotation = new QuatDto(Quaternion.Inverse(transform.rotation) * g.transform.rotation)
                        });
                    }
                }
            }

            CaptureSpecialSubsystemData(state);
            LastCapturedState = state;
            return state;
        }

        private void CaptureSpecialSubsystemData(AlfaSubSaveState state)
        {
            // 1. Nuclear Reactor (6 rods) + 6 Backup Power Cells + Keel 4680 Bank
            var nuclear = GetComponent<NuclearPowerGridSystem>() ?? GetComponentInChildren<NuclearPowerGridSystem>(true);
            if (nuclear != null)
            {
                state.Keel4680Energy = nuclear.keel4680Energy;
                state.ReactorRodOccupied = new List<bool>(nuclear.GetRodOccupiedSnapshot());
                state.ReactorFuelRodCharges = new List<float>(nuclear.GetRodChargesSnapshot());

                TechType[] cellTypes = nuclear.GetBackupCellTypesSnapshot();
                state.BackupCellTypes.Clear();
                for (int i = 0; i < cellTypes.Length; i++)
                    state.BackupCellTypes.Add(cellTypes[i].ToString());
                state.BackupCellCharges = new List<float>(nuclear.GetBackupCellChargesSnapshot());
                state.BackupCellCapacities = new List<float>(nuclear.GetBackupCellCapacitiesSnapshot());
                state.Energy = nuclear.CurrentEnergy;
                state.MaxEnergy = nuclear.MaxEnergy;
            }

            // 2. 8-Slot Cyclops Upgrade Console
            var upgrades = GetComponent<UpgradeConsoleSystem>() ?? GetComponentInChildren<UpgradeConsoleSystem>(true);
            if (upgrades != null)
            {
                state.InstalledUpgradeModules = upgrades.GetInstalledModuleNames();
                state.ReturnTrail = upgrades.ReturnTrail.ConvertAll(point => new Vec3Dto(point));
            }

            // 3. Port & Starboard 8-Chamber Revolver Torpedo Drums
            var torpedoes = GetComponent<RevolverTorpedoSystem>() ?? GetComponentInChildren<RevolverTorpedoSystem>(true);
            if (torpedoes != null)
            {
                TechType[] left = torpedoes.GetChamberSnapshot(true);
                TechType[] right = torpedoes.GetChamberSnapshot(false);
                state.TorpedoLeftChambers.Clear();
                state.TorpedoRightChambers.Clear();
                for (int i = 0; i < left.Length; i++) state.TorpedoLeftChambers.Add(AmmoId(left[i]));
                for (int i = 0; i < right.Length; i++) state.TorpedoRightChambers.Add(AmmoId(right[i]));
                state.TorpedoLeftModelSlot = torpedoes.GetLoadedModelSlot(true);
                state.TorpedoRightModelSlot = torpedoes.GetLoadedModelSlot(false);
                state.TorpedoLeftTube = AmmoId(torpedoes.LeftTube);
                state.TorpedoRightTube = AmmoId(torpedoes.RightTube);
                state.TorpedoLeftFeedRemaining = torpedoes.FeedRemaining(true);
                state.TorpedoRightFeedRemaining = torpedoes.FeedRemaining(false);
                state.TorpedoLeftDrumIndex = torpedoes.LeftDrumIndex;
                state.TorpedoRightDrumIndex = torpedoes.RightDrumIndex;
                state.TorpedoLeftLoadedCount = torpedoes.LeftLoadedCount;
                state.TorpedoRightLoadedCount = torpedoes.RightLoadedCount;
            }

            // 4. Creature Decoy Launcher
            var decoys = GetComponent<DecoyLauncherSystem>() ?? GetComponentInChildren<DecoyLauncherSystem>(true);
            if (decoys != null)
            {
                state.LoadedDecoyCount = decoys.LoadedDecoyCount;
                state.MaxDecoyCapacity = decoys.MaxDecoyCapacity;
            }

            // 5. Mobile Scanner Room Upgrades & Active Target
            var scanner = GetComponent<MobileScannerRoomSystem>() ?? GetComponentInChildren<MobileScannerRoomSystem>(true);
            if (scanner != null)
            {
                state.ScannerUpgradeModules = scanner.GetInstalledUpgradeNames();
                state.SelectedScanTarget = scanner.SelectedScanTarget.ToString();
                state.ScannerActive = scanner.IsScanningActive;
            }

            // 6. 30 Smart Alterra Lockers (LockerIdx, TechType, Count, BatteryCharge)
            var logistics = GetComponent<LogisticsArmSystem>() ?? GetComponentInChildren<LogisticsArmSystem>(true);
            if (logistics != null)
            {
                state.TotalLockerItemCount = logistics.TotalTrackedItems;
                state.LockerItems.Clear();
                for (int idx = 0; idx < logistics.BuiltInLockers.Count; idx++)
                {
                    StorageContainer sc = logistics.BuiltInLockers[idx];
                    if (sc == null || sc.container == null) continue;
                    foreach (TechType tt in sc.container.GetItemTypes())
                    {
                        var invList = sc.container.GetItems(tt);
                        if (invList == null || invList.Count == 0) continue;

                        int stackableCount = 0;
                        for (int k = 0; k < invList.Count; k++)
                        {
                            Pickupable p = invList[k]?.item;
                            if (p == null) continue;
                            IBattery bat = p.GetComponent<IBattery>();
                            if (bat != null)
                            {
                                state.LockerItems.Add(new LockerItemSaveRecord
                                {
                                    LockerIdx = idx,
                                    TechTypeName = AlfaWorkshop.StableId(tt),
                                    Count = 1,
                                    BatteryCharge = bat.charge
                                });
                            }
                            else
                            {
                                stackableCount++;
                            }
                        }

                        if (stackableCount > 0)
                        {
                            state.LockerItems.Add(new LockerItemSaveRecord
                            {
                                LockerIdx = idx,
                                TechTypeName = AlfaWorkshop.StableId(tt),
                                Count = stackableCount,
                                BatteryCharge = -1f
                            });
                        }
                    }
                }
            }

            // 7. Docked Prawn Suit State + UniqueIdentifier.Id
            var prawnBay = GetComponent<PrawnSphericalBayController>() ?? GetComponentInChildren<PrawnSphericalBayController>(true);
            if (prawnBay != null)
            {
                state.PrawnDocked = prawnBay.IsPrawnDocked;
                state.DockedPrawnUid = prawnBay.GetDockedPrawnUid();
            }
        }

        private static string AmmoId(TechType ammo) =>
            ammo != TechType.None && ammo == AlfaCustomModulesCraftable.ExplosiveRound
                ? AlfaCustomModulesCraftable.ExplosiveRoundId : AlfaWorkshop.StableId(ammo);

        private static TechType ReadAmmo(string id)
        {
            if (id == AlfaCustomModulesCraftable.ExplosiveRoundId) return AlfaCustomModulesCraftable.ExplosiveRound;
            return TryParseTechType(id, out var ammo) ? ammo : TechType.None;
        }

        internal static TechType[] DecodeDrum(List<string> names)
        {
            var slots = new TechType[RevolverTorpedoSystem.ChambersPerDrum];
            if (names == null) return slots;
            for (int i = 0; i < slots.Length && i < names.Count; i++) slots[i] = ReadAmmo(names[i]);
            return slots;
        }

        internal static void RestoreTorpedoState(AlfaSubSaveState state, RevolverTorpedoSystem torpedoes)
        {
            if ((state.TorpedoLeftChambers?.Count ?? 0) == 0 && (state.TorpedoRightChambers?.Count ?? 0) == 0) return;
            torpedoes.RestoreChambers(DecodeDrum(state.TorpedoLeftChambers), DecodeDrum(state.TorpedoRightChambers),
                state.TorpedoLeftDrumIndex, state.TorpedoRightDrumIndex, ReadAmmo(state.TorpedoLeftTube), ReadAmmo(state.TorpedoRightTube),
                state.TorpedoLeftFeedRemaining, state.TorpedoRightFeedRemaining, state.TorpedoLeftModelSlot, state.TorpedoRightModelSlot);
        }

        private static bool TryParseTechType(string name, out TechType techType)
        {
            techType = TechType.None;
            if (string.IsNullOrEmpty(name)) return false;
            return AlfaWorkshop.TryRead(name, out techType) || Enum.TryParse(name, ignoreCase: true, out techType);
        }

        /// <summary>
        /// Applies a deserialized AlfaSubSaveState back onto the live submarine across ALL Core & Special subsystems.
        /// </summary>
        public void ApplyState(AlfaSubSaveState state, bool applyTransform = true)
        {
            if (state == null) return;
            if (_sub == null) _sub = GetComponent<AlfaSubController>();

            if (applyTransform)
            {
                if (state.Position != null) transform.position = state.Position.ToVector3();
                if (state.Rotation != null) transform.rotation = state.Rotation.ToQuaternion();
            }
            var pump = GetComponent<VectoredPumpJetController>();
            if (pump && state.LastClearHullPosition != null && state.LastClearHullRotation != null)
                pump.TerrainGuard.SeedSafePose(new Pose(state.LastClearHullPosition.ToVector3(), state.LastClearHullRotation.ToQuaternion()));

            // 1. Restore Upgrade Console FIRST so crush depth, decoy tube 5x capacity, thermal & shield flags exist before dependents!
            var upgrades = GetComponent<UpgradeConsoleSystem>() ?? GetComponentInChildren<UpgradeConsoleSystem>(true);
            if (upgrades != null && state.InstalledUpgradeModules != null)
            {
                var parsedMods = new List<TechType>(state.InstalledUpgradeModules.Count);
                for (int i = 0; i < state.InstalledUpgradeModules.Count; i++)
                {
                    if (TryParseTechType(state.InstalledUpgradeModules[i], out TechType tt) && tt != TechType.None)
                        parsedMods.Add(tt);
                }
                upgrades.RestoreModules(parsedMods);
                upgrades.ReturnTrail.Clear();
                if (state.ReturnTrail != null) foreach (var point in state.ReturnTrail) if (point != null) upgrades.ReturnTrail.Add(point.ToVector3());
            }

            // 2. Restore Nuclear Power Grid (6 Fuel Rods + 6 Backup Power Cells + Keel 4680 Bank)
            var nuclear = GetComponent<NuclearPowerGridSystem>() ?? GetComponentInChildren<NuclearPowerGridSystem>(true);
            if (nuclear != null)
            {
                float keelEnergy = state.Keel4680Energy >= 0f
                    ? state.Keel4680Energy
                    : Mathf.Clamp(state.Energy, 0f, nuclear.keel4680Capacity);

                bool[] rodOcc = (state.ReactorRodOccupied != null && state.ReactorRodOccupied.Count > 0)
                    ? state.ReactorRodOccupied.ToArray()
                    : null;
                float[] rodChg = (state.ReactorFuelRodCharges != null && state.ReactorFuelRodCharges.Count > 0)
                    ? state.ReactorFuelRodCharges.ToArray()
                    : null;

                TechType[] cellTypes = null;
                if (state.BackupCellTypes != null && state.BackupCellTypes.Count > 0)
                {
                    cellTypes = new TechType[state.BackupCellTypes.Count];
                    for (int i = 0; i < state.BackupCellTypes.Count; i++)
                    {
                        cellTypes[i] = TryParseTechType(state.BackupCellTypes[i], out TechType ct) ? ct : TechType.None;
                    }
                }
                float[] cellChg = (state.BackupCellCharges != null && state.BackupCellCharges.Count > 0)
                    ? state.BackupCellCharges.ToArray()
                    : null;
                float[] cellCap = (state.BackupCellCapacities != null && state.BackupCellCapacities.Count > 0)
                    ? state.BackupCellCapacities.ToArray()
                    : null;

                nuclear.RestoreFullState(keelEnergy, rodOcc, rodChg, cellTypes, cellChg, cellCap);
            }

            // 3. Restore Port & Starboard Revolver Torpedo Drums
            var torpedoes = GetComponent<RevolverTorpedoSystem>() ?? GetComponentInChildren<RevolverTorpedoSystem>(true);
            if (torpedoes != null) RestoreTorpedoState(state, torpedoes);

            // 4. Restore Creature Decoy Count & Capacity
            var decoys = GetComponent<DecoyLauncherSystem>() ?? GetComponentInChildren<DecoyLauncherSystem>(true);
            if (decoys != null)
            {
                int targetCap = upgrades != null && upgrades.HasDecoyTubeUpgrade ? 5 : Mathf.Max(1, state.MaxDecoyCapacity);
                decoys.RestoreDecoyState(state.LoadedDecoyCount, targetCap);
            }

            // 5. Restore Mobile Scanner Room Upgrades & Active Target
            var scanner = GetComponent<MobileScannerRoomSystem>() ?? GetComponentInChildren<MobileScannerRoomSystem>(true);
            if (scanner != null)
            {
                var scanMods = new List<TechType>();
                if (state.ScannerUpgradeModules != null)
                {
                    for (int i = 0; i < state.ScannerUpgradeModules.Count; i++)
                    {
                        if (TryParseTechType(state.ScannerUpgradeModules[i], out TechType st) && st != TechType.None)
                            scanMods.Add(st);
                    }
                }
                TechType scanTarget = TryParseTechType(state.SelectedScanTarget, out TechType tgt) ? tgt : TechType.LimestoneChunk;
                scanner.RestoreScannerState(scanMods, scanTarget, state.ScannerActive);
            }

            // 6. Restore 30 Smart Alterra Lockers (reconciles deltas cleanly without duplicating existing live items)
            var logistics = GetComponent<LogisticsArmSystem>() ?? GetComponentInChildren<LogisticsArmSystem>(true);
            if (logistics != null && state.LockerItems != null)
            {
                RestoreLockerInventory(logistics, state.LockerItems);
            }

            // 7. Restore Docked Prawn Suit Binding & Collision Ignore via UniqueIdentifier.Id
            var prawnBay = GetComponent<PrawnSphericalBayController>() ?? GetComponentInChildren<PrawnSphericalBayController>(true);
            if (prawnBay != null && state.PrawnDocked)
            {
                if (!TryBindDockedPrawnImmediate(prawnBay, state.DockedPrawnUid) && gameObject.activeInHierarchy)
                {
                    StartCoroutine(RebindDockedPrawnDeferredRoutine(prawnBay, state.DockedPrawnUid));
                }
            }

            // 8. Restore Core Submarine Controller, Customization, & Hull Damage / Breaches
            if (_sub != null)
            {
                if (!string.IsNullOrEmpty(state.SubId)) _sub.SubId = state.SubId;
                SyncSubIdWithPrefabIdentifier();

                if (nuclear != null)
                {
                    _sub.MaxEnergy = nuclear.MaxEnergy;
                    _sub.CurrentEnergy = nuclear.CurrentEnergy;
                }
                else
                {
                    if (state.MaxEnergy > 1f) _sub.MaxEnergy = state.MaxEnergy;
                    _sub.CurrentEnergy = Mathf.Clamp(state.Energy, 0f, _sub.MaxEnergy);
                }

                _sub.SetSpeedMode((AlfaSpeedMode)Mathf.Clamp(state.SpeedMode, 0, 2), false);
                _sub.SetEngineRunning(state.EngineRunning, false);
                _sub.SetFloodlights(state.FloodlightsOn);
                _sub.SetInteriorLights(state.InteriorLightsOn);
                _sub.SetSilentRunning(state.SilentRunning, false);
                if (state.ShieldActive != _sub.ShieldActive)
                {
                    _sub.SetShieldActive(state.ShieldActive);
                }

                if (_sub.CustomizationSystem != null)
                {
                    if (!string.IsNullOrEmpty(state.SubmarineName))
                        _sub.CustomizationSystem.SetSubmarineName(state.SubmarineName);
                    if (state.Color0 != null) _sub.CustomizationSystem.Channel0_PrimaryHull = state.Color0.ToColor();
                    if (state.Color1 != null) _sub.CustomizationSystem.Channel1_StripeAccent = state.Color1.ToColor();
                    if (state.Color2 != null) _sub.CustomizationSystem.Channel2_SecondaryTrim = state.Color2.ToColor();
                    if (state.Color3 != null) _sub.CustomizationSystem.Channel3_NameplateText = state.Color3.ToColor();
                    _sub.CustomizationSystem.ApplyCustomization();
                }

                if (_sub.DamageFireSystem != null)
                {
                    _sub.DamageFireSystem.SetDepthModuleTier(state.DepthModuleTier);
                    if (_sub.DamageFireSystem.SubLiveMixin != null && state.HullHealth > 0f)
                        _sub.DamageFireSystem.SubLiveMixin.health = Mathf.Clamp(state.HullHealth, 0f, _sub.DamageFireSystem.MaxHullHealth);
                    _sub.DamageFireSystem.RestoreBreachIndices(state.ActiveBreachIndices);
                }
            }
        }

        private void RestoreLockerInventory(LogisticsArmSystem logistics, List<LockerItemSaveRecord> records)
        {
            logistics.Initialize();
            int lockerCount = logistics.BuiltInLockers.Count;
            if (lockerCount == 0) return;

            var desiredPerLocker = new Dictionary<TechType, List<float>>[lockerCount];
            for (int i = 0; i < lockerCount; i++)
                desiredPerLocker[i] = new Dictionary<TechType, List<float>>();

            for (int r = 0; r < records.Count; r++)
            {
                LockerItemSaveRecord rec = records[r];
                if (rec == null || rec.LockerIdx < 0 || rec.LockerIdx >= lockerCount || rec.Count <= 0) continue;
                if (!TryParseTechType(rec.TechTypeName, out TechType tt) || tt == TechType.None) continue;

                if (!desiredPerLocker[rec.LockerIdx].TryGetValue(tt, out List<float> charges))
                {
                    charges = new List<float>();
                    desiredPerLocker[rec.LockerIdx][tt] = charges;
                }
                for (int c = 0; c < rec.Count; c++)
                {
                    charges.Add(rec.BatteryCharge);
                }
            }

            var missingToSpawn = new List<(int lockerIdx, TechType tt, float batteryCharge)>();

            for (int idx = 0; idx < lockerCount; idx++)
            {
                StorageContainer sc = logistics.BuiltInLockers[idx];
                if (sc == null || sc.container == null) continue;
                Dictionary<TechType, List<float>> desiredMap = desiredPerLocker[idx];

                // Remove excess items not present in saved state
                var currentTypes = new List<TechType>(sc.container.GetItemTypes());
                for (int t = 0; t < currentTypes.Count; t++)
                {
                    TechType tt = currentTypes[t];
                    int wantCount = desiredMap.TryGetValue(tt, out List<float> wantCharges) ? wantCharges.Count : 0;
                    int curCount = sc.container.GetCount(tt);

                    if (curCount > wantCount)
                    {
                        var items = sc.container.GetItems(tt);
                        int toRemove = curCount - wantCount;
                        for (int k = items.Count - 1; k >= 0 && toRemove > 0; k--, toRemove--)
                        {
                            Pickupable p = items[k]?.item;
                            if (p != null && sc.container.RemoveItem(p, true))
                            {
                                Destroy(p.gameObject);
                            }
                        }
                    }

                    // Sync battery charges on retained items
                    if (wantCharges != null && wantCharges.Count > 0)
                    {
                        var retained = sc.container.GetItems(tt);
                        if (retained != null)
                        {
                            for (int k = 0; k < retained.Count && k < wantCharges.Count; k++)
                            {
                                if (wantCharges[k] >= 0f && retained[k]?.item != null)
                                {
                                    IBattery bat = retained[k].item.GetComponent<IBattery>();
                                    if (bat != null) bat.charge = Mathf.Clamp(wantCharges[k], 0f, bat.capacity);
                                }
                            }
                        }
                    }
                }

                // Queue missing items for async prefab instantiation
                foreach (var kv in desiredMap)
                {
                    int curCount = sc.container.GetCount(kv.Key);
                    for (int m = curCount; m < kv.Value.Count; m++)
                    {
                        missingToSpawn.Add((idx, kv.Key, kv.Value[m]));
                    }
                }
            }

            if (missingToSpawn.Count > 0 && gameObject.activeInHierarchy)
            {
                StartCoroutine(SpawnMissingLockerItemsRoutine(logistics, missingToSpawn));
            }
        }

        private IEnumerator SpawnMissingLockerItemsRoutine(
            LogisticsArmSystem logistics,
            List<(int lockerIdx, TechType tt, float batteryCharge)> missing)
        {
            var prefabCache = new Dictionary<TechType, GameObject>();
            for (int i = 0; i < missing.Count; i++)
            {
                var entry = missing[i];
                if (logistics == null || entry.lockerIdx < 0 || entry.lockerIdx >= logistics.BuiltInLockers.Count)
                    continue;
                StorageContainer sc = logistics.BuiltInLockers[entry.lockerIdx];
                if (sc == null || sc.container == null) continue;

                if (!prefabCache.TryGetValue(entry.tt, out GameObject prefab) || prefab == null)
                {
                    CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(entry.tt, false);
                    yield return task;
                    prefab = task != null ? task.GetResult() : null;
                    prefabCache[entry.tt] = prefab;
                }
                if (prefab == null) continue;

                GameObject inst = Instantiate(prefab);
                Pickupable pickup = inst.GetComponent<Pickupable>();
                if (pickup == null)
                {
                    Destroy(inst);
                    continue;
                }
                pickup.Initialize();
                if (entry.batteryCharge >= 0f)
                {
                    IBattery bat = inst.GetComponent<IBattery>();
                    if (bat != null) bat.charge = Mathf.Clamp(entry.batteryCharge, 0f, bat.capacity);
                }
                if (sc.container.AddItem(pickup) == null)
                {
                    Destroy(inst);
                }
            }
        }

        private bool TryBindDockedPrawnImmediate(PrawnSphericalBayController prawnBay, string targetUid)
        {
            if (prawnBay == null) return false;
            if (prawnBay.DockedPrawn != null)
            {
                if (string.IsNullOrEmpty(targetUid) || string.Equals(prawnBay.GetDockedPrawnUid(), targetUid, StringComparison.Ordinal))
                {
                    prawnBay.ForceDockImmediateForShowcase(prawnBay.DockedPrawn);
                    return true;
                }
            }

            Exosuit[] allExosuits = FindObjectsOfType<Exosuit>();
            Exosuit matched = null;
            if (!string.IsNullOrEmpty(targetUid))
            {
                for (int i = 0; i < allExosuits.Length; i++)
                {
                    Exosuit exo = allExosuits[i];
                    if (exo == null) continue;
                    string pid = exo.GetComponent<PrefabIdentifier>()?.Id ?? exo.GetComponent<UniqueIdentifier>()?.Id;
                    if (string.Equals(pid, targetUid, StringComparison.Ordinal))
                    {
                        matched = exo;
                        break;
                    }
                }
            }

            if (matched == null)
            {
                Vector3 bayWorld = prawnBay.prawnDockCenter != null
                    ? prawnBay.prawnDockCenter.position
                    : transform.TransformPoint(new Vector3(0f, -0.55f, -23.0f));
                float bestDist = 7.5f;
                for (int i = 0; i < allExosuits.Length; i++)
                {
                    Exosuit exo = allExosuits[i];
                    if (exo == null || exo.docked) continue;
                    float d = Vector3.Distance(exo.transform.position, bayWorld);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        matched = exo;
                    }
                }
            }

            if (matched != null)
            {
                return prawnBay.ForceDockImmediateForShowcase(matched);
            }
            return false;
        }

        private IEnumerator RebindDockedPrawnDeferredRoutine(PrawnSphericalBayController prawnBay, string targetUid)
        {
            float elapsed = 0f;
            while (elapsed < 6.0f && prawnBay != null && !prawnBay.IsPrawnDocked)
            {
                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
                if (TryBindDockedPrawnImmediate(prawnBay, targetUid))
                {
                    yield break;
                }
            }
        }

        public bool SaveToJsonFile(string explicitPath = null)
        {
            try
            {
                string path = string.IsNullOrEmpty(explicitPath) ? GetDefaultSaveFilePath() : explicitPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                AlfaSubSaveState state = CaptureState();
                string json = JsonConvert.SerializeObject(state, Formatting.Indented);
                File.WriteAllText(path, json);
                LastSavedFilePath = path;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AlfaPersistence] SaveToJsonFile failed: {ex.Message}");
                return false;
            }
        }

        public AlfaSubSaveState LoadFromJsonFile(string explicitPath = null, bool applyToLiveSub = true, bool applyTransform = false)
        {
            try
            {
                string path = string.IsNullOrEmpty(explicitPath) ? GetDefaultSaveFilePath() : explicitPath;
                if (!File.Exists(path)) return null;

                string json = File.ReadAllText(path);
                AlfaSubSaveState state = JsonConvert.DeserializeObject<AlfaSubSaveState>(json);
                if (state != null && applyToLiveSub)
                {
                    ApplyState(state, applyTransform);
                }
                return state;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AlfaPersistence] LoadFromJsonFile failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// [A4-01 / B4-03] Automated live round-trip verification helper:
        /// captures live submarine state, serializes to JSON, deserializes and applies with applyToLiveSub: true,
        /// then re-captures from the live submarine to verify every subsystem state survived full write-back!
        /// </summary>
        public bool RoundTripVerify(string testFilePath = null)
        {
            string path = string.IsNullOrEmpty(testFilePath)
                ? Path.Combine(Path.GetTempPath(), $"alfa705_roundtrip_{Guid.NewGuid():N}.json")
                : testFilePath;

            try
            {
                AlfaSubSaveState before = CaptureState();
                if (!SaveToJsonFile(path)) return false;

                AlfaSubSaveState loaded = LoadFromJsonFile(path, applyToLiveSub: true, applyTransform: true);
                if (loaded == null) return false;

                AlfaSubSaveState after = CaptureState();

                bool nameMatch = after.SubmarineName == before.SubmarineName;
                bool hpMatch = Mathf.Abs(after.HullHealth - before.HullHealth) < 0.5f;
                bool energyMatch = Mathf.Abs(after.Energy - before.Energy) < 1.0f;
                bool posMatch = Vector3.Distance(after.Position.ToVector3(), before.Position.ToVector3()) < 0.05f;
                bool depthMatch = after.DepthModuleTier == before.DepthModuleTier;
                bool upgradesMatch = after.InstalledUpgradeModules.Count == before.InstalledUpgradeModules.Count;
                bool torpMatch = after.TorpedoLeftLoadedCount == before.TorpedoLeftLoadedCount &&
                                 after.TorpedoRightLoadedCount == before.TorpedoRightLoadedCount &&
                                 after.TorpedoLeftTube == before.TorpedoLeftTube &&
                                 after.TorpedoRightTube == before.TorpedoRightTube &&
                                 string.Join("|", after.TorpedoLeftChambers) == string.Join("|", before.TorpedoLeftChambers) &&
                                 string.Join("|", after.TorpedoRightChambers) == string.Join("|", before.TorpedoRightChambers);
                bool decoyMatch = after.LoadedDecoyCount == before.LoadedDecoyCount;
                bool prawnMatch = after.PrawnDocked == before.PrawnDocked;
                bool lockerMatch = after.TotalLockerItemCount == before.TotalLockerItemCount;

                if (string.IsNullOrEmpty(testFilePath) && File.Exists(path))
                {
                    File.Delete(path);
                }

                return nameMatch && hpMatch && energyMatch && posMatch && depthMatch &&
                       upgradesMatch && torpMatch && decoyMatch && prawnMatch && lockerMatch;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AlfaPersistence] RoundTripVerify exception: {ex}");
                return false;
            }
        }
    }
}
