using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VeltrixClient;

public partial class MainWindow
{
    private void BuildCompactDashboard()
    {
        var violet = Ink("#BD9AFF");
        var neutral = Ink("#292630");
        var catalog = new StackPanel();
        var selected = Label("", 16, violet, true);
        selected.HorizontalAlignment = HorizontalAlignment.Center;
        var notice = Label("", 13, muted);
        notice.HorizontalAlignment = HorizontalAlignment.Center;
        notice.TextAlignment = TextAlignment.Center;
        notice.Margin = new Thickness(0, 8, 0, 14);
        var query = new TextBox { Background = neutral, Foreground = Foreground, BorderBrush = Ink("#41404A"), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 10) };
        var lists = new[] { new StackPanel(), new StackPanel() };

        Shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        Shell.ColumnDefinitions.Add(new ColumnDefinition());
        var nav = new StackPanel { Background = Ink("#201D26") };
        Shell.Children.Add(nav);
        nav.Children.Add(new Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/VeltrixIcon.png")),
            Width = 42, Height = 42, Stretch = Stretch.Uniform, Margin = new Thickness(0, 12, 0, 20),
            ToolTip = "VeltrixClient"
        });
        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        Shell.Children.Add(scroll);
        page.Margin = new Thickness(16, 14, 16, 12);
        var routes = new[] { home, catalog, settings };
        var icons = new[] { "⌂", "▤", "⚙" };
        var names = new[] { "Главная", "Серверы", "Настройки" };
        Button[] buttons = [];
        buttons = icons.Select((icon, i) => CompactButton(icon, names[i], () => Show(i))).ToArray();
        foreach (var button in buttons)
        {
            button.Width = 42;
            button.FontSize = 19;
            button.Margin = new Thickness(0, 0, 0, 7);
            nav.Children.Add(button);
        }
        void Show(int index)
        {
            if (page.Children.Contains(routes[index])) return;
            page.Children.Clear();
            page.Children.Add(routes[index]);
            if (SystemParameters.ClientAreaAnimation)
            {
                var slide = new TranslateTransform();
                page.RenderTransform = slide;
                var fade = Motion(1, 180);
                fade.From = .55;
                var shift = Motion(0, 180);
                shift.From = 8;
                page.BeginAnimation(OpacityProperty, fade);
                slide.BeginAnimation(TranslateTransform.YProperty, shift);
            }
            for (int i = 0; i < buttons.Length; i++) buttons[i].Background = i == index ? accent : neutral;
            scroll.ScrollToTop();
        }

        var modes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var tun = Action("TUN", () => { });
        var proxy = Action("Системный прокси", () => { });
        modes.Children.Add(tun);
        modes.Children.Add(proxy);
        home.Children.Add(modes);
        var modeHint = Label("", 12, muted);
        modeHint.HorizontalAlignment = HorizontalAlignment.Center;
        modeHint.TextAlignment = TextAlignment.Center;
        home.Children.Add(modeHint);
        var circle = new Button { Width = 110, Height = 110, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 14), Cursor = System.Windows.Input.Cursors.Hand };
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(55));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(Border.BorderBrushProperty, violet);
        ring.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var iconPath = new FrameworkElementFactory(typeof(Path));
        iconPath.SetValue(Path.DataProperty, Geometry.Parse("M16,2 L29,7 V16 C29,25 22,31 16,34 C10,31 3,25 3,16 V7 Z"));
        iconPath.SetValue(Path.StrokeProperty, violet);
        iconPath.SetValue(Path.StrokeThicknessProperty, 2.8);
        iconPath.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        iconPath.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        ring.AppendChild(iconPath);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = ring };
        circle.Template = template;
        AnimateButton(circle);
        home.Children.Add(circle);
        home.Children.Add(selected);
        home.Children.Add(notice);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var add = Action("+  Добавить подписку", () => { }, true);
        var ping = Action("◉  Проверить задержку", () => { });
        actions.Children.Add(add);
        actions.Children.Add(ping);
        home.Children.Add(actions);
        home.Children.Add(lists[0]);
        var header = new DockPanel();
        var addCatalog = CompactButton("+", "Добавить подписку", () => { });
        addCatalog.Background = accent;
        addCatalog.Width = 38;
        addCatalog.FontSize = 21;
        DockPanel.SetDock(addCatalog, Dock.Right);
        header.Children.Add(addCatalog);
        header.Children.Add(Label("Серверы", 27, bold: true));
        catalog.Children.Add(header);
        var summary = Label("", 13, muted);
        summary.Margin = new Thickness(0, 4, 0, 14);
        catalog.Children.Add(summary);
        catalog.Children.Add(Label("Поиск серверов", 12, muted));
        System.Windows.Automation.AutomationProperties.SetName(query, "Поиск серверов");
        catalog.Children.Add(query);
        catalog.Children.Add(lists[1]);

        var connectionStatus = "";
        var latency = new Dictionary<(string, Guid), string>();
        var lifetime = new CancellationTokenSource();
        var refreshes = new Dictionary<Subscription, Task<Subscription>>();
        var updates = new HashSet<string>();
        var connection = new ConnectionCoordinator(tunMode => new XrayRuntime(tunMode));
        CancellationTokenSource? measurement = null;
        ClientState state;
        try { state = ClientState.Read(); }
        catch
        {
            state = new([]);
            connectionStatus = "Сохранённые подписки не удалось прочитать. Добавьте ссылку заново.";
        }

        tun.Click += (_, _) => ChangeMode(true);
        proxy.Click += (_, _) => ChangeMode(false);
        add.Click += (_, _) => Import();
        addCatalog.Click += (_, _) => Import();
        ping.Click += (_, _) => Ping();

        Subscription? Active() => state.Subscriptions.ElementAtOrDefault(state.Current);
        VlessServer? Selected() => Active()?.Servers.ElementAtOrDefault(state.Server);
        void Save(ClientState next)
        {
            next.Save();
            state = next;
        }
        void Report(string message)
        {
            connectionStatus = message;
            ClientLog.Write(message);
            Status();
        }
        void Reconnect()
        {
            if (connection.Requested) _ = Transition(true);
            else Paint();
        }
        void Choose(ClientState next)
        {
            try
            {
                if (state == next) return;
                Save(next);
                if (!connection.Requested) connectionStatus = "";
                Paint();
                Reconnect();
            }
            catch (Exception ex) { Report(ErrorText(ex)); }
        }
        void ChangeMode(bool useTun) => Choose(state with { Tun = useTun });
        void Import()
        {
            if (OpenSubscriptionImport() is not { } sub || lifetime.IsCancellationRequested) return;
            try
            {
                var subscriptions = state.Subscriptions.ToList();
                var index = subscriptions.FindIndex(item => item.Source == sub.Source);
                if (index < 0) { index = subscriptions.Count; subscriptions.Add(sub); }
                else subscriptions[index] = sub;
                int position = Active()?.Source == sub.Source ? Math.Max(0, sub.FindServer(Selected())) : 0;
                Save(state with { Subscriptions = [.. subscriptions], Current = index, Server = position });
                ResetLatency();
                Show(0);
                if (connection.Requested) _ = Transition(Selected() != null, disconnected: InactiveSubscription);
                else Report(sub.Servers.Length == 0 ? InactiveSubscription : "Серверы загружены. Нажмите на щит для подключения.");
            }
            catch (Exception ex) { MessageBox.Show(this, ErrorText(ex), "Подписка"); }
        }

        void ResetLatency()
        {
            measurement?.Cancel();
            measurement = null;
            latency.Clear();
            Paint();
        }
        async void Ping()
        {
            if (measurement != null) { ResetLatency(); return; }
            using var batch = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            measurement = batch;
            var prefs = ClientPreferences.Current;
            Status();
            try
            {
                var entries = state.Subscriptions.SelectMany(s => s.Servers).DistinctBy(s => (s.Identity, s.Id)).ToArray();
                var options = new ParallelOptions { CancellationToken = batch.Token, MaxDegreeOfParallelism = prefs.Ping == PingMode.Vless ? 2 : 6 };
                ClientLog.Write($"Проверка задержки · {prefs.PingLabel} · серверов {entries.Length}");
                var results = new System.Collections.Concurrent.ConcurrentDictionary<(string, Guid), string>();
                await Parallel.ForEachAsync(entries, options, async (server, token) =>
                    results[(server.Identity, server.Id)] = await server.PingAsync(prefs.Ping, token));
                if (!batch.IsCancellationRequested)
                {
                    latency = new(results);
                    ClientLog.Write($"Задержка проверена · {results.Count}");
                }
            }
            catch (OperationCanceledException) when (batch.IsCancellationRequested) { }
            catch (Exception) { ClientLog.Write("Не удалось измерить задержку."); }
            finally
            {
                if (measurement == batch) { measurement = null; Paint(); }
            }
        }

        async Task<Subscription> Download(Subscription previous)
        {
            try { return await Subscription.LoadAsync(previous.Source, lifetime.Token); }
            finally { refreshes.Remove(previous); }
        }
        async Task<bool> Refresh(Subscription previous, CancellationToken token)
        {
            if (previous.IsLink) return true;
            if (!refreshes.TryGetValue(previous, out var download))
            {
                download = Download(previous);
                if (!download.IsCompleted) refreshes.Add(previous, download);
            }
            var fresh = await download.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            // The user can delete, reimport or select another subscription during the HTTP request.
            int index = Array.FindIndex(state.Subscriptions, item => ReferenceEquals(item, previous));
            if (index < 0) return true;
            var subscriptions = state.Subscriptions.ToArray();
            subscriptions[index] = fresh;
            var selectedIndex = index == state.Current && Selected() is { } selectedServer ? fresh.FindServer(selectedServer) : state.Server;
            Save(state with { Subscriptions = subscriptions, Server = Math.Max(0, selectedIndex) });
            if (previous.Servers.Length != fresh.Servers.Length ||
                previous.Servers.Where((s, i) => !SameProfile(s, fresh.Servers[i])).Any()) ResetLatency();
            else Paint();
            return selectedIndex >= 0;
        }
        async void Update(Subscription previous)
        {
            if (!updates.Add(previous.Source)) return;
            Paint();
            try
            {
                var before = Selected();
                var activeAtStart = ReferenceEquals(Active(), previous);
                var found = await Refresh(previous, lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                var fresh = state.Subscriptions.FirstOrDefault(sub => sub.Source == previous.Source);
                if (fresh == null) return;
                var empty = fresh.Servers.Length == 0;
                string result = empty ? InactiveSubscription : !found ? MissingServer : "Подписка обновлена.";
                if (connection.Requested && ReferenceEquals(fresh, Active()))
                {
                    if (empty || !found) _ = Transition(false, disconnected: result);
                    else if (!activeAtStart || !SameProfile(before, Selected())) _ = Transition(true);
                    else if (session.IsRunning) Report("Подключено · подписка обновлена");
                    else ClientLog.Write(result);
                }
                else if (connection.Requested) ClientLog.Write(result);
                else Report(result);
            }
            catch (Exception ex)
            {
                if (lifetime.IsCancellationRequested) return;
                var message = ErrorText(ex);
                ClientLog.Write(message);
                if (IsVisible) MessageBox.Show(this, message, "Подписка");
            }
            finally { updates.Remove(previous.Source); Paint(); }
        }

        void Remove(Subscription sub)
        {
            if (MessageBox.Show(this, "Удалить подписку и её серверы с этого устройства?",
                "Удаление подписки", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            try
            {
                var subscriptions = state.Subscriptions.ToList();
                int index = subscriptions.FindIndex(item => item.Source == sub.Source);
                if (index < 0) return;
                subscriptions.RemoveAt(index);
                bool removingActive = state.Current == index;
                int current = removingActive ? 0 : state.Current > index ? state.Current - 1 : state.Current;
                Save(state with { Subscriptions = [.. subscriptions], Current = current, Server = removingActive ? 0 : state.Server });
                ResetLatency();
                if (removingActive && connection.Requested) _ = Transition(false);
                else if (!connection.Requested) Report("Подписка удалена.");
            }
            catch (Exception ex) { MessageBox.Show(this, ErrorText(ex), "Подписка"); }
        }

        async Task Transition(bool connect, bool refresh = false, string disconnected = "Отключено")
        {
            clock.Stop();
            session.Reset();
            var useTun = state.Tun;
            var cached = false;
            async Task<VlessServer> Target(CancellationToken token)
            {
                if (refresh && Active() is { } active)
                {
                    Report("Обновление подписки…");
                    try
                    {
                        if (!await Refresh(active, token)) throw new MissingServerException();
                    }
                    catch (Exception ex) when (ex is TaskCanceledException || ex is System.Net.Http.HttpRequestException { StatusCode: null })
                    { cached = true; }
                }
                token.ThrowIfCancellationRequested();
                if (Selected() is not { } server) throw new MissingServerException();
                Report(useTun ? "Проверка соединения TUN…" : "Проверка соединения через системный прокси…");
                return server;
            }
            try
            {
                Report(connect ? connection.Requested ? "Переподключение…" : "Подключение…" : "Отключение…");
                var transition = connection.ChangeAsync(useTun, connect ? Target : null);
                Status();
                if (!await transition) return;
                if (connect)
                {
                    session.Restart();
                    clock.Start();
                    Report(cached ? "Подключено по сохранённому ключу" : "Подключено");
                }
                else Report(disconnected);
            }
            catch (MissingServerException) { Report(Selected() == null ? InactiveSubscription : MissingServer); }
            catch (Exception ex)
            {
                Report(ErrorText(ex));
                if (!lifetime.IsCancellationRequested && !page.Children.Contains(home) && IsVisible)
                    MessageBox.Show(this, connectionStatus, "Подключение");
            }
        }
        circle.Click += async (_, _) =>
        {
            if (connection.Requested) await Transition(false);
            else if (Selected() == null) Import();
            else await Transition(true, refresh: true);
        };

        clock.Tick += async (_, _) =>
        {
            if (!session.IsRunning) return;
            if (!connection.IsAlive) await Transition(false, disconnected: "Соединение прервано. Проверьте сеть и подключитесь снова.");
            else Status();
        };
        bool readyToClose = false;
        Closing += async (_, e) =>
        {
            if (readyToClose) return;
            e.Cancel = true;
            if (lifetime.IsCancellationRequested) return;
            lifetime.Cancel();
            IsEnabled = false;
            await Task.Yield();
            await Transition(false);
            readyToClose = true;
            Close();
        };
        query.TextChanged += (_, _) => Paint();
        BuildSettings(Reconnect, ResetLatency);
        Paint();
        Show(0);

        void Status()
        {
            tun.Background = state.Tun ? accent : neutral;
            proxy.Background = state.Tun ? neutral : accent;
            modeHint.Text = state.Tun ? "Трафик устройства · требуется разрешение Windows" : "Приложения с поддержкой прокси Windows";
            ping.IsEnabled = state.Subscriptions.Any(s => s.Servers.Length > 0);
            ping.Content = measurement == null ? "◉  Проверить задержку" : "Отменить проверку";
            circle.Background = session.IsRunning ? accent : Ink("#211B2B");
            circle.ToolTip = connection.Requested ? session.IsRunning ? "Отключить" : "Отменить подключение"
                : Selected() == null ? "Добавить подписку" : "Подключить";
            System.Windows.Automation.AutomationProperties.SetName(circle, (string)circle.ToolTip);
            selected.Text = Selected()?.Name ?? (Active() == null ? "Добавьте подписку" : "Нет активных серверов");
            notice.Text = connectionStatus == "" ? "Перед подключением отключите другие VPN." : connectionStatus;
            if (session.IsRunning) notice.Text += $"  ·  {session.Elapsed:hh\\:mm\\:ss}";
        }

        void Paint()
        {
            Status();
            summary.Text = $"Подписки: {state.Subscriptions.Length}   ·   Серверы: {state.Subscriptions.Sum(s => s.Servers.Length)}";
            for (int view = 0; view < lists.Length; view++)
            {
                var list = lists[view];
                list.Children.Clear();
                for (int subIndex = 0; subIndex < state.Subscriptions.Length; subIndex++)
                {
                    int index = subIndex;
                    var sub = state.Subscriptions[index];
                    var body = new StackPanel();
                    var heading = new DockPanel();
                    var remove = CompactButton("×", "Удалить подписку", () => Remove(sub));
                    DockPanel.SetDock(remove, Dock.Right);
                    heading.Children.Add(remove);
                    if (!sub.IsLink)
                    {
                        var updating = updates.Contains(sub.Source);
                        var update = CompactButton(updating ? "…" : "↻", "Обновить подписку", () => Update(sub));
                        update.IsEnabled = !updating;
                        DockPanel.SetDock(update, Dock.Right);
                        heading.Children.Add(update);
                    }
                    heading.Children.Add(Label($"{sub.Title}  ·  {sub.Servers.Length}", 15, violet, true));
                    body.Children.Add(heading);
                    body.Children.Add(Label($"Обновлено {sub.Updated.LocalDateTime:dd.MM.yyyy HH:mm}", 11, muted));
                    if (sub.Servers.Length == 0) body.Children.Add(Label(InactiveSubscription, 13, muted));
                    for (int i = 0; i < sub.Servers.Length; i++)
                    {
                        var server = sub.Servers[i];
                        if (view == 1 && !$"{server.Name} VLESS {server.Transport}".Contains(query.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                        int position = i;
                        var row = new DockPanel();
                        var delay = Label(latency.GetValueOrDefault((server.Identity, server.Id), "—"), 12, muted);
                        delay.VerticalAlignment = VerticalAlignment.Center;
                        delay.ToolTip = ClientPreferences.Current.PingLabel;
                        DockPanel.SetDock(delay, Dock.Right);
                        row.Children.Add(delay);
                        var main = new StackPanel();
                        var active = state.Current == index && state.Server == position;
                        main.Children.Add(Label((active ? "●  " : "") + server.Name, 14, active ? violet : Foreground, true));
                        main.Children.Add(Label($"VLESS · {server.Transport}", 11, muted));
                        row.Children.Add(main);
                        var hit = Action("", () =>
                        {
                            Choose(state with { Current = index, Server = position });
                            Show(0);
                        });
                        hit.Content = row;
                        hit.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        hit.Background = active ? Ink("#362846") : Ink("#231F29");
                        hit.Padding = new Thickness(10, 7, 10, 7);
                        hit.Margin = new Thickness(0, 4, 0, 0);
                        System.Windows.Automation.AutomationProperties.SetName(hit, server.Name);
                        body.Children.Add(hit);
                    }
                    if (body.Children.Count > 2)
                    {
                        var card = Card(body);
                        card.Padding = new Thickness(12);
                        card.Margin = new Thickness(0, 8, 0, 0);
                        list.Children.Add(card);
                    }
                }
                if (view == 1 && list.Children.Count == 0) list.Children.Add(Label("Серверы не найдены", 13, muted));
            }
        }
    }

    private const string InactiveSubscription = "Подписка пуста или недействительна. Проверьте ссылку и срок действия, затем нажмите ↻.";
    private const string MissingServer = "Выбранный сервер исчез из подписки. Выберите доступный сервер.";
    private sealed class MissingServerException : Exception;

    private static bool SameProfile(VlessServer? a, VlessServer? b) =>
        a != null && b != null && a.Id == b.Id && a.Host == b.Host && a.Port == b.Port &&
        a.Options.Count == b.Options.Count && a.Options.All(p => b.Options.TryGetValue(p.Key, out var value) && p.Value == value);

    private static string ErrorText(Exception error) => error switch
    {
        TunConnectivityException => "Не удалось открыть сайт через TUN. Проверьте DNS и отключите другие VPN. Попробуйте системный прокси.",
        NetworkCleanupException => "Не удалось завершить предыдущий сеанс. Проверьте параметры прокси и адаптеры Windows.",
        FormatException or System.Text.Json.JsonException => "Проверьте ссылку. Нужна подписка VLESS (TCP / XHTTP) или ключ vless://.",
        System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => "Windows не получила разрешение на запуск TUN.",
        System.Net.Http.HttpRequestException { StatusCode: { } code } => $"Сервер подписки вернул HTTP {(int)code}. Проверьте срок действия ссылки.",
        System.Net.Http.HttpRequestException or OperationCanceledException => "Сервер не ответил. Отключите другие VPN, проверьте сеть и повторите попытку.",
        System.Security.Cryptography.CryptographicException or UnauthorizedAccessException => "Не удалось сохранить данные подписки в профиле Windows.",
        _ => "Не удалось подключиться. Проверьте папку Core, доступ к сети и отключите другие VPN."
    };

    private Button CompactButton(string glyph, string name, Action click)
    {
        var button = Action(glyph, click);
        button.Padding = new Thickness(5);
        button.MinWidth = 31;
        button.MinHeight = 31;
        button.Margin = new Thickness(4, 0, 0, 5);
        button.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        return button;
    }
}
