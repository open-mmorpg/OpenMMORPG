using System.Collections.Generic;
using System.Reflection;
using LiteNetLib;
using LiteNetLib.Utils;
using NUnit.Framework;
using UnityEngine;

namespace LiteNetLibManager.Tests
{
    /// <summary>
    /// The server's sync pass used to ask every element in its update list about every subscriber of its object, and
    /// to keep a state of the object with a set of elements for every one of them, on every tick. An element now
    /// says once which subscribers it goes to (GetServerSyncAudience); for a delta the pass keeps the elements once
    /// with their object, and each player only a list of objects. These pin the rule to the one that was asked for
    /// each player, and the pass to what it sent before.
    /// </summary>
    public class ServerSyncAudienceTests
    {
        private const uint ObjectId = 42;
        private const long Owner = 1;
        private const long Observer = 2;
        private const long Stranger = 3;
        private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

        private GameObject _managerObject;
        private GameObject _entityObject;
        private GameManagerHarness _manager;
        private RecordingGameTransport _transport;
        private Dictionary<long, LiteNetLibPlayer> _players;
        private LiteNetLibIdentity _identity;
        private AudienceBehaviour _behaviour;
        private readonly List<GameObject> _otherObjects = new List<GameObject>();
        private readonly Dictionary<ulong, string> _elementNames = new Dictionary<ulong, string>();
        private uint _tick;

        [SetUp]
        public void SetUp()
        {
            _managerObject = new GameObject("audience manager");
            _entityObject = new GameObject("audience entity");
            _manager = _managerObject.AddComponent<GameManagerHarness>();
            _manager.InitializeForTest();
            _transport = new RecordingGameTransport();
            _manager.UseServerTransportForTest(_transport);
            _manager.EnableServerForTest();
            _players = new Dictionary<long, LiteNetLibPlayer>();
            foreach (long connectionId in new[] { Owner, Observer, Stranger })
            {
                _players[connectionId] = new LiteNetLibPlayer(_manager, connectionId) { IsReady = true };
                _manager.AddPlayerForTest(_players[connectionId]);
            }
            _identity = _entityObject.AddComponent<LiteNetLibIdentity>();
            _behaviour = _entityObject.AddComponent<AudienceBehaviour>();
            _otherObjects.Clear();
            _elementNames.Clear();
            _tick = 0;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject other in _otherObjects)
                Object.DestroyImmediate(other);
            Object.DestroyImmediate(_entityObject);
            Object.DestroyImmediate(_managerObject);
        }

        /// <summary>Spawns the object for its owner, with the observer subscribed, and sends the spawns.</summary>
        private void Spawn(long ownerConnectionId = Owner)
        {
            Assert.AreSame(_identity, _manager.Assets.NetworkSpawn(_identity, ObjectId, ownerConnectionId));
            NameElements(ObjectId, _behaviour);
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
                    uint objectId = reader.GetPackedUInt();
                    if (!reliable)
                        reader.GetUShort(); // length
                    int elements = reliable ? reader.GetPackedInt() : reader.GetUShort();
                    for (int j = 0; j < elements; ++j)
                        sent.Add(Line(packet.ConnectionId, reliable, objectId, reader.GetPackedInt(), reader.GetPackedInt()));
                }
            }
            return sent;
        }

        private string Line(long connectionId, bool reliable, uint objectId, int elementId, int value)
        {
            if (!_elementNames.TryGetValue(((ulong)objectId << 32) | (uint)elementId, out string name))
                name = "element " + elementId;
            return $"to {connectionId}: {(reliable ? "reliable" : "delta")} object {objectId} {name} = {value}";
        }

        private void NameElements(uint objectId, AudienceBehaviour behaviour)
        {
            _elementNames[((ulong)objectId << 32) | (uint)behaviour.first.ElementId] = "first";
            _elementNames[((ulong)objectId << 32) | (uint)behaviour.second.ElementId] = "second";
            _elementNames[((ulong)objectId << 32) | (uint)behaviour.third.ElementId] = "third";
        }

        private void ReceiveFromClient(long connectionId, LiteNetLibSyncField field, int value)
        {
            var writer = new NetDataWriter();
            writer.PutPackedUInt(_tick + 1);
            writer.Put((ushort)1); // one object state
            writer.PutPackedUInt(field.ObjectId);
            writer.PutPackedInt(1); // one element
            writer.PutPackedInt(field.ElementId);
            writer.PutPackedInt(value);
            typeof(LiteNetLibGameManager).GetMethod("ReadGameStateFromClient", NonPublic)
                .Invoke(_manager, new object[] { new NetDataReader(writer.CopyData()), connectionId });
        }

        /// <summary>The rule as it was asked for each player, before an element named its audience.</summary>
        private static bool RuleForOnePlayer(LiteNetLibSyncField field, LiteNetLibPlayer player, bool isBaseLine, bool changeCameFromOwner, byte sendsLeft)
        {
            if (field.doNotSync)
                return false;
            bool isOwner = field.ConnectionId == player.ConnectionId;
            bool canSync = false;
            switch (field.syncMode)
            {
                case LiteNetLibSyncFieldMode.ServerToClients:
                    canSync = field.IsServer;
                    break;
                case LiteNetLibSyncFieldMode.ServerToOwnerClient:
                    canSync = isOwner && field.IsServer;
                    break;
                case LiteNetLibSyncFieldMode.ClientMulticast:
                    canSync = isOwner || field.IsServer;
                    break;
            }
            if (!canSync)
                return false;
            if (changeCameFromOwner && isOwner)
                return false;
            return (isBaseLine || sendsLeft > 0) && field.Identity.HasSubscriber(player.ConnectionId);
        }

        [Test]
        public void AFieldGoesToThePlayersTheRuleForOnePlayerNames([Values(Owner, -1L)] long ownerConnectionId)
        {
            Spawn(ownerConnectionId);
            LiteNetLibSyncField field = _behaviour.first;
            FieldInfo changeCameFromOwner = typeof(LiteNetLibSyncField).GetField("_latestChangeSyncedFromOwner", NonPublic);
            FieldInfo sendsLeft = typeof(LiteNetLibSyncField).GetField("_currentRedundancy", NonPublic);
            int cases = 0, allowed = 0;
            foreach (LiteNetLibSyncFieldMode mode in new[] { LiteNetLibSyncFieldMode.ServerToClients, LiteNetLibSyncFieldMode.ServerToOwnerClient, LiteNetLibSyncFieldMode.ClientMulticast })
            foreach (bool doNotSync in new[] { false, true })
            foreach (bool fromOwner in new[] { false, true })
            foreach (byte left in new byte[] { 0, 1, 3 })
            foreach (bool isBaseLine in new[] { false, true })
            foreach (LiteNetLibPlayer player in _players.Values)
            {
                field.syncMode = mode;
                field.doNotSync = doNotSync;
                changeCameFromOwner.SetValue(field, fromOwner);
                sendsLeft.SetValue(field, left);
                bool expected = RuleForOnePlayer(field, player, isBaseLine, fromOwner, left);
                Assert.AreEqual(expected, field.CanSyncFromServer(player, isBaseLine),
                    $"{mode}, doNotSync {doNotSync}, change from owner {fromOwner}, sends left {left}, base-line {isBaseLine}, player {player.ConnectionId}");
                ++cases;
                if (expected) ++allowed;
            }
            Assert.AreEqual(3 * 2 * 2 * 3 * 2 * 3, cases);
            Assert.Greater(allowed, 0, "The cases must include some the rule allows");
            Assert.Less(allowed, cases);
        }

        [Test]
        public void AListGoesToItsSubscribersOrOnlyToItsOwner([Values] bool forOwnerOnly, [Values] bool isBaseLine)
        {
            Spawn();
            _behaviour.list.forOwnerOnly = forOwnerOnly;

            Assert.IsTrue(_behaviour.list.CanSyncFromServer(_players[Owner], isBaseLine));
            Assert.AreEqual(!forOwnerOnly, _behaviour.list.CanSyncFromServer(_players[Observer], isBaseLine));
            Assert.IsFalse(_behaviour.list.CanSyncFromServer(_players[Stranger], isBaseLine), "Not a subscriber");
        }

        [Test]
        public void AFieldWhichHasSentItsChangeWaitsForTheNextBaseLine()
        {
            Spawn();
            _behaviour.first.Value = 7;

            // The change is sent once and then again for each of the field's redundant sends
            for (int i = 0; i < 1 + _behaviour.first.redundancyCount; ++i)
            {
                CollectionAssert.AreEquivalent(new[]
                {
                    "to 1: delta object 42 first = 7",
                    "to 2: delta object 42 first = 7",
                }, Pass(), $"pass {i + 1}");
            }
            CollectionAssert.IsEmpty(Pass(), "Nothing left to send as a delta");
            CollectionAssert.IsEmpty(Pass());

            _manager.baseLineSyncInterval = -1f;
            CollectionAssert.AreEquivalent(new[]
            {
                "to 1: reliable object 42 first = 7",
                "to 2: reliable object 42 first = 7",
            }, Pass(), "The base-line sends it once more, reliably");
            CollectionAssert.IsEmpty(Pass(), "And then it is done");
        }

        [Test]
        public void AChangeFromTheOwnerGoesToTheOtherSubscribersOnly()
        {
            _behaviour.first.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            Spawn();

            ReceiveFromClient(Owner, _behaviour.first, 9);
            Assert.AreEqual(9, _behaviour.first.Value);

            CollectionAssert.AreEquivalent(new[] { "to 2: delta object 42 first = 9" }, Pass());

            // A change the server makes goes back to the owner too
            _behaviour.first.Value = 10;
            CollectionAssert.AreEquivalent(new[]
            {
                "to 1: delta object 42 first = 10",
                "to 2: delta object 42 first = 10",
            }, Pass());
        }

        [Test]
        public void TwoFieldsOfAnObjectGoToEachPlayerWhoMayHaveThem([Values] bool reliable)
        {
            _behaviour.second.syncMode = LiteNetLibSyncFieldMode.ServerToOwnerClient;
            Spawn();
            if (reliable)
                _manager.baseLineSyncInterval = -1f;
            string kind = reliable ? "reliable" : "delta";

            _behaviour.first.Value = 3;
            _behaviour.second.Value = 4;

            CollectionAssert.AreEquivalent(new[]
            {
                $"to 1: {kind} object 42 first = 3",
                $"to 1: {kind} object 42 second = 4",
                $"to 2: {kind} object 42 first = 3",
            }, Pass());
            Assert.AreEqual(2, _transport.Packets.Count, "One packet a player, both of the owner's fields in it");
        }

        [Test]
        public void TheSubscribersAreLookedUpAfreshInEachPass()
        {
            Spawn();
            _players[Observer].IsReady = false;
            _behaviour.first.Value = 5;
            CollectionAssert.AreEquivalent(new[] { "to 1: delta object 42 first = 5" }, Pass(), "A player who is not ready gets nothing");

            _players[Observer].IsReady = true;
            _players[Stranger].Subscribe(ObjectId);
            Pass(); // the stranger's spawn, and the second send of 5
            _behaviour.first.Value = 6;
            CollectionAssert.AreEquivalent(new[]
            {
                "to 1: delta object 42 first = 6",
                "to 2: delta object 42 first = 6",
                "to 3: delta object 42 first = 6",
            }, Pass(), "Ready now, and a new subscriber");

            _players[Observer].Unsubscribe(ObjectId);
            Pass(); // the observer's destroy
            _behaviour.first.Value = 8;
            CollectionAssert.AreEquivalent(new[]
            {
                "to 1: delta object 42 first = 8",
                "to 3: delta object 42 first = 8",
            }, Pass(), "No longer a subscriber");
        }

        [Test]
        public void AnObjectsElementsForItsOwnerAndForTheOthersAreKeptApart()
        {
            _behaviour.first.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            _behaviour.second.syncMode = LiteNetLibSyncFieldMode.ServerToOwnerClient;
            Spawn();

            // In one pass: a change from the owner, which is for everyone else, and one for the owner alone
            ReceiveFromClient(Owner, _behaviour.first, 9);
            _behaviour.second.Value = 4;

            CollectionAssert.AreEquivalent(new[]
            {
                "to 1: delta object 42 second = 4",
                "to 2: delta object 42 first = 9",
            }, Pass());
        }

        /// <summary>
        /// Many passes over several objects, with changes from the server and from owners, base-lines in between,
        /// a field switched off and a player who is not always ready: each pass must send every player exactly the
        /// elements the rule for one player names.
        /// </summary>
        [Test]
        public void EveryPassSendsEachPlayerWhatTheRuleForOnePlayerNames([Values(1, 2, 3)] int seed)
        {
            FieldInfo changeCameFromOwner = typeof(LiteNetLibSyncField).GetField("_latestChangeSyncedFromOwner", NonPublic);
            FieldInfo sendsLeft = typeof(LiteNetLibSyncField).GetField("_currentRedundancy", NonPublic);
            var updating = (List<LiteNetLibSyncElement>)typeof(LiteNetLibGameManager).GetField("_updatingServerSyncElements", NonPublic).GetValue(_manager);

            // The fixture's object belongs to the owner; one more belongs to the observer, one to the server
            var behaviours = new List<AudienceBehaviour> { _behaviour };
            Spawn();
            foreach (long ownerConnectionId in new[] { Observer, -1L })
            {
                var other = new GameObject("audience entity of " + ownerConnectionId);
                _otherObjects.Add(other);
                LiteNetLibIdentity identity = other.AddComponent<LiteNetLibIdentity>();
                AudienceBehaviour behaviour = other.AddComponent<AudienceBehaviour>();
                uint objectId = ObjectId + (uint)behaviours.Count;
                _manager.Assets.NetworkSpawn(identity, objectId, ownerConnectionId);
                NameElements(objectId, behaviour);
                behaviours.Add(behaviour);
                _players[Owner].Subscribe(objectId);
                _players[Stranger].Subscribe(objectId);
            }
            foreach (AudienceBehaviour behaviour in behaviours)
            {
                behaviour.second.syncMode = LiteNetLibSyncFieldMode.ServerToOwnerClient;
                behaviour.third.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            }
            Pass(); // the spawns
            // A base-line every fifth tick
            _manager.baseLineSyncInterval = (float)(5 * _manager.LogicUpdater.DeltaTime);

            var random = new System.Random(seed);
            int value = 100, sentInAll = 0, reliableTicks = 0;
            for (int pass = 0; pass < 120; ++pass)
            {
                foreach (AudienceBehaviour behaviour in behaviours)
                {
                    foreach (SyncFieldInt field in new[] { behaviour.first, behaviour.second, behaviour.third })
                    {
                        if (random.Next(4) != 0)
                            continue;
                        if (field.syncMode == LiteNetLibSyncFieldMode.ClientMulticast && field.ConnectionId >= 0 && random.Next(2) == 0)
                            ReceiveFromClient(field.ConnectionId, field, ++value);
                        else
                            field.Value = ++value;
                    }
                }
                if (random.Next(10) == 0)
                    behaviours[1].first.doNotSync = !behaviours[1].first.doNotSync;
                if (random.Next(10) == 0)
                    _players[Stranger].IsReady = !_players[Stranger].IsReady;

                bool isBaseLine = _manager.LogicUpdater.IsIntervalTick(_tick + 1, _manager.baseLineSyncInterval, 0.0);
                var expected = new List<string>();
                foreach (LiteNetLibSyncElement element in updating)
                {
                    var field = (SyncFieldInt)element;
                    if (!field.IsRegisteredOnServer)
                        continue;
                    foreach (LiteNetLibPlayer player in _players.Values)
                    {
                        if (player.IsReady && RuleForOnePlayer(field, player, isBaseLine, (bool)changeCameFromOwner.GetValue(field), (byte)sendsLeft.GetValue(field)))
                            expected.Add(Line(player.ConnectionId, isBaseLine, field.ObjectId, field.ElementId, field.Value));
                    }
                }

                CollectionAssert.AreEquivalent(expected, Pass(), $"pass {pass + 1}, base-line {isBaseLine}");
                sentInAll += expected.Count;
                if (isBaseLine) ++reliableTicks;
            }
            Assert.Greater(sentInAll, 200, "The passes must have had something to send");
            Assert.AreEqual(24, reliableTicks);
        }

        [Test]
        public void APassLeavesNothingOfItsOwnOnTheObject()
        {
            Spawn();
            _behaviour.first.Value = 5;
            _behaviour.second.Value = 6;

            Assert.AreEqual(4, Pass().Count);

            Assert.IsFalse(_identity.IsInSyncPass);
            Assert.IsFalse(_identity.SyncPassOwnerQueued);
            Assert.IsFalse(_identity.SyncPassOthersQueued);
            CollectionAssert.IsEmpty(_identity.SyncPassElements);
            CollectionAssert.IsEmpty(_identity.SyncPassAudiences);
            foreach (LiteNetLibPlayer player in _players.Values)
                CollectionAssert.IsEmpty(player.SyncPassDeltaObjects, $"player {player.ConnectionId}");
        }
    }

    public class AudienceBehaviour : LiteNetLibBehaviour
    {
        public SyncFieldInt first = new SyncFieldInt();
        public SyncFieldInt second = new SyncFieldInt();
        public SyncFieldInt third = new SyncFieldInt();
        public SyncListInt list = new SyncListInt();
    }
}
