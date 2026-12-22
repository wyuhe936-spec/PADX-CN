using System.Windows;
using Paddock.App.Helpers;
using Paddock.App.Views;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.App.Services;

/// <summary>Sort loose icons into existing pads. Arranging windows is a separate command.</summary>
internal sealed class AutoOrganizer
{
    internal static readonly Dictionary<AutoCategory, string> CategoryColors = new()
    {
        [AutoCategory.System] = "#1E2A3A",
        [AutoCategory.Folders] = "#4A3B12",
        [AutoCategory.Documents] = "#10233F",
        [AutoCategory.Media] = "#2E1A3D",
        [AutoCategory.Office] = "#12355B",
        [AutoCategory.Browsers] = "#0E3B43",
        [AutoCategory.Links] = "#0B3A4A",
        [AutoCategory.Communication] = "#2A1F55",
        [AutoCategory.Development] = "#133A2A",
        [AutoCategory.Remote] = "#1F3A3A",
        [AutoCategory.Design] = "#4A2511",
        [AutoCategory.Games] = "#3D1520",
        [AutoCategory.Utilities] = "#2B2F36",
        [AutoCategory.Apps] = "#1B2433",
        [AutoCategory.Archives] = "#3A3A1A",
        [AutoCategory.Installers] = "#2A2F3A",
        [AutoCategory.Other] = "#12161C",
    };

    private readonly App _app;
    private bool _busy;

    public AutoOrganizer(App app) => _app = app;
    private PaddockHost Host => _app.Host!;
    private PaddockManager Manager => _app.PaddockManager;

    public async Task<string> RunAsync(List<AutoSortRule>? draft = null)
    {
        if (_busy) return Lang.T("Checking desktop items…");
        _busy = true;
        try
        {
            var settings = _app.Settings.Settings;
            var rules = draft ?? (settings.AutoSortRules.Count > 0
                ? settings.AutoSortRules : DesktopRules.Defaults(Manager.GetPaddocks().Where(p => !p.Hidden)));
            if (!rules.Any(r => DesktopRules.IsValid(r) && Manager.GetPaddock(r.TargetPaddockId) is { IsDesktop: false, Hidden: false }))
                return Lang.T("Choose targets under Settings > Auto Mode first.");
            _app.Host?.SyncDesktopPad(false, preserveBounds: true);
            var desktop = Manager.GetDesktopPad();
            var paths = desktop?.Icons.Select(i => i.DesktopPath).Where(_app.DesktopIconService.IsDesktopItem).ToList() ?? [];
            var matches = await RulePreview.ScanAsync(paths, rules);
            if (_app.Dispatcher.HasShutdownStarted || Manager.GetDesktopPad() != desktop || _app.Settings.Settings != settings)
                return Lang.T("The pads changed. Reopen settings and preview again.");
            var count = DesktopRules.Apply(Manager, matches);
            if (count > 0)
            {
                _app.Host?.RefreshAll();
                _app.Host?.SyncDesktopPad(false, preserveBounds: true);
            }
            Log.Info($"Sorted {count} loose item(s) into existing pads.");
            return count > 0 ? Lang.F("Sorted {0} item(s) into existing pads.", count)
                : Lang.T("No matching unassigned items. Nothing changed.");
        }
        catch (Exception ex)
        {
            Log.Error("Auto organize failed.", ex);
            return Lang.T("Auto organize failed");
        }
        finally { _busy = false; }
    }

    public int Undo()
    {
        var count = DesktopRules.Undo(Manager);
        if (count > 0)
        {
            _app.Host?.SyncDesktopPad(false, preserveBounds: true);
            _app.Host?.RefreshAll();
            Log.Info($"Undid last sort: {count} item(s) returned.");
        }
        return count;
    }

    /// <summary>The older first-free-spot packing; it can flow around locked pads.</summary>
    private static List<PlacedRect> PlanFreeform(
        List<(double Width, double Height)> sizes, LayoutBounds bounds, List<PlacedRect> obstacles,
        double gap, bool hasSystem, AutoStartCorner corner)
    {
        var rects = new List<PlacedRect>();
        var remaining = sizes.ToList();

        if (hasSystem)
        {
            var system = AutoLayoutPlanner.Place([remaining[0]], bounds, obstacles, gap, AutoStartCorner.TopLeft)[0];
            rects.Add(system);
            obstacles = [.. obstacles, system];
            remaining.RemoveAt(0);
        }

        rects.AddRange(AutoLayoutPlanner.Place(remaining, bounds, obstacles, gap, corner));
        return rects;
    }

    public void ArrangePads()
    {
        if (_busy || _app.Host is null)
            return;

        var settings = _app.Settings.Settings;
        var auto = settings.AutoMode;

        var visible = Host.Windows.Where(w => w.IsVisible)
            .Select(w => Manager.GetPaddock(w.ViewModel.Id))
            .OfType<PaddockModel>()
            .ToList();

        var movable = visible.Where(p => !p.Locked).ToList();
        if (movable.Count == 0)
        {
            DigitalDialog.Inform("Arrange pads", "There are no unlocked pads to arrange.");
            return;
        }

        // The System pad (built-in icons) keeps its top-left place.
        var system = movable.FirstOrDefault(p =>
            string.Equals(p.Title, IconCategorizer.Title(AutoCategory.System), StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Title, Lang.T(IconCategorizer.Title(AutoCategory.System)), StringComparison.OrdinalIgnoreCase));
        if (system is not null)
        {
            movable.Remove(system);
            movable.Insert(0, system);
        }

        // Every pad keeps the size it has now — its own rows and columns of
        // icons — and only moves (a rolled-up pad counts as its title strip).
        var sizes = movable
            .Select(p => (p.Width, p.IsRolledUp ? ViewModels.PaddockViewModel.TitleBarHeight : p.Height))
            .ToList();

        var obstacles = visible.Where(p => p.Locked)
            .Select(p => new PlacedRect(p.X, p.Y, p.Width, p.IsRolledUp ? ViewModels.PaddockViewModel.TitleBarHeight : p.Height))
            .ToList();

        var workArea = SystemParameters.WorkArea;
        var bounds = new LayoutBounds(workArea.Left, workArea.Top, workArea.Width, workArea.Height);
        var gap = Math.Max(8, settings.IntelligentSpacing);

        var rects = AutoLayoutPlanner.PlanGridFixedSizes(sizes, bounds, gap, auto.StartCorner, keepFirst: system is not null);
        if (rects is null || rects.Any(r => obstacles.Any(o => r.Intersects(o, gap / 2))))
            rects = PlanFreeform(sizes, bounds, obstacles, gap, system is not null, auto.StartCorner);

        using (Manager.DeferSave())
        {
            for (var i = 0; i < movable.Count; i++)
            {
                movable[i].X = rects[i].X;
                movable[i].Y = rects[i].Y;
                Manager.SaveLayout();
                Host.FindWindow(movable[i].Id)?.ApplyModelBounds();
            }
        }
        Log.Info($"Arrange pads: {movable.Count} pad(s) arranged, {obstacles.Count} locked pad(s) left in place.");
    }

    internal static PadMetrics CurrentMetrics(PadAppearance a)
    {
        var edge = Math.Max(1, a.BorderThickness);
        var cellWidth = a.IconSize + 32 + 4;
        var cellHeight = (a.ShowIconLabels ? a.IconSize + 40 : a.IconSize + 14) + 4;

        // +2 of slack so rounding never wraps the last column or adds a scrollbar.
        return new PadMetrics(cellWidth, cellHeight, 2 * edge + 6 + 4 + 2, 2 * edge + 36 + 6 + 2, 140);
    }

}
