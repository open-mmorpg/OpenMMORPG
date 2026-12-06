using MultiplayerARPG;
using NUnit.Framework;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A look change too small to send at once is held back, not dropped: the server aims missiles
    /// with the look position, so it has to end up with the one the camera settled on.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class LookSyncSettleTests : KitTestFixture
    {
        [Test]
        public void LookChangeInsideTheDeadbandGoesOutOnceSettled()
        {
            PlayerCharacterEntity player = TestCombatants.Create<PlayerCharacterEntity>(Objects);
            Vector3 look = new Vector3(0f, 0f, 50f);
            // 0.2 degrees to the side
            Vector3 settled = look + Vector3.right * 0.17f;
            player.LookPosition = look;
            player.LookPosition = settled;
            Assert.That(player.LookPosition, Is.EqualTo(look));

            TestReflection.SetField(player, "_lookSyncTime", Time.unscaledTime - 1f);
            player.LookPosition = settled;
            Assert.That(player.LookPosition, Is.EqualTo(settled));
        }
    }
}
