using MultiplayerARPG.MMO;
using NUnit.Framework;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A map server sends a user's `Online` update to the cluster only when it changed or the heartbeat
    /// is due; other map servers count a user online only if seen within 5 s.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class ClusterOnlineHeartbeatTests
    {
        [Test]
        public void AUserNotSentYetIsSent()
        {
            Assert.That(MapNetworkManager.ShouldSendClusterOnline(false, 0UL, 0f, 7UL, 10f), Is.True);
        }

        [Test]
        public void AChangedUserIsSent()
        {
            Assert.That(MapNetworkManager.ShouldSendClusterOnline(true, 7UL, 10f, 8UL, 10.5f), Is.True);
        }

        [Test]
        public void AnUnchangedUserIsNotSentBeforeTheHeartbeat()
        {
            Assert.That(MapNetworkManager.ShouldSendClusterOnline(true, 7UL, 10f, 7UL, 12f), Is.False);
        }

        [Test]
        public void AnUnchangedUserIsSentWhenTheHeartbeatIsDue()
        {
            Assert.That(MapNetworkManager.ShouldSendClusterOnline(true, 7UL, 10f, 7UL, 10f + MapNetworkManager.CLUSTER_ONLINE_HEARTBEAT_SECONDS), Is.True);
        }

        [Test]
        public void TheHeartbeatKeepsAUserOnlineOnOtherMaps()
        {
            Assert.That(MapNetworkManager.CLUSTER_ONLINE_HEARTBEAT_SECONDS, Is.LessThan(MultiplayerARPG.DefaultClientOnlineCharacterHandlers.OnlineDuration - 1));
        }
    }
}
