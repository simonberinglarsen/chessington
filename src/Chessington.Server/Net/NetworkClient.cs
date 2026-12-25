using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Chessington.Core;

namespace Chessington.Server.Net;

/// <summary>
/// TCP client: connects to a NetworkServer, receives snapshots/events in a background task
/// (queued for the main thread) and sends commands for the local player.
/// </summary>
public sealed class NetworkClient : IDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<NetMessage> _incoming = new();
    private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>();
    private StreamWriter? _writer;
    private volatile bool _disconnected;

    public bool Disconnected => _disconnected;

    public async Task ConnectAsync(string host, int port)
    {
        _tcp.NoDelay = true;
        await _tcp.ConnectAsync(host, port).ConfigureAwait(false);

        NetworkStream stream = _tcp.GetStream();
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(WriteLoopAsync);
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            using var reader = new StreamReader(_tcp.GetStream(), Encoding.UTF8);
            while (!_cts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line is null)
                    break;

                NetMessage? message = Protocol.Deserialize(line);
                if (message is not null)
                    _incoming.Enqueue(message);
            }
        }
        catch
        {
            // connection closed / cancelled
        }

        _disconnected = true;
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (string line in _outgoing.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
                await _writer!.WriteLineAsync(line).ConfigureAwait(false);
        }
        catch
        {
            // connection closed
        }
    }

    public bool TryReceive(out NetMessage message)
    {
        if (_incoming.TryDequeue(out NetMessage? m))
        {
            message = m;
            return true;
        }

        message = null!;
        return false;
    }

    public void Send(NetMessage message) => _outgoing.Writer.TryWrite(Protocol.Serialize(message));

    public void SendMove(int pieceId, int x, int z) =>
        Send(new NetMessage { Type = "move", PieceId = pieceId, X = x, Z = z });

    public void SendMine(int pieceId, int x, int z) =>
        Send(new NetMessage { Type = "mine", PieceId = pieceId, X = x, Z = z });

    public void SendBuy(PieceKind kind) =>
        Send(new NetMessage { Type = "buy", Kind = kind });

    public void Dispose()
    {
        _cts.Cancel();
        try { _tcp.Close(); } catch { }
        _cts.Dispose();
    }
}
