using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace Paddock.Core.Services;

// The only data contract that can cross the network. Never serialize a DesktopItemInfo.
public sealed class SortRequest
{
    public const int MaxItems = 50;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex Sensitive = new(
        @"\d{5}|密[码钥]|口令|秘密|身份证|客户|银行|财务|工资|薪资|病历|个人|隐私|合同|机密|token|secret|password|api.?key|sk[-_]|private|credential|passport|[\p{C}@:/\\?&=]|[a-z0-9]{22}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static string? Safe(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 56 || Sensitive.IsMatch(text)) return null;
        var filtered = Regex.Replace(text, @"[^\p{L}\p{N} ._+-]", " ").Trim();
        return filtered.Length >= 2 ? filtered : null;
    }

    public sealed record Candidate(string Label, string CacheKey, int[] Rows);
    public List<Candidate> Pending { get; } = [];
    private readonly Dictionary<int, string> _targets = [];
    private readonly Dictionary<int, string> _labels = [];
    public string Payload => JsonSerializer.Serialize(new
    {
        categories = _labels,
        items = Pending.Select((item, index) => new { id = index + 1, name = item.Label })
    }, Json);

    public SortRequest(IReadOnlyList<SortPad> pads, List<SortChoice> choices, bool enhanced, Func<string, string?> lookup)
    {
        var groups = pads.Select(p => (p.Id, Label: Safe(enhanced ? p.Title : SmartSort.PrivacyLabel(p.Title))))
            .Where(p => p.Label != null).GroupBy(p => p.Label!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups.Where(g => g.Count() == 1).Take(30))
        {
            int id = _targets.Count + 1;
            _targets[id] = group.Single().Id;
            _labels[id] = group.Key;
        }
        if (_targets.Count == 0) return;
        var candidates = new Dictionary<string,List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < choices.Count; i++)
        {
            var choice = choices[i];
            if (choice.Target != null || choice.Reason == "手动保留" || choice.File.IsFolder || choice.File.TargetIsFolder) continue;
            string? label = Safe(choice.Product);
            if (enhanced && label == null && Safe(Path.GetFileName(choice.File.Path)) is { } name)
                label = Regex.Replace(name, @"\d+", "#");
            if (label == null) continue;
            if (!candidates.TryGetValue(label, out var rows)) candidates[label] = rows = [];
            rows.Add(i);
        }
        var context = JsonSerializer.Serialize(new { enhanced, _labels, _targets });
        foreach (var (label, rows) in candidates)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context + label)));
            var target = lookup(hash);
            if (target == null)
            {
                if (Pending.Count < MaxItems) Pending.Add(new(label, hash, rows.ToArray()));
            }
            else if (_targets.ContainsValue(target))
            {
                foreach (var row in rows) choices[row] = choices[row] with { Target = target, Reason = "AI 缓存" };
            }
        }
    }

    public Dictionary<int,string> Validate(string answer)
    {
        using var document = JsonDocument.Parse(answer);
        var root = document.RootElement;
        if (root.EnumerateObject().Count() != 1 || !root.TryGetProperty("results", out var pairs)
            || pairs.ValueKind != JsonValueKind.Array || pairs.GetArrayLength() > Pending.Count)
            throw new InvalidDataException();
        var result = new Dictionary<int,string>();
        foreach (var pair in pairs.EnumerateArray())
        {
            if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() != 2) throw new InvalidDataException();
            int index = pair[0].GetInt32() - 1;
            int category = pair[1].GetInt32();
            if (index < 0 || index >= Pending.Count || category != 0 && !_targets.ContainsKey(category)
                || !result.TryAdd(index, category == 0 ? "" : _targets[category])) throw new InvalidDataException();
        }
        return result;
    }
}
