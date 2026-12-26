using VeltrixClient;

var sessions = new List<Session>();
var coordinator = new ConnectionCoordinator(tun =>
{
    Check(sessions.All(s => s.Stopped), "overlapping workers");
    var instance = new Session(tun);
    sessions.Add(instance);
    return instance;
});

static void Check(bool success, string reason)
{
    if (!success) throw new InvalidOperationException(reason);
}
Task<bool> Select(string name, bool tun) => coordinator.ChangeAsync(tun, _ => Task.FromResult(new VlessServer(name)));
Task<bool> Stop() => coordinator.ChangeAsync(false, null);

Check(await Select("one", false), "initial proxy connection");
var slowStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
sessions[0].StopDelay = slowStop.Task;
var switchServer = Select("two", false);
var switchMode = Select("two", true);
var last = Select("three", true);
Check(!last.IsCompleted && sessions.Count == 1, "did not wait for proxy recovery");
slowStop.SetResult();
Check(!await switchServer && !await switchMode && await last, "stale switch won");
Check(sessions.Count == 2 && sessions.Last() is { Tun: true, Name: "three" }, "wrong final target");
Check(await Select("four", true) && sessions.Last().Name == "four", "same mode, different server");
Check(await Select("four", false) && !sessions.Last().Tun, "same server, different mode");

var pending = Select("slow", false);
Check(await Stop() && !await pending && !coordinator.Requested && !coordinator.IsAlive, "disconnect while connecting");
try { await Select("failed", true); throw new InvalidOperationException("connection failed silently"); }
catch (IOException) { }
Check(!coordinator.Requested && sessions.All(s => s.Stopped), "failed worker was not disposed");
Check(await Select("retry", false) && await Stop(), "failed to recover");
Console.WriteLine("OK: serialized worker ownership, latest selection, mode/server switching, cancellation, failure and retry.");

namespace VeltrixClient
{
    internal sealed record VlessServer(string Name);
    internal sealed class Session(bool tun) : INetworkSession
    {
        internal bool Tun { get; } = tun;
        internal string? Name { get; private set; }
        internal bool Stopped { get; private set; }
        internal Task StopDelay { get; set; } = Task.CompletedTask;
        public bool IsAlive => !Stopped;
        public async Task ConnectAsync(VlessServer server, bool tun, CancellationToken token)
        {
            if (tun != Tun) throw new InvalidOperationException("mode mismatch");
            Name = server.Name;
            if (Name == "slow") await Task.Delay(Timeout.Infinite, token);
            if (Name == "failed") throw new IOException();
        }
        public async ValueTask DisposeAsync()
        {
            await StopDelay;
            Stopped = true;
        }
    }
}
