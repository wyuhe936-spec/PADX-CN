using Paddock.Core.Models;

namespace Paddock.Core.Services;

public class PaddockManager
{
    private const int IconsPerRow = 4;
    private const int MoveHistoryLimit = 20;

    private readonly SettingsService _settingsService;
    private readonly IconStore? _iconStore;
    private readonly List<IconMove> _moveHistory = new();

    public PaddockManager(SettingsService settingsService)
        : this(settingsService, null)
    {
    }

    /// <summary>
    /// Pads hold their items in place: the manager only keeps the lists of
    /// paths, it never moves a file. <paramref name="iconStore"/> (null in
    /// tests) knows where the desktop is.
    /// </summary>
    public PaddockManager(SettingsService settingsService, IconStore? iconStore)
    {
        _settingsService = settingsService;
        _iconStore = iconStore;
    }

    /// <summary>Where the desktop is, or <c>null</c> for in-memory use.</summary>
    public IconStore? Store => _iconStore;

    /// <summary>
    /// True when a pad (hidden ones included) holds this item. The Desktop pad
    /// does not count: it shows exactly what no other pad holds.
    /// </summary>
    public bool IsInAnyPad(string path)
        => GetPaddocks().Any(p => !p.IsDesktop && FindEntry(p, path) is not null);

    /// <summary>The Desktop pad, if there is one yet.</summary>
    public PaddockModel? GetDesktopPad() => GetPaddocks().FirstOrDefault(p => p.IsDesktop);

    /// <summary>
    /// Sets the Desktop pad's contents to <paramref name="paths"/>, in that
    /// order. Returns the paths that were not in it before (new arrivals);
    /// saves only when something changed.
    /// </summary>
    public IReadOnlyList<string> SetDesktopContents(IReadOnlyList<string> paths)
    {
        var pad = GetDesktopPad();
        if (pad is null)
            return [];

        var previous = new Dictionary<string, IconEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in pad.Icons)
            previous.TryAdd(entry.DesktopPath, entry);
        var before = previous.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (before.Count == paths.Count && paths.Select((p, i) => PathsEqual(p, pad.Icons[i].DesktopPath)).All(same => same))
            return [];

        var arrived = paths.Where(p => !before.Contains(p)).ToList();
        pad.Icons = paths.Select((p, i) =>
        {
            var item = previous.GetValueOrDefault(p) ?? new IconEntry
            {
                DesktopPath = p, Managed = _iconStore?.IsOnDesktop(p) == true
            };
            item.GridPosition = new GridPosition { Row = i / IconsPerRow, Col = i % IconsPerRow };
            return item;
        }).ToList();

        SaveLayout();
        return arrived;
    }

    private static bool PathsEqual(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public List<PaddockModel> GetPaddocks()
    {
        return _settingsService.GetActiveCorral().Paddocks;
    }

    public PaddockModel CreatePaddock(string title, double x, double y, double width, double height)
    {
        // No style overrides: a new pad follows the global appearance.
        var paddock = new PaddockModel
        {
            Title = title,
            X = x,
            Y = y,
            Width = width,
            Height = height,
        };

        _settingsService.GetActiveCorral().Paddocks.Add(paddock);
        SaveLayout();

        return paddock;
    }

    /// <summary>
    /// Re-adds a previously removed pad with its original id, geometry and
    /// settings but no icons — the caller puts its items back. Used to undo an
    /// Auto Organize and to load a config.
    /// </summary>
    public PaddockModel RestorePaddock(PaddockModel snapshot)
    {
        var paddock = new PaddockModel
        {
            Id = snapshot.Id,
            Title = snapshot.Title,
            TitleVisibility = snapshot.TitleVisibility,
            X = snapshot.X,
            Y = snapshot.Y,
            Width = snapshot.Width,
            Height = snapshot.Height,
            Style = new PaddockStyle { Color = snapshot.Style.Color, IconSize = snapshot.Style.IconSize, Opacity = snapshot.Style.Opacity },
            DisplayKey = snapshot.DisplayKey,
            OtherDisplays = snapshot.OtherDisplays is null ? null : new(snapshot.OtherDisplays),
            Locked = snapshot.Locked,
            IsRolledUp = snapshot.IsRolledUp,
            ExcludeFromQuickHide = snapshot.ExcludeFromQuickHide,
            Hidden = snapshot.Hidden,
            IsDesktop = snapshot.IsDesktop,
            SortBy = snapshot.SortBy,
            SortAscending = snapshot.SortAscending,
            ListView = snapshot.ListView,
            MissingIcons = snapshot.MissingIcons?.ToList(),
        };

        GetPaddocks().Add(paddock);
        SaveLayout();
        return paddock;
    }

    public PaddockModel? GetPaddock(string id)
    {
        return GetPaddocks().FirstOrDefault(p => p.Id == id);
    }

    /// <summary>
    /// Deletes a paddock. Its items never left the desktop, so they simply
    /// show on it again.
    /// </summary>
    public bool DeletePaddock(string id)
    {
        var paddocks = GetPaddocks();
        var paddock = paddocks.FirstOrDefault(p => p.Id == id);
        if (paddock is null)
            return false;

        paddocks.Remove(paddock);
        SaveLayout();
        return true;
    }

    /// <summary>
    /// Adds an item to a paddock — the item stays where it is; the pad only
    /// remembers its path. An item lives in one pad at a time, so it leaves any
    /// other pad holding it. Returns the new entry, or the existing one when
    /// the item was already in this paddock.
    /// </summary>
    public IconEntry? AddIconToPaddock(string paddockId, string path)
    {
        var paddock = GetPaddock(paddockId);
        if (paddock is null || string.IsNullOrWhiteSpace(path))
            return null;

        var existing = FindEntry(paddock, path);
        if (existing is not null)
            return existing;

        // A stale path (deleted behind our back) would be a phantom icon.
        if (_iconStore is not null && !IconStore.ItemExists(path))
            return null;

        foreach (var pad in GetPaddocks())
            pad.MissingIcons?.RemoveAll(i => PathsEqual(i.Entry.DesktopPath, path));

        foreach (var other in GetPaddocks().Where(p => p != paddock))
        {
            if (FindEntry(other, path) is { } elsewhere)
                other.Icons.Remove(elsewhere);
        }

        var entry = new IconEntry
        {
            DesktopPath = path,
            Managed = _iconStore?.IsOnDesktop(path) == true,
            GridPosition = GetNextGridPosition(paddock)
        };

        paddock.Icons.Add(entry);
        SaveLayout();
        return entry;
    }

    /// <summary>Forgets an icon without touching the file on disk.</summary>
    public void RemoveIconFromPaddock(string paddockId, string path)
    {
        var paddock = GetPaddock(paddockId);
        if (paddock is null)
            return;

        var icon = FindEntry(paddock, path);
        if (paddock.MissingIcons?.RemoveAll(i => PathsEqual(i.Entry.DesktopPath, path)) > 0 || icon is not null)
        {
            if (icon is not null)
                paddock.Icons.Remove(icon);
            SaveLayout();
        }
    }

    /// <summary>
    /// Takes an item out of a paddock. A desktop item shows on the desktop
    /// again (it never left it). Returns its path, or <c>null</c> when the pad
    /// did not hold it.
    /// </summary>
    public string? EjectIcon(string paddockId, string path)
    {
        var paddock = GetPaddock(paddockId);
        var icon = paddock is null ? null : FindEntry(paddock, path);
        if (icon is null)
            return null;

        paddock!.Icons.Remove(icon);
        SaveLayout();
        return icon.DesktopPath;
    }

    /// <summary>
    /// An item was renamed or moved outside padx (Explorer, another program):
    /// every pad holding it follows. Returns true when a pad held it.
    /// </summary>
    public bool RepointIcon(string oldPath, string newPath)
    {
        var changed = false;

        foreach (var paddock in GetPaddocks())
        {
            if (FindEntry(paddock, oldPath) is { } icon)
            {
                icon.DesktopPath = newPath;
                changed = true;
            }
        }

        if (changed)
            SaveLayout();

        return changed;
    }

    /// <summary>
    /// Renames the item behind an icon in place and updates its entry.
    /// Returns an error message, or null on success.
    /// </summary>
    public string? RenameIcon(string paddockId, string path, string newFileName, Func<string, object?[], string>? format = null)
    {
        string Message(string text, params object?[] args) => (format ?? string.Format)(text, args);

        var paddock = GetPaddock(paddockId);
        var icon = paddock is null ? null : FindEntry(paddock, path);
        if (icon is null)
            return Message("That icon is no longer in this pad.");

        newFileName = newFileName.Trim();
        if (newFileName.Length == 0 || newFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return Message("A name can't be empty or contain any of these: \\ / : * ? \" < > |");

        var folder = Path.GetDirectoryName(icon.DesktopPath);
        if (folder is null)
            return Message("That item can't be renamed.");

        // Normalise both sides so a path written with other separators (a
        // hand-edited settings file) still compares equal to the real item.
        var current = Path.GetFullPath(icon.DesktopPath);
        var target = Path.GetFullPath(Path.Combine(folder, newFileName));
        if (string.Equals(target, current, StringComparison.Ordinal))
            return null;

        // A change of case only is fine; anything else must not overwrite.
        if (!string.Equals(target, current, StringComparison.OrdinalIgnoreCase) && IconStore.ItemExists(target))
            return Message("There is already an item called \"{0}\".", newFileName);

        try
        {
            if (Directory.Exists(current))
                Directory.Move(current, target);
            else
                File.Move(current, target);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not rename '{icon.DesktopPath}' to '{newFileName}'.", ex);
            return Message("Windows would not rename it: {0}", ex.Message);
        }

        icon.DesktopPath = target;
        SaveLayout();
        return null;
    }

    public void MoveIconBetweenPaddocks(string sourcePaddockId, string targetPaddockId, string path)
        => MoveIconsBetweenPaddocks(sourcePaddockId, targetPaddockId, [path]);

    public int MoveIconsBetweenPaddocks(string sourcePaddockId, string targetPaddockId, IEnumerable<string> paths)
    {
        var source = GetPaddock(sourcePaddockId);
        var target = GetPaddock(targetPaddockId);
        if (source is null || target is null || source.Id == target.Id)
            return 0;

        var entries = new List<MovedIcon>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (FindEntry(source, path) is { } entry && FindEntry(target, path) is null)
                entries.Add(new MovedIcon(entry, source.Icons.IndexOf(entry), entry.GridPosition));
        }

        if (entries.Count == 0)
            return 0;

        foreach (var item in entries)
        {
            source.Icons.Remove(item.Entry);
            item.Entry.InLastSort = false;
            item.Entry.SortBatch = 0;
            RememberChoice(item.Entry.DesktopPath, target);
            item.Entry.GridPosition = GetNextGridPosition(target);
            target.Icons.Add(item.Entry);
        }

        _moveHistory.Add(new IconMove(source, target, entries));
        if (_moveHistory.Count > MoveHistoryLimit)
            _moveHistory.RemoveAt(0);
        SaveLayout();
        return entries.Count;
    }

    public void RememberChoice(string path, PaddockModel target)
    {
        var settings = _settingsService.Settings;
        if (!settings.RememberSorting) return;
        var name = Path.GetFileName(path).ToUpperInvariant();
        settings.SortMemory[name] = target.IsDesktop ? "" : target.Title;
        if (settings.SortMemory.Count > 2000) settings.SortMemory.Remove(settings.SortMemory.Keys.First());
    }

    public bool CanUndoIconMove => _moveHistory.Count > 0;
    public int LastUndoSkipped { get; private set; }

    /// <summary>One request consumes at most one move, even if it has gone stale.</summary>
    public int UndoIconMove()
    {
        LastUndoSkipped = 0;
        if (_moveHistory.Count > 0)
        {
            var move = _moveHistory[^1];
            _moveHistory.RemoveAt(_moveHistory.Count - 1);
            LastUndoSkipped = move.Entries.Count;
            if (!IsCurrentMove(move))
                return 0;

            var restored = 0;
            foreach (var item in move.Entries.OrderBy(entry => entry.Index))
            {
                var path = item.Entry.DesktopPath;
                var current = FindEntry(move.Target, path);
                if (current != item.Entry
                    || (move.Target.IsDesktop && IsInAnyPad(path))
                    || FindEntry(move.Source, path) is not null
                    || (_iconStore is not null && !IconStore.ItemExists(path)))
                    continue;

                move.Target.Icons.Remove(current);
                item.Entry.GridPosition = item.Position;
                RememberChoice(path, move.Source);
                move.Source.Icons.Insert(Math.Min(item.Index, move.Source.Icons.Count), item.Entry);
                restored++;
            }

            LastUndoSkipped -= restored;
            if (restored > 0)
                SaveLayout();
            return restored;
        }

        return 0;
    }

    private bool IsCurrentMove(IconMove move)
        => GetPaddock(move.Source.Id) == move.Source && GetPaddock(move.Target.Id) == move.Target;

    private sealed record MovedIcon(IconEntry Entry, int Index, GridPosition Position);

    private sealed record IconMove(PaddockModel Source, PaddockModel Target, List<MovedIcon> Entries);

    /// <summary>
    /// File.Exists cannot distinguish deletion from a disconnected drive.
    /// Hide unavailable entries, preserving the assignment outside the live grid.
    /// </summary>
    public bool ReconcilePaddocks(bool checkMissing = true)
    {
        if (_iconStore is null)
            return false;

        using var batch = DeferSave();
        var changed = checkMissing && RestoreAvailableIcons(IconStore.ItemExists);
        var hidden = false;
        foreach (var paddock in GetPaddocks().Where(p => !p.IsDesktop))
        {
            var touched = false;
            var occupied = paddock.MissingIcons?.OrderBy(m => m.Index).ToArray() ?? [];
            for (int i = paddock.Icons.Count - 1; i >= 0; i--)
            {
                var entry = paddock.Icons[i];
                if (IconStore.ItemExists(entry.DesktopPath))
                    continue;
                // Other offline items still occupy their original logical slots.
                var pending = paddock.MissingIcons ??= [];
                var slot = i;
                foreach (var missing in occupied)
                {
                    if (missing.Index > slot)
                        break;
                    slot++;
                }
                pending.Add(new MissingIcon(entry, slot));
                paddock.Icons.RemoveAt(i);
                touched = true;
            }
            if (!touched)
                continue;

            ReassignGridPositions(paddock);
            hidden = true;
        }

        if (hidden)
            SaveLayout();

        return changed || hidden;
    }

    public bool RestoreAvailableIcons(Func<string, bool> available)
    {
        var changed = false;
        foreach (var pad in GetPaddocks().Where(p => !p.IsDesktop && p.MissingIcons is { Count: > 0 }))
        {
            var pending = pad.MissingIcons!;
            var before = pending.Count;
            foreach (var missing in pending.OrderBy(i => i.Index).ToArray())
            {
                var path = missing.Entry.DesktopPath;
                if (!available(path))
                    continue;
                pending.Remove(missing);
                if (!IsInAnyPad(path))
                {
                    GetDesktopPad()?.Icons.RemoveAll(i => PathsEqual(i.DesktopPath, path));
                    var slot = missing.Index - pending.Count(m => m.Index < missing.Index);
                    pad.Icons.Insert(Math.Clamp(slot, 0, pad.Icons.Count), missing.Entry);
                }
                changed = true;
            }
            if (pending.Count == 0)
                pad.MissingIcons = null;
            if (pending.Count != before)
                ReassignGridPositions(pad);
        }
        if (changed)
            SaveLayout();
        return changed;
    }

    /// <summary>
    /// Sort icons within a paddock by the specified field and direction.
    /// </summary>
    public void SortPaddockIcons(string paddockId, SortField sortBy, bool ascending)
    {
        var paddock = GetPaddock(paddockId);
        if (paddock is null)
            return;

        paddock.SortBy = sortBy;
        paddock.SortAscending = ascending;

        paddock.Icons = GetSortedIcons(paddock);
        ReassignGridPositions(paddock);
        SaveLayout();
    }

    /// <summary>
    /// Get the sorted icons list for a paddock without modifying the model.
    /// </summary>
    public static List<IconEntry> GetSortedIcons(PaddockModel paddock)
    {
        return paddock.SortBy switch
        {
            SortField.Name => paddock.SortAscending
                ? paddock.Icons.OrderBy(i => Path.GetFileNameWithoutExtension(i.DesktopPath), StringComparer.OrdinalIgnoreCase).ToList()
                : paddock.Icons.OrderByDescending(i => Path.GetFileNameWithoutExtension(i.DesktopPath), StringComparer.OrdinalIgnoreCase).ToList(),

            SortField.FileType => paddock.SortAscending
                ? paddock.Icons.OrderBy(i => Path.GetExtension(i.DesktopPath), StringComparer.OrdinalIgnoreCase).ToList()
                : paddock.Icons.OrderByDescending(i => Path.GetExtension(i.DesktopPath), StringComparer.OrdinalIgnoreCase).ToList(),

            SortField.DateModified => SortByFileDate(paddock.Icons, paddock.SortAscending),
            SortField.FileSize => SortByFileSize(paddock.Icons, paddock.SortAscending),
            _ => paddock.Icons.ToList()
        };
    }

    public void SaveLayout()
    {
        _settingsService.Save();
        LayoutChanged?.Invoke();
    }

    /// <summary>
    /// Raised whenever pads change — contents, places, sizes. The desktop
    /// listens: what is in no pad shows on it, around the pads.
    /// </summary>
    public event Action? LayoutChanged;

    // Moving a window does not change the set of desktop files.
    public event Action? PlacementChanged;
    public void SavePlacement()
    {
        _settingsService.Save();
        PlacementChanged?.Invoke();
    }

    /// <summary>
    /// Batches the settings writes of a bulk operation into a single write.
    /// Dispose the returned scope to flush.
    /// </summary>
    public IDisposable DeferSave() => _settingsService.DeferSave();

    private static IconEntry? FindEntry(PaddockModel paddock, string path)
        => paddock.Icons.FirstOrDefault(i =>
            string.Equals(i.DesktopPath, path, StringComparison.OrdinalIgnoreCase));

    private static List<IconEntry> SortByFileDate(List<IconEntry> icons, bool ascending)
    {
        return ascending
            ? icons.OrderBy(i => GetFileDate(i.DesktopPath)).ToList()
            : icons.OrderByDescending(i => GetFileDate(i.DesktopPath)).ToList();
    }

    private static List<IconEntry> SortByFileSize(List<IconEntry> icons, bool ascending)
    {
        return ascending
            ? icons.OrderBy(i => GetFileSize(i.DesktopPath)).ToList()
            : icons.OrderByDescending(i => GetFileSize(i.DesktopPath)).ToList();
    }

    private static DateTime GetFileDate(string path)
    {
        try { return File.GetLastWriteTime(path); }
        catch { return DateTime.MinValue; }
    }

    private static long GetFileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private static void ReassignGridPositions(PaddockModel paddock)
    {
        for (var i = 0; i < paddock.Icons.Count; i++)
        {
            paddock.Icons[i].GridPosition = new GridPosition
            {
                Row = i / IconsPerRow,
                Col = i % IconsPerRow
            };
        }
    }

    private static GridPosition GetNextGridPosition(PaddockModel paddock)
    {
        var count = paddock.Icons.Count;
        return new GridPosition
        {
            Row = count / IconsPerRow,
            Col = count % IconsPerRow
        };
    }
}
