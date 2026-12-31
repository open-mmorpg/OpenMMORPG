#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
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
    /// A bank deposit takes the gold and its fee from the character first, then asks the database
    /// to add it to the account or the guild. Whatever goes wrong there, also a database client
    /// which throws, the character must get all of it back, and the server must keep the bank gold
    /// it knew. Run on the kit's own handlers with a <see cref="TestDatabaseClient"/>.
    /// </summary>
    [Category(TestCategories.Harnessed)]
    public class BankDepositTests : KitTestFixture
    {
        public enum Bank { User, Guild }

        private const long Connection = 1;
        private const int GuildId = 9;
        private const int Gold = 1000;
        private const int Banked = 500;
        private const int Deposit = 100;
        private const int Fee = 10;

        private class FeeRule : DefaultGameplayRule
        {
            public override int GetPlayerBankDepositFee(int gold) => Fee;
            public override int GetGuildBankDepositFee(int gold) => Fee;
        }

        private TestDatabaseClient _db;
        private DefaultServerUserHandlers _users;
        private DefaultServerGuildHandlers _guilds;
        private MMOServerBankMessageHandlers _handlers;
        private PlayerCharacterData _player;
        private BaseGameNetworkManager _previousManager;
        private IServerUserHandlers _previousUsers;
        private IServerGuildHandlers _previousGuilds;
        private readonly List<(AckResponseCode code, UITextKeys message)> _answers = new List<(AckResponseCode, UITextKeys)>();

        [SetUp]
        public void SetUp()
        {
            TestGameInstance game = UseGameInstance();
            TestReflection.SetField(game.Instance, "gameplayRule", Objects.Create<FeeRule>());
            TestLogger.Use(Objects);
            TestGameMessages.Use(Objects);
            _db = TestDatabaseClient.Install(Objects);

            // Awake and Start never run in edit mode, so nothing listens or connects.
            GameObject gameObject = Objects.NewGameObject(nameof(BankDepositTests));
            _users = gameObject.AddComponent<DefaultServerUserHandlers>();
            _guilds = gameObject.AddComponent<DefaultServerGuildHandlers>();
            _handlers = gameObject.AddComponent<MMOServerBankMessageHandlers>();
            MapNetworkManager map = gameObject.AddComponent<MapNetworkManager>();
            TestReflection.SetProperty(map, nameof(MapNetworkManager.ClusterClient), new ClusterClient(map));

            _previousManager = BaseGameNetworkManager.Singleton;
            _previousUsers = GameInstance.ServerUserHandlers;
            _previousGuilds = GameInstance.ServerGuildHandlers;
            TestReflection.SetStaticProperty(typeof(BaseGameNetworkManager), nameof(BaseGameNetworkManager.Singleton), map);
            GameInstance.ServerUserHandlers = _users;
            GameInstance.ServerGuildHandlers = _guilds;
            _users.ClearUsersAndPlayerCharacters();
            _guilds.ClearGuild();
            _answers.Clear();

            _player = TestCharacters.NewPlayer("Tester");
            _player.UserId = "user-1";
            _player.GuildId = GuildId;
            _player.Gold = Gold;
            _player.UserGold = Banked;
            Assert.That(_users.AddPlayerCharacter(Connection, _player));
            _guilds.SetGuild(GuildId, new GuildData(GuildId, "Wolves", "leader", new GuildRoleData[0]) { gold = Banked });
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

        /// <summary>What the database client does with the change of gold: the new amount, or an exception.</summary>
        private void DatabaseAnswers(Func<int, int> change)
        {
            _db.On<ChangeGoldReq, GoldResp>(nameof(IDatabaseClient.ChangeGoldAsync), request => new GoldResp() { Gold = change(request.ChangeAmount) });
            _db.On<ChangeGuildGoldReq, GuildGoldResp>(nameof(IDatabaseClient.ChangeGuildGoldAsync), request => new GuildGoldResp() { GuildGold = change(request.ChangeAmount) });
        }

        private void SendDeposit(Bank bank)
        {
            RequestHandlerData from = new RequestHandlerData(0, 0, null, Connection, new NetDataReader(new byte[0]));
            if (bank == Bank.User)
                _handlers.HandleRequestDepositUserGold(from, new RequestDepositUserGoldMessage() { gold = Deposit },
                    (code, response, extra) => _answers.Add((code, response.message))).Forget();
            else
                _handlers.HandleRequestDepositGuildGold(from, new RequestDepositGuildGoldMessage() { gold = Deposit },
                    (code, response, extra) => _answers.Add((code, response.message))).Forget();
            string method = bank == Bank.User ? nameof(IDatabaseClient.ChangeGoldAsync) : nameof(IDatabaseClient.ChangeGuildGoldAsync);
            Assert.That(_db.Calls, Is.EqualTo(new[] { method }), "the deposit reached the database");
        }

        private int BankGold(Bank bank)
        {
            if (bank == Bank.User)
                return _player.UserGold;
            Assert.That(_guilds.TryGetGuild(GuildId, out GuildData guild));
            return guild.gold;
        }

        private void AssertRefunded(Bank bank)
        {
            // Compared at once, so that a failure shows everything which went wrong
            Assert.That(_answers, Has.Count.EqualTo(1), "the request is answered once");
            Assert.That($"character {_player.Gold}, bank {BankGold(bank)}, {_answers[0].code} {_answers[0].message}",
                Is.EqualTo($"character {Gold}, bank {Banked}, {AckResponseCode.Error} {UITextKeys.UI_ERROR_INTERNAL_SERVER_ERROR}"));
        }

        [Test]
        public void ADepositIsGivenBackWhenTheDatabaseClientThrows([Values] Bank bank)
        {
            DatabaseAnswers(change => throw new InvalidOperationException("the database client broke"));
            LogAssert.Expect(LogType.Exception, new Regex("the database client broke"));
            SendDeposit(bank);
            AssertRefunded(bank);
        }

        [Test]
        public void ADepositIsGivenBackWhenTheDatabaseAnswersWithAnError([Values] Bank bank)
        {
            // A call which is not set up answers with an error
            SendDeposit(bank);
            AssertRefunded(bank);
        }

        [Test]
        public void ADepositIsGivenBackWhenTheDatabaseRefusesIt([Values] Bank bank)
        {
            DatabaseAnswers(change => -1);
            SendDeposit(bank);
            AssertRefunded(bank);
        }

        [Test]
        public void ADepositMovesTheGoldAndTakesTheFee([Values] Bank bank)
        {
            DatabaseAnswers(change => Banked + change);
            SendDeposit(bank);
            Assert.That(_player.Gold, Is.EqualTo(Gold - Deposit - Fee));
            Assert.That(BankGold(bank), Is.EqualTo(Banked + Deposit));
            Assert.That(_answers, Has.Count.EqualTo(1));
            Assert.That(_answers[0].code, Is.EqualTo(AckResponseCode.Success));
        }
    }
}
#endif
