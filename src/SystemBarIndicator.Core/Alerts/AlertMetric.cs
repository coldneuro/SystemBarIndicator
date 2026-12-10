using System;

namespace SystemBarIndicator.Alerts
{
    /// <summary>A reading an alert can watch.</summary>
    public enum AlertMetric
    {
        CpuTemp,
        GpuTemp,
        VramTemp,
        Ram,
        CpuLoad,
        GpuLoad,
        VramUsage
    }

    /// <summary>
    /// Fixed facts about each metric: its name, unit, the threshold range a user may pick,
    /// the default rule, and how long a reading must stay above the threshold.
    /// </summary>
    public static class AlertMetrics
    {
        /// <summary>Every metric, in the order the settings window lists them.</summary>
        public static readonly AlertMetric[] All =
        {
            AlertMetric.CpuTemp, AlertMetric.GpuTemp, AlertMetric.VramTemp,
            AlertMetric.Ram, AlertMetric.CpuLoad, AlertMetric.GpuLoad, AlertMetric.VramUsage
        };

        /// <summary>A short reading must not raise an alert: it has to hold this long.</summary>
        public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(10);

        /// <summary>
        /// A busy CPU is normal for a while (a build, an installer); a minute at the ceiling
        /// is what a stuck process looks like.
        /// </summary>
        public static readonly TimeSpan CpuLoadHold = TimeSpan.FromSeconds(60);

        public static bool IsTemperature(AlertMetric metric) =>
            metric is AlertMetric.CpuTemp or AlertMetric.GpuTemp or AlertMetric.VramTemp;

        public static TimeSpan Hold(AlertMetric metric) =>
            metric == AlertMetric.CpuLoad ? CpuLoadHold : DefaultHold;

        public static string DisplayName(AlertMetric metric) => metric switch
        {
            AlertMetric.CpuTemp => "CPU temperature",
            AlertMetric.GpuTemp => "GPU temperature",
            AlertMetric.VramTemp => "VRAM temperature",
            AlertMetric.Ram => "RAM usage",
            AlertMetric.CpuLoad => "CPU load",
            AlertMetric.GpuLoad => "GPU load",
            AlertMetric.VramUsage => "VRAM usage",
            _ => metric.ToString()
        };

        /// <summary>Lowest threshold a user may set: °C for temperatures, % otherwise.</summary>
        public static float MinThreshold(AlertMetric metric) => 50f;

        /// <summary>Highest threshold a user may set: °C for temperatures, % otherwise.</summary>
        public static float MaxThreshold(AlertMetric metric) => IsTemperature(metric) ? 120f : 100f;

        /// <summary>
        /// The default threshold. Temperatures sit where the part starts protecting itself
        /// (GDDR6X memory throttles around 110 °C, hence 100); RAM past 95 % means paging.
        /// </summary>
        public static float DefaultThreshold(AlertMetric metric) => metric switch
        {
            AlertMetric.CpuTemp => 90f,
            AlertMetric.GpuTemp => 85f,
            AlertMetric.VramTemp => 100f,
            _ => 95f
        };

        /// <summary>
        /// GPU load and a full VRAM are what a game looks like, so those two are off until
        /// the user asks for them.
        /// </summary>
        public static bool EnabledByDefault(AlertMetric metric) =>
            metric is not (AlertMetric.GpuLoad or AlertMetric.VramUsage);
    }
}
