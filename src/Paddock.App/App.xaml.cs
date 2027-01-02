using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
using System.Windows;
using Point = System.Windows.Point;
using Paddock.App.Services;
using Paddock.Core.Models;
using Paddock.Core.Services;
using Paddock.Shell;
using static Paddock.App.Helpers.Lang;

namespace Paddock.App;

public partial class App : Application
{
    /// <summary>Per-user name, so Paddock still runs once per session on a shared machine.</summary>
    private const string SingleInstanceMutexName = @"Local\Paddock.SingleInstance";

    /// <summary>
    /// Variables that change what a launched program is rather than how it is
    /// configured: with these set, Electron apps run as Node and never open a
    /// window. Only the host's own process is supposed to have them.
    /// </summary>
    private static readonly string[] HostLaunchVariables =
    [
        "ELECTRON_RUN_AS_NODE",
        "NODE_OPTIONS",
    ];

    /// <summary>Removes <see cref="HostLaunchVariables"/> from this process, so children inherit the clean set.</summary>
    internal static void ScrubHostLaunchEnvironment()
    {
        foreach (var name in HostLaunchVariables)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
                continue;

            try
            {
                Environment.SetEnvironmentVariable(name, null);
                Log.Info($"Removed inherited {name} from padx's environment.");
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not remove inherited {name}: {ex.Message}");
            }
        }
    }

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private HotkeyService? _hotkeys;
    private System.Threading.Mutex? _instanceMutex;
    private Views.SettingsWindow? _settingsWindow;
    private UiWatchdog? _watchdog;

    /// <summary>Smaller than this (DIPs) and a Ctrl + drag is treated as a slip, not a pad.</summary>
    private const double MinDrawnPadSize = 48;

    private DesktopDragService? _desktopDrag;
    private Views.DrawFeedbackWindow? _drawFeedback;
    private Point _drawStart;

    public SettingsService Settings { get; private set; } = null!;
    public PaddockManager PaddockManager { get; private set; } = null!;
    public LayoutEngine LayoutEngine { get; private set; } = null!;
    public DesktopIconService DesktopIconService { get; private set; } = null!;
    public IconStore IconStore { get; private set; } = null!;
    public IconExtractor IconExtractor { get; private set; } = null!;
    public ShellHookService ShellHookService { get; private set; } = null!;
    public StartupManager StartupManager { get; private set; } = null!;

    /// <summary>Owns the live paddock windows.</summary>
    internal PaddockHost? Host { get; private set; }
    internal WindowPins Pins { get; private set; } = null!;
    internal ExitDiagnostics? ExitLog { get; private set; }

    /// <summary>
    /// Moves what older versions put in Desktop\.Paddock back onto the desktop
    /// and points the pads at it there. Does nothing once that is done.
    /// </summary>
    private void ReturnLegacyItems()
    {
        try
        {
            using (Activity.Begin("returning pad items to the desktop"))
                LegacyStoreMigration.Run(PaddockManager, IconStore, SystemIconShortcuts.ReplaceGenerated, SystemIconShortcuts.ByName);
        }
        catch (Exception ex)
        {
            // Pads still find whatever was not moved where it is.
            Log.Error("Returning pad items to the desktop failed.", ex);
        }
    }

    internal AutoOrganizer? AutoOrganizer { get; private set; }

    private readonly MaintenanceRestart _maintenance = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Before anything reads settings or writes the log.
        AppPaths.MoveOldDataFolder();

        // A desktop launcher has to hand programs the environment a desktop
        // icon would. Started from a tool that is itself an Electron/Node
        // process (an IDE, a packaged assistant…), padx inherits variables such
        // as ELECTRON_RUN_AS_NODE=1, which make every Electron app launched
        // from a pad start as a plain Node script and exit before showing a
        // window. Those belong to whatever started padx, not to the programs
        // the user opens from the pads.
        ScrubHostLaunchEnvironment();

        // Elevated helper run: do the file moves and leave. No UI, no mutex.
        if (e.Args.Length == 2 && e.Args[0] == ElevatedMover.Argument)
        {
            Shutdown(ElevatedMover.Execute(e.Args[1]));
            return;
        }

        InstallCrashHandlers();

        // Run by the uninstaller: every icon back on the desktop, no pads, then exit.
        if (e.Args.Length >= 1 && e.Args[0] == "--restore-all")
        {
            RestoreAllAndExit();
            return;
        }

        // Screenshot mode: a throwaway desktop in %TEMP%, rendered to PNG, then exit.
        if (e.Args.Length >= 1 && e.Args[0] == "--screenshots")
        {
            RunShowcase(e.Args.Length > 1 ? e.Args[1] : "screenshots");
            return;
        }

        bool recovered = e.Args is ["--desktop-maintenance", _];
        if (e.Args is ["--desktop" or "--desktop-maintenance", _])
        {
            if (!DesktopLaunch.Accept(e.Args)) { Shutdown(); return; }
        }
        else if (System.IO.Path.GetFileName(Environment.ProcessPath)?.Equals("padx.exe", StringComparison.OrdinalIgnoreCase) == true)
        {
            bool maintenance = e.Args is ["--maintenance", _];
            if (maintenance && !MaintenanceRestart.Consume(e.Args[1])) { Shutdown(); return; }
            bool started = DesktopLaunch.Start(maintenance);
            if (!started && !maintenance)
                MessageBox.Show("无法通过 Windows 任务计划程序独立启动，请检查 Task Scheduler 服务。", "PADX-CN");
            Shutdown(started ? 0 : 1);
            return;
        }

        foreach (string variable in Environment.GetEnvironmentVariables().Keys)
            if (variable.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable(variable, null);
        Environment.CurrentDirectory = System.IO.Path.GetDirectoryName(Environment.ProcessPath!)!;
        _watchdog = new UiWatchdog(Dispatcher);
        Log.Info($"padx starting (v{typeof(App).Assembly.GetName().Version}).");

        if (!ClaimSingleInstance())
        {
            // A second copy would draw a duplicate set of paddocks and fight the
            // first one over settings.json.
            Log.Info("Another instance is already running — exiting.");
            Shutdown();
            return;
        }

        ExitLog = new ExitDiagnostics(Path.Combine(AppPaths.DataFolder, "exit-session.txt"), Log.Info);
        ExitLog.Start(typeof(App).Assembly.GetCustomAttributes(false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ExitLog.ProcessExit(Environment.ExitCode);
        Dispatcher.ShutdownStarted += (_, _) => ExitLog.Record("Dispatcher shutdown started");

        // Services
        Settings = new SettingsService();
        DesktopIconService = new DesktopIconService();
        IconStore = DesktopIconService.CreateIconStore();
        PaddockManager = new PaddockManager(Settings, IconStore);
        LayoutEngine = new LayoutEngine();
        IconExtractor = new IconExtractor();
        ShellHookService = new ShellHookService();
        StartupManager = new StartupManager();

        ApplyTheme(Settings.Settings.GlobalTheme);
        Helpers.Lang.Load(Settings.Settings.Language);
        Helpers.Lang.Install();

        // Sync "start with Windows" with the persisted setting.
        // Off the UI thread: it talks to Task Scheduler, and the pads should not wait for that.
        var startWithWindows = Settings.Settings.StartWithWindows;
        _ = Task.Run(() => StartupManager.SetStartupEnabled(startWithWindows));

        // Save layout when Windows is shutting down or the user logs off
        SessionEnding += (_, args) =>
        {
            ExitLog.Record($"WPF SessionEnding reason={args.ReasonSessionEnding} cancel={args.Cancel}");
            PaddockManager.SaveLayout();
        };

        Pins = new WindowPins(this);
        InitializeTrayIcon();
        Updates.Start();
        _maintenance.Start(recovered);

        // Older versions moved pad items into Desktop\.Paddock; they go back
        // onto the desktop once, and the pads point at them there.
        ReturnLegacyItems();

        // The main screen's ★ default config, if it has one, replaces the last
        // session's layout before any pad is drawn.
        Configs = new ConfigManager(this);
        Configs.MigrateStartupConfig();

        _mainResolution = Helpers.ScreenHelper.MainResolution();
        if (Configs.DefaultFor(_mainResolution) is { } startup)
        {
            Log.Info($"Main screen {_mainResolution}: loading its default config '{startup}'.");
            Configs.Apply(startup);
            ApplyLoadedSettings();
        }

        // …and again whenever the main screen changes resolution (a laptop
        // undocked, a monitor swapped). Display events come in bursts, so wait
        // for them to settle.
        _resolutionCheck = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _resolutionCheck.Tick += (_, _) => { _resolutionCheck.Stop(); OnMainScreenMaybeChanged(); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // Before the pads are placed: an always-visible search box keeps its strip free.
        ApplySearchBox(fitPads: false);

        Host = new PaddockHost(this);
        Host.Pinned += () => _search?.PinToDesktop();
        Host.Pinned += Pins.Repin;
        Host.Start();
        Views.FolderWindow.RestorePins();
        Host.Pinned += Views.FolderWindow.RepinAll;
        AutoOrganizer = new AutoOrganizer(this);

        // Every desktop item is in a pad now (the Desktop pad has the rest):
        // Windows' own icons go while padx runs.
        Host.DesktopReady();

        InitializeHotkeys();
        UpdateDesktopDrawing();

        if (Host.PaddockCount == 0)
            ShowNoPaddocksHint();
    }

    /// <summary>
    /// Headless cleanup for the uninstaller. Runs only when padx itself is not
    /// running (the installer closes it first), so the two never fight over
    /// the files.
    /// </summary>
    private void RestoreAllAndExit()
    {
        try
        {
            if (!ClaimSingleInstance())
            {
                Log.Warn("--restore-all skipped: padx is still running.");
                return;
            }

            Settings = new SettingsService();
            DesktopIconService = new DesktopIconService();
            IconStore = DesktopIconService.CreateIconStore();
            PaddockManager = new PaddockManager(Settings, IconStore);
            Configs = new ConfigManager(this);

            ReturnLegacyItems();
            Configs.RestoreEverything();
            new ShellHookService().SetDesktopIconsVisible(true);
            new StartupManager().SetStartupEnabled(false);
            Log.Info("--restore-all: every icon is back on the desktop.");
        }
        catch (Exception ex)
        {
            Log.Error("--restore-all failed.", ex);
        }
        finally
        {
            Shutdown();
        }
    }

    /// <summary>
    /// Points every service at a fresh temp folder (its own desktop, store and
    /// settings), renders the showcase images, and quits. Nothing real is read
    /// or written — no tray icon, hotkeys, hooks or pad windows either.
    /// </summary>
    private async void RunShowcase(string outputFolder)
    {
        var sandbox = Path.Combine(Path.GetTempPath(), $"padx-showcase-{Guid.NewGuid():N}");
        var desktop = Path.Combine(sandbox, "Desktop");
        Directory.CreateDirectory(desktop);

        try
        {
            Settings = new SettingsService(Path.Combine(sandbox, "settings.json"));
            IconStore = new IconStore(desktop, Path.Combine(desktop, DesktopIconService.StoreFolderName));
            PaddockManager = new PaddockManager(Settings, IconStore);
            IconExtractor = new IconExtractor();
            StartupManager = new StartupManager();
            Configs = new ConfigManager(this);

            await ShowcaseRenderer.RenderAsync(this, desktop, Path.GetFullPath(outputFolder));
        }
        catch (Exception ex)
        {
            Log.Error("Rendering the showcase screenshots failed.", ex);
        }
        finally
        {
            IconExtractor?.Dispose();
            try { Directory.Delete(sandbox, recursive: true); } catch { }
            Shutdown();
        }
    }

    /// <summary>
    /// Takes the single-instance lock, or reports that someone else holds it.
    /// </summary>
    private bool ClaimSingleInstance()
    {
        try
        {
            _instanceMutex = new System.Threading.Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirst);

            if (isFirst)
                return true;

            _instanceMutex.Dispose();
            _instanceMutex = null;
            return false;
        }
        catch (Exception ex)
        {
            // Better to run than to refuse over a lock we could not take.
            Log.Warn($"Could not check for another instance: {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// A tray app has no window to show an error in, so an unhandled exception
    /// would simply make Paddock vanish. Anything that escapes a UI callback is
    /// logged and swallowed — a failed drop or menu click should never take the
    /// whole app (and the user's paddocks) down with it.
    /// </summary>
    private void InstallCrashHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            ExitLog?.Record($"UI exception handled type={args.Exception.GetType().Name}");
            Log.Error("Unhandled exception on the UI thread.", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            ExitLog?.Record($"UnhandledException terminating={args.IsTerminating}");
            if (args.ExceptionObject is Exception exception)
                Log.Error("Unhandled exception (terminating).", exception);
            else
                Log.Error($"Unhandled non-exception fault: {args.ExceptionObject}");

            // padx is going down: give the desktop its own icons back.
            try { ShellHookService?.SetDesktopIconsVisible(true); } catch { }
        };

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };
    }

    /// <summary>
    /// Swaps the active theme dictionary. Called at startup and whenever the
    /// setting changes, so the choice in Settings actually takes effect.
    /// </summary>
    internal void ApplyTheme(string theme)
    {
        var path = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase)
            ? "Resources/Themes/Light.xaml"
            : "Resources/Themes/Dark.xaml";

        var dictionary = new ResourceDictionary { Source = new Uri(path, UriKind.Relative) };

        // Only the theme is swapped; the shared styles stay merged.
        var merged = Resources.MergedDictionaries;
        var current = merged.FirstOrDefault(d => d.Source?.OriginalString.Contains("/Themes/") == true);
        if (current is not null)
            merged.Remove(current);

        merged.Insert(0, dictionary);
    }

    /// <summary>
    /// With no paddocks there is nothing on screen at all, so point the user at
    /// the tray menu rather than leaving them wondering whether it started.
    /// </summary>
    private void ShowNoPaddocksHint()
    {
        _trayIcon?.ShowBalloonTip(
            7000,
            T("padx is running"),
            T("Right-click the tray icon and choose \"New Pad\", then drag an area on the desktop."),
            System.Windows.Forms.ToolTipIcon.Info);
    }

    internal Updater Updates { get; } = new();

    internal void ShowUpdates()
    {
        OpenSettings();
        _settingsWindow?.ShowUpdates();
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Visible = true,
            Text = T("padx — desktop, organized"),
            Icon = CreateTrayIcon(),
        };

        int iconSize = Helpers.TrayMenuIcons.CurrentSize();
        var menu = new System.Windows.Forms.ContextMenuStrip
        {
            ImageScalingSize = new System.Drawing.Size(iconSize, iconSize),
            Renderer = new Helpers.TrayMenuRenderer(),
            Font = new Font("Segoe UI", 9.5f),
            ShowImageMargin = true,
        };
        System.Windows.Forms.ToolStripMenuItem Group(string label, Image? image = null)
        {
            var group = new System.Windows.Forms.ToolStripMenuItem(label, image);
            group.DropDown.Renderer = new Helpers.TrayMenuRenderer();
            menu.Items.Add(group);
            return group;
        }

        menu.Items.Add(T("New Pad"), Helpers.TrayMenuIcons.NewPad(iconSize), (_, _) => CreateNewPaddock());
        menu.Items.Add("固定文件夹…", Helpers.TrayMenuIcons.Folder(iconSize), (_, _) => Views.FolderWindow.Pick());
        var apps = Pins.TrayMenu();
        apps.Image = Helpers.TrayMenuIcons.Application(iconSize);
        apps.DropDown.Renderer = new Helpers.TrayMenuRenderer();
        menu.Items.Add(apps);
        menu.Items.Add("-");
        menu.Items.Add("一键智能整理", Helpers.TrayMenuIcons.AutoOrganize(iconSize), (_, _) => RunAutoOrganize());
        var undoSort = menu.Items.Add(T("Undo last sort"), null, (_, _) => AutoOrganizer?.Undo());
        menu.Items.Add("智能整理设置…", null, (_, _) => { OpenSettings(); _settingsWindow?.ShowRules(); });
        var layout = Group("分区布局", Helpers.TrayMenuIcons.ArrangePads(iconSize));
        layout.DropDownItems.Add(T("Arrange Pads"), null, (_, _) => AutoOrganizer?.ArrangePads());
        layout.DropDownItems.Add("布局历史…", null, (_, _) =>
        {
            if (Host is not null) new Views.HistoryWindow(this).ShowDialog();
        });
        var style = BuildPadStyleMenu(iconSize);
        menu.Items.Add(style);
        var minimal = new System.Windows.Forms.ToolStripMenuItem("极简模式") { CheckOnClick = true };
        minimal.Click += (_, _) =>
        {
            Settings.Settings.Appearance.MinimalChrome = minimal.Checked;
            Settings.Save();
            Host?.ApplyAppearance();
        };
        menu.Opening += (_, _) => minimal.Checked = Settings.Settings.Appearance.MinimalChrome;
        style.DropDownItems.Add("-");
        style.DropDownItems.Add(minimal);
        var lockAll = new System.Windows.Forms.ToolStripMenuItem("锁定全部分区");
        menu.Opening += (_, _) => lockAll.Text = Host?.Windows.All(w => w.ViewModel.IsLocked) == true
            ? "解锁全部分区" : "锁定全部分区";
        lockAll.Click += (_, _) =>
        {
            if (Host is not { } host) return;
            bool value = !host.Windows.All(w => w.ViewModel.IsLocked);
            using var batch = PaddockManager.DeferSave();
            foreach (var window in host.Windows) window.ViewModel.IsLocked = value;
        };
        layout.DropDownItems.Add(lockAll);
        layout.DropDownItems.Add(BuildConfigMenu(iconSize));

        // Only there when something is hidden, and says how many.
        var showHidden = new System.Windows.Forms.ToolStripMenuItem(T("Show Hidden Pads"), Helpers.TrayMenuIcons.ShowHidden(iconSize));
        showHidden.Click += (_, _) => ShowHiddenPads();
        layout.DropDownItems.Add(showHidden);
        menu.Opening += (_, _) =>
        {
            var hidden = Host?.HiddenPadCount ?? 0;
            undoSort.Enabled = DesktopRules.UndoCount(PaddockManager) > 0;
            showHidden.Visible = hidden > 0;
            showHidden.Text = F("Show Hidden Pads ({0})", hidden);
        };
        menu.Items.Add("-");
        var update = menu.Items.Add("检查更新…", null, (_, _) => ShowUpdates());
        Updates.Changed += () => update.Text = Updates.Available ? $"更新到 v{Updates.Latest!.Version}…" : "检查更新…";
        Updates.Notify += message => _trayIcon?.ShowBalloonTip(5000, "PADX-CN", message + "，请在托盘菜单中查看。", System.Windows.Forms.ToolTipIcon.Info);
        menu.Items.Add(T("Settings"), Helpers.TrayMenuIcons.Settings(iconSize), (_, _) => OpenSettings());
        foreach (var item in menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>())
            item.Padding = new System.Windows.Forms.Padding(3, 5, 10, 5);
        menu.Items.Add(T("Exit"), Helpers.TrayMenuIcons.Exit(iconSize), (_, _) => ExitApplication());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
                OpenSettings();
        };
    }

    /// <summary>Config ▸ Save, Load (opens the configs window), folder, Reset.</summary>
    private System.Windows.Forms.ToolStripMenuItem BuildConfigMenu(int iconSize)
    {
        var config = new System.Windows.Forms.ToolStripMenuItem(T("Config"), Helpers.TrayMenuIcons.Config(iconSize));

        config.DropDownItems.Add(T("Configs... (save, load, defaults)"), null, (_, _) => OpenConfigs());
        config.DropDownItems.Add("-");
        config.DropDownItems.Add(T("Open Configs Folder"), null, (_, _) => OpenFolder(AppPaths.ConfigsFolder));
        config.DropDownItems.Add("-");
        config.DropDownItems.Add(T("Reset Config - Delete All Pads"), null, (_, _) => RestoreAllIcons());

        // The submenu gets the same look as the main menu.
        config.DropDown.Renderer = new Helpers.TrayMenuRenderer();
        return config;
    }

    /// <summary>Pad Style ▸ Custom / One Color / Glass — ticked to show the current one.</summary>
    private System.Windows.Forms.ToolStripMenuItem BuildPadStyleMenu(int iconSize)
    {
        var style = new System.Windows.Forms.ToolStripMenuItem(T("Pad Style"), Helpers.TrayMenuIcons.PadStyle(iconSize));
        var options = new (string Text, PadStyleMode Mode)[]
        {
            ("Custom (each pad its own color)", PadStyleMode.Custom),
            ("One Color (all pads the default color)", PadStyleMode.Color),
            ("Glass (all pads)", PadStyleMode.Glass),
        };

        foreach (var (text, mode) in options)
        {
            var item = new System.Windows.Forms.ToolStripMenuItem(T(text)) { Tag = mode };
            item.Click += (_, _) => SetPadStyle(mode);
            style.DropDownItems.Add(item);
        }

        style.DropDownOpening += (_, _) =>
        {
            foreach (var item in style.DropDownItems.OfType<System.Windows.Forms.ToolStripMenuItem>())
                if (item.Tag is PadStyleMode mode) item.Checked = mode == Settings.Settings.Appearance.PadStyle;
        };

        style.DropDown.Renderer = new Helpers.TrayMenuRenderer();
        return style;
    }

    private Views.ConfigsWindow? _configsWindow;

    /// <summary>Shows the config manager, or brings the open one to the front.</summary>
    internal void OpenConfigs()
    {
        if (_configsWindow is null)
        {
            _configsWindow = new Views.ConfigsWindow();
            _configsWindow.Closed += (_, _) => _configsWindow = null;
            _configsWindow.Show();
        }

        _configsWindow.Activate();
    }

    internal ConfigManager Configs { get; private set; } = null!;

    /// <summary>
    /// Loads a config. Returns how many saved items were missing, or null if it
    /// could not be read (or was cancelled). <paramref name="quiet"/> leaves the
    /// reporting to the caller (the config manager shows it in its status line).
    /// </summary>
    internal int? LoadConfig(string name, bool confirm = true, bool quiet = false)
    {
        if (Host is null)
            return null;

        if (confirm && !Views.DigitalDialog.Confirm("Load config",
                F("Load \"{0}\"? Your pads and settings are replaced by the saved ones; " +
                "items are moved back into the pads they were saved in.", name), "LOAD"))
        {
            return null;
        }

        _settingsWindow?.Close();

        int? missing;
        Host.CloseAllWindows();
        using (Activity.Begin($"loading config '{name}'"))
            missing = Configs.Apply(name);
        ApplyLoadedSettings();
        Host.OpenAllWindows();

        if (!quiet && missing is null)
            Views.DigitalDialog.Inform("Load config", F("\"{0}\" could not be read.", name));
        else if (!quiet && missing > 0)
            Views.DigitalDialog.Inform("Load config", F("Loaded. {0} saved item(s) are no longer on this PC and were skipped.", missing));

        return missing;
    }

    /// <summary>Re-applies everything that reads settings once (hotkeys, Ctrl+drag, startup entry).</summary>
    private void ApplyLoadedSettings()
    {
        RegisterHotkeys();
        UpdateDesktopDrawing();
        ApplySearchBox(fitPads: true);
        StartupManager.SetStartupEnabled(Settings.Settings.StartWithWindows);
    }

    private Views.SearchWindow? _search;
    private string? _searchShape;

    /// <summary>
    /// Sets the desktop search up as the settings say: an always-visible box at
    /// the top or bottom of the main screen (its strip kept free of pads), or
    /// a popup made when the shortcut is first pressed.
    /// </summary>
    internal void ApplySearchBox(bool fitPads)
    {
        var settings = Settings.Settings;
        string? dock = !settings.SearchBoxAlwaysVisible ? null
            : string.Equals(settings.SearchBoxPosition, "bottom", StringComparison.OrdinalIgnoreCase) ? "bottom" : "top";

        Helpers.ScreenHelper.ReserveMainScreenStrip(
            dock == "top" ? Views.SearchWindow.StripHeight : 0,
            dock == "bottom" ? Views.SearchWindow.StripHeight : 0);

        // Where it lives and glass-or-colour need a new window; the colour does not.
        var glass = string.Equals(settings.SearchBoxStyle, "glass", StringComparison.OrdinalIgnoreCase);
        var shape = $"{dock}|{glass}";

        if (shape != _searchShape)
        {
            _search?.Close();
            _search = null;
            _searchShape = shape;

            if (dock is not null)
            {
                _search = new Views.SearchWindow(dock, glass);
                _search.ShowDocked();
            }
        }

        _search?.ApplyLook();

        if (fitPads)
            Host?.FitPadsToScreens();
    }

    /// <summary>The search shortcut: opens the popup, or brings the docked box forward.</summary>
    private void OpenSearch()
    {
        _search ??= new Views.SearchWindow(dockedAt: null,
            glass: string.Equals(Settings.Settings.SearchBoxStyle, "glass", StringComparison.OrdinalIgnoreCase));
        _search.Summon();
    }

    private void InitializeHotkeys()
    {
        _hotkeys = new HotkeyService();
        RegisterHotkeys();
    }

    /// <summary>
    /// (Re)registers every global shortcut from settings. Pads live behind other
    /// windows, so these are the way to reach Paddock from anywhere. Returns the
    /// shortcuts that could not be registered (typically: another app owns them).
    /// </summary>
    internal IReadOnlyList<string> RegisterHotkeys()
    {
        var failed = new List<string>();
        if (_hotkeys is null)
            return failed;

        _hotkeys.UnregisterAll();
        _search?.RefreshHint();

        var settings = Settings.Settings;
        var bindings = new List<(string Hotkey, Action Action)>
        {
            (settings.NewPadHotkey, CreateNewPaddock),
            (settings.RollUpAllHotkey, () => Host?.ToggleRollUpAll()),
            (settings.ShowHiddenHotkey, ShowHiddenPads),
            (settings.SettingsHotkey, OpenSettings),
            (settings.SearchHotkey, OpenSearch),
            (settings.PinAppHotkey, Pins.ToggleForeground),
        };

        if (settings.QuickHideEnabled)
            bindings.Insert(0, (settings.QuickHideHotkey, TogglePaddocks));

        foreach (var (hotkey, action) in bindings)
        {
            if (string.IsNullOrWhiteSpace(hotkey))
                continue;

            if (!_hotkeys.Register(hotkey, action))
                failed.Add(hotkey);
        }

        return failed;
    }

    /// <summary>Releases all shortcuts while one is being recorded in Settings.</summary>
    internal void SuspendHotkeys() => _hotkeys?.UnregisterAll();

    internal void ResumeHotkeys() => RegisterHotkeys();

    /// <summary>Starts or stops the Ctrl + drag gesture to match the setting.</summary>
    internal void UpdateDesktopDrawing()
    {
        if (Settings.Settings.CtrlDragCreatesPad)
        {
            if (_desktopDrag is not null)
                return;

            _desktopDrag = new DesktopDragService();
            _desktopDrag.DrawStarted += (x, y) => Dispatcher.InvokeAsync(() => BeginDesktopDraw(x, y));
            _desktopDrag.DrawMoved += (x, y) => Dispatcher.InvokeAsync(() => UpdateDesktopDraw(x, y));
            _desktopDrag.DrawCompleted += (x1, y1, x2, y2) => Dispatcher.InvokeAsync(() => CompleteDesktopDraw(x2, y2));
            _desktopDrag.DrawCancelled += () => Dispatcher.InvokeAsync(EndDesktopDraw);
            _desktopDrag.Start();
        }
        else
        {
            _desktopDrag?.Dispose();
            _desktopDrag = null;
            EndDesktopDraw();
        }
    }

    private static Point ToDips(int x, int y)
    {
        var scale = Helpers.ScreenHelper.DipScale;
        return new Point(x / scale, y / scale);
    }

    private void BeginDesktopDraw(int x, int y)
    {
        EndDesktopDraw();
        _drawStart = ToDips(x, y);
        _drawFeedback = new Views.DrawFeedbackWindow(Settings.Settings.Appearance.CornerRadius);
        _drawFeedback.Span(_drawStart, _drawStart);
        _drawFeedback.Show();
    }

    private void UpdateDesktopDraw(int x, int y) => _drawFeedback?.Span(_drawStart, ToDips(x, y));

    /// <summary>Turns the drawn rectangle into a pad, unless it was too small to mean one.</summary>
    private void CompleteDesktopDraw(int x, int y)
    {
        if (_drawFeedback is null)
            return;

        var area = new Rect(_drawStart, ToDips(x, y));
        EndDesktopDraw();

        if (area.Width >= MinDrawnPadSize && area.Height >= MinDrawnPadSize)
            Host?.CreatePaddock(area);
    }

    private void EndDesktopDraw()
    {
        _drawFeedback?.Close();
        _drawFeedback = null;
    }

    private void CreateNewPaddock() => Host?.CreatePaddockInteractive();

    private string _mainResolution = string.Empty;
    private System.Windows.Threading.DispatcherTimer? _resolutionCheck;

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.InvokeAsync(() => { _resolutionCheck?.Stop(); _resolutionCheck?.Start(); });

    /// <summary>
    /// The main screen now has a different resolution: load the ★ default made
    /// for it. Without one, nothing is loaded — the pads that no longer fit
    /// have already been moved to free space by the host.
    /// </summary>
    private void OnMainScreenMaybeChanged()
    {
        var resolution = Helpers.ScreenHelper.MainResolution();
        if (resolution == _mainResolution)
            return;

        Log.Info($"Main screen changed: {_mainResolution} → {resolution}.");
        _mainResolution = resolution;

        if (Configs.DefaultFor(resolution) is not { } name)
            return;

        LoadConfig(name, confirm: false);
        _trayIcon?.ShowBalloonTip(4000, "padx",
            F("Screen is now {0} — loaded its default config \"{1}\".", ConfigStore.Display(resolution), name),
            System.Windows.Forms.ToolTipIcon.Info);
    }

    /// <summary>Switches every pad between their own colours, one colour, or glass.</summary>
    internal void SetPadStyle(PadStyleMode mode)
    {
        Settings.Settings.Appearance.PadStyle = mode;
        Settings.Save();
        Host?.ApplyAppearance();
        _settingsWindow?.RefreshFromSettings();
    }

    /// <summary>Menu and hotkey: bring back pads hidden with ×. Does nothing when none are hidden.</summary>
    private void ShowHiddenPads() => Host?.ShowHiddenPads();

    internal async void RunAutoOrganize()
    {
        if (AutoOrganizer is { } organizer)
            Views.DigitalDialog.Inform("Auto Organize", await organizer.RunAsync());
    }

    private void TogglePaddocks() => Host?.ToggleQuickHide();

    internal void RestoreAllIcons()
    {
        if (Host is null)
            return;

        if (!Views.DigitalDialog.Confirm("Restore all icons",
                "Every pad is removed. Their items never left the desktop, so they all show on it again.",
                "RESTORE"))
        {
            return;
        }

        int restored;
        using (Activity.Begin("restoring all icons to the desktop"))
            restored = Host.RestoreAllIconsToDesktop();

        Views.DigitalDialog.Inform("Restore all icons",
            restored == 0
                ? "There was nothing to restore."
                : F("{0} item(s) are on the desktop again.", restored));
    }

    /// <summary>Shows the settings window, or brings the open one to the front.</summary>
    private void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new Views.SettingsWindow();
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;

        _settingsWindow.Activate();
    }

    /// <summary>Opens the folder holding settings.json and paddock.log.</summary>
    internal static void OpenSettingsFolder() => OpenFolder(AppPaths.DataFolder);

    private static void OpenFolder(string folder)
    {
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open '{folder}'.", ex);
        }
    }

    private Views.AboutWindow? _aboutWindow;

    internal void ShowAbout()
    {
        if (_aboutWindow is null)
        {
            _aboutWindow = new Views.AboutWindow();
            _aboutWindow.Closed += (_, _) => _aboutWindow = null;
            _aboutWindow.Show();
        }

        _aboutWindow.Activate();
    }

    /// <summary>
    /// Starts a fresh padx and quits this one (to switch language). The
    /// single-instance lock is let go first so the new one can take it.
    /// </summary>
    internal void Restart()
    {
        ExitLog?.Request("settings-restart");
        PaddockManager.SaveLayout();

        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Could not restart padx.", ex);
        }

        Shutdown();
    }

    private void ExitApplication()
    {
        ExitLog?.Request("tray-exit");
        PaddockManager.SaveLayout();
        Shutdown();
    }

    /// <summary>
    /// Generates a 32x32 tray icon at runtime — a stylised fence/paddock glyph
    /// so the app is recognisable in the system tray without shipping a separate .ico.
    /// </summary>
    private static Icon CreateTrayIcon()
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Rounded-rect background (#0A84FF accent blue)
        using var bgBrush = new SolidBrush(Color.FromArgb(10, 132, 255));
        using var bgPath = RoundedRect(new Rectangle(0, 0, size, size), 7);
        g.FillPath(bgBrush, bgPath);

        // Draw three vertical fence posts
        using var postPen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        int[] postXs = [9, 16, 23];
        foreach (int px in postXs)
        {
            g.DrawLine(postPen, px, 8, px, 24);
        }

        // Draw two horizontal rails
        using var railPen = new Pen(Color.FromArgb(200, 255, 255, 255), 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(railPen, 6, 13, 26, 13);
        g.DrawLine(railPen, 6, 19, 26, 19);

        // The HICON behind this is owned by the process for its whole lifetime.
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ExitLog?.BeginExit(e.ApplicationExitCode);
        _maintenance.Finish(ExitLog?.MaintenanceConfirmed == true);
        Pins?.Dispose();
        PaddockManager?.SaveLayout();

        // Without padx the desktop is Windows' again: its icons come back,
        // every file right where it always was.
        if (Host is not null)
            ShellHookService.SetDesktopIconsVisible(true);

        _hotkeys?.Dispose();
        _search?.Close();
        _desktopDrag?.Dispose();
        Updates.Stop();
        _watchdog?.Dispose();
        Host?.Dispose();
        DesktopIconService?.Dispose();
        IconExtractor?.Dispose();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        base.OnExit(e);
        ExitLog?.Complete(e.ApplicationExitCode);
        Log.Info($"padx exited. pid={Environment.ProcessId} main={ExitLog is not null}");
        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }
    }
}
