using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Paddock.App.ViewModels;
using Paddock.Shell;

namespace Paddock.App.Views;

/// <summary>
/// A single paddock, hosted in its own borderless window.
///
/// Giving every paddock its own window is what makes the desktop behave
/// normally: there is no full-screen overlay swallowing clicks, so the empty
/// parts of the desktop are simply the desktop. The window is pinned to desktop level
/// (above the wallpaper and icons, below every application) by
/// <see cref="ShellHookService"/>, re-asserted on every WM_WINDOWPOSCHANGING so
/// activation can never lift it above other windows.
/// </summary>
public partial class PaddockWindow : Window
{
    private readonly PaddockViewModel _viewModel;
    private readonly ShellHookService _shellHook;
    private HwndSource? _source;
    private Paddock.Core.Models.GlassBlur? _appliedBlur;

    public PaddockWindow(PaddockViewModel viewModel, ShellHookService shellHook)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _shellHook = shellHook;

        DataContext = viewModel;
        ApplyModelBounds();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public PaddockViewModel ViewModel => _viewModel;

    /// <summary>The paddock's rectangle in screen coordinates (DIPs).</summary>
    public Rect ScreenBounds => new(Left, Top, Width, Height);

    /// <summary>Spotlights in progress; while any is, the pad stays above other windows.</summary>
    private int _raised;

    /// <summary>
    /// Lifts the pad above every window for a moment, so it can be seen even
    /// with apps covering the desktop, and lights up one of its icons. Then it
    /// goes back to desktop level.
    /// </summary>
    public async void Spotlight(string path)
    {
        var duration = TimeSpan.FromSeconds(3);

        _raised++;
        Topmost = true;
        Pad.Spotlight(path, duration);

        await Task.Delay(duration);

        if (--_raised > 0)
            return;

        Topmost = false;
        PinToDesktop();
    }

    /// <summary>Re-asserts the desktop-level z-order slot.</summary>
    public void PinToDesktop()
    {
        if (_raised > 0)
            return;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
            _shellHook.SendToDesktopLevel(handle);
    }

    /// <summary>Moves and resizes the window to match the model.</summary>
    public void ApplyModelBounds()
    {
        StopHeightAnimation();
        Left = _viewModel.X;
        Top = _viewModel.Y;
        Width = _viewModel.DisplayWidth;
        Height = _viewModel.DisplayHeight;
    }

    internal void MoveDuringDrag(double left, double top)
    {
        var scale = Helpers.ScreenHelper.DipScale;
        var x = (int)Math.Round(left * scale);
        var y = (int)Math.Round(top * scale);
        if (x == Math.Round(Left * scale) && y == Math.Round(Top * scale))
            return;

        if (_source is not null && ShellHookService.MoveWithoutRaising(_source.Handle, x, y))
            return;

        Left = left;
        Top = top;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);

        // Runs before the window is made visible, so WS_EX_TOOLWINDOW is in
        // place before a taskbar button could ever appear. That style — rather
        // than ShowInTaskbar="False" — is what keeps paddocks out of the taskbar
        // and Alt-Tab: WPF implements ShowInTaskbar with a hidden *owner* window,
        // and an owned window is liable to be dragged back up the z-order with
        // its owner, which is exactly what we are trying to prevent.
        _shellHook.SendToDesktopLevel(handle);
        ApplyGlass();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateGlassRegion();
    }

    /// <summary>Turns the DWM blur on, off or to another strength to match the pad.</summary>
    private void ApplyGlass()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        var blur = GlassEffect.IsBlurAvailable ? _viewModel.GlassBlur : null;
        if (blur != _appliedBlur)
        {
            _appliedBlur = blur;
            GlassEffect.Apply(handle, blur);
        }

        UpdateGlassRegion();
    }

    /// <summary>
    /// The blur covers the whole window rectangle; clip it to the pad's rounded
    /// corners so it does not poke out past them.
    /// </summary>
    private void UpdateGlassRegion()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        var scale = Helpers.ScreenHelper.DipScale;
        GlassEffect.SetRoundedRegion(
            handle,
            (int)Math.Round(ActualWidth * scale),
            (int)Math.Round(ActualHeight * scale),
            (int)Math.Round(_viewModel.CornerRadius.TopLeft * scale),
            _appliedBlur is not null);
    }

    protected override void OnClosed(EventArgs e)
    {
        StopHeightAnimation();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        base.OnClosed(e);
    }

    /// <summary>Set while the height change that belongs to a roll-up/expand is handled.</summary>
    private bool _skipNextDisplayHeight;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // ApplyAppearance raises an all-properties change.
            case "":
            case null:
                ApplyGlass();
                break;

            case nameof(PaddockViewModel.X):
            case nameof(PaddockViewModel.Y):
                Left = _viewModel.X;
                Top = _viewModel.Y;
                break;

            case nameof(PaddockViewModel.IsRolledUp):
                Width = _viewModel.DisplayWidth;
                if (!_viewModel.IsRolledUp)
                    KeepExpandedPadOnScreen();
                ApplyDisplayHeight(animate: true);
                _skipNextDisplayHeight = true;
                break;

            case nameof(PaddockViewModel.DisplayWidth):
                Width = _viewModel.DisplayWidth;
                break;

            case nameof(PaddockViewModel.DisplayHeight):
                // The roll-up transition raises DisplayHeight too; that one was
                // already animated above. Any other change (a resize) is instant.
                if (_skipNextDisplayHeight)
                {
                    _skipNextDisplayHeight = false;
                    break;
                }

                ApplyDisplayHeight(animate: false);
                break;
        }
    }

    // Roll-up height animation, stepped by a dispatcher timer. Animating
    // Window.Height with a storyboard is unreliable — layout and the animation
    // clock race, and the window can settle at the wrong height — while a
    // per-frame Render callback re-enters itself as each resize repaints. A
    // timer tick never re-enters, and every step lands where it was computed.
    private static readonly TimeSpan HeightStep = TimeSpan.FromMilliseconds(15);
    private DispatcherTimer? _heightTimer;
    private long _heightStart;
    private long _heightDuration;
    private double _heightFrom;
    private double _heightTo;

    /// <summary>
    /// Gives the window its display height. A roll-up or expand eases there
    /// over a few frames; anything else (or systems with animations turned off,
    /// or a window that is not on screen yet) jumps straight to the value.
    /// </summary>
    private void ApplyDisplayHeight(bool animate)
    {
        var target = _viewModel.DisplayHeight;
        var canAnimate = animate
                         && PaddockViewModel.AnimationsEnabled
                         && IsLoaded
                         && IsVisible
                         && ActualHeight > 0
                         && Math.Abs(ActualHeight - target) >= 0.5;

        StopHeightAnimation();

        if (!canAnimate)
        {
            Height = target;
            return;
        }

        // Start from where the window is right now, so a roll interrupted
        // half-way reverses smoothly.
        _heightFrom = ActualHeight;
        _heightTo = target;
        _heightStart = Stopwatch.GetTimestamp();
        _heightDuration = Math.Max(1, (long)(PaddockViewModel.RollAnimationDuration.TotalSeconds * Stopwatch.Frequency));

        _heightTimer ??= CreateHeightTimer();
        _heightTimer.Start();
    }

    private DispatcherTimer CreateHeightTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = HeightStep };
        timer.Tick += (_, _) => StepHeightAnimation();
        return timer;
    }

    private void StepHeightAnimation()
    {
        if (_heightTimer is null || !_heightTimer.IsEnabled)
            return;

        var progress = Math.Clamp((double)(Stopwatch.GetTimestamp() - _heightStart) / _heightDuration, 0, 1);
        if (progress >= 1)
        {
            StopHeightAnimation();
            Height = _heightTo;
            return;
        }

        // Ease-out: quick start, gentle stop.
        var eased = 1 - (1 - progress) * (1 - progress);
        Height = _heightFrom + (_heightTo - _heightFrom) * eased;
    }

    /// <summary>Cancels a roll animation in progress, leaving the window at its current height.</summary>
    internal void StopHeightAnimation()
    {
        if (_heightTimer is { IsEnabled: true })
            _heightTimer.Stop();
    }

    private void KeepExpandedPadOnScreen()
    {
        // Choose the screen from the bar's position, then fit the full pad on it.
        var area = Helpers.ScreenHelper.GetWorkAreaFor(Left, Top, Width, PaddockViewModel.CollapsedHeight);
        var fullHeight = _viewModel.DisplayHeight;
        var left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
        var top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - fullHeight));
        if (left != Left || top != Top)
            _viewModel.UpdatePosition(left, top);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is 0x10 or 0x11 or 0x16 or 0x112)
            (Application.Current as App)?.ExitLog?.WindowMessage(msg, wParam, lParam);
        if (msg == ShellHookService.WindowPosChangingMessage && _raised == 0)
        {
            // Let the message continue with a corrected z-order rather than
            // handling it, so WPF still sees the move/resize.
            _shellHook.EnforceDesktopZOrder(lParam);
        }

        return IntPtr.Zero;
    }
}
