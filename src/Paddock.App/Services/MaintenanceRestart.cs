using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Paddock.Core.Services;

namespace Paddock.App.Services;

// Only Windows Restart Manager may initiate recovery. No timer or watchdog
// starts a process on its own, including after a crash or an ordinary exit.
internal sealed class MaintenanceRestart
{
    private const uint NoCrash = 1, NoHang = 2, NoReboot = 8;
    private static readonly string Ticket = Path.Combine(AppPaths.DataFolder, "maintenance.txt");
    private readonly string _nonce = Guid.NewGuid().ToString("N");
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMinutes(10) };
    private bool _registered;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegisterApplicationRestart(string args, uint flags);
    [DllImport("kernel32.dll")]
    private static extern int UnregisterApplicationRestart();

    internal static bool Consume(string nonce)
    {
        try
        {
            if (!Guid.TryParseExact(nonce, "N", out _) || !File.Exists(Ticket) ||
                DateTime.UtcNow - File.GetLastWriteTimeUtc(Ticket) > TimeSpan.FromHours(1) ||
                File.ReadAllText(Ticket) != nonce) return false;
            File.Delete(Ticket);
            return true;
        }
        catch (Exception) { return false; }
    }

    internal void Start(bool recovered)
    {
        try { File.Delete(Ticket); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (!recovered) Register();
        else
        {
            Log.Info("Windows maintenance recovery: waiting ten minutes before rearming.");
            _delay.Tick += (_, _) => { _delay.Stop(); Register(); };
            _delay.Start();
        }
    }

    private void Register()
    {
        int hr = RegisterApplicationRestart("--maintenance " + _nonce, NoCrash | NoHang | NoReboot);
        _registered = hr == 0;
        Log.Info($"Windows maintenance registration: 0x{hr:X8}");
    }

    internal void Finish(bool maintenance)
    {
        _delay.Stop();
        if (!_registered) return;
        if (maintenance)
        {
            try { File.WriteAllText(Ticket, _nonce); return; }
            catch (Exception ex) { Log.Warn($"Cannot record maintenance exit: {ex.GetType().Name}"); }
        }
        UnregisterApplicationRestart();
    }
}
