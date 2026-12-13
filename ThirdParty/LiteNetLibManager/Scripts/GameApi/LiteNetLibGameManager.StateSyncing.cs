// CE security: #31

using LiteNetLib;
using LiteNetLib.Utils;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace LiteNetLibManager
{
    public partial class LiteNetLibGameManager
    {
        public const ushort MAX_UNRELIABLE_PACKET_SIZE = 1020; // 1024 - 1 (unreliable header)
        public const int TARGET_BASELINE_PACKET_SIZE = 16 * 1024;
        protected const int MaxPendingRpcCount = 256;
        protected const int MaxPendingRpcBytes = 1024 * 1024;
        protected const double PendingRpcLifetimeSeconds = 120.0;
        protected readonly List<LiteNetLibSyncElement> _updatingClientSyncElements = new List<LiteNetLibSyncElement>();
        protected readonly List<LiteNetLibSyncElement> _updatingServerSyncElements = new List<LiteNetLibSyncElement>();
        protected readonly List<LiteNetLibSyncElement> _sendableServerSyncElements = new List<LiteNetLibSyncElement>();
        protected readonly NetDataWriter _gameStatesWriter = new NetDataWriter(true, 1024);
        protected readonly NetDataWriter _syncElementWriter = new NetDataWriter(true, 1024);
        private readonly NetDataWriter _syncWriteCache = new NetDataWriter(true, 4096);
        private int _syncWriteGeneration;
        // The objects the running sync pass sends deltas of (LiteNetLibIdentity.SyncPassElements)
        private readonly List<LiteNetLibIdentity> _syncPassIdentities = new List<LiteNetLibIdentity>();
        // The elements of one object which go to the player a delta is being written for
        private readonly List<LiteNetLibSyncElement> _deltaObjectElements = new List<LiteNetLibSyncElement>();
        private bool _useSyncWriteCache;
        protected readonly List<PendingRpcData> _pendingRpcs = new List<PendingRpcData>();
        protected int _pendingRpcBytes;

        protected void QueuePendingRpc(LiteNetLibElementInfo info, NetDataReader reader, double now)
        {
            PruneExpiredPendingRpcs(now);
            int payloadLength = reader.AvailableBytes;
            if (payloadLength > MaxPendingRpcBytes)
                return;

            while (_pendingRpcs.Count >= MaxPendingRpcCount || _pendingRpcBytes > MaxPendingRpcBytes - payloadLength)
                RemovePendingRpcAt(0);

            byte[] payload = new byte[payloadLength];
            Buffer.BlockCopy(reader.RawData, reader.Position, payload, 0, payloadLength);
            _pendingRpcs.Add(new PendingRpcData
            {
                info = info,
                reader = new NetDataReader(payload),
                payloadLength = payloadLength,
                expiresAt = now + PendingRpcLifetimeSeconds,
            });
            _pendingRpcBytes += payloadLength;
        }

        protected void PruneExpiredPendingRpcs(double now)
        {
            while (_pendingRpcs.Count > 0 && _pendingRpcs[0].expiresAt <= now)
                RemovePendingRpcAt(0);
        }

        private void RemovePendingRpcAt(int index)
        {
            _pendingRpcBytes -= _pendingRpcs[index].payloadLength;
            _pendingRpcs.RemoveAt(index);
        }

        private void ClearPendingRpcs()
        {
            _pendingRpcs.Clear();
            _pendingRpcBytes = 0;
        }

        protected virtual void HandleServerSyncBaseLine(MessageHandlerData messageHandler)
        {
            if (IsServer)
                return;
            ReadGameStateFromServer(messageHandler.Reader);
        }

        protected virtual void HandleServerSyncDelta(MessageHandlerData messageHandler)
        {
            if (IsServer)
                return;
            ReadDeltaDataFromServer(messageHandler.Reader);
        }

        protected virtual void HandleClientSyncBaseLine(MessageHandlerData messageHandler)
        {
            ReadGameStateFromClient(messageHandler.Reader, messageHandler.ConnectionId);
        }

        private void WriteSyncElement(NetDataWriter writer, LiteNetLibSyncElement syncElement, uint tick, bool initial, bool fullListSync = false)
        {
            // Write element info
            writer.PutPackedInt(syncElement.ElementId);
            // Delta bytes depend only on the element and tick, not the receiver: serialize once per pass
            if (_useSyncWriteCache && !initial && !fullListSync)
            {
                if (syncElement.CachedWriteGeneration != _syncWriteGeneration)
                {
                    syncElement.CachedWriteGeneration = _syncWriteGeneration;
                    syncElement.CachedWriteOffset = _syncWriteCache.Length;
                    syncElement.WriteSyncData(tick, false, _syncWriteCache);
                    syncElement.CachedWriteLength = _syncWriteCache.Length - syncElement.CachedWriteOffset;
                }
                writer.Put(_syncWriteCache.Data, syncElement.CachedWriteOffset, syncElement.CachedWriteLength);
                return;
            }
            if (fullListSync && syncElement is LiteNetLibSyncList syncList)
                syncList.WriteFullStateAsOperations(writer);
            else
                syncElement.WriteSyncData(tick, initial, writer);
        }

        private bool ReadSyncElement(NetDataReader reader, LiteNetLibIdentity identity, uint tick, bool initial, bool fromOwnerClient = false)
        {
            int elementId;
            try
            {
                elementId = reader.GetPackedInt();
            }
            catch (Exception ex)
            {
                if (LogError) Logging.LogError(LogTag, $"Unable to read sync element ID for identity: {identity.ObjectId}. {ex.Message}");
                return false;
            }
            if (identity.TryGetSyncElement(elementId, out LiteNetLibSyncElement element))
            {
                if (fromOwnerClient && !element.CanReceiveFromOwnerClient())
                {
                    // Only what its owner may change is taken from a client. The server alone writes the rest
                    if (LogWarn) Logging.LogWarning(LogTag, $"Connection {identity.ConnectionId} sent sync element {elementId} of object {identity.ObjectId} which only the server may change, ignored.");
                    return false;
                }
                try
                {
                    element.ReadSyncData(tick, initial, reader);
                }
                catch (System.Exception ex)
                {
                    if (LogError) Logging.LogError(LogTag, $"Unable to read game state properly, error occuring while reading: {identity.ObjectId} {elementId} {ex.Message}\n{ex.StackTrace}.");
                    return false;
                }
            }
            else
            {
                if (LogError) Logging.LogError(LogTag, $"Unable to read game state properly, sync element not found: {identity.ObjectId} {elementId}.");
                return false;
            }
            return true;
        }

        private bool WriteServerGameState(NetDataWriter writer, LiteNetLibPlayer player, uint objectId,
            GameStateSyncData syncData, uint tick)
        {
            switch (syncData.StateType)
            {
                case GameStateSyncType.Spawn:
                    // NOTE: Temporary avoid null ref exception, will find cause of issues later
                    if (syncData.Identity == null)
                        return false;
                    writer.Put((byte)GameStateSyncType.Spawn);
                    WriteSpawnGameState(writer, player, syncData, tick);
                    // TODO: Move this to somewhere else
                    if (player.ConnectionId == ClientConnectionId)
                        syncData.Identity.OnServerSubscribingAdded();
                    return true;
                case GameStateSyncType.Destroy:
                    writer.Put((byte)GameStateSyncType.Destroy);
                    WriteDestroyGameState(writer, objectId, syncData.DestroyReasons);
                    // TODO: Move this to somewhere else
                    if (player.ConnectionId == ClientConnectionId && syncData.Identity != null)
                        syncData.Identity.OnServerSubscribingRemoved();
                    return true;
                case GameStateSyncType.Data:
                    _sendableServerSyncElements.Clear();
                    foreach (LiteNetLibSyncElement syncElement in syncData.SyncElements)
                    {
                        if (syncElement.CanSendQueuedToClient(player))
                            _sendableServerSyncElements.Add(syncElement);
                    }
                    if (_sendableServerSyncElements.Count == 0)
                        return false;
                    writer.Put((byte)GameStateSyncType.Data);
                    writer.PutPackedUInt(objectId);
                    writer.PutPackedInt(_sendableServerSyncElements.Count);
                    foreach (LiteNetLibSyncElement syncElement in _sendableServerSyncElements)
                        WriteSyncElement(writer, syncElement, tick, false,
                            syncElement is LiteNetLibSyncList syncList && syncData.ShouldSyncFullList(syncList));
                    return true;
            }
            return false;
        }

        private ushort WriteGameStateFromClient(NetDataWriter writer, byte syncChannelId, Dictionary<uint, GameStateSyncData> syncingStatesByObjectIds)
        {
            uint tick = Tick;
            writer.PutPackedUInt(tick);
            // Reserve position for state length
            int posBeforeWriteStateCount = writer.Length;
            ushort stateCount = 0;
            writer.Put(stateCount);
            foreach (var syncingStatesByObjectId in syncingStatesByObjectIds)
            {
                uint objectId = syncingStatesByObjectId.Key;
                GameStateSyncData syncData = syncingStatesByObjectId.Value;
                if (syncData.StateType == GameStateSyncType.None)
                    continue;
                // Writer sync state
                switch (syncingStatesByObjectId.Value.StateType)
                {
                    case GameStateSyncType.Data:
                        WriteSyncGameState(writer, objectId, syncData.SyncElements, tick);
                        ++stateCount;
                        break;
                }
                // Reset syncing state, so next time it won't being synced
                syncData.Reset();
            }
            int posAfterWriteStates = writer.Length;
            writer.SetPosition(posBeforeWriteStateCount);
            writer.Put(stateCount);
            writer.SetPosition(posAfterWriteStates);
            return stateCount;
        }

        private void ReadGameStateFromServer(NetDataReader reader)
        {
            uint tick = reader.GetPackedUInt();
            ushort stateCount = reader.GetUShort();
            for (ushort i = 0; i < stateCount; ++i)
            {
                GameStateSyncType stateType = (GameStateSyncType)reader.GetByte();
                switch (stateType)
                {
                    case GameStateSyncType.Spawn:
                        if (!ReadSpawnGameState(reader, tick))
                            return;
                        break;
                    case GameStateSyncType.Destroy:
                        if (!ReadDestroyGameState(reader))
                            return;
                        break;
                    case GameStateSyncType.Data:
                        if (!ReadSyncGameState(reader, tick))
                            return;
                        break;
                }
            }
        }

        private void ReadDeltaDataFromServer(NetDataReader reader)
        {
            uint tick = reader.GetPackedUInt();
            ushort objectCount = reader.GetUShort();
            for (ushort i = 0; i < objectCount; ++i)
            {
                uint objectId = reader.GetPackedUInt();
                ushort dataLength = reader.GetUShort();
                int positionBeforeRead = reader.Position;
                if (dataLength < sizeof(ushort) || dataLength > reader.AvailableBytes)
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read delta game state properly, invalid data length: {dataLength} for identity: {objectId}.");
                    return;
                }
                int positionAfterRead = positionBeforeRead + dataLength;
                if (!Assets.TryGetSpawnedObject(objectId, out LiteNetLibIdentity identity))
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read delta game state properly, identity not found: {objectId}, skipping: {dataLength} bytes.");
                    reader.SetPosition(positionAfterRead);
                    continue;
                }
                ushort elementCount = reader.GetUShort();
                bool readFailed = false;
                for (ushort j = 0; j < elementCount; ++j)
                {
                    if (!ReadSyncElement(reader, identity, tick, false))
                    {
                        readFailed = true;
                        break;
                    }
                }
                if (readFailed)
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read delta game state properly, identity: {objectId}, skipping: {dataLength} bytes.");
                    reader.SetPosition(positionAfterRead);
                    continue;
                }
                if (reader.Position > positionAfterRead)
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read delta game state properly, identity: {objectId} exceeded its data length: {dataLength} bytes.");
                    return;
                }
                reader.SetPosition(positionAfterRead);
            }
        }

        private void ReadGameStateFromClient(NetDataReader reader, long connectionId)
        {
            uint tick = reader.GetPackedUInt();
            uint stateCount = reader.GetUShort();
            for (ushort i = 0; i < stateCount; ++i)
            {
                uint objectId = reader.GetPackedUInt();
                if (!Assets.TryGetSpawnedObject(objectId, out LiteNetLibIdentity identity))
                    break;
                // A client may write to the objects it owns only, and there only to what an owner may change
                // (ReadSyncElement). The states after a refused one cannot be found without reading it, so the
                // rest of the message is dropped: a client which follows the rules never sends one
                if (connectionId < 0 || identity.ConnectionId != connectionId)
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Connection {connectionId} sent the state of object {objectId} which it does not own, ignored.");
                    break;
                }
                if (!ReadSyncElements(reader, identity, tick, false, true))
                    break;
            }
        }

        private void WriteSpawnGameState(NetDataWriter writer, LiteNetLibPlayer player, GameStateSyncData syncData, uint tick)
        {
            LiteNetLibIdentity identity = syncData.Identity;
            writer.Put(identity.IsSceneObject);
            if (identity.IsSceneObject)
                writer.PutPackedInt(identity.HashSceneObjectId);
            else
                writer.PutPackedInt(identity.HashAssetId);
            writer.Put(identity.transform.position.x);
            writer.Put(identity.transform.position.y);
            writer.Put(identity.transform.position.z);
            writer.Put(identity.transform.eulerAngles.x);
            writer.Put(identity.transform.eulerAngles.y);
            writer.Put(identity.transform.eulerAngles.z);
            writer.PutPackedUInt(identity.ObjectId);
            writer.PutPackedLong(identity.ConnectionId);
            syncData.SyncElements.Clear();
            foreach (LiteNetLibSyncElement syncElement in identity.SyncElements.Values)
            {
                if (!syncElement.CanSyncFromServer(player, true))
                    continue;
                syncData.SyncElements.Add(syncElement);
            }
            WriteSyncElements(writer, syncData.SyncElements, tick, true);
            syncData.SyncElements.Clear();
        }

        private bool ReadSpawnGameState(NetDataReader reader, uint tick)
        {
            bool isSceneObject = reader.GetBool();
            int hashSceneObjectId = 0;
            int hashAssetId = 0;
            if (isSceneObject)
                hashSceneObjectId = reader.GetPackedInt();
            else
                hashAssetId = reader.GetPackedInt();
            float positionX = reader.GetFloat();
            float positionY = reader.GetFloat();
            float positionZ = reader.GetFloat();
            float angleX = reader.GetFloat();
            float angleY = reader.GetFloat();
            float angleZ = reader.GetFloat();
            uint objectId = reader.GetPackedUInt();
            long connectionId = reader.GetPackedLong();
            LiteNetLibIdentity identity;
            if (isSceneObject)
            {
                identity = Assets.NetworkSpawnScene(objectId, hashSceneObjectId,
                    new Vector3(positionX, positionY, positionZ),
                    Quaternion.Euler(angleX, angleY, angleZ),
                    connectionId, reader, tick);
            }
            else
            {
                identity = Assets.NetworkSpawn(hashAssetId,
                    new Vector3(positionX, positionY, positionZ),
                    Quaternion.Euler(angleX, angleY, angleZ),
                    objectId, connectionId, reader, tick);
            }
            if (identity == null)
            {
                if (LogError) Logging.LogError(LogTag, $"Unable to spawn object for spawn game state, isSceneObject: {isSceneObject}, hashSceneObjectId: {hashSceneObjectId}, hashAssetId: {hashAssetId}, objectId: {objectId}.");
                return false;
            }
            // Proceed pending RPCs
            PendingRpcData pendingRpc;
            for (int i = 0; i < _pendingRpcs.Count; ++i)
            {
                pendingRpc = _pendingRpcs[i];
                if (pendingRpc.info.objectId == objectId)
                {
                    RemovePendingRpcAt(i);
                    i--;
                    identity.ProcessRPC(pendingRpc.info, pendingRpc.reader, true);
                }
            }
            return true;
        }

        internal void WriteSyncGameState(NetDataWriter writer, uint objectId, HashSet<LiteNetLibSyncElement> syncElements, uint tick)
        {
            writer.PutPackedUInt(objectId);
            WriteSyncElements(writer, syncElements, tick, false);
            syncElements.Clear();
        }

        internal bool ReadSyncGameState(NetDataReader reader, uint tick)
        {
            uint objectId = reader.GetPackedUInt();
            if (!Assets.TryGetSpawnedObject(objectId, out LiteNetLibIdentity identity))
                return false;
            return ReadSyncElements(reader, identity, tick, false);
        }

        internal void WriteDestroyGameState(NetDataWriter writer, uint objectId, byte destroyReasons)
        {
            writer.PutPackedUInt(objectId);
            writer.Put(destroyReasons);
        }

        internal bool ReadDestroyGameState(NetDataReader reader)
        {
            uint objectId = reader.GetPackedUInt();
            byte destroyReasons = reader.GetByte();
            Assets.NetworkDestroy(objectId, destroyReasons);
            return true;
        }

        internal void WriteSyncElements(NetDataWriter writer, HashSet<LiteNetLibSyncElement> elements, uint tick, bool initial)
        {
            writer.PutPackedInt(elements.Count);
            if (elements.Count == 0)
                return;
            foreach (var syncElement in elements)
            {
                WriteSyncElement(writer, syncElement, tick, initial);
            }
        }

        internal bool ReadSyncElements(NetDataReader reader, LiteNetLibIdentity identity, uint tick, bool initial, bool fromOwnerClient = false)
        {
            int elementsCount;
            try
            {
                elementsCount = reader.GetPackedInt();
            }
            catch (Exception ex)
            {
                if (LogError) Logging.LogError(LogTag, $"Unable to read sync element count for identity: {identity.ObjectId}. {ex.Message}");
                return false;
            }
            if (elementsCount < 0 || elementsCount > reader.AvailableBytes)
            {
                if (LogError) Logging.LogError(LogTag, $"Invalid sync element count: {elementsCount} for identity: {identity.ObjectId}.");
                return false;
            }
            if (elementsCount == 0)
                return true;
            for (int i = 0; i < elementsCount; ++i)
            {
                if (!ReadSyncElement(reader, identity, tick, initial, fromOwnerClient))
                    return false;
            }
            return true;
        }

        private void ProceedServerGameStateSync(uint tick)
        {
            LiteNetLibPlayer tempPlayer;

            // Phase 0: interest management and the online-character update use other phases of the same tick clock
            bool syncBaseLine = LogicUpdater.IsIntervalTick(tick, baseLineSyncInterval, 0.0);

            // Drop elements unregistered since the last pass (e.g. despawned identities)
            CompactServerSyncElements();
            // Each element's delta bytes are written once per pass and copied to every receiver
            ++_syncWriteGeneration;
            _syncWriteCache.Reset();
            _useSyncWriteCache = true;

            try
            {
                s_mkSyncFilter.Begin();
                // Filter which elements can be synced. Only an identity's subscribers can receive its
                // elements, so visit those instead of every player, and only for an element which has
                // something to send in this pass: which subscribers get it does not depend on the subscriber
                foreach (LiteNetLibSyncElement syncElement in _updatingServerSyncElements)
                {
                    if (!syncElement.IsRegisteredOnServer)
                        continue;
                    ServerSyncAudience audience = syncElement.GetServerSyncAudience(syncBaseLine);
                    if (audience == ServerSyncAudience.None)
                        continue;
                    LiteNetLibIdentity identity = syncElement.Identity;
                    if (identity == null)
                        continue;
                    long ownerConnectionId = syncElement.ConnectionId;
                    bool toOwner = audience != ServerSyncAudience.SubscribersButOwner;
                    bool toOthers = audience != ServerSyncAudience.OwnerOnly;
                    if (syncBaseLine || !syncElement.CanSyncDelta())
                    {
                        // Reliably: each player has a state of the object, which stays until it is sent
                        if (toOwner && identity.Subscribers.Contains(ownerConnectionId) &&
                            Players.TryGetValue(ownerConnectionId, out tempPlayer) && tempPlayer.IsReady)
                        {
                            tempPlayer.SyncingStates.AppendDataSyncState(syncElement);
                        }
                        if (!toOthers)
                            continue;
                        foreach (long connectionId in identity.Subscribers)
                        {
                            if (connectionId == ownerConnectionId)
                                continue;
                            if (Players.TryGetValue(connectionId, out tempPlayer) && tempPlayer.IsReady)
                                tempPlayer.SyncingStates.AppendDataSyncState(syncElement);
                        }
                        continue;
                    }
                    // A field with a send interval waits until that long after its last update
                    if (syncElement.IsServerDeltaHeld(tick))
                        continue;
                    // As a delta, which is written in this pass or not at all: the element is kept once with its
                    // object, and a player has only the list of the objects to write (SyncDeltaDataToClient)
                    if (!identity.IsInSyncPass)
                        BeginSyncPass(identity);
                    identity.SyncPassElements.Add(syncElement);
                    identity.SyncPassAudiences.Add(audience);
                    if (toOwner && !identity.SyncPassOwnerQueued)
                    {
                        identity.SyncPassOwnerQueued = true;
                        if (identity.Subscribers.Contains(ownerConnectionId) &&
                            Players.TryGetValue(ownerConnectionId, out tempPlayer) && tempPlayer.IsReady)
                        {
                            tempPlayer.SyncPassDeltaObjects.Add(identity);
                        }
                    }
                    if (toOthers && !identity.SyncPassOthersQueued)
                    {
                        identity.SyncPassOthersQueued = true;
                        foreach (long connectionId in identity.Subscribers)
                        {
                            if (connectionId == ownerConnectionId)
                                continue;
                            if (Players.TryGetValue(connectionId, out tempPlayer) && tempPlayer.IsReady)
                                tempPlayer.SyncPassDeltaObjects.Add(identity);
                        }
                    }
                }

                s_mkSyncFilter.End();

                foreach (var playerKvp in Players)
                {
                    tempPlayer = playerKvp.Value;
                    if (!tempPlayer.IsReady)
                        continue;
                    s_mkSyncBaseline.Begin();
                    SyncGameStateToClient(tempPlayer);
                    s_mkSyncBaseline.End();
                    if (!syncBaseLine)
                    {
                        s_mkSyncDelta.Begin();
                        SyncDeltaDataToClient(tempPlayer);
                        s_mkSyncDelta.End();
                    }
                }
            }
            finally
            {
                // Bytes cached in this pass go stale once values change after it
                _useSyncWriteCache = false;
                EndSyncPass();
            }

            s_mkSynced.Begin();
            for (int i = _updatingServerSyncElements.Count - 1; i >= 0; --i)
            {
                if (_updatingServerSyncElements[i].IsRegisteredOnServer)
                    _updatingServerSyncElements[i].Synced(tick, syncBaseLine);
            }
            CompactServerSyncElements();
            s_mkSynced.End();
        }

        private void BeginSyncPass(LiteNetLibIdentity identity)
        {
            if (identity.SyncPassElements == null)
            {
                identity.SyncPassElements = new List<LiteNetLibSyncElement>();
                identity.SyncPassAudiences = new List<ServerSyncAudience>();
            }
            identity.IsInSyncPass = true;
            _syncPassIdentities.Add(identity);
        }

        /// <summary>
        /// Empties what the pass kept on objects and players, also when it did not get as far as writing it
        /// </summary>
        private void EndSyncPass()
        {
            if (_syncPassIdentities.Count == 0)
                return;
            for (int i = 0; i < _syncPassIdentities.Count; ++i)
            {
                LiteNetLibIdentity identity = _syncPassIdentities[i];
                identity.IsInSyncPass = false;
                identity.SyncPassOwnerQueued = false;
                identity.SyncPassOthersQueued = false;
                identity.SyncPassElements.Clear();
                identity.SyncPassAudiences.Clear();
            }
            _syncPassIdentities.Clear();
            foreach (LiteNetLibPlayer player in Players.Values)
            {
                player.SyncPassDeltaObjects.Clear();
            }
        }

        private static readonly Unity.Profiling.ProfilerMarker s_mkSyncFilter = new Unity.Profiling.ProfilerMarker("LNL.Sync.Filter (CanSyncFromServer)");
        private static readonly Unity.Profiling.ProfilerMarker s_mkSyncBaseline = new Unity.Profiling.ProfilerMarker("LNL.Sync.WriteBaseline");
        private static readonly Unity.Profiling.ProfilerMarker s_mkSyncDelta = new Unity.Profiling.ProfilerMarker("LNL.Sync.WriteDelta");
        private static readonly Unity.Profiling.ProfilerMarker s_mkSynced = new Unity.Profiling.ProfilerMarker("LNL.Sync.Synced");

        private void ProceedClientGameStateSync(uint tick)
        {
            // Client always sync baseline to server
            if (_updatingClientSyncElements.Count == 0)
                return;

            foreach (LiteNetLibSyncElement syncElement in _updatingClientSyncElements)
            {
                if (!syncElement.CanSyncFromOwnerClient())
                    continue;
                ClientSyncingStates.AppendDataSyncState(syncElement);
            }
            SyncGameStateToServer();

            for (int i = _updatingClientSyncElements.Count - 1; i >= 0; --i)
            {
                _updatingClientSyncElements[i].Synced(tick, true);
            }
        }

        private void SyncGameStateToClient(LiteNetLibPlayer player)
        {
            if (player.SyncingStates.States.Count == 0)
                return;
            foreach (var syncingStatesByChannelId in player.SyncingStates.States)
            {
                if (syncingStatesByChannelId.Value.Count == 0)
                    continue;
                uint tick = Tick;
                byte syncChannelId = syncingStatesByChannelId.Key;
                _gameStatesWriter.Reset();
                _gameStatesWriter.PutPackedUShort(GameMsgTypes.SyncBaseLine);
                _gameStatesWriter.PutPackedUInt(tick);
                int stateCountPosition = _gameStatesWriter.Length;
                _gameStatesWriter.Put((ushort)0);
                ushort stateCount = 0;
                foreach (var syncingStatesByObjectId in syncingStatesByChannelId.Value)
                {
                    GameStateSyncData syncData = syncingStatesByObjectId.Value;
                    if (syncData.StateType == GameStateSyncType.None)
                        continue;
                    _syncElementWriter.Reset();
                    bool wroteState = WriteServerGameState(_syncElementWriter, player,
                        syncingStatesByObjectId.Key, syncData, tick);
                    syncData.Reset();
                    if (!wroteState)
                        continue;

                    if (stateCount > 0 &&
                        (_gameStatesWriter.Length + _syncElementWriter.Length > TARGET_BASELINE_PACKET_SIZE ||
                         stateCount == ushort.MaxValue))
                    {
                        SendServerBaselinePacket(player, syncChannelId, stateCountPosition, stateCount);
                        _gameStatesWriter.Reset();
                        _gameStatesWriter.PutPackedUShort(GameMsgTypes.SyncBaseLine);
                        _gameStatesWriter.PutPackedUInt(tick);
                        stateCountPosition = _gameStatesWriter.Length;
                        _gameStatesWriter.Put((ushort)0);
                        stateCount = 0;
                    }

                    if (stateCount == 0 &&
                        _gameStatesWriter.Length + _syncElementWriter.Length > TARGET_BASELINE_PACKET_SIZE && LogWarn)
                    {
                        Logging.LogWarning(LogTag,
                            $"Single baseline state for object {syncingStatesByObjectId.Key} exceeds the {TARGET_BASELINE_PACKET_SIZE}-byte target; sending it intact.");
                    }
                    _gameStatesWriter.Put(_syncElementWriter.Data, 0, _syncElementWriter.Length);
                    ++stateCount;
                }
                if (stateCount > 0)
                    SendServerBaselinePacket(player, syncChannelId, stateCountPosition, stateCount);
                player.SyncingStates.ClearChannel(syncChannelId);
            }
        }

        private void SendServerBaselinePacket(LiteNetLibPlayer player, byte syncChannelId,
            int stateCountPosition, ushort stateCount)
        {
            int packetEnd = _gameStatesWriter.Length;
            _gameStatesWriter.SetPosition(stateCountPosition);
            _gameStatesWriter.Put(stateCount);
            _gameStatesWriter.SetPosition(packetEnd);
            ServerSendMessage(player.ConnectionId, syncChannelId, DeliveryMethod.ReliableOrdered, _gameStatesWriter);
        }

        private void SyncDeltaDataToClient(LiteNetLibPlayer player)
        {
            // Two sources: what the sync pass found for this player (the objects, each with its elements), and
            // states something else put in the player's own delta states
            Dictionary<uint, GameStateSyncData> queuedStates = player.SyncingDeltaStates.States;
            List<LiteNetLibIdentity> passObjects = player.SyncPassDeltaObjects;
            if (queuedStates.Count == 0 && passObjects.Count == 0)
                return;

            _gameStatesWriter.Reset();
            _gameStatesWriter.PutPackedUShort(GameMsgTypes.SyncDelta);
            uint tick = Tick;
            _gameStatesWriter.PutPackedUInt(tick);
            int tempLastPosition;
            int posBeforeWriteObjectCount = _gameStatesWriter.Length;
            ushort objectCount = 0;
            _gameStatesWriter.Put(objectCount);
            int posAfterWriteObjectCount = _gameStatesWriter.Length;
            foreach (var syncingStatesByObjectId in queuedStates)
            {
                _deltaObjectElements.Clear();
                foreach (LiteNetLibSyncElement syncElement in syncingStatesByObjectId.Value.SyncElements)
                {
                    _deltaObjectElements.Add(syncElement);
                }
                syncingStatesByObjectId.Value.SyncElements.Clear();
                WriteObject(syncingStatesByObjectId.Key, _deltaObjectElements);
            }
            for (int i = 0; i < passObjects.Count; ++i)
            {
                LiteNetLibIdentity identity = passObjects[i];
                List<LiteNetLibSyncElement> passElements = identity.SyncPassElements;
                List<ServerSyncAudience> passAudiences = identity.SyncPassAudiences;
                bool isOwner = identity.ConnectionId == player.ConnectionId;
                _deltaObjectElements.Clear();
                for (int j = 0; j < passElements.Count; ++j)
                {
                    // The object's other elements may be for its owner only, or for everyone but its owner
                    if (passAudiences[j] == (isOwner ? ServerSyncAudience.SubscribersButOwner : ServerSyncAudience.OwnerOnly))
                        continue;
                    _deltaObjectElements.Add(passElements[j]);
                }
                WriteObject(identity.ObjectId, _deltaObjectElements);
            }

            void WriteObject(uint objectId, List<LiteNetLibSyncElement> elements)
            {
                // No states to be synced, skip
                if (elements.Count == 0)
                    return;

                tempLastPosition = _gameStatesWriter.Length;
                bool isOverflow = tempLastPosition + 4 /*int (object ID)*/ + 2 /*short (data length) */ + 2 /*short (element count) */ > MAX_UNRELIABLE_PACKET_SIZE;
                if (isOverflow)
                {
                    // Set length of objects
                    _gameStatesWriter.SetPosition(posBeforeWriteObjectCount);
                    _gameStatesWriter.Put(objectCount);
                    _gameStatesWriter.SetPosition(tempLastPosition);
                    // Send data to client before writing data of current object, because it is overflowing
                    if (objectCount > 0)
                    {
                        try
                        {
                            ServerSendMessage(player.ConnectionId, 0, DeliveryMethod.Unreliable, _gameStatesWriter);
                        }
                        catch (TooBigPacketException)
                        {
                            Logging.LogError(LogTag, $"Too Big Packet {_gameStatesWriter.Length}");
                        }
                    }
                    _gameStatesWriter.SetPosition(posAfterWriteObjectCount);
                    // Reset object count after overflowed
                    objectCount = 0;
                }
                // Starting data writing for a new object
                int posBeforeWriteObjectId = _gameStatesWriter.Length;
                ++objectCount;
                _gameStatesWriter.PutPackedUInt(objectId);

                ushort dataLength = 0;
                ushort elementCount = 0;

                // Reserve position for data length
                int posBeforeWriteDataLength = _gameStatesWriter.Length;
                _gameStatesWriter.Put(dataLength);
                int posAfterWriteDataLength = _gameStatesWriter.Length;

                // Reserve position for element count
                int posBeforeWriteElementLength = _gameStatesWriter.Length;
                _gameStatesWriter.Put(elementCount);
                int posAfterWriteElementLength = _gameStatesWriter.Length;

                foreach (LiteNetLibSyncElement syncElement in elements)
                {
                    if (!syncElement.CanSendQueuedToClient(player))
                        continue;
                    _syncElementWriter.Reset();
                    _syncElementWriter.PutPackedUInt(objectId);
                    int objectIdLength = _syncElementWriter.Length;
                    WriteSyncElement(_syncElementWriter, syncElement, tick, false);
                    int elementLength = _syncElementWriter.Length - objectIdLength;
                    if (posAfterWriteObjectCount + objectIdLength + 2 * sizeof(ushort) + elementLength > MAX_UNRELIABLE_PACKET_SIZE)
                    {
                        // This element cannot fit even in an empty unreliable packet.
                        player.SyncingStates.AppendDataSyncState(syncElement);
                        continue;
                    }

                    tempLastPosition = _gameStatesWriter.Length;
                    _gameStatesWriter.Put(_syncElementWriter.Data, objectIdLength, elementLength);
                    int writtenPosition = _gameStatesWriter.Length;
                    isOverflow = writtenPosition > MAX_UNRELIABLE_PACKET_SIZE;
                    if (isOverflow)
                    {
                        // Did not any element for this object yet
                        if (elementCount == 0)
                            --objectCount;

                        // Set length of objects
                        _gameStatesWriter.SetPosition(posBeforeWriteObjectCount);
                        _gameStatesWriter.Put(objectCount);

                        // Set length of data
                        _gameStatesWriter.SetPosition(posBeforeWriteDataLength);
                        dataLength = (ushort)(tempLastPosition - posAfterWriteDataLength);
                        _gameStatesWriter.Put(dataLength);

                        // Set length of elements
                        _gameStatesWriter.SetPosition(posBeforeWriteElementLength);
                        _gameStatesWriter.Put(elementCount);

                        // Send data to client
                        _gameStatesWriter.SetPosition(tempLastPosition);
                        if (objectCount > 0)
                        {
                            try
                            {
                                ServerSendMessage(player.ConnectionId, 0, DeliveryMethod.Unreliable, _gameStatesWriter);
                            }
                            catch (TooBigPacketException)
                            {
                                Logging.LogError(LogTag, $"Too Big Packet {_gameStatesWriter.Length}");
                            }
                        }

                        // Reset data and write data for overflowed element
                        objectCount = 1;
                        dataLength = 0;
                        elementCount = 0;

                        _gameStatesWriter.SetPosition(posAfterWriteObjectCount);
                        posBeforeWriteObjectId = _gameStatesWriter.Length;
                        _gameStatesWriter.PutPackedUInt(objectId);

                        // Reserve position for data length
                        posBeforeWriteDataLength = _gameStatesWriter.Length;
                        _gameStatesWriter.Put(dataLength);
                        posAfterWriteDataLength = _gameStatesWriter.Length;

                        // Reserve position for element count
                        posBeforeWriteElementLength = _gameStatesWriter.Length;
                        _gameStatesWriter.Put(elementCount);
                        posAfterWriteElementLength = _gameStatesWriter.Length;

                        // Continue writing overflowed data
                        _gameStatesWriter.Put(_syncElementWriter.Data, objectIdLength, elementLength);
                    }
                    // Update written element count
                    ++elementCount;
                }
                if (elementCount == 0)
                {
                    _gameStatesWriter.SetPosition(posBeforeWriteObjectId);
                    --objectCount;
                    return;
                }
                tempLastPosition = _gameStatesWriter.Length;

                // Set length of data
                _gameStatesWriter.SetPosition(posBeforeWriteDataLength);
                dataLength = (ushort)(tempLastPosition - posAfterWriteDataLength);
                _gameStatesWriter.Put(dataLength);

                // Set length of elements
                _gameStatesWriter.SetPosition(posBeforeWriteElementLength);
                _gameStatesWriter.Put(elementCount);

                _gameStatesWriter.SetPosition(tempLastPosition);
            }

            // Set length of objects
            tempLastPosition = _gameStatesWriter.Length;
            _gameStatesWriter.SetPosition(posBeforeWriteObjectCount);
            _gameStatesWriter.Put(objectCount);

            // Send data to client
            _gameStatesWriter.SetPosition(tempLastPosition);
            if (objectCount > 0)
            {
                try
                {
                    ServerSendMessage(player.ConnectionId, 0, DeliveryMethod.Unreliable, _gameStatesWriter);
                }
                catch (TooBigPacketException)
                {
                    Logging.LogError(LogTag, $"Too Big Packet {_gameStatesWriter.Length}");
                }
            }

            // Clear written data
            player.SyncingDeltaStates.Clear();
            passObjects.Clear();
        }

        private void SyncGameStateToServer()
        {
            if (ClientSyncingStates.States.Count == 0)
                return;
            foreach (var syncingStatesByChannelId in ClientSyncingStates.States)
            {
                int statesCount = syncingStatesByChannelId.Value.Count;
                // No states to be synced, skip
                if (statesCount == 0)
                    continue;
                _gameStatesWriter.Reset();
                _gameStatesWriter.PutPackedUShort(GameMsgTypes.SyncBaseLine);
                byte syncChannelId = syncingStatesByChannelId.Key;
                ushort stateCount = WriteGameStateFromClient(_gameStatesWriter, syncChannelId, syncingStatesByChannelId.Value);
                if (stateCount > 0)
                {
                    // Send data to server
                    ClientSendMessage(syncChannelId, DeliveryMethod.ReliableOrdered, _gameStatesWriter);
                }
                ClientSyncingStates.ClearChannel(syncChannelId);
            }
        }

        internal void QueueOwnerOnlyStateOnOwnerChange(LiteNetLibIdentity identity, LiteNetLibPlayer previousOwner, LiteNetLibPlayer newOwner)
        {
            foreach (LiteNetLibSyncElement element in identity.SyncElements.Values)
            {
                LiteNetLibSyncField field = element as LiteNetLibSyncField;
                LiteNetLibSyncList syncList = element as LiteNetLibSyncList;
                if ((field == null || field.syncMode != LiteNetLibSyncFieldMode.ServerToOwnerClient) &&
                    (syncList == null || !syncList.forOwnerOnly))
                    continue;

                if (previousOwner != null)
                {
                    if (previousOwner.SyncingStates.States.TryGetValue(element.SyncChannelId, out Dictionary<uint, GameStateSyncData> channelStates) &&
                        channelStates.TryGetValue(identity.ObjectId, out GameStateSyncData baselineState) &&
                        baselineState.StateType == GameStateSyncType.Data)
                    {
                        baselineState.SyncElements.Remove(element);
                        if (syncList != null)
                            baselineState.RemoveFullListSync(syncList);
                    }
                    if (previousOwner.SyncingDeltaStates.States.TryGetValue(identity.ObjectId, out GameStateSyncData deltaState))
                        deltaState.SyncElements.Remove(element);
                }

                if (newOwner != null && element.CanSendQueuedToClient(newOwner) && newOwner.IsReady && identity.IsSpawned && identity.HasSubscriber(newOwner.ConnectionId))
                {
                    if (syncList != null)
                        newOwner.SyncingStates.AppendFullListSyncState(syncList);
                    else
                        newOwner.SyncingStates.AppendDataSyncState(field);
                }
            }
        }

        internal void RegisterServerSyncElement(LiteNetLibSyncElement syncElement)
        {
            syncElement.IsRegisteredOnServer = true;
            if (syncElement.IsInServerUpdateList)
                return;
            syncElement.IsInServerUpdateList = true;
            _updatingServerSyncElements.Add(syncElement);
        }

        internal void UnregisterServerSyncElement(LiteNetLibSyncElement syncElement)
        {
            // Only flagged here; CompactServerSyncElements drops it from the list once per sync pass.
            syncElement.IsRegisteredOnServer = false;
        }

        private void CompactServerSyncElements()
        {
            int count = _updatingServerSyncElements.Count;
            int write = 0;
            for (int i = 0; i < count; ++i)
            {
                LiteNetLibSyncElement syncElement = _updatingServerSyncElements[i];
                if (syncElement.IsRegisteredOnServer)
                    _updatingServerSyncElements[write++] = syncElement;
                else
                    syncElement.IsInServerUpdateList = false;
            }
            _updatingServerSyncElements.RemoveRange(write, count - write);
        }

        private void ClearServerSyncElements()
        {
            foreach (LiteNetLibSyncElement syncElement in _updatingServerSyncElements)
            {
                syncElement.IsRegisteredOnServer = false;
                syncElement.IsInServerUpdateList = false;
            }
            _updatingServerSyncElements.Clear();
        }

        internal void RegisterClientSyncElement(LiteNetLibSyncElement syncElement)
        {
            if (!_updatingClientSyncElements.Contains(syncElement))
                _updatingClientSyncElements.Add(syncElement);
        }

        internal void UnregisterClientSyncElement(LiteNetLibSyncElement syncElement)
        {
            _updatingClientSyncElements.Remove(syncElement);
        }
    }
}
