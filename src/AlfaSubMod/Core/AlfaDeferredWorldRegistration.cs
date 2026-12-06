using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace AlfaSubMod.Core
{
    // The world streamer reports ready before its global entity root exists during cold loads.
    [HarmonyPatch(typeof(LargeWorldEntity), "Start")]
    internal static class AlfaDeferredWorldRegistration
    {
        private static bool Prefix(LargeWorldEntity __instance)
        {
            if (__instance.transform.parent != null || __instance.cellLevel != LargeWorldEntity.CellLevel.Global ||
                __instance.GetComponent<AlfaSubController>() == null) return true;
            var world = LargeWorldStreamer.main;
            if (world != null && world.IsReady() && world.cellManager != null && world.globalRoot != null) return true;
            UWE.CoroutineHost.StartCoroutine(RegisterWhenReady(__instance));
            return false;
        }

        private static IEnumerator RegisterWhenReady(LargeWorldEntity entity)
        {
            while (entity != null && entity.transform.parent == null)
            {
                var world = LargeWorldStreamer.main;
                if (entity.gameObject.activeInHierarchy && world != null && world.IsReady() &&
                    world.cellManager != null && world.globalRoot != null)
                {
                    world.cellManager.RegisterEntity(entity);
                    yield break;
                }
                yield return null;
            }
        }
    }
}
