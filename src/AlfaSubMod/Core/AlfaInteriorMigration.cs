using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace AlfaSubMod.Core
{
    [HarmonyPatch(typeof(MedicalCabinet), nameof(MedicalCabinet.OnHandHover))]
    internal static class AlfaMedicalCabinetHover
    {
        private static void Postfix(MedicalCabinet __instance)
        {
            if (__instance.hasMedKit || !__instance.constructable || !__instance.constructable.constructed ||
                !__instance.GetComponentInParent<AlfaInteriorController>()) return;
            HandReticle.main?.SetText(HandReticle.TextType.Hand, "Alfa_MedKitProduction", true);
        }
    }

    public partial class AlfaPersistence
    {
        private Coroutine _legacyInteriorRestore;
        private Dictionary<string, ConstructableSaveRecord> _pendingProgress;
        private bool _scanProgressAfterLoad;

        internal void QueueConstructionProgress(AlfaSubSaveState state)
        {
            if (state.SubId != SyncSubIdWithPrefabIdentifier()) return;
            _pendingProgress = null;
            _scanProgressAfterLoad = false;
            if (state.InteriorSaveVersion < 2 || state.InteriorConstructables == null) return;
            var pending = new Dictionary<string, ConstructableSaveRecord>(StringComparer.Ordinal);
            foreach (var row in state.InteriorConstructables)
            {
                if (string.IsNullOrEmpty(row?.ObjectId) || !row.Constructed.HasValue ||
                    !row.ConstructedAmount.HasValue || !(row.ConstructedAmount >= 0f && row.ConstructedAmount <= 1f)) continue;
                // Duplicate identities are ambiguous. A null entry suppresses both.
                pending[row.ObjectId] = pending.ContainsKey(row.ObjectId) ? null : row;
            }
            _pendingProgress = pending.Count > 0 ? pending : null;
            _scanProgressAfterLoad = _pendingProgress != null;
        }

        private void LateUpdate()
        {
            if (!_scanProgressAfterLoad || (SaveLoadManager.main && SaveLoadManager.main.isLoading)) return;
            var root = _sub?.InteriorController?.InteriorConstructablesRoot;
            if (!root) return;
            _scanProgressAfterLoad = false;
            for (int i = 0; i < root.childCount && _pendingProgress != null; i++)
                RestoreConstructionProgress(root.GetChild(i).gameObject);
        }

        internal void RestoreConstructionProgress(GameObject obj)
        {
            if (_pendingProgress == null || _scanProgressAfterLoad ||
                obj.transform.parent != _sub?.InteriorController?.InteriorConstructablesRoot) return;
            var id = obj.GetComponent<PrefabIdentifier>()?.Id;
            if (string.IsNullOrEmpty(id) || !_pendingProgress.TryGetValue(id, out var row)) return;
            _pendingProgress.Remove(id);
            if (_pendingProgress.Count == 0) _pendingProgress = null;
            var build = obj.GetComponent<Constructable>();
            if (row == null || !build || ConstructionTypeName(build) != row.TechTypeName) return;
            bool complete = row.Constructed.Value;
            float amount = complete ? 1f : row.ConstructedAmount.Value;
            if (build.constructed == complete && Mathf.Abs(build.constructedAmount - amount) < 0.000001f) return;
            build.constructedAmount = amount;
            build.SetState(complete, false);
            if (!complete) build.UpdateMaterial();
        }

        private static string ConstructionTypeName(Constructable build)
        {
            return (build.GetComponent<TechTag>()?.type ?? build.techType).ToString();
        }

        // Old JSON contains no item IDs, blueprint progress or inventory. Transfer
        // only an existing native object so its inventory and component state survive.
        private IEnumerator ReattachLegacyInterior(AlfaSubSaveState state, string source)
        {
            yield return null;
            while (SaveLoadManager.main != null && SaveLoadManager.main.isLoading)
                yield return null;
            try
            {
                var interior = GetComponent<AlfaInteriorController>();
                if (interior == null || interior.InteriorConstructablesRoot == null) yield break;
                bool singleShip = AlfaSubController.ActiveSubmarines.Count == 1 &&
                    Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(source)), "alfa_sub_*.json").Length == 1;
                var candidates = FindObjectsOfType<Constructable>();
                var used = new HashSet<Constructable>();
                int recovered = 0, unresolved = 0;
                foreach (var record in state.InteriorConstructables)
                {
                    if (record?.LocalPosition == null || record.LocalRotation == null) continue;
                    var position = record.LocalPosition.ToVector3();
                    var rotation = record.LocalRotation.ToQuaternion();
                    Constructable candidate = null;
                    bool ambiguous = false, attached = false;
                    foreach (var item in candidates)
                    {
                        if (!item || used.Contains(item) ||
                            !string.Equals(item.name, record.Name, StringComparison.Ordinal)) continue;
                        var tag = item.GetComponent<TechTag>();
                        if (tag == null || tag.type.ToString() != record.TechTypeName) continue;
                        if (item.transform.parent == interior.InteriorConstructablesRoot)
                        {
                            if (MatchesPlacement(transform.InverseTransformPoint(item.transform.position),
                                Quaternion.Inverse(transform.rotation) * item.transform.rotation, position, rotation))
                            {
                                used.Add(item);
                                attached = true;
                                break;
                            }
                            continue;
                        }
                        // Missing native parent leaves the saved ship-local pose in
                        // world coordinates. Identical layouts on two ships cannot
                        // establish ownership from legacy JSON.
                        if (!singleShip || item.transform.parent != null || !item.IsInside() ||
                            !MatchesPlacement(item.transform.position, item.transform.rotation, position, rotation)) continue;
                        if (candidate != null) ambiguous = true;
                        candidate = item;
                    }
                    if (attached) continue;
                    if (!candidate || ambiguous) { unresolved++; continue; }
                    candidate.transform.SetPositionAndRotation(transform.TransformPoint(position), transform.rotation * rotation);
                    interior.RegisterConstructable(candidate.gameObject);
                    used.Add(candidate);
                    recovered++;
                }
                Debug.Log($"[AlfaPersistence] Legacy interior {state.SubId}: reattached={recovered}, unresolved={unresolved}. Original sidecar retained.");
            }
            finally
            {
                _legacyInteriorRestore = null;
            }
        }

        private static bool MatchesPlacement(Vector3 actual, Quaternion orientation, Vector3 expected, Quaternion rotation)
        {
            return (actual - expected).sqrMagnitude < 0.0001f && Quaternion.Angle(orientation, rotation) < 0.5f;
        }
    }
}
