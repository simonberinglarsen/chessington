namespace Chessington.Core;

public static class Rules
{
    public const int MineralsPerPatch = 4;

    /// <summary>Currency each player starts with in a real match: 0 — mine patches to afford pieces.</summary>
    public const int StartingMinerals = 0;

    /// <summary>Time for a pawn to walk one tile.</summary>
    public const double SecondsPerTile = 0.5;

    /// <summary>Time a pawn spends on a patch per mineral extracted.</summary>
    public const double SecondsPerMineral = 1.0;

    /// <summary>Rook/bishop/queen slide speed across the board, in tiles per second (fast).</summary>
    public const float SlideSpeedTilesPerSecond = 14f;

    /// <summary>Knight hop: quick L-jump duration and arc height.</summary>
    public const float KnightHopSeconds = 18f / 100f;
    public const float KnightHopHeight = 0.28f;

    /// <summary>Max height a walking player can step up onto without jumping.</summary>
    public const float StepUpHeight = 0.6f;

    /// <summary>
    /// A mineral patch starts as a full 1x1x1 block (4 minerals) and loses 25% height per mineral mined:
    /// 4 -> 1.0, 3 -> 0.75, 2 -> 0.5, 1 -> 0.25, 0 -> gone.
    /// </summary>
    public const float MineralHeightPerUnit = 0.25f;

    public static float MineralHeight(int minerals) => Math.Max(0, minerals) * MineralHeightPerUnit;

    /// <summary>Physical height of a piece's voxel body (world units). Pawns are low; the rest are tall.</summary>
    public static float HeightOf(PieceKind kind) => kind switch
    {
        PieceKind.Pawn => 1.0f,
        PieceKind.Knight => 1.45f,
        PieceKind.Bishop => 1.55f,
        PieceKind.Rook => 1.35f,
        PieceKind.Queen => 1.35f,
        _ => 1.0f,
    };

    /// <summary>Tall pieces block movement and cannot be jumped over; pawns and mineral patches are low.</summary>
    public static bool IsTall(PieceKind kind) => kind != PieceKind.Pawn;

    public static int CostOf(PieceKind kind) => kind switch
    {
        PieceKind.Pawn => 1,
        PieceKind.Knight => 3,
        PieceKind.Bishop => 4,
        PieceKind.Rook => 5,
        PieceKind.Queen => 9,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown piece kind."),
    };
}
