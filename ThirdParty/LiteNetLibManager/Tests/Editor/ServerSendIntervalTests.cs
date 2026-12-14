using System.Collections.Generic;
using System.Reflection;
using LiteNetLib.Utils;
using NUnit.Framework;
using UnityEngine;

namespace LiteNetLibManager.Tests
{
    /// <summary>
    /// A field which its owner's client changes on most ticks (where a player aims) was sent on by the server to
    /// every subscriber on every one of those ticks. With a send interval the server still takes every change, and
    /// sends the field to clients at most once in that long, with the value it has then.
    /// The interval of these tests is 4 of the manager's ticks, which is 4 sync passes.
    /// </summary>
    public class ServerSendIntervalTests
    {
        private const uint ObjectId = 42;
        private const long Owner = 1;
        private const long Observer = 2;
        private const int IntervalPasses = 4;
        private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

        private GameObject _managerObject;
        private GameObject _entityObject;
        private GameManagerHarness _manager;
        private RecordingGameTransport _transport;
        private Dictionary<long, LiteNetLibPlayer> _players;
        private LiteNetLibIdentity _identity;
        private SendIntervalBehaviour _behaviour;
        private uint _tick;

        [SetUp]
        public void SetUp()
        {
            _managerObject = new GameObject("send interval manager");
            _entityObject = new GameObject("send interval entity");
            _manager = _managerObject.AddComponent<GameManagerHarness>();
            _manager.InitializeForTest();
            _transport = new RecordingGameTransport();
            _manager.UseServerTransportForTest(_transport);
            _manager.EnableServerForTest();
            _players = new Dictionary<long, LiteNetLibPlayer>();
            foreach (long connectionId in new[] { Owner, Observer })
            {
                _players[connectionId] = new LiteNetLibPlayer(_manager, connectionId) { IsReady = true };
                _manager.AddPlayerForTest(_players[connectionId]);
            }
            _identity = _entityObject.AddComponent<LiteNetLibIdentity>();
            _behaviour = _entityObject.AddComponent<SendIntervalBehaviour>();
            _behaviour.paced.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            _behaviour.paced.serverSendInterval = IntervalPasses * _manager.LogicUpdater.DeltaTimeF;
            _behaviour.plain.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            _tick = 0;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_entityObject);
            Object.DestroyImmediate(_managerObject);
        }

        /// <summary>Spawns the object for its owner, with the observer subscribed, and sends the spawns.</summary>
        private void Spawn(long ownerConnectionId = Owner)
        {
            Assert.AreSame(_identity, _manager.Assets.NetworkSpawn(_identity, ObjectId, ownerConnectionId));
            _players[Observer].Subscribe(ObjectId);
            // Deltas only, until a test asks for a base-line
            _manager.baseLineSyncInterval = float.MaxValue;
            Pass();
        }

        /// <summary>One sync pass. Returns what it sent, one line an element.</summary>
        private List<string> Pass()
        {
            _transport.Packets.Clear();
            typeof(LiteNetLibGameManager).GetMethod("ProceedServerGameStateSync", NonPublic).Invoke(_manager, new object[] { ++_tick });
            var sent = new List<string>();
            foreach (RecordingGameTransport.SentPacket packet in _transport.Packets)
            {
                var reader = new NetDataReader(packet.Data);
                ushort type = reader.GetPackedUShort();
                reader.GetPackedUInt(); // tick
                int states = reader.GetUShort();
                for (int i = 0; i < states; ++i)
                {
                    bool reliable = type == GameMsgTypes.SyncBaseLine;
                    if (reliable && (GameStateSyncType)reader.GetByte() != GameStateSyncType.Data)
                    {
                        // A spawn or a destroy: not what these tests read
                        sent.Add($"to {packet.ConnectionId}: other state");
                        break;
                    }
                    reader.GetPackedUInt(); // object
                    if (!reliable)
                        reader.GetUShort(); // length
                    int elements = reliable ? reader.GetPackedInt() : reader.GetUShort();
                    for (int j = 0; j < elements; ++j)
                    {
                        int elementId = reader.GetPackedInt();
                        string name = elementId == _behaviour.paced.ElementId ? "paced" : elementId == _behaviour.plain.ElementId ? "plain" : "element " + elementId;
                        sent.Add($"to {packet.ConnectionId}: {(reliable ? "reliable" : "delta")} {name} = {reader.GetPackedInt()}");
                    }
                }
            }
            return sent;
        }

        private void ReceiveFromOwner(LiteNetLibSyncField field, int value)
        {
            var writer = new NetDataWriter();
            writer.PutPackedUInt(_tick + 1);
            writer.Put((ushort)1); // one object state
            writer.PutPackedUInt(field.ObjectId);
            writer.PutPackedInt(1); // one element
            writer.PutPackedInt(field.ElementId);
            writer.PutPackedInt(value);
            typeof(LiteNetLibGameManager).GetMethod("ReadGameStateFromClient", NonPublic)
                .Invoke(_manager, new object[] { new NetDataReader(writer.CopyData()), Owner });
        }

        [Test]
        public void WithoutAnIntervalEveryChangeFromTheOwnerIsPassedOn()
        {
            Spawn();

            for (int value = 1; value <= 3 * IntervalPasses; ++value)
            {
                ReceiveFromOwner(_behaviour.plain, value);
                CollectionAssert.AreEquivalent(new[] { $"to 2: delta plain = {value}" }, Pass(), $"pass {value}");
            }
        }

        [Test]
        public void WithAnIntervalAChangingFieldIsPassedOnOnceInThatLong()
        {
            Spawn();

            var sent = new List<string>();
            for (int value = 1; value <= 3 * IntervalPasses; ++value)
            {
                ReceiveFromOwner(_behaviour.paced, value);
                foreach (string line in Pass())
                    sent.Add($"pass {value}: {line}");
            }

            // At once, and then with the value of the pass in which the interval has passed
            CollectionAssert.AreEqual(new[]
            {
                "pass 1: to 2: delta paced = 1",
                "pass 5: to 2: delta paced = 5",
                "pass 9: to 2: delta paced = 9",
            }, sent);
        }

        [Test]
        public void TheServerHasEveryChangeAtOnce()
        {
            Spawn();
            var seen = new List<int>();
            _behaviour.paced.onChange += (initial, oldValue, newValue) => seen.Add(newValue);

            for (int value = 1; value <= 2 * IntervalPasses; ++value)
            {
                ReceiveFromOwner(_behaviour.paced, value);
                Assert.AreEqual(value, _behaviour.paced.Value, "Before the pass which may or may not send it on");
                Pass();
            }

            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, seen);
        }

        [Test]
        public void TheLastValueArrivesAfterTheChangesStop()
        {
            Spawn();

            var sent = new List<string>();
            for (int pass = 1; pass <= 5 * IntervalPasses; ++pass)
            {
                if (pass <= 3)
                    ReceiveFromOwner(_behaviour.paced, pass);
                foreach (string line in Pass())
                    sent.Add($"pass {pass}: {line}");
            }

            // The last value has all of the field's sends: the one, and its redundant ones, an interval apart
            Assert.AreEqual(2, _behaviour.paced.redundancyCount);
            CollectionAssert.AreEqual(new[]
            {
                "pass 1: to 2: delta paced = 1",
                "pass 5: to 2: delta paced = 3",
                "pass 9: to 2: delta paced = 3",
                "pass 13: to 2: delta paced = 3",
            }, sent);
        }

        [Test]
        public void AChangeAfterAQuietTimeIsSentAtOnce()
        {
            _behaviour.paced.redundancyCount = 0;
            Spawn();

            ReceiveFromOwner(_behaviour.paced, 1);
            CollectionAssert.AreEquivalent(new[] { "to 2: delta paced = 1" }, Pass());
            for (int i = 0; i < IntervalPasses; ++i)
                CollectionAssert.IsEmpty(Pass());

            ReceiveFromOwner(_behaviour.paced, 2);
            CollectionAssert.AreEquivalent(new[] { "to 2: delta paced = 2" }, Pass(), "No wait: the interval passed while nothing changed");
        }

        [Test]
        public void ABaseLineSendsItWhateverTheIntervalAndTheNextChangeWaitsFromThere()
        {
            Spawn();
            ReceiveFromOwner(_behaviour.paced, 1);
            CollectionAssert.AreEquivalent(new[] { "to 2: delta paced = 1" }, Pass());

            ReceiveFromOwner(_behaviour.paced, 2);
            _manager.baseLineSyncInterval = -1f;
            CollectionAssert.AreEquivalent(new[] { "to 2: reliable paced = 2" }, Pass(), "One pass after the delta");
            _manager.baseLineSyncInterval = float.MaxValue;

            var sent = new List<string>();
            for (int pass = 1; pass <= IntervalPasses; ++pass)
            {
                ReceiveFromOwner(_behaviour.paced, 2 + pass);
                foreach (string line in Pass())
                    sent.Add($"pass {pass} after the base-line: {line}");
            }
            CollectionAssert.AreEqual(new[] { "pass 4 after the base-line: to 2: delta paced = 6" }, sent);
        }

        [Test]
        public void AFieldTheServerChangesWaitsTheSameWay()
        {
            _behaviour.paced.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            Spawn();

            var sent = new List<string>();
            for (int value = 1; value <= 2 * IntervalPasses; ++value)
            {
                _behaviour.paced.Value = value;
                foreach (string line in Pass())
                    sent.Add($"pass {value}: {line}");
            }

            CollectionAssert.AreEquivalent(new[]
            {
                "pass 1: to 1: delta paced = 1",
                "pass 1: to 2: delta paced = 1",
                "pass 5: to 1: delta paced = 5",
                "pass 5: to 2: delta paced = 5",
            }, sent);
        }

        [Test]
        public void AnotherFieldOfTheObjectIsNotKeptBackWithIt()
        {
            Spawn();

            var sent = new List<string>();
            for (int value = 1; value <= IntervalPasses + 1; ++value)
            {
                ReceiveFromOwner(_behaviour.paced, value);
                ReceiveFromOwner(_behaviour.plain, 100 + value);
                foreach (string line in Pass())
                    sent.Add($"pass {value}: {line}");
            }

            CollectionAssert.AreEquivalent(new[]
            {
                "pass 1: to 2: delta paced = 1",
                "pass 1: to 2: delta plain = 101",
                "pass 2: to 2: delta plain = 102",
                "pass 3: to 2: delta plain = 103",
                "pass 4: to 2: delta plain = 104",
                "pass 5: to 2: delta paced = 5",
                "pass 5: to 2: delta plain = 105",
            }, sent);
        }

        [Test]
        public void AFieldWhichIsResetForgetsItsLastSend()
        {
            Spawn();
            ReceiveFromOwner(_behaviour.paced, 1);
            Pass();
            Assert.IsTrue(_behaviour.paced.IsServerDeltaHeld(_tick + 1));

            // An object from a pool starts again as a new one
            _behaviour.paced.Reset();

            Assert.IsFalse(_behaviour.paced.IsServerDeltaHeld(_tick + 1));
        }
    }

    public class SendIntervalBehaviour : LiteNetLibBehaviour
    {
        public SyncFieldInt paced = new SyncFieldInt();
        public SyncFieldInt plain = new SyncFieldInt();
    }
}
