using System;
using LiteNetLibManager;
using MultiplayerARPG;
using MultiplayerARPG.Demo;
using NUnit.Framework;
using OpenMMORPG.Tests;
using UnityEngine;

namespace OpenMMORPG.Demo.Tests
{
    /// <summary>
    /// A character with its weapons put away takes them out before it acts, and what the player
    /// asked for waits for the draw instead of being lost (2026-12-31): a skill item was, and so was
    /// a tap of the Attack key with no enemy near. On a ladder nothing is drawn at all.
    ///
    /// The entity is not spawned, so its sheathed flag changes without the event that times the
    /// draw. A test says itself when the weapon reaches the hand (<see cref="WeaponInHandIn"/>).
    /// </summary>
    [Category(TestCategories.Harnessed)]
    public class DemoDrawBeforeActingTests : KitTestFixture
    {
        private PlayerCharacterEntity _player;
        private DemoWeaponSheathing _sheathing;
        private DemoPlayerController _controller;
        private AttackCounter _attack;

        [SetUp]
        public void SetUp()
        {
            TestGameInstance game = UseGameInstance();
            _player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            _attack = _player.gameObject.AddComponent<AttackCounter>();
            TestReflection.SetProperty(_player, "AttackComponent", _attack);
            TestReflection.SetProperty(_player, "UseSkillComponent", _player.gameObject.AddComponent<DefaultCharacterUseSkillComponent>());
            TestReflection.SetProperty(_player, "ReloadComponent", _player.gameObject.AddComponent<DefaultCharacterReloadComponent>());
            TestReflection.SetProperty(_player, "ChargeComponent", _player.gameObject.AddComponent<DefaultCharacterChargeComponent>());
            GiveToThisPlayer(_player);

            CharacterItem sword = CharacterItem.Create(game.DefaultWeaponItem);
            _player.SelectableWeaponSets.Add(new EquipWeapons() { rightHand = sword });
            TestReflection.SetProperty(_player.CachedData, "RightHandItem", sword);
            _player.IsWeaponsSheathed = true;

            _sheathing = _player.gameObject.AddComponent<DemoWeaponSheathing>();
            TestReflection.SetField(_sheathing, "_entity", _player);
            GameInstance.PlayingCharacter = _player;
            _controller = Objects.NewGameObject("Controller").AddComponent<DemoPlayerController>();
            TestReflection.SetProperty(_controller, "UISceneGameplay", NoDialogs());
        }

        [TearDown]
        public void TearDown()
        {
            GameInstance.PlayingCharacter = null;
        }

        [Test]
        public void NothingIsDrawnOnALadder()
        {
            Climb();

            Assert.That(_sheathing.Draw(), Is.False);
            TestReflection.Invoke(_controller, "DrawIfSheathed");
            Assert.That(_player.IsWeaponsSheathed, Is.True);
        }

        [Test]
        public void ASkillItemIsRefusedOnALadder()
        {
            SkillItem scroll = Scroll();
            Climb();

            Assert.That(_controller.UseHotkey(HotkeyType.Item, scroll.Id, default), Is.False);
            Assert.That(_player.IsWeaponsSheathed, Is.True);
            Assert.That(Queued.skill, Is.Null);
        }

        [Test]
        public void ASkillItemWaitsForTheDrawAndIsThenUsed()
        {
            SkillItem scroll = Scroll();

            Assert.That(_controller.UseHotkey(HotkeyType.Item, scroll.Id, default), Is.True);
            Assert.That(_player.IsWeaponsSheathed, Is.False, "it draws");
            Assert.That(Queued.skill, Is.Null, "used now, the kit refuses it and forgets it");

            TestReflection.Invoke(_controller, "ReleaseHeldHotkey");
            Assert.That(Queued.skill, Is.SameAs(scroll.SkillData));
            Assert.That(Queued.itemIndex, Is.EqualTo(0));
        }

        [Test]
        public void AnItemWhichCastsNothingDrawsNothing()
        {
            Item stone = TestInventory.Item(Objects);
            _player.NonEquipItems.Add(CharacterItem.Create(stone));

            _controller.UseHotkey(HotkeyType.Item, stone.Id, default);
            Assert.That(_player.IsWeaponsSheathed, Is.True);
        }

        [Test]
        public void ASkillItemWhichIsNotInTheBagDrawsNothing()
        {
            SkillItem scroll = Scroll();
            _player.NonEquipItems.Clear();

            Assert.That(_controller.UseHotkey(HotkeyType.Item, scroll.Id, default), Is.False);
            Assert.That(_player.IsWeaponsSheathed, Is.True);
        }

        [Test]
        public void ATappedAttackSwingsOnceWhenTheWeaponIsInTheHand()
        {
            TestReflection.Invoke(_controller, "HoldSwingForDraw");
            Assert.That(_player.IsWeaponsSheathed, Is.False, "it draws");

            WeaponInHandIn(1f);
            Frame();
            Assert.That(_attack.Count, Is.EqualTo(0), "not with empty hands");

            WeaponInHandIn(0f);
            Frame();
            Frame();
            Assert.That(_attack.Count, Is.EqualTo(1));
        }

        [Test]
        public void ATappedAttackIsForgottenWhenTheWeaponsArePutAway()
        {
            TestReflection.Invoke(_controller, "HoldSwingForDraw");
            _player.IsWeaponsSheathed = true;
            Frame();
            _player.IsWeaponsSheathed = false;
            Frame();
            Assert.That(_attack.Count, Is.EqualTo(0));
        }

        private void Frame()
        {
            TestReflection.Invoke(_controller, "ReleaseHeldSwing");
        }

        private void WeaponInHandIn(float seconds)
        {
            TestReflection.SetField(_sheathing, "_readyAt", Time.unscaledTime + seconds);
        }

        private BasePlayerCharacterController.UsingSkillData Queued
        {
            get { return TestReflection.GetField<BasePlayerCharacterController.UsingSkillData>(_controller, "_queueUsingSkill"); }
        }

        /// <summary>A scroll in the bag which casts a skill.</summary>
        private SkillItem Scroll()
        {
            SkillItem scroll = Objects.Create<SkillItem>("TestScroll")
                .With("usingSkill", Objects.Create<Skill>("TestMend"))
                .With("usingSkillLevel", 1);
            GameInstance.Items[scroll.DataId] = scroll;
            _player.NonEquipItems.Add(CharacterItem.Create(scroll));
            return scroll;
        }

        private void Climb()
        {
            CharacterLadderComponent climb = _player.gameObject.AddComponent<CharacterLadderComponent>();
            climb.ClimbingLadder = Objects.NewGameObject("Ladder").AddComponent<Ladder>();
            TestReflection.SetProperty(_player, "LadderComponent", climb);
        }

        /// <summary>Makes the entity the one this client owns, without a connection.</summary>
        private void GiveToThisPlayer(PlayerCharacterEntity player)
        {
            LiteNetLibGameManager manager = Objects.NewGameObject("Network").AddComponent<LiteNetLibGameManager>();
            TestReflection.SetProperty(manager, "IsClient", true);
            TestReflection.SetProperty(manager, "ClientConnectionId", 1L);
            TestReflection.SetProperty(player.Identity, "Manager", manager);
            TestReflection.SetProperty(player.Identity, "ConnectionId", 1L);
        }

        /// <summary>The gameplay UI, with the dialogs that would block the controller closed.</summary>
        private UISceneGameplay NoDialogs()
        {
            UISceneGlobal previous = UISceneGlobal.Singleton;
            UISceneGlobal global = Objects.NewGameObject("GlobalUI").AddComponent<UISceneGlobal>();
            global.uiMessageDialog = Closed<UIMessageDialog>();
            global.uiInputDialog = Closed<UIInputDialog>();
            global.uiPasswordDialog = Closed<UIInputDialog>();
            TestReflection.SetStaticProperty(typeof(UISceneGlobal), "Singleton", global);
            Objects.Own(new Restore(() => TestReflection.SetStaticProperty(typeof(UISceneGlobal), "Singleton", previous)));
            return Objects.NewGameObject("GameplayUI").AddComponent<UISceneGameplay>();
        }

        private T Closed<T>() where T : UIBase
        {
            GameObject dialog = Objects.NewGameObject(typeof(T).Name);
            dialog.SetActive(false);
            T ui = dialog.AddComponent<T>();
            ui.root = dialog;
            return ui;
        }

        private sealed class Restore : IDisposable
        {
            private readonly Action _restore;

            public Restore(Action restore)
            {
                _restore = restore;
            }

            public void Dispose()
            {
                _restore();
            }
        }

        /// <summary>Counts the swings the entity accepts; the kit's own component needs a server for them.</summary>
        private sealed class AttackCounter : MonoBehaviour, ICharacterAttackComponent
        {
            public int Count { get; private set; }
            public bool IsAttacking { get { return false; } }
            public float LastAttackEndTime { get { return 0f; } }
            public bool IsSkipMovementValidationWhileAttacking { get { return false; } }
            public bool IsUseRootMotionWhileAttacking { get { return false; } }
            public float MoveSpeedRateWhileAttacking { get { return 1f; } }
            public MovementRestriction MovementRestrictionWhileAttacking { get { return default; } }
            public Action OnAttackStart { get; set; }
            public Action<int> OnAttackTrigger { get; set; }
            public Action OnAttackEnd { get; set; }
            public Action OnAttackInterupted { get; set; }

            public void CancelAttack() { }
            public void ClearAttackStates() { }
            public void Attack(WeaponHandlingState weaponHandlingState) { Count++; }
        }
    }
}
