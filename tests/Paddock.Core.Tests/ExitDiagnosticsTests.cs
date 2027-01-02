using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class ExitDiagnosticsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"padx-session-{Guid.NewGuid():N}");
    private readonly List<string> _events = [];
    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData(0, 1, null, false)]
    [InlineData(1, 0, null, false)]
    [InlineData(1, 1, null, true)]
    [InlineData(1, 1, "tray-exit", false)]
    [InlineData(1, 1, "installer-update", false)]
    [InlineData(1, 1, "settings-restart", false)]
    [InlineData(1, int.MinValue, null, false)]
    [InlineData(1, int.MinValue + 1, null, false)]
    [InlineData(1, 0x40000001, null, false)]
    public void OnlyConfirmedMaintenanceCanRecover(int confirmed, int flags, string? request, bool expected)
    {
        var d = new ExitDiagnostics(_path, _events.Add);
        if (request != null) d.Request(request);
        d.WindowMessage(0x11, 0, flags);
        Assert.False(d.MaintenanceConfirmed);
        d.WindowMessage(0x16, confirmed, flags);
        Assert.Equal(expected, d.MaintenanceConfirmed);
    }

    [Fact]
    public void InterruptedRunIsReportedOnceAndCleanExitClearsMarker()
    {
        new ExitDiagnostics(_path, _events.Add).Start("1");
        var second = new ExitDiagnostics(_path, _events.Add);
        second.Start("2");
        second.Request("tray-exit");
        second.BeginExit(0);
        second.Complete(0);
        second.ProcessExit(0);
        Assert.False(File.Exists(_path));
        new ExitDiagnostics(_path, _events.Add).Start("3");
        Assert.Single(_events.Where(e => e.Contains("cause unknown")).ToArray());
        Assert.Contains(_events, e => e.Contains("request=tray-exit"));
        Assert.Contains(_events, e => e.Contains("cleanupCompleted=True"));
    }

    [Fact]
    public void CancelledSessionDoesNotExplainLaterExit()
    {
        var d = new ExitDiagnostics(_path, _events.Add);
        d.WindowMessage(0x11, 0, 1);
        d.WindowMessage(0x16, 0, 1);
        d.BeginExit(0);
        Assert.Contains(_events,e=>e.Contains("confirmed=False"));
        Assert.Contains(_events,e=>e.Contains("session=unconfirmed"));
    }

    [Fact]
    public void ConfirmedSessionPreservesRawFlags()
    {
        var d = new ExitDiagnostics(_path, _events.Add);
        d.WindowMessage(0x16, 1, unchecked((int)0xC0000001));
        d.BeginExit(1);
        Assert.Contains(_events,e=>e.Contains("session=WM_ENDSESSION flags=0xC0000001 closeApp=True logoff=True critical=True"));
    }

    [Fact]
    public void ConcurrentLanguageRestartDoesNotEraseNextSessionMarker()
    {
        var first = new ExitDiagnostics(_path, _events.Add);
        first.Start("1");
        first.Request("settings-restart");
        new ExitDiagnostics(_path, _events.Add).Start("2");
        first.Complete(0);
        Assert.True(File.Exists(_path));
        Assert.DoesNotContain(_events,e=>e.Contains("cause unknown"));
    }

    [Fact]
    public void ViewModeIsPerPadAndSurvivesLayoutRestore()
    {
        var manager = new PaddockManager(new SettingsService(_path));
        var list = manager.CreatePaddock("list",0,0,300,300);
        var grid = manager.CreatePaddock("grid",0,0,300,300);
        list.ListView = true;
        manager.DeletePaddock(list.Id);
        manager.RestorePaddock(list);
        var loaded = new PaddockManager(new SettingsService(_path));
        Assert.True(loaded.GetPaddock(list.Id)!.ListView);
        Assert.False(loaded.GetPaddock(grid.Id)!.ListView);
    }
}
