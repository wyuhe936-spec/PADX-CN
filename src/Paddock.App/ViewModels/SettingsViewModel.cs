using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Paddock.App.Helpers;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.App.ViewModels;

/// <summary>
/// Backs the settings window. Appearance changes are applied to the live pads
/// immediately; writing settings.json is debounced so dragging a slider does
/// not rewrite the file on every tick.
/// </summary>
public class SettingsViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>Everything the live preview binds to, refreshed on any appearance change.</summary>
    private static readonly string[] PreviewProperties =
    [
        nameof(PreviewBackground), nameof(PreviewBorderBrush), nameof(PreviewBorderThickness),
        nameof(PreviewCornerRadius), nameof(PreviewTitleBarBrush), nameof(PreviewTitleBarCornerRadius),
        nameof(PreviewTitleBrush), nameof(PreviewTitleFont), nameof(PreviewTitleAlignment),
        nameof(PreviewTitle), nameof(PreviewLabelBrush), nameof(PreviewLabelVisibility),
        nameof(PreviewIconSize), nameof(PreviewCellWidth), nameof(PreviewSheen),
        nameof(PreviewSheenVisibility), nameof(PreviewBlurVisibility), nameof(PreviewBlurRadius),
        nameof(IsGlass), nameof(GlassOptionsOpacity), nameof(PreviewGripVisibility), nameof(PreviewGripMargin), nameof(PreviewLabelEffect),
    ];

    private readonly SettingsService _settings;
    private readonly DispatcherTimer _saveTimer;
    private string _hotkeyStatus = string.Empty;

    public SettingsViewModel(SettingsService settings)
    {
        _settings = settings;
        _saveTimer = new DispatcherTimer { Interval = SaveDelay };
        _saveTimer.Tick += (_, _) => FlushSave();
    }

    private static App CurrentApp => (App)Application.Current;

    private AppSettings S => _settings.Settings;

    private PadAppearance A => _settings.Settings.Appearance;

    public string Version => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";

    // ===== General =====

    public bool StartWithWindows
    {
        get => S.StartWithWindows;
        set
        {
            S.StartWithWindows = value;
            CurrentApp.StartupManager.SetStartupEnabled(value);
            Changed();
        }
    }

    /// <summary>The main screen now and its ★ default config, e.g. "2560×1440 · ★ office".</summary>
    public string ScreenDefault
    {
        get
        {
            var screen = Helpers.ScreenHelper.MainResolution();
            var name = CurrentApp.Configs.DefaultFor(screen);
            return $"{ConfigStore.Display(screen)} · {(name is null ? Lang.T("last session") : "★ " + name)}";
        }
    }

    public bool CtrlDragCreatesPad
    {
        get => S.CtrlDragCreatesPad;
        set
        {
            S.CtrlDragCreatesPad = value;
            CurrentApp.UpdateDesktopDrawing();
            Changed();
        }
    }

    public bool SnapEnabled
    {
        get => S.SnapEnabled;
        set { S.SnapEnabled = value; Changed(); }
    }

    public double IntelligentSpacing
    {
        get => S.IntelligentSpacing;
        set { S.IntelligentSpacing = Math.Round(value); Changed(); }
    }

    public string RollUpExpandMode
    {
        get => S.RollUpExpandMode;
        set { S.RollUpExpandMode = value; Changed(); }
    }

    /// <summary>The selected language code, or "auto" to follow Windows.</summary>
    public string Language
    {
        get => S.Language;
        set
        {
            if (S.Language == value)
                return;

            S.Language = value;
            Changed();

            var wanted = value == Lang.Auto ? Lang.ForWindows() : value;
            if (wanted == Lang.Code)
                return;

            // After the click has finished: the dialog would otherwise interrupt the radio button.
            Application.Current.Dispatcher.InvokeAsync(() =>
            {
                FlushSave();
                if (Views.DigitalDialog.Confirm("Language", "padx restarts to switch the language.", "RESTART", "LATER"))
                    CurrentApp.Restart();
            });
        }
    }

    /// <summary>"single" or "double".</summary>
    public string IconOpenMode
    {
        get => S.IconOpenMode;
        set { S.IconOpenMode = value; Changed(); }
    }

    // ===== Search =====

    public bool SearchBoxAlwaysVisible
    {
        get => S.SearchBoxAlwaysVisible;
        set
        {
            S.SearchBoxAlwaysVisible = value;
            CurrentApp.ApplySearchBox(fitPads: true);
            Changed();
        }
    }

    /// <summary>"top" or "bottom".</summary>
    public string SearchBoxPosition
    {
        get => S.SearchBoxPosition;
        set
        {
            S.SearchBoxPosition = value;
            CurrentApp.ApplySearchBox(fitPads: true);
            Changed();
        }
    }

    /// <summary>"color" or "glass".</summary>
    public string SearchBoxStyle
    {
        get => S.SearchBoxStyle;
        set
        {
            S.SearchBoxStyle = value;
            CurrentApp.ApplySearchBox(fitPads: false);
            Changed();
            OnPropertyChanged(nameof(IsSearchColor));
            OnPropertyChanged(nameof(SearchBoxOpacity));
            OnPropertyChanged(nameof(SearchOpacityLabel));
            OnPropertyChanged(nameof(SearchOpacityHint));
        }
    }

    /// <summary>Colour and opacity only mean something for a coloured box.</summary>
    public bool IsSearchColor => !string.Equals(S.SearchBoxStyle, "glass", StringComparison.OrdinalIgnoreCase);

    public string SearchBoxColor
    {
        get => S.SearchBoxColor;
        set
        {
            S.SearchBoxColor = value;
            CurrentApp.ApplySearchBox(fitPads: false);
            Changed();
        }
    }

    /// <summary>
    /// One slider for both looks: the colour's opacity (30–100 %), or how
    /// strongly the glass is tinted (0–90 %).
    /// </summary>
    public double SearchBoxOpacity
    {
        get => (IsSearchColor ? S.SearchBoxOpacity : S.SearchGlassOpacity) * 100;
        set
        {
            if (IsSearchColor)
                S.SearchBoxOpacity = Math.Clamp(value / 100, 0.3, 1);
            else
                S.SearchGlassOpacity = Math.Clamp(value / 100, 0, 0.9);

            CurrentApp.ApplySearchBox(fitPads: false);
            Changed();
        }
    }

    public string SearchOpacityLabel => Lang.T(IsSearchColor ? "Opacity" : "Glass tint");

    public string SearchOpacityHint => Lang.T(IsSearchColor
        ? "how solid the box is"
        : "how dark the glass is when in use; at rest it is half that");

    public bool SearchOffersWeb
    {
        get => S.SearchOffersWeb;
        set { S.SearchOffersWeb = value; Changed(); }
    }

    /// <summary>"google.com.tr" — which Google the web row uses here.</summary>
    public string SearchGoogleDomain => WebSearch.GoogleDomain(Views.SearchWindow.Country);

    // ===== Auto mode =====

    private AutoModeSettings Auto => S.AutoMode;

    public double MaxIconsPerRow
    {
        get => Auto.MaxIconsPerRow;
        set { Auto.MaxIconsPerRow = (int)Math.Round(value); Changed(); }
    }

    public double MinItemsPerPad
    {
        get => Auto.MinItemsPerPad;
        set { Auto.MinItemsPerPad = (int)Math.Round(value); Changed(); }
    }

    public AutoColorMode AutoColorMode
    {
        get => Auto.ColorMode;
        set { Auto.ColorMode = value; Changed(); }
    }

    public AutoStartCorner AutoStartCorner
    {
        get => Auto.StartCorner;
        set { Auto.StartCorner = value; Changed(); }
    }

    public bool LockCreatedPads
    {
        get => Auto.LockCreatedPads;
        set { Auto.LockCreatedPads = value; Changed(); }
    }

    public bool IncludeAllUsersDesktop
    {
        get => Auto.IncludeAllUsersDesktop;
        set { Auto.IncludeAllUsersDesktop = value; Changed(); }
    }

    public bool IncludeSystemIcons
    {
        get => Auto.IncludeSystemIcons;
        set { Auto.IncludeSystemIcons = value; Changed(); }
    }

    public bool AnimateAutoMode
    {
        get => Auto.Animate;
        set { Auto.Animate = value; Changed(); }
    }

    // ===== Shortcuts =====

    public string ToggleHotkey
    {
        get => S.QuickHideHotkey;
        set { S.QuickHideHotkey = value; S.QuickHideEnabled = true; HotkeysChanged(); }
    }

    public string NewPadHotkey
    {
        get => S.NewPadHotkey;
        set { S.NewPadHotkey = value; HotkeysChanged(); }
    }

    public string PinAppHotkey
    {
        get => S.PinAppHotkey;
        set { S.PinAppHotkey = value; HotkeysChanged(); }
    }

    public string RollUpAllHotkey
    {
        get => S.RollUpAllHotkey;
        set { S.RollUpAllHotkey = value; HotkeysChanged(); }
    }

    public string ShowHiddenHotkey
    {
        get => S.ShowHiddenHotkey;
        set { S.ShowHiddenHotkey = value; HotkeysChanged(); }
    }

    public string SettingsHotkey
    {
        get => S.SettingsHotkey;
        set { S.SettingsHotkey = value; HotkeysChanged(); }
    }

    public string SearchHotkey
    {
        get => S.SearchHotkey;
        set { S.SearchHotkey = value; HotkeysChanged(); }
    }

    /// <summary>Warning shown when a shortcut is already owned by another app.</summary>
    public string HotkeyStatus
    {
        get => _hotkeyStatus;
        private set { _hotkeyStatus = value; OnPropertyChanged(); }
    }

    // ===== Appearance: pad =====

    public string PadColor
    {
        get => A.PadColor;
        set { A.PadColor = value; AppearanceChanged(); }
    }

    public double PadOpacity
    {
        get => A.PadOpacity;
        set { A.PadOpacity = Math.Round(value, 2); AppearanceChanged(); }
    }

    // ===== Appearance: glass =====

    /// <summary>Glass options only matter when the default colour is glass, or a pad uses it.</summary>
    public bool IsGlass => PadMaterials.IsGlass(PreviewColor);

    /// <summary>The colour the preview pad shows: the default colour, unless every pad is switched to glass.</summary>
    private string PreviewColor => A.PadStyle == PadStyleMode.Glass ? PadMaterials.Glass : A.PadColor;

    public PadStyleMode PadStyle
    {
        get => A.PadStyle;
        set { A.PadStyle = value; AppearanceChanged(); }
    }

    /// <summary>Re-reads everything, e.g. after the pad style was switched from the tray.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    public double GlassOptionsOpacity => IsGlass ? 1 : 0.6;

    public GlassBlur GlassBlur
    {
        get => A.GlassBlur;
        set { A.GlassBlur = value; AppearanceChanged(); }
    }

    public double GlassTint
    {
        get => A.GlassTint;
        set { A.GlassTint = Math.Round(value, 2); AppearanceChanged(); }
    }

    public double GlassShine
    {
        get => A.GlassShine;
        set { A.GlassShine = Math.Round(value, 2); AppearanceChanged(); }
    }

    public double CornerRadius
    {
        get => A.CornerRadius;
        set { A.CornerRadius = Math.Round(value); AppearanceChanged(); }
    }

    public string BorderColor
    {
        get => A.BorderColor;
        set { A.BorderColor = value; AppearanceChanged(); }
    }

    public double BorderThickness
    {
        get => A.BorderThickness;
        set { A.BorderThickness = Math.Clamp(Math.Round(value), 0, PadAppearance.MaxBorderThickness); AppearanceChanged(); }
    }

    public GripMode ResizeGrip
    {
        get => A.ResizeGrip;
        set { A.ResizeGrip = value; AppearanceChanged(); }
    }

    // ===== Appearance: title bar =====

    public string TitleBarColor
    {
        get => A.TitleBarColor;
        set { A.TitleBarColor = value; AppearanceChanged(); }
    }

    public double TitleBarOpacity
    {
        get => A.TitleBarOpacity;
        set { A.TitleBarOpacity = Math.Round(value, 2); AppearanceChanged(); }
    }

    public string TitleTextColor
    {
        get => A.TitleTextColor;
        set { A.TitleTextColor = value; AppearanceChanged(); }
    }

    public double TitleFontSize
    {
        get => A.TitleFontSize;
        set { A.TitleFontSize = Math.Round(value); AppearanceChanged(); }
    }

    public TitleAlignment TitleAlignment
    {
        get => A.TitleAlignment;
        set { A.TitleAlignment = value; AppearanceChanged(); }
    }

    public string TitleFont
    {
        get => A.TitleFont;
        set { A.TitleFont = value; AppearanceChanged(); }
    }

    public bool TitleUppercase
    {
        get => A.TitleUppercase;
        set { A.TitleUppercase = value; AppearanceChanged(); }
    }

    // ===== Appearance: icons =====

    public double IconSize
    {
        get => A.IconSize;
        set { A.IconSize = value; AppearanceChanged(); }
    }

    public LabelShadow LabelShadow
    {
        get => A.LabelShadow;
        set { A.LabelShadow = value; AppearanceChanged(); }
    }

    public System.Windows.Media.Effects.Effect? PreviewLabelEffect
        => PadVisuals.WantsLabelShadow(A.LabelShadow, PreviewColor) ? PadVisuals.LabelShadowEffect : null;

    public bool ShowIconLabels
    {
        get => A.ShowIconLabels;
        set { A.ShowIconLabels = value; AppearanceChanged(); }
    }

    /// <summary>Puts every appearance value back to its default (pad colours are kept).</summary>
    public void ResetAppearance()
    {
        S.Appearance = new PadAppearance();
        AppearanceChanged();
        OnPropertyChanged(string.Empty);
    }

    // ===== Live preview =====

    public Brush PreviewBackground => IsGlass
        ? PadVisuals.GlassFill(PreviewColor, A.GlassTint)
        : PadVisuals.Solid(PreviewColor, A.PadOpacity, Colors.Black);

    public Brush PreviewBorderBrush => IsGlass
        ? PadVisuals.GlassEdge(PreviewColor, A.GlassShine)
        : PadVisuals.Solid(A.BorderColor, 1, Colors.Transparent);

    public Thickness PreviewBorderThickness => new(IsGlass ? Math.Max(1, A.BorderThickness) : A.BorderThickness);

    public Brush PreviewSheen => IsGlass ? PadVisuals.GlassSheen(PreviewColor, A.GlassShine) : Brushes.Transparent;

    public Visibility PreviewSheenVisibility => IsGlass ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The preview fakes the desktop blur with a blurred copy of its own backdrop.</summary>
    public Visibility PreviewBlurVisibility => IsGlass && A.GlassBlur != GlassBlur.Off ? Visibility.Visible : Visibility.Collapsed;

    public double PreviewBlurRadius => A.GlassBlur == GlassBlur.Strong ? 28 : 12;
    public System.Windows.CornerRadius PreviewCornerRadius => new(A.CornerRadius);
    public Brush PreviewTitleBarBrush => PadVisuals.Solid(A.TitleBarColor, A.TitleBarOpacity, Colors.Black);

    public System.Windows.CornerRadius PreviewTitleBarCornerRadius
    {
        get
        {
            var inner = Math.Max(0, A.CornerRadius - A.BorderThickness);
            return new System.Windows.CornerRadius(inner, inner, 0, 0);
        }
    }

    public Brush PreviewTitleBrush => PadVisuals.Solid(A.TitleTextColor, 1, Colors.White);
    public FontFamily PreviewTitleFont => PadVisuals.Font(A.TitleFont);
    public HorizontalAlignment PreviewTitleAlignment => PadVisuals.Align(A.TitleAlignment);
    public string PreviewTitle => Lang.T(A.TitleUppercase ? "WORKSPACE" : "Workspace");
    public Brush PreviewLabelBrush => PadVisuals.LabelBrushFor(PreviewColor);
    public Visibility PreviewLabelVisibility => A.ShowIconLabels ? Visibility.Visible : Visibility.Collapsed;
    public double PreviewIconSize => A.IconSize;
    public double PreviewCellWidth => A.IconSize + 32;

    /// <summary>The preview is always "hovered", so it shows the grip unless it is off.</summary>
    public Visibility PreviewGripVisibility => A.ResizeGrip == GripMode.Off ? Visibility.Collapsed : Visibility.Visible;

    public Thickness PreviewGripMargin
    {
        get
        {
            var edge = IsGlass ? Math.Max(1, A.BorderThickness) : A.BorderThickness;
            var inset = 4 + edge + 0.3 * A.CornerRadius;
            return new Thickness(0, 0, inset, inset);
        }
    }

    // ===== Plumbing =====

    /// <summary>Saves (debounced) and notifies the caller's binding.</summary>
    private void Changed([CallerMemberName] string? name = null)
    {
        ScheduleSave();
        OnPropertyChanged(name);
    }

    private void AppearanceChanged([CallerMemberName] string? name = null)
    {
        CurrentApp.Host?.ApplyAppearance();
        foreach (var property in PreviewProperties)
            OnPropertyChanged(property);

        Changed(name);
    }

    private void HotkeysChanged([CallerMemberName] string? name = null)
    {
        var failed = CurrentApp.RegisterHotkeys();
        HotkeyStatus = failed.Count == 0
            ? string.Empty
            : Lang.F("! In use by another app: {0}", string.Join(", ", failed));

        Changed(name);
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes any pending change now — called on the timer and when the window closes.</summary>
    public void FlushSave()
    {
        if (!_saveTimer.IsEnabled)
            return;

        _saveTimer.Stop();
        _settings.Save();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
