using Paddock.Core.Services;

namespace Paddock.Core.Tests;

/// <summary>
/// Covers <see cref="PaddockManager"/> against real files: pads hold their
/// items in place, so no operation may move a file off the desktop.
/// </summary>
public class PaddockManagerStoreTests : IDisposable
{
    private readonly string _root;
    private readonly string _desktop;
    private readonly string _store;
    private readonly string _settingsPath;
    private readonly IconStore _iconStore;
    private readonly PaddockManager _manager;

    public PaddockManagerStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"paddock_mgr_{Guid.NewGuid():N}");
        _desktop = Path.Combine(_root, "Desktop");
        _store = Path.Combine(_desktop, ".Paddock");
        Directory.CreateDirectory(_desktop);

        _settingsPath = Path.Combine(_root, "settings.json");
        _iconStore = new IconStore(_desktop, _store);
        _manager = new PaddockManager(new SettingsService(_settingsPath), _iconStore);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string MakeDesktopFile(string name)
    {
        var path = Path.Combine(_desktop, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void AddIconToPaddock_LeavesTheFileWhereItIs()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var file = MakeDesktopFile("app.lnk");

        var entry = _manager.AddIconToPaddock(paddock.Id, file);

        Assert.NotNull(entry);
        Assert.Equal(file, entry.DesktopPath);
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(_store));
        Assert.True(_manager.IsInAnyPad(file));
    }

    [Fact]
    public void AddIconToPaddock_TakesTheItemOutOfAnyOtherPad()
    {
        var first = _manager.CreatePaddock("A", 0, 0, 300, 250);
        var second = _manager.CreatePaddock("B", 0, 0, 300, 250);
        var file = MakeDesktopFile("app.lnk");

        _manager.AddIconToPaddock(first.Id, file);
        _manager.AddIconToPaddock(second.Id, file);

        Assert.Empty(first.Icons);
        Assert.Single(second.Icons);
    }

    [Fact]
    public void RenameIcon_RenamesTheRealFileAndUpdatesTheEntry()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var entry = _manager.AddIconToPaddock(paddock.Id, MakeDesktopFile("old.lnk"))!;
        var oldPath = entry.DesktopPath;

        var error = _manager.RenameIcon(paddock.Id, oldPath, "new.lnk");

        Assert.Null(error);
        Assert.Equal(Path.Combine(_desktop, "new.lnk"), entry.DesktopPath);
        Assert.True(File.Exists(entry.DesktopPath));
        Assert.False(File.Exists(oldPath));
    }

    [Fact]
    public void RenameIcon_RefusesToOverwriteOrUseInvalidNames()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var first = _manager.AddIconToPaddock(paddock.Id, MakeDesktopFile("a.txt"))!;
        _manager.AddIconToPaddock(paddock.Id, MakeDesktopFile("b.txt"));

        Assert.NotNull(_manager.RenameIcon(paddock.Id, first.DesktopPath, "b.txt"));
        Assert.NotNull(_manager.RenameIcon(paddock.Id, first.DesktopPath, "bad:name.txt"));
        Assert.True(File.Exists(first.DesktopPath));
    }

    [Fact]
    public void AddIconToPaddock_ReferencesFilesFromOutsideTheDesktop()
    {
        var paddock = _manager.CreatePaddock("Docs", 0, 0, 300, 250);
        var elsewhere = Path.Combine(_root, "Documents");
        Directory.CreateDirectory(elsewhere);
        var file = Path.Combine(elsewhere, "report.pdf");
        File.WriteAllText(file, "x");

        var entry = _manager.AddIconToPaddock(paddock.Id, file);

        Assert.NotNull(entry);
        Assert.False(entry.Managed);
        Assert.Equal(file, entry.DesktopPath);
    }

    [Fact]
    public void AddIconToPaddock_IgnoresPathsThatNoLongerExist()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);

        Assert.Null(_manager.AddIconToPaddock(paddock.Id, Path.Combine(_desktop, "gone.lnk")));
        Assert.Empty(paddock.Icons);
    }

    [Fact]
    public void EjectIcon_KeepsTheFileOnTheDesktop()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var file = MakeDesktopFile("app.lnk");
        _manager.AddIconToPaddock(paddock.Id, file);

        Assert.Equal(file, _manager.EjectIcon(paddock.Id, file));
        Assert.Empty(paddock.Icons);
        Assert.True(File.Exists(file));
        Assert.False(_manager.IsInAnyPad(file));
    }

    [Fact]
    public void MoveIconBetweenPaddocks_MovesOnlyTheEntry()
    {
        var source = _manager.CreatePaddock("A", 0, 0, 300, 250);
        var target = _manager.CreatePaddock("B", 0, 0, 300, 250);
        var file = MakeDesktopFile("app.lnk");
        _manager.AddIconToPaddock(source.Id, file);

        _manager.MoveIconBetweenPaddocks(source.Id, target.Id, file);

        Assert.Empty(source.Icons);
        Assert.Equal(file, Assert.Single(target.Icons).DesktopPath);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void DeletePaddock_LeavesItsItemsOnTheDesktop()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var file = MakeDesktopFile("app.lnk");
        _manager.AddIconToPaddock(paddock.Id, file);

        Assert.True(_manager.DeletePaddock(paddock.Id));
        Assert.True(File.Exists(file));
        Assert.False(_manager.IsInAnyPad(file));
    }

    [Fact]
    public void RepointIcon_FollowsARenameMadeOutsidePadx()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var file = MakeDesktopFile("old.txt");
        _manager.AddIconToPaddock(paddock.Id, file);
        var renamed = Path.Combine(_desktop, "new.txt");
        File.Move(file, renamed);

        Assert.True(_manager.RepointIcon(file, renamed));
        Assert.Equal(renamed, Assert.Single(paddock.Icons).DesktopPath);
        Assert.False(_manager.RepointIcon(file, renamed));
    }

    [Fact]
    public void ReconcilePaddocks_DropsEntriesWhoseFileIsGone()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        var file = MakeDesktopFile("app.lnk");
        _manager.AddIconToPaddock(paddock.Id, file);
        File.Delete(file);

        Assert.True(_manager.ReconcilePaddocks());
        Assert.Empty(paddock.Icons);
        Assert.False(_manager.ReconcilePaddocks());
    }

    [Fact]
    public void DesktopPad_ReportsNewArrivals_AndDoesNotCountAsAPad()
    {
        var desktop = _manager.CreatePaddock("Desktop", 0, 0, 300, 250);
        desktop.IsDesktop = true;
        var a = MakeDesktopFile("a.txt");
        var b = MakeDesktopFile("b.txt");

        Assert.Equal([a], _manager.SetDesktopContents([a]));
        Assert.Equal([b], _manager.SetDesktopContents([a, b]));
        Assert.Empty(_manager.SetDesktopContents([a, b]));

        // Shown in the Desktop pad, but "in no pad" as far as the rest is concerned.
        Assert.False(_manager.IsInAnyPad(a));

        var apps = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        _manager.AddIconToPaddock(apps.Id, a);
        Assert.True(_manager.IsInAnyPad(a));
        Assert.DoesNotContain(desktop.Icons, i => i.DesktopPath == a);
    }

    [Fact]
    public void OfflineItemsRecoverTheirOrderEvenWhenTheyReturnInReverse()
    {
        var pad = _manager.CreatePaddock("Files", 0, 0, 300, 250);
        var paths = new[] { MakeDesktopFile("a.doc"), MakeDesktopFile("b.doc"), MakeDesktopFile("c.doc") };
        foreach (var file in paths)
            _manager.AddIconToPaddock(pad.Id, file);
        foreach (var file in paths.Take(2))
        {
            File.Move(file, file + ".offline");
            _manager.ReconcilePaddocks();
        }
        foreach (var file in paths.Take(2).Reverse())
        {
            File.Move(file + ".offline", file);
            _manager.ReconcilePaddocks();
        }
        Assert.Equal(paths, pad.Icons.Select(i => i.DesktopPath));
    }

    [Fact]
    public void OfflinePathReturnsToItsOriginalSlotEvenAfterRestart()
    {
        var pad = _manager.CreatePaddock("My files", 0, 0, 300, 250);
        var paths = new[] { MakeDesktopFile("a.pdf"), MakeDesktopFile("b.pdf"), MakeDesktopFile("c.pdf") };
        foreach (var path in paths)
            _manager.AddIconToPaddock(pad.Id, path);
        var offline = Path.Combine(_root, "offline");
        Directory.Move(_desktop, offline);
        Assert.True(_manager.ReconcilePaddocks());
        Assert.Empty(pad.Icons);
        var reloaded = new PaddockManager(new SettingsService(_settingsPath), _iconStore);
        Assert.False(reloaded.ReconcilePaddocks());
        Directory.Move(offline, _desktop);
        Assert.True(reloaded.ReconcilePaddocks());
        Assert.Equal(paths, reloaded.GetPaddock(pad.Id)!.Icons.Select(i => i.DesktopPath));
        Assert.False(reloaded.ReconcilePaddocks());
    }

    [Fact]
    public void MissingPathReturnsWithoutDuplicatesAndExplicitRemovalWins()
    {
        var pad = _manager.CreatePaddock("Files", 0, 0, 300, 250);
        var desktop = _manager.CreatePaddock("Desktop", 0, 0, 300, 250);
        desktop.IsDesktop = true;
        var file = MakeDesktopFile("notes.pdf");
        var entry = _manager.AddIconToPaddock(pad.Id, file);
        File.Move(file, file + ".off");
        _manager.ReconcilePaddocks();
        File.Move(file + ".off", file);
        _manager.SetDesktopContents([file]);
        _manager.ReconcilePaddocks();
        Assert.Same(entry, Assert.Single(pad.Icons));
        Assert.Empty(desktop.Icons);
        File.Delete(file);
        _manager.ReconcilePaddocks();
        _manager.RemoveIconFromPaddock(pad.Id, file);
        MakeDesktopFile("notes.pdf");
        _manager.ReconcilePaddocks();
        Assert.Empty(pad.Icons);
    }

    [Fact]
    public void UndoFollowsRenameAndNeverFallsThroughToAnOlderMove()
    {
        var a = _manager.CreatePaddock("A", 0, 0, 300, 250);
        var b = _manager.CreatePaddock("B", 0, 0, 300, 250);
        var first = MakeDesktopFile("first.txt");
        var second = MakeDesktopFile("second.txt");
        foreach (var path in new[] { first, second })
        {
            _manager.AddIconToPaddock(a.Id, path);
            _manager.MoveIconBetweenPaddocks(a.Id, b.Id, path);
        }
        Assert.Null(_manager.RenameIcon(b.Id, second, "changed.txt"));
        var renamed = Path.Combine(_desktop, "changed.txt");
        Assert.Equal(1, _manager.UndoIconMove());
        Assert.Equal(renamed, Assert.Single(a.Icons).DesktopPath);
        Assert.Equal(first, Assert.Single(b.Icons).DesktopPath);
        _manager.MoveIconBetweenPaddocks(a.Id, b.Id, renamed);
        _manager.RemoveIconFromPaddock(b.Id, renamed);
        _manager.AddIconToPaddock(b.Id, renamed);
        Assert.Equal(0, _manager.UndoIconMove());
        Assert.Equal(1, _manager.LastUndoSkipped);
        Assert.Empty(a.Icons);
        Assert.True(_manager.CanUndoIconMove);
        Assert.Equal(1, _manager.UndoIconMove());
        Assert.Equal(first, Assert.Single(a.Icons).DesktopPath);
    }

    [Fact]
    public void DesktopRebuildAndExplorerRenamePreserveUndoIdentity()
    {
        var pad = _manager.CreatePaddock("A", 0, 0, 300, 250);
        var desktop = _manager.CreatePaddock("Desktop", 0, 0, 300, 250);
        desktop.IsDesktop = true;
        var file = MakeDesktopFile("old.txt");
        _manager.AddIconToPaddock(pad.Id, file);
        _manager.MoveIconBetweenPaddocks(pad.Id, desktop.Id, file);
        _manager.SetDesktopContents([MakeDesktopFile("more.txt"), file]);
        File.Move(file, file + ".new");
        _manager.RepointIcon(file, file + ".new");
        Assert.Equal(1, _manager.UndoIconMove());
        Assert.Equal(file + ".new", Assert.Single(pad.Icons).DesktopPath);
    }

    [Fact]
    public void IconsSurviveARestart()
    {
        var paddock = _manager.CreatePaddock("Apps", 0, 0, 300, 250);
        _manager.AddIconToPaddock(paddock.Id, MakeDesktopFile("app.lnk"));

        // Reload from the same settings file, as a fresh app start would.
        var reloaded = new PaddockManager(new SettingsService(_settingsPath), _iconStore);
        reloaded.ReconcilePaddocks();

        var restored = Assert.Single(reloaded.GetPaddocks());
        Assert.Equal("Apps", restored.Title);
        Assert.True(File.Exists(Assert.Single(restored.Icons).DesktopPath));
    }
}
