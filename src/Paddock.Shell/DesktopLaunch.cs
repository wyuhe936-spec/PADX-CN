using System.Diagnostics;
using System.IO;
using Paddock.Core.Services;

namespace Paddock.Shell;

// The bootstrap process may belong to a package or developer tool. Let
// Task Scheduler create the desktop process with the interactive user's token.
public static class DesktopLaunch
{
    private const string Prefix = @"Local\PADX-CN-Launch-";

    public static bool Accept(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("--desktop" or "--desktop-maintenance") || !Guid.TryParseExact(args[1], "N", out _))
            return false;
        if (!EventWaitHandle.TryOpenExisting(Prefix + args[1], out var ready)) return false;
        using (ready) ready.Set();
        return true;
    }

    public static bool Start(bool recovered)
    {
        var id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + id);
        var exe = Environment.ProcessPath!;
        string name = "PADX-CN launch " + id;
        try
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            service.Connect();
            dynamic folder = service.GetFolder("\\");
            dynamic definition = service.NewTask(0);
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            definition.Principal.UserId = identity.User!.Value;
            definition.Principal.LogonType = 3; // interactive token, no credentials
            definition.Principal.RunLevel = 0;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.ExecutionTimeLimit = "PT0S";
            definition.Settings.Priority = 4;
            dynamic action = definition.Actions.Create(0);
            action.Path = exe;
            action.WorkingDirectory = Path.GetDirectoryName(exe)!;
            action.Arguments = (recovered ? "--desktop-maintenance " : "--desktop ") + id;
            dynamic task = folder.RegisterTaskDefinition(name, definition, 2, null, null, 3);
            try
            {
                using var current = Process.GetCurrentProcess();
                task.RunEx(null, 4, current.SessionId, null);
                return ready.WaitOne(TimeSpan.FromSeconds(15));
            }
            finally
            {
                try { folder.DeleteTask(name, 0); }
                catch (Exception) { Log.Warn("Could not remove temporary launch task (no triggers)."); }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Independent startup failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }
}
