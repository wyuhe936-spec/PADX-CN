using Paddock.Core.Models;

namespace Paddock.Core.Services;

public static class DisplayLayouts
{
    // Do not snapshot the whole configuration. Icon moves and other edits must survive switching back.
    public static bool Switch(PaddockModel pad, string key)
    {
        if (pad.DisplayKey == key || string.IsNullOrWhiteSpace(key)) return false;
        if (pad.DisplayKey is { Length: > 0 } previous)
        {
            var saved = pad.OtherDisplays ??= new();
            saved[previous] = new(pad.X, pad.Y, pad.Width, pad.Height);
            if (saved.Remove(key, out var bounds) && bounds is { Width: > 0, Height: > 0 })
                (pad.X, pad.Y, pad.Width, pad.Height) = bounds;
        }
        pad.DisplayKey = key;
        return true;
    }
}
