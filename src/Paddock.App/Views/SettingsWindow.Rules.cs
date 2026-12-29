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


    private static List<PaddockModel> Targets() =>
        CurrentApp.PaddockManager.GetPaddocks().Where(p => !p.IsDesktop && !p.Hidden).ToList();

    private void LoadRules(bool defaults = false)
    {
        var settings = CurrentApp.Settings.Settings;
        var targets = Targets();
        var rules = (defaults ? DesktopRules.Defaults(targets) : settings.AutoSortRules)
            .Where(r => targets.Any(p => p.Id == r.TargetPaddockId)).ToList();
        if (defaults && rules.Count == 0)
        {
            RuleStatus.Text = "默认规则需要「文档」或「AI 工具」分区。也可以直接添加规则。";
            return;
        }
        RuleRows.Children.Clear();
        _draft.Clear();
        if (!defaults) LoadPreferences();
        foreach (var rule in rules)
            AddRule(new AutoSortRule { Pattern = rule.Pattern, MatchType = rule.MatchType, TargetPaddockId = rule.TargetPaddockId });
        RulesEdited();
        if (!defaults) RuleStatus.Text = "";
        RefreshRuleState();
    }

    private void RefreshRuleState()
    {
        var enabled = CurrentApp.Settings.Settings.AutoSortEnabled;
        RulesSwitch.IsChecked = enabled;
        RefreshUndo();
    }

    private void RefreshUndo()
    {
        var count = DesktopRules.UndoCount(CurrentApp.PaddockManager);
        UndoSort.Content = count == 0 ? Lang.T("Undo last sort") : Lang.F("Undo last sort ({0})", count);
        UndoSort.IsEnabled = count > 0 && SortNow.IsEnabled;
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
            RulesEdited();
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
            RulesEdited();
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
            RulesEdited();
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
            RulesEdited();
        };
        row.Children.Add(terms);
        RuleRows.Children.Add(row);
        RulesEdited();
    }

    private void RulesEdited()
    {
        RulesPanel.Header = $"自定义规则  ·  {_draft.Count} 条";
        RuleStatus.Text = "规则已修改，保存后生效。";
    }

    private void AddRule_Click(object sender, RoutedEventArgs e) => AddRule(new AutoSortRule());
    private void DefaultRules_Click(object sender, RoutedEventArgs e) => LoadRules(defaults: true);

    private bool ValidateDraft()
    {
        if (ValidRules()) return true;
        RuleStatus.Text = Lang.T("Choose a visible pad and enter valid terms for every rule. Use domains without https://.");
        return false;
    }

    private void RulesSwitch_Click(object sender, RoutedEventArgs e)
    {
        var enabled = RulesSwitch.IsChecked == true;
        var app = CurrentApp;
        if (enabled)
        {
            // Establish the baseline before the switch goes live.
            app.Host?.SyncDesktopPad(false, preserveBounds: true);
        }
        app.Settings.Settings.AutoSortEnabled = enabled;
        app.Settings.Save();
        RefreshRuleState();
        SortStatus.Text = Lang.T(enabled ? "Only future arrivals will be sorted." : "Automatic sorting stopped. Existing icons are unchanged.");
    }

    private void SaveRules_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateDraft()) return;
        CurrentApp.Settings.Settings.AutoSortRules = RulesToSave();
        CurrentApp.Settings.Save();
        RuleStatus.Text = "规则已保存。";
    }

    private async void RunAutoOrganize_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentApp.AutoOrganizer is not { } organizer) return;
        if (sender == PreviewDraft && !ValidateDraft()) return;
        SortNow.IsEnabled = PreviewRules.IsEnabled = PreviewDraft.IsEnabled = false;
        RefreshUndo();
        SortStatus.Text = Lang.T("Checking desktop items…");
        try
        {
            SortStatus.Text = await organizer.RunAsync(sender == PreviewDraft ? CopyRules() : null, sender != SortNow);
            if (sender == PreviewDraft) RuleStatus.Text = SortStatus.Text + "  规则需单独保存。";
        }
        finally
        {
            SortNow.IsEnabled = PreviewRules.IsEnabled = PreviewDraft.IsEnabled = true;
            RefreshUndo();
            RefreshUsage();
            RefreshMemory();
        }
    }

    private void UndoSort_Click(object sender, RoutedEventArgs e)
    {
        var count = CurrentApp.AutoOrganizer?.Undo() ?? 0;
        SortStatus.Text = Lang.F("Returned {0} item(s) to Desktop. Switch unchanged.", count);
        RefreshUndo();
    }

    private bool ValidRules() => _draft.All(r =>
        DesktopRules.IsValid(r) && Targets().Any(p => p.Id == r.TargetPaddockId));

    private List<AutoSortRule> RulesToSave() => [.. CopyRules(),
        .. CurrentApp.Settings.Settings.AutoSortRules.Where(r =>
            CurrentApp.PaddockManager.GetPaddock(r.TargetPaddockId) is { Hidden: true, IsDesktop: false })];

    private List<AutoSortRule> CopyRules() => _draft.Select(r => new AutoSortRule
        { Pattern = r.Pattern, MatchType = r.MatchType, TargetPaddockId = r.TargetPaddockId }).ToList();
}
