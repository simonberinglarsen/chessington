using Chessington.Core;

namespace Chessington.Client;

internal static class WorldQuery
{
    /// <summary>Height of the surface a piece stands on (mineral blocks raise it).</summary>
    public static float PieceBaseHeight(World world, Piece piece)
    {
        float from = Rules.MineralHeight(world.MineralsAt(piece.X, piece.Z));
        if (piece.IsStepping && piece.StepProgress > 0)
        {
            float to = Rules.MineralHeight(world.MineralsAt(piece.X + piece.StepDx, piece.Z + piece.StepDz));
            return from + (to - from) * (float)piece.StepProgress;
        }

        return from;
    }

    /// <summary>Highest solid surface on a floor tile (mineral block or piece on top of it).</summary>
    public static float ColumnTopHeight(World world, int x, int z)
    {
        float mineral = Rules.MineralHeight(world.MineralsAt(x, z));
        float top = mineral;

        foreach (Piece piece in world.Pieces)
        {
            int px = piece.X;
            int pz = piece.Z;

            // Tall pieces slide smoothly between tiles; follow their rounded visual tile.
            if (Rules.IsTall(piece.Kind))
            {
                px = Math.Clamp((int)MathF.Round(piece.RenderX), 0, BoardGeometry.FloorSize - 1);
                pz = Math.Clamp((int)MathF.Round(piece.RenderZ), 0, BoardGeometry.FloorSize - 1);
            }

            if (px == x && pz == z)
            {
                float h = mineral + Rules.HeightOf(piece.Kind) + piece.RenderYOffset;
                if (h > top)
                    top = h;
            }
        }

        return top;
    }
}
