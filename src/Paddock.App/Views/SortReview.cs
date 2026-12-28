using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Paddock.Core.Services;

namespace Paddock.App.Views;

internal sealed class SortReview : Window
{
    private readonly CheckBox _remember = new() { Content = "记住本次手动修正", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    public bool Remember => _remember.IsChecked == true;
    private readonly StackPanel _rows = new();
    private readonly DockPanel _footer = new();
    private readonly TextBlock _summary = new() { FontSize = 14, Foreground = Brushes.LightSteelBlue, Margin = new Thickness(0,0,0,14), TextWrapping = TextWrapping.Wrap };

    private SortReview(string title, string action, string cancel)
    {
        Title = title;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(750, SystemParameters.WorkArea.Width);
        Height = Math.Min(592, SystemParameters.WorkArea.Height);
        MinWidth = 520;
        Background = new SolidColorBrush(Color.FromRgb(16,22,32));
        Foreground = Brushes.White;
        var layout = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(_summary, Dock.Top);
        layout.Children.Add(_summary);
        DockPanel.SetDock(_footer, Dock.Bottom);
        _footer.Margin = new Thickness(0,14,0,0);
        layout.Children.Add(_footer);
        foreach (var label in new[] { action, cancel })
        {
            var button = new Button { Content = label, Style = (Style)FindResource("D.Button"), Margin = new Thickness(8,0,0,0) };
            if (label == cancel) button.IsCancel = true;
            else
            {
                button.Foreground = Brushes.Cyan;
                button.Click += (_, _) => DialogResult = true;
            }
            DockPanel.SetDock(button, Dock.Right);
            _footer.Children.Add(button);
        }
        layout.Children.Add(new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
    }

    public SortReview(List<SortPad> pads, List<SortChoice> rows, bool remember)
        : this("PADX · 智能整理预览", "确认整理", "取消")
    {
        _remember.IsEnabled = remember;
        _remember.IsChecked = remember;
        _footer.Children.Add(_remember);
        var options = new Dictionary<string,string> { [""] = "保留在桌面" };
        foreach (var pad in pads)
            options[pad.Id] = pads.Count(p => p.Title == pad.Title) > 1 ? $"{pad.Title} · {pad.Id}" : pad.Title;
        void Refresh() => _summary.Text = $"共 {rows.Count} 项    ·    将整理 {rows.Count(c => c.Target != null)} 项    ·    点击右侧分区可修改，取消勾选则留在桌面";
        for (int i = 0; i < rows.Count; i++)
        {
            int index = i;
            var row = rows[index];
            var line = new DockPanel { Margin = new Thickness(0,4,10,4) };
            var check = new CheckBox { IsChecked = row.Target != null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,10,0) };
            var combo = new ComboBox { ItemsSource = options, SelectedValuePath = "Key", DisplayMemberPath = "Value",
                SelectedValue = row.Target ?? "", Width = 192, Height = 30, VerticalContentAlignment = VerticalAlignment.Center };
            string previous = row.Target ?? pads[0].Id;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedValue is not string target) return;
                if (target != "") previous = target;
                rows[index] = row with { Target = target == "" ? null : target };
                check.IsChecked = target != "";
                Refresh();
            };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true && row.Target == null && previous == pads[0].Id)
                {
                    check.IsChecked = false;
                    combo.IsDropDownOpen = true;
                }
                else combo.SelectedValue = check.IsChecked == true ? previous : "";
            };
            line.Children.Add(check);
            DockPanel.SetDock(combo, Dock.Right);
            line.Children.Add(combo);
            var reason = new TextBlock { Text = row.Reason, Width = 102, Foreground = Brushes.LightSteelBlue, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(reason, Dock.Right);
            line.Children.Add(reason);
            line.Children.Add(new TextBlock { Text = Path.GetFileName(row.File.Path), ToolTip = row.File.Path,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,10,0) });
            _rows.Children.Add(line);
        }
        Refresh();
    }

    public static bool ConfirmUpload(SortRequest request)
    {
        var dialog = new SortReview("PADX · 发送前确认", "仅发送这批", "仅用本地结果");
        dialog._summary.Text = $"将向 api.deepseek.com 发送以下 {request.Pending.Count} 个名称与分类标签。请检查是否含有私人信息。";
        using var doc = JsonDocument.Parse(request.Payload);
        var labels = doc.RootElement.GetProperty("categories").EnumerateObject().Select(x => x.Value.GetString());
        dialog._rows.Children.Add(new TextBlock { Text = "分区   " + string.Join("、", labels) + "\n\n" +
            string.Join("\n", request.Pending.Select((p, i) => $"{i+1}.    {p.Label}")), LineHeight = 25, TextWrapping = TextWrapping.Wrap });
        return dialog.ShowDialog() == true;
    }
}
