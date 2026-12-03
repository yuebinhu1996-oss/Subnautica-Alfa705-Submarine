using UnityEngine;

namespace AlfaSubMod.Testing
{
    public sealed class PortalContactRecorder : MonoBehaviour
    {
        public string FirstSideHit { get; private set; } = "no side contact";
        private bool recorded;

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (recorded || Mathf.Abs(Vector3.Dot(hit.normal, transform.up)) > 0.8f) return;
            recorded = true;
            Transform t = hit.collider.transform;
            string path = t.name;
            while (t.parent != null)
            {
                t = t.parent;
                path = t.name + "/" + path;
            }
            FirstSideHit = path + " at " + hit.point.ToString("F2");
        }
    }
}
