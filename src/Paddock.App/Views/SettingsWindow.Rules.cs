using System.IO;
using System.Windows;
using System.Windows.Controls;
using Paddock.App.Helpers;
using Paddock.App.Services;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.App.Views;

public partial class SettingsWindow
{
    private readonly List<AutoSortRule> _draft = [];
    private List<RuleMatch>? _preview;
    private int _revision;

    private static List<PaddockModel> Targets() =>
        CurrentApp.PaddockManager.GetPaddocks().Where(p => !p.IsDesktop && !p.Hidden).ToList();

    private void LoadRules(bool defaults = false)
    {
        var settings = CurrentApp.Settings.Settings;
        RuleRows.Children.Clear();
        _draft.Clear();
        var rules = defaults || settings.AutoSortRules.Count == 0 ? DesktopRules.Defaults(Targets()) : settings.AutoSortRules;
        foreach (var rule in rules)
            AddRule(new AutoSortRule { Pattern = rule.Pattern, MatchType = rule.MatchType, TargetPaddockId = rule.TargetPaddockId });
        ResetPreview();
        RefreshRuleState();
    }

    private void RefreshRuleState()
    {
        var enabled = CurrentApp.Settings.Settings.AutoSortEnabled;
        RulesSwitch.IsChecked = enabled;
        RuleStatus.Text = Lang.T(enabled ? "Enabled" : "Disabled");
        RefreshUndo();
    }

    private void RefreshUndo()
    {
        var count = DesktopRules.UndoCount(CurrentApp.PaddockManager);
        UndoSort.Content = count == 0 ? Lang.T("Undo last sort") : Lang.F("Undo last sort ({0})", count);
        UndoSort.IsEnabled = count > 0 && SortNow.IsEnabled;
        UndoSort.Opacity = UndoSort.IsEnabled ? 1 : 0.5;
    }

    private void AddRule(AutoSortRule rule)
    {
        _draft.Add(rule);
        var row = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
        var header = new DockPanel();
        var remove = new Button { Content = "×", ToolTip = Lang.T("Remove rule"), Style = (Style)FindResource("D.Button") };
        remove.Click += (_, _) =>
        {
            RuleRows.Children.Remove(row);
            _draft.Remove(rule);
            ResetPreview();
        };
        DockPanel.SetDock(remove, Dock.Right);
        header.Children.Add(remove);
        var types = new Dictionary<RuleMatchType, string>
        {
            [RuleMatchType.Extension] = Lang.T("File extensions"),
            [RuleMatchType.ShortcutName] = Lang.T("Shortcut or program name"),
            [RuleMatchType.ShortcutDomain] = Lang.T("Shortcut domain")
        };
        var type = new ComboBox
        {
            Style = (Style)FindResource("RuleChoice"),
            Width = 180, ItemsSource = types, DisplayMemberPath = "Value", SelectedValuePath = "Key",
            SelectedValue = rule.MatchType, ToolTip = Lang.T("Match by")
        };
        type.SelectionChanged += (_, _) =>
        {
            if (type.SelectedValue is RuleMatchType value)
                rule.MatchType = value;
            ResetPreview();
        };
        header.Children.Add(type);
        header.Children.Add(new TextBlock { Text = "  →  ", Style = (Style)FindResource("D.Label"), VerticalAlignment = VerticalAlignment.Center });
        var target = new ComboBox
        {
            Style = (Style)FindResource("RuleChoice"),
            ItemsSource = Targets(), DisplayMemberPath = "Title", SelectedValuePath = "Id", SelectedValue = rule.TargetPaddockId,
            ToolTip = Lang.T("Choose a visible pad"), Margin = new Thickness(0, 0, 6, 0)
        };
        target.SelectionChanged += (_, _) =>
        {
            rule.TargetPaddockId = target.SelectedValue as string ?? "";
            ResetPreview();
        };
        header.Children.Add(target);
        row.Children.Add(header);
        var terms = new TextBox
        {
            Style = (Style)FindResource("D.Field"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Text = rule.Pattern, Margin = new Thickness(0, 4, 0, 0), MaxLength = 4096,
            ToolTip = Lang.T("Enter extensions, exact names or domains without https://")
        };
        terms.TextChanged += (_, _) =>
        {
            rule.Pattern = terms.Text;
            ResetPreview();
        };
        row.Children.Add(terms);
        RuleRows.Children.Add(row);
        ResetPreview();
    }

    private void ResetPreview()
    {
        _revision++;
        _preview = null;
        RuleMessage.Text = "";
        SortStatus.Text = "";
        RuleConfirmation.Visibility = Visibility.Collapsed;
    }

    private void AddRule_Click(object sender, RoutedEventArgs e) => AddRule(new AutoSortRule());
    private void DefaultRules_Click(object sender, RoutedEventArgs e) => LoadRules(defaults: true);

    private bool ValidateDraft()
    {
        if (ValidRules()) return true;
        SortStatus.Text = Lang.T("Choose a visible pad and enter valid terms for every rule. Use domains without https://.");
        return false;
    }

    private void RulesSwitch_Click(object sender, RoutedEventArgs e)
    {
        var enabled = RulesSwitch.IsChecked == true;
        if (enabled && !ValidateDraft()) { RefreshRuleState(); return; }
        var app = CurrentApp;
        if (enabled)
        {
            // Establish the baseline before the switch goes live.
            app.Host?.SyncDesktopPad(false, preserveBounds: true);
            app.Settings.Settings.AutoSortRules = CopyRules();
        }
        app.Settings.Settings.AutoSortEnabled = enabled;
        app.Settings.Save();
        ResetPreview();
        RefreshRuleState();
        SortStatus.Text = Lang.T(enabled ? "Only future arrivals will be sorted." : "Automatic sorting stopped. Existing icons are unchanged.");
    }

    private void SaveRules_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateDraft()) return;
        CurrentApp.Settings.Settings.AutoSortRules = CopyRules();
        CurrentApp.Settings.Save();
        ResetPreview();
        SortStatus.Text = Lang.T("Rules saved. Switch unchanged.");
    }

    private async void RunAutoOrganize_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateDraft() || CurrentApp.AutoOrganizer is not { } organizer) return;
        ResetPreview();
        SortNow.IsEnabled = false;
        RefreshUndo();
        SortStatus.Text = Lang.T("Checking desktop items…");
        try { SortStatus.Text = await organizer.RunAsync(CopyRules()); }
        finally { SortNow.IsEnabled = true; RefreshUndo(); }
    }

    private void UndoSort_Click(object sender, RoutedEventArgs e)
    {
        ResetPreview();
        var count = CurrentApp.AutoOrganizer?.Undo() ?? 0;
        SortStatus.Text = Lang.F("Returned {0} item(s) to Desktop. Switch unchanged.", count);
        RefreshUndo();
    }

    private bool ValidRules() => _draft.Count > 0 && _draft.All(r =>
        DesktopRules.IsValid(r) && Targets().Any(p => p.Id == r.TargetPaddockId));

    private List<AutoSortRule> CopyRules() => _draft.Select(r => new AutoSortRule
        { Pattern = r.Pattern, MatchType = r.MatchType, TargetPaddockId = r.TargetPaddockId }).ToList();

    private async void PreviewRules_Click(object sender, RoutedEventArgs e)
    {
        ResetPreview();
        if (!ValidRules())
        {
            RuleMessage.Text = Lang.T("Choose a visible pad and enter valid terms for every rule. Use domains without https://.");
            return;
        }
        var revision = _revision;
        var manager = CurrentApp.PaddockManager;
        var paths = manager.GetDesktopPad()?.Icons.Select(i => i.DesktopPath)
            .Where(CurrentApp.DesktopIconService.IsDesktopItem).ToList() ?? [];
        RuleMessage.Text = Lang.T("Checking desktop items…");
        var matches = await RulePreview.ScanAsync(paths, CopyRules());
        if (revision != _revision || !ValidRules())
            return;
        _preview = matches;
        RuleMessage.Text = Lang.F("Preview: {0} matching item(s).", matches.Count);
        RuleResults.Text = string.Join(Environment.NewLine, matches.Select(m =>
            $"{Path.GetFileName(m.Path)}  →  {manager.GetPaddock(m.TargetId)?.Title}"));
        RuleConfirmation.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RuleMessage.BringIntoView();
    }

    private void ApplyPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null || !ValidateDraft()) return;
        var count = DesktopRules.Apply(CurrentApp.PaddockManager, _preview);
        if (count > 0)
        {
            CurrentApp.Host?.RefreshAll();
            CurrentApp.Host?.SyncDesktopPad(false, preserveBounds: true);
        }
        ResetPreview();
        SortStatus.Text = Lang.F("Sorted {0} item(s) into existing pads.", count);
        RefreshUndo();
        SortStatus.BringIntoView();
    }
}
