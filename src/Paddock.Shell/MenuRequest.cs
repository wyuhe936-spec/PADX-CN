using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Paddock.Shell;

// Only the owner dispatcher touches WPF controls or tracks the popup. Shell
// extensions and their COM objects stay on one message-pumping STA.
internal sealed class MenuRequest
{
    private static readonly Lazy<Task<Dispatcher>> Worker = new(StartWorker);
    private static MenuRequest? _pending;
    private readonly TaskCompletionSource<bool> _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly FrameworkElement _element;
    private readonly string _path;
    private readonly DispatcherTimer _expiry;
    private IntPtr _foreground;
    private Task<ShellMenuResult> _result = null!;
    internal readonly Stopwatch Clock = Stopwatch.StartNew();
    internal readonly IntPtr Handle;
    internal Point Point { get; private set; }
    internal long ReleasedAt { get; private set; }
    internal Task<bool> Released => _released.Task;
    internal bool Cancelled => _released.Task.IsCompletedSuccessfully && !_released.Task.Result;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static Task<Dispatcher> StartWorker()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "PADX Shell menus" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    private MenuRequest(FrameworkElement element, string path, string rename)
    {
        CancelPending();
        _element = element;
        _path = path;
        Handle = new WindowInteropHelper(Window.GetWindow(element)!).Handle;
        _pending = this;
        _expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _expiry.Tick += Expired;
        _expiry.Start();
        element.Unloaded += Unloaded;
        InputManager.Current.PreProcessInput += NewInput;
        _result = RunAsync(rename);
    }

    private async Task<ShellMenuResult> RunAsync(string rename)
    {
        try
        {
            var dispatcher = await Worker.Value;
            return await dispatcher.InvokeAsync(() => Cancelled
                ? Task.FromResult(ShellMenuResult.None)
                : ShellContextMenu.BuildAsync(this, _path, rename)).Task.Unwrap();
        }
        catch (Exception ex)
        {
            Core.Services.Log.Warn($"Shell menu worker failed: {ex.GetType().Name}");
            return ShellMenuResult.None;
        }
        finally { Close(); }
    }

    private void Expired(object? sender, EventArgs e) => Close();
    private void Unloaded(object sender, RoutedEventArgs e) => Close();
    private void NewInput(object sender, PreProcessInputEventArgs e)
    {
        var input = e.StagingItem.Input;
        if (input.RoutedEvent == Mouse.PreviewMouseDownEvent || input.RoutedEvent == Keyboard.PreviewKeyDownEvent
            || input.RoutedEvent == Mouse.PreviewMouseWheelEvent)
            Close();
    }

    private void Close()
    {
        if (_pending != this) return;
        _pending = null;
        _expiry.Stop();
        _element.Unloaded -= Unloaded;
        InputManager.Current.PreProcessInput -= NewInput;
        _released.TrySetResult(false);
    }

    internal static void CancelPending() => _pending?.Close();

    internal static void Prepare(FrameworkElement element, string path, string rename)
    {
        if (element.IsLoaded && Window.GetWindow(element) != null)
            _ = new MenuRequest(element, path, rename);
    }

    internal static Task<ShellMenuResult> Show(FrameworkElement element, string path, Point point, string rename)
    {
        if (!element.IsLoaded || Window.GetWindow(element) == null)
            return Task.FromResult(ShellMenuResult.None);
        if (_pending == null || _pending._element != element || _pending._path != path || _pending.Released.IsCompleted)
            Prepare(element, path, rename);
        var request = _pending!;
        request.Point = point;
        request._foreground = GetForegroundWindow();
        request.ReleasedAt = request.Clock.ElapsedMilliseconds;
        request._released.TrySetResult(true);
        return request._result;
    }

    internal Task<uint> TrackAsync(Func<uint> track) => _element.Dispatcher.InvokeAsync(() =>
    {
        if (_pending != this) return 0u;
        Close();
        if (!_element.IsVisible || GetForegroundWindow() != _foreground ||
            PresentationSource.FromVisual(_element) is not HwndSource source || source.Handle != Handle)
            return 0u;
        return track();
    }, DispatcherPriority.Background).Task;
}
