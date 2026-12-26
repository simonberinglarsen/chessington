using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Chessington.Server.Net;

/// <summary>
/// Discovers the machine's LAN and public IPv4 addresses so a host can share them with players.
/// </summary>
public static class HostAddresses
{
    /// <summary>
    /// Returns the most likely LAN IPv4 address of this machine: prefers an active non-loopback
    /// interface that has a default gateway (the usual Wi-Fi/Ethernet adapter), and skips APIPA
    /// (169.254.x.x) addresses. Returns null when no usable address is found.
    /// </summary>
    public static string? GetLocalIPv4()
    {
        try
        {
            NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
            string? fallback = null;
            foreach (NetworkInterface nic in interfaces)
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties props;
                try
                {
                    props = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

                foreach (UnicastIPAddressInformation unicast in props.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    if (IPAddress.IsLoopback(unicast.Address))
                        continue;
                    string address = unicast.Address.ToString();
                    if (address.StartsWith("169.254.", StringComparison.Ordinal))
                        continue;
                    if (hasGateway)
                        return address;
                    fallback ??= address;
                }
            }

            return fallback;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Asks an external service for this machine's public IPv4 address. Returns null if the machine
    /// is offline or the lookup is blocked; callers should treat the address as optional.
    /// </summary>
    public static async Task<string?> GetExternalIPv4Async(CancellationToken cancellationToken = default)
    {
        string[] services = { "https://api.ipify.org", "https://ifconfig.me/ip" };
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        foreach (string service in services)
        {
            try
            {
                string text = (await http.GetStringAsync(service, cancellationToken).ConfigureAwait(false)).Trim();
                if (IPAddress.TryParse(text, out IPAddress? ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                    return ip.ToString();
            }
            catch
            {
                // Try the next service; external IP is best-effort.
            }
        }

        return null;
    }
}
