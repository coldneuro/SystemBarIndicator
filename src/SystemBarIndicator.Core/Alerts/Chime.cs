using System;
using System.IO;
using System.Text;

namespace SystemBarIndicator.Alerts
{
    /// <summary>Names of the alert sounds, as stored in the settings.</summary>
    public static class ChimeNames
    {
        /// <summary>Two bell notes, E5 then A5.</summary>
        public const string Bell = "Bell";

        /// <summary>Three soft marimba notes, C5 E5 G5.</summary>
        public const string Marimba = "Marimba";

        public static readonly string[] All = { Bell, Marimba };

        public static bool IsKnown(string? name) => name == Bell || name == Marimba;
    }

    /// <summary>
    /// Synthesises the alert sound as a 16-bit mono WAV, so the app ships no audio files.
    /// Each note is a few sine partials under a soft attack and an exponential decay: the
    /// bell has a quiet inharmonic partial (×2.76) that gives it its metallic ring, the
    /// marimba a fast-fading ×4 and ×10 for the strike of the mallet.
    /// </summary>
    public static class Chime
    {
        public const int SampleRate = 44100;

        /// <summary>Peak amplitude at full volume, below full scale so it never clips.</summary>
        public const double FullScalePeak = 0.85;

        private readonly record struct Partial(double Ratio, double Gain, double DecayFactor);

        private readonly record struct Note(double Frequency, double Start, double Duration, double Decay, double Gain);

        private static readonly Partial[] BellPartials = { new(1.0, 1.0, 1.0), new(2.0, 0.25, 0.6), new(2.76, 0.08, 0.35) };

        private static readonly Partial[] MarimbaPartials = { new(1.0, 1.0, 1.0), new(4.0, 0.18, 0.15), new(10.0, 0.04, 0.05) };

        /// <summary>
        /// The sound as a complete WAV file. <paramref name="volume"/> is 0..1 (clamped) and
        /// scales the peak linearly; an unknown name falls back to the bell.
        /// </summary>
        public static byte[] Render(string name, double volume)
        {
            volume = double.IsNaN(volume) ? 0 : Math.Clamp(volume, 0, 1);
            float[] samples = name == ChimeNames.Marimba
                ? Synthesise(MarimbaPartials, 1.3,
                    new Note(523.25, 0.00, 0.9, 0.22, 1.00),
                    new Note(659.25, 0.12, 0.9, 0.22, 0.95),
                    new Note(783.99, 0.24, 1.0, 0.28, 0.90))
                : Synthesise(BellPartials, 1.7,
                    new Note(659.25, 0.00, 1.4, 0.38, 1.00),
                    new Note(880.00, 0.22, 1.4, 0.42, 0.90));
            return ToWav(samples, FullScalePeak * volume);
        }

        private static float[] Synthesise(Partial[] partials, double total, params Note[] notes)
        {
            var buffer = new float[(int)(total * SampleRate)];
            foreach (var note in notes)
            {
                int start = (int)(note.Start * SampleRate);
                int length = Math.Min((int)(note.Duration * SampleRate), buffer.Length - start);
                for (int i = 0; i < length; i++)
                {
                    double t = (double)i / SampleRate;
                    double attack = Math.Min(1.0, t / 0.008); // 8 ms: soft, but no thud
                    double v = 0;
                    foreach (var p in partials)
                        v += p.Gain * Math.Sin(2 * Math.PI * note.Frequency * p.Ratio * t) * Math.Exp(-t / (note.Decay * p.DecayFactor));
                    buffer[start + i] += (float)(note.Gain * attack * v);
                }
            }

            // The decays are long; fade the tail over 30 ms so the cut-off does not click.
            int fade = (int)(0.03 * SampleRate);
            for (int k = 0; k < fade; k++)
                buffer[buffer.Length - 1 - k] *= (float)k / fade;

            return buffer;
        }

        private static byte[] ToWav(float[] samples, double peak)
        {
            float max = 0f;
            foreach (float s in samples)
                max = Math.Max(max, Math.Abs(s));
            double scale = max > 0f ? peak / max : 0;

            const int bytesPerSample = 2;
            int dataLength = samples.Length * bytesPerSample;
            using var stream = new MemoryStream(44 + dataLength);
            using (var w = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + dataLength);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);                               // PCM header size
                w.Write((short)1);                         // PCM
                w.Write((short)1);                         // mono
                w.Write(SampleRate);
                w.Write(SampleRate * bytesPerSample);      // byte rate
                w.Write((short)bytesPerSample);            // block align
                w.Write((short)16);                        // bits per sample
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(dataLength);
                foreach (float s in samples)
                    w.Write((short)Math.Round(Math.Clamp(s * scale, -1.0, 1.0) * short.MaxValue));
            }
            return stream.ToArray();
        }
    }
}
