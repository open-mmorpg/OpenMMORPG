using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace MultiplayerARPG
{
    /// <summary>
    /// The last unreliable state a receiver got for an entity, kept per receiver connection to detect idle entities.
    /// </summary>
    public struct MovementSentState
    {
        public uint movementState;
        public byte extraMovementState;
        public EncodedPosition position;
        public byte compressedYAngle;
        public int repeats;
    }

    /// <summary>
    /// A state a non-quantized handler already wrote on the main thread, which goes into the receiver's packets
    /// ahead of the quantized states, as it always did.
    /// </summary>
    public struct MovementPrefixRecord
    {
        public uint objectId;
        public int offset;
        public int length;
        public bool reliably;
    }

    /// <summary>
    /// Where an entity's force appliers sit in the shared force byte blob: the packed count, then each applier,
    /// written on the main thread once per entity per tick.
    /// </summary>
    public struct MovementForceRange
    {
        public int offset;
        public int length;
    }

    /// <summary>
    /// Builds one receiver's movement packets for one tick, off the main thread: compression mode, distance send
    /// rate, idle skip, state serialization and packet splitting. The bytes match what
    /// <see cref="DefaultGridManagerComponent.WriteEntityServerState"/> and the old main-thread loop wrote,
    /// which MovementPacketJobTests checks against a copy of that loop.
    /// Output order, which the main thread sends in: the unreliable packets split off mid-loop, then the
    /// reliable packet, then the last unreliable packet when <see cref="finalUnreliable"/> is set.
    /// </summary>
    // Strict floats so Burst rounds the angle and position math like the managed QuantizedPosition and GridUtility
    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
    public struct MovementPacketJob : IJob
    {
        // Up to 5 bytes for the packed object ID and 4 for the state length, as the main-thread loop reserved
        public const int IdAndLengthSize = 9;

        [ReadOnly] public NativeArray<byte> header;
        [ReadOnly] public NativeHashMap<uint, MovementData> entityData;
        [ReadOnly] public NativeArray<uint> objectIds;
        [ReadOnly] public NativeHashMap<uint, MovementForceRange> forceRanges;
        [ReadOnly] public NativeArray<byte> forceBytes;
        [ReadOnly] public NativeArray<MovementPrefixRecord> prefixRecords;
        [ReadOnly] public NativeArray<byte> prefixBytes;
        public int prefixStart;
        public int prefixCount;
        public GridData gridData;
        public Vector3 receivingPlayerPosition;
        public uint sendTick;
        public int farSendEveryNTicks;
        public int midSendEveryNTicks;
        /// <summary>Entities with no owner connection (monsters), which use the monster send rates below.</summary>
        [ReadOnly] public NativeHashSet<uint> serverOwnedIds;
        public int monsterNearSendEveryNTicks;
        public int monsterMidSendEveryNTicks;
        public int monsterFarSendEveryNTicks;
        public int idleKeepAliveTicks;
        public int idleRepeatSends;
        public int maxUnreliablePacketSize;

        /// <summary>The receiver's compression mode per entity: last tick's on entry, this tick's on exit.</summary>
        public NativeHashMap<uint, byte> modes;
        public NativeHashMap<uint, MovementSentState> sentStates;

        public NativeList<byte> reliablePacket;
        public NativeList<byte> unreliablePackets;
        public NativeList<int> unreliablePacketLengths;
        /// <summary>[0] is 1 when the last unreliable packet is the end-of-tick one, sent after the reliable packet.</summary>
        public NativeArray<int> finalUnreliable;

        public void Execute()
        {
            NativeList<byte> unreliable = new NativeList<byte>(1024, Allocator.Temp);
            NativeList<byte> state = new NativeList<byte>(64, Allocator.Temp);
            NativeHashMap<uint, byte> newModes = new NativeHashMap<uint, byte>(objectIds.Length > 0 ? objectIds.Length : 1, Allocator.Temp);

            reliablePacket.Clear();
            unreliablePackets.Clear();
            unreliablePacketLengths.Clear();
            finalUnreliable[0] = 0;

            int countPos = header.Length;
            reliablePacket.AddRange(header);
            MovementBytes.PutInt(ref reliablePacket, 0);
            int reliableCount = 0;
            unreliable.AddRange(header);
            MovementBytes.PutInt(ref unreliable, 0);
            int afterCountPos = unreliable.Length;
            int unreliableCount = 0;

            for (int i = 0; i < prefixCount; ++i)
            {
                MovementPrefixRecord record = prefixRecords[prefixStart + i];
                state.Clear();
                state.AddRange(prefixBytes.GetSubArray(record.offset, record.length));
                AppendState(record.objectId, record.reliably, ref state, ref unreliable, ref unreliableCount, ref reliableCount, countPos, afterCountPos);
            }

            int resultCount = 0;
            for (int i = 0; i < objectIds.Length; ++i)
            {
                uint objectId = objectIds[i];
                if (!entityData.TryGetValue(objectId, out MovementData entity))
                    continue;
                resultCount++;

                // Fewer bits for far entities to save bandwidth, more for near ones so they stay accurate
                float dx = receivingPlayerPosition.x - entity.worldPosition.x;
                float dz = receivingPlayerPosition.z - entity.worldPosition.z;
                float distSq = dx * dx + dz * dz;
                int previousMode = modes.TryGetValue(objectId, out byte prev) ? prev : 0;
                int mode = GridUtility.GetCompressionMode(distSq, previousMode, gridData.range);
                newModes[objectId] = (byte)mode;

                bool reliably = entity.shouldSendReliably;
                // Distance send rate: reliable states (state changes) always go; unreliable position updates thin out with distance, staggered by object id
                if (!reliably)
                {
                    int every = serverOwnedIds.Contains(objectId)
                        ? (mode == 3 ? monsterFarSendEveryNTicks : mode == 4 ? monsterMidSendEveryNTicks : monsterNearSendEveryNTicks)
                        : (mode == 3 ? farSendEveryNTicks : mode == 4 ? midSendEveryNTicks : 1);
                    if (every > 1 && (sendTick + objectId) % (uint)every != 0)
                        continue;
                }

                MovementSentState current = new MovementSentState
                {
                    movementState = entity.movementState,
                    extraMovementState = entity.extraMovementState,
                    position = MovementBytes.EncodePosition(entity.worldPosition.x, entity.worldPosition.y, entity.worldPosition.z, gridData.cellSize, mode),
                    compressedYAngle = MovementBytes.CompressAngle(entity.yAngle),
                };
                bool hasForce = forceRanges.TryGetValue(objectId, out MovementForceRange force);

                // Idle skip: unreliable, identical to what this receiver last got, nothing pushing the entity
                MovementSentState sent = default;
                bool hasSent = false;
                bool trackIdle = idleKeepAliveTicks > 0 && !reliably && !hasForce;
                if (trackIdle)
                {
                    hasSent = sentStates.TryGetValue(objectId, out sent) && MovementBytes.IsSame(sent, current);
                    if (hasSent && sent.repeats >= idleRepeatSends &&
                        (sendTick + objectId) % (uint)idleKeepAliveTicks != 0)
                        continue;
                }

                state.Clear();
                MovementBytes.PutPackedULong(ref state, current.movementState);
                state.Add(current.extraMovementState);
                MovementBytes.PutQuantizedPosition(ref state, current.position);
                state.Add(current.compressedYAngle);
                if (hasForce)
                    state.AddRange(forceBytes.GetSubArray(force.offset, force.length));
                else
                    state.Add(0); // Packed count 0
                AppendState(objectId, reliably, ref state, ref unreliable, ref unreliableCount, ref reliableCount, countPos, afterCountPos);

                if (trackIdle)
                {
                    current.repeats = hasSent ? sent.repeats + 1 : 0;
                    sentStates[objectId] = current;
                }
                else
                {
                    // Reliable or forced send: the next unreliable state must go out
                    sentStates.Remove(objectId);
                }
            }

            // Entities that left this receiver's view: forget them so they resend when they come back
            if (sentStates.Count > resultCount)
            {
                NativeArray<uint> keys = sentStates.GetKeyArray(Allocator.Temp);
                for (int i = 0; i < keys.Length; ++i)
                {
                    if (!newModes.ContainsKey(keys[i]))
                        sentStates.Remove(keys[i]);
                }
            }

            modes.Clear();
            foreach (var kv in newModes)
                modes.TryAdd(kv.Key, kv.Value);

            if (reliableCount > 0)
                MovementBytes.SetInt(ref reliablePacket, countPos, reliableCount);
            else
                reliablePacket.Clear();
            if (unreliableCount > 0)
            {
                EmitUnreliable(ref unreliable, unreliableCount, countPos);
                finalUnreliable[0] = 1;
            }
        }

        private void AppendState(uint objectId, bool reliably, ref NativeList<byte> state, ref NativeList<byte> unreliable,
            ref int unreliableCount, ref int reliableCount, int countPos, int afterCountPos)
        {
            if (reliably)
            {
                MovementBytes.PutPackedULong(ref reliablePacket, objectId);
                MovementBytes.PutPackedULong(ref reliablePacket, (uint)state.Length);
                reliablePacket.AddRange(state.AsArray());
                reliableCount++;
                return;
            }
            if (unreliable.Length + state.Length + IdAndLengthSize >= maxUnreliablePacketSize)
            {
                EmitUnreliable(ref unreliable, unreliableCount, countPos);
                unreliableCount = 0;
                unreliable.ResizeUninitialized(afterCountPos);
            }
            MovementBytes.PutPackedULong(ref unreliable, objectId);
            MovementBytes.PutPackedULong(ref unreliable, (uint)state.Length);
            unreliable.AddRange(state.AsArray());
            unreliableCount++;
        }

        private void EmitUnreliable(ref NativeList<byte> unreliable, int count, int countPos)
        {
            MovementBytes.SetInt(ref unreliable, countPos, count);
            unreliablePackets.AddRange(unreliable.AsArray());
            unreliablePacketLengths.Add(unreliable.Length);
        }
    }

    /// <summary>
    /// Burst-safe copies of the writers the movement packets use. Each must give the same bytes as its
    /// NetDataWriter counterpart, which MovementPacketJobTests checks.
    /// </summary>
    public static class MovementBytes
    {
        /// <summary>Same bytes as NetDataWriter.Put(int): little-endian.</summary>
        public static void PutInt(ref NativeList<byte> buffer, int value)
        {
            buffer.Add((byte)value);
            buffer.Add((byte)(value >> 8));
            buffer.Add((byte)(value >> 16));
            buffer.Add((byte)(value >> 24));
        }

        public static void SetInt(ref NativeList<byte> buffer, int position, int value)
        {
            buffer[position] = (byte)value;
            buffer[position + 1] = (byte)(value >> 8);
            buffer[position + 2] = (byte)(value >> 16);
            buffer[position + 3] = (byte)(value >> 24);
        }

        /// <summary>Same bytes as NetDataWriterExtension.PutPackedULong (and PutPackedUInt).</summary>
        public static void PutPackedULong(ref NativeList<byte> buffer, ulong value)
        {
            if (value <= 240)
            {
                buffer.Add((byte)value);
                return;
            }
            if (value <= 2287)
            {
                buffer.Add((byte)((value - 240) / 256 + 241));
                buffer.Add((byte)((value - 240) % 256));
                return;
            }
            if (value <= 67823)
            {
                buffer.Add(249);
                buffer.Add((byte)((value - 2288) / 256));
                buffer.Add((byte)((value - 2288) % 256));
                return;
            }
            int byteCount;
            byte prefix;
            if (value <= 16777215) { prefix = 250; byteCount = 3; }
            else if (value <= 4294967295) { prefix = 251; byteCount = 4; }
            else if (value <= 1099511627775) { prefix = 252; byteCount = 5; }
            else if (value <= 281474976710655) { prefix = 253; byteCount = 6; }
            else if (value <= 72057594037927935) { prefix = 254; byteCount = 7; }
            else { prefix = 255; byteCount = 8; }
            buffer.Add(prefix);
            for (int i = 0; i < byteCount; ++i)
                buffer.Add((byte)((value >> (8 * i)) & 0xFF));
        }

        /// <summary>Same bytes as NetDataWriterExtension.PutPackedInt: zigzag, then packed.</summary>
        public static void PutPackedInt(ref NativeList<byte> buffer, int value)
        {
            PutPackedULong(ref buffer, (uint)((value << 1) ^ (value >> 31)));
        }

        /// <summary>Same bytes as QuantizedPositionNetDataExtensions.PutQuantizedPosition.</summary>
        public static void PutQuantizedPosition(ref NativeList<byte> buffer, in EncodedPosition position)
        {
            PutPackedInt(ref buffer, position.cellX);
            PutPackedInt(ref buffer, position.cellZ);
            PutPackedInt(ref buffer, position.cellY);
            ulong packed = position.packed;
            for (int i = 0; i < position.byteCount; ++i)
            {
                buffer.Add((byte)(packed & 0xFF));
                packed >>= 8;
            }
        }

        public static bool IsSame(in MovementSentState sent, in MovementSentState current)
        {
            return sent.movementState == current.movementState &&
                sent.extraMovementState == current.extraMovementState &&
                sent.compressedYAngle == current.compressedYAngle &&
                sent.position.mode == current.position.mode &&
                sent.position.cellX == current.position.cellX &&
                sent.position.cellY == current.position.cellY &&
                sent.position.cellZ == current.position.cellZ &&
                sent.position.packed == current.position.packed;
        }

        /// <summary>
        /// <see cref="GridUtility.CompressAngle"/> as Mono runs it: Mono multiplies floats in double precision before
        /// the truncation to byte, Burst in float, which can land one step lower.
        /// </summary>
        public static byte CompressAngle(float angle)
        {
            angle %= 360f;
            if (angle < 0) angle += 360f;
            return (byte)((double)angle * (double)(255f / 360f));
        }

        /// <summary>
        /// <see cref="QuantizedPosition.Encode"/> without its exceptions, which Burst can't compile. The mode always
        /// comes from GridUtility.GetCompressionMode (3 to 6) and the cell size from GridData (above 0).
        /// </summary>
        public static EncodedPosition EncodePosition(float x, float y, float z, float cellSize, int mode)
        {
            int xzBits, yBits;
            switch (mode)
            {
                case 3: xzBits = 10; yBits = 8; break;
                case 4: xzBits = 11; yBits = 11; break;
                case 5: xzBits = 14; yBits = 14; break;
                default: xzBits = 16; yBits = 16; break;
            }

            EncodedPosition result = new EncodedPosition();
            result.cellX = QuantizedPosition.GetCell(x, cellSize);
            result.cellY = QuantizedPosition.GetCell(y, cellSize);
            result.cellZ = QuantizedPosition.GetCell(z, cellSize);
            result.mode = (byte)mode;
            result.byteCount = (byte)((2 + xzBits + xzBits + yBits + 7) / 8);

            uint qx = QuantizedPosition.Quantize(x - (double)result.cellX * cellSize, cellSize, xzBits);
            uint qy = QuantizedPosition.Quantize(y - (double)result.cellY * cellSize, cellSize, yBits);
            uint qz = QuantizedPosition.Quantize(z - (double)result.cellZ * cellSize, cellSize, xzBits);

            int shift = 0;
            ulong packed = (ulong)(mode - QuantizedPosition.MinMode);
            shift += 2;
            packed |= (ulong)qx << shift;
            shift += xzBits;
            packed |= (ulong)qz << shift;
            shift += xzBits;
            packed |= (ulong)qy << shift;
            result.packed = packed;
            return result;
        }
    }
}
