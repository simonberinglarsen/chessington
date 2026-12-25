namespace Chessington.Client.Audio;

internal enum Wave
{
    Sine,
    Triangle,
    Saw,
    Pulse,
}

internal enum NoiseFilter
{
    LowPass,
    BandPass,
    HighPass,
}

/// <summary>
/// Tiny offline synth used to render every game sound effect once at startup into mono float
/// buffers. Primitives: waveform tones (with pitch slides, pulse-width modulation and vibrato),
/// filtered noise, FM pings, and a simple feedback echo. No asset files.
/// </summary>
internal static class Synth
{
    public const int SampleRate = 48000;

    private const double Tau = Math.PI * 2.0;

    public static float[] Buffer(double seconds) => new float[Math.Max(1, (int)Math.Ceiling(seconds * SampleRate))];

    public static void Normalize(float[] buf, float peak = 1f)
    {
        float max = 0f;
        foreach (float s in buf)
        {
            float a = MathF.Abs(s);
            if (a > max)
                max = a;
        }

        if (max <= 1e-6f)
            return;

        float g = peak / max;
        for (int i = 0; i < buf.Length; i++)
            buf[i] *= g;
    }

    public static void Mix(float[] dst, float[] src, double offsetSeconds, float gain)
    {
        int off = (int)Math.Round(offsetSeconds * SampleRate);
        for (int i = 0; i < src.Length; i++)
        {
            int j = off + i;
            if (j >= dst.Length)
                break;
            if (j >= 0)
                dst[j] += src[i] * gain;
        }
    }

    /// <summary>
    /// Adds an oscillator layer. Frequency glides exponentially from f0 toward f1 with time
    /// constant pitchTau (or linearly over dur when pitchTau &lt;= 0). Envelope is linear attack
    /// followed by exponential decay with a short guaranteed fade-out at the end.
    /// </summary>
    public static void Tone(
        float[] dst,
        double start,
        double dur,
        Wave wave,
        double f0,
        double f1,
        float gain = 1f,
        double pitchTau = 0.05,
        float attack = 0.004f,
        float decay = 0.08f,
        double duty = 0.5,
        double dutyEnd = -1,
        double dutyLfoHz = 0,
        double dutyLfoDepth = 0,
        double vibHz = 0,
        double vibDepth = 0,
        double vibDelay = 0.03)
    {
        int off = (int)Math.Round(start * SampleRate);
        int n = (int)Math.Round(dur * SampleRate);
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            int j = off + i;
            if (j >= dst.Length)
                break;
            double t = i / (double)SampleRate;
            if (t >= dur)
                break;

            double f;
            if (pitchTau > 0)
                f = f1 + (f0 - f1) * Math.Exp(-t / pitchTau);
            else
                f = f0 + (f1 - f0) * (t / Math.Max(dur, 1e-6));

            if (vibHz > 0)
            {
                double vt = Math.Max(0, t - vibDelay);
                f *= 1.0 + vibDepth * Math.Sin(Tau * vibHz * vt) * Math.Min(1.0, vt / 0.05);
            }

            phase += f / SampleRate;
            phase -= Math.Floor(phase);
            float p = (float)phase;

            float s;
            switch (wave)
            {
                case Wave.Triangle:
                    s = 1f - 4f * MathF.Abs(p - 0.5f);
                    break;
                case Wave.Saw:
                    s = (2f * p - 1f) * 0.8f;
                    break;
                case Wave.Pulse:
                {
                    double d = dutyEnd >= 0 ? duty + (dutyEnd - duty) * (t / Math.Max(dur, 1e-6)) : duty;
                    if (dutyLfoHz > 0)
                        d += dutyLfoDepth * Math.Sin(Tau * dutyLfoHz * t);
                    d = Math.Clamp(d, 0.02, 0.98);
                    // Remove the DC term so narrow pulses stay centred around zero.
                    s = (float)((p < d ? 1.0 : 0.0) - d) * 1.4f;
                    break;
                }
                default:
                    s = MathF.Sin((float)(Tau * phase));
                    break;
            }

            if (j >= 0)
                dst[j] += s * gain * Envelope((float)t, (float)dur, attack, decay);
        }
    }

    /// <summary>Adds a filtered noise burst. Cutoff glides exponentially from cutoff0 to cutoff1.</summary>
    public static void Noise(
        float[] dst,
        double start,
        double dur,
        float gain,
        NoiseFilter filter,
        double cutoff0,
        double cutoff1,
        double cutoffTau = 0.05,
        float q = 0.8f,
        float attack = 0.002f,
        float decay = 0.08f,
        uint seed = 1)
    {
        int off = (int)Math.Round(start * SampleRate);
        int n = (int)Math.Round(dur * SampleRate);
        uint state = seed * 747796405u + 2891336453u;
        if (state == 0)
            state = 0x9E3779B9u;
        double low = 0, band = 0;
        double damp = 1.0 / Math.Max(0.2, q);
        for (int i = 0; i < n; i++)
        {
            int j = off + i;
            if (j >= dst.Length)
                break;
            double t = i / (double)SampleRate;
            if (t >= dur)
                break;

            // xorshift32 white noise in [-1, 1).
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            float white = (state >> 8) * (2f / 16777216f) - 1f;

            double cutoff;
            if (cutoffTau > 0)
                cutoff = cutoff1 + (cutoff0 - cutoff1) * Math.Exp(-t / cutoffTau);
            else
                cutoff = cutoff0 + (cutoff1 - cutoff0) * (t / Math.Max(dur, 1e-6));
            cutoff = Math.Clamp(cutoff, 30.0, SampleRate * 0.17);
            double f = 2.0 * Math.Sin(Math.PI * cutoff / SampleRate);

            low += f * band;
            double high = white - low - damp * band;
            band += f * high;

            float s = filter switch
            {
                NoiseFilter.LowPass => (float)low,
                NoiseFilter.HighPass => (float)high,
                _ => (float)band,
            };

            if (j >= 0)
                dst[j] += s * gain * Envelope((float)t, (float)dur, attack, decay);
        }
    }

    /// <summary>
    /// Adds an FM ping: a sine carrier phase-modulated by another sine at freq * ratio, with a
    /// decaying modulation index. Great for bells, crystals, gems and glass.
    /// </summary>
    public static void Fm(
        float[] dst,
        double start,
        double dur,
        float gain,
        double freq,
        double ratio,
        double indexStart,
        double indexEnd,
        double indexTau,
        float attack = 0.002f,
        float decay = 0.15f)
    {
        int off = (int)Math.Round(start * SampleRate);
        int n = (int)Math.Round(dur * SampleRate);
        double carPhase = 0;
        double modPhase = 0;
        for (int i = 0; i < n; i++)
        {
            int j = off + i;
            if (j >= dst.Length)
                break;
            double t = i / (double)SampleRate;
            if (t >= dur)
                break;

            double idx = indexEnd + (indexStart - indexEnd) * Math.Exp(-t / Math.Max(indexTau, 1e-4));
            double mod = Math.Sin(Tau * modPhase);
            double s = Math.Sin(Tau * carPhase + idx * mod);
            carPhase += freq / SampleRate;
            modPhase += freq * ratio / SampleRate;
            carPhase -= Math.Floor(carPhase);
            modPhase -= Math.Floor(modPhase);

            if (j >= 0)
                dst[j] += (float)s * gain * Envelope((float)t, (float)dur, attack, decay);
        }
    }

    /// <summary>Adds a simple multi-tap feedback echo onto the buffer.</summary>
    public static void Echo(float[] buf, double delaySeconds, float wet, float feedback = 0.35f, int taps = 3)
    {
        int d = Math.Max(1, (int)Math.Round(delaySeconds * SampleRate));
        var src = (float[])buf.Clone();
        float g = wet;
        for (int tap = 1; tap <= taps; tap++)
        {
            int off = tap * d;
            if (off >= buf.Length)
                break;
            for (int i = off; i < buf.Length; i++)
                buf[i] += src[i - off] * g;
            g *= feedback;
        }
    }

    private static float Envelope(float t, float dur, float attack, float decay)
    {
        float a = MathF.Max(attack, 0.0005f);
        float env = MathF.Min(1f, t / a) * MathF.Exp(-MathF.Max(0f, t - a) / MathF.Max(decay, 0.001f));
        float tail = MathF.Min(1f, (dur - t) / 0.006f);
        return env * MathF.Max(0f, tail);
    }
}
