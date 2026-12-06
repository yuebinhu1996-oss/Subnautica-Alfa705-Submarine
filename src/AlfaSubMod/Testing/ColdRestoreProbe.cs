using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class ColdRestoreProbe
    {
        internal static string Phase => Environment.GetEnvironmentVariable("ALFA_COLD_PHASE");
        internal static bool Enabled => Phase == "save" || Phase == "load";
        internal static bool Equipped => Environment.GetEnvironmentVariable("ALFA_EQUIPPED_SAVE") == "1" && Enabled;
        internal static bool Extended => Environment.GetEnvironmentVariable("ALFA_PAIRED_EXTENDED") == "1" && Enabled;
        private static string Root
        {
            get
            {
                string suite = Environment.GetEnvironmentVariable("ALFA_COLD_SUITE");
                if (string.IsNullOrEmpty(suite)) suite = "AlfaColdProbe";
                if (!System.Text.RegularExpressions.Regex.IsMatch(suite, @"^AlfaColdProbe[A-Za-z0-9_]*$"))
                    throw new InvalidDataException("Invalid isolated save suite name.");
                return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), suite));
            }
        }
        private static string Store => Path.Combine(Root, "SavedGames");
        private static FieldInfo Field(Type t, string name) =>
            t.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic);

        internal static string IsolatedModSaveDirectory()
        {
            string temp = Path.GetFullPath(SaveLoadManager.GetTemporarySavePath());
            string allowed = Path.GetFullPath(Path.Combine(Root, "Cache")) + Path.DirectorySeparatorChar;
            if (!temp.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Mod save outside isolated temporary store.");
            return Path.Combine(temp, "AlfaSubMod");
        }

        internal static IEnumerator Enter()
        {
            if (!File.Exists(Path.Combine(Root, "isolated-run.marker")) ||
                File.Exists(Path.Combine(Path.GetDirectoryName(Application.dataPath), "steam_api64.dll")) &&
                Application.dataPath.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new InvalidOperationException("Cold probe requires a marked isolated game copy.");
            var storage = PlatformUtils.main.GetUserStorage();
            if (storage == null || storage.GetType().Name != "UserStoragePC")
                throw new InvalidOperationException("PC save backend unavailable");
            Directory.CreateDirectory(Store);
            Directory.CreateDirectory(Path.Combine(Root, "Cache"));
            if (Phase == "save" && Directory.GetFileSystemEntries(Store).Length != 0)
                throw new InvalidOperationException("Save probe requires an empty isolated store.");
            Field(storage.GetType(), "savePath").SetValue(storage, Store);
            Field(typeof(PlatformUtils), "_temporaryCachePath").SetValue(null, Path.Combine(Root, "Cache"));
            yield return SaveLoadManager.main.LoadSlotsAsync();
            if (Phase == "save")
            {
                uGUI_MainMenu.main.OnButtonCreative();
                yield break;
            }
            string slot = File.ReadAllText(Path.Combine(Root, "slot.txt")).Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(slot, @"^slot[0-9]+$") ||
                !Directory.Exists(Path.Combine(Store, slot))) throw new InvalidDataException("Unknown test slot");
            var info = SaveLoadManager.main.GetGameInfo(slot);
            yield return uGUI_MainMenu.main.LoadGameAsync(slot, info.session, info.changeSet, info.gameMode);
        }

        // Sample the first non-trigger ship surface from outside each side; unexpected restored
        // equipment colliders sticking through the hull change the measured contact distance.
        private static float[] ExteriorContacts(Transform ship)
        {
            Physics.SyncTransforms();
            var values = new System.Collections.Generic.List<float>();
            for (int z = -28; z <= 28; z += 4)
            for (int a = 0; a < 360; a += 30)
            {
                Vector3 normal = ship.rotation * (Quaternion.AngleAxis(a, Vector3.forward) * Vector3.up);
                Vector3 origin = ship.TransformPoint(new Vector3(0f, 0f, z)) + normal * 14f;
                float nearest = 28f;
                foreach (var hit in Physics.RaycastAll(origin, -normal, 28f, ~0, QueryTriggerInteraction.Ignore))
                    if (hit.collider.transform.IsChildOf(ship)) nearest = Mathf.Min(nearest, hit.distance);
                values.Add(nearest);
            }
            return values.ToArray();
        }

        internal static IEnumerator Save(GameObject ship, InGameTestReport report)
        {
            var manager = SaveLoadManager.main;
            if (!Path.GetFullPath(SaveLoadManager.GetTemporarySavePath()).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Temporary save is outside the isolate.");
            if (Environment.GetEnvironmentVariable("ALFA_CONTENT_PROBE") == "1")
            {
                var tube = ship.GetComponent<DecoyLauncherSystem>();
                var decoyTask = CraftData.GetPrefabForTechTypeAsync(TechType.CyclopsDecoy);
                yield return decoyTask;
                var decoy = UnityEngine.Object.Instantiate(decoyTask.GetResult()).GetComponent<Pickupable>();
                decoy.Pickup(false);
                bool fits = tube.DecoyTubeContainer.HasRoomFor(decoy) && tube.DecoyTubeContainer.AddItem(decoy) != null;
                InGameTestHarness.AddCheck(report, "DECOY-LOAD", "Real inventory decoy fits standard tube",
                    fits && tube.LoadedDecoyCount == 1, $"loaded={tube.LoadedDecoyCount}");
                var lockerTask = CraftData.GetPrefabForTechTypeAsync(TechType.SmallLocker);
                yield return lockerTask;
                var itemTask = CraftData.GetPrefabForTechTypeAsync(TechType.Battery);
                yield return itemTask;
                var root = ship.GetComponent<AlfaInteriorController>().InteriorConstructablesRoot;
                var locker = UnityEngine.Object.Instantiate(lockerTask.GetResult(), root);
                float lockerX = Environment.GetEnvironmentVariable("ALFA_LOCKER_BY_WALL") == "1" ? 2f : 0.6f;
                locker.transform.localPosition = new Vector3(lockerX, 0.5f, 6f);
                locker.SetActive(true);
                var build = locker.GetComponent<Constructable>();
                build.SetState(true, true);
                build.constructedAmount = 1f;
                var battery = UnityEngine.Object.Instantiate(itemTask.GetResult());
                battery.SetActive(true);
                var cell = battery.GetComponent<Battery>();
                cell.charge = 37f;
                var storage = locker.GetComponentInChildren<StorageContainer>(true);
                var pickup = battery.GetComponent<Pickupable>();
                pickup.Pickup(false);
                bool inserted = storage.container.AddItem(pickup) != null;
                var blueprint = UnityEngine.Object.Instantiate(lockerTask.GetResult(), root);
                blueprint.transform.localPosition = new Vector3(-1f, 0.5f, 5f);
                blueprint.SetActive(true);
                var incomplete = blueprint.GetComponent<Constructable>();
                incomplete.SetState(false);
                incomplete.constructedAmount = 0.42f;
                File.WriteAllText(Path.Combine(Root, "blueprint.txt"), blueprint.GetComponent<PrefabIdentifier>().Id);
                File.WriteAllText(Path.Combine(Root, "locker.txt"), locker.GetComponent<PrefabIdentifier>().Id);
                InGameTestHarness.AddCheck(report, "CONTENT-SEED", "Player locker holds partially charged battery", inserted, $"charge={cell.charge}");
                yield return null;
            }
            if (Equipped)
            {
                var suit = ship.GetComponent<PrawnSphericalBayController>().DockedPrawn;
                var prefab = CraftData.GetPrefabForTechTypeAsync(TechType.Battery);
                yield return prefab;
                var battery = UnityEngine.Object.Instantiate(prefab.GetResult()).GetComponent<Battery>();
                battery.charge = 23f;
                var pickup = battery.GetComponent<Pickupable>();
                pickup.Pickup(false);
                bool stored = suit && suit.storageContainer && suit.storageContainer.container.AddItem(pickup) != null;
                if (stored)
                    File.WriteAllText(Path.Combine(Root, "prawn-cargo.txt"), pickup.GetComponent<PrefabIdentifier>().Id);
                else
                    UnityEngine.Object.Destroy(pickup.gameObject);
                InGameTestHarness.AddCheck(report, "PRAWN-CARGO-SEED", "Docked Prawn holds identifiable battery at 23 charge",
                    stored, $"stored={stored}");
            }
            if (Extended) CheckFurnishedAisle(ship.transform, report);
            if (Extended || Equipped)
                File.WriteAllText(Path.Combine(Root, "systems-before.json"),
                    Newtonsoft.Json.JsonConvert.SerializeObject(ship.GetComponent<AlfaPersistence>().CaptureState()));
            yield return IngameMenu.main.SaveGameAsync();
            string slot = manager.GetCurrentSlot();
            bool saved = !string.IsNullOrEmpty(slot) && Directory.Exists(Path.Combine(Store, slot));
            if (saved)
            {
                File.WriteAllText(Path.Combine(Root, "slot.txt"), slot);
                File.WriteAllText(Path.Combine(Root, "ship.txt"), ship.GetComponent<PrefabIdentifier>().Id);
                File.WriteAllText(Path.Combine(Root, "exterior.json"), Newtonsoft.Json.JsonConvert.SerializeObject(ExteriorContacts(ship.transform)));
            }
            InGameTestHarness.AddCheck(report, "COLD-SAVE", "Native world save in isolated PC storage", saved, slot);
            if (saved && Equipped) yield return BowArrayProbe.Run(ship, report, InGameTestHarness.Instance.RunOutputDirectory);
            if (saved && Environment.GetEnvironmentVariable("ALFA_PAIRED_SUITE") != "1") yield return TestVertical(ship.GetComponent<AlfaSubController>(), report, "FRESH");
        }

        // Capture at a known fixed viewpoint using the player's camera mask. A second
        // draw with just the canvas disabled measures pixels contributed by the UI.
        private static void CheckBridgePixels(Transform ship, string panel, InGameTestReport report)
        {
            var node = ship.Find($"Alfa_OfficialVanillaCyclopsBridgePanels/{panel}/{panel}_FullBleedCanvas");
            var canvas = node ? node.GetComponent<Canvas>() : null;
            bool visible = canvas && canvas.isActiveAndEnabled;
            var playerCamera = MainCamera.camera;
            int changed = 0, total = 0;
            string failure = null;
            if (visible && playerCamera)
            {
                var view = new GameObject("ColdBridgeScreenCamera").AddComponent<Camera>();
                view.enabled = false;
                var rect = node.GetComponent<RectTransform>().rect;
                float halfHeight = node.TransformVector(Vector3.up * rect.height).magnitude * 0.5f;
                int height = 216;
                int width = Mathf.RoundToInt(height * node.TransformVector(Vector3.right * rect.width).magnitude / (2f * halfHeight));
                var target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
                var image = new Texture2D(width, height, TextureFormat.RGB24, false);
                var previous = RenderTexture.active;
                try
                {
                    view.cullingMask = playerCamera.cullingMask;
                    view.clearFlags = CameraClearFlags.SolidColor;
                    view.backgroundColor = Color.black;
                    view.orthographic = true;
                    view.orthographicSize = halfHeight;
                    view.nearClipPlane = 0.01f;
                    view.farClipPlane = 0.8f;
                    view.transform.SetPositionAndRotation(node.position - node.forward * 0.5f, node.rotation);
                    view.targetTexture = target;
                    Color32[] Draw()
                    {
                        Canvas.ForceUpdateCanvases();
                        view.Render();
                        RenderTexture.active = target;
                        image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        image.Apply();
                        return image.GetPixels32();
                    }
                    var on = Draw();
                    string evidenceDir = InGameTestHarness.Instance.RunOutputDirectory;
                    File.WriteAllBytes(Path.Combine(evidenceDir, panel + ".png"), image.EncodeToPNG());
                    canvas.enabled = false;
                    var off = Draw();
                    total = on.Length;
                    for (int i = 0; i < total; i++)
                        if (Math.Abs(on[i].r - off[i].r) + Math.Abs(on[i].g - off[i].g) + Math.Abs(on[i].b - off[i].b) > 30) changed++;
                }
                catch (Exception ex) { failure = ex.Message; }
                finally
                {
                    canvas.enabled = true;
                    RenderTexture.active = previous;
                    view.targetTexture = null;
                    RenderTexture.ReleaseTemporary(target);
                    UnityEngine.Object.Destroy(view.gameObject);
                    UnityEngine.Object.Destroy(image);
                }
            }
            InGameTestHarness.AddCheck(report, "COLD-PIXELS-" + panel, "Cold-loaded bridge UI contributes visible pixels",
                total > 0 && changed > total / 20 && failure == null, $"changed={changed}/{total}, visible={visible}, error={failure}");
        }

        internal static IEnumerator Load(InGameTestReport report)
        {
            string id = File.ReadAllText(Path.Combine(Root, "ship.txt"));
            AlfaSubController[] ships = null;
            float until = Time.realtimeSinceStartup + 35f;
            do
            {
                yield return null;
                ships = UnityEngine.Object.FindObjectsOfType<AlfaSubController>();
            } while (ships.Length == 0 && Time.realtimeSinceStartup < until);
            bool unique = ships.Length == 1 && ships[0].GetComponent<PrefabIdentifier>().Id == id;
            InGameTestHarness.AddCheck(report, "COLD-IDENTITY", "One persisted hull with original identifier", unique, $"activeHulls={ships.Length}");
            if (!unique) yield break;
            var ship = ships[0];
            var damage = ship.GetComponent<AlfaDamageFireSystem>();
            until = Time.realtimeSinceStartup + 35f;
            while (Time.realtimeSinceStartup < until && (damage == null || damage.VanillaFireVfxLoadedCount < 6 || damage.VanillaCrackVfxLoadedCount < 10 || !ship.HasBridgeScreenContents() || !ship.transform.Find("Alfa705Workshop"))) yield return null;
            InGameTestHarness.AddCheck(report, "COLD-FIXTURES", "Cold-loaded bridge and damage fixtures",
                ship.HasBridgeScreenContents() && damage != null && damage.VanillaFireVfxLoadedCount == 6 && damage.VanillaCrackVfxLoadedCount == 10,
                $"fires={damage?.VanillaFireVfxLoadedCount} cracks={damage?.VanillaCrackVfxLoadedCount}");
            foreach (string panel in new[] { "VanillaCyclops_PortWing_ControlPanel", "VanillaCyclops_Wall_FireAndLighting" })
                CheckBridgePixels(ship.transform, panel, report);
            var workshops = System.Array.FindAll(ship.GetComponentsInChildren<Fabricator>(true),
                fab => fab.craftTree == Assets.AlfaWorkshop.Tree);
            bool fixedWorkshop = workshops.Length == 1 && workshops[0].isActiveAndEnabled &&
                workshops[0].GetComponentInParent<Constructable>() == null &&
                System.Array.Exists(workshops[0].GetComponents<Collider>(), collider => collider.enabled);
            InGameTestHarness.AddCheck(report, "COLD-WORKSHOP", "One mounted permanent workshop with interaction",
                fixedWorkshop, $"workshops={workshops.Length}");
            string referencePath = Path.Combine(Root, "exterior.json");
            if (File.Exists(referencePath))
            {
                var fresh = Newtonsoft.Json.JsonConvert.DeserializeObject<float[]>(File.ReadAllText(referencePath));
                var restored = ExteriorContacts(ship.transform);
                float deviation = fresh.Length == restored.Length ? fresh.Zip(restored, (a, b) => Mathf.Abs(a - b)).Max() : float.PositiveInfinity;
                InGameTestHarness.AddCheck(report, "COLD-HULL-CONTACTS", "Fresh vs restored exterior contact distances", deviation < 0.10f, $"rays={restored.Length} maxDifference={deviation:F3}m");
            }

            if (Environment.GetEnvironmentVariable("ALFA_CONTENT_PROBE") == "1")
            {
                var lockerId = File.ReadAllText(Path.Combine(Root, "locker.txt"));
                var root = ship.InteriorController.InteriorConstructablesRoot;
                var lockers = root.GetComponentsInChildren<PrefabIdentifier>(true)
                    .Where(p => p.Id == lockerId).ToArray();
                var blueprintPath = Path.Combine(Root, "blueprint.txt");
                if (File.Exists(blueprintPath))
                {
                    string blueprintId = File.ReadAllText(blueprintPath);
                    var blueprints = root.GetComponentsInChildren<PrefabIdentifier>(true).Where(id => id.Id == blueprintId).ToArray();
                    var build = blueprints.Length == 1 ? blueprints[0].GetComponent<Constructable>() : null;
                    InGameTestHarness.AddCheck(report, "CONTENT-BLUEPRINT", "Partial locker retains construction state",
                        build && !build.constructed && Mathf.Abs(build.constructedAmount - 0.42f) < 0.001f,
                        $"blueprints={blueprints.Length}, progress={build?.constructedAmount}");
                }
                var storage = lockers.Length == 1 ? lockers[0].GetComponentInChildren<StorageContainer>(true) : null;
                var finished = lockers.Length == 1 ? lockers[0].GetComponent<Constructable>() : null;
                InGameTestHarness.AddCheck(report, "CONTENT-FINISHED", "Completed locker retains 100% construction",
                    finished && finished.constructed && Mathf.Abs(finished.constructedAmount - 1f) < 0.0001f,
                    $"built={finished?.constructed}, progress={finished?.constructedAmount}");
                var cells = storage?.container?.GetItems(TechType.Battery);
                var charge = cells?.Count == 1 ? cells[0].item.GetComponent<Battery>().charge : -1f;
                InGameTestHarness.AddCheck(report, "CONTENT-RESTORE", "Same locker and battery charge after process restart",
                    lockers.Length == 1 && Mathf.Abs(charge - 37f) < 0.01f, $"lockers={lockers.Length}, charge={charge}");
                if (finished && File.Exists(blueprintPath))
                {
                    var file = ship.Persistence.GetDefaultSaveFilePath();
                    var saved = ship.Persistence.LoadFromJsonFile(file, false);
                    if (saved != null && saved.InteriorSaveVersion >= 2)
                    {
                        var partialId = File.ReadAllText(blueprintPath);
                        var partial = root.GetComponentsInChildren<PrefabIdentifier>(true)
                            .Single(p => p.Id == partialId).GetComponent<Constructable>();
                        // Isolated test objects only. Both have the same TechType, so
                        // type-only repair would incorrectly finish the blueprint.
                        finished.SetState(false);
                        finished.constructedAmount = partial.constructedAmount = 0.01f;
                        ship.Persistence.QueueConstructionProgress(saved);
                        yield return null;
                        yield return null;
                        InGameTestHarness.AddCheck(report, "CONTENT-ONE-PERCENT", "Repair two 1% states by their original IDs",
                            finished.constructed && Mathf.Abs(finished.constructedAmount - 1f) < 0.0001f &&
                            !partial.constructed && Mathf.Abs(partial.constructedAmount - 0.42f) < 0.0001f,
                            $"finished={finished.constructed}/{finished.constructedAmount}, blueprint={partial.constructed}/{partial.constructedAmount}");
                    }
                }
            }
            if (Extended || Equipped)
            {
                if (Extended) CheckFurnishedAisle(ship.transform, report);
                var before = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(Root, "systems-before.json")));
                var after = Newtonsoft.Json.Linq.JObject.FromObject(ship.GetComponent<AlfaPersistence>().CaptureState());
                foreach (var key in new[] { "SubId", "SubmarineName", "SpeedMode", "EngineRunning", "SilentRunning",
                    "FloodlightsOn", "InteriorLightsOn", "InstalledUpgradeModules", "ReactorRodOccupied", "BackupCellTypes",
                    "TorpedoLeftChambers", "TorpedoRightChambers", "TorpedoLeftTube", "TorpedoRightTube", "LoadedDecoyCount",
                    "MaxDecoyCapacity", "ScannerUpgradeModules", "SelectedScanTarget", "PrawnDocked", "DockedPrawnUid", "TotalLockerItemCount" })
                    InGameTestHarness.AddCheck(report, "SAVED-" + key, "Saved subsystem state " + key,
                        Newtonsoft.Json.Linq.JToken.DeepEquals(before[key], after[key]), $"before={before[key]}, after={after[key]}");
            }
            if (Equipped)
            {
                var snapshot = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(Root, "systems-before.json")));
                var expected = (string)snapshot["DockedPrawnUid"];
                var bay = ship.GetComponent<PrawnSphericalBayController>();
                float end = Time.realtimeSinceStartup + 15f;
                while (Time.realtimeSinceStartup < end && (!bay.IsPrawnDocked || bay.GetDockedPrawnUid() != expected)) yield return null;
                var existing = Resources.FindObjectsOfTypeAll<Exosuit>().Where(exo => exo && exo.gameObject.scene.IsValid() &&
                    exo.GetComponent<PrefabIdentifier>()?.Id == expected).ToArray();
                InGameTestHarness.AddCheck(report, "PRAWN-LATE", "Original docked exosuit after native rebind window",
                    bay.IsPrawnDocked && bay.GetDockedPrawnUid() == expected && existing.Length == 1,
                    $"expected={expected}, docked={bay.IsPrawnDocked}, actual={bay.GetDockedPrawnUid()}, sceneMatchesIncludingInactive={existing.Length}");
                string cargoMarker = Path.Combine(Root, "prawn-cargo.txt");
                if (File.Exists(cargoMarker))
                {
                    string itemId = File.ReadAllText(cargoMarker);
                    var batteries = bay.DockedPrawn?.storageContainer?.container?.GetItems(TechType.Battery);
                    var matches = batteries?.Where(item => item.item.GetComponent<PrefabIdentifier>()?.Id == itemId).ToArray();
                    float charge = matches?.Length == 1 ? matches[0].item.GetComponent<Battery>().charge : -1f;
                    InGameTestHarness.AddCheck(report, "PRAWN-CARGO-RESTORE", "Same battery and charge in the original docked Prawn",
                        bay.GetDockedPrawnUid() == expected && Mathf.Abs(charge - 23f) < 0.001f,
                        $"matches={matches?.Length ?? 0}, charge={charge}");
                }
            }
            if (Equipped) yield return BowArrayProbe.Run(ship.gameObject, report, InGameTestHarness.Instance.RunOutputDirectory);
            if (Environment.GetEnvironmentVariable("ALFA_PAIRED_SUITE") != "1") yield return TestVertical(ship, report, "COLD");
        }

        internal static IEnumerator WalkWithWallLocker(GameObject ship, InGameTestReport report)
        {
            string id = File.ReadAllText(Path.Combine(Root, "locker.txt"));
            var locker = ship.GetComponentsInChildren<PrefabIdentifier>(true).Single(p => p.Id == id).transform;
            var original = locker.localPosition;
            bool previous = Plugin.IsAutomatedTestRunning;
            try
            {
                locker.localPosition = new Vector3(2f, original.y, original.z);
                Physics.SyncTransforms();
                Plugin.IsAutomatedTestRunning = true;
                yield return Plugin.RunAirlockChecks(ship, report);
                yield return Plugin.RunWalkChecks(ship, report);
            }
            finally
            {
                locker.localPosition = original;
                Physics.SyncTransforms();
                Plugin.IsAutomatedTestRunning = previous;
            }
        }
        private static void CheckFurnishedAisle(Transform ship, InGameTestReport report)
        {
            var id = File.ReadAllText(Path.Combine(Root, "locker.txt"));
            var locker = ship.GetComponentsInChildren<PrefabIdentifier>(true).Single(p => p.Id == id).transform;
            string[] Hits()
            {
                Physics.SyncTransforms();
                var start = ship.TransformPoint(new Vector3(0f, 0.05f, 9.2f));
                return Physics.CapsuleCastAll(start + ship.up * 0.38f, start + ship.up * 1.48f, 0.28f,
                    -ship.forward, 3.7f, ~0, QueryTriggerInteraction.Ignore)
                    .Where(h => h.collider.transform.IsChildOf(locker)).Select(h => h.collider.name).ToArray();
            }
            var position = locker.localPosition;
            var first = Hits();
            try
            {
                locker.localPosition = new Vector3(2f, position.y, position.z);
                var second = Hits();
                InGameTestHarness.AddCheck(report, "AISLE-LOCKER-AB", "Original aisle vs wall-side locker",
                    first.Length != 0 && second.Length == 0, $"aisle={string.Join(",", first)}, wallSideHits={second.Length}");
            }
            finally { locker.localPosition = position; Physics.SyncTransforms(); }
        }
        private static IEnumerator TestVertical(AlfaSubController ship, InGameTestReport report, string prefix)
        {
            var pump = ship.GetComponent<VectoredPumpJetController>();
            var rb = ship.SubRigidbody;
            var initial = rb.position;
            foreach (var body in ship.GetComponentsInChildren<Rigidbody>(true))
            {
                if (body == rb || body.isKinematic) continue;
                Debug.Log($"[AlfaVerticalProbe] {prefix} dynamic child {body.name} parent={body.transform.parent?.name} local={body.transform.localPosition} rbMass={body.mass} colliders={body.GetComponentsInChildren<Collider>().Count(c => c.enabled && !c.isTrigger && c.attachedRigidbody == body)}");
            }
            foreach (var fab in ship.GetComponentsInChildren<Fabricator>(true))
                Debug.Log($"[AlfaVerticalProbe] {prefix} fab={fab.name} parent={fab.transform.parent?.name} local={ship.transform.InverseTransformPoint(fab.transform.position)} id={fab.GetComponentInParent<PrefabIdentifier>()?.ClassId}");
            var own = ship.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToArray();
            var hull = own.Where(c => c.attachedRigidbody == rb).ToArray();
            foreach (var child in own.Where(c => c.attachedRigidbody && c.attachedRigidbody != rb))
            {
                int n = 0; float deepest = 0f; string deepestHull = "";
                foreach (var h in hull)
                {
                    if (!h.bounds.Intersects(child.bounds) || Physics.GetIgnoreLayerCollision(h.gameObject.layer, child.gameObject.layer) || Physics.GetIgnoreCollision(h, child)) continue;
                    if (!Physics.ComputePenetration(h, h.transform.position, h.transform.rotation, child, child.transform.position, child.transform.rotation, out _, out float d)) continue;
                    n++;
                    if (d > deepest) { deepest = d; deepestHull = h.name; }
                }
                if (n > 0) Debug.Log($"[AlfaVerticalProbe] {prefix} INTERNAL OVERLAP body={child.attachedRigidbody.name} collider={child.name} parent={child.transform.parent?.name} count={n} deepest={deepest:F3}m hull={deepestHull}");
            }
            var contacts = ship.gameObject.AddComponent<ColdThrustContactProbe>();
            ship.SetEngineRunning(true, false);
            ship.SetSpeedMode(AlfaSpeedMode.AheadStandard);
            foreach (var direction in new[] { Vector3.up, Vector3.down })
            {
                pump.SetControlInputs(Vector3.zero, 0f);
                for (int i = 0; i < 12; i++) yield return new WaitForFixedUpdate();
                var before = rb.position;
                var initialVelocity = rb.velocity;
                contacts.ResetSample();
                float peak = 0f, worstJump = 0f, accumulatedYaw = 0f;
                float previousHeading = rb.rotation.eulerAngles.y;
                Vector3 previous = before;
                pump.SetControlInputs(direction, 0f, 0f, Time.fixedDeltaTime * 151 + 1f);
                for (int i = 0; i < 150; i++)
                {
                    yield return new WaitForFixedUpdate();
                    peak = Mathf.Max(peak, Mathf.Abs(rb.angularVelocity.y));
                    float heading = rb.rotation.eulerAngles.y;
                    accumulatedYaw += Mathf.Abs(Mathf.DeltaAngle(previousHeading, heading));
                    previousHeading = heading;
                    worstJump = Mathf.Max(worstJump, Vector3.Distance(previous, rb.position));
                    previous = rb.position;
                    if (i < 6 || i % 25 == 0)
                        Debug.Log($"[AlfaVerticalProbe] {prefix} dir={direction.y} i={i} pos={rb.position} v={rb.velocity} yaw={rb.angularVelocity.y:F3} gravity={rb.useGravity} engine={ship.EngineRunning} power={ship.HasPower} rot={rb.rotation.eulerAngles} input={pump.MoveInput}");
                }
                float moved = Vector3.Dot(rb.position - before, direction);
                InGameTestHarness.AddCheck(report, prefix + (direction.y > 0 ? "-ASCEND" : "-DESCEND"),
                    "Pure vertical input without uncontrolled yaw", moved > 0.05f && peak < 0.2f && worstJump < 2f && accumulatedYaw < 15f,
                    $"verticalTravel={moved:F3} peakYawRad={peak:F3} accumulatedYawDegrees={accumulatedYaw:F2} maxStep={worstJump:F3} initialVelocity={initialVelocity} start={initial} strongestContact={contacts.Summary} pairs={contacts.Pairs}");
            }
            pump.SetControlInputs(Vector3.zero, 0f);
            UnityEngine.Object.Destroy(contacts);
        }
    }

    internal sealed class ColdThrustContactProbe : MonoBehaviour
    {
        private readonly System.Collections.Generic.Dictionary<string,int> counts = new System.Collections.Generic.Dictionary<string,int>();
        internal string Pairs => string.Join(" | ", counts.OrderByDescending(p => p.Value).Take(18).Select(p => p.Value + "x " + p.Key));
        private float peak;
        internal string Summary { get; private set; }
        internal void ResetSample() { counts.Clear(); peak = -1f; Summary = "none"; }
        private void OnCollisionEnter(Collision hit) { Sample(hit); }
        private void OnCollisionStay(Collision hit) { Sample(hit); }
        private void Sample(Collision hit)
        {
            float impulse = hit.impulse.magnitude;
            if (hit.contactCount == 0) return;
            var first = hit.GetContact(0);
            string pair = $"{first.thisCollider.name}<->{first.otherCollider.name}@{first.otherCollider.attachedRigidbody?.name}";
            counts.TryGetValue(pair, out int prior);
            counts[pair] = prior + 1;
            if (impulse <= peak) return;
            peak = impulse;
            var contact = hit.GetContact(0);
            var other = contact.otherCollider;
            Summary = $"{contact.thisCollider.name}<->{other.name} insideShip={other.transform.IsChildOf(transform)} otherBody={other.attachedRigidbody?.name} impulse={peak:F1} normal={contact.normal}";
        }
    }
}
