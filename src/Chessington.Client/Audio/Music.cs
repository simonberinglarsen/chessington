using System.Diagnostics;
using NAudio.Wave;

namespace Chessington.Client.Audio;

internal enum MusicTrack
{
    None = 0,
    Menu = 1,   // Assets/Music/ending.mp3 (main UI)
    Battle = 2, // one of title / level1 / level2 / level3, picked randomly per match
}

/// <summary>Decoded stereo music loop, planar float channels at <see cref="Synth.SampleRate"/>.</summary>
internal sealed class MusicLoop
{
    public required string Name { get; init; }
    public required float[] Left { get; init; }
    public required float[] Right { get; init; }

    public int Frames => Left.Length;
    public double Seconds => Frames / (double)Synth.SampleRate;
}

/// <summary>All decoded music: the single menu theme plus the pool of battle tracks.</summary>
internal sealed class MusicSet
{
    public MusicLoop? Menu { get; init; }
    public MusicLoop[] Battle { get; init; } = Array.Empty<MusicLoop>();
}

/// <summary>
/// Loads and decodes the bundled MP3 music tracks into 48 kHz stereo loops. Tracks are level-matched
/// by RMS so switching between menu and battle themes keeps a consistent loudness.
/// </summary>
internal static class MusicLibrary
{
    private const float TargetRms = 0.06f;
    private const float PeakCeiling = 0.98f;

    public static readonly string[] BattleFiles = { "title.mp3", "level1.mp3", "level2.mp3", "level3.mp3" };

    public static MusicSet LoadAll()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Music");
        MusicLoop? menu = TryLoad(MusicTrack.Menu, Path.Combine(dir, "ending.mp3"));
        var battle = new List<MusicLoop>();
        foreach (string file in BattleFiles)
        {
            MusicLoop? loop = TryLoad(MusicTrack.Battle, Path.Combine(dir, file));
            if (loop is not null)
                battle.Add(loop);
        }

        return new MusicSet { Menu = menu, Battle = battle.ToArray() };
    }

    private static MusicLoop? TryLoad(MusicTrack track, string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                ClientLog.Write($"[music] missing track '{Path.GetFileName(path)}' for {track}; skipping");
                return null;
            }

            long start = Stopwatch.GetTimestamp();
            MusicLoop loop = Decode(path);
            double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            ClientLog.Write($"[music] loaded {track} <- {Path.GetFileName(path)} ({loop.Seconds:0.00}s, {loop.Frames} frames) in {ms:0}ms");
            return loop;
        }
        catch (Exception ex)
        {
            ClientLog.Write($"[music] failed to load {Path.GetFileName(path)} for {track} ({ex.GetType().Name}: {ex.Message}); continuing without it");
            return null;
        }
    }

    private static MusicLoop Decode(string path)
    {
        var settings = new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true };
        using var reader = new MediaFoundationReader(path, settings);
        WaveFormat format = reader.WaveFormat;
        int channels = format.Channels;
        int blockAlign = format.BlockAlign;
        if (channels is < 1 or > 2)
            throw new NotSupportedException($"unsupported channel count {channels}");
        if (format.Encoding != WaveFormatEncoding.IeeeFloat && format.BitsPerSample != 16)
            throw new NotSupportedException($"unsupported sample format {format.Encoding}/{format.BitsPerSample}");

        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;
        var samples = new List<float>((int)Math.Max(0, reader.Length / 4));
        byte[] buffer = new byte[blockAlign * 4096];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            int frames = read / blockAlign;
            for (int f = 0; f < frames; f++)
            {
                int o = f * blockAlign;
                for (int c = 0; c < channels; c++)
                {
                    samples.Add(isFloat
                        ? BitConverter.ToSingle(buffer, o + c * 4)
                        : BitConverter.ToInt16(buffer, o + c * 2) / 32768f);
                }
            }
        }

        int srcFrames = samples.Count / channels;
        if (srcFrames <= 0)
            throw new InvalidDataException("decoded zero samples");

        // Resample linearly from the file's rate (44.1 kHz) to the mixer rate (48 kHz).
        int dstFrames = (int)Math.Round(srcFrames * (double)Synth.SampleRate / format.SampleRate);
        var left = new float[Math.Max(1, dstFrames)];
        var right = new float[left.Length];
        double step = format.SampleRate / (double)Synth.SampleRate;
        for (int i = 0; i < left.Length; i++)
        {
            double pos = i * step;
            int idx = Math.Min((int)pos, srcFrames - 1);
            int next = Math.Min(idx + 1, srcFrames - 1);
            float frac = (float)(pos - idx);
            if (channels == 1)
            {
                float s0 = samples[idx];
                float s1 = samples[next];
                left[i] = right[i] = s0 + (s1 - s0) * frac;
            }
            else
            {
                int a = idx * 2;
                int b = next * 2;
                left[i] = samples[a] + (samples[b] - samples[a]) * frac;
                right[i] = samples[a + 1] + (samples[b + 1] - samples[a + 1]) * frac;
            }
        }

        LevelMatch(left, right);
        return new MusicLoop { Name = Path.GetFileName(path), Left = left, Right = right };
    }

    private static void LevelMatch(float[] left, float[] right)
    {
        double sum = 0;
        float peak = 0f;
        for (int i = 0; i < left.Length; i++)
        {
            float l = left[i];
            float r = right[i];
            sum += l * l + r * r;
            float a = MathF.Max(MathF.Abs(l), MathF.Abs(r));
            if (a > peak)
                peak = a;
        }

        double rms = Math.Sqrt(sum / (left.Length * 2.0));
        if (rms < 1e-6 || peak < 1e-6)
            return;

        float gain = (float)(TargetRms / rms);
        if (peak * gain > PeakCeiling)
            gain = PeakCeiling / peak;
        for (int i = 0; i < left.Length; i++)
        {
            left[i] *= gain;
            right[i] *= gain;
        }
    }
}
