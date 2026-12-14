using LiteNetLibManager;
using MultiplayerARPG;
using NUnit.Framework;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A client gets another character's aim and look position a few times a second
    /// (<see cref="BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL"/>), which jumps when it is shown as it is.
    /// The smoothed ones move from what is shown to each new value in the time until the next is due.
    /// A character of these tests is not spawned, which makes it one that is neither the server's nor its
    /// client's own: another player's, as a client has it.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class SmoothedAimAndLookTests : KitTestFixture
    {
        private const float Interval = BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL;
        private static readonly Vector3 A = new Vector3(10f, 2f, 0f);
        private static readonly Vector3 B = new Vector3(10f, 2f, 8f);
        private static readonly Vector3 C = new Vector3(18f, 2f, 8f);

        [Test]
        public void APositionMovesInAStraightLineAndIsThereWhenTheNextIsDue()
        {
            var smoother = new RelayedVector3Smoother();
            smoother.SnapTo(A);
            Assert.That(smoother.GetValue(100f), Is.EqualTo(A), "The first one is shown at once");

            smoother.MoveTo(B, 100f, Interval);

            Assert.That(smoother.GetValue(100f), Is.EqualTo(A), "It does not jump");
            AssertNear(new Vector3(10f, 2f, 2f), smoother.GetValue(100f + Interval * 0.25f));
            AssertNear(new Vector3(10f, 2f, 4f), smoother.GetValue(100f + Interval * 0.5f));
            AssertNear(B, smoother.GetValue(100f + Interval));
            Assert.That(smoother.GetValue(100f + Interval * 3f), Is.EqualTo(B), "And it stays there");
        }

        [Test]
        public void APositionWhichComesOnTheWayIsMovedToFromWhatIsShown()
        {
            var smoother = new RelayedVector3Smoother();
            smoother.SnapTo(A);
            smoother.MoveTo(B, 100f, Interval);
            float early = 100f + Interval * 0.5f;
            Vector3 shown = smoother.GetValue(early);

            smoother.MoveTo(C, early, Interval);

            AssertNear(shown, smoother.GetValue(early));
            AssertNear(Vector3.Lerp(shown, C, 0.5f), smoother.GetValue(early + Interval * 0.5f));
            AssertNear(C, smoother.GetValue(early + Interval));
        }

        [Test]
        public void AnAimMovesItsPositionAndTurnsItsDirection()
        {
            AimPosition from = AimPosition.CreateDirection(A, Vector3.forward);
            AimPosition to = AimPosition.CreateDirection(B, Vector3.right);
            var smoother = new RelayedAimPositionSmoother();
            smoother.SnapTo(from);
            smoother.MoveTo(to, 100f, Interval);

            AimPosition start = smoother.GetValue(100f);
            AssertNear(A, start.position);
            AssertNear(Vector3.forward, start.direction, 0.011f);

            AimPosition half = smoother.GetValue(100f + Interval * 0.5f);
            Assert.AreEqual(AimPositionType.Direction, half.type);
            AssertNear(new Vector3(10f, 2f, 4f), half.position);
            // Half of the quarter turn, and not half of the way between the two points: within a step of 0.01
            AssertNear(new Vector3(0.7071f, 0f, 0.7071f), half.direction, 0.011f);

            AssertNear(B, smoother.GetValue(100f + Interval).position);
            // Once it is there it is the aim itself
            AimPosition end = smoother.GetValue(100f + Interval * 3f);
            Assert.That(end.position, Is.EqualTo(to.position));
            Assert.AreEqual(to.direction.x, end.direction.x);
            Assert.AreEqual(to.direction.y, end.direction.y);
            Assert.AreEqual(to.direction.z, end.direction.z);
        }

        [Test]
        public void AnAimOfAnotherTypeIsShownAtOnce()
        {
            var smoother = new RelayedAimPositionSmoother();
            smoother.MoveTo(AimPosition.CreateDirection(A, Vector3.forward), 100f, Interval);
            Assert.That(smoother.GetValue(100f).position, Is.EqualTo(A), "The first one, after none");

            smoother.MoveTo(AimPosition.CreatePosition(B), 100f, Interval);

            Assert.AreEqual(AimPositionType.Position, smoother.GetValue(100f).type);
            Assert.That(smoother.GetValue(100f).position, Is.EqualTo(B));

            smoother.MoveTo(AimPosition.CreatePosition(C), 100f, Interval);
            AssertNear(Vector3.Lerp(B, C, 0.5f), smoother.GetValue(100f + Interval * 0.5f).position);
        }

        [Test]
        public void AnotherPlayersLookMovesToEachNewOneInTheRelayInterval()
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);

            // With its spawn, and then from never set (the default controller does not set it) to set
            TestReflection.Invoke(player, "OnLookPositionChange", true, Vector3.zero, Vector3.zero);
            TestReflection.Invoke(player, "OnLookPositionChange", false, Vector3.zero, A);
            Assert.That(player.SmoothedLookPosition, Is.EqualTo(A), "Not on the way from the world's origin");

            TestReflection.Invoke(player, "OnLookPositionChange", false, A, B);

            AssertNear(A, player.SmoothedLookPosition);
            var smoother = TestReflection.GetField<RelayedVector3Smoother>(player, "_smoothedLookPosition");
            AssertNear(Vector3.Lerp(A, B, 0.5f), smoother.GetValue(Time.unscaledTime + Interval * 0.5f));
            AssertNear(B, smoother.GetValue(Time.unscaledTime + Interval));
        }

        [Test]
        public void AnotherCharactersAimMovesToEachNewOneInTheRelayInterval()
        {
            MonsterCharacterEntity monster = TestCombatants.Create<MonsterCharacterEntity>(Objects);
            AimPosition first = AimPosition.CreateDirection(A, Vector3.forward);
            AimPosition second = AimPosition.CreateDirection(B, Vector3.forward);

            TestReflection.Invoke(monster, "OnAimPositionChange", true, default(AimPosition), first);
            Assert.That(monster.SmoothedAimPosition.position, Is.EqualTo(A));

            TestReflection.Invoke(monster, "OnAimPositionChange", false, first, second);

            AssertNear(A, monster.SmoothedAimPosition.position);
            var smoother = TestReflection.GetField<RelayedAimPositionSmoother>(monster, "_smoothedAimPosition");
            AssertNear(Vector3.Lerp(A, B, 0.5f), smoother.GetValue(Time.unscaledTime + Interval * 0.5f).position);
            AssertNear(B, smoother.GetValue(Time.unscaledTime + Interval).position);
        }

        // Times of these tests are near 100 seconds, where a float has steps of 0.000008
        private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 0.001f)
        {
            Assert.That(Vector3.Distance(expected, actual), Is.LessThanOrEqualTo(tolerance), $"expected {expected:F4}, was {actual:F4}");
        }
    }
}
