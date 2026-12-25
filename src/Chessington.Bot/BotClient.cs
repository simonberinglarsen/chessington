using Chessington.Core;
using Chessington.Server.Net;

namespace Chessington.Bot;

/// <summary>
/// The bot's "body": connects to any Chessington server as a normal player using the regular
/// TCP protocol, feeds snapshots to a BotBrain and sends the commands it produces.
/// </summary>
public sealed class BotClient : IDisposable
{
    private readonly NetworkClient _net = new();
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;
    private bool _resultLogged;

    public Action<string>? Log { get; set; }
    public Team? Team { get; private set; }
    public Team? Winner { get; private set; }
    public bool Finished { get; private set; }
    public BotOptions? Options { get; private set; }

    public async Task RunAsync(string host, int port, BotOptions options)
    {
        Options = options;
        try
        {
            await _net.ConnectAsync(host, port).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[bot] connect failed: {ex.Message}");
            return;
        }

        BotBrain? brain = null;
        Log?.Invoke($"[bot] connected to {host}:{port}");

        while (!_cts.IsCancellationRequested && !_net.Disconnected)
        {
            while (_net.TryReceive(out NetMessage msg))
            {
                switch (msg.Type)
                {
                    case "welcome":
                        if (msg.Full == true)
                        {
                            Log?.Invoke("[bot] server is full; leaving");
                            return;
                        }

                        if (msg.Team is Team team)
                        {
                            Team = team;
                            brain = new BotBrain(team, options);
                            Log?.Invoke($"[bot] playing as {team} | difficulty {options.Difficulty} | opening {options.Opening} | reaction {options.ReactionDelay:0.00}s | interval {options.CommandInterval:0.00}s");
                        }

                        break;

                    case "snapshot":
                        if (brain is null)
                            break;

                        Position pos = Position.FromSnapshot(msg);
                        if (pos.Winner is Team w)
                        {
                            Winner = w;
                            Finished = true;
                            if (!_resultLogged)
                            {
                                _resultLogged = true;
                                Log?.Invoke(w == Team ? $"[bot] GAME OVER - we won as {Team}!" : $"[bot] GAME OVER - we lost as {Team}.");
                            }

                            return;
                        }

                        if (pos.Running)
                        {
                            IReadOnlyList<BotCommand> commands = brain.Think(pos);
                            foreach (BotCommand cmd in commands)
                            {
                                Send(cmd);
                                if (options.Debug)
                                    Log?.Invoke($"[bot] t={pos.MatchSeconds:0.00} {cmd}");
                            }
                        }

                        break;

                    case "event":
                        if (options.Debug)
                            Log?.Invoke($"[bot] event {msg.Event} {msg.Kind} {msg.Ok} {msg.CapturedTeam}");
                        break;
                }
            }

            try
            {
                await Task.Delay(2, _cts.Token).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
        }
    }

    private void Send(BotCommand cmd)
    {
        switch (cmd.Type)
        {
            case BotCommandType.Move:
                _net.SendMove(cmd.PieceId, cmd.X, cmd.Z);
                break;
            case BotCommandType.Mine:
                _net.SendMine(cmd.PieceId, cmd.X, cmd.Z);
                break;
            case BotCommandType.Buy:
                _net.SendBuy(cmd.Kind);
                break;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cts.Cancel();
        _net.Dispose();
        _cts.Dispose();
    }
}
