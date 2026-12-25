namespace Chessington.Client.Audio;

internal enum SoundId
{
    // UI
    UiHover,
    UiClick,
    UiBack,
    UiSelect,
    UiSetting,
    UiType,
    UiDeny,
    NetError,
    NetConnect,
    PlayerJoin,

    // Board pieces
    PieceSelect,
    PieceSelectKnight,
    PawnStep,
    PawnOrder,
    KnightHop,
    KnightLand,
    BishopSlide,
    BishopLand,
    RookSlide,
    RookLand,
    QueenSlide,
    QueenLand,
    CapturePawn,
    CaptureKnight,
    CaptureBishop,
    CaptureRook,
    CaptureQueen,

    // Economy
    MineChip,
    MineBreak,
    Deposit,
    BuyPawn,
    BuyKnight,
    BuyBishop,
    BuyRook,
    BuyQueen,

    // First-person player
    FootstepStone,
    FootstepGrass,
    FootstepMineral,
    Jump,
    Land,

    // Match flow
    CountdownTick,
    Go,
    Win,
    Lose,
    WaitChime,
}

/// <summary>
/// Renders the complete procedural sound catalog into PCM buffers. Every sound is synthesized
/// from the primitives in <see cref="Synth"/>; none of them are loaded from disk.
/// </summary>
internal sealed class SoundBank
{
    private readonly Dictionary<SoundId, float[][]> _sounds = new();

    public float[][] Get(SoundId id) => _sounds[id];

    public static SoundBank Build()
    {
        var bank = new SoundBank();
        bank.BuildAll();
        return bank;
    }

    private void Add(SoundId id, params float[][] variants) => _sounds[id] = variants;

    private void BuildAll()
    {
        BuildUi();
        BuildPieces();
        BuildCaptures();
        BuildEconomy();
        BuildPlayer();
        BuildMatchFlow();
    }

    // ------------------------------------------------------------------ UI

    private void BuildUi()
    {
        // Soft whisper tick for pointer hover.
        {
            float[] b = Synth.Buffer(0.03);
            Synth.Noise(b, 0, 0.025, 0.6f, NoiseFilter.LowPass, 3200, 2800, 0.01, q: 1.4f, attack: 0.0008f, decay: 0.006f, seed: 11);
            Synth.Tone(b, 0, 0.03, Wave.Sine, 1900, 1500, 0.45f, pitchTau: 0.01, attack: 0.001f, decay: 0.006f);
            Synth.Normalize(b);
            Add(SoundId.UiHover, b);
        }

        // Soft stone "tock" click.
        {
            float[] b = Synth.Buffer(0.09);
            Synth.Noise(b, 0, 0.07, 0.55f, NoiseFilter.LowPass, 1600, 900, 0.02, q: 0.9f, attack: 0.001f, decay: 0.012f, seed: 21);
            Synth.Tone(b, 0, 0.09, Wave.Triangle, 320, 250, 0.9f, pitchTau: 0.02, attack: 0.001f, decay: 0.03f);
            Synth.Normalize(b);
            Add(SoundId.UiClick, b);
        }

        // Lower, softer tock for going back.
        {
            float[] b = Synth.Buffer(0.1);
            Synth.Noise(b, 0, 0.07, 0.4f, NoiseFilter.LowPass, 1100, 700, 0.02, q: 0.9f, attack: 0.001f, decay: 0.012f, seed: 22);
            Synth.Tone(b, 0, 0.1, Wave.Triangle, 230, 180, 0.85f, pitchTau: 0.035, attack: 0.002f, decay: 0.035f);
            Synth.Normalize(b);
            Add(SoundId.UiBack, b);
        }

        // Wooden slot tick; callers pitch it up the pentatonic scale.
        {
            float[] b = Synth.Buffer(0.07);
            Synth.Noise(b, 0, 0.05, 0.35f, NoiseFilter.LowPass, 2600, 1600, 0.01, q: 1.2f, attack: 0.0008f, decay: 0.005f, seed: 23);
            Synth.Tone(b, 0, 0.07, Wave.Triangle, 520, 470, 0.85f, pitchTau: 0.02, attack: 0.001f, decay: 0.028f);
            Synth.Tone(b, 0, 0.04, Wave.Pulse, 1040, 1040, 0.12f, attack: 0.001f, decay: 0.012f, duty: 0.25);
            Synth.Normalize(b);
            Add(SoundId.UiSelect, b);
        }

        // Tiny pulse click for settings value changes (callers pitch up/down).
        {
            float[] b = Synth.Buffer(0.05);
            Synth.Noise(b, 0, 0.035, 0.3f, NoiseFilter.HighPass, 2800, 2800, 0.01, q: 0.9f, attack: 0.0008f, decay: 0.004f, seed: 25);
            Synth.Tone(b, 0, 0.05, Wave.Pulse, 880, 820, 0.6f, pitchTau: 0.012, attack: 0.001f, decay: 0.014f, duty: 0.25);
            Synth.Normalize(b);
            Add(SoundId.UiSetting, b);
        }

        // Ultra-soft key tick for text fields.
        {
            float[] b = Synth.Buffer(0.035);
            Synth.Noise(b, 0, 0.03, 0.6f, NoiseFilter.BandPass, 1700, 1500, 0.01, q: 1.6f, attack: 0.0006f, decay: 0.005f, seed: 27);
            Synth.Tone(b, 0, 0.03, Wave.Triangle, 420, 360, 0.3f, pitchTau: 0.01, attack: 0.0008f, decay: 0.008f);
            Synth.Normalize(b);
            Add(SoundId.UiType, b);
        }

        // Muted double-thud "not now".
        {
            float[] b = Synth.Buffer(0.24);
            Synth.Tone(b, 0, 0.16, Wave.Triangle, 220, 150, 0.8f, pitchTau: 0.04, attack: 0.003f, decay: 0.06f);
            Synth.Noise(b, 0, 0.1, 0.35f, NoiseFilter.LowPass, 800, 500, 0.03, q: 0.8f, attack: 0.002f, decay: 0.02f, seed: 29);
            Synth.Tone(b, 0.075, 0.16, Wave.Triangle, 190, 130, 0.7f, pitchTau: 0.04, attack: 0.003f, decay: 0.06f);
            Synth.Noise(b, 0.075, 0.1, 0.3f, NoiseFilter.LowPass, 700, 450, 0.03, q: 0.8f, attack: 0.002f, decay: 0.02f, seed: 30);
            Synth.Normalize(b);
            Add(SoundId.UiDeny, b);
        }

        // Muted descending two-tone error buzz.
        {
            float[] b = Synth.Buffer(0.36);
            Synth.Tone(b, 0, 0.16, Wave.Pulse, 300, 280, 0.35f, pitchTau: 0.03, attack: 0.004f, decay: 0.07f, duty: 0.35);
            Synth.Tone(b, 0, 0.16, Wave.Triangle, 300, 280, 0.6f, pitchTau: 0.03, attack: 0.004f, decay: 0.07f);
            Synth.Tone(b, 0, 0.14, Wave.Sine, 140, 95, 0.65f, pitchTau: 0.05, attack: 0.003f, decay: 0.07f);
            Synth.Tone(b, 0.14, 0.2, Wave.Pulse, 240, 205, 0.35f, pitchTau: 0.03, attack: 0.004f, decay: 0.09f, duty: 0.35);
            Synth.Tone(b, 0.14, 0.2, Wave.Triangle, 240, 205, 0.6f, pitchTau: 0.03, attack: 0.004f, decay: 0.09f);
            Synth.Noise(b, 0, 0.2, 0.25f, NoiseFilter.LowPass, 900, 500, 0.05, q: 0.8f, attack: 0.003f, decay: 0.05f, seed: 31);
            Synth.Normalize(b);
            Add(SoundId.NetError, b);
        }

        // Quiet rising two-note "dial" cue.
        {
            float[] b = Synth.Buffer(0.34);
            Synth.Tone(b, 0, 0.16, Wave.Sine, 520, 560, 0.55f, pitchTau: 0, attack: 0.01f, decay: 0.06f);
            Synth.Tone(b, 0, 0.16, Wave.Triangle, 260, 280, 0.4f, pitchTau: 0, attack: 0.01f, decay: 0.06f);
            Synth.Tone(b, 0.09, 0.2, Wave.Sine, 700, 740, 0.55f, pitchTau: 0, attack: 0.01f, decay: 0.08f);
            Synth.Tone(b, 0.09, 0.2, Wave.Triangle, 350, 370, 0.4f, pitchTau: 0, attack: 0.01f, decay: 0.08f);
            Synth.Noise(b, 0.02, 0.16, 0.12f, NoiseFilter.HighPass, 3500, 5000, 0.05, q: 0.8f, attack: 0.02f, decay: 0.05f, seed: 33);
            Synth.Normalize(b);
            Add(SoundId.NetConnect, b);
        }

        // Warm rising shimmer chord when entering the arena.
        {
            float[] b = Synth.Buffer(0.65);
            Synth.Tone(b, 0, 0.45, Wave.Triangle, 261.63, 261.63, 0.4f, attack: 0.04f, decay: 0.22f);
            Synth.Fm(b, 0, 0.5, 0.45f, 523.25, 2.0, 1.4, 0.05, 0.06, attack: 0.005f, decay: 0.2f);
            Synth.Fm(b, 0.08, 0.5, 0.45f, 659.25, 2.0, 1.4, 0.05, 0.06, attack: 0.005f, decay: 0.2f);
            Synth.Fm(b, 0.16, 0.5, 0.5f, 783.99, 2.0, 1.4, 0.05, 0.06, attack: 0.005f, decay: 0.22f);
            Synth.Tone(b, 0.16, 0.45, Wave.Sine, 392, 392, 0.3f, attack: 0.03f, decay: 0.2f);
            Synth.Noise(b, 0, 0.4, 0.12f, NoiseFilter.HighPass, 4200, 6000, 0.05, q: 0.8f, attack: 0.06f, decay: 0.12f, seed: 35);
            Synth.Echo(b, 0.12, 0.18f, 0.3f, 2);
            Synth.Normalize(b);
            Add(SoundId.PlayerJoin, b);
        }
    }

    // ------------------------------------------------------------------ pieces

    private void BuildPieces()
    {
        // Glassy FM tink; callers pitch it per piece kind.
        {
            float[] b = Synth.Buffer(0.18);
            Synth.Fm(b, 0, 0.16, 0.85f, 660, 1.5, 1.8, 0.05, 0.045, attack: 0.001f, decay: 0.06f);
            Synth.Tone(b, 0, 0.12, Wave.Sine, 660, 660, 0.35f, attack: 0.001f, decay: 0.04f);
            Synth.Noise(b, 0, 0.02, 0.3f, NoiseFilter.HighPass, 3500, 3500, 0.01, q: 0.9f, attack: 0.0006f, decay: 0.004f, seed: 41);
            Synth.Normalize(b);
            Add(SoundId.PieceSelect, b);
        }

        // Knight select: tink plus a tiny double clop.
        {
            float[] b = Synth.Buffer(0.22);
            Synth.Fm(b, 0, 0.16, 0.8f, 660, 1.5, 1.8, 0.05, 0.045, attack: 0.001f, decay: 0.06f);
            Synth.Tone(b, 0, 0.12, Wave.Sine, 660, 660, 0.3f, attack: 0.001f, decay: 0.04f);
            Synth.Tone(b, 0.045, 0.09, Wave.Triangle, 300, 250, 0.55f, pitchTau: 0.015, attack: 0.001f, decay: 0.02f);
            Synth.Noise(b, 0.045, 0.05, 0.45f, NoiseFilter.BandPass, 900, 800, 0.02, q: 1.4f, attack: 0.001f, decay: 0.01f, seed: 43);
            Synth.Tone(b, 0.085, 0.09, Wave.Triangle, 260, 220, 0.45f, pitchTau: 0.015, attack: 0.001f, decay: 0.02f);
            Synth.Noise(b, 0.085, 0.05, 0.4f, NoiseFilter.BandPass, 800, 700, 0.02, q: 1.4f, attack: 0.001f, decay: 0.01f, seed: 44);
            Synth.Normalize(b);
            Add(SoundId.PieceSelectKnight, b);
        }

        // Tiny wooden pawn footstep.
        {
            float[] b = Synth.Buffer(0.06);
            Synth.Noise(b, 0, 0.045, 0.5f, NoiseFilter.BandPass, 900, 750, 0.02, q: 1.2f, attack: 0.0008f, decay: 0.008f, seed: 45);
            Synth.Tone(b, 0, 0.06, Wave.Triangle, 420, 360, 0.7f, pitchTau: 0.012, attack: 0.001f, decay: 0.014f);
            Synth.Normalize(b);
            Add(SoundId.PawnStep, b);
        }

        // Command acknowledged "pick" tap.
        {
            float[] b = Synth.Buffer(0.08);
            Synth.Noise(b, 0, 0.055, 0.45f, NoiseFilter.BandPass, 1500, 1200, 0.02, q: 1.3f, attack: 0.0008f, decay: 0.007f, seed: 47);
            Synth.Tone(b, 0, 0.08, Wave.Triangle, 520, 450, 0.65f, pitchTau: 0.018, attack: 0.001f, decay: 0.026f);
            Synth.Normalize(b);
            Add(SoundId.PawnOrder, b);
        }

        // Knight hop: springy rising boing + air whoosh.
        {
            float[] b = Synth.Buffer(0.22);
            Synth.Tone(b, 0, 0.2, Wave.Triangle, 250, 560, 0.8f, pitchTau: 0.06, attack: 0.004f, decay: 0.09f);
            Synth.Tone(b, 0, 0.2, Wave.Pulse, 250, 560, 0.34f, pitchTau: 0.06, attack: 0.004f, decay: 0.09f, duty: 0.3);
            Synth.Noise(b, 0, 0.2, 0.35f, NoiseFilter.BandPass, 800, 2600, 0.06, q: 0.8f, attack: 0.012f, decay: 0.075f, seed: 49);
            Synth.Normalize(b);
            Add(SoundId.KnightHop, b);
        }

        // Knight landing: double wooden clop-clop.
        {
            float[] b = Synth.Buffer(0.16);
            Synth.Tone(b, 0, 0.055, Wave.Triangle, 300, 240, 0.65f, pitchTau: 0.012, attack: 0.001f, decay: 0.02f);
            Synth.Noise(b, 0, 0.05, 0.55f, NoiseFilter.BandPass, 700, 600, 0.02, q: 1.5f, attack: 0.001f, decay: 0.011f, seed: 51);
            Synth.Tone(b, 0.055, 0.06, Wave.Triangle, 265, 210, 0.6f, pitchTau: 0.012, attack: 0.001f, decay: 0.022f);
            Synth.Noise(b, 0.055, 0.055, 0.5f, NoiseFilter.BandPass, 640, 560, 0.02, q: 1.5f, attack: 0.001f, decay: 0.012f, seed: 52);
            Synth.Normalize(b);
            Add(SoundId.KnightLand, b);
        }

        // Bishop slide: airy PWM shimmer + rising filtered air. Four lengths by move distance.
        Add(SoundId.BishopSlide,
            BishopSlide(0.10, 101), BishopSlide(0.18, 103), BishopSlide(0.28, 105), BishopSlide(0.42, 107));

        // Bishop landing: light glassy tink.
        {
            float[] b = Synth.Buffer(0.32);
            Synth.Fm(b, 0, 0.28, 0.85f, 1046.5, 2.01, 1.4, 0.05, 0.05, attack: 0.001f, decay: 0.12f);
            Synth.Tone(b, 0, 0.25, Wave.Sine, 1568, 1568, 0.25f, attack: 0.001f, decay: 0.08f);
            Synth.Noise(b, 0, 0.2, 0.15f, NoiseFilter.HighPass, 4200, 5200, 0.06, q: 0.8f, attack: 0.003f, decay: 0.09f, seed: 109);
            Synth.Echo(b, 0.06, 0.12f, 0.25f, 2);
            Synth.Normalize(b);
            Add(SoundId.BishopLand, b);
        }

        // Rook slide: low stone grind / rumble. Four lengths by move distance.
        Add(SoundId.RookSlide,
            RookSlide(0.10, 201), RookSlide(0.18, 203), RookSlide(0.28, 205), RookSlide(0.42, 207));

        // Rook landing: deep 100 Hz thunk with grit.
        {
            float[] b = Synth.Buffer(0.34);
            Synth.Tone(b, 0, 0.3, Wave.Sine, 115, 48, 0.95f, pitchTau: 0.035, attack: 0.002f, decay: 0.10f);
            Synth.Noise(b, 0, 0.25, 0.65f, NoiseFilter.LowPass, 380, 180, 0.05, q: 0.9f, attack: 0.001f, decay: 0.06f, seed: 209);
            Synth.Noise(b, 0, 0.06, 0.25f, NoiseFilter.BandPass, 1700, 1300, 0.02, q: 1.2f, attack: 0.0008f, decay: 0.02f, seed: 211);
            Synth.Normalize(b);
            Add(SoundId.RookLand, b);
        }

        // Queen slide: rich blended regal sweep with PWM shimmer. Four lengths by move distance.
        Add(SoundId.QueenSlide,
            QueenSlide(0.10, 301), QueenSlide(0.18, 303), QueenSlide(0.28, 305), QueenSlide(0.42, 307));

        // Queen landing: confident clack with a chime tail.
        {
            float[] b = Synth.Buffer(0.5);
            Synth.Noise(b, 0, 0.07, 0.5f, NoiseFilter.LowPass, 1500, 900, 0.02, q: 0.9f, attack: 0.001f, decay: 0.014f, seed: 309);
            Synth.Tone(b, 0, 0.12, Wave.Triangle, 180, 120, 0.75f, pitchTau: 0.02, attack: 0.001f, decay: 0.035f);
            Synth.Fm(b, 0.01, 0.45, 0.45f, 783.99, 2.0, 1.3, 0.05, 0.08, attack: 0.002f, decay: 0.22f);
            Synth.Fm(b, 0.03, 0.4, 0.25f, 1174.66, 2.0, 1.2, 0.05, 0.08, attack: 0.002f, decay: 0.18f);
            Synth.Echo(b, 0.08, 0.15f, 0.3f, 2);
            Synth.Normalize(b);
            Add(SoundId.QueenLand, b);
        }
    }

    private static float[] BishopSlide(double dur, int seed)
    {
        float[] b = Synth.Buffer(dur + 0.02);
        float attack = (float)Math.Min(0.05, dur * 0.28);
        float decay = (float)(dur * 0.5);
        Synth.Tone(b, 0, dur, Wave.Pulse, 620, 930, 0.35f, pitchTau: 0, attack: attack, decay: decay, duty: 0.35, dutyLfoHz: 26, dutyLfoDepth: 0.16);
        Synth.Tone(b, 0, dur, Wave.Triangle, 930, 1320, 0.25f, pitchTau: 0, attack: attack, decay: decay);
        Synth.Noise(b, 0, dur, 0.5f, NoiseFilter.BandPass, 900, 2800, dur * 0.35, q: 0.9f, attack: attack, decay: decay, seed: (uint)seed);
        Synth.Noise(b, 0, dur, 0.3f, NoiseFilter.HighPass, 2200, 4500, dur * 0.35, q: 0.8f, attack: attack, decay: decay, seed: (uint)seed + 1);
        Synth.Normalize(b);
        return b;
    }

    private static float[] RookSlide(double dur, int seed)
    {
        float[] b = Synth.Buffer(dur + 0.02);
        float attack = (float)Math.Min(0.06, dur * 0.3);
        float decay = (float)(dur * 0.55);
        Synth.Tone(b, 0, dur, Wave.Saw, 66, 56, 0.45f, pitchTau: 0, attack: attack, decay: decay);
        Synth.Tone(b, 0, dur, Wave.Pulse, 52, 46, 0.25f, pitchTau: 0, attack: attack, decay: decay, duty: 0.3);
        Synth.Tone(b, 0, dur, Wave.Triangle, 130, 105, 0.35f, pitchTau: 0, attack: attack, decay: decay);
        Synth.Noise(b, 0, dur, 0.6f, NoiseFilter.LowPass, 260, 180, dur * 0.4, q: 0.9f, attack: attack, decay: decay, seed: (uint)seed);
        Synth.Noise(b, 0, dur, 0.35f, NoiseFilter.BandPass, 520, 340, dur * 0.4, q: 0.7f, attack: attack, decay: decay, seed: (uint)seed + 1);
        Synth.Normalize(b);
        return b;
    }

    private static float[] QueenSlide(double dur, int seed)
    {
        float[] b = Synth.Buffer(dur + 0.02);
        float attack = (float)Math.Min(0.06, dur * 0.28);
        float decay = (float)(dur * 0.52);
        Synth.Tone(b, 0, dur, Wave.Saw, 196, 294, 0.32f, pitchTau: 0, attack: attack, decay: decay);
        Synth.Tone(b, 0, dur, Wave.Triangle, 196, 294, 0.42f, pitchTau: 0, attack: attack, decay: decay);
        Synth.Tone(b, 0, dur, Wave.Pulse, 588, 882, 0.18f, pitchTau: 0, attack: attack, decay: decay, duty: 0.4, dutyLfoHz: 24, dutyLfoDepth: 0.12);
        Synth.Noise(b, 0, dur, 0.3f, NoiseFilter.BandPass, 1200, 3200, dur * 0.35, q: 0.85f, attack: attack, decay: decay, seed: (uint)seed);
        Synth.Fm(b, dur * 0.5, dur * 0.5, 0.12f, 1174.66, 2.0, 1.0, 0.05, 0.05, attack: 0.02f, decay: (float)(dur * 0.25));
        Synth.Normalize(b);
        return b;
    }

    // ------------------------------------------------------------------ captures

    private void BuildCaptures()
    {
        // Pawn: snappy pop + splinter.
        {
            float[] b = Synth.Buffer(0.32);
            Synth.Tone(b, 0, 0.22, Wave.Sine, 260, 90, 0.85f, pitchTau: 0.03, attack: 0.001f, decay: 0.05f);
            Synth.Noise(b, 0, 0.12, 0.55f, NoiseFilter.BandPass, 1400, 900, 0.03, q: 1.0f, attack: 0.001f, decay: 0.03f, seed: 61);
            Synth.Noise(b, 0, 0.18, 0.25f, NoiseFilter.HighPass, 2600, 2200, 0.05, q: 0.8f, attack: 0.002f, decay: 0.09f, seed: 62);
            Synth.Fm(b, 0.02, 0.15, 0.3f, 1320, 2.0, 1.2, 0.05, 0.03, attack: 0.001f, decay: 0.07f);
            Synth.Normalize(b);
            Add(SoundId.CapturePawn, b);
        }

        // Knight: splintered wooden clatter + pop.
        {
            float[] b = Synth.Buffer(0.4);
            double[] start = { 0.0, 0.035, 0.075, 0.12 };
            double[] freq = { 300, 260, 220, 190 };
            for (int i = 0; i < start.Length; i++)
            {
                Synth.Tone(b, start[i], 0.09, Wave.Triangle, freq[i], freq[i] * 0.82, 0.6f - i * 0.08f, pitchTau: 0.015, attack: 0.001f, decay: 0.02f);
                Synth.Noise(b, start[i], 0.06, 0.48f - i * 0.06f, NoiseFilter.BandPass, 900 - i * 90, 700 - i * 70, 0.02, q: 1.4f, attack: 0.001f, decay: 0.011f, seed: (uint)(63 + i));
            }

            Synth.Tone(b, 0, 0.22, Wave.Sine, 210, 72, 0.7f, pitchTau: 0.04, attack: 0.001f, decay: 0.06f);
            Synth.Fm(b, 0.04, 0.22, 0.28f, 1320, 2.0, 1.2, 0.05, 0.04, attack: 0.001f, decay: 0.09f);
            Synth.Normalize(b);
            Add(SoundId.CaptureKnight, b);
        }

        // Bishop: crystalline glass shatter + sparkle.
        {
            float[] b = Synth.Buffer(0.65);
            Synth.Tone(b, 0, 0.2, Wave.Sine, 300, 100, 0.5f, pitchTau: 0.025, attack: 0.001f, decay: 0.045f);
            Synth.Noise(b, 0, 0.25, 0.55f, NoiseFilter.HighPass, 3000, 2200, 0.06, q: 0.8f, attack: 0.001f, decay: 0.13f, seed: 69);
            double[] start = { 0.0, 0.03, 0.065, 0.105, 0.15 };
            double[] freq = { 2093.0, 2637.0, 3136.0, 2349.3, 3951.0 };
            for (int i = 0; i < start.Length; i++)
            {
                Synth.Fm(b, start[i], 0.45, 0.45f - i * 0.04f, freq[i], 2.01, 1.7, 0.05, 0.05 + i * 0.02, attack: 0.001f, decay: 0.16f + i * 0.025f);
            }

            Synth.Echo(b, 0.08, 0.18f, 0.32f, 3);
            Synth.Normalize(b);
            Add(SoundId.CaptureBishop, b);
        }

        // Rook: gritty stone crunch + low boom.
        {
            float[] b = Synth.Buffer(0.7);
            Synth.Tone(b, 0, 0.55, Wave.Sine, 110, 38, 0.95f, pitchTau: 0.06, attack: 0.002f, decay: 0.22f);
            Synth.Noise(b, 0, 0.45, 0.6f, NoiseFilter.LowPass, 700, 180, 0.08, q: 0.8f, attack: 0.002f, decay: 0.2f, seed: 73);
            Synth.Noise(b, 0, 0.25, 0.6f, NoiseFilter.BandPass, 600, 300, 0.05, q: 0.8f, attack: 0.001f, decay: 0.12f, seed: 74);
            Synth.Noise(b, 0, 0.15, 0.3f, NoiseFilter.HighPass, 1600, 1200, 0.04, q: 0.8f, attack: 0.001f, decay: 0.07f, seed: 75);
            Synth.Noise(b, 0.045, 0.15, 0.35f, NoiseFilter.BandPass, 500, 280, 0.04, q: 0.9f, attack: 0.002f, decay: 0.05f, seed: 76);
            Synth.Normalize(b);
            Add(SoundId.CaptureRook, b);
        }

        // Queen: big sub boom + debris + cascading chime.
        {
            float[] b = Synth.Buffer(1.1);
            Synth.Tone(b, 0, 0.85, Wave.Sine, 95, 32, 1.0f, pitchTau: 0.09, attack: 0.002f, decay: 0.35f);
            Synth.Tone(b, 0, 0.4, Wave.Sine, 150, 55, 0.45f, pitchTau: 0.05, attack: 0.002f, decay: 0.12f);
            Synth.Noise(b, 0, 0.7, 0.5f, NoiseFilter.BandPass, 900, 400, 0.09, q: 0.8f, attack: 0.002f, decay: 0.2f, seed: 79);
            Synth.Noise(b, 0, 0.5, 0.25f, NoiseFilter.HighPass, 1800, 1400, 0.08, q: 0.8f, attack: 0.002f, decay: 0.25f, seed: 80);
            Synth.Noise(b, 0.03, 0.3, 0.4f, NoiseFilter.LowPass, 350, 160, 0.06, q: 0.8f, attack: 0.002f, decay: 0.1f, seed: 81);
            double[] start = { 0.06, 0.13, 0.2, 0.28 };
            double[] freq = { 1046.5, 1318.5, 1568.0, 2093.0 };
            for (int i = 0; i < start.Length; i++)
            {
                Synth.Fm(b, start[i], 0.7, 0.38f - i * 0.03f, freq[i], 2.0, 1.4, 0.05, 0.06, attack: 0.002f, decay: 0.3f + i * 0.05f);
            }

            Synth.Echo(b, 0.15, 0.2f, 0.3f, 2);
            Synth.Normalize(b);
            Add(SoundId.CaptureQueen, b);
        }
    }

    // ------------------------------------------------------------------ economy

    private void BuildEconomy()
    {
        // Gritty mineral chip with a crystalline overtone. Callers pitch it up per hit.
        {
            float[] b = Synth.Buffer(0.11);
            Synth.Noise(b, 0, 0.07, 0.85f, NoiseFilter.BandPass, 2200, 1400, 0.025, q: 1.3f, attack: 0.0008f, decay: 0.014f, seed: 71);
            Synth.Fm(b, 0, 0.08, 0.4f, 880, 2.01, 1.6, 0.08, 0.02, attack: 0.0008f, decay: 0.035f);
            Synth.Noise(b, 0, 0.03, 0.3f, NoiseFilter.HighPass, 4000, 4000, 0.01, q: 0.9f, attack: 0.0005f, decay: 0.005f, seed: 72);
            Synth.Normalize(b);
            Add(SoundId.MineChip, b);
        }

        // Patch depleted: crack + crystalline shatter + rising sparkle.
        {
            float[] b = Synth.Buffer(0.8);
            Synth.Noise(b, 0, 0.12, 0.75f, NoiseFilter.HighPass, 2200, 1800, 0.03, q: 0.9f, attack: 0.0008f, decay: 0.035f, seed: 75);
            Synth.Noise(b, 0, 0.16, 0.6f, NoiseFilter.BandPass, 900, 600, 0.04, q: 0.9f, attack: 0.001f, decay: 0.06f, seed: 76);
            Synth.Tone(b, 0, 0.16, Wave.Sine, 185, 62, 0.6f, pitchTau: 0.025, attack: 0.001f, decay: 0.06f);
            double[] freq = { 1318.5, 1568.0, 2093.0, 2637.0, 3136.0 };
            for (int i = 0; i < freq.Length; i++)
            {
                Synth.Fm(b, 0.01 + i * 0.028, 0.5, 0.34f + i * 0.025f, freq[i], 2.01, 1.6, 0.05, 0.04 + i * 0.01, attack: 0.001f, decay: 0.16f + i * 0.02f);
            }

            Synth.Noise(b, 0.03, 0.45, 0.18f, NoiseFilter.HighPass, 5000, 6500, 0.1, q: 0.8f, attack: 0.01f, decay: 0.15f, seed: 77);
            Synth.Echo(b, 0.09, 0.16f, 0.3f, 2);
            Synth.Normalize(b);
            Add(SoundId.MineBreak, b);
        }

        // Gem deposit plop + coin ding. Callers pitch it up for consecutive deposits.
        {
            float[] b = Synth.Buffer(0.38);
            Synth.Tone(b, 0, 0.12, Wave.Sine, 500, 900, 0.3f, pitchTau: 0.03, attack: 0.001f, decay: 0.03f);
            Synth.Fm(b, 0.015, 0.3, 0.7f, 1318.5, 2.0, 1.1, 0.05, 0.04, attack: 0.001f, decay: 0.12f);
            Synth.Fm(b, 0.03, 0.28, 0.35f, 1975.5, 2.0, 1.0, 0.05, 0.04, attack: 0.001f, decay: 0.1f);
            Synth.Noise(b, 0, 0.05, 0.3f, NoiseFilter.HighPass, 3000, 3000, 0.01, q: 0.9f, attack: 0.0008f, decay: 0.006f, seed: 83);
            Synth.Echo(b, 0.07, 0.14f, 0.25f, 2);
            Synth.Normalize(b);
            Add(SoundId.Deposit, b);
        }

        Add(SoundId.BuyPawn, BuyOk(2, 0.6));
        Add(SoundId.BuyKnight, BuyOk(3, 0.66));
        Add(SoundId.BuyBishop, BuyOk(4, 0.72));
        Add(SoundId.BuyRook, BuyOk(5, 0.78));
        Add(SoundId.BuyQueen, BuyOk(6, 0.9));
    }

    private static float[] BuyOk(int noteCount, double totalSeconds)
    {
        float[] b = Synth.Buffer(totalSeconds);
        Synth.Fm(b, 0, 0.26, 0.42f, 2093.0, 2.7, 1.4, 0.05, 0.03, attack: 0.001f, decay: 0.05f);
        Synth.Noise(b, 0, 0.05, 0.35f, NoiseFilter.HighPass, 4200, 4200, 0.01, q: 0.9f, attack: 0.0008f, decay: 0.006f, seed: 85);
        double[] notes = { 523.25, 587.33, 659.25, 783.99, 880.0, 1046.5 };
        double spacing = 0.048;
        for (int i = 0; i < noteCount; i++)
        {
            double t = 0.02 + i * spacing;
            double f = notes[i];
            Synth.Fm(b, t, 0.55, 0.55f, f, 2.0, 1.1, 0.05, 0.05, attack: 0.002f, decay: 0.14f + i * 0.015f);
            Synth.Tone(b, t, 0.5, Wave.Triangle, f, f, 0.3f, attack: 0.003f, decay: 0.09f);
        }

        Synth.Echo(b, 0.085, (float)(0.10 + noteCount * 0.015), 0.3f, 2);
        Synth.Normalize(b);
        return b;
    }

    // ------------------------------------------------------------------ first-person player

    private void BuildPlayer()
    {
        Add(SoundId.FootstepStone,
            FootstepStone(301, 1.0f), FootstepStone(311, 0.94f), FootstepStone(321, 1.06f));
        Add(SoundId.FootstepGrass,
            FootstepGrass(331, 1.0f), FootstepGrass(341, 0.94f), FootstepGrass(351, 1.07f));
        Add(SoundId.FootstepMineral,
            FootstepMineral(361, 1.0f), FootstepMineral(371, 0.95f), FootstepMineral(381, 1.06f));

        // Jump: soft air whoosh + cloth swish.
        {
            float[] b = Synth.Buffer(0.22);
            Synth.Noise(b, 0, 0.18, 0.55f, NoiseFilter.BandPass, 500, 1500, 0.05, q: 0.8f, attack: 0.02f, decay: 0.065f, seed: 91);
            Synth.Tone(b, 0, 0.15, Wave.Triangle, 260, 430, 0.28f, pitchTau: 0.05, attack: 0.012f, decay: 0.06f);
            Synth.Normalize(b);
            Add(SoundId.Jump, b);
        }

        // Landing: soft low thud + scuff; callers scale gain with fall speed.
        {
            float[] b = Synth.Buffer(0.28);
            Synth.Tone(b, 0, 0.22, Wave.Sine, 125, 55, 0.9f, pitchTau: 0.03, attack: 0.001f, decay: 0.07f);
            Synth.Noise(b, 0, 0.18, 0.5f, NoiseFilter.LowPass, 650, 350, 0.04, q: 0.85f, attack: 0.001f, decay: 0.03f, seed: 95);
            Synth.Noise(b, 0, 0.08, 0.18f, NoiseFilter.HighPass, 2500, 2200, 0.02, q: 0.8f, attack: 0.001f, decay: 0.02f, seed: 96);
            Synth.Normalize(b);
            Add(SoundId.Land, b);
        }
    }

    private static float[] FootstepStone(uint seed, float pitchMul)
    {
        float[] b = Synth.Buffer(0.11);
        Synth.Noise(b, 0, 0.075, 0.5f, NoiseFilter.LowPass, 1300 * pitchMul, 900 * pitchMul, 0.02, q: 0.9f, attack: 0.001f, decay: 0.014f, seed: seed);
        Synth.Noise(b, 0, 0.05, 0.22f, NoiseFilter.BandPass, 2200 * pitchMul, 1800 * pitchMul, 0.015, q: 1.2f, attack: 0.0008f, decay: 0.007f, seed: seed + 1);
        Synth.Tone(b, 0, 0.09, Wave.Triangle, 190 * pitchMul, 150 * pitchMul, 0.45f, pitchTau: 0.012, attack: 0.001f, decay: 0.022f);
        Synth.Normalize(b);
        return b;
    }

    private static float[] FootstepGrass(uint seed, float pitchMul)
    {
        float[] b = Synth.Buffer(0.13);
        Synth.Noise(b, 0, 0.1, 0.75f, NoiseFilter.BandPass, 1100 * pitchMul, 800, 0.03, q: 0.6f, attack: 0.008f, decay: 0.032f, seed: seed);
        Synth.Noise(b, 0, 0.07, 0.22f, NoiseFilter.HighPass, 2600, 2400, 0.02, q: 0.7f, attack: 0.004f, decay: 0.018f, seed: seed + 1);
        Synth.Tone(b, 0, 0.08, Wave.Triangle, 140 * pitchMul, 110 * pitchMul, 0.25f, pitchTau: 0.015, attack: 0.003f, decay: 0.022f);
        Synth.Normalize(b);
        return b;
    }

    private static float[] FootstepMineral(uint seed, float pitchMul)
    {
        float[] b = Synth.Buffer(0.14);
        Synth.Noise(b, 0, 0.075, 0.45f, NoiseFilter.LowPass, 1500 * pitchMul, 1100 * pitchMul, 0.02, q: 0.9f, attack: 0.001f, decay: 0.013f, seed: seed);
        Synth.Noise(b, 0, 0.06, 0.35f, NoiseFilter.BandPass, 3000 * pitchMul, 2400 * pitchMul, 0.02, q: 1.3f, attack: 0.0008f, decay: 0.012f, seed: seed + 1);
        Synth.Tone(b, 0, 0.08, Wave.Triangle, 190 * pitchMul, 150 * pitchMul, 0.4f, pitchTau: 0.012, attack: 0.001f, decay: 0.02f);
        Synth.Fm(b, 0, 0.12, 0.16f, 2093.0, 2.0, 0.8, 0.05, 0.02, attack: 0.001f, decay: 0.04f);
        Synth.Normalize(b);
        return b;
    }

    // ------------------------------------------------------------------ match flow

    private void BuildMatchFlow()
    {
        // Countdown tick (callers pitch it up for 3-2-1).
        {
            float[] b = Synth.Buffer(0.26);
            Synth.Tone(b, 0, 0.22, Wave.Triangle, 440, 440, 0.55f, attack: 0.002f, decay: 0.07f);
            Synth.Fm(b, 0, 0.25, 0.55f, 440, 2.0, 0.9, 0.05, 0.05, attack: 0.001f, decay: 0.09f);
            Synth.Noise(b, 0, 0.05, 0.3f, NoiseFilter.LowPass, 1800, 1200, 0.015, q: 0.9f, attack: 0.001f, decay: 0.01f, seed: 101);
            Synth.Normalize(b);
            Add(SoundId.CountdownTick, b);
        }

        // GO: bold horn chord swell.
        {
            float[] b = Synth.Buffer(1.0);
            double[] chord = { 65.41, 130.81, 261.63, 329.63, 392.0, 523.25 };
            foreach (double f in chord)
            {
                float low = (float)(f < 100 ? 0.55 : (f < 200 ? 0.45 : 0.38));
                Synth.Tone(b, 0, 0.8, Wave.Saw, f * 0.98, f, 0.2f, pitchTau: 0.06, attack: 0.035f, decay: 0.28f);
                Synth.Tone(b, 0, 0.82, Wave.Triangle, f * 0.98, f, low, pitchTau: 0.06, attack: 0.035f, decay: 0.32f);
            }

            Synth.Noise(b, 0, 0.3, 0.3f, NoiseFilter.HighPass, 800, 5000, 0.12, q: 0.8f, attack: 0.08f, decay: 0.1f, seed: 105);
            Synth.Fm(b, 0.02, 0.75, 0.35f, 1046.5, 2.0, 1.4, 0.05, 0.05, attack: 0.004f, decay: 0.25f);
            Synth.Echo(b, 0.14, 0.15f, 0.3f, 2);
            Synth.Normalize(b);
            Add(SoundId.Go, b);
        }

        // Win: bell + triangle fanfare arpeggio with sparkle tail.
        {
            float[] b = Synth.Buffer(2.0);
            double[] arp = { 523.25, 659.25, 783.99, 1046.5, 1318.5 };
            for (int i = 0; i < arp.Length; i++)
            {
                double t = i * 0.105;
                Synth.Fm(b, t, 0.95, 0.55f, arp[i], 2.0, 1.5, 0.05, 0.06, attack: 0.002f, decay: 0.3f);
                Synth.Tone(b, t, 0.85, Wave.Triangle, arp[i], arp[i], 0.32f, attack: 0.003f, decay: 0.18f);
            }

            double[] chord = { 523.25, 659.25, 783.99, 1046.5, 1318.5 };
            for (int i = 0; i < chord.Length; i++)
            {
                Synth.Fm(b, 0.58, 1.0, 0.34f, chord[i], 2.0, 1.3, 0.05, 0.07, attack: 0.004f, decay: 0.45f);
                Synth.Tone(b, 0.58, 0.95, Wave.Triangle, chord[i], chord[i], 0.22f, attack: 0.005f, decay: 0.32f);
            }

            Synth.Tone(b, 0.58, 0.95, Wave.Triangle, 261.63, 261.63, 0.35f, attack: 0.005f, decay: 0.4f);
            Synth.Noise(b, 0.45, 1.05, 0.22f, NoiseFilter.HighPass, 5000, 7000, 0.2, q: 0.8f, attack: 0.15f, decay: 0.35f, seed: 111);
            Synth.Echo(b, 0.16, 0.24f, 0.35f, 3);
            Synth.Normalize(b);
            Add(SoundId.Win, b);
        }

        // Lose: descending four-note filtered saw "womp womp".
        {
            float[] b = Synth.Buffer(2.0);
            (double T, double Dur, double F, float Gain, double Vib)[] notes =
            {
                (0.0, 0.3, 246.94, 0.8f, 0.0),
                (0.32, 0.3, 220.0, 0.8f, 0.0),
                (0.64, 0.32, 196.0, 0.85f, 0.0),
                (0.98, 0.8, 164.81, 0.9f, 0.022),
            };
            foreach (var n in notes)
            {
                Synth.Tone(b, n.T, n.Dur, Wave.Saw, n.F, n.F * 0.97, 0.26f, pitchTau: 0, attack: 0.025f, decay: (float)(n.Dur * 0.75), vibHz: 5.5, vibDepth: n.Vib, vibDelay: 0.12);
                Synth.Tone(b, n.T, n.Dur, Wave.Triangle, n.F, n.F * 0.97, 0.62f, pitchTau: 0, attack: 0.025f, decay: (float)(n.Dur * 0.78), vibHz: 5.5, vibDepth: n.Vib, vibDelay: 0.12);
                Synth.Tone(b, n.T, n.Dur, Wave.Pulse, n.F, n.F * 0.97, 0.16f, pitchTau: 0, attack: 0.03f, decay: (float)(n.Dur * 0.6), duty: 0.38, vibHz: 5.5, vibDepth: n.Vib, vibDelay: 0.12);
                Synth.Tone(b, n.T, n.Dur, Wave.Sine, n.F * 0.5, n.F * 0.485, n.Gain * 0.3f, pitchTau: 0, attack: 0.02f, decay: (float)(n.Dur * 0.7));
            }

            Synth.Noise(b, 0.98, 0.7, 0.06f, NoiseFilter.LowPass, 500, 300, 0.1, q: 0.8f, attack: 0.05f, decay: 0.3f, seed: 115);
            Synth.Echo(b, 0.13, 0.14f, 0.28f, 2);
            Synth.Normalize(b);
            Add(SoundId.Lose, b);
        }

        // Soft low two-note chime for waiting / countdown cancelled.
        {
            float[] b = Synth.Buffer(0.85);
            Synth.Tone(b, 0, 0.4, Wave.Triangle, 392, 392, 0.35f, attack: 0.01f, decay: 0.18f);
            Synth.Fm(b, 0, 0.45, 0.55f, 392, 2.0, 1.0, 0.05, 0.05, attack: 0.004f, decay: 0.18f);
            Synth.Tone(b, 0.12, 0.45, Wave.Triangle, 523.25, 523.25, 0.35f, attack: 0.01f, decay: 0.2f);
            Synth.Fm(b, 0.12, 0.5, 0.55f, 523.25, 2.0, 1.0, 0.05, 0.05, attack: 0.004f, decay: 0.22f);
            Synth.Echo(b, 0.1, 0.15f, 0.3f, 2);
            Synth.Normalize(b);
            Add(SoundId.WaitChime, b);
        }
    }
}
