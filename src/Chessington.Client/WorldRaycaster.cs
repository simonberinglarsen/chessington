using System.Numerics;
using Chessington.Core;

namespace Chessington.Client;

internal readonly record struct WorldHit(bool Hit, Piece? Piece, int X, int Z, float Distance);

/// <summary>Ray vs floor/mineral blocks/pieces, used for first-person click picking and hover.</summary>
internal static class WorldRaycaster
{
    public static WorldHit Raycast(World world, Vector3 origin, Vector3 direction)
    {
        Vector3 dir = Vector3.Normalize(direction);
        float bestT = float.PositiveInfinity;
        Piece? bestPiece = null;
        int bestX = -1;
        int bestZ = -1;

        // Floor plane y = 0.
        if (dir.Y < -1e-5f)
        {
            float t = -origin.Y / dir.Y;
            if (t > 0f)
            {
                Vector3 p = origin + dir * t;
                int gx = (int)MathF.Floor(p.X);
                int gz = (int)MathF.Floor(p.Z);
                if (BoardGeometry.InFloor(gx, gz))
                {
                    bestT = t;
                    bestX = gx;
                    bestZ = gz;
                }
            }
        }

        // Raised mineral blocks.
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int minerals = world.MineralsAt(x, z);
                if (minerals <= 0)
                    continue;

                float h = Rules.MineralHeight(minerals);
                if (RayAabb(origin, dir, new Vector3(x, 0f, z), new Vector3(x + 1f, h, z + 1f), out float t) && t < bestT)
                {
                    bestT = t;
                    bestX = x;
                    bestZ = z;
                    bestPiece = null;
                }
            }
        }

        // Pieces.
        foreach (Piece piece in world.Pieces)
        {
            float cx = piece.RenderX + 0.5f;
            float cz = piece.RenderZ + 0.5f;
            float baseY = WorldQuery.PieceBaseHeight(world, piece) + piece.RenderYOffset;
            float height = Rules.HeightOf(piece.Kind);
            float half = Rules.IsTall(piece.Kind) ? 0.46f : 0.34f;

            Vector3 min = new(cx - half, baseY, cz - half);
            Vector3 max = new(cx + half, baseY + height, cz + half);

            if (RayAabb(origin, dir, min, max, out float t) && t < bestT)
            {
                bestT = t;
                bestPiece = piece;
                bestX = Math.Clamp((int)MathF.Round(piece.RenderX), 0, BoardGeometry.FloorSize - 1);
                bestZ = Math.Clamp((int)MathF.Round(piece.RenderZ), 0, BoardGeometry.FloorSize - 1);
            }
        }

        return bestX < 0 ? default : new WorldHit(true, bestPiece, bestX, bestZ, bestT);
    }

    private static bool RayAabb(Vector3 origin, Vector3 dir, Vector3 min, Vector3 max, out float tHit)
    {
        float tmin = 0f;
        float tmax = float.PositiveInfinity;

        for (int axis = 0; axis < 3; axis++)
        {
            float o = axis == 0 ? origin.X : axis == 1 ? origin.Y : origin.Z;
            float d = axis == 0 ? dir.X : axis == 1 ? dir.Y : dir.Z;
            float lo = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z;
            float hi = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;

            if (MathF.Abs(d) < 1e-6f)
            {
                if (o < lo || o > hi)
                {
                    tHit = 0f;
                    return false;
                }
            }
            else
            {
                float t1 = (lo - o) / d;
                float t2 = (hi - o) / d;
                if (t1 > t2)
                    (t1, t2) = (t2, t1);

                tmin = MathF.Max(tmin, t1);
                tmax = MathF.Min(tmax, t2);
                if (tmin > tmax)
                {
                    tHit = 0f;
                    return false;
                }
            }
        }

        tHit = tmin;
        return tmin > 0f;
    }
}
