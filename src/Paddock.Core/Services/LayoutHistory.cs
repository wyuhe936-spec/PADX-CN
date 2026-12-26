using System.Text.Json;
using Paddock.Core.Models;

namespace Paddock.Core.Services;

public record LayoutItem(string Id, string Title, PadPlacement Bounds);
public record LayoutSnapshot(DateTimeOffset Time, string Screen, LayoutItem[] Items);

public sealed class LayoutHistory(string file)
{
    private const int Limit = 40;
    private readonly List<LayoutSnapshot> _entries = [];
    public IReadOnlyList<LayoutSnapshot> Entries => _entries;

    public void Load()
    {
        if (!File.Exists(file)) return;
        var entries = JsonSerializer.Deserialize<LayoutSnapshot[]>(File.ReadAllText(file)) ?? [];
        _entries.Clear();
        _entries.AddRange(entries.Where(e => e?.Items is { Length: > 0 } &&
            e.Items.All(i => i?.Bounds is { Width: > 0, Height: > 0 } && !string.IsNullOrEmpty(i.Id)))
            .Take(Limit));
    }

    public bool Capture(IEnumerable<PaddockModel> pads, string screen)
    {
        var items = pads.OrderBy(p => p.Id).Select(p =>
            new LayoutItem(p.Id, p.Title, new(p.X, p.Y, p.Width, p.Height))).ToArray();
        if (items.Length == 0 || (_entries.FirstOrDefault() is { } last &&
            last.Screen == screen && last.Items.SequenceEqual(items))) return false;
        var next = new LayoutSnapshot(DateTimeOffset.Now, screen, items);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries.Prepend(next).Take(Limit)));
        File.Move(temp, file, true);
        _entries.Insert(0, next);
        if (_entries.Count > Limit) _entries.RemoveAt(Limit);
        return true;
    }

    public static int Restore(LayoutSnapshot snapshot, IEnumerable<PaddockModel> pads)
    {
        int count = 0;
        foreach (var pad in pads)
        {
            if (snapshot.Items.FirstOrDefault(i => i.Id == pad.Id) is not { } item) continue;
            (pad.X, pad.Y, pad.Width, pad.Height) = item.Bounds;
            count++;
        }
        return count;
    }
}
