using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Pinna2HRTF.Windows;

internal sealed class UpdateWindow
{
    const int Width = 440, Height = 190;
    readonly Window window = new() { Title = "Software Update" };
    readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock amount = new() { FontSize = 12 };
    readonly ProgressBar progress = new() { IsIndeterminate = true };
    readonly Button dismiss = new() { MinWidth = 88 };
    readonly Button restart = new() { Content = "Install and restart", MinWidth = 88, Visibility = Visibility.Collapsed };
    bool finished, closed;

    public UpdateWindow(FrameworkElement owner, Action<UpdateWindow, bool> dismissed, Action installNow)
    {
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent) && accent is Style style) restart.Style = style;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { restart, dismiss } };
        var content = new Grid { Padding = new Thickness(20), RequestedTheme = owner.ActualTheme };
        if (Application.Current.Resources.TryGetValue("ApplicationPageBackgroundThemeBrush", out var background)) content.Background = background as Microsoft.UI.Xaml.Media.Brush;
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(new StackPanel { Spacing = 12, Children = { message, progress, amount } });
        Grid.SetRow(buttons, 1);
        content.Children.Add(buttons);
        window.Content = content;
        dismiss.Click += (_, _) => window.Close();
        restart.Click += (_, _) => { window.Close(); installNow(); };
        window.Closed += (_, _) => { closed = true; dismissed(this, !finished); };
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        var icon = Path.Combine(AppContext.BaseDirectory, "app_icon.ico");
        if (File.Exists(icon)) window.AppWindow.SetIcon(icon);
        var scale = owner.XamlRoot?.RasterizationScale ?? 1;
        var size = new global::Windows.Graphics.SizeInt32((int)(Width * scale), (int)(Height * scale));
        window.AppWindow.Resize(size);
        if (owner.XamlRoot is { } root && DisplayArea.GetFromWindowId(root.ContentIslandEnvironment.AppWindowId, DisplayAreaFallback.Primary) is { } area)
            window.AppWindow.Move(new(area.WorkArea.X + (area.WorkArea.Width - size.Width) / 2, area.WorkArea.Y + (area.WorkArea.Height - size.Height) / 2));
    }

    public void Show() { if (!closed) window.Activate(); }

    public void ShowActivity(string text)
    {
        finished = false;
        message.Text = text;
        amount.Text = "";
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        restart.Visibility = Visibility.Collapsed;
        dismiss.Content = "Cancel";
    }

    public void ShowDownload(string text, long received, long total)
    {
        message.Text = text;
        progress.IsIndeterminate = false;
        progress.Maximum = total;
        progress.Value = Math.Min(received, total);
        amount.Text = $"{received / 1e6:N0} MB of {total / 1e6:N0} MB";
    }

    public void ShowReady(string text)
    {
        finished = true;
        message.Text = text;
        amount.Text = "";
        progress.Visibility = Visibility.Collapsed;
        restart.Visibility = Visibility.Visible;
        dismiss.Content = "Install on quit";
    }

    public void Close()
    {
        finished = true;
        if (!closed) window.Close();
    }
}
