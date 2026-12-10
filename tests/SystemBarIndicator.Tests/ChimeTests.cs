using System;
using System.Text;
using SystemBarIndicator.Alerts;
using Xunit;

namespace SystemBarIndicator.Tests
{
    public class ChimeTests
    {
        private static short[] Samples(byte[] wav)
        {
            int length = BitConverter.ToInt32(wav, 40);
            var samples = new short[length / 2];
            Buffer.BlockCopy(wav, 44, samples, 0, length);
            return samples;
        }

        private static int Peak(byte[] wav)
        {
            int max = 0;
            foreach (short s in Samples(wav))
                max = Math.Max(max, Math.Abs((int)s));
            return max;
        }

        [Theory]
        [InlineData(ChimeNames.Bell, 1.7)]
        [InlineData(ChimeNames.Marimba, 1.3)]
        public void Render_IsAValidPcmWav(string name, double seconds)
        {
            var wav = Chime.Render(name, 0.6);

            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
            Assert.Equal(1, BitConverter.ToInt16(wav, 20));                  // PCM
            Assert.Equal(1, BitConverter.ToInt16(wav, 22));                  // mono
            Assert.Equal(Chime.SampleRate, BitConverter.ToInt32(wav, 24));
            Assert.Equal(16, BitConverter.ToInt16(wav, 34));                 // bits
            Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
            Assert.Equal(wav.Length - 44, BitConverter.ToInt32(wav, 40));
            Assert.Equal((int)(seconds * Chime.SampleRate), Samples(wav).Length);
        }

        [Fact]
        public void Volume_ScalesThePeak()
        {
            int full = Peak(Chime.Render(ChimeNames.Bell, 1.0));
            int half = Peak(Chime.Render(ChimeNames.Bell, 0.5));

            Assert.InRange(full, (int)(0.84 * short.MaxValue), (int)(0.86 * short.MaxValue));
            Assert.InRange(half, full / 2 - 2, full / 2 + 2);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-1.0)]
        [InlineData(double.NaN)]
        public void ZeroOrInvalidVolume_IsSilent(double volume)
        {
            Assert.Equal(0, Peak(Chime.Render(ChimeNames.Bell, volume)));
        }

        [Fact]
        public void VolumeAboveOne_IsClamped()
        {
            Assert.Equal(Peak(Chime.Render(ChimeNames.Marimba, 1.0)), Peak(Chime.Render(ChimeNames.Marimba, 5.0)));
        }

        [Fact]
        public void Tail_FadesToSilence()
        {
            var samples = Samples(Chime.Render(ChimeNames.Bell, 1.0));
            Assert.Equal(0, samples[^1]);
        }

        [Fact]
        public void UnknownName_FallsBackToTheBell()
        {
            Assert.Equal(Chime.Render(ChimeNames.Bell, 0.6), Chime.Render("Gong", 0.6));
        }

        [Fact]
        public void TheTwoSoundsDiffer()
        {
            Assert.NotEqual(Chime.Render(ChimeNames.Bell, 0.6).Length, Chime.Render(ChimeNames.Marimba, 0.6).Length);
        }
    }
}
