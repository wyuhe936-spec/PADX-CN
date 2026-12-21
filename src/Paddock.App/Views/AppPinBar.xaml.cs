using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Paddock.App.Helpers;
using Paddock.Core.Models;
using Paddock.Shell;
using Screen = System.Windows.Forms.Screen;

namespace Paddock.App.Views;

internal partial class AppPinBar : Window
{
    private readonly App _app;
    private readonly AppTarget.Placement _original;
    private readonly Action _release;
    private AppWindowBounds _bounds;
    private bool _collapsed, _dragging, _finished;
    private long _settle;
    internal nint Handle => new WindowInteropHelper(this).Handle;
    private static double Scale => ScreenHelper.DipScale;
    private static int Strip => (int)Math.Ceiling(34 * Scale);
    public AppTarget Target { get; }
    public string Key => Target.Executable.ToUpperInvariant();

    public AppPinBar(App app, AppTarget target, AppTarget.Placement original, AppWindowBounds bounds, Action release)
    {
        InitializeComponent();
        _app = app;
        Target = target;
        _original = original;
        _release = release;
        _bounds = Fit(bounds);
        Label.Text = Path.GetFileNameWithoutExtension(target.Executable);
        Label.ToolTip = target.Title;
        SourceInitialized += (_, _) => _app.ShellHookService.SendToDesktopLevel(Handle);
        LocationChanged += (_, _) =>
        {
            if (!_dragging) return;
            _bounds = _bounds with { X = (int)Math.Round(Left * Scale), Y = (int)Math.Round(Top * Scale) + Strip };
            if (!_collapsed) Target.Move(_bounds);
        };
        Closed += (_, _) => Finish();
        UpdateButtons();
        Align();
    }

    private static AppWindowBounds Fit(AppWindowBounds b)
    {
        var screen = Screen.FromRectangle(new System.Drawing.Rectangle(b.X,b.Y,b.Width,b.Height)).WorkingArea;
        int w = Math.Clamp(b.Width, Math.Min(screen.Width, (int)(180 * Scale)), screen.Width);
        int h = Math.Clamp(b.Height, 1, Math.Max(1, screen.Height - Strip));
        return new(Math.Clamp(b.X, screen.Left, screen.Right-w),
            Math.Clamp(b.Y, screen.Top+Strip, Math.Max(screen.Top+Strip,screen.Bottom-h)), w,h,b.Locked);
    }

    public bool Attach()
    {
        if (!Target.Move(_bounds)) return false;
        Show();
        Repin();
        _settle = Environment.TickCount64 + 450;
        return true;
    }

    public void Repin()
    {
        if (_finished || !IsVisible || _dragging || !Target.Alive || Target.Cloaked) return;
        _app.ShellHookService.SendToDesktopLevel(Handle);
        if (!_collapsed && !Target.Minimized)
            Target.Behind(Handle);
    }

    private void Align()
    {
        Left = _bounds.X / Scale;
        Top = (_bounds.Y - Strip) / Scale;
        Width = _collapsed ? Math.Min(300, _bounds.Width / Scale) : _bounds.Width / Scale;
    }

    private void UpdateButtons()
    {
        Lock.Content = _bounds.Locked ? "\uE77A" : "\uE718";
        Lock.ToolTip = Lang.T(_bounds.Locked ? "Unlock application position" : "Lock position");
        Label.Cursor = _bounds.Locked ? Cursors.Arrow : Cursors.SizeAll;
        Roll.Content = _collapsed ? "\uE70D" : "\uE70E";
        Roll.ToolTip = Lang.T(_collapsed ? "Expand pad" : "Collapse pad");
        Frame.CornerRadius = _collapsed ? new CornerRadius(9) : new CornerRadius(9,9,0,0);
    }

    public void Sync()
    {
        if (_finished || _dragging || Target.Busy || Environment.TickCount64 < _settle) return;
        if (Target.Cloaked) { if (IsVisible) Hide(); return; }
        if (!IsVisible) { Show(); Repin(); }
        if (Target.Minimized)
        {
            if (!_collapsed && NativeDesktopActive())
            {
                Target.RevealOnDesktop();
                _settle = Environment.TickCount64 + 600;
            }
            else if (!_collapsed) { _collapsed = true; UpdateButtons(); Align(); }
            return;
        }
        if (_collapsed) { _collapsed = false; UpdateButtons(); Align(); Repin(); }
        if (Target.Maximized)
        {
            Target.Show(false);
            Target.Move(_bounds);
            _settle = Environment.TickCount64 + 450;
            return;
        }
        if (Target.Bounds() is not { } actual) return;
        var desired = _bounds.Locked ? Fit(_bounds) : Fit(actual);
        if (actual != (desired with { Locked = false }) && Mouse.LeftButton == MouseButtonState.Released)
            Target.Move(desired);
        if (_bounds != desired || Math.Abs(Width * Scale - desired.Width) > 1)
        {
            _bounds = desired;
            Align();
        }
    }

    private bool NativeDesktopActive() => AppTarget.GetForegroundWindow() == _app.ShellHookService.GetDesktopWindow();

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Roll_Click(sender,e); return; }
        if (_bounds.Locked || e.LeftButton != MouseButtonState.Pressed) return;
        _dragging = true;
        try { DragMove(); }
        finally
        {
            _dragging = false;
            _bounds = Fit(_bounds);
            Align();
            if (!_collapsed) Target.Move(_bounds);
            Repin();
        }
    }

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        _bounds = _bounds with { Locked = !_bounds.Locked };
        UpdateButtons();
    }

    private void Roll_Click(object sender, RoutedEventArgs e)
    {
        if (!Target.Show(!_collapsed)) return;
        _collapsed = !_collapsed;
        if (!_collapsed) Target.Move(_bounds);
        UpdateButtons();
        Align();
        _settle = Environment.TickCount64 + 500;
        Repin();
    }

    private void Release_Click(object sender, RoutedEventArgs e) => Close();

    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        Target.Restore(_original);
        _app.Settings.Settings.AppWindowPositions[Key] = _bounds;
        _release();
    }
}
