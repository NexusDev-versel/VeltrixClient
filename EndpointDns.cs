using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace VeltrixClient;

internal static class EndpointDns
{
    private static readonly HttpClient Resolver = new(new HttpClientHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 65536 };

    private static bool Fake(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.GetAddressBytes() is [198, 18 or 19, _, _];
    }

    internal static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken token)
    {
        if (IPAddress.TryParse(host, out var address)) return [address];
        var addresses = await Dns.GetHostAddressesAsync(host, token);
        if (!addresses.Any(Fake)) return addresses;
        // A second VPN may have replaced the public DNS record with a benchmarking address.
        // Query the hostname only. SocketsHttpHandler still verifies the original TLS hostname.
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A");
        request.Headers.Accept.ParseAdd("application/dns-json");
        using var reply = await Resolver.SendAsync(request, token);
        reply.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(token));
        if (json.RootElement.TryGetProperty("Answer", out var answers))
        {
            var real = answers.EnumerateArray().Where(a => a.GetProperty("type").GetInt32() == 1)
                .Select(a => IPAddress.Parse(a.GetProperty("data").GetString()!))
                .Where(a => !Fake(a) && !IPAddress.IsLoopback(a)).ToArray();
            if (real.Length > 0) return real;
        }
        throw new HttpRequestException();
    }

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var addresses = await ResolveAsync(context.DnsEndPoint.Host, token);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
}
