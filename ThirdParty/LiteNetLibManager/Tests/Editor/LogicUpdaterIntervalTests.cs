using NUnit.Framework;

namespace LiteNetLibManager.Tests
{
    public class LogicUpdaterIntervalTests
    {
        [Test]
        public void TimersWithDifferentPhasesNeverShareATick()
        {
            var updater = new LogicUpdater(1.0 / 20);
            int baseline = 0, interest = 0, online = 0;
            for (uint tick = 0; tick < 100; ++tick)
            {
                bool a = updater.IsIntervalTick(tick, 1f, 0.0);
                bool b = updater.IsIntervalTick(tick, 1f, 1.0 / 3.0);
                bool c = updater.IsIntervalTick(tick, 1f, 2.0 / 3.0);
                Assert.LessOrEqual((a ? 1 : 0) + (b ? 1 : 0) + (c ? 1 : 0), 1, $"tick {tick}");
                baseline += a ? 1 : 0;
                interest += b ? 1 : 0;
                online += c ? 1 : 0;
            }
            Assert.AreEqual(5, baseline);
            Assert.AreEqual(5, interest);
            Assert.AreEqual(5, online);
        }

        [Test]
        public void IntervalsBelowOneTickRunEveryTickAndHugeOnesNever()
        {
            var updater = new LogicUpdater(1.0 / 20);
            for (uint tick = 0; tick < 10; ++tick)
            {
                Assert.IsTrue(updater.IsIntervalTick(tick, -1f, 0.0));
                Assert.IsTrue(updater.IsIntervalTick(tick, 0f, 0.5));
                Assert.IsFalse(updater.IsIntervalTick(tick + 1, float.MaxValue, 0.0));
            }
        }
    }
}
