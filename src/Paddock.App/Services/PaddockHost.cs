using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Paddock.App.Helpers;
using Paddock.App.ViewModels;
using Paddock.App.Views;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.App.Services;

/// <summary>
/// Owns the live paddock windows: creates them from the saved layout, keeps them
/// pinned at desktop level, and keeps them in step with what is on disk.
/// </summary>
internal sealed class PaddockHost : IDisposable
{
    /// <summary>
    /// How often the desktop-level z-order is re-asserted. WM_WINDOWPOSCHANGING
    /// covers our own windows, but this also recovers if Explorer restarts (the
    /// desktop window we anchor to gets a new handle) or another app reshuffles
    /// the z-order behind our back.
    /// </summary>
    private static readonly TimeSpan ZOrderInterval = TimeSpan.FromSeconds(3);

    private readonly App _app;
    internal RecycleBinIcon BinIcon { get; } = new();
    internal LayoutHistory History { get; } = new(System.IO.Path.Combine(AppPaths.DataFolder, "layout-history.json"));
    private readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromMilliseconds(850) };

    private void ScheduleSnapshot()
    {
        _historyTimer.Stop();
        _historyTimer.Start();
    }

    internal bool SaveSnapshot()
    {
        _historyTimer.Stop();
        try
        {
            var pads = _app.PaddockManager.GetPaddocks();
            History.Capture(pads, pads.FirstOrDefault()?.DisplayKey ?? ScreenHelper.DisplayKey());
            return true;
        }
        catch (Exception ex) { Log.Warn($"Layout history: {ex.Message}"); return false; }
    }
    private readonly List<PaddockWindow> _windows = new();
    private readonly DispatcherTimer _zOrderTimer;
    private readonly DispatcherTimer _displayTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DesktopArrivals _arrivals = new();
    private readonly DispatcherTimer _recoveryTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private bool _paddocksHidden;
    private bool _disposed;

    internal PaddockHost(App app)
    {
        _app = app;
        _historyTimer.Tick += (_, _) => SaveSnapshot();
        _displayTimer.Tick += (_, _) =>
        {
            _displayTimer.Stop();
            if (_disposed) return;
            ScreenHelper.Invalidate();
            FitPadsToScreens();
            PinAllToDesktop();
        };
        _recoveryTimer.Tick += RecoverMissing;

        _zOrderTimer = new DispatcherTimer { Interval = ZOrderInterval };
        _zOrderTimer.Tick += (_, _) =>
        {
            // Never reshuffle windows while an icon is being dragged out: the
            // window under the pointer is busy being asked to take a drop.
            if (!DesktopDropCatcher.IsActive)
                PinAllToDesktop();
        };
    }

    internal int PaddockCount => _windows.Count;

    internal IReadOnlyList<PaddockWindow> Windows => _windows;

    /// <summary>Closes every pad window, leaving the layout itself alone (for loading a config).</summary>
    internal void CloseAllWindows()
    {
        foreach (var window in _windows.ToList())
            window.Close();

        _windows.Clear();
        UpdateZOrderTimer();
    }

    /// <summary>Opens a window for every pad in the layout.</summary>
    internal void OpenAllWindows()
    {
        // A config from before the Desktop pad has none; it gets one.
        EnsureDesktopPad();
        SelectDisplayLayout();
        SyncDesktopPad(announce: false);

        foreach (var model in _app.PaddockManager.GetPaddocks().ToList())
        {
            var window = CreateWindow(model);
            window.PinToDesktop();
        }

        UpdateZOrderTimer();
    }

    /// <summary>
    /// Creates the window for a pad model that is already in the layout.
    /// With <paramref name="show"/> false the caller reveals it (Auto Organize
    /// fades pads in one by one).
    /// </summary>
    internal PaddockWindow AddWindow(PaddockModel model, bool show)
    {
        var window = CreateWindow(model, show);
        UpdateZOrderTimer();
        return window;
    }

    /// <summary>Restores the saved layout and starts watching the environment.</summary>
    internal void Start()
    {
        try { History.Load(); }
        catch (Exception ex) { Log.Warn($"Cannot load layout history: {ex.Message}"); }
        SaveSnapshot();
        _app.PaddockManager.ReconcilePaddocks(checkMissing: false);
        RecoverMissing(null, EventArgs.Empty);
        EnsureDesktopPad();
        SyncDesktopPad(announce: false);
        ClampAllToMonitors();

        foreach (var model in _app.PaddockManager.GetPaddocks().ToList())
        {
            CreateWindow(model);
        }

        // Whatever changes a pad's contents changes what is left for the Desktop pad.
        _app.PaddockManager.LayoutChanged += ScheduleDesktopSync;
        _app.PaddockManager.LayoutChanged += ScheduleSnapshot;
        _app.PaddockManager.PlacementChanged += ScheduleSnapshot;
        SaveSnapshot();

        UpdateZOrderTimer();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // Win+D lifts the desktop over every app; follow it straight away.
        // Re-pin twice: Explorer finishes moving the desktop a moment later.
        _app.ShellHookService.WatchForeground(() =>
        {
            // Re-pinning mid-drag (the target application taking the foreground
            // as the pointer crosses it) only churns z-order and shows/hides the
            // desktop icon list under the drag loop — leave everything alone
            // until the drop is done.
            if (DesktopDropCatcher.IsActive)
                return;

            PinAllToDesktop();
            _app.Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(150);
                if (!DesktopDropCatcher.IsActive)
                    PinAllToDesktop();
            });
        });

        _app.DesktopIconService.WatchDesktop(OnDesktopChanged, OnDesktopRenamed);

        LogStartupState();
    }

    /// <summary>
    /// One-time snapshot of what we restored and onto what. Cheap, and the first
    /// thing worth knowing when a layout comes back looking wrong.
    /// </summary>
    private void LogStartupState()
    {
        var monitors = ScreenHelper.GetWorkAreas();
        Log.Info($"{_windows.Count} paddock(s) restored across {monitors.Count} monitor(s) " +
                 $"at {ScreenHelper.DipScale:0.##}x scale. Desktop: {_app.IconStore.DesktopRoot}");

        foreach (var window in _windows)
        {
            var vm = window.ViewModel;
            Log.Info($"  \"{vm.Title}\" at {vm.X:0},{vm.Y:0} {vm.Width:0}x{vm.Height:0} " +
                     $"with {vm.Icons.Count} icon(s).");
        }
    }

    /// <summary>Asks the user to draw an area, then creates a paddock there.</summary>
    internal void CreatePaddockInteractive()
    {
        var area = DrawAreaWindow.PickArea();
        if (area is null)
            return;

        CreatePaddock(area.Value);
    }

    internal void CreatePaddock(Rect screenArea)
    {
        var model = _app.PaddockManager.CreatePaddock(
            title: Helpers.Lang.T("New Pad"),
            x: screenArea.X,
            y: screenArea.Y,
            width: screenArea.Width,
            height: screenArea.Height);

        model.DisplayKey = ScreenHelper.DisplayKey();
        _app.LayoutEngine.ClampToBounds(model, ScreenHelper.GetWorkAreaFor(model));
        _app.PaddockManager.SaveLayout();

        // A new paddock should be visible even if paddocks were hidden.
        if (_paddocksHidden)
            SetPaddocksVisible(true);

        var window = CreateWindow(model);
        window.PinToDesktop();
        UpdateZOrderTimer();
    }

    internal void RemovePaddock(PaddockWindow window)
    {
        // The Desktop pad is never removed; it just shows what no other pad holds.
        if (IsDesktopPad(window))
            return;

        _windows.Remove(window);
        var paddockId = window.ViewModel.Id;

        window.Close();

        // Its items never left the desktop; they simply show there again.
        _app.PaddockManager.DeletePaddock(paddockId);
        UpdateZOrderTimer();
    }

    // --- Visibility ---

    internal void ToggleQuickHide() => SetPaddocksVisible(_paddocksHidden);

    internal bool PaddocksHidden => _paddocksHidden;

    // --- Hidden pads (× button) ---

    internal bool IsHiddenPad(PaddockWindow window)
        => _app.PaddockManager.GetPaddock(window.ViewModel.Id)?.Hidden == true;

    /// <summary>How many pads are put away with their × button.</summary>
    internal int HiddenPadCount => _app.PaddockManager.GetPaddocks().Count(p => p.Hidden);

    /// <summary>
    /// The × button: puts a pad away, contents and all. An empty pad has
    /// nothing to keep, so it is simply removed — no question asked.
    /// </summary>
    internal void HidePaddock(PaddockWindow window)
    {
        if (_app.PaddockManager.GetPaddock(window.ViewModel.Id) is not { } model)
            return;

        if (model.Icons.Count == 0 && !model.IsDesktop)
        {
            RemovePaddock(window);
            return;
        }

        model.Hidden = true;
        _app.PaddockManager.SaveLayout();
        window.Hide();
        UpdateZOrderTimer();
    }

    /// <summary>Brings back every pad hidden with its × button. Returns how many came back.</summary>
    internal int ShowHiddenPads()
    {
        var hidden = _windows.Where(IsHiddenPad).ToList();
        if (hidden.Count == 0)
            return 0;

        // They would stay invisible under a quick-hide, so lift that too.
        if (_paddocksHidden)
            SetPaddocksVisible(true);

        using (_app.PaddockManager.DeferSave())
        {
            foreach (var window in hidden)
            {
                _app.PaddockManager.GetPaddock(window.ViewModel.Id)!.Hidden = false;
                _app.PaddockManager.SaveLayout();

                if (!ShouldShow(window))
                    continue;

                window.Show();
                window.PinToDesktop();
            }
        }

        UpdateZOrderTimer();
        return hidden.Count;
    }

    internal void SetPaddocksVisible(bool visible)
    {
        _paddocksHidden = !visible;
        FolderWindow.ShowPins(visible);

        foreach (var window in _windows)
        {
            if (!visible && window.ViewModel.ExcludeFromQuickHide)
                continue;

            // A pad put away with its × stays away until "Show Hidden Pads",
            // and an empty Desktop pad until something lands on the desktop.
            if (visible && !ShouldShow(window))
                continue;

            if (visible)
            {
                window.Show();
                window.PinToDesktop();
            }
            else
            {
                window.Hide();
            }
        }

        UpdateZOrderTimer();
    }

    /// <summary>
    /// Keeps the re-pin timer running: besides pinning the pads, it keeps
    /// Windows' own desktop icons hidden (Explorer shows them again after a
    /// restart or a refresh).
    /// </summary>
    private void UpdateZOrderTimer()
    {
        if (!_zOrderTimer.IsEnabled)
            _zOrderTimer.Start();
    }

    /// <summary>Rolls every pad up, or — if they already all are — expands them all.</summary>
    internal void ToggleRollUpAll()
    {
        var rollUp = _windows.Any(w => !w.ViewModel.IsRolledUp);

        using (_app.PaddockManager.DeferSave())
        {
            foreach (var window in _windows)
                window.ViewModel.IsRolledUp = rollUp;
        }
    }

    // --- Appearance ---

    /// <summary>Redraws every pad after the global appearance changed.</summary>
    internal void ApplyAppearance()
    {
        foreach (var window in _windows)
            window.ViewModel.ApplyAppearance();
    }

    // --- Contents ---

    /// <summary>
    /// Removes every pad but the Desktop pad. Their items never left the
    /// desktop, so they all show in the Desktop pad. Returns how many items that was.
    /// </summary>
    internal int RestoreAllIconsToDesktop()
    {
        var restored = _app.PaddockManager.GetPaddocks().Where(p => !p.IsDesktop).Sum(p => p.Icons.Count);

        using (_app.PaddockManager.DeferSave())
        {
            foreach (var window in _windows.Where(w => !IsDesktopPad(w)).ToList())
                RemovePaddock(window);
        }

        SyncDesktopPad(announce: false);
        return restored;
    }

    internal void RefreshAll()
    {
        foreach (var window in _windows)
        {
            window.ViewModel.RefreshIcons();
        }
    }

    internal void RefreshPaddock(string paddockId)
        => FindWindow(paddockId)?.ViewModel.RefreshIcons();

    /// <summary>
    /// Re-syncs every paddock with its folder, redrawing only if something
    /// actually changed — the store watcher also fires for our own moves, and
    /// rebuilding the icon lists needlessly would reset scroll positions.
    /// </summary>
    internal void RefreshFromDisk()
    {
        if (_app.PaddockManager.ReconcilePaddocks(checkMissing: false))
            RefreshAll();
    }

    private async void RecoverMissing(object? sender, EventArgs e)
    {
        var manager = _app.PaddockManager;
        var paths = manager.GetPaddocks().SelectMany(p => p.MissingIcons ?? [])
            .Select(i => i.Entry.DesktopPath).ToList();
        _recoveryTimer.Stop();
        if (paths.Count == 0) return;
        try
        {
            var found = await Task.Run(() => paths.Where(IconStore.ItemExists).ToHashSet(StringComparer.OrdinalIgnoreCase));
            if (!_disposed && found.Count > 0 && manager.RestoreAvailableIcons(found.Contains))
                RefreshAll();
        }
        finally
        {
            if (!_disposed && manager.GetPaddocks().Any(p => p.MissingIcons is { Count: > 0 }))
                _recoveryTimer.Start();
        }
    }

    // --- Desktop search ---

    /// <summary>
    /// "Find place": makes the pad holding an item visible (un-hiding,
    /// expanding it if needed), lifts it above other windows for a moment and
    /// blinks the item.
    /// </summary>
    internal void Spotlight(string paddockId, string path)
    {
        if (FindWindow(paddockId) is not { } window || _app.PaddockManager.GetPaddock(paddockId) is not { } model)
            return;

        if (_paddocksHidden)
            SetPaddocksVisible(true);

        if (model.Hidden)
        {
            model.Hidden = false;
            _app.PaddockManager.SaveLayout();
        }

        if (window.ViewModel.IsRolledUp)
            window.ViewModel.IsRolledUp = false;

        if (!window.IsVisible)
            window.Show();

        UpdateZOrderTimer();
        window.Spotlight(path);
    }

    /// <summary>
    /// A pad dropped onto the always-visible search box's strip is nudged just
    /// out of it, the way it could not be dropped onto the taskbar.
    /// </summary>
    internal void KeepOutOfSearchStrip(PaddockWindow window)
    {
        if (ScreenHelper.ReservedStrip is not { } strip)
            return;

        var pad = window.ScreenBounds;
        var overlaps = pad.Left < strip.Right && pad.Right > strip.Left && pad.Top < strip.Bottom && pad.Bottom > strip.Top;
        if (!overlaps)
            return;

        var below = strip.Top <= ScreenHelper.GetFullWorkArea(underCursor: false).Top;
        window.ViewModel.UpdatePosition(pad.Left, below ? strip.Bottom : strip.Top - window.ActualHeight);
    }

    /// <summary>Moves pads that no longer fit their screen (e.g. the search strip just appeared).</summary>
    internal void FitPadsToScreens()
    {
        ClampAllToMonitors();

        foreach (var window in _windows)
            window.ApplyModelBounds();
    }

    /// <summary>The pads are up: Windows' own desktop icons go, and stay gone while padx runs.</summary>
    internal void DesktopReady()
    {
        // Ready the drop catcher before it is first needed, so the first drag
        // starts as promptly as every other one.
        DesktopDropCatcher.WarmUp();
        UpdateZOrderTimer();
        PinAllToDesktop();
    }

    /// <summary>Pins every visible pad again (they land above anything padx pinned before).</summary>
    internal void PinPads()
    {
        foreach (var window in _windows.Where(w => w.IsVisible))
            window.PinToDesktop();
    }

    /// <summary>Raised whenever the pads are pinned back to desktop level (Win+D, the timer).</summary>
    internal event Action? Pinned;

    // --- Lookup ---

    internal PaddockWindow? FindWindow(string paddockId)
        => _windows.FirstOrDefault(w => w.ViewModel.Id == paddockId);

    /// <summary>The visible paddock under a screen point (DIPs), if any.</summary>
    internal PaddockWindow? FindWindowAt(Point screenPoint)
        => _windows.FirstOrDefault(w => w.IsVisible && w.ScreenBounds.Contains(screenPoint));

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        BinIcon.Dispose();
        _app.PaddockManager.LayoutChanged -= ScheduleDesktopSync;
        _app.PaddockManager.LayoutChanged -= ScheduleSnapshot;
        _app.PaddockManager.PlacementChanged -= ScheduleSnapshot;
        _desktopSyncTimer?.Stop();
        if (_historyTimer.IsEnabled) SaveSnapshot();
        _displayTimer.Stop();
        _recoveryTimer.Stop();
        _zOrderTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _app.ShellHookService.StopWatchingForeground();

        foreach (var window in _windows.ToList())
        {
            window.Close();
        }

        _windows.Clear();
    }

    private PaddockWindow CreateWindow(PaddockModel model, bool show = true)
    {
        model.DisplayKey ??= ScreenHelper.DisplayKey();
        var viewModel = new PaddockViewModel(model, _app.PaddockManager, () => _app.Settings.Settings.Appearance);
        var window = new PaddockWindow(viewModel, _app.ShellHookService);

        viewModel.RemoveRequested += () => RemovePaddock(window);
        viewModel.HideRequested += () => HidePaddock(window);

        _windows.Add(window);

        if (show && ShouldShow(window) && (!_paddocksHidden || viewModel.ExcludeFromQuickHide))
            window.Show();

        return window;
    }

    private void PinAllToDesktop()
    {
        // While padx runs, every desktop item is in a pad — the Desktop pad
        // holds the rest — so Windows' own icons stay hidden (Explorer shows
        // them again after a restart or a refresh).
        _app.ShellHookService.SetDesktopIconsVisible(false);

        foreach (var window in _windows)
        {
            if (window.IsVisible)
                window.PinToDesktop();
        }

        Pinned?.Invoke();
    }

    /// <summary>
    /// Keeps every pad fully on a monitor — the layout is saved in screen
    /// coordinates, so a resolution change or an unplugged display could
    /// otherwise leave one parked off-screen. Only pads that no longer fit
    /// move, each to the nearest free gap; nothing is recreated or resized
    /// unless it is bigger than the screen. When the screen is full, a pad may
    /// end up overlapping another.
    /// </summary>
    private void ClampAllToMonitors()
    {
        SelectDisplayLayout();
        var models = _app.PaddockManager.GetPaddocks();
        if (models.Count == 0)
            return;

        var moved = false;
        var gap = Math.Max(8, _app.Settings.Settings.IntelligentSpacing);

        // Pads that still fit stay exactly where they are, and are what the
        // others must avoid. Hidden pads take no room on screen.
        // A pad keeps its full width when rolled up, so only the height folds.
        static PlacedRect VisibleBounds(PaddockModel pad) => new(pad.X, pad.Y, pad.Width,
            pad.IsRolledUp ? PaddockViewModel.CollapsedHeight : pad.Height);

        static LayoutBounds AreaFor(PlacedRect pad) => ScreenHelper.GetWorkAreaFor(pad.X, pad.Y, pad.Width, pad.Height);

        static bool Fits(PlacedRect pad, LayoutBounds area)
            => pad.X >= area.Left && pad.Y >= area.Top && pad.Right <= area.Right && pad.Bottom <= area.Bottom;

        var misfits = models.Where(p =>
        {
            var bounds = VisibleBounds(p);
            return !Fits(bounds, AreaFor(bounds));
        }).ToList();
        var taken = models
            .Where(p => !p.Hidden && !misfits.Contains(p))
            .Select(VisibleBounds)
            .ToList();

        foreach (var model in misfits)
        {
            var bounds = VisibleBounds(model);
            var area = AreaFor(bounds);

            if (model.IsRolledUp)
            {
                // The bar is the pad's own width; fit it without reducing the saved full-size height.
                model.X = Math.Clamp(bounds.X, area.Left, Math.Max(area.Left, area.Right - bounds.Width));
                model.Y = Math.Clamp(bounds.Y, area.Top, Math.Max(area.Top, area.Bottom - bounds.Height));
            }
            else
            {
                _app.LayoutEngine.ClampToBounds(model, area);
            }

            var desired = VisibleBounds(model);

            if (AutoLayoutPlanner.FindNearestFreeSpot(desired, area, taken, gap) is { } spot)
            {
                model.X = spot.X;
                model.Y = spot.Y;
            }

            // No gap left: it stays clamped, overlapping — better than off screen.
            if (!model.Hidden)
                taken.Add(VisibleBounds(model));

            moved = true;
        }

        if (moved)
        {
            Log.Info($"Screen change: {misfits.Count} pad(s) moved back on screen.");
            _app.PaddockManager.SaveLayout();
        }
    }

    private void SelectDisplayLayout()
    {
        var key = ScreenHelper.DisplayKey();
        var changed = false;
        foreach (var pad in _app.PaddockManager.GetPaddocks())
            changed |= DisplayLayouts.Switch(pad, key);
        if (!changed) return;
        _app.PaddockManager.SaveLayout();
        Log.Info($"Selected display layout: {key}");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _app.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _displayTimer.Stop();
            ScreenHelper.Invalidate();
            // Restore known coordinates immediately, but delay any destructive fitting
            // while a remote client negotiates temporary modes and work areas.
            SelectDisplayLayout();
            foreach (var window in _windows) window.ApplyModelBounds();
            _displayTimer.Start();
        });
    }

    /// <summary>Toggling Windows' transparency effects decides whether glass can blur.</summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
            _app.Dispatcher.InvokeAsync(ApplyAppearance);
    }

    // --- Watching the desktop ---

    /// <summary>Renames seen since the last settle, oldest first: (old path, new path).</summary>
    private readonly List<(string Old, string New)> _renames = new();

    /// <summary>Raised on a watcher thread for every rename; handled once things settle.</summary>
    private void OnDesktopRenamed(string oldPath, string newPath)
    {
        lock (_renames)
            _renames.Add((oldPath, newPath));
    }

    /// <summary>
    /// Something on the desktop changed (raised on a watcher thread, once a
    /// burst has settled). Pads follow renames, the desktop redraws, and pads
    /// let go of items that are gone — checked again a moment later, since a
    /// program saving a file often deletes and recreates it.
    /// </summary>
    private void OnDesktopChanged()
    {
        _app.Dispatcher.InvokeAsync(async () =>
        {
            FollowRenames();
            RefreshAll();
            SyncDesktopPad(announce: true);

            await Task.Delay(800);
            RefreshFromDisk();
            SyncDesktopPad(announce: true);
        });
    }

    /// <summary>
    /// Points pads at the new names of renamed items. A rename chain
    /// (a → b → c) ends where it ends; a rename whose old name is back again
    /// was a program saving (Word renames the file, writes a new one, deletes
    /// the old) — the pad keeps the name it had.
    /// </summary>
    private void FollowRenames()
    {
        List<(string Old, string New)> renames;
        lock (_renames)
        {
            renames = _renames.ToList();
            _renames.Clear();
        }

        foreach (var (old, _) in renames)
        {
            if (IconStore.ItemExists(old))
                continue;

            var current = old;
            for (var step = 0; step < renames.Count; step++)
            {
                var next = renames.FirstOrDefault(r => string.Equals(r.Old, current, StringComparison.OrdinalIgnoreCase));
                if (next.New is null)
                    break;
                current = next.New;
            }

            if (IconStore.ItemExists(current))
            {
                if (_app.PaddockManager.RepointIcon(old, current))
                {
                    // The view model shares the renamed entry but caches its old label.
                    foreach (var window in _windows)
                        window.ViewModel.ForgetIcon(current);
                }

                // A renamed item is no newcomer: the Desktop pad need not announce it.
                _renamedTo.Add(current);
            }
        }
    }

    // --- The Desktop pad ---

    /// <summary>New names from renames, not to be announced as arrivals.</summary>
    private readonly HashSet<string> _renamedTo = new(StringComparer.OrdinalIgnoreCase);

    private DispatcherTimer? _desktopSyncTimer;

    private static bool IsDesktopPad(PaddockWindow window) => window.ViewModel.IsDesktop;

    /// <summary>
    /// Shown unless put away with ×, and — for the Desktop pad — only while it
    /// holds something.
    /// </summary>
    private bool ShouldShow(PaddockWindow window)
        => _app.PaddockManager.GetPaddock(window.ViewModel.Id) is { } model
           && !model.Hidden
           && !(model.IsDesktop && model.Icons.Count == 0);

    /// <summary>There is always one Desktop pad; the first one sits at the top right of the main screen.</summary>
    private void EnsureDesktopPad()
    {
        var manager = _app.PaddockManager;
        if (manager.GetDesktopPad() is not null)
            return;

        var area = ScreenHelper.GetWorkAreas().FirstOrDefault(a => a.Contains(1, 1));
        if (area == default)
            area = ScreenHelper.GetWorkAreas()[0];

        var gap = Math.Max(8, _app.Settings.Settings.IntelligentSpacing);
        var size = DesktopPadSize(4);
        var pad = manager.CreatePaddock(Helpers.Lang.T("Desktop"), area.Right - size.Width - gap, area.Top + gap, size.Width, size.Height);
        pad.IsDesktop = true;
        pad.TitleVisibility = TitleVisibility.Always;
        pad.SortBy = SortField.Manual;
        manager.SaveLayout();
        Log.Info("Desktop pad created.");
    }

    /// <summary>Several pad changes in a row cost one Desktop pad update.</summary>
    private void ScheduleDesktopSync()
    {
        if (!_recoveryTimer.IsEnabled && _app.PaddockManager.GetPaddocks().Any(p => p.MissingIcons is { Count: > 0 }))
            _recoveryTimer.Start();
        if (_desktopSyncTimer is null)
        {
            _desktopSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _desktopSyncTimer.Tick += (_, _) =>
            {
                _desktopSyncTimer.Stop();
                SyncDesktopPad(announce: false);
            };
        }

        _desktopSyncTimer.Stop();
        _desktopSyncTimer.Start();
    }

    /// <summary>
    /// Fills the Desktop pad with every desktop item no other pad holds, in
    /// "sort by item type" order: built-in icons (This PC … Recycle Bin),
    /// folders, then files by type and name. Empty, it goes out of sight.
    /// With <paramref name="announce"/>, newly arrived items (a download, a
    /// new file) bring it back — even after ×, at a size that fits — and blink.
    /// </summary>
    internal void SyncDesktopPad(bool announce, bool preserveBounds = false)
    {
        var manager = _app.PaddockManager;
        if (manager.GetDesktopPad() is not { } model)
            return;

        var system = SystemIconShortcuts.Visible();
        var files = _app.DesktopIconService.GetDesktopItems()
            .Concat(_app.DesktopIconService.GetCommonDesktopItems())
            .OrderBy(p => System.IO.Directory.Exists(p) ? 0 : 1)
            .ThenBy(p => System.IO.Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => System.IO.Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var present = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (manager.RestoreAvailableIcons(present.Contains))
            RefreshAll();
        var candidates = _arrivals.Update(manager, files);

        var loose = system.Concat(files).Where(p => !manager.IsInAnyPad(p)).ToList();

        var wasEmpty = model.Icons.Count == 0;
        var arrived = manager.SetDesktopContents(loose)
            .Where(p => !_renamedTo.Contains(p))
            .ToList();
        _renamedTo.Clear();

        if (candidates.Count > 0 && _app.Settings.Settings.AutoSortEnabled)
            SortArrivals(model, candidates);

        if (FindWindow(model.Id) is not { } window)
            return;

        window.ViewModel.RefreshIcons();

        if (loose.Count == 0)
        {
            window.Hide();
            return;
        }

        if (announce && arrived.Count > 0)
        {
            Log.Info($"Desktop pad: {arrived.Count} new item(s).");

            // Something new on the desktop is never left out of sight.
            if (model.Hidden)
            {
                model.Hidden = false;
                manager.SaveLayout();
            }
        }

        if (!ShouldShow(window) || (_paddocksHidden && !window.ViewModel.ExcludeFromQuickHide))
            return;

        // Coming into view, or more to show: make it fit what it holds.
        if (!_displayTimer.IsEnabled && !preserveBounds && !model.Locked && (wasEmpty || !window.IsVisible || arrived.Count > 0))
            FitDesktopPad(model, window, grow: !wasEmpty && window.IsVisible);

        if (!window.IsVisible)
        {
            window.Show();
            window.PinToDesktop();
        }

        if (announce)
        {
            foreach (var path in arrived.Take(8))
                window.Pad.Spotlight(path, TimeSpan.FromSeconds(3));
        }
    }

    private async void SortArrivals(PaddockModel desktop, List<string> paths)
    {
        var settings = _app.Settings.Settings;
        var rules = settings.AutoSortRules;
        var manager = _app.PaddockManager;
        var entries = desktop.Icons.Where(i => paths.Contains(i.DesktopPath, StringComparer.OrdinalIgnoreCase)).ToList();
        try
        {
            // Let installers finish writing shortcuts before reading their targets.
            await Task.Delay(700);
            if (_disposed || !settings.AutoSortEnabled || manager.GetDesktopPad() != desktop)
                return;
            var pads = RulePreview.Targets(manager);
            var choices = await RulePreview.ScanAsync(paths, rules, pads, settings);
            var matches = choices.Where(c => c.Target != null).Select(c => new RuleMatch(c.File.Path, c.Target!));
            if (_disposed || settings != _app.Settings.Settings || rules != settings.AutoSortRules
                || !settings.AutoSortEnabled || manager.GetDesktopPad() != desktop)
                return;
            var unchanged = entries.Where(desktop.Icons.Contains).Select(i => i.DesktopPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (DesktopRules.Apply(manager, matches.Where(m => unchanged.Contains(m.Path))) > 0)
                RefreshAll();
        }
        catch (Exception ex)
        {
            Log.Error("Could not sort new desktop items.", ex);
        }
    }

    /// <summary>
    /// Sizes the Desktop pad to its icons (no bigger than most of the screen)
    /// where it last was; if that would cover another pad, it moves to the
    /// nearest free space. With <paramref name="grow"/>, it only ever grows —
    /// a size chosen by hand is kept while the icons fit in it.
    /// </summary>
    private void FitDesktopPad(PaddockModel model, PaddockWindow window, bool grow)
    {
        var area = ScreenHelper.GetWorkAreaFor(model);
        var size = DesktopPadSize(model.Icons.Count);
        var width = Math.Min(grow ? Math.Max(model.Width, size.Width) : size.Width, area.Width * 0.9);
        var height = Math.Min(grow ? Math.Max(model.Height, size.Height) : size.Height, area.Height * 0.6);

        var gap = Math.Max(8, _app.Settings.Settings.IntelligentSpacing);
        var x = Math.Clamp(model.X, area.Left, Math.Max(area.Left, area.Right - width));
        var y = Math.Clamp(model.Y, area.Top, Math.Max(area.Top, area.Bottom - height));

        var others = _windows
            .Where(w => w != window && w.IsVisible)
            .Select(w => new PlacedRect(w.Left, w.Top, w.ActualWidth, w.ActualHeight))
            .ToList();

        var wanted = new PlacedRect(x, y, width, height);
        if (others.Any(o => o.Intersects(wanted, 0))
            && AutoLayoutPlanner.FindNearestFreeSpot(wanted, area, others, gap) is { } spot)
        {
            x = spot.X;
            y = spot.Y;
        }

        model.X = x;
        model.Y = y;
        model.Width = width;
        model.Height = height;
        _app.PaddockManager.SaveLayout();
        window.ApplyModelBounds();
    }

    /// <summary>A pad that holds <paramref name="count"/> icons, the Auto Mode way (icons per row).</summary>
    private Size DesktopPadSize(int count)
    {
        var settings = _app.Settings.Settings;
        var metrics = AutoOrganizer.CurrentMetrics(settings.Appearance);
        var measured = AutoLayoutPlanner.Measure(Math.Max(1, count), Math.Max(1, settings.AutoMode.MaxIconsPerRow), metrics);
        return new Size(measured.Width, measured.Height);
    }
}
