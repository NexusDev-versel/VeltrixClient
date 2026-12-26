using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Net.Http;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace VeltrixClient;

/// <summary>The UI owns the pipe. Closing it also stops the worker if the UI crashes.</summary>
internal sealed class XrayRuntime : INetworkSession
{
    private readonly string channel = $"Veltrix-{Guid.NewGuid():N}";
    private readonly NamedPipeServerStream pipe;
    private Process? worker;
    private readonly bool usesProxy;
    public bool IsAlive => worker is { HasExited: false } && pipe.IsConnected;

    internal XrayRuntime(bool tun)
    {
        usesProxy = !tun;
        if (!tun)
        {
            pipe = new(channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            return;
        }
        // A standard user can approve UAC with a separate administrator account.
        // Verify the exact child PID before sending the selected key, in either mode.
        using var identity = WindowsIdentity.GetCurrent();
        var permissions = new PipeSecurity();
        permissions.SetAccessRuleProtection(true, false);
        permissions.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        permissions.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        pipe = NamedPipeServerStreamAcl.Create(channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, permissions);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);

    public async Task ConnectAsync(VlessServer server, bool tun, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var settings = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = tun ? "runas" : "open",
            WorkingDirectory = AppContext.BaseDirectory,
            Arguments = $"--network {channel} {(tun ? "tun" : "proxy")}"
        };
        worker = await Task.Run(() => Process.Start(settings), token) ?? throw new InvalidOperationException();
        token.ThrowIfCancellationRequested();
        timeout.CancelAfter(TimeSpan.FromSeconds(55));
        var connect = pipe.WaitForConnectionAsync(timeout.Token);
        if (await Task.WhenAny(connect, worker.WaitForExitAsync(timeout.Token)) != connect)
            throw new InvalidOperationException();
        await connect;
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) || pid != worker.Id)
            throw new InvalidOperationException();
        var input = new StreamReader(pipe, leaveOpen: true);
        using var output = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        try
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(NetworkRequest.Create(server)).AsMemory(), timeout.Token);
            var status = await ReadStatusAsync(input, timeout.Token);
            if (status == "tun-unreachable") throw new TunConnectivityException();
            if (status == "unreachable") throw new HttpRequestException();
            if (status == "invalid") throw new FormatException();
            if (status != "ready") throw new InvalidOperationException();
        }
        catch { input.Dispose(); throw; }
        _ = DrainDiagnosticsAsync(input);
    }

    internal static async Task<string?> ReadStatusAsync(StreamReader input, CancellationToken token)
    {
        while (true)
        {
            var line = await input.ReadLineAsync(token).ConfigureAwait(false);
            if (line?.StartsWith("log:", StringComparison.Ordinal) != true) return line;
            ClientLog.Write(line[4..]);
        }
    }

    private static async Task DrainDiagnosticsAsync(StreamReader input)
    {
        // Closing the pipe stops the worker and cancels this pending read together.
        using (input)
        {
            try { await ReadStatusAsync(input, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        pipe.Dispose();
        if (worker == null) return;
        try
        {
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
            if (usesProxy) await Task.Run(WindowsProxy.Recover);
            worker.Dispose();
            worker = null;
        }
        catch (Exception ex) { throw new NetworkCleanupException(ex); }
    }
}
