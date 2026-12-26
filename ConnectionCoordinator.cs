namespace VeltrixClient;

internal interface INetworkSession : IAsyncDisposable
{
    bool IsAlive { get; }
    Task ConnectAsync(VlessServer server, bool tun, CancellationToken token);
}

// Requests originate on the UI dispatcher. Only one worker may own WinINet or
// the adapter at a time, even while a superseded request is waiting for UAC.
internal sealed class ConnectionCoordinator(Func<bool, INetworkSession> create)
{
    private readonly SemaphoreSlim transition = new(1, 1);
    private CancellationTokenSource? pending;
    private INetworkSession? current;
    internal bool Requested { get; private set; }
    internal bool IsAlive => current?.IsAlive == true;

    // False means a newer request owns the UI, including its status message.
    internal async Task<bool> ChangeAsync(bool tun, Func<CancellationToken, Task<VlessServer>>? target)
    {
        using var request = new CancellationTokenSource();
        var previous = pending;
        pending = request;
        Requested = target != null;
        previous?.Cancel();
        await transition.WaitAsync();
        try
        {
            if (request.IsCancellationRequested) return false;
            await StopAsync();
            if (request.IsCancellationRequested) return false;
            if (target == null) return true;
            var server = await target(request.Token);
            request.Token.ThrowIfCancellationRequested();
            current = create(tun);
            await current.ConnectAsync(server, tun, request.Token);
            request.Token.ThrowIfCancellationRequested();
            return true;
        }
        catch
        {
            if (request.IsCancellationRequested) return false;
            Requested = false;
            await StopAsync();
            throw;
        }
        finally
        {
            if (pending == request) pending = null;
            transition.Release();
        }
    }

    private async Task StopAsync()
    {
        if (current == null) return;
        await current.DisposeAsync();
        current = null;
    }
}

internal sealed class TunConnectivityException : Exception;
internal sealed class NetworkCleanupException(Exception cause) : Exception(null, cause);
