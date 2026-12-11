using NUnit.Framework;
using UnityEngine;
using UtilsComponents;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// Every piece of equipment and every model effect follows its character's layer with a
    /// SetLayerFollowGameObject. It used to set the layer of every transform below it on every frame,
    /// a quarter of a map server's frame with 48 players. It now sets them when something that decides
    /// them changed, so each thing the every-frame pass used to catch must still be caught.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class SetLayerFollowGameObjectTests : KitTestFixture
    {
        private const int EntityLayer = 9;
        private const int OtherLayer = 10;
        private const int PrefabLayer = 0;

        private GameObject _entity;
        private GameObject _equipment;
        private GameObject _child;
        private GameObject _grandchild;
        private SetLayerFollowGameObject _follow;

        [SetUp]
        public void SetUp()
        {
            _entity = Objects.NewGameObject("Entity");
            _entity.layer = EntityLayer;
            _equipment = NewChild("Equipment", _entity);
            _child = NewChild("Child", _equipment);
            _grandchild = NewChild("Grandchild", _child);
            _follow = _equipment.AddComponent<SetLayerFollowGameObject>();
            _follow.source = _entity;
        }

        private GameObject NewChild(string name, GameObject parent)
        {
            GameObject child = Objects.NewGameObject(name);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        /// <summary>One frame: LateUpdate is not called in edit mode.</summary>
        private void Frame()
        {
            TestReflection.Invoke(_follow, "LateUpdate");
        }

        [Test]
        public void TheObjectAndEverythingBelowItGetTheSourcesLayer()
        {
            Frame();

            Assert.That(_equipment.layer, Is.EqualTo(EntityLayer));
            Assert.That(_child.layer, Is.EqualTo(EntityLayer));
            Assert.That(_grandchild.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void NothingIsSetAgainWhileNothingChanged()
        {
            Frame();
            // Stands in for a count of the passes: a second pass would put it back.
            _grandchild.layer = OtherLayer;

            Frame();

            Assert.That(_grandchild.layer, Is.EqualTo(OtherLayer));
        }

        [Test]
        public void AChangeOfTheSourcesLayerIsFollowed()
        {
            Frame();
            _entity.layer = OtherLayer;

            Frame();

            Assert.That(_equipment.layer, Is.EqualTo(OtherLayer));
            Assert.That(_grandchild.layer, Is.EqualTo(OtherLayer));
        }

        [Test]
        public void AnotherSourceIsFollowed()
        {
            Frame();
            GameObject otherEntity = Objects.NewGameObject("OtherEntity");
            otherEntity.layer = OtherLayer;

            _follow.source = otherEntity;
            Frame();

            Assert.That(_grandchild.layer, Is.EqualTo(OtherLayer));
        }

        [Test]
        public void ATransformAddedBelowLaterGetsTheLayer()
        {
            Frame();

            GameObject added = NewChild("Added", _grandchild);
            Assert.That(added.layer, Is.EqualTo(PrefabLayer));
            Frame();

            Assert.That(added.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void AnInactiveChildIsLeftAloneUntilItIsActivated()
        {
            _child.SetActive(false);
            Frame();
            Assert.That(_child.layer, Is.EqualTo(PrefabLayer), "left out while inactive, as before");
            Assert.That(_grandchild.layer, Is.EqualTo(PrefabLayer));

            _child.SetActive(true);
            Frame();

            Assert.That(_child.layer, Is.EqualTo(EntityLayer));
            Assert.That(_grandchild.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void InactiveChildrenAreSetAtOnceWhenAskedFor()
        {
            _follow.includeInactiveLayers = true;
            _child.SetActive(false);

            Frame();

            Assert.That(_child.layer, Is.EqualTo(EntityLayer));
            Assert.That(_grandchild.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void TheObjectsOwnLayerIsPutBackWhenSomethingElseSetsIt()
        {
            Frame();
            // As a SetLayerRecursively on a parent does.
            _equipment.layer = OtherLayer;
            _grandchild.layer = OtherLayer;

            Frame();

            Assert.That(_equipment.layer, Is.EqualTo(EntityLayer));
            Assert.That(_grandchild.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void OnlyTheObjectItselfIsSetWhenChildrenAreNotAskedFor()
        {
            _follow.setChildrenLayersRecursively = false;

            Frame();

            Assert.That(_equipment.layer, Is.EqualTo(EntityLayer));
            Assert.That(_child.layer, Is.EqualTo(PrefabLayer));

            _follow.setChildrenLayersRecursively = true;
            Frame();
            Assert.That(_child.layer, Is.EqualTo(EntityLayer), "a changed setting is applied");
        }

        [Test]
        public void EnablingItAgainSetsTheLayersAgain()
        {
            Frame();
            _grandchild.layer = OtherLayer;

            // A pooled effect comes back this way. OnEnable is not called in edit mode.
            TestReflection.Invoke(_follow, "OnEnable");
            Frame();

            Assert.That(_grandchild.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void RefreshSetsTheLayersAtOnce()
        {
            Frame();
            _grandchild.layer = OtherLayer;

            _follow.Refresh();

            Assert.That(_grandchild.layer, Is.EqualTo(EntityLayer));
        }

        [Test]
        public void WithoutASourceNothingIsSet()
        {
            _follow.source = null;

            Frame();
            _follow.Refresh();

            Assert.That(_equipment.layer, Is.EqualTo(PrefabLayer));
        }
    }
}
