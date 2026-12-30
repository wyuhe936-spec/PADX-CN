using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Paddock.Shell;

public static class RecycleBin
{
    public const string Clsid = "{645FF040-5081-101B-9F08-00AA002F954E}";

    [StructLayout(LayoutKind.Sequential)]
    private struct BinInfo
    {
        public uint Size;
        public long Bytes, Items;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WatchEntry
    {
        public IntPtr Pidl;
        public int Recursive;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string? root, ref BinInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDefExtractIconW(string path, int index, uint flags, out IntPtr large, IntPtr small, uint size);

    [DllImport("shell32.dll")]
    private static extern uint SHChangeNotifyRegister(IntPtr hwnd, int sources, int events, uint message, int count, ref WatchEntry entry);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotifyDeregister")]
    public static extern bool Unwatch(uint cookie);

    public static uint Watch(IntPtr window, uint message)
    {
        var pidl = SystemDesktopIcons.Parse(Clsid);
        if (pidl == IntPtr.Zero) return 0;
        try
        {
            var entry = new WatchEntry { Pidl = pidl, Recursive = 1 };
            // Shell namespace events for the bin and its children, not a disk-wide watcher.
            return SHChangeNotifyRegister(window, 2, 0x7FFFFFFF, message, 1, ref entry);
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    public static bool? IsFull()
    {
        var info = new BinInfo { Size = (uint)Marshal.SizeOf<BinInfo>() };
        // Item count matters even when every deleted file has zero bytes.
        return SHQueryRecycleBinW(null, ref info) == 0 ? info.Items > 0 : null;
    }

    public static BitmapSource? Image(bool full)
    {
        using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{Clsid}\DefaultIcon");
        if (key?.GetValue(full ? "Full" : "Empty") is string location)
        {
            int comma = location.LastIndexOf(',');
            int index = 0;
            string path = comma > 0 && int.TryParse(location[(comma+1)..], out index)
                ? location[..comma] : location;
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (System.IO.Path.IsPathFullyQualified(path) && !ShortcutReader.IsNetworkPath(path)
                && Extract(path, index) is { } bitmap)
                return bitmap;
        }
        return Extract(System.IO.Path.Combine(Environment.SystemDirectory, "imageres.dll"), full ? -54 : -55);
    }

    private static BitmapSource? Extract(string path, int index)
    {
        int hr = SHDefExtractIconW(path, index, 0, out var icon, IntPtr.Zero, 48);
        if (icon == IntPtr.Zero) return null;
        try { return hr == 0 ? IconExtractor.CreateBitmap(icon) : null; }
        finally { NativeMethods.DestroyIcon(icon); }
    }
}
