using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Paddock.Core.Models;

namespace Paddock.Shell;

// Keep foreign windows top-level. Never reparent them or change their styles.
public sealed record AppTarget(nint Handle, uint Pid, string Executable, string Title)
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Placement
    {
        public int Size, Flags, Show, MinX, MinY, MaxX, MaxY, Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int X, Y, Right, Bottom; }
    private delegate bool Visitor(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor callback, nint data);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint window,StringBuilder text,int length);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window,int key,out int value,int length);

    public bool Alive => NativeMethods.GetWindowThreadProcessId(Handle, out var owner) != 0 && owner == Pid;
    public bool Visible => IsWindowVisible(Handle);
    public bool Minimized => IsIconic(Handle);
    public bool Maximized => IsZoomed(Handle);
    public bool Busy => IsHungAppWindow(Handle);
    public bool Cloaked => DwmGetWindowAttribute(Handle, 14, out int value, 4) == 0 && value != 0;
    public bool Matches(string file) => string.Equals(Executable, file, StringComparison.OrdinalIgnoreCase);

    public static AppTarget? Inspect(nint h)
    {
        if (h == 0 || !IsWindowVisible(h) || NativeMethods.GetWindow(h, 4) != 0 ||
            NativeMethods.GetWindowThreadProcessId(h, out var pid) == 0 || pid == Environment.ProcessId)
            return null;
        if (((long)NativeMethods.GetWindowLongPtr(h, -20) & 0x08000088) != 0 ||
            NativeMethods.GetWindowClassName(h) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "#32770" or "ConsoleWindowClass")
            return null;
        var text = new StringBuilder(256);
        if (GetWindowText(h, text, text.Capacity) == 0)
            return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (process.MainModule?.FileName is not { } exe ||
                Path.GetFileName(exe).ToLowerInvariant() is "shellexperiencehost.exe" or "startmenuexperiencehost.exe" or "searchhost.exe" or "padx.exe")
                return null;
            var target = new AppTarget(h, pid, exe, text.ToString());
            return target.Cloaked || target.Busy ? null : target;
        }
        catch (Exception) { return null; }
    }

    public static List<AppTarget> List()
    {
        var handles = new List<nint>();
        EnumWindows((h, _) => { handles.Add(h); return true; }, 0);
        return handles.Select(Inspect).OfType<AppTarget>().ToList();
    }

    public Placement? Capture()
    {
        var p = new Placement { Size = Marshal.SizeOf<Placement>() };
        return Alive && GetWindowPlacement(Handle, ref p) ? p : null;
    }

    public AppWindowBounds? Bounds() => Alive && GetWindowRect(Handle, out var r)
        ? new(r.X,r.Y,r.Right-r.X,r.Bottom-r.Y,false) : null;

    public void Restore(Placement p)
    {
        if (!Alive || !Visible) return;
        p.Flags |= 4; // WPF_ASYNCWINDOWPLACEMENT
        SetWindowPlacement(Handle, ref p);
        SetWindowPos(Handle, 0, 0,0,0,0,0x4213);
    }

    public bool Move(AppWindowBounds b) => Alive &&
        SetWindowPos(Handle, 0, b.X,b.Y,b.Width,b.Height,0x4214); // async, no activate, preserve z-order
    public bool Behind(nint bar) => Alive && bar != 0 && SetWindowPos(Handle,bar,0,0,0,0,0x4213);
    public bool Show(bool collapse) => Alive && ShowWindowAsync(Handle, collapse ? 7 : 9);
    public bool RevealOnDesktop() => Alive && ShowWindowAsync(Handle, 4);
}
