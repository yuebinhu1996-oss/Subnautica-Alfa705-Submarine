using System.Collections;
using AlfaSubMod.Assets;
using AlfaSubMod.Core;
using AlfaSubMod.Modules;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class CreaturePassProbe
    {
        internal static IEnumerator Run(GameObject ship, InGameTestReport report)
        {
            var system = ship.GetComponent<RevolverTorpedoSystem>();
            var ammo = AlfaWorkshop.Rounds[4];
            bool ids = ammo != TechType.None && AlfaWorkshop.StableId(ammo) == "Alfa705T09" &&
                AlfaWorkshop.TryRead("Alfa705T09", out var restored) && restored == ammo &&
                AlfaWorkshop.TryRead("Alfa705T04", out var original) && original == AlfaWorkshop.Rounds[3] &&
                !AlfaWorkshop.TryRead("Alfa705T05", out _);
            InGameTestHarness.AddCheck(report, "PASSROUND-ID", "New round and legacy stable identifiers", ids, $"registered={ammo}");
            var persistence = ship.GetComponent<AlfaPersistence>();
            system.LoadAllChambers(ammo, ammo);
            string save = System.IO.Path.Combine(InGameTestHarness.Instance.RunOutputDirectory, "passround-save.json");
            bool saved = persistence.SaveToJsonFile(save);
            system.LoadAllChambers(TechType.GasTorpedo, TechType.GasTorpedo);
            var state = persistence.LoadFromJsonFile(save, false);
            if (state != null) AlfaPersistence.RestoreTorpedoState(state, system);
            InGameTestHarness.AddCheck(report, "PASSROUND-SAVE", "Persist and reload both loaded drums",
                saved && state != null && system.LeftTube == ammo && system.RightTube == ammo &&
                System.Array.TrueForAll(system.GetChamberSnapshot(true), item => item == ammo) &&
                System.Array.TrueForAll(system.GetChamberSnapshot(false), item => item == ammo), save);

            Fabricator fab = null;
            float workshopDeadline = Time.realtimeSinceStartup + 30f;
            while (!fab && Time.realtimeSinceStartup < workshopDeadline)
            {
                fab = ship.transform.Find("Alfa705Workshop")?.GetComponentInChildren<Fabricator>();
                yield return null;
            }
            var logic = fab ? fab.GetComponentInParent<CrafterLogic>() : null;
            if (fab && !logic) logic = fab.GetComponentInChildren<CrafterLogic>();
            int items = Inventory.main.container.GetCount(ammo);
            if (fab && logic)
            {
                fab.Craft(ammo, 5f);
                yield return new WaitForSeconds(6f);
                logic.TryPickup();
                yield return new WaitForSeconds(2f);
            }
            int gain = Inventory.main.container.GetCount(ammo) - items;
            InGameTestHarness.AddCheck(report, "PASSROUND-CRAFT", "Native workshop craft and inventory collection",
                fab && fab.craftTree == AlfaWorkshop.Tree && gain > 0, $"fabricator={(bool)fab} craftedItems={gain}");

            foreach (var species in new[] { TechType.None, TechType.Peeper, TechType.Stalker })
            {
                var muzzle = system.leftMuzzle;
                var direction = muzzle.forward;
                Vector3 center = muzzle.position + direction * 25f;
                GameObject animal = null;
                Creature creature = null;
                if (species != TechType.None)
                {
                    var request = CraftData.GetPrefabForTechTypeAsync(species, false);
                    yield return request;
                    if (request.GetResult())
                    {
                        animal = Object.Instantiate(request.GetResult(), center, muzzle.rotation);
                        animal.SetActive(true);
                        yield return null;
                        creature = animal.GetComponentInChildren<Creature>();
                        var enabled = System.Array.FindAll(animal.GetComponentsInChildren<Collider>(), c => c.enabled && !c.isTrigger);
                        if (enabled.Length > 0)
                        {
                            Bounds bounds = enabled[0].bounds;
                            foreach (var c in enabled) bounds.Encapsulate(c.bounds);
                            float width = Mathf.Abs(muzzle.right.x)*bounds.extents.x + Mathf.Abs(muzzle.right.y)*bounds.extents.y + Mathf.Abs(muzzle.right.z)*bounds.extents.z;
                            animal.transform.position += center + muzzle.right * (width + 1.4f) - bounds.center;
                        }
                        foreach (var body in animal.GetComponentsInChildren<Rigidbody>()) body.isKinematic = true;
                        var locomotion = animal.GetComponentInChildren<Locomotion>();
                        if (locomotion) locomotion.enabled = false;
                    }
                }
                Physics.SyncTransforms();
                system.LoadAllChambers(ammo, ammo);
                int pre = system.TotalFiredCount;
                bool fired = system.FireSide(true, true);
                var shot = system.LastFiredTorpedo;
                if (!shot) { yield return null; shot = system.LastFiredTorpedo; }
                // Keep this encounter fixture on the unoccupied left tube line. The normal
                // movement, collider and damage behaviours run; remove only the acquired test target.
                var steering = shot ? shot.GetComponent<AlfaBeamRidingTorpedoGuidance>() : null;
                if (steering)
                    typeof(AlfaBeamRidingTorpedoGuidance).GetField("_fallbackAcousticTarget",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(steering, null);
                var zone = shot ? shot.GetComponentInChildren<AlfaCreaturePassEffect>() : null;
                int enter = 0, exit = 0;
                bool intactAtEnter = false, crossedInside = false;
                if (zone) zone.Encounter += (c, inside) => {
                    if (c != creature) return;
                    if (inside) { enter++; intactAtEnter = shot && !GameObject.Find("Alfa_DecorativeArrows"); }
                    else { exit++; crossedInside = zone.CrossedInside; }
                };
                bool passed = false;
                GameObject arrows = null;
                int visible = 0;
                float until = Time.time + 3f;
                while (Time.time < until)
                {
                    arrows = GameObject.Find("Alfa_DecorativeArrows");
                    if (arrows) { visible = arrows.GetComponent<ParticleSystem>().particleCount; break; }
                    if (shot && Vector3.Dot(shot.transform.position-center,direction) > 12f) { passed = true; break; }
                    yield return null;
                }
                bool expect = species == TechType.Stalker;
                bool art = arrows && visible > 0 && arrows.GetComponentsInChildren<Collider>().Length == 0 &&
                    arrows.GetComponentsInChildren<Rigidbody>().Length == 0;
                bool ok = fired && system.TotalFiredCount == pre+1 && (species == TechType.None || creature) &&
                    (expect ? enter == 1 && exit == 1 && intactAtEnter && crossedInside && art : passed && !arrows && enter == 0 && exit == 0);
                if (shot) Object.Destroy(shot);
                if (animal) Object.Destroy(animal);
                float cleanupDeadline = Time.time + 2f;
                while (arrows && Time.time < cleanupDeadline) yield return null;
                InGameTestHarness.AddCheck(report, "PASSROUND-" + species, "Real projectile flight and native creature overlap",
                    ok && !arrows, $"passedTarget={passed} enter={enter} exit={exit} intactAtEnter={intactAtEnter} crossedInside={crossedInside} decorativeParticles={visible} cleaned={!arrows}");
            }
        }
    }
}
