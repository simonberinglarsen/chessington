using System.Numerics;

namespace Chessington.Client;

/// <summary>
/// Directed camera reel for the live 3D arena behind the menus: a looping sequence of distinct
/// flyover shots — spiral reveal, close orbit, dolly push-in/back-out, overhead crane, edge
/// tracking and a figure-eight weave — smoothly blended into one another.
/// </summary>
internal static class MenuCamera
{
    private const float BlendSeconds = 2.4f;
    private const float BoardCenter = 7f;

    private const float SpiralDuration = 12f;
    private const float OrbitDuration = 13f;
    private const float DollyDuration = 14f;
    private const float CraneDuration = 10f;
    private const float EdgeDuration = 11f;
    private const float FigureEightDuration = 13f;

    private readonly record struct Pose(Vector3 Eye, Vector3 Target, float FovDegrees);

    private readonly record struct Shot(float DurationSeconds, Func<float, Pose> Evaluate);

    // Ordered so the 2.4 s handover blends travel short distances and never whip-pan across the board.
    private static readonly Shot[] Shots =
    {
        new(CraneDuration, CraneOverhead),
        new(EdgeDuration, EdgeTrack),
        new(OrbitDuration, CloseOrbit),
        new(DollyDuration, DollyPush),
        new(FigureEightDuration, FigureEight),
        new(SpiralDuration, SpiralReveal),
    };

    private static readonly float TotalSeconds = ComputeTotalSeconds();

    /// <summary>Samples the looping camera reel at <paramref name="time"/> seconds.</summary>
    public static void Sample(float time, out Vector3 eye, out Vector3 target, out float fovRadians)
    {
        float t = time % TotalSeconds;
        if (t < 0f)
            t += TotalSeconds;

        int index = 0;
        float local = t;
        while (local >= Shots[index].DurationSeconds)
        {
            local -= Shots[index].DurationSeconds;
            index = (index + 1) % Shots.Length;
        }

        Pose pose = Shots[index].Evaluate(local);
        float remaining = Shots[index].DurationSeconds - local;
        if (remaining < BlendSeconds)
        {
            // Sample the next shot just before its start so the handover is seamless when the
            // boundary passes (all shot formulas are smooth for negative local time too).
            int next = (index + 1) % Shots.Length;
            Pose nextPose = Shots[next].Evaluate(local - Shots[index].DurationSeconds);
            float alpha = 1f - remaining / BlendSeconds;
            alpha = alpha * alpha * (3f - 2f * alpha);

            pose = new Pose(
                Vector3.Lerp(pose.Eye, nextPose.Eye, alpha),
                Vector3.Lerp(pose.Target, nextPose.Target, alpha),
                pose.FovDegrees + (nextPose.FovDegrees - pose.FovDegrees) * alpha);
        }

        eye = pose.Eye;
        target = pose.Target;
        fovRadians = pose.FovDegrees * MathF.PI / 180f;
    }

    private static float ComputeTotalSeconds()
    {
        float total = 0f;
        foreach (Shot shot in Shots)
            total += shot.DurationSeconds;
        return total;
    }

    // Low close to high wide while rotating around the board.
    private static Pose SpiralReveal(float t)
    {
        float u = t / SpiralDuration;
        float ease = u * u * (3f - 2f * u);
        float angle = 2.0f - 2.4f * ease;
        float radius = 5.6f + 8.6f * ease;
        float height = 1.75f + 5.4f * ease;
        Vector3 eye = new(
            BoardCenter + MathF.Sin(angle) * radius,
            height,
            BoardCenter + MathF.Cos(angle) * radius);
        Vector3 target = new(
            BoardCenter + 0.5f * MathF.Sin(t * 0.3f),
            0.6f,
            BoardCenter + 0.5f * MathF.Cos(t * 0.25f));
        return new Pose(eye, target, 53f + 5f * ease);
    }

    // Low circular orbit skimming just outside the board edge.
    private static Pose CloseOrbit(float t)
    {
        float angle = 0.55f + 0.20f * t;
        float radius = 6.6f + 0.55f * MathF.Sin(t * 0.33f);
        float height = 1.85f + 0.35f * MathF.Sin(t * 0.45f + 0.8f);
        Vector3 eye = new(
            BoardCenter + MathF.Sin(angle) * radius,
            height,
            BoardCenter + MathF.Cos(angle) * radius);
        Vector3 target = new(
            BoardCenter + 0.8f * MathF.Sin(t * 0.25f),
            0.75f,
            BoardCenter + 0.8f * MathF.Cos(t * 0.22f));
        return new Pose(eye, target, 54f);
    }

    // Dolly in toward the north-west corner of the board, then back out to a wide view.
    private static Pose DollyPush(float t)
    {
        float u = t / DollyDuration;
        float pulse = 0.5f - 0.5f * MathF.Cos(u * MathF.PI * 2f); // 0 at ends, 1 mid-shot
        float angle = -2.3f + 0.32f * u;
        float radius = 10.2f - 4.4f * pulse;
        float height = 5.0f - 3.0f * pulse;
        Vector3 eye = new(
            BoardCenter + MathF.Sin(angle) * radius,
            height,
            BoardCenter + MathF.Cos(angle) * radius);
        Vector3 target = new(
            BoardCenter + 0.4f * MathF.Sin(t * 0.3f),
            0.65f,
            BoardCenter - 0.2f);
        return new Pose(eye, target, 53f);
    }

    // High bird's-eye crane slowly rotating above the arena.
    private static Pose CraneOverhead(float t)
    {
        float angle = -0.9f + 0.17f * t;
        float radius = 4.6f + 1.1f * MathF.Sin(t * 0.4f + 0.5f);
        float height = 9.2f + 1.3f * MathF.Cos(t * 0.38f);
        Vector3 eye = new(
            BoardCenter + MathF.Sin(angle) * radius,
            height,
            BoardCenter + MathF.Cos(angle) * radius);
        Vector3 target = new(
            BoardCenter + 0.3f * MathF.Sin(t * 0.3f),
            0.4f,
            BoardCenter + 0.3f * MathF.Cos(t * 0.27f));
        return new Pose(eye, target, 57f);
    }

    // Low tracking shot gliding along the front edge of the board.
    private static Pose EdgeTrack(float t)
    {
        float u = t / EdgeDuration;
        float x = 0.6f + 12.8f * u;
        float z = 13.0f - 0.7f * MathF.Sin(u * MathF.PI);
        float y = 1.9f + 0.3f * MathF.Sin(u * MathF.PI * 2f + 0.4f);
        Vector3 eye = new(x, y, z);
        float lookX = BoardCenter + 2.2f * MathF.Sin(u * MathF.PI * 1.3f - 0.4f);
        Vector3 target = new(lookX, 0.75f, 8.1f);
        return new Pose(eye, target, 50f);
    }

    // Weaving side-to-side swoop across the front of the arena (offset figure-eight).
    private static Pose FigureEight(float t)
    {
        float a = 2.2f - 0.26f * t;
        Vector3 eye = new(
            BoardCenter + 8.6f * MathF.Cos(a),
            3.0f + 0.9f * MathF.Sin(a * 2f + 0.7f),
            BoardCenter + 5.0f + 4.2f * MathF.Sin(a * 2f));
        Vector3 target = new(
            BoardCenter + 0.5f * MathF.Sin(t * 0.3f),
            0.7f,
            BoardCenter + 0.5f * MathF.Cos(t * 0.27f));
        return new Pose(eye, target, 52f);
    }
}
