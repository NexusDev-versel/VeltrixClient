using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace VeltrixClient;

public partial class MainWindow
{
    private Subscription? OpenSubscriptionImport()
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        var dialog = new Window
        {
            Owner = this, Title = "Импорт подписки", Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = Background, Foreground = Foreground, ShowInTaskbar = false
        };
        dialog.Content = ThemedFrame(dialog, panel);
        panel.Children.Add(Label("Добавить подписку", 23, bold: true));
        panel.Children.Add(Label("Вставьте ссылку на подписку или ключ vless://", 13, muted));
        var input = new TextBox { Padding = new Thickness(8), MaxLength = 16384, Margin = new Thickness(0, 10, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetName(input, "Ссылка на подписку");
        panel.Children.Add(input);
        var feedback = Label("", 12, muted);
        var paste = Action("Вставить из буфера", () =>
        {
            try
            {
                input.Text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
                feedback.Text = input.Text.Length == 0 ? "В буфере обмена нет текста." : "";
            }
            catch (ExternalException) { feedback.Text = "Не удалось прочитать буфер. Введите ссылку вручную."; }
        });
        panel.Children.Add(paste);
        panel.Children.Add(feedback);
        var confirm = Action("Загрузить серверы", () => { }, true);
        confirm.IsDefault = true;
        panel.Children.Add(confirm);
        var cancel = Action("Отмена", dialog.Close);
        cancel.IsCancel = true;
        panel.Children.Add(cancel);
        Subscription? subscription = null;
        using var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Loaded += (_, _) => input.Focus();
        confirm.Click += async (_, _) =>
        {
            confirm.IsEnabled = paste.IsEnabled = input.IsEnabled = false;
            feedback.Text = "Получаем список серверов…";
            try
            {
                subscription = await Subscription.LoadAsync(input.Text.Trim(), lifetime.Token);
                if (dialog.IsVisible) dialog.DialogResult = true;
            }
            catch (Exception ex) { feedback.Text = ErrorText(ex); }
            finally { confirm.IsEnabled = paste.IsEnabled = input.IsEnabled = true; }
        };
        return dialog.ShowDialog() == true ? subscription : null;
    }
}
