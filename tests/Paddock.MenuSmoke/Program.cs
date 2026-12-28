using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Paddock.Shell;

// Interactive Windows smoke test. Only posts messages to this test's own HWND.
internal static class Program
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] static extern uint GetMenuItemID(IntPtr menu, int index);

    [STAThread]
    static int Main()
    {
        var app = new Application();
        var owner = new Window { Width = 210, Height = 90, Title = "PADX menu test" };
        var root = Directory.CreateTempSubdirectory("padx-menu-");
        var path = Path.Combine(root.FullName, "sample.txt");
        File.WriteAllText(path, "fixture");
        var link = Path.Combine(root.FullName, "sample.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic shortcut = shell.CreateShortcut(link);
        shortcut.TargetPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        shortcut.Save();
        owner.Loaded += async (_, _) =>
        {
            await Task.Delay(250);
            try { await Test(owner, path, link, root.FullName); app.Shutdown(0); }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        try { return app.Run(owner); }
        finally { File.Delete(path); File.Delete(link); root.Delete(); }
    }

    static async Task Test(Window owner, string path, string link, string folder)
    {
        var source = (HwndSource)PresentationSource.FromVisual(owner);
        _ = Task.Run(async () => { await Task.Delay(12000); Environment.Exit(4); });
        int menus = 0, ticks = 0, index = -1;
        bool rename = false;
        var watch = new Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => ticks++;
        timer.Start();
        source.AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == 0x117) // WM_INITMENUPOPUP
            {
                menus++;
                int count = GetMenuItemCount(w);
                index = Enumerable.Range(0, count).FirstOrDefault(i => GetMenuItemID(w, i) == 0x8001, -1);
                Console.WriteLine($"popup={menus} items={count} releaseToInit={watch.ElapsedMilliseconds}ms ticks={ticks} renameIndex={index}");
                if (rename && index >= 0)
                    PostMessage(hwnd, 0x102, 0x2603, 0); // WM_CHAR, unmatched mnemonic
                else PostMessage(hwnd, 0x1f, 0, 0); // WM_CANCELMODE
            }
            if (msg == 0x120 && rename && index >= 0 && GetMenuItemID(l, index) == 0x8001)
            {
                handled = true;
                return (2 << 16) | index; // WM_MENUCHAR / MNC_EXECUTE
            }
            return IntPtr.Zero;
        });

        var point = owner.PointToScreen(new Point(10, 10));
        async Task Open(string file, int hold)
        {
            int before = menus;
            ticks = 0;
            if (hold > 0)
            {
                ShellContextMenu.Prepare(owner, file, "重命名");
                await Task.Delay(hold);
            }
            watch.Restart();
            var result = await ShellContextMenu.ShowAsync(owner, file, point, "重命名").WaitAsync(TimeSpan.FromSeconds(6));
            if (menus != before + 1 || index < 0 || result != (rename ? ShellMenuResult.Rename : ShellMenuResult.None))
                throw new Exception($"Menu result {result}, count={menus}");
        }
        await Open(link, 0);
        if (ticks == 0 && watch.ElapsedMilliseconds > 100) throw new Exception("UI blocked");
        await Open(link, 100);
        await Open(path, 100);
        await Open(folder, 100);
        var cancelled = ShellContextMenu.ShowAsync(owner, link, point, "重命名");
        ShellContextMenu.CancelPending();
        if (await cancelled != ShellMenuResult.None || menus != 4) throw new Exception("Stale menu");
        var old = ShellContextMenu.ShowAsync(owner, link, point, "重命名");
        await Open(path, 100);
        if (await old != ShellMenuResult.None || menus != 5) throw new Exception("Superseded menu");
        rename = true;
        await Open(path, 100);
        timer.Stop();
        Console.WriteLine("PASS native menu, UI heartbeat, cancel, supersede, rename");
    }
}
