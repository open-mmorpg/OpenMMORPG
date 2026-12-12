using System.Collections.Generic;
using System.Reflection;
using LiteNetLib;
using LiteNetLib.Utils;
using NUnit.Framework;
using UnityEngine;

namespace LiteNetLibManager.Tests
{
    /// <summary>
    /// A ClientToServer field is written by its owner's client and read by the server, which sends it to nobody.
    /// It is for values only the server needs from a client, such as where a player aims: with ClientMulticast
    /// the server passed every change on to every subscriber. Each test also runs with ClientMulticast, to show
    /// what the mode leaves out.
    /// </summary>
    public class ClientToServerSyncFieldTests
    {
        private const uint ObjectId = 42;
        private const long Owner = 1;
        private const long Observer = 2;

        private static readonly BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

        private GameObject _managerObject;
        private GameObject _entityObject;
        private GameManagerHarness _manager;
        private LiteNetLibIdentity _identity;
        private OwnerSyncBehaviour _behaviour;

        [SetUp]
        public void SetUp()
        {
            _managerObject = new GameObject("client to server manager");
            _entityObject = new GameObject("client to server entity");
            _manager = _managerObject.AddComponent<GameManagerHarness>();
            _manager.InitializeForTest();
            _manager.currentLogLevel = (ELogLevel)byte.MaxValue;
            _identity = _entityObject.AddComponent<LiteNetLibIdentity>();
            _behaviour = _entityObject.AddComponent<OwnerSyncBehaviour>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_entityObject);
            Object.DestroyImmediate(_managerObject);
        }

        private RecordingGameTransport StartServer()
        {
            var transport = new RecordingGameTransport();
            _manager.UseServerTransportForTest(transport);
            _manager.EnableServerForTest();
            foreach (long connectionId in new[] { Owner, Observer })
                _manager.AddPlayerForTest(new LiteNetLibPlayer(_manager, connectionId) { IsReady = true });
            return transport;
        }

        private ClientSendTransport StartClient(long connectionId)
        {
            var transport = new ClientSendTransport();
            var client = new LiteNetLibClient(_manager) { Transport = transport };
            typeof(LiteNetLibManager).GetProperty("Client").SetValue(_manager, client);
            typeof(LiteNetLibManager).GetProperty("IsClient").SetValue(_manager, true);
            typeof(LiteNetLibManager).GetField("_clientTransport", NonPublic).SetValue(_manager, transport);
            typeof(LiteNetLibClient).GetField("_isNetworkActive", NonPublic).SetValue(client, true);
            typeof(LiteNetLibGameManager).GetProperty("ClientConnectionId").SetValue(_manager, connectionId);
            return transport;
        }

        private void ServerPass(uint tick, bool baseLine)
        {
            _manager.baseLineSyncInterval = baseLine ? -1f : float.MaxValue;
            typeof(LiteNetLibGameManager).GetMethod("ProceedServerGameStateSync", NonPublic).Invoke(_manager, new object[] { tick });
        }

        private void ReceiveFromClient(long connectionId, uint tick, int value)
        {
            var writer = new NetDataWriter();
            writer.PutPackedUInt(tick);
            writer.Put((ushort)1); // one object state
            writer.PutPackedUInt(ObjectId);
            writer.PutPackedInt(1); // one element
            writer.PutPackedInt(_behaviour.value.ElementId);
            writer.PutPackedInt(value);
            typeof(LiteNetLibGameManager).GetMethod("ReadGameStateFromClient", NonPublic)
                .Invoke(_manager, new object[] { new NetDataReader(writer.CopyData()), connectionId });
        }

        /// <summary>
        /// The connections which were sent the field's value in a data state, reliably or as a delta.
        /// </summary>
        private List<long> SentTheValueTo(RecordingGameTransport transport)
        {
            var result = new List<long>();
            foreach (RecordingGameTransport.SentPacket packet in transport.Packets)
            {
                var reader = new NetDataReader(packet.Data);
                ushort messageType = reader.GetPackedUShort();
                reader.GetPackedUInt(); // tick
                ushort stateCount = reader.GetUShort();
                if (messageType == GameMsgTypes.SyncDelta)
                {
                    Assert.AreEqual(1, stateCount);
                    Assert.AreEqual(ObjectId, reader.GetPackedUInt());
                    reader.GetUShort(); // object payload length
                    Assert.AreEqual(1, reader.GetUShort());
                    Assert.AreEqual(_behaviour.value.ElementId, reader.GetPackedInt());
                    result.Add(packet.ConnectionId);
                }
                else if (messageType == GameMsgTypes.SyncBaseLine)
                {
                    Assert.AreEqual(1, stateCount);
                    Assert.AreEqual(GameStateSyncType.Data, (GameStateSyncType)reader.GetByte());
                    Assert.AreEqual(ObjectId, reader.GetPackedUInt());
                    Assert.AreEqual(1, reader.GetPackedInt());
                    Assert.AreEqual(_behaviour.value.ElementId, reader.GetPackedInt());
                    result.Add(packet.ConnectionId);
                }
            }
            transport.Packets.Clear();
            return result;
        }

        [TestCase(LiteNetLibSyncFieldMode.ClientToServer)]
        [TestCase(LiteNetLibSyncFieldMode.ClientMulticast)]
        public void TheOwnersClientSendsItsChangeToTheServer(LiteNetLibSyncFieldMode mode)
        {
            ClientSendTransport transport = StartClient(Owner);
            _behaviour.value.syncMode = mode;
            _manager.Assets.NetworkSpawn(_identity, ObjectId, Owner);

            _behaviour.value.Value = 7;
            typeof(LiteNetLibGameManager).GetMethod("ProceedClientGameStateSync", NonPublic).Invoke(_manager, new object[] { 1u });

            Assert.AreEqual(1, transport.Sent.Count);
            var reader = new NetDataReader(transport.Sent[0]);
            Assert.AreEqual(GameMsgTypes.SyncBaseLine, reader.GetPackedUShort());
            reader.GetPackedUInt(); // tick
            Assert.AreEqual(1, reader.GetUShort());
            Assert.AreEqual(ObjectId, reader.GetPackedUInt());
            Assert.AreEqual(1, reader.GetPackedInt());
            Assert.AreEqual(_behaviour.value.ElementId, reader.GetPackedInt());
            Assert.AreEqual(7, reader.GetPackedInt());
            Assert.IsTrue(reader.EndOfData);
        }

        [Test]
        public void TheServerTakesItFromTheOwnerAndFromNobodyElse()
        {
            StartServer();
            _behaviour.value.syncMode = LiteNetLibSyncFieldMode.ClientToServer;
            int changes = 0;
            _behaviour.value.onChange += (initial, oldValue, newValue) => { if (!initial) ++changes; };
            _manager.Assets.NetworkSpawn(_identity, ObjectId, Owner);

            ReceiveFromClient(Owner, 1, 7);
            Assert.AreEqual(7, _behaviour.value.Value);
            Assert.AreEqual(1, changes, "The server must hear of the change");

            ReceiveFromClient(Observer, 2, 8);
            Assert.AreEqual(7, _behaviour.value.Value, "A client which does not own the object must not change it");
        }

        [TestCase(LiteNetLibSyncFieldMode.ClientToServer, false)]
        [TestCase(LiteNetLibSyncFieldMode.ClientMulticast, true)]
        public void TheServerSendsAChangeFromTheOwnerToNobody(LiteNetLibSyncFieldMode mode, bool othersGetIt)
        {
            RecordingGameTransport transport = StartServer();
            _behaviour.value.syncMode = mode;
            _manager.Assets.NetworkSpawn(_identity, ObjectId, Owner);
            _manager.Players[Observer].Subscribe(ObjectId);
            ServerPass(1, true); // the spawns
            transport.Packets.Clear();

            ReceiveFromClient(Owner, 1, 7);
            Assert.AreEqual(othersGetIt, _behaviour.value.IsRegisteredOnServer, "The server has nothing to keep track of");
            ServerPass(2, false);
            CollectionAssert.AreEqual(othersGetIt ? new[] { Observer } : new long[0], SentTheValueTo(transport), "as a delta");

            ReceiveFromClient(Owner, 2, 8);
            ServerPass(3, true);
            CollectionAssert.AreEqual(othersGetIt ? new[] { Observer } : new long[0], SentTheValueTo(transport), "with a base-line");
        }

        [TestCase(LiteNetLibSyncFieldMode.ClientToServer, false)]
        [TestCase(LiteNetLibSyncFieldMode.ClientMulticast, true)]
        public void AChangeMadeOnTheServerStaysOnTheServer(LiteNetLibSyncFieldMode mode, bool othersGetIt)
        {
            RecordingGameTransport transport = StartServer();
            _behaviour.value.syncMode = mode;
            // An object the server owns, as a monster is
            _manager.Assets.NetworkSpawn(_identity, ObjectId, -1);
            _manager.Players[Owner].Subscribe(ObjectId);
            _manager.Players[Observer].Subscribe(ObjectId);
            ServerPass(1, true); // the spawns
            transport.Packets.Clear();

            _behaviour.value.Value = 7;
            Assert.AreEqual(7, _behaviour.value.Value);
            Assert.AreEqual(othersGetIt, _behaviour.value.IsRegisteredOnServer, "The server has nothing to keep track of");
            ServerPass(2, false);
            CollectionAssert.AreEquivalent(othersGetIt ? new[] { Owner, Observer } : new long[0], SentTheValueTo(transport), "as a delta");

            _behaviour.value.Value = 8;
            ServerPass(3, true);
            CollectionAssert.AreEquivalent(othersGetIt ? new[] { Owner, Observer } : new long[0], SentTheValueTo(transport), "with a base-line");
        }

        [TestCase(LiteNetLibSyncFieldMode.ClientToServer, 0)]
        [TestCase(LiteNetLibSyncFieldMode.ClientMulticast, 1)]
        public void ItIsNotInTheSpawnDataOfAClient(LiteNetLibSyncFieldMode mode, int expectedElements)
        {
            RecordingGameTransport transport = StartServer();
            _behaviour.value.syncMode = mode;
            _manager.Assets.NetworkSpawn(_identity, ObjectId, Owner);
            ReceiveFromClient(Owner, 1, 7);
            _manager.Players[Observer].Subscribe(ObjectId);
            transport.Packets.Clear();
            // What the change above queued is not what this test is about
            _behaviour.value.UnregisterUpdating();

            ServerPass(1, true);

            int spawns = 0;
            foreach (RecordingGameTransport.SentPacket packet in transport.Packets)
            {
                if (packet.ConnectionId != Observer)
                    continue;
                var reader = new NetDataReader(packet.Data);
                Assert.AreEqual(GameMsgTypes.SyncBaseLine, reader.GetPackedUShort());
                reader.GetPackedUInt(); // tick
                Assert.AreEqual(1, reader.GetUShort());
                Assert.AreEqual(GameStateSyncType.Spawn, (GameStateSyncType)reader.GetByte());
                reader.GetBool();
                reader.GetPackedInt();
                for (int i = 0; i < 6; ++i)
                    reader.GetFloat();
                Assert.AreEqual(ObjectId, reader.GetPackedUInt());
                Assert.AreEqual(Owner, reader.GetPackedLong());
                Assert.AreEqual(expectedElements, reader.GetPackedInt());
                ++spawns;
            }
            Assert.AreEqual(1, spawns);
        }

        private class ClientSendTransport : ITransport
        {
            public readonly List<byte[]> Sent = new List<byte[]>();
            public int ServerPeersCount => 0;
            public int ServerMaxConnections => 0;
            public bool IsClientStarted => true;
            public bool IsServerStarted => false;
            public bool HasImplementedPing => false;
            public bool IsReliableOnly => false;
            public bool StartClient(string address, int port) => true;
            public bool ClientSend(byte dataChannel, DeliveryMethod deliveryMethod, NetDataWriter writer) { Sent.Add(writer.CopyData()); return true; }
            public bool ClientReceive(out TransportEventData eventData) { eventData = default; return false; }
            public void StopClient() { }
            public bool StartServer(int port, int maxConnections) => false;
            public bool ServerSend(long connectionId, byte dataChannel, DeliveryMethod deliveryMethod, NetDataWriter writer) => false;
            public bool ServerReceive(out TransportEventData eventData) { eventData = default; return false; }
            public bool ServerDisconnect(long connectionId) => false;
            public void StopServer() { }
            public void Destroy() { }
            public long GetClientRtt() => 0;
            public long GetServerRtt(long connectionId) => 0;
        }
    }
}
