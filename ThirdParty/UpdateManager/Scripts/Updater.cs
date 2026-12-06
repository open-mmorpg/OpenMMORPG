using System.Collections.Generic;
#if ENABLE_PROFILER
using Unity.Profiling;
#endif
using UnityEngine;

namespace Insthync.ManagedUpdating
{
    public sealed class Updater
    {
        private readonly List<IManagedUpdate> _updates = new();
        private readonly List<IManagedLateUpdate> _lateUpdates = new();
        private readonly List<IManagedFixedUpdate> _fixedUpdates = new();
#if ENABLE_PROFILER
        // One marker per concrete type and loop, so the profiler shows which component types cost time
        private static readonly Dictionary<System.Type, ProfilerMarker> s_updateMarkers = new();
        private static readonly Dictionary<System.Type, ProfilerMarker> s_lateUpdateMarkers = new();
        private static readonly Dictionary<System.Type, ProfilerMarker> s_fixedUpdateMarkers = new();

        private static ProfilerMarker GetMarker(Dictionary<System.Type, ProfilerMarker> markers, object item, string suffix)
        {
            System.Type type = item.GetType();
            if (!markers.TryGetValue(type, out ProfilerMarker marker))
            {
                marker = new ProfilerMarker(type.Name + suffix);
                markers[type] = marker;
            }
            return marker;
        }
#endif

        public void Register(IManagedUpdateBase item)
        {
            if (item is IManagedUpdate update)
            {
                _updates.Add(update);
            }
            if (item is IManagedLateUpdate lateUpdate)
            {
                _lateUpdates.Add(lateUpdate);
            }
            if (item is IManagedFixedUpdate fixedUpdate)
            {
                _fixedUpdates.Add(fixedUpdate);
            }
        }

        public void Unregister(IManagedUpdateBase item)
        {
            if (item is IManagedUpdate update)
            {
                _updates.Remove(update);
            }
            if (item is IManagedLateUpdate lateUpdate)
            {
                _lateUpdates.Remove(lateUpdate);
            }
            if (item is IManagedFixedUpdate fixedUpdate)
            {
                _fixedUpdates.Remove(fixedUpdate);
            }
        }

        internal void Update()
        {
            for (int i = _updates.Count - 1; i >= 0; --i)
            {
                if (_updates[i] == null)
                {
                    continue;
                }
                try
                {
#if ENABLE_PROFILER
                    using (GetMarker(s_updateMarkers, _updates[i], ".ManagedUpdate").Auto())
#endif
                    _updates[i].ManagedUpdate();
                }
                catch
#if DEBUG
                (System.Exception ex)
#endif
                {
#if DEBUG
                    Debug.LogException(ex);
#endif
                }
            }
        }

        internal void LateUpdate()
        {
            for (int i = _lateUpdates.Count - 1; i >= 0; --i)
            {
                if (_lateUpdates[i] == null)
                {
                    continue;
                }
                try
                {
#if ENABLE_PROFILER
                    using (GetMarker(s_lateUpdateMarkers, _lateUpdates[i], ".ManagedLateUpdate").Auto())
#endif
                    _lateUpdates[i].ManagedLateUpdate();
                }
                catch
#if DEBUG
                (System.Exception ex)
#endif
                {
#if DEBUG
                    Debug.LogException(ex);
#endif
                }
            }
        }

        internal void FixedUpdate()
        {
            for (int i = _fixedUpdates.Count - 1; i >= 0; --i)
            {
                if (_fixedUpdates[i] == null)
                {
                    continue;
                }
                try
                {
#if ENABLE_PROFILER
                    using (GetMarker(s_fixedUpdateMarkers, _fixedUpdates[i], ".ManagedFixedUpdate").Auto())
#endif
                    _fixedUpdates[i].ManagedFixedUpdate();
                }
                catch
#if DEBUG
                (System.Exception ex)
#endif
                {
#if DEBUG
                    Debug.LogException(ex);
#endif
                }
            }
        }
    }
}
