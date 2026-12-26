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
    private const double MusicCrossfadeSeconds = 0.8;
    private const double MusicCrossfadeFrames = MusicCrossfadeSeconds * SampleRate;

    // One-shot SFX decay quickly, so their average energy is far lower than continuous music at the
    // same peak level. A makeup gain lets SFX at 100% sit clearly on top of music at 100%.
    private const float SfxMakeupGain = 1.6f;

    private readonly SoundBank _bank;
    private readonly MusicSet _music;
    private readonly Voice[] _voices = new Voice[MaxVoices];
    private readonly ConcurrentQueue<PlayRequest> _pending = new();
    private readonly double[] _lastPlayed = new double[Enum.GetValues<SoundId>().Length];
    private double _clock;
    private long _sequence;
    private WaveOutEvent? _output;

    // Listener state (game thread only): used to compute distance attenuation and stereo pan.
    private Vector3 _listenerPosition = new(7f, 1.6f, 13f);
    private Vector3 _listenerRight = Vector3.UnitX;

    // Music state. _requestedMusic is written by the game thread and consumed on the audio thread.
    private int _requestedMusic;
    private int _musicCurrentId;
    private MusicLoop? _musicCurrent;
    private MusicLoop? _musicPrevious;
    private int _musicCurrentPos;
    private int _musicPreviousPos;
    private double _musicFade = MusicCrossfadeFrames;
    private float _musicGain;
    private int _lastBattleIndex = -1;

    public float MasterVolume { get; set; } = 1f;
    public float SfxVolume { get; set; } = 1f;
    public bool MusicEnabled { get; set; } = true;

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

    private GameAudio(SoundBank bank, MusicSet music)
    {
        _bank = bank;
        _music = music;
        for (int i = 0; i < _voices.Length; i++)
            _voices[i] = new Voice();
    }

    public static GameAudio? TryCreate()
    {
        try
        {
            SoundBank bank = SoundBank.Build();
            MusicSet music = MusicLibrary.LoadAll();
            var audio = new GameAudio(bank, music);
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

    /// <summary>
    /// Requests the looping background music track. Safe to call every frame; the audio thread
    /// crossfades when the requested track changes.
    /// </summary>
    public void SetMusic(MusicTrack track) => Volatile.Write(ref _requestedMusic, (int)track);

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

        int requestedMusic = Volatile.Read(ref _requestedMusic);
        if (requestedMusic != _musicCurrentId)
            SwitchMusic(requestedMusic);

        Voice[] voices = _voices;
        float master = Math.Clamp(MasterVolume, 0f, 1f);
        float sfxGain = master * Math.Clamp(SfxVolume, 0f, 1f) * SfxMakeupGain;
        float musicTarget = MusicEnabled ? master : 0f;
        float musicStep = 1f / (0.25f * SampleRate); // 250 ms fade for music on/off and volume changes
        for (int i = 0; i < frames; i++)
        {
            _musicGain += Math.Clamp(musicTarget - _musicGain, -musicStep, musicStep);
            float left = 0f;
            float right = 0f;
            if (_musicGain > 0.0001f)
                MixMusic(ref left, ref right, _musicGain);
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
                float sample = (buf[idx] + (buf[idx + 1] - buf[idx]) * frac) * voice.Gain * sfxGain;
                left += sample * voice.PanLeft;
                right += sample * voice.PanRight;
                voice.Position += voice.Step;
            }

            int o = offset + i * Channels;
            buffer[o] = SoftClip(left);
            buffer[o + 1] = SoftClip(right);
        }

        _clock += frames / (double)SampleRate;
        return frames * Channels;
    }

    private void SwitchMusic(int requested)
    {
        _musicCurrentId = requested;
        MusicLoop? next = (MusicTrack)requested switch
        {
            MusicTrack.Menu => _music.Menu,
            MusicTrack.Battle => PickBattleTrack(),
            _ => null,
        };
        if (ReferenceEquals(next, _musicCurrent))
            return;

        ClientLog.Write(next is null
            ? $"[music] stopping ({(MusicTrack)requested})"
            : $"[music] playing {(MusicTrack)requested} <- {next.Name} ({next.Seconds:0.0}s seamless loop)");

        if (_musicCurrent is not null)
        {
            // Crossfade from the old track to the next one, or fade out to silence when next is null.
            _musicPrevious = _musicCurrent;
            _musicPreviousPos = _musicCurrentPos;
            _musicFade = 0;
        }
        else if (next is not null)
        {
            // Starting from silence: a leftover fade-out (if any) keeps fading as the new track fades in.
            if (_musicPrevious is null)
                _musicFade = MusicCrossfadeFrames;
        }

        _musicCurrent = next;
        _musicCurrentPos = 0;
    }

    private MusicLoop? PickBattleTrack()
    {
        MusicLoop[] tracks = _music.Battle;
        if (tracks.Length == 0)
            return null;

        int index = Random.Shared.Next(tracks.Length);
        if (tracks.Length > 1 && index == _lastBattleIndex)
            index = (index + 1 + Random.Shared.Next(tracks.Length - 1)) % tracks.Length;
        _lastBattleIndex = index;
        return tracks[index];
    }

    private void MixMusic(ref float left, ref float right, float gain)
    {
        MusicLoop? current = _musicCurrent;
        MusicLoop? previous = _musicPrevious;
        if (current is null && previous is null)
            return;

        float curL = 0f;
        float curR = 0f;
        float prevL = 0f;
        float prevR = 0f;
        float curGain = 0f;
        float prevGain = 0f;

        if (previous is not null)
        {
            float x = (float)Math.Clamp(_musicFade / MusicCrossfadeFrames, 0.0, 1.0);
            prevL = previous.Left[_musicPreviousPos];
            prevR = previous.Right[_musicPreviousPos];
            if (++_musicPreviousPos >= previous.Frames)
                _musicPreviousPos = 0;
            _musicFade += 1.0;
            if (_musicFade >= MusicCrossfadeFrames)
                _musicPrevious = null;

            if (current is not null)
            {
                // Equal-power crossfade so the handover does not dip in the middle.
                curGain = MathF.Sin(x * (MathF.PI * 0.5f));
                prevGain = MathF.Cos(x * (MathF.PI * 0.5f));
            }
            else
            {
                // Fading out to silence.
                prevGain = 1f - x;
            }
        }
        else
        {
            curGain = 1f;
        }

        if (current is not null)
        {
            curL = current.Left[_musicCurrentPos];
            curR = current.Right[_musicCurrentPos];
            if (++_musicCurrentPos >= current.Frames)
                _musicCurrentPos = 0;
        }

        left += (curL * curGain + prevL * prevGain) * gain;
        right += (curR * curGain + prevR * prevGain) * gain;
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
        // These levels are tuned against the music's RMS (-24.4 dBFS at 100%): one-shot sounds
        // decay quickly, so their peak gain sits higher than the equivalent music level. See SfxMakeupGain.
        SoundId.UiHover => -18f,
        SoundId.UiClick => -14f,
        SoundId.UiBack => -15f,
        SoundId.UiSelect => -15f,
        SoundId.UiSetting => -12f,
        SoundId.UiType => -18f,
        SoundId.UiDeny => -12f,
        SoundId.NetError => -8f,
        SoundId.NetConnect => -12f,
        SoundId.PlayerJoin => -12f,
        SoundId.PieceSelect or SoundId.PieceSelectKnight => -10f,
        SoundId.PawnStep => -13f,
        SoundId.PawnOrder => -13f,
        SoundId.KnightHop or SoundId.KnightLand => -8f,
        SoundId.BishopSlide or SoundId.BishopLand => -8f,
        SoundId.RookSlide or SoundId.RookLand => -9f,
        SoundId.QueenSlide or SoundId.QueenLand => -8f,
        SoundId.CapturePawn => -3f,
        SoundId.CaptureKnight => -2f,
        SoundId.CaptureBishop => -2f,
        SoundId.CaptureRook => -3f,
        SoundId.CaptureQueen => -4f,
        SoundId.MineChip => -7f,
        SoundId.MineBreak => -4f,
        SoundId.Deposit => -8f,
        SoundId.BuyPawn or SoundId.BuyKnight or SoundId.BuyBishop or SoundId.BuyRook or SoundId.BuyQueen => -7f,
        SoundId.FootstepStone or SoundId.FootstepGrass or SoundId.FootstepMineral => -13f,
        SoundId.Jump => -14f,
        SoundId.Land => -11f,
        SoundId.CountdownTick => -8f,
        SoundId.Go => -1f,
        SoundId.Win => -2f,
        SoundId.Lose => -8f,
        SoundId.WaitChime => -11f,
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
