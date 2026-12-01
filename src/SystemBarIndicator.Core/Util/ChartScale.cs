using System;
using System.Collections.Generic;

namespace SystemBarIndicator.Util
{
    /// <summary>
    /// Vertical ranges for the history charts. A fixed 0–100 range flattened every
    /// temperature into a line in the upper half (63, 70 and 78 °C all looked alike), and a
    /// fixed 500 MB/s ceiling hid ordinary disk activity in the bottom pixels.
    /// </summary>
    public static class ChartScale
    {
        /// <summary>The narrowest temperature range, so sensor noise is not blown up into waves.</summary>
        public const float MinTemperatureSpan = 30f;

        /// <summary>The range used before any temperature has been read.</summary>
        public static readonly (float Low, float High) DefaultTemperatureRange = (30f, 90f);

        /// <summary>
        /// A temperature range in whole tens around the readings, with at least 5 °C of room
        /// on either side and at least <see cref="MinTemperatureSpan"/> wide. Zeros (and
        /// negatives, NaN) mean "no reading" and are ignored.
        /// </summary>
        public static (float Low, float High) TemperatureRange(IEnumerable<float> celsius)
        {
            ArgumentNullException.ThrowIfNull(celsius);

            float min = float.MaxValue, max = float.MinValue;
            foreach (float t in celsius)
            {
                if (!(t > 0f))
                    continue;
                if (t < min) min = t;
                if (t > max) max = t;
            }
            if (min > max)
                return DefaultTemperatureRange;

            float low = MathF.Floor((min - 5f) / 10f) * 10f;
            float high = MathF.Ceiling((max + 5f) / 10f) * 10f;
            while (high - low < MinTemperatureSpan)
            {
                high += 10f;
                if (high - low < MinTemperatureSpan)
                    low -= 10f;
            }
            if (low < 0f)
            {
                high -= low;
                low = 0f;
            }
            return (low, high);
        }

        /// <summary>
        /// The smallest value of the 1–2–5 sequence (…, 0.5, 1, 2, 5, 10, 20, …) that is at
        /// least <paramref name="value"/> and at least <paramref name="floor"/>, so an axis
        /// reads "200 MB/s" rather than "173.4 MB/s".
        /// </summary>
        public static float NiceCeiling(float value, float floor)
        {
            if (!(floor > 0f))
                throw new ArgumentOutOfRangeException(nameof(floor), floor, "floor must be positive.");

            float v = float.IsNaN(value) || value < floor ? floor : value;
            if (float.IsPositiveInfinity(v))
                return float.MaxValue;

            float magnitude = MathF.Pow(10f, MathF.Floor(MathF.Log10(v)));
            foreach (float step in new[] { 1f, 2f, 5f, 10f })
            {
                float candidate = step * magnitude;
                // A relative tolerance: 10^floor(log10(200)) can come out as 99.99999.
                if (candidate >= v * (1f - 1e-5f))
                    return candidate;
            }
            return 10f * magnitude;
        }

        /// <summary>
        /// The full scale of a transfer-rate chart, in KB/s, for a peak in KB/s. Rounded in the
        /// unit the axis is labelled in: <see cref="NiceCeiling"/> over kilobytes gives
        /// 10 000 KB/s, which reads as "9.8 MB/s". Never below 100 KB/s.
        /// </summary>
        public static float RateCeiling(float peakKBps)
        {
            float v = float.IsNaN(peakKBps) ? 0f : peakKBps;
            return v > 512f
                ? NiceCeiling(v / 1024f, 0.5f) * 1024f
                : NiceCeiling(v, 100f);
        }
    }

    /// <summary>Minimum, mean and maximum of a series, for the chart headers.</summary>
    public readonly record struct SeriesStats(float Min, float Average, float Max)
    {
        /// <summary>The statistics of <paramref name="values"/>, or null for an empty series.</summary>
        public static SeriesStats? Of(IReadOnlyList<float> values)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (values.Count == 0)
                return null;

            float min = float.MaxValue, max = float.MinValue;
            double sum = 0;
            foreach (float v in values)
            {
                if (v < min) min = v;
                if (v > max) max = v;
                sum += v;
            }
            return new SeriesStats(min, (float)(sum / values.Count), max);
        }
    }
}
