using System;
using Insthync.CameraAndInput;
using NUnit.Framework;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// Mobile movement joysticks which share a toggle group toggle on and off together. Un-toggling
    /// one used to go through its pointer-up handling with its pre-toggle state still set, which
    /// toggled it back on, so the two joysticks switched each other on and off until the stack ran out.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class MobileJoystickToggleGroupTests : KitTestFixture
    {
        private const int MaxToggleChanges = 20;

        private MobileMovementJoystick _first;
        private MobileMovementJoystick _second;
        private int _toggleChanges;

        [SetUp]
        public void SetUp()
        {
            _toggleChanges = 0;
            _first = NewJoystick("First");
            _second = NewJoystick("Second");
        }

        [TearDown]
        public void TearDown()
        {
            // Start and OnDestroy never run in edit mode, so the group is filled and emptied here
            MobileInputToggleInstanceManager.Remove(_first);
            MobileInputToggleInstanceManager.Remove(_second);
        }

        private MobileMovementJoystick NewJoystick(string name)
        {
            GameObject root = Objects.NewGameObject(name);
            MobileMovementJoystick joystick = root.AddComponent<MobileMovementJoystick>();
            joystick.toggleGroupName = "Movement";
            joystick.useAxisX = false;
            joystick.useAxisY = false;
            joystick.setAsLastSiblingOnDrag = false;
            joystick.controllerHandler = Objects.NewGameObject(name + "Handler").AddComponent<RectTransform>();
            joystick.controllerToggler = Objects.NewGameObject(name + "Toggler").AddComponent<RectTransform>();
            joystick.controllerToggler.gameObject.SetActive(false);
            joystick.onToggle.AddListener(_ =>
            {
                // Turns endless recursion into a failure instead of a stack overflow which ends the test run
                if (++_toggleChanges > MaxToggleChanges)
                    throw new InvalidOperationException("The toggle group keeps switching");
            });
            MobileInputToggleInstanceManager.Add(joystick);
            return joystick;
        }

        /// <summary>The first joystick was dragged into its toggle range and let go, which toggles the group on.</summary>
        private void ToggleFirstByDragging()
        {
            TestReflection.SetProperty(_first, nameof(MobileMovementJoystick.PreToggled), true);
            _first.UpdateToggle(true);
            Assert.That(_first.IsToggled && _second.IsToggled, Is.True, "Toggling one toggles the group");
            _toggleChanges = 0;
        }

        [Test]
        public void UnTogglingAJoystickUnTogglesItsGroupOnce()
        {
            ToggleFirstByDragging();

            Assert.DoesNotThrow(() => _first.UnToggle());

            Assert.That(_first.IsToggled, Is.False);
            Assert.That(_second.IsToggled, Is.False);
            Assert.That(_first.PreToggled, Is.False);
            Assert.That(_first.controllerToggler.gameObject.activeSelf, Is.False);
            Assert.That(_second.controllerToggler.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void UnTogglingTheOtherJoystickUnTogglesTheGroupToo()
        {
            ToggleFirstByDragging();

            Assert.DoesNotThrow(() => _second.UnToggle());

            Assert.That(_first.IsToggled, Is.False);
            Assert.That(_second.IsToggled, Is.False);
        }
    }
}
