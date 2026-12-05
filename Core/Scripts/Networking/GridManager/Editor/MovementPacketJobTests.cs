using System.Collections.Generic;
using LiteNetLib;
using LiteNetLib.Utils;
using LiteNetLibManager;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace MultiplayerARPG
{
    /// <summary>
    /// MovementPacketJob must send the same packets, byte for byte and in the same order, as the main-thread loop
    /// it replaced. <see cref="ReferenceTick"/> is that loop (BaseGameNetworkManager.SendServerEntityMovementStateJob
    /// pass 2, with the old MovementJob and DefaultGridManagerComponent.WriteEntityServerState) over plain inputs.
    /// </summary>
    public class MovementPacketJobTests
    {
        private const int MaxUnreliablePacketSize = LiteNetLibGameManager.MAX_UNRELIABLE_PACKET_SIZE;
        private const int Far = 6, Mid = 3, KeepAlive = 5, Repeats = 2;
        private const int MonsterNear = 2, MonsterMid = 3, MonsterFar = 4;

        private struct Prefix
        {
            public uint objectId;
            public byte[] bytes;
            public bool reliably;
        }

        private struct RefSent
        {
            public uint movementState;
            public byte extraMovementState;
            public EncodedPosition position;
            public byte compressedYAngle;
            public int repeats;
        }

        private class Receiver
        {
            public Vector3 position;
            public NativeHashMap<uint, byte> refModes;
            public Dictionary<uint, RefSent> refSent = new Dictionary<uint, RefSent>();
            public NativeHashMap<uint, byte> jobModes;
            public NativeHashMap<uint, MovementSentState> jobSent;
        }

        [Test]
        public void PackedWriters_MatchNetDataWriter()
        {
            ulong[] values = { 0, 1, 240, 241, 2287, 2288, 67823, 67824, 16777215, 16777216, 4294967295, 4294967296,
                1099511627775, 1099511627776, 281474976710655, 281474976710656, 72057594037927935, 72057594037927936, ulong.MaxValue };
            var list = new NativeList<byte>(64, Allocator.Temp);
            var writer = new NetDataWriter();
            foreach (ulong value in values)
            {
                list.Clear();
                writer.Reset();
                MovementBytes.PutPackedULong(ref list, value);
                writer.PutPackedULong(value);
                CollectionAssert.AreEqual(writer.CopyData(), list.AsArray().ToArray(), $"PutPackedULong({value})");
            }
            int[] ints = { 0, 1, -1, 120, -121, 1143, -1144, int.MaxValue, int.MinValue };
            foreach (int value in ints)
            {
                list.Clear();
                writer.Reset();
                MovementBytes.PutPackedInt(ref list, value);
                writer.PutPackedInt(value);
                CollectionAssert.AreEqual(writer.CopyData(), list.AsArray().ToArray(), $"PutPackedInt({value})");
                list.Clear();
                writer.Reset();
                MovementBytes.PutInt(ref list, value);
                writer.Put(value);
                CollectionAssert.AreEqual(writer.CopyData(), list.AsArray().ToArray(), $"Put(int {value})");
            }
            list.Dispose();
        }

        [Test]
        public void EncodePosition_MatchesQuantizedPosition()
        {
            var random = new System.Random(7);
            for (int i = 0; i < 20000; ++i)
            {
                float x = (float)(random.NextDouble() * 40000 - 20000);
                float y = (float)(random.NextDouble() * 2000 - 1000);
                float z = (float)(random.NextDouble() * 40000 - 20000);
                int mode = random.Next(3, 7);
                EncodedPosition expected = QuantizedPosition.Encode(x, y, z, 128, mode);
                EncodedPosition actual = MovementBytes.EncodePosition(x, y, z, 128, mode);
                Assert.AreEqual(expected.cellX, actual.cellX);
                Assert.AreEqual(expected.cellY, actual.cellY);
                Assert.AreEqual(expected.cellZ, actual.cellZ);
                Assert.AreEqual(expected.mode, actual.mode);
                Assert.AreEqual(expected.byteCount, actual.byteCount);
                Assert.AreEqual(expected.packed, actual.packed, $"({x}, {y}, {z}) mode {mode}");
            }
        }

        [Test]
        public void Job_SendsSamePacketsAsMainThreadLoop()
        {
            var random = new System.Random(12345);
            GridData gridData = new GridData(128, CompressionRange.Default);
            const int entityCount = 320;
            var positions = new Vector3[entityCount];
            var angles = new float[entityCount];
            for (int i = 0; i < entityCount; ++i)
            {
                positions[i] = new Vector3(random.Next(-150, 150) + (float)random.NextDouble(), random.Next(-5, 30), random.Next(-150, 150) + (float)random.NextDouble());
                angles[i] = random.Next(-720, 720);
            }

            var receivers = new List<Receiver>();
            for (int r = 0; r < 4; ++r)
            {
                receivers.Add(new Receiver
                {
                    position = new Vector3(random.Next(-100, 100), 0, random.Next(-100, 100)),
                    refModes = new NativeHashMap<uint, byte>(64, Allocator.Persistent),
                    jobModes = new NativeHashMap<uint, byte>(64, Allocator.Persistent),
                    jobSent = new NativeHashMap<uint, MovementSentState>(64, Allocator.Persistent),
                });
            }

            try
            {
                for (uint tick = 1; tick <= 40; ++tick)
                {
                    // A third of the entities move each tick, the rest sit idle
                    var data = new Dictionary<uint, MovementData>();
                    var forces = new Dictionary<uint, List<EntityMovementForceApplier>>();
                    for (int i = 0; i < entityCount; ++i)
                    {
                        if (random.Next(3) == 0)
                        {
                            positions[i] += new Vector3((float)random.NextDouble() * 4 - 2, 0, (float)random.NextDouble() * 4 - 2);
                            angles[i] += random.Next(-30, 30);
                        }
                        uint objectId = (uint)(i + 1) * 7;
                        data[objectId] = new MovementData
                        {
                            movementState = random.Next(10) == 0 ? (uint)random.Next(0, 5000) : 1u,
                            extraMovementState = (byte)(random.Next(8) == 0 ? 2 : 0),
                            worldPosition = new float3(positions[i].x, positions[i].y, positions[i].z),
                            yAngle = angles[i],
                            shouldSendReliably = random.Next(15) == 0,
                        };
                        if (random.Next(12) == 0)
                        {
                            var list = new List<EntityMovementForceApplier>();
                            int count = random.Next(0, 3);
                            for (int f = 0; f < count; ++f)
                                list.Add(new EntityMovementForceApplier().Apply(default, UnityEngine.Random.onUnitSphere, ApplyMovementForceSourceType.None, 0, 0, 5f, 2f, 1f));
                            forces[objectId] = list;
                        }
                    }
                    long timestamp = 1_000_000 + tick * 50;

                    for (int r = 0; r < receivers.Count; ++r)
                    {
                        // Receiver 0 sees nothing, receiver 1 sees nearly everything (several unreliable splits), the others a changing subset
                        var ids = new List<uint>();
                        if (r > 0)
                        {
                            foreach (uint objectId in data.Keys)
                            {
                                if (r == 1 ? random.Next(20) != 0 : random.Next(3) == 0)
                                    ids.Add(objectId);
                            }
                            // An id with no movement data this tick
                            ids.Add(999999);
                        }
                        var prefixes = new List<Prefix>();
                        if (r == 2)
                        {
                            int count = random.Next(0, 6);
                            for (int p = 0; p < count; ++p)
                            {
                                var bytes = new byte[random.Next(3, 60)];
                                random.NextBytes(bytes);
                                prefixes.Add(new Prefix { objectId = (uint)(5000 + p), bytes = bytes, reliably = random.Next(4) == 0 });
                            }
                            // A state almost as big as a packet, which sends a header-only packet ahead of it
                            if (tick % 7 == 0)
                            {
                                var big = new byte[1005];
                                random.NextBytes(big);
                                prefixes.Add(new Prefix { objectId = 6000, bytes = big, reliably = false });
                            }
                        }

                        List<(DeliveryMethod, byte[])> expected = ReferenceTick(receivers[r], ids, data, forces, prefixes, gridData, tick, timestamp);
                        List<(DeliveryMethod, byte[])> actual = JobTick(receivers[r], ids, data, forces, prefixes, gridData, tick, timestamp);

                        Assert.AreEqual(expected.Count, actual.Count, $"tick {tick} receiver {r}: packet count");
                        for (int i = 0; i < expected.Count; ++i)
                        {
                            Assert.AreEqual(expected[i].Item1, actual[i].Item1, $"tick {tick} receiver {r} packet {i}: delivery");
                            CollectionAssert.AreEqual(expected[i].Item2, actual[i].Item2, $"tick {tick} receiver {r} packet {i}: bytes");
                        }
                        AssertSameState(receivers[r], $"tick {tick} receiver {r}");
                    }
                }
            }
            finally
            {
                foreach (Receiver receiver in receivers)
                {
                    receiver.refModes.Dispose();
                    receiver.jobModes.Dispose();
                    receiver.jobSent.Dispose();
                }
            }
        }

        private static void AssertSameState(Receiver receiver, string context)
        {
            Assert.AreEqual(receiver.refModes.Count, receiver.jobModes.Count, $"{context}: mode count");
            foreach (var kv in receiver.refModes)
            {
                Assert.IsTrue(receiver.jobModes.TryGetValue(kv.Key, out byte mode), $"{context}: mode of {kv.Key} missing");
                Assert.AreEqual(kv.Value, mode, $"{context}: mode of {kv.Key}");
            }
            Assert.AreEqual(receiver.refSent.Count, receiver.jobSent.Count, $"{context}: sent state count");
            foreach (var kv in receiver.refSent)
            {
                Assert.IsTrue(receiver.jobSent.TryGetValue(kv.Key, out MovementSentState sent), $"{context}: sent state of {kv.Key} missing");
                Assert.AreEqual(kv.Value.repeats, sent.repeats, $"{context}: repeats of {kv.Key}");
                Assert.AreEqual(kv.Value.position.packed, sent.position.packed, $"{context}: position of {kv.Key}");
                Assert.AreEqual(kv.Value.movementState, sent.movementState, $"{context}: state of {kv.Key}");
            }
        }

        private static List<(DeliveryMethod, byte[])> JobTick(Receiver receiver, List<uint> ids, Dictionary<uint, MovementData> data,
            Dictionary<uint, List<EntityMovementForceApplier>> forces, List<Prefix> prefixes, GridData gridData, uint tick, long timestamp,
            IEnumerable<uint> serverOwned = null)
        {
            var headerWriter = new NetDataWriter();
            TransportHandler.WritePacket(headerWriter, GameNetworkingConsts.EntityState);
            headerWriter.PutPackedLong(timestamp);
            var forceWriter = new NetDataWriter();
            var forceRanges = new NativeHashMap<uint, MovementForceRange>(16, Allocator.TempJob);
            foreach (var kv in forces)
            {
                if (kv.Value.Count == 0)
                    continue;
                int offset = forceWriter.Length;
                forceWriter.PutPackedUInt((uint)kv.Value.Count);
                foreach (EntityMovementForceApplier applier in kv.Value)
                    forceWriter.PutValue(applier);
                forceRanges[kv.Key] = new MovementForceRange { offset = offset, length = forceWriter.Length - offset };
            }
            var prefixWriter = new NetDataWriter();
            var records = new NativeArray<MovementPrefixRecord>(Mathf.Max(1, prefixes.Count), Allocator.TempJob);
            for (int i = 0; i < prefixes.Count; ++i)
            {
                records[i] = new MovementPrefixRecord { objectId = prefixes[i].objectId, offset = prefixWriter.Length, length = prefixes[i].bytes.Length, reliably = prefixes[i].reliably };
                prefixWriter.Put(prefixes[i].bytes, 0, prefixes[i].bytes.Length);
            }
            var entityData = new NativeHashMap<uint, MovementData>(data.Count, Allocator.TempJob);
            foreach (var kv in data)
                entityData[kv.Key] = kv.Value;
            var header = new NativeArray<byte>(headerWriter.CopyData(), Allocator.TempJob);
            var forceBytes = new NativeArray<byte>(forceWriter.Length > 0 ? forceWriter.CopyData() : new byte[1], Allocator.TempJob);
            var prefixBytes = new NativeArray<byte>(prefixWriter.Length > 0 ? prefixWriter.CopyData() : new byte[1], Allocator.TempJob);
            var objectIds = new NativeArray<uint>(ids.ToArray(), Allocator.TempJob);
            var reliablePacket = new NativeList<byte>(Allocator.TempJob);
            var unreliablePackets = new NativeList<byte>(Allocator.TempJob);
            var unreliablePacketLengths = new NativeList<int>(Allocator.TempJob);
            var finalUnreliable = new NativeArray<int>(1, Allocator.TempJob);
            var serverOwnedIds = new NativeHashSet<uint>(4, Allocator.TempJob);
            if (serverOwned != null)
            {
                foreach (uint objectId in serverOwned)
                    serverOwnedIds.Add(objectId);
            }
            try
            {
                new MovementPacketJob
                {
                    header = header,
                    entityData = entityData,
                    objectIds = objectIds,
                    forceRanges = forceRanges,
                    forceBytes = forceBytes,
                    prefixRecords = records,
                    prefixBytes = prefixBytes,
                    prefixStart = 0,
                    prefixCount = prefixes.Count,
                    gridData = gridData,
                    receivingPlayerPosition = receiver.position,
                    sendTick = tick,
                    farSendEveryNTicks = Far,
                    midSendEveryNTicks = Mid,
                    serverOwnedIds = serverOwnedIds,
                    monsterNearSendEveryNTicks = MonsterNear,
                    monsterMidSendEveryNTicks = MonsterMid,
                    monsterFarSendEveryNTicks = MonsterFar,
                    idleKeepAliveTicks = KeepAlive,
                    idleRepeatSends = Repeats,
                    maxUnreliablePacketSize = MaxUnreliablePacketSize,
                    modes = receiver.jobModes,
                    sentStates = receiver.jobSent,
                    reliablePacket = reliablePacket,
                    unreliablePackets = unreliablePackets,
                    unreliablePacketLengths = unreliablePacketLengths,
                    finalUnreliable = finalUnreliable,
                }.Run();

                // Same send order as BaseGameNetworkManager's pass 2
                var packets = new List<(DeliveryMethod, byte[])>();
                int packetCount = unreliablePacketLengths.Length;
                int splitCount = finalUnreliable[0] == 1 ? packetCount - 1 : packetCount;
                int packetOffset = 0;
                for (int i = 0; i < packetCount; ++i)
                {
                    if (i == splitCount && reliablePacket.Length > 0)
                        packets.Add((DeliveryMethod.ReliableOrdered, reliablePacket.AsArray().ToArray()));
                    packets.Add((DeliveryMethod.Unreliable, unreliablePackets.AsArray().GetSubArray(packetOffset, unreliablePacketLengths[i]).ToArray()));
                    packetOffset += unreliablePacketLengths[i];
                }
                if (splitCount == packetCount && reliablePacket.Length > 0)
                    packets.Add((DeliveryMethod.ReliableOrdered, reliablePacket.AsArray().ToArray()));
                return packets;
            }
            finally
            {
                forceRanges.Dispose();
                records.Dispose();
                entityData.Dispose();
                header.Dispose();
                forceBytes.Dispose();
                prefixBytes.Dispose();
                objectIds.Dispose();
                reliablePacket.Dispose();
                unreliablePackets.Dispose();
                unreliablePacketLengths.Dispose();
                finalUnreliable.Dispose();
                serverOwnedIds.Dispose();
            }
        }

        [Test]
        public void Job_ServerOwnedEntities_UseMonsterSendRates()
        {
            Assert.AreEqual(12, CountSends(5f, false), "player near");
            Assert.AreEqual(12 / Far, CountSends(100f, false), "player far");
            Assert.AreEqual(12 / MonsterNear, CountSends(5f, true), "monster near");
            Assert.AreEqual(12 / MonsterMid, CountSends(30f, true), "monster mid");
            Assert.AreEqual(12 / MonsterFar, CountSends(100f, true), "monster far");
        }

        [Test]
        public void Job_EntitySwappedOutOfView_ResendsWhenBack()
        {
            // Idle entity A leaves view in the same pass entity B enters (visible count unchanged, B reliable so not tracked); A must send at once when it returns
            const uint a = 100, b = 200;
            GridData gridData = new GridData(128, CompressionRange.Default);
            var receiver = new Receiver
            {
                position = Vector3.zero,
                jobModes = new NativeHashMap<uint, byte>(4, Allocator.Persistent),
                jobSent = new NativeHashMap<uint, MovementSentState>(4, Allocator.Persistent),
            };
            try
            {
                var data = new Dictionary<uint, MovementData>
                {
                    // Far, so A re-enters view at the same compression mode it left with and the stale state would match
                    [a] = new MovementData { movementState = 1u, worldPosition = new float3(100, 0, 0) },
                    [b] = new MovementData { movementState = 1u, worldPosition = new float3(3, 0, 0), shouldSendReliably = true },
                };
                var noForces = new Dictionary<uint, List<EntityMovementForceApplier>>();
                uint tick = 1;
                // Only A's far send ticks that are not its keep-alive tick, so only a forgotten sent state can make A send
                List<(DeliveryMethod, byte[])> Tick(uint id)
                {
                    while ((tick + a) % (uint)Far != 0 || (tick + a) % (uint)KeepAlive == 0)
                        tick++;
                    return JobTick(receiver, new List<uint> { id }, data, noForces, new List<Prefix>(), gridData, tick++, 1_000_000 + tick * 50);
                }
                int settle = 0;
                while (Tick(a).Count > 0)
                    Assert.Less(++settle, 20, "idle A never skipped");
                Tick(b);
                Assert.AreEqual(1, Tick(a).Count, "A sent when it comes back into view");
            }
            finally
            {
                receiver.jobModes.Dispose();
                receiver.jobSent.Dispose();
            }
        }

        // One moving entity at a fixed distance from one receiver: how many of 12 ticks send it, after warm-up ticks settle its compression mode
        private static int CountSends(float distance, bool serverOwned)
        {
            const uint objectId = 77;
            GridData gridData = new GridData(128, CompressionRange.Default);
            var receiver = new Receiver
            {
                position = Vector3.zero,
                jobModes = new NativeHashMap<uint, byte>(4, Allocator.Persistent),
                jobSent = new NativeHashMap<uint, MovementSentState>(4, Allocator.Persistent),
            };
            try
            {
                int sends = 0;
                for (uint tick = 1; tick <= 24; ++tick)
                {
                    var data = new Dictionary<uint, MovementData>
                    {
                        // The angle changes every tick so the idle skip never hides a send
                        [objectId] = new MovementData { movementState = 1u, worldPosition = new float3(distance, 0, 0), yAngle = tick * 10f },
                    };
                    List<(DeliveryMethod, byte[])> packets = JobTick(receiver, new List<uint> { objectId }, data,
                        new Dictionary<uint, List<EntityMovementForceApplier>>(), new List<Prefix>(), gridData, tick, 1_000_000 + tick * 50,
                        serverOwned ? new[] { objectId } : null);
                    if (tick > 12 && packets.Count > 0)
                        sends++;
                }
                return sends;
            }
            finally
            {
                receiver.jobModes.Dispose();
                receiver.jobSent.Dispose();
            }
        }

        /// <summary>The main-thread loop MovementPacketJob replaced, as it was, for one receiver and one tick.</summary>
        private static List<(DeliveryMethod, byte[])> ReferenceTick(Receiver receiver, List<uint> ids, Dictionary<uint, MovementData> data,
            Dictionary<uint, List<EntityMovementForceApplier>> forces, List<Prefix> prefixes, GridData gridData, uint tick, long writeTimestamp)
        {
            var packets = new List<(DeliveryMethod, byte[])>();
            var reliableWriter = new NetDataWriter();
            var unreliableWriter = new NetDataWriter();
            var stateDataWriter = new NetDataWriter();
            int posBeforeWriteReliableStateCount;
            int reliableStateCount;
            int posBeforeWriteUnreliableStateCount = 0;
            int unreliableStateCount = 0;
            int posAfterWriteUnreliableStateCount = 0;

            void SendUnreliablePacket()
            {
                int lastPosition = unreliableWriter.Length;
                unreliableWriter.SetPosition(posBeforeWriteUnreliableStateCount);
                unreliableWriter.Put(unreliableStateCount);
                unreliableWriter.SetPosition(lastPosition);
                packets.Add((DeliveryMethod.Unreliable, unreliableWriter.CopyData()));
            }

            void AppendState(uint objectId, bool reliably)
            {
                if (reliably)
                {
                    reliableWriter.PutPackedUInt(objectId);
                    reliableWriter.PutPackedUInt((uint)stateDataWriter.Length);
                    reliableWriter.Put(stateDataWriter.Data, 0, stateDataWriter.Length);
                    reliableStateCount++;
                    return;
                }
                const byte idAndLengthSize = 9;
                if (unreliableWriter.Length + stateDataWriter.Length + idAndLengthSize >= MaxUnreliablePacketSize)
                {
                    SendUnreliablePacket();
                    unreliableStateCount = 0;
                    unreliableWriter.SetPosition(posAfterWriteUnreliableStateCount);
                }
                unreliableWriter.PutPackedUInt(objectId);
                unreliableWriter.PutPackedUInt((uint)stateDataWriter.Length);
                unreliableWriter.Put(stateDataWriter.Data, 0, stateDataWriter.Length);
                unreliableStateCount++;
            }

            // The old per-player MovementJob
            var objectIds = new NativeArray<uint>(ids.ToArray(), Allocator.TempJob);
            var entityData = new NativeHashMap<uint, MovementData>(data.Count, Allocator.TempJob);
            foreach (var kv in data)
                entityData[kv.Key] = kv.Value;
            var results = new NativeList<MovementResult>(Mathf.Max(1, ids.Count), Allocator.TempJob);
            var modes = new NativeHashMap<uint, byte>(Mathf.Max(1, ids.Count), Allocator.TempJob);
            try
            {
                new MovementJob
                {
                    previousModes = receiver.refModes,
                    gridData = gridData,
                    objectIds = objectIds,
                    entityData = entityData,
                    receivingPlayerPosition = receiver.position,
                    movementResults = results,
                    ModesResults = modes,
                }.Run();

                TransportHandler.WritePacket(reliableWriter, GameNetworkingConsts.EntityState);
                reliableWriter.PutPackedLong(writeTimestamp);
                posBeforeWriteReliableStateCount = reliableWriter.Length;
                reliableStateCount = 0;
                reliableWriter.Put(reliableStateCount);

                TransportHandler.WritePacket(unreliableWriter, GameNetworkingConsts.EntityState);
                unreliableWriter.PutPackedLong(writeTimestamp);
                posBeforeWriteUnreliableStateCount = unreliableWriter.Length;
                unreliableStateCount = 0;
                unreliableWriter.Put(unreliableStateCount);
                posAfterWriteUnreliableStateCount = unreliableWriter.Length;

                foreach (Prefix prefix in prefixes)
                {
                    stateDataWriter.Reset();
                    stateDataWriter.Put(prefix.bytes, 0, prefix.bytes.Length);
                    AppendState(prefix.objectId, prefix.reliably);
                }

                receiver.refModes.Clear();
                foreach (var kv in modes)
                    receiver.refModes.TryAdd(kv.Key, kv.Value);

                Dictionary<uint, RefSent> sentStates = receiver.refSent;
                foreach (MovementResult movementResult in results)
                {
                    if (!movementResult.reliably && modes.TryGetValue(movementResult.objectId, out byte mode))
                    {
                        int every = mode == 3 ? Far : mode == 4 ? Mid : 1;
                        if (every > 1 && (tick + movementResult.objectId) % (uint)every != 0)
                            continue;
                    }
                    stateDataWriter.Reset();
                    forces.TryGetValue(movementResult.objectId, out List<EntityMovementForceApplier> entityForceAppliers);
                    RefSent sent = default;
                    bool hasSent = false;
                    bool trackIdle = KeepAlive > 0 && !movementResult.reliably &&
                        (entityForceAppliers == null || entityForceAppliers.Count == 0);
                    if (trackIdle)
                    {
                        hasSent = sentStates.TryGetValue(movementResult.objectId, out sent) &&
                            sent.movementState == movementResult.movementState &&
                            sent.extraMovementState == movementResult.extraMovementState &&
                            sent.compressedYAngle == movementResult.compressedYAngle &&
                            sent.position.mode == movementResult.position.mode &&
                            sent.position.cellX == movementResult.position.cellX &&
                            sent.position.cellY == movementResult.position.cellY &&
                            sent.position.cellZ == movementResult.position.cellZ &&
                            sent.position.packed == movementResult.position.packed;
                        if (hasSent && sent.repeats >= Repeats &&
                            (tick + movementResult.objectId) % (uint)KeepAlive != 0)
                            continue;
                    }
                    // DefaultGridManagerComponent.WriteEntityServerState
                    stateDataWriter.PutPackedUInt(movementResult.movementState);
                    stateDataWriter.Put(movementResult.extraMovementState);
                    stateDataWriter.PutQuantizedPosition(movementResult.position);
                    stateDataWriter.Put(movementResult.compressedYAngle);
                    int forceCount = entityForceAppliers == null ? 0 : entityForceAppliers.Count;
                    stateDataWriter.PutPackedUInt((uint)forceCount);
                    for (int i = 0; i < forceCount; ++i)
                        stateDataWriter.PutValue(entityForceAppliers[i]);

                    AppendState(movementResult.objectId, movementResult.reliably);
                    if (trackIdle)
                    {
                        sentStates[movementResult.objectId] = new RefSent
                        {
                            movementState = movementResult.movementState,
                            extraMovementState = movementResult.extraMovementState,
                            position = movementResult.position,
                            compressedYAngle = movementResult.compressedYAngle,
                            repeats = hasSent ? sent.repeats + 1 : 0,
                        };
                    }
                    else
                    {
                        sentStates.Remove(movementResult.objectId);
                    }
                }
                var stale = new List<uint>();
                foreach (uint id in sentStates.Keys)
                {
                    if (!modes.ContainsKey(id))
                        stale.Add(id);
                }
                foreach (uint id in stale)
                    sentStates.Remove(id);

                if (reliableStateCount > 0)
                {
                    int lastPosition = reliableWriter.Length;
                    reliableWriter.SetPosition(posBeforeWriteReliableStateCount);
                    reliableWriter.Put(reliableStateCount);
                    reliableWriter.SetPosition(lastPosition);
                    packets.Add((DeliveryMethod.ReliableOrdered, reliableWriter.CopyData()));
                }
                if (unreliableStateCount > 0)
                    SendUnreliablePacket();
                return packets;
            }
            finally
            {
                objectIds.Dispose();
                entityData.Dispose();
                results.Dispose();
                modes.Dispose();
            }
        }
    }
}
