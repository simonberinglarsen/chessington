namespace Chessington.Core;

/// <summary>
/// Maps between chess squares (a1..h8) and floor cells in the 14x14 voxel world.
/// The 8x8 board sits in the center, leaving a 3-tile border ring on every side.
/// Floor X grows toward file h (east); floor Z grows toward rank 1 (white's side, nearest the camera).
/// </summary>
public static class BoardGeometry
{
    public const int FloorSize = 14;
    public const int BoardSize = 8;
    public const int BoardMin = (FloorSize - BoardSize) / 2;
    public const int BoardMax = BoardMin + BoardSize - 1;

    public static bool InFloor(int x, int z) =>
        x >= 0 && z >= 0 && x < FloorSize && z < FloorSize;

    public static bool InBoard(int x, int z) =>
        x >= BoardMin && x <= BoardMax && z >= BoardMin && z <= BoardMax;

    public static (int X, int Z) SquareToFloor(string square)
    {
        if (!TrySquareToFloor(square, out int x, out int z))
            throw new ArgumentException($"Invalid board square '{square}'.", nameof(square));
        return (x, z);
    }

    public static bool TrySquareToFloor(string square, out int x, out int z)
    {
        x = 0;
        z = 0;

        if (string.IsNullOrEmpty(square) || square.Length < 2)
            return false;

        char file = char.ToLowerInvariant(square[0]);
        if (file < 'a' || file > 'a' + BoardSize - 1)
            return false;

        if (!int.TryParse(square.AsSpan(1), out int rank) || rank < 1 || rank > BoardSize)
            return false;

        x = BoardMin + (file - 'a');
        z = BoardMin + (BoardSize - rank);
        return true;
    }

    public static string FloorToSquare(int x, int z)
    {
        if (!InBoard(x, z))
            throw new ArgumentOutOfRangeException($"Floor cell ({x},{z}) is not on the board.");

        return $"{(char)('a' + (x - BoardMin))}{BoardSize - (z - BoardMin)}";
    }
}
