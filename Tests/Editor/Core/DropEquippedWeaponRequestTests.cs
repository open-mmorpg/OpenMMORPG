using MultiplayerARPG;
using NUnit.Framework;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// The owning client checks a drop before it asks the server for it. An equipped weapon is found by its
    /// weapon set, so that is the number to check: the item index means nothing for it.
    /// </summary>
    [Category(TestCategories.Harnessed)]
    public class DropEquippedWeaponRequestTests : KitTestFixture
    {
        [TestCase(InventoryType.EquipWeaponRight)]
        [TestCase(InventoryType.EquipWeaponLeft)]
        public void AWeaponSetTheCharacterDoesNotHaveIsRefused(InventoryType inventoryType)
        {
            UseGameInstance();
            PlayerCharacterEntity entity = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            entity.SelectableWeaponSets.Add(new EquipWeapons());
            // Its setup, which adds these, does not run in edit mode. They say whether it is busy.
            TestReflection.SetProperty(entity, nameof(entity.AttackComponent), entity.gameObject.AddComponent<DefaultCharacterAttackComponent>());
            TestReflection.SetProperty(entity, nameof(entity.UseSkillComponent), entity.gameObject.AddComponent<DefaultCharacterUseSkillComponent>());
            TestReflection.SetProperty(entity, nameof(entity.ReloadComponent), entity.gameObject.AddComponent<DefaultCharacterReloadComponent>());
            // An item cannot be taken off within half a second of an action, and the editor may have only just started
            TestReflection.SetProperty(entity.AttackComponent, nameof(entity.LastAttackEndTime), -1f);
            TestReflection.SetProperty(entity.UseSkillComponent, nameof(entity.LastUseSkillEndTime), -1f);
            TestReflection.SetProperty(entity.ReloadComponent, nameof(entity.LastReloadEndTime), -1f);
            Assert.That(entity.CanDropItem() && entity.CanUnEquipItem(), Is.True, "Nothing else refuses the drop");

            bool sent = true;
            Assert.That(() => sent = entity.CallCmdDropItem(inventoryType, 0, 1, 1), Throws.Nothing);
            Assert.That(sent, Is.False);
        }
    }
}
