using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Paddock.Core.Services;

namespace Paddock.Shell;

/// <summary>
/// Reads what a desktop item points at, for categorising it: the target of a
/// .lnk (without resolving it — no network, no "searching for target"
/// dialogs), or the URL of a .url file.
/// </summary>
public static class ShortcutReader
{
    private const uint SLGP_RAWPATH = 0x4;
    private const int MaxPath = 1024;
    private const int MaxLaunchText = 32768;
    // Separate VDM, advertised/Installer links, Run as different user, and compatibility shim.
    private const uint ShellOnlyLaunchFlags = 0x00000400 | 0x00000800 | 0x00001000 | 0x00002000 | 0x00020000;

    public sealed record ProgramLaunch(string Executable, string Arguments, string WorkingDirectory);

    /// <summary>Describes an item for <see cref="IconCategorizer"/>.</summary>
    public static DesktopItemInfo Describe(string path)
    {
        if (Directory.Exists(path))
            return new DesktopItemInfo(path, true);

        var extension = Path.GetExtension(path);
        string? target = null;
        var details = new List<string>();

        if (string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            target = ReadLinkTarget(path, details);

            // An "advertised" (MSI) shortcut points at an icon in C:\Windows\Installer.
            // Windows Installer knows the real program and its product name.
            if (target is not null && target.Contains(@"\Installer\{", StringComparison.OrdinalIgnoreCase)
                && MsiTarget(path, out var productName) is { } real)
            {
                target = real;
                if (productName is not null)
                    details.Add(productName);
            }
        }
        else if (string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(extension, ".website", StringComparison.OrdinalIgnoreCase))
        {
            target = ReadUrl(path);
        }

        // What the program says about itself, and whether it sits in a game's folder.
        var program = target ?? (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ? path : null);
        var looksLikeGame = false;
        if (program is not null && IsLocalExe(program))
        {
            AddVersionInfo(program, details);
            looksLikeGame = GameDetector.LooksLikeGame(program);
        }

        var targetIsFolder = false;
        if (!string.IsNullOrEmpty(target) && !target.Contains("://", StringComparison.Ordinal)
            && !target.StartsWith("::", StringComparison.Ordinal) && !IsNetworkPath(target))
        {
            try
            {
                targetIsFolder = Directory.Exists(target);
            }
            catch (Exception)
            {
            }
        }

        var detailText = details.Count == 0 ? null : string.Join(" | ", details.Distinct());
        return new DesktopItemInfo(path, false, target, targetIsFolder, detailText, looksLikeGame);
    }

    /// <summary>
    /// The program a desktop item starts: the target .exe of a .lnk (including
    /// the real program behind an MSI "advertised" shortcut), the item itself
    /// when it is an .exe, or null for anything else — folders, documents, URLs
    /// and shell objects are not programs that can be "already running".
    /// </summary>
    public static string? ExecutableTarget(string path)
    {
        try
        {
            string? target;
            if (string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                target = ReadLinkTarget(path, new List<string>());

                if (target is not null && target.Contains(@"\Installer\{", StringComparison.OrdinalIgnoreCase)
                    && MsiTarget(path, out _) is { } real)
                {
                    target = real;
                }
            }
            else
            {
                target = path;
            }

            return target is not null && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? target
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Reads a plain local Electron shortcut whose launch parameters can be used directly.</summary>
    public static ProgramLaunch? ReadElectronLaunch(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || IsNetworkPath(path))
            return null;

        object? link = null;
        try
        {
            link = new CShellLink();
            ((IPersistFile)link).Load(path, 0);
            ((IShellLinkDataList)link).GetFlags(out var flags);
            var shortcut = (IShellLinkW)link;
            shortcut.GetShowCmd(out var show);
            if ((flags & ShellOnlyLaunchFlags) != 0 || show is not (0 or 1))
                return null;

            var buffer = new StringBuilder(MaxLaunchText);
            shortcut.GetPath(buffer, buffer.Capacity, IntPtr.Zero, SLGP_RAWPATH);
            var executable = Environment.ExpandEnvironmentVariables(buffer.ToString());
            if (!Path.IsPathFullyQualified(executable) || !IsLocalExe(executable))
                return null;

            var directory = Path.GetDirectoryName(executable)!;
            var resources = Path.Combine(directory, "resources");
            if (!File.Exists(Path.Combine(resources, "app.asar")) &&
                !File.Exists(Path.Combine(resources, "default_app.asar")) &&
                !File.Exists(Path.Combine(resources, "app", "package.json")))
                return null;

            buffer.Clear();
            shortcut.GetWorkingDirectory(buffer, buffer.Capacity);
            var workingDirectory = buffer.Length == 0 ? directory : Environment.ExpandEnvironmentVariables(buffer.ToString());
            if (!Path.IsPathFullyQualified(workingDirectory) || IsNetworkPath(workingDirectory) || !Directory.Exists(workingDirectory))
                return null;

            buffer.Clear();
            shortcut.GetArguments(buffer, buffer.Capacity);
            return new ProgramLaunch(executable, buffer.ToString(), workingDirectory);
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException or UnauthorizedAccessException
                                   or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (link is not null)
                Marshal.ReleaseComObject(link);
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> NetworkDrives =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// UNC paths and mapped network drives (K:, M:…). Touching these can block
    /// for half a minute when the share is offline, so they are judged by
    /// name only. The drive type itself is a local lookup and is cached.
    /// </summary>
    public static bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        string? root;
        try
        {
            root = Path.GetPathRoot(path);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(root))
            return false;

        return NetworkDrives.GetOrAdd(root, r =>
        {
            try
            {
                return new DriveInfo(r).DriveType is DriveType.Network or DriveType.NoRootDirectory;
            }
            catch (Exception)
            {
                return true;
            }
        });
    }

    private static bool IsLocalExe(string path)
    {
        try
        {
            return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                   && !IsNetworkPath(path)
                   && File.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void AddVersionInfo(string exe, List<string> details)
    {
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
            foreach (var text in new[] { info.ProductName, info.FileDescription, info.CompanyName })
            {
                if (!string.IsNullOrWhiteSpace(text))
                    details.Add(text.Trim());
            }
        }
        catch (Exception)
        {
            // No version resource: nothing to add.
        }
    }

    /// <summary>The real program behind an advertised (MSI) shortcut, and the product's name.</summary>
    private static string? MsiTarget(string linkPath, out string? productName)
    {
        productName = null;

        var product = new StringBuilder(39);
        var feature = new StringBuilder(39);
        var component = new StringBuilder(39);

        if (MsiGetShortcutTarget(linkPath, product, feature, component) != 0)
            return null;

        var nameBuffer = new StringBuilder(256);
        var nameLength = (uint)nameBuffer.Capacity;
        if (MsiGetProductInfo(product.ToString(), "ProductName", nameBuffer, ref nameLength) == 0)
            productName = nameBuffer.ToString();

        var pathBuffer = new StringBuilder(MaxPath);
        var pathLength = (uint)pathBuffer.Capacity;
        var state = MsiGetComponentPath(product.ToString(), component.ToString(), pathBuffer, ref pathLength);

        // INSTALLSTATE_LOCAL (3) or INSTALLSTATE_SOURCE (4): a usable path.
        return state is 3 or 4 && pathBuffer.Length > 0 ? pathBuffer.ToString() : null;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetShortcutTarget(string szShortcutTarget, StringBuilder szProductCode, StringBuilder szFeatureId, StringBuilder szComponentCode);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfo(string product, string property, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern int MsiGetComponentPath(string product, string component, StringBuilder path, ref uint length);

    // Never resolve or launch a link. Web shortcuts created by browsers may
    // carry their URL in the arguments instead of the target path.
    public static DesktopItemInfo DescribeForRule(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        string? target = ext switch
        {
            ".lnk" => ReadLinkTarget(path, [], readBrowserUrl: true),
            ".url" or ".website" => ReadUrl(path),
            _ => null
        };
        return new DesktopItemInfo(path, Directory.Exists(path), target);
    }

    private static string? ReadLinkTarget(string path, List<string> details, bool readBrowserUrl = false)
    {
        object? link = null;

        try
        {
            link = new CShellLink();
            ((IPersistFile)link).Load(path, 0);

            var comment = new StringBuilder(MaxPath);
            ((IShellLinkW)link).GetDescription(comment, comment.Capacity);
            if (!string.IsNullOrWhiteSpace(comment.ToString()))
                details.Add(comment.ToString().Trim());

            var buffer = new StringBuilder(MaxPath);
            ((IShellLinkW)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, SLGP_RAWPATH);

            var target = Environment.ExpandEnvironmentVariables(buffer.ToString());

            if (readBrowserUrl && Path.GetFileName(target).ToLowerInvariant() is
                "chrome.exe" or "msedge.exe" or "firefox.exe" or "brave.exe" or "chrome_proxy.exe" or "msedge_proxy.exe")
            {
                var args = new StringBuilder(MaxLaunchText);
                ((IShellLinkW)link).GetArguments(args, args.Capacity);
                foreach (var token in args.ToString().Split([' ', '"'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var value = token.StartsWith("--app=", StringComparison.OrdinalIgnoreCase) ? token[6..] : token;
                    if (Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http")
                        return value;
                }
            }

            // The desktop's "user's files" icon resolves to the profile folder;
            // report it as the shell object it stands for.
            if (IsUserProfile(target))
                return UserFilesClsid;

            if (!string.IsNullOrWhiteSpace(target))
                return target;

            // No file path: the link may point at a shell object (Recycle Bin,
            // This PC…). Its parsing name then reads "::{CLSID}".
            return ReadShellObjectName((IShellLinkW)link);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read shortcut '{path}': {ex.Message}");
            return null;
        }
        finally
        {
            if (link is not null)
                Marshal.FinalReleaseComObject(link);
        }
    }

    private static string? ReadShellObjectName(IShellLinkW link)
    {
        link.GetIDList(out var pidl);
        if (pidl == IntPtr.Zero)
            return null;

        try
        {
            if (SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out var name) != 0 || name == IntPtr.Zero)
                return null;

            try
            {
                return Marshal.PtrToStringUni(name);
            }
            finally
            {
                Marshal.FreeCoTaskMem(name);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    private const string UserFilesClsid = "::{59031a47-3f72-44a7-89c5-5595fe6b30ee}";

    private static bool IsUserProfile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.Equals(path.TrimEnd('\\'), profile.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr ppszName);

    private static string? ReadUrl(string path)
    {
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    return line[4..].Trim();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read '{path}': {ex.Message}");
        }

        return null;
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1")]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr block);
        void CopyDataBlock(uint signature, out IntPtr block);
        void RemoveDataBlock(uint signature);
        void GetFlags(out uint flags);
    }

    /// <summary>Shell link methods in vtable order.</summary>
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);

        void GetIDList(out IntPtr ppidl);

        void SetIDList(IntPtr pidl);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int cch);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int cch);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out ushort hotkey);

        void SetHotkey(ushort hotkey);

        void GetShowCmd(out int showCommand);
    }
}
