using System.Diagnostics;

namespace Paddock.Core.Services;

/// <summary>Passive observations only. No process control or recovery.</summary>
public sealed class ExitDiagnostics
{
    private readonly string _marker;
    private readonly Action<string> _write;
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private readonly string _id = $"pid={Environment.ProcessId} start={DateTimeOffset.Now:O}";
    private string? _request;
    private string? _session;
    private bool _maintenance;
    public bool MaintenanceConfirmed => _maintenance && _request == null;
    private string? _lastMessage;
    private long _lastTime;
    private volatile bool _completed;

    public ExitDiagnostics(string marker, Action<string> write)
    {
        _marker = marker;
        _write = write;
    }

    public void Start(string version)
    {
        _write($"[lifecycle] start {_id} build={version}");
        try
        {
            if (File.Exists(_marker))
            {
                var previous = File.ReadAllText(_marker);
                if (previous.EndsWith("settings-restart", StringComparison.Ordinal))
                    Record($"Previous run requested settings restart. {previous}");
                else
                    Record($"Previous run has no completed exit record; cause unknown. {previous}");
            }
            File.WriteAllText(_marker, _id);
        }
        catch (Exception ex) { Record("Cannot record session marker: " + ex.GetType().Name); }
    }

    public void Record(string message) =>
        _write($"[lifecycle] pid={Environment.ProcessId} elapsedMs={_uptime.ElapsedMilliseconds} {message}");

    public void Request(string source)
    {
        _request = source;
        Record($"exit requested source={source}");
        if (source == "settings-restart")
        {
            try { File.WriteAllText(_marker, _id + " settings-restart"); }
            catch (Exception ex) { Record("Cannot mark settings restart: " + ex.GetType().Name); }
        }
    }

    public void WindowMessage(int msg, nint wParam, nint lParam)
    {
        if (msg is not (0x11 or 0x16 or 0x10) && !(msg == 0x112 && ((long)wParam & 0xFFF0) == 0xF060))
            return;
        string message;
        if (msg is 0x11 or 0x16)
        {
            var flags = unchecked((uint)(long)lParam);
            var detail = $"flags=0x{flags:X8} closeApp={(flags & 1) != 0} logoff={(flags & 0x80000000) != 0} critical={(flags & 0x40000000) != 0}";
            if (msg == 0x11) message = $"WM_QUERYENDSESSION {detail}";
            else
            {
                _maintenance = wParam != 0 && flags == 1;
                _session = wParam == 0 ? null : $"WM_ENDSESSION {detail}";
                message = $"WM_ENDSESSION confirmed={wParam != 0} {detail}";
            }
        }
        else message = msg == 0x10 ? "WM_CLOSE" : "WM_SYSCOMMAND SC_CLOSE";
        var now = _uptime.ElapsedMilliseconds;
        if (_lastMessage == message && now - _lastTime < 500) return;
        _lastMessage = message;
        _lastTime = now;
        Record($"window message={message}");
    }

    public void BeginExit(int code)
    {
        Record($"OnExit code={code} request={_request ?? "unknown"} session={_session ?? "unconfirmed"}");
        if (_request == null && _session == null)
            Record("Unexpected exit call stack: " + new StackTrace(false));
    }

    public void Complete(int code)
    {
        Record($"exit cleanup completed code={code}");
        _completed = true;
        try
        {
            if (File.Exists(_marker) && File.ReadAllText(_marker).StartsWith(_id, StringComparison.Ordinal))
                File.Delete(_marker);
        }
        catch (Exception ex) { Record("Cannot clear session marker: " + ex.GetType().Name); }
    }

    public void ProcessExit(int code) => Record($"ProcessExit code={code} cleanupCompleted={_completed}");
}
