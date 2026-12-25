using Chessington.Core;

namespace Chessington.Server;

/// <summary>
/// Authoritative game state and simulation. Runs headless or embedded inside a client process.
/// </summary>
public sealed class GameServer
{
    private static readonly int[] SpawnFileOrder = { 3, 4, 2, 5, 1, 6, 0, 7 }; // d,e,c,f,b,g,a,h

    private readonly Dictionary<Team, int> _minerals = new()
    {
        [Team.White] = 0,
        [Team.Black] = 0,
    };

    private readonly Dictionary<Team, int> _mineralsMined = new() { [Team.White] = 0, [Team.Black] = 0 };
    private readonly Dictionary<Team, int> _piecesBought = new() { [Team.White] = 0, [Team.Black] = 0 };
    private readonly Dictionary<Team, int> _piecesLost = new() { [Team.White] = 0, [Team.Black] = 0 };

    public GameServer(World world, int startingMinerals = -1)
    {
        World = world;
        int start = startingMinerals >= 0 ? startingMinerals : Rules.StartingMinerals;
        _minerals[Team.White] = start;
        _minerals[Team.Black] = start;
    }

    /// <summary>Fired when a sliding/hoping piece lands on an enemy piece: (captured team, tile X, tile Z).</summary>
    public event Action<Team, int, int>? PieceCaptured;

    /// <summary>Set once a team has no pieces left; the other team wins.</summary>
    public Team? Winner { get; private set; }

    public World World { get; }

    /// <summary>Simulation time in seconds.</summary>
    public double Time { get; private set; }

    /// <summary>Host-and-play entry point: a server with a local world.</summary>
    public static GameServer CreateLocal() => new(World.CreateStandard());

    public int GetMinerals(Team team) => _minerals[team];

    public int GetMineralsMined(Team team) => _mineralsMined[team];

    public int GetPiecesBought(Team team) => _piecesBought[team];

    public int GetPiecesLost(Team team) => _piecesLost[team];

    public int GetPiecesAlive(Team team)
    {
        int count = 0;
        foreach (Piece piece in World.Pieces)
        {
            if (piece.Team == team)
                count++;
        }

        return count;
    }

    public void AddMinerals(Team team, int amount) => _minerals[team] += amount;

    public bool TrySpendMinerals(Team team, int amount)
    {
        if (amount < 0 || _minerals[team] < amount)
            return false;

        _minerals[team] -= amount;
        return true;
    }

    /// <summary>Orders one of the team's pawns to mine a mineral patch until it is empty.</summary>
    public bool TryOrderMine(Team team, Piece pawn, int targetX, int targetZ)
    {
        if (pawn.Team != team || pawn.Kind != PieceKind.Pawn)
            return false;

        // Pieces and pawns never leave the 8x8 board (the outer ring is for the first-person player only).
        if (!BoardGeometry.InBoard(targetX, targetZ) || !World.HasMinerals(targetX, targetZ))
            return false;

        // Never drop a diamond that is already being hauled home.
        if (pawn.State == PawnState.ToHome)
            return false;

        pawn.TargetX = targetX;
        pawn.TargetZ = targetZ;
        pawn.State = PawnState.ToMine;
        pawn.MineTimer = 0;
        return true;
    }

    /// <summary>Buys a piece and spawns it on the first free square of the team's back rank.</summary>
    public bool TryBuy(Team team, PieceKind kind)
    {
        int cost = Rules.CostOf(kind);
        if (_minerals[team] < cost)
            return false;

        var spawn = FindSpawnTile(team);
        if (spawn is null)
            return false;

        _minerals[team] -= cost;
        World.AddPiece(team, kind, spawn.Value.X, spawn.Value.Z);
        _piecesBought[team]++;
        return true;
    }

    /// <summary>Checks a chess-style destination on the 8x8 board for a knight, bishop, rook or queen.</summary>
    public bool CanMove(Team team, Piece piece, int toX, int toZ)
    {
        if (piece.Team != team || piece.IsMoving || !World.Pieces.Contains(piece))
            return false;

        // No piece may leave the 8x8 board: the outer grass ring is not a playable square.
        if (!BoardGeometry.InBoard(toX, toZ))
            return false;

        if (piece.X == toX && piece.Z == toZ)
            return false;

        // Nobody may move onto or land on a mineral patch.
        if (World.MineralsAt(toX, toZ) > 0)
            return false;

        // Own pieces cannot be captured or overlapped.
        if (HasPieceAt(toX, toZ, piece.Team))
            return false;

        int dx = toX - piece.X;
        int dz = toZ - piece.Z;
        int adx = Math.Abs(dx);
        int adz = Math.Abs(dz);

        switch (piece.Kind)
        {
            case PieceKind.Knight:
                // L-shape; jumps over minerals and pieces.
                return (adx == 1 && adz == 2) || (adx == 2 && adz == 1);

            case PieceKind.Bishop:
                return adx == adz && IsPathClear(piece, toX, toZ);

            case PieceKind.Rook:
                return (dx == 0 || dz == 0) && IsPathClear(piece, toX, toZ);

            case PieceKind.Queen:
                return (dx == 0 || dz == 0 || adx == adz) && IsPathClear(piece, toX, toZ);

            default:
                return false; // pawns use TryOrderMine
        }
    }

    /// <summary>
    /// Starts a fast move for a knight/bishop/rook/queen. Sliding pieces glide to the destination
    /// and the knight hops in an arc; captures are resolved on arrival in Tick.
    /// </summary>
    public bool TryMovePiece(Team team, Piece piece, int toX, int toZ)
    {
        if (!CanMove(team, piece, toX, toZ))
            return false;

        int distance = Math.Max(Math.Abs(toX - piece.X), Math.Abs(toZ - piece.Z));
        bool knight = piece.Kind == PieceKind.Knight;

        piece.MoveFromX = piece.X;
        piece.MoveFromZ = piece.Z;
        piece.MoveToX = toX;
        piece.MoveToZ = toZ;
        piece.MoveProgress = 0f;
        piece.MoveDuration = knight
            ? Rules.KnightHopSeconds
            : MathF.Max(0.07f, distance / Rules.SlideSpeedTilesPerSecond);
        piece.MoveArcHeight = knight ? Rules.KnightHopHeight : 0f;
        piece.IsMoving = true;
        return true;
    }

    private void CompleteMove(Piece piece)
    {
        int toX = piece.MoveToX;
        int toZ = piece.MoveToZ;

        var captured = new List<Piece>();
        foreach (Piece other in World.Pieces)
        {
            // A piece occupies its current tile, a pawn its in-progress step target, a slider its destination.
            if (!ReferenceEquals(other, piece) && other.Team != piece.Team && PieceOccupies(other, toX, toZ))
                captured.Add(other);
        }

        foreach (Piece other in captured)
        {
            World.RemovePiece(other);
            _piecesLost[other.Team]++;
            PieceCaptured?.Invoke(other.Team, toX, toZ);
        }

        piece.X = toX;
        piece.Z = toZ;
        piece.IsMoving = false;
        piece.MoveProgress = 0f;
        piece.MoveArcHeight = 0f;

        if (captured.Count > 0)
            UpdateWinner();
    }

    /// <summary>Win condition: a team with no pieces remaining loses.</summary>
    private void UpdateWinner()
    {
        if (Winner is not null)
            return;

        bool whiteAlive = false;
        bool blackAlive = false;
        foreach (Piece piece in World.Pieces)
        {
            if (piece.Team == Team.White)
                whiteAlive = true;
            else
                blackAlive = true;
        }

        if (!whiteAlive && blackAlive)
            Winner = Team.Black;
        else if (!blackAlive && whiteAlive)
            Winner = Team.White;
    }

    /// <summary>
    /// True when a piece claims a tile: its current square, a pawn's in-progress step target,
    /// or a sliding/hoping piece's reserved destination. Guarantees one piece per square.
    /// </summary>
    private static bool PieceOccupies(Piece piece, int x, int z)
    {
        if (piece.X == x && piece.Z == z)
            return true;

        if (piece.IsStepping && piece.X + piece.StepDx == x && piece.Z + piece.StepDz == z)
            return true;

        if (piece.IsMoving && piece.MoveToX == x && piece.MoveToZ == z)
            return true;

        return false;
    }

    private bool HasPieceAt(int x, int z, Team team)
    {
        foreach (Piece piece in World.Pieces)
        {
            if (piece.Team == team && PieceOccupies(piece, x, z))
                return true;
        }

        return false;
    }

    private bool AnyPieceAt(int x, int z)
    {
        foreach (Piece piece in World.Pieces)
        {
            if (PieceOccupies(piece, x, z))
                return true;
        }

        return false;
    }

    /// <summary>Sliding pieces need every tile strictly between origin and destination free of minerals and pieces.</summary>
    private bool IsPathClear(Piece piece, int toX, int toZ)
    {
        int dx = Math.Sign(toX - piece.X);
        int dz = Math.Sign(toZ - piece.Z);
        int x = piece.X + dx;
        int z = piece.Z + dz;

        while (x != toX || z != toZ)
        {
            if (World.MineralsAt(x, z) > 0 || AnyPieceAt(x, z))
                return false;

            x += dx;
            z += dz;
        }

        return true;
    }

    public (int X, int Z)? FindSpawnTile(Team team)
    {
        int z = team == Team.White ? BoardGeometry.BoardMax : BoardGeometry.BoardMin;

        foreach (int file in SpawnFileOrder)
        {
            int x = BoardGeometry.BoardMin + file;
            if (!IsOccupied(x, z))
                return (x, z);
        }

        return null;
    }

    private bool IsOccupied(int x, int z)
    {
        foreach (Piece piece in World.Pieces)
        {
            if (PieceOccupies(piece, x, z))
                return true;

            // Keep pawn home tiles free so hauling pawns can always deliver.
            if (piece.Kind == PieceKind.Pawn && piece.HomeX == x && piece.HomeZ == z)
                return true;
        }

        return false;
    }

    public void Tick(double deltaSeconds)
    {
        if (deltaSeconds <= 0)
            return;

        // Clamp big hitches so a lag spike does not teleport pawns.
        double dt = Math.Min(deltaSeconds, 0.25);
        Time += deltaSeconds;

        List<Piece>? arrived = null;
        for (int i = 0; i < World.Pieces.Count; i++)
        {
            Piece piece = World.Pieces[i];
            if (piece.Kind == PieceKind.Pawn)
            {
                TickPawn(piece, dt);
            }
            else if (piece.IsMoving)
            {
                piece.MoveProgress += (float)(dt / Math.Max(piece.MoveDuration, 0.01f));
                if (piece.MoveProgress >= 1f)
                {
                    piece.MoveProgress = 1f;
                    arrived ??= new List<Piece>();
                    arrived.Add(piece);
                }
            }
        }

        if (arrived is not null)
        {
            foreach (Piece piece in arrived)
                CompleteMove(piece);
        }
    }

    private static readonly (int Dx, int Dz)[] Neighbours8 =
    {
        (-1, -1), (0, -1), (1, -1),
        (-1, 0),           (1, 0),
        (-1, 1),  (0, 1),  (1, 1),
    };

    private void TickPawn(Piece pawn, double dt)
    {
        if (pawn.IsStepping)
        {
            pawn.StepProgress += dt / Rules.SecondsPerTile;
            if (pawn.StepProgress < 1.0)
                return;

            // Arrived on the next tile.
            pawn.X += pawn.StepDx;
            pawn.Z += pawn.StepDz;
            pawn.StepDx = 0;
            pawn.StepDz = 0;
            pawn.StepProgress = 0;
        }

        switch (pawn.State)
        {
            case PawnState.Idle:
                return;

            case PawnState.ToMine:
                if (!World.HasMinerals(pawn.TargetX, pawn.TargetZ))
                {
                    pawn.State = PawnState.Idle;
                    return;
                }

                // Mineral patches can no longer be stood on: mine from an adjacent tile.
                if (IsAdjacent(pawn.X, pawn.Z, pawn.TargetX, pawn.TargetZ))
                {
                    pawn.State = PawnState.Mining;
                    pawn.MineTimer = 0;
                    return;
                }

                TryStepToward(pawn, (x, z) => IsAdjacent(x, z, pawn.TargetX, pawn.TargetZ));
                return;

            case PawnState.Mining:
                if (!World.HasMinerals(pawn.TargetX, pawn.TargetZ))
                {
                    pawn.State = PawnState.Idle;
                    return;
                }

                pawn.MineTimer += dt;
                if (pawn.MineTimer < Rules.SecondsPerMineral)
                    return;

                pawn.MineTimer = 0;
                if (World.TryTakeMineral(pawn.TargetX, pawn.TargetZ))
                    pawn.State = PawnState.ToHome;
                else
                    pawn.State = PawnState.Idle;

                return;

            case PawnState.ToHome:
                if (pawn.X == pawn.HomeX && pawn.Z == pawn.HomeZ)
                {
                    AddMinerals(pawn.Team, 1);
                    _mineralsMined[pawn.Team]++;
                    pawn.State = World.HasMinerals(pawn.TargetX, pawn.TargetZ) ? PawnState.ToMine : PawnState.Idle;
                    return;
                }

                TryStepToward(pawn, (x, z) => x == pawn.HomeX && z == pawn.HomeZ);
                return;
        }
    }

    private static bool IsAdjacent(int x, int z, int tx, int tz)
    {
        int dx = Math.Abs(x - tx);
        int dz = Math.Abs(z - tz);
        return dx <= 1 && dz <= 1 && (dx != 0 || dz != 0);
    }

    /// <summary>
    /// A pawn cannot enter mineral patches, any tile occupied/reserved by another piece (one piece
    /// per square — no stacking pawns), or another pawn's home square.
    /// </summary>
    private bool IsBlockedForPawn(Piece mover, int x, int z)
    {
        // Pawns are confined to the 8x8 board as well.
        if (!BoardGeometry.InBoard(x, z))
            return true;

        if (World.MineralsAt(x, z) > 0)
            return true;

        foreach (Piece piece in World.Pieces)
        {
            if (ReferenceEquals(piece, mover))
                continue;

            if (PieceOccupies(piece, x, z))
                return true;

            if (piece.Kind == PieceKind.Pawn && piece.HomeX == x && piece.HomeZ == z)
                return true;
        }

        return false;
    }

    /// <summary>BFS one tile-step along the shortest 8-way path to any tile matching the goal.</summary>
    private bool TryStepToward(Piece pawn, Func<int, int, bool> isGoal)
    {
        int startX = pawn.X;
        int startZ = pawn.Z;
        if (isGoal(startX, startZ))
            return false;

        const int size = BoardGeometry.FloorSize;
        var visited = new bool[size, size];
        var parent = new (int X, int Z)[size, size];
        var queue = new Queue<(int X, int Z)>();

        visited[startX, startZ] = true;
        queue.Enqueue((startX, startZ));
        (int X, int Z)? found = null;

        while (queue.Count > 0 && found is null)
        {
            var (cx, cz) = queue.Dequeue();
            foreach (var (dx, dz) in Neighbours8)
            {
                int nx = cx + dx;
                int nz = cz + dz;
                if (!BoardGeometry.InFloor(nx, nz) || visited[nx, nz])
                    continue;

                if (IsBlockedForPawn(pawn, nx, nz))
                    continue;

                visited[nx, nz] = true;
                parent[nx, nz] = (cx, cz);

                if (isGoal(nx, nz))
                {
                    found = (nx, nz);
                    break;
                }

                queue.Enqueue((nx, nz));
            }
        }

        if (found is null)
            return false;

        var cur = found.Value;
        while (parent[cur.X, cur.Z] != (startX, startZ))
            cur = parent[cur.X, cur.Z];

        pawn.StepDx = cur.X - startX;
        pawn.StepDz = cur.Z - startZ;
        pawn.StepProgress = 0;
        return true;
    }
}
