using Chessington.Core;

namespace Chessington.Bot;

/// <summary>
/// The AI brain. Pure decision layer: Position in, BotCommands out. It combines
///  - rules: economy/build order, pawn-to-patch assignment, coverage-based guarding, capture priority
///  - lookahead: capture exchanges simulated on the real GameServer rules, escape-time checks
///  - human-like limits: reaction delay per new intent and a minimum gap between commands.
/// </summary>
public sealed class BotBrain
{
    private readonly record struct Proposal(string Key, int Priority, BotCommand Command);

    private const double Eps = 1e-9;

    private readonly Team _me;
    private readonly Team _opp;
    private readonly BotOptions _opt;
    private readonly PieceKind[] _queue;
    private int _queueIndex;

    private readonly int _holeX;
    private readonly int _holeZ;
    private readonly bool _focusHole;
    private bool _holeCleared;

    private readonly HashSet<int> _guardIds = new();
    private bool _guardAssigned;

    private readonly Dictionary<string, double> _firstSeen = new();
    private readonly Dictionary<int, double> _pieceBlockedUntil = new();
    private double _nextCommandAt;
    private double _buyBlockedUntil;

    public Team Team => _me;
    public Opening Opening => _opt.Opening;
    public BotOptions Options => _opt;

    /// <summary>Hole tile this opening digs (d4 for White, d5 for Black).</summary>
    public (int X, int Z) Hole => (_holeX, _holeZ);

    public BotBrain(Team team, BotOptions options)
    {
        _me = team;
        _opp = BoardRules.Other(team);
        _opt = options;
        _queue = Openings.QueueFor(options.Opening);

        var hole = BoardGeometry.SquareToFloor(team == Team.White ? "d4" : "d5");
        _holeX = hole.X;
        _holeZ = hole.Z;
        _focusHole = options.FocusHole;
    }

    /// <summary>Called once per snapshot (or simulation tick). Returns zero or one command.</summary>
    public IReadOnlyList<BotCommand> Think(Position pos)
    {
        if (pos.Winner is not null || pos.Waiting || pos.Countdown > 0)
        {
            ClearScheduling();
            return Array.Empty<BotCommand>();
        }

        double now = pos.MatchSeconds;

        if (_focusHole && !_holeCleared && pos.World.MineralsAt(_holeX, _holeZ) == 0)
            _holeCleared = true;

        AssignGuardRole(pos);

        List<Proposal> proposals = BuildProposals(pos);

        // New intents start their reaction clock now; vanished intents are dropped.
        if (_firstSeen.Count > 0)
        {
            var live = new HashSet<string>();
            foreach (Proposal p in proposals)
                live.Add(p.Key);
            var dead = new List<string>();
            foreach (string key in _firstSeen.Keys)
            {
                if (!live.Contains(key))
                    dead.Add(key);
            }

            foreach (string key in dead)
                _firstSeen.Remove(key);
        }

        foreach (Proposal p in proposals)
        {
            if (!_firstSeen.ContainsKey(p.Key))
                _firstSeen[p.Key] = now;
        }

        if (now + Eps < _nextCommandAt)
            return Array.Empty<BotCommand>();

        proposals.Sort((a, b) =>
        {
            int c = b.Priority.CompareTo(a.Priority);
            return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
        });

        foreach (Proposal p in proposals)
        {
            if (now + Eps < _firstSeen[p.Key] + _opt.ReactionDelay)
                continue;

            if (p.Command.Type == BotCommandType.Buy)
            {
                if (now + Eps < _buyBlockedUntil)
                    continue;
            }
            else if (_pieceBlockedUntil.TryGetValue(p.Command.PieceId, out double blockUntil) && now + Eps < blockUntil)
            {
                continue;
            }

            Issue(now, p);
            return new[] { p.Command };
        }

        return Array.Empty<BotCommand>();
    }

    private void Issue(double now, Proposal p)
    {
        if (p.Command.Type == BotCommandType.Buy)
        {
            _buyBlockedUntil = now + _opt.LockSeconds;
            if (p.Key.StartsWith("buy:q:", StringComparison.Ordinal))
                _queueIndex++;
        }
        else
        {
            _pieceBlockedUntil[p.Command.PieceId] = now + _opt.LockSeconds;
        }

        _nextCommandAt = now + _opt.CommandInterval;
        _firstSeen.Remove(p.Key);
    }

    private void ClearScheduling()
    {
        _firstSeen.Clear();
        _pieceBlockedUntil.Clear();
        _nextCommandAt = 0;
        _buyBlockedUntil = 0;
    }

    private void AssignGuardRole(Position pos)
    {
        if (_guardAssigned || !_opt.UseGuard || _opt.Opening != Opening.HoleKnight)
            return;

        foreach (Piece p in pos.World.Pieces)
        {
            if (p.Team == _me && BoardRules.IsTall(p.Kind))
            {
                _guardIds.Add(p.Id);
                _guardAssigned = true;
                return;
            }
        }
    }

    // ------------------------------------------------------------------ proposal generation

    private List<Proposal> BuildProposals(Position pos)
    {
        var list = new List<Proposal>();
        double[,] enemyReach = BoardRules.ComputeReach(pos, _opp);

        AddPurchaseProposals(pos, list);
        AddPawnProposals(pos, list, enemyReach);
        AddTallProposals(pos, list, enemyReach);
        return list;
    }

    private void AddPurchaseProposals(Position pos, List<Proposal> list)
    {
        int myTall = 0, oppTall = 0;
        foreach (Piece p in pos.World.Pieces)
        {
            if (p.Team == _me && BoardRules.IsTall(p.Kind)) myTall++;
            else if (p.Team == _opp && BoardRules.IsTall(p.Kind)) oppTall++;
        }

        int minerals = pos.MineralsOf(_me);

        // Adaptation: we have no tall piece yet and the opponent already has one (a knight rush
        // heading for our undefended pawns) -> buy one defensive knight, then resume the plan.
        // Once we own a tall piece the build queue continues; otherwise we would never afford
        // the rook/queen the opening is saving for.
        if (_opt.Adaptive && myTall == 0 && oppTall > 0)
        {
            if (minerals >= Rules.CostOf(PieceKind.Knight) && BoardRules.FreeSpawnSpot(pos, _me) is not null)
                list.Add(new Proposal("buy:def:knight", 60, BotCommand.Buy(PieceKind.Knight)));
            return;
        }

        int idx = Math.Min(_queueIndex, _queue.Length - 1);
        PieceKind kind = _queue[idx];
        if (minerals >= Rules.CostOf(kind) && BoardRules.FreeSpawnSpot(pos, _me) is not null)
            list.Add(new Proposal($"buy:q:{idx}:{(int)kind}", 50, BotCommand.Buy(kind)));
    }

    private void AddPawnProposals(Position pos, List<Proposal> list, double[,] enemyReach)
    {
        foreach (Piece pawn in pos.World.Pieces)
        {
            if (pawn.Team != _me || pawn.Kind != PieceKind.Pawn || pawn.State != PawnState.Idle)
                continue;

            (int X, int Z)? patch = ChoosePatch(pos, pawn, enemyReach);
            if (patch is null)
                continue;

            list.Add(new Proposal($"mine:{pawn.Id}:{patch.Value.X}:{patch.Value.Z}", 40,
                BotCommand.Mine(pawn.Id, patch.Value.X, patch.Value.Z)));
        }
    }

    private (int X, int Z)? ChoosePatch(Position pos, Piece pawn, double[,] enemyReach)
    {
        (int X, int Z)? best = null;
        double bestScore = double.NegativeInfinity;
        bool holeAlive = pos.World.MineralsAt(_holeX, _holeZ) > 0;

        for (int z = 0; z < BoardRules.Size; z++)
        {
            for (int x = 0; x < BoardRules.Size; x++)
            {
                int count = pos.World.MineralsAt(x, z);
                if (count <= 0)
                    continue;

                bool isHole = x == _holeX && z == _holeZ;
                bool forceHole = _focusHole && holeAlive && isHole;

                int crowd = 0;
                foreach (Piece p in pos.World.Pieces)
                {
                    if (p.Team == _me && p.Kind == PieceKind.Pawn && !ReferenceEquals(p, pawn)
                        && p.State != PawnState.Idle && p.TargetX == x && p.TargetZ == z)
                        crowd++;
                }

                if (crowd > 0 && !forceHole)
                    continue;

                int steps = BoardRules.PawnStepsToAdjacent(pos, pawn, x, z);
                if (steps < 0)
                    continue;

                double score = 6.0 + 1.2 * count - 1.3 * steps;

                // Lanes: sliders can only cross the mineral band once both patches in a file are
                // gone (or a diagonal gap opens). Favour finishing a file whose partner patch is
                // already empty, and patches whose partner is being cleared.
                if (z is 6 or 7)
                {
                    int partner = pos.World.MineralsAt(x, 13 - z);
                    score += (Rules.MineralsPerPatch - partner) * 1.2;
                    if (partner == 0)
                        score += 5.0;
                }

                double threat = BoardRules.AdjacentThreat(pos, x, z, enemyReach);
                if (!double.IsInfinity(threat))
                    score -= forceHole ? 2.0 : 5.0;

                if (forceHole)
                    score += 60.0;
                else if (_focusHole && isHole && holeAlive)
                    score -= 20.0; // one pawn digs the hole, the other spreads out

                if (score > bestScore)
                {
                    bestScore = score;
                    best = (x, z);
                }
            }
        }

        return best;
    }

    private void AddTallProposals(Position pos, List<Proposal> list, double[,] enemyReach)
    {
        double baseline = double.NaN;
        IReadOnlyList<Piece> pieces = pos.World.Pieces;

        foreach (Piece piece in pieces)
        {
            if (piece.Team != _me || !BoardRules.IsTall(piece.Kind) || piece.IsMoving)
                continue;

            List<(int X, int Z)> moves = BoardRules.LegalMovesFrom(pos, _me, piece, piece.X, piece.Z);

            // ---- captures
            Proposal? bestCapture = null;
            double bestCaptureScore = double.NegativeInfinity;

            foreach (var (tx, tz) in moves)
            {
                List<Piece> victims = BoardRules.VictimsAt(pos, tx, tz, _opp);
                if (victims.Count == 0)
                    continue;

                if (_opt.UseEscapeModel && _opt.OpponentReactionDelay > 0)
                {
                    double arrive = BoardRules.MoveDuration(piece, piece.X, piece.Z, tx, tz);
                    bool escapes = false;
                    foreach (Piece v in victims)
                    {
                        if (!BoardRules.IsTall(v.Kind) || v.IsMoving)
                            continue; // pawns cannot dodge; a mover still occupies its origin
                        double esc = BoardRules.FastestEscapeDuration(pos, v);
                        if (!double.IsInfinity(esc) && _opt.OpponentReactionDelay + esc < arrive - 1e-3)
                        {
                            escapes = true;
                            break;
                        }
                    }

                    if (escapes)
                        continue;
                }

                double score;
                if (_opt.UseLookahead)
                {
                    score = Lookahead.PreviewCapture(pos, _me, piece, tx, tz);
                }
                else
                {
                    if (double.IsNaN(baseline))
                        baseline = Evaluation.Evaluate(pos, _me);
                    double gain = 0;
                    foreach (Piece v in victims)
                        gain += Evaluation.PieceValue(v.Kind);
                    score = baseline + gain;
                }

                if (double.IsNaN(baseline))
                    baseline = Evaluation.Evaluate(pos, _me);

                if (score <= baseline + 0.05)
                    continue;

                if (score > bestCaptureScore)
                {
                    bestCaptureScore = score;
                    bestCapture = new Proposal($"move:{piece.Id}:{tx}:{tz}", 100, BotCommand.Move(piece.Id, tx, tz));
                }
            }

            if (bestCapture is not null)
            {
                list.Add(bestCapture.Value);
                continue;
            }

            // ---- guard / hunter movement
            (int X, int Z)? step = ChooseNonCaptureMove(pos, piece, enemyReach, pieces);
            if (step is not null)
            {
                list.Add(new Proposal($"move:{piece.Id}:{step.Value.X}:{step.Value.Z}", 30,
                    BotCommand.Move(piece.Id, step.Value.X, step.Value.Z)));
            }
        }
    }

    private (int X, int Z)? ChooseNonCaptureMove(Position pos, Piece piece, double[,] enemyReach, IReadOnlyList<Piece> pieces)
    {
        int startX = piece.X;
        int startZ = piece.Z;

        if (_opt.UseGuard && _guardIds.Contains(piece.Id))
        {
            bool holeCleared = pos.World.MineralsAt(_holeX, _holeZ) == 0;
            bool onOutpost = startX == _holeX && startZ == _holeZ;

            if (holeCleared && onOutpost && double.IsInfinity(enemyReach[_holeX, _holeZ]))
            {
                bool enemyTallInOurHalf = false;
                foreach (Piece e in pieces)
                {
                    if (e.Team == _opp && BoardRules.IsTall(e.Kind) && HasCrossedIntoOurHalf(e))
                    {
                        enemyTallInOurHalf = true;
                        break;
                    }
                }

                if (!enemyTallInOurHalf && CountOutpostCoverage(pos, piece, _holeX, _holeZ) > 0)
                    return null; // hold the outpost and wait for a target to step into coverage
            }

            if (holeCleared && !onOutpost && double.IsInfinity(enemyReach[_holeX, _holeZ])
                && pos.World.MineralsAt(_holeX, _holeZ) == 0 && !BoardRules.AnyPieceAt(pos, _holeX, _holeZ))
            {
                double[,] distToOutpost = SafeDijkstra(pos, piece, enemyReach, out var parentToOutpost);
                (int X, int Z) goal = (_holeX, _holeZ);
                if (!double.IsInfinity(distToOutpost[goal.X, goal.Z]))
                {
                    var first = FirstStep(parentToOutpost, startX, startZ, goal.X, goal.Z);
                    if (first is not null)
                        return first;
                }
            }
        }

        return ChooseHunterMove(pos, piece, enemyReach, pieces, startX, startZ);
    }

    private bool HasCrossedIntoOurHalf(Piece enemy)
    {
        // White's home is the +Z side (rank 1 = z 10); Black's is the -Z side (rank 8 = z 3).
        return _me == Team.White ? enemy.Z >= 8 : enemy.Z <= 5;
    }

    private int CountOutpostCoverage(Position pos, Piece piece, int ox, int oz)
    {
        int covered = 0;
        foreach (var (tx, tz) in BoardRules.LegalMovesFrom(pos, _me, piece, ox, oz))
        {
            bool adjacentToPatch = false;
            foreach (var (dx, dz) in BoardRules.Neighbours8)
            {
                int px = tx + dx;
                int pz = tz + dz;
                if (BoardRules.InPlay(px, pz) && pos.World.MineralsAt(px, pz) > 0)
                {
                    adjacentToPatch = true;
                    break;
                }
            }

            if (adjacentToPatch && !BoardRules.HasPieceAt(pos, tx, tz, _me, piece))
                covered++;
        }

        return covered;
    }

    private (int X, int Z)? ChooseHunterMove(Position pos, Piece piece, double[,] enemyReach, IReadOnlyList<Piece> pieces, int startX, int startZ)
    {
        bool anyEnemyTall = false;
        foreach (Piece e in pieces)
        {
            if (e.Team == _opp && BoardRules.IsTall(e.Kind))
            {
                anyEnemyTall = true;
                break;
            }
        }

        double[,] dist = SafeDijkstra(pos, piece, enemyReach, out var parent);

        var reached = new List<(int X, int Z)>();
        for (int z = 0; z < BoardRules.Size; z++)
        {
            for (int x = 0; x < BoardRules.Size; x++)
            {
                if (!double.IsInfinity(dist[x, z]))
                    reached.Add((x, z));
            }
        }

        bool found = false;
        double bestTotal = double.MaxValue;
        double bestValue = double.NegativeInfinity;
        (int X, int Z) bestFrom = default;

        // Pieces first: approach tall enemies if any can be reached; if none can (e.g. a knight
        // fortress where every capturing square is covered), fall back to farming pawns.
        if (FindBestApproach(pos, piece, pieces, dist, reached, startX, startZ, tallOnly: anyEnemyTall,
                ref found, ref bestTotal, ref bestValue, ref bestFrom))
        {
            return FirstStep(parent, startX, startZ, bestFrom.X, bestFrom.Z);
        }

        if (anyEnemyTall
            && FindBestApproach(pos, piece, pieces, dist, reached, startX, startZ, tallOnly: false,
                ref found, ref bestTotal, ref bestValue, ref bestFrom))
        {
            return FirstStep(parent, startX, startZ, bestFrom.X, bestFrom.Z);
        }

        return null;
    }

    private bool FindBestApproach(
        Position pos,
        Piece piece,
        IReadOnlyList<Piece> pieces,
        double[,] dist,
        List<(int X, int Z)> reached,
        int startX,
        int startZ,
        bool tallOnly,
        ref bool found,
        ref double bestTotal,
        ref double bestValue,
        ref (int X, int Z) bestFrom)
    {
        foreach (Piece target in pieces)
        {
            if (target.Team != _opp)
                continue;
            if (tallOnly && !BoardRules.IsTall(target.Kind))
                continue;

            double value = Evaluation.PieceValue(target.Kind);

            var capTiles = new HashSet<(int X, int Z)>();
            foreach (var c in BoardRules.CapturableTiles(target))
            {
                if (BoardRules.InPlay(c.X, c.Z))
                    capTiles.Add(c);
            }

            foreach (var cap in capTiles)
            {
                foreach (var s in reached)
                {
                    if (s.X == startX && s.Z == startZ)
                        continue; // a capture from the current tile was already judged above
                    if (!BoardRules.CanMoveFrom(pos, _me, piece, s.X, s.Z, cap.X, cap.Z))
                        continue;

                    double total = dist[s.X, s.Z] + BoardRules.MoveDuration(piece, s.X, s.Z, cap.X, cap.Z);
                    if (total < bestTotal - 1e-6 || (Math.Abs(total - bestTotal) <= 1e-6 && value > bestValue))
                    {
                        found = true;
                        bestTotal = total;
                        bestValue = value;
                        bestFrom = s;
                    }
                }
            }
        }

        return found;
    }

    /// <summary>Follow the Dijkstra parent chain from goal back to the start; returns the first move destination.</summary>
    private static (int X, int Z)? FirstStep((int X, int Z)[,] parent, int startX, int startZ, int goalX, int goalZ)
    {
        int cx = goalX;
        int cz = goalZ;
        if (cx == startX && cz == startZ)
            return null;

        int guard = 0;
        while (guard++ < BoardRules.Size * BoardRules.Size)
        {
            (int X, int Z) p = parent[cx, cz];
            if (p.X < 0)
                return null;
            if (p.X == startX && p.Z == startZ)
                return (cx, cz);
            cx = p.X;
            cz = p.Z;
        }

        return null;
    }

    /// <summary>
    /// Shortest-time path over empty tiles that are NOT reachable by an enemy tall piece in one move.
    /// Edge cost = move duration + a small command overhead. The start tile is always allowed.
    /// </summary>
    private double[,] SafeDijkstra(Position pos, Piece piece, double[,] enemyReach, out (int X, int Z)[,] parent)
    {
        var dist = new double[BoardRules.Size, BoardRules.Size];
        parent = new (int X, int Z)[BoardRules.Size, BoardRules.Size];
        var done = new bool[BoardRules.Size, BoardRules.Size];

        for (int z = 0; z < BoardRules.Size; z++)
        {
            for (int x = 0; x < BoardRules.Size; x++)
            {
                dist[x, z] = BoardRules.Inf;
                parent[x, z] = (-1, -1);
            }
        }

        int sx = piece.X;
        int sz = piece.Z;
        dist[sx, sz] = 0;

        const double CommandOverhead = 0.04;

        for (int iter = 0; iter < BoardRules.Size * BoardRules.Size; iter++)
        {
            int bx = -1, bz = -1;
            double bd = BoardRules.Inf;
            for (int z = 0; z < BoardRules.Size; z++)
            {
                for (int x = 0; x < BoardRules.Size; x++)
                {
                    if (!done[x, z] && dist[x, z] < bd)
                    {
                        bd = dist[x, z];
                        bx = x;
                        bz = z;
                    }
                }
            }

            if (bx < 0)
                break;
            done[bx, bz] = true;

            foreach (var (tx, tz) in BoardRules.LegalMovesFrom(pos, _me, piece, bx, bz))
            {
                if (BoardRules.AnyPieceAt(pos, tx, tz, piece))
                    continue; // capture moves are handled separately
                if (!double.IsInfinity(enemyReach[tx, tz]))
                    continue; // unsafe destination

                double nd = bd + BoardRules.MoveDuration(piece, bx, bz, tx, tz) + CommandOverhead;
                if (nd < dist[tx, tz])
                {
                    dist[tx, tz] = nd;
                    parent[tx, tz] = (bx, bz);
                }
            }
        }

        return dist;
    }
}
