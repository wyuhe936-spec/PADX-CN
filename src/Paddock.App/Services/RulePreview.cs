using System.IO;
using Paddock.Core.Models;
using Paddock.Core.Services;
using Paddock.Shell;

namespace Paddock.App.Services;

internal static class RulePreview
{
    public static Task<List<RuleMatch>> ScanAsync(List<string> paths, List<AutoSortRule> rules) => Task.Run(() =>
    {
        var matches = new List<RuleMatch>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(path) && DesktopRules.Match(ShortcutReader.DescribeForRule(path), rules) is { } match)
                    matches.Add(match);
            }
            catch (Exception ex)
            {
                Log.Warn($"Skipping unreadable desktop item: {ex.Message}");
            }
        }
        return matches;
    });
}
