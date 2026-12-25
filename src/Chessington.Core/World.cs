namespace Chessington.Core;

/// <summary>
/// The 14x14 voxel floor: mineral patches, pieces, and their work state.
/// </summary>
public sealed class World
{
    private readonly int[,] _minerals = new int[BoardGeometry.FloorSize, BoardGeometry.FloorSize];
    private readonly List<Piece> _pieces = new();
    private int _nextPieceId = 1;

    public IReadOnlyList<Piece> Pieces => _pieces;

    public int MineralsAt(int x, int z)
    {
        if (!BoardGeometry.InFloor(x, z))
            return 0;

        return _minerals[x, z];
    }

    public bool HasMinerals(int x, int z) => MineralsAt(x, z) > 0;

    /// <summary>Removes one mineral from the patch on the given floor cell.</summary>
    public bool TryTakeMineral(int x, int z)
    {
        if (!BoardGeometry.InFloor(x, z) || _minerals[x, z] <= 0)
            return false;

        _minerals[x, z]--;
        return true;
    }

    public Piece AddPiece(Team team, PieceKind kind, int x, int z)
    {
        var piece = new Piece(_nextPieceId++, team, kind, x, z);
        _pieces.Add(piece);
        return piece;
    }

    public Piece AddPiece(Team team, PieceKind kind, string square)
    {
        var (x, z) = BoardGeometry.SquareToFloor(square);
        return AddPiece(team, kind, x, z);
    }

    /// <summary>Removes a piece from the world (e.g. when it is captured).</summary>
    public bool RemovePiece(Piece piece) => _pieces.Remove(piece);

    /// <summary>Adds a piece with a pre-assigned id (used when syncing a mirror world from snapshots).</summary>
    public void AddExistingPiece(Piece piece)
    {
        _pieces.Add(piece);
        if (piece.Id >= _nextPieceId)
            _nextPieceId = piece.Id + 1;
    }

    public void SetMinerals(int x, int z, int amount)
    {
        if (BoardGeometry.InFloor(x, z))
            _minerals[x, z] = Math.Max(0, amount);
    }

    public void ClearMinerals()
    {
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
                _minerals[x, z] = 0;
        }
    }

    public void ClearPieces() => _pieces.Clear();

    /// <summary>Standard starting setup: two pawns each on d/e home squares, mineral band on ranks 4 and 5.</summary>
    public static World CreateStandard()
    {
        var world = new World();

        for (int rank = 4; rank <= 5; rank++)
        {
            for (int file = 0; file < BoardGeometry.BoardSize; file++)
            {
                int x = BoardGeometry.BoardMin + file;
                int z = BoardGeometry.BoardMin + (BoardGeometry.BoardSize - rank);
                world._minerals[x, z] = Rules.MineralsPerPatch;
            }
        }

        world.AddPiece(Team.White, PieceKind.Pawn, "d1");
        world.AddPiece(Team.White, PieceKind.Pawn, "e1");
        world.AddPiece(Team.Black, PieceKind.Pawn, "d8");
        world.AddPiece(Team.Black, PieceKind.Pawn, "e8");

        return world;
    }
}
