using System.Windows;

namespace VeltrixClient;

public partial class App : Application
{
    private Mutex? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--network", var channel, "tun" or "proxy"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { Shutdown(Task.Run(() => NetworkWorker.RunAsync(channel, e.Args[2] == "tun")).GetAwaiter().GetResult()); }
            catch { Shutdown(1); }
            return;
        }

        instance = new Mutex(true, @"Local\VeltrixClient.UI", out bool owns);
        if (!owns)
        {
            MessageBox.Show("VeltrixClient уже открыт.", "VeltrixClient");
            Shutdown();
            return;
        }
        try { WindowsProxy.Recover(); }
        catch
        {
            MessageBox.Show("Не удалось восстановить параметры прокси предыдущего сеанса. Проверьте раздел «Сеть и Интернет → Прокси-сервер» в Windows.", "VeltrixClient");
        }
        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
