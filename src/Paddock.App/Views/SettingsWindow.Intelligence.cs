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

    private bool _hasKey;
    private CancellationTokenSource? _checking;

    private void LoadPreferences()
    {
        CloseKeyPanel();
        _loadingPreferences = true;
        ShowPreview.IsChecked = !CurrentApp.Settings.Settings.DirectSorting;
        Learn.IsChecked = CurrentApp.Settings.Settings.RememberSorting;
        Policy.ItemsSource = new[] { "产品名与标准分类", "允许文件名与分区名" };
        var options = Assistant.Options;
        _hasKey = SortCredential.Read() != null;
        if (!_hasKey) options.Mode = 0;
        Policy.SelectedIndex = (options.Mode == 0 ? options.LastMode : options.Mode) == 2 ? 1 : 0;
        DailyLimit.ItemsSource = Enumerable.Range(1, 20);
        DailyLimit.SelectedItem = options.Limit;
        RefreshUsage();
        RefreshMemory();
        _loadingPreferences = false;
    }

    private void RefreshUsage()
    {
        bool direct = ShowPreview.IsChecked != true;
        SortNow.Content = direct ? "立即整理" : "预览整理";
        PreviewRules.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
        AiSwitch.Visibility = _hasKey ? Visibility.Visible : Visibility.Collapsed;
        AiSwitch.IsChecked = _hasKey && Assistant.Options.Mode != 0;
        AiStatus.Text = !_hasKey ? "未配置 · 仅本地" : Assistant.Options.Mode switch
        {
            0 => "已关闭 · 密钥已保存",
            2 => "已启用 · 允许文件名",
            _ => "已启用 · 仅产品名"
        };
        ManageKey.Content = AiPanel.Visibility == Visibility.Visible
            ? (KeyEditor.Visibility == Visibility.Visible ? "取消" : "收起")
            : _hasKey ? "管理" : "配置 API";
        PrivacyHint.Text = Policy.SelectedIndex == 1
            ? "过滤后的文件名和分区名仍可能包含隐私信息，请在发送前核对。"
            : "仅发送应用产品名和标准分类，不发送文件名、路径或内容。";
        Usage.Text = Assistant.Usage;
        Calls.Text = Assistant.Options.Activity.Count == 0 ? "暂无分类请求" : string.Join(Environment.NewLine, Assistant.Options.Activity);
    }

    private void Preference_Click(object sender, RoutedEventArgs e)
    {
        CurrentApp.Settings.Settings.RememberSorting = Learn.IsChecked == true;
        CurrentApp.Settings.Settings.DirectSorting = ShowPreview.IsChecked != true;
        CurrentApp.Settings.Save();
        RefreshUsage();
    }

    private void Feedback(string message, bool error = false)
    {
        KeyStatus.Foreground = error ? System.Windows.Media.Brushes.LightSalmon : System.Windows.Media.Brushes.PaleTurquoise;
        KeyStatus.Text = message;
        if (message.Length > 0) KeyStatus.BringIntoView();
    }

    private bool SetMode(int mode, int preferred)
    {
        var options = Assistant.Options;
        var previous = (options.Mode, options.LastMode);
        (options.Mode, options.LastMode) = (mode, preferred);
        if (Assistant.Save()) return true;
        (options.Mode, options.LastMode) = previous;
        _loadingPreferences = true;
        Policy.SelectedIndex = (options.Mode == 0 ? options.LastMode : options.Mode) == 2 ? 1 : 0;
        _loadingPreferences = false;
        ShowKeyPanel(false);
        Feedback("无法保存设置，请检查本机配置目录是否可写。", true);
        return false;
    }

    private void AiSwitch_Click(object sender, RoutedEventArgs e)
    {
        int mode = Policy.SelectedIndex + 1;
        if (SetMode(AiSwitch.IsChecked == true ? mode : 0, mode))
        {
            Feedback("");
            RefreshUsage();
        }
    }

    private void Policy_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPreferences || Policy.SelectedIndex < 0) return;
        int mode = Policy.SelectedIndex + 1;
        if (SetMode(Assistant.Options.Mode == 0 ? 0 : mode, mode)) Feedback("");
        RefreshUsage();
    }

    private void Limit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPreferences || DailyLimit.SelectedItem is not int limit) return;
        int old = Assistant.Options.Limit;
        Assistant.Options.Limit = limit;
        if (!Assistant.Save())
        {
            Assistant.Options.Limit = old;
            _loadingPreferences = true;
            DailyLimit.SelectedItem = old;
            _loadingPreferences = false;
            Feedback("每日上限未保存，请检查本机配置目录。", true);
        }
        else Feedback("");
        RefreshUsage();
    }

    private void CloseKeyPanel()
    {
        _checking?.Cancel();
        _checking = null;
        AiPanel.Visibility = Visibility.Collapsed;
        KeyBox.Clear();
        AiSwitch.IsEnabled = KeyTools.IsEnabled = KeyBox.IsEnabled = VerifyKey.IsEnabled = true;
        Feedback("");
    }

    private void ShowKeyPanel(bool edit)
    {
        CloseKeyPanel();
        AiPanel.Visibility = Visibility.Visible;
        KeyEditor.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        KeyTools.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
        VerifyKey.Content = _hasKey ? "验证并更换" : "验证并启用";
        VerifyHint.Text = _hasKey ? "验证成功后替换本机密钥，验证失败保留原密钥。"
            : "仅验证密钥，不发送桌面信息。通过后保存到 Windows 凭据管理器，默认仅发送产品名和标准分类。";
        RefreshUsage();
        AiPanel.BringIntoView();
        if (edit) KeyBox.Focus();
    }

    private void ManageKey_Click(object sender, RoutedEventArgs e)
    {
        if (AiPanel.Visibility != Visibility.Visible) ShowKeyPanel(!_hasKey);
        else if (_hasKey && KeyEditor.Visibility == Visibility.Visible) ShowKeyPanel(false);
        else { CloseKeyPanel(); RefreshUsage(); }
    }

    private void ReplaceKey_Click(object sender, RoutedEventArgs e) => ShowKeyPanel(true);

    private void DeleteKey_Click(object sender, RoutedEventArgs e)
    {
        if (!DigitalDialog.Confirm("删除本机密钥", "删除后将关闭 DeepSeek 辅助分类。重新启用时需要再次输入密钥。", "删除")) return;
        if (!SortCredential.Delete()) { Feedback("无法删除本机密钥。", true); return; }
        _hasKey = false;
        Assistant.Options.Mode = 0;
        Assistant.Options.LastMode = 1;
        Assistant.Save();
        _loadingPreferences = true;
        Policy.SelectedIndex = 0;
        _loadingPreferences = false;
        CloseKeyPanel();
        RefreshUsage();
    }

    private async void KeyBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        await VerifyAsync(true);
    }

    private async void VerifyKey_Click(object sender, RoutedEventArgs e) => await VerifyAsync(true);
    private async void TestKey_Click(object sender, RoutedEventArgs e) => await VerifyAsync(false);

    private async Task VerifyAsync(bool save)
    {
        if (_checking != null) return;
        var key = save ? KeyBox.Password.Trim() : SortCredential.Read();
        if (string.IsNullOrEmpty(key)) { Feedback(save ? "请粘贴 DeepSeek API 密钥。" : "本机密钥不存在，请重新配置。", true); return; }
        using var token = new CancellationTokenSource();
        _checking = token;
        AiSwitch.IsEnabled = KeyTools.IsEnabled = KeyBox.IsEnabled = VerifyKey.IsEnabled = false;
        Feedback("正在验证密钥…");
        try
        {
            var error = await DeepSeekSort.CheckKeyAsync(key, token.Token);
            if (token.IsCancellationRequested) return;
            if (error != null) { Feedback(error, true); return; }
            if (!save) { Feedback("连接正常，已获取模型列表。"); return; }
            if (!SortCredential.Save(key)) { Feedback("验证通过，但 Windows 无法保存密钥。", true); return; }
            bool first = !_hasKey;
            _hasKey = true;
            _checking = null;
            if (first)
            {
                CloseKeyPanel();
                _loadingPreferences = true;
                Policy.SelectedIndex = 0;
                _loadingPreferences = false;
                if (!SetMode(1, 1)) return;
                RefreshUsage();
                AiStatus.Text = "验证通过 · 已启用 · 仅产品名";
            }
            else
            {
                ShowKeyPanel(false);
                Feedback("验证通过，本机密钥已更换。");
            }
        }
        finally
        {
            if (_checking == token)
            {
                _checking = null;
                AiSwitch.IsEnabled = KeyTools.IsEnabled = KeyBox.IsEnabled = VerifyKey.IsEnabled = true;
            }
        }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        Assistant.Options.Cache.Clear();
        if (Assistant.Save()) Feedback("已清空分类缓存。");
        else Feedback("清除缓存失败。", true);
    }

    private void RefreshMemory()
    {
        MemoryPanel.Header = $"管理分类习惯  ·  {CurrentApp.Settings.Settings.SortMemory.Count} 项";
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
            MemoryStatus.Text = "已导出文件名和对应分区名。";
        }
        catch (Exception) { MemoryStatus.Text = "导出失败，请检查保存位置。"; }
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
            MemoryStatus.Text = $"已导入 {data.Count} 项分类习惯。";
        }
        catch (Exception) { MemoryStatus.Text = "导入失败，请选择有效的分类习惯文件。"; }
    }
}
