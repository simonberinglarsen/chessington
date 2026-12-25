using Chessington.Core;

namespace Chessington.Bot;

/// <summary>
/// Read-only mirrors of the server's movement/occupancy rules (GameServer) plus the spatial
/// analysis the brain needs: legal moves from hypothetical tiles, one-move threat maps and
/// pawn travel distances.
/// </summary>
public static class BoardRules
{
    public const int Size = BoardGeometry.FloorSize;
    public const double Inf = double.PositiveInfinity;

    private static readonly int[] SpawnFileOrder = { 3, 4, 2, 5, 1, 6, 0, 7 }; // d,e,c,f,b,g,a,h

    public static readonly (int Dx, int Dz)[] KnightOffsets =
    {
        (1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2),
    };

    public static readonly (int Dx, int Dz)[] OrthDirs = { (1, 0), (-1, 0), (0, 1), (0, -1) };

    public static readonly (int Dx, int Dz)[] DiagDirs = { (1, 1), (1, -1), (-1, 1), (-1, -1) };

    public static readonly (int Dx, int Dz)[] Neighbours8 =
    {
        (-1, -1), (0, -1), (1, -1),
        (-1, 0), (1, 0),
        (-1, 1), (0, 1), (1, 1),
    };

    public static Team Other(Team team) => team == Team.White ? Team.Black : Team.White;

    public static bool IsTall(PieceKind kind) => kind != PieceKind.Pawn;

    /// <summary>Playable squares for pieces and pawns: the 8x8 board only, never the outer grass ring.</summary>
    public static bool InPlay(int x, int z) => BoardGeometry.InBoard(x, z);

    /// <summary>Same claim semantics as GameServer.PieceOccupies: current tile, a pawn's step target, a mover's destination.</summary>
    public static bool Occupies(Piece p, int x, int z)
    {
        if (p.X == x && p.Z == z)
            return true;
        if (p.IsStepping && p.X + p.StepDx == x && p.Z + p.StepDz == z)
            return true;
        if (p.IsMoving && p.MoveToX == x && p.MoveToZ == z)
            return true;
        return false;
    }

    public static bool HasPieceAt(Position pos, int x, int z, Team team, Piece? except = null)
    {
        foreach (Piece p in pos.World.Pieces)
        {
            if (p.Team == team && !ReferenceEquals(p, except) && Occupies(p, x, z))
                return true;
        }

        return false;
    }

    public static bool AnyPieceAt(Position pos, int x, int z, Piece? except = null)
    {
        foreach (Piece p in pos.World.Pieces)
        {
            if (!ReferenceEquals(p, except) && Occupies(p, x, z))
                return true;
        }

        return false;
    }

    public static Piece? PieceAt(Position pos, int x, int z, Team team, Piece? except = null)
    {
        foreach (Piece p in pos.World.Pieces)
        {
            if (p.Team == team && !ReferenceEquals(p, except) && Occupies(p, x, z))
                return p;
        }

        return null;
    }

    public static List<Piece> VictimsAt(Position pos, int x, int z, Team victimTeam)
    {
        var list = new List<Piece>();
        foreach (Piece p in pos.World.Pieces)
        {
            if (p.Team == victimTeam && Occupies(p, x, z))
                list.Add(p);
        }

        return list;
    }

    public static bool IsPathClear(Position pos, Piece mover, int fromX, int fromZ, int toX, int toZ)
    {
        int dx = Math.Sign(toX - fromX);
        int dz = Math.Sign(toZ - fromZ);
        int x = fromX + dx;
        int z = fromZ + dz;

        while (x != toX || z != toZ)
        {
            if (pos.World.MineralsAt(x, z) > 0 || AnyPieceAt(pos, x, z, mover))
                return false;
            x += dx;
            z += dz;
        }

        return true;
    }

    /// <summary>Mirrors GameServer.CanMove, but the piece may be considered standing on an arbitrary 'from' tile.</summary>
    public static bool CanMoveFrom(Position pos, Team team, Piece piece, int fromX, int fromZ, int toX, int toZ)
    {
        if (!InPlay(toX, toZ))
            return false;
        if (fromX == toX && fromZ == toZ)
            return false;
        if (pos.World.MineralsAt(toX, toZ) > 0)
            return false;
        if (HasPieceAt(pos, toX, toZ, team, piece))
            return false;

        int dx = toX - fromX;
        int dz = toZ - fromZ;
        int adx = Math.Abs(dx);
        int adz = Math.Abs(dz);

        return piece.Kind switch
        {
            PieceKind.Knight => (adx == 1 && adz == 2) || (adx == 2 && adz == 1),
            PieceKind.Bishop => adx == adz && adx > 0 && IsPathClear(pos, piece, fromX, fromZ, toX, toZ),
            PieceKind.Rook => (dx == 0 || dz == 0) && IsPathClear(pos, piece, fromX, fromZ, toX, toZ),
            PieceKind.Queen => (dx == 0 || dz == 0 || adx == adz) && IsPathClear(pos, piece, fromX, fromZ, toX, toZ),
            _ => false,
        };
    }

    public static bool CanMove(Position pos, Team team, Piece piece, int toX, int toZ) =>
        !piece.IsMoving && IsTall(piece.Kind) && CanMoveFrom(pos, team, piece, piece.X, piece.Z, toX, toZ);

    public static double MoveDuration(Piece piece, int fromX, int fromZ, int toX, int toZ)
    {
        if (piece.Kind == PieceKind.Knight)
            return Rules.KnightHopSeconds;

        int dist = Math.Max(Math.Abs(toX - fromX), Math.Abs(toZ - fromZ));
        return Math.Max(0.07, dist / (double)Rules.SlideSpeedTilesPerSecond);
    }

    private static (int Dx, int Dz)[] DirectionsFor(PieceKind kind) => kind switch
    {
        PieceKind.Bishop => DiagDirs,
        PieceKind.Rook => OrthDirs,
        _ => AllEight,
    };

    private static readonly (int Dx, int Dz)[] AllEight =
    {
        (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
    };

    /// <summary>Legal destinations for an idle tall piece of 'team' treated as standing on (fromX, fromZ).</summary>
    public static List<(int X, int Z)> LegalMovesFrom(Position pos, Team team, Piece piece, int fromX, int fromZ)
    {
        var moves = new List<(int X, int Z)>();
        if (!InPlay(fromX, fromZ) || !IsTall(piece.Kind))
            return moves;

        if (piece.Kind == PieceKind.Knight)
        {
            foreach (var (dx, dz) in KnightOffsets)
            {
                int tx = fromX + dx;
                int tz = fromZ + dz;
                if (CanMoveFrom(pos, team, piece, fromX, fromZ, tx, tz))
                    moves.Add((tx, tz));
            }

            return moves;
        }

        foreach (var (dx, dz) in DirectionsFor(piece.Kind))
        {
            int x = fromX + dx;
            int z = fromZ + dz;
            while (InPlay(x, z))
            {
                if (pos.World.MineralsAt(x, z) > 0)
                    break;
                if (HasPieceAt(pos, x, z, team, piece))
                    break;

                if (AnyPieceAt(pos, x, z, piece))
                {
                    // First piece on the ray: capturable if it is not ours (already excluded above).
                    if (CanMoveFrom(pos, team, piece, fromX, fromZ, x, z))
                        moves.Add((x, z));
                    break;
                }

                moves.Add((x, z));
                x += dx;
                z += dz;
            }
        }

        return moves;
    }

    public static List<(int X, int Z)> LegalMoves(Position pos, Team team, Piece piece)
    {
        if (piece.IsMoving || piece.Team != team)
            return new List<(int X, int Z)>();
        return LegalMovesFrom(pos, team, piece, piece.X, piece.Z);
    }

    /// <summary>Every tile where this piece can be captured right now (current tile, step target, move destination).</summary>
    public static List<(int X, int Z)> CapturableTiles(Piece p)
    {
        var tiles = new List<(int X, int Z)>(3) { (p.X, p.Z) };
        if (p.IsStepping)
            tiles.Add((p.X + p.StepDx, p.Z + p.StepDz));
        if (p.IsMoving && (p.MoveToX != p.X || p.MoveToZ != p.Z))
            tiles.Add((p.MoveToX, p.MoveToZ));
        return tiles;
    }

    /// <summary>
    /// Earliest time (seconds from now, including remaining flight time of movers) at which each tile
    /// can be captured by a tall piece of 'byTeam'. Tiles not reachable in one move stay +Infinity.
    /// </summary>
    public static double[,] ComputeReach(Position pos, Team byTeam)
    {
        var reach = new double[Size, Size];
        for (int z = 0; z < Size; z++)
            for (int x = 0; x < Size; x++)
                reach[x, z] = Inf;

        foreach (Piece piece in pos.World.Pieces)
        {
            if (piece.Team != byTeam || !IsTall(piece.Kind))
                continue;

            int sx, sz;
            double baseDelay;
            if (piece.IsMoving)
            {
                sx = piece.MoveToX;
                sz = piece.MoveToZ;
                baseDelay = Math.Max(0, piece.MoveDuration * (1f - piece.MoveProgress));
            }
            else
            {
                sx = piece.X;
                sz = piece.Z;
                baseDelay = 0;
            }

            if (piece.Kind == PieceKind.Knight)
            {
                foreach (var (dx, dz) in KnightOffsets)
                {
                    int tx = sx + dx;
                    int tz = sz + dz;
                    if (!InPlay(tx, tz) || pos.World.MineralsAt(tx, tz) > 0)
                        continue;
                    if (HasPieceAt(pos, tx, tz, byTeam, piece))
                        continue;
                    double t = baseDelay + Rules.KnightHopSeconds;
                    if (t < reach[tx, tz])
                        reach[tx, tz] = t;
                }

                continue;
            }

            foreach (var (dx, dz) in DirectionsFor(piece.Kind))
            {
                int x = sx + dx;
                int z = sz + dz;
                int dist = 1;
                while (InPlay(x, z))
                {
                    if (pos.World.MineralsAt(x, z) > 0)
                        break;
                    if (HasPieceAt(pos, x, z, byTeam, piece))
                        break;

                    double t = baseDelay + Math.Max(0.07, dist / (double)Rules.SlideSpeedTilesPerSecond);
                    if (t < reach[x, z])
                        reach[x, z] = t;

                    if (AnyPieceAt(pos, x, z, piece))
                        break;

                    x += dx;
                    z += dz;
                    dist++;
                }
            }
        }

        return reach;
    }

    /// <summary>Minimum one-move duration for the victim to leave its current tile (Infinity when it has no move).</summary>
    public static double FastestEscapeDuration(Position pos, Piece victim)
    {
        double best = Inf;
        foreach (var (x, z) in LegalMoves(pos, victim.Team, victim))
        {
            double d = MoveDuration(victim, victim.X, victim.Z, x, z);
            if (d < best)
                best = d;
        }

        return best;
    }

    // ------------------------------------------------------------------ pawns

    public static bool IsAdjacent(int x, int z, int tx, int tz)
    {
        int dx = Math.Abs(x - tx);
        int dz = Math.Abs(z - tz);
        return dx <= 1 && dz <= 1 && (dx != 0 || dz != 0);
    }

    public static bool IsBlockedForPawn(Position pos, Piece mover, int x, int z)
    {
        if (!InPlay(x, z))
            return true;
        if (pos.World.MineralsAt(x, z) > 0)
            return true;

        foreach (Piece p in pos.World.Pieces)
        {
            if (ReferenceEquals(p, mover))
                continue;
            if (Occupies(p, x, z))
                return true;
            if (p.Kind == PieceKind.Pawn && p.HomeX == x && p.HomeZ == z)
                return true;
        }

        return false;
    }

    /// <summary>BFS step count for a pawn to reach any tile adjacent to the patch, or -1 if unreachable.</summary>
    public static int PawnStepsToAdjacent(Position pos, Piece pawn, int targetX, int targetZ)
    {
        if (IsAdjacent(pawn.X, pawn.Z, targetX, targetZ))
            return 0;

        var dist = new int[Size, Size];
        for (int z = 0; z < Size; z++)
            for (int x = 0; x < Size; x++)
                dist[x, z] = -1;

        var queue = new Queue<(int X, int Z)>();
        dist[pawn.X, pawn.Z] = 0;
        queue.Enqueue((pawn.X, pawn.Z));

        while (queue.Count > 0)
        {
            var (cx, cz) = queue.Dequeue();
            foreach (var (dx, dz) in Neighbours8)
            {
                int nx = cx + dx;
                int nz = cz + dz;
                if (!InPlay(nx, nz) || dist[nx, nz] >= 0)
                    continue;
                if (IsBlockedForPawn(pos, pawn, nx, nz))
                    continue;

                dist[nx, nz] = dist[cx, cz] + 1;
                if (IsAdjacent(nx, nz, targetX, targetZ))
                    return dist[nx, nz];
                queue.Enqueue((nx, nz));
            }
        }

        return -1;
    }

    /// <summary>Fastest enemy arrival at any free tile adjacent to the patch (Infinity if none can reach it in one move).</summary>
    public static double AdjacentThreat(Position pos, int patchX, int patchZ, double[,] enemyReach)
    {
        double best = Inf;
        foreach (var (dx, dz) in Neighbours8)
        {
            int x = patchX + dx;
            int z = patchZ + dz;
            if (!InPlay(x, z) || pos.World.MineralsAt(x, z) > 0)
                continue;
            double t = enemyReach[x, z];
            if (t < best)
                best = t;
        }

        return best;
    }

    /// <summary>First free back-rank spawn tile in the server's order (d,e,c,f,b,g,a,h), or null when full.</summary>
    public static (int X, int Z)? FreeSpawnSpot(Position pos, Team team)
    {
        int z = team == Team.White ? BoardGeometry.BoardMax : BoardGeometry.BoardMin;

        foreach (int file in SpawnFileOrder)
        {
            int x = BoardGeometry.BoardMin + file;
            bool occupied = false;
            foreach (Piece p in pos.World.Pieces)
            {
                if (Occupies(p, x, z) || (p.Kind == PieceKind.Pawn && p.HomeX == x && p.HomeZ == z))
                {
                    occupied = true;
                    break;
                }
            }

            if (!occupied)
                return (x, z);
        }

        return null;
    }
}
