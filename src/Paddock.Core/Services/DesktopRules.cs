using Paddock.Core.Models;

namespace Paddock.Core.Services;

public sealed record RuleMatch(string Path, string TargetId);

public static class DesktopRules
{
    public static List<AutoSortRule> Defaults(IEnumerable<PaddockModel> pads)
    {
        string Find(params string[] names)
        {
            var matches = pads.Where(p => !p.IsDesktop && names.Contains(p.Title.Trim(), StringComparer.OrdinalIgnoreCase)).ToList();
            return matches.Count == 1 ? matches[0].Id : "";
        }
        var docs = Find("文档文件", "文档", "Documents");
        var ai = Find("AI 工具", "AI工具", "AI Tools");
        return
        [
            new() { TargetPaddockId = docs, MatchType = RuleMatchType.Extension,
                Pattern = "doc, docx, docm, dot, dotx, dotm, xls, xlsx, xlsm, xlsb, xlt, xltx, xltm, csv, pdf" },
            new() { TargetPaddockId = ai, MatchType = RuleMatchType.ShortcutName,
                Pattern = "ChatGPT, Codex, Claude, Gemini, DeepSeek, 豆包, Doubao, Kimi, 通义千问, 千问, 元宝, Grok, Grok Bot, Copilot, Cursor, Antigravity, OpenCode, Qoder, Qoder CN, WorkBuddy, LibTV, Muse, Sharkode, 像素蛋糕" },
            new() { TargetPaddockId = ai, MatchType = RuleMatchType.ShortcutDomain,
                Pattern = "chatgpt.com, chat.openai.com, claude.ai, gemini.google.com, deepseek.com, doubao.com, kimi.com, kimi.moonshot.cn, qianwen.com, qwen.ai, yuanbao.tencent.com, grok.com, copilot.microsoft.com, perplexity.ai, cursor.com" }
        ];
    }

    public static string[] Terms(string pattern) =>
        (pattern ?? "").Split([',', '，', ';', '；', '\r', '\n', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool IsValid(AutoSortRule rule)
    {
        var terms = Terms(rule.Pattern);
        return !string.IsNullOrWhiteSpace(rule.TargetPaddockId) && terms.Length > 0 && terms.All(term => rule.MatchType switch
        {
            RuleMatchType.Extension => term.TrimStart('.').Length > 0 && term.TrimStart('.').All(char.IsLetterOrDigit),
            RuleMatchType.ShortcutDomain => term.Contains('.') && Uri.CheckHostName(term) == UriHostNameType.Dns,
            RuleMatchType.ShortcutName => true,
            _ => false
        });
    }

    public static RuleMatch? Match(DesktopItemInfo item, IEnumerable<AutoSortRule> rules)
    {
        if (item.IsFolder || item.TargetIsFolder || Path.GetFileName(item.Path).StartsWith("~$", StringComparison.Ordinal))
            return null;

        var ext = item.Extension.ToLowerInvariant();
        var shortcut = ext is ".lnk" or ".url" or ".website";
        var program = ext == ".lnk" && item.Target?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true
            ? Path.GetFileNameWithoutExtension(item.Target) : null;
        var host = shortcut && Uri.TryCreate(item.Target, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            ? url.Host.TrimEnd('.') : null;
        foreach (var rule in rules)
        {
            if (!IsValid(rule))
                continue;
            foreach (var term in Terms(rule.Pattern))
            {
                var matches = rule.MatchType switch
                {
                    RuleMatchType.Extension => ext.Equals("." + term.TrimStart('.'), StringComparison.OrdinalIgnoreCase),
                    RuleMatchType.ShortcutName => shortcut && (term.Equals(item.Name, StringComparison.OrdinalIgnoreCase)
                        || term.Equals(program, StringComparison.OrdinalIgnoreCase)),
                    RuleMatchType.ShortcutDomain => host != null && (host.Equals(term, StringComparison.OrdinalIgnoreCase)
                        || host.EndsWith("." + term, StringComparison.OrdinalIgnoreCase)),
                    _ => false
                };
                if (matches)
                    return new RuleMatch(item.Path, rule.TargetPaddockId);
            }
        }
        return null;
    }

    // Re-check membership after asynchronous inspection. Explicit user moves win.
    public static int Apply(PaddockManager manager, IEnumerable<RuleMatch> matches)
    {
        var count = 0;
        if (manager.GetDesktopPad() is not { } desktop)
            return 0;
        using var batch = manager.DeferSave();
        var batchId = Math.Max(DateTime.UtcNow.Ticks, Latest(manager) + 1);
        foreach (var match in matches)
        {
            if (manager.GetPaddock(match.TargetId) is { IsDesktop: false, Hidden: false }
                && desktop.Icons.Any(i => string.Equals(i.DesktopPath, match.Path, StringComparison.OrdinalIgnoreCase))
                && !manager.IsInAnyPad(match.Path)
                && manager.AddIconToPaddock(match.TargetId, match.Path) is { } added)
            {
                added.SortBatch = batchId;
                count++;
            }
        }
        if (count > 0)
        {
            var entries = manager.GetPaddocks().SelectMany(p => p.Icons.Concat(
                (p.MissingIcons ?? []).Select(m => m.Entry))).ToList();
            var keep = entries.Select(Batch).Distinct().OrderDescending().Take(20).ToHashSet();
            foreach (var entry in entries.Where(i => !keep.Contains(Batch(i))))
            {
                entry.InLastSort = false;
                entry.SortBatch = 0;
            }
            manager.SaveLayout();
        }
        return count;
    }

    private static long Batch(IconEntry entry) => entry.InLastSort ? 1 : entry.SortBatch;
    private static long Latest(PaddockManager manager) => manager.GetPaddocks()
        .Where(p => !p.IsDesktop).SelectMany(p => p.Icons).Select(Batch).DefaultIfEmpty().Max();

    public static int UndoCount(PaddockManager manager)
    {
        var latest = Latest(manager);
        return latest == 0 ? 0 : manager.GetPaddocks().Where(p => !p.IsDesktop)
            .Sum(p => p.Icons.Count(i => Batch(i) == latest));
    }

    public static int Undo(PaddockManager manager)
    {
        if (manager.GetDesktopPad() is not { } desktop) return 0;
        using var batch = manager.DeferSave();
        var count = 0;
        var latest = Latest(manager);
        if (latest == 0) return 0;
        foreach (var pad in manager.GetPaddocks().Where(p => !p.IsDesktop))
        {
            foreach (var entry in pad.Icons.Where(i => Batch(i) == latest).ToArray())
            {
                entry.InLastSort = false;
                entry.SortBatch = 0;
                pad.Icons.Remove(entry);
                desktop.Icons.Add(entry);
                count++;
            }
        }
        if (count > 0) manager.SaveLayout();
        return count;
    }
}

// Track the physical desktop, including assigned files. Ejecting an icon from a
// pad or undoing a move must not cause the rule to immediately put it back.
public sealed class DesktopArrivals
{
    private HashSet<string>? _previous;
    private PaddockModel? _desktop;

    public List<string> Update(PaddockManager manager, IEnumerable<string> files)
    {
        var desktop = manager.GetDesktopPad();
        if (_previous is null || _desktop != desktop)
        {
            _desktop = desktop;
            _previous = manager.GetPaddocks().SelectMany(p => p.Icons).Select(i => i.DesktopPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var current = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var arrivals = current.Where(path => !_previous.Contains(path) && !manager.IsInAnyPad(path)).ToList();
        _previous = current;
        return arrivals;
    }
}
