using System;
using System.Windows;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace VeltrixClient;

public partial class MainWindow
{
    private static Brush Ink(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    private readonly Brush muted = Ink("#B5A9C9");
    private readonly SolidColorBrush accent = new(Color.FromRgb(111, 57, 202));
    private readonly StackPanel page = new();
    private readonly StackPanel home = new();
    private readonly StackPanel settings = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly System.Diagnostics.Stopwatch session = new();
    private TextBlock Label(string text, double size = 14, Brush? color = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Foreground,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap
    };

    private Button Action(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Foreground = Foreground, Background = primary ? accent : Ink("#302440"), Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 0, 8, 6), Cursor = System.Windows.Input.Cursors.Hand, MinHeight = 38 };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetBinding(FrameworkElement.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        b.Template = template;
        AnimateButton(b);
        b.Click += (_, _) => click();
        return b;
    }

    private static void AnimateButton(Button button)
    {
        var scale = new ScaleTransform(1, 1);
        button.RenderTransformOrigin = new Point(.5, .5);
        button.RenderTransform = scale;
        void Refresh()
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            double size = button.IsPressed ? .96 : 1;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion(size, 115));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion(size, 115));
            button.BeginAnimation(OpacityProperty, Motion(button.IsMouseOver ? .85 : 1, 140));
        }
        button.MouseEnter += (_, _) => Refresh();
        button.MouseLeave += (_, _) => Refresh();
        var pressed = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Button.IsPressedProperty, typeof(Button));
        void PressChanged(object? sender, EventArgs args) => Refresh();
        button.Unloaded += (_, _) => Detach();
        button.Loaded += (_, _) => { pressed.AddValueChanged(button, PressChanged); Refresh(); };
        void Detach() => pressed.RemoveValueChanged(button, PressChanged);
    }

    private static DoubleAnimation Motion(double to, int ms) => new(to, TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
    };

    private Border Card(UIElement child, Brush? background = null) => new()
    {
        Child = child, Background = background ?? Ink("#201E25"), BorderBrush = Ink("#38333F"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16), Padding = new Thickness(19), Margin = new Thickness(0, 0, 0, 13)
    };

    private void Heading(StackPanel target, string eyebrow, string title, string description)
    {
        target.Children.Add(Label(eyebrow, 11, Ink("#C5A5FF"), true));
        target.Children.Add(Label(title, 36, bold: true));
        var caption = Label(description, 14, muted);
        caption.Margin = new Thickness(0, 4, 0, 18);
        target.Children.Add(caption);
    }

    private void BuildSettings(Action reconnect, Action resetLatency)
    {
        Heading(settings, "КОНФИГУРАЦИЯ", "Настройки", "Режим подключения выбирается на главной странице.");
        BuildPingSettings(resetLatency);
        BuildBypassSettings(reconnect);
        BuildLogSettings();
        var appearance = Section("Оформление", "Цвет акцента");
        var palette = new WrapPanel();
        foreach (var (name, rgb) in new[] { ("Фиолетовый", "#6F39CA"), ("Индиго", "#4E50B7"), ("Слива", "#903A84") })
            palette.Children.Add(Action(name, () => ApplyPalette(rgb)));
        appearance.Children.Add(palette);
    }

    private void BuildPingSettings(Action resetLatency)
    {
        var body = Section("Проверка задержки", "Способ измерения для кнопки «Проверить задержку» на главной.");
        var modes = Enum.GetValues<PingMode>();
        var choice = new ComboBox
        {
            ItemsSource = modes.Select(mode => (ClientPreferences.Current with { Ping = mode }).PingLabel).ToArray(),
            SelectedIndex = Array.IndexOf(modes, ClientPreferences.Current.Ping)
        };
        System.Windows.Automation.AutomationProperties.SetName(choice, "Способ измерения задержки");
        var hint = Label("", 13, muted);
        hint.Margin = new Thickness(0, 8, 0, 0);
        void Describe() => hint.Text = ClientPreferences.Current.Ping switch
        {
            PingMode.Icmp => "Время ответа на ICMP Echo. Некоторые узлы блокируют запросы даже при работающем VPN.",
            PingMode.Vless => "Время до ответа HTTPS 204 через каждый выход VLESS. Проверка обращается к Cloudflare или Google и расходует трафик профиля.",
            _ => "Время подключения к TCP-порту входного узла. У нескольких выходов одного моста оно может совпадать."
        };
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex < 0) return;
            var next = ClientPreferences.Current with { Ping = modes[choice.SelectedIndex] };
            if (next.Ping == ClientPreferences.Current.Ping) return;
            if (!SavePreferences(next))
            {
                choice.SelectedIndex = Array.IndexOf(modes, ClientPreferences.Current.Ping);
                return;
            }
            ClientLog.Write("Проверка задержки · " + next.PingLabel);
            Describe();
            resetLatency();
        };
        Describe();
        body.Children.Add(choice);
        body.Children.Add(hint);
    }

    private bool SavePreferences(ClientPreferences value)
    {
        try { value.Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            ClientLog.Write("Не удалось сохранить настройки в профиле Windows.");
            MessageBox.Show(this, "Не удалось сохранить настройки. Проверьте права на запись и свободное место.", "VeltrixClient");
            return false;
        }
    }

    private TextBox SettingsBox(string name, bool readOnly)
    {
        var box = new TextBox
        {
            IsReadOnly = readOnly, AcceptsReturn = true, Padding = new Thickness(9),
            Height = readOnly ? 180 : 130, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 10), FontSize = 13, FontFamily = new FontFamily("Consolas")
        };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        return box;
    }

    private void BuildBypassSettings(Action reconnect)
    {
        var body = Section("Исключения VPN", "Российские и локальные адреса уже идут напрямую. Добавьте по одному домену с поддоменами, IP или сети в строке. Например, example.org, 192.0.2.10 или 2001:db8::/32.");
        var box = SettingsBox("Прямое подключение к доменам, IP и сетям", false);
        string Saved() => string.Join(Environment.NewLine, ClientPreferences.Current.DirectDomains.Concat(ClientPreferences.Current.DirectIps));
        box.Text = Saved();
        var status = Label("Изменения применятся в обоих режимах. Активный VPN переподключится.", 13, muted);
        box.TextChanged += (_, _) =>
        {
            status.Foreground = muted;
            status.Text = box.Text == Saved() ? "Список сохранён." : "Есть несохранённые изменения.";
        };
        var actions = new WrapPanel();
        actions.Children.Add(Action("Применить", () =>
        {
            ClientPreferences next;
            try { next = ClientPreferences.Current.WithBypass(box.Text); }
            catch (FormatException error)
            {
                status.Foreground = Ink("#FFA8B2");
                status.Text = error.Message;
                return;
            }
            var previous = ClientPreferences.Current;
            bool changed = !previous.DirectDomains.SequenceEqual(next.DirectDomains) || !previous.DirectIps.SequenceEqual(next.DirectIps);
            if (changed && !SavePreferences(next)) return;
            box.Text = Saved();
            status.Foreground = muted;
            status.Text = $"Сохранено доменов: {next.DirectDomains.Length}, IP и сетей: {next.DirectIps.Length}.";
            if (!changed) return;
            ClientLog.Write("Изменены исключения VPN. " + status.Text);
            reconnect();
        }, true));
        actions.Children.Add(Action("Отменить правки", () => box.Text = Saved()));
        actions.Children.Add(Action("Очистить список", box.Clear));
        body.Children.Add(box);
        body.Children.Add(actions);
        body.Children.Add(status);
    }

    private void BuildLogSettings()
    {
        var body = Section("Журнал событий", "Последние 500 событий текущего запуска. Ссылки подписок, ключи и история посещений в журнал не записываются.");
        var box = SettingsBox("Журнал событий", true);
        void Refresh()
        {
            box.Text = ClientLog.Snapshot();
            box.ScrollToEnd();
        }
        ClientLog.Write("VeltrixClient запущен.");
        box.Loaded += (_, _) => Refresh();
        var actions = new WrapPanel();
        actions.Children.Add(Action("Обновить", Refresh));
        actions.Children.Add(Action("Сохранить в файл", () =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"VeltrixClient-{DateTime.Now:yyyyMMdd-HHmmss}.log", Filter = "Журнал (*.log)|*.log|Текст (*.txt)|*.txt"
            };
            if (dialog.ShowDialog(this) != true) return;
            try { File.WriteAllText(dialog.FileName, ClientLog.Snapshot()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Не удалось записать журнал. Выберите другую папку.", "VeltrixClient");
            }
        }));
        actions.Children.Add(Action("Очистить", () => { ClientLog.Clear(); Refresh(); }));
        body.Children.Add(box);
        body.Children.Add(actions);
    }

    private StackPanel Section(string title, string description)
    {
        var body = new StackPanel();
        body.Children.Add(Label(title, 20, bold: true));
        var note = Label(description, 13, muted);
        note.Margin = new Thickness(0, 4, 0, 10);
        body.Children.Add(note);
        settings.Children.Add(Card(body));
        return body;
    }
}
