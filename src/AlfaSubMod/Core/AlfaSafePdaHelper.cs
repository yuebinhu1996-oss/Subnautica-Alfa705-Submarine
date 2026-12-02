using System.Collections;
using UnityEngine;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// USER-FIX-102: Eliminates synchronous OnHandClick -> GUIHand.OnUpdate -> PDA.Open callstack deadlocks
    /// by deferring every custom ItemsContainer and built-in/interior StorageContainer PDA open by 1 frame,
    /// cleanly ending Builder placement first and supporting deterministic cancellation via ticket tracking.
    /// </summary>
    public static class AlfaSafePdaHelper
    {
        private sealed class AlfaSafePdaRunner : MonoBehaviour { }

        private static int _requestTicket;
        private static AlfaSafePdaRunner _runner;

        private static MonoBehaviour ResolveRunner(MonoBehaviour preferredHost)
        {
            if (preferredHost != null && preferredHost.isActiveAndEnabled)
            {
                return preferredHost;
            }

            if (_runner == null)
            {
                GameObject go = new GameObject("Alfa_SafePdaDeferredRunner")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                Object.DontDestroyOnLoad(go);
                _runner = go.AddComponent<AlfaSafePdaRunner>();
            }
            return _runner;
        }

        private static void EndBuilderIfPlacing()
        {
            if (Builder.isPlacing)
            {
                try
                {
                    Builder.End();
                }
                catch { }
            }
        }

        public static void CancelPendingOpen()
        {
            _requestTicket++;
        }

        public static void OpenStorageDeferred(MonoBehaviour host, ItemsContainer container, Transform anchor = null)
        {
            OpenStorageDeferred(host, (IItemsContainer)container, anchor);
        }

        public static void OpenStorageDeferred(MonoBehaviour host, IItemsContainer container, Transform anchor = null)
        {
            _ = anchor;
            if (container == null) return;

            int ticket = ++_requestTicket;
            EndBuilderIfPlacing();

            MonoBehaviour runner = ResolveRunner(host);
            if (runner != null)
            {
                runner.StartCoroutine(OpenStorageRoutine(ticket, container));
            }
        }

        private static IEnumerator OpenStorageRoutine(int ticket, IItemsContainer container)
        {
            yield return null;

            if (ticket != _requestTicket) yield break;
            if (Player.main == null || Inventory.main == null || container == null) yield break;

            EndBuilderIfPlacing();

            PDA pda = Player.main.GetPDA();
            if (pda == null) yield break;

            Inventory.main.SetUsedStorage(container, false);
            pda.Open(PDATab.Inventory, null, null);
        }

        public static void OpenStorageContainerDeferred(StorageContainer sc)
        {
            if (sc == null || sc.container == null) return;

            int ticket = ++_requestTicket;
            EndBuilderIfPlacing();

            MonoBehaviour runner = ResolveRunner(sc);
            if (runner != null)
            {
                runner.StartCoroutine(OpenStorageContainerRoutine(ticket, sc));
            }
        }

        private static IEnumerator OpenStorageContainerRoutine(int ticket, StorageContainer sc)
        {
            yield return null;

            if (ticket != _requestTicket) yield break;
            if (sc == null || sc.container == null || Player.main == null || Inventory.main == null) yield break;

            EndBuilderIfPlacing();

            PDA pda = Player.main.GetPDA();
            if (pda == null) yield break;

            Inventory.main.SetUsedStorage(sc.container, false);
            if (pda.Open(PDATab.Inventory, sc.transform, sc.OnClosePDA))
            {
                sc.open = true;
            }
        }
    }
}
