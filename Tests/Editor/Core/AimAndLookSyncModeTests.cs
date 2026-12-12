using LiteNetLibManager;
using MultiplayerARPG;
using NUnit.Framework;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// Where a player aims and looks changes on most frames, and only that player's client and the server use
    /// it: other clients get the aim of an attack or a skill with its trigger. As ClientMulticast fields the
    /// server sent every change of them on to every player who could see the character.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class AimAndLookSyncModeTests : KitTestFixture
    {
        [Test]
        public void AimAndLookGoToTheServerOnly()
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            TestReflection.Invoke(player, "SetupNetElements");

            Assert.AreEqual(LiteNetLibSyncFieldMode.ClientToServer, Mode(player, "aimPosition"));
            Assert.AreEqual(LiteNetLibSyncFieldMode.ClientToServer, Mode(player, "lookPosition"));
        }

        [Test]
        public void WhatOtherClientsShowOfAPlayerStillGoesToThem()
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            TestReflection.Invoke(player, "SetupNetElements");

            // The pitch turns the character's upper body, sheathing changes the model, the target is shown
            Assert.AreEqual(LiteNetLibSyncFieldMode.ClientMulticast, Mode(player, "pitch"));
            Assert.AreEqual(LiteNetLibSyncFieldMode.ClientMulticast, Mode(player, "isWeaponsSheathed"));
            Assert.AreEqual(LiteNetLibSyncFieldMode.ClientMulticast, Mode(player, "targetEntityId"));
        }

        [Test]
        public void AMonstersAimStaysOnTheServer()
        {
            MonsterCharacterEntity monster = TestCombatants.Create<MonsterCharacterEntity>(Objects);
            TestReflection.Invoke(monster, "SetupNetElements");

            Assert.AreEqual(LiteNetLibSyncFieldMode.ClientToServer, Mode(monster, "aimPosition"));
        }

        private static LiteNetLibSyncFieldMode Mode(BaseCharacterEntity entity, string fieldName)
        {
            return TestReflection.GetField<LiteNetLibSyncField>(entity, fieldName).syncMode;
        }
    }
}
