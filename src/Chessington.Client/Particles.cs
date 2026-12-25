using System.Numerics;
using Chessington.Core;

namespace Chessington.Client;

internal struct Particle
{
    public Vector3 Position;
    public Vector3 Velocity;
    public float Life;
    public float MaxLife;
    public float Size;
    public Vector4 ColorStart;
    public Vector4 ColorEnd;
    public float Gravity;
    public float Drag;
}

/// <summary>
/// Client-side visual effects: mineral chips while pawns mine, a burst whenever a mineral is
/// extracted, and a big spark/dust burst when a piece is captured.
/// </summary>
internal sealed class ParticleSystem
{
    private const int MaxParticles = 700;

    private readonly List<Particle> _particles = new();
    private readonly Random _rng = new(9137);
    private readonly int[,] _lastMinerals = new int[BoardGeometry.FloorSize, BoardGeometry.FloorSize];
    private bool _initialized;
    private float _miningEmitCarry;

    public IReadOnlyList<Particle> Particles => _particles;

    public void Reset()
    {
        _particles.Clear();
        _initialized = false;
        _miningEmitCarry = 0f;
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
            _particles[i] = p;
        }
    }

    /// <summary>Watches the world: bursts when a mineral is extracted, chips while pawns mine.</summary>
    public void TrackWorld(World world, float dt)
    {
        if (!_initialized)
        {
            for (int z = 0; z < BoardGeometry.FloorSize; z++)
            {
                for (int x = 0; x < BoardGeometry.FloorSize; x++)
                    _lastMinerals[x, z] = world.MineralsAt(x, z);
            }

            _initialized = true;
        }

        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int now = world.MineralsAt(x, z);
                if (now < _lastMinerals[x, z])
                    EmitMineralBurst(x, z, Rules.MineralHeight(_lastMinerals[x, z]));
                _lastMinerals[x, z] = now;
            }
        }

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

        _miningEmitCarry += miningCount * 32f * dt;
        while (_miningEmitCarry >= 1f)
        {
            _miningEmitCarry -= 1f;
            int height = Math.Max(1, world.MineralsAt(miningPawn.TargetX, miningPawn.TargetZ));
            EmitMiningChip(miningPawn.TargetX, miningPawn.TargetZ, height);
        }
    }

    /// <summary>Celebration burst when a piece is captured on the given tile center.</summary>
    public void EmitCapture(float cx, float cy, float cz, Team capturedTeam)
    {
        Vector4 accent = capturedTeam == Team.Black
            ? new Vector4(1.0f, 0.45f, 0.40f, 1f)
            : new Vector4(0.50f, 0.80f, 1.0f, 1f);

        // Horizontal ring of sparks.
        const int ring = 14;
        for (int i = 0; i < ring; i++)
        {
            float a = (float)i / ring * MathF.Tau + Range(-0.12f, 0.12f);
            float speed = Range(1.6f, 3.0f);
            Spawn(
                new Vector3(cx + MathF.Cos(a) * 0.12f, cy + Range(-0.1f, 0.25f), cz + MathF.Sin(a) * 0.12f),
                new Vector3(MathF.Cos(a) * speed, Range(0.4f, 1.3f), MathF.Sin(a) * speed),
                Range(0.45f, 0.75f), Range(0.055f, 0.095f),
                Pick(new[] { new Vector4(1f, 1f, 1f, 1f), new Vector4(1f, 0.86f, 0.35f, 1f), accent }),
                0.6f, 2.0f);
        }

        // Upward fizz of bright sparks.
        for (int i = 0; i < 18; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.5f, 2.2f);
            Spawn(
                new Vector3(cx + Range(-0.2f, 0.2f), cy + Range(-0.15f, 0.35f), cz + Range(-0.2f, 0.2f)),
                new Vector3(MathF.Cos(a) * sp, Range(1.4f, 3.4f), MathF.Sin(a) * sp),
                Range(0.4f, 0.85f), Range(0.04f, 0.085f),
                Pick(new[] { new Vector4(1f, 1f, 1f, 1f), new Vector4(1f, 0.90f, 0.50f, 1f), accent }),
                4.5f, 1.2f);
        }

        // A few lingering gray dust puffs.
        for (int i = 0; i < 8; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.3f, 1.0f);
            Spawn(
                new Vector3(cx + Range(-0.25f, 0.25f), cy + Range(-0.1f, 0.2f), cz + Range(-0.25f, 0.25f)),
                new Vector3(MathF.Cos(a) * sp, Range(0.3f, 0.9f), MathF.Sin(a) * sp),
                Range(0.55f, 0.95f), Range(0.09f, 0.15f),
                new Vector4(0.72f, 0.73f, 0.76f, 1f),
                0.4f, 2.2f);
        }
    }

    private void EmitMiningChip(int tx, int tz, int minerals)
    {
        float h = Rules.MineralHeight(minerals);
        double roll = _rng.NextDouble();
        Vector4 color = roll < 0.45
            ? new Vector4(1f, 1f, 1f, 1f)
            : (roll < 0.82 ? new Vector4(0.50f, 0.95f, 1.0f, 1f) : new Vector4(0.66f, 0.68f, 0.72f, 1f));

        Spawn(
            new Vector3(tx + 0.5f + Range(-0.34f, 0.34f), h * Range(0.35f, 1.0f), tz + 0.5f + Range(-0.34f, 0.34f)),
            new Vector3(Range(-1.1f, 1.1f), Range(1.0f, 2.4f), Range(-1.1f, 1.1f)),
            Range(0.35f, 0.65f), Range(0.05f, 0.095f),
            color, 7.0f, 0.7f);
    }

    private void EmitMineralBurst(int tx, int tz, float oldHeight)
    {
        int count = 22 + _rng.Next(0, 6);
        for (int i = 0; i < count; i++)
        {
            float a = Range(0f, MathF.Tau);
            float sp = Range(0.8f, 2.8f);
            double roll = _rng.NextDouble();
            Vector4 color = roll < 0.35
                ? new Vector4(1f, 1f, 1f, 1f)
                : (roll < 0.65
                    ? new Vector4(0.50f, 0.95f, 1.0f, 1f)
                    : (roll < 0.85 ? new Vector4(1f, 0.88f, 0.40f, 1f) : new Vector4(0.66f, 0.68f, 0.72f, 1f)));

            Spawn(
                new Vector3(tx + 0.5f + Range(-0.32f, 0.32f), oldHeight * Range(0.4f, 0.95f), tz + 0.5f + Range(-0.32f, 0.32f)),
                new Vector3(MathF.Cos(a) * sp, Range(1.6f, 3.4f), MathF.Sin(a) * sp),
                Range(0.45f, 0.85f), Range(0.06f, 0.115f),
                color, 8.5f, 0.8f);
        }
    }

    private void Spawn(Vector3 position, Vector3 velocity, float life, float size, Vector4 color, float gravity, float drag)
    {
        if (_particles.Count >= MaxParticles)
            return;

        _particles.Add(new Particle
        {
            Position = position,
            Velocity = velocity,
            Life = life,
            MaxLife = life,
            Size = size,
            ColorStart = color,
            ColorEnd = new Vector4(color.X, color.Y, color.Z, 0f),
            Gravity = gravity,
            Drag = drag,
        });
    }

    private Vector4 Pick(Vector4[] colors) => colors[_rng.Next(colors.Length)];

    private float Range(float min, float max) => min + (float)_rng.NextDouble() * (max - min);
}
