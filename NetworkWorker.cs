using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VeltrixClient;

internal sealed record NetworkRequest(VlessServer Server, string[] DirectDomains, string[] DirectIps)
{
    internal static NetworkRequest Create(VlessServer server)
    {
        var preferences = ClientPreferences.Current;
        return new(server, preferences.DirectDomains, preferences.DirectIps);
    }
}

internal static class NetworkWorker
{
    private static readonly string Core = Path.Combine(AppContext.BaseDirectory, "Core");
    internal static async Task<int> RunAsync(string channel, bool tun)
    {
        if (!channel.StartsWith("Veltrix-", StringComparison.Ordinal) || !Guid.TryParseExact(channel[8..], "N", out _))
            return 1;
        using var pipe = new NamedPipeClientStream(".", channel, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification, HandleInheritability.None);
        await pipe.ConnectAsync(10000);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = TextWriter.Synchronized(new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true });
        var recent = new Dictionary<string, long>();
        void Report(string message)
        {
            // Both Xray output streams and the worker share this pipe. Only fixed
            // diagnostic categories cross it, never a server link, IP or requested URL.
            lock (recent)
            {
                var now = Environment.TickCount64;
                if (recent.TryGetValue(message, out long last) && now - last < 5000) return;
                recent[message] = now;
            }
            try { writer.WriteLine("log:" + message); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        }
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (line == null || line.Length > 131072) return 1;
        var stop = reader.ReadLineAsync();
        using var cancel = new CancellationTokenSource();
        _ = stop.ContinueWith(_ => cancel.Cancel(), TaskScheduler.Default);
        bool changingProxy = false;
        Process? xray = null;
        try
        {
            var request = JsonSerializer.Deserialize<NetworkRequest>(line) ?? throw new FormatException();
            var server = request.Server ?? throw new FormatException();
            ClientPreferences.Validate(request.DirectDomains, request.DirectIps);
            if (server.Network is not ("tcp" or "raw" or "xhttp") || server.Security is not ("reality" or "tls" or "none"))
                throw new FormatException();
            // Resolve the bridge before Windows routes and DNS are redirected into the new adapter.
            if (tun && !IPAddress.TryParse(server.Host, out _))
            {
                var addresses = await EndpointDns.ResolveAsync(server.Host, cancel.Token).WaitAsync(TimeSpan.FromSeconds(7));
                var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.First();
                var options = new Dictionary<string, string>(server.Options);
                options.TryAdd("sni", server.Host);
                options.TryAdd("host", server.Host);
                server = server with { Host = address.ToString(), Options = options };
            }
            int port = AvailablePort();
            int probePort = port;
            if (!tun && (request.DirectDomains.Length != 0 || request.DirectIps.Length != 0))
            {
                do { probePort = AvailablePort(); } while (probePort == port);
            }
            bool ipv6 = !tun || HasIpv6Gateway();
            Report(!tun ? "Прокси · запуск Xray" : ipv6 ? "TUN · DNS IPv4 и IPv6" : "TUN · DNS только IPv4");
            xray = Start(XrayConfig.Create(server, port, tun, request.DirectDomains, request.DirectIps,
                ipv6, probePort == port ? null : probePort), Report);
            var exit = xray.WaitForExitAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            await WaitForListenerAsync(xray, port, timeout.Token);
            Report("Xray · локальный порт готов");
            if (!await ProbeAsync(probePort, timeout.Token))
            {
                Report("Xray · проверка HTTPS через сервер не пройдена");
                await writer.WriteLineAsync("unreachable");
                return 2;
            }
            Report("Xray · HTTPS через сервер работает");
            if (tun && !await ProbeTunnelAsync(timeout.Token))
            {
                Report("TUN · проверка DNS и HTTPS через адаптер не пройдена");
                await writer.WriteLineAsync("tun-unreachable");
                return 2;
            }
            cancel.Token.ThrowIfCancellationRequested();
            if (!tun)
            {
                changingProxy = true;
                WindowsProxy.Enable(port);
            }
            Report(tun ? "TUN · DNS и HTTPS через адаптер работают" : "Прокси · настройки Windows применены");
            await writer.WriteLineAsync("ready");
            if (await Task.WhenAny(stop, exit) == exit)
                Report($"Xray · процесс завершился с кодом {xray.ExitCode}");
            return 0;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            Report("Сетевой процесс · некорректный профиль или правила маршрутизации");
            await writer.WriteLineAsync("invalid");
            return 3;
        }
        catch (Exception ex)
        {
            if (!cancel.IsCancellationRequested)
                Report(ex switch
                {
                    InvalidDataException => "Xray · проверка файлов ядра не пройдена",
                    OperationCanceledException or TimeoutException => "Сетевой процесс · истекло время запуска",
                    SocketException => "Сетевой процесс · ошибка сокета или DNS",
                    UnauthorizedAccessException => "Сетевой процесс · недостаточно прав",
                    _ => "Сетевой процесс · ошибка запуска или выполнения"
                });
            throw;
        }
        finally
        {
            try { if (changingProxy) WindowsProxy.Recover(); }
            finally { if (xray != null) Stop(xray); }
        }
    }

    internal static int AvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    internal static string? Diagnostic(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        string line = raw.ToLowerInvariant();
        if (line.Contains("started") && !line.Contains("failed")) return null;
        if (line.Contains("dns") || line.Contains("lookup ")) return "Xray · ошибка DNS";
        if (line.Contains("wintun") || line.Contains("proxy/tun")) return "Xray · ошибка адаптера TUN";
        if (line.Contains("handshake") || line.Contains("certificate")) return "Xray · ошибка TLS или REALITY";
        if (line.Contains("timeout") || line.Contains("timed out")) return "Xray · тайм-аут сети";
        if (line.Contains("connection refused")) return "Xray · соединение отклонено";
        if (line.Contains("unreachable")) return "Xray · сеть недоступна";
        if (line.Contains("failed to load") || line.Contains("failed to build")) return "Xray · ошибка загрузки конфигурации";
        if (line.Contains("[error]") || line.Contains("failed") || line.Contains("panic:")) return "Xray · ошибка ядра или транспорта";
        if (line.Contains("[warning]")) return "Xray · предупреждение ядра";
        return null;
    }

    internal static Process Start(string config, Action<string>? report = null)
    {
        string binary = Path.Combine(Core, "xray.exe");
        Verify(binary, "AE822A90C80378365C4656B6606B3F226D36AA7CD4C1255C37FB8F031FCAB3EB");
        Verify(Path.Combine(Core, "wintun.dll"), "E5DA8447DC2C320EDC0FC52FA01885C103DE8C118481F683643CACC3220DAFCE");
        var settings = new ProcessStartInfo(binary, "run -format json -c stdin:")
        {
            WorkingDirectory = Core, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        settings.Environment["XRAY_LOCATION_ASSET"] = Core;
        settings.Environment["XRAY_LOCATION_CONFDIR"] = Path.Combine(Core, "unused");
        var process = Process.Start(settings) ?? throw new InvalidOperationException();
        try
        {
            if (report != null)
            {
                void OnOutput(object sender, DataReceivedEventArgs args)
                {
                    if (Diagnostic(args.Data) is { } message) report(message);
                }
                process.OutputDataReceived += OnOutput;
                process.ErrorDataReceived += OnOutput;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using (var stdin = process.StandardInput) stdin.Write(config);
            return process;
        }
        catch { Stop(process); throw; }
    }

    private static void Verify(string file, string sha256)
    {
        using var stream = File.OpenRead(file);
        if (Convert.ToHexString(SHA256.HashData(stream)) != sha256) throw new InvalidDataException();
    }

    internal static async Task WaitForListenerAsync(Process process, int port, CancellationToken token)
    {
        while (!process.HasExited)
        {
            try
            {
                using var socket = new TcpClient();
                await socket.ConnectAsync(IPAddress.Loopback, port, token);
                return;
            }
            catch (SocketException) { await Task.Delay(150, token); }
        }
        throw new InvalidOperationException();
    }

    private static bool HasIpv6Gateway() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
            adapter.OperationalStatus == OperationalStatus.Up && adapter.Name != "Veltrix" &&
            adapter.Supports(NetworkInterfaceComponent.IPv6) &&
            adapter.GetIPProperties().GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetworkV6 && !g.Address.Equals(IPAddress.IPv6Any)));

    internal static Task<bool> ProbeAsync(int port, CancellationToken token)
        => ProbeSitesAsync(new HttpClientHandler
        {
            Proxy = new WebProxy("127.0.0.1", port), AllowAutoRedirect = false, UseCookies = false
        }, token);

    private static Task<bool> ProbeTunnelAsync(CancellationToken token)
    {
        // Resolve via Windows and bind to the Wintun address. Neither WinINET nor
        // another default route can turn a broken TUN into a successful proxy test.
        return ProbeSitesAsync(new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ConnectCallback = async (context, cancellation) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, cancellation);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Parse(XrayConfig.TunAddress), 0));
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellation);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        }, token);
    }

    private static async Task<bool> ProbeSitesAsync(HttpMessageHandler handler, CancellationToken token)
    {
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        foreach (var target in new[] { "https://cp.cloudflare.com/generate_204", "https://www.gstatic.com/generate_204" })
        {
            try
            {
                using var response = await http.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.StatusCode == HttpStatusCode.NoContent) return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                token.ThrowIfCancellationRequested();
            }
        }
        return false;
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(nint handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList([Out] int[] ids, uint count);

    internal static void Stop(Process process)
    {
        try
        {
            if (process.HasExited) return;
            // Request a graceful Xray shutdown so it removes the adapter, DNS and WFP rules.
            if (AttachConsole(process.Id))
            {
                try
                {
                    var ids = new int[2];
                    if (GetConsoleProcessList(ids, 2) == 2 && ids.Contains(process.Id) && ids.Contains(Environment.ProcessId)
                        && SetConsoleCtrlHandler(0, true) && GenerateConsoleCtrlEvent(0, 0))
                        process.WaitForExit(3000);
                }
                finally { FreeConsole(); }
            }
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}
