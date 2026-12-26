using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace VeltrixClient;

public partial class MainWindow
{
    private void ApplyPalette(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        accent.Color = color;
        var resources = Application.Current.Resources;
        void Tint(string key, double fraction) => resources[key] = new SolidColorBrush(Color.FromRgb(
            (byte)(20 + color.R * fraction), (byte)(18 + color.G * fraction), (byte)(24 + color.B * fraction)));
        Tint("ThemeField", .17);
        Tint("ThemeEdge", .45);
        Tint("ThemeCaption", .12);
        resources["ThemeSelection"] = new SolidColorBrush(color);
    }

    private UIElement ThemedFrame(Window window, UIElement body)
    {
        window.Content = null;
        window.WindowStyle = WindowStyle.None;
        bool resizable = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 42, GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(resizable ? 5 : 0), CornerRadius = new CornerRadius(0)
        });
        var frame = new DockPanel();
        var caption = new DockPanel { Height = 42 };
        caption.SetResourceReference(Panel.BackgroundProperty, "ThemeCaption");
        DockPanel.SetDock(caption, Dock.Top);
        frame.Children.Add(caption);
        void Add(string glyph, string name, System.Action click)
        {
            var button = CompactButton(glyph, name, click);
            button.Background = Brushes.Transparent;
            button.Margin = new Thickness(0);
            button.Width = 52;
            button.FontSize = 19;
            button.FontWeight = FontWeights.SemiBold;
            button.MouseEnter += (_, _) => button.Background = glyph == "×" ? Ink("#A52E46") : (Brush)Application.Current.Resources["ThemeEdge"];
            button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            DockPanel.SetDock(button, Dock.Right);
            caption.Children.Add(button);
        }
        Add("×", "Закрыть", window.Close);
        if (resizable)
        {
            Add("□", "Развернуть или восстановить", () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            Add("−", "Свернуть", () => window.WindowState = WindowState.Minimized);
        }
        var title = Label(window.Title, 12, bold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(12, 0, 0, 0);
        caption.Children.Add(title);
        frame.Children.Add(body);
        return frame;
    }
}