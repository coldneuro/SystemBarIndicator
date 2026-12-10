using System;
using System.IO;
using SystemBarIndicator.Alerts;
using SystemBarIndicator.Configuration;
using Xunit;

namespace SystemBarIndicator.Tests
{
    public class AlertSettingsTests
    {
        [Fact]
        public void Defaults_MatchTheMetricTable()
        {
            var s = new AlertSettings();

            Assert.True(s.Enabled);
            Assert.True(s.Sound);
            Assert.True(s.Pulse);
            Assert.Equal(ChimeNames.Bell, s.SoundName);
            Assert.Equal(AlertSettings.DefaultVolume, s.Volume);
            foreach (var metric in AlertMetrics.All)
            {
                Assert.Equal(AlertMetrics.EnabledByDefault(metric), s.Rule(metric).Enabled);
                Assert.Equal(AlertMetrics.DefaultThreshold(metric), s.Rule(metric).Threshold);
            }
            Assert.False(s.GpuLoad.Enabled);
            Assert.False(s.VramUsage.Enabled);
            Assert.True(s.CpuTemp.Enabled);
        }

        [Fact]
        public void Clone_IsDeep()
        {
            var s = new AlertSettings { SoundName = ChimeNames.Marimba, Volume = 30, Sound = false, Pulse = false, Enabled = false };
            s.Ram.Threshold = 80;
            var c = s.Clone();
            c.Ram.Threshold = 70;

            Assert.Equal(80, s.Ram.Threshold);
            Assert.Equal(ChimeNames.Marimba, c.SoundName);
            Assert.Equal(30, c.Volume);
            Assert.False(c.Sound);
            Assert.False(c.Pulse);
            Assert.False(c.Enabled);
        }

        [Fact]
        public void Normalized_RepairsNullRulesAndUnknownSound()
        {
            var s = new AlertSettings { SoundName = null!, CpuTemp = null!, Volume = 250 };
            var n = s.Normalized();

            Assert.Equal(ChimeNames.Bell, n.SoundName);
            Assert.Equal(100, n.Volume);
            Assert.Equal(90, n.CpuTemp.Threshold);
            Assert.True(n.CpuTemp.Enabled);
        }

        [Theory]
        [InlineData(AlertMetric.CpuTemp, 20.0, 50.0)]
        [InlineData(AlertMetric.CpuTemp, 300.0, 120.0)]
        [InlineData(AlertMetric.Ram, 120.0, 100.0)]
        [InlineData(AlertMetric.Ram, double.NaN, 95.0)]
        [InlineData(AlertMetric.GpuTemp, double.PositiveInfinity, 85.0)]
        public void Normalized_ClampsThresholds(AlertMetric metric, double value, double expected)
        {
            var s = new AlertSettings();
            s.Rule(metric).Threshold = value;
            Assert.Equal(expected, s.Normalized().Rule(metric).Threshold);
        }

        [Fact]
        public void AppSettings_NullAlertsAreRepaired()
        {
            var s = new AppSettings { Alerts = null! };
            Assert.NotNull(s.Clone().Alerts);
            Assert.True(s.Normalized().Alerts.Enabled);
        }

        [Fact]
        public void AppSettings_CloneCopiesAlerts()
        {
            var s = new AppSettings();
            s.Alerts.Volume = 25;
            var c = s.Clone();
            c.Alerts.Volume = 90;
            Assert.Equal(25, s.Alerts.Volume);
        }

        [Fact]
        public void SaveThenLoad_RoundTripsAlerts()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sbi-tests-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, SettingsStore.FileName);
                var source = new AppSettings();
                source.Alerts.SoundName = ChimeNames.Marimba;
                source.Alerts.Volume = 35;
                source.Alerts.Pulse = false;
                source.Alerts.GpuLoad.Enabled = true;
                source.Alerts.GpuLoad.Threshold = 98;
                source.Alerts.CpuTemp.Threshold = 87.5;

                SettingsStore.Save(path, source);
                var loaded = SettingsStore.Load(path, out var error);

                Assert.Null(error);
                Assert.Equal(ChimeNames.Marimba, loaded.Alerts.SoundName);
                Assert.Equal(35, loaded.Alerts.Volume);
                Assert.False(loaded.Alerts.Pulse);
                Assert.True(loaded.Alerts.GpuLoad.Enabled);
                Assert.Equal(98, loaded.Alerts.GpuLoad.Threshold);
                Assert.Equal(87.5, loaded.Alerts.CpuTemp.Threshold);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void Load_FileWithoutAlerts_GetsDefaults()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sbi-tests-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, SettingsStore.FileName);
                File.WriteAllText(path, "{\"Opacity\":0.8}");
                var loaded = SettingsStore.Load(path, out var error);

                Assert.Null(error);
                Assert.True(loaded.Alerts.Enabled);
                Assert.Equal(90, loaded.Alerts.CpuTemp.Threshold);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
