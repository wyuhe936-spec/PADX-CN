using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Paddock.App.Views;

/// <summary>
/// While an icon is dragged out of a pad, the bare desktop catches the drop.
/// Left to Explorer, a desktop file dropped on the desktop would be "moved"
/// onto itself ("the source and destination file names are the same").
///
/// It is a see-through window over all screens that exists only during the
/// drag, sits at desktop level just below the pads, and accepts the drop
/// without doing anything: the item leaves its pad and the Desktop pad picks
/// it up. Apps and other pads above it still take their drops as usual.
/// </summary>
internal static class DesktopDropCatcher
{
    private static Window? _window;
    private static bool _active;

    private static App? CurrentApp => Application.Current as App;

    /// <summary>True from the moment an icon drag starts until it ends.</summary>
    public static bool IsActive => _active;

    /// <summary>
    /// Builds the catcher window once, ahead of the first drag. Creating and
    /// laying out a full-screen see-through window takes long enough that a
    /// quick drag gesture can be over before the drag loop even starts, so it
    /// is done at startup and the window is only shown and hidden afterwards.
    /// </summary>
    public static void WarmUp()
    {
        if (_window is not null || CurrentApp is not { } app)
            return;

        var window = EnsureWindow();
        window.Show();
        var handle = new WindowInteropHelper(window).Handle;
        app.ShellHookService?.SendToDesktopLevel(handle);
        app.Host?.PinPads();
        window.Hide();
    }

    public static void Begin()
    {
        if (CurrentApp is not { } app)
            return;

        var window = EnsureWindow();
        FitToVirtualScreen(window);

        if (!window.IsVisible)
            window.Show();

        var handle = new WindowInteropHelper(window).Handle;
        app.ShellHookService?.SendToDesktopLevel(handle);

        // Pinned after it, the pads end up above it and keep their drops.
        app.Host?.PinPads();
        _active = true;
    }

    public static void End()
    {
        _active = false;
        if (_window is { IsVisible: true })
            _window.Hide();
    }

    private static Window EnsureWindow() => _window ??= Create();

    /// <summary>Only touches the window when the virtual screen actually changed.</summary>
    private static void FitToVirtualScreen(Window window)
    {
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var width = SystemParameters.VirtualScreenWidth;
        var height = SystemParameters.VirtualScreenHeight;

        if (window.Left != left)
            window.Left = left;
        if (window.Top != top)
            window.Top = top;
        if (window.Width != width)
            window.Width = width;
        if (window.Height != height)
            window.Height = height;
    }

    private static Window Create()
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            // Not quite clear: a fully transparent pixel would let the drop through to Explorer.
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = false,
            AllowDrop = true,
        };

        FitToVirtualScreen(window);

        window.DragOver += (_, e) =>
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };

        window.Drop += (_, e) =>
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };

        return window;
    }
}
