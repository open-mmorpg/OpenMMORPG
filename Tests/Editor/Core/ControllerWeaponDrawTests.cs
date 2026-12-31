using MultiplayerARPG;
using MultiplayerARPG.GameData.Model.Playables;
using NUnit.Framework;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A character refuses to attack and to use skills while its weapons are sheathed, so the kit's
    /// controllers have to take them out first, and wait until the model has them in its hands.
    /// </summary>
    [Category(TestCategories.Harnessed)]
    [TestFixture(typeof(PlayerCharacterController))]
    [TestFixture(typeof(ShooterPlayerCharacterController))]
    public class ControllerWeaponDrawTests<T> : KitTestFixture where T : BasePlayerCharacterController
    {
        private PlayerCharacterEntity _player;
        private PlayableCharacterModel _model;
        private T _controller;

        [SetUp]
        public void SetUp()
        {
            UseGameInstance();
            _player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            _model = Objects.NewGameObject("Model").AddComponent<PlayableCharacterModel>();
            CharacterModelManager manager = _player.GetComponent<CharacterModelManager>();
            TestReflection.SetProperty(manager, "ActiveTpsModel", _model);
            TestReflection.SetProperty(_player, "ModelManager", manager);
            GameInstance.PlayingCharacter = _player;
            _controller = Objects.NewGameObject("Controller").AddComponent<T>();
            Sheathe();
        }

        [TearDown]
        public void TearDown()
        {
            GameInstance.PlayingCharacter = null;
        }

        [Test]
        public void SheathedWeaponsAreTakenOutAndWaitedFor()
        {
            Assert.That(PrepareWeapons(), Is.False, "ready before the model has drawn");
            Assert.That(_player.IsWeaponsSheathed, Is.False);

            PassDelay();
            Assert.That(PrepareWeapons(), Is.False, "ready while the model still has empty hands");

            TestReflection.SetProperty(_model, "IsWeaponsSheathed", false);
            PassDelay();
            Assert.That(PrepareWeapons(), Is.True);
        }

        [Test]
        public void AModelWhichNeverDrawsDoesNotBlockTheActionForever()
        {
            PrepareWeapons();
            TestReflection.SetField(_controller, "_prepareWeaponsTimeoutTime", Time.unscaledTime - 1f);
            PassDelay();
            Assert.That(PrepareWeapons(), Is.True);
        }

        [Test]
        public void WeaponsInTheHandsAreReadyAtOnce()
        {
            _player.IsWeaponsSheathed = false;
            Assert.That(PrepareWeapons(), Is.True);
        }

        [Test]
        public void WeaponsStaySheathedOnALadder()
        {
            CharacterLadderComponent climb = _player.gameObject.AddComponent<CharacterLadderComponent>();
            climb.ClimbingLadder = Objects.NewGameObject("Ladder").AddComponent<Ladder>();
            TestReflection.SetProperty(_player, "LadderComponent", climb);
            Assert.That(PrepareWeapons(), Is.True, "the character has to refuse the action, not the controller to wait");
            Assert.That(_player.IsWeaponsSheathed, Is.True);
        }

        [Test]
        public void ADeadCharacterDoesNotTakeWeaponsOut()
        {
            _player.CurrentHp = 0;
            Assert.That(PrepareWeapons(), Is.True);
            Assert.That(_player.IsWeaponsSheathed, Is.True);
        }

        private bool PrepareWeapons()
        {
            return (bool)TestReflection.Invoke(_controller, "PrepareWeapons");
        }

        private void PassDelay()
        {
            TestReflection.SetField(_controller, "_weaponsPreparedTime", Time.unscaledTime - 1f);
        }

        private void Sheathe()
        {
            _player.IsWeaponsSheathed = true;
            TestReflection.SetProperty(_model, "IsWeaponsSheathed", true);
        }
    }

    /// <summary>
    /// The default controller's own way into a fight. The shooter controller draws in its input
    /// loop, which only runs in play mode.
    /// </summary>
    [Category(TestCategories.Harnessed)]
    public class DefaultControllerAttackTests : KitTestFixture
    {
        [TearDown]
        public void TearDown()
        {
            GameInstance.PlayingCharacter = null;
        }

        [Test]
        public void AttackingTakesTheWeaponsOut()
        {
            UseGameInstance();
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            TestReflection.SetProperty(player, "ModelManager", player.GetComponent<CharacterModelManager>());
            player.IsWeaponsSheathed = true;
            GameInstance.PlayingCharacter = player;

            Objects.NewGameObject("Controller").AddComponent<PlayerCharacterController>().RequestAttack();
            Assert.That(player.IsWeaponsSheathed, Is.False);
        }
    }
}
