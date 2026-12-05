using Insthync.SpatialPartitioningSystems;
using LiteNetLibManager;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;

namespace MultiplayerARPG
{
    public class JobifiedGridSpatialPartitioningAOI : BaseInterestManager
    {
        protected static readonly ProfilerMarker s_UpdateProfilerMarker = new ProfilerMarker("JobifiedGridSpatialPartitioningAOI - Update");
        protected static readonly ProfilerMarker s_CompleteProfilerMarker = new ProfilerMarker("JobifiedGridSpatialPartitioningAOI - Complete");
        protected static readonly ProfilerMarker s_JobCompleteProfilerMarker = new ProfilerMarker("AOI.JobComplete");
        protected static readonly ProfilerMarker s_PlayerResultsProfilerMarker = new ProfilerMarker("AOI.PlayerResults");
        protected static readonly ProfilerMarker s_ComponentResultsProfilerMarker = new ProfilerMarker("AOI.ComponentResults");
        protected static readonly ProfilerMarker s_ApplySubscribingsProfilerMarker = new ProfilerMarker("AOI.ApplySubscribings");
        protected static readonly ProfilerMarker s_StaleCleanupProfilerMarker = new ProfilerMarker("AOI.StaleCleanup");
        protected static readonly ProfilerMarker s_ApplyOwnerChangesProfilerMarker = new ProfilerMarker("AOI.ApplyOwnerChanges");

        public float cellSize = 64f;
        public int maxObjects = 10000;
        [Tooltip("Update every ? seconds")]
        public float updateInterval = 1.0f;
        public Vector3 bufferedCells = Vector3.one;
        public Color boundsGizmosColor = Color.green;

        private JobifiedGridSpatialPartitioningSystem _system;
        private float _updateCountDown;
        private Bounds _bounds;
        private Dictionary<uint, HashSet<uint>> _playerSubscribings = new Dictionary<uint, HashSet<uint>>();
        private HashSet<uint> _activePlayerObjectIds = new HashSet<uint>();
        private List<uint> _stalePlayerObjectIds = new List<uint>();
        private HashSet<uint> _alwaysVisibleObjects = new HashSet<uint>();
        // The object of each query of the pass, by query index: spawned objects' queries first, then components'
        private List<uint> _queryingObjectIds = new List<uint>();
        private List<uint> _queryingComponentIds = new List<uint>();
        private bool _isQuerying = false;

        private void OnDrawGizmosSelected()
        {
            Color color = Gizmos.color;
            Gizmos.color = boundsGizmosColor;
            Gizmos.DrawWireCube(_bounds.center, _bounds.size);
            Gizmos.color = color;
        }

        private void OnDestroy()
        {
            ResetSystem();
        }

        private void ResetSystem()
        {
            _system?.Dispose();
            _system = null;
            _isQuerying = false;

            _queryingObjectIds.Clear();
            _queryingComponentIds.Clear();

            _playerSubscribings.Clear();
            _activePlayerObjectIds.Clear();
            _stalePlayerObjectIds.Clear();
            _alwaysVisibleObjects.Clear();
        }

        public override void Setup(LiteNetLibGameManager manager)
        {
            base.Setup(manager);
            manager.Assets.onLoadSceneFinish.RemoveListener(OnLoadSceneFinish);
            PrepareSystem();
            manager.Assets.onLoadSceneFinish.AddListener(OnLoadSceneFinish);
        }

        private void OnLoadSceneFinish(string sceneName, bool isAdditive, bool isOnline, float progress)
        {
            if (!IsServer || !isOnline)
            {
                ResetSystem();
                return;
            }
            PrepareSystem();
        }

        public void PrepareSystem()
        {
            ResetSystem();
            if (!IsServer || !Manager.ServerSceneInfo.HasValue)
                return;

            var mapBounds = GenericUtils.GetComponentsFromAllLoadedScenes<AOIMapBounds>(true);
            if (mapBounds.Count > 0)
            {
                _bounds = mapBounds[0].GetBounds();
                for (int i = 0; i < mapBounds.Count; ++i)
                {
                    _bounds.Encapsulate(mapBounds[i].GetBounds());
                }
                _bounds.extents += bufferedCells * cellSize * 2;
                switch (GameInstance.Singleton.DimensionType)
                {
                    case DimensionType.Dimension3D:
                        _system = new JobifiedGridSpatialPartitioningSystem(_bounds, cellSize, maxObjects, false, true, false);
                        break;
                    case DimensionType.Dimension2D:
                        _system = new JobifiedGridSpatialPartitioningSystem(_bounds, cellSize, maxObjects, false, false, true);
                        break;
                }
            }
            else
            {
                switch (GameInstance.Singleton.DimensionType)
                {
                    case DimensionType.Dimension3D:
                        var collider3Ds = GenericUtils.GetComponentsFromAllLoadedScenes<Collider>(true);
                        if (collider3Ds.Count > 0)
                        {
                            _bounds = collider3Ds[0].bounds;
                            for (int i = 1; i < collider3Ds.Count; ++i)
                            {
                                _bounds.Encapsulate(collider3Ds[i].bounds);
                            }
                            _bounds.extents += bufferedCells * cellSize * 2;
                            _system = new JobifiedGridSpatialPartitioningSystem(_bounds, cellSize, maxObjects, false, true, false);
                        }
                        break;
                    case DimensionType.Dimension2D:
                        var collider2Ds = GenericUtils.GetComponentsFromAllLoadedScenes<Collider2D>(true);
                        if (collider2Ds.Count > 0)
                        {
                            _bounds = collider2Ds[0].bounds;
                            for (int i = 1; i < collider2Ds.Count; ++i)
                            {
                                _bounds.Encapsulate(collider2Ds[i].bounds);
                            }
                            _bounds.extents += bufferedCells * cellSize * 2;
                            _system = new JobifiedGridSpatialPartitioningSystem(_bounds, cellSize, maxObjects, false, false, true);
                        }
                        break;
                }
            }
        }

        public override void UpdateInterestManagementImmediate()
        {
            _updateCountDown = 0f;
            UpdateInterestManagement(0f);
        }

        public override void UpdateInterestManagement(float deltaTime)
        {
            if (_system == null)
                return;

            Manager.Assets.manuallyApplyOwnerChanges = true;
            _updateCountDown -= deltaTime;
            if (_updateCountDown > 0)
                return;
            _updateCountDown = updateInterval;

            // A pass is still waiting for LateUpdate (an immediate update in the same frame).
            // Starting another would overwrite its result lists, and they would never be returned.
            if (_isQuerying)
                return;

            using (s_UpdateProfilerMarker.Auto())
            {
                _system.ClearObjects();
                _system.ClearQueries();
                _queryingObjectIds.Clear();
                _queryingComponentIds.Clear();
                var players = Manager.GetPlayers();
                while (players.MoveNext())
                {
                    LiteNetLibPlayer player = players.Current.Value;
                    if (!player.IsReady)
                    {
                        // Don't subscribe if player not ready
                        continue;
                    }
                    var playerObjs = player.GetSpawnedObjects();
                    while (playerObjs.MoveNext())
                    {
                        LiteNetLibIdentity playerObj = playerObjs.Current.Value;
                        _system.AddObjectToGrid(new SpatialObject()
                        {
                            objectId = playerObj.ObjectId,
                            position = playerObj.transform.position,
                        });
                    }
                }
                _system.UpdateGrid();

                _alwaysVisibleObjects.Clear();
                var spawnedObjects = Manager.Assets.GetSpawnedObjects();
                while (spawnedObjects.MoveNext())
                {
                    LiteNetLibIdentity spawnedObject = spawnedObjects.Current.Value;
                    if (spawnedObject == null)
                        continue;
                    if (spawnedObject.AlwaysVisible)
                    {
                        _alwaysVisibleObjects.Add(spawnedObject.ObjectId);
                        continue;
                    }
                    _queryingObjectIds.Add(spawnedObject.ObjectId);
                    _system.AddSphereQuery(spawnedObject.transform.position, GetVisibleRange(spawnedObject));
                }

                var components = SpatialObjectContainer.GetEnumerator();
                while (components.MoveNext())
                {
                    ISpatialObjectComponent component = components.Current.Value;
                    if (component == null)
                        continue;
                    component.ClearSubscribers();
                    if (!component.SpatialObjectEnabled)
                        continue;
                    switch (component.SpatialObjectShape)
                    {
                        case SpatialObjectShape.Box:
                            _system.AddBoxQuery(component.SpatialObjectPosition, component.SpatialObjectExtents);
                            break;
                        default:
                            _system.AddSphereQuery(component.SpatialObjectPosition, component.SpatialObjectRadius);
                            break;
                    }
                    _queryingComponentIds.Add(component.SpatialObjectId);
                }

                // One job for all queries
                _system.ScheduleQueries();
                _isQuerying = true;
            }
        }

        private void LateUpdate()
        {
            if (_isQuerying)
            {
                _isQuerying = false;

                using (s_CompleteProfilerMarker.Auto())
                {
                    NativeStream.Reader queryResults;
                    using (s_JobCompleteProfilerMarker.Auto())
                        queryResults = _system.GetQueryResults();

                    // Begin/End instead of using blocks to keep the loops below unindented; a throw only skews that frame's samples
                    s_PlayerResultsProfilerMarker.Begin();
                    HashSet<uint> subscribings;
                    LiteNetLibIdentity foundPlayerObject;
                    int queryIndex = 0;
                    for (int q = 0; q < _queryingObjectIds.Count; ++q, ++queryIndex)
                    {
                        if (Manager.Assets.TryGetSpawnedObject(_queryingObjectIds[q], out LiteNetLibIdentity spawnedObject))
                        {
                            int count = queryResults.BeginForEachIndex(queryIndex);
                            for (int i = 0; i < count; ++i)
                            {
                                uint contactedObjectId = queryResults.Read<uint>();
                                if (!Manager.Assets.TryGetSpawnedObject(contactedObjectId, out foundPlayerObject))
                                    continue;
                                if (!ShouldSubscribe(foundPlayerObject, spawnedObject, false))
                                    continue;
                                if (!_playerSubscribings.TryGetValue(contactedObjectId, out subscribings))
                                    subscribings = new HashSet<uint>();
                                subscribings.Add(spawnedObject.ObjectId);
                                _playerSubscribings[contactedObjectId] = subscribings;
                            }
                            queryResults.EndForEachIndex();
                        }
                    }
                    s_PlayerResultsProfilerMarker.End();

                    s_ComponentResultsProfilerMarker.Begin();
                    for (int q = 0; q < _queryingComponentIds.Count; ++q, ++queryIndex)
                    {
                        if (SpatialObjectContainer.TryGet(_queryingComponentIds[q], out ISpatialObjectComponent component))
                        {
                            int count = queryResults.BeginForEachIndex(queryIndex);
                            for (int i = 0; i < count; ++i)
                            {
                                uint contactedObjectId = queryResults.Read<uint>();
                                if (Manager.Assets.TryGetSpawnedObject(contactedObjectId, out foundPlayerObject))
                                    component.AddSubscriber(foundPlayerObject.ObjectId);
                            }
                            queryResults.EndForEachIndex();
                        }
                    }
                    s_ComponentResultsProfilerMarker.End();

                    s_ApplySubscribingsProfilerMarker.Begin();
                    _activePlayerObjectIds.Clear();
                    var players = Manager.GetPlayers();
                    while (players.MoveNext())
                    {
                        LiteNetLibPlayer player = players.Current.Value;
                        if (!player.IsReady)
                        {
                            // Don't subscribe if player not ready
                            continue;
                        }
                        var playerObjs = player.GetSpawnedObjects();
                        while (playerObjs.MoveNext())
                        {
                            LiteNetLibIdentity playerObj = playerObjs.Current.Value;
                            _activePlayerObjectIds.Add(playerObj.ObjectId);
                            if (_playerSubscribings.TryGetValue(playerObj.ObjectId, out subscribings))
                            {
                                if (_alwaysVisibleObjects.Count > 0)
                                {
                                    foreach (uint alwaysVisibleObject in _alwaysVisibleObjects)
                                    {
                                        subscribings.Add(alwaysVisibleObject);
                                    }
                                }
                                playerObj.UpdateSubscribings(subscribings);
                                subscribings.Clear();
                            }
                            else if (_alwaysVisibleObjects.Count > 0)
                            {
                                playerObj.UpdateSubscribings(_alwaysVisibleObjects);
                            }
                            else
                            {
                                playerObj.ClearSubscribings();
                            }
                        }
                    }
                    s_ApplySubscribingsProfilerMarker.End();

                    s_StaleCleanupProfilerMarker.Begin();
                    _stalePlayerObjectIds.Clear();
                    foreach (uint playerObjectId in _playerSubscribings.Keys)
                    {
                        if (!_activePlayerObjectIds.Contains(playerObjectId))
                            _stalePlayerObjectIds.Add(playerObjectId);
                    }
                    foreach (uint playerObjectId in _stalePlayerObjectIds)
                        _playerSubscribings.Remove(playerObjectId);
                    s_StaleCleanupProfilerMarker.End();
                }
            }

            using (s_ApplyOwnerChangesProfilerMarker.Auto())
                Manager.Assets.ApplyOwnerChanges();
        }
    }
}