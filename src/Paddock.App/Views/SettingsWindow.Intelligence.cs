using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Paddock.App.Services;

namespace Paddock.App.Views;

public partial class SettingsWindow
{
    private static DeepSeekSort Assistant => DeepSeekSort.Shared;
    private bool _loadingPreferences;

    private void LoadPreferences()
    {
        _loadingPreferences = true;
        Direct.IsChecked = CurrentApp.Settings.Settings.DirectSorting;
        Learn.IsChecked = CurrentApp.Settings.Settings.RememberSorting;
        Policy.ItemsSource = new[] { "纯本地（关闭 AI）", "隐私模式 · 产品名", "增强模式 · 文件名" };
        Policy.SelectedIndex = Assistant.Options.Mode;
        DailyLimit.ItemsSource = Enumerable.Range(1, 20);
        DailyLimit.SelectedItem = Assistant.Options.Limit;
        KeyStatus.Text = SortCredential.Read() == null ? "本机未配置密钥" : "已保存密钥，可输入新密钥替换";
        RefreshUsage();
        RefreshMemory();
        _loadingPreferences = false;
    }

    private void RefreshUsage()
    {
        AiPanel.Visibility = Assistant.Options.Mode == 0 ? Visibility.Collapsed : Visibility.Visible;
        Usage.Text = Assistant.Usage;
        Calls.Text = string.Join(Environment.NewLine, Assistant.Options.Activity);
    }

    private void Preference_Click(object sender, RoutedEventArgs e)
    {
        CurrentApp.Settings.Settings.RememberSorting = Learn.IsChecked == true;
        CurrentApp.Settings.Settings.DirectSorting = Direct.IsChecked == true;
        CurrentApp.Settings.Save();
    }

    private void Policy_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPreferences || Policy.SelectedIndex < 0) return;
        Assistant.Options.Mode = Policy.SelectedIndex;
        if (!Assistant.Save()) SortStatus.Text = "无法保存本机隐私模式。";
        KeyBox.Clear();
        RefreshUsage();
    }

    private void Limit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPreferences || DailyLimit.SelectedItem is not int limit) return;
        Assistant.Options.Limit = limit;
        if (!Assistant.Save()) KeyStatus.Text = "无法保存调用上限。";
        RefreshUsage();
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        var saved = SortCredential.Save(KeyBox.Password.Trim());
        KeyBox.Clear();
        KeyStatus.Text = saved ? "已保存到本机凭据管理器。" : "密钥格式无效或凭据管理器写入失败。";
    }

    private void DeleteKey_Click(object sender, RoutedEventArgs e)
    {
        KeyBox.Clear();
        if (!SortCredential.Delete()) { KeyStatus.Text = "无法删除凭据。"; return; }
        KeyStatus.Text = "已删除本机凭据。";
        Policy.SelectedIndex = 0;
        SortStatus.Text = "已删除本机密钥，切换至纯本地模式。";
    }

    private async void TestKey_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (KeyBox.Password.Length > 0) { KeyStatus.Text = "请先保存新密钥。"; return; }
        button.IsEnabled = false;
        try { KeyStatus.Text = await Assistant.TestAsync(); }
        finally { button.IsEnabled = true; }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        Assistant.Options.Cache.Clear();
        KeyStatus.Text = Assistant.Save() ? "已清空分类缓存。" : "清除缓存失败。";
    }

    private void RefreshMemory()
    {
        MemoryList.ItemsSource = CurrentApp.Settings.Settings.SortMemory.Select(entry =>
            new KeyValuePair<string,string>(entry.Key, $"{entry.Key}  →  {(entry.Value == "" ? "留在桌面" : entry.Value)}")).ToList();
    }

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (MemoryList.SelectedItem is not KeyValuePair<string,string> item) return;
        CurrentApp.Settings.Settings.SortMemory.Remove(item.Key);
        CurrentApp.Settings.Save();
        RefreshMemory();
    }

    private void ForgetAll_Click(object sender, RoutedEventArgs e)
    {
        if (!DigitalDialog.Confirm("清空分类习惯", "确定清空所有手动分类记忆？", "清空")) return;
        CurrentApp.Settings.Settings.SortMemory.Clear();
        CurrentApp.Settings.Save();
        RefreshMemory();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "PADX-分类习惯.json", Filter = "分类习惯|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(CurrentApp.Settings.Settings.SortMemory));
            SortStatus.Text = "已导出文件名和对应分区名。";
        }
        catch (Exception) { SortStatus.Text = "导出失败，请检查保存位置。"; }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "分类习惯|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 4194304) throw new InvalidDataException();
            var data = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(dialog.FileName));
            if (data == null || data.Count > 2000 || data.Any(kv => kv.Key.Length is 0 or > 255 ||
                kv.Key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || kv.Value == null || kv.Value.Length > 255))
                throw new InvalidDataException();
            if (!DigitalDialog.Confirm("导入分类习惯", $"合并 {data.Count} 项，重名项目将以导入的内容为准。", "导入")) return;
            var memory = CurrentApp.Settings.Settings.SortMemory;
            foreach (var kv in data) memory[kv.Key.ToUpperInvariant()] = kv.Value;
            CurrentApp.Settings.Save();
            RefreshMemory();
            SortStatus.Text = $"已导入 {data.Count} 项分类习惯。";
        }
        catch (Exception) { SortStatus.Text = "导入失败，请选择有效的分类习惯文件。"; }
    }
}
