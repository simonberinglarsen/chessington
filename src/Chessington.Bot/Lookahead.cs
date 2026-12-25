using Chessington.Core;
using Chessington.Server;

namespace Chessington.Bot;

/// <summary>
/// Lookahead helpers. Capture evaluation clones the real GameServer, plays the capture to
/// completion, then lets the opponent play its fastest recapture and scores the result with
/// Evaluation. That resolves exchanges with the actual tick/timing rules instead of guesses.
/// </summary>
public static class Lookahead
{
    private const double Dt = 1.0 / 60.0;

    public static double PreviewCapture(Position pos, Team me, Piece piece, int destX, int destZ)
    {
        GameServer sim = pos.ToSimulation();
        Piece? mine = FindPiece(sim, piece.Id);
        if (mine is null || !sim.TryMovePiece(me, mine, destX, destZ))
            return double.NegativeInfinity;

        double arrive = BoardRules.MoveDuration(piece, piece.X, piece.Z, destX, destZ);
        TickFor(sim, arrive);

        if (sim.Winner is not null)
            return sim.Winner == me ? 1_000_000 : -1_000_000;

        Position after = Position.FromServer(sim, 0);
        Team opp = BoardRules.Other(me);

        // Fastest enemy recapture on our new tile (worst case: we do not run away).
        Piece? bestCapturer = null;
        double bestDuration = double.MaxValue;
        foreach (Piece e in after.World.Pieces)
        {
            if (e.Team != opp || !BoardRules.IsTall(e.Kind) || e.IsMoving)
                continue;
            if (!BoardRules.CanMove(after, opp, e, destX, destZ))
                continue;

            double d = BoardRules.MoveDuration(e, e.X, e.Z, destX, destZ);
            if (d < bestDuration)
            {
                bestDuration = d;
                bestCapturer = e;
            }
        }

        if (bestCapturer is null)
            return Evaluation.Evaluate(after, me);

        Piece? simCapturer = FindPiece(sim, bestCapturer.Id);
        if (simCapturer is null || !sim.TryMovePiece(opp, simCapturer, destX, destZ))
            return Evaluation.Evaluate(after, me);

        TickFor(sim, bestDuration + 0.02);
        if (sim.Winner is not null)
            return sim.Winner == me ? 1_000_000 : -1_000_000;

        return Evaluation.Evaluate(Position.FromServer(sim, 0), me);
    }

    private static void TickFor(GameServer sim, double seconds)
    {
        int ticks = (int)Math.Ceiling(seconds / Dt - 1e-9);
        for (int i = 0; i < ticks && sim.Winner is null; i++)
            sim.Tick(Dt);
    }

    private static Piece? FindPiece(GameServer sim, int id)
    {
        foreach (Piece p in sim.World.Pieces)
        {
            if (p.Id == id)
                return p;
        }

        return null;
    }
}
