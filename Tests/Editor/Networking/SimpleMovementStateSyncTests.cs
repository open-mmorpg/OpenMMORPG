using LiteNetLibManager;
using MultiplayerARPG;
using NUnit.Framework;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// Simple movement sends its movement states with the transform, and the transform only sends when it
    /// moves or turns. A state which changes in place (crouching, crawling, landing) has to ask the transform
    /// to send, or other players never see it until the character moves again.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class SimpleMovementStateSyncTests : KitTestFixture
    {
        private const string ExtraDataChangedField = "_extraDataChanged";

        private static bool IsMarked(LiteNetLibTransform networkTransform)
        {
            return TestReflection.GetField<bool>(networkTransform, ExtraDataChangedField);
        }

        private static void ClearMark(LiteNetLibTransform networkTransform)
        {
            TestReflection.SetField(networkTransform, ExtraDataChangedField, false);
        }

        private static void AssertStateChangesAreMarked(object movement, LiteNetLibTransform networkTransform)
        {
            Assert.That(IsMarked(networkTransform), Is.False);

            TestReflection.SetProperty(movement, "ExtraMovementState", ExtraMovementState.IsCrouching);
            Assert.That(IsMarked(networkTransform), Is.True, "Crouching in place is sent");

            ClearMark(networkTransform);
            TestReflection.SetProperty(movement, "ExtraMovementState", ExtraMovementState.IsCrouching);
            Assert.That(IsMarked(networkTransform), Is.False, "An unchanged state asks for nothing");

            TestReflection.SetProperty(movement, "MovementState", MovementState.IsGrounded);
            Assert.That(IsMarked(networkTransform), Is.True, "Landing in place is sent");

            ClearMark(networkTransform);
            TestReflection.SetProperty(movement, "MovementState", MovementState.IsGrounded);
            Assert.That(IsMarked(networkTransform), Is.False, "An unchanged state asks for nothing");
        }

        [Test]
        public void CharacterControllerMovementSendsAStateChangedInPlace()
        {
            PlayerCharacterEntity entity = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            LiteNetLibTransform networkTransform = entity.gameObject.AddComponent<LiteNetLibTransform>();
            var functions = new BuiltInSimpleEntityMovementFunctions3D(entity, null, null);
            try
            {
                Assert.That(functions.NetworkedTransform, Is.SameAs(networkTransform));
                AssertStateChangesAreMarked(functions, networkTransform);
            }
            finally
            {
                functions.EntityOnDestroy();
            }
        }

        [Test]
        public void NavMeshMovementSendsAStateChangedInPlace()
        {
            GameObject gameObject = Objects.NewGameObject("Simple nav mesh movement");
            gameObject.AddComponent<PlayerCharacterEntity>();
            var movement = gameObject.AddComponent<SimpleNavMeshEntityMovement>();
            LiteNetLibTransform networkTransform = gameObject.GetComponent<LiteNetLibTransform>();
            // Its setup, which looks the transform up, does not run in edit mode
            TestReflection.SetProperty(movement, nameof(SimpleNavMeshEntityMovement.NetworkedTransform), networkTransform);

            AssertStateChangesAreMarked(movement, networkTransform);
        }
    }
}
