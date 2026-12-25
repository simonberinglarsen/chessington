using System.Numerics;

namespace Chessington.Client;

/// <summary>
/// Smooth anti-aliased 2D chess piece icons for the HUD hotbar: white pieces with a dark outline,
/// like classic chess diagrams. Generated once at startup from the same silhouettes as the 3D models
/// (mirrored lathe profiles, the knight profile, crown spikes/balls) using supersampled rasterization
/// plus a distance-transform outline — no pixel art.
/// </summary>
internal static class HudPieceIcons
{
    public const int IconSize = 128;
    public const int Count = 5; // order: Pawn, Knight, Bishop, Rook, Queen
    public const int AtlasWidth = IconSize * Count;
    public const int AtlasHeight = IconSize;

    private const int Supersample = 3;
    private const int Work = IconSize * Supersample;
    private const float OutlineWidth = 4.4f * Supersample; // ~4.4 px in the final 128px cell

    private sealed class Shape
    {
        public List<Vector2[]> Solids { get; } = new();
        public List<Vector2[]> Cutouts { get; } = new();
    }

    public static byte[] BuildAtlas()
    {
        // Built here (not in a static initializer) so the profile arrays declared below are ready.
        Shape[] shapes = BuildShapes();
        var atlas = new byte[AtlasWidth * AtlasHeight * 4];
        for (int i = 0; i < Count; i++)
            PaintIcon(atlas, i, shapes[i]);
        return atlas;
    }

    private static void PaintIcon(byte[] atlas, int iconIndex, Shape shape)
    {
        var inside = new bool[Work, Work];

        for (int py = 0; py < Work; py++)
        {
            float y = (py + 0.5f) / Work;
            for (int px = 0; px < Work; px++)
            {
                float x = (px + 0.5f) / Work - 0.5f;

                bool filled = false;
                foreach (var poly in shape.Solids)
                {
                    if (PointInPolygon(x, y, poly))
                    {
                        filled = true;
                        break;
                    }
                }

                if (filled)
                {
                    foreach (var cut in shape.Cutouts)
                    {
                        if (PointInPolygon(x, y, cut))
                        {
                            filled = false;
                            break;
                        }
                    }
                }

                inside[px, py] = filled;
            }
        }

        // Two-pass chamfer distance outward from the silhouette: outside pixels within
        // OutlineWidth get painted as the dark outline.
        var dist = new float[Work, Work];
        const float Inf = 1e6f;
        for (int py = 0; py < Work; py++)
        {
            for (int px = 0; px < Work; px++)
                dist[px, py] = inside[px, py] ? 0f : Inf;
        }

        const float Diag = 1.41421356f;
        for (int py = 0; py < Work; py++)
        {
            for (int px = 0; px < Work; px++)
            {
                float d = dist[px, py];
                if (d <= 0f)
                    continue;

                if (px > 0) d = MathF.Min(d, dist[px - 1, py] + 1f);
                if (py > 0) d = MathF.Min(d, dist[px, py - 1] + 1f);
                if (px > 0 && py > 0) d = MathF.Min(d, dist[px - 1, py - 1] + Diag);
                if (px < Work - 1 && py > 0) d = MathF.Min(d, dist[px + 1, py - 1] + Diag);
                dist[px, py] = d;
            }
        }

        for (int py = Work - 1; py >= 0; py--)
        {
            for (int px = Work - 1; px >= 0; px--)
            {
                float d = dist[px, py];
                if (d <= 0f)
                    continue;

                if (px < Work - 1) d = MathF.Min(d, dist[px + 1, py] + 1f);
                if (py < Work - 1) d = MathF.Min(d, dist[px, py + 1] + 1f);
                if (px < Work - 1 && py < Work - 1) d = MathF.Min(d, dist[px + 1, py + 1] + Diag);
                if (px > 0 && py < Work - 1) d = MathF.Min(d, dist[px - 1, py + 1] + Diag);
                dist[px, py] = d;
            }
        }

        var white = new Vector3(0.985f, 0.985f, 1.0f);
        var lightGray = new Vector3(0.76f, 0.79f, 0.85f);
        var outlineColor = new Vector3(0.13f, 0.14f, 0.18f);

        int baseX = iconIndex * IconSize;

        for (int oy = 0; oy < IconSize; oy++)
        {
            for (int ox = 0; ox < IconSize; ox++)
            {
                float rSum = 0f, gSum = 0f, bSum = 0f, aSum = 0f;

                for (int sy = 0; sy < Supersample; sy++)
                {
                    for (int sx = 0; sx < Supersample; sx++)
                    {
                        int px = ox * Supersample + sx;
                        int py = oy * Supersample + sy;
                        float wx = (px + 0.5f) / Work - 0.5f;
                        float wy = (py + 0.5f) / Work;

                        if (inside[px, py])
                        {
                            // Soft top-left lighting, like the reference diagram pieces.
                            float t = Math.Clamp((wx + 0.12f) * 0.55f + (0.55f - wy) * 0.30f, 0f, 0.6f);
                            Vector3 c = Vector3.Lerp(white, lightGray, t);
                            rSum += c.X;
                            gSum += c.Y;
                            bSum += c.Z;
                            aSum += 1f;
                        }
                        else if (dist[px, py] <= OutlineWidth)
                        {
                            rSum += outlineColor.X;
                            gSum += outlineColor.Y;
                            bSum += outlineColor.Z;
                            aSum += 1f;
                        }
                    }
                }

                int o = (oy * AtlasWidth + baseX + ox) * 4;
                if (aSum > 0f)
                {
                    atlas[o] = (byte)Math.Clamp((int)MathF.Round(rSum / aSum * 255f), 0, 255);
                    atlas[o + 1] = (byte)Math.Clamp((int)MathF.Round(gSum / aSum * 255f), 0, 255);
                    atlas[o + 2] = (byte)Math.Clamp((int)MathF.Round(bSum / aSum * 255f), 0, 255);
                    atlas[o + 3] = (byte)Math.Clamp((int)MathF.Round(aSum / (Supersample * Supersample) * 255f), 0, 255);
                }
            }
        }
    }

    private static Shape[] BuildShapes()
    {
        var shapes = new Shape[Count];

        // 0: Pawn — mirrored 3D lathe profile.
        shapes[0] = new Shape();
        shapes[0].Solids.Add(MirrorLathe(VoxelRenderer.PawnLatheProfile, 1.25f, 0.88f, 0.06f));

        // 1: Knight — classic horse-head profile facing left.
        shapes[1] = new Shape();
        shapes[1].Solids.Add(Transform(KnightIconProfile, 0.80f, 0.88f, 0.06f, 0.5f));

        // 2: Bishop — mirrored lathe profile with the diagonal mitre slash cut out.
        shapes[2] = new Shape();
        shapes[2].Solids.Add(MirrorLathe(VoxelRenderer.BishopLatheProfile, 0.93f, 0.88f / 1.552f, 0.06f));
        shapes[2].Cutouts.Add(RotatedRect(new Vector2(0.055f, 0.565f), 0.115f, 0.020f, 62f * MathF.PI / 180f));

        // 3: Rook — crenellated flat profile.
        shapes[3] = new Shape();
        shapes[3].Solids.Add(Transform(RookIconProfile, 0.90f, 0.88f / 1.35f, 0.06f, 0f));

        // 4: Queen — lathed body/cup plus two tall inner and two shorter outer ball-tipped points.
        shapes[4] = new Shape();
        const float qSx = 0.92f;
        const float qSy = 0.637f;
        const float qY0 = 0.055f;
        shapes[4].Solids.Add(MirrorLathe(VoxelRenderer.QueenLatheProfile, qSx, qSy, qY0));

        foreach (float side in new[] { -1f, 1f })
        {
            float tallX = side * 0.1148f * qSx;
            shapes[4].Solids.Add(Quad(
                new Vector2(tallX - 0.058f, 0.598f),
                new Vector2(tallX + 0.058f, 0.598f),
                new Vector2(tallX + 0.020f, 0.842f),
                new Vector2(tallX - 0.020f, 0.842f)));
            shapes[4].Solids.Add(Circle(tallX, qY0 + 1.27f * qSy, 0.080f * qSx, 28));

            float shortX = side * 0.277f * qSx;
            shapes[4].Solids.Add(Quad(
                new Vector2(shortX - 0.050f, 0.588f),
                new Vector2(shortX + 0.050f, 0.588f),
                new Vector2(shortX + 0.016f, 0.712f),
                new Vector2(shortX - 0.016f, 0.712f)));
            shapes[4].Solids.Add(Circle(shortX, qY0 + 1.078f * qSy, 0.072f * qSx, 28));
        }

        return shapes;
    }

    // ------------------------------------------------------------------ shape helpers

    private static Vector2[] MirrorLathe(Vector2[] profile, float scaleX, float scaleY, float yOffset)
    {
        var pts = new List<Vector2>(profile.Length * 2);

        foreach (Vector2 p in profile)
            pts.Add(new Vector2(p.X * scaleX, yOffset + p.Y * scaleY));

        for (int i = profile.Length - 2; i >= 1; i--)
            pts.Add(new Vector2(-profile[i].X * scaleX, yOffset + profile[i].Y * scaleY));

        return pts.ToArray();
    }

    private static Vector2[] Transform(Vector2[] pts, float scaleX, float scaleY, float yOffset, float centerX)
    {
        var result = new Vector2[pts.Length];
        for (int i = 0; i < pts.Length; i++)
            result[i] = new Vector2((pts[i].X - centerX) * scaleX, yOffset + pts[i].Y * scaleY);
        return result;
    }

    private static Vector2[] RotatedRect(Vector2 center, float halfLength, float halfWidth, float angle)
    {
        float ca = MathF.Cos(angle), sa = MathF.Sin(angle);
        Vector2 P(float along, float across) => center + new Vector2(ca * along - sa * across, sa * along + ca * across);
        return new[]
        {
            P(-halfLength, -halfWidth),
            P(halfLength, -halfWidth),
            P(halfLength, halfWidth),
            P(-halfLength, halfWidth),
        };
    }

    private static Vector2[] Circle(float cx, float cy, float radius, int segments)
    {
        var pts = new Vector2[segments];
        for (int i = 0; i < segments; i++)
        {
            float a = (float)i / segments * MathF.Tau;
            pts[i] = new Vector2(cx + radius * MathF.Cos(a), cy + radius * MathF.Sin(a));
        }
        return pts;
    }

    private static Vector2[] Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d) => new[] { a, b, c, d };

    private static bool PointInPolygon(float x, float y, Vector2[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            Vector2 a = poly[i];
            Vector2 b = poly[j];
            if ((a.Y > y) != (b.Y > y) &&
                x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    // ------------------------------------------------------------------ icon silhouettes

    /// <summary>Knight profile in normalized space (U 0 front .. 1 back, V 0 bottom .. 1 ear tip), facing left.</summary>
    private static readonly Vector2[] KnightIconProfile =
    {
        new(0.040f, 0.000f), // base bottom-left
        new(0.960f, 0.000f), // base bottom-right
        new(1.000f, 0.040f), // rounded base corner
        new(1.000f, 0.110f),
        new(0.950f, 0.160f), // base top-right
        new(0.820f, 0.160f), // back of neck meets base
        new(0.855f, 0.270f), // rounded back / mane
        new(0.885f, 0.390f),
        new(0.885f, 0.510f),
        new(0.860f, 0.620f),
        new(0.810f, 0.720f),
        new(0.740f, 0.810f),
        new(0.650f, 0.875f),
        new(0.550f, 0.915f),
        new(0.450f, 0.930f), // behind ear
        new(0.410f, 0.945f), // ear back base
        new(0.360f, 1.000f), // ear tip
        new(0.325f, 0.925f), // ear front base
        new(0.285f, 0.880f), // sloped forehead
        new(0.235f, 0.820f),
        new(0.180f, 0.750f),
        new(0.125f, 0.670f),
        new(0.075f, 0.585f),
        new(0.035f, 0.520f),
        new(0.015f, 0.460f), // nose tip
        new(0.040f, 0.405f),
        new(0.090f, 0.385f), // under muzzle
        new(0.160f, 0.395f),
        new(0.250f, 0.460f),
        new(0.330f, 0.540f), // concave throat notch apex
        new(0.295f, 0.420f), // neck front / chest curving down to base
        new(0.260f, 0.300f),
        new(0.235f, 0.200f),
        new(0.230f, 0.160f), // front of neck meets base
        new(0.050f, 0.160f), // base top-left
        new(0.000f, 0.110f),
        new(0.000f, 0.040f), // rounded base corner
    };

    /// <summary>Rook flat silhouette (local units: x ±0.445, y 0..1.35): crenellated turret, body, rounded base.</summary>
    private static readonly Vector2[] RookIconProfile =
    {
        new(-0.400f, 0.000f),
        new( 0.400f, 0.000f),
        new( 0.435f, 0.040f),
        new( 0.445f, 0.100f),
        new( 0.440f, 0.180f),
        new( 0.415f, 0.250f),
        new( 0.360f, 0.300f),
        new( 0.300f, 0.315f),
        new( 0.295f, 0.420f),
        new( 0.285f, 0.560f),
        new( 0.275f, 0.680f),
        new( 0.295f, 0.695f),
        new( 0.320f, 0.715f),
        new( 0.338f, 0.750f),
        new( 0.352f, 0.840f),
        new( 0.370f, 0.960f),
        new( 0.383f, 1.100f),
        new( 0.390f, 1.240f),
        new( 0.388f, 1.350f),
        new( 0.205f, 1.350f),
        new( 0.185f, 1.210f),
        new( 0.105f, 1.210f),
        new( 0.100f, 1.350f),
        new(-0.100f, 1.350f),
        new(-0.105f, 1.210f),
        new(-0.185f, 1.210f),
        new(-0.205f, 1.350f),
        new(-0.388f, 1.350f),
        new(-0.390f, 1.240f),
        new(-0.383f, 1.100f),
        new(-0.370f, 0.960f),
        new(-0.352f, 0.840f),
        new(-0.338f, 0.750f),
        new(-0.320f, 0.715f),
        new(-0.295f, 0.695f),
        new(-0.275f, 0.680f),
        new(-0.285f, 0.560f),
        new(-0.295f, 0.420f),
        new(-0.300f, 0.315f),
        new(-0.360f, 0.300f),
        new(-0.415f, 0.250f),
        new(-0.440f, 0.180f),
        new(-0.445f, 0.100f),
        new(-0.435f, 0.040f),
    };
}
