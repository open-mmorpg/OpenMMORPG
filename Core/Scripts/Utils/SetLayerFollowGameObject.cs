using System.Collections.Generic;
using UnityEngine;

namespace UtilsComponents
{
    /// <summary>
    /// Keeps this object, and its children, on the layer of `source`.
    /// The layers are set when something that decides them changed, not every frame: the source or its layer,
    /// the settings below, this object's own layer, the transforms in its hierarchy, or a child which was
    /// inactive when the layers were last set. A layer something else gives one of the children afterwards stays
    /// until then; call `Refresh` to have the layers set again at once
    /// </summary>
    public class SetLayerFollowGameObject : MonoBehaviour
    {
        public GameObject source;
        public bool setChildrenLayersRecursively = true;
        public bool includeInactiveLayers = false;

        private GameObject _gameObject;
        private Transform _transform;
        private bool _hasApplied;
        private GameObject _appliedSource;
        private int _appliedLayer;
        private bool _appliedRecursively;
        private bool _appliedIncludeInactive;
        private int _appliedHierarchyCount;
        // Children left out for being inactive, which get the layer when they are activated
        private List<GameObject> _waitingInactiveChildren;

        private void OnEnable()
        {
            _hasApplied = false;
        }

        private void OnTransformChildrenChanged()
        {
            _hasApplied = false;
        }

        private void LateUpdate()
        {
            if (source == null)
                return;
            int layer = source.layer;
            if (_hasApplied && !HasChangedSinceApplied(layer))
                return;
            Apply(layer);
        }

        /// <summary>
        /// Sets the layers now, whether or not anything changed since they were last set
        /// </summary>
        public void Refresh()
        {
            _hasApplied = false;
            if (source != null)
                Apply(source.layer);
        }

        private bool HasChangedSinceApplied(int layer)
        {
            if (layer != _appliedLayer ||
                !ReferenceEquals(source, _appliedSource) ||
                setChildrenLayersRecursively != _appliedRecursively ||
                includeInactiveLayers != _appliedIncludeInactive ||
                _gameObject.layer != layer)
                return true;
            if (!setChildrenLayersRecursively)
                return false;
            // The count is of the whole hierarchy this object is in: a transform added or removed anywhere in it
            // sets the layers again, which is more than is needed and never less, unless one is added and
            // another removed between two frames (children of this object itself are told of above)
            if (_transform.hierarchyCount != _appliedHierarchyCount)
                return true;
            if (_waitingInactiveChildren != null)
            {
                GameObject child;
                for (int i = 0; i < _waitingInactiveChildren.Count; ++i)
                {
                    child = _waitingInactiveChildren[i];
                    if (child != null && child.activeSelf)
                        return true;
                }
            }
            return false;
        }

        private void Apply(int layer)
        {
            if (_transform == null)
            {
                _gameObject = gameObject;
                _transform = transform;
            }
            if (_waitingInactiveChildren != null)
                _waitingInactiveChildren.Clear();
            if (setChildrenLayersRecursively)
                SetLayers(_transform, layer);
            else if (_gameObject.layer != layer)
                _gameObject.layer = layer;
            _hasApplied = true;
            _appliedSource = source;
            _appliedLayer = layer;
            _appliedRecursively = setChildrenLayersRecursively;
            _appliedIncludeInactive = includeInactiveLayers;
            _appliedHierarchyCount = _transform.hierarchyCount;
        }

        private void SetLayers(Transform root, int layer)
        {
            GameObject rootObject = root.gameObject;
            if (rootObject.layer != layer)
                rootObject.layer = layer;

            int childCount = root.childCount;
            for (int i = 0; i < childCount; ++i)
            {
                Transform child = root.GetChild(i);
                if (includeInactiveLayers || child.gameObject.activeSelf)
                {
                    SetLayers(child, layer);
                    continue;
                }
                if (_waitingInactiveChildren == null)
                    _waitingInactiveChildren = new List<GameObject>();
                _waitingInactiveChildren.Add(child.gameObject);
            }
        }
    }
}
