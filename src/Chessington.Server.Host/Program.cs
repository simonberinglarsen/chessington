using Chessington.Server.Net;

int port = 25000;
if (args.Length > 0 && int.TryParse(args[0], out int parsed) && parsed > 0 && parsed <= 65535)
    port = parsed;

using var server = new NetworkServer(port);
server.Start();

Console.WriteLine($"Chessington headless server listening on port {server.Port}");
string? localIp = HostAddresses.GetLocalIPv4();
Console.WriteLine($"  LAN address:      {(localIp is null ? "unavailable" : $"{localIp}:{server.Port}")}");
string? externalIp = await HostAddresses.GetExternalIPv4Async();
Console.WriteLine($"  Internet address: {(externalIp is null ? "unavailable" : $"{externalIp}:{server.Port}")}");
Console.WriteLine("Share the LAN address with players on your network, or the internet address with remote players (requires port forwarding).");
Console.WriteLine("Waiting for 2 players (first = White, second = Black). Press Ctrl+C to stop.");

var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.TrySetResult();
};
await stop.Task;
