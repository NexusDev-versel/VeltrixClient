using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Diagnostics;

namespace VeltrixClient;

internal sealed record VlessServer(string Name, string Host, int Port, Guid Id, Dictionary<string, string> Options)
{
    internal string Get(string key, string fallback = "") => Options.GetValueOrDefault(key, fallback);
    internal string Network => Get("type", "tcp").ToLowerInvariant();
    internal string Security => Get("security", "none").ToLowerInvariant();
    internal string Transport => $"{Network.ToUpperInvariant()} · {Security.ToUpperInvariant()}";
    internal string Identity => $"{Host}:{Port}/{Network}/{Get("sni")}/{Get("path")}";

    internal static VlessServer Parse(string line)
    {
        if (line.Length > 16384 || !Uri.TryCreate(line, UriKind.Absolute, out var link) ||
            link.Scheme != "vless" || link.Port is < 1 or > 65535 ||
            !Guid.TryParse(link.UserInfo, out var id) || string.IsNullOrEmpty(link.IdnHost))
            throw new FormatException();

        var options = new Dictionary<string, string>();
        foreach (var item in link.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2);
            if (pair.Length == 2) options[Uri.UnescapeDataString(pair[0])] = Uri.UnescapeDataString(pair[1]);
        }
        var name = Uri.UnescapeDataString(link.Fragment.TrimStart('#')).Trim();
        if (string.IsNullOrWhiteSpace(name)) name = link.IdnHost;
        var server = new VlessServer(name, link.IdnHost, link.Port, id, options);
        if (server.Network is not ("tcp" or "raw" or "xhttp") ||
            server.Security is not ("reality" or "tls" or "none") ||
            server.Get("encryption", "none") != "none" ||
            server.Get("flow") is not ("" or "xtls-rprx-vision" or "xtls-rprx-vision-udp443") ||
            server.Get("headerType", "none") != "none" ||
            server.Security == "reality" && (server.Get("pbk") == "" || server.Get("sni") == ""))
            throw new FormatException();
        return server;
    }

    internal Task<string> PingAsync(CancellationToken token) => PingAsync(ClientPreferences.Current.Ping, token);

    internal async Task<string> PingAsync(PingMode mode, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(mode == PingMode.Vless ? 20 : 4));
        try
        {
            if (mode == PingMode.Vless) return await MeasureVlessAsync(deadline.Token);
            var addresses = await EndpointDns.ResolveAsync(Host, deadline.Token);
            if (addresses.Length == 0) return "нет DNS";
            if (mode == PingMode.Icmp)
            {
                using var ping = new Ping();
                var target = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
                var reply = await ping.SendPingAsync(target, TimeSpan.FromSeconds(4), cancellationToken: deadline.Token);
                return reply.Status == IPStatus.Success ? $"{reply.RoundtripTime} мс" : "нет ответа";
            }
            using var socket = new TcpClient();
            var sw = Stopwatch.StartNew();
            await socket.ConnectAsync(addresses, Port, deadline.Token);
            return $"{sw.ElapsedMilliseconds} мс";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return "тайм-аут"; }
        catch (Exception ex) when (ex is SocketException or HttpRequestException or JsonException or PingException or
            IOException or FormatException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return "нет ответа";
        }
    }

    private async Task<string> MeasureVlessAsync(CancellationToken token)
    {
        // A separate loopback HTTP proxy tests this exact UUID without changing WinINet or TUN.
        token.ThrowIfCancellationRequested();
        int port = NetworkWorker.AvailablePort();
        using var probe = NetworkWorker.Start(XrayConfig.Create(this, port, false, probePort: port));
        void Terminate()
        {
            try { if (!probe.HasExited) probe.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var shutdown = token.Register(Terminate);
        try
        {
            await NetworkWorker.WaitForListenerAsync(probe, port, token);
            var sw = Stopwatch.StartNew();
            return await NetworkWorker.ProbeAsync(port, token) ? $"{sw.ElapsedMilliseconds} мс" : "нет ответа";
        }
        finally { Terminate(); }
    }
}

internal sealed record Subscription(string Source, string Title, VlessServer[] Servers, DateTimeOffset Updated)
{
    internal bool IsLink => Source.StartsWith("vless://", StringComparison.OrdinalIgnoreCase);
    internal int FindServer(VlessServer? previous)
    {
        if (previous == null) return -1;
        // Several exits share a single bridge socket. Its address cannot identify an exit.
        int Unique(Func<VlessServer, bool> predicate)
        {
            int first = Array.FindIndex(Servers, s => predicate(s));
            return first >= 0 && !Servers.Skip(first + 1).Any(predicate) ? first : -1;
        }
        int exact = Unique(s => s.Id == previous.Id && s.Identity == previous.Identity);
        if (exact >= 0) return exact;
        int rotated = Unique(s => s.Name == previous.Name && s.Identity == previous.Identity);
        return rotated >= 0 ? rotated : Unique(s => s.Name == previous.Name);
    }

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectCallback = EndpointDns.ConnectAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
        MaxAutomaticRedirections = 4
    }) { Timeout = TimeSpan.FromSeconds(18), MaxResponseContentBufferSize = 1024 * 1024 };

    internal static async Task<Subscription> LoadAsync(string source, CancellationToken token)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var url))
            throw new FormatException();
        if (url.Scheme == "vless")
            return new(source, "Ключ VLESS", [VlessServer.Parse(source)], DateTimeOffset.Now);
        if (url.Scheme is not ("https" or "http") || string.IsNullOrEmpty(url.Host) || url.UserInfo.Length != 0)
            throw new FormatException();

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("VeltrixClient/1.0");
        using var response = await Http.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return new(source, url.IdnHost, [], DateTimeOffset.Now);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(null, null, response.StatusCode);
        var title = url.IdnHost;
        if (response.Headers.TryGetValues("Profile-Title", out var values) && values.FirstOrDefault() is string header)
        {
            try
            {
                if (header.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
                    header = Decode(header[7..]);
                if (!string.IsNullOrWhiteSpace(header) && header.Length <= 80) title = header;
            }
            catch (FormatException) { }
        }
        var payload = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(token));
        return new(source, title, Parse(payload), DateTimeOffset.Now);
    }

    internal static VlessServer[] Parse(string text)
    {
        text = text.Trim().TrimStart('\uFEFF');
        if (!text.Contains("://"))
        {
            if (text.Length == 0) throw new FormatException();
            text = Decode(text);
            if (string.IsNullOrWhiteSpace(text)) return [];
        }
        List<VlessServer> servers = [];
        foreach (var line in text.TrimStart('\uFEFF').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith("vless://", StringComparison.OrdinalIgnoreCase)) continue;
            try { servers.Add(VlessServer.Parse(line)); }
            catch (FormatException) { continue; }
            if (servers.Count == 128) break;
        }
        if (servers.Count == 0) throw new FormatException();
        return [.. servers];
    }

    private static string Decode(string text)
    {
        var b64 = string.Concat(text.Where(c => !char.IsWhiteSpace(c))).Replace('-', '+').Replace('_', '/');
        return Encoding.UTF8.GetString(Convert.FromBase64String(b64.PadRight((b64.Length + 3) / 4 * 4, '=')));
    }
}

internal sealed record ClientState(Subscription[] Subscriptions, int Current = 0, int Server = 0, bool Tun = true)
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VeltrixClient");
    private static readonly string FileName = Path.Combine(Folder, "subscriptions.bin");

    internal static ClientState Read()
    {
        if (!File.Exists(FileName)) return new([]);
        byte[] content = ProtectedData.Unprotect(File.ReadAllBytes(FileName), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<ClientState>(content) ?? throw new InvalidDataException();
    }

    internal void Save()
    {
        Directory.CreateDirectory(Folder);
        byte[] content = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser);
        var temp = FileName + ".tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, FileName, true);
    }
}
