using System.Collections.Concurrent;
using System.Numerics;
using NAudio.Wave;

namespace Chessington.Client.Audio;

/// <summary>
/// Procedural game audio: renders <see cref="SoundBank"/> once at startup and mixes voices on
/// NAudio's playback thread. Sounds are queued from the game thread; positional world sounds are
/// attenuated by distance and constant-power panned relative to the first-person listener.
/// </summary>
internal sealed class GameAudio : ISampleProvider, IDisposable
{
    private const int SampleRate = Synth.SampleRate;
    private const int Channels = 2;
    private const int MaxVoices = 32;

    private readonly SoundBank _bank;
    private readonly Voice[] _voices = new Voice[MaxVoices];
    private readonly ConcurrentQueue<PlayRequest> _pending = new();
    private readonly double[] _lastPlayed = new double[Enum.GetValues<SoundId>().Length];
    private double _clock;
    private long _sequence;
    private WaveOutEvent? _output;

    // Listener state (game thread only): used to compute distance attenuation and stereo pan.
    private Vector3 _listenerPosition = new(7f, 1.6f, 13f);
    private Vector3 _listenerRight = Vector3.UnitX;

    public float MasterVolume { get; set; } = 1f;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    private readonly record struct PlayRequest(SoundId Id, int Variant, float Gain, float Pan, float Pitch);

    private sealed class Voice
    {
        public float[] Buffer = Array.Empty<float>();
        public double Position;
        public double Step = 1.0;
        public float Gain;
        public float PanLeft = 0.7071f;
        public float PanRight = 0.7071f;
        public SoundId Id;
        public bool Active;
        public long Started;
    }

    private GameAudio(SoundBank bank)
    {
        _bank = bank;
        for (int i = 0; i < _voices.Length; i++)
            _voices[i] = new Voice();
    }

    public static GameAudio? TryCreate()
    {
        try
        {
            SoundBank bank = SoundBank.Build();
            var audio = new GameAudio(bank);
            var output = new WaveOutEvent { DesiredLatency = 90, NumberOfBuffers = 3 };
            output.Init(audio);
            output.Play();
            audio._output = output;
            ClientLog.Write("[audio] procedural sound bank ready");
            return audio;
        }
        catch (Exception ex)
        {
            ClientLog.Write($"[audio] init failed ({ex.GetType().Name}: {ex.Message}); running silent");
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            _output?.Stop();
            _output?.Dispose();
        }
        catch
        {
            // Audio device teardown failures must never break shutdown.
        }

        _output = null;
    }

    /// <summary>Updates the first-person listener used for positioning world sounds.</summary>
    public void SetListener(Vector3 eyePosition, Vector3 forward)
    {
        _listenerPosition = eyePosition;
        Vector3 f = new(forward.X, 0f, forward.Z);
        if (f.LengthSquared() < 1e-6f)
            f = new Vector3(0f, 0f, -1f);
        f = Vector3.Normalize(f);
        _listenerRight = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
    }

    /// <summary>Plays a non-positional sound (UI, hotbar, match stingers).</summary>
    public void PlayUi(SoundId id, float pitch = 1f, float gainScale = 1f, int variant = -1)
    {
        _pending.Enqueue(new PlayRequest(id, variant, GainFor(id) * gainScale, 0f, pitch));
    }

    /// <summary>Plays a positional world sound; <paramref name="tileX"/>/<paramref name="tileZ"/> are tile centres.</summary>
    public void PlayWorld(SoundId id, float x, float y, float z, float pitch = 1f, float gainScale = 1f, int variant = -1)
    {
        Vector3 to = new Vector3(x, y, z) - _listenerPosition;
        float dist = to.Length();
        float attenuation = 1f / (1f + 0.055f * dist);
        float pan = 0f;
        if (dist > 0.05f)
        {
            pan = Math.Clamp(Vector3.Dot(to / dist, _listenerRight), -1f, 1f) * 0.85f;
        }

        _pending.Enqueue(new PlayRequest(id, variant, GainFor(id) * gainScale * attenuation, pan, pitch));
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / Channels;
        DrainPending();

        Voice[] voices = _voices;
        float master = MasterVolume;
        for (int i = 0; i < frames; i++)
        {
            float left = 0f;
            float right = 0f;
            for (int v = 0; v < voices.Length; v++)
            {
                Voice voice = voices[v];
                if (!voice.Active)
                    continue;

                float[] buf = voice.Buffer;
                int idx = (int)voice.Position;
                if (idx >= buf.Length - 1)
                {
                    voice.Active = false;
                    continue;
                }

                float frac = (float)(voice.Position - idx);
                float sample = (buf[idx] + (buf[idx + 1] - buf[idx]) * frac) * voice.Gain;
                left += sample * voice.PanLeft;
                right += sample * voice.PanRight;
                voice.Position += voice.Step;
            }

            int o = offset + i * Channels;
            buffer[o] = SoftClip(left * master);
            buffer[o + 1] = SoftClip(right * master);
        }

        _clock += frames / (double)SampleRate;
        return frames * Channels;
    }

    private void DrainPending()
    {
        while (_pending.TryDequeue(out PlayRequest req))
        {
            int id = (int)req.Id;
            double cooldown = CooldownFor(req.Id);
            if (cooldown > 0 && _clock - _lastPlayed[id] < cooldown)
                continue;

            int cap = MaxConcurrent(req.Id);
            if (cap > 0)
            {
                int count = 0;
                for (int i = 0; i < _voices.Length; i++)
                {
                    if (_voices[i].Active && _voices[i].Id == req.Id)
                        count++;
                }

                if (count >= cap)
                    continue;
            }

            float[][] buffers = _bank.Get(req.Id);
            int variant = req.Variant >= 0 && req.Variant < buffers.Length
                ? req.Variant
                : Random.Shared.Next(buffers.Length);

            Voice voice = FindVoice();
            voice.Buffer = buffers[variant];
            voice.Position = 0;
            voice.Step = Math.Clamp(req.Pitch, 0.25f, 4.0f);
            voice.Gain = req.Gain;
            voice.Id = req.Id;
            voice.Active = true;
            voice.Started = ++_sequence;
            float angle = (Math.Clamp(req.Pan, -1f, 1f) + 1f) * (MathF.PI * 0.25f);
            voice.PanLeft = MathF.Cos(angle);
            voice.PanRight = MathF.Sin(angle);
            _lastPlayed[id] = _clock;
        }
    }

    private Voice FindVoice()
    {
        long oldest = long.MaxValue;
        Voice? oldestVoice = null;
        for (int i = 0; i < _voices.Length; i++)
        {
            Voice v = _voices[i];
            if (!v.Active)
                return v;
            if (v.Started < oldest)
            {
                oldest = v.Started;
                oldestVoice = v;
            }
        }

        return oldestVoice ?? _voices[0];
    }

    private static float SoftClip(float x) => MathF.Tanh(x);

    private static float GainFor(SoundId id) => DbToLinear(id switch
    {
        SoundId.UiHover => -30f,
        SoundId.UiClick => -24f,
        SoundId.UiBack => -25f,
        SoundId.UiSelect => -25f,
        SoundId.UiSetting => -26f,
        SoundId.UiType => -30f,
        SoundId.UiDeny => -18f,
        SoundId.NetError => -16f,
        SoundId.NetConnect => -22f,
        SoundId.PlayerJoin => -18f,
        SoundId.PieceSelect or SoundId.PieceSelectKnight => -16f,
        SoundId.PawnStep => -22f,
        SoundId.PawnOrder => -22f,
        SoundId.KnightHop or SoundId.KnightLand => -12f,
        SoundId.BishopSlide or SoundId.BishopLand => -13f,
        SoundId.RookSlide or SoundId.RookLand => -12f,
        SoundId.QueenSlide or SoundId.QueenLand => -12f,
        SoundId.CapturePawn => -8f,
        SoundId.CaptureKnight => -7f,
        SoundId.CaptureBishop => -7f,
        SoundId.CaptureRook => -6f,
        SoundId.CaptureQueen => -4f,
        SoundId.MineChip => -15f,
        SoundId.MineBreak => -9f,
        SoundId.Deposit => -16f,
        SoundId.BuyPawn or SoundId.BuyKnight or SoundId.BuyBishop or SoundId.BuyRook or SoundId.BuyQueen => -12f,
        SoundId.FootstepStone or SoundId.FootstepGrass or SoundId.FootstepMineral => -24f,
        SoundId.Jump => -22f,
        SoundId.Land => -18f,
        SoundId.CountdownTick => -14f,
        SoundId.Go => -9f,
        SoundId.Win or SoundId.Lose => -6f,
        SoundId.WaitChime => -20f,
        _ => -18f,
    });

    private static float DbToLinear(float db) => MathF.Pow(10f, db / 20f);

    private static double CooldownFor(SoundId id) => id switch
    {
        SoundId.UiHover => 0.045,
        SoundId.UiType => 0.022,
        SoundId.UiSelect => 0.018,
        SoundId.UiClick or SoundId.UiBack => 0.03,
        SoundId.PieceSelect or SoundId.PieceSelectKnight => 0.03,
        SoundId.PawnStep => 0.07,
        SoundId.PawnOrder => 0.06,
        SoundId.MineChip => 0.06,
        SoundId.Deposit => 0.05,
        SoundId.UiDeny => 0.12,
        SoundId.FootstepStone or SoundId.FootstepGrass or SoundId.FootstepMineral => 0.10,
        _ => 0.0,
    };

    private static int MaxConcurrent(SoundId id) => id switch
    {
        SoundId.MineChip => 4,
        SoundId.PawnStep => 6,
        SoundId.FootstepStone or SoundId.FootstepGrass or SoundId.FootstepMineral => 3,
        _ => 0,
    };
}
