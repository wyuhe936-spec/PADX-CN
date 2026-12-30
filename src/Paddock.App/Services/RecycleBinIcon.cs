using System.ComponentModel;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Paddock.Core.Services;
using Paddock.Shell;

namespace Paddock.App.Services;

internal sealed class RecycleBinIcon : INotifyPropertyChanged, IDisposable
{
    private const int Changed = 0x8000 + 127;
    private readonly DispatcherTimer _timer = new();
    private readonly Func<bool?> _query;
    private HwndSource? _source;
    private uint _cookie;
    private bool? _full;
    private bool _started, _busy, _again, _disposed;

    internal RecycleBinIcon(Func<bool?>? query = null)
    {
        _query = query ?? RecycleBin.IsFull;
        _timer.Tick += Refresh;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public BitmapSource? Image { get; private set; }

    internal void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        try
        {
            _source = new HwndSource(new HwndSourceParameters("PADX Recycle Bin")
            {
                ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0
            });
            _source.AddHook(Message);
            _cookie = RecycleBin.Watch(_source.Handle, Changed);
        }
        catch (Exception ex) { Log.Warn($"Recycle bin notifications unavailable: {ex.GetType().Name}"); }
        Refresh(null, EventArgs.Empty);
    }

    private IntPtr Message(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Changed) Request();
        return IntPtr.Zero;
    }

    internal void Request()
    {
        if (!_started || _disposed) return;
        if (_busy) { _again = true; return; }
        _timer.Interval = TimeSpan.FromMilliseconds(300);
        _timer.Start();
    }

    private async void Refresh(object? sender, EventArgs e)
    {
        _timer.Stop();
        if (_busy || _disposed) return;
        _busy = true;
        try
        {
            var previous = _full;
            var (state, bitmap) = await Task.Run(() =>
            {
                var state = _query();
                return (state, state.HasValue && state != previous ? RecycleBin.Image(state.Value) : null);
            });
            if (_disposed || bitmap == null) return;
            _full = state;
            Image = bitmap;
            PropertyChanged?.Invoke(this, new(nameof(Image)));
        }
        catch (Exception ex) { Log.Warn($"Recycle bin refresh failed: {ex.GetType().Name}"); }
        finally
        {
            _busy = false;
            if (!_disposed)
            {
                // Recover from lost notifications, including Explorer restarts.
                _timer.Interval = _again ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(_cookie == 0 ? 5 : 30);
                _again = false;
                _timer.Start();
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        if (_cookie != 0) RecycleBin.Unwatch(_cookie);
        _source?.Dispose();
    }
}
