using LiteNetLibManager;
using MultiplayerARPG;
using NUnit.Framework;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// Where a character aims and where a player looks change on most frames, and the server sent every change
    /// of them on to every player who could see the character. Other clients still get both, at most once in
    /// <see cref="BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL"/>: the server has every change, and an attack
    /// or a skill sends its aim with its trigger.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class AimAndLookRelayIntervalTests : KitTestFixture
    {
        [Test]
        public void OtherClientsStillGetAimAndLookAndLessOften()
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            TestReflection.Invoke(player, "SetupNetElements");

            foreach (string fieldName in new[] { "aimPosition", "lookPosition" })
            {
                Assert.AreEqual(LiteNetLibSyncFieldMode.ClientMulticast, Field(player, fieldName).syncMode, fieldName);
                Assert.AreEqual(BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL, Field(player, fieldName).serverSendInterval, fieldName);
            }
            Assert.Greater(BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL, 0f);
        }

        [Test]
        public void WhatOtherClientsShowOfAPlayerOnEveryFrameIsNotSlowed()
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            TestReflection.Invoke(player, "SetupNetElements");

            // The pitch turns the character's upper body, sheathing changes the model, the target is shown
            foreach (string fieldName in new[] { "pitch", "isWeaponsSheathed", "targetEntityId" })
            {
                Assert.AreEqual(LiteNetLibSyncFieldMode.ClientMulticast, Field(player, fieldName).syncMode, fieldName);
                Assert.AreEqual(0f, Field(player, fieldName).serverSendInterval, fieldName);
            }
        }

        [Test]
        public void AMonstersAimHasTheIntervalToo()
        {
            MonsterCharacterEntity monster = TestCombatants.Create<MonsterCharacterEntity>(Objects);
            TestReflection.Invoke(monster, "SetupNetElements");

            Assert.AreEqual(BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL, Field(monster, "aimPosition").serverSendInterval);
        }

        private static LiteNetLibSyncField Field(BaseCharacterEntity entity, string fieldName)
        {
            return TestReflection.GetField<LiteNetLibSyncField>(entity, fieldName);
        }
    }
}
