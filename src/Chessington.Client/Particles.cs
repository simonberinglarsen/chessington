using System.Numerics;
using Chessington.Core;

namespace Chessington.Client;

internal enum ParticleKind : byte
{
    Spark = 0,
    Smoke = 1,
    Debris = 2,
    Ring = 3,
    Streak = 4,
    Mote = 5,
}

internal struct Particle
{
    public Vector3 Position;
    public Vector3 Velocity;
    public float Life;
    public float MaxLife;
    public float Size;
    public float EndSize;
    public Vector4 ColorStart;
    public Vector4 ColorEnd;
    public float Gravity;
    public float Drag;
    public ParticleKind Kind;
    public float Rotation;
    public float RotRate;
    /// <summary>Floor height for bounce; negative disables bouncing.</summary>
    public float Bounce;
}

/// <summary>
/// Client-side visual effects: ambient dust motes, pawn footsteps and mining chips,
/// mineral extraction bursts, slide/hop dust, knight landings, purchases, deposits and
/// capture explosions (shockwave rings, debris cubes, sparks and smoke).
/// </summary>
internal sealed class ParticleSystem
{
    private const int MaxParticles = 2600;
    private const int TargetMotes = 34;

    private struct PieceTrack
    {
        public bool Moving;
        public bool Hopping;
        public bool Stepping;
        public PawnState State;
    }

    private readonly List<Particle> _particles = new();
    private readonly Random _rng = new(9137);
    private readonly int[,] _lastMinerals = new int[BoardGeometry.FloorSize, BoardGeometry.FloorSize];
    private readonly Dictionary<int, PieceTrack> _pieceTracks = new();
    private bool _initialized;
    private float _miningEmitCarry;
    private float _mineralGlowCarry;

    public IReadOnlyList<Particle> Particles => _particles;
    public int Count => _particles.Count;

    public void Reset()
    {
        _particles.Clear();
        _pieceTracks.Clear();
        _initialized = false;
        _miningEmitCarry = 0f;
        _mineralGlowCarry = 0f;
    }

    public void Update(float dt)
    {
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            Particle p = _particles[i];
            p.Life -= dt;
            if (p.Life <= 0f)
            {
                _particles.RemoveAt(i);
                continue;
            }

            p.Velocity.Y -= p.Gravity * dt;
            p.Velocity *= MathF.Max(0f, 1f - p.Drag * dt);
            p.Position += p.Velocity * dt;
            p.Rotation += p.RotRate * dt;

            if (p.Bounce >= 0f && p.Position.Y < p.Bounce && p.Velocity.Y < 0f)
            {
                p.Position.Y = p.Bounce;
                p.Velocity.Y = -p.Velocity.Y * 0.32f;
                p.Velocity.X *= 0.62f;
                p.Velocity.Z *= 0.62f;
                p.RotRate *= 0.5f;
                if (MathF.Abs(p.Velocity.Y) < 0.35f)
                    p.Velocity.Y = 0f;
            }

            _particles[i] = p;
        }

        // Gentle ambient dust motes drifting through the sunlit arena.
        int motes = 0;
        for (int i = 0; i < _particles.Count; i++)
        {
            if (_particles[i].Kind == ParticleKind.Mote)
                motes++;
        }

        if (motes < TargetMotes && _rng.NextDouble() < dt * 14.0)
        {
            Vector3 pos = new(Range(-2f, 16f), Range(0.5f, 4.2f), Range(-2f, 16f));
            float life = Range(5f, 10f);
            float warm = Range(0.75f, 1f);
            Spawn(new Particle
            {
                Position = pos,
                Velocity = new Vector3(Range(-0.12f, 0.12f), Range(-0.02f, 0.06f), Range(-0.12f, 0.12f)),
                Life = life,
                MaxLife = life,
                Size = Range(0.010f, 0.024f),
                EndSize = 0.03f,
                ColorStart = new Vector4(1.0f, 0.97f, warm * 0.85f, 0.36f),
                ColorEnd = new Vector4(1.0f, 0.95f, 0.8f, 0f),
                Gravity = 0f,
                Drag = 0.4f,
                Kind = ParticleKind.Mote,
                Bounce = -1f,
            });
        }
    }

    /// <summary>Watches the mirror world and emits effects for every visible game event.</summary>
    public void TrackWorld(World world, float dt)
    {
        if (!_initialized)
        {
            for (int z = 0; z < BoardGeometry.FloorSize; z++)
            {
                for (int x = 0; x < BoardGeometry.FloorSize; x++)
                    _lastMinerals[x, z] = world.MineralsAt(x, z);
            }

            foreach (Piece piece in world.Pieces)
            {
                _pieceTracks[piece.Id] = new PieceTrack
                {
                    Moving = piece.IsMoving,
                    Hopping = piece.IsMoving && piece.MoveArcHeight > 0.01f,
                    Stepping = piece.IsStepping,
                    State = piece.State,
                };
            }

            _initialized = true;
        }

        // Mineral extraction bursts (height drop by one stage).
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int now = world.MineralsAt(x, z);
                if (now < _lastMinerals[x, z])
                    EmitMineralBurst(x, z, Rules.MineralHeight(_lastMinerals[x, z]), now);
                _lastMinerals[x, z] = now;
            }
        }

        // Per-piece transitions: movement start/stop, hops, purchases, deposits, pawn steps.
        for (int i = 0; i < world.Pieces.Count; i++)
        {
            Piece piece = world.Pieces[i];
            bool hopping = piece.IsMoving && piece.MoveArcHeight > 0.01f;
            float px = piece.RenderX + 0.5f;
            float pz = piece.RenderZ + 0.5f;
            float py = WorldQuery.PieceBaseHeight(world, piece) + piece.RenderYOffset;

            if (!_pieceTracks.TryGetValue(piece.Id, out PieceTrack prev))
            {
                // Newly spawned piece: purchase effect.
                EmitBuyBurst(px, py, pz, piece.Team, piece.Kind);
                _pieceTracks[piece.Id] = new PieceTrack
                {
                    Moving = piece.IsMoving,
                    Hopping = hopping,
                    Stepping = piece.IsStepping,
                    State = piece.State,
                };
                continue;
            }

            if (piece.IsMoving && !prev.Moving)
            {
                if (hopping)
                    EmitHopLaunch(px, py, pz, piece.Team);
                else
                    EmitSlideLaunch(px, py, pz, piece.Team, piece.Kind);
            }
            else if (piece.IsMoving && prev.Moving)
            {
                // Continuous trail while travelling.
                if (hopping && _rng.NextDouble() < dt * 70.0)
                    EmitHopTrail(px, py, pz, piece.Team);
                else if (!hopping && _rng.NextDouble() < dt * 55.0)
                    EmitSlideTrail(px, py, pz, piece.Kind, piece.Team);
            }
            else if (!piece.IsMoving && prev.Moving)
            {
                if (prev.Hopping)
                    EmitHopLanding(px, py, pz, piece.Kind);
                else
                    EmitSlideStop(px, py, pz);
            }

            if (piece.Kind == PieceKind.Pawn)
            {
                if (piece.IsStepping && !prev.Stepping && _rng.NextDouble() < 0.65)
                    EmitPawnStep(px, py, pz);

                // Returning home: when the pawn reaches its home tile it deposits a mineral.
                if (prev.State == PawnState.ToHome && piece.State != PawnState.ToHome
                    && piece.X == piece.HomeX && piece.Z == piece.HomeZ)
                {
                    EmitDeposit(piece.HomeX + 0.5f, py, piece.HomeZ + 0.5f, piece.Team);
                }
            }

            _pieceTracks[piece.Id] = new PieceTrack
            {
                Moving = piece.IsMoving,
                Hopping = hopping,
                Stepping = piece.IsStepping,
                State = piece.State,
            };
        }

        // Drop stale tracks for removed pieces (captured pieces are handled by EmitCapture).
        if (_pieceTracks.Count > world.Pieces.Count)
        {
            var alive = new HashSet<int>();
            foreach (Piece piece in world.Pieces)
                alive.Add(piece.Id);
            var stale = new List<int>();
            foreach (int id in _pieceTracks.Keys)
            {
                if (!alive.Contains(id))
                    stale.Add(id);
            }
            foreach (int id in stale)
                _pieceTracks.Remove(id);
        }

        // Glowing ore ambience: soft cyan halos hugging the patches and slowly rising glints.
        int mineralTiles = 0;
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                if (world.MineralsAt(x, z) > 0)
                    mineralTiles++;
            }
        }

        if (mineralTiles > 0)
        {
            _mineralGlowCarry += dt * mineralTiles * 2.2f;
            while (_mineralGlowCarry >= 1f)
            {
                _mineralGlowCarry -= 1f;
                if (PickMineralTile(world, out int gx, out int gz, out int gm))
                    EmitMineralGlint(gx, gz, gm);
            }

            if (_rng.NextDouble() < dt * mineralTiles * 0.65)
            {
                if (PickMineralTile(world, out int hx, out int hz, out int hm))
                    EmitMineralHalo(hx, hz, hm);
            }
        }
        else
        {
            _mineralGlowCarry = 0f;
        }

        // Mining chips while pawns work a patch.
        Piece? miningPawn = null;
        int miningCount = 0;
        foreach (Piece piece in world.Pieces)
        {
            if (piece.Kind == PieceKind.Pawn && piece.State == PawnState.Mining)
            {
                miningCount++;
                miningPawn = piece;
            }
        }

        if (miningCount == 0 || miningPawn is null)
        {
            _miningEmitCarry = 0f;
            return;
        }

        _miningEmitCarry += miningCount * 38f * dt;
        while (_miningEmitCarry >= 1f)
        {
            _miningEmitCarry -= 1f;
            int height = Math.Max(1, world.MineralsAt(miningPawn.TargetX, miningPawn.TargetZ));
            EmitMiningChip(miningPawn.TargetX, miningPawn.TargetZ, height);
        }
    }

    // ------------------------------------------------------------------ public event effects

    /// <summary>Shockwave rings, debris chunks, sparks and smoke when a piece is captured.</summary>
    public void EmitCapture(float cx, float cy, float cz, Team capturedTeam, PieceKind kind = PieceKind.Pawn)
    {
        Vector4 accent = capturedTeam == Team.Black
            ? new Vector4(1.0f, 0.45f, 0.40f, 1f)
            : new Vector4(0.50f, 0.80f, 1.0f, 1f);

        float scale = kind switch
        {
            PieceKind.Pawn => 1.0f,
            PieceKind.Knight => 1.3f,
            PieceKind.Bishop => 1.35f,
            PieceKind.Rook => 1.6f,
            PieceKind.Queen => 2.15f,
            _ => 1.0f,
        };

        // Expanding ground shockwave (double ring for big pieces).
        float groundY = 0.035f;
        SpawnRing(cx, groundY, cz, 0.25f, 1.9f * scale, 0.55f, new Vector4(1f, 0.95f, 0.85f, 0.55f));
        if (scale > 1.2f)
            SpawnRing(cx, groundY + 0.01f, cz, 0.15f, 2.8f * scale, 0.75f, new Vector4(accent.X, accent.Y, accent.Z, 0.40f));
        if (kind == PieceKind.Queen)
            SpawnRing(cx, groundY + 0.02f, cz, 0.4f, 4.2f, 1.0f, new Vector4(1f, 0.86f, 0.45f, 0.32f));

        // Horizontal ring of streaks / sparks.
        int ring = (int)(16 * scale);
        for (int i = 0; i < ring; i++)
        {
            float a = (float)i / ring * MathF.Tau + Range(-0.12f, 0.12f);
            float speed = Range(1.8f, 3.4f) * (0.8f + 0.35f * scale);
            Vector3 vel = new(MathF.Cos(a) * speed, Range(0.4f, 1.4f), MathF.Sin(a) * speed);
            Vector4 color = Pick(new[] { new Vector4(1.3f, 1.3f, 1.3f, 1f), new Vector4(1.4f, 1.15f, 0.45f, 1f), accent });
            if (i % 3 == 0)
                SpawnStreak(new Vector3(cx + MathF.Cos(a) * 0.12f, cy + Range(-0.1f, 0.25f), cz + MathF.Sin(a) * 0.12f),
                    vel, Range(0.18f, 0.34f), Range(0.035f, 0.06f), color, 0.35f, 1.6f);
            else
                SpawnSpark(new Vector3(cx + MathF.Cos(a) * 0.12f, cy + Range(-0.1f, 0.25f), cz + MathF.Sin(a) * 0.12f),
                    vel, Range(0.45f, 0.8f), Range(0.07f, 0.12f), color, 0.6f, 2.0f);
        }

        // Upward fizz of bright sparks.
        int fizz = (int)(20 * scale);
        for (int i = 0; i < fizz; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.5f, 2.4f);
            SpawnSpark(
                new Vector3(cx + Range(-0.22f, 0.22f), cy + Range(-0.15f, 0.35f), cz + Range(-0.22f, 0.22f)),
                new Vector3(MathF.Cos(a) * sp, Range(1.6f, 3.8f), MathF.Sin(a) * sp),
                Range(0.45f, 0.95f), Range(0.055f, 0.1f),
                Pick(new[] { new Vector4(1.3f, 1.3f, 1.3f, 1f), new Vector4(1.4f, 1.2f, 0.5f, 1f), accent }),
                4.5f, 1.2f);
        }

        // A vertical column of light streaks for the big pieces.
        if (scale > 1.2f)
        {
            int columns = (int)(5 * scale);
            for (int i = 0; i < columns; i++)
            {
                float a = Range(0f, MathF.Tau);
                float r = Range(0.05f, 0.28f);
                SpawnStreak(new Vector3(cx + MathF.Cos(a) * r, cy - 0.1f, cz + MathF.Sin(a) * r),
                    new Vector3(Range(-0.25f, 0.25f), Range(3.2f, 5.5f), Range(-0.25f, 0.25f)),
                    Range(0.55f, 0.95f), Range(0.05f, 0.085f),
                    new Vector4(1.4f, 1.25f, 0.7f, 0.85f), -1.5f, 1.4f);
            }
        }

        // Voxel debris chunks of the captured piece's material.
        int debris = (int)(12 * scale);
        for (int i = 0; i < debris; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(1.0f, 3.0f);
            Vector4 chunk = capturedTeam == Team.Black
                ? new Vector4(0.34f, 0.35f, 0.44f, 1f)
                : new Vector4(0.88f, 0.88f, 0.90f, 1f);
            Spawn(new Particle
            {
                Position = new Vector3(cx + Range(-0.22f, 0.22f), cy + Range(0.0f, 0.5f), cz + Range(-0.22f, 0.22f)),
                Velocity = new Vector3(MathF.Cos(a) * sp, Range(2.0f, 4.4f), MathF.Sin(a) * sp),
                Life = Range(0.7f, 1.25f),
                MaxLife = 1.25f,
                Size = Range(0.045f, 0.095f),
                EndSize = 0.03f,
                ColorStart = chunk,
                ColorEnd = new Vector4(chunk.X, chunk.Y, chunk.Z, 0f),
                Gravity = 10.5f,
                Drag = 0.4f,
                Kind = ParticleKind.Debris,
                Rotation = Range(0f, MathF.Tau),
                RotRate = Range(-9f, 9f),
                Bounce = 0.045f,
            });
        }

        // Lingering grey dust puffs.
        int puffs = (int)(9 * scale);
        for (int i = 0; i < puffs; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.35f, 1.25f);
            SpawnSmoke(
                new Vector3(cx + Range(-0.3f, 0.3f), cy + Range(-0.1f, 0.3f), cz + Range(-0.3f, 0.3f)),
                new Vector3(MathF.Cos(a) * sp, Range(0.3f, 1.0f), MathF.Sin(a) * sp),
                Range(0.7f, 1.25f), Range(0.16f, 0.26f), Range(0.45f, 0.7f),
                new Vector4(0.74f, 0.75f, 0.78f, 0.55f), 0.35f, 2.0f);
        }
    }

    /// <summary>Gem sparkles rising from a pawn that just delivered a mineral home.</summary>
    public void EmitDeposit(float cx, float cy, float cz, Team team)
    {
        Vector4 accent = team == Team.Black
            ? new Vector4(1.0f, 0.55f, 0.45f, 1f)
            : new Vector4(0.55f, 0.88f, 1.0f, 1f);

        SpawnRing(cx, 0.04f, cz, 0.12f, 0.95f, 0.45f, new Vector4(0.65f, 0.98f, 1.0f, 0.85f));
        for (int i = 0; i < 12; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.15f, 0.6f);
            SpawnSpark(
                new Vector3(cx + Range(-0.2f, 0.2f), cy + Range(0.25f, 0.75f), cz + Range(-0.2f, 0.2f)),
                new Vector3(MathF.Cos(a) * sp, Range(1.1f, 2.5f), MathF.Sin(a) * sp),
                Range(0.45f, 0.8f), Range(0.05f, 0.085f),
                Pick(new[] { new Vector4(1.2f, 1.5f, 1.5f, 1f), new Vector4(1.4f, 1.3f, 0.65f, 1f), accent }),
                1.2f, 1.0f);
        }
    }

    /// <summary>Dev preview (--fx): sample of slide, hop landing and purchase effects on the board.</summary>
    public void EmitMoveShowcase()
    {
        EmitBuyBurst(3.5f, 0.05f, 10.2f, Team.White, PieceKind.Bishop);
        EmitSlideLaunch(4.5f, 0.05f, 10.2f, Team.White, PieceKind.Rook);
        EmitSlideTrail(5.0f, 0.05f, 10.2f, PieceKind.Rook, Team.White);
        EmitSlideTrail(5.4f, 0.05f, 10.2f, PieceKind.Rook, Team.White);
        EmitSlideStop(5.9f, 0.05f, 10.2f);
        EmitHopLanding(9.5f, 0.05f, 10.2f, PieceKind.Knight);
    }

    /// <summary>Flat ring pulse on the board (countdown ticks and the GO! flash).</summary>
    public void EmitBoardPulse(float cx, float y, float cz, Vector4 color, float maxRadius, float life = 0.75f)
    {
        SpawnRing(cx, y, cz, 0.25f, maxRadius, life, color);
    }

    /// <summary>Radial burst of sparks and dust at the centre of the board (GO!).</summary>
    public void EmitGoBurst(float cx, float y, float cz)
    {
        SpawnRing(cx, y, cz, 0.3f, 8.5f, 0.9f, new Vector4(0.65f, 1.0f, 0.72f, 0.75f));
        SpawnRing(cx, y + 0.01f, cz, 0.2f, 5.5f, 0.65f, new Vector4(1.4f, 1.3f, 0.7f, 0.7f));
        for (int i = 0; i < 42; i++)
        {
            float a = Range(0f, MathF.Tau);
            float r = Range(0.4f, 5.0f);
            SpawnSpark(
                new Vector3(cx + MathF.Cos(a) * r, y + Range(0.05f, 0.25f), cz + MathF.Sin(a) * r),
                new Vector3(MathF.Cos(a) * Range(0.3f, 1.0f), Range(1.2f, 3.2f), MathF.Sin(a) * Range(0.3f, 1.0f)),
                Range(0.5f, 0.9f), Range(0.05f, 0.09f),
                Pick(new[] { new Vector4(1.2f, 1.4f, 1.3f, 1f), new Vector4(1.4f, 1.3f, 0.65f, 1f), new Vector4(0.6f, 1.0f, 0.7f, 1f) }),
                2.2f, 1.2f);
        }
    }

    // ------------------------------------------------------------------ movement effects

    private void EmitSlidesLaunchCore(float x, float y, float z, Team team, PieceKind kind, float strength)
    {
        SpawnRing(x, 0.04f, z, 0.3f, 1.05f * strength, 0.35f, new Vector4(1f, 0.94f, 0.82f, 0.55f));
        int puffs = (int)(5 * strength);
        for (int i = 0; i < puffs; i++)
        {
            float a = (float)i / puffs * MathF.Tau + Range(-0.3f, 0.3f);
            SpawnSmoke(
                new Vector3(x + MathF.Cos(a) * 0.28f, y + 0.05f, z + MathF.Sin(a) * 0.28f),
                new Vector3(MathF.Cos(a) * Range(0.5f, 1.2f), Range(0.25f, 0.7f), MathF.Sin(a) * Range(0.5f, 1.2f)),
                Range(0.45f, 0.8f), Range(0.14f, 0.22f), Range(0.32f, 0.5f),
                new Vector4(0.80f, 0.76f, 0.68f, 0.45f), 0.25f, 2.2f);
        }

        Vector4 accent = TeamAccent(team);
        if (kind == PieceKind.Bishop || kind == PieceKind.Queen)
        {
            int sparks = kind == PieceKind.Queen ? 10 : 6;
            for (int i = 0; i < sparks; i++)
            {
                float a = Range(0f, MathF.Tau);
                SpawnSpark(
                    new Vector3(x + MathF.Cos(a) * 0.25f, y + Range(0.1f, 0.9f), z + MathF.Sin(a) * 0.25f),
                    new Vector3(MathF.Cos(a) * Range(0.4f, 1.0f), Range(0.6f, 1.8f), MathF.Sin(a) * Range(0.4f, 1.0f)),
                    Range(0.35f, 0.65f), Range(0.045f, 0.075f),
                    kind == PieceKind.Queen ? new Vector4(1.4f, 1.2f, 0.6f, 1f) : accent,
                    1.2f, 1.6f);
            }
        }
    }

    private void EmitSlideLaunch(float x, float y, float z, Team team, PieceKind kind)
    {
        EmitSlidesLaunchCore(x, y, z, team, kind, kind == PieceKind.Rook ? 1.35f : 1.0f);
    }

    private void EmitSlideTrail(float x, float y, float z, PieceKind kind, Team team)
    {
        float h = 0.05f + Range(0f, 0.15f);
        SpawnSmoke(
            new Vector3(x + Range(-0.16f, 0.16f), y + h, z + Range(-0.16f, 0.16f)),
            new Vector3(Range(-0.25f, 0.25f), Range(0.2f, 0.65f), Range(-0.25f, 0.25f)),
            Range(0.35f, 0.65f), Range(0.1f, 0.16f), Range(0.24f, 0.38f),
            new Vector4(0.84f, 0.80f, 0.72f, 0.4f), 0.1f, 2.5f);

        if (kind == PieceKind.Bishop || kind == PieceKind.Queen)
        {
            SpawnSpark(
                new Vector3(x + Range(-0.14f, 0.14f), y + Range(0.1f, 0.8f), z + Range(-0.14f, 0.14f)),
                new Vector3(Range(-0.3f, 0.3f), Range(0.1f, 0.8f), Range(-0.3f, 0.3f)),
                Range(0.25f, 0.5f), Range(0.035f, 0.06f),
                kind == PieceKind.Queen ? new Vector4(1.3f, 1.1f, 0.55f, 0.9f) : TeamAccent(team) * 0.9f,
                0.4f, 1.4f);
        }
    }

    private void EmitSlideStop(float x, float y, float z)
    {
        SpawnRing(x, 0.04f, z, 0.25f, 0.85f, 0.3f, new Vector4(1f, 0.95f, 0.85f, 0.4f));
        for (int i = 0; i < 4; i++)
        {
            float a = Range(0f, MathF.Tau);
            SpawnSmoke(
                new Vector3(x + MathF.Cos(a) * 0.2f, y + 0.06f, z + MathF.Sin(a) * 0.2f),
                new Vector3(MathF.Cos(a) * Range(0.4f, 0.9f), Range(0.2f, 0.55f), MathF.Sin(a) * Range(0.4f, 0.9f)),
                Range(0.4f, 0.65f), Range(0.12f, 0.18f), Range(0.28f, 0.42f),
                new Vector4(0.82f, 0.78f, 0.70f, 0.4f), 0.2f, 2.4f);
        }
    }

    private void EmitHopLaunch(float x, float y, float z, Team team)
    {
        EmitSlidesLaunchCore(x, y, z, team, PieceKind.Knight, 1.15f);
    }

    private void EmitHopTrail(float x, float y, float z, Team team)
    {
        SpawnSpark(
            new Vector3(x + Range(-0.18f, 0.18f), y + Range(0.15f, 1.0f), z + Range(-0.18f, 0.18f)),
            new Vector3(Range(-0.35f, 0.35f), Range(-0.2f, 0.6f), Range(-0.35f, 0.35f)),
            Range(0.25f, 0.45f), Range(0.035f, 0.065f),
            Pick(new[] { new Vector4(1.3f, 1.25f, 0.9f, 0.95f), TeamAccent(team) * 0.95f }),
            0.2f, 1.5f);
    }

    private void EmitHopLanding(float x, float y, float z, PieceKind kind)
    {
        float scale = kind == PieceKind.Knight ? 1.0f : 1.15f;
        SpawnRing(x, 0.04f, z, 0.2f, 1.45f * scale, 0.42f, new Vector4(1f, 0.95f, 0.82f, 0.65f));
        for (int i = 0; i < 10; i++)
        {
            float a = (float)i / 10 * MathF.Tau + Range(-0.2f, 0.2f);
            float sp = Range(0.7f, 1.8f) * scale;
            SpawnSmoke(
                new Vector3(x + MathF.Cos(a) * 0.22f, y + 0.05f, z + MathF.Sin(a) * 0.22f),
                new Vector3(MathF.Cos(a) * sp, Range(0.35f, 0.95f), MathF.Sin(a) * sp),
                Range(0.5f, 0.9f), Range(0.15f, 0.24f), Range(0.38f, 0.62f),
                new Vector4(0.82f, 0.78f, 0.70f, 0.5f), 0.2f, 2.0f);
        }

        for (int i = 0; i < 7; i++)
        {
            float a = (float)i / 7 * MathF.Tau + Range(-0.3f, 0.3f);
            float sp = Range(1.2f, 2.6f);
            SpawnSpark(new Vector3(x, y + 0.08f, z),
                new Vector3(MathF.Cos(a) * sp, Range(0.8f, 1.8f), MathF.Sin(a) * sp),
                Range(0.3f, 0.55f), Range(0.045f, 0.075f),
                new Vector4(1.25f, 1.15f, 0.8f, 0.9f), 3.2f, 1.6f);
        }

        // Pebble debris kicked out by the impact.
        for (int i = 0; i < 5; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(1.0f, 2.4f);
            Spawn(new Particle
            {
                Position = new Vector3(x, y + 0.05f, z),
                Velocity = new Vector3(MathF.Cos(a) * sp, Range(1.8f, 3.2f), MathF.Sin(a) * sp),
                Life = Range(0.5f, 0.8f),
                MaxLife = 0.8f,
                Size = Range(0.035f, 0.06f),
                EndSize = 0.025f,
                ColorStart = new Vector4(0.68f, 0.62f, 0.52f, 1f),
                ColorEnd = new Vector4(0.68f, 0.62f, 0.52f, 0f),
                Gravity = 11f,
                Drag = 0.3f,
                Kind = ParticleKind.Debris,
                Rotation = Range(0f, MathF.Tau),
                RotRate = Range(-8f, 8f),
                Bounce = 0.04f,
            });
        }
    }

    private void EmitPawnStep(float x, float y, float z)
    {
        for (int i = 0; i < 2; i++)
        {
            float a = Range(0f, MathF.Tau);
            SpawnSmoke(
                new Vector3(x + Range(-0.14f, 0.14f), y + 0.04f, z + Range(-0.14f, 0.14f)),
                new Vector3(MathF.Cos(a) * Range(0.1f, 0.4f), Range(0.15f, 0.4f), MathF.Sin(a) * Range(0.1f, 0.4f)),
                Range(0.3f, 0.5f), Range(0.08f, 0.13f), Range(0.2f, 0.3f),
                new Vector4(0.82f, 0.78f, 0.70f, 0.32f), 0.08f, 2.6f);
        }
    }

    private void EmitBuyBurst(float x, float y, float z, Team team, PieceKind kind)
    {
        float scale = 0.8f + 0.12f * Rules.CostOf(kind);
        Vector4 accent = TeamAccent(team);
        SpawnRing(x, 0.04f, z, 0.2f, 1.15f * scale, 0.5f, new Vector4(accent.X, accent.Y, accent.Z, 0.7f));
        SpawnRing(x, 0.05f, z, 0.15f, 0.7f * scale, 0.4f, new Vector4(1.4f, 1.3f, 0.8f, 0.6f));

        int sparks = (int)(8 + 4 * scale);
        for (int i = 0; i < sparks; i++)
        {
            float a = Range(0f, MathF.Tau);
            float r = Range(0.1f, 0.36f);
            SpawnSpark(
                new Vector3(x + MathF.Cos(a) * r, y + Range(0f, 0.35f), z + MathF.Sin(a) * r),
                new Vector3(MathF.Cos(a) * Range(0.15f, 0.5f), Range(1.8f, 4.0f), MathF.Sin(a) * Range(0.15f, 0.5f)),
                Range(0.5f, 0.95f), Range(0.045f, 0.085f),
                Pick(new[] { new Vector4(1.3f, 1.3f, 1.15f, 1f), new Vector4(1.4f, 1.25f, 0.65f, 1f), accent }),
                -0.6f, 1.3f);
        }

        for (int i = 0; i < 5; i++)
        {
            float a = (float)i / 5 * MathF.Tau;
            SpawnSmoke(
                new Vector3(x + MathF.Cos(a) * 0.3f, y + 0.06f, z + MathF.Sin(a) * 0.3f),
                new Vector3(MathF.Cos(a) * Range(0.4f, 0.9f), Range(0.25f, 0.6f), MathF.Sin(a) * Range(0.4f, 0.9f)),
                Range(0.45f, 0.75f), Range(0.13f, 0.2f), Range(0.32f, 0.48f),
                new Vector4(0.84f, 0.82f, 0.76f, 0.4f), 0.2f, 2.3f);
        }
    }

    // ------------------------------------------------------------------ economy effects

    private void EmitMiningChip(int tx, int tz, int minerals)
    {
        float h = Rules.MineralHeight(minerals);
        double roll = _rng.NextDouble();
        Vector4 color = roll < 0.42
            ? new Vector4(1.3f, 1.3f, 1.3f, 1f)
            : (roll < 0.80 ? new Vector4(0.55f, 1.2f, 1.3f, 1f) : new Vector4(0.70f, 0.72f, 0.78f, 1f));

        SpawnSpark(
            new Vector3(tx + 0.5f + Range(-0.34f, 0.34f), h * Range(0.35f, 1.0f), tz + 0.5f + Range(-0.34f, 0.34f)),
            new Vector3(Range(-1.1f, 1.1f), Range(1.0f, 2.4f), Range(-1.1f, 1.1f)),
            Range(0.35f, 0.65f), Range(0.055f, 0.1f),
            color, 7.0f, 0.7f);

        if (_rng.NextDouble() < 0.35)
        {
            Spawn(new Particle
            {
                Position = new Vector3(tx + 0.5f + Range(-0.3f, 0.3f), h * Range(0.3f, 0.9f), tz + 0.5f + Range(-0.3f, 0.3f)),
                Velocity = new Vector3(Range(-1.2f, 1.2f), Range(1.0f, 2.2f), Range(-1.2f, 1.2f)),
                Life = Range(0.5f, 0.8f),
                MaxLife = 0.8f,
                Size = Range(0.035f, 0.065f),
                EndSize = 0.025f,
                ColorStart = new Vector4(0.52f, 0.54f, 0.6f, 1f),
                ColorEnd = new Vector4(0.52f, 0.54f, 0.6f, 0f),
                Gravity = 10f,
                Drag = 0.3f,
                Kind = ParticleKind.Debris,
                Rotation = Range(0f, MathF.Tau),
                RotRate = Range(-8f, 8f),
                Bounce = 0.04f,
            });
        }
    }

    private void EmitMineralBurst(int tx, int tz, float oldHeight, int remaining)
    {
        float cx = tx + 0.5f;
        float cz = tz + 0.5f;

        SpawnRing(cx, 0.035f, cz, 0.15f, 1.35f, 0.42f, new Vector4(0.6f, 1.0f, 1.05f, 0.7f));

        int count = 26 + _rng.Next(0, 8);
        for (int i = 0; i < count; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.8f, 3.0f);
            double roll = _rng.NextDouble();
            Vector4 color = roll < 0.32
                ? new Vector4(1.35f, 1.35f, 1.35f, 1f)
                : (roll < 0.62
                    ? new Vector4(0.55f, 1.2f, 1.3f, 1f)
                    : (roll < 0.84 ? new Vector4(1.4f, 1.2f, 0.55f, 1f) : new Vector4(0.70f, 0.72f, 0.78f, 1f)));

            SpawnSpark(
                new Vector3(cx + Range(-0.32f, 0.32f), oldHeight * Range(0.4f, 0.95f), cz + Range(-0.32f, 0.32f)),
                new Vector3(MathF.Cos(a) * sp, Range(1.6f, 3.6f), MathF.Sin(a) * sp),
                Range(0.45f, 0.9f), Range(0.06f, 0.12f),
                color, 8.5f, 0.8f);
        }

        // Rock chunks tumbling off the patch.
        int chunks = 6 + _rng.Next(0, 3);
        for (int i = 0; i < chunks; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.8f, 2.2f);
            Spawn(new Particle
            {
                Position = new Vector3(cx + Range(-0.35f, 0.35f), oldHeight * Range(0.4f, 0.95f), cz + Range(-0.35f, 0.35f)),
                Velocity = new Vector3(MathF.Cos(a) * sp, Range(1.4f, 3.0f), MathF.Sin(a) * sp),
                Life = Range(0.6f, 1.0f),
                MaxLife = 1.0f,
                Size = Range(0.05f, 0.095f),
                EndSize = 0.035f,
                ColorStart = new Vector4(0.48f, 0.50f, 0.55f, 1f),
                ColorEnd = new Vector4(0.48f, 0.50f, 0.55f, 0f),
                Gravity = 10.5f,
                Drag = 0.3f,
                Kind = ParticleKind.Debris,
                Rotation = Range(0f, MathF.Tau),
                RotRate = Range(-9f, 9f),
                Bounce = 0.04f,
            });
        }

        // A puff of dust at the base.
        for (int i = 0; i < 5; i++)
        {
            float a = Range(0f, MathF.Tau);
            SpawnSmoke(
                new Vector3(cx + Range(-0.3f, 0.3f), 0.12f, cz + Range(-0.3f, 0.3f)),
                new Vector3(MathF.Cos(a) * Range(0.3f, 0.9f), Range(0.25f, 0.7f), MathF.Sin(a) * Range(0.3f, 0.9f)),
                Range(0.5f, 0.85f), Range(0.14f, 0.22f), Range(0.36f, 0.55f),
                new Vector4(0.7f, 0.7f, 0.72f, 0.38f), 0.2f, 2.2f);
        }

        // Fully depleted patch: a bigger dust cloud.
        if (remaining <= 0)
        {
            SpawnRing(cx, 0.04f, cz, 0.2f, 1.7f, 0.6f, new Vector4(0.8f, 0.9f, 1.0f, 0.5f));
        }
    }

    // ------------------------------------------------------------------ mineral glow ambience

    private bool PickMineralTile(World world, out int tx, out int tz, out int minerals)
    {
        tx = tz = 0;
        minerals = 0;
        int seen = 0;
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int m = world.MineralsAt(x, z);
                if (m <= 0)
                    continue;
                seen++;
                if (_rng.Next(seen) == 0)
                {
                    tx = x;
                    tz = z;
                    minerals = m;
                }
            }
        }

        return seen > 0;
    }

    /// <summary>A tiny cyan (or occasional gold) sparkle drifting up off an exposed ore patch.</summary>
    private void EmitMineralGlint(int tx, int tz, int minerals)
    {
        float h = Rules.MineralHeight(minerals);
        Vector4 color = _rng.NextDouble() < 0.78
            ? new Vector4(0.55f, 1.15f, 1.30f, 0.85f)
            : new Vector4(1.30f, 1.25f, 0.80f, 0.85f);
        float life = Range(1.1f, 2.2f);
        Spawn(new Particle
        {
            Position = new Vector3(tx + 0.5f + Range(-0.4f, 0.4f), h * Range(0.7f, 1.05f), tz + 0.5f + Range(-0.4f, 0.4f)),
            Velocity = new Vector3(Range(-0.18f, 0.18f), Range(0.18f, 0.48f), Range(-0.18f, 0.18f)),
            Life = life,
            MaxLife = life,
            Size = Range(0.04f, 0.07f),
            EndSize = 0.02f,
            ColorStart = color,
            ColorEnd = new Vector4(color.X, color.Y, color.Z, 0f),
            Gravity = -0.02f,
            Drag = 0.5f,
            Kind = ParticleKind.Spark,
            Bounce = -1f,
        });
    }

    /// <summary>Soft additive halo breathing over a mineral patch.</summary>
    private void EmitMineralHalo(int tx, int tz, int minerals)
    {
        float h = Rules.MineralHeight(minerals);
        float life = Range(2.0f, 3.0f);
        Spawn(new Particle
        {
            Position = new Vector3(tx + 0.5f, h + 0.18f, tz + 0.5f),
            Velocity = new Vector3(0f, 0.05f, 0f),
            Life = life,
            MaxLife = life,
            Size = 0.45f,
            EndSize = 0.90f,
            ColorStart = new Vector4(0.26f, 0.82f, 1.0f, 0.11f),
            ColorEnd = new Vector4(0.26f, 0.82f, 1.0f, 0f),
            Gravity = 0f,
            Drag = 0f,
            Kind = ParticleKind.Mote,
            Bounce = -1f,
        });
    }

    // ------------------------------------------------------------------ spawn helpers

    private static Vector4 TeamAccent(Team team) => team == Team.Black
        ? new Vector4(1.0f, 0.55f, 0.45f, 1f)
        : new Vector4(0.55f, 0.85f, 1.0f, 1f);

    private void SpawnSpark(Vector3 position, Vector3 velocity, float life, float size, Vector4 color, float gravity, float drag)
    {
        Spawn(new Particle
        {
            Position = position,
            Velocity = velocity,
            Life = life,
            MaxLife = life,
            Size = size,
            EndSize = size * 0.35f,
            ColorStart = color,
            ColorEnd = new Vector4(color.X, color.Y, color.Z, 0f),
            Gravity = gravity,
            Drag = drag,
            Kind = ParticleKind.Spark,
            Bounce = -1f,
        });
    }

    private void SpawnStreak(Vector3 position, Vector3 velocity, float life, float width, Vector4 color, float gravity, float drag)
    {
        Spawn(new Particle
        {
            Position = position,
            Velocity = velocity,
            Life = life,
            MaxLife = life,
            Size = width,
            EndSize = width * 0.5f,
            ColorStart = color,
            ColorEnd = new Vector4(color.X, color.Y, color.Z, 0f),
            Gravity = gravity,
            Drag = drag,
            Kind = ParticleKind.Streak,
            Bounce = -1f,
        });
    }

    private void SpawnSmoke(Vector3 position, Vector3 velocity, float life, float size, float endSize, Vector4 color, float gravity, float drag)
    {
        Spawn(new Particle
        {
            Position = position,
            Velocity = velocity,
            Life = life,
            MaxLife = life,
            Size = size,
            EndSize = endSize,
            ColorStart = color,
            ColorEnd = new Vector4(color.X, color.Y, color.Z, 0f),
            Gravity = gravity,
            Drag = drag,
            Kind = ParticleKind.Smoke,
            Rotation = Range(0f, MathF.Tau),
            RotRate = Range(-0.9f, 0.9f),
            Bounce = -1f,
        });
    }

    private void SpawnRing(float cx, float y, float cz, float startRadius, float endRadius, float life, Vector4 color)
    {
        Spawn(new Particle
        {
            Position = new Vector3(cx, y, cz),
            Velocity = Vector3.Zero,
            Life = life,
            MaxLife = life,
            Size = startRadius,
            EndSize = endRadius,
            ColorStart = color,
            ColorEnd = new Vector4(color.X, color.Y, color.Z, 0f),
            Gravity = 0f,
            Drag = 0f,
            Kind = ParticleKind.Ring,
            Bounce = -1f,
        });
    }

    private void Spawn(Particle p)
    {
        if (_particles.Count >= MaxParticles)
            return;
        _particles.Add(p);
    }

    private Vector4 Pick(Vector4[] colors) => colors[_rng.Next(colors.Length)];

    private float Range(float min, float max) => min + (float)_rng.NextDouble() * (max - min);
}
