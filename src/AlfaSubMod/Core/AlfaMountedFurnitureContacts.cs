using System.Collections.Generic;
using UnityEngine;

namespace AlfaSubMod.Core
{
    // A kinematic body nested in the moving ship is a separate PhysX actor.
    // It must keep its player interaction colliders while ignoring its own hull.
    [DisallowMultipleComponent]
    internal sealed class AlfaMountedFurnitureContacts : MonoBehaviour
    {
        private Transform _furniture, _buildRoot;
        private Collider[] _hull;
        private readonly List<(Collider item, Collider ship)> _pairs = new List<(Collider, Collider)>();
        private bool _applied;

        internal void Bind(Transform furniture, Transform buildRoot, Collider[] hull)
        {
            if (_furniture != furniture || _buildRoot != buildRoot)
                Release();
            _furniture = furniture;
            _buildRoot = buildRoot;
            _hull = hull;
            Apply();
        }

        private void OnEnable() => Apply();
        private void OnDisable() => Release();
        private void OnTransformParentChanged()
        {
            Release();
            Apply();
        }

        private void Apply()
        {
            if (_applied || !isActiveAndEnabled || !_furniture || !_buildRoot ||
                _furniture.parent != _buildRoot || !transform.IsChildOf(_furniture)) return;
            var body = GetComponent<Rigidbody>();
            foreach (var item in GetComponentsInChildren<Collider>())
            {
                if (!item.enabled || item.isTrigger || item.attachedRigidbody != body) continue;
                foreach (var ship in _hull)
                {
                    if (!ship || !ship.enabled || !ship.gameObject.activeInHierarchy ||
                        Physics.GetIgnoreLayerCollision(item.gameObject.layer, ship.gameObject.layer) ||
                        Physics.GetIgnoreCollision(item, ship)) continue;
                    Physics.IgnoreCollision(item, ship, true);
                    _pairs.Add((item, ship));
                }
            }
            _applied = _pairs.Count > 0;
        }

        private void Release()
        {
            foreach (var pair in _pairs)
                if (pair.item && pair.ship && pair.item.enabled && pair.ship.enabled &&
                    pair.item.gameObject.activeInHierarchy && pair.ship.gameObject.activeInHierarchy)
                    Physics.IgnoreCollision(pair.item, pair.ship, false);
            _pairs.Clear();
            _applied = false;
        }
    }
}
