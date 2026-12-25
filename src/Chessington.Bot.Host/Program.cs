using System.Diagnostics;
using System.Globalization;
using Chessington.Bot;
using Chessington.Core;

namespace Chessington.Bot.Host;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("arena", StringComparison.OrdinalIgnoreCase))
            return RunArena(args.Skip(1).ToArray());

        return await RunLive(args).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ live bot client

    private static async Task<int> RunLive(string[] args)
    {
        string host = "127.0.0.1";
        int port = 25000;
        BotDifficulty difficulty = BotDifficulty.Grandmaster;
        Opening? opening = null;
        double? reaction = null;
        double? interval = null;
        double? oppReaction = null;
        int seed = 1;
        bool debug = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--host" when i + 1 < args.Length:
                    host = args[++i];
                    break;
                case "--port" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int p) && p > 0 && p <= 65535)
                        port = p;
                    break;
                case "--difficulty" when i + 1 < args.Length:
                    difficulty = ParseDifficulty(args[++i]);
                    break;
                case "--opening" when i + 1 < args.Length:
                    opening = ParseOpening(args[++i]);
                    break;
                case "--reaction" when i + 1 < args.Length:
                    reaction = ParseDouble(args[++i]);
                    break;
                case "--interval" when i + 1 < args.Length:
                    interval = ParseDouble(args[++i]);
                    break;
                case "--opp-reaction" when i + 1 < args.Length:
                    oppReaction = ParseDouble(args[++i]);
                    break;
                case "--seed" when i + 1 < args.Length:
                    int.TryParse(args[++i], out seed);
                    break;
                case "--debug":
                    debug = true;
                    break;
                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
            }
        }

        BotOptions options = BotOptions.ForDifficulty(difficulty, seed, opening);
        if (reaction is not null)
            options = options with { ReactionDelay = reaction.Value };
        if (interval is not null)
            options = options with { CommandInterval = interval.Value };
        if (oppReaction is not null)
            options = options with { OpponentReactionDelay = oppReaction.Value };
        if (debug)
            options = options with { Debug = true };

        using var bot = new BotClient { Log = Console.WriteLine };
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            bot.Dispose();
        };

        await bot.RunAsync(host, port, options).ConfigureAwait(false);
        return 0;
    }

    // ------------------------------------------------------------------ offline arena

    private static int RunArena(string[] args)
    {
        int games = 1;
        double maxSeconds = 180;
        double reaction = 0.25;
        double interval = 0.12;
        double oppReaction = 0.25;
        Opening? white = null;
        Opening? black = null;
        bool trace = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--games" when i + 1 < args.Length:
                    int.TryParse(args[++i], out games);
                    break;
                case "--max-seconds" when i + 1 < args.Length:
                    maxSeconds = ParseDouble(args[++i]);
                    break;
                case "--reaction" when i + 1 < args.Length:
                    reaction = ParseDouble(args[++i]);
                    break;
                case "--interval" when i + 1 < args.Length:
                    interval = ParseDouble(args[++i]);
                    break;
                case "--opp-reaction" when i + 1 < args.Length:
                    oppReaction = ParseDouble(args[++i]);
                    break;
                case "--white" when i + 1 < args.Length:
                    white = ParseOpening(args[++i]);
                    break;
                case "--black" when i + 1 < args.Length:
                    black = ParseOpening(args[++i]);
                    break;
                case "--trace":
                    trace = true;
                    break;
                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
            }
        }

        games = Math.Max(1, games);

        BotOptions Make(Opening op, int seed) =>
            BotOptions.ForDifficulty(BotDifficulty.Grandmaster, seed, op) with
            {
                ReactionDelay = reaction,
                CommandInterval = interval,
                OpponentReactionDelay = oppReaction,
            };

        var sw = Stopwatch.StartNew();

        if (white is not null || black is not null)
        {
            Opening w = white ?? black!.Value;
            Opening b = black ?? white!.Value;
            for (int g = 0; g < games; g++)
            {
                ArenaResult r = Arena.Play(Make(w, 100 + g), Make(b, 200 + g), maxSeconds,
                    trace ? Console.WriteLine : null);
                Console.WriteLine($"{Openings.Name(w)} (W) vs {Openings.Name(b)} (B): {r.Describe()}");
            }

            Console.WriteLine($"done in {sw.Elapsed.TotalSeconds:0.0}s");
            return 0;
        }

        Opening[] openings = Openings.All;
        int n = openings.Length;
        var whiteWins = new int[n, n];
        var blackWins = new int[n, n];
        var draws = new int[n, n];

        for (int a = 0; a < n; a++)
        {
            for (int b = 0; b < n; b++)
            {
                for (int g = 0; g < games; g++)
                {
                    ArenaResult r = Arena.Play(
                        Make(openings[a], 1000 + a * 100 + b * 10 + g),
                        Make(openings[b], 5000 + a * 100 + b * 10 + g),
                        maxSeconds);

                    if (r.Winner == Team.White)
                        whiteWins[a, b]++;
                    else if (r.Winner == Team.Black)
                        blackWins[a, b]++;
                    else
                        draws[a, b]++;
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Round robin: {games} game(s) per pairing, reaction {reaction:0.00}s, interval {interval:0.00}s, opp reaction {oppReaction:0.00}s");
        Console.WriteLine("Cell = row opening's wins-losses-draws. Rows = White opening, columns = Black opening.");
        Console.WriteLine();

        const int cell = 13;
        Console.Write(new string(' ', cell));
        foreach (Opening o in openings)
            Console.Write(Openings.Name(o).PadLeft(cell));
        Console.WriteLine();

        for (int a = 0; a < n; a++)
        {
            Console.Write(Openings.Name(openings[a]).PadRight(cell));
            for (int b = 0; b < n; b++)
            {
                int w = whiteWins[a, b];
                int l = blackWins[a, b];
                int d = draws[a, b];
                Console.Write($"{w}-{l}-{d}".PadLeft(cell));
            }

            Console.WriteLine();
        }

        Console.WriteLine();
        Console.WriteLine("Opening totals (all games, both colours):");
        foreach (Opening o in openings)
        {
            int idx = Array.IndexOf(openings, o);
            int won = 0, lost = 0, drawn = 0;
            for (int b = 0; b < n; b++)
            {
                won += whiteWins[idx, b];
                lost += blackWins[idx, b];
                drawn += draws[idx, b];
            }

            for (int a = 0; a < n; a++)
            {
                won += blackWins[a, idx];
                lost += whiteWins[a, idx];
                drawn += draws[a, idx];
            }

            Console.WriteLine($"  {Openings.Name(o),-8} {won,3} W - {lost,3} L - {drawn,3} D");
        }

        Console.WriteLine($"done in {sw.Elapsed.TotalSeconds:0.0}s");
        return 0;
    }

    // ------------------------------------------------------------------ helpers

    private static BotDifficulty ParseDifficulty(string s) => s.ToLowerInvariant() switch
    {
        "club" or "clubplayer" or "club-player" => BotDifficulty.ClubPlayer,
        "tournament" or "tournamentplayer" or "tournament-player" => BotDifficulty.TournamentPlayer,
        "national" or "nationalmaster" or "nm" => BotDifficulty.NationalMaster,
        "fide" or "fidemaster" or "fm" => BotDifficulty.FideMaster,
        "international" or "internationalmaster" or "im" or "easy" or "e" => BotDifficulty.InternationalMaster,
        "grandmaster" or "gm" or "normal" or "n" or "medium" => BotDifficulty.Grandmaster,
        "supergrandmaster" or "sgm" or "hard" or "h" => BotDifficulty.SuperGrandmaster,
        _ => BotDifficulty.Grandmaster,
    };

    private static Opening ParseOpening(string s) => s.ToLowerInvariant() switch
    {
        "queen" or "q" or "greed" or "queengreed" => Opening.QueenGreed,
        "rook" or "r" or "rookrush" => Opening.RookRush,
        "knight" or "k" or "rush" or "knightrush" => Opening.KnightRush,
        "hole" or "o" or "holeknight" => Opening.HoleKnight,
        _ => throw new ArgumentException($"Unknown opening '{s}'. Use queen|rook|knight|hole."),
    };

    private static double ParseDouble(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    private static void PrintUsage()
    {
        Console.WriteLine("Chessington bot");
        Console.WriteLine();
        Console.WriteLine("Live bot (joins any server as a normal player):");
        Console.WriteLine("  Chessington.Bot.Host [--host 127.0.0.1] [--port 25000] [--difficulty club|tournament|nm|fm|im|gm|sgm]");
        Console.WriteLine("                      [--opening queen|rook|knight|hole] [--reaction 0.32] [--interval 0.16]");
        Console.WriteLine("                      [--opp-reaction 0.32] [--seed 1] [--debug]");
        Console.WriteLine();
        Console.WriteLine("Offline arena (bots play each other on the real simulation, as fast as possible):");
        Console.WriteLine("  Chessington.Bot.Host arena [--games 1] [--max-seconds 180] [--reaction 0.25]");
        Console.WriteLine("                            [--interval 0.12] [--opp-reaction 0.25]");
        Console.WriteLine("  Chessington.Bot.Host arena --white knight --black queen --games 5 [--trace]");
    }
}
