using System.Collections;
using System.IO;
using System.Linq;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class R2TorpedoChecks
    {
        internal static IEnumerator Run(InGameTestReport report, RevolverTorpedoSystem torpedoes)
        {
            // Exercise the same item events as the live PDA without opening it over the test harness.
            if (torpedoes != null)
            {
                var left = torpedoes.GetChamberSnapshot(true);
                var right = torpedoes.GetChamberSnapshot(false);
                int li = torpedoes.LeftDrumIndex, ri = torpedoes.RightDrumIndex;
                var lt = torpedoes.LeftTube;
                var rt = torpedoes.RightTube;
                float leftRemaining = torpedoes.FeedRemaining(true), rightRemaining = torpedoes.FeedRemaining(false);
                bool unload = false, feed = false, restore = false, primed = false;
                string detail = "";
                try
                {
                    torpedoes.LoadAllChambers();
                    yield return torpedoes.PrepareDrumContainer(true, openPda: false);
                    var container = torpedoes.LeftDrumContainer;
                    var ammo = AlfaCustomModulesCraftable.ExplosiveRound;
                    int full = container.GetCount(ammo);
                    var pickup = container.RemoveItem(ammo);
                    int removed = torpedoes.TotalLoadedTorpedoes;
                    bool added = pickup != null && container.AddItem(pickup) != null;
                    unload = full == 8 && removed == 17 && added && torpedoes.TotalLoadedTorpedoes == 18;
                    if (pickup != null && !added) Object.Destroy(pickup.gameObject);
                    bool fired = torpedoes.FireSide(true, ignoreCooldown: true);
                    feed = fired && torpedoes.TotalLoadedTorpedoes == 17 && container.GetCount(ammo) == 7;
                    // Capture and restore within the firing frame while the physical feed animation is starting.
                    var persistence = torpedoes.GetComponent<AlfaPersistence>();
                    if (persistence != null)
                    {
                        var captured = persistence.CaptureState();
                        var snapshot = torpedoes.GetChamberSnapshot(true);
                        torpedoes.LoadAllChambers();
                        AlfaPersistence.RestoreTorpedoState(captured, torpedoes);
                        restore = torpedoes.TotalLoadedTorpedoes == 17 && torpedoes.LeftTube == ammo &&
                            torpedoes.FeedRemaining(true) > 3.95f && !torpedoes.FireSide(true) &&
                            torpedoes.GetChamberSnapshot(true).SequenceEqual(snapshot);
                    }
                    detail = $"PDA {full} -> {full - 1} -> {container.GetCount(ammo)} after feed; on removal={removed}, restored={torpedoes.TotalLoadedTorpedoes}";
                    var empty = new TechType[RevolverTorpedoSystem.ChambersPerDrum];
                    torpedoes.RestoreChambers(empty, empty, 0, 0);
                    // Keep one real item to return through the same PDA transfer path.
                    var spare = container.RemoveItem(ammo);
                    yield return torpedoes.PrepareDrumContainer(true, openPda: false);
                    bool accepted = spare != null && container.AddItem(spare) != null;
                    if (spare != null && !accepted) Object.Destroy(spare.gameObject);
                    yield return null;
                    yield return null;
                    primed = accepted && torpedoes.LeftTube == ammo && torpedoes.LeftLoadedCount == 0 &&
                        torpedoes.TotalLoadedTorpedoes == 1 && container.GetCount(ammo) == 0;
                    torpedoes.LoadAllChambers();
                    int before = torpedoes.TotalFiredCount;
                    var helm = torpedoes.GetComponentInParent<AlfaSubController>();
                    int visible = torpedoes.VisibleRackSlots();
                    int sounds = torpedoes.LaunchSoundsPlayed;
                    string output = InGameTestHarness.Instance?.RunOutputDirectory;
                    using (var recording = string.IsNullOrEmpty(output) ? null : LaunchAudioCapture.Start())
                    {
                        helm.FirePilotTorpedo();
                        yield return new WaitForSecondsRealtime(1.1f);
                        if (!string.IsNullOrEmpty(output))
                        {
                            string path = Path.Combine(output, "r3_16_launch.wav");
                            bool recorded = false;
                            string error = "";
                            try { recorded = recording != null && recording.Save(path); }
                            catch (IOException ex) { error = ex.Message; }
                            catch (System.UnauthorizedAccessException ex) { error = ex.Message; }
                            InGameTestHarness.AddCheck(report, "R3-LAUNCH-AUDIO", "One launch event and non-silent in-game mix",
                                torpedoes.LaunchSoundsPlayed == sounds + 1 && recorded, $"recorded={recorded}, path={path}, error={error}");
                        }
                    }
                    bool single = torpedoes.TotalFiredCount == before + 1 && torpedoes.TotalLoadedTorpedoes == 17 &&
                        visible == 16 && torpedoes.VisibleRackSlots() == 15;
                    yield return null;
                    helm.FirePilotTorpedo();
                    bool alternating = torpedoes.TotalFiredCount == before + 2 && torpedoes.VisibleRackSlots() == 14 &&
                        torpedoes.FeedRemaining(true) > 0f && torpedoes.FeedRemaining(false) > 0f;
                    yield return null;
                    helm.FirePilotTorpedo();
                    bool locked = torpedoes.TotalFiredCount == before + 2 && torpedoes.TotalLoadedTorpedoes == 16;
                    yield return new WaitForSeconds(4f);
                    helm.FirePilotTorpedo();
                    bool ready = torpedoes.TotalFiredCount == before + 3 && torpedoes.TotalLoadedTorpedoes == 15;
                    InGameTestHarness.AddCheck(report, "R3-HELM-SINGLE", "Helm fire command, visible rack and independent reload",
                        single && alternating && locked && ready && RevolverTorpedoSystem.PerTubeCooldown == 4f,
                        $"single={single}, alternating={alternating}, locked={locked}, ready={ready}, visibleBefore={visible}");
                    yield return CheckImpactEffects(report, torpedoes);
                }
                finally
                {
                    torpedoes.RestoreChambers(left, right, li, ri, lt, rt, leftRemaining, rightRemaining);
                }
                InGameTestHarness.AddCheck(report, "R2-AMMO-INVENTORY", "Manual unload/reload and single feed", unload && feed, detail);
                InGameTestHarness.AddCheck(report, "R2-AMMO-PRIME", "An empty tube automatically loads a manually returned round", primed, $"primed={primed}");
                InGameTestHarness.AddCheck(report, "R2-AMMO-MIDFEED", "Mid-reload persistence", restore, detail);
            }

            yield return MeasureFlightPaths(report);

            // Off-map isolated physx targets. Each uses stock LiveMixin damage with a 3000-health test pool.
            var fixtures = new GameObject("R2_Test_ExplosiveTargets");
            fixtures.transform.position = new Vector3(0f, 2500f, 0f);
            var data = ScriptableObject.CreateInstance<LiveMixinData>();
            data.maxHealth = 3000f;
            data.invincibleInCreative = false;
            try
            {
                LiveMixin Target(string label, float x, int colliders)
                {
                    var obj = new GameObject(label);
                    obj.transform.SetParent(fixtures.transform, false);
                    obj.transform.localPosition = Vector3.right * x;
                    var live = obj.AddComponent<LiveMixin>();
                    live.data = data;
                    live.health = data.maxHealth;
                    for (int i = 0; i < colliders; i++)
                    {
                        var skin = new GameObject("Collider" + i);
                        skin.transform.SetParent(obj.transform, false);
                        skin.AddComponent<SphereCollider>().radius = 0.25f;
                    }
                    return live;
                }

                var center = Target("CenterMulti", 0f, 3);
                var mid = Target("Mid", 9.25f, 1);
                var edge = Target("Edge", 18.25f, 1);
                var outside = Target("Outside", 19f, 1);
                var owner = Target("Owner", 0f, 1);
                Physics.SyncTransforms();
                var projectile = new GameObject("R2_Test_Warhead").AddComponent<AlfaExplosiveImpact>();
                projectile.transform.position = fixtures.transform.position;
                projectile.Initialize(owner.transform, 5f);
                projectile.Detonate(fixtures.transform.position);
                projectile.Detonate(fixtures.transform.position);
                float centerDamage = data.maxHealth - center.health;
                float midDamage = data.maxHealth - mid.health;
                bool ok = Mathf.Abs(centerDamage - 1000f) < 1f && Mathf.Abs(midDamage - 500f) < 1f &&
                    edge.health == data.maxHealth && outside.health == data.maxHealth && owner.health == data.maxHealth;
                InGameTestHarness.AddCheck(report, "R2-EXPLOSION", "Blast falloff and single-hit multi-collider targets", ok,
                    $"center={centerDamage}, mid={midDamage}, edge={data.maxHealth - edge.health}, outside={data.maxHealth - outside.health}, owner={data.maxHealth - owner.health}");
            }
            finally
            {
                Object.Destroy(fixtures);
                Object.Destroy(data);
            }
        }

        private static IEnumerator CheckImpactEffects(InGameTestReport report, RevolverTorpedoSystem system)
        {
            var left = system.leftMuzzle;
            var right = system.rightMuzzle;
            var fixture = new GameObject("R3_UnderwaterImpactFixtures");
            var muzzle = new GameObject("TestMuzzle").transform;
            muzzle.SetParent(fixture.transform);
            var health = ScriptableObject.CreateInstance<LiveMixinData>();
            health.maxHealth = 2500f;
            health.invincibleInCreative = false;
            try
            {
                system.leftMuzzle = system.rightMuzzle = muzzle;
                int lane = 0;
                foreach (var type in new[] { TechType.GasTorpedo, TechType.WhirlpoolTorpedo, AlfaCustomModulesCraftable.ExplosiveRound })
                foreach (bool terrain in new[] { false, true })
                {
                    muzzle.position = new Vector3(6000f + 50f * lane++, -500f, 6000f);
                    var barrier = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    barrier.transform.SetParent(fixture.transform);
                    barrier.transform.position = muzzle.position + Vector3.forward * 12f;
                    barrier.transform.localScale = new Vector3(12f, 12f, 0.5f);
                    barrier.layer = terrain ? LayerID.TerrainCollider : LayerID.Default;
                    if (terrain)
                    {
                        barrier.GetComponent<BoxCollider>().enabled = false;
                        barrier.AddComponent<MeshCollider>().sharedMesh = barrier.GetComponent<MeshFilter>().sharedMesh;
                    }
                    else
                    {
                        var live = barrier.AddComponent<LiveMixin>();
                        live.data = health;
                        live.health = health.maxHealth;
                    }
                    Physics.SyncTransforms();
                    system.LoadAllChambers(type, type);
                    int fired = system.TotalFiredCount;
                    system.GetComponentInParent<AlfaSubController>().FirePilotTorpedo();
                    var shot = system.TotalFiredCount == fired + 1 ? system.LastFiredTorpedo : null;
                    var native = shot != null ? shot.GetComponent<SeamothTorpedo>() : null;
                    string effect = type == AlfaCustomModulesCraftable.ExplosiveRound ? "Alfa_UnderwaterBlast"
                        : native != null && native.explosionPrefab != null ? native.explosionPrefab.name + "(Clone)" : null;
                    float deadline = Time.time + 2f;
                    while (shot != null && Time.time < deadline) yield return null;
                    bool atBarrier = effect != null && Object.FindObjectsOfType<Transform>().Any(t =>
                        t.name == effect && (t.position - barrier.transform.position).sqrMagnitude < 16f);
                    InGameTestHarness.AddCheck(report, $"R3-IMPACT-{type}-{(terrain ? "MESH" : "TARGET")}",
                        "In-game projectile creates its own effect at contact",
                        system.TotalFiredCount == fired + 1 && shot == null && atBarrier,
                        $"effect={effect}, nearFixture={atBarrier}, projectileGone={shot == null}");
                    if (shot != null) Object.Destroy(shot);
                    Object.Destroy(barrier);
                }
            }
            finally
            {
                system.leftMuzzle = left;
                system.rightMuzzle = right;
                Object.Destroy(fixture);
                Object.Destroy(health);
            }
        }

        private static IEnumerator MeasureFlightPaths(InGameTestReport report)
        {
            var scene = new GameObject("R2_Test_FlightPaths");
            var probes = new Rigidbody[4];
            var guides = new AlfaBeamRidingTorpedoGuidance[4];
            var samples = new Vector3[4, 3];
            var last = new Vector3[4];
            var traveled = new float[4];
            const float step = 0.02f;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    var probe = new GameObject("ExplosiveFlight_" + i);
                    probe.transform.SetParent(scene.transform, false);
                    probe.transform.position = new Vector3(100f, 2500f + 30f * i, 100f);
                    last[i] = probe.transform.position;
                    var body = probe.AddComponent<Rigidbody>();
                    body.useGravity = false;
                    body.isKinematic = true;
                    probes[i] = body;
                    var skin = probe.AddComponent<SphereCollider>();
                    skin.isTrigger = true;
                    skin.radius = 0.32f;
                    probe.AddComponent<AlfaExplosiveImpact>().Initialize(scene.transform, 60f);
                    var target = new GameObject("AcousticTarget");
                    target.transform.SetParent(scene.transform, false);
                    target.transform.position = probe.transform.position + Vector3.right * 500f;
                    var guide = probe.AddComponent<AlfaBeamRidingTorpedoGuidance>();
                    guide.Initialize(null, null, target.transform, i % 2 == 0 ? 40f : RevolverTorpedoSystem.TorpedoLaunchSpeed, 60f);
                    guide.enabled = false; // The harness schedules the production movement routine exactly once per fixed tick.
                    guides[i] = guide;
                }
                for (int tick = 1; tick <= 43; tick++)
                {
                    yield return new WaitForFixedUpdate();
                    for (int i = 0; i < 4; i++) guides[i].AdvanceFlight(step, referenceRates: i % 2 == 0, scriptedPilotBeam: i < 2);
                    Physics.SyncTransforms();
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 position = probes[i].position;
                        traveled[i] += Vector3.Distance(last[i], position);
                        last[i] = position;
                        if (tick == 27 || tick == 35 || tick == 43) samples[i, (tick - 27) / 8] = position;
                    }
                }
                float Radius(int i)
                {
                    var a = samples[i, 1] - samples[i, 0];
                    var b = samples[i, 2] - samples[i, 1];
                    return a.magnitude * b.magnitude * (a + b).magnitude /
                        Mathf.Max(0.00001f, 2f * Vector3.Cross(a, b).magnitude);
                }
                float pilotOld = Radius(0), pilotNew = Radius(1), acousticOld = Radius(2), acousticNew = Radius(3);
                float speed = traveled[1] / (43f * step);
                bool ok = Mathf.Abs(speed - 30f) < 0.1f && Mathf.Abs(pilotNew / pilotOld - 0.5f) < 0.012f &&
                    Mathf.Abs(acousticNew / acousticOld - 0.5f) < 0.012f;
                InGameTestHarness.AddCheck(report, "R2-FLIGHT-PATH", "Measured Rigidbody paths, reference and revised guidance", ok,
                    $"pilot {pilotOld:F3} -> {pilotNew:F3} m; acoustic {acousticOld:F3} -> {acousticNew:F3} m; speed={speed:F3} m/s");
            }
            finally { Object.Destroy(scene); }
        }
    }
}
