using System.Collections.Generic;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    // Cabin floors and containment walls are walkable even where their box corners extend beyond the skin.
    // Their physics relationship with a nearby rock must never provide an additional outside hull.
    internal sealed class AlfaInteriorWorldContacts
    {
        private readonly Dictionary<Collider, List<Collider>> owned = new Dictionary<Collider, List<Collider>>();
        private readonly Dictionary<Collider, List<Collider>> outsidePlayer = new Dictionary<Collider, List<Collider>>();
        private readonly HashSet<Collider> current = new HashSet<Collider>();
        private readonly List<Collider> expired = new List<Collider>();
        private Collider[] interior;
        private Collider[] activeCabin = System.Array.Empty<Collider>();
        private Bounds[] activeCabinBounds = System.Array.Empty<Bounds>();
        private Transform fixtures;
        private Collider gateDeck;
        private int fixtureCount = -1;

        private Collider[] Shapes(AlfaSubRig rig)
        {
            if (!fixtures) fixtures = rig.transform.Find("Alfa_Interior_ObjectColliders");
            if (!gateDeck)
            {
                var gate = rig.transform.Find("PrawnBay_BottomGateWalkDeck");
                if (gate) { gateDeck = gate.GetComponent<Collider>(); interior = null; }
            }
            int count = fixtures ? fixtures.childCount : 0;
            if (interior != null && count == fixtureCount) return interior;
            fixtureCount = count;
            var result = new List<Collider>(rig.InteriorWalkColliders ?? System.Array.Empty<Collider>());
            if (fixtures) result.AddRange(fixtures.GetComponentsInChildren<Collider>(true));
            if (gateDeck) result.Add(gateDeck);
            result.RemoveAll(c => !c || c.isTrigger || c.attachedRigidbody != rig.Rigidbody);
            interior = result.ToArray();
            return interior;
        }

        public void SetPlayerOutside(AlfaSubRig rig, IEnumerable<Collider> playerParts, bool outside)
        {
            if (!outside) { RestorePlayerContacts(); return; }
            foreach (var part in Shapes(rig))
                if (part && part.enabled)
                    foreach (var playerPart in playerParts)
                        if (playerPart && playerPart != part && playerPart.enabled && !Physics.GetIgnoreCollision(part, playerPart))
                            IgnorePair(outsidePlayer, part, playerPart);
        }

        // Boarding opens the deck and can disable the swimming/standing capsule before
        // a stored outside pair is released. Keep ownership until both shapes are live.
        public void RestorePlayerContacts()
        {
            if (outsidePlayer.Count == 0) return;
            expired.Clear();
            foreach (var pair in outsidePlayer)
            {
                var actor = pair.Key;
                if (!actor) { expired.Add(actor); continue; }
                if (!actor.enabled || !actor.gameObject.activeInHierarchy) continue;
                var parts = pair.Value;
                for (int i = parts.Count - 1; i >= 0; i--)
                {
                    var part = parts[i];
                    if (part && (!part.enabled || !part.gameObject.activeInHierarchy)) continue;
                    if (part) Physics.IgnoreCollision(part, actor, false);
                    parts.RemoveAt(i);
                }
                if (parts.Count == 0) expired.Add(actor);
            }
            foreach (var actor in expired) outsidePlayer.Remove(actor);
        }

        public void FilterTerrain(AlfaSubRig rig, Collider[] obstacles, Bounds[] obstacleBounds, int count)
        {
            current.Clear();
            var cabin = Shapes(rig);
            int activeCount = 0;
            Bounds cabinEnvelope = default;
            if (count > 0)
            {
                if (activeCabin.Length < cabin.Length)
                {
                    activeCabin = new Collider[cabin.Length];
                    activeCabinBounds = new Bounds[cabin.Length];
                }
                foreach (var part in cabin)
                {
                    if (!part || !part.enabled || !part.gameObject.activeInHierarchy) continue;
                    activeCabin[activeCount] = part;
                    Bounds bounds = part.bounds;
                    if (activeCount == 0) cabinEnvelope = bounds;
                    else cabinEnvelope.Encapsulate(bounds);
                    activeCabinBounds[activeCount++] = bounds;
                }
            }
            cabinEnvelope.Expand(0.02f); // Keep the coarse union conservative at floating-point boundaries.
            for (int i = 0; i < count; i++)
            {
                Collider rock = obstacles[i];
                current.Add(rock);
                Bounds vicinity = obstacleBounds[i];
                vicinity.Expand(3f);
                if (activeCount == 0 || !vicinity.Intersects(cabinEnvelope)) continue;
                for (int j = 0; j < activeCount; j++)
                {
                    var part = activeCabin[j];
                    if (!vicinity.Intersects(activeCabinBounds[j]) || Physics.GetIgnoreCollision(part, rock)) continue;
                    IgnorePair(owned, part, rock);
                }
            }

            expired.Clear();
            foreach (var entry in owned)
                if (!current.Contains(entry.Key)) expired.Add(entry.Key);
            foreach (Collider rock in expired)
            {
                Restore(rock, owned[rock]);
                owned.Remove(rock);
            }
        }

        private static void IgnorePair(Dictionary<Collider,List<Collider>> pairs, Collider cabin, Collider other)
        {
            Physics.IgnoreCollision(cabin, other, true);
            if (!pairs.TryGetValue(other, out var parts)) pairs[other] = parts = new List<Collider>();
            if (!parts.Contains(cabin)) parts.Add(cabin);
        }

        private static void ClearPairs(Dictionary<Collider,List<Collider>> pairs)
        {
            foreach (var entry in pairs) Restore(entry.Key, entry.Value);
            pairs.Clear();
        }

        private static void Restore(Collider rock, List<Collider> parts)
        {
            if (!rock) return;
            foreach (Collider part in parts)
                if (part && part.enabled && rock.enabled) Physics.IgnoreCollision(part, rock, false);
        }

        public void Clear()
        {
            ClearPairs(owned);
            ClearPairs(outsidePlayer);
            current.Clear();
            expired.Clear();
        }
    }
}


