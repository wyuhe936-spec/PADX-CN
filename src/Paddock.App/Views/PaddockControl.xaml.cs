using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Paddock.App.Helpers;
using Paddock.App.ViewModels;
using Paddock.Core.Models;
using Paddock.Core.Services;
using Paddock.Shell;

namespace Paddock.App.Views;

/// <summary>
/// The visible paddock: title strip, icon grid, and all of the mouse handling
/// for moving, resizing and filling it. Geometry changes are applied to the
/// hosting <see cref="PaddockWindow"/>, since each paddock is its own window.
/// </summary>
public partial class PaddockControl : UserControl
{
    /// <summary>Minimum movement before a mouse-down turns into an icon drag.</summary>
    private const double MinDragDistance = 5;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private System.ComponentModel.PropertyChangedEventHandler? _vmPropertyChangedHandler;

    // Window-drag state
    private PaddockWindow? _draggedWindow;
    private Point _dragGrabOffset;
    private Point _lastDragCursor;
    private Point? _collapsedPress;
    private bool _expandedByClick;
    private readonly DispatcherTimer _expandDelay = new() { Interval = TimeSpan.FromMilliseconds(320) };
    private PlacedRect[] _dragNeighbors = [];

    // Icon-drag state
    private Point _iconDragStart;
    private bool _iconDragStarted;
    private IconViewModel? _lastClickIcon;
    private long _lastClickAt;
    private Point _lastClickPoint;
    private IconViewModel? _selectionAnchor;
    private bool _selectionGesture;
    private Point? _rectangleOrigin;
    private bool _rectangleMoved;
    private ModifierKeys _rectangleModifiers;
    private HashSet<IconViewModel> _rectangleStartingSelection = [];

    // In-place rename state
    private IconViewModel? _renamingIcon;
    private string _renameOriginalText = string.Empty;
    private string _renameExtension = string.Empty;
    private bool _renameHideExtension;
    private int _renameSelectLength;

    // Type-ahead state
    private string _typeAhead = string.Empty;
    private long _typeAheadAt;

    // Roll-up animation state
    private int _rollGeneration;
    private bool _rollAnimating;

    public PaddockControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        TitleArea.MouseEnter += (_, _) =>
        {
            if (CanHoverExpand())
                _expandDelay.Start();
        };
        TitleArea.MouseLeave += (_, _) => _expandDelay.Stop();
        _expandDelay.Tick += (_, _) =>
        {
            _expandDelay.Stop();
            if (TitleArea.IsMouseOver && CanHoverExpand())
                ViewModel.IsRolledUp = false;
        };
        Unloaded += (_, _) =>
        {
            _expandDelay.Stop();
            _collapsedPress = null;
            EndWindowDrag(updateAtCursor: false);
            FinishIconRename(commit: true, reportErrors: false);
            ResetRollAnimation();
            _iconDragStarted = false;
            _iconPressed = null;
            _lastClickIcon = null;
            _lastClickAt = 0;
        };
        BuildColorMenu();
        BuildVisualOptions(SizeOptions, true, [null, 32, 40, 48, 56, 64, 72]);
        BuildVisualOptions(OpacityOptions, false, [null, .15, .30, .45, .60, .75, .90, 1]);
    }

    /// <summary>
    /// Scrolls an icon into view and blinks it a few times, then leaves it lit
    /// until <paramref name="duration"/> is up — the desktop search's "Find place".
    /// </summary>
    public async void Spotlight(string path, TimeSpan duration)
    {
        var icon = ViewModel.Icons.FirstOrDefault(i => string.Equals(i.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (icon is null)
            return;

        // The pad may have just been expanded or shown; let it lay out first.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        (IconItems.ItemContainerGenerator.ContainerFromItem(icon) as FrameworkElement)?.BringIntoView();

        const int blink = 260;
        for (var i = 0; i < 5; i++)
        {
            icon.IsSpotlit = i % 2 == 0;
            await Task.Delay(blink);
        }

        icon.IsSpotlit = true;
        await Task.Delay(Math.Max(0, (int)duration.TotalMilliseconds - 5 * blink));
        icon.IsSpotlit = false;
    }

    /// <summary>Glass materials first, then "Default", then one swatch item per palette colour.</summary>
    private void History_Click(object sender, RoutedEventArgs e) => new HistoryWindow(CurrentApp).ShowDialog();

    private void BuildVisualOptions(MenuItem menu, bool size, double?[] options)
    {
        foreach (var value in options)
        {
            var item = new MenuItem { Header = value == null ? "跟随全局设置" : size ? $"{value} px" : $"{value:P0}" };
            item.Click += (_, _) => ViewModel.SetVisualOverride(size, value);
            menu.SubmenuOpened += (_, _) => item.IsChecked = value == (size ? ViewModel.CustomSize : ViewModel.CustomOpacity);
            menu.Items.Add(item);
        }
    }

    private void BuildColorMenu()
    {
        foreach (var colour in PadPalette.Materials)
            AddSwatchItem(colour);

        ColorMenu.Items.Add(new Separator());
        ColorMenu.Items.Add(new MenuItem { Header = "Default", Tag = null });
        ColorMenu.Items.Add(new Separator());

        foreach (var colour in PadPalette.PadColors)
            AddSwatchItem(colour);

        foreach (var item in ColorMenu.Items.OfType<MenuItem>())
            item.Click += (_, _) => ViewModel.SetColor(item.Tag as string);
    }

    private void AddSwatchItem(PaletteColor colour)
    {
        ColorMenu.Items.Add(new MenuItem
        {
            Header = colour.Name,
            Tag = colour.Hex,
            Icon = new System.Windows.Shapes.Rectangle
            {
                Width = 12,
                Height = 12,
                Fill = colour.Brush,
                Stroke = (System.Windows.Media.Brush)FindResource("D.LineStrong"),
                StrokeThickness = 1,
            },
        });
    }

    private void PinApp_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource == PinAppItem)
            CurrentApp.Pins.Fill(PinAppItem, ViewModel.Icons);
    }

    /// <summary>Ticks the pad's current colour each time the menu opens.</summary>
    private void ContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        GridViewItem.IsChecked = !ViewModel.ListView;
        ListViewItem.IsChecked = ViewModel.ListView;
        var current = ViewModel.CustomColor;
        UndoIconMoveItem.IsEnabled = CurrentApp.PaddockManager.CanUndoIconMove;
        FillMoveTargets(MoveSelectionItem, SelectedPaths());

        foreach (var item in ColorMenu.Items.OfType<MenuItem>())
            item.IsChecked = string.Equals(item.Tag as string, current, StringComparison.OrdinalIgnoreCase);
    }

    private PaddockViewModel ViewModel => (PaddockViewModel)DataContext;

    private PaddockWindow? HostWindow => Window.GetWindow(this) as PaddockWindow;

    private static App CurrentApp => (App)Application.Current;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is PaddockViewModel oldVm)
        {
            if (_vmPropertyChangedHandler is not null)
                oldVm.PropertyChanged -= _vmPropertyChangedHandler;

            FinishIconRename(commit: false, reportErrors: false);
            ResetRollAnimation();
        }

        if (e.NewValue is PaddockViewModel vm)
        {
            UpdateTitleVisibility(vm);
            UpdateContentVisibility();
            _vmPropertyChangedHandler = (_, args) =>
            {
                if (args.PropertyName == nameof(PaddockViewModel.IsRenaming))
                    UpdateRenameState(vm.IsRenaming);
                else if (args.PropertyName == nameof(PaddockViewModel.IsRolledUp))
                {
                    _expandDelay.Stop();
                    if (vm.IsRolledUp)
                        FinishIconRename(commit: true);

                    UpdateTitleVisibility(vm);
                    AnimateRoll(vm.IsRolledUp);
                }
                else if (args.PropertyName == nameof(PaddockViewModel.TitleVisibility))
                    UpdateTitleVisibility(vm);
            };
            vm.PropertyChanged += _vmPropertyChangedHandler;
        }
    }

    // --- Rolling up / expanding ---

    private static TimeSpan RollDuration
        => PaddockViewModel.AnimationsEnabled ? PaddockViewModel.RollAnimationDuration : TimeSpan.Zero;

    /// <summary>
    /// Keeps the icon grid laid out at the expanded size while the pad window
    /// animates its height, so the pad visibly rolls up and down (clipped by the
    /// window edge) instead of reflowing on every frame. The grid fades in or
    /// out alongside the height change. Interrupting a running roll simply
    /// starts a fresh one from the current state.
    /// </summary>
    private void AnimateRoll(bool rolledUp)
    {
        _rollGeneration++;
        var generation = _rollGeneration;
        var duration = RollDuration;
        var host = HostWindow;
        var animate = duration > TimeSpan.Zero && IsLoaded && host is { IsLoaded: true, IsVisible: true };

        if (!animate)
        {
            _rollAnimating = false;
            ClearFramePin();
            IconSurface.BeginAnimation(OpacityProperty, null);
            IconSurface.Opacity = 1;
            UpdateContentVisibility();
            return;
        }

        _rollAnimating = true;
        Frame.BeginAnimation(HeightProperty, null);
        Frame.Height = ViewModel.Height;
        Frame.VerticalAlignment = VerticalAlignment.Top;
        IconSurface.Visibility = Visibility.Visible;

        IconSurface.BeginAnimation(OpacityProperty, null);
        IconSurface.Opacity = rolledUp ? 1 : 0;
        IconSurface.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(rolledUp ? 0 : 1, duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            });

        // A hair after the window's height animation ends, so the grid is unpinned
        // only once the window has already reached its final size.
        var timer = new DispatcherTimer { Interval = duration + TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (generation != _rollGeneration)
                return;

            _rollAnimating = false;
            IconSurface.BeginAnimation(OpacityProperty, null);
            IconSurface.Opacity = 1;
            ClearFramePin();
            UpdateContentVisibility();
        };
        timer.Start();
    }

    private void ResetRollAnimation()
    {
        _rollGeneration++;
        _rollAnimating = false;
        ClearFramePin();
        IconSurface.BeginAnimation(OpacityProperty, null);
        IconSurface.Opacity = 1;
        UpdateContentVisibility();
    }

    private void ClearFramePin()
    {
        Frame.BeginAnimation(HeightProperty, null);
        Frame.Height = double.NaN;
        Frame.VerticalAlignment = VerticalAlignment.Stretch;
    }

    private void UpdateContentVisibility()
    {
        if (DataContext is not PaddockViewModel vm)
            return;

        IconSurface.Visibility = !vm.IsRolledUp || _rollAnimating ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- Title ---

    private void UpdateTitleVisibility(PaddockViewModel vm)
    {
        TitleText.Visibility = vm.IsRenaming || (!vm.IsRolledUp && vm.TitleVisibility == TitleVisibility.Hidden)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void UpdateRenameState(bool isRenaming)
    {
        if (isRenaming)
        {
            TitleText.Visibility = Visibility.Collapsed;
            RenameBox.Visibility = Visibility.Visible;

            // Deferred: when rename is started from the context menu, the menu is
            // still closing and would take focus straight back off the text box.
            Dispatcher.InvokeAsync(
                () =>
                {
                    // The window has to be active for the box to take keystrokes.
                    HostWindow?.Activate();
                    RenameBox.Focus();
                    Keyboard.Focus(RenameBox);
                    RenameBox.SelectAll();
                },
                DispatcherPriority.Input);
        }
        else
        {
            RenameBox.Visibility = Visibility.Collapsed;
            UpdateTitleVisibility(ViewModel);
        }
    }

    // --- Moving the paddock ---

    private bool CanHoverExpand()
        => IsVisible && DataContext is PaddockViewModel { IsRolledUp: true, IsRenaming: false }
           && CurrentApp.Settings.Settings.RollUpExpandMode == "hover"
           && Mouse.Captured is null && Mouse.LeftButton == MouseButtonState.Released
           && Mouse.RightButton == MouseButtonState.Released && !DesktopDropCatcher.IsActive;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _expandDelay.Stop();
        _collapsedPress = null;
        if (e.ClickCount == 2)
        {
            if (!_expandedByClick)
                ViewModel.ToggleRollUp();
            _expandedByClick = false;
            e.Handled = true;
            return;
        }

        _expandedByClick = false;
        if (ViewModel.IsRolledUp && !ViewModel.IsRenaming && CurrentApp.Settings.Settings.RollUpExpandMode == "click")
        {
            _collapsedPress = ScreenHelper.GetCursorPosition();
            if (ViewModel.IsLocked)
            {
                e.Handled = TitleArea.CaptureMouse();
                return;
            }
        }

        if (ViewModel.IsLocked || ViewModel.IsRenaming)
            return;

        var window = HostWindow;
        if (window is null || !TitleArea.CaptureMouse())
            return;

        var cursor = ScreenHelper.GetCursorPosition();
        _dragGrabOffset = new Point(cursor.X - window.Left, cursor.Y - window.Top);
        _lastDragCursor = cursor;
        _dragNeighbors = CurrentApp.Host?.Windows
            .Where(other => other != window && other.IsVisible)
            .Select(other => new PlacedRect(other.Left, other.Top, other.ActualWidth, other.ActualHeight))
            .ToArray() ?? [];
        _draggedWindow = window;
        CompositionTarget.Rendering += OnWindowDragFrame;
        e.Handled = true;
    }

    private void OnWindowDragFrame(object? sender, EventArgs e)
    {
        if (_draggedWindow is { } window)
            MoveDraggedWindow(window, showGuides: true);
    }

    // Sample the newest pointer once per frame instead of moving on every
    // mouse event. The release handler also applies the very last position.
    private void MoveDraggedWindow(PaddockWindow window, bool showGuides)
    {
        var cursor = ScreenHelper.GetCursorPosition();
        if (_collapsedPress is { } start)
        {
            if ((cursor - start).Length < MinDragDistance)
                return;
            _collapsedPress = null;
        }
        if (cursor == _lastDragCursor)
            return;

        _lastDragCursor = cursor;
        var targetX = cursor.X - _dragGrabOffset.X;
        var targetY = cursor.Y - _dragGrabOffset.Y;
        IReadOnlyList<SnapGuide> guides = [];

        var settings = CurrentApp.Settings.Settings;
        if (settings.SnapEnabled)
        {
            var bounds = ScreenHelper.GetWorkAreaFor(targetX, targetY, window.ActualWidth, window.ActualHeight);
            var snapped = SnapEngine.Snap(
                new PlacedRect(targetX, targetY, window.ActualWidth, window.ActualHeight),
                _dragNeighbors, bounds, settings.IntelligentSpacing);

            targetX = snapped.X;
            targetY = snapped.Y;
            guides = snapped.Guides;
        }

        window.MoveDuringDrag(targetX, targetY);
        if (showGuides)
            Guides.Show(guides);
    }

    /// <summary>Alignment guides, shared by all pads (only one is dragged at a time).</summary>
    private static readonly SnapGuideOverlay Guides = new();

    private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_collapsedPress is { } start && TitleArea.IsMouseCaptured
            && (ScreenHelper.GetCursorPosition() - start).Length < MinDragDistance)
        {
            _collapsedPress = null;
            EndWindowDrag(updateAtCursor: false);
            TitleArea.ReleaseMouseCapture();
            _expandedByClick = true;
            ViewModel.IsRolledUp = false;
            e.Handled = true;
            return;
        }
        _collapsedPress = null;
        if (TitleArea.IsMouseCaptured && _draggedWindow is null)
            TitleArea.ReleaseMouseCapture();
        if (_draggedWindow is null)
            return;

        EndWindowDrag(updateAtCursor: true);
        e.Handled = true;
    }

    private void TitleBar_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _collapsedPress = null;
        if (!TitleArea.IsMouseCaptured)
            EndWindowDrag(updateAtCursor: false);
    }

    private void EndWindowDrag(bool updateAtCursor)
    {
        if (_draggedWindow is not { } window)
            return;

        _draggedWindow = null;
        CompositionTarget.Rendering -= OnWindowDragFrame;
        if (updateAtCursor)
            MoveDraggedWindow(window, showGuides: false);

        if (TitleArea.IsMouseCaptured)
            TitleArea.ReleaseMouseCapture();
        Guides.Hide();
        _dragNeighbors = [];

        if (window.Left != window.ViewModel.X || window.Top != window.ViewModel.Y)
        {
            window.ViewModel.UpdatePosition(window.Left, window.Top);
            CurrentApp.Host?.KeepOutOfSearchStrip(window);
        }
    }

    // --- Resizing ---

    private void ResizeGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (ViewModel.IsLocked)
            return;

        var window = HostWindow;
        if (window is null)
            return;

        // Grabbing the grip takes over from any roll animation still finishing.
        window.StopHeightAnimation();
        var bounds = ScreenHelper.GetWorkAreaFor(window.Left, window.Top, window.Width, window.Height);

        var maxWidth = Math.Max(window.MinWidth, bounds.Right - window.Left);
        var maxHeight = Math.Max(window.MinHeight, bounds.Bottom - window.Top);

        window.Width = Math.Clamp(window.Width + e.HorizontalChange, window.MinWidth, maxWidth);
        window.Height = Math.Clamp(window.Height + e.VerticalChange, window.MinHeight, maxHeight);
    }

    private void ResizeGrip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (ViewModel.IsLocked)
            return;

        var window = HostWindow;
        if (window is not null)
            ViewModel.UpdateSize(window.Width, window.Height);
    }

    // --- Rename ---

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel.CommitRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CancelRename();
            e.Handled = true;
        }
    }

    private void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsRenaming)
            ViewModel.CommitRename();
    }

    // --- Close ---

    /// <summary>The × hides the pad; deleting is in the menu.</summary>
    private void RollUpButton_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleRollUp();

    private void LockButton_Click(object sender, RoutedEventArgs e) => ViewModel.IsLocked = !ViewModel.IsLocked;

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Hide();
        e.Handled = true;
    }

    private void ContextMenu_Hide(object sender, RoutedEventArgs e) => ViewModel.Hide();

    // --- Dropping items in ---

    private void Paddock_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = CanAccept(e) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Paddock_DragEnter(object sender, DragEventArgs e)
    {
        if (CanAccept(e))
            DropHighlight.Visibility = Visibility.Visible;
    }

    private void Paddock_DragLeave(object sender, DragEventArgs e)
        => DropHighlight.Visibility = Visibility.Collapsed;

    private static bool CanAccept(DragEventArgs e)
        => e.Data.GetDataPresent(typeof(IconDragData))
           || e.Data.GetDataPresent(DataFormats.FileDrop);

    private void Paddock_Drop(object sender, DragEventArgs e)
    {
        DropHighlight.Visibility = Visibility.Collapsed;

        var sourcePaddockId = ViewModel.HandleDrop(e);

        if (sourcePaddockId is not null)
            CurrentApp.Host?.RefreshPaddock(sourcePaddockId);

        CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();

        // We moved the files ourselves, so tell the drag source there is nothing
        // left for it to clean up. Reporting Move here would invite Explorer to
        // delete a source path we have already emptied.
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    // --- Icons ---

    private void Icon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: IconViewModel icon } element)
            return;

        // Clicking inside the rename box keeps editing there.
        if (_renamingIcon is not null && e.OriginalSource is DependencyObject source && FindAncestor<TextBox>(source) is not null)
            return;

        Focus();
        SetKeyboardIcon(icon);
        var modifiers = Keyboard.Modifiers;
        var toggle = modifiers.HasFlag(ModifierKeys.Control);
        var extend = modifiers.HasFlag(ModifierKeys.Shift);
        _selectionGesture = toggle || extend;
        _iconPressed = null;

        var now = Environment.TickCount64;
        var since = _lastClickAt == 0 ? long.MaxValue : now - _lastClickAt;
        var sameIcon = _lastClickIcon == icon;

        // Open the item: either Windows itself called this a double-click
        // (second click within its double-click time and a few pixels), or it is
        // a second press on the same icon within the double-click time even
        // though the pointer drifted a little between the two clicks — which is
        // easy to do at high DPI and would otherwise silently do nothing.
        var open = !_selectionGesture && !OpensOnSingleClick
                   && (e.ClickCount >= 2 || (sameIcon && since <= GetDoubleClickTime()));

        if (sameIcon && since <= 1500)
            Log.Info($"[click] {icon.DisplayName}: clickCount={e.ClickCount}, after {since} ms, {(open ? "open" : "select")}.");

        if (open)
        {
            _lastClickIcon = null;
            _lastClickAt = 0;
            if (element.IsMouseCaptured)
                element.ReleaseMouseCapture();
            e.Handled = true;
            icon.Launch(e.ClickCount >= 2 ? "double click" : "double click, pointer drifted");
            return;
        }

        UpdateIconSelection(icon, toggle, extend);
        _iconDragStart = e.GetPosition(element);
        _iconDragStarted = false;
        _iconPressed = element;
        _lastClickIcon = _selectionGesture ? null : icon;
        _lastClickAt = _selectionGesture ? 0 : now;
        _lastClickPoint = _iconDragStart;

        // Hold on to the mouse for the press, as the Windows desktop does.
        // Without capture WPF only reports moves that are still inside the
        // cell, so a quick drag that leaves the cell before it has moved far
        // enough never starts at all.
        element.CaptureMouse();
    }

    private void UpdateIconSelection(IconViewModel icon, bool toggle, bool extend)
    {
        var icons = ViewModel.Icons;
        if (extend)
        {
            var end = icons.IndexOf(icon);
            var start = _selectionAnchor is null ? -1 : icons.IndexOf(_selectionAnchor);
            if (start < 0)
            {
                _selectionAnchor = icon;
                start = end;
            }

            for (var i = 0; i < icons.Count; i++)
            {
                var inRange = i >= Math.Min(start, end) && i <= Math.Max(start, end);
                icons[i].IsSelected = inRange || (toggle && icons[i].IsSelected);
            }
        }
        else if (toggle)
        {
            icon.IsSelected = !icon.IsSelected;
            _selectionAnchor = icon;
        }
        else if (!icon.IsSelected)
        {
            SelectOnly(icon);
        }
    }

    private void SelectOnly(IconViewModel? icon)
    {
        foreach (var item in ViewModel.Icons)
            item.IsSelected = item == icon;

        _selectionAnchor = icon;
        SetKeyboardIcon(icon);
    }

    private void Paddock_KeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel.IsRenaming || _renamingIcon is not null || e.OriginalSource is Button)
            return;

        if (e.Key == Key.Escape)
        {
            if (_rectangleOrigin is not null)
                EndRectangleSelection(cancel: true);
            else
                SelectOnly(null);

            e.Handled = true;
        }
        else if (!ViewModel.IsRolledUp && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
        {
            SelectAllIcons();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            UndoIconMove();
            e.Handled = true;
        }
        else if (!ViewModel.IsRolledUp && _rectangleOrigin is null)
        {
            // With an IME active, letters arrive as ImeProcessed with the real
            // key in ImeProcessedKey; type-ahead should still see them.
            var key = e.Key switch
            {
                Key.System => e.SystemKey,
                Key.ImeProcessed => e.ImeProcessedKey,
                _ => e.Key,
            };
            var modifiers = Keyboard.Modifiers;
            if (key == Key.Space && e.IsRepeat) { e.Handled = true; return; }
            if (TypeAheadChar(key, modifiers) is { } typed)
            {
                TypeAhead(typed);
                e.Handled = true;
            }
            else
            {
                e.Handled = HandleFileShortcut(key, modifiers);
            }
        }
    }

    // --- Type-ahead: typing a name jumps to the matching icon, as on the desktop ---

    private static char? TypeAheadChar(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & ~ModifierKeys.Shift) != 0)
            return null;

        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        if (key is >= Key.A and <= Key.Z)
        {
            var letter = (char)('a' + (key - Key.A));
            return shift ? char.ToUpperInvariant(letter) : letter;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            if (!shift)
                return (char)('0' + (key - Key.D0));

            return key switch
            {
                Key.D0 => ')', Key.D1 => '!', Key.D2 => '@', Key.D3 => '#', Key.D4 => '$',
                Key.D5 => '%', Key.D6 => '^', Key.D7 => '&', Key.D8 => '*', Key.D9 => '(',
                _ => null,
            };
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
            return (char)('0' + (key - Key.NumPad0));

        return null;
    }

    private void TypeAhead(char typed)
    {
        var now = Environment.TickCount64;
        var fresh = now - _typeAheadAt > 1200;
        if (fresh)
            _typeAhead = string.Empty;
        _typeAheadAt = now;
        _typeAhead += typed;

        var icons = ViewModel.Icons;
        if (icons.Count == 0)
            return;

        var buffer = _typeAhead;
        var current = CurrentKeyboardIcon();
        var currentIndex = current is null ? -1 : icons.IndexOf(current);
        var repeat = buffer.Length > 1 && buffer.All(c => c == buffer[0]);

        string prefix;
        int start;
        if (repeat)
        {
            // Pressing the same letter again steps through the matching items.
            prefix = buffer[..1];
            start = current is not null && currentIndex >= 0 && Matches(current, prefix) ? currentIndex + 1 : 0;
        }
        else if (!fresh && current is not null && Matches(current, buffer))
        {
            return;
        }
        else
        {
            prefix = buffer;
            start = 0;
        }

        if (!TrySelect(prefix, start) && buffer.Length > 1)
        {
            // The typed prefix matches nothing: start over from the newest character.
            _typeAhead = buffer[^1..];
            TrySelect(_typeAhead, 0);
        }

        bool TrySelect(string wanted, int start)
        {
            for (var offset = 0; offset < icons.Count; offset++)
            {
                var icon = icons[(start + offset) % icons.Count];
                if (!icon.DisplayName.StartsWith(wanted, StringComparison.CurrentCultureIgnoreCase))
                    continue;

                SelectOnly(icon);
                (IconItems.ItemContainerGenerator.ContainerFromItem(icon) as FrameworkElement)?.BringIntoView();
                return true;
            }

            return false;
        }

        static bool Matches(IconViewModel icon, string prefix)
            => icon.DisplayName.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase);
    }

    private void SelectAllIcons()
    {
        foreach (var icon in ViewModel.Icons)
            icon.IsSelected = true;

        _selectionAnchor = ViewModel.Icons.FirstOrDefault();
        SetKeyboardIcon(_selectionAnchor);
    }

    private void UndoIconMove()
    {
        var manager = CurrentApp.PaddockManager;
        if (manager.UndoIconMove() > 0)
        {
            CurrentApp.Host?.RefreshAll();
            CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();
        }
        if (manager.LastUndoSkipped > 0)
            DigitalDialog.Inform("Undo icon move", Lang.F("Could not restore {0} item(s) from the last move. Earlier moves were left untouched.", manager.LastUndoSkipped));
    }

    private void ContextMenu_SelectAll(object sender, RoutedEventArgs e) => SelectAllIcons();

    private void ContextMenu_UndoMove(object sender, RoutedEventArgs e) => UndoIconMove();

    private void IconSurface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(IconItems, hit) is not null)
            return;

        var origin = e.GetPosition(IconSurface);
        if (origin.X >= IconScroll.ViewportWidth || origin.Y >= IconScroll.ViewportHeight)
            return;

        // A press on the empty space ends any double-click in progress.
        _lastClickIcon = null;
        _lastClickAt = 0;

        Focus();
        if (!IconSurface.CaptureMouse())
            return;

        _rectangleOrigin = origin;
        _rectangleMoved = false;
        _rectangleModifiers = Keyboard.Modifiers;
        _rectangleStartingSelection = ViewModel.Icons.Where(icon => icon.IsSelected).ToHashSet();
        e.Handled = true;
    }

    private void IconSurface_MouseMove(object sender, MouseEventArgs e)
    {
        if (_rectangleOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed)
            return;

        var point = e.GetPosition(IconSurface);
        if (!_rectangleMoved && (point - origin).Length < MinDragDistance)
            return;

        _rectangleMoved = true;
        var viewport = new Rect(0, 0, IconScroll.ViewportWidth, IconScroll.ViewportHeight);
        var bounds = new Rect(origin, point);
        bounds.Intersect(viewport);
        if (bounds.IsEmpty)
            return;

        Canvas.SetLeft(SelectionOutline, bounds.X);
        Canvas.SetTop(SelectionOutline, bounds.Y);
        SelectionOutline.Width = bounds.Width;
        SelectionOutline.Height = bounds.Height;
        SelectionOutline.Visibility = Visibility.Visible;
        ApplyRectangleSelection(bounds, viewport);
    }

    private void ApplyRectangleSelection(Rect bounds, Rect viewport)
    {
        var toggle = _rectangleModifiers.HasFlag(ModifierKeys.Control);
        var extend = _rectangleModifiers.HasFlag(ModifierKeys.Shift);
        foreach (var icon in ViewModel.Icons)
        {
            var intersects = false;
            if (IconItems.ItemContainerGenerator.ContainerFromItem(icon) is FrameworkElement cell)
            {
                var cellBounds = cell.TransformToAncestor(IconSurface).TransformBounds(new Rect(cell.RenderSize));
                cellBounds.Intersect(viewport);
                intersects = !cellBounds.IsEmpty && bounds.IntersectsWith(cellBounds);
            }

            var wasSelected = _rectangleStartingSelection.Contains(icon);
            icon.IsSelected = toggle ? wasSelected != intersects : intersects || (extend && wasSelected);
        }
    }

    private void IconSurface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_rectangleOrigin is null)
            return;

        EndRectangleSelection(cancel: false);
        e.Handled = true;
    }

    private void IconSurface_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_rectangleOrigin is not null && !IconSurface.IsMouseCaptured)
            EndRectangleSelection(cancel: true);
    }

    private void EndRectangleSelection(bool cancel)
    {
        _rectangleOrigin = null;
        SelectionOutline.Visibility = Visibility.Collapsed;
        if (IconSurface.IsMouseCaptured)
            IconSurface.ReleaseMouseCapture();

        if (cancel)
        {
            foreach (var icon in ViewModel.Icons)
                icon.IsSelected = _rectangleStartingSelection.Contains(icon);
        }
        else if (!_rectangleMoved && (_rectangleModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
        {
            SelectOnly(null);
        }
        else if (_rectangleMoved)
        {
            _selectionAnchor = ViewModel.Icons.FirstOrDefault(icon => icon.IsSelected);
            SetKeyboardIcon(_selectionAnchor);
        }

        _rectangleStartingSelection.Clear();
    }

    private void Icon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pressed = _iconPressed;
        _iconPressed = null;

        if (sender is FrameworkElement element && element.IsMouseCaptured)
            element.ReleaseMouseCapture();

        if (_selectionGesture || _iconDragStarted || pressed != sender)
            return;

        if (sender is FrameworkElement { DataContext: IconViewModel icon })
        {
            // Keep a group selected until mouse-up so pressing it can start a batch drag.
            SelectOnly(icon);
            if (OpensOnSingleClick)
            {
                _lastClickIcon = null;
                _lastClickAt = 0;
                icon.Launch("single click");
                e.Handled = true;
            }
        }
    }

    /// <summary>The icon the left button went down on, until it comes up again.</summary>
    private object? _iconPressed;

    private static bool OpensOnSingleClick
        => string.Equals(CurrentApp.Settings.Settings.IconOpenMode, "single", StringComparison.OrdinalIgnoreCase);

    private void Icon_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            // The button came up without the cell seeing the up event.
            _iconDragStarted = false;
            _iconPressed = null;
            return;
        }

        if (_iconDragStarted)
            return;

        if (sender is not FrameworkElement { DataContext: IconViewModel { IsSelected: true } } element ||
            element != _iconPressed)
            return;

        // Require a little movement first, so double-click-to-launch still works.
        var delta = e.GetPosition(element) - _iconDragStart;
        if (Math.Abs(delta.X) < MinDragDistance && Math.Abs(delta.Y) < MinDragDistance)
            return;

        BeginIconDrag(element);
    }

    /// <summary>
    /// The press ended without an up event reaching the cell — another window
    /// took the mouse, or the pad went away mid-press.
    /// </summary>
    private void Icon_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_iconDragStarted && ReferenceEquals(sender, _iconPressed))
            _iconPressed = null;
    }

    private void BeginIconDrag(FrameworkElement element)
    {
        _iconDragStarted = true;
        _iconPressed = null;
        _lastClickIcon = null;
        _lastClickAt = 0;

        var paths = SelectedPaths();
        var startedAt = Environment.TickCount64;

        var data = new DataObject();
        data.SetData(typeof(IconDragData), new IconDragData
        {
            SourcePaddockId = ViewModel.Id,
            DesktopPaths = paths
        });

        // Also offer the plain file, so the item can be dropped into Explorer
        // or any other application that accepts files.
        data.SetData(DataFormats.FileDrop, paths);

        // The OLE drag loop takes the mouse over; WPF's capture must be gone
        // before it starts so the first DragEnter reaches whatever is under the
        // pointer on the way.
        if (element.IsMouseCaptured)
            element.ReleaseMouseCapture();

        // Dropped on the desktop, padx takes it (not Explorer, which would try
        // to move a desktop file onto itself).
        var effect = DragDropEffects.None;
        var catcherReady = startedAt;
        try
        {
            DesktopDropCatcher.Begin();
            catcherReady = Environment.TickCount64;
            effect = DragDrop.DoDragDrop(element, data, DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            DesktopDropCatcher.End();
            _iconDragStarted = false;
            _iconPressed = null;
        }

        Log.Info($"Drag {paths.Length} item(s) from '{ViewModel.Title}': catcher {catcherReady - startedAt} ms, " +
                 $"total {Environment.TickCount64 - startedAt} ms, effect {effect}.");

        // A pad handles its own drop. Only the desktop or an external move
        // target reports Move, so cancelling a drag keeps all references.
        if (effect.HasFlag(DragDropEffects.Move))
        {
            ViewModel.EjectIcons(paths);
            CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();
        }
    }

    private void Icon_PrepareMenu(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IconViewModel icon } element &&
            (!icon.IsSelected || ViewModel.Icons.Count(i => i.IsSelected) <= 1))
            ShellContextMenu.Prepare(element, icon.FullPath, Lang.T("Rename"));
    }

    private void Icon_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: IconViewModel icon } element)
            return;

        // Handled here so the paddock's own context menu does not also open.
        e.Handled = true;

        Focus();
        SetKeyboardIcon(icon);
        if (!icon.IsSelected)
            SelectOnly(icon);

        OpenIconContextMenu(icon, element, element.PointToScreen(e.GetPosition(element)), PlacementMode.MousePoint);
    }

    private void OpenIconContextMenu(IconViewModel icon, FrameworkElement element, Point screenPoint, PlacementMode placement)
    {
        var paths = SelectedPaths();
        if (paths.Length <= 1)
        {
            ShowShellFileMenu(icon, element, screenPoint);
            return;
        }

        ShellContextMenu.CancelPending();
        var menu = BuildBatchIconMenu(paths);
        menu.Placement = placement;
        menu.PlacementTarget = element;
        menu.IsOpen = true;
    }

    private string[] SelectedPaths()
        => ViewModel.Icons.Where(item => item.IsSelected).Select(item => item.FullPath).ToArray();

    private void FillMoveTargets(MenuItem menu, string[] paths)
    {
        var manager = CurrentApp.PaddockManager;
        menu.Items.Clear();
        menu.Header = paths.Length == 0
            ? Lang.T("Move selected icons")
            : Lang.F("Move {0} selected to", paths.Length);
        if (paths.Length > 0)
        {
            foreach (var pad in manager.GetPaddocks().Where(pad => pad.Id != ViewModel.Id && !pad.IsDesktop))
            {
                var target = new MenuItem { Header = new TextBlock { Text = pad.Title } };
                target.Click += (_, _) =>
                {
                    if (manager.MoveIconsBetweenPaddocks(ViewModel.Id, pad.Id, paths) == 0)
                        return;

                    CurrentApp.Host?.RefreshPaddock(pad.Id);
                    ViewModel.RefreshIcons();
                    CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();
                };
                menu.Items.Add(target);
            }
        }
        menu.IsEnabled = menu.HasItems;
    }

    private ContextMenu BuildBatchIconMenu(string[] paths)
    {
        var menu = new ContextMenu();
        var move = new MenuItem();
        FillMoveTargets(move, paths);
        menu.Items.Add(move);
        var rename = new MenuItem { Header = Lang.T("Rename"), InputGestureText = "F2" };
        rename.Click += (_, _) => RenameSelected();
        menu.Items.Add(rename);
        menu.Items.Add(new Separator());
        var selectAll = new MenuItem { Header = Lang.T("Select all icons"), InputGestureText = "Ctrl+A" };
        selectAll.Click += ContextMenu_SelectAll;
        menu.Items.Add(selectAll);
        var undo = new MenuItem
        {
            Header = Lang.T("Undo icon move"),
            InputGestureText = "Ctrl+Z",
            IsEnabled = CurrentApp.PaddockManager.CanUndoIconMove,
        };
        undo.Click += ContextMenu_UndoMove;
        menu.Items.Add(undo);

        return menu;
    }

    private async void ShowShellFileMenu(IconViewModel icon, FrameworkElement element, Point screenPoint)
    {
        var path = icon.FullPath;
        var result = await ShellContextMenu.ShowAsync(element, path, screenPoint, Lang.T("Rename"));
        if (result == ShellMenuResult.Delete || (result == ShellMenuResult.Invoked && Services.SystemIconShortcuts.IsRecycleBin(path)))
            CurrentApp.Host?.BinIcon.Request();
        if (result == ShellMenuResult.None || !IsLoaded || icon.FullPath != path) return;

        if (result == ShellMenuResult.Rename)
            BeginIconRename(icon);
        else if (result == ShellMenuResult.Delete && !IconStore.ItemExists(icon.FullPath))
        {
            CurrentApp.PaddockManager.RemoveIconFromPaddock(ViewModel.Id, icon.FullPath);
            ViewModel.RefreshIcons();
        }

        if (result == ShellMenuResult.Invoked && !IconStore.ItemExists(path))
            CurrentApp.Host?.RefreshFromDisk();
    }

    // --- In-place rename (F2) ---

    /// <summary>
    /// Edits an icon's name right where its label sits, the way F2 does on the
    /// Windows desktop — no dialog. The part before the extension is
    /// pre-selected; shortcut extensions stay hidden (Explorer never shows them).
    /// </summary>
    private void BeginIconRename(IconViewModel icon, string? initialText = null, int? selectLength = null)
    {
        if (ViewModel.IsRolledUp || icon.IsRenaming || !ViewModel.Icons.Contains(icon))
            return;

        if (_renamingIcon is not null)
            FinishIconRename(commit: true);

        var fileName = System.IO.Path.GetFileName(icon.FullPath);
        var extension = System.IO.Path.GetExtension(fileName);
        var hideExtension = extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                            || extension.Equals(".url", StringComparison.OrdinalIgnoreCase);
        var isFolder = System.IO.Directory.Exists(icon.FullPath);

        var shown = hideExtension ? System.IO.Path.GetFileNameWithoutExtension(fileName) : fileName;
        _renameOriginalText = shown;
        _renameHideExtension = hideExtension;
        _renameExtension = hideExtension ? extension : string.Empty;
        _renameSelectLength = selectLength ?? (isFolder || hideExtension
            ? shown.Length
            : System.IO.Path.GetFileNameWithoutExtension(fileName).Length);

        _renamingIcon = icon;
        icon.RenameText = initialText ?? shown;
        icon.IsRenaming = true;
        SetKeyboardIcon(icon);
        (IconItems.ItemContainerGenerator.ContainerFromItem(icon) as FrameworkElement)?.BringIntoView();

        // Deferred so the text box has appeared and the pad window is active
        // before focus moves (the pad is otherwise never the active window).
        Dispatcher.InvokeAsync(
            () =>
            {
                if (_renamingIcon != icon)
                    return;

                HostWindow?.Activate();
                if (FindRenameBox(icon) is { } box)
                {
                    box.Focus();
                    Keyboard.Focus(box);
                    box.Select(0, Math.Min(_renameSelectLength, box.Text.Length));
                }
            },
            DispatcherPriority.Input);
    }

    /// <summary>
    /// Ends the in-place edit. Enter focuses the commit, Esc cancels, losing
    /// focus commits — exactly how the desktop behaves. An unchanged or empty
    /// name simply keeps the old one.
    /// </summary>
    private void FinishIconRename(bool commit, bool reportErrors = true)
    {
        if (_renamingIcon is not { } icon)
            return;

        var typed = (icon.RenameText ?? string.Empty).Trim();
        var original = _renameOriginalText;
        var hideExtension = _renameHideExtension;
        var extension = _renameExtension;

        _renamingIcon = null;
        _renameOriginalText = string.Empty;
        _renameExtension = string.Empty;
        icon.RenameText = string.Empty;
        icon.IsRenaming = false;

        if (!commit || typed.Length == 0 || string.Equals(typed, original, StringComparison.Ordinal))
            return;

        var newName = hideExtension ? typed + extension : typed;
        var oldPath = icon.FullPath;
        var error = CurrentApp.PaddockManager.RenameIcon(ViewModel.Id, oldPath, newName, Lang.F);
        if (error is not null)
        {
            if (!reportErrors)
                return;

            // Deferred: this often runs inside a focus event, and a modal message
            // must not open while that event is still unwinding.
            Dispatcher.InvokeAsync(
                () =>
                {
                    DigitalDialog.Inform("Can't rename", error);
                    if (ViewModel.Icons.Contains(icon) && !ViewModel.IsRolledUp)
                        BeginIconRename(icon, initialText: typed, selectLength: typed.Length);
                },
                DispatcherPriority.Input);
            return;
        }

        var folder = System.IO.Path.GetDirectoryName(oldPath);
        var newPath = folder is null ? null : System.IO.Path.Combine(folder, newName);

        // The cached view model shares the entry whose path just changed, so it
        // now reports the new path but still draws the old label (and for a
        // case-only rename, the old spelling). Drop it and rebuild from the model.
        if (newPath is not null)
            ViewModel.ForgetIcon(newPath);

        ViewModel.RefreshIcons();

        if (newPath is not null
            && ViewModel.Icons.FirstOrDefault(item => string.Equals(item.FullPath, newPath, StringComparison.OrdinalIgnoreCase)) is { } renamed)
        {
            SelectOnly(renamed);
            SetKeyboardIcon(renamed);
            (IconItems.ItemContainerGenerator.ContainerFromItem(renamed) as FrameworkElement)?.BringIntoView();
        }

        CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();
    }

    private void IconRenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (_renamingIcon is null || sender is not TextBox box || box.DataContext != _renamingIcon)
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FinishIconRename(commit: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishIconRename(commit: false);
        }
        else if (e.Key is Key.Up or Key.Down)
        {
            // Like Explorer: Up/Down confirm the edit and step the selection on.
            e.Handled = true;
            FinishIconRename(commit: true);
            MoveKeyboardSelection(e.Key, Keyboard.Modifiers);
        }
    }

    private void IconRenameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_renamingIcon is null || sender is not TextBox box || box.DataContext != _renamingIcon)
            return;

        FinishIconRename(commit: true);
    }

    private TextBox? FindRenameBox(IconViewModel icon)
        => IconItems.ItemContainerGenerator.ContainerFromItem(icon) is DependencyObject container
            ? FindDescendant<TextBox>(container, box => box.Name == "IconRenameBox")
            : null;

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && match(typed))
                return typed;

            if (FindDescendant(child, match) is { } found)
                return found;
        }

        return null;
    }

    private static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(node); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T typed)
                return typed;
        }

        return null;
    }

    // --- Context menu ---

    private void ContextMenu_Rename(object sender, RoutedEventArgs e)
    {
        ViewModel.BeginRenameTitle();
    }

    /// <summary>
    /// Deletes the pad. Nothing is lost — its items go back to the desktop —
    /// but rebuilding a full pad is tedious, so a pad with icons asks first.
    /// An empty one simply goes.
    /// </summary>
    private void ContextMenu_Remove(object sender, RoutedEventArgs e)
    {
        var count = ViewModel.IconCount;

        if (count > 0 && !DigitalDialog.Confirm("Delete pad",
                Lang.F("Delete \"{0}\"? Its {1} icon(s) go back to the desktop.", ViewModel.Title, count), "DELETE"))
        {
            return;
        }

        ViewModel.Remove();
    }

    private void ContextMenu_ToggleRollUp(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleRollUp();
    }

    /// <summary>
    /// Moves a whole category of desktop items into this paddock. The category
    /// comes from the menu item's Tag, and the count is always confirmed first —
    /// this moves real files.
    /// </summary>
    private void ContextMenu_FillFromDesktop(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag }
            || !Enum.TryParse<DesktopItemCategory>(tag, out var category))
        {
            return;
        }

        // Only what is loose on the desktop; items in other pads stay there.
        var loose = CurrentApp.DesktopIconService.GetDesktopItems().Where(p => !CurrentApp.PaddockManager.IsInAnyPad(p));
        var items = DesktopItemFilter.Filter(loose, category);
        var description = Lang.T(DesktopItemFilter.Describe(category));

        if (items.Count == 0)
        {
            DigitalDialog.Inform("Fill from Desktop", Lang.F("There are no {0} on the desktop to collect.", description));
            return;
        }

        if (!DigitalDialog.Confirm("Fill from Desktop",
                Lang.F("Move {0} {1} into \"{2}\"?", items.Count, description, ViewModel.Title) + "\n\n" +
                Lang.T("They will be moved off the desktop into this pad's folder, and " +
                       "go back to the desktop if you drag them out or remove the pad."),
                "MOVE"))
        {
            return;
        }

        ViewModel.AddIcons(items);
        CurrentApp.DesktopIconService.NotifyShellOfDesktopChange();
    }

    private void TitleVisibility_Always(object sender, RoutedEventArgs e)
        => ViewModel.TitleVisibility = TitleVisibility.Always;

    private void TitleVisibility_Hover(object sender, RoutedEventArgs e)
        => ViewModel.TitleVisibility = TitleVisibility.Hover;

    private void TitleVisibility_Hidden(object sender, RoutedEventArgs e)
        => ViewModel.TitleVisibility = TitleVisibility.Hidden;

    private void ChangeView(object sender, RoutedEventArgs e)
    {
        var selected = ViewModel.Icons.FirstOrDefault(i => i.HasKeyboardCursor || i.IsSelected);
        ViewModel.ListView = sender == ListViewItem;
        IconScroll.ScrollToTop();
        if (selected is not null)
            Dispatcher.InvokeAsync(() =>
                (IconItems.ItemContainerGenerator.ContainerFromItem(selected) as FrameworkElement)?.BringIntoView(),
                DispatcherPriority.Loaded);
    }

    private void Sort_Name(object sender, RoutedEventArgs e) => ViewModel.SortBy = SortField.Name;

    private void Sort_Date(object sender, RoutedEventArgs e) => ViewModel.SortBy = SortField.DateModified;

    private void Sort_Type(object sender, RoutedEventArgs e) => ViewModel.SortBy = SortField.FileType;

    private void Sort_Size(object sender, RoutedEventArgs e) => ViewModel.SortBy = SortField.FileSize;

    private void Sort_ToggleDirection(object sender, RoutedEventArgs e)
        => ViewModel.SortAscending = !ViewModel.SortAscending;
}
