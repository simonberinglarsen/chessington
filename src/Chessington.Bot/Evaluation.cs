using Chessington.Core;

namespace Chessington.Bot;

/// <summary>Static position score from one team's point of view (positive = good for 'me').</summary>
public static class Evaluation
{
    public static double PieceValue(PieceKind kind) => kind switch
    {
        PieceKind.Pawn => 1.2,
        PieceKind.Knight => 3.3,
        PieceKind.Bishop => 4.0,
        PieceKind.Rook => 5.3,
        PieceKind.Queen => 9.2,
        _ => 1.0,
    };

    public static double Evaluate(Position pos, Team me)
    {
        if (pos.Winner == me)
            return 1_000_000;
        if (pos.Winner is not null)
            return -1_000_000;

        Team opp = BoardRules.Other(me);
        double score = 0;
        int myTall = 0, oppTall = 0, myPawns = 0, oppPawns = 0;

        foreach (Piece p in pos.World.Pieces)
        {
            double v = PieceValue(p.Kind);
            if (p.Team == me)
            {
                score += v;
                if (BoardRules.IsTall(p.Kind)) myTall++;
                else myPawns++;
            }
            else if (p.Team == opp)
            {
                score -= v;
                if (BoardRules.IsTall(p.Kind)) oppTall++;
                else oppPawns++;
            }
        }

        // Having a tall piece against a tall-piece-less opponent is close to a forced win:
        // pawns cannot capture, so they get hunted down one by one.
        if (myTall > 0 && oppTall == 0)
        {
            score += 20.0;
            if (oppPawns == 0)
                score += 1000.0;
        }

        if (oppTall > 0 && myTall == 0)
        {
            score -= 20.0;
            if (myPawns == 0)
                score -= 1000.0;
        }

        score += 0.35 * (pos.MineralsOf(me) - pos.MineralsOf(opp));
        score += 0.7 * (myPawns - oppPawns);
        return score;
    }
}
