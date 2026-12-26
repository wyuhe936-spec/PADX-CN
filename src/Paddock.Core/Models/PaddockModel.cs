namespace Paddock.Core.Models;

public class PaddockModel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "New Pad";
    public TitleVisibility TitleVisibility { get; set; } = TitleVisibility.Hover;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 300;
    public double Height { get; set; } = 250;
    // X/Y/Width/Height are always the live placement. Only inactive screens need a copy.
    public string? DisplayKey { get; set; }
    public Dictionary<string, PadPlacement>? OtherDisplays { get; set; }
    public PaddockStyle Style { get; set; } = new();
    public List<IconEntry> Icons { get; set; } = new();
    // Keep the original slot while a path is missing, even across restarts.
    public List<MissingIcon>? MissingIcons { get; set; }
    public bool Locked { get; set; }
    public bool IsRolledUp { get; set; }
    public bool ExcludeFromQuickHide { get; set; }

    /// <summary>Put away with its × button; brought back with "Show Hidden Pads".</summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// The Desktop pad: there is always exactly one. It shows every desktop
    /// item that is in no other pad — its list is worked out, not kept — and
    /// it is out of sight while that is nothing.
    /// </summary>
    public bool IsDesktop { get; set; }
    public SortField SortBy { get; set; } = SortField.Name;
    public bool SortAscending { get; set; } = true;
    public bool ListView { get; set; }
}

public sealed record MissingIcon(IconEntry Entry, int Index);

public sealed record PadPlacement(double X, double Y, double Width, double Height);

public enum TitleVisibility
{
    Always,
    Hover,
    Hidden
}

public enum SortField
{
    Name,
    DateModified,
    FileType,
    FileSize,

    /// <summary>Keep the order the icons were added in (the System pad uses this).</summary>
    Manual
}
