using LiteNetLib.Utils;

namespace LiteNetLibManager
{
    /// <summary>
    /// Which of an object's subscribers the server syncs an element to
    /// </summary>
    internal enum ServerSyncAudience : byte
    {
        None,
        Subscribers,
        OwnerOnly,
        SubscribersButOwner,
    }

    [System.Serializable]
    public abstract class LiteNetLibSyncElement : LiteNetLibElement, System.IEquatable<LiteNetLibSyncElement>
    {
        public abstract byte ElementType { get; }

        // Server update-list bookkeeping, kept on the element so register/unregister are O(1).
        // A hashed set can't be used: GetHashCode includes IsSpawned, which changes.
        internal bool IsRegisteredOnServer;
        internal bool IsInServerUpdateList;
        // Per-sync-pass serialize cache: where this element's delta bytes sit in the manager's shared writer.
        internal int CachedWriteGeneration;
        internal int CachedWriteOffset;
        internal int CachedWriteLength;

        /// <summary>
        /// Which subscribers the server syncs this element to in a base-line or a delta pass. It does not depend
        /// on the player, so a sync pass asks it once for an element and not once for each subscriber: most
        /// elements in the update list have sent their changes and are only waiting for the next base-line
        /// </summary>
        internal virtual ServerSyncAudience GetServerSyncAudience(bool isBaseLine)
        {
            return ServerSyncAudience.Subscribers;
        }

        internal bool CanSyncFromServer(LiteNetLibPlayer player, bool isBaseLine)
        {
            switch (GetServerSyncAudience(isBaseLine))
            {
                case ServerSyncAudience.None:
                    return false;
                case ServerSyncAudience.OwnerOnly:
                    if (ConnectionId != player.ConnectionId)
                        return false;
                    break;
                case ServerSyncAudience.SubscribersButOwner:
                    if (ConnectionId == player.ConnectionId)
                        return false;
                    break;
            }
            return Identity.Subscribers.Contains(player.ConnectionId);
        }

        /// <summary>
        /// Does the server keep this element's delta back in the sync pass of this tick? It is asked for an
        /// element which has a delta to send, and one which is kept back stays as it is for a later pass
        /// </summary>
        internal virtual bool IsServerDeltaHeld(uint tick)
        {
            return false;
        }

        internal virtual bool CanSendQueuedToClient(LiteNetLibPlayer player)
        {
            return true;
        }

        internal virtual bool CanSyncFromOwnerClient()
        {
            return false;
        }

        /// <summary>
        /// Does the server take this element's state from the client which owns the object? The other side of
        /// `CanSyncFromOwnerClient`, which that client asks before it sends: a changed client does not ask
        /// </summary>
        internal virtual bool CanReceiveFromOwnerClient()
        {
            return false;
        }

        internal virtual bool CanSyncDelta()
        {
            return false;
        }

        internal abstract void Reset();
        internal abstract void WriteSyncData(uint tick, bool initial, NetDataWriter writer);
        internal abstract void ReadSyncData(uint tick, bool initial, NetDataReader reader);

        public void RegisterUpdating()
        {
            if (!IsSpawned)
                return;
            if (Manager == null)
                return;
            if (Manager.IsServer)
                Manager.RegisterServerSyncElement(this);
            else
                Manager.RegisterClientSyncElement(this);
        }

        public void UnregisterUpdating()
        {
            if (Manager == null)
                return;
            if (Manager.IsServer)
                Manager.UnregisterServerSyncElement(this);
            else
                Manager.UnregisterClientSyncElement(this);
        }

        public virtual void Synced(uint tick, bool isBaseLine)
        {
            UnregisterUpdating();
        }

        public bool Equals(LiteNetLibSyncElement other)
        {
            return IsSpawned == other.IsSpawned &&
                ElementType == other.ElementType &&
                SyncChannelId == other.SyncChannelId &&
                ObjectId == other.ObjectId &&
                ElementId == other.ElementId;
        }

        public override bool Equals(object obj)
        {
            return obj is LiteNetLibSyncElement other && Equals(other);
        }

        public override int GetHashCode()
        {
            /*
             * unchecked: avoids exceptions on overflow (safe for hash codes).
             * 17 and 31 are classic seed and multiplier primes (good hash distribution).
             */
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + IsSpawned.GetHashCode();
                hash = hash * 31 + ElementType.GetHashCode();
                hash = hash * 31 + ObjectId.GetHashCode();
                hash = hash * 31 + ElementId.GetHashCode();
                return hash;
            }
        }
    }
}
