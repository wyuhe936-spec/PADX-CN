using System.Diagnostics;
using System.Windows;
using Paddock.App.Services;
using Paddock.Core.Services;

namespace Paddock.App.Views;

public partial class SettingsWindow
{
    private static Updater Updates => CurrentApp.Updates;

    private void LoadUpdates()
    {
        CurrentBuild.Text = $"PADX-CN   v{Updater.Current.ToString(3)}";
        Mirror.Text = Updates.Options.Mirror;
        Updates.Changed += RefreshUpdates;
        RefreshUpdates();
    }

    internal async void ShowUpdates()
    {
        Sections.SelectedItem = UpdatesTab;
        if (!Updates.Available && !Updates.Busy) await Updates.CheckAsync();
    }

    private void RefreshUpdates()
    {
        AutoCheck.IsChecked = Updates.Options.Automatic;
        AutoCheck.IsEnabled = !Updates.Busy;
        CheckUpdate.Content = Updates.Busy ? "取消" : "检查更新";
        LastCheck.Text = Updates.Options.Last == default ? "尚未完成检查" : $"上次成功检查  {Updates.Options.Last.LocalDateTime:yyyy-MM-dd HH:mm}";
        UpdateStatus.Text = Updates.Status + (Updates.Progress < 0 ? "" : $"   {Updates.Progress}%");
        DownloadBar.Visibility = Updates.Progress >= 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadBar.Value = Math.Max(0, Updates.Progress);
        ReleaseCard.Visibility = Updates.Available && !Updates.Busy ? Visibility.Visible : Visibility.Collapsed;
        if (Updates.Latest is { } release)
        {
            ReleaseVersion.Text = $"v{release.Version}   ·   {release.Size / 1048576d:F1} MB";
            ReleaseNotes.Text = release.Notes;
        }
        SourceLabel.Text = Updates.Options.Mirror == "" ? "更新源   ·   GitHub" : "更新源   ·   国内优先，GitHub 备用";
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (Updates.Busy) Updates.Cancel();
        else await Updates.CheckAsync();
    }

    private void AutoCheck_Click(object sender, RoutedEventArgs e)
    {
        Updates.Options.Automatic = AutoCheck.IsChecked == true;
        Updates.Save();
    }

    private void SaveMirror_Click(object sender, RoutedEventArgs e)
    {
        if (Updates.Busy) return;
        var value = Mirror.Text.Trim();
        if (!UpdateManifest.ValidMirror(value)) { Updates.Show("请填写有效的 HTTPS 目录，不含账号、参数或片段。"); return; }
        Updates.Options.Mirror = value.TrimEnd('/');
        Updates.Show("更新源已设置");
        Updates.Save();
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => Updates.Skip();
    private void Later_Click(object sender, RoutedEventArgs e) => Close();

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (DigitalDialog.Confirm("更新 PADX-CN", "下载并验证安装包后将自动备份配置、退出并重启 PADX-CN。", "下载并安装"))
        {
            _viewModel.FlushSave();
            await Updates.InstallAsync(CurrentApp);
        }
    }

    private void HistoryReleases_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(UpdateManifest.Repository) { UseShellExecute = true }); }
        catch (Exception) { Updates.Show("无法打开浏览器，请检查默认浏览器设置。"); }
    }
}
