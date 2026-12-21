using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Paddock.App.ViewModels;
using Paddock.App.Views;
using Paddock.Core.Services;
using Paddock.Shell;
using Forms = System.Windows.Forms;
using static Paddock.App.Helpers.Lang;

namespace Paddock.App.Services;

internal sealed class WindowPins : IDisposable
{
    private readonly App _app;
    private readonly Dictionary<nint,AppPinBar> _bars = [];
    private readonly HashSet<string> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private bool _disposed;

    public WindowPins(App app)
    {
        _app = app;
        app.ShellHookService.IsPinnedApplication = _bars.ContainsKey;
        _timer.Tick += (_,_) =>
        {
            foreach (var bar in _bars.Values.ToArray())
            {
                if (!bar.Target.Alive || !bar.Target.Visible) bar.Close();
                else bar.Sync();
            }
        };
    }

    public void Repin()
    {
        foreach (var bar in _bars.Values.ToArray()) bar.Repin();
    }

    public void ToggleForeground()
    {
        var h = AppTarget.GetForegroundWindow();
        if (_bars.Values.FirstOrDefault(b => b.Handle == h || b.Target.Handle == h) is { } pinned) pinned.Close();
        else if (AppTarget.Inspect(h) is { } window) Toggle(window);
        else DigitalDialog.Inform("Pin application window","Select a normal application window.");
    }

    private async void Toggle(AppTarget target)
    {
        var h = target.Handle;
        if (!target.Alive || _disposed) return;
        if (_bars.TryGetValue(h, out var existing)) { existing.Close(); return; }
        if (target.Capture() is not { } original) return;
        try
        {
            if (target.Minimized || target.Maximized)
            {
                if (!target.Show(false)) throw new InvalidOperationException();
                for (int i=0; i<25 && (target.Minimized || target.Maximized); i++)
                    await Task.Delay(50);
                await Task.Delay(180);
            }
            if (_disposed || _bars.ContainsKey(h)) return;
            if (!target.Visible || target.Minimized || target.Maximized || target.Bounds() is not { } bounds)
                throw new InvalidOperationException();
            if (!_bars.Values.Any(b => b.Target.Matches(target.Executable)) &&
                _app.Settings.Settings.AppWindowPositions.TryGetValue(target.Executable.ToUpperInvariant(), out var saved))
                bounds = saved;
            var bar = new AppPinBar(_app,target,original,bounds,() =>
            {
                _bars.Remove(h);
                if (_bars.Count == 0) _timer.Stop();
                _app.Settings.Save();
            });
            _bars.Add(h,bar);
            if (!bar.Attach()) throw new InvalidOperationException();
            _timer.Start();
        }
        catch (Exception ex)
        {
            if (_bars.TryGetValue(h,out var bar)) { bar.Finish(); bar.Close(); }
            else target.Restore(original);
            Log.Warn($"Pin failed: {ex.Message}");
            if (!_disposed) DigitalDialog.Inform("Pin application window","Could not control this window.");
        }
    }

    public Forms.ToolStripMenuItem TrayMenu()
    {
        var menu = new Forms.ToolStripMenuItem(T("Pin application window"));
        menu.DropDownItems.Add("…");
        menu.DropDownOpening += (_,_) =>
        {
            menu.DropDownItems.Clear();
            var windows = AppTarget.List();
            foreach (var target in windows.OrderByDescending(w => _bars.ContainsKey(w.Handle)))
            {
                var label = Path.GetFileNameWithoutExtension(target.Executable) + "  ·  " + target.Title;
                if (label.Length > 75) label = label[..74] + "…";
                if (_bars.ContainsKey(target.Handle)) label = T("Release window") + "  " + label;
                menu.DropDownItems.Add(label.Replace("&","&&"),null,(_,_)=>Toggle(target));
            }
            if (_bars.Count > 0)
            {
                menu.DropDownItems.Add("-");
                menu.DropDownItems.Add(T("Release all windows"),null,(_,_)=>ReleaseAll());
            }
            if (menu.DropDownItems.Count == 0)
                menu.DropDownItems.Add(T("No suitable windows")).Enabled = false;
        };
        return menu;
    }

    // Resolve only icons from this pad. Never infer an app by partial title.
    public void Fill(MenuItem menu, IEnumerable<IconViewModel> icons)
    {
        menu.Items.Clear();
        var windows = AppTarget.List();
        foreach (var icon in icons.OrderBy(i=>i.DisplayName))
        {
            var path = icon.FullPath;
            if (Path.GetExtension(path).ToLowerInvariant() is not (".lnk" or ".exe") ||
                ShortcutReader.IsNetworkPath(path) || ShortcutReader.ExecutableTarget(path) is not { } exe ||
                Path.GetFileName(exe).ToLowerInvariant() is "padx.exe" or "explorer.exe")
                continue;
            var program = new PinProgram(exe, icon.DisplayName);
            var matches = windows.Where(w=>program.Matches(w.Executable, w.Title)).ToList();
            if (matches.Count == 0)
            {
                var busy = _waiting.Contains(path);
                var item = Row(icon.DisplayName + "  ·  " + T(busy ? "Waiting for window…" : "Launch and pin"));
                item.IsEnabled = !busy;
                item.Click += (_,_)=>Launch(icon,program);
                menu.Items.Add(item);
            }
            foreach (var target in matches)
            {
                var label = icon.DisplayName + "  ·  " + target.Title;
                if (_bars.ContainsKey(target.Handle)) label = T("Release window") + "  " + label;
                var item = Row(label);
                item.Click += (_,_)=>Toggle(target);
                menu.Items.Add(item);
            }
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header=T("No applications in this pad"), IsEnabled=false });
    }

    private static MenuItem Row(string label) => new()
    {
        Header = new TextBlock { Text=label, MaxWidth=430, TextTrimming=System.Windows.TextTrimming.CharacterEllipsis },
        ToolTip=label
    };

    private async void Launch(IconViewModel icon,PinProgram program)
    {
        var path = icon.FullPath;
        if (!_waiting.Add(path)) return;
        try
        {
            icon.Launch("pin");
            nint last = 0;
            for (int i=0;i<30 && !_disposed;i++)
            {
                await Task.Delay(500);
                var targets = await Task.Run(()=>AppTarget.List().Where(t=>program.Matches(t.Executable,t.Title)).ToArray());
                if (_disposed) return;
                if (targets.Length > 1)
                {
                    var options = targets.Select((t,i) => $"{i+1}. {t.Title}").ToArray();
                    var choice = DigitalDialog.Choose("Pin application window", T("Choose a window to pin"), options, null);
                    var index = Array.IndexOf(options,choice);
                    if (index >= 0 && !_bars.ContainsKey(targets[index].Handle))
                        Toggle(targets[index]);
                    return;
                }
                if (targets.Length == 1 && targets[0].Handle == last)
                {
                    if (!_disposed && !_bars.ContainsKey(last)) Toggle(targets[0]);
                    return;
                }
                last = targets.FirstOrDefault()?.Handle ?? 0;
            }
            if (!_disposed) DigitalDialog.Inform("Pin application window","Choose the window from the tray menu or use the hotkey.");
        }
        finally { _waiting.Remove(path); }
    }

    private void ReleaseAll()
    {
        foreach (var bar in _bars.Values.ToArray()) bar.Close();
    }

    public void Dispose()
    {
        _disposed=true;
        _timer.Stop();
        _app.ShellHookService.IsPinnedApplication=null;
        ReleaseAll();
    }
}
