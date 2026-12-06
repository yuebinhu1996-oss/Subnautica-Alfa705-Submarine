using System;
using System.Collections;
using System.IO;
using System.Linq;
using AlfaSubMod.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AlfaSubMod.Testing
{
    internal static class PlayerConstructionProbe
    {
        internal static IEnumerator Run(InGameTestReport report)
        {
            var path = Directory.GetFiles(ColdRestoreProbe.IsolatedModSaveDirectory(), "alfa_sub_*.json").Single();
            var state = JObject.Parse(File.ReadAllText(path));
            var shipId = (string)state["SubId"];
            float deadline = Time.realtimeSinceStartup + 40f;
            AlfaSubController ship;
            do
            {
                yield return null;
                ship = UnityEngine.Object.FindObjectsOfType<AlfaSubController>()
                    .FirstOrDefault(s => s.GetComponent<PrefabIdentifier>()?.Id == shipId);
            } while (!ship && Time.realtimeSinceStartup < deadline);
            InGameTestHarness.AddCheck(report, "PLAYER-SHIP", "Player save copy resolves original ship", ship, shipId);
            if (!ship) yield break;
            yield return new WaitForSecondsRealtime(10f);
            foreach (var row in (JArray)state["InteriorConstructables"])
            {
                var id = (string)row["ObjectId"];
                var matches = ship.GetComponentsInChildren<Constructable>(true)
                    .Where(c => c.GetComponent<PrefabIdentifier>()?.Id == id).ToArray();
                var c = matches.Length == 1 ? matches[0] : null;
                InGameTestHarness.AddCheck(report, "PLAYER-" + id, "Reported completed furniture retains full construction",
                    c && c.constructed && c.constructedAmount >= 0.999f,
                    $"type={row["TechTypeName"]}, matches={matches.Length}, built={c?.constructed}, amount={c?.constructedAmount}");
                if ((string)row["TechTypeName"] != "MedicalCabinet") continue;
                var cabinet = c ? c.GetComponentInChildren<MedicalCabinet>(true) : null;
                if (!cabinet)
                {
                    InGameTestHarness.AddCheck(report, "PRODUCTION-" + id, "Medical cabinet functional component", false, "Missing MedicalCabinet");
                    continue;
                }
                bool ready = cabinet.hasMedKit;
                try
                {
                    // Exercise the empty-cabinet hover even if this copy has since produced a kit.
                    cabinet.hasMedKit = false;
                    cabinet.OnHandHover(Player.main.guiHand);
                    var expected = Language.main.Get("Alfa_MedKitProduction");
                    var observed = HandReticle.main.textHand;
                    InGameTestHarness.AddCheck(report, "PRODUCTION-" + id, "Empty cabinet labels kit production progress",
                        !string.IsNullOrEmpty(expected) && observed == expected && expected != "Alfa_MedKitProduction",
                        $"label={observed}, readyBeforeProbe={ready}, nextKit={cabinet.timeSpawnMedKit}, fraction={HandReticle.main.progress}");
                }
                finally { cabinet.hasMedKit = ready; }
            }
            if (Environment.GetEnvironmentVariable("ALFA_RESAVE_PLAYER_COPY") == "1")
                yield return IngameMenu.main.SaveGameAsync();
        }
    }
}
