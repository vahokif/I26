using System.Buffers.Binary;
using System.Text;

namespace I76.Formats.Festive;

public static partial class Christmas
{
    /// <summary>The sleigh's horn (a shake of its bells), the menu's greeting when the password is typed, and a snowball's landing.</summary>
    public const string SleighBells = "xmbells.wav", Jingle = "xmjingle.wav", SnowThud = "xmsnow.wav";

    /// <summary>The Christmas sounds, made of sines and noise.</summary>
    private static class Sounds
    {
        private const int Rate = 22050;

        /// <summary>One strike of a small round bell added at <paramref name="at"/> seconds: a few partials out of tune with each other, dying in <paramref name="ring"/> s.</summary>
        private static void Strike(double[] d, double at, double pitch, double level, double ring)
        {
            (double Ratio, double Level, double Life)[] partials = [(1, 1, 1), (1.51, 0.5, 0.7), (2.13, 0.42, 0.5), (2.76, 0.28, 0.35), (4.07, 0.16, 0.2)];
            int from = (int)(at * Rate);
            for (int i = 0; from + i < d.Length && i < ring * 6 * Rate; i++)
            {
                double t = i / (double)Rate, v = 0;
                foreach (var (r, l, life) in partials) v += l * DetMath.Sin(2 * Math.PI * pitch * r * t) * DetMath.Exp(-t / (ring * life));
                d[from + i] += level * v * Math.Min(1, t * 1500);
            }
        }

        /// <summary>Sleigh bells: two shakes of a strap of little bells, each bell a hair off its neighbours in pitch and time.</summary>
        public static byte[] Bells()
        {
            var d = new double[(int)(0.9 * Rate)];
            uint seed = 76;
            double Next() => (seed = seed * 1664525 + 1013904223) / 4294967296.0;
            foreach (double beat in new[] { 0.0, 0.2, 0.4 })
                for (int b = 0; b < 11; b++) Strike(d, beat + Next() * 0.05, 2500 + Next() * 1700, 0.10 + 0.06 * Next(), 0.07 + 0.05 * Next());
            return Wav(d, 0.8);
        }

        /// <summary>The greeting: a rising run of bells of our own, over a shake of the strap.</summary>
        public static byte[] Jingle()
        {
            var d = new double[(int)(2.4 * Rate)];
            (double At, int Note)[] tune = [(0, 0), (0.14, 4), (0.28, 7), (0.42, 12), (0.70, 9), (0.84, 12), (0.98, 16), (0.98, 12), (0.98, 7)];
            foreach (var (at, note) in tune) Strike(d, at, 784 * DetMath.Pow(2.0, note / 12.0), 0.30, 0.35);
            uint seed = 24;
            double Next() => (seed = seed * 1664525 + 1013904223) / 4294967296.0;
            for (int k = 0; k < 8; k++)
                for (int b = 0; b < 5; b++) Strike(d, k * 0.14 + Next() * 0.03, 3000 + Next() * 1500, 0.035, 0.06);
            return Wav(d, 0.75);
        }

        /// <summary>A snowball landing: a soft low knock and a crunch of filtered noise.</summary>
        public static byte[] Thud()
        {
            var d = new double[(int)(0.35 * Rate)];
            uint seed = 7;
            double low = 0;
            for (int i = 0; i < d.Length; i++)
            {
                double t = i / (double)Rate, n = (seed = seed * 1664525 + 1013904223) / 2147483648.0 - 1;
                low += (n - low) * 0.28;
                d[i] = 0.7 * DetMath.Sin(2 * Math.PI * (95 - 90 * t) * t) * DetMath.Exp(-t / 0.05) + 0.9 * low * DetMath.Exp(-t / 0.06) * Math.Min(1, t * 400);
            }
            return Wav(d, 0.8);
        }

        /// <summary>Samples as a 16-bit mono .wav, their peak at <paramref name="peak"/>, faded out over the last hundredths.</summary>
        private static byte[] Wav(double[] d, double peak)
        {
            double top = 1e-9;
            foreach (double v in d) top = Math.Max(top, Math.Abs(v));
            var o = new byte[44 + d.Length * 2];
            void Tag(int at, string s) => Encoding.ASCII.GetBytes(s, o.AsSpan(at));
            void I(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(at), v);
            void S(int at, short v) => BinaryPrimitives.WriteInt16LittleEndian(o.AsSpan(at), v);
            Tag(0, "RIFF"); I(4, o.Length - 8); Tag(8, "WAVEfmt "); I(16, 16); S(20, 1); S(22, 1); I(24, Rate); I(28, Rate * 2); S(32, 2); S(34, 16); Tag(36, "data"); I(40, d.Length * 2);
            for (int i = 0; i < d.Length; i++) S(44 + 2 * i, (short)(d[i] / top * peak * Math.Min(1, (d.Length - i) / 400.0) * 32767));
            return o;
        }
    }
}
