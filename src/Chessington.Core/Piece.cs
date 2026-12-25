namespace Chessington.Core;

public enum PawnState
{
    Idle,
    ToMine,
    Mining,
    ToHome,
}

public sealed class Piece
{
    public Piece(int id, Team team, PieceKind kind, int x, int z)
    {
        Id = id;
        Team = team;
        Kind = kind;
        X = x;
        Z = z;
        HomeX = x;
        HomeZ = z;
    }

    public int Id { get; }
    public Team Team { get; }
    public PieceKind Kind { get; }

    /// <summary>Current floor column (0..13) the piece logically occupies.</summary>
    public int X { get; set; }

    /// <summary>Current floor row/depth (0..13) the piece logically occupies.</summary>
    public int Z { get; set; }

    /// <summary>Back-rank tile this piece hauls minerals to (its spawn square).</summary>
    public int HomeX { get; set; }
    public int HomeZ { get; set; }

    public PawnState State { get; set; } = PawnState.Idle;

    /// <summary>Mineral patch tile this pawn is working on.</summary>
    public int TargetX { get; set; }
    public int TargetZ { get; set; }

    /// <summary>Time spent on the current mineral extraction.</summary>
    public double MineTimer { get; set; }

    /// <summary>Current in-progress single-tile step. Both zero when not stepping.</summary>
    public int StepDx { get; set; }
    public int StepDz { get; set; }
    public double StepProgress { get; set; }

    public bool IsStepping => StepDx != 0 || StepDz != 0;

    // Fast slide / hop movement for tall pieces (knight, bishop, rook, queen).
    public bool IsMoving { get; set; }
    public int MoveFromX { get; set; }
    public int MoveFromZ { get; set; }
    public int MoveToX { get; set; }
    public int MoveToZ { get; set; }
    public float MoveProgress { get; set; }
    public float MoveDuration { get; set; }
    public float MoveArcHeight { get; set; }

    /// <summary>Tile-space X (add 0.5 for cube center), interpolated while stepping or sliding.</summary>
    public float RenderX => IsMoving
        ? MoveFromX + (MoveToX - MoveFromX) * MoveProgress
        : X + StepDx * (float)StepProgress;

    /// <summary>Tile-space Z (add 0.5 for cube center), interpolated while stepping or sliding.</summary>
    public float RenderZ => IsMoving
        ? MoveFromZ + (MoveToZ - MoveFromZ) * MoveProgress
        : Z + StepDz * (float)StepProgress;

    /// <summary>Small vertical arc while a knight hops over the board.</summary>
    public float RenderYOffset => IsMoving ? MoveArcHeight * MathF.Sin(MoveProgress * MathF.PI) : 0f;
}
