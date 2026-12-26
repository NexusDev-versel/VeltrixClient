using System.Net;
using System.IO;
using System.Text;
using System.Net.Sockets;
using System.Text.Json;
using VeltrixClient;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var prefs = new ClientPreferences(PingMode.Tcp, [], []).WithBypass(
    "Example.org.\r\n*.example.org\nпример.рф\n192.0.2.0/24\n2001:db8::/32\n192.0.2.10\n::1");
Check(prefs.DirectDomains.SequenceEqual(["example.org", "xn--e1afmkfd.xn--p1ai"]), "IDNA / duplicate");
Check(prefs.DirectIps.Length == 4, "IPv4/6");
foreach (string bad in new[] { "https://example.com", "example.org/path", "example.org:8080", "geoip:ru",
    "domain:test.com", "127.1", "999.1.1.1", "1.2.3.4/33", "2001:db8::/129", "foo..org", "*.127.0.0.1" })
{
    try { prefs.WithBypass(bad); throw new Exception("Invalid rule accepted: " + bad); }
    catch (FormatException) { }
}
ClientLog.Write("https://example.org/secret-value vless://demo@host:443 token=secret-value 01234567-89ab-cdef-0123-456789abcdef");
Check(!ClientLog.Snapshot().Contains("secret-value") && !ClientLog.Snapshot().Contains("01234567") &&
    !ClientLog.Snapshot().Contains("demo"), "secret in log");
ClientLog.Clear();
Check(ClientLog.Snapshot() == "", "clear");
var diagnostic = NetworkWorker.Diagnostic("[Warning] dns lookup failed at https://example.com/secret-value");
Check(diagnostic != null && !diagnostic.Contains("secret-value"), "raw stderr data");
using (var messages = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes($"log:{diagnostic}\nready\nlog:runtime\n"))))
{
    Check(await XrayRuntime.ReadStatusAsync(messages, default) == "ready", "status lost after diagnostics");
    Check(await XrayRuntime.ReadStatusAsync(messages, default) == null, "end of stream");
    Check(ClientLog.Snapshot().Contains("DNS") && ClientLog.Snapshot().Contains("runtime"), "worker diagnostics");
}

using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var server = new VlessServer("Local", "127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, Guid.NewGuid(), []);
foreach (bool tun in new[] { true, false })
{
    using var config = JsonDocument.Parse(XrayConfig.Create(server, 12345, tun, prefs.DirectDomains, prefs.DirectIps));
    var direct = config.RootElement.GetProperty("routing").GetProperty("rules").EnumerateArray()
        .Where(rule => rule.GetProperty("outboundTag").GetString() == "direct").ToArray();
    Check(direct.Any(r => r.TryGetProperty("domain", out var d) && d.EnumerateArray().Any(v => v.GetString() == "domain:example.org")), "Domain bypass");
    Check(direct.Any(r => r.TryGetProperty("ip", out var ip) && ip.EnumerateArray().Any(v => v.GetString() == "2001:db8::/32")), "CIDR bypass");
}
foreach (var mode in new[] { PingMode.Tcp, PingMode.Icmp })
    Check((await server.PingAsync(mode, default)).EndsWith(" мс"), $"Loopback {mode}");
Console.WriteLine("OK: IDNA, CIDR, invalid rules, direct routing, log, TCP, ICMP");
if (args.Contains("--live"))
{
    var state = ClientState.Read();
    var profile = state.Subscriptions[state.Current].Servers[state.Server];
    var result = await profile.PingAsync(PingMode.Vless, default);
    Console.WriteLine("Selected profile HTTPS: " + result);
    Check(result.EndsWith(" мс"), "HTTPS through VLESS");
}
