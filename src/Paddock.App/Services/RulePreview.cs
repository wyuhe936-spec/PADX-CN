using System.IO;
using Paddock.Core.Models;
using Paddock.Core.Services;
using Paddock.Shell;

namespace Paddock.App.Services;

internal static class RulePreview
{
    public static List<SortPad> Targets(PaddockManager manager) =>
        manager.GetPaddocks().Where(p => !p.IsDesktop && !p.Hidden)
            .Select(p => new SortPad(p.Id, p.Title, p.Icons.Take(80).Select(i => i.DesktopPath).ToArray())).ToList();

    public static Task<List<SortChoice>> ScanAsync(List<string> paths, List<AutoSortRule> rules,
        List<SortPad> pads, AppSettings settings)
    {
        var memory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (settings.RememberSorting)
            foreach (var kv in settings.SortMemory) memory[kv.Key] = kv.Value;
        var enabled = rules.ToList();
        return Task.Run(() =>
        {
            var engine = new SmartSort(pads, enabled, memory);
            var results = new List<SortChoice>();
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal)
                        || !(File.Exists(path) || Directory.Exists(path))) continue;
                    var info = ShortcutReader.DescribeForRule(path);
                    string? product = null;
                    var program = info.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ? path : info.Target;
                    if (program != null && program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        && Path.IsPathFullyQualified(program) && !ShortcutReader.IsNetworkPath(program) && File.Exists(program))
                    {
                        try { product = System.Diagnostics.FileVersionInfo.GetVersionInfo(program).ProductName; }
                        catch (Exception) { /* The file name is enough for local matching. */ }
                    }
                    if (info.Target is { } target && Path.IsPathFullyQualified(target) && !ShortcutReader.IsNetworkPath(target))
                        info = info with { TargetIsFolder = Directory.Exists(target) };
                    results.Add(engine.Choose(info with { Details = product }) with { Product = product });
                }
                catch (Exception) { Log.Warn("Skipping unreadable item while sorting."); }
            }
            return results;
        });
    }
}
