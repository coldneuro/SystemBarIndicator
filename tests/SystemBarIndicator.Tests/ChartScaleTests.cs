using System;
using SystemBarIndicator.Util;
using Xunit;

namespace SystemBarIndicator.Tests
{
    public class ChartScaleTests
    {
        [Fact]
        public void TemperatureRange_FramesTheReadingsInWholeTens()
        {
            // The case from the screenshot: 63 °C used to sit flat at the top of 0..100.
            Assert.Equal((50f, 80f), ChartScale.TemperatureRange(new[] { 61f, 63f, 64f }));
            Assert.Equal((60f, 90f), ChartScale.TemperatureRange(new[] { 70f, 78f }));
        }

        [Fact]
        public void TemperatureRange_LeavesRoomAboveAndBelow()
        {
            var (low, high) = ChartScale.TemperatureRange(new[] { 40f, 85f });
            Assert.True(low <= 35f);
            Assert.True(high >= 90f);
        }

        [Fact]
        public void TemperatureRange_IsNeverNarrowerThanTheMinimumSpan()
        {
            var (low, high) = ChartScale.TemperatureRange(new[] { 50f, 50f, 50f });
            Assert.True(high - low >= ChartScale.MinTemperatureSpan);
            Assert.True(low < 50f && high > 50f);
        }

        [Fact]
        public void TemperatureRange_IgnoresMissingReadings()
        {
            // Zero means "no reading this tick", not a cold sensor.
            Assert.Equal(ChartScale.TemperatureRange(new[] { 63f }),
                ChartScale.TemperatureRange(new[] { 0f, 63f, 0f, float.NaN, -1f }));
        }

        [Fact]
        public void TemperatureRange_FallsBackToTheDefault_WithoutReadings()
        {
            Assert.Equal(ChartScale.DefaultTemperatureRange, ChartScale.TemperatureRange(Array.Empty<float>()));
            Assert.Equal(ChartScale.DefaultTemperatureRange, ChartScale.TemperatureRange(new[] { 0f, 0f }));
        }

        [Fact]
        public void TemperatureRange_NeverGoesBelowZero()
        {
            var (low, high) = ChartScale.TemperatureRange(new[] { 3f, 8f });
            Assert.Equal(0f, low);
            Assert.True(high >= ChartScale.MinTemperatureSpan);
        }

        [Theory]
        [InlineData(0.3f, 1f, 1f)]       // below the floor
        [InlineData(1f, 1f, 1f)]
        [InlineData(1.1f, 1f, 2f)]
        [InlineData(2f, 1f, 2f)]
        [InlineData(3f, 1f, 5f)]
        [InlineData(7f, 1f, 10f)]
        [InlineData(173.4f, 1f, 200f)]
        [InlineData(200f, 1f, 200f)]
        [InlineData(201f, 1f, 500f)]
        [InlineData(999f, 1f, 1000f)]
        [InlineData(0.04f, 0.01f, 0.05f)]
        public void NiceCeiling_FollowsTheOneTwoFiveSequence(float value, float floor, float expected)
        {
            Assert.Equal(expected, ChartScale.NiceCeiling(value, floor), 3);
        }

        [Fact]
        public void NiceCeiling_TreatsNaNAsTheFloor()
        {
            Assert.Equal(50f, ChartScale.NiceCeiling(float.NaN, 50f));
            Assert.Equal(100f, ChartScale.NiceCeiling(float.NaN, 64f)); // the floor is rounded up too
        }

        [Fact]
        public void NiceCeiling_RejectsANonPositiveFloor()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ChartScale.NiceCeiling(5f, 0f));
        }

        [Theory]
        [InlineData(0f, 100f)]
        [InlineData(float.NaN, 100f)]
        [InlineData(150f, 200f)]
        [InlineData(400f, 500f)]
        [InlineData(600f, 1024f)]           // 1 MB/s
        [InlineData(1500f, 2048f)]          // 2 MB/s
        [InlineData(7475f, 10240f)]         // 7.3 MB/s → 10 MB/s, not 10 000 KB/s
        [InlineData(30000f, 51200f)]        // 50 MB/s
        public void RateCeiling_RoundsInTheUnitOfTheLabel(float peakKBps, float expected)
        {
            Assert.Equal(expected, ChartScale.RateCeiling(peakKBps), 2);
        }

        [Fact]
        public void SeriesStats_ComputesMinMeanAndMax()
        {
            var stats = SeriesStats.Of(new[] { 30f, 50f, 70f, 50f });
            Assert.NotNull(stats);
            Assert.Equal(30f, stats.Value.Min);
            Assert.Equal(50f, stats.Value.Average);
            Assert.Equal(70f, stats.Value.Max);
        }

        [Fact]
        public void SeriesStats_IsNull_ForAnEmptySeries()
        {
            Assert.Null(SeriesStats.Of(Array.Empty<float>()));
        }
    }
}
