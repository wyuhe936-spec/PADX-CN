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
        RuleStatus.Text = Lang.T(settings.AutoSortEnabled
            ? "Rules are on. Edits take effect after confirmation." : "Rules are off. Preview before enabling.");
        PauseRules.Visibility = settings.AutoSortEnabled ? Visibility.Visible : Visibility.Collapsed;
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
        IncludePreview.IsChecked = false;
        RuleConfirmation.Visibility = Visibility.Collapsed;
    }

    private void AddRule_Click(object sender, RoutedEventArgs e) => AddRule(new AutoSortRule());
    private void DefaultRules_Click(object sender, RoutedEventArgs e) => LoadRules(defaults: true);

    private void PauseRules_Click(object sender, RoutedEventArgs e)
    {
        CurrentApp.Settings.Settings.AutoSortEnabled = false;
        CurrentApp.Settings.Save();
        LoadRules();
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
        RuleMessage.Text = Lang.F("{0} matching desktop item(s). By default, only future arrivals will be sorted.", matches.Count);
        RuleResults.Text = string.Join(Environment.NewLine, matches.Select(m =>
            $"{Path.GetFileName(m.Path)}  →  {manager.GetPaddock(m.TargetId)?.Title}"));
        IncludePreview.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RuleConfirmation.Visibility = Visibility.Visible;
        EnableRules.BringIntoView();
    }

    private void EnableRules_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null || !ValidRules())
        {
            ResetPreview();
            RuleMessage.Text = Lang.T("The pads changed. Reopen settings and preview again.");
            return;
        }
        var app = CurrentApp;
        app.Host?.SyncDesktopPad(announce: false);
        var settings = app.Settings.Settings;
        settings.AutoSortRules = CopyRules();
        settings.AutoSortEnabled = true;
        var count = IncludePreview.IsChecked == true ? DesktopRules.Apply(app.PaddockManager, _preview) : 0;
        app.Settings.Save();
        if (count > 0)
            app.Host?.RefreshAll();
        LoadRules();
        RuleMessage.Text = Lang.F("Rules enabled. Sorted {0} existing item(s).", count);
    }
}
