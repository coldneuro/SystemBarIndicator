using System;
using SystemBarIndicator.Alerts;

namespace SystemBarIndicator.Configuration
{
    /// <summary>One alert rule: whether it is on and its threshold (°C for temperatures, % otherwise).</summary>
    public sealed class AlertRuleSettings
    {
        public bool Enabled { get; set; }
        public double Threshold { get; set; }

        public AlertRuleSettings Clone() => new() { Enabled = Enabled, Threshold = Threshold };

        public static AlertRuleSettings Default(AlertMetric metric) => new()
        {
            Enabled = AlertMetrics.EnabledByDefault(metric),
            Threshold = AlertMetrics.DefaultThreshold(metric)
        };
    }

    /// <summary>
    /// Alert settings, stored as a nested object of <see cref="AppSettings"/>. Like the rest of
    /// the settings, every member is an auto-property (System.Text.Json ignores fields), and
    /// <see cref="Normalized"/> repairs whatever the file held.
    /// </summary>
    public sealed class AlertSettings
    {
        public const int DefaultVolume = 60;

        public bool Enabled { get; set; } = true;
        public bool Sound { get; set; } = true;
        public string SoundName { get; set; } = ChimeNames.Bell;

        /// <summary>Sound volume, 0..100.</summary>
        public int Volume { get; set; } = DefaultVolume;

        /// <summary>Pulse the alerting value in the bar.</summary>
        public bool Pulse { get; set; } = true;

        public AlertRuleSettings CpuTemp { get; set; } = AlertRuleSettings.Default(AlertMetric.CpuTemp);
        public AlertRuleSettings GpuTemp { get; set; } = AlertRuleSettings.Default(AlertMetric.GpuTemp);
        public AlertRuleSettings VramTemp { get; set; } = AlertRuleSettings.Default(AlertMetric.VramTemp);
        public AlertRuleSettings Ram { get; set; } = AlertRuleSettings.Default(AlertMetric.Ram);
        public AlertRuleSettings CpuLoad { get; set; } = AlertRuleSettings.Default(AlertMetric.CpuLoad);
        public AlertRuleSettings GpuLoad { get; set; } = AlertRuleSettings.Default(AlertMetric.GpuLoad);
        public AlertRuleSettings VramUsage { get; set; } = AlertRuleSettings.Default(AlertMetric.VramUsage);

        /// <summary>The rule for a metric.</summary>
        public AlertRuleSettings Rule(AlertMetric metric) => metric switch
        {
            AlertMetric.CpuTemp => CpuTemp,
            AlertMetric.GpuTemp => GpuTemp,
            AlertMetric.VramTemp => VramTemp,
            AlertMetric.Ram => Ram,
            AlertMetric.CpuLoad => CpuLoad,
            AlertMetric.GpuLoad => GpuLoad,
            AlertMetric.VramUsage => VramUsage,
            _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, null)
        };

        private void SetRule(AlertMetric metric, AlertRuleSettings rule)
        {
            switch (metric)
            {
                case AlertMetric.CpuTemp: CpuTemp = rule; break;
                case AlertMetric.GpuTemp: GpuTemp = rule; break;
                case AlertMetric.VramTemp: VramTemp = rule; break;
                case AlertMetric.Ram: Ram = rule; break;
                case AlertMetric.CpuLoad: CpuLoad = rule; break;
                case AlertMetric.GpuLoad: GpuLoad = rule; break;
                case AlertMetric.VramUsage: VramUsage = rule; break;
                default: throw new ArgumentOutOfRangeException(nameof(metric), metric, null);
            }
        }

        public AlertSettings Clone()
        {
            var c = new AlertSettings
            {
                Enabled = Enabled,
                Sound = Sound,
                SoundName = SoundName,
                Volume = Volume,
                Pulse = Pulse
            };
            foreach (var metric in AlertMetrics.All)
                c.SetRule(metric, Rule(metric)?.Clone() ?? AlertRuleSettings.Default(metric));
            return c;
        }

        /// <summary>
        /// A copy with every value repaired: a missing rule (null in JSON) gets its default,
        /// a non-finite threshold its default, and the rest is clamped into range.
        /// </summary>
        public AlertSettings Normalized()
        {
            var s = Clone();
            if (!ChimeNames.IsKnown(s.SoundName))
                s.SoundName = ChimeNames.Bell;
            s.Volume = Math.Clamp(s.Volume, 0, 100);
            foreach (var metric in AlertMetrics.All)
            {
                var rule = s.Rule(metric);
                rule.Threshold = double.IsNaN(rule.Threshold) || double.IsInfinity(rule.Threshold)
                    ? AlertMetrics.DefaultThreshold(metric)
                    : Math.Clamp(rule.Threshold, AlertMetrics.MinThreshold(metric), AlertMetrics.MaxThreshold(metric));
            }
            return s;
        }
    }
}
