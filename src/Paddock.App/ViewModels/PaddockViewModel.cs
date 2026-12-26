using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Paddock.App.Helpers;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.App.ViewModels;

public class PaddockViewModel : INotifyPropertyChanged
{
    /// <summary>Height of the title strip, and of a rolled-up paddock.</summary>
    public const double TitleBarHeight = 32;
    public const double CollapsedHeight = 38;

    /// <summary>How long rolling a pad up or down takes.</summary>
    public static readonly TimeSpan RollAnimationDuration = TimeSpan.FromMilliseconds(180);

    /// <summary>Roll-up animations follow Windows' animation setting (accessibility / performance).</summary>
    public static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;

    private static readonly Color FallbackBackground = Color.FromRgb(0x12, 0x16, 0x1C);

    private readonly PaddockModel _model;
    private readonly PaddockManager _manager;
    private readonly Func<PadAppearance> _appearance;
    private bool _isRenaming;
    private string _renameText;

    // Frozen brushes, rebuilt only when the style changes.
    private Brush? _backgroundBrush;
    private Brush? _borderBrush;
    private Brush? _titleBarBrush;
    private Brush? _titleTextBrush;
    private Brush? _iconTextBrush;

    public event Action? RemoveRequested;

    public PaddockViewModel(PaddockModel model, PaddockManager manager, Func<PadAppearance> appearance)
    {
        _model = model;
        _manager = manager;
        _appearance = appearance;
        _renameText = model.Title;

        RefreshIcons();
    }

    // --- Identity ---
    public string Id => _model.Id;

    /// <summary>The Desktop pad (what no other pad holds); it cannot be deleted or filled by hand.</summary>
    public bool IsDesktop => _model.IsDesktop;

    /// <summary>Menu items that make no sense for the Desktop pad.</summary>
    public Visibility NotDesktopVisibility => _model.IsDesktop ? Visibility.Collapsed : Visibility.Visible;

    // --- Geometry (screen coordinates, device-independent pixels) ---

    public double X => _model.X;

    public double Y => _model.Y;

    public double Width => _model.Width;

    public double Height => _model.Height;

    /// <summary>
    /// Rolling a pad up only folds its height; the width it was given is kept,
    /// so the collapsed bar spans exactly the same horizontal space as the open
    /// pad and nothing beside it has to move.
    /// </summary>
    public double DisplayWidth => Width;

    public double DisplayHeight => IsRolledUp ? CollapsedHeight : Height;

    // --- Title ---
    public string Title
    {
        get => IsDesktop && _model.Title == "Desktop" ? Lang.T(_model.Title) : _model.Title;
        set
        {
            _model.Title = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TitleDisplay));
            _manager.SavePlacement();
        }
    }

    /// <summary>The title as drawn, honouring the uppercase setting.</summary>
    public string TitleDisplay => Appearance.TitleUppercase ? Title.ToUpperInvariant() : Title;

    public TitleVisibility TitleVisibility
    {
        get => _model.TitleVisibility;
        set
        {
            _model.TitleVisibility = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsTitleAlwaysVisible));
            OnPropertyChanged(nameof(IsTitleHoverVisible));
            OnPropertyChanged(nameof(IsTitleHidden));
            _manager.SavePlacement();
        }
    }

    public bool IsTitleAlwaysVisible => _model.TitleVisibility == TitleVisibility.Always;
    public bool IsTitleHoverVisible => _model.TitleVisibility == TitleVisibility.Hover;
    public bool IsTitleHidden => _model.TitleVisibility == TitleVisibility.Hidden;

    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            _isRenaming = value;
            OnPropertyChanged();
        }
    }

    public string RenameText
    {
        get => _renameText;
        set
        {
            _renameText = value;
            OnPropertyChanged();
        }
    }

    // --- State ---
    public bool IsLocked
    {
        get => _model.Locked;
        set
        {
            if (_model.Locked == value)
                return;

            _model.Locked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LockAction));
            _manager.SavePlacement();
        }
    }

    public bool IsRolledUp
    {
        get => _model.IsRolledUp;
        set
        {
            if (_model.IsRolledUp == value)
                return;

            using var save = _manager.DeferSave();
            _model.IsRolledUp = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ContentVisibility));
            OnPropertyChanged(nameof(CollapsedCountVisibility));
            OnPropertyChanged(nameof(RollUpAction));
            OnPropertyChanged(nameof(CornerRadius));
            OnPropertyChanged(nameof(InnerCornerRadius));
            OnPropertyChanged(nameof(TitleBarCornerRadius));
            OnPropertyChanged(nameof(TitleFontSize));
            OnPropertyChanged(nameof(TitleHorizontalAlignment));
            OnPropertyChanged(nameof(HoverGripVisibility));
            OnPropertyChanged(nameof(AlwaysGripVisibility));
            OnPropertyChanged(nameof(DisplayWidth));
            OnPropertyChanged(nameof(DisplayHeight));
            OnPropertyChanged(nameof(EmptyHintVisibility));
            _manager.SavePlacement();
        }
    }

    public Visibility ContentVisibility => IsRolledUp ? Visibility.Collapsed : Visibility.Visible;

    public Visibility CollapsedCountVisibility => IsRolledUp && Width >= 204 ? Visibility.Visible : Visibility.Collapsed;

    public string RollUpAction => Lang.T(IsRolledUp ? "Expand pad" : "Collapse pad");

    public string LockAction => Lang.T(IsLocked ? "Unlock position" : "Lock Position");

    public bool ExcludeFromQuickHide
    {
        get => _model.ExcludeFromQuickHide;
        set
        {
            _model.ExcludeFromQuickHide = value;
            OnPropertyChanged();
            _manager.SavePlacement();
        }
    }

    // --- Sorting ---
    public SortField SortBy
    {
        get => _model.SortBy;
        set
        {
            _manager.SortPaddockIcons(_model.Id, value, _model.SortAscending);
            OnPropertyChanged();
            RefreshIcons();
        }
    }

    public bool SortAscending
    {
        get => _model.SortAscending;
        set
        {
            _manager.SortPaddockIcons(_model.Id, _model.SortBy, value);
            OnPropertyChanged();
            RefreshIcons();
        }
    }

    // --- Styling ---

    /// <summary>
    /// Background including the configured transparency. The alpha lives in the
    /// brush rather than on the element's Opacity so that icons and labels stay
    /// fully opaque on top of a see-through panel.
    /// </summary>
    public Brush BackgroundBrush => _backgroundBrush ??= BuildBackgroundBrush();

    public Brush BorderBrush => _borderBrush ??= IsGlass
        ? PadVisuals.GlassEdge(EffectiveColor, Appearance.GlassShine)
        : PadVisuals.Solid(Appearance.BorderColor, 1, Colors.Transparent);

    /// <summary>Glass always keeps at least a hairline: the lit edge is half the effect.</summary>
    public Thickness BorderThickness => new(Appearance.MinimalChrome ? (IsGlass ? 1 : 0) : IsGlass ? Math.Max(1, Appearance.BorderThickness) : Appearance.BorderThickness);

    // --- Glass ---

    /// <summary>True when this pad is drawn as a glass material rather than a flat colour.</summary>
    public bool IsGlass => PadMaterials.IsGlass(EffectiveColor);

    /// <summary>Blur the window should ask DWM for, or null for none.</summary>
    public GlassBlur? GlassBlur => IsGlass ? Appearance.GlassBlur : null;

    public Brush SheenBrush => IsGlass
        ? PadVisuals.GlassSheen(EffectiveColor, Appearance.GlassShine)
        : Brushes.Transparent;

    // --- Resize grip ---

    public Visibility HoverGripVisibility => GripVisibility(GripMode.Hover);

    public Visibility AlwaysGripVisibility => GripVisibility(GripMode.Always);

    private Visibility GripVisibility(GripMode mode)
        => Appearance.ResizeGrip == mode && !IsRolledUp ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Distance of the grip from the corner. A rounded corner pulls it inwards
    /// by about 0.3 × radius — where the curve crosses the corner's diagonal —
    /// so the strokes always sit inside the curve, not over it.
    /// </summary>
    public Thickness GripMargin
    {
        get
        {
            var inset = 4 + BorderThickness.Right + 0.3 * Appearance.CornerRadius;
            return new Thickness(0, 0, inset, inset);
        }
    }

    /// <summary>Radius of anything drawn just inside the edge.</summary>
    public CornerRadius InnerCornerRadius => new(Math.Max(0, CornerRadius.TopLeft - BorderThickness.Left));

    public Visibility SheenVisibility => !Appearance.MinimalChrome && IsGlass && Appearance.GlassShine > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// The pad keeps its own corner radius in both states so folding it shut is
    /// a pure height change — no snap in the outline while it animates.
    /// </summary>
    public CornerRadius CornerRadius => new(IsRolledUp ? 18 : Appearance.MinimalChrome ? 12 : Appearance.CornerRadius);

    public Brush TitleBarBrush => _titleBarBrush ??=
        PadVisuals.Solid(Appearance.TitleBarColor, Appearance.TitleBarOpacity, Colors.Black);

    /// <summary>
    /// The title bar sits inside the edge, so its corners follow the inner
    /// radius; only the top corners are rounded unless the pad is rolled up.
    /// </summary>
    public CornerRadius TitleBarCornerRadius
    {
        get
        {
            var inner = InnerCornerRadius.TopLeft;
            return IsRolledUp ? new CornerRadius(inner) : new CornerRadius(inner, inner, 0, 0);
        }
    }

    public Brush TitleTextBrush => _titleTextBrush ??= PadVisuals.Solid(Appearance.TitleTextColor, 1, Colors.White);

    public double TitleFontSize => IsRolledUp ? Math.Clamp(Appearance.TitleFontSize, 12, 16) : Appearance.TitleFontSize;

    public FontFamily TitleFontFamily => PadVisuals.Font(Appearance.TitleFont);

    public HorizontalAlignment TitleHorizontalAlignment => IsRolledUp
        ? HorizontalAlignment.Left
        : PadVisuals.Align(Appearance.TitleAlignment);

    public bool ListView
    {
        get => _model.ListView;
        set
        {
            if (_model.ListView == value) return;
            _model.ListView = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IconSize));
            OnPropertyChanged(nameof(IconCellWidth));
            OnPropertyChanged(nameof(IconCellHeight));
            OnPropertyChanged(nameof(IconLabelVisibility));
            _manager.SavePlacement();
        }
    }

    public double? CustomSize => _model.Style.IconSize;
    public double? CustomOpacity => _model.Style.Opacity;
    public void SetVisualOverride(bool size, double? value)
    {
        if (size) _model.Style.IconSize = value;
        else _model.Style.Opacity = value;
        ApplyAppearance();
        _manager.SavePlacement();
    }
    private double GridSize => CustomSize is double size ? Math.Clamp(size, 24, 96) : Appearance.IconSize;
    public double IconSize => ListView ? Math.Clamp(GridSize / 2, 16, 36) : GridSize;

    public double IconCellWidth => ListView ? double.NaN : GridSize + 32;

    public double IconCellHeight => ListView ? IconSize + 10 : Appearance.ShowIconLabels ? GridSize + 40 : GridSize + 14;

    public Visibility IconLabelVisibility => ListView || Appearance.ShowIconLabels ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The desktop-style shadow under icon labels, or null for none.</summary>
    public System.Windows.Media.Effects.Effect? IconLabelEffect
        => PadVisuals.WantsLabelShadow(Appearance.LabelShadow, EffectiveColor) ? PadVisuals.LabelShadowEffect : null;

    /// <summary>Label colour picked for contrast against this pad's colour.</summary>
    public Brush IconTextBrush => _iconTextBrush ??= PadVisuals.LabelBrushFor(EffectiveColor);

    /// <summary>This pad's own colour, or null when it follows the global default.</summary>
    public string? CustomColor => _model.Style.Color;

    public string EffectiveColor => _model.Style.EffectiveColor(Appearance);

    /// <summary>
    /// Gives the pad its own colour, or null to follow the default again.
    /// Under an all-pads style (all glass / all one colour) a pad's own colour
    /// would not show, so picking one switches back to Custom.
    /// </summary>
    public void SetColor(string? hex)
    {
        _model.Style.Color = PadVisuals.Normalize(hex);
        _manager.SavePlacement();

        if (Appearance.PadStyle != PadStyleMode.Custom)
        {
            ((App)Application.Current).SetPadStyle(PadStyleMode.Custom);
            return;
        }

        ApplyAppearance();
    }

    /// <summary>Re-reads the global appearance after it changed in Settings.</summary>
    public void ApplyAppearance()
    {
        InvalidateBrushes();
        OnPropertyChanged(string.Empty);
    }

    private PadAppearance Appearance => _appearance();

    // --- Icons ---
    public ObservableCollection<IconViewModel> Icons { get; } = new();

    /// <summary>
    /// Drops the cached view model for <paramref name="path"/> (any case) so
    /// the next refresh builds a fresh one — used after a rename, which can
    /// change the label or only the spelling of the path.
    /// </summary>
    public void ForgetIcon(string path)
    {
        for (var i = Icons.Count - 1; i >= 0; i--)
        {
            if (PathEquals(Icons[i].FullPath, path))
                Icons.RemoveAt(i);
        }
    }

    /// <summary>Shows the "drag icons here" hint while a paddock is empty.</summary>
    public Visibility EmptyHintVisibility => !IsRolledUp && Icons.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public void RefreshIcons()
    {
        var desired = PaddockManager.GetSortedIcons(_model);

        if (MatchesCurrentIcons(desired))
            return;

        ReconcileIcons(desired);

        OnPropertyChanged(nameof(EmptyHintVisibility));
        OnPropertyChanged(nameof(IconCount));
    }

    /// <summary>
    /// Brings the icon list in line with <paramref name="desired"/> using the
    /// fewest possible collection changes: existing view models are kept (so
    /// their icons, cached or still loading, survive), and dropping one file into
    /// a full paddock costs a single insert rather than a full rebuild.
    /// </summary>
    private void ReconcileIcons(List<IconEntry> desired)
    {
        var wanted = new HashSet<string>(
            desired.Select(entry => entry.DesktopPath),
            StringComparer.OrdinalIgnoreCase);

        for (var i = Icons.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Icons[i].FullPath))
                Icons.RemoveAt(i);
        }

        for (var index = 0; index < desired.Count; index++)
        {
            var path = desired[index].DesktopPath;

            if (index < Icons.Count && PathEquals(Icons[index].FullPath, path))
                continue;

            var existing = IndexOfIcon(path, index);

            if (existing >= 0)
                Icons.Move(existing, index);
            else
                Icons.Insert(index, new IconViewModel(desired[index]));
        }

        while (Icons.Count > desired.Count)
        {
            Icons.RemoveAt(Icons.Count - 1);
        }
    }

    private int IndexOfIcon(string path, int startAt)
    {
        for (var i = startAt; i < Icons.Count; i++)
        {
            if (PathEquals(Icons[i].FullPath, path))
                return i;
        }

        return -1;
    }

    private static bool PathEquals(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the grid already shows exactly these items in this order. The
    /// store watcher fires for Paddock's own moves too, so "nothing changed" is
    /// the common case and should cost nothing.
    /// </summary>
    private bool MatchesCurrentIcons(List<IconEntry> desired)
    {
        if (desired.Count != Icons.Count)
            return false;

        for (var i = 0; i < desired.Count; i++)
        {
            if (!PathEquals(desired[i].DesktopPath, Icons[i].FullPath))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Takes the items described by a drop into this paddock — they stay where
    /// they are; the pad points at them. Returns the id of the paddock the
    /// items came from, when they came from another paddock.
    /// </summary>
    public string? HandleDrop(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(IconDragData)))
        {
            return e.Data.GetData(typeof(IconDragData)) is IconDragData data ? MoveDroppedIcons(data) : null;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files)
                return null;

            AddIcons(files);
        }

        return null;
    }

    private string? MoveDroppedIcons(IconDragData data)
    {
        if (data.SourcePaddockId == Id)
            return null;

        if (_manager.MoveIconsBetweenPaddocks(data.SourcePaddockId, Id, data.DesktopPaths) == 0)
            return null;

        RefreshIcons();
        return data.SourcePaddockId;
    }

    /// <summary>Adds a single item, moving it off the desktop.</summary>
    public void AddIcon(string path)
    {
        _manager.AddIconToPaddock(Id, path);
        RefreshIcons();
    }

    /// <summary>
    /// Adds several items in one pass: one settings write and one grid refresh
    /// for the whole batch, however many items there are.
    /// </summary>
    public void AddIcons(IEnumerable<string> paths)
    {
        using (_manager.DeferSave())
        {
            foreach (var path in paths)
            {
                _manager.AddIconToPaddock(Id, path);
            }
        }

        RefreshIcons();
    }

    /// <summary>Returns the items to the desktop in a single layout update.</summary>
    public void EjectIcons(IEnumerable<string> paths)
    {
        using (_manager.DeferSave())
        {
            foreach (var path in paths)
                _manager.EjectIcon(Id, path);
        }

        RefreshIcons();
    }

    // --- Geometry updates ---

    public void UpdatePosition(double x, double y)
    {
        _model.X = x;
        _model.Y = y;
        OnPropertyChanged(nameof(X));
        OnPropertyChanged(nameof(Y));
        _manager.SavePlacement();
    }

    public void UpdateSize(double width, double height)
    {
        _model.Width = width;
        _model.Height = height;
        OnPropertyChanged(nameof(Width));
        OnPropertyChanged(nameof(DisplayWidth));
        OnPropertyChanged(nameof(CollapsedCountVisibility));
        OnPropertyChanged(nameof(Height));
        OnPropertyChanged(nameof(DisplayHeight));
        _manager.SavePlacement();
    }

    // --- Commands ---

    public void BeginRenameTitle()
    {
        RenameText = Title;
        IsRenaming = true;
    }

    public void CommitRename()
    {
        if (!string.IsNullOrWhiteSpace(RenameText))
            Title = RenameText.Trim();

        IsRenaming = false;
    }

    public void CancelRename()
    {
        RenameText = Title;
        IsRenaming = false;
    }

    public void ToggleRollUp()
    {
        IsRolledUp = !IsRolledUp;
    }

    /// <summary>Raised by the × button: put the pad away, contents and all.</summary>
    public event Action? HideRequested;

    public void Hide() => HideRequested?.Invoke();

    public int IconCount => Icons.Count;

    public void Remove()
    {
        RemoveRequested?.Invoke();
    }

    private Brush BuildBackgroundBrush() => IsGlass
        ? PadVisuals.GlassFill(EffectiveColor, CustomOpacity ?? Appearance.GlassTint)
        : PadVisuals.Solid(EffectiveColor, CustomOpacity ?? Appearance.PadOpacity, FallbackBackground);

    /// <summary>Forces the cached brushes to be rebuilt on next use.</summary>
    private void InvalidateBrushes()
    {
        _backgroundBrush = null;
        _borderBrush = null;
        _titleBarBrush = null;
        _titleTextBrush = null;
        _iconTextBrush = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Payload for dragging selected icons out of a paddock — into another paddock, or out
/// to the desktop.
/// </summary>
[Serializable]
public class IconDragData
{
    public required string SourcePaddockId { get; init; }
    public required string[] DesktopPaths { get; init; }
}
