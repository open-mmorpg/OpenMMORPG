#if ENABLE_INPUT_SYSTEM
using System.Collections.Generic;
using Insthync.CameraAndInput;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// "Fire1" and "Fire2" exist only in the legacy input manager. In a project which uses the Input
    /// System alone they still have to be the mouse buttons, or the shooter controller can't attack.
    /// Only the held state is tested: the Input System reports no press or release frames in edit mode.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class FireButtonTests : KitTestFixture
    {
        private Dictionary<string, bool> _validButtons;
        private Mouse _mouse;
        private Mouse _previousMouse;
        private InputSettingManager _settings;
        private InputSettingManager _previousSettings;

        [SetUp]
        public void SetUp()
        {
            // What the legacy input manager answers when it is turned off
            _validButtons = TestReflection.GetStaticField<Dictionary<string, bool>>(typeof(InputManager), "s_validButtons");
            _validButtons["Fire1"] = _validButtons["Fire2"] = false;
            InputManager.Initialize();
            _previousSettings = InputSettingManager.Singleton;
            _settings = Objects.NewGameObject("Settings").AddComponent<InputSettingManager>();
            TestReflection.SetStaticProperty(typeof(InputSettingManager), "Singleton", _settings);
            _previousMouse = Mouse.current;
            _mouse = InputSystem.AddDevice<Mouse>();
            _mouse.MakeCurrent();
        }

        [TearDown]
        public void TearDown()
        {
            InputSystem.RemoveDevice(_mouse);
            _previousMouse?.MakeCurrent();
            TestReflection.SetStaticProperty(typeof(InputSettingManager), "Singleton", _previousSettings);
            _validButtons.Clear();
            InputManager.Initialize();
        }

        [TestCase("Fire1", MouseButton.Left)]
        [TestCase("Fire2", MouseButton.Right)]
        public void FireButtonsAreMouseButtonsWithoutTheLegacyInputManager(string name, MouseButton button)
        {
            Assert.That(InputManager.GetButton(name), Is.False);

            Send(new MouseState().WithButton(button));
            Assert.That(InputManager.GetButton(name), Is.True);

            Send(new MouseState());
            Assert.That(InputManager.GetButton(name), Is.False);
        }

        [Test]
        public void AKeySettingReplacesTheMouseButton()
        {
            _settings.settings = new[] { new InputSettingManager.InputSetting() { keyName = "Fire1", keyCode = KeyCode.Mouse1 } };
            _settings.settingsSaveKeyPrefix = "FIRE_BUTTON_TESTS";
            _settings.Setup();

            Send(new MouseState().WithButton(MouseButton.Left));
            Assert.That(InputManager.GetButton("Fire1"), Is.False);
            Send(new MouseState().WithButton(MouseButton.Right));
            Assert.That(InputManager.GetButton("Fire1"), Is.True);
        }

        private void Send(MouseState state)
        {
            InputSystem.QueueStateEvent(_mouse, state);
            InputSystem.Update();
        }
    }
}
#endif
