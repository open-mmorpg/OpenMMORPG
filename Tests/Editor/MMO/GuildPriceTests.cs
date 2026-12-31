#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
using System;
using System.Collections.Generic;
using System.Linq;
using LiteNetLib.Utils;
using LiteNetLibManager;
using MultiplayerARPG;
using MultiplayerARPG.MMO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A map server knows an account's cash only from when the character entered, and asks the
    /// database twice before a new guild exists. So a guild must be paid for in the database
    /// before it is created: with a price checked only against what the server remembers, an
    /// account got guilds for cash and gold it did not have. Run on the kit's own handlers over a
    /// real SQLite database, whose answers a <see cref="TestDelayedDatabaseClient"/> holds back so
    /// that requests overlap.
    /// </summary>
    [Category(TestCategories.Harnessed)]
    public class GuildPriceTests : KitTestFixture
    {
        private const int Price = 100;

        private TestGameInstance _game;
        private TestDatabaseServer _db;
        private TestDelayedDatabaseClient _client;
        private MapNetworkManager _map;
        private MMOServerUserHandlers _users;
        private DefaultServerGuildHandlers _guilds;
        private MMOServerGuildMessageHandlers _handlers;
        private BaseGameNetworkManager _previousManager;
        private IServerUserHandlers _previousUsers;
        private IServerGuildHandlers _previousGuilds;
        private SocialSystemSetting _setting;
        private string _userId;
        private readonly List<(AckResponseCode code, UITextKeys message)> _answers = new List<(AckResponseCode, UITextKeys)>();

        [SetUp]
        public void SetUp()
        {
            _game = UseGameInstance();
            TestLogger.Use(Objects);
            TestGameMessages.Use(Objects);
            _setting = Objects.Create<SocialSystemSetting>().With("createGuildRequiredGold", 0).With("createGuildRequiredCash", 0);
            TestReflection.SetField(_game.Instance, "socialSystemSetting", _setting);
            _db = TestDatabaseServer.Create(Objects);
            _client = TestDelayedDatabaseClient.Install(Objects, _db);
            _userId = _db.Db.CreateUser();

            // Awake and Start never run in edit mode, so nothing listens or connects.
            GameObject gameObject = Objects.NewGameObject(nameof(GuildPriceTests));
            _users = gameObject.AddComponent<MMOServerUserHandlers>();
            _guilds = gameObject.AddComponent<DefaultServerGuildHandlers>();
            _handlers = gameObject.AddComponent<MMOServerGuildMessageHandlers>();
            _map = gameObject.AddComponent<MapNetworkManager>();
            TestReflection.SetProperty(_map, nameof(MapNetworkManager.ClusterClient), new ClusterClient(_map));

            _previousManager = BaseGameNetworkManager.Singleton;
            _previousUsers = GameInstance.ServerUserHandlers;
            _previousGuilds = GameInstance.ServerGuildHandlers;
            TestReflection.SetStaticProperty(typeof(BaseGameNetworkManager), nameof(BaseGameNetworkManager.Singleton), _map);
            GameInstance.ServerUserHandlers = _users;
            GameInstance.ServerGuildHandlers = _guilds;
            _users.ClearUsersAndPlayerCharacters();
            _guilds.ClearGuild();
            _answers.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            _users.ClearUsersAndPlayerCharacters();
            _guilds.ClearGuild();
            GameInstance.ServerGuildHandlers = _previousGuilds;
            GameInstance.ServerUserHandlers = _previousUsers;
            TestReflection.SetStaticProperty(typeof(BaseGameNetworkManager), nameof(BaseGameNetworkManager.Singleton), _previousManager);
        }

        private int Cash
        {
            get => TestAsync.Wait(_db.Db.Database.GetCash(_userId));
            set => _db.Db.Database.ExecuteNonQuery("UPDATE userlogin SET cash=" + value);
        }

        private int UserGold
        {
            get => TestAsync.Wait(_db.Db.Database.GetGold(_userId));
            set => _db.Db.Database.ExecuteNonQuery("UPDATE userlogin SET gold=" + value);
        }

        private int GuildsInDatabase => Convert.ToInt32(_db.Db.Database.ExecuteScalar("SELECT COUNT(*) FROM guild"));

        private int Successes => _answers.Count(a => a.code == AckResponseCode.Success);

        private void PriceInCash() => _setting.With("createGuildRequiredCash", Price);

        private void PriceInGold() => _setting.With("createGuildRequiredGold", Price);

        /// <summary>A character of the account enters, and the map server reads its cash and gold as the kit does.</summary>
        private PlayerCharacterEntity Enter(long connection, int gold = 0)
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects, 1, new CharacterStats());
            player.Id = "char-" + connection;
            player.UserId = _userId;
            player.CharacterName = "Tester" + connection;
            player.UserCash = Cash;
            player.UserGold = UserGold;
            player.Gold = gold;
            Assert.That(_users.AddPlayerCharacter(connection, player));
            return player;
        }

        /// <summary>Accounts hold the gold, not characters. The entity only pays with it on a server.</summary>
        private void UseAccountGold(PlayerCharacterEntity player)
        {
            _game.Instance.goldStoreMode = GoldStoreMode.UserGoldOnly;
            TestReflection.SetProperty(_map, nameof(LiteNetLibGameManager.IsServer), true);
            TestReflection.SetProperty(player.GetComponent<LiteNetLibIdentity>(), nameof(LiteNetLibIdentity.Manager), _map);
        }

        private void CreateGuild(long connection, string name)
        {
            RequestHandlerData from = new RequestHandlerData(0, 0, null, connection, new NetDataReader(new byte[0]));
            _handlers.HandleRequestCreateGuild(from, new RequestCreateGuildMessage() { guildName = name },
                (code, response, extra) => _answers.Add((code, response.message))).Forget();
        }

        private void AssertGuilds(string what, int sent, int created)
        {
            Debug.Log($"EVIDENCE {what}: {sent} sent, {Successes} successes, {GuildsInDatabase} guilds; account now has {Cash} cash and {UserGold} gold");
            Assert.That(_answers, Has.Count.EqualTo(sent), "each request is answered once");
            Assert.That(Successes, Is.EqualTo(created), "successes");
            Assert.That(GuildsInDatabase, Is.EqualTo(created), "guilds in the database");
        }

        [Test]
        public void Cash_SpentOnAnotherMapServer()
        {
            PriceInCash();
            Cash = Price;
            PlayerCharacterEntity player = Enter(1);
            // Another character of the account spends it; this server still shows the old amount
            Cash = 0;
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            AssertGuilds("stale cash", 1, 0);
            Assert.That(Cash, Is.Zero);
            Assert.That(player.GuildId, Is.Zero);
            Assert.That(_answers[0].message, Is.EqualTo(UITextKeys.UI_ERROR_NOT_ENOUGH_CURRENCY_AMOUNTS));
        }

        [Test]
        public void Cash_TwoCharactersOfOneAccount()
        {
            PriceInCash();
            Cash = Price;
            Enter(1);
            Enter(2);
            CreateGuild(1, "Wolves");
            CreateGuild(2, "Bears");
            _client.DeliverAll();
            AssertGuilds("cash, two characters", 2, 1);
            Assert.That(Cash, Is.Zero);
        }

        [TestCase(Price, TestName = "Cash_ParallelRequestsOfOneCharacter")]
        [TestCase(Price * 10, TestName = "Cash_ParallelRequestsOfOneCharacter_WhoCanPayThemAll")]
        public void Cash_ParallelRequests(int cash)
        {
            PriceInCash();
            Cash = cash;
            PlayerCharacterEntity player = Enter(1);
            for (int i = 0; i < 10; ++i)
                CreateGuild(1, "Wolves" + i);
            _client.DeliverAll();
            // A character is in one guild, so it can't have paid for more
            AssertGuilds("cash, one character with " + cash, 10, 1);
            Assert.That(Cash, Is.EqualTo(cash - Price));
            Assert.That(player.UserCash, Is.EqualTo(cash - Price), "the server's copy");
        }

        [TestCase(Price, TestName = "Gold_ParallelRequestsOfOneCharacter")]
        [TestCase(Price * 10, TestName = "Gold_ParallelRequestsOfOneCharacter_WhoCanPayThemAll")]
        public void Gold_ParallelRequests(int gold)
        {
            PriceInGold();
            PlayerCharacterEntity player = Enter(1, gold);
            for (int i = 0; i < 10; ++i)
                CreateGuild(1, "Wolves" + i);
            _client.DeliverAll();
            Debug.Log($"EVIDENCE gold, one character with {gold}: gold now {player.Gold}");
            AssertGuilds("gold, one character", 10, 1);
            Assert.That(player.Gold, Is.EqualTo(gold - Price));
        }

        [Test]
        public void Gold_SpentWhileTheNameIsLookedUp()
        {
            PriceInGold();
            PlayerCharacterEntity player = Enter(1, Price);
            CreateGuild(1, "Wolves");
            player.Gold = 0;
            _client.DeliverAll();
            Debug.Log($"EVIDENCE gold spent meanwhile: gold now {player.Gold}");
            AssertGuilds("gold spent meanwhile", 1, 0);
            Assert.That(player.Gold, Is.Zero);
        }

        [Test]
        public void AccountGold_SpentOnAnotherMapServer()
        {
            PriceInGold();
            UserGold = Price;
            UseAccountGold(Enter(1));
            UserGold = 0;
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            AssertGuilds("stale account gold", 1, 0);
            Assert.That(UserGold, Is.Zero);
        }

        [Test]
        public void AccountGold_PaysForAGuild()
        {
            PriceInGold();
            UserGold = Price + 1;
            PlayerCharacterEntity player = Enter(1);
            UseAccountGold(player);
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            AssertGuilds("account gold", 1, 1);
            Assert.That(UserGold, Is.EqualTo(1));
            Assert.That(player.UserGold, Is.EqualTo(1));
        }

        [Test]
        public void EnoughOfEverything_IsPaidOnce()
        {
            PriceInCash();
            PriceInGold();
            Item item = RequireItems(2);
            Cash = Price + 1;
            PlayerCharacterEntity player = Enter(1, Price + 2);
            player.NonEquipItems.Add(CharacterItem.Create(item, 1, 3));
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            AssertGuilds("everything", 1, 1);
            Assert.That(Cash, Is.EqualTo(1));
            Assert.That(player.UserCash, Is.EqualTo(1));
            Assert.That(player.Gold, Is.EqualTo(2));
            Assert.That(TestInventory.Count(player, item), Is.EqualTo(1));
            Assert.That(player.GuildId, Is.GreaterThan(0));
            Assert.That(_guilds.TryGetGuild(player.GuildId, out GuildData guild));
            Assert.That(guild.guildName, Is.EqualTo("Wolves"));
        }

        [TestCase(nameof(IDatabaseClient.FindGuildNameAsync))]
        [TestCase(nameof(IDatabaseClient.ChangeCashAsync))]
        [TestCase(nameof(IDatabaseClient.CreateGuildAsync))]
        public void DatabaseFailure_CostsNothingAndLeavesNoGuild(string method)
        {
            LogAssert.ignoreFailingMessages = true;
            PriceInCash();
            PriceInGold();
            Item item = RequireItems(2);
            Cash = Price;
            PlayerCharacterEntity player = Enter(1, Price);
            player.NonEquipItems.Add(CharacterItem.Create(item, 1, 3));
            foreach (HashSet<string> failure in new[] { _client.Fail, _client.Throw })
            {
                _answers.Clear();
                failure.Add(method);
                CreateGuild(1, "Wolves");
                _client.DeliverAll();
                failure.Clear();
                AssertGuilds(method + " fails", 1, 0);
                Assert.That(Cash, Is.EqualTo(Price));
                Assert.That(player.UserCash, Is.EqualTo(Price));
                Assert.That(player.Gold, Is.EqualTo(Price));
                Assert.That(TestInventory.Count(player, item), Is.EqualTo(3));
                Assert.That(player.GuildId, Is.Zero);
            }
            // Nothing is left locked
            _answers.Clear();
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            AssertGuilds("after the failures", 1, 1);
            Assert.That(Cash, Is.Zero);
        }

        [Test]
        public void RefusedCash_GivesTheRestOfThePriceBack()
        {
            PriceInCash();
            PriceInGold();
            Item item = RequireItems(2);
            Cash = Price;
            PlayerCharacterEntity player = Enter(1, Price);
            CharacterItem carried = CharacterItem.Create(item, 5, 2);
            player.NonEquipItems.Add(carried);
            Cash = Price - 1;
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            AssertGuilds("refused cash", 1, 0);
            Assert.That(Cash, Is.EqualTo(Price - 1));
            Assert.That(player.Gold, Is.EqualTo(Price));
            Assert.That(TestInventory.Count(player, item), Is.EqualTo(2));
            CharacterItem returned = player.NonEquipItems.Single(i => i.dataId == item.DataId);
            Assert.That(returned.level, Is.EqualTo(5), "the same item, not a new one");
        }

        [Test]
        public void PlayerWhoLeftDuringTheNameLookup_PaysNothing()
        {
            PriceInCash();
            Cash = Price;
            Enter(1);
            CreateGuild(1, "Wolves");
            _users.RemovePlayerCharacter(1, out _, out _);
            _client.DeliverAll();
            AssertGuilds("player left", 1, 0);
            Assert.That(Cash, Is.EqualTo(Price));
        }

        /// <summary>The player leaves after paying, and their entity may be gone when the database answers.</summary>
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(true, false)]
        public void PlayerWhoLeftAfterPaying_HasTheGuildOrTheCash(bool isDestroyed, bool isCreated)
        {
            LogAssert.ignoreFailingMessages = true;
            PriceInCash();
            Item item = RequireItems(1);
            Cash = Price;
            PlayerCharacterEntity player = Enter(1);
            player.NonEquipItems.Add(CharacterItem.Create(item));
            if (!isCreated)
                _client.Fail.Add(nameof(IDatabaseClient.CreateGuildAsync));
            CreateGuild(1, "Wolves");
            while (_client.Calls[_client.Calls.Count - 1] != nameof(IDatabaseClient.CreateGuildAsync))
                Assert.That(_client.DeliverNext(), "the guild is created after the name lookup and the payment");
            Assert.That(Cash, Is.Zero, "paid");
            _users.RemovePlayerCharacter(1, out _, out _);
            if (isDestroyed)
                UnityEngine.Object.DestroyImmediate(player.gameObject);
            _client.DeliverAll();
            Debug.Log($"EVIDENCE left after paying, destroyed {isDestroyed}: {_answers.Count} answers, {GuildsInDatabase} guilds, cash {Cash}");
            Assert.That(_answers, Has.Count.EqualTo(1));
            Assert.That(GuildsInDatabase, Is.EqualTo(isCreated ? 1 : 0));
            Assert.That(Cash, Is.EqualTo(isCreated ? 0 : Price));
        }

        [Test]
        public void RefusedCash_ShowsThePlayerTheRealAmount()
        {
            PriceInCash();
            Cash = Price;
            PlayerCharacterEntity player = Enter(1);
            Cash = 7;
            CreateGuild(1, "Wolves");
            _client.DeliverAll();
            Assert.That(player.UserCash, Is.EqualTo(7));
        }

        /// <summary>
        /// Cash shops from before cash could be refused only look at IsSuccess, so a refusal which
        /// looked like a success would give them what wasn't paid for.
        /// </summary>
        [Test]
        public void DatabaseServer_AnswersARefusalWithAnError()
        {
            Cash = 5;
            TestDatabaseServer.Reply<CashResp> refused = _db.Request<ChangeCashReq, CashResp>("ChangeCash", new ChangeCashReq() { UserId = _userId, ChangeAmount = -6 });
            Assert.That(refused.Code, Is.EqualTo(AckResponseCode.Error));
            Assert.That(refused.Response.Cash, Is.EqualTo(-1));
            TestDatabaseServer.Reply<CashResp> taken = _db.Request<ChangeCashReq, CashResp>("ChangeCash", new ChangeCashReq() { UserId = _userId, ChangeAmount = -5 });
            Assert.That(taken.Code, Is.EqualTo(AckResponseCode.Success));
            Assert.That(taken.Response.Cash, Is.Zero);
            // Adding is never refused, even when it ends at the -1 which means refused
            Cash = -11;
            TestDatabaseServer.Reply<CashResp> added = _db.Request<ChangeCashReq, CashResp>("ChangeCash", new ChangeCashReq() { UserId = _userId, ChangeAmount = 10 });
            Assert.That(added.Code, Is.EqualTo(AckResponseCode.Success));
            Assert.That(Cash, Is.EqualTo(-1));
        }

        [TestCase(Price, true)]
        [TestCase(Price - 1, false)]
        public void Lan_TakesTheWholePriceOrNothing(int cash, bool isCreated)
        {
            PriceInCash();
            PriceInGold();
            DefaultServerUserHandlers users = _map.gameObject.AddComponent<DefaultServerUserHandlers>();
            GameInstance.ServerUserHandlers = users;
            LanRpgServerGuildMessageHandlers handlers = _map.gameObject.AddComponent<LanRpgServerGuildMessageHandlers>();
            PlayerCharacterEntity player = Enter(1, Price);
            player.UserCash = cash;
            RequestHandlerData from = new RequestHandlerData(0, 0, null, 1, new NetDataReader(new byte[0]));
            handlers.HandleRequestCreateGuild(from, new RequestCreateGuildMessage() { guildName = "Wolves" },
                (code, response, extra) => _answers.Add((code, response.message))).Forget();
            Assert.That(_answers, Has.Count.EqualTo(1));
            Assert.That(_answers[0].code, Is.EqualTo(isCreated ? AckResponseCode.Success : AckResponseCode.Error));
            Assert.That(player.GuildId > 0, Is.EqualTo(isCreated));
            Assert.That(player.UserCash, Is.EqualTo(isCreated ? 0 : cash));
            Assert.That(player.Gold, Is.EqualTo(isCreated ? 0 : Price));
        }

        private Item RequireItems(int amount)
        {
            Item item = TestInventory.Item(Objects, maxStack: 10, name: "guild charter");
            _setting.With("createGuildRequireItems", new[] { new ItemAmount() { item = item, amount = amount } });
            return item;
        }
    }
}
#endif
