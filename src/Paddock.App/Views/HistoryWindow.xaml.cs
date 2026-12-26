using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Paddock.Core.Services;

namespace Paddock.App.Views;

public partial class HistoryWindow : Window
{
    private readonly App _app;
    private readonly LayoutSnapshot[] _entries;
    public HistoryWindow(App app)
    {
        _app = app;
        var host = app.Host!;
        var saved = host.SaveSnapshot();
        _entries = host.History.Entries.ToArray();
        InitializeComponent();
        foreach (var entry in _entries)
            Rows.Items.Add($"{entry.Time.LocalDateTime:MM-dd  HH:mm:ss}   ·   {(Rows.Items.Count == 0 && saved ? "当前" : $"{entry.Items.Length} 个分区")}");
        Rows.SelectedIndex = _entries.Length > 1 ? 1 : _entries.Length - 1;
        if (!saved) Status.Text = "当前布局保存失败，请检查磁盘空间。";
        Restore.IsEnabled = saved && _entries.Length > 0;
    }

    private void SelectionChanged_Row(object sender, SelectionChangedEventArgs e) => Draw();
    private void Map_SizeChanged(object sender, SizeChangedEventArgs e) => Draw();
    private void Draw()
    {
        if (Rows.SelectedIndex < 0 || Map.ActualWidth < 1) return;
        var entry = _entries[Rows.SelectedIndex];
        var items = entry.Items;
        var left = Math.Min(0, items.Min(i => i.Bounds.X));
        var top = Math.Min(0, items.Min(i => i.Bounds.Y));
        var w = items.Max(i => i.Bounds.X + i.Bounds.Width) - left;
        var h = items.Max(i => i.Bounds.Y + i.Bounds.Height) - top;
        var scale = Math.Min(Map.ActualWidth / w, Map.ActualHeight / h);
        Map.Children.Clear();
        int count = 0;
        foreach (var item in items)
        {
            var b = item.Bounds;
            var exists = _app.PaddockManager.GetPaddock(item.Id) != null;
            if (exists) count++;
            var tile = new Border {
                Width = b.Width * scale, Height = b.Height * scale,
                Background = new SolidColorBrush(Color.FromArgb(195,29,66,87)),
                BorderBrush = Brushes.CadetBlue, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Opacity = exists ? 1 : .4,
                ToolTip = $"{item.Title}   {b.Width:0} × {b.Height:0}",
                Child = new TextBlock { Text = item.Title, Margin = new Thickness(6),
                    TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White }
            };
            Canvas.SetLeft(tile, (b.X-left)*scale + (Map.ActualWidth-w*scale)/2);
            Canvas.SetTop(tile, (b.Y-top)*scale + (Map.ActualHeight-h*scale)/2);
            Map.Children.Add(tile);
        }
        Status.Text = $"可恢复 {count} 个分区" + (entry.Screen == Helpers.ScreenHelper.DisplayKey()
            ? "   ·   当前屏幕配置" : "   ·   屏幕配置不同，越界分区会移回屏幕内");
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedIndex < 0 || _app.Host is not { } host) return;
        if (!host.SaveSnapshot()) { Status.Text = "无法备份当前布局，已取消恢复。"; return; }
        var manager = _app.PaddockManager;
        if (LayoutHistory.Restore(_entries[Rows.SelectedIndex], manager.GetPaddocks()) == 0)
        { Status.Text = "没有匹配的分区。"; return; }
        host.FitPadsToScreens();
        manager.SavePlacement();
        host.SaveSnapshot();
        Close();
    }
}
