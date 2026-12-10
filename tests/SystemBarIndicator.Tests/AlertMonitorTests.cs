using System;
using System.Linq;
using SystemBarIndicator.Alerts;
using Xunit;

namespace SystemBarIndicator.Tests
{
    public class AlertMonitorTests
    {
        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        private static AlertInput Temp(float? value, float threshold = 90f, bool enabled = true) =>
            new(AlertMetric.CpuTemp, enabled, threshold, value);

        /// <summary>Feeds the same input every second from <paramref name="from"/> to <paramref name="to"/>, returning the last tick.</summary>
        private static AlertTick Run(AlertMonitor m, AlertInput input, int from, int to)
        {
            AlertTick tick = AlertTick.None;
            for (int t = from; t <= to; t++)
                tick = m.Update(new[] { input }, S(t));
            return tick;
        }

        [Fact]
        public void ShortSpike_DoesNotRaise()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 8);
            var tick = m.Update(new[] { Temp(70) }, S(9));
            tick = Run(m, Temp(95), 10, 15);

            Assert.Empty(tick.Active);
            Assert.False(tick.Chime);
        }

        [Fact]
        public void HeldForTheHoldTime_RaisesOnceWithChime()
        {
            var m = new AlertMonitor();
            var before = Run(m, Temp(95), 0, 9);
            var at = m.Update(new[] { Temp(96) }, S(10));
            var after = m.Update(new[] { Temp(96) }, S(11));

            Assert.Empty(before.Active);
            var raised = Assert.Single(at.Raised);
            Assert.Equal(AlertMetric.CpuTemp, raised.Metric);
            Assert.Equal(S(0), raised.Since);
            Assert.True(at.Chime);
            Assert.Single(after.Active);
            Assert.Empty(after.Raised);
            Assert.False(after.Chime);
        }

        [Fact]
        public void ValueAtThresholdCounts()
        {
            var m = new AlertMonitor();
            var tick = Run(m, Temp(90), 0, 10);
            Assert.Single(tick.Active);
        }

        [Fact]
        public void CpuLoad_NeedsAMinute()
        {
            var m = new AlertMonitor();
            var input = new AlertInput(AlertMetric.CpuLoad, true, 95f, 100f);
            Assert.Empty(Run(m, input, 0, 59).Active);
            Assert.Single(m.Update(new[] { input }, S(60)).Active);
        }

        [Fact]
        public void Hysteresis_KeepsAlertUntilFiveBelowThreshold()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 10);

            var wobble = m.Update(new[] { Temp(86) }, S(11));
            Assert.Single(wobble.Active);
            Assert.Empty(wobble.Cleared);

            var released = m.Update(new[] { Temp(84.9f) }, S(12));
            Assert.Empty(released.Active);
            Assert.Equal(AlertMetric.CpuTemp, Assert.Single(released.Cleared));
        }

        [Fact]
        public void MissingReading_HoldsState()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 5);
            m.Update(new[] { Temp(null) }, S(6));   // sensor dropped out
            var tick = Run(m, Temp(95), 7, 10);    // the hold still counts from 0

            Assert.Single(tick.Raised);
        }

        [Fact]
        public void MissingReading_KeepsAnActiveAlert()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 10);
            var tick = m.Update(new[] { Temp(null) }, S(11));
            Assert.Single(tick.Active);
            Assert.Equal(95f, tick.Active[0].Value);
        }

        [Fact]
        public void DisablingARule_ClearsIt()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 10);
            var tick = m.Update(new[] { Temp(95, enabled: false) }, S(11));

            Assert.Empty(tick.Active);
            Assert.Single(tick.Cleared);

            // Re-enabling starts the hold from scratch.
            Assert.Empty(Run(m, Temp(95), 12, 21).Active);
            Assert.Single(m.Update(new[] { Temp(95) }, S(22)).Active);
        }

        [Fact]
        public void MetricNoLongerPassed_IsCleared()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 10);
            var tick = m.Update(Array.Empty<AlertInput>(), S(11));
            Assert.Empty(tick.Active);
            Assert.Single(tick.Cleared);
        }

        [Fact]
        public void Chime_RepeatsEveryFiveMinutesWhileActive()
        {
            var m = new AlertMonitor();
            var chimes = Enumerable.Range(0, 700)
                .Select(t => m.Update(new[] { Temp(95) }, S(t)))
                .Select((tick, t) => (tick, t))
                .Where(x => x.tick.Chime)
                .Select(x => x.t)
                .ToArray();

            Assert.Equal(new[] { 10, 310, 610 }, chimes);
        }

        [Fact]
        public void Chime_SecondAlertSoonAfterTheFirstWaitsForTheGap()
        {
            var m = new AlertMonitor();
            var ram = new AlertInput(AlertMetric.Ram, true, 95f, 50f);
            for (int t = 0; t <= 10; t++)
                m.Update(new[] { Temp(95), ram }, S(t));            // CPU temp raised at 10

            ram = ram with { Value = 99f };
            AlertTick tick = AlertTick.None;
            for (int t = 11; t <= 21; t++)
                tick = m.Update(new[] { Temp(95), ram }, S(t));     // RAM raised at 21, 11 s later
            Assert.Single(tick.Raised);
            Assert.False(tick.Chime);
            Assert.Equal(2, tick.Active.Count);

            // A new alert after the gap does sound.
            var m2 = new AlertMonitor();
            ram = ram with { Value = 50f };
            for (int t = 0; t <= 10; t++)
                m2.Update(new[] { Temp(95), ram }, S(t));
            ram = ram with { Value = 99f };
            for (int t = 30; t <= 40; t++)
                tick = m2.Update(new[] { Temp(95), ram }, S(t));
            Assert.Single(tick.Raised);
            Assert.True(tick.Chime);
        }

        [Fact]
        public void Mute_SilencesButKeepsTracking()
        {
            var m = new AlertMonitor();
            m.MuteUntil(S(100));
            var tick = Run(m, Temp(95), 0, 10);

            Assert.True(tick.Muted);
            Assert.False(tick.Chime);
            Assert.Single(tick.Active);
            Assert.True(m.IsMuted(S(99)));
            Assert.False(m.IsMuted(S(100)));
        }

        [Fact]
        public void Mute_EndingWhileStillHot_SoundsAgain()
        {
            var m = new AlertMonitor();
            m.MuteUntil(S(100));
            Run(m, Temp(95), 0, 99);
            var tick = m.Update(new[] { Temp(95) }, S(100));

            Assert.False(tick.Muted);
            Assert.True(tick.Chime);
        }

        [Fact]
        public void Unmute_EndsTheMute()
        {
            var m = new AlertMonitor();
            m.MuteUntil(S(3600));
            m.Unmute();
            Assert.False(m.IsMuted(S(1)));
            Assert.Null(m.MutedUntil(S(1)));
        }

        [Fact]
        public void Reset_ForgetsAlertsButKeepsTheMute()
        {
            var m = new AlertMonitor();
            m.MuteUntil(S(3600));
            Run(m, Temp(95), 0, 10);
            m.Reset();

            Assert.True(m.IsMuted(S(11)));
            Assert.Empty(m.Update(new[] { Temp(95) }, S(11)).Active);
        }

        [Fact]
        public void Active_IsListedInSettingsOrder()
        {
            var m = new AlertMonitor();
            var inputs = new[]
            {
                new AlertInput(AlertMetric.Ram, true, 95f, 99f),
                Temp(95),
            };
            AlertTick tick = AlertTick.None;
            for (int t = 0; t <= 10; t++)
                tick = m.Update(inputs, S(t));

            Assert.Equal(new[] { AlertMetric.CpuTemp, AlertMetric.Ram }, tick.Active.Select(a => a.Metric));
        }

        [Fact]
        public void NaNReading_IsTreatedAsMissing()
        {
            var m = new AlertMonitor();
            Run(m, Temp(95), 0, 10);
            var tick = m.Update(new[] { Temp(float.NaN) }, S(11));
            Assert.Single(tick.Active);
        }
    }
}
