using System.IO;
using System.Diagnostics;
using System.Net;
using System.Text;
using VeltrixClient;
var path = Path.Combine(Path.GetTempPath(), "veltrix-codex-final.fixture");
var subs = Subscription.Parse(File.ReadAllText(path));
if(Subscription.Parse("Cg==").Length!=0) throw new Exception("revocation not processed");
Console.WriteLine("Revocation: OK");
try
{
    var fetched=await Subscription.LoadAsync(File.ReadAllText(Path.Combine(Path.GetTempPath(), "veltrix-codex-test-main.url.txt")).Trim(), CancellationToken.None);
    Console.WriteLine($"Actual HTTPS download via ordinary URL: {fetched.Servers.Length}, profiles match: {subs.All(s=>fetched.FindServer(s)>=0)}");
}
catch(Exception ex) { Console.WriteLine($"Actual HTTPS error: {ex.GetType().Name}/{ex.InnerException?.GetType().Name}"); }
var old = subs.Take(3).Select((s,i) => subs[0] with { Name = $"Exit {i}", Id = Guid.NewGuid() }).ToArray();
var sample = new Subscription("", "", old.Reverse().ToArray(), DateTimeOffset.UtcNow);
var rotated = sample with { Servers = sample.Servers.Select(s => s with { Id = Guid.NewGuid() }).ToArray() };
foreach(int i in new[]{1,2}) {
    if (sample.FindServer(old[i])!=2-i || rotated.FindServer(old[i])!=2-i) throw new Exception("bad preserved selection");
    var removed = rotated with { Servers = rotated.Servers.Where(s=>s.Name!=old[i].Name).ToArray() };
    if (removed.FindServer(old[i])!=-1) throw new Exception("undesired substitution");
}
Console.WriteLine("Shared bridge exits 2/3: order, rotation and removal OK");
using(var runtime = new XrayRuntime(true)) { Console.WriteLine("TUN pipe ACL created"); }
foreach (bool tunAcl in new[]{true,false})
{
    using var runtime = new XrayRuntime(tunAcl);
    object Field(string name) => typeof(XrayRuntime).GetField(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(runtime)!;
    var pipe = (System.IO.Pipes.NamedPipeServerStream)Field("pipe");
    var channel = (string)Field("channel");
    var executable = Path.GetFullPath("bin/Release/net10.0-windows/VeltrixClient.exe");
    using var worker = Process.Start(new ProcessStartInfo(executable,$"--network {channel} {(tunAcl?"tun":"proxy")}"){UseShellExecute=false})!;
    await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(4));
    using var writer = new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
    using var reader = new StreamReader(pipe, leaveOpen:true);
    await writer.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new VlessServer("Fake","127.0.0.1",1,Guid.NewGuid(), new(){{"type","invalid"}})));
    if(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3))!="invalid") throw new Exception("IPC error");
    await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
    Console.WriteLine($"IPC {(tunAcl?"tun":"proxy")} unprivileged validation OK, no adapter activated");
}
Console.WriteLine($"Servers = {subs.Length}");
Console.WriteLine($"Read-only WinInet flags: {WindowsProxy.Read().Flags}");
if (Environment.GetEnvironmentVariable("CHECK_ROUTE")=="1")
{
    int port = NetworkWorker.AvailablePort();
    var config = XrayConfig.Create(subs[0], port, false).Replace("\"warning\"", "\"info\"");
    using var check = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Core", "xray.exe"), "run -format json -c stdin:") {
        WorkingDirectory=Path.Combine(AppContext.BaseDirectory,"Core"),RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true})!;
    using(var stdin = check.StandardInput) stdin.Write(config);
    using var cancel = new CancellationTokenSource(14000);
    await NetworkWorker.WaitForListenerAsync(check,port,cancel.Token);
    string[] targets = ["ya.ru","77.88.55.242","1.1.1.1","[2606:4700:4700::1111]","www.gstatic.com"];
    var logs = check.StandardOutput.ReadToEndAsync();
    var errors = check.StandardError.ReadToEndAsync();
    try {
        await Task.WhenAll(targets.Select(async host=>{
            using var socket = new System.Net.Sockets.TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback,port,cancel.Token);
            await socket.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {host}:443 HTTP/1.1\r\nHost: {host}:443\r\n\r\n"));
            await Task.Delay(6500);
        }));
    } finally { check.Kill(); await check.WaitForExitAsync(); }
    var records = ((await logs)+(await errors)).Split('\n');
    foreach(var target in targets) {
        var matches=records.Where(line=>line.Contains(target+":443") && line.Contains("accepted"));
        Console.WriteLine(target+" "+(matches.Any(s=>s.Contains("direct"))?"direct":matches.Any(s=>s.Contains("proxy"))?"proxy":"no record"));
    }
    return;
}
foreach (var server in subs)
{
    Console.WriteLine(server.Transport + " " + server.Get("flow", "-"));
    foreach(bool tun in new[]{ false, true })
    {
        var config = XrayConfig.Create(server, 41025, tun);
        using var test = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Core", "xray.exe"), "run -test -format json -c stdin:") {
            WorkingDirectory=Path.Combine(AppContext.BaseDirectory,"Core"),RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true})!;
        using(var stdin = test.StandardInput) stdin.Write(config);
        var log = test.StandardOutput.ReadToEnd();
        test.WaitForExit();
        Console.WriteLine($"{(tun?"TUN":"Proxy")} config check {test.ExitCode}");
        if(test.ExitCode!=0)
        {
            Console.WriteLine("failed");
            continue;
        }
    }
    if (Environment.GetEnvironmentVariable("CHECK_CONFIG_ONLY") == "1") continue;
    int port = NetworkWorker.AvailablePort();
    var proc = NetworkWorker.Start(XrayConfig.Create(server, port, false));
    try
    {
        using var limit = new CancellationTokenSource(22000);
        await NetworkWorker.WaitForListenerAsync(proc, port, limit.Token);
        Console.WriteLine($"Listener online. HTTPS via proxy: {await NetworkWorker.ProbeAsync(port, limit.Token)}");
    }
    catch(Exception ex) {Console.WriteLine("ERROR " + ex.GetType().Name);}
    finally { NetworkWorker.Stop(proc); }
}
