using System.Numerics;
using Chessington.Core;
using Silk.NET.Input;

namespace Chessington.Client;

internal enum FootstepSurface
{
    Stone,
    Grass,
    Mineral,
}

/// <summary>
/// First-person Minecraft-style player: WASD + mouse look, Space to jump (clears 1-block mineral
/// patches and pawns), gravity and smooth step-up onto low ledges.
/// </summary>
internal sealed class PlayerController
{
    public event Action? Jumped;
    public event Action<float>? Landed;
    public event Action<FootstepSurface>? Footstepped;
    public event Action? SteppedUp;

    public const float EyeHeight = 1.62f;
    private const float Radius = 0.30f;
    private const float WalkSpeed = 4.3f;
    private const float SprintSpeed = 5.8f;
    private const float MouseSensitivity = 0.0022f;
    private const float Gravity = 26f;
    private const float JumpSpeed = 8.0f;          // apex ~1.23 units: clears 1.0-high patches/pawns
    private const float AirStepTolerance = 0.05f;  // airborne: feet must nearly clear a block top to enter it
    public const float DefaultFovYDegrees = 70f;

    /// <summary>Vertical field of view in radians (settings-controlled, default 70 degrees).</summary>
    public float FovY { get; private set; } = DefaultFovYDegrees * MathF.PI / 180f;

    /// <summary>Multiplier applied to the base mouse look speed (settings-controlled).</summary>
    public float LookSensitivity { get; set; } = 1f;

    public void SetFovDegrees(double degrees)
    {
        FovY = Math.Clamp((float)degrees, 60f, 100f) * MathF.PI / 180f;
    }

    public Vector3 Position { get; private set; } = new(7f, 0f, 13.2f); // feet
    public float Yaw { get; private set; } = 0f;
    public float Pitch { get; private set; } = -0.26f;

    private float _verticalVelocity;
    private bool _grounded = true;
    private bool _jumpHeld;
    private bool _steppingUp;
    private float _stepAccum;

    public Vector3 EyePosition => new(Position.X, Position.Y + EyeHeight, Position.Z);

    public Vector3 ViewDirection => Vector3.Normalize(new Vector3(
        MathF.Sin(Yaw) * MathF.Cos(Pitch),
        MathF.Sin(Pitch),
        -MathF.Cos(Yaw) * MathF.Cos(Pitch)));

    public void AddLook(float dx, float dy)
    {
        float sensitivity = MouseSensitivity * LookSensitivity;
        Yaw += dx * sensitivity;
        Pitch -= dy * sensitivity;
        Pitch = Math.Clamp(Pitch, -1.45f, 1.45f);
    }

    /// <summary>Dev helper for screenshots: teleport and set view angles directly.</summary>
    public void SetPose(float x, float z, float yaw, float pitch)
    {
        Position = new Vector3(x, 0f, z);
        Yaw = yaw;
        Pitch = Math.Clamp(pitch, -1.45f, 1.45f);
        _verticalVelocity = 0f;
        _grounded = true;
        _jumpHeld = false;
        _steppingUp = false;
        _stepAccum = 0f;
    }

    public void Update(double dt, World world, IKeyboard keyboard)
    {
        float step = (float)dt;
        Vector3 previousPosition = Position;
        bool sprinting = keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight);

        // Jump on Space press (edge-triggered so holding doesn't auto-bunny-hop).
        bool jumpDown = keyboard.IsKeyPressed(Key.Space);
        if (jumpDown && !_jumpHeld && _grounded)
        {
            _verticalVelocity = JumpSpeed;
            _grounded = false;
            Jumped?.Invoke();
        }
        _jumpHeld = jumpDown;

        // Horizontal movement relative to yaw.
        float forwardInput = (keyboard.IsKeyPressed(Key.W) ? 1f : 0f) - (keyboard.IsKeyPressed(Key.S) ? 1f : 0f);
        float strafeInput = (keyboard.IsKeyPressed(Key.D) ? 1f : 0f) - (keyboard.IsKeyPressed(Key.A) ? 1f : 0f);

        if (forwardInput != 0f || strafeInput != 0f)
        {
            var forward = new Vector3(MathF.Sin(Yaw), 0f, -MathF.Cos(Yaw));
            var right = new Vector3(MathF.Cos(Yaw), 0f, MathF.Sin(Yaw));
            Vector3 wish = Vector3.Normalize(forward * forwardInput + right * strafeInput);

            float distance = (sprinting ? SprintSpeed : WalkSpeed) * step;
            float allowStep = _grounded ? Rules.StepUpHeight : AirStepTolerance;

            float x = Position.X;
            float z = Position.Z;

            float nextX = Math.Clamp(x + wish.X * distance, Radius, BoardGeometry.FloorSize - Radius);
            if (!Blocked(world, nextX, z, allowStep))
                x = nextX;

            float nextZ = Math.Clamp(z + wish.Z * distance, Radius, BoardGeometry.FloorSize - Radius);
            if (!Blocked(world, x, nextZ, allowStep))
                z = nextZ;

            Position = new Vector3(x, Position.Y, z);
        }

        // Vertical: ground support, smooth step-up, gravity and landing.
        float ground = GroundHeight(world, Position.X, Position.Z);
        float y = Position.Y;

        if (_grounded)
        {
            if (ground > y + 0.001f && ground - y <= Rules.StepUpHeight + 0.001f)
            {
                if (!_steppingUp)
                {
                    _steppingUp = true;
                    SteppedUp?.Invoke();
                }

                // Smoothly climb low ledges (partly mined patches).
                y += (ground - y) * MathF.Min(1f, step * 14f);
                if (y > ground - 0.002f)
                    y = ground;
                _verticalVelocity = 0f;
            }
            else
            {
                _steppingUp = false;
                if (ground < y - 0.001f)
                {
                    // Walked off a ledge: start falling.
                    _grounded = false;
                }
                else
                {
                    y = ground;
                    _verticalVelocity = 0f;
                }
            }
        }

        if (!_grounded)
        {
            _verticalVelocity -= Gravity * step;
            y += _verticalVelocity * step;

            if (_verticalVelocity <= 0f && y <= ground)
            {
                float impactSpeed = -_verticalVelocity;
                y = ground;
                _verticalVelocity = 0f;
                _grounded = true;
                Landed?.Invoke(impactSpeed);
            }
        }

        if (y < 0f)
        {
            y = 0f;
            _verticalVelocity = 0f;
            _grounded = true;
        }

        Position = new Vector3(Position.X, y, Position.Z);

        // Footsteps: every stride of horizontal movement while grounded.
        if (_grounded)
        {
            float dx = Position.X - previousPosition.X;
            float dz = Position.Z - previousPosition.Z;
            float moved = MathF.Sqrt(dx * dx + dz * dz);
            if (moved > 1e-5f)
            {
                _stepAccum += moved;
                float stride = sprinting ? 2.0f : 1.75f;
                if (_stepAccum >= stride)
                {
                    _stepAccum -= stride;
                    Footstepped?.Invoke(SurfaceAt(world, Position.X, Position.Z));
                }
            }
            else
            {
                _stepAccum = 0f;
            }
        }
    }

    private static FootstepSurface SurfaceAt(World world, float px, float pz)
    {
        int tx = Math.Clamp((int)MathF.Floor(px), 0, BoardGeometry.FloorSize - 1);
        int tz = Math.Clamp((int)MathF.Floor(pz), 0, BoardGeometry.FloorSize - 1);
        if (world.MineralsAt(tx, tz) > 0)
            return FootstepSurface.Mineral;
        return BoardGeometry.InBoard(tx, tz) ? FootstepSurface.Stone : FootstepSurface.Grass;
    }

    /// <summary>Returns true if moving to (px, pz) would push the player's circle into a too-tall column.</summary>
    private bool Blocked(World world, float px, float pz, float allowStep)
    {
        float feetY = Position.Y;
        int minX = Math.Max(0, (int)MathF.Floor(px - Radius));
        int maxX = Math.Min(BoardGeometry.FloorSize - 1, (int)MathF.Floor(px + Radius));
        int minZ = Math.Max(0, (int)MathF.Floor(pz - Radius));
        int maxZ = Math.Min(BoardGeometry.FloorSize - 1, (int)MathF.Floor(pz + Radius));

        for (int z = minZ; z <= maxZ; z++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                float top = WorldQuery.ColumnTopHeight(world, x, z);
                if (top <= feetY + allowStep)
                    continue;

                float nearestX = Math.Clamp(px, x, x + 1f);
                float nearestZ = Math.Clamp(pz, z, z + 1f);
                float dx = px - nearestX;
                float dz = pz - nearestZ;
                if (dx * dx + dz * dz < Radius * Radius)
                    return true;
            }
        }

        return false;
    }

    /// <summary>Highest solid surface under the player's circle (floor, mineral block, pawn or piece top).</summary>
    private static float GroundHeight(World world, float px, float pz)
    {
        float ground = 0f;
        int minX = Math.Max(0, (int)MathF.Floor(px - Radius));
        int maxX = Math.Min(BoardGeometry.FloorSize - 1, (int)MathF.Floor(px + Radius));
        int minZ = Math.Max(0, (int)MathF.Floor(pz - Radius));
        int maxZ = Math.Min(BoardGeometry.FloorSize - 1, (int)MathF.Floor(pz + Radius));

        for (int z = minZ; z <= maxZ; z++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                float nearestX = Math.Clamp(px, x, x + 1f);
                float nearestZ = Math.Clamp(pz, z, z + 1f);
                float dx = px - nearestX;
                float dz = pz - nearestZ;
                if (dx * dx + dz * dz >= Radius * Radius)
                    continue;

                float top = WorldQuery.ColumnTopHeight(world, x, z);
                if (top > ground)
                    ground = top;
            }
        }

        return ground;
    }
}
