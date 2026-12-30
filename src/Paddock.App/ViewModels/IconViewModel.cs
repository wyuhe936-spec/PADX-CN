using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Paddock.App.Services;
using Paddock.Core.Models;
using Paddock.Core.Services;
using Paddock.Shell;

namespace Paddock.App.ViewModels;

public class IconViewModel : INotifyPropertyChanged
{
    private readonly IconEntry _entry;
    private ImageSource? _iconImage;
    private readonly RecycleBinIcon? _bin;

    public IconViewModel(IconEntry entry)
        : this(entry, ((App)Application.Current).IconExtractor)
    {
    }

    public IconViewModel(IconEntry entry, IconExtractor iconExtractor)
    {
        _entry = entry;

        // Computed once: bindings re-evaluate these, and working out whether the
        // item is a folder costs a filesystem call each time.
        DisplayName = Directory.Exists(entry.DesktopPath)
            ? Path.GetFileName(entry.DesktopPath)
            : Path.GetFileNameWithoutExtension(entry.DesktopPath);

        ToolTipText = $"{Path.GetFileName(entry.DesktopPath)}\n{entry.DesktopPath}";
        ListName = Path.GetExtension(entry.DesktopPath).ToLowerInvariant() is ".lnk" or ".url" or ".website"
            ? DisplayName : Path.GetFileName(entry.DesktopPath);

        if (Application.Current is App { Host: { } host } && SystemIconShortcuts.IsRecycleBin(entry.DesktopPath))
        {
            _bin = host.BinIcon;
            PropertyChangedEventManager.AddHandler(_bin, BinChanged, nameof(RecycleBinIcon.Image));
            _bin.Start();
            if (_bin.Image != null) return;
        }
        BeginLoadIcon(iconExtractor);
    }

    /// <summary>
    /// Label shown under the icon. Extensions are dropped the way the desktop
    /// does it, but a folder called "My.Stuff" keeps its whole name.
    /// </summary>
    public string DisplayName { get; }
    public string ListName { get; }

    public string FullPath => _entry.DesktopPath;

    /// <summary>Tooltip: the real file name, plus where it actually lives.</summary>
    public string ToolTipText { get; }

    /// <summary>True when Paddock moved this item off the desktop.</summary>
    public bool IsManaged => _entry.Managed;

    /// <summary>
    /// The item's icon. Filled in asynchronously — a paddock draws immediately
    /// and its icons appear as the shell hands them over.
    /// </summary>
    public ImageSource? IconImage => _bin?.Image ?? _iconImage;

    private void BinChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(IconImage));

    private bool _isSpotlit;
    private bool _isSelected;
    private bool _hasKeyboardCursor;
    private bool _isRenaming;
    private string _renameText = string.Empty;

    /// <summary>
    /// True while the label under this icon is being edited in place — the
    /// cell swaps its label for a text box, the way the Windows desktop does.
    /// </summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            if (_isRenaming == value)
                return;

            _isRenaming = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The text being edited while <see cref="IsRenaming"/> is true.</summary>
    public string RenameText
    {
        get => _renameText;
        set
        {
            if (_renameText == value)
                return;

            _renameText = value;
            OnPropertyChanged();
        }
    }

    public bool HasKeyboardCursor
    {
        get => _hasKeyboardCursor;
        set
        {
            if (_hasKeyboardCursor == value)
                return;

            _hasKeyboardCursor = value;
            OnPropertyChanged();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Highlighted for a moment, after the desktop search pointed at it.</summary>
    public bool IsSpotlit
    {
        get => _isSpotlit;
        set
        {
            if (_isSpotlit == value)
                return;

            _isSpotlit = value;
            OnPropertyChanged();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [System.Runtime.InteropServices.StructLayout(
        System.Runtime.InteropServices.LayoutKind.Sequential,
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint UsageCount;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint ThreadCount;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;

        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const uint Th32CsSnapProcess = 0x00000002;
    private const int AsfwAny = -1;
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint GwOwner = 4;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const long WsSysMenu = 0x00080000;
    private const long WsThickFrame = 0x00040000;

    public void Launch(string via = "")
    {
        var path = _entry.DesktopPath;
        try
        {
            // Shortcuts and single-instance apps are usually started through the
            // shell's broker (or hand off to an already running instance), so the
            // new window does not inherit our foreground rights and Windows can
            // open it behind everything. While the pad has the user's click, let
            // the program that is launched take the foreground itself.
            AllowSetForegroundWindow(AsfwAny);

            var isShortcut = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                             || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

            var program = isShortcut ? ShortcutReader.ReadElectronLaunch(path) : null;
            var started = StartItem(path, isShortcut, program, out var direct);

            Log.Info($"Open '{path}'{(via.Length > 0 ? $" ({via})" : "")}: " +
                     (started is null ? "handed to the shell." : $"pid {started.Id}{(direct ? ", clean Electron launch" : "")}."));

            // A shortcut to a program that is already running starts a second
            // copy, which normally hands over to the first one and quits. Many
            // programs then leave their window where it was (often behind other
            // windows, or hidden in the tray), so the double-click looks as if
            // nothing happened. Watch the new process: if it quits without ever
            // showing a window of its own, bring the copy that is already
            // running to the front.
            var exe = started is not null && isShortcut ? program?.Executable ?? ShortcutReader.ExecutableTarget(path) : null;
            if (started is not null && exe is not null && !IsExplorer(exe))
                _ = ActivateRunningCopyAsync(started, exe, Path.GetFileName(path));
            else
                started?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to launch '{path}'.", ex);
        }
    }

    private static Process? StartItem(string path, bool isShortcut, ShortcutReader.ProgramLaunch? program, out bool direct)
    {
        direct = false;
        if (program is not null)
        {
            try
            {
                var process = Process.Start(CleanElectronStartInfo(program));
                direct = true;
                return process;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 740)
            {
                // Let Explorer present the application's normal elevation prompt.
            }
        }

        return Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
            WorkingDirectory = isShortcut ? string.Empty : (Path.GetDirectoryName(path) ?? string.Empty),
        });
    }

    private static ProcessStartInfo CleanElectronStartInfo(ShortcutReader.ProgramLaunch program)
    {
        var start = new ProcessStartInfo(program.Executable)
        {
            Arguments = program.Arguments,
            WorkingDirectory = program.WorkingDirectory,
            UseShellExecute = false,
        };
        start.Environment.Remove("ELECTRON_RUN_AS_NODE");
        start.Environment.Remove("NODE_OPTIONS");
        return start;
    }

    /// <summary>Explorer is the shell itself; a second copy is not "the same app" in the usual sense.</summary>
    private static bool IsExplorer(string exePath)
        => string.Equals(Path.GetFileName(exePath), "explorer.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Waits for the copy that was just started. A normal launch opens a window
    /// of its own and keeps running, and is left alone. A second copy of an
    /// already-running program quits without a window: the window of the copy
    /// that is running is restored and brought to the foreground, as if its
    /// taskbar button had been clicked.
    ///
    /// A running copy must match the shortcut target or the exact executable of
    /// a real child observed during startup.
    /// </summary>
    private static async Task ActivateRunningCopyAsync(Process started, string exePath, string displayName)
    {
        try
        {
            int startedId;
            try
            {
                startedId = started.Id;
            }
            catch (Exception)
            {
                return;
            }

            var executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { exePath };
            var installDirectory = Path.GetDirectoryName(exePath);
            var launched = new HashSet<uint> { (uint)startedId };

            // Watch the new process and anything it starts for a few seconds.
            var deadline = Environment.TickCount64 + 4000;
            var handOff = false;
            while (Environment.TickCount64 < deadline)
            {
                await Task.Delay(150);
                CollectStarted(launched, executables, installDirectory);

                if (launched.Any(id => HasVisibleWindow((int)id)))
                    return; // a window of its own appeared: a normal launch

                bool exited;
                try
                {
                    exited = started.HasExited;
                }
                catch (Exception)
                {
                    exited = true;
                }

                if (exited)
                {
                    handOff = true;
                    break;
                }
            }

            if (!handOff)
                return; // still running without a window (a tray program, or slow to start): leave it be

            // Nothing new on screen. Look for the copy that was already running.
            if (FocusRunningCopy(executables, launched, displayName))
                return;

            var exitCode = started.HasExited ? $"0x{started.ExitCode:X8}" : "unknown";
            Log.Info($"Open '{displayName}' ({exePath}): exited with {exitCode} before opening a window, and no running copy was found.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not bring the running copy of '{exePath}' to the front: {ex.Message}");
        }
        finally
        {
            started.Dispose();
        }
    }

    private static bool FocusRunningCopy(
        HashSet<string> executables,
        HashSet<uint> launched,
        string displayName)
    {
        foreach (var exe in executables)
        {
            Process[] running;
            try
            {
                running = System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var candidate in running)
            {
                using (candidate)
                {
                    if (launched.Contains((uint)candidate.Id))
                        continue;
                    if (!string.Equals(TryGetProcessExecutable(candidate.Id), exe, StringComparison.OrdinalIgnoreCase))
                        continue;

                    // A visible main window first; failing that, one hidden in
                    // the notification area (closed with its × but still running).
                    var window = FindMainWindow((uint)candidate.Id);
                    var hidden = false;
                    if (window == IntPtr.Zero)
                    {
                        window = FindMainWindow((uint)candidate.Id, includeHidden: true);
                        hidden = window != IntPtr.Zero;
                    }

                    if (window == IntPtr.Zero)
                        continue;

                    if (hidden)
                        ShowWindowAsync(window, SwShow);
                    else if (IsIconic(window))
                        ShowWindowAsync(window, SwRestore);
                    else
                        ShowWindowAsync(window, SwShow);

                    if (!SetForegroundWindow(window))
                        SwitchToThisWindow(window, true);

                    Log.Info($"Open '{displayName}': already running as pid {candidate.Id} ({candidate.ProcessName}), " +
                             (hidden ? "window shown from the tray and brought to the front." : "window brought to the front."));
                    return true;
                }
            }
        }

        return false;
    }

    private static bool DirectoriesRelated(string a, string b)
    {
        var first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a));
        var second = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b));
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
               || first.StartsWith(second + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || second.StartsWith(first + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasVisibleWindow(int processId)
        => FindMainWindow((uint)processId) != IntPtr.Zero;

    /// <summary>Adds every process that the launch started (children, grandchildren…) to the search.</summary>
    private static void CollectStarted(HashSet<uint> launched, HashSet<string> executables, string? installDirectory)
    {
        var snapshot = SnapshotProcesses();
        if (snapshot.Count == 0)
            return;

        var added = true;
        while (added)
        {
            added = false;
            foreach (var (id, parent) in snapshot)
            {
                if (launched.Contains(id) || !launched.Contains(parent))
                    continue;

                launched.Add(id);
                added = true;

                var path = TryGetProcessExecutable((int)id);
                if (path is not null && installDirectory is not null &&
                    Path.GetDirectoryName(path) is { } directory && DirectoriesRelated(installDirectory, directory))
                    executables.Add(path);
            }
        }
    }

    private static string? TryGetProcessExecutable(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.MainModule?.FileName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<(uint Id, uint Parent)> SnapshotProcesses()
    {
        var list = new List<(uint Id, uint Parent)>();
        var snapshot = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            return list;

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<ProcessEntry32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    list.Add((entry.ProcessId, entry.ParentProcessId));
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return list;
    }

    /// <summary>
    /// The top-level window a program uses as its main one: visible, not a tool
    /// window, and preferably without an owner (owned windows are dialogs,
    /// popups or panels). A program whose visible windows are all owned — a
    /// WPF window with "Show in taskbar" turned off gets a hidden owner, for
    /// instance — falls back to its titled owned window.
    /// With <paramref name="includeHidden"/>, a program that has no visible
    /// window gets its hidden main window instead: one that was closed with its
    /// × and lives on in the notification area, for example.
    /// </summary>
    private static IntPtr FindMainWindow(uint processId, bool includeHidden = false)
    {
        var unowned = IntPtr.Zero;
        var owned = IntPtr.Zero;
        var hiddenUnowned = IntPtr.Zero;
        var hiddenOwned = IntPtr.Zero;

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != processId)
                return true;

            if (((long)GetWindowLongPtr(hwnd, GwlExStyle) & WsExToolWindow) != 0)
                return true;

            var hasOwner = GetWindow(hwnd, GwOwner) != IntPtr.Zero;

            if (!IsWindowVisible(hwnd))
            {
                // Hidden helpers are everywhere — notification sinks, IME
                // windows, WPF's own "Hidden Window" — and nearly all of them
                // are bare popups. A window the user could have had on screen
                // carries a frame: a system menu or a sizing border.
                if (includeHidden
                    && GetWindowTextLength(hwnd) > 0
                    && (((long)GetWindowLongPtr(hwnd, GwlStyle) & (WsSysMenu | WsThickFrame)) != 0))
                {
                    if (hasOwner && hiddenOwned == IntPtr.Zero)
                        hiddenOwned = hwnd;
                    else if (!hasOwner && hiddenUnowned == IntPtr.Zero)
                        hiddenUnowned = hwnd;
                }

                return true;
            }

            if (!hasOwner)
            {
                unowned = hwnd;
                return false;
            }

            if (owned == IntPtr.Zero && GetWindowTextLength(hwnd) > 0)
                owned = hwnd;

            return true;
        }, IntPtr.Zero);

        if (unowned != IntPtr.Zero)
            return unowned;
        if (owned != IntPtr.Zero)
            return owned;
        return hiddenOwned != IntPtr.Zero ? hiddenOwned : hiddenUnowned;
    }

    private void BeginLoadIcon(IconExtractor iconExtractor)
    {
        // Already known: use it straight away so nothing flickers on a refresh.
        if (iconExtractor.TryGetCached(_entry.DesktopPath, out var cached))
        {
            _iconImage = cached;
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;

        iconExtractor.RequestIcon(_entry.DesktopPath, icon =>
        {
            if (icon is null)
                return;

            // No dispatcher, or one that is already going away at shutdown:
            // set the field directly rather than throwing on a worker thread.
            if (dispatcher is null || dispatcher.HasShutdownStarted)
            {
                _iconImage = icon;
                return;
            }

            dispatcher.InvokeAsync(() =>
            {
                _iconImage = icon;
                OnPropertyChanged(nameof(IconImage));
            });
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
