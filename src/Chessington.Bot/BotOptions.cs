using Chessington.Core;

namespace Chessington.Bot;

public enum BotDifficulty
{
    ClubPlayer,
    TournamentPlayer,
    NationalMaster,
    FideMaster,
    InternationalMaster,
    Grandmaster,
    SuperGrandmaster,
}

/// <summary>The openings the bot can play.</summary>
public enum Opening
{
    /// <summary>Three extra pawns, then a queen at ~12s, then raid the enemy camp.</summary>
    QueenGreed,

    /// <summary>Two extra pawns, then rooks at ~9s and ~12s that sweep the enemy ranks.</summary>
    RookRush,

    /// <summary>A knight at ~6s that hunts enemy pieces and miners, then more knights.</summary>
    KnightRush,

    /// <summary>Both pawns dig one hole (d4/d5), the knight garrisons it and ambushes enemy miners.</summary>
    HoleKnight,
}

public static class Openings
{
    public static readonly Opening[] All =
    {
        Opening.QueenGreed,
        Opening.RookRush,
        Opening.KnightRush,
        Opening.HoleKnight,
    };

    public static string Name(Opening opening) => opening switch
    {
        Opening.QueenGreed => "QUEEN",
        Opening.RookRush => "ROOK",
        Opening.KnightRush => "KNIGHT",
        Opening.HoleKnight => "HOLE",
        _ => opening.ToString().ToUpperInvariant(),
    };

    /// <summary>
    /// Build-order queue. A pawn bought right after a delivery tick pays for itself by the next
    /// delivery tick, so the greedy queues still hit their first big piece on the classic timings.
    /// The last entry repeats once the queue runs out (it is always a Queen or a Knight).
    /// </summary>
    public static PieceKind[] QueueFor(Opening opening) => opening switch
    {
        Opening.QueenGreed => new[]
        {
            PieceKind.Pawn, PieceKind.Pawn, PieceKind.Pawn, PieceKind.Queen,
            PieceKind.Knight, PieceKind.Queen, PieceKind.Pawn, PieceKind.Pawn, PieceKind.Pawn,
            PieceKind.Queen, PieceKind.Knight, PieceKind.Queen, PieceKind.Pawn, PieceKind.Pawn, PieceKind.Queen,
        },
        Opening.RookRush => new[]
        {
            PieceKind.Pawn, PieceKind.Pawn, PieceKind.Rook, PieceKind.Rook,
            PieceKind.Knight, PieceKind.Rook, PieceKind.Pawn, PieceKind.Pawn,
            PieceKind.Rook, PieceKind.Knight, PieceKind.Rook, PieceKind.Pawn, PieceKind.Pawn, PieceKind.Rook,
        },
        Opening.KnightRush => new[]
        {
            PieceKind.Knight, PieceKind.Knight, PieceKind.Pawn, PieceKind.Knight, PieceKind.Knight,
            PieceKind.Pawn, PieceKind.Queen, PieceKind.Knight, PieceKind.Knight, PieceKind.Pawn,
            PieceKind.Queen, PieceKind.Knight, PieceKind.Pawn, PieceKind.Pawn, PieceKind.Knight,
        },
        Opening.HoleKnight => new[]
        {
            PieceKind.Knight, PieceKind.Knight, PieceKind.Pawn, PieceKind.Knight, PieceKind.Pawn,
            PieceKind.Queen, PieceKind.Knight, PieceKind.Knight, PieceKind.Pawn, PieceKind.Queen,
            PieceKind.Pawn, PieceKind.Knight, PieceKind.Pawn, PieceKind.Queen,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(opening)),
    };
}

/// <summary>Tuning for one bot brain. Reaction/command timings are in match seconds.</summary>
public sealed record BotOptions
{
    public BotDifficulty Difficulty { get; init; } = BotDifficulty.Grandmaster;
    public Opening Opening { get; init; } = Opening.QueenGreed;

    /// <summary>Delay between noticing something and being allowed to act on it.</summary>
    public double ReactionDelay { get; init; } = 0.32;

    /// <summary>Minimum time between two commands (mouse-click rate).</summary>
    public double CommandInterval { get; init; } = 0.16;

    /// <summary>Reaction time the bot assumes its opponent has, used for the "can he dodge?" check.</summary>
    public double OpponentReactionDelay { get; init; } = 0.32;

    /// <summary>Insert a defensive knight when the opponent owns more tall pieces than us.</summary>
    public bool Adaptive { get; init; } = true;

    /// <summary>Let the HoleKnight knight hold the cleared outpost and ambush miners.</summary>
    public bool UseGuard { get; init; } = true;

    /// <summary>Skip captures of tall pieces that can step away before we arrive.</summary>
    public bool UseEscapeModel { get; init; } = true;

    /// <summary>Simulate the capture and the opponent's best recapture before taking it.</summary>
    public bool UseLookahead { get; init; } = true;

    /// <summary>Mirror the first mined hole (d4/d5) with both pawns.</summary>
    public bool FocusHole => Opening == Opening.HoleKnight;

    /// <summary>After a command, ignore further orders for the same buy/piece until the state catches up.</summary>
    public double LockSeconds { get; init; } = 0.08;

    public int Seed { get; init; } = 1;

    public bool Debug { get; init; }

    public static Opening ChooseOpening(BotDifficulty difficulty, int seed)
    {
        var rng = new Random(seed * 7919 + 17);
        return difficulty switch
        {
            BotDifficulty.Grandmaster => new[] { Opening.QueenGreed, Opening.QueenGreed, Opening.RookRush, Opening.HoleKnight }[rng.Next(4)],
            BotDifficulty.SuperGrandmaster => Openings.All[rng.Next(Openings.All.Length)],
            _ => Opening.QueenGreed,
        };
    }

    public static BotOptions ForDifficulty(BotDifficulty difficulty, int seed = 1, Opening? opening = null)
    {
        Opening op = opening ?? ChooseOpening(difficulty, seed);
        return difficulty switch
        {
            BotDifficulty.ClubPlayer => EasyTier(difficulty, op, seed, reaction: 1.60, interval: 1.40, oppReaction: 0.55, lockSeconds: 0.35),
            BotDifficulty.TournamentPlayer => EasyTier(difficulty, op, seed, reaction: 1.15, interval: 0.95, oppReaction: 0.50, lockSeconds: 0.25),
            BotDifficulty.NationalMaster => EasyTier(difficulty, op, seed, reaction: 0.90, interval: 0.72, oppReaction: 0.48, lockSeconds: 0.20),
            BotDifficulty.FideMaster => EasyTier(difficulty, op, seed, reaction: 0.78, interval: 0.58, oppReaction: 0.46, lockSeconds: 0.16),
            BotDifficulty.InternationalMaster => EasyTier(difficulty, op, seed, reaction: 0.65, interval: 0.45, oppReaction: 0.45, lockSeconds: 0.12),
            BotDifficulty.Grandmaster => new BotOptions
            {
                Difficulty = difficulty,
                Opening = op,
                ReactionDelay = 0.32,
                CommandInterval = 0.16,
                OpponentReactionDelay = 0.32,
                Adaptive = true,
                UseGuard = true,
                UseEscapeModel = true,
                UseLookahead = true,
                LockSeconds = 0.08,
                Seed = seed,
            },
            _ => new BotOptions
            {
                Difficulty = difficulty,
                Opening = op,
                ReactionDelay = 0.20,
                CommandInterval = 0.11,
                OpponentReactionDelay = 0.25,
                Adaptive = true,
                UseGuard = true,
                UseEscapeModel = true,
                UseLookahead = true,
                LockSeconds = 0.07,
                Seed = seed,
            },
        };
    }

    /// <summary>
    /// The five gentler tiers (up to and including the old Easy preset): no lookahead, escape
    /// model, guard or adaptation, only progressively slower reactions and command pacing.
    /// </summary>
    private static BotOptions EasyTier(BotDifficulty difficulty, Opening opening, int seed,
        double reaction, double interval, double oppReaction, double lockSeconds) => new()
    {
        Difficulty = difficulty,
        Opening = opening,
        ReactionDelay = reaction,
        CommandInterval = interval,
        OpponentReactionDelay = oppReaction,
        Adaptive = false,
        UseGuard = false,
        UseEscapeModel = false,
        UseLookahead = false,
        LockSeconds = lockSeconds,
        Seed = seed,
    };
}
