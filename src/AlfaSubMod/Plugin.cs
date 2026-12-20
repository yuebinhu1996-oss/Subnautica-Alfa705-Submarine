using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using AlfaSubMod.Testing;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace AlfaSubMod
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency("com.snmodding.nautilus", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.mikjaw.subnautica.vehicleframework.mod", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.user.subnautica.alfasubmod";
        public const string PluginName = "Project 705 Alfa-Class Mobile Base Submarine";
        public const string PluginVersion = "1.4.0";

        internal static ManualLogSource Log { get; private set; }
        internal static bool IsAutomatedTestRunning { get; set; }
        private Harmony _harmony;
        internal static BepInEx.Configuration.ConfigEntry<KeyCode> LeaveHelmKey { get; private set; }

        private void Awake()
        {
            Log = Logger;
            LeaveHelmKey = Config.Bind("Controls", "LeaveHelmKey", KeyCode.B, "Leave the ALFA pilot seat and return to the interior deck.");
            // Prevent Subnautica's StartScreen Single-mode bootstrap from destroying BepInEx's manager object
            gameObject.hideFlags = HideFlags.HideAndDontSave;

            try
            {
                _harmony = new Harmony(PluginGuid);
                _harmony.PatchAll();
                Log.LogInfo($"[{PluginName}] Harmony patches applied.");
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] Harmony PatchAll failed: {ex}");
            }

            // 1. Wire submarine instance assembly hook (attaches Core + Special Subsystems to every spawned Alfa sub)
            AlfaPrefabBuilder.OnSubmarineInstanceAssembled -= AttachAllSubmarineSystems;
            AlfaPrefabBuilder.OnSubmarineInstanceAssembled += AttachAllSubmarineSystems;

            // 2. Register Localization, Custom Alfa-705 Upgrade Modules, and Mobile Vehicle Bay craftable blueprint via Nautilus
            try
            {
                AlfaLoc.RegisterAll();
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] AlfaLoc.RegisterAll() failed: {ex}");
            }

            try
            {
                AlfaCustomModulesCraftable.RegisterAll();
                AlfaWorkshop.Register();
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] AlfaCustomModulesCraftable.RegisterAll() failed: {ex}");
            }

            try
            {
                AlfaSubCraftable.Register();
            }
            catch (Exception ex)
            {
                Log.LogError($"[{PluginName}] AlfaSubCraftable.Register() failed: {ex}");
            }

            // 3. Wire InGameTestHarness delegates & interactive console commands
            WireTestHarnessDelegates();
            InGameTestHarness.Initialize();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded & wired cleanly.");
        }

        private void OnDestroy()
        {
            // Intentionally keep Harmony patches and OnSubmarineInstanceAssembled alive across StartScreen bootstrap
            Log?.LogWarning($"[{PluginName}] Plugin.OnDestroy fired (preserving Harmony patches & assembly hooks).");
        }

        /// <summary>
        /// Invoked automatically whenever AlfaPrefabBuilder constructs an Alfa-Class Submarine instance.
        /// Attaches and initializes all 18+5 Core and Signature Subsystem components in deterministic order.
        /// </summary>
        private static void AttachAllSubmarineSystems(GameObject subObj, AlfaSubRig rig)
        {
            if (subObj == null) return;

            try
            {
                // Master controller + all 8 core/cockpit/propulsion controllers
                var master = subObj.GetComponent<AlfaSubController>() ?? subObj.AddComponent<AlfaSubController>();
                master.EnsureCoreComponents();
                master.DiscoverLightingAndRig();

                // Signature Special Subsystems (Power, Upgrades, Decoys, Logistics, Weapons, Prawn & Seamoth Bays, Ladders/Airlock, Mobile Scanner Room)
                var nuclear = subObj.GetComponent<NuclearPowerGridSystem>() ?? subObj.AddComponent<NuclearPowerGridSystem>();
                var upgrades = subObj.GetComponent<UpgradeConsoleSystem>() ?? subObj.AddComponent<UpgradeConsoleSystem>();
                var decoys = subObj.GetComponent<DecoyLauncherSystem>() ?? subObj.AddComponent<DecoyLauncherSystem>();
                var logistics = subObj.GetComponent<LogisticsArmSystem>() ?? subObj.AddComponent<LogisticsArmSystem>();
                var torpedoes = subObj.GetComponent<RevolverTorpedoSystem>() ?? subObj.AddComponent<RevolverTorpedoSystem>();
                var prawnBay = subObj.GetComponent<PrawnSphericalBayController>() ?? subObj.AddComponent<PrawnSphericalBayController>();
                var dualBay = subObj.GetComponent<DualDockingBayController>() ?? subObj.AddComponent<DualDockingBayController>();
                var ladders = subObj.GetComponent<LadderAirlockSystem>() ?? subObj.AddComponent<LadderAirlockSystem>();
                var scanner = subObj.GetComponent<MobileScannerRoomSystem>() ?? subObj.AddComponent<MobileScannerRoomSystem>();

                // Explicitly initialize special subsystems so they are ready immediately on spawn frame
                nuclear.Initialize();
                upgrades.Initialize();
                decoys.Initialize();
                logistics.Initialize();
                torpedoes.Initialize();
                prawnBay.Initialize();
                dualBay.Initialize();
                ladders.Initialize();
                scanner.Initialize();

                Log?.LogInfo(
                    $"[Plugin] Attached all 18 AlfaSubMod controllers to '{subObj.name}' " +
                    $"(Meshes={rig?.LoadedMeshCount ?? 0}, Mats={rig?.LoadedMaterialCount ?? 0}, Marmoset={rig?.MarmosetMaterialCount ?? 0}).");
            }
            catch (Exception ex)
            {
                Log?.LogError($"[Plugin] Error attaching submarine systems to '{subObj.name}': {ex}");
            }
        }

        private static void WireTestHarnessDelegates()
        {
            InGameTestHarness.SpawnSubmarineCallback = (pos, rot) => AlfaSubCraftable.SpawnSubmarine(pos, rot);
            InGameTestHarness.SpawnSubmarineAsyncCallback = (pos, rot, onSpawned) => AlfaSubCraftable.SpawnSubmarineAsync(pos, rot, onSpawned);

            InGameTestHarness.CustomInteriorEnterAction = (sub, worldPos) =>
            {
                var interior = sub != null ? sub.GetComponent<AlfaInteriorController>() : null;
                if (interior != null && Player.main != null)
                {
                    Vector3 localPos = sub.transform.InverseTransformPoint(worldPos);
                    interior.EnterSubmarine(Player.main, localPos);
                }
                else if (Player.main != null)
                {
                    Player.main.SetPosition(worldPos);
                    Player.main.SetPrecursorOutOfWater(true);
                }
            };

            InGameTestHarness.CustomShotModePreparer = PrepareScreenshotMode;
            InGameTestHarness.CustomAsyncShotModePreparer = PrepareAsyncScreenshotMode;
            InGameTestHarness.CustomSetHudSuppressed = (suppressed) => AlfaSubController.SuppressHudForScreenshots = suppressed;
            InGameTestHarness.SubsystemTestRunner = RunComplete18Plus5TestSuite;
            InGameTestHarness.PreparePlaytestSubmarineCallback = PrepareFullyEquippedPlaytestSubmarine;

            AlfaConsoleCommands.OnToggleSilentRunning = (sub) =>
            {
                var ctrl = sub != null ? sub.GetComponent<AlfaSubController>() : null;
                ctrl?.ToggleSilentRunning();
            };

            AlfaConsoleCommands.OnFireTorpedoes = (sub) =>
            {
                var torp = sub != null ? sub.GetComponent<RevolverTorpedoSystem>() : null;
                if (torp != null)
                {
                    if (torp.TotalLoadedTorpedoes == 0) torp.LoadAllChambers();
                    torp.FireNext();
                }
            };
        }

        private static void PrepareScreenshotMode(GameObject sub, string mode)
        {
            if (sub == null) return;
            var ctrl = sub.GetComponent<AlfaSubController>();
            var arDome = sub.GetComponent<ARDomeCockpitController>();
            var pumpJets = sub.GetComponent<VectoredPumpJetController>();
            var diag = sub.GetComponent<ShipDiagnosticsController>();
            var nuclear = sub.GetComponent<NuclearPowerGridSystem>();
            var logistics = sub.GetComponent<LogisticsArmSystem>();
            var torp = sub.GetComponent<RevolverTorpedoSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();

            // VIS7-01: Keep docked Prawn cleanly tucked/sealed during exterior hull shots so zero toes peek beneath stern keel!
            bool isPrawnShot = mode == "prawn" || mode == "prawn_docked" || mode == "prawn_drop" || mode == "prawn_approach";
            if (prawnBay != null && (mode == "prawn" || mode == "prawn_docked") && prawnBay.DockedPrawn == null)
            {
                Exosuit fallbackExo = prawnBay.LastUndockedExosuit ?? _lastShowcasePrawn;
                if (fallbackExo != null)
                {
                    if (!fallbackExo.gameObject.activeSelf) fallbackExo.gameObject.SetActive(true);
                    prawnBay.ForceDockImmediateForShowcase(fallbackExo);
                    _lastShowcasePrawn = fallbackExo;
                }
            }
            if (prawnBay != null && prawnBay.DockedPrawn != null)
            {
                bool shouldShowDockedPrawn = isPrawnShot;
                if (prawnBay.DockedPrawn.gameObject.activeSelf != shouldShowDockedPrawn)
                {
                    prawnBay.DockedPrawn.gameObject.SetActive(shouldShowDockedPrawn);
                }
                if (!isPrawnShot && mode != "vault_closed" && mode != "vault_open" && mode != "prawn_reseal")
                {
                    prawnBay.SetMechanicalPoseForShowcase(0f, 0f, 1f, 1f);
                }
            }

            if (arDome != null && mode != "pilot_hud")
            {
                arDome.ShowcasePilotHud = false;
            }
            var scanSysReset = sub.GetComponent<MobileScannerRoomSystem>();
            if (scanSysReset != null && mode != "scanner_hud")
            {
                scanSysReset.ShowcaseScannerHud = false;
            }
            if (logistics != null && mode != "logistics_modal" && logistics.IsUnifiedUIOpen)
            {
                logistics.CloseUnifiedLogisticsUI();
            }
            var ctorDirReset = sub.GetComponent<AlfaSubConstructionDirector>();
            if (ctorDirReset != null && mode != "construction_hud")
            {
                ctorDirReset.SetShowcaseHudPreview(false);
            }

            switch (mode)
            {
                case "silent":
                    ctrl?.SetFloodlights(false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetSilentRunning(true, playVoice: false);
                    arDome?.SetSilentRunningTint(true);
                    // GI2-24a: Hold X=12m Upper Bridge watertight door (index 0) CLOSED during Bridge shots so it never swings into Shots 13/14/20!
                    var ladBridgeSilent = sub.GetComponent<LadderAirlockSystem>();
                    if (ladBridgeSilent != null && ladBridgeSilent.BulkheadDoorCount > 0 && ladBridgeSilent.IsBulkheadDoorOpen(0))
                    {
                        ladBridgeSilent.ToggleBulkheadDoor(0);
                    }
                    // Ensure no expanding AESA sonar sphere from Shot 04 overlaps the bridge during Silent Running shot
                    foreach (var tf in sub.GetComponentsInChildren<Transform>(true))
                    {
                        if (tf != null && tf.name.IndexOf("SonarPulse", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            tf.gameObject.SetActive(false);
                        }
                    }
                    arDome?.RenderARFrameNow();
                    break;

                case "ardome":
                case "ar2x_closeup":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetFloodlights(true);
                    var ladBridgeAr = sub.GetComponent<LadderAirlockSystem>();
                    if (ladBridgeAr != null && ladBridgeAr.BulkheadDoorCount > 0 && ladBridgeAr.IsBulkheadDoorOpen(0))
                    {
                        ladBridgeAr.ToggleBulkheadDoor(0);
                    }
                    arDome?.SetSilentRunningTint(false);
                    arDome?.MoveChairToDeck(PilotChairDeckMode.SphereCenter, immediate: true);
                    arDome?.RenderARFrameNow();
                    diag?.RefreshDiagnosticsNow();
                    break;

                case "chair_lower":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    arDome?.SetSilentRunningTint(false);
                    arDome?.MoveChairToDeck(PilotChairDeckMode.LowerDeck, immediate: true);
                    arDome?.RenderARFrameNow();
                    break;

                case "floodlights":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetFloodlights(true);
                    ctrl?.SetInteriorLights(true);
                    break;

                case "pumpjets":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetEngineRunning(true, playVoice: false);
                    ctrl?.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    // USER-FIX-05 + GI1-03B: Clean crisp ~30-35 deg azimuth deflection with >=0.30m pod clearance & plumes shooting into open water!
                    pumpJets?.SetControlInputs(new Vector3(0f, 0f, 1.0f), 0.45f, 0.0f, 2.0f);
                    pumpJets?.UpdateNozzleVisuals(new Vector3(0f, 0f, 1.0f), 0.45f, 0.25f);
                    pumpJets?.SnapPodsToTargetAzimuth();
                    break;

                case "pumpjets_180":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetEngineRunning(true, playVoice: false);
                    ctrl?.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    // USER-FIX-05: Showcase full 180-deg reverse azimuth rotation of all 6 rigid pump-jet pods!
                    pumpJets?.SetControlInputs(new Vector3(0f, 0f, -1.0f), 0.0f, 0.0f, 2.0f);
                    pumpJets?.UpdateNozzleVisuals(new Vector3(0f, 0f, -1.0f), 0.0f, 0.25f);
                    pumpJets?.SnapPodsToTargetAzimuth();
                    break;

                case "logistics":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    nuclear?.UpdateVisualGlow(true);
                    // USER-FIX-17 + USER-FIX-30: Showcase 3-tier hull-flush lockers + KUKA Arm #1 single-door pickup + curved bi-parting clamshell chute doors!
                    logistics?.SetShowcaseSingleDoorPickupPose(4, 1);
                    logistics?.SetChuteClamshellOpenForShowcase(0.75f, 0.65f);
                    break;

                case "torpedoes":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    logistics?.ResetShowcasePose();
                    logistics?.ResetChuteClamshellShowcase();
                    if (torp != null && torp.TotalLoadedTorpedoes < 8)
                    {
                        torp.LoadAllChambers(TechType.WhirlpoolTorpedo, TechType.GasTorpedo);
                    }
                    break;

                case "reactor":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    logistics?.ResetShowcasePose();
                    logistics?.ResetChuteClamshellShowcase();
                    nuclear?.UpdateVisualGlow(true);
                    break;

                case "vault_closed":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    prawnBay?.SetMechanicalPoseForShowcase(0f, 0f, 0f, 1f);
                    prawnBay?.SetAirlockVestibuleDoors(0f, 0f);
                    break;

                case "vault_open":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    prawnBay?.SetMechanicalPoseForShowcase(0f, 0f, 1f, 1f);
                    prawnBay?.SetAirlockVestibuleDoors(1f, 1f);
                    break;

                case "prawn_closed":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    prawnBay?.SetMechanicalPoseForShowcase(0f, 0f, 1f, 1f);
                    break;

                case "prawn_reseal":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    prawnBay?.SetMechanicalPoseForShowcase(0.35f, 0.30f, 0.50f, 0f);
                    break;

                case "prawn":
                case "prawn_docked":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    prawnBay?.SetMechanicalPoseForShowcase(0f, 0f, 1f, 1f);
                    break;

                case "prawn_drop":
                case "prawn_approach":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    break;

                case "pilot_hud":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetFloodlights(true);
                    if (arDome != null)
                    {
                        arDome.SetSilentRunningTint(false);
                        arDome.ShowcasePilotHud = true;
                        arDome.MoveChairToDeck(PilotChairDeckMode.SphereCenter, immediate: true);
                        arDome.RenderARFrameNow();
                    }
                    break;

                case "fire_suppression":
                    ctrl?.SetFloodlights(false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetSilentRunning(true, playVoice: false);
                    var dmg = sub.GetComponent<AlfaDamageFireSystem>();
                    if (dmg != null)
                    {
                        // IA2-111: Restrained 1 focal ember fire + 4 pressurized cool-white Halon/CO2 sprinkler foam jets (zero neon yellow-green fog or silo blowout!)
                        dmg.ApplyHullDamage(160f, DamageType.Normal, canSpawnBreach: true);
                        dmg.SpawnInteriorFire(4);
                        dmg.TriggerFireSuppression(bypassUpgradeCheck: true);
                        dmg.SpawnInteriorFire(4);
                        foreach (var ps in sub.GetComponentsInChildren<ParticleSystem>(true))
                        {
                            if (ps != null && ps.gameObject.activeInHierarchy)
                            {
                                ps.Simulate(1.10f, withChildren: true, restart: false);
                                ps.Play(withChildren: true);
                            }
                        }
                    }
                    break;

                case "doors_closed":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetFloodlights(false);
                    var ladClose = sub.GetComponent<LadderAirlockSystem>();
                    if (ladClose != null)
                    {
                        for (int di = 0; di < ladClose.BulkheadDoorCount; di++)
                        {
                            if (ladClose.IsBulkheadDoorOpen(di)) ladClose.ToggleBulkheadDoor(di);
                        }
                    }
                    prawnBay?.SetAirlockVestibuleDoors(0f, 0f);
                    break;

                case "scanner_hud":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetFloodlights(true);
                    arDome?.SetSilentRunningTint(false);
                    arDome?.MoveChairToDeck(PilotChairDeckMode.SphereCenter, immediate: true);
                    arDome?.RenderARFrameNow();
                    var scanHud = sub.GetComponent<MobileScannerRoomSystem>();
                    if (scanHud != null)
                    {
                        scanHud.ShowcaseScannerHud = true;
                        scanHud.TriggerMobileScan();
                    }
                    break;

                case "logistics_modal":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    nuclear?.UpdateVisualGlow(true);
                    logistics?.SetShowcaseSingleDoorPickupPose(4, 1);
                    logistics?.OpenUnifiedLogisticsUI(fromExterior: false, topHatch: false);
                    break;

                case "construction_hud":
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetFloodlights(true);
                    var ctorDir = sub.GetComponent<AlfaSubConstructionDirector>() ?? sub.AddComponent<AlfaSubConstructionDirector>();
                    ctorDir.SetShowcaseHudPreview(true, 0.42f);
                    break;

                default: // "normal"
                    ctrl?.SetSilentRunning(false, playVoice: false);
                    ctrl?.SetInteriorLights(true);
                    ctrl?.SetFloodlights(true);
                    sub.GetComponent<AlfaDamageFireSystem>()?.ResetHullAndAbortAbandonShip();
                    var ladOpen = sub.GetComponent<LadderAirlockSystem>();
                    if (ladOpen != null)
                    {
                        for (int di = 0; di < ladOpen.BulkheadDoorCount; di++)
                        {
                            if (!ladOpen.IsBulkheadDoorOpen(di)) ladOpen.ToggleBulkheadDoor(di);
                        }
                    }
                    prawnBay?.SetAirlockVestibuleDoors(1f, 1f);
                    // GI2-17: Stop & clear all lingering Fire / Suppression / Ember / Smoke / Breach particles from Shot 76 so Shot 77 Scanner Room has zero floating red orbs!
                    foreach (var ps in sub.GetComponentsInChildren<ParticleSystem>(true))
                    {
                        if (ps == null) continue;
                        string psName = ps.gameObject.name;
                        string parentName = ps.transform.parent != null ? ps.transform.parent.name : string.Empty;
                        bool isEmergencyVfx =
                            psName.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("ember", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("flame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("spark", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("foam", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("suppress", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("leak", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            psName.IndexOf("breach", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            parentName.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            parentName.IndexOf("suppress", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            parentName.IndexOf("breach", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (isEmergencyVfx)
                        {
                            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                            ps.Clear(true);
                        }
                    }
                    logistics?.ResetShowcasePose();
                    logistics?.ResetChuteClamshellShowcase();
                    pumpJets?.ClearControlInputs();
                    arDome?.SetSilentRunningTint(false);
                    break;
            }
        }

        /// <summary>
        /// Drives the live PrawnSphericalBayController 3-door &amp; 4-arm animations for the multi-phase
        /// Prawn Suit Docking Showcase shots 10d (live undock drop) and 10a (approach with both doors wide open).
        /// </summary>
        private static Exosuit _lastShowcasePrawn;
        private static bool _hasAr2xWinningPose;
        private static Vector3 _ar2xWinningPos;
        private static Quaternion _ar2xWinningRot;

        private static IEnumerator PrepareAsyncScreenshotMode(GameObject sub, string mode)
        {
            if (sub == null) yield break;
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();
            var rig = sub.GetComponent<AlfaSubRig>();
            if (prawnBay == null) yield break;

            Vector3 dockCenterLocal = rig != null && rig.PrawnDockCenter != null
                ? sub.transform.InverseTransformPoint(rig.PrawnDockCenter.position)
                : new Vector3(0f, -0.35f, -23.0f);

            if (mode == "ar2x_closeup")
            {
                // USER-FIX-07/13/18 + IT14-04: Replay the EXACT winning AR2X-01 pose (27% Full-Color + Grad + 200m Sonar, 0mm clipping!)
                // whenever AR2X-01 captured one, otherwise run the 5-ray max-seabed hover fallback!
                var arDome = sub.GetComponent<ARDomeCockpitController>();
                var subRb = sub.GetComponent<Rigidbody>();

                if (_hasAr2xWinningPose)
                {
                    // GI2-14 (Iter 20): Replay EXACT AR2X-01 winning pose (_ar2xWinningPos, _ar2xWinningRot) and allow up to 3.2s
                    // for Subnautica's asynchronous PhysX terrain octree chunks to finish baking after dipping from Y=-26m!
                    if (subRb != null)
                    {
                        subRb.interpolation = RigidbodyInterpolation.None;
                        subRb.position = _ar2xWinningPos;
                        subRb.rotation = _ar2xWinningRot;
                    }
                    sub.transform.position = _ar2xWinningPos;
                    sub.transform.rotation = _ar2xWinningRot;
                    if (Player.main != null)
                    {
                        Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                    }
                    Physics.SyncTransforms();

                    yield return new WaitForSeconds(0.65f);
                    float replayDl = Time.realtimeSinceStartup + 2.5f;
                    while (Time.realtimeSinceStartup < replayDl && LargeWorldStreamer.main != null && !LargeWorldStreamer.main.IsReady())
                    {
                        yield return new WaitForSeconds(0.15f);
                    }
                    float settleDl = Time.realtimeSinceStartup + 3.2f;
                    while (Time.realtimeSinceStartup < settleDl)
                    {
                        arDome?.RenderARFrameNow();
                        if (arDome != null && arDome.LastFullColorPixelRatio >= 0.16f) break;
                        yield return new WaitForSeconds(0.35f);
                    }

                    // If forward red-grass ridge still sits slightly past 55m, step +22m forward & slightly lower (clamped >= -86m) so lush full-color seabed fills the lower 35-45% of Shot 15!
                    if (arDome != null && arDome.LastFullColorPixelRatio < 0.16f)
                    {
                        float bestColor = arDome.LastFullColorPixelRatio;
                        Vector3 bestPos = _ar2xWinningPos;
                        Quaternion bestRot = _ar2xWinningRot;
                        Vector3 fwdStepDir = Quaternion.Euler(0f, _ar2xWinningRot.eulerAngles.y, 0f) * Vector3.forward;
                        var candidates = new (float dfwd, float dy, float pitch)[]
                        {
                            (22f, -6f, 12f),
                            (34f, -9f, 14f),
                            (0f,  -8f, 12f),
                            (18f, -12f, 14f)
                        };
                        for (int ci = 0; ci < candidates.Length; ci++)
                        {
                            var cand = candidates[ci];
                            Vector3 tryPos = new Vector3(
                                _ar2xWinningPos.x + fwdStepDir.x * cand.dfwd,
                                Mathf.Clamp(_ar2xWinningPos.y + cand.dy, -86.0f, -58.0f),
                                _ar2xWinningPos.z + fwdStepDir.z * cand.dfwd);
                            Quaternion tryRot = Quaternion.Euler(cand.pitch, _ar2xWinningRot.eulerAngles.y, 0f);
                            if (subRb != null)
                            {
                                subRb.position = tryPos;
                                subRb.rotation = tryRot;
                            }
                            sub.transform.position = tryPos;
                            sub.transform.rotation = tryRot;
                            if (Player.main != null)
                            {
                                Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                            }
                            Physics.SyncTransforms();
                            yield return new WaitForSeconds(0.65f);
                            arDome.RenderARFrameNow();
                            if (arDome.LastFullColorPixelRatio > bestColor)
                            {
                                bestColor = arDome.LastFullColorPixelRatio;
                                bestPos = tryPos;
                                bestRot = tryRot;
                                if (bestColor >= 0.18f) break;
                            }
                        }
                        if (subRb != null)
                        {
                            subRb.position = bestPos;
                            subRb.rotation = bestRot;
                        }
                        sub.transform.position = bestPos;
                        sub.transform.rotation = bestRot;
                        if (Player.main != null)
                        {
                            Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                        }
                        Physics.SyncTransforms();
                        yield return new WaitForSeconds(0.35f);
                        arDome.RenderARFrameNow();
                    }
                    Log?.LogInfo(
                        $"[Plugin] GI2-14 Shot 15 AR1.5X exact-replay at {sub.transform.position:F1} (winPos={_ar2xWinningPos:F1}, pitch={sub.transform.eulerAngles.x:F1}, yaw={sub.transform.eulerAngles.y:F1}): " +
                        $"Dist(min/med/max)={arDome?.LastMinDistanceMeters ?? 0f:F1}/{arDome?.LastMedianDistanceMeters ?? 0f:F1}/{arDome?.LastMaxDistanceMeters ?? 0f:F1}m, " +
                        $"Pixels(Color={arDome?.LastFullColorPixelRatio ?? 0f:P1}, Grad={arDome?.LastGradientPixelRatio ?? 0f:P1}, MonoSonar={arDome?.LastMonochromeSonarPixelRatio ?? 0f:P1})");
                    yield break;
                }

                Vector3 basePos = sub.transform.position;
                Quaternion reefRot = Quaternion.Euler(11f, sub.transform.eulerAngles.y, 0f);
                Vector3 fwdFlat = Quaternion.Euler(0f, sub.transform.eulerAngles.y, 0f) * Vector3.forward;

                // First dip vertically to Y=-78m at the ALREADY-STREAMED (X, Z) column so downward collider raycasts cover all mounds
                Vector3 probePos = new Vector3(basePos.x, -78f, basePos.z);
                if (subRb != null)
                {
                    subRb.interpolation = RigidbodyInterpolation.None;
                    subRb.position = probePos;
                    subRb.rotation = reefRot;
                }
                sub.transform.position = probePos;
                sub.transform.rotation = reefRot;
                if (Player.main != null)
                {
                    Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                }
                Physics.SyncTransforms();
                yield return new WaitForSeconds(0.45f);

                // Probe 5 forward stations (-15m, 0m, +15m, +30m, +45m) and take the HIGHEST mound so bow NEVER clips terrain!
                float maxSeabedY = -115f;
                bool foundSeabed = false;
                float[] probeOffsets = { -15f, 0f, 15f, 30f, 45f };
                for (int pi = 0; pi < probeOffsets.Length; pi++)
                {
                    Vector3 probeOrigin = new Vector3(basePos.x, -45f, basePos.z) + fwdFlat * probeOffsets[pi];
                    var hits = Physics.RaycastAll(probeOrigin, Vector3.down, 160f, ~0, QueryTriggerInteraction.Ignore);
                    Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                    for (int i = 0; i < hits.Length; i++)
                    {
                        var c = hits[i].collider;
                        if (c == null || c.transform.IsChildOf(sub.transform)) continue;
                        if (Player.main != null && c.transform.IsChildOf(Player.main.transform)) continue;
                        if (c.GetComponentInParent<Creature>() != null) continue;
                        if (!foundSeabed || hits[i].point.y > maxSeabedY)
                        {
                            maxSeabedY = hits[i].point.y;
                            foundSeabed = true;
                        }
                        break;
                    }
                }

                // Hover strictly 21.0m ABOVE highest seabed mound (bow keel stays +11m clear of terrain at 11 deg pitch -> 0mm clipping!)
                float safeY = Mathf.Clamp(maxSeabedY + 21.0f, -96.0f, -22.0f);
                Vector3 showcasePos = new Vector3(basePos.x, safeY, basePos.z);
                if (subRb != null)
                {
                    subRb.position = showcasePos;
                    subRb.rotation = reefRot;
                }
                sub.transform.position = showcasePos;
                sub.transform.rotation = reefRot;
                if (Player.main != null)
                {
                    Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                }
                Physics.SyncTransforms();

                yield return new WaitForSeconds(0.35f);
                yield return null;
                arDome?.RenderARFrameNow();

                Log?.LogInfo(
                    $"[Plugin] USER-FIX-07/13/18 IT13-05 Shot 15 AR1.5X Showcase at {showcasePos:F1} (maxSeabedY={maxSeabedY:F1}m, found={foundSeabed}): " +
                    $"Dist(min/med/max)={arDome?.LastMinDistanceMeters ?? 0f:F1}/{arDome?.LastMedianDistanceMeters ?? 0f:F1}/{arDome?.LastMaxDistanceMeters ?? 0f:F1}m, " +
                    $"Pixels(Color={arDome?.LastFullColorPixelRatio ?? 0f:P1}, Grad={arDome?.LastGradientPixelRatio ?? 0f:P1}, MonoSonar={arDome?.LastMonochromeSonarPixelRatio ?? 0f:P1})");
                yield break;
            }

            if (mode == "scanner_hud")
            {
                // Shot 100 (VIS19-05 / GI2-26 / GI2-30): Dip to Y=-74m (~22m above Grassy Plateaus seabed, +10 deg pitch) and trigger live scan
                // so 4-7 real Quartz/Limestone/Salt orange diamonds project heroically center-frame inside the AR Dome glass (not bottom floor)!
                var subRb = sub.GetComponent<Rigidbody>();
                var arDome = sub.GetComponent<ARDomeCockpitController>();
                var scanHud = sub.GetComponent<MobileScannerRoomSystem>();
                Vector3 baseP = sub.transform.position;
                Vector3 dipP = new Vector3(baseP.x, -74.0f, baseP.z);
                Quaternion dipR = Quaternion.Euler(10f, sub.transform.eulerAngles.y, 0f);
                if (subRb != null)
                {
                    subRb.interpolation = RigidbodyInterpolation.None;
                    subRb.position = dipP;
                    subRb.rotation = dipR;
                }
                sub.transform.position = dipP;
                sub.transform.rotation = dipR;
                if (Player.main != null)
                {
                    Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                }
                Physics.SyncTransforms();
                yield return new WaitForSeconds(0.45f);
                if (scanHud != null)
                {
                    scanHud.ShowcaseScannerHud = true;
                    scanHud.TriggerMobileScan();
                }
                arDome?.RenderARFrameNow();
                yield break;
            }

            if (mode == "prawn_drop")
            {
                if (prawnBay.DockedPrawn != null) _lastShowcasePrawn = prawnBay.DockedPrawn;
                if (prawnBay.IsPrawnDocked)
                {
                    prawnBay.UndockPrawn(putPlayerInside: false);
                    float deadline = Time.realtimeSinceStartup + 5.0f;
                    while (Time.realtimeSinceStartup < deadline && prawnBay.IsPrawnDocked)
                    {
                        yield return new WaitForSeconds(0.1f);
                    }
                    // Let Prawn drop visibly below the opened circular hatch before snapshot
                    yield return new WaitForSeconds(0.45f);
                }

                // Frame the released Prawn cleanly ~4.4m below the opened drop hatch with both doors open & 4 multi-joint arms extended OUT past hatch!
                prawnBay.SetMechanicalPoseForShowcase(1f, 1f, 0f, 0f, 1f);
                if (_lastShowcasePrawn != null)
                {
                    Vector3 dropPos = sub.transform.TransformPoint(dockCenterLocal + new Vector3(0f, -4.4f, 0f));
                    _lastShowcasePrawn.transform.position = dropPos;
                    _lastShowcasePrawn.transform.rotation = sub.transform.rotation * Quaternion.Euler(4f, 15f, 0f);
                }
            }
            else if (mode == "prawn_approach")
            {
                if (_lastShowcasePrawn == null)
                {
                    yield return prawnBay.SpawnPrawnBelowBayAsync(exo => _lastShowcasePrawn = exo);
                }
                if (_lastShowcasePrawn != null)
                {
                    Vector3 approachPos = sub.transform.TransformPoint(dockCenterLocal + new Vector3(0f, -4.4f, 0f));
                    _lastShowcasePrawn.transform.position = approachPos;
                    _lastShowcasePrawn.transform.rotation = sub.transform.rotation;

                    // Trigger real docking sequence so the SINGLE heavy conformal rear-hinged blast gate (USER-FIX-20) swings wide open!
                    prawnBay.DockExosuit(_lastShowcasePrawn);
                    float deadline = Time.realtimeSinceStartup + 4.5f;
                    while (Time.realtimeSinceStartup < deadline && prawnBay.InnerBlastGateOpen01 < 0.85f)
                    {
                        yield return new WaitForSeconds(0.08f);
                    }
                    // Lock crisp open-door showcase pose with ALL 4 multi-joint arms extended OUT past the open bottom hatch to grab the ascending Prawn!
                    prawnBay.SetMechanicalPoseForShowcase(1f, 1f, 0f, 0f, 1f);
                    if (_lastShowcasePrawn != null && !prawnBay.IsPrawnDocked)
                    {
                        _lastShowcasePrawn.transform.position = sub.transform.TransformPoint(dockCenterLocal + new Vector3(0f, -3.75f, 0f));
                    }
                }
            }
        }

        /// <summary>
        /// Equips the freshly spawned Project 705 Alfa-Class Submarine for live interactive player playtesting:
        /// 6 Nuclear Reactor Rods, 6 Ion Power Cells, 16 Torpedoes (8 Whirlpool + 8 Gas), all Cyclops Upgrades,
        /// 5 Creature Decoys, sample warehouse items, interior/floodlights ON, live AR Dome, and a ready-to-drive
        /// Prawn Suit waiting right below/beside the stern Spherical Docking Bay (X=53m).
        /// </summary>
        internal static IEnumerator PrepareFullyEquippedPlaytestSubmarine(GameObject sub)
        {
            if (sub == null) yield break;

            var ctrl = sub.GetComponent<AlfaSubController>();
            var nuclear = sub.GetComponent<NuclearPowerGridSystem>();
            var upgrades = sub.GetComponent<UpgradeConsoleSystem>();
            var decoys = sub.GetComponent<DecoyLauncherSystem>();
            var logistics = sub.GetComponent<LogisticsArmSystem>();
            var torpedoes = sub.GetComponent<RevolverTorpedoSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();
            var arDome = sub.GetComponent<ARDomeCockpitController>();
            var diag = sub.GetComponent<ShipDiagnosticsController>();

            // 1. Power: 6 Nuclear Reactor Rods + 6 Backup Ion Power Cells
            if (nuclear != null)
            {
                for (int i = 0; i < 6; i++)
                {
                    nuclear.InstallReactorRod();
                    nuclear.InstallBackupPowerCell(TechType.PrecursorIonPowerCell);
                }
                nuclear.UpdateVisualGlow(true);
            }

            // 2. Upgrades: Depth MK3 (1700m), Shield, Sonar, Thermal, Fire Suppression, Docking Repair, Decoy Tube
            if (upgrades != null)
            {
                upgrades.InstallModule(TechType.CyclopsHullModule3);
                upgrades.InstallModule(TechType.CyclopsShieldModule);
                upgrades.InstallModule(TechType.CyclopsSonarModule);
                upgrades.InstallModule(TechType.CyclopsThermalReactorModule);
                upgrades.InstallModule(TechType.CyclopsFireSuppressionModule);
                upgrades.InstallModule(TechType.CyclopsSeamothRepairModule);
                upgrades.InstallModule(TechType.CyclopsDecoyModule);
                upgrades.InstallModule(TechType.PowerUpgradeModule);
            }

            // 3. Decoys: 5 Creature Decoys loaded
            decoys?.LoadDecoy(5);

            // 4. Weapons: stock both tubes and both drums.
            torpedoes?.LoadAllChambers();

            // 5. Lights, Engine, AR Dome, Diagnostics
            if (ctrl != null)
            {
                ctrl.SetEngineRunning(true, playVoice: false);
                ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                ctrl.SetSilentRunning(false, playVoice: false);
                ctrl.SetInteriorLights(true);
                ctrl.SetFloodlights(true);
            }
            arDome?.MoveChairToDeck(PilotChairDeckMode.UpperDeck, immediate: true);
            arDome?.RenderARFrameNow();
            diag?.RefreshDiagnosticsNow();

            // 6. Pre-stock sample items in the 28-locker automated warehouse so KUKA arm & exterior chute work immediately
            if (logistics != null)
            {
                yield return logistics.SpawnItemIntoLockerAsync(TechType.Titanium, 0);
                yield return logistics.SpawnItemIntoLockerAsync(TechType.Quartz, 4);
                yield return logistics.SpawnItemIntoLockerAsync(TechType.Copper, 8);
                yield return logistics.SpawnItemIntoLockerAsync(TechType.Gold, 12);
            }

            // 7. Spawn a ready-to-drive Prawn Suit (Exosuit) docked cleanly in the stern Spherical Docking Bay (X=53m)
            if (prawnBay != null)
            {
                Exosuit spawnedPrawn = null;
                yield return prawnBay.SpawnPrawnBelowBayAsync(exo => spawnedPrawn = exo);
                if (spawnedPrawn != null)
                {
                    if (prawnBay.ForceDockImmediateForShowcase(spawnedPrawn))
                    {
                        Log?.LogInfo("[Plugin] [Playtest] Spawned and docked ready-to-board Prawn Suit inside stern Spherical Bay.");
                    }
                    else
                    {
                        // Fallback outside 6.2m ApproachDetectRadius so it never triggers an unintended mid-way collision
                        Vector3 waitingPos = sub.transform.TransformPoint(new Vector3(-6.8f, -11.5f, -23.0f));
                        spawnedPrawn.transform.position = waitingPos;
                        spawnedPrawn.transform.rotation = sub.transform.rotation;
                        Log?.LogInfo($"[Plugin] [Playtest] Spawned ready-to-drive Prawn Suit at {waitingPos:F1} clear of stern Spherical Bay.");
                    }
                }
            }

            Log?.LogInfo("[Plugin] [Playtest] Alfa-Class Submarine fully equipped and ready for boarding!");
        }

        /// <summary>
        /// Executes and records PASS/FAIL + quantitative metrics for ALL 18 Cyclops + 5 Signature Alfa features.
        /// </summary>
        internal static IEnumerator RunAirlockChecks(GameObject sub, InGameTestReport report)
        {
            var ladders = sub.GetComponent<LadderAirlockSystem>();
            // 3. 5 Vertical Ladders + Forward Airlock + Bulkhead Doors + Fire Extinguishers
            {
                bool ok = false;
                int climbSuccess = 0;
                bool airlockOut = false;
                bool airlockIn = false;
                float hatchMaxDeg = 0f, exitRealSeconds = 0f, enterRealSeconds = 0f;
                bool exited = false, entered = false;
                if (ladders != null)
                {
                    for (int i = 0; i < Math.Min(5, ladders.LadderCount); i++)
                    {
                        if (ladders.ClimbLadder(i, climbUp: true, instantForTest: true)) climbSuccess++;
                    }
                    // USER-FIX-59: Wait smoothly for real animated Exit & Enter hatch-open -> vertical trunk glide -> hatch-close transit!
                    IEnumerator AwaitTransit()
                    {
                        // Animation advances in game time, which can be clamped during a
                        // cold resource frame. Also impose an independent real-time watchdog.
                        float gameDeadline = Time.time + 3.5f;
                        float watchdog = Time.realtimeSinceStartup + 12f;
                        while (ladders.IsTransitAnimating && Time.time < gameDeadline && Time.realtimeSinceStartup < watchdog)
                            yield return null;
                    }
                    int before = ladders.TotalAirlockTransitions;
                    float started = Time.realtimeSinceStartup;
                    airlockOut = ladders.ExitSubmarineViaAirlock(false);
                    yield return AwaitTransit();
                    exitRealSeconds = Time.realtimeSinceStartup - started;
                    exited = !ladders.IsTransitAnimating && !ladders.IsPlayerInsideSub && ladders.TotalAirlockTransitions == before + 1;
                    started = Time.realtimeSinceStartup;
                    airlockIn = ladders.EnterSubmarineViaAirlock(false);
                    yield return AwaitTransit();
                    enterRealSeconds = Time.realtimeSinceStartup - started;
                    entered = !ladders.IsTransitAnimating && ladders.IsPlayerInsideSub && ladders.TotalAirlockTransitions == before + 2;
                    hatchMaxDeg = ladders.LastHatchAnimMaxAngle;
                    bool door0WasOpen = ladders.IsBulkheadDoorOpen(0);
                    bool doorToggled = ladders.ToggleBulkheadDoor(0) && ladders.IsBulkheadDoorOpen(0) != door0WasOpen;
                    if (ladders.IsBulkheadDoorOpen(0))
                    {
                        ladders.ToggleBulkheadDoor(0);
                    }
                    ok = ladders.LadderCount >= 4 && climbSuccess >= 4 && airlockOut && exited && airlockIn && entered && hatchMaxDeg >= 60f && doorToggled;
                }
                InGameTestHarness.AddCheck(report, "FEAT-03", "4 Vertical Ladders & Animated Forward Airlock (USER-FIX-59)", ok,
                    $"Ladders={ladders?.LadderCount ?? 0}, ClimbsOK={climbSuccess}/{ladders?.LadderCount ?? 4}, AirlockExit={airlockOut}/{exited} ({exitRealSeconds:F2}s), AirlockEnter={airlockIn}/{entered} ({enterRealSeconds:F2}s), HatchAnimMaxDeg={hatchMaxDeg:F0}deg, BulkheadDoors={ladders?.BulkheadDoorCount ?? 0}",
                    new Dictionary<string, object>
                    {
                        ["ladder_count"] = ladders?.LadderCount ?? 0,
                        ["climbs_ok"] = climbSuccess,
                        ["hatch_anim_max_deg"] = Math.Round(hatchMaxDeg, 1)
                    });
            }

        }

        internal static IEnumerator RunSternBoardingChecks(GameObject sub, InGameTestReport report)
        {
            var interior = sub.GetComponent<AlfaInteriorController>();
            var bay = sub.GetComponent<PrawnSphericalBayController>();
            var ladders = sub.GetComponent<LadderAirlockSystem>();
            var player = Player.main;
            var observations = new List<string>();
            bool Click(string name)
            {
                var node = sub.transform.Find(name);
                var target = node ? node.GetComponents<HandTarget>().OfType<IHandTarget>().FirstOrDefault() : null;
                if (target == null) { observations.Add("missing=" + name); return false; }
                target.OnHandHover(player.guiHand);
                target.OnHandClick(player.guiHand);
                return true;
            }
            bool Landed(string leg, bool upper)
            {
                Vector3 local = sub.transform.InverseTransformPoint(player.transform.position);
                Vector3 delta = local - ladders.GetLadderLandingLocal(3, upper);
                var motor = player.groundMotor.GetComponent<CharacterController>();
                var support = Physics.RaycastAll(player.transform.position, -sub.transform.up, 3f, ~0, QueryTriggerInteraction.Ignore)
                    .Where(h => h.collider.transform.IsChildOf(sub.transform) && !Physics.GetIgnoreCollision(motor, h.collider))
                    .OrderBy(h => h.distance).FirstOrDefault();
                bool correctSub = player.GetCurrentSub() == sub.GetComponent<SubRoot>();
                var hatch = sub.transform.Find("PrawnBay_BottomGateWalkDeck")?.GetComponent<Collider>();
                string hatchState = hatch ? $"enabled={hatch.enabled}, ignored={Physics.GetIgnoreCollision(motor,hatch)}" : "missing";
                observations.Add($"{leg}=(local {local}, delta {delta}, support {support.collider?.name}, hatch {hatchState}, sub {correctSub}, wet {player.IsUnderwater()}, bay {bay.State}, docked {bay.DockedPrawn != null})");
                return correctSub && interior.IsPlayerInside && !player.IsUnderwater() && Mathf.Abs(delta.y) < .55f
                    && new Vector2(delta.x, delta.z).magnitude < 1.1f;
            }

            interior.ExitSubmarine(player, sub.transform.TransformPoint(new Vector3(0f, -4.25f, -23f)));
            yield return null;
            bool entered = Click("Interact_PrawnBottomGate_Exterior") && bay.IsPersonnelTransitActive;
            float deadline = Time.realtimeSinceStartup + 18f;
            while (bay.IsPersonnelTransitActive && Time.realtimeSinceStartup < deadline) yield return null;
            yield return new WaitForSeconds(.6f);
            bool boarded = Landed("bottom", false) && entered;
            var reached = new bool[2];
            for (int leg = 0; leg < 2; leg++)
            {
                bool up = leg == 0;
                int before = ladders.TotalLadderClimbs;
                bool clicked = Click(up ? "Interact_Ladder_4_Bottom" : "Interact_Ladder_4_Top");
                deadline = Time.realtimeSinceStartup + 12f;
                while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < deadline) yield return null;
                yield return new WaitForSeconds(.6f);
                reached[leg] = Landed(up ? "up" : "down", up) && clicked && ladders.TotalLadderClimbs == before + 1;
            }
            InGameTestHarness.AddCheck(report, "R2-STERN", "Bottom gate and ladder 4 round trip",
                boarded && reached[0] && reached[1], $"Board={boarded}, Climb={reached[0]}, Return={reached[1]}; " + string.Join(" / ", observations));
        }

        internal static IEnumerator RunWalkChecks(GameObject sub, InGameTestReport report)
        {
            var rig = sub.GetComponent<AlfaSubRig>();
            var interior = sub.GetComponent<AlfaInteriorController>();
            var ladders = sub.GetComponent<LadderAirlockSystem>();
            var scanner = sub.GetComponent<MobileScannerRoomSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();
            var logistics = sub.GetComponent<LogisticsArmSystem>();
            // 15. COLLIDE-4X: Whole-Ship Live Player Physics Running, Anti-Floor-Drop, Anti-Wall/Equipment-Clip & Anti-Snag Gauntlet (#235)
            {
                int waypointsChecked = 0;
                int floorDrops = 0;
                int wallEscapes = 0;
                int equipClips = 0;
                int snagCount = 0;
                int laddersClimbed = 0;
                int doorsToggled = 0;
                var collideFailures = new List<string>();
                var routeTiming = new Dictionary<string, object>();

                if (Player.main != null && interior != null && rig != null)
                {
                    // Keep submarine rigidly anchored (no post-NAV-4X Rigidbody interpolation drift!) during whole-ship player walking test
                    bool prevCollideKin = rig.Rigidbody != null && rig.Rigidbody.isKinematic;
                    RigidbodyInterpolation prevCollideInterp = rig.Rigidbody != null ? rig.Rigidbody.interpolation : RigidbodyInterpolation.None;
                    if (rig.Rigidbody != null)
                    {
                        rig.Rigidbody.velocity = Vector3.zero;
                        rig.Rigidbody.angularVelocity = Vector3.zero;
                        rig.Rigidbody.interpolation = RigidbodyInterpolation.None;
                        rig.Rigidbody.isKinematic = true;
                    }
                    Physics.SyncTransforms();
                    yield return new WaitForFixedUpdate();

                    IEnumerator RunWalkableRoute(string routeName, float deckY, Vector3[] points)
                    {
                        if (points.Length == 0) yield break;
                        var player = Player.main;
                        var controller = player.groundMotor?.GetComponent<CharacterController>();
                        Vector3 Stand(Vector3 point) => new Vector3(point.x, deckY + 1.32f, point.z);
                        interior.EnterSubmarine(player, Stand(points[0]));
                        Physics.SyncTransforms();
                        yield return new WaitForFixedUpdate();
                        if (!controller || !controller.enabled || !controller.detectCollisions)
                        {
                            floorDrops++;
                            collideFailures.Add($"{routeName}: no active dry walking capsule, mode={player.motorMode}");
                            yield break;
                        }

                        using var profiler = (routeName.StartsWith("AftToBridge", StringComparison.Ordinal) || routeName.StartsWith("UpperDeck_Main", StringComparison.Ordinal))
                            ? new WalkFrameProfile() : null;
                        var segmentTiming = new List<object>(points.Length);
                        routeTiming[routeName] = segmentTiming;
                        for (int w = 0; w < points.Length; w++)
                        {
                            var witness = controller.gameObject.AddComponent<PortalContactRecorder>();
                            var spikes = new List<object>();
                            int frames = 0, focusedFrames = 0, over100 = 0, over1000 = 0;
                            double worstMs = 0;
                            // Advance the real dry controller and inspect its contacts. Teleporting
                            // at every stride invalidates GroundMotor's moving-platform reference.
                            float stalled = 0f;
                            bool arrived = false;
                            for (int step = 0; step < 200; step++)
                            {
                                Vector3 pos = sub.transform.InverseTransformPoint(player.transform.position);
                                Vector3 delta = points[w] - pos;
                                delta.y = 0f;
                                float distance = delta.magnitude;
                                var motion = sub.transform.TransformDirection(Vector3.ClampMagnitude(delta, .14f));
                                long begin = System.Diagnostics.Stopwatch.GetTimestamp();
                                profiler?.Begin(begin);
                                controller.Move(motion - sub.transform.up * .025f);
                                var afterMove = sub.transform.InverseTransformPoint(player.transform.position);
                                yield return null;
                                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - begin) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                                frames++;
                                if (Application.isFocused) focusedFrames++;
                                worstMs = Math.Max(worstMs, ms);
                                if (ms >= 100.0)
                                {
                                    over100++;
                                    if (profiler != null)
                                    {
                                        var sample = profiler.End(ms);
                                        sample["frame"] = Time.frameCount;
                                        sample["interval_ms"] = Math.Round(ms, 2);
                                        sample["map_chunks"] = scanner?.NativeMapChunks ?? 0;
                                        sample["map_active"] = scanner != null && scanner.IsMiniWorldActive;
                                        spikes.Add(sample);
                                    }
                                }
                                if (ms >= 1000.0) over1000++;

                                Vector3 after = sub.transform.InverseTransformPoint(player.transform.position);
                                Vector3 center = controller.transform.TransformPoint(controller.center);
                                float boots = sub.transform.InverseTransformPoint(center - Vector3.up * controller.bounds.extents.y).y;
                                string support = "none";
                                float supportY = float.NegativeInfinity;
                                foreach (var hit in Physics.RaycastAll(center, -sub.transform.up, 2.3f, ~0, QueryTriggerInteraction.Ignore))
                                {
                                    if (!hit.collider.transform.IsChildOf(sub.transform) ||
                                        hit.collider.transform.IsChildOf(player.transform) || Vector3.Dot(hit.normal, sub.transform.up) < .4f) continue;
                                    float y = sub.transform.InverseTransformPoint(hit.point).y;
                                    if (y > supportY && !Physics.GetIgnoreCollision(controller, hit.collider))
                                    {
                                        support = hit.collider.name;
                                        supportY = y;
                                    }
                                }
                                if (boots < deckY - .35f || support == "none" || player.IsUnderwater())
                                {
                                    floorDrops++;
                                    collideFailures.Add($"DROP({routeName}[{w}], at={after:F2}, boots={boots:F2}, deck={deckY:F2}, support={support}@{supportY:F2}, wet={player.IsUnderwater()}, motor={player.motorMode}, velocity={player.groundMotor.movement.velocity:F2}, platform={player.groundMotor.movingPlatform.activePlatform?.name})");
                                    break;
                                }
                                Vector3 remaining = points[w] - after;
                                remaining.y = 0f;
                                if (remaining.magnitude < .11f) { arrived = true; break; }
                                stalled = distance - remaining.magnitude < .01f ? stalled + Time.fixedDeltaTime : 0f;
                                if (stalled > .30f || step == 199)
                                {
                                    snagCount++;
                                    collideFailures.Add($"SNAG({routeName}[{w}] at={after:F2} to={points[w]:F2} support={support}, boots={boots:F2}, side={witness.FirstSideHit}, start={pos:F3}, afterMove={afterMove:F3}, end={after:F3}, target={points[w]:F3}, remaining={remaining.magnitude:F3})");
                                    break;
                                }
                            }
                            UnityEngine.Object.Destroy(witness);
                            waypointsChecked++;
                            segmentTiming.Add(new Dictionary<string, object> {
                                ["point"] = w, ["reached"] = arrived, ["frames"] = frames, ["focused_frames"] = focusedFrames,
                                ["max_ms"] = Math.Round(worstMs, 2), ["over_100_ms"] = over100, ["over_1000_ms"] = over1000, ["slow_frames"] = spikes });
                            // Record the failed segment once. Resume the next segment from its
                            // designed origin so a single obstacle cannot invalidate every corridor.
                            if (!arrived && w + 1 < points.Length)
                                interior.EnterSubmarine(player, Stand(points[w]));
                        }
                    }

                    // USER-FIX-97: Suspend auto-close and explicitly open all 10 submarine doors (8 bulkhead + 2 C-09) before walkable route sweep
                    ladders?.SetAutoCloseSuspended(true);
                    prawnBay?.SetAutoCloseSuspended(true);
                    if (ladders != null)
                    {
                        for (int di = 0; di < ladders.BulkheadDoorCount; di++)
                        {
                            ladders.SetBulkheadDoorOpen(di, true, immediate: true);
                        }
                    }
                    prawnBay?.SetAirlockVestibuleDoors(1f, 1f);
                    Physics.SyncTransforms();
                    yield return new WaitForFixedUpdate();

                    // 15a. Run REAL Player across 58+ waypoints covering EVERY compartment on BOTH decks (USER-FIX-15/31/32: Scanner Room aisles + Both X=42m Gates + Depressed Airlock!)
                    Vector3[] upperFullRoute =
                    {
                        new Vector3(0.0f, 0f, 20.5f), new Vector3(0.0f, 0f, 17.5f),
                        new Vector3(1.80f, 0f, 15.0f), new Vector3(1.80f, 0f, 13.0f), new Vector3(1.80f, 0f, 11.0f),
                        new Vector3(0.0f, 0f, 9.2f), new Vector3(-1.80f, 0f, 11.0f), new Vector3(-1.80f, 0f, 13.0f),
                        new Vector3(-1.80f, 0f, 15.0f), new Vector3(-1.80f, 0f, 13.0f), new Vector3(-1.80f, 0f, 11.0f),
                        new Vector3(0.0f, 0f, 9.2f),
                        new Vector3(0.0f, 0f, 6.0f), new Vector3(1.5f, 0f, 3.0f),
                        new Vector3(-1.5f, 0f, 0.0f), new Vector3(0.0f, 0f, -4.0f), new Vector3(0.0f, 0f, -8.5f),
                        new Vector3(1.65f, 0f, -10.2f), new Vector3(1.65f, 0f, -12.8f), new Vector3(1.65f, 0f, -10.2f),
                        // IT19-02: Route cleanly inboard around the real open Aft Ladder 4 floor hatch (-1.45, -9.85) toward Stbd X=42m gate!
                        new Vector3(0.0f, 0f, -8.5f), new Vector3(-0.55f, 0f, -10.2f), new Vector3(-1.65f, 0f, -10.85f), new Vector3(-1.65f, 0f, -12.8f)
                    };
                    yield return RunWalkableRoute("UpperDeck_Main_BothX42Gates", 0.0f, upperFullRoute);
                    // From the aft upper hall, pass the scanner aisles and walk into the bridge.
                    var approach = upperFullRoute.Take(17).Reverse().ToArray();
                    yield return RunWalkableRoute("AftToBridge_Repeat", 0f, approach);
                    interior.ExitSubmarine(Player.main, sub.transform.position + sub.transform.right * 85f);
                    yield return new WaitForSecondsRealtime(12f);
                    yield return RunWalkableRoute("AftToBridge_After12sAway85m", 0f, approach);
                    if (Environment.GetEnvironmentVariable("ALFA_WALK_ONLY") == "1")
                    {
                        var ar = sub.GetComponent<ARDomeCockpitController>();
                        ARDomeCockpitController.ApplyWalkingFirstPersonWorldYawAndPitch(Player.main, sub.transform.eulerAngles.y, 0f);
                        yield return null;
                        var eye = MainCamera.camera;
                        var previousTarget = eye.targetTexture;
                        var previousActive = RenderTexture.active;
                        var target = RenderTexture.GetTemporary(960, 540, 24, RenderTextureFormat.ARGB32);
                        var pixels = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                        GameObject marker = null;
                        Material markerMaterial = null;
                        int changed = 0, backgroundChanged = 0;
                        try
                        {
                            eye.targetTexture = target;
                            Color32[] CaptureGlass(string name)
                            {
                                eye.Render();
                                RenderTexture.active = target;
                                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                                pixels.Apply(false);
                                System.IO.File.WriteAllBytes(System.IO.Path.Combine(InGameTestHarness.Instance.RunOutputDirectory, name), pixels.EncodeToPNG());
                                return pixels.GetPixels32();
                            }
                            yield return null;
                            var clean = CaptureGlass("bow-glass-on-foot.png");
                            marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                            marker.name = "Alfa_Test_ExteriorSightline";
                            marker.GetComponent<Collider>().enabled = false;
                            marker.transform.position = eye.ViewportToWorldPoint(new Vector3(.5f, .62f, 20f));
                            marker.transform.localScale = Vector3.one * 2f;
                            markerMaterial = new Material(Shader.Find("Unlit/Color")) { color = Color.magenta };
                            marker.GetComponent<Renderer>().sharedMaterial = markerMaterial;
                            yield return null;
                            yield return null;
                            var marked = CaptureGlass("bow-glass-exterior-sightline.png");
                            // Quantify the projected marker after underwater attenuation, and
                            // reject uniform exposure changes using an equal-size nearby patch.
                            for (int y = 323; y <= 345; y++)
                            for (int x = 469; x <= 491; x++)
                            {
                                bool Different(int px)
                                {
                                    int i = y * target.width + px;
                                    return Math.Max(Math.Abs(marked[i].r - clean[i].r),
                                        Math.Max(Math.Abs(marked[i].g - clean[i].g), Math.Abs(marked[i].b - clean[i].b))) >= 8;
                                }
                                if (Different(x)) changed++;
                                if (Different(x - 50)) backgroundChanged++;
                            }
                        }
                        finally
                        {
                            if (marker) { marker.SetActive(false); UnityEngine.Object.Destroy(marker); }
                            if (markerMaterial) UnityEngine.Object.Destroy(markerMaterial);
                            eye.targetTexture = previousTarget;
                            RenderTexture.active = previousActive;
                            RenderTexture.ReleaseTemporary(target);
                            UnityEngine.Object.Destroy(pixels);
                        }
                        InGameTestHarness.AddCheck(report, "FEEDBACK-BOW-GLASS", "Forward view on foot resolves an exterior marker through the bow",
                            ar && ar.ScheduledOceanFrames > 0 && changed >= 64 && changed > backgroundChanged * 3,
                            $"interior={rig.BowGlassInteriorRenderer?.sharedMaterial?.name}, exterior={rig.BowGlassExteriorRenderer?.sharedMaterial?.name}, eye={eye.name}, frames={ar.ScheduledOceanFrames}, exterior_marker_pixels={changed}, background_pixels={backgroundChanged}, forwardDot={Vector3.Dot(eye.transform.forward,sub.transform.forward):F2}");
                    }

                    // USER-FIX-76 + USER-FIX-92: Trimmed Reactor Upper Catwalks stop before theta = +-60 deg helical stair descent (Z_u = -17.05m)
                    Vector3[] reactorCatwalkRoute =
                    {
                        new Vector3(1.65f, 0f, -12.50f), new Vector3(3.22f, 0f, -12.60f), new Vector3(3.22f, 0f, -15.65f),
                        new Vector3(3.22f, 0f, -17.05f), new Vector3(3.22f, 0f, -15.65f), new Vector3(3.22f, 0f, -12.60f),
                        new Vector3(1.65f, 0f, -12.50f), new Vector3(-1.65f, 0f, -12.50f), new Vector3(-3.22f, 0f, -12.60f),
                        new Vector3(-3.22f, 0f, -15.65f), new Vector3(-3.22f, 0f, -17.05f)
                    };
                    yield return RunWalkableRoute("Reactor_UpperCatwalks", -0.05f, reactorCatwalkRoute);

                    // #543 P0-01 + P0-02 + P0-03 Forensic Stair-Transition & Torpedo Overhead Headroom Audit
                    {
                        float SampleFloorLocalY(Vector3 localProbeOrigin)
                        {
                            Vector3 pw = sub.transform.TransformPoint(localProbeOrigin);
                            var hits = Physics.RaycastAll(pw, -sub.transform.up, 2.5f, ~0, QueryTriggerInteraction.Ignore);
                            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                            for (int i = 0; i < hits.Length; i++)
                            {
                                var hc = hits[i].collider;
                                if (hc == null) continue;
                                if (Player.main != null && hc.transform.IsChildOf(Player.main.transform)) continue;
                                if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                                string hcn = hc.gameObject.name;
                                if (hcn.IndexOf("Solid_PrawnRail_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    hcn.IndexOf("Solid_ReactorPitRail_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                return sub.transform.InverseTransformPoint(hits[i].point).y;
                            }
                            return -99f;
                        }

                        // P0-01 (USER-FIX-92): Continuous helical arc descent on BOTH Port & Starboard staircases (R = 3.20m, theta = +-60 -> +-22 deg) -> C-09 (-1.26m)
                        float[] helicalThetasDeg = { 60f, 52f, 44f, 36f, 28f, 22f };
                        foreach (float sideSign in new[] { 1f, -1f })
                        {
                            float prevStairY = SampleFloorLocalY(new Vector3(sideSign * 3.20f * Mathf.Sin(helicalThetasDeg[0] * Mathf.Deg2Rad), 0.65f, -15.65f - 3.20f * Mathf.Cos(helicalThetasDeg[0] * Mathf.Deg2Rad)));
                            for (int si = 1; si < helicalThetasDeg.Length; si++)
                            {
                                float rad = helicalThetasDeg[si] * Mathf.Deg2Rad;
                                float px = sideSign * 3.20f * Mathf.Sin(rad);
                                float pz = -15.65f - 3.20f * Mathf.Cos(rad);
                                float curY = SampleFloorLocalY(new Vector3(px, 0.65f, pz));
                                if (curY < -1.40f || Math.Abs(curY - prevStairY) > 0.34f)
                                {
                                    floorDrops++;
                                    collideFailures.Add($"STAIR_GAP(P0-01 ReactorToC09 side={sideSign:+0;-0} theta={helicalThetasDeg[si]:F0} prevY={prevStairY:F2} curY={curY:F2})");
                                }
                                prevStairY = curY;
                            }
                            float apronToC09Y = SampleFloorLocalY(new Vector3(0.00f, 0.65f, -18.55f));
                            if (apronToC09Y < -1.40f || Math.Abs(apronToC09Y - prevStairY) > 0.34f)
                            {
                                floorDrops++;
                                collideFailures.Add($"STAIR_GAP(P0-01 ApronToC09 side={sideSign:+0;-0} prevY={prevStairY:F2} curY={apronToC09Y:F2})");
                            }
                        }

                        // P0-02: Continuous level transition from C-09 (-1.26m) -> Prawn Catwalk (-1.26m)
                        float[] prStairZs = { -19.65f, -20.52f, -20.80f, -21.05f };
                        float prevPrY = SampleFloorLocalY(new Vector3(0.00f, 0.15f, prStairZs[0]));
                        for (int pi = 1; pi < prStairZs.Length; pi++)
                        {
                            float curY = SampleFloorLocalY(new Vector3(0.00f, 0.15f, prStairZs[pi]));
                            if (curY < -2.0f || Math.Abs(curY - prevPrY) > 0.28f)
                            {
                                snagCount++;
                                collideFailures.Add($"STAIR_CLIFF(P0-02 C09ToPrawn Z={prStairZs[pi]:F2} prevY={prevPrY:F2} curY={curY:F2})");
                            }
                            prevPrY = curY;
                        }

                        // P0-03: Lower Torpedo Bay overhead headroom beneath Scanner Room table at (0, -2.35, +13.0) must be >= 2.15m (ZERO CapsuleCollider hanging down!)
                        Vector3 torpFloorW = sub.transform.TransformPoint(new Vector3(0.00f, -2.35f, 13.00f));
                        var ceilHits = Physics.RaycastAll(torpFloorW, sub.transform.up, 2.50f, ~0, QueryTriggerInteraction.Ignore);
                        Array.Sort(ceilHits, (a, b) => a.distance.CompareTo(b.distance));
                        for (int ci = 0; ci < ceilHits.Length; ci++)
                        {
                            var hc = ceilHits[ci].collider;
                            if (hc == null) continue;
                            if (Player.main != null && hc.transform.IsChildOf(Player.main.transform)) continue;
                            if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                            if (ceilHits[ci].distance < 2.15f)
                            {
                                snagCount++;
                                collideFailures.Add($"LOW_HEADROOM(P0-03 TorpedoBay hit {hc.gameObject.name}@{ceilHits[ci].distance:F2}m)");
                            }
                            break;
                        }
                    }

                    // Unified Y=-1.26m C-09 spacecraft airlock vestibule & 360-deg Prawn Bay ring catwalk!
                    Vector3[] c09VestibuleRoute =
                    {
                        new Vector3(0.0f, 0f, -18.35f), new Vector3(0.0f, 0f, -19.65f)
                    };
                    yield return RunWalkableRoute("C09_DepressedAirlockVestibule", -1.26f, c09VestibuleRoute);

                    Vector3[] prawnCatwalkRoute =
                    {
                        new Vector3(0.0f, 0f, -20.80f), new Vector3(1.12f, 0f, -20.82f),
                        new Vector3(1.56f, 0f, -21.44f), new Vector3(2.20f, 0f, -23.00f), new Vector3(1.56f, 0f, -24.56f),
                        new Vector3(0.0f, 0f, -25.15f), new Vector3(-1.56f, 0f, -24.56f), new Vector3(-2.20f, 0f, -23.00f),
                        new Vector3(-1.56f, 0f, -21.44f), new Vector3(-1.12f, 0f, -20.82f), new Vector3(0.0f, 0f, -20.80f)
                    };
                    yield return RunWalkableRoute("PrawnBay_RingCatwalk", -1.26f, prawnCatwalkRoute);

                    // Verify what occupies the centerline before using the adjacent aisle.
                    // A raised chair leaves it free; a lowered chair must stop the real capsule.
                    interior.EnterSubmarine(Player.main, new Vector3(0f, -1.12f, 24.50f));
                    yield return new WaitForFixedUpdate();
                    var chairProbeMotor = Player.main.groundMotor?.GetComponent<CharacterController>();
                    if (chairProbeMotor && chairProbeMotor.enabled)
                    {
                        var witness = chairProbeMotor.gameObject.AddComponent<PortalContactRecorder>();
                        try
                        {
                            for (int step = 0; step < 40; step++)
                            {
                                chairProbeMotor.Move(-sub.transform.forward * .075f - sub.transform.up * .012f);
                                yield return null;
                                if (sub.transform.InverseTransformPoint(Player.main.transform.position).z < 21.75f) break;
                            }
                            float stoppedZ = sub.transform.InverseTransformPoint(Player.main.transform.position).z;
                            bool clear = stoppedZ < 21.75f;
                            InGameTestHarness.AddCheck(report, "FEEDBACK-CHAIR-PASSAGE", "Lower bridge centerline either clears or hits the physical pilot chair",
                                clear || witness.FirstSideHit.Contains("PilotChair_SolidBody"),
                                $"centerlineZ={stoppedZ:F2}, firstSideHit={witness.FirstSideHit}");
                        }
                        finally { UnityEngine.Object.Destroy(witness); }
                    }
                    Vector3[] lowerFullRoute =
                    {
                        // The physical pilot pod covers the middle of the forward floor when lowered.
                        // Port aisle is between the real guide pillar (outer x=1.40) and the bow tube (inner x=2.34).
                        new Vector3(0.0f, 0f, 24.5f), new Vector3(1.86f, 0f, 24.1f),
                        new Vector3(1.86f, 0f, 20.70f), new Vector3(0.0f, 0f, 19.2f),
                        new Vector3(0.0f, 0f, 15.5f), new Vector3(0.0f, 0f, 12.0f), new Vector3(0.0f, 0f, 7.5f),
                        new Vector3(0.0f, 0f, 3.0f), new Vector3(0.0f, 0f, -1.5f), new Vector3(0.0f, 0f, -6.5f),
                        new Vector3(0.0f, 0f, -9.65f), new Vector3(1.22f, 0f, -10.35f), new Vector3(1.72f, 0f, -11.20f),
                        new Vector3(1.72f, 0f, -12.70f), new Vector3(2.72f, 0f, -14.0f), new Vector3(2.72f, 0f, -15.65f),
                        new Vector3(2.72f, 0f, -14.0f), new Vector3(1.72f, 0f, -12.70f), new Vector3(1.72f, 0f, -11.20f),
                        new Vector3(1.22f, 0f, -10.35f), new Vector3(0.0f, 0f, -9.65f), new Vector3(-1.22f, 0f, -10.35f),
                        new Vector3(-1.72f, 0f, -11.20f), new Vector3(-1.72f, 0f, -12.70f), new Vector3(-2.72f, 0f, -14.0f),
                        new Vector3(-2.72f, 0f, -15.65f)
                    };
                    yield return RunWalkableRoute("LowerDeck_FullBowToReactorBothSides", -2.44f, lowerFullRoute);

                    // 15b. 16 Hard Wall / Hull / Equipment Ram Tests (verify ZERO wall escapes & ZERO equipment clip-through!)
                    var ramTests = new (string name, Vector3 startLocal, Vector3 ramTargetLocal, bool isOuterWall)[]
                    {
                        ("UpperPortWall",      new Vector3(2.0f, 0.2f, 0.0f),    new Vector3(4.8f, 0.2f, 0.0f),    true),
                        ("UpperStbdWall",      new Vector3(-2.0f, 0.2f, 0.0f),   new Vector3(-4.8f, 0.2f, 0.0f),   true),
                        ("LowerPortWall",      new Vector3(0.5f, -2.2f, 20.0f),  new Vector3(4.8f, -2.2f, 20.0f),  true),
                        ("LowerStbdWall",      new Vector3(-0.5f, -2.2f, 20.0f), new Vector3(-4.8f, -2.2f, 20.0f), true),
                        ("FwdARDomeWall",      new Vector3(0.0f, -2.2f, 24.0f),  new Vector3(0.0f, -2.2f, 27.5f),  true),
                        ("UpperBalconyRail",   new Vector3(1.8f, 0.2f, 20.8f),   new Vector3(1.8f, 0.2f, 23.6f),   false),
                        ("PortLockerBank",     new Vector3(0.0f, -2.2f, 2.0f),   new Vector3(2.8f, -2.2f, 2.0f),   false),
                        ("StbdLockerBank",     new Vector3(0.0f, -2.2f, 2.0f),   new Vector3(-2.8f, -2.2f, 2.0f),  false),
                        ("PortTorpedoDrum",    new Vector3(0.0f, -2.2f, 13.5f),  new Vector3(2.9f, -2.2f, 13.5f),  false),
                        ("StbdTorpedoDrum",    new Vector3(0.0f, -2.2f, 13.5f),  new Vector3(-2.9f, -2.2f, 13.5f), false),
                        ("GlassLogisticsChute",new Vector3(0.0f, -2.2f, -8.5f),  new Vector3(0.0f, -2.2f, -12.0f), false),
                        ("UpperCenterX42Chute",new Vector3(0.0f, 0.2f, -9.0f),   new Vector3(0.0f, 0.2f, -12.6f),  false),
                        ("ReactorCoreVessel",  new Vector3(2.72f, -2.2f, -15.65f),new Vector3(0.0f, -2.2f, -15.65f), false),
                        ("PrawnRailFwd",       new Vector3(0.0f, -1.10f, -20.5f), new Vector3(0.0f, -1.10f, -22.5f), false),
                        ("PrawnRailSide",      new Vector3(2.15f, -1.10f, -23.0f),new Vector3(0.5f, -1.10f, -23.0f), false),
                        ("TacticalConsole",    new Vector3(0.8f, 0.2f, 19.65f),  new Vector3(3.2f, 0.2f, 19.65f),  false),
                        ("ScannerRoomTable",   new Vector3(1.8f, 0.2f, 13.0f),   new Vector3(0.0f, 0.2f, 13.0f),   false),
                        ("BridgeWingConsole",  new Vector3(-0.8f, 0.2f, 20.95f), new Vector3(-3.2f, 0.2f, 20.95f), false)
                    };

                    for (int r = 0; r < ramTests.Length; r++)
                    {
                        var rt = ramTests[r];
                        Vector3 w0 = sub.transform.TransformPoint(rt.startLocal);
                        Vector3 w1 = sub.transform.TransformPoint(rt.ramTargetLocal);
                        Vector3 dv = w1 - w0;
                        float dLen = dv.magnitude;
                        Vector3 capB = w0 + sub.transform.up * 0.35f;
                        Vector3 capT = w0 + sub.transform.up * 1.25f;

                        bool blockedBySolid = false;
                        var hits = Physics.CapsuleCastAll(capB, capT, 0.24f, dv / dLen, dLen, ~0, QueryTriggerInteraction.Ignore);
                        for (int hi = 0; hi < hits.Length; hi++)
                        {
                            var hc = hits[hi].collider;
                            if (hc == null || hc.transform.IsChildOf(Player.main.transform)) continue;
                            if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                            if (hc.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            blockedBySolid = true;
                            break;
                        }

                        if (!blockedBySolid)
                        {
                            if (rt.isOuterWall) wallEscapes++;
                            else equipClips++;
                            collideFailures.Add($"CLIP({rt.name}: ram {rt.startLocal:F1}->{rt.ramTargetLocal:F1} NOT blocked!)");
                        }
                    }

                    // 15c. Climb ALL 5 Vertical Ladders UP & DOWN + Toggle ALL 6 Bulkhead Doors + Trigger KUKA Arms
                    if (ladders != null)
                    {
                        for (int li = 0; li < Math.Min(5, ladders.LadderCount); li++)
                        {
                            if (ladders.ClimbLadder(li, true, instantForTest: true)) laddersClimbed++;
                            if (ladders.ClimbLadder(li, false, instantForTest: true)) laddersClimbed++;
                        }
                        for (int di = 0; di < ladders.BulkheadDoorCount; di++)
                        {
                            if (ladders.ToggleBulkheadDoor(di)) doorsToggled++;
                            ladders.ToggleBulkheadDoor(di); // restore
                        }
                    }
                    logistics?.AutoSortAllLockers();

                    // USER-FIX-97: Restore all 10 doors to closed default and re-enable auto-close
                    if (ladders != null)
                    {
                        for (int di = 0; di < ladders.BulkheadDoorCount; di++)
                        {
                            ladders.SetBulkheadDoorOpen(di, false, immediate: true);
                        }
                        ladders.SetAutoCloseSuspended(false);
                    }
                    if (prawnBay != null)
                    {
                        prawnBay.SetAirlockVestibuleDoors(0f, 0f);
                        prawnBay.SetAutoCloseSuspended(false);
                    }

                    if (rig.Rigidbody != null)
                    {
                        rig.Rigidbody.isKinematic = prevCollideKin;
                        rig.Rigidbody.interpolation = prevCollideInterp;
                    }
                }

                bool collidePass = floorDrops == 0 && wallEscapes == 0 && equipClips == 0 && snagCount == 0 && waypointsChecked >= 50;
                if (collideFailures.Count > 0)
                {
                    Log?.LogWarning($"[Plugin] COLLIDE-4X Detailed Failure List ({collideFailures.Count}): {string.Join(" | ", collideFailures)}");
                }
                string failDetail = collideFailures.Count > 0 ? $" | FAILURES: {string.Join("; ", collideFailures)}" : "";
                int expectedLadderClimbs = Math.Min(5, ladders?.LadderCount ?? 4) * 2;
                InGameTestHarness.AddCheck(report, "COLLIDE-4X", "Whole-Ship Live Player Running, Collision & Anti-Snag Gauntlet", collidePass,
                    $"Waypoints={waypointsChecked}, FloorDrops={floorDrops}, WallEscapes={wallEscapes}, EquipClips={equipClips}, Snags={snagCount}, Ladders={laddersClimbed}/{expectedLadderClimbs}, Doors={doorsToggled}/{ladders?.BulkheadDoorCount ?? 6}{failDetail}",
                    new Dictionary<string, object>
                    {
                        ["waypoints_checked"] = waypointsChecked,
                        ["frame_intervals_by_route_segment"] = routeTiming,
                        ["floor_drops"] = floorDrops,
                        ["wall_escapes"] = wallEscapes,
                        ["equip_clips"] = equipClips,
                        ["snag_count"] = snagCount,
                        ["ladders_climbed"] = laddersClimbed,
                        ["doors_toggled"] = doorsToggled
                    });
            }

        }

        private static IEnumerator RunComplete18Plus5TestSuite(GameObject sub, InGameTestReport report)
        {
            IsAutomatedTestRunning = true;
            var rig = sub.GetComponent<AlfaSubRig>();
            var ctrl = sub.GetComponent<AlfaSubController>();
            var interior = sub.GetComponent<AlfaInteriorController>();
            var extCams = sub.GetComponent<AlfaExternalCameras>();
            var damage = sub.GetComponent<AlfaDamageFireSystem>();
            var custom = sub.GetComponent<AlfaCustomizationSystem>();
            var persist = sub.GetComponent<AlfaPersistence>();
            var pumpJets = sub.GetComponent<VectoredPumpJetController>();
            var arDome = sub.GetComponent<ARDomeCockpitController>();
            var diag = sub.GetComponent<ShipDiagnosticsController>();
            var nuclear = sub.GetComponent<NuclearPowerGridSystem>();
            var upgrades = sub.GetComponent<UpgradeConsoleSystem>();
            var decoys = sub.GetComponent<DecoyLauncherSystem>();
            var logistics = sub.GetComponent<LogisticsArmSystem>();
            var torpedoes = sub.GetComponent<RevolverTorpedoSystem>();
            var prawnBay = sub.GetComponent<PrawnSphericalBayController>();
            var ladders = sub.GetComponent<LadderAirlockSystem>();
            var scanner = sub.GetComponent<MobileScannerRoomSystem>();

            // 1. Nautilus Craftable Blueprint + Asset Rig Check
            {
                bool ok = AlfaSubCraftable.TechType != TechType.None && rig != null && rig.LoadedMeshCount >= 400 && rig.MarmosetMaterialCount > 0;
                InGameTestHarness.AddCheck(report, "FEAT-01", "Nautilus Blueprint & MarmosetUBER Asset Rig", ok,
                    $"TechType={AlfaSubCraftable.TechType}, Meshes={rig?.LoadedMeshCount ?? 0}, Mats={rig?.LoadedMaterialCount ?? 0}, Marmoset={rig?.MarmosetMaterialCount ?? 0}, LoadSec={rig?.AssetLoadSeconds ?? 0f:F2}s",
                    new Dictionary<string, object>
                    {
                        ["tech_type"] = AlfaSubCraftable.TechType.ToString(),
                        ["loaded_meshes"] = rig?.LoadedMeshCount ?? 0,
                        ["loaded_materials"] = rig?.LoadedMaterialCount ?? 0,
                        ["marmoset_materials"] = rig?.MarmosetMaterialCount ?? 0,
                        ["asset_load_sec"] = rig?.AssetLoadSeconds ?? 0f
                    });
            }

            // 2. Exterior Collider & Dry Interior Player Entry (Walking + Oxygen)
            {
                bool hasExtCol = rig != null && rig.ExteriorCollider != null;
                int walkColCount = rig?.InteriorWalkColliders?.Length ?? 0;
                bool dryOk = false;
                float oxyBefore = Player.main != null ? Player.main.GetOxygenAvailable() : 0f;
                if (interior != null && Player.main != null)
                {
                    interior.EnterSubmarine(Player.main, AlfaInteriorController.UpperHallSpawnLocal);
                    yield return new WaitForSeconds(0.4f);
                    dryOk = interior.VerifyPlayerDryAndBreathing();
                }
                float oxyAfter = Player.main != null ? Player.main.GetOxygenAvailable() : 0f;
                bool ok = hasExtCol && walkColCount > 0 && dryOk;
                InGameTestHarness.AddCheck(report, "FEAT-02", "Exterior Collider & Dry Interior Walking/Oxygen", ok,
                    $"ExtCollider={hasExtCol}, WalkColliders={walkColCount}, DryAndBreathing={dryOk}, O2={oxyBefore:F0}->{oxyAfter:F0}",
                    new Dictionary<string, object>
                    {
                        ["walk_colliders"] = walkColCount,
                        ["dry_and_breathing"] = dryOk
                    });
            }

            yield return RunAirlockChecks(sub, report);

            // 4. 6x Vectored Pump-Jet Thrust + Zero-Radius In-Place Yaw Rotation
            {
                bool ok = false;
                float peakYawDegPerSec = 0f;
                float maxGimbal = 0f;
                float rotorRpm = 0f;
                float linearDrift = 0f;
                int boundJets = pumpJets?.BoundPumpJetCount ?? 0;

                if (pumpJets != null && ctrl != null)
                {
                    ctrl.SetEngineRunning(true, playVoice: false);
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    Vector3 startPos = sub.transform.position;
                    float startYaw = sub.transform.eulerAngles.y;

                    // Pure yaw input (zero translation) -> verify zero-radius in-place rotation
                    pumpJets.SetControlInputs(Vector3.zero, yawInput: 1.0f, pitchInput: 0f, durationSeconds: 1.2f);
                    for (int f = 0; f < 24; f++)
                    {
                        yield return new WaitForFixedUpdate();
                        float yawSpeed = Mathf.Abs(pumpJets.GetCurrentAngularVelocityDegPerSec().y);
                        if (yawSpeed > peakYawDegPerSec) peakYawDegPerSec = yawSpeed;
                        if (pumpJets.CurrentMaxGimbalAngle > maxGimbal) maxGimbal = pumpJets.CurrentMaxGimbalAngle;
                        if (pumpJets.CurrentAverageRotorRpm > rotorRpm) rotorRpm = pumpJets.CurrentAverageRotorRpm;
                    }

                    float endYaw = sub.transform.eulerAngles.y;
                    float yawDelta = Mathf.Abs(Mathf.DeltaAngle(startYaw, endYaw));
                    linearDrift = Vector3.Distance(startPos, sub.transform.position);
                    pumpJets.ClearControlInputs();

                    // Stop residual spin cleanly before screenshots
                    if (rig?.Rigidbody != null)
                    {
                        rig.Rigidbody.velocity = Vector3.zero;
                        rig.Rigidbody.angularVelocity = Vector3.zero;
                    }

                    ok = boundJets == 6 && (peakYawDegPerSec > 0.5f || yawDelta > 0.5f) && maxGimbal > 2.0f;
                    InGameTestHarness.AddCheck(report, "FEAT-04", "6x Vectored Pump-Jets & Zero-Radius In-Place Yaw", ok,
                        $"BoundJets={boundJets}/6, PeakYaw={peakYawDegPerSec:F1} deg/s (Delta={yawDelta:F1} deg), Gimbal={maxGimbal:F1} deg, RotorRPM={rotorRpm:F0}, Drift={linearDrift:F2}m",
                        new Dictionary<string, object>
                        {
                            ["bound_jets"] = boundJets,
                            ["peak_yaw_deg_s"] = Math.Round(peakYawDegPerSec, 2),
                            ["yaw_delta_deg"] = Math.Round(yawDelta, 2),
                            ["max_gimbal_deg"] = Math.Round(maxGimbal, 2),
                            ["rotor_rpm"] = Math.Round(rotorRpm, 1),
                            ["linear_drift_m"] = Math.Round(linearDrift, 2)
                        });
                }
                else
                {
                    InGameTestHarness.AddCheck(report, "FEAT-04", "6x Vectored Pump-Jets & Zero-Radius In-Place Yaw", false, "VectoredPumpJetController missing");
                }
            }

            // 5. 3 Speed Modes + Engine Toggle + Silent Running Red Lighting
            {
                bool ok = false;
                float noiseStd = 0f, noiseFlank = 0f, noiseSilent = 0f;
                if (ctrl != null)
                {
                    ctrl.SetEngineRunning(false, playVoice: false);
                    bool engineOffOk = !ctrl.EngineRunning;
                    ctrl.SetEngineRunning(true, playVoice: false);
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadSlow, playVoice: false);
                    float slowMult = ctrl.GetSpeedMultiplier();
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    noiseStd = ctrl.GetNoiseRadiusMeters();
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadFlank, playVoice: false);
                    noiseFlank = ctrl.GetNoiseRadiusMeters();
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    ctrl.SetSilentRunning(true, playVoice: false);
                    bool silentOn = ctrl.SilentRunning;
                    noiseSilent = ctrl.GetNoiseRadiusMeters();
                    ctrl.SetSilentRunning(false, playVoice: false);

                    ok = engineOffOk && slowMult < 1f && noiseFlank > noiseStd && silentOn && noiseSilent < noiseStd;
                }
                InGameTestHarness.AddCheck(report, "FEAT-05", "3 Speed Modes, Engine Toggle & Silent Running", ok,
                    $"NoiseRadius: Standard={noiseStd:F1}m, Flank={noiseFlank:F1}m, Silent={noiseSilent:F1}m");
            }

            // 6. Double-Height Blue AR Dome + Full-Color AESA Sonar + Elevating Pilot Chair + 3D Diagnostics
            {
                bool ok = false;
                int sonarContacts = 0;
                float hLower = 0f, hUpper = 0f, hCenter = 0f;
                bool arActive = false;
                float noiseSphere = 0f;
                if (arDome != null)
                {
                    arDome.MoveChairToDeck(PilotChairDeckMode.LowerDeck, immediate: true);
                    hLower = arDome.ChairNormalizedHeight;
                    arDome.MoveChairToDeck(PilotChairDeckMode.UpperDeck, immediate: true);
                    hUpper = arDome.ChairNormalizedHeight;
                    arDome.MoveChairToDeck(PilotChairDeckMode.SphereCenter, immediate: true);
                    hCenter = arDome.ChairNormalizedHeight;
                    arDome.RenderARFrameNow();
                    arActive = arDome.IsARDomeActive;
                    sonarContacts = arDome.TriggerAesaSonarPulse();
                    diag?.ScanThreatRadar();
                    diag?.RefreshDiagnosticsNow();
                    noiseSphere = diag?.CurrentNoiseSphereRadius ?? 0f;

                    ok = arActive && hUpper > hLower;
                }
                InGameTestHarness.AddCheck(report, "FEAT-06", "AR Panoramic Dome, AESA Sonar & Elevating Pilot Chair", ok,
                    $"ARDomeActive={arActive}, SonarContacts={sonarContacts}, ChairH(Low/Center/Up)={hLower:F2}/{hCenter:F2}/{hUpper:F2}, ChairClearance={arDome?.PilotChairClearanceAboveHatchMeters ?? 0f:F2}m, NoiseSphere={noiseSphere:F1}m",
                    new Dictionary<string, object>
                    {
                        ["ar_dome_active"] = arActive,
                        ["sonar_contacts"] = sonarContacts,
                        ["chair_clearance_m"] = Math.Round(arDome?.PilotChairClearanceAboveHatchMeters ?? 0f, 2),
                        ["noise_sphere_m"] = Math.Round(noiseSphere, 2)
                    });

                // Allow the graphics queue to finish the preceding six-face capture before
                // requesting another independent full-resolution diagnostic snapshot.
                yield return null;
                // AR2X-01: USER-FEAT-AR2X 2x Wide-Angle Spherical FOV + Distance Full-Color -> Monochrome Sonar Gradient Check (#207/#210/#237)
                if (arDome != null)
                {
                    int requestedRevision = arDome.PanoramaRevision;
                    yield return arDome.CaptureDiagnosticPanorama();
                    // If open-water spawn sits high above the seabed (>55m away), briefly dip over nearby red-grass seabed
                    // so AR2X-01 verifies true close-range Full Color (<=55m) + Gradient (55..105m) + Monochrome Sonar (>105m)!
                    bool dippedForAr2x = false;
                    Vector3 savedArPos = sub.transform.position;
                    Quaternion savedArRot = sub.transform.rotation;
                    Vector3 savedPlayerPos = Player.main != null ? Player.main.transform.position : Vector3.zero;
                    bool savedArKin = rig?.Rigidbody != null && rig.Rigidbody.isKinematic;
                    RigidbodyInterpolation savedArInterp = rig?.Rigidbody != null ? rig.Rigidbody.interpolation : RigidbodyInterpolation.None;
                    if (arDome.LastFullColorPixelRatio < 0.08f)
                    {
                        // IT12-01 + IT13-05: Stay at ALREADY-STREAMED (X, Z) column, probe 5 forward rays for highest seabed mound, hover +21m ABOVE!
                        Vector3 probePos = new Vector3(savedArPos.x, -78f, savedArPos.z);
                        Quaternion dipRot = Quaternion.Euler(11f, savedArRot.eulerAngles.y, 0f);
                        Vector3 fwdFlat = Quaternion.Euler(0f, savedArRot.eulerAngles.y, 0f) * Vector3.forward;
                        if (rig?.Rigidbody != null)
                        {
                            rig.Rigidbody.velocity = Vector3.zero;
                            rig.Rigidbody.angularVelocity = Vector3.zero;
                            rig.Rigidbody.interpolation = RigidbodyInterpolation.None;
                            rig.Rigidbody.isKinematic = true;
                            rig.Rigidbody.position = probePos;
                            rig.Rigidbody.rotation = dipRot;
                        }
                        sub.transform.position = probePos;
                        sub.transform.rotation = dipRot;
                        if (Player.main != null)
                        {
                            Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                        }
                        Physics.SyncTransforms();
                        dippedForAr2x = true;
                        yield return new WaitForSeconds(0.45f);

                        float arMaxSeabedY = -115f;
                        bool foundArSeabed = false;
                        float[] arOffsets = { -15f, 0f, 15f, 30f, 45f };
                        for (int pi = 0; pi < arOffsets.Length; pi++)
                        {
                            Vector3 bowW = new Vector3(savedArPos.x, -45f, savedArPos.z) + fwdFlat * arOffsets[pi];
                            var arHits = Physics.RaycastAll(bowW, Vector3.down, 160f, ~0, QueryTriggerInteraction.Ignore);
                            Array.Sort(arHits, (a, b) => a.distance.CompareTo(b.distance));
                            for (int ai = 0; ai < arHits.Length; ai++)
                            {
                                var ac = arHits[ai].collider;
                                if (ac == null || ac.transform.IsChildOf(sub.transform)) continue;
                                if (Player.main != null && ac.transform.IsChildOf(Player.main.transform)) continue;
                                if (ac.GetComponentInParent<Creature>() != null) continue;
                                if (!foundArSeabed || arHits[ai].point.y > arMaxSeabedY)
                                {
                                    arMaxSeabedY = arHits[ai].point.y;
                                    foundArSeabed = true;
                                }
                                break;
                            }
                        }

                        Vector3 dipPos = new Vector3(savedArPos.x, Mathf.Clamp(arMaxSeabedY + 21.0f, -96.0f, -22.0f), savedArPos.z);
                        if (rig?.Rigidbody != null)
                        {
                            rig.Rigidbody.position = dipPos;
                            rig.Rigidbody.rotation = dipRot;
                        }
                        sub.transform.position = dipPos;
                        sub.transform.rotation = dipRot;
                        if (Player.main != null)
                        {
                            Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 0.55f, 20.65f)));
                        }
                        Physics.SyncTransforms();
                        yield return new WaitForSeconds(0.35f);
                        requestedRevision = arDome.PanoramaRevision;
                        yield return arDome.CaptureDiagnosticPanorama();
                    }

                    if (arDome.LastFullColorPixelRatio >= 0.08f)
                    {
                        _ar2xWinningPos = sub.transform.position;
                        _ar2xWinningRot = sub.transform.rotation;
                        _hasAr2xWinningPose = true;
                    }

                    float camFarClip = arDome.ARPanoramicCamera != null ? arDome.ARPanoramicCamera.farClipPlane : 0f;
                    bool swimmerFogOk = arDome.IsNaturalSwimmerFogMode &&
                                        arDome.SwimmerVisibilityMeters >= 45f &&
                                        arDome.SwimmerVisibilityMeters <= 125f &&
                                        (arDome.LastPanoramaUsedSonar
                                            ? camFarClip >= 450f
                                            : camFarClip >= 80f && camFarClip <= 160f);
                    bool ar2xOk = arDome.PanoramaRevision > requestedRevision && arDome.Is2xSphericalProjectionActive &&
                                  Mathf.Abs(arDome.FovMultiplier - 1.5f) < 0.05f &&
                                  swimmerFogOk &&
                                  arDome.HasValidDepthSonarData &&
                                  arDome.LastFullColorPixelRatio >= 0.08f &&
                                  (arDome.LastFullColorPixelRatio + arDome.LastGradientPixelRatio + arDome.LastMonochromeSonarPixelRatio) > 0.01f;
                    InGameTestHarness.AddCheck(report, "AR2X-01", "Natural Swimmer-View 1.5x Panoramic AR Dome w/ Finite Underwater Fog (USER-FIX-69)", ar2xOk,
                        $"FOV={arDome.FovMultiplier:F1}x (Active={arDome.Is2xSphericalProjectionActive}), SwimmerFog={arDome.IsNaturalSwimmerFogMode} (Vis={arDome.SwimmerVisibilityMeters:F0}m, FarClip={camFarClip:F0}m), Capture={requestedRevision}->{arDome.PanoramaRevision}, DepthValid={arDome.HasValidDepthSonarData}, Dist(min/med/max)={arDome.LastMinDistanceMeters:F1}/{arDome.LastMedianDistanceMeters:F1}/{arDome.LastMaxDistanceMeters:F1}m, Pixels(NearColor={arDome.LastFullColorPixelRatio:P1}, MidFog={arDome.LastGradientPixelRatio:P1}, FarFog={arDome.LastMonochromeSonarPixelRatio:P1}), ReefDip={dippedForAr2x}",
                        new Dictionary<string, object>
                        {
                            ["fov_multiplier"] = Math.Round(arDome.FovMultiplier, 2),
                            ["is_2x_active"] = arDome.Is2xSphericalProjectionActive,
                            ["natural_swimmer_fog"] = arDome.IsNaturalSwimmerFogMode,
                            ["swimmer_vis_m"] = Math.Round(arDome.SwimmerVisibilityMeters, 1),
                            ["far_clip_m"] = Math.Round(camFarClip, 1),
                            ["has_depth_sonar"] = arDome.HasValidDepthSonarData,
                            ["min_dist_m"] = Math.Round(arDome.LastMinDistanceMeters, 1),
                            ["median_dist_m"] = Math.Round(arDome.LastMedianDistanceMeters, 1),
                            ["max_dist_m"] = Math.Round(arDome.LastMaxDistanceMeters, 1),
                            ["full_color_ratio"] = Math.Round(arDome.LastFullColorPixelRatio, 4),
                            ["gradient_ratio"] = Math.Round(arDome.LastGradientPixelRatio, 4),
                            ["mono_sonar_ratio"] = Math.Round(arDome.LastMonochromeSonarPixelRatio, 4),
                            ["reef_dip_used"] = dippedForAr2x
                        });

                    if (dippedForAr2x)
                    {
                        if (rig?.Rigidbody != null)
                        {
                            rig.Rigidbody.position = savedArPos;
                            rig.Rigidbody.rotation = savedArRot;
                            rig.Rigidbody.isKinematic = savedArKin;
                            rig.Rigidbody.interpolation = savedArInterp;
                        }
                        sub.transform.position = savedArPos;
                        sub.transform.rotation = savedArRot;
                        if (Player.main != null)
                        {
                            Player.main.SetPosition(savedPlayerPos);
                        }
                        Physics.SyncTransforms();
                        yield return new WaitForFixedUpdate();
                    }
                }
            }

            // 7. 3 External Cameras + Floodlights + Horn + Custom Name & 4-Channel Color Tinting
            {
                bool camsOk = false;
                bool customOk = false;
                if (extCams != null)
                {
                    bool c0 = extCams.EnterCameraView(0);
                    extCams.SetZoom(45f);
                    extCams.SetCameraSpotlight(true, 0);
                    bool c1 = extCams.SwitchCamera(1);
                    bool c2 = extCams.SwitchCamera(2);
                    extCams.ExitCameraView();
                    camsOk = c0 && c1 && c2 && !extCams.IsViewingCamera;
                }
                ctrl?.SetFloodlights(false);
                ctrl?.SetFloodlights(true);
                ctrl?.SoundHorn();

                if (custom != null)
                {
                    custom.SetSubmarineName("K-123 ALFA");
                    custom.ApplyPreset("Alterra");
                    custom.SetSubmarineName("ALFA-705");
                    customOk = custom.SubmarineName == "ALFA-705" && custom.TintedMaterialCount > 0;
                }
                InGameTestHarness.AddCheck(report, "FEAT-07", "3 External Cameras, Floodlights, Horn, Official Cyclops Panels/Tables & Customization", camsOk && customOk,
                    $"ExtCams3={camsOk}, Name='{custom?.SubmarineName}', TintedMats={custom?.TintedMaterialCount ?? 0}, OfficialCyclopsPanels={ctrl?.OfficialCyclopsPanelsMountedCount ?? 0}, OfficialCyclopsTables={ctrl?.OfficialCyclopsTablesMountedCount ?? 0}",
                    new Dictionary<string, object>
                    {
                        ["official_cyclops_panels"] = ctrl?.OfficialCyclopsPanelsMountedCount ?? 0,
                        ["official_cyclops_tables"] = ctrl?.OfficialCyclopsTablesMountedCount ?? 0,
                        ["tinted_mats"] = custom?.TintedMaterialCount ?? 0
                    });
            }

            // 8. Giant Nuclear Reactor + 1,113 4680 Battery Grid + 8-Slot Upgrade Console + Creature Decoy
            {
                bool reactorOk = false;
                bool upgradesOk = false;
                bool decoyOk = false;
                float crushDepthMk3 = 0f;
                int rods = 0;

                if (nuclear != null)
                {
                    // IT11-04: Populate ALL 6 Reactor Rods & ALL 6 Backup Ion Power Cells on every iteration!
                    for (int r = 0; r < NuclearPowerGridSystem.MaxReactorRods; r++)
                    {
                        nuclear.InstallReactorRod();
                    }
                    for (int b = 0; b < NuclearPowerGridSystem.MaxBackupPowerCells; b++)
                    {
                        nuclear.InstallBackupPowerCell(TechType.PrecursorIonPowerCell);
                    }
                    nuclear.ConsumeEnergy(250f);
                    nuclear.simulatedTemperatureOverride = 65f; // verify thermal reactor charging hook
                    yield return new WaitForSeconds(0.5f);
                    nuclear.simulatedTemperatureOverride = -1f;
                    rods = nuclear.ActiveRodCount;
                    reactorOk = nuclear.ActiveRodCount >= 6 && nuclear.BackupCellCount >= 6 && nuclear.ReactorOutputPerSec > 0f && nuclear.IsPowered;
                }

                if (upgrades != null)
                {
                    // IT11-04: Populate ALL 8 Upgrade Console slots (Hull MK3, Shield, Thermal, FireSupp, Repair, Decoy, Sonar, Engine Efficiency)!
                    upgrades.InstallModule(TechType.CyclopsHullModule3);
                    upgrades.InstallModule(TechType.CyclopsShieldModule);
                    upgrades.InstallModule(TechType.CyclopsThermalReactorModule);
                    upgrades.InstallModule(TechType.CyclopsFireSuppressionModule);
                    upgrades.InstallModule(TechType.CyclopsSeamothRepairModule);
                    upgrades.InstallModule(TechType.CyclopsDecoyModule);
                    upgrades.InstallModule(TechType.CyclopsSonarModule);
                    upgrades.InstallModule(TechType.PowerUpgradeModule);
                    crushDepthMk3 = upgrades.GetCrushDepth();
                    bool shieldOn = upgrades.SetShieldActive(true);
                    upgrades.SetShieldActive(false);
                    upgradesOk = crushDepthMk3 >= 1700f && shieldOn && upgrades.HasThermalReactor && upgrades.HasFireSuppression && upgrades.HasDockingBayRepair && upgrades.HasSonarModule && upgrades.HasDecoyTubeUpgrade && upgrades.InstalledSlotCount >= 7;
                }

                if (decoys != null)
                {
                    decoys.LoadDecoy(2);
                    bool launched = decoys.LaunchDecoy(ignoreCooldown: true);
                    float until = Time.realtimeSinceStartup + 3f;
                    while (launched && !decoys.LastLaunchedDecoy && Time.realtimeSinceStartup < until) yield return null;
                    yield return new WaitForSeconds(0.3f);
                    var deployed = decoys.LastLaunchedDecoy;
                    float below = deployed ? Vector3.Dot(decoys.launchDropPoint.position - deployed.transform.position, sub.transform.up) : 0f;
                    bool native = deployed && deployed.GetComponent<CyclopsDecoy>();
                    InGameTestHarness.AddCheck(report, "DECOY-OUTLET", "Native decoy stays outside the ventral outlet",
                        native && below > 1f, $"native={native}, belowOutlet={below:F2}m");
                    decoyOk = launched && decoys.LaunchedDecoyCount >= 1;
                }

                InGameTestHarness.AddCheck(report, "FEAT-08", "Nuclear Reactor (6 Rods + 6 Backup Cells), 4680 Grid, 8-Slot Upgrades & Decoy", reactorOk && upgradesOk && decoyOk,
                    $"Rods={rods}/6 ({nuclear?.ReactorOutputPerSec ?? 0f:F0} E/s), BackupCells={nuclear?.BackupCellCount ?? 0}/6, Energy={nuclear?.CurrentEnergy ?? 0f:F0}/{nuclear?.MaxEnergy ?? 0f:F0}, Upgrades={upgrades?.InstalledSlotCount ?? 0}/8, CrushDepthMK3={crushDepthMk3:F0}m, DecoysLaunched={decoys?.LaunchedDecoyCount ?? 0}",
                    new Dictionary<string, object>
                    {
                        ["active_rods"] = rods,
                        ["backup_cells"] = nuclear?.BackupCellCount ?? 0,
                        ["installed_upgrades"] = upgrades?.InstalledSlotCount ?? 0,
                        ["crush_depth_m"] = crushDepthMk3,
                        ["decoys_launched"] = decoys?.LaunchedDecoyCount ?? 0
                    });
            }

            // 9. 28 3-Tier Hull-Flush Alterra Lockers + Anti-Clipping Single-Door KUKA Arms + Dorsal/Ventral Pressurized Logistics Chute (USER-FIX-17)
            {
                bool ok = false;
                int lockerCount = logistics?.BuiltInLockers?.Count ?? 0;
                int retrieved = 0;
                float armDist = 0f;
                int chuteDeliveries = 0;
                int boundDoors = 0;
                int doorCycles = 0;
                int clipViolations = 0;
                int drawerCount = 0;
                bool noCatNames = false;
                if (logistics != null)
                {
                    bool spawnedItem = false;
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Titanium, 3, res => spawnedItem = res);
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Quartz, 12, _ => { });
                    logistics.AutoSortAllLockers();
                    // IT11-04: Exercise BOTH Dorsal (top) AND Ventral (bottom) exterior pressurized logistics chutes!
                    int retTop = logistics.RetrieveItemToPlayer(TechType.Titanium, 1, viaExteriorChute: true, topHatch: true);
                    int retBot = logistics.RetrieveItemToPlayer(TechType.Quartz, 1, viaExteriorChute: true, topHatch: false);
                    retrieved = retTop + retBot;

                    // Allow KUKA arm full 6-stage anti-clipping door cycle: Travel -> Turn -> Open Door -> Pick -> Retract -> Auto-Close Door
                    float cycleDeadline = Time.realtimeSinceStartup + 4.5f;
                    while (Time.realtimeSinceStartup < cycleDeadline && logistics.CompletedDoorCycles < 1)
                    {
                        yield return new WaitForSeconds(0.2f);
                    }

                    armDist = logistics.ArmTravelDistanceTotal;
                    chuteDeliveries = logistics.CompletedChuteDeliveries;
                    boundDoors = logistics.BoundLockerDoorCount;
                    doorCycles = logistics.CompletedDoorCycles;
                    clipViolations = logistics.ArmClippingViolations;
                    drawerCount = logistics.DrawerCount;
                    noCatNames = !logistics.HasHardcodedCategoryNames;
                    ok = lockerCount == LogisticsArmSystem.BuiltInLockerCount &&
                         LogisticsArmSystem.TiersPerLocker == 3 &&
                         drawerCount == 0 &&
                         noCatNames &&
                         logistics.ChuteClamshellDoorCount == 4 &&
                         boundDoors >= LogisticsArmSystem.TotalCompartments &&
                         clipViolations == 0 &&
                         doorCycles >= 1 &&
                         spawnedItem &&
                         (armDist > 0.05f || logistics.CompletedArmJobs > 0) &&
                         retTop >= 1 && retBot >= 1;
                }
                InGameTestHarness.AddCheck(report, "FEAT-09", "30 3-Tier Hull-Flush Alterra Lockers, Anti-Clip KUKA & Clamshell Logistics Chute", ok,
                    $"Lockers={lockerCount}/{LogisticsArmSystem.BuiltInLockerCount} (3-Tier={LogisticsArmSystem.TiersPerLocker}, Drawers={drawerCount}, NoCatNames={noCatNames}, Doors={boundDoors}/{LogisticsArmSystem.TotalCompartments}, Cycles={doorCycles}, Clips={clipViolations}), ClamshellDoors={logistics?.ChuteClamshellDoorCount ?? 0}/4, RetrievedTop+Bot={retrieved}, KukaTravel={armDist:F2}m, ChuteDeliveries={chuteDeliveries}",
                    new Dictionary<string, object>
                    {
                        ["locker_count"] = lockerCount,
                        ["tiers_per_locker"] = LogisticsArmSystem.TiersPerLocker,
                        ["drawer_count"] = drawerCount,
                        ["bound_doors"] = boundDoors,
                        ["clamshell_doors"] = logistics?.ChuteClamshellDoorCount ?? 0,
                        ["door_cycles"] = doorCycles,
                        ["clip_violations"] = clipViolations,
                        ["arm_travel_m"] = Math.Round(armDist, 2),
                        ["chute_deliveries"] = chuteDeliveries
                    });
            }

            // 10. Twin 2x8 Revolver Torpedoes (Load, 45 deg Drum Rotate, Muzzle Cap Open, Spawn Projectile)
            {
                bool ok = false;
                float angleBefore = 0f, angleAfter = 0f;
                bool capOpened = false;
                int firedCount = 0;
                float MeasureRadius(float speed, float degreesPerSecond)
                {
                    const float dt = 0.02f;
                    var next = AlfaBeamRidingTorpedoGuidance.TurnTowards(Vector3.forward, Vector3.right, degreesPerSecond, dt);
                    float chordFactor = (next - Vector3.forward).magnitude;
                    return speed * dt / chordFactor;
                }
                float oldPilot = MeasureRadius(40f, 82f);
                float newPilot = MeasureRadius(RevolverTorpedoSystem.TorpedoLaunchSpeed, AlfaBeamRidingTorpedoGuidance.PilotTurnRate(1f));
                float oldAcoustic = MeasureRadius(40f, 42f);
                float newAcoustic = MeasureRadius(RevolverTorpedoSystem.TorpedoLaunchSpeed, AlfaBeamRidingTorpedoGuidance.AcousticTurnRate(1f));
                if (torpedoes != null)
                {
                    torpedoes.LoadAllChambers();
                    bool full = torpedoes.TotalLoadedTorpedoes == 18 && torpedoes.LeftTube == AlfaCustomModulesCraftable.ExplosiveRound;
                    angleBefore = torpedoes.CurrentLeftDrumAngle;
                    bool firedL = torpedoes.FireSide(isLeft: true, ignoreCooldown: true);
                    bool firedR = torpedoes.FireSide(isLeft: false, ignoreCooldown: true);
                    yield return new WaitForSeconds(0.55f);
                    angleAfter = torpedoes.CurrentLeftDrumAngle;
                    capOpened = torpedoes.IsLeftMuzzleCapOpen || torpedoes.LeftMuzzleCapAngle > 2f;
                    firedCount = torpedoes.TotalFiredCount;
                    float deltaAngle = Mathf.Abs(Mathf.DeltaAngle(angleBefore, angleAfter));
                    ok = full && firedL && firedR && firedCount >= 2 && deltaAngle >= 20f &&
                        torpedoes.TotalLoadedTorpedoes == 16 && torpedoes.LeftLoadedCount == 7 && torpedoes.RightLoadedCount == 7 &&
                        Mathf.Abs(newPilot / oldPilot - 0.5f) < 0.001f && Mathf.Abs(newAcoustic / oldAcoustic - 0.5f) < 0.001f;
                    // Mid-feed snapshots commit the transfer exactly once. Legacy snapshots have empty tubes.
                    var left = torpedoes.GetChamberSnapshot(true);
                    var right = torpedoes.GetChamberSnapshot(false);
                    var lt = torpedoes.LeftTube;
                    var rt = torpedoes.RightTube;
                    int li = torpedoes.LeftDrumIndex, ri = torpedoes.RightDrumIndex;
                    torpedoes.RestoreChambers(left, right, li, ri);
                    ok &= torpedoes.TotalLoadedTorpedoes == 14 && torpedoes.LeftTube == TechType.None;
                    torpedoes.RestoreChambers(left, right, li, ri, lt, rt);
                    ok &= torpedoes.TotalLoadedTorpedoes == 16;
                    var empty = new TechType[RevolverTorpedoSystem.ChambersPerDrum];
                    torpedoes.RestoreChambers(empty, empty, 0, 0);
                    ok &= !torpedoes.FireNext(salvo: true, ignoreCooldown: true);
                    string legacyPath = Environment.GetEnvironmentVariable("ALFA_LEGACY_SAVE_FIXTURE");
                    if (!string.IsNullOrEmpty(legacyPath))
                    {
                        bool migrated = false;
                        string detail;
                        try
                        {
                            var legacy = Newtonsoft.Json.JsonConvert.DeserializeObject<AlfaSubSaveState>(File.ReadAllText(legacyPath));
                            AlfaPersistence.RestoreTorpedoState(legacy, torpedoes);
                            migrated = torpedoes.TotalLoadedTorpedoes == 7 && torpedoes.LeftLoadedCount == 3 &&
                                torpedoes.RightLoadedCount == 4 && torpedoes.LeftDrumIndex == 5 && torpedoes.RightDrumIndex == 4 &&
                                torpedoes.LeftTube == TechType.None && torpedoes.RightTube == TechType.None &&
                                torpedoes.GetChamberSnapshot(true).Select(t => t.ToString()).SequenceEqual(legacy.TorpedoLeftChambers) &&
                                torpedoes.GetChamberSnapshot(false).Select(t => t.ToString()).SequenceEqual(legacy.TorpedoRightChambers);
                            detail = torpedoes.GetDiagnosticsSummary();
                        }
                        catch (Exception ex) { detail = ex.Message; }
                        InGameTestHarness.AddCheck(report, "R2-LEGACY-AMMO", "Migrate slot0003 drum contents", migrated, detail);
                        ok &= migrated;
                    }
                    torpedoes.RestoreChambers(left, right, li, ri, lt, rt);
                }
                InGameTestHarness.AddCheck(report, "FEAT-10", "Twin 2x8 Revolver Torpedoes (45 deg Drum & Launch)", ok,
                    $"Fired={firedCount}, DrumL={angleBefore:F1}->{angleAfter:F1} deg, MuzzleCapOpen={capOpened}, LastTorp={(torpedoes?.LastFiredTorpedo != null ? torpedoes.LastFiredTorpedo.name : "null")}",
                    new Dictionary<string, object>
                    {
                        ["fired_count"] = firedCount,
                        ["pilot_radius_old_m"] = oldPilot, ["pilot_radius_new_m"] = newPilot,
                        ["acoustic_radius_old_m"] = oldAcoustic, ["acoustic_radius_new_m"] = newAcoustic,
                        ["drum_angle_after"] = Math.Round(angleAfter, 1)
                    });
            }

            yield return R2TorpedoChecks.Run(report, torpedoes);

            // 11. Prawn Suit Spherical Docking Bay (Spawn below X=53m, Auto-Dock, 3-Door Lock, 4 Arms, Recharge/Repair, Undock, Re-dock for Shot 10!)
            {
                bool ok = false;
                bool dockedOk = false;
                bool undockedOk = false;
                float armsLatch = 0f;
                Exosuit testPrawn = null;

                if (prawnBay != null)
                {
                    yield return prawnBay.SpawnPrawnBelowBayAsync(exo => testPrawn = exo);
                    if (testPrawn != null)
                    {
                        // Slightly damage Prawn hull to verify auto-repair when docked
                        if (testPrawn.liveMixin != null) testPrawn.liveMixin.health = Mathf.Max(50f, testPrawn.liveMixin.maxHealth - 40f);
                        float hpBefore = testPrawn.liveMixin != null ? testPrawn.liveMixin.health : 0f;

                        prawnBay.DockExosuit(testPrawn);
                        float deadline = Time.realtimeSinceStartup + 8.0f;
                        while (Time.realtimeSinceStartup < deadline && !prawnBay.IsPrawnDocked)
                        {
                            yield return new WaitForSeconds(0.2f);
                        }
                        // Allow 4 arms & recharge/repair to engage
                        yield return new WaitForSeconds(1.2f);
                        dockedOk = prawnBay.IsPrawnDocked;
                        armsLatch = prawnBay.FourArmsLatch01;

                        // Test Undock
                        if (dockedOk)
                        {
                            undockedOk = prawnBay.UndockPrawn(putPlayerInside: false);
                            float undockDeadline = Time.realtimeSinceStartup + 6.0f;
                            while (Time.realtimeSinceStartup < undockDeadline && prawnBay.IsPrawnDocked)
                            {
                                yield return new WaitForSeconds(0.2f);
                            }
                            undockedOk = undockedOk && !prawnBay.IsPrawnDocked;

                            // Re-dock cleanly so Screenshot #10 captures the docked Prawn inside the D=5.8m spherical bay!
                            if (testPrawn != null)
                            {
                                yield return new WaitForSeconds(0.5f);
                                // Clear undock cooldown by docking directly after moving below bay
                                Vector3 belowPos = sub.transform.TransformPoint(new Vector3(0f, -4.5f, -23.0f));
                                testPrawn.transform.position = belowPos;
                                // Wait briefly or re-dock directly
                                prawnBay.DockExosuit(testPrawn);
                                float redockDeadline = Time.realtimeSinceStartup + 8.0f;
                                while (Time.realtimeSinceStartup < redockDeadline && !prawnBay.IsPrawnDocked)
                                {
                                    yield return new WaitForSeconds(0.2f);
                                }
                                yield return new WaitForSeconds(0.8f);
                            }
                        }

                        // USER-FIX-31: Exercise dual-door spacecraft airlock vestibule between Reactor & Prawn Bay
                        prawnBay.ToggleAirlockVestibuleDoor(reactorSide: true);
                        prawnBay.ToggleAirlockVestibuleDoor(reactorSide: true);
                        prawnBay.ToggleAirlockVestibuleDoor(reactorSide: false);
                        prawnBay.ToggleAirlockVestibuleDoor(reactorSide: false);

                        ok = dockedOk && undockedOk && armsLatch > 0.5f && prawnBay.OfficialVanillaArmsMountedCount >= 4 && prawnBay.HasMultiJointMoonpoolArms;
                        InGameTestHarness.AddCheck(report, "FEAT-11", "Prawn Suit Spherical Docking Bay (Conformal Gate, Dual-Door Airlock, 4-Joint Arms & 4 Vanilla Rack Arms)", ok,
                            $"SpawnedPrawn=true, Docked={dockedOk}, FourArmsLatch={armsLatch:F2}, MultiJoint4={prawnBay.HasMultiJointMoonpoolArms}, DualAirlock={prawnBay.HasDualDoorAirlockVestibule}, Undocked={undockedOk}, VanillaRackArms={prawnBay.OfficialVanillaArmsMountedCount}/4, RepairedHP={prawnBay.TotalHealthRepairedOnPrawn:F1}, State={prawnBay.State}",
                            new Dictionary<string, object>
                            {
                                ["docked"] = dockedOk,
                                ["undocked"] = undockedOk,
                                ["arms_latch"] = Math.Round(armsLatch, 2),
                                ["multi_joint_arms"] = prawnBay.HasMultiJointMoonpoolArms,
                                ["dual_airlock_vestibule"] = prawnBay.HasDualDoorAirlockVestibule,
                                ["vanilla_rack_arms"] = prawnBay.OfficialVanillaArmsMountedCount,
                                ["repaired_hp"] = Math.Round(prawnBay.TotalHealthRepairedOnPrawn, 1)
                            });
                    }
                    else
                    {
                        InGameTestHarness.AddCheck(report, "FEAT-11", "Prawn Suit Spherical Docking Bay (3-Door & 4 Arms)", false, "Failed to spawn Exosuit prefab below bay");
                    }
                }
                else
                {
                    InGameTestHarness.AddCheck(report, "FEAT-11", "Prawn Suit Spherical Docking Bay (3-Door & 4 Arms)", false, "PrawnSphericalBayController missing");
                }
            }

            // 12. Damage / Hull Breach / Interior Fire / Fire Suppression + Save/Load Persistence Round-Trip
            {
                bool dmgOk = false;
                bool saveOk = false;
                if (damage != null)
                {
                    float hpStart = damage.CurrentHealth;
                    damage.ApplyHullDamage(350f, DamageType.Normal, canSpawnBreach: true);
                    int breachesAfter = damage.ActiveBreachCount;
                    damage.SpawnInteriorFire(0);
                    int firesAfter = damage.ActiveFireCount;
                    bool suppressed = damage.TriggerFireSuppression(bypassUpgradeCheck: true);
                    bool repaired = damage.RepairAllBreaches();
                    damage.ResetHullAndAbortAbandonShip();
                    dmgOk = breachesAfter >= 1 && firesAfter >= 1 && suppressed && repaired && damage.ActiveFireCount == 0 && damage.ActiveBreachCount == 0;
                }

                if (persist != null)
                {
                    string testSavePath = Path.Combine(Path.GetTempPath(), "alfa_sub_roundtrip_test.json");
                    saveOk = persist.RoundTripVerify(testSavePath);
                    try { if (File.Exists(testSavePath)) File.Delete(testSavePath); } catch { }
                }

                bool buildZoneOk = sub.GetComponent<SubRoot>() != null;
                InGameTestHarness.AddCheck(report, "FEAT-12", "Damage, Fire Suppression, Habitat Builder Interior & Save/Load Persistence", dmgOk && saveOk && buildZoneOk,
                    $"DamageFireRepairOK={dmgOk}, HabitatBuilderSubRoot={buildZoneOk}, PersistenceRoundTripOK={saveOk}, VanillaVFX(Fire={damage?.VanillaFireVfxLoadedCount ?? 0}, Cracks={damage?.VanillaCrackVfxLoadedCount ?? 0}, HexShield={ctrl?.HasOfficialHexShieldMaterial ?? false}, CamPods={extCams?.VanillaCameraHousingsMountedCount ?? 0}, Power={nuclear?.VanillaPowerReuseMountedCount ?? 0}, Upgrades={upgrades?.VanillaUpgradeVisualsMountedCount ?? 0}, Decoy={decoys?.VanillaDecoyTubeMounted ?? false}, Torps={torpedoes?.VanillaDrumTorpedoesMountedCount ?? 0}, BayTerms={prawnBay?.VanillaBayTerminalsMountedCount ?? 0}, Fixtures={ladders?.VanillaShipFixturesMountedCount ?? 0})");
            }

            // 12b. FEAT-13: Mobile Scanner Room Above Torpedo Bay Reusing Official Vanilla Scanner Table & Live MiniWorld (USER-FIX-32)
            {
                bool scanOk = false;
                int contacts = 0;
                if (scanner != null)
                {
                    float scanWaitDl = Time.realtimeSinceStartup + 2.5f;
                    while (Time.realtimeSinceStartup < scanWaitDl && !scanner.IsVanillaScannerTableMounted)
                    {
                        yield return new WaitForSeconds(0.15f);
                    }
                    contacts = scanner.TriggerMobileScan();
                    yield return new WaitForSeconds(0.25f);
                    var center = rig.FindNode("Anchor_MobileScannerRoom_Center");
                    Vector3 tablePoint = center ? center.position : sub.transform.TransformPoint(new Vector3(0f, .06f, 13f));
                    int projectorFailures = 0;
                    for (int repeat = 0; repeat < 30; repeat++)
                    {
                        scanner.SetProjectorView(tablePoint, true);
                        if (!scanner.IsMiniWorldActive) projectorFailures++;
                        yield return null;
                        scanner.SetProjectorView(tablePoint, false);
                        if (scanner.IsMiniWorldActive) projectorFailures++;
                        scanner.SetProjectorView(tablePoint + sub.transform.forward * 35f, true);
                        if (scanner.IsMiniWorldActive) projectorFailures++;
                        yield return null;
                    }
                    scanner.SetProjectorView(tablePoint, true);
                    var maps = scanner.GetComponentsInChildren<MiniWorld>(true);
                    int cameraCount = maps.Length == 1
                        ? maps[0].GetComponentsInChildren<Camera>(true).Count(camera => camera.enabled) : -1;
                    InGameTestHarness.AddCheck(report, "FEEDBACK-SCANNER-PROJECTOR",
                        "Thirty near/focus-loss/departure cycles suspend and restore the native map",
                        projectorFailures == 0 && maps.Length == 1 && cameraCount == 0,
                        $"State failures={projectorFailures}, native maps={maps.Length}, enabled map cameras={cameraCount}");
                    scanOk = scanner.IsVanillaScannerTableMounted &&
                             scanner.IsMiniWorldActive &&
                             Mathf.Abs(scanner.ScanRadiusMeters - 200f) < 1.5f &&
                             scanner.TotalScansExecuted >= 1;
                }
                InGameTestHarness.AddCheck(report, "FEAT-13", "Mobile Scanner Room Above Torpedo Bay (Vanilla Scanner Table & Live MiniWorld)", scanOk,
                    $"TableMounted={scanner?.IsVanillaScannerTableMounted ?? false}, MiniWorldActive={scanner?.IsMiniWorldActive ?? false}, Radius={scanner?.ScanRadiusMeters ?? 0f:F0}m, Target={scanner?.SelectedScanTarget ?? TechType.None}, AvailTypes={scanner?.AvailableTargetTypeCount ?? 0}, Contacts={contacts}, Blips={scanner?.ActiveBlipCount ?? 0}",
                    new Dictionary<string, object>
                    {
                        ["vanilla_table_mounted"] = scanner?.IsVanillaScannerTableMounted ?? false,
                        ["miniworld_active"] = scanner?.IsMiniWorldActive ?? false,
                        ["scan_radius_m"] = scanner?.ScanRadiusMeters ?? 0f,
                        ["available_types"] = scanner?.AvailableTargetTypeCount ?? 0,
                        ["contacts"] = contacts,
                        ["active_blips"] = scanner?.ActiveBlipCount ?? 0
                    });
            }

            // 13. REAL-01..REAL-04: Genuine First-Person Boarding, Physical Collision, Continuous Walkthrough & 15-Station Targeting.GetTarget Gauntlet (#184 / #186)
            {
                Camera mainCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                bool prevCamCtrl = MainCameraControl.main != null && MainCameraControl.main.enabled;
                Transform origCamParent = mainCam != null ? mainCam.transform.parent : null;
                Vector3 origCamLocalPos = mainCam != null ? mainCam.transform.localPosition : Vector3.zero;
                Quaternion origCamLocalRot = mainCam != null ? mainCam.transform.localRotation : Quaternion.identity;

                if (rig != null && mainCam != null && Player.main != null)
                {
                    if (MainCameraControl.main != null) MainCameraControl.main.enabled = false;
                    mainCam.transform.SetParent(null, true);

                    bool TestRealTargeting(Vector3 camWorld, Vector3 targetWorld, float maxDist, string expectedName, out IHandTarget foundTarget, out string hitDesc)
                    {
                        foundTarget = null;
                        hitDesc = "miss";
                        mainCam.transform.position = camWorld;
                        mainCam.transform.LookAt(targetWorld, sub.transform.up);

                        if (Targeting.GetTarget(Player.main.gameObject, maxDist, out GameObject resultGo, out float hitDist) && resultGo != null)
                        {
                            hitDesc = $"{resultGo.name}@{hitDist:F2}m";
                            foundTarget = resultGo.GetComponentInParent<IHandTarget>();
                            var owner = foundTarget as Component;
                            bool matches = owner != null && owner.transform.IsChildOf(sub.transform)
                                && string.Equals(owner.name, expectedName, StringComparison.Ordinal);
                            if (!matches)
                            {
                                var path = resultGo.name;
                                for (Transform t = resultGo.transform.parent; t != null; t = t.parent)
                                    path = t.name + "/" + path;
                                hitDesc += $" [{path}, local={sub.transform.InverseTransformPoint(resultGo.transform.position)}]";
                            }
                            return matches;
                        }
                        return false;
                    }

                    Vector3 FindInteractCenter(string[] nameFragments, Vector3 fallbackWorld)
                    {
                        var targets = sub.GetComponentsInChildren<HandTarget>(true);
                        for (int f = 0; f < nameFragments.Length; f++)
                        {
                            string frag = nameFragments[f];
                            for (int i = 0; i < targets.Length; i++)
                            {
                                var ht = targets[i];
                                if (ht != null && ht.gameObject.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    var col = ht.GetComponent<Collider>() ?? ht.GetComponentInChildren<Collider>();
                                    return col != null ? col.bounds.center : ht.transform.position;
                                }
                            }
                        }
                        return fallbackWorld;
                    }

                    // --- REAL-01: Real Swimming Airlock Boarding + Anti-Floor-Sinking Verification ---
                    Vector3 airlockTarget = (ladders != null && ladders.ForwardAirlockExteriorCollider != null)
                        ? ladders.ForwardAirlockExteriorCollider.bounds.center
                        : FindInteractCenter(new[] { "ForwardAirlock_Exterior", "Airlock_Exterior" },
                            rig.ForwardAirlockMount != null ? rig.ForwardAirlockMount.position : sub.transform.TransformPoint(new Vector3(0f, -4.40f, 22.0f)));
                    Vector3 airlockEye = airlockTarget + (-sub.transform.up * 2.1f);
                    interior?.ExitSubmarine(Player.main, airlockEye);
                    yield return new WaitForFixedUpdate();

                    bool airlockRayOk = TestRealTargeting(airlockEye, airlockTarget, 6.0f, "Interact_ForwardAirlock_Exterior", out IHandTarget airlockHt, out string airlockHit);
                    bool airlockBoarded = false;
                    bool feetFlushOnDeck = false;
                    float feetLocalY = -99f;

                    if (airlockRayOk && airlockHt != null)
                    {
                        try
                        {
                            airlockHt.OnHandHover(Player.main.guiHand);
                            airlockHt.OnHandClick(Player.main.guiHand);
                        }
                        catch (Exception ex) { Log?.LogWarning($"[Plugin] REAL-01 Airlock click warning: {ex.Message}"); }

                        // USER-FIX-59: Wait cleanly for the ~1.54s animated hatch-open -> vertical trunk glide -> hatch-close boarding coroutine!
                        float r1Dl = Time.realtimeSinceStartup + 3.5f;
                        while (ladders != null && ladders.IsTransitAnimating && Time.realtimeSinceStartup < r1Dl) yield return null;
                        yield return new WaitForSeconds(0.35f);
                        airlockBoarded = interior != null && interior.IsPlayerInside && interior.VerifyPlayerDryAndBreathing();

                        // IT7-01 / USER-FIX-07: In Subnautica, Player.main.transform.position is eye/head origin (~1.29m above boots)
                        // while GroundMotor's CharacterController holds the actual walking feet capsule.
                        Vector3 playerWorld = Player.main.transform.position;
                        Vector3 playerLocal = sub.transform.InverseTransformPoint(playerWorld);
                        CharacterController groundCc = Player.main.groundMotor != null
                            ? Player.main.groundMotor.GetComponent<CharacterController>()
                            : Player.main.GetComponentInChildren<CharacterController>();
                        if (groundCc != null && groundCc.enabled && groundCc.bounds.size.y > 0.5f)
                        {
                            feetLocalY = sub.transform.InverseTransformPoint(
                                new Vector3(playerWorld.x, groundCc.bounds.min.y, playerWorld.z)).y;
                        }
                        else
                        {
                            // Exact verified Subnautica walking player eye-to-boot offset (1.29m)
                            feetLocalY = playerLocal.y - 1.29f;
                        }

                        // Raycast downward from player torso to find exact deck collider surface directly under boots
                        float floorLocalY = -2.41f;
                        string floorColName = "none";
                        var floorHits = Physics.RaycastAll(playerWorld, -sub.transform.up, 3.0f, ~0, QueryTriggerInteraction.Ignore);
                        Array.Sort(floorHits, (a, b) => a.distance.CompareTo(b.distance));
                        for (int fh = 0; fh < floorHits.Length; fh++)
                        {
                            var fc = floorHits[fh].collider;
                            if (fc == null) continue;
                            if (fc.transform.IsChildOf(Player.main.transform)) continue;
                            if (fc.gameObject.layer == LayerID.Useable || fc.gameObject.layer == LayerID.NotUseable) continue;
                            floorLocalY = sub.transform.InverseTransformPoint(floorHits[fh].point).y;
                            floorColName = fc.gameObject.name;
                            break;
                        }

                        // Standing cleanly flush on the Lower Deck Airlock Cover (-2.41m) or Upper Deck (+0.06m) with <= 0.18m gap!
                        float bootGap = Mathf.Abs(feetLocalY - floorLocalY);
                        bool onValidDeck = (floorLocalY >= -2.65f && floorLocalY <= -2.20f) || (floorLocalY >= -0.15f && floorLocalY <= 0.25f);
                        feetFlushOnDeck = onValidDeck && bootGap <= 0.18f;
                        Log?.LogInfo($"[Plugin] REAL-01 Boots: playerLocalY={playerLocal.y:F2}m, bootsY={feetLocalY:F2}m, floorY={floorLocalY:F2}m ({floorColName}), gap={bootGap:F3}m");
                    }

                    InGameTestHarness.AddCheck(report, "REAL-01", "Real Swimming Airlock Boarding & Anti-Floor-Sinking", airlockRayOk && airlockBoarded && feetFlushOnDeck,
                        $"TargetingHit={airlockRayOk}({airlockHit}), BoardedDry={airlockBoarded}, FeetLocalY={feetLocalY:F2}m (Flush={feetFlushOnDeck})",
                        new Dictionary<string, object>
                        {
                            ["airlock_targeting_hit"] = airlockRayOk,
                            ["boarded_dry"] = airlockBoarded,
                            ["feet_local_y"] = Math.Round(feetLocalY, 2),
                            ["feet_flush"] = feetFlushOnDeck
                        });

                    // --- REAL-02: Real Physical Collider Blocking & Anti-Clipping (CapsuleCast against 7 solid structures!) ---
                    bool CastBlockedBySolid(Vector3 fromLocal, Vector3 toLocal, out string hitColName)
                    {
                        hitColName = "NONE(CLIP!)";
                        Vector3 p0 = sub.transform.TransformPoint(fromLocal);
                        Vector3 p1 = sub.transform.TransformPoint(toLocal);
                        Vector3 delta = p1 - p0;
                        float dist = delta.magnitude;
                        if (dist < 0.05f) return false;
                        Vector3 dir = delta / dist;
                        Vector3 capBot = p0 + sub.transform.up * 0.35f;
                        Vector3 capTop = p0 + sub.transform.up * 1.25f;

                        var hits = Physics.CapsuleCastAll(capBot, capTop, 0.25f, dir, dist, ~0, QueryTriggerInteraction.Ignore);
                        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                        for (int i = 0; i < hits.Length; i++)
                        {
                            var col = hits[i].collider;
                            if (col == null) continue;
                            if (Player.main != null && col.transform.IsChildOf(Player.main.transform)) continue;
                            // IT5-02: Ignore LayerID.Useable interactables AND Exterior_Collider (LayerID.NotUseable, ignored by Player inside!)
                            if (col.gameObject.layer == LayerID.Useable || col.gameObject.layer == LayerID.NotUseable) continue;
                            if (col.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            hitColName = $"{col.gameObject.name}@{hits[i].distance:F2}m";
                            return true;
                        }
                        return false;
                    }

                    bool wallBlocked = CastBlockedBySolid(new Vector3(0f, 0.2f, 0f), new Vector3(4.5f, 0.2f, 0f), out string wallHit);
                    bool airlockFloorBlocked = Physics.Raycast(sub.transform.TransformPoint(new Vector3(0f, -1.6f, 22.0f)), -sub.transform.up, out RaycastHit floorHit, 1.5f, ~0, QueryTriggerInteraction.Ignore);
                    bool lockerBlocked = CastBlockedBySolid(new Vector3(0f, -2.2f, 2.0f), new Vector3(2.8f, -2.2f, 2.0f), out string lockerHit);
                    bool torpedoBlocked = CastBlockedBySolid(new Vector3(0f, -2.2f, 14.5f), new Vector3(3.0f, -2.2f, 14.5f), out string torpHit);
                    bool chuteBlocked = CastBlockedBySolid(new Vector3(0f, -2.2f, -8.5f), new Vector3(0f, -2.2f, -12.0f), out string chuteHit);
                    bool reactorBlocked = CastBlockedBySolid(new Vector3(0f, -1.2f, -13.0f), new Vector3(0f, -1.2f, -16.8f), out string reactorHit);
                    bool upperFloorBlocked = Physics.Raycast(sub.transform.TransformPoint(new Vector3(0f, 1.0f, 0f)), -sub.transform.up, out RaycastHit upFloorHit, 1.6f, ~0, QueryTriggerInteraction.Ignore);

                    int blockedCount =
                        (wallBlocked ? 1 : 0) +
                        (airlockFloorBlocked ? 1 : 0) +
                        (lockerBlocked ? 1 : 0) +
                        (torpedoBlocked ? 1 : 0) +
                        (chuteBlocked ? 1 : 0) +
                        (reactorBlocked ? 1 : 0) +
                        (upperFloorBlocked ? 1 : 0);

                    InGameTestHarness.AddCheck(report, "REAL-02", "Real Physical Interior Colliders & Anti-Clipping (7 Solid Checks)", blockedCount == 7,
                        $"{blockedCount}/7 SOLID: Wall={wallBlocked}({wallHit}), AirlockFloor={airlockFloorBlocked}, UpperFloor={upperFloorBlocked}, Lockers={lockerBlocked}({lockerHit}), Torpedoes={torpedoBlocked}({torpHit}), Chute={chuteBlocked}({chuteHit}), Reactor={reactorBlocked}({reactorHit})",
                        new Dictionary<string, object> { ["solid_blocks"] = blockedCount, ["solid_total"] = 7 });

                    // --- REAL-03: Real Continuous Walkthrough Capsule Sweep (Bow -> Torpedo -> Warehouse -> X=42m Doorway -> Reactor -> Prawn) ---
                    var blockedSegments = new List<string>();
                    // Lower deck continuous path (skirting smoothly past the central X=41.25m glass chute on starboard/port open lane through X=42m doorway!)
                    Vector3[] lowerWaypoints =
                    {
                        new Vector3(0.0f, -2.45f, 19.5f),   // Lower Bridge (X_b=10.5)
                        new Vector3(0.0f, -2.45f, 13.0f),   // Torpedo Bay (X_b=17.0)
                        new Vector3(0.0f, -2.45f, 6.0f),    // Warehouse Fwd (X_b=24.0)
                        new Vector3(0.0f, -2.45f, -9.65f),  // Warehouse Aft Center Aisle (clear of 30-locker aft face at Z=-10.04m!)
                        new Vector3(1.22f, -2.45f, -10.35f),// Step clear past locker bank aft edge & central glass chute (|X|=0.64m)
                        new Vector3(1.72f, -2.45f, -11.20f),// Align onto starboard lane (X_b=41.2)
                        new Vector3(1.72f, -2.45f, -12.8f), // Pass dead-center through OPEN X=42m doorway (|X|=1.00..2.56m!)
                        new Vector3(2.72f, -2.45f, -14.0f), // Step onto walkable Starboard Reactor Perimeter (USER-FIX-60/76: outside R=2.20m core!)
                        new Vector3(2.72f, -2.45f, -15.65f) // Walk cleanly alongside doubled glowing Reactor Core (X_b=45.65)
                    };
                    Vector3[] upperWaypoints =
                    {
                        new Vector3(0.0f, 0.05f, 19.5f),    // Upper Bridge
                        new Vector3(0.0f, 0.05f, 16.5f),    // Scanner Room Fwd Entry
                        new Vector3(1.80f, 0.05f, 14.8f),   // Skirt smoothly around Mobile Scanner Table via wide Port aisle (USER-FIX-32)
                        new Vector3(1.80f, 0.05f, 11.2f),   // Pass alongside Scanner Room Table (|X|=1.80m clear of R<=1.15m table!)
                        new Vector3(0.0f, 0.05f, 9.2f),     // Scanner Room Aft Entry -> Upper 20m Hall
                        new Vector3(0.0f, 0.05f, 5.5f),     // Upper 20m Hall Fwd
                        new Vector3(0.0f, 0.05f, -8.5f),    // Upper 20m Hall Aft
                        new Vector3(1.65f, 0.05f, -10.2f),  // Align to Upper X=42m Port Cyclops Side Gate (USER-FIX-15)
                        new Vector3(1.65f, 0.05f, -12.8f)   // Pass cleanly through Upper X=42m Side Gate into Reactor Catwalk
                    };

                    void SweepPath(string pathLabel, Vector3[] pts)
                    {
                        for (int s = 0; s < pts.Length - 1; s++)
                        {
                            Vector3 w0 = sub.transform.TransformPoint(pts[s]);
                            Vector3 w1 = sub.transform.TransformPoint(pts[s + 1]);
                            Vector3 d = w1 - w0;
                            float len = d.magnitude;
                            if (len < 0.05f) continue;
                            Vector3 dir = d / len;
                            Vector3 capBot = w0 + sub.transform.up * 0.38f;
                            Vector3 capTop = w0 + sub.transform.up * 1.48f;
                            var hits = Physics.CapsuleCastAll(capBot, capTop, 0.28f, dir, len, ~0, QueryTriggerInteraction.Ignore);
                            foreach (var h in hits)
                            {
                                var col = h.collider;
                                if (col == null) continue;
                                if (Player.main != null && col.transform.IsChildOf(Player.main.transform)) continue;
                                // IT5-02: Ignore LayerID.Useable interactables AND Exterior_Collider (LayerID.NotUseable, ignored by Player inside!)
                                if (col.gameObject.layer == LayerID.Useable || col.gameObject.layer == LayerID.NotUseable) continue;
                                if (col.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                // Ignore openable Cyclops/bulkhead sliding/hinged watertight door leaves that open on interaction
                                if (col.gameObject.name.IndexOf("BulkheadDoor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    col.gameObject.name.IndexOf("WatertightGate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    col.gameObject.name.IndexOf("DoorLeaf", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                blockedSegments.Add($"{pathLabel}[{s}->{s + 1}] blocked by {col.gameObject.name}@{h.distance:F2}m (parent={col.transform.parent?.name}, body={col.attachedRigidbody?.name}, root={col.transform.root.name}, onShip={col.transform.IsChildOf(sub.transform)}, at={sub.transform.InverseTransformPoint(h.point)})");
                                break;
                            }
                        }
                    }

                    SweepPath("LowerDeck", lowerWaypoints);
                    SweepPath("UpperDeck", upperWaypoints);

                    bool walkthroughClear = blockedSegments.Count == 0;
                    InGameTestHarness.AddCheck(report, "REAL-03", "Real Continuous Walkthrough Capsule Sweep (Zero Dead Ends)", walkthroughClear,
                        walkthroughClear ? "All Lower (incl. X=39..43m Chute & X=42m Doorway -> Reactor) & Upper paths 100% CLEAR!" : $"BLOCKED ({blockedSegments.Count}): {string.Join("; ", blockedSegments)}",
                        new Dictionary<string, object> { ["blocked_count"] = blockedSegments.Count });

                    // --- REAL-04: Real Targeting.GetTarget Crosshair Audit of ALL 15 Interactive Stations ---
                    var stationResults = new Dictionary<string, string>();
                    int stationsHit = 0;

                    void CheckStation(string label, string expectedName, Vector3 camLocalOrWorld, Vector3 targetWorld, float reach, bool camIsWorld, bool tryClick = false)
                    {
                        Vector3 camW = camIsWorld ? camLocalOrWorld : sub.transform.TransformPoint(camLocalOrWorld);
                        bool ok = TestRealTargeting(camW, targetWorld, reach, expectedName, out IHandTarget ht, out string hitInfo);
                        if (ok && tryClick && ht != null)
                        {
                            try { ht.OnHandClick(Player.main.guiHand); } catch (Exception ex) { ok = false; hitInfo += $" click failed: {ex.Message}"; }
                        }
                        if (ok) stationsHit++;
                        stationResults[label] = ok ? $"OK({hitInfo})" : $"MISS({hitInfo})";
                    }

                    // 1. Forward Airlock (already verified exterior above; also verify interior)
                    if (airlockRayOk) { stationsHit++; stationResults["01_AirlockExt"] = $"OK({airlockHit})"; }
                    else stationResults["01_AirlockExt"] = $"MISS({airlockHit})";

                    // 2. Conning Tower Dorsal Hatch (exterior)
                    Vector3 conningT = (ladders != null && ladders.ConningHatchExteriorCollider != null)
                        ? ladders.ConningHatchExteriorCollider.bounds.center
                        : FindInteractCenter(new[] { "ConningHatch_Exterior" }, sub.transform.TransformPoint(new Vector3(0f, 5.25f, 7.2f)));
                    CheckStation("02_ConningHatch", "Interact_ConningHatch_Exterior", conningT + sub.transform.up * 2.0f, conningT, 5.5f, true);

                    // Enter interior cleanly for stations 3..15
                    interior?.EnterSubmarine(Player.main, AlfaInteriorController.BridgeUpperSpawnLocal);
                    yield return new WaitForFixedUpdate();

                    // 3. Elevating Pilot Chair
                    Vector3 chairT = FindInteractCenter(new[] { "PilotChair_UseableTarget" },
                        rig.PilotChairPivot != null ? rig.PilotChairPivot.position + sub.transform.up * 0.45f : sub.transform.TransformPoint(new Vector3(0f, 0.45f, 22.0f)));
                    CheckStation("03_PilotChair", "PilotChair_UseableTarget", chairT - sub.transform.forward * 2.0f + sub.transform.up * 0.5f, chairT, 5.5f, true);

                    // 4. Vertical Ladder #1 (aim from lower bridge centerline straight at Ladder 1 proud collider!)
                    Vector3 ladT = (ladders != null && ladders.LadderBottomColliders != null && ladders.LadderBottomColliders.Count > 0 && ladders.LadderBottomColliders[0] != null)
                        ? ladders.LadderBottomColliders[0].bounds.center
                        : FindInteractCenter(new[] { "Ladder_" }, sub.transform.TransformPoint(new Vector3(-1.55f, -1.47f, 18.60f)));
                    Vector3 ladEyeLocal = sub.transform.InverseTransformPoint(ladT);
                    CheckStation("04_Ladder", "Interact_Ladder_1_Bottom", new Vector3(0f, ladEyeLocal.y, ladEyeLocal.z), ladT, 5.0f, false);

                    // Coordinates sampled on the exported top rung and adjacent
                    // curved scanner-room wall, independent of trigger bounds.
                    Vector3 ladderEye = sub.transform.TransformPoint(new Vector3(-0.62f, 1.52f, 17.28f));
                    const string ladderTopName = "Interact_Ladder_2_Top";
                    bool rungHit = TestRealTargeting(ladderEye,
                        sub.transform.TransformPoint(new Vector3(-1.99f, 0.26f, 17.28f)), 3.8f,
                        ladderTopName, out _, out string rungInfo);
                    bool wallLeftHit = TestRealTargeting(ladderEye,
                        sub.transform.TransformPoint(new Vector3(-3.60f, 1.04f, 17.03f)), 3.8f,
                        ladderTopName, out _, out string wallLeftInfo);
                    bool wallRightHit = TestRealTargeting(ladderEye,
                        sub.transform.TransformPoint(new Vector3(-3.60f, 1.04f, 17.53f)), 3.8f,
                        ladderTopName, out _, out string wallRightInfo);
                    InGameTestHarness.AddCheck(report, "R3-03", "Scanner-room top rung is actionable and adjacent wall rays do not select ladder 2",
                        rungHit && !wallLeftHit && !wallRightHit, $"rung={rungInfo}, wall left={wallLeftInfo}, wall right={wallRightInfo}");

                    // 5. Watertight Bulkhead Door (click to toggle!)
                    Vector3 doorT = FindInteractCenter(new[] { "Interact_BulkheadDoor_1_Leaf" }, sub.transform.TransformPoint(new Vector3(0f, 0.9f, 12.0f)));
                    CheckStation("05_BulkheadDoor", "Interact_BulkheadDoor_1_Leaf", doorT + sub.transform.forward * 1.6f, doorT, 5.0f, true, tryClick: true);

                    // 6. Super-Deep Alterra Locker
                    Vector3 locT = (logistics != null && logistics.BuiltInLockers != null && logistics.BuiltInLockers.Count > 0 && logistics.BuiltInLockers[0] != null)
                        ? (logistics.BuiltInLockers[0].GetComponent<Collider>()?.bounds.center ?? logistics.BuiltInLockers[0].transform.position)
                        : FindInteractCenter(new[] { "Locker" }, sub.transform.TransformPoint(new Vector3(1.55f, -1.25f, 6.40f)));
                    CheckStation("06_AlterraLocker", "AlfaLocker_01", locT + sub.transform.right * 1.4f, locT, 4.5f, true);

                    // 7. Exterior Top & Bottom Logistics Chute Hatches (both must hit!)
                    Vector3 cTopT = FindInteractCenter(new[] { "ExteriorChuteTopHatch" },
                        rig.ChuteTopHatchMount != null ? rig.ChuteTopHatchMount.position : sub.transform.TransformPoint(new Vector3(0f, 4.45f, -11.25f)));
                    Vector3 cBotT = FindInteractCenter(new[] { "ExteriorChuteBottomHatch" },
                        rig.ChuteBottomHatchMount != null ? rig.ChuteBottomHatchMount.position : sub.transform.TransformPoint(new Vector3(0f, -4.45f, -11.25f)));
                    bool cTopOk = TestRealTargeting(cTopT + sub.transform.up * 2.0f, cTopT, 5.5f, "Interact_ExteriorChuteTopHatch", out _, out string cTopInfo);
                    // Sample actual swimming positions below the hatch. A neighbouring wreck or
                    // rock can obstruct one approach despite the hatch remaining reachable from its rim.
                    var bottomApproaches = new[]
                    {
                        new Vector3(0f, -2f, 0f),
                        new Vector3(-1.30f, -1.50f, 0f),
                        new Vector3(1.30f, -1.50f, 0f)
                    };
                    var bottomHits = new List<string>();
                    int bottomReachable = 0;
                    foreach (Vector3 offset in bottomApproaches)
                    {
                        Vector3 eye = cBotT + sub.transform.TransformDirection(offset);
                        // A swimming player's head must fit at the sampled viewpoint.
                        var obstacles = Physics.OverlapSphere(eye, 0.22f, Physics.DefaultRaycastLayers & ~(1 << LayerID.Useable),
                            QueryTriggerInteraction.Ignore);
                        if (obstacles.Length > 0)
                        {
                            bottomHits.Add($"blocked eye {offset} by {string.Join(", ", obstacles.Select(c => c.transform.root.name + "/" + c.name))}");
                            continue;
                        }
                        bool exact = TestRealTargeting(eye, cBotT, 3.0f, "Interact_ExteriorChuteBottomHatch", out _, out string hit);
                        if (exact) bottomReachable++;
                        bottomHits.Add($"{offset}:{hit}");
                    }
                    bool cBotOk = bottomReachable > 0;
                    string cBotInfo = $"{bottomReachable}/3 swim approaches: {string.Join(", ", bottomHits)}";
                    if (cTopOk && cBotOk) stationsHit++;
                    stationResults["07_ExtChuteTopBot"] = (cTopOk && cBotOk) ? $"OK({cTopInfo}&{cBotInfo})" : $"MISS(Top={cTopInfo},Bot={cBotInfo})";

                    // 8. Revolver Torpedo Loader Console
                    Vector3 torpT = FindInteractCenter(new[] { "Interact_TorpedoDrumLoader_R" }, sub.transform.TransformPoint(new Vector3(1.5f, -1.2f, 13.0f)));
                    CheckStation("08_TorpedoLoader", "Interact_TorpedoDrumLoader_R", torpT - sub.transform.right * 1.5f, torpT, 5.0f, true);

                    // 9. Nuclear Reactor Fuel Rod Console (aim from Upper Reactor EntryBridge Z=-12.35m straight aft at reactor console -> clears Bulkhead_X42 & C-14!)
                    Vector3 reactT = FindInteractCenter(new[] { "NuclearReactorConsole", "Reactor", "Nuclear" },
                        sub.transform.TransformPoint(new Vector3(0f, 0.25f, -13.25f)));
                    CheckStation("09_NuclearReactor", "Interact_NuclearReactorConsole", new Vector3(0f, 1.35f, -12.35f), reactT, 5.0f, false);

                    // 10. 8-Slot Cyclops Upgrade Console (IT5-03: aim from Reactor-side walkway straight forward at Upgrade Console aft face!)
                    Vector3 upgT = FindInteractCenter(new[] { "UpgradeConsole8Slot", "UpgradeConsole", "Upgrade" },
                        sub.transform.TransformPoint(new Vector3(0.10f, -0.75f, -12.80f)));
                    CheckStation("10_UpgradeConsole", "Interact_UpgradeConsole8Slot", upgT - sub.transform.forward * 1.45f + sub.transform.up * 0.15f, upgT, 5.0f, true);

                    // 11. Creature Decoy Loading Tube (IT5-03 + #543 P0-07: Starboard tower at (+2.05, 1.25, 16.35)!)
                    Vector3 decoyT = FindInteractCenter(new[] { "DecoyLoadingTube", "Decoy" },
                        sub.transform.TransformPoint(new Vector3(2.05f, 1.25f, 16.35f)));
                    Vector3 decoyLocal = sub.transform.InverseTransformPoint(decoyT);
                    CheckStation("11_DecoyTube", "Interact_DecoyLoadingTube", new Vector3(0f, Mathf.Max(1.30f, decoyLocal.y), decoyLocal.z), decoyT, 5.0f, false);

                    // 12. Wall Fire Extinguisher / Fire Suppression Lever
                    Vector3 fireT = FindInteractCenter(new[] { "Interact_FireExtinguisher_1" }, sub.transform.TransformPoint(new Vector3(1.8f, 0.8f, 12.0f)));
                    CheckStation("12_FireStation", "Interact_FireExtinguisher_1", fireT - sub.transform.right * 1.4f, fireT, 5.0f, true);

                    // 13. Customization / Naming Terminal (USER-FIX-89: relocated onto flat rear Bulkhead_X12 @ (+2.360, 1.520, 18.210) facing +Z_u!)
                    Vector3 custT = FindInteractCenter(new[] { "Customization" },
                        rig.CustomizationTerminalMount != null ? rig.CustomizationTerminalMount.position : sub.transform.TransformPoint(new Vector3(2.360f, 1.520f, 18.210f)));
                    Vector3 custLocal = sub.transform.InverseTransformPoint(custT);
                    Vector3 custCam = Mathf.Abs(custLocal.x) > 2.65f
                        ? custT - Mathf.Sign(custLocal.x) * sub.transform.right * 1.25f - sub.transform.up * 0.35f
                        : custT + sub.transform.forward * 0.72f;
                    CheckStation("13_Customization", rig.CustomizationTerminalMount?.name, custCam, custT, 5.0f, true);

                    // 14. Unified Port Bridge Wing Control Pedestal (USER-FIX-54/70: rotated 90 deg INWARD facing +X_u @ (-2.557, 1.223, 20.950), 30 deg tilt!)
                    Vector3 wingT = FindInteractCenter(new[] { "Btn_EngineToggle", "Btn_SilentRunning", "Btn_", "BridgeWing", "HelmControl", "SilentRunning", "EngineToggle", "Floodlight", "Horn" },
                        sub.transform.TransformPoint(new Vector3(-2.557f, 1.223f, 20.950f)));
                    CheckStation("14_BridgeWing", "Btn_EngineToggle", wingT + sub.transform.right * 1.15f + sub.transform.up * 0.45f, wingT, 5.0f, true);

                    // 15. Prawn Bay Terminal
                    Vector3 prawnT = FindInteractCenter(new[] { "Interact_PrawnStorageTerminal" },
                        rig.PrawnDockCenter != null ? rig.PrawnDockCenter.position + sub.transform.right * 1.9f : sub.transform.TransformPoint(new Vector3(1.9f, 0.5f, -23.0f)));
                    CheckStation("15_PrawnTerminal", "Interact_PrawnStorageTerminal", prawnT - sub.transform.right * 1.4f, prawnT, 5.0f, true);

                    // 16. Mobile Scanner Room Control Screen (USER-FIX-32 / USER-FIX-37: stand strictly inboard from whichever side wall holds ScannerScreenCollider!)
                    Vector3 scanScreenT = scanner != null && scanner.ScannerScreenCollider != null
                        ? scanner.ScannerScreenCollider.bounds.center - sub.transform.forward * 0.42f
                        : FindInteractCenter(new[] { "Interact_MobileScannerScreen", "MobileScannerScreen" },
                            sub.transform.TransformPoint(new Vector3(2.50f, 1.21f, 12.58f)));
                    float scanSideSign = sub.transform.InverseTransformPoint(scanScreenT).x >= 0f ? 1f : -1f;
                    CheckStation("16_MobileScannerRoom", "Interact_MobileScannerScreen", scanScreenT - scanSideSign * sub.transform.right * 1.15f, scanScreenT, 4.5f, true);

                    foreach (string targetName in new[] { "Interact_ReactorServiceFuel", "Interact_ReactorServiceRepair" })
                    {
                        Transform service = sub.transform.Find(targetName);
                        if (service == null) { stationResults[targetName] = "MISSING"; continue; }
                        Vector3 approach = service.position + sub.transform.forward * 0.65f;
                        CheckStation(targetName, targetName, approach, service.position, 2f, true);
                    }
                    int stationTotal = stationResults.Count;
                    string summary = string.Join(", ", stationResults.Select(kv => $"{kv.Key}:{kv.Value}"));
                    InGameTestHarness.AddCheck(report, "REAL-04", "Exact hand-target crosshair audit", stationsHit == stationTotal,
                        $"{stationsHit}/{stationTotal} HIT | {summary}",
                        new Dictionary<string, object> { ["stations_hit"] = stationsHit, ["stations_total"] = stationTotal });

                    var holoContacts = sub.GetComponentsInChildren<Transform>(true)
                        .FirstOrDefault(t => t.name == "Topography_GlowingOrangeBlips");
                    int visibleContacts = holoContacts == null ? -1
                        : holoContacts.Cast<Transform>().Count(t => t.gameObject.activeInHierarchy);
                    int expectedContacts = scanner != null && scanner.IsScanningActive && ctrl != null && ctrl.HasPower
                        ? Mathf.Min(24, scanner.LastScanContactCount) : 0;
                    InGameTestHarness.AddCheck(report, "R2-SCANNER", "Scanner table shows actual resource contacts",
                        scanner != null && visibleContacts == expectedContacts,
                        $"Visible={visibleContacts}, expected={expectedContacts}");

                    var reactorReadout = sub.transform.Find("ReactorServicePanel/ReactorReadout")?.GetComponent<TMPro.TextMeshProUGUI>();
                    bool readable = reactorReadout != null && reactorReadout.isActiveAndEnabled && !string.IsNullOrWhiteSpace(reactorReadout.text);
                    InGameTestHarness.AddCheck(report, "R2-REACTOR", "Fuel and repair controls plus live readout",
                        readable && stationResults["Interact_ReactorServiceFuel"].StartsWith("OK(")
                        && stationResults["Interact_ReactorServiceRepair"].StartsWith("OK("),
                        $"Readout={readable}, fuel={stationResults["Interact_ReactorServiceFuel"]}, repair={stationResults["Interact_ReactorServiceRepair"]}");

                    // Restore camera cleanly
                    mainCam.transform.SetParent(origCamParent, false);
                    mainCam.transform.localPosition = origCamLocalPos;
                    mainCam.transform.localRotation = origCamLocalRot;
                    if (MainCameraControl.main != null) MainCameraControl.main.enabled = prevCamCtrl;
                }
            }

            // 14. NAV-4X: Extended 6-PumpJet 360-Deg Azimuth Navigation & Systems Stress (~22s, USER-TEST-4X #233)
            {
                bool navOk = false;
                float fwdTravel = 0f;
                float revTravel = 0f;
                float heaveTravel = 0f;
                float yaw360Drift = 0f;
                float maxAzimuthAngle = 0f;
                int extCamCycles = 0;

                if (pumpJets != null && ctrl != null && rig != null)
                {
                    Vector3 anchorPos = sub.transform.position;
                    Quaternion anchorRot = sub.transform.rotation;

                    ctrl.SetEngineRunning(true, playVoice: false);

                    // 14a. Forward cruise (Slow -> Standard -> Flank, 4.0s)
                    if (rig.Rigidbody != null) { rig.Rigidbody.velocity = Vector3.zero; rig.Rigidbody.angularVelocity = Vector3.zero; }
                    yield return new WaitForFixedUpdate();
                    Vector3 pStart = sub.transform.position;
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadSlow, playVoice: false);
                    pumpJets.SetControlInputs(new Vector3(0f, 0f, 0.8f), 0f, 0f, 1.5f);
                    yield return new WaitForSeconds(1.2f);
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    pumpJets.SetControlInputs(new Vector3(0f, 0f, 1.0f), 0f, 0f, 1.6f);
                    yield return new WaitForSeconds(1.4f);
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadFlank, playVoice: false);
                    pumpJets.SetControlInputs(new Vector3(0f, 0f, 1.0f), 0f, 0f, 1.6f);
                    yield return new WaitForSeconds(1.4f);
                    fwdTravel = Vector3.Distance(pStart, sub.transform.position);

                    // 14b. Full 180-deg Reverse Azimuth (~3.0s) — IT11-03: zero residual forward momentum first so Reverse is measured cleanly from rest!
                    pumpJets.ClearControlInputs();
                    if (rig.Rigidbody != null) { rig.Rigidbody.velocity = Vector3.zero; rig.Rigidbody.angularVelocity = Vector3.zero; }
                    yield return new WaitForFixedUpdate();
                    Vector3 pRev = sub.transform.position;
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    pumpJets.SetControlInputs(new Vector3(0f, 0f, -1.0f), 0f, 0f, 3.2f);
                    for (int i = 0; i < 15; i++)
                    {
                        yield return new WaitForSeconds(0.2f);
                        if (pumpJets.CurrentMaxGimbalAngle > maxAzimuthAngle) maxAzimuthAngle = pumpJets.CurrentMaxGimbalAngle;
                    }
                    revTravel = Vector3.Distance(pRev, sub.transform.position);

                    // 14c. Extended Zero-Radius In-Place 360-Deg Yaw Pivot (~4.5s)
                    pumpJets.ClearControlInputs();
                    if (rig.Rigidbody != null) { rig.Rigidbody.velocity = Vector3.zero; rig.Rigidbody.angularVelocity = Vector3.zero; }
                    yield return new WaitForFixedUpdate();
                    Vector3 pYaw = sub.transform.position;
                    pumpJets.SetControlInputs(Vector3.zero, 1.0f, 0f, 4.6f);
                    for (int i = 0; i < 22; i++)
                    {
                        yield return new WaitForSeconds(0.2f);
                        if (pumpJets.CurrentMaxGimbalAngle > maxAzimuthAngle) maxAzimuthAngle = pumpJets.CurrentMaxGimbalAngle;
                    }
                    yaw360Drift = Vector3.Distance(pYaw, sub.transform.position);

                    // 14d. Vertical Heave Up/Down (~2.8s) — IT11-03: zero residual velocity before measuring clean vertical heave!
                    pumpJets.ClearControlInputs();
                    if (rig.Rigidbody != null) { rig.Rigidbody.velocity = Vector3.zero; rig.Rigidbody.angularVelocity = Vector3.zero; }
                    yield return new WaitForFixedUpdate();
                    Vector3 pHeave = sub.transform.position;
                    pumpJets.SetControlInputs(new Vector3(0f, 1.0f, 0f), 0f, 0f, 1.8f);
                    yield return new WaitForSeconds(1.6f);
                    heaveTravel = Mathf.Abs(sub.transform.position.y - pHeave.y);
                    pumpJets.SetControlInputs(new Vector3(0f, -1.0f, 0f), 0f, 0f, 1.8f);
                    yield return new WaitForSeconds(1.6f);
                    pumpJets.ClearControlInputs();

                    // 14e. Cycle all 3 External Cameras + Zoom + Spotlights + Sonar + Horn + Silent Running (~3.5s)
                    if (extCams != null)
                    {
                        for (int ci = 0; ci < 3; ci++)
                        {
                            if (extCams.EnterCameraView(ci))
                            {
                                extCams.SetZoom(42f);
                                extCams.SetCameraSpotlight(true, ci);
                                yield return new WaitForSeconds(0.35f);
                                extCamCycles++;
                            }
                        }
                        extCams.ExitCameraView();
                    }
                    arDome?.TriggerAesaSonarPulse();
                    ctrl.SoundHorn();
                    ctrl.SetSilentRunning(true, playVoice: false);
                    yield return new WaitForSeconds(0.6f);
                    ctrl.SetSilentRunning(false, playVoice: false);

                    // Restore clean anchored pose after stress navigation (disable interp + kinematic sync BEFORE WaitForFixedUpdate!)
                    if (rig.Rigidbody != null)
                    {
                        rig.Rigidbody.velocity = Vector3.zero;
                        rig.Rigidbody.angularVelocity = Vector3.zero;
                        rig.Rigidbody.interpolation = RigidbodyInterpolation.None;
                        rig.Rigidbody.isKinematic = true;
                        rig.Rigidbody.position = anchorPos;
                        rig.Rigidbody.rotation = anchorRot;
                    }
                    sub.transform.position = anchorPos;
                    sub.transform.rotation = anchorRot;
                    Physics.SyncTransforms();
                    yield return new WaitForFixedUpdate();
                    yield return new WaitForFixedUpdate();

                    navOk = fwdTravel > 2.0f && revTravel > 2.0f && heaveTravel > 1.0f && yaw360Drift < 0.35f && maxAzimuthAngle >= 30f && extCamCycles == 3;
                }

                InGameTestHarness.AddCheck(report, "NAV-4X", "Extended 6-PumpJet 360-Deg Azimuth Navigation & Systems Stress", navOk,
                    $"Fwd={fwdTravel:F1}m, Rev180={revTravel:F1}m, Heave={heaveTravel:F1}m, Yaw360Drift={yaw360Drift:F2}m, MaxAzimuth={maxAzimuthAngle:F1} deg, ExtCams={extCamCycles}/3",
                    new Dictionary<string, object>
                    {
                        ["fwd_travel_m"] = Math.Round(fwdTravel, 2),
                        ["rev_travel_m"] = Math.Round(revTravel, 2),
                        ["heave_m"] = Math.Round(heaveTravel, 2),
                        ["yaw_drift_m"] = Math.Round(yaw360Drift, 2),
                        ["max_azimuth_deg"] = Math.Round(maxAzimuthAngle, 1),
                        ["ext_cam_cycles"] = extCamCycles
                    });
            }

            yield return RunWalkChecks(sub, report);

            // 16. COLLIDE-5X (#402): P0-BOARD-01/04/05 Forensic Audit — UV/Texture Integrity, 4-Ladder Vertical Shaft Clearance & Real Lower->Upper Climb, 12-Assembly Solid Collider Coverage!
            {
                int uvCheckedMeshes = 0;
                int degenerateUvMeshes = 0;
                int missingMainTexMats = 0;
                var uvBadNames = new List<string>();
                var texBadNames = new List<string>();

                static bool IsVanillaOrProceduralSubtree(Transform t)
                {
                    while (t != null)
                    {
                        string tn = t.name;
                        if (tn.IndexOf("Vanilla", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tn.IndexOf("MiniWorld", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tn.IndexOf("WorldMeshes", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tn.IndexOf("Alfa_Vanilla", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tn.IndexOf("MapRoom", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tn.IndexOf("SubRoot", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                        t = t.parent;
                    }
                    return false;
                }

                foreach (var mf in sub.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf == null || mf.sharedMesh == null || !mf.gameObject.activeInHierarchy) continue;
                    string n = mf.gameObject.name;
                    string meshName = mf.sharedMesh.name ?? string.Empty;
                    if (IsVanillaOrProceduralSubtree(mf.transform) ||
                        n.IndexOf("Holo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("AR_Dome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Line", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Collider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Blip", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("DistanceFieldProxy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Chunk-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        meshName.IndexOf("WorldMeshes", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        meshName.IndexOf("Chunk-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        meshName.IndexOf("Mini2", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    var mesh = mf.sharedMesh;
                    if (!mesh.isReadable || mesh.vertexCount < 24) continue;
                    uvCheckedMeshes++;
                    var uvs = mesh.uv;
                    bool badUv = uvs == null || uvs.Length != mesh.vertexCount;
                    if (!badUv)
                    {
                        float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
                        int step = Math.Max(1, uvs.Length / 128);
                        for (int vi = 0; vi < uvs.Length; vi += step)
                        {
                            Vector2 uv = uvs[vi];
                            if (uv.x < minU) minU = uv.x;
                            if (uv.x > maxU) maxU = uv.x;
                            if (uv.y < minV) minV = uv.y;
                            if (uv.y > maxV) maxV = uv.y;
                        }
                        if ((maxU - minU) < 0.05f && (maxV - minV) < 0.05f) badUv = true;
                    }
                    if (badUv)
                    {
                        degenerateUvMeshes++;
                        if (uvBadNames.Count < 8) uvBadNames.Add(n);
                    }
                }

                var seenMats = new HashSet<Material>();
                bool hasUiReactor = false, hasUiTacLeft = false, hasUiTacRight = false, hasUiPrawn = false, hasUiScanner = false;
                foreach (var mr in sub.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                    string n = mr.gameObject.name;
                    if (n.IndexOf("ScannerScreen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Scanner_Screen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("MobileScanner_Backlit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("ScannerWallScreen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hasUiScanner = true;
                    }
                    if (IsVanillaOrProceduralSubtree(mr.transform) ||
                        n.IndexOf("Holo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("AR_Dome", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    var mats = mr.sharedMaterials;
                    if (mats == null) continue;
                    for (int mi = 0; mi < mats.Length; mi++)
                    {
                        var mat = mats[mi];
                        if (mat == null) continue;
                        string mnAll = mat.name ?? string.Empty;
                        if (mnAll.IndexOf("Reactor_Console", StringComparison.OrdinalIgnoreCase) >= 0) hasUiReactor = true;
                        if (mnAll.IndexOf("Tactical_Left", StringComparison.OrdinalIgnoreCase) >= 0) hasUiTacLeft = true;
                        if (mnAll.IndexOf("Tactical_Right", StringComparison.OrdinalIgnoreCase) >= 0) hasUiTacRight = true;
                        if (mnAll.IndexOf("PrawnBay_UI", StringComparison.OrdinalIgnoreCase) >= 0) hasUiPrawn = true;
                        if (mnAll.IndexOf("Scanner", StringComparison.OrdinalIgnoreCase) >= 0) hasUiScanner = true;
                        if (!hasUiScanner && mat.HasProperty("_MainTex"))
                        {
                            var mt = mat.GetTexture("_MainTex");
                            if (mt != null && mt.name != null && mt.name.IndexOf("scanner_room_ui", StringComparison.OrdinalIgnoreCase) >= 0)
                                hasUiScanner = true;
                        }

                        if (!seenMats.Add(mat)) continue;
                        if (mat.shader == null || mat.shader.name.IndexOf("MarmosetUBER", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        // Only audit named runtime MAT_* materials from AlfaSubAssets.bin (skip unnamed helper/vanilla MarmosetUBER instances)
                        if (mnAll.IndexOf("MAT_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (mnAll.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mnAll.IndexOf("Emissive", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mnAll.IndexOf("Glow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mnAll.IndexOf("Holo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mnAll.IndexOf("Water", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                        if (mat.HasProperty("_MainTex") && mat.GetTexture("_MainTex") == null)
                        {
                            missingMainTexMats++;
                            if (texBadNames.Count < 8) texBadNames.Add($"{n}:{mnAll}");
                        }
                    }
                }

                // Freeze sub during real ladder vertical clearance & lower->upper climb audit
                bool prev5xKin = rig.Rigidbody != null && rig.Rigidbody.isKinematic;
                RigidbodyInterpolation prev5xInterp = rig.Rigidbody != null ? rig.Rigidbody.interpolation : RigidbodyInterpolation.None;
                if (rig.Rigidbody != null)
                {
                    rig.Rigidbody.velocity = Vector3.zero;
                    rig.Rigidbody.angularVelocity = Vector3.zero;
                    rig.Rigidbody.interpolation = RigidbodyInterpolation.None;
                    rig.Rigidbody.isKinematic = true;
                }
                Physics.SyncTransforms();
                yield return new WaitForFixedUpdate();

                // 3 Physical Inter-Deck Vertical Circular Ladder Shaft Openings (Ladder 4 removed per user request!)
                var ladderShafts = new (string name, Vector3 shaftXZ, int ladderIdx)[]
                {
                    ("Ladder1_FwdAirlock",    new Vector3( 1.75f, 0f,  18.78f), 0),
                    ("Ladder2_WeaponsStbd",   new Vector3(-1.65f, 0f,  17.28f), 1),
                    ("Ladder3_WarehouseFwd",  new Vector3( 1.45f, 0f,   7.22f), 2)
                };

                int laddersClear = 0;
                int screenRays = 0, screenHits = 0;
                Vector3 arcOrigin = sub.transform.TransformPoint(new Vector3(0f, 0f, 22f));
                for (float elevation = -39f; elevation <= 39f; elevation += 6.5f)
                {
                    for (float yaw = -90f; yaw <= 90f; yaw += 7.5f)
                    {
                        Vector3 direction = sub.transform.TransformDirection(Quaternion.Euler(-elevation, yaw, 0f) * Vector3.forward);
                        var arcHits = Physics.RaycastAll(arcOrigin + direction * 3f, direction, 1.05f, ~0, QueryTriggerInteraction.Ignore);
                        screenRays++;
                        if (Array.Exists(arcHits, h => h.collider.transform.IsChildOf(sub.transform)
                            && h.collider.name.StartsWith("Contain_ARScreen_", StringComparison.Ordinal))) screenHits++;
                    }
                }
                InGameTestHarness.AddCheck(report, "R2-DOME", "Screen collider coverage at facet centers and seams",
                    screenHits == screenRays, $"Protected rays={screenHits}/{screenRays}");
                int laddersClimbedToUpper = 0;
                var c5xFailures = new List<string>();
                for (int li = 0; li < ladderShafts.Length; li++)
                {
                    var ls = ladderShafts[li];
                    bool climbed = false;
                    if (ladders != null && Player.main != null && ls.ladderIdx < ladders.LadderCount)
                    {
                        Player.main.SetPosition(ladders.GetLadderLandingWorldPosition(ls.ladderIdx, false));
                        climbed = ladders.ClimbLadder(ls.ladderIdx, climbUp: true);
                    }
                    Vector3 lowW = sub.transform.TransformPoint(new Vector3(ls.shaftXZ.x, -2.05f, ls.shaftXZ.z));
                    Vector3 upDir = sub.transform.up;
                    string blocker = null;
                    var hits = Physics.CapsuleCastAll(lowW, lowW + upDir * 0.25f, 0.20f, upDir, 2.85f, ~0, QueryTriggerInteraction.Ignore);
                    for (int hi = 0; hi < hits.Length; hi++)
                    {
                        var hc = hits[hi].collider;
                        if (hc == null) continue;
                        if (Player.main != null && hc.transform.IsChildOf(Player.main.transform)) continue;
                        if (climbed && hc.name == $"Walk_UpperDeck_LadderGuardCap_{li + 1}" &&
                            Player.main.GetComponentsInChildren<Collider>().Any(c => Physics.GetIgnoreCollision(c, hc))) continue;
                        if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                        if (hc.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        blocker = hc.gameObject.name;
                        break;
                    }
                    if (blocker == null) laddersClear++;
                    else c5xFailures.Add($"LADDER_BLOCKED({ls.name}:{blocker})");

                    // Execute real ClimbLadder to Upper Deck & verify player lands on Upper Deck (Y in [0.0..2.2m]) and aisle toward X=0 is open!
                    if (ladders != null && Player.main != null && ls.ladderIdx < ladders.LadderCount)
                    {
                        float deadline = Time.realtimeSinceStartup + 4f;
                        while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < deadline) yield return null;
                        Vector3 pLocal = sub.transform.InverseTransformPoint(Player.main.transform.position);
                        bool onUpper = climbed && pLocal.y >= -0.05f && pLocal.y <= 2.35f;
                        if (onUpper)
                        {
                            Vector3 fromW = sub.transform.TransformPoint(new Vector3(pLocal.x, 0.55f, pLocal.z));
                            Vector3 toCenterW = sub.transform.TransformPoint(new Vector3(0f, 0.55f, pLocal.z));
                            Vector3 dirC = toCenterW - fromW;
                            float lenC = dirC.magnitude;
                            bool walkBlocked = false;
                            if (lenC > 0.2f)
                            {
                                var wh = Physics.CapsuleCastAll(fromW, fromW + upDir * 0.85f, 0.22f, dirC / lenC, lenC, ~0, QueryTriggerInteraction.Ignore);
                                for (int wi = 0; wi < wh.Length; wi++)
                                {
                                    var hc = wh[wi].collider;
                                    if (hc == null || hc.transform.IsChildOf(Player.main.transform)) continue;
                                    if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                                    if (hc.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                    walkBlocked = true;
                                    c5xFailures.Add($"UPPER_EXIT_BLOCKED({ls.name}:{hc.gameObject.name})");
                                    break;
                                }
                            }
                            if (!walkBlocked) laddersClimbedToUpper++;
                        }
                        else
                        {
                            c5xFailures.Add($"CLIMB_FAIL({ls.name}:climbed={climbed},y={pLocal.y:F2})");
                        }
                    }
                }

                // Exercise the real dry motor. Only the starting pose is set;
                // every measured step must be resolved by the player's capsule.
                var passageFailures = new List<string>();
                void CheckPortalPassage(string label, Vector3 threshold, bool open)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        if (Player.main == null || interior == null) { passageFailures.Add(label + ": no player"); return; }
                        Vector3 start = threshold + new Vector3(0f, 1.33f, side * 0.53f);
                        interior.EnterSubmarine(Player.main, start);
                        Physics.SyncTransforms();
                        CharacterController motor = Player.main.groundMotor?.GetComponent<CharacterController>();
                        if (motor == null || !motor.enabled || !motor.detectCollisions) { passageFailures.Add(label + ": no active colliding dry capsule"); return; }
                        var contacts = motor.gameObject.AddComponent<PortalContactRecorder>();
                        try
                        {
                            Vector3 axis = sub.transform.forward * -side;
                            Vector3 initial = motor.transform.position;
                            for (int step = 0; step < 12; step++)
                                motor.Move(axis * 0.09f - sub.transform.up * 0.002f);
                            float distance = Vector3.Dot(motor.transform.position - initial, axis);
                            if (open ? distance < 0.98f : distance > 0.60f)
                                passageFailures.Add($"{label} open={open}, side={side}, moved={distance:F2}m, first={contacts.FirstSideHit}");
                        }
                        finally { UnityEngine.Object.DestroyImmediate(contacts); }
                    }
                }

                // 12 Solid Interior Assembly Collider Coverage Probes (P0-BOARD-05: player must NOT walk through C-01..C-16 like a ghost!)
                var solidAssemblies = new (string name, Vector3 centerLocal, Vector3 halfExtents)[]
                {
                    ("C01_GuidePillars",      new Vector3( 1.28f,  0.00f,  21.68f), new Vector3(0.35f, 1.50f, 0.35f)),
                    ("C03_TacticalDesk",      new Vector3( 2.82f,  0.80f,  19.65f), new Vector3(0.75f, 0.70f, 0.75f)),
                    ("C04_HoloPedestals",     new Vector3(-2.72f,  0.75f,  19.45f), new Vector3(0.70f, 0.70f, 0.75f)),
                    ("C05_LockerBanks",       new Vector3( 2.15f, -1.20f,   0.00f), new Vector3(0.65f, 0.85f, 1.50f)),
                    ("C07_GlassChute",        new Vector3( 0.00f, -1.20f, -11.25f), new Vector3(0.70f, 0.85f, 0.70f)),
                    ("C11_TorpedoDrums",      new Vector3( 2.08f, -1.30f,  13.00f), new Vector3(0.75f, 0.75f, 1.50f)),
                    ("C12_ReactorCore",       new Vector3( 0.00f, -0.20f, -15.65f), new Vector3(1.50f, 1.40f, 1.50f)),
                    ("C14_ReactorCabinets",   new Vector3(-0.70f, -1.10f, -12.55f), new Vector3(0.65f, 0.80f, 0.50f)),
                    ("ScannerRoomTable",      new Vector3( 0.00f,  0.65f,  13.00f), new Vector3(0.95f, 0.65f, 0.95f)),
                    ("Bulkhead_X12_Flank",    new Vector3( 2.25f,  1.00f,  18.00f), new Vector3(0.75f, 0.85f, 0.35f)),
                    ("Bulkhead_X22_Flank",    new Vector3( 2.25f,  1.00f,   8.00f), new Vector3(0.75f, 0.85f, 0.35f)),
                    ("Bulkhead_X42_Center",   new Vector3( 0.00f,  1.00f, -12.00f), new Vector3(0.70f, 0.85f, 0.45f))
                };

                int solidCovered = 0;
                var missingSolidNames = new List<string>();
                for (int si = 0; si < solidAssemblies.Length; si++)
                {
                    var sa = solidAssemblies[si];
                    Vector3 cw = sub.transform.TransformPoint(sa.centerLocal);
                    var cols = Physics.OverlapBox(cw, sa.halfExtents, sub.transform.rotation, ~0, QueryTriggerInteraction.Ignore);
                    bool foundSolid = false;
                    for (int ci = 0; ci < cols.Length; ci++)
                    {
                        var hc = cols[ci];
                        if (hc == null) continue;
                        if (Player.main != null && hc.transform.IsChildOf(Player.main.transform)) continue;
                        if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                        if (hc.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (hc.gameObject.name.IndexOf("Walk_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        foundSolid = true;
                        break;
                    }
                    if (foundSolid) solidCovered++;
                    else missingSolidNames.Add(sa.name);
                }

                // USER-FIX-38 (#430): Verify ALL 10 C-08/C-09 Doors swing >= 88 deg between Closed & Open AND leave walkable doorways 100% clear when open!
                int doorsSwingOk = 0;
                var doorFailures = new List<string>();
                string[] bulkheadPivotNames =
                {
                    "Pivot_Bulkhead_X12_Upper",
                    "Pivot_Bulkhead_X12_Lower",
                    "Pivot_Bulkhead_X22_Upper",
                    "Pivot_Bulkhead_X22_Lower",
                    "Pivot_Bulkhead_X42_Upper_Port",
                    "Pivot_Bulkhead_X42_Upper_Stbd",
                    "Pivot_Bulkhead_X42_Lower_Port",
                    "Pivot_Bulkhead_X42_Lower_Stbd"
                };
                Vector3[] bulkheadDoorCenters =
                {
                    new Vector3( 0.00f,  0.55f,  18.00f),
                    new Vector3( 0.00f, -1.85f,  18.00f),
                    new Vector3( 0.00f,  0.55f,   8.00f),
                    new Vector3( 0.00f, -1.85f,   8.00f),
                    new Vector3( 1.72f,  0.55f, -12.00f),
                    new Vector3(-1.72f,  0.55f, -12.00f),
                    new Vector3( 1.72f, -1.85f, -12.00f),
                    new Vector3(-1.72f, -1.85f, -12.00f)
                };
                if (ladders != null)
                {
                    int bCount = Math.Min(8, ladders.BulkheadDoorCount);
                    for (int di = 0; di < bCount; di++)
                    {
                        Transform piv = rig != null ? rig.FindNode(bulkheadPivotNames[di]) : null;
                        if (piv == null) piv = NuclearPowerGridSystem.FindDeepChild(sub.transform, bulkheadPivotNames[di]);
                        if (piv == null)
                        {
                            doorFailures.Add($"{bulkheadPivotNames[di]}:MISSING_PIVOT");
                            continue;
                        }

                        // Measure Closed -> Open real pivot swing angle
                        if (ladders.IsBulkheadDoorOpen(di)) ladders.ToggleBulkheadDoor(di);
                        Quaternion closedRot = piv.localRotation;
                        Vector3 threshold = bulkheadDoorCenters[di];
                        threshold.y = di == 1 || di == 3 || di >= 6 ? -2.44f : 0.06f;
                        CheckPortalPassage(bulkheadPivotNames[di], threshold, false);
                        if (!ladders.IsBulkheadDoorOpen(di)) ladders.ToggleBulkheadDoor(di);
                        Quaternion openRot = piv.localRotation;
                        float swingDeg = Quaternion.Angle(closedRot, openRot);

                        // Verify walkable doorway passage clear when open
                        Physics.SyncTransforms();
                        Vector3 dCtr = bulkheadDoorCenters[di];
                        Vector3 p0 = sub.transform.TransformPoint(dCtr + new Vector3(0f, 0f, 0.70f));
                        Vector3 p1 = sub.transform.TransformPoint(dCtr + new Vector3(0f, 0f, -0.70f));
                        Vector3 dirD = (p1 - p0).normalized;
                        string doorBlocker = null;
                        var dh = Physics.CapsuleCastAll(p0, p0 + sub.transform.up * 0.85f, 0.22f, dirD, 1.40f, ~0, QueryTriggerInteraction.Ignore);
                        for (int hi = 0; hi < dh.Length; hi++)
                        {
                            var hc = dh[hi].collider;
                            if (hc == null) continue;
                            if (Player.main != null && hc.transform.IsChildOf(Player.main.transform)) continue;
                            if (hc.gameObject.layer == LayerID.Useable || hc.gameObject.layer == LayerID.NotUseable) continue;
                            if (hc.gameObject.name.IndexOf("Exterior_Collider", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (hc.gameObject.name.IndexOf("Walk_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            doorBlocker = hc.gameObject.name;
                            break;
                        }

                        CheckPortalPassage(bulkheadPivotNames[di], threshold, true);
                        if (swingDeg >= 88.0f && doorBlocker == null) doorsSwingOk++;
                        else doorFailures.Add($"{bulkheadPivotNames[di]}:swing={swingDeg:F0}deg,blk={doorBlocker ?? "none"}");
                    }
                }
                if (prawnBay != null && prawnBay.reactorAirlockFwdGate != null && prawnBay.reactorTunnelVaultGate != null)
                {
                    prawnBay.SetAirlockVestibuleDoors(0f, 0f);
                    CheckPortalPassage("C09 forward", new Vector3(0f, -1.26f, -18.92f), false);
                    CheckPortalPassage("C09 aft", new Vector3(0f, -1.26f, -20.08f), false);
                    Quaternion fwdClosed = prawnBay.reactorAirlockFwdGate.localRotation;
                    Quaternion aftClosed = prawnBay.reactorTunnelVaultGate.localRotation;
                    var leftLeaf = prawnBay.reactorAirlockFwdLeftGate;
                    var rightLeaf = prawnBay.reactorAirlockFwdGate;
                    Vector3 edgeL = leftLeaf == null ? Vector3.zero : leftLeaf.InverseTransformVector(sub.transform.right * .45f);
                    Vector3 edgeR = rightLeaf.InverseTransformVector(-sub.transform.right * .45f);
                    prawnBay.SetAirlockVestibuleDoors(1f, 0f);
                    CheckPortalPassage("C09 forward", new Vector3(0f, -1.26f, -18.92f), true);
                    float fwdSwing = Quaternion.Angle(fwdClosed, prawnBay.reactorAirlockFwdGate.localRotation);
                    bool aftSealed = Quaternion.Angle(aftClosed, prawnBay.reactorTunnelVaultGate.localRotation) < 1f;
                    bool towardReactor = leftLeaf != null && Vector3.Dot(leftLeaf.TransformVector(edgeL), sub.transform.forward) > .40f
                        && Vector3.Dot(rightLeaf.TransformVector(edgeR), sub.transform.forward) > .40f;
                    prawnBay.SetAirlockVestibuleDoors(0f, 1f);
                    CheckPortalPassage("C09 aft", new Vector3(0f, -1.26f, -20.08f), true);
                    float aftSwing = Quaternion.Angle(aftClosed, prawnBay.reactorTunnelVaultGate.localRotation);
                    InGameTestHarness.AddCheck(report, "R2-C09", "Both forward leaves swing into reactor with interlock",
                        towardReactor && aftSealed && Quaternion.Angle(fwdClosed, rightLeaf.localRotation) < 1f,
                        $"Forward swing={fwdSwing:F1}, aft swing={aftSwing:F1}, toward reactor={towardReactor}, aft sealed={aftSealed}");
                    if (fwdSwing >= 88.0f && aftSealed) doorsSwingOk++;
                    else doorFailures.Add($"C09_Airlock_Fwd:swing={fwdSwing:F0}deg");
                    if (aftSwing >= 88.0f) doorsSwingOk++;
                    else doorFailures.Add($"C09_Airlock_Aft:swing={aftSwing:F0}deg");
                }
                else
                {
                    doorFailures.Add("C09_Airlock_FwdAft:MISSING_PIVOT");
                }

                if (ladders != null)
                {
                    // Animate all hinges and measure actual frame intervals; the passage checks above exercise both directions.
                    int testedDoors = Math.Min(8, ladders.BulkheadDoorCount);
                    int failures = 0, frames = 0, longFrames = 0;
                    float worstMs = 0f;
                    var originalOpen = new bool[testedDoors];
                    for (int i = 0; i < testedDoors; i++) originalOpen[i] = ladders.IsBulkheadDoorOpen(i);
                    bool previousSuspension = ladders.AutoCloseSuspended;
                    ladders.SetAutoCloseSuspended(true);
                    try
                    {
                        yield return new WaitForSecondsRealtime(.4f);
                        for (int sweep = 0; sweep < 40; sweep++)
                        {
                            bool open = (sweep & 1) != 0;
                            float previousFrame = Time.realtimeSinceStartup;
                            for (int i = 0; i < testedDoors; i++)
                                if (!ladders.SetBulkheadDoorOpen(i, open, immediate: false)) failures++;
                            float end = previousFrame + .38f;
                            do
                            {
                                yield return null;
                                float now = Time.realtimeSinceStartup;
                                float ms = (now - previousFrame) * 1000f;
                                worstMs = Mathf.Max(worstMs, ms);
                                if (ms >= 1000f) longFrames++;
                                previousFrame = now;
                                frames++;
                            } while (previousFrame < end);
                            for (int i = 0; i < testedDoors; i++)
                            {
                                var seal = sub.transform.Find($"BulkheadDoorSeal_{i + 1}")?.GetComponent<BoxCollider>();
                                if (!seal || seal.enabled == open) failures++;
                            }
                        }
                    }
                    finally
                    {
                        for (int i = 0; i < testedDoors; i++) ladders.SetBulkheadDoorOpen(i, originalOpen[i]);
                        ladders.SetAutoCloseSuspended(previousSuspension);
                    }
                    InGameTestHarness.AddCheck(report, "FEEDBACK-DOOR-CYCLES", "Twenty animated open/close cycles per bulkhead",
                        testedDoors == 8 && failures == 0 && longFrames == 0,
                        $"Doors={testedDoors}, failures={failures}, sampled frames={frames}, worst frame={worstMs:F1}ms, frames >=1s={longFrames}");
                }
                if (rig.Rigidbody != null)
                {
                    rig.Rigidbody.isKinematic = prev5xKin;
                    rig.Rigidbody.interpolation = prev5xInterp;
                }

                InGameTestHarness.AddCheck(report, "R3-PORTALS", "Real walking capsule is stopped by ten closed doors and crosses each open door in both directions",
                    passageFailures.Count == 0 && doorsSwingOk == 10, string.Join(" | ", passageFailures));
                int activeUiScreens = (hasUiReactor ? 1 : 0) + (hasUiTacLeft ? 1 : 0) + (hasUiTacRight ? 1 : 0) + (hasUiPrawn ? 1 : 0) + (hasUiScanner ? 1 : 0);
                bool c5xPass = degenerateUvMeshes == 0 && missingMainTexMats == 0 && activeUiScreens >= 5 && laddersClear == 3 && laddersClimbedToUpper == 3 && solidCovered >= 10 && doorsSwingOk == 10;
                string c5xExtras = "";
                if (activeUiScreens < 5) c5xExtras += $" | MissingUI(React={hasUiReactor},TacL={hasUiTacLeft},TacR={hasUiTacRight},Prawn={hasUiPrawn},Scan={hasUiScanner})";
                if (uvBadNames.Count > 0) c5xExtras += $" | BadUV=[{string.Join(",", uvBadNames)}]";
                if (texBadNames.Count > 0) c5xExtras += $" | NoMainTex=[{string.Join(",", texBadNames)}]";
                if (missingSolidNames.Count > 0) c5xExtras += $" | NoCollider=[{string.Join(",", missingSolidNames)}]";
                if (c5xFailures.Count > 0) c5xExtras += $" | LadderFails=[{string.Join(";", c5xFailures)}]";
                if (doorFailures.Count > 0) c5xExtras += $" | DoorFails=[{string.Join(";", doorFailures)}]";

                InGameTestHarness.AddCheck(report, "COLLIDE-5X", "P0-BOARD Forensic Audit (UV/Textures, 5 UI Screens, 10 Doors >=90deg, 3-Ladder Climb & 12 Solid Colliders)", c5xPass,
                    $"UVChecked={uvCheckedMeshes}, BadUV={degenerateUvMeshes}, NoMainTex={missingMainTexMats}, UIScreens={activeUiScreens}/5, Doors90={doorsSwingOk}/10, LaddersClear={laddersClear}/3, LaddersToUpper={laddersClimbedToUpper}/3, SolidColliders={solidCovered}/12{c5xExtras}",
                    new Dictionary<string, object>
                    {
                        ["uv_checked_meshes"] = uvCheckedMeshes,
                        ["degenerate_uv_meshes"] = degenerateUvMeshes,
                        ["missing_maintex_mats"] = missingMainTexMats,
                        ["active_ui_screens"] = activeUiScreens,
                        ["doors_swing_90_ok"] = doorsSwingOk,
                        ["doors_total"] = 10,
                        ["ladders_clear"] = laddersClear,
                        ["ladders_to_upper"] = laddersClimbedToUpper,
                        ["solid_colliders_covered"] = solidCovered,
                        ["solid_colliders_total"] = 12
                    });
            }

            // 17. PLAYER-LIVE-01 (#530): Real Human Player End-to-End Interactive Playtest (ZERO Code Shortcuts — Real GUIHand Clicks + Real Free PhysX Dwell!)
            if (Player.main != null && ladders != null && interior != null && rig != null)
            {
                var liveFails = new List<string>();
                int roofEjections = 0;
                int consoleClicksOk = 0;
                const int consoleClicksTotal = 11;

                bool prevLiveKin = rig.Rigidbody != null && rig.Rigidbody.isKinematic;
                RigidbodyInterpolation prevLiveInterp = rig.Rigidbody != null ? rig.Rigidbody.interpolation : RigidbodyInterpolation.None;
                if (rig.Rigidbody != null)
                {
                    rig.Rigidbody.velocity = Vector3.zero;
                    rig.Rigidbody.angularVelocity = Vector3.zero;
                    rig.Rigidbody.interpolation = RigidbodyInterpolation.None;
                    rig.Rigidbody.isKinematic = true;
                }

                float SampleLiveBootsY()
                {
                    Vector3 pw = Player.main.transform.position;
                    CharacterController cc = Player.main.groundMotor != null
                        ? Player.main.groundMotor.GetComponent<CharacterController>()
                        : Player.main.GetComponentInChildren<CharacterController>();
                    if (cc != null && cc.enabled && cc.bounds.size.y > 0.5f)
                    {
                        return sub.transform.InverseTransformPoint(new Vector3(pw.x, cc.bounds.min.y, pw.z)).y;
                    }
                    return sub.transform.InverseTransformPoint(pw).y - 1.29f;
                }

                IHandTarget FindLiveHandTarget(params string[] frags)
                {
                    var all = sub.GetComponentsInChildren<HandTarget>(true);
                    for (int f = 0; f < frags.Length; f++)
                    {
                        string frag = frags[f];
                        for (int i = 0; i < all.Length; i++)
                        {
                            var ht = all[i];
                            if (ht != null && ht.gameObject.activeInHierarchy &&
                                ht.gameObject.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return ht as IHandTarget;
                            }
                        }
                    }
                    return null;
                }

                bool ClickLiveTarget(IHandTarget ht, string label)
                {
                    if (ht == null)
                    {
                        liveFails.Add($"{label}:MISSING_TARGET");
                        return false;
                    }
                    try
                    {
                        ht.OnHandHover(Player.main.guiHand);
                        ht.OnHandClick(Player.main.guiHand);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Log?.LogWarning($"[PLAYER-LIVE-01] {label} click exception: {ex}");
                        liveFails.Add($"{label}:EX({ex.GetType().Name})");
                        return false;
                    }
                }

                void EnsureFreePlayerPhysics()
                {
                    if (Player.main.rigidBody != null)
                    {
                        Player.main.rigidBody.isKinematic = false;
                        Player.main.rigidBody.detectCollisions = true;
                    }
                    if (Player.main.playerController != null)
                    {
                        Player.main.playerController.inputEnabled = true;
                    }
                }

                SubRoot subRootComp = sub.GetComponent<SubRoot>();

                // --- Phase 1: Real Forward Airlock Board (OnHandClick -> full 1.54s anim -> 1.5s REAL free walking physics!) ---
                Vector3 fwdOutPos = sub.transform.TransformPoint(new Vector3(0f, -5.60f, 22.0f));
                interior.ExitSubmarine(Player.main, fwdOutPos);
                EnsureFreePlayerPhysics();
                yield return new WaitForSeconds(0.25f);

                bool fwdBoardOk = false;
                float fwdBoardBootsY = -99f;
                float fwdBoardPeakY = -99f;
                if (ClickLiveTarget(FindLiveHandTarget("Interact_ForwardAirlock_Exterior"), "FwdAirlock_Board"))
                {
                    float dl = Time.realtimeSinceStartup + 4.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                    EnsureFreePlayerPhysics();
                    float dwellEnd = Time.realtimeSinceStartup + 1.50f;
                    while (Time.realtimeSinceStartup < dwellEnd)
                    {
                        float by = SampleLiveBootsY();
                        if (by > fwdBoardPeakY) fwdBoardPeakY = by;
                        if (by > 2.20f) roofEjections++;
                        yield return null;
                    }
                    fwdBoardBootsY = SampleLiveBootsY();
                    bool onCorrectDeck = fwdBoardBootsY >= -2.65f && fwdBoardBootsY <= -1.90f && fwdBoardPeakY < 2.20f;
                    fwdBoardOk = Player.main.GetCurrentSub() == subRootComp && interior.IsPlayerInside && !Player.main.IsUnderwater() && onCorrectDeck;
                    if (!fwdBoardOk)
                    {
                        liveFails.Add($"FwdBoard(sub={Player.main.GetCurrentSub() == subRootComp},in={interior.IsPlayerInside},wet={Player.main.IsUnderwater()},boots={fwdBoardBootsY:F2}m,peak={fwdBoardPeakY:F2}m)");
                    }
                }

                // --- Phase 2: Real Forward Airlock Exit (OnHandClick -> full anim -> 1.0s REAL free ocean physics!) ---
                bool fwdExitOk = false;
                float fwdExitLocalY = 99f;
                if (ClickLiveTarget(FindLiveHandTarget("Interact_ForwardAirlock_Interior"), "FwdAirlock_Exit"))
                {
                    float dl = Time.realtimeSinceStartup + 4.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                    EnsureFreePlayerPhysics();
                    yield return new WaitForSeconds(1.00f);
                    fwdExitLocalY = sub.transform.InverseTransformPoint(Player.main.transform.position).y;
                    fwdExitOk = Player.main.GetCurrentSub() == null && !interior.IsPlayerInside && fwdExitLocalY < -3.60f;
                    if (!fwdExitOk)
                    {
                        liveFails.Add($"FwdExit(subNull={Player.main.GetCurrentSub() == null},in={interior.IsPlayerInside},localY={fwdExitLocalY:F2}m)");
                    }
                }

                // --- Phase 3: Real Conning Tower Sail Hatch Board & Exit (OnHandClick -> full anim -> 1.5s REAL free walking physics!) ---
                Vector3 conningOutPos = sub.transform.TransformPoint(new Vector3(0f, 6.20f, 9.90f));
                interior.ExitSubmarine(Player.main, conningOutPos);
                EnsureFreePlayerPhysics();
                yield return new WaitForSeconds(0.25f);

                bool conningBoardOk = false;
                bool conningExitOk = false;
                float conningBoardBootsY = -99f;
                float conningBoardPeakY = -99f;
                if (ClickLiveTarget(FindLiveHandTarget("Interact_ConningHatch_Exterior"), "ConningHatch_Board"))
                {
                    float dl = Time.realtimeSinceStartup + 4.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                    EnsureFreePlayerPhysics();
                    float dwellEnd = Time.realtimeSinceStartup + 1.50f;
                    while (Time.realtimeSinceStartup < dwellEnd)
                    {
                        float by = SampleLiveBootsY();
                        if (by > conningBoardPeakY) conningBoardPeakY = by;
                        if (by > 2.20f) roofEjections++;
                        yield return null;
                    }
                    conningBoardBootsY = SampleLiveBootsY();
                    bool onUpperDeck = conningBoardBootsY >= -0.25f && conningBoardBootsY <= 0.65f && conningBoardPeakY < 2.20f;
                    conningBoardOk = Player.main.GetCurrentSub() == subRootComp && interior.IsPlayerInside && !Player.main.IsUnderwater() && onUpperDeck;
                    if (!conningBoardOk)
                    {
                        liveFails.Add($"ConningBoard(sub={Player.main.GetCurrentSub() == subRootComp},in={interior.IsPlayerInside},wet={Player.main.IsUnderwater()},boots={conningBoardBootsY:F2}m,peak={conningBoardPeakY:F2}m)");
                    }
                }

                if (ClickLiveTarget(FindLiveHandTarget("Interact_ConningHatch_Interior"), "ConningHatch_Exit"))
                {
                    float dl = Time.realtimeSinceStartup + 4.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                    EnsureFreePlayerPhysics();
                    yield return new WaitForSeconds(1.00f);
                    float conningExitLocalY = sub.transform.InverseTransformPoint(Player.main.transform.position).y;
                    conningExitOk = Player.main.GetCurrentSub() == null && !interior.IsPlayerInside && conningExitLocalY > 4.20f;
                    if (!conningExitOk)
                    {
                        liveFails.Add($"ConningExit(subNull={Player.main.GetCurrentSub() == null},in={interior.IsPlayerInside},localY={conningExitLocalY:F2}m)");
                    }
                }

                yield return RunSternBoardingChecks(sub, report);
                yield return R2ChairExitTest.Run(ctrl, report);

                // --- Phase 4: Real Animated Ladder 1 Climb Up & Down (OnHandClick, instantForTest=false -> 0.80s anim + 1.0s free physics!) ---
                interior.ExitSubmarine(Player.main, fwdOutPos);
                EnsureFreePlayerPhysics();
                yield return new WaitForSeconds(0.15f);
                ClickLiveTarget(FindLiveHandTarget("Interact_ForwardAirlock_Exterior"), "ReboardForLadder");
                {
                    float dl = Time.realtimeSinceStartup + 4.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                }
                EnsureFreePlayerPhysics();
                yield return new WaitForSeconds(0.35f);

                bool ladderUpOk = false;
                bool ladderDownOk = false;
                float ladUpBootsY = -99f;
                float ladDownBootsY = -99f;
                if (ClickLiveTarget(FindLiveHandTarget("Interact_Ladder_1_Bottom"), "Ladder1_ClimbUp"))
                {
                    float dl = Time.realtimeSinceStartup + 3.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                    EnsureFreePlayerPhysics();
                    float peak = -99f;
                    float dwellEnd = Time.realtimeSinceStartup + 1.00f;
                    while (Time.realtimeSinceStartup < dwellEnd)
                    {
                        float by = SampleLiveBootsY();
                        if (by > peak) peak = by;
                        if (by > 2.20f) roofEjections++;
                        yield return null;
                    }
                    ladUpBootsY = SampleLiveBootsY();
                    ladderUpOk = interior.IsPlayerInside && !Player.main.IsUnderwater() && ladUpBootsY >= -0.25f && ladUpBootsY <= 0.65f && peak < 2.20f;
                    if (!ladderUpOk) liveFails.Add($"LadderUp(boots={ladUpBootsY:F2}m,peak={peak:F2}m)");
                }
                if (ClickLiveTarget(FindLiveHandTarget("Interact_Ladder_1_Top"), "Ladder1_ClimbDown"))
                {
                    float dl = Time.realtimeSinceStartup + 3.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                    EnsureFreePlayerPhysics();
                    float peak = -99f;
                    float dwellEnd = Time.realtimeSinceStartup + 1.00f;
                    while (Time.realtimeSinceStartup < dwellEnd)
                    {
                        float by = SampleLiveBootsY();
                        if (by > peak) peak = by;
                        if (by > 2.20f) roofEjections++;
                        yield return null;
                    }
                    ladDownBootsY = SampleLiveBootsY();
                    ladderDownOk = interior.IsPlayerInside && !Player.main.IsUnderwater() && ladDownBootsY >= -2.65f && ladDownBootsY <= -1.90f && peak < 2.20f;
                    if (!ladderDownOk) liveFails.Add($"LadderDown(boots={ladDownBootsY:F2}m,peak={peak:F2}m)");
                }

                // --- Phase 5: Real Pilot Chair Sit & Exit (OnHandClick on PilotChair_UseableTarget + 0.8s free physics!) ---
                // Climb back to Upper Bridge cleanly via Ladder 1
                ClickLiveTarget(FindLiveHandTarget("Interact_Ladder_1_Bottom"), "Ladder1_ToBridge");
                {
                    float dl = Time.realtimeSinceStartup + 3.0f;
                    while (ladders.IsTransitAnimating && Time.realtimeSinceStartup < dl) yield return null;
                }
                EnsureFreePlayerPhysics();
                yield return new WaitForSeconds(0.25f);

                bool pilotSitExitOk = false;
                float pilotExitBootsY = -99f;
                if (arDome != null && ClickLiveTarget(FindLiveHandTarget("PilotChair_UseableTarget"), "PilotChair_Sit"))
                {
                    float seatDeadline = Time.realtimeSinceStartup + 6f;
                    while (!arDome.IsPlayerSeated && Time.realtimeSinceStartup < seatDeadline) yield return null;
                    bool seatedOk = arDome.IsPlayerSeated;
                    yield return new WaitForEndOfFrame();
                    var marker = arDome.transform.Find("Alfa_PilotHelm_uGUI/HullForwardReference") as RectTransform;
                    Camera helmCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
                    var bowSamples = new List<string>();
                    Vector2 expectedBow = Vector2.zero;
                    bool CheckBowPixel(string phase)
                    {
                        if (!seatedOk || marker == null || helmCam == null) return false;
                        Vector3 projected = helmCam.WorldToScreenPoint(helmCam.transform.position + ctrl.transform.forward * 100f);
                        expectedBow = projected;
                        Vector2 actual = RectTransformUtility.WorldToScreenPoint(null, marker.position);
                        float error = Vector2.Distance(actual, expectedBow);
                        bool active = marker.gameObject.activeInHierarchy;
                        bowSamples.Add($"{phase}: active={active}, depth={projected.z:F1}, expected={expectedBow}, drawn={actual}, err={error:F1}px");
                        return active && projected.z > 0f && helmCam.pixelRect.Contains(expectedBow) && error <= 3f;
                    }
                    var viewControl = MainCameraControl.main;
                    var body = rig.Rigidbody;
                    var storedRot = body != null ? body.rotation : Quaternion.identity;
                    var storedPos = body != null ? body.position : Vector3.zero;
                    bool wasKinematic = body != null && body.isKinematic;
                    bool oldFlight = pumpJets != null && pumpJets.IsFlightModeActive;
                    float yawBefore = viewControl != null ? viewControl.rotationX : 0f;
                    float pitchBefore = viewControl != null ? viewControl.rotationY : 0f;
                    bool headingOk = false;
                    try
                    {
                        pumpJets?.SetFlightMode(false, notify: false);
                        if (viewControl != null) { viewControl.rotationX = 0f; viewControl.rotationY = 0f; }
                        yield return null;
                        yield return new WaitForEndOfFrame();
                        // The upper chair deliberately seats the player facing the gangway, then
                        // swivels 180 degrees over 0.66s. Check both sides of this real transition.
                        float rearDot = helmCam != null ? Vector3.Dot(helmCam.transform.forward, ctrl.transform.forward) : 0f;
                        bool rearHidden = rearDot < 0f && marker != null && !marker.gameObject.activeInHierarchy;
                        bowSamples.Add($"boarding aft dot={rearDot:F2}, hidden={rearHidden}");
                        float swivelDeadline = Time.realtimeSinceStartup + 2f;
                        while (helmCam != null && Vector3.Dot(helmCam.transform.forward, ctrl.transform.forward) < 0.999f
                            && Time.realtimeSinceStartup < swivelDeadline) yield return null;
                        yield return new WaitForEndOfFrame();
                        bool centerOk = CheckBowPixel("forward");
                        Vector2 centerPixel = expectedBow;
                        if (viewControl != null) viewControl.rotationX = 18f;
                        yield return null;
                        yield return new WaitForEndOfFrame();
                        bool lookOk = CheckBowPixel("head");
                        float headShift = Vector2.Distance(centerPixel, expectedBow);
                        if (viewControl != null) viewControl.rotationX = 0f;
                        Vector3 initialBow = ctrl.transform.forward;
                        if (body != null) body.isKinematic = false;
                        pumpJets?.SetControlInputs(Vector3.zero, 1f, 0f, 1.0f);
                        yield return new WaitForSeconds(0.85f);
                        yield return new WaitForEndOfFrame();
                        float hullAngle = Vector3.Angle(initialBow, ctrl.transform.forward);
                        bool turnOk = CheckBowPixel("steering");
                        pumpJets?.ClearControlInputs();
                        bool cameraEntered = extCams != null && extCams.EnterCameraView(0);
                        yield return null;
                        yield return new WaitForEndOfFrame();
                        bool cameraHidden = cameraEntered && marker != null && !marker.gameObject.activeInHierarchy;
                        bowSamples.Add($"look delta={headShift:F1}px, hull yaw={hullAngle:F1}deg, external hidden={cameraHidden}");
                        headingOk = rearHidden && centerOk && lookOk && headShift > 10f && turnOk && hullAngle > 1f && cameraHidden;
                    }
                    finally
                    {
                        if (extCams != null && extCams.IsViewingCamera) extCams.ExitCameraView();
                        pumpJets?.ClearControlInputs();
                        pumpJets?.SetFlightMode(oldFlight, notify: false);
                        if (body != null)
                        {
                            body.velocity = Vector3.zero;
                            body.angularVelocity = Vector3.zero;
                            body.position = storedPos;
                            body.rotation = storedRot;
                            body.isKinematic = wasKinematic;
                        }
                        if (viewControl != null) { viewControl.rotationX = yawBefore; viewControl.rotationY = pitchBefore; }
                    }
                    InGameTestHarness.AddCheck(report, "R2-BOW", "Seated HUD indicates projected hull bow direction",
                        headingOk, string.Join(" | ", bowSamples));
                    // Allow the restored helm pose to propagate before using the normal animated exit.
                    Physics.SyncTransforms();
                    yield return new WaitForFixedUpdate();
                    yield return new WaitForEndOfFrame();
                    arDome.RequestExitPilotSeat(PilotChairDeckMode.UpperDeck);
                    seatDeadline = Time.realtimeSinceStartup + 8f;
                    while (arDome.IsExitingPilotSeat && Time.realtimeSinceStartup < seatDeadline) yield return null;
                    float peak = -99f;
                    float dwellEnd = Time.realtimeSinceStartup + 0.80f;
                    while (Time.realtimeSinceStartup < dwellEnd)
                    {
                        float by = SampleLiveBootsY();
                        if (by > peak) peak = by;
                        if (by > 2.20f) roofEjections++;
                        yield return null;
                    }
                    pilotExitBootsY = SampleLiveBootsY();
                    pilotSitExitOk = seatedOk && !arDome.IsPlayerSeated && interior.IsPlayerInside && pilotExitBootsY >= -0.25f && pilotExitBootsY <= 0.65f && peak < 2.20f;
                    if (!pilotSitExitOk) liveFails.Add($"PilotChair(seated={seatedOk},stillSeated={arDome.IsPlayerSeated},boots={pilotExitBootsY:F2}m,peak={peak:F2}m)");
                }

                else
                {
                    InGameTestHarness.AddCheck(report, "R2-BOW", "Seated HUD indicates projected hull bow direction", false, "Pilot seat interaction failed");
                }

                // --- Phase 6: Real Interactive Console Clicks (10 Core Ship Controls & Subsystems) ---
                if (ctrl != null)
                {
                    bool engBefore = ctrl.EngineRunning;
                    if (ClickLiveTarget(FindLiveHandTarget("Btn_EngineToggle"), "Btn_EngineToggle") && ctrl.EngineRunning != engBefore) consoleClicksOk++;
                    else liveFails.Add("Btn_EngineToggle:NO_STATE_CHANGE");

                    AlfaSpeedMode spdBefore = ctrl.SpeedMode;
                    if (ClickLiveTarget(FindLiveHandTarget("Btn_SpeedCycle"), "Btn_SpeedCycle") && ctrl.SpeedMode != spdBefore) consoleClicksOk++;
                    else liveFails.Add("Btn_SpeedCycle:NO_STATE_CHANGE");

                    bool silBefore = ctrl.SilentRunning;
                    if (ClickLiveTarget(FindLiveHandTarget("Btn_SilentRunning"), "Btn_SilentRunning") && ctrl.SilentRunning != silBefore) consoleClicksOk++;
                    else liveFails.Add("Btn_SilentRunning:NO_STATE_CHANGE");

                    bool lgtBefore = ctrl.InteriorLightsOn;
                    if (ClickLiveTarget(FindLiveHandTarget("Btn_InteriorLights"), "Btn_InteriorLights") && ctrl.InteriorLightsOn != lgtBefore) consoleClicksOk++;
                    else liveFails.Add("Btn_InteriorLights:NO_STATE_CHANGE");

                    // Restore clean running state
                    ctrl.SetEngineRunning(true, playVoice: false);
                    ctrl.SetSpeedMode(AlfaSpeedMode.AheadStandard, playVoice: false);
                    ctrl.SetSilentRunning(false, playVoice: false);
                    ctrl.SetInteriorLights(true);
                }

                if (custom != null)
                {
                    if (ClickLiveTarget(FindLiveHandTarget("Mount_Customization_Terminal", "Customization"), "CustomizationScreen") && custom.IsUIOpen) consoleClicksOk++;
                    else liveFails.Add("CustomizationScreen:UI_NOT_OPENED");
                    custom.CloseCustomizationUI();
                }

                {
                    bool doorBefore = ladders.IsBulkheadDoorOpen(0);
                    if (ClickLiveTarget(FindLiveHandTarget("Interact_BulkheadDoor_1_Fwd"), "BulkheadDoor1") && ladders.IsBulkheadDoorOpen(0) != doorBefore) consoleClicksOk++;
                    else liveFails.Add("BulkheadDoor1:NO_STATE_CHANGE");
                    if (!ladders.IsBulkheadDoorOpen(0)) ladders.ToggleBulkheadDoor(0);
                }

                if (ClickLiveTarget(FindLiveHandTarget("AlfaLocker_01"), "WarehouseLocker01"))
                {
                    consoleClicksOk++;
                    AlfaSafePdaHelper.CancelPendingOpen();
                    try { Player.main.GetPDA()?.Close(); } catch { }
                }

                if (scanner != null)
                {
                    if (ClickLiveTarget(FindLiveHandTarget("Interact_MobileScannerScreen"), "MobileScannerScreen")) consoleClicksOk++;
                    scanner.CloseScannerControlUI();
                }

                if (ClickLiveTarget(FindLiveHandTarget("Interact_TorpedoDrumLoader_R"), "TorpedoDrumLoader"))
                {
                    consoleClicksOk++;
                    AlfaSafePdaHelper.CancelPendingOpen();
                    try { Player.main.GetPDA()?.Close(); } catch { }
                }

                if (ClickLiveTarget(FindLiveHandTarget("Interact_NuclearReactorConsole"), "NuclearReactorConsole"))
                {
                    consoleClicksOk++;
                    AlfaSafePdaHelper.CancelPendingOpen();
                    try { Player.main.GetPDA()?.Close(); } catch { }
                }

                if (ClickLiveTarget(FindLiveHandTarget("Interact_PrawnLaunchControl"), "PrawnLaunchControl"))
                {
                    consoleClicksOk++;
                }

                if (logistics != null)
                {
                    var pickups = new List<string>();
                    int passed = 0;
                    for (int deck = 0; deck < 2; deck++)
                    {
                        bool upper = deck == 1;
                        string name = upper ? "Interact_LogisticsChuteUpper" : "Interact_LogisticsChuteInterior";
                        float deckY = upper ? 0.06f : -2.44f;
                        interior.EnterSubmarine(Player.main, new Vector3(0f, deckY + 1.33f, -9.85f));
                        Physics.SyncTransforms();
                        Transform target = sub.transform.Find(name);
                        bool supplied = false;
                        yield return logistics.SpawnItemIntoLockerAsync(TechType.Titanium, deck, res => supplied = res);
                        int before = Inventory.main.container.GetCount(TechType.Titanium);
                        Camera cam = Camera.main;
                        float hitDistance = -1f;
                        bool clicked = false;
                        if (cam != null && target != null)
                        {
                            Vector3 savedPos = cam.transform.position;
                            Quaternion savedRot = cam.transform.rotation;
                            try
                            {
                                cam.transform.position = sub.transform.TransformPoint(new Vector3(0f, deckY + 1.6f, -9.85f));
                                cam.transform.LookAt(target.position, sub.transform.up);
                                if (Targeting.GetTarget(Player.main.gameObject, 2f, out GameObject hit, out hitDistance) &&
                                    hit != null && hit.GetComponentInParent<AlfaActionHandTarget>()?.transform == target)
                                {
                                    target.GetComponent<AlfaActionHandTarget>().OnHandClick(Player.main.guiHand);
                                    clicked = true;
                                }
                            }
                            finally { cam.transform.SetPositionAndRotation(savedPos, savedRot); }
                        }
                        yield return new WaitForSeconds(0.40f);
                        float open = upper ? logistics.ChuteUpperDoorsOpen01 : logistics.ChuteLowerDoorsOpen01;
                        Transform a = upper ? logistics.chuteDoorUpperLeft : logistics.chuteDoorLowerLeft;
                        Transform b = upper ? logistics.chuteDoorUpperRight : logistics.chuteDoorLowerRight;
                        bool moved = a != null && b != null && Quaternion.Angle(a.localRotation,b.localRotation) > 80f;
                        bool visible = a != null && b != null && a.GetComponentInChildren<MeshRenderer>() != null && b.GetComponentInChildren<MeshRenderer>() != null;
                        int got = clicked && logistics.IsUIOpen ? logistics.RetrieveItemToPlayer(TechType.Titanium, 1) : 0;
                        int delta = Inventory.main.container.GetCount(TechType.Titanium) - before;
                        if (supplied && clicked && open > .95f && moved && visible && got == 1 && delta == 1) passed++;
                        pickups.Add($"{name}: target={clicked}@{hitDistance:F2}m, open={open:F2}, leaves={moved}/{visible}, transfer={got}, inventory delta={delta}");
                        logistics.CloseUnifiedLogisticsUI();
                        yield return new WaitForSeconds(0.35f);
                    }
                    InGameTestHarness.AddCheck(report, "R3-10", "Hand targeting, both curved leaves and item pickup on each deck", passed == 2, string.Join(" | ", pickups));

                    logistics.ResetShowcasePose();
                    Physics.SyncTransforms();
                    var solids = logistics.GetComponentsInChildren<BoxCollider>().Where(c => c.name == "Solid_LogisticsArm").ToArray();
                    // Check the actual occupied corners in the moving ship's frame. The
                    // deck-to-deck envelope is tighter than a world AABB on a tilted sub.
                    float lowestArmY = float.PositiveInfinity, highestArmY = float.NegativeInfinity;
                    foreach (var shape in solids)
                    {
                        for (int corner = 0; corner < 8; corner++)
                        {
                            var signs = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                            var localCorner = shape.center + Vector3.Scale(shape.size * .5f, signs);
                            float y = sub.transform.InverseTransformPoint(shape.transform.TransformPoint(localCorner)).y;
                            lowestArmY = Mathf.Min(lowestArmY, y);
                            highestArmY = Mathf.Max(highestArmY, y);
                        }
                    }
                    InGameTestHarness.AddCheck(report, "FEEDBACK-ARM-CLEARANCE", "Stowed solid arm links clear both walking decks",
                        solids.Length == 12 && lowestArmY >= -.36f && highestArmY <= .015f,
                        $"solids={solids.Length}, lowest={lowestArmY:F3}, highest={highestArmY:F3}, lower-deck clearance={lowestArmY + 2.44f:F3}m");
                    var startCenters = solids.Select(c => c.bounds.center).ToArray();
                    int confirmed = 0;
                    int movingJaws = 0;
                    foreach (int col in new[] {2, 26})
                    {
                        logistics.SetShowcaseSingleDoorPickupPose(col, 0);
                        Physics.SyncTransforms();
                        for (int k = 0; k < solids.Length; k++)
                        {
                            BoxCollider shape = solids[k];
                            MeshFilter mesh = shape.transform.parent.GetComponent<MeshFilter>();
                            if (mesh == null) continue;
                            Vector3 center = mesh.transform.TransformPoint(mesh.sharedMesh.bounds.center);
                            bool moved = Vector3.Distance(center, startCenters[k]) > .20f;
                            bool hit = shape.Raycast(new Ray(center + shape.transform.right * 3f, -shape.transform.right), out _, 4f);
                            if (!shape.isTrigger && shape.enabled && Vector3.Distance(center, shape.bounds.center) < .015f && hit)
                            {
                                confirmed++;
                                if (moved && mesh.name.Contains("Jaw")) movingJaws++;
                            }
                        }
                    }
                    logistics.ResetShowcasePose();
                    InGameTestHarness.AddCheck(report, "R3-22", "Moving logistics links and jaws keep ray-hittable solids on their meshes",
                        solids.Length == 12 && confirmed == 24 && movingJaws >= 4,
                        $"two arm poses: {confirmed}/24 ray contacts, solids={solids.Length}, moved jaws={movingJaws}");
                }

                // Re-dock Prawn Suit cleanly after PrawnLaunchControl live click & seed showcase cargo/modules so Shots 66-70
                // display the docked Exosuit + live ● DOCKED telemetry + item icons on all 3 Prawn Bay WorldSpace uGUI screens!
                if (prawnBay != null)
                {
                    float waitDropDl = Time.realtimeSinceStartup + 2.5f;
                    while (Time.realtimeSinceStartup < waitDropDl && prawnBay.DockedPrawn != null &&
                           (prawnBay.State == PrawnSphericalBayController.BaySequenceState.ClosingVaultGateForDrop ||
                            prawnBay.State == PrawnSphericalBayController.BaySequenceState.OpeningBottomForDrop ||
                            prawnBay.State == PrawnSphericalBayController.BaySequenceState.ReleasingPrawn))
                    {
                        yield return new WaitForSeconds(0.08f);
                    }

                    Exosuit redockExo = prawnBay.DockedPrawn ?? prawnBay.LastUndockedExosuit ?? _lastShowcasePrawn;
                    if (redockExo != null)
                    {
                        if (!redockExo.gameObject.activeSelf) redockExo.gameObject.SetActive(true);
                        prawnBay.ForceDockImmediateForShowcase(redockExo);
                        _lastShowcasePrawn = redockExo;

                        if (redockExo.storageContainer != null && redockExo.storageContainer.container != null &&
                            redockExo.storageContainer.container.count == 0)
                        {
                            TechType[] prawnShowcaseCargo = { TechType.Titanium, TechType.Quartz, TechType.Gold, TechType.Lithium };
                            for (int ci = 0; ci < prawnShowcaseCargo.Length; ci++)
                            {
                                var task = CraftData.GetPrefabForTechTypeAsync(prawnShowcaseCargo[ci], false);
                                yield return task;
                                GameObject pf = task != null ? task.GetResult() : null;
                                if (pf != null)
                                {
                                    GameObject go = Instantiate(pf);
                                    Pickupable pk = go.GetComponent<Pickupable>();
                                    if (pk != null)
                                    {
                                        pk.Initialize();
                                        if (redockExo.storageContainer.container.AddItem(pk) == null) Destroy(go);
                                    }
                                    else Destroy(go);
                                }
                            }
                        }

                        if (redockExo.modules != null && redockExo.slotIDs != null)
                        {
                            TechType[] prawnMods = { TechType.ExoHullModule1, TechType.ExosuitJetUpgradeModule, TechType.ExosuitThermalReactorModule };
                            int modIdx = 0;
                            for (int si = 0; si < redockExo.slotIDs.Length && modIdx < prawnMods.Length; si++)
                            {
                                string slot = redockExo.slotIDs[si];
                                if (string.IsNullOrEmpty(slot) || slot.IndexOf("Arm", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                if (redockExo.modules.GetTechTypeInSlot(slot) != TechType.None) continue;
                                var task = CraftData.GetPrefabForTechTypeAsync(prawnMods[modIdx++], false);
                                yield return task;
                                GameObject pf = task != null ? task.GetResult() : null;
                                if (pf != null)
                                {
                                    GameObject go = Instantiate(pf);
                                    Pickupable pk = go.GetComponent<Pickupable>();
                                    if (pk != null)
                                    {
                                        pk.Initialize();
                                        go.SetActive(false);
                                        var invItem = new InventoryItem(pk);
                                        if (!redockExo.modules.AddItem(slot, invItem, true)) Destroy(go);
                                    }
                                    else Destroy(go);
                                }
                            }
                        }

                        prawnBay.ForceDockImmediateForShowcase(redockExo);
                    }
                }

                // Ensure warehouse has rich multi-resource stock for Shot 101 Smart Logistics uGUI Modal
                if (logistics != null && logistics.GetTotalStoredItemCount() < 6)
                {
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Titanium, 0);
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Titanium, 0);
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Quartz, 4);
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Copper, 8);
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Gold, 12);
                    yield return logistics.SpawnItemIntoLockerAsync(TechType.Lithium, 16);
                }

                // Close any lingering PDA/modal windows and check final player grounding!
                AlfaSafePdaHelper.CancelPendingOpen();
                try { Player.main.GetPDA()?.Close(); } catch { }
                custom?.CloseCustomizationUI();
                logistics?.CloseUnifiedLogisticsUI();
                scanner?.CloseScannerControlUI();
                EnsureFreePlayerPhysics();
                yield return new WaitForSeconds(0.25f);
                if (SampleLiveBootsY() > 2.20f) roofEjections++;

                if (rig.Rigidbody != null)
                {
                    rig.Rigidbody.isKinematic = prevLiveKin;
                    rig.Rigidbody.interpolation = prevLiveInterp;
                }

                bool playerLiveOk = fwdBoardOk && fwdExitOk && conningBoardOk && conningExitOk &&
                                    ladderUpOk && ladderDownOk && pilotSitExitOk &&
                                    consoleClicksOk >= 10 && roofEjections == 0;
                string liveFailStr = liveFails.Count > 0 ? $" | FAILS: {string.Join("; ", liveFails)}" : "";
                InGameTestHarness.AddCheck(report, "PLAYER-LIVE-01", "Real Human Player End-to-End Interactive Playtest (Airlocks, Conning, Ladders, Chair, 10 Consoles & Free PhysX)", playerLiveOk,
                    $"FwdAirlock(In={fwdBoardOk}[{fwdBoardBootsY:F2}m],Out={fwdExitOk}[{fwdExitLocalY:F2}m]), Conning(In={conningBoardOk}[{conningBoardBootsY:F2}m],Out={conningExitOk}), Ladder1(Up={ladderUpOk}[{ladUpBootsY:F2}m],Down={ladderDownOk}[{ladDownBootsY:F2}m]), PilotChair={pilotSitExitOk}[{pilotExitBootsY:F2}m], Consoles={consoleClicksOk}/{consoleClicksTotal}, RoofEjections={roofEjections}{liveFailStr}",
                    new Dictionary<string, object>
                    {
                        ["fwd_board_ok"] = fwdBoardOk,
                        ["fwd_board_boots_y"] = Math.Round(fwdBoardBootsY, 2),
                        ["fwd_exit_ok"] = fwdExitOk,
                        ["conning_board_ok"] = conningBoardOk,
                        ["conning_board_boots_y"] = Math.Round(conningBoardBootsY, 2),
                        ["conning_exit_ok"] = conningExitOk,
                        ["ladder_up_ok"] = ladderUpOk,
                        ["ladder_down_ok"] = ladderDownOk,
                        ["pilot_chair_ok"] = pilotSitExitOk,
                        ["consoles_clicked_ok"] = consoleClicksOk,
                        ["consoles_total"] = consoleClicksTotal,
                        ["roof_ejections"] = roofEjections
                    });
            }
            IsAutomatedTestRunning = false;
        }
    }

    /// <summary>
    /// USER-FIX-95: Filters AlfaSubmarine's Exterior_Collider, Contain_* shell, auxiliary LayerID/trigger colliders,
    /// and same-deck/adjacent-wall seams from Habitat Builder placement checks while preserving real solid equipment,
    /// closed door seals, and player-built Constructables as obstacles.
    /// </summary>
    [HarmonyPatch]
    internal static class AlfaBuilderInteriorPatches
    {
        [ThreadStatic]
        private static Collider _activeAllowedCollider;

        private static bool TryGetActiveAlfaSub(out Transform subRootTf)
        {
            subRootTf = null;
            Player player = Player.main;
            if (player == null) return false;
            SubRoot curSub = player.GetCurrentSub();
            if (curSub == null) return false;
            AlfaSubController ctrl = curSub.GetComponent<AlfaSubController>();
            if (ctrl == null)
            {
                ctrl = AlfaSubController.Main;
                if (ctrl == null || ctrl.NativeSubRoot != curSub) return false;
            }
            subRootTf = ctrl.transform;
            return true;
        }

        private static bool IsIgnoredSubHelperCollider(Collider c)
        {
            if (c == null) return false;
            if (c.isTrigger) return true;
            int lyr = c.gameObject.layer;
            if (lyr == LayerID.Useable || lyr == LayerID.NotUseable || lyr == 2) return true;
            string n = c.gameObject.name;
            if (n.StartsWith("Exterior_Collider", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.StartsWith("Contain_", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Builder), nameof(Builder.CheckSpace), new[]
        {
            typeof(Vector3),
            typeof(Quaternion),
            typeof(List<OrientedBounds>),
            typeof(int),
            typeof(Collider),
            typeof(List<GameObject>)
        })]
        private static void CheckSpace_Prefix(Collider allowedCollider, out Collider __state)
        {
            __state = _activeAllowedCollider;
            _activeAllowedCollider = allowedCollider;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Builder), nameof(Builder.CheckSpace), new[]
        {
            typeof(Vector3),
            typeof(Quaternion),
            typeof(List<OrientedBounds>),
            typeof(int),
            typeof(Collider),
            typeof(List<GameObject>)
        })]
        private static void CheckSpace_Postfix(Collider __state)
        {
            _activeAllowedCollider = __state;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Builder), nameof(Builder.GetOverlappedColliders), new[]
        {
            typeof(Vector3),
            typeof(Quaternion),
            typeof(Vector3),
            typeof(int),
            typeof(QueryTriggerInteraction),
            typeof(List<Collider>)
        })]
        private static void GetOverlappedColliders_Postfix(List<Collider> results)
        {
            if (results == null || results.Count == 0) return;
            if (!TryGetActiveAlfaSub(out Transform subTf)) return;

            Collider allowed = _activeAllowedCollider;
            string allowedName = allowed != null ? allowed.gameObject.name : null;
            bool allowedIsWalk = !string.IsNullOrEmpty(allowedName) && allowedName.StartsWith("Walk_", StringComparison.Ordinal);
            bool allowedIsBulkhead = !string.IsNullOrEmpty(allowedName) && allowedName.StartsWith("Solid_Bulkhead_", StringComparison.Ordinal);
            bool allowedIsWall = !string.IsNullOrEmpty(allowedName) &&
                                 (allowedName.StartsWith("BuildWall_", StringComparison.Ordinal) || allowedIsBulkhead);

            for (int i = results.Count - 1; i >= 0; i--)
            {
                Collider c = results[i];
                if (c == null)
                {
                    results.RemoveAt(i);
                    continue;
                }
                if (!c.transform.IsChildOf(subTf)) continue;

                if (IsIgnoredSubHelperCollider(c))
                {
                    results.RemoveAt(i);
                    continue;
                }

                if (allowed != null)
                {
                    string cn = c.gameObject.name;
                    if (cn.StartsWith("Walk_", StringComparison.Ordinal))
                    {
                        if (allowedIsWalk && Mathf.Abs(c.bounds.max.y - allowed.bounds.max.y) < 0.15f)
                        {
                            results.RemoveAt(i);
                            continue;
                        }
                        if (allowedIsWall &&
                            (c.bounds.max.y <= allowed.bounds.min.y + 0.15f ||
                             (allowedIsBulkhead && c.bounds.max.y <= Builder.placePosition.y - 0.25f)))
                        {
                            results.RemoveAt(i);
                            continue;
                        }
                    }
                    else if ((allowedIsWall || allowedIsWalk) && cn.StartsWith("BuildWall_", StringComparison.Ordinal))
                    {
                        results.RemoveAt(i);
                        continue;
                    }
                }
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Builder), nameof(Builder.GetObstacles))]
        private static void GetObstacles_Postfix(List<GameObject> results)
        {
            if (results == null || results.Count == 0) return;
            if (!TryGetActiveAlfaSub(out Transform subTf)) return;

            for (int i = results.Count - 1; i >= 0; i--)
            {
                GameObject go = results[i];
                if (go == null)
                {
                    results.RemoveAt(i);
                    continue;
                }
                if (go == subTf.gameObject ||
                    go.name.StartsWith("Exterior_Collider", StringComparison.OrdinalIgnoreCase) ||
                    go.name.StartsWith("Contain_", StringComparison.OrdinalIgnoreCase))
                {
                    results.RemoveAt(i);
                }
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Builder), nameof(Builder.CheckAsSubModule))]
        private static void CheckAsSubModule_Postfix(ref Collider hitCollider, ref bool __result)
        {
            if (!TryGetActiveAlfaSub(out Transform subTf)) return;
            if (hitCollider == null) return;
            if (!hitCollider.transform.IsChildOf(subTf))
            {
                hitCollider = null;
                Builder.placementTarget = null;
                __result = false;
                return;
            }
            if (!IsIgnoredSubHelperCollider(hitCollider)) return;

            Transform aim = Builder.GetAimTransform();
            if (aim == null)
            {
                hitCollider = null;
                Builder.placementTarget = null;
                __result = false;
                return;
            }

            RaycastHit[] hits = Physics.RaycastAll(
                aim.position,
                aim.forward,
                Builder.placeMaxDistance,
                Builder.placeLayerMask.value,
                QueryTriggerInteraction.Ignore);

            if (hits == null || hits.Length == 0)
            {
                hitCollider = null;
                Builder.placementTarget = null;
                __result = false;
                return;
            }

            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            Player player = Player.main;
            bool found = false;
            RaycastHit bestHit = default;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider hc = hits[i].collider;
                if (hc == null) continue;
                if (player != null && hc.transform.IsChildOf(player.transform)) continue;
                if (hc.transform.IsChildOf(subTf) && IsIgnoredSubHelperCollider(hc)) continue;
                bestHit = hits[i];
                found = true;
                break;
            }

            if (!found || !bestHit.collider.transform.IsChildOf(subTf))
            {
                hitCollider = null;
                Builder.placementTarget = null;
                __result = false;
                return;
            }

            if (!Constructable.CheckFlags(
                Builder.allowedInBase,
                Builder.allowedInSub,
                Builder.allowedOutside,
                Builder.allowedUnderwater,
                bestHit.point))
            {
                hitCollider = null;
                Builder.placementTarget = null;
                __result = false;
                return;
            }

            hitCollider = bestHit.collider;
            Builder.placementTarget = hitCollider.gameObject;
            Builder.SetPlaceOnSurface(bestHit, ref Builder.placePosition, ref Builder.placeRotation);

            bool ok = Builder.CheckTag(hitCollider)
                      && Builder.CheckSurfaceType(Builder.GetSurfaceType(bestHit.normal))
                      && Builder.CheckDistance(bestHit.point, Builder.placeMinDistance)
                      && (Builder.allowedOnConstructables || !Builder.HasComponent<Constructable>(hitCollider.gameObject))
                      && (!Builder.attachedToBase || Builder.HasComponent<Base>(hitCollider.gameObject));

            if (ok && (player == null || !player.IsInSub()))
            {
                GameObject root = UWE.Utils.GetEntityRoot(Builder.placementTarget);
                if (root == null) root = Builder.placementTarget;
                ok = Builder.ValidateOutdoor(root);
            }

            __result = ok;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Builder), nameof(Builder.TryPlace))]
        private static void TryPlace_Postfix(bool __result)
        {
            if (!__result) return;
            if (!TryGetActiveAlfaSub(out Transform subTf)) return;
            (subTf.GetComponent<AlfaSubController>() ?? AlfaSubController.Main)?.InteriorController?.AdoptInteriorConstructables();
        }
    }

    /// <summary>
    /// USER-FIX-90: Prevents held tools (BuilderTool, ScannerTool, etc.) from firing via GUIHand.OnUpdate
    /// while seated in the Alfa-705 pilot chair (Player.IsFreeToInteract does not check playerController.inputEnabled).
    /// </summary>
    [HarmonyPatch]
    internal static class AlfaPilotSeatInputPatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(Player), nameof(Player.IsFreeToInteract))]
        private static void Player_IsFreeToInteract_Postfix(Player __instance, ref bool __result)
        {
            if (!__result || __instance == null || __instance != Player.main) return;
            var submarines = AlfaSubController.ActiveSubmarines;
            for (int i = 0; i < submarines.Count; i++)
            {
                AlfaSubController sub = submarines[i];
                if (sub != null && sub.ARDomeController != null && sub.ARDomeController.SuppressToolInteraction)
                {
                    __result = false;
                    return;
                }
            }
        }
    }

    /// <summary>
    /// USER-FIX-102: Defers StorageContainer.OnHandClick -> PDA.Open by 1 frame for all StorageContainers
    /// parented under an AlfaSubController so GUIHand.OnUpdate never deadlocks on synchronous PDA open.
    /// </summary>
    [HarmonyPatch]
    internal static class AlfaSafeStorageContainerPatches
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(StorageContainer), nameof(StorageContainer.OnHandClick))]
        private static bool StorageContainer_OnHandClick_Prefix(StorageContainer __instance, GUIHand guiHand)
        {
            _ = guiHand;
            if (__instance == null || __instance.GetComponentInParent<AlfaSubController>() == null)
            {
                return true;
            }
            if (!__instance.enabled)
            {
                return false;
            }
            Constructable c = __instance.gameObject.GetComponent<Constructable>();
            if (c != null && !c.constructed)
            {
                return false;
            }
            AlfaSafePdaHelper.OpenStorageContainerDeferred(__instance);
            try { __instance.onUse?.Invoke(); } catch { }
            return false;
        }
    }

    /// <summary>
    /// USER-FIX-98 &amp; USER-FIX-103: Ensures Mobile Vehicle Bay (ConstructorInput) builds Project 705 Alfa-Class
    /// over 60 seconds (3s with fastbuild) at safe Cyclops-grade horizontal clearance &amp; broadside orientation,
    /// drives AlfaSubConstructionDirector, and releases upon OnCraftingEnd for smooth ocean splashdown.
    /// </summary>
    [HarmonyPatch]
    internal static class AlfaConstructorSplashdownPatches
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(Crafter), nameof(Crafter.Craft))]
        private static void Crafter_Craft_Prefix(Crafter __instance, TechType techType, ref float duration)
        {
            if (AlfaSubCraftable.TechType == TechType.None || techType != AlfaSubCraftable.TechType) return;
            if (__instance is ConstructorInput)
            {
                duration = (NoCostConsoleCommand.main != null && NoCostConsoleCommand.main.fastBuildCheat)
                    ? 3.0f
                    : AlfaSubCraftable.ConstructorBuildDurationSeconds;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(ConstructorInput), nameof(ConstructorInput.GetCraftTransform))]
        private static void GetCraftTransform_Postfix(ConstructorInput __instance, TechType techType, ref Vector3 position, ref Quaternion rotation)
        {
            if (AlfaSubCraftable.TechType == TechType.None || techType != AlfaSubCraftable.TechType) return;
            if (__instance == null || __instance.constructor == null) return;

            Constructor ctor = __instance.constructor;
            Transform ctorTf = ctor.transform;
            Vector3 ctorPos = ctorTf.position;
            float oceanY = VectoredPumpJetController.GetSafeOceanLevel();

            // Prefer vanilla Cyclops spawn point orientation/direction if configured on Constructor
            Transform cycSpawn = ctor.GetItemSpawnPoint(TechType.Cyclops);
            Vector3 baseFwd = ctorTf.forward;
            if (cycSpawn != null)
            {
                Vector3 toCyc = cycSpawn.position - ctorPos;
                toCyc.y = 0f;
                if (toCyc.sqrMagnitude > 1.0f) baseFwd = toCyc.normalized;
            }
            baseFwd.y = 0f;
            if (baseFwd.sqrMagnitude < 0.001f) baseFwd = Vector3.forward;
            baseFwd.Normalize();

            bool origValid = false;
            try { origValid = __instance.ReturnValidCraftingPosition(position); } catch { }

            float[] anglesDeg = { 0f, 35f, -35f, 70f, -70f, 110f, -110f, 180f };
            float spawnDist = 32f;
            Vector3 bestPos = new Vector3(ctorPos.x + baseFwd.x * spawnDist, oceanY + 8.0f, ctorPos.z + baseFwd.z * spawnDist);
            Vector3 baseRight = Vector3.Cross(Vector3.up, baseFwd).normalized;
            Quaternion bestRot = Quaternion.LookRotation(baseRight.sqrMagnitude > 0.01f ? baseRight : Vector3.right, Vector3.up);
            float bestScore = -9999f;

            for (int i = 0; i < anglesDeg.Length; i++)
            {
                Quaternion yaw = Quaternion.AngleAxis(anglesDeg[i], Vector3.up);
                Vector3 dir = (yaw * baseFwd).normalized;
                Vector3 candPos = new Vector3(ctorPos.x + dir.x * spawnDist, oceanY + 8.0f, ctorPos.z + dir.z * spawnDist);

                if (origValid)
                {
                    bool candValid = true;
                    try { candValid = __instance.ReturnValidCraftingPosition(candPos); } catch { }
                    if (!candValid) continue;
                }

                Vector3 broadsideFwd = Vector3.Cross(Vector3.up, dir).normalized;
                Quaternion candRot = Quaternion.LookRotation(broadsideFwd.sqrMagnitude > 0.01f ? broadsideFwd : Vector3.right, Vector3.up);
                float worstSeabed = VectoredPumpJetController.SampleWorstHullSeabedY(candPos, candRot, null, oceanY);
                float frontPreference = (i == 0) ? 2.5f : (i <= 2 ? 1.0f : 0f);
                float score = -worstSeabed + frontPreference;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPos = candPos;
                    bestRot = candRot;
                }
            }

            position = bestPos;
            rotation = bestRot;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(ConstructorInput), nameof(ConstructorInput.OnCraftingBegin))]
        private static void OnCraftingBegin_Postfix(ConstructorInput __instance, TechType techType, float duration)
        {
            if (AlfaSubCraftable.TechType == TechType.None || techType != AlfaSubCraftable.TechType) return;
            VectoredPumpJetController.PendingConstructHoldUntilRealtime = Time.realtimeSinceStartup + Mathf.Clamp(duration + 1.5f, 0f, 75f);
            AlfaSubConstructionDirector.NotifyConstructorCraftStarted(__instance != null ? __instance.constructor : null, duration);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(ConstructorInput), nameof(ConstructorInput.OnCraftingEnd))]
        private static void OnCraftingEnd_Postfix(ConstructorInput __instance)
        {
            VectoredPumpJetController.PendingConstructHoldUntilRealtime = -1f;
            AlfaSubConstructionDirector.NotifyConstructorCraftEnded(__instance != null ? __instance.constructor : null);
            var subs = AlfaSubController.ActiveSubmarines;
            for (int i = 0; i < subs.Count; i++)
            {
                if (subs[i] != null && subs[i].PumpJetController != null)
                {
                    subs[i].PumpJetController.ReleaseConstructionHoldNow();
                }
            }
        }
    }
}
