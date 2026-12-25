using Chessington.Core;
using Chessington.Server;

namespace Chessington.Bot;

public sealed class ArenaResult
{
    public Team? Winner { get; init; }
    public double Seconds { get; init; }
    public int WhiteMined { get; init; }
    public int BlackMined { get; init; }
    public int WhiteBought { get; init; }
    public int BlackBought { get; init; }
    public int WhiteLost { get; init; }
    public int BlackLost { get; init; }
    public int WhiteAlive { get; init; }
    public int BlackAlive { get; init; }

    public string Describe() =>
        Winner is null
            ? $"draw ({Seconds:0.0}s) mined {WhiteMined}-{BlackMined} bought {WhiteBought}-{BlackBought} lost {WhiteLost}-{BlackLost} alive {WhiteAlive}-{BlackAlive}"
            : $"{Winner} wins ({Seconds:0.0}s) mined {WhiteMined}-{BlackMined} bought {WhiteBought}-{BlackBought} lost {WhiteLost}-{BlackLost} alive {WhiteAlive}-{BlackAlive}";
}

/// <summary>
/// Headless self-play arena: two BotBrains play on a real GameServer as fast as the CPU allows,
/// using the same snapshot/command rules as the live game. Used to test and tune the openings.
/// </summary>
public static class Arena
{
    private const double Dt = 1.0 / 60.0;

    public static ArenaResult Play(BotOptions whiteOptions, BotOptions blackOptions, double maxSeconds = 180, Action<string>? trace = null)
    {
        var whiteOpts = whiteOptions with { LockSeconds = 0 };
        var blackOpts = blackOptions with { LockSeconds = 0 };

        var server = new GameServer(World.CreateStandard(), Rules.StartingMinerals);
        var white = new BotBrain(Team.White, whiteOpts);
        var black = new BotBrain(Team.Black, blackOpts);

        double t = 0;
        while (server.Winner is null && t < maxSeconds)
        {
            Position pos = Position.FromServer(server, t);

            IReadOnlyList<BotCommand> wc = white.Think(pos);
            for (int i = 0; i < wc.Count; i++)
            {
                bool ok = Apply(server, Team.White, wc[i]);
                if (trace is not null)
                    trace($"[{t,6:0.00}] White {wc[i]} {(ok ? "" : "(rejected)")}");
            }

            IReadOnlyList<BotCommand> bc = black.Think(pos);
            for (int i = 0; i < bc.Count; i++)
            {
                bool ok = Apply(server, Team.Black, bc[i]);
                if (trace is not null)
                    trace($"[{t,6:0.00}] Black {bc[i]} {(ok ? "" : "(rejected)")}");
            }

            server.Tick(Dt);
            t += Dt;

            // Invariant: pieces and pawns may never leave the 8x8 board.
            foreach (Piece piece in server.World.Pieces)
            {
                if (!BoardGeometry.InBoard(piece.X, piece.Z)
                    || (piece.IsStepping && !BoardGeometry.InBoard(piece.X + piece.StepDx, piece.Z + piece.StepDz))
                    || (piece.IsMoving && !BoardGeometry.InBoard(piece.MoveToX, piece.MoveToZ)))
                {
                    throw new InvalidOperationException(
                        $"Piece #{piece.Id} ({piece.Team} {piece.Kind}) left the board at ({piece.X},{piece.Z}) on tick {t:0.00}.");
                }
            }
        }

        if (trace is not null)
        {
            var minerals = new List<string>();
            for (int z = 0; z < BoardGeometry.BoardSize; z++)
            {
                for (int x = 0; x < BoardGeometry.BoardSize; x++)
                {
                    int fx = BoardGeometry.BoardMin + x;
                    int fz = BoardGeometry.BoardMin + z;
                    if (server.World.MineralsAt(fx, fz) > 0)
                        minerals.Add($"{BoardGeometry.FloorToSquare(fx, fz)}:{server.World.MineralsAt(fx, fz)}");
                }
            }

            trace("remaining minerals: " + string.Join(" ", minerals));
            trace("pieces: " + string.Join(", ", server.World.Pieces.Select(p => $"{(p.Team == Team.White ? "W" : "B")}{p.Kind}#{p.Id}@({p.X},{p.Z})")));
        }

        return new ArenaResult
        {
            Winner = server.Winner,
            Seconds = t,
            WhiteMined = server.GetMineralsMined(Team.White),
            BlackMined = server.GetMineralsMined(Team.Black),
            WhiteBought = server.GetPiecesBought(Team.White),
            BlackBought = server.GetPiecesBought(Team.Black),
            WhiteLost = server.GetPiecesLost(Team.White),
            BlackLost = server.GetPiecesLost(Team.Black),
            WhiteAlive = server.GetPiecesAlive(Team.White),
            BlackAlive = server.GetPiecesAlive(Team.Black),
        };
    }

    public static bool Apply(GameServer server, Team team, BotCommand cmd)
    {
        switch (cmd.Type)
        {
            case BotCommandType.Buy:
                return server.TryBuy(team, cmd.Kind);

            case BotCommandType.Move:
            {
                Piece? piece = FindPiece(server, cmd.PieceId);
                return piece is not null && server.TryMovePiece(team, piece, cmd.X, cmd.Z);
            }

            case BotCommandType.Mine:
            {
                Piece? piece = FindPiece(server, cmd.PieceId);
                return piece is not null && server.TryOrderMine(team, piece, cmd.X, cmd.Z);
            }
        }

        return false;
    }

    private static Piece? FindPiece(GameServer server, int id)
    {
        foreach (Piece p in server.World.Pieces)
        {
            if (p.Id == id)
                return p;
        }

        return null;
    }
}
