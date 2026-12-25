using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Chessington.Core;

namespace Chessington.Server.Net;

/// <summary>
/// Authoritative TCP game server. Accepts up to two players (first = White, second = Black),
/// runs the simulation at 60 Hz, counts down when both are connected, streams snapshots every
/// tick and relays capture/buy/go events. Runs embedded in a host client or headless.
/// </summary>
public sealed class NetworkServer : IDisposable
{
    private const double TickStep = 1.0 / 60.0;
    private const double CountdownSeconds = 3.0;

    private readonly GameServer _game;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<TcpClient> _accepted = new();
    private readonly ConcurrentQueue<(ClientConnection Conn, string Line)> _commands = new();
    private readonly List<ClientConnection> _clients = new();
    private readonly List<NetMessage> _events = new();
    private Task? _acceptTask;
    private Task? _loopTask;
    private double _countdown;
    private bool _countingDown;
    private bool _matchRunning;
    private double _matchSeconds;

    public NetworkServer(int port, int startingMinerals = 0)
    {
        _game = new GameServer(World.CreateStandard(), startingMinerals);
        _listener = new TcpListener(IPAddress.Any, port);
        _game.PieceCaptured += (team, x, z) =>
            _events.Add(new NetMessage { Type = "event", Event = "captured", CapturedTeam = team, X = x, Z = z });
    }

    /// <summary>True for real matches (wait for 2 players + 3s countdown). False for solo dev/preview.</summary>
    public bool RequireBothPlayers { get; set; } = true;

    public int Port { get; private set; }
    public GameServer Game => _game;

    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(async () =>
        {
            try { await AcceptLoopAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine("[server] accept loop error: " + ex.Message); }
        });
        _loopTask = Task.Run(async () =>
        {
            try { await GameLoopAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine("[server] game loop error: " + ex); }
        });
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                TcpClient tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                tcp.NoDelay = true;
                _accepted.Enqueue(tcp);
            }
            catch
            {
                break;
            }
        }
    }

    private async Task GameLoopAsync()
    {
        var sw = Stopwatch.StartNew();
        double last = 0;
        double acc = 0;

        while (!_cts.IsCancellationRequested)
        {
            double now = sw.Elapsed.TotalSeconds;
            acc += now - last;
            last = now;
            if (acc > 0.25)
                acc = 0.25;

            ProcessAccepted();
            CleanupDisconnected();

            while (acc >= TickStep)
            {
                acc -= TickStep;
                UpdateMatchPhase(TickStep);

                bool simulate = _matchRunning && !_countingDown && _game.Winner is null && Ready();
                if (simulate)
                {
                    DrainCommands(allowCommands: true);
                    _game.Tick(TickStep);
                    if (_game.Winner is null)
                        _matchSeconds += TickStep;
                }
                else
                {
                    DrainCommands(allowCommands: false);
                }

                BroadcastSnapshot();
                FlushEvents();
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

    private int PresentCount()
    {
        int count = 0;
        foreach (ClientConnection c in _clients)
        {
            if (!c.Disconnected)
                count++;
        }

        return count;
    }

    private bool Ready() => RequireBothPlayers ? PresentCount() >= 2 : PresentCount() >= 1;

    private void UpdateMatchPhase(double dt)
    {
        if (!Ready() || _game.Winner is not null)
        {
            _countingDown = false;
            _countdown = 0;
            _matchRunning = false;
            if (_game.Winner is null)
                _matchSeconds = 0;
            return;
        }

        if (!RequireBothPlayers)
        {
            // Solo dev/preview: start instantly, no countdown.
            _matchRunning = true;
            return;
        }

        if (!_matchRunning && !_countingDown)
        {
            _countingDown = true;
            _countdown = CountdownSeconds;
            _matchSeconds = 0;
        }

        if (_countingDown)
        {
            _countdown -= dt;
            if (_countdown <= 0)
            {
                _countdown = 0;
                _countingDown = false;
                _matchRunning = true;
                _events.Add(new NetMessage { Type = "event", Event = "go" });
            }
        }
    }

    private Team? FreeTeam()
    {
        bool hasWhite = false, hasBlack = false;
        foreach (ClientConnection c in _clients)
        {
            if (c.Disconnected)
                continue;

            if (c.Team == Team.White)
                hasWhite = true;
            else
                hasBlack = true;
        }

        if (!hasWhite)
            return Team.White;
        return hasBlack ? null : Team.Black;
    }

    private void ProcessAccepted()
    {
        while (_accepted.TryDequeue(out TcpClient? tcp))
        {
            Team? team = FreeTeam();
            if (team is null)
            {
                // Server full: politely reject.
                try
                {
                    NetworkStream stream = tcp.GetStream();
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    writer.WriteLine(Protocol.Serialize(new NetMessage { Type = "welcome", Full = true }));
                }
                catch
                {
                }

                tcp.Close();
                continue;
            }

            var conn = new ClientConnection(tcp, team.Value);
            conn.Send(new NetMessage { Type = "welcome", Team = team.Value, Full = false });
            _clients.Add(conn);
            StartReader(conn, tcp);
        }
    }

    private void StartReader(ClientConnection conn, TcpClient tcp)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var reader = new StreamReader(tcp.GetStream(), Encoding.UTF8);
                while (!_cts.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (line is null)
                        break;
                    _commands.Enqueue((conn, line));
                }
            }
            catch
            {
            }

            conn.Disconnected = true;
        });
    }

    private void CleanupDisconnected()
    {
        for (int i = _clients.Count - 1; i >= 0; i--)
        {
            if (!_clients[i].Disconnected)
                continue;

            _clients[i].Close();
            _clients.RemoveAt(i);
            _countingDown = false;
            _countdown = 0;
            _matchRunning = false;
        }
    }

    private void DrainCommands(bool allowCommands)
    {
        while (_commands.TryDequeue(out (ClientConnection Conn, string Line) item))
        {
            if (!allowCommands || item.Conn.Disconnected)
                continue;

            NetMessage? msg = Protocol.Deserialize(item.Line);
            if (msg is null)
                continue;

            Team team = item.Conn.Team;
            switch (msg.Type)
            {
                case "move":
                {
                    Piece? piece = FindPiece(msg.PieceId);
                    if (piece is not null && piece.Team == team && msg.X is int x && msg.Z is int z)
                        _game.TryMovePiece(team, piece, x, z);
                    break;
                }
                case "mine":
                {
                    Piece? piece = FindPiece(msg.PieceId);
                    if (piece is not null && piece.Team == team && piece.Kind == PieceKind.Pawn && msg.X is int x && msg.Z is int z)
                        _game.TryOrderMine(team, piece, x, z);
                    break;
                }
                case "buy":
                {
                    PieceKind kind = msg.Kind ?? PieceKind.Pawn;
                    bool ok = _game.TryBuy(team, kind);
                    item.Conn.Send(new NetMessage { Type = "event", Event = "bought", Ok = ok, Kind = kind });
                    break;
                }
            }
        }
    }

    private Piece? FindPiece(int? id)
    {
        if (id is null)
            return null;

        foreach (Piece piece in _game.World.Pieces)
        {
            if (piece.Id == id.Value)
                return piece;
        }

        return null;
    }

    private void BroadcastSnapshot()
    {
        NetMessage snapshot = BuildSnapshot();
        string line = Protocol.Serialize(snapshot);
        foreach (ClientConnection conn in _clients)
        {
            if (!conn.Disconnected)
                conn.SendRaw(line);
        }
    }

    private NetMessage BuildSnapshot()
    {
        var pieces = new List<PieceState>(_game.World.Pieces.Count);
        foreach (Piece p in _game.World.Pieces)
        {
            pieces.Add(new PieceState
            {
                Id = p.Id,
                Team = p.Team,
                Kind = p.Kind,
                X = p.X,
                Z = p.Z,
                HomeX = p.HomeX,
                HomeZ = p.HomeZ,
                State = p.State,
                TargetX = p.TargetX,
                TargetZ = p.TargetZ,
                MineTimer = p.MineTimer,
                StepDx = p.StepDx,
                StepDz = p.StepDz,
                StepProgress = p.StepProgress,
                IsMoving = p.IsMoving,
                MoveFromX = p.MoveFromX,
                MoveFromZ = p.MoveFromZ,
                MoveToX = p.MoveToX,
                MoveToZ = p.MoveToZ,
                MoveProgress = p.MoveProgress,
                MoveDuration = p.MoveDuration,
                MoveArcHeight = p.MoveArcHeight,
            });
        }

        var minerals = new List<MineralState>();
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int count = _game.World.MineralsAt(x, z);
                if (count > 0)
                    minerals.Add(new MineralState { X = x, Z = z, Count = count });
            }
        }

        var stats = new List<TeamStats>();
        foreach (Team team in new[] { Team.White, Team.Black })
        {
            stats.Add(new TeamStats
            {
                Team = team,
                Minerals = _game.GetMinerals(team),
                Mined = _game.GetMineralsMined(team),
                Bought = _game.GetPiecesBought(team),
                Lost = _game.GetPiecesLost(team),
                Remaining = _game.GetPiecesAlive(team),
            });
        }

        return new NetMessage
        {
            Type = "snapshot",
            Waiting = !Ready(),
            Countdown = _countingDown ? _countdown : 0,
            Winner = _game.Winner,
            WhiteMinerals = _game.GetMinerals(Team.White),
            BlackMinerals = _game.GetMinerals(Team.Black),
            Pieces = pieces,
            Minerals = minerals,
            MatchSeconds = _matchSeconds,
            Stats = stats,
        };
    }

    private void FlushEvents()
    {
        if (_events.Count == 0)
            return;

        foreach (NetMessage ev in _events)
        {
            string line = Protocol.Serialize(ev);
            foreach (ClientConnection conn in _clients)
            {
                if (!conn.Disconnected)
                    conn.SendRaw(line);
            }
        }

        _events.Clear();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        foreach (ClientConnection conn in _clients)
            conn.Close();
        _clients.Clear();
        try { _loopTask?.Wait(300); } catch { }
        try { _acceptTask?.Wait(300); } catch { }
        _cts.Dispose();
    }

    private sealed class ClientConnection
    {
        private readonly TcpClient _tcp;
        private readonly StreamWriter _writer;
        private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>();
        public Team Team { get; }
        public volatile bool Disconnected;

        public ClientConnection(TcpClient tcp, Team team)
        {
            _tcp = tcp;
            Team = team;
            _writer = new StreamWriter(tcp.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            _ = Task.Run(WriteLoopAsync);
        }

        public void Send(NetMessage message) => SendRaw(Protocol.Serialize(message));

        public void SendRaw(string line) => _outgoing.Writer.TryWrite(line);

        private async Task WriteLoopAsync()
        {
            try
            {
                await foreach (string line in _outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
                    await _writer.WriteLineAsync(line).ConfigureAwait(false);
            }
            catch
            {
                Disconnected = true;
            }
        }

        public void Close()
        {
            try { _tcp.Close(); } catch { }
        }
    }
}
