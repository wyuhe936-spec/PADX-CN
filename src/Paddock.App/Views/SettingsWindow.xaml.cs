using System.Windows;
using System.Windows.Input;
using Paddock.App.ViewModels;

namespace Paddock.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        var app = (App)Application.Current;
        _viewModel = new SettingsViewModel(app.Settings);
        DataContext = _viewModel;
        LoadUpdates();
        LoadRules();
        app.PaddockManager.LayoutChanged += RefreshUndo;
        Activated += (_, _) => { RefreshUsage(); RefreshMemory(); };
    }

    private static App CurrentApp => (App)Application.Current;

    public void RefreshFromSettings()
    {
        _viewModel.Refresh();
        LoadRules();
    }

    protected override void OnClosed(EventArgs e)
    {
        Updates.Changed -= RefreshUpdates;
        CloseKeyPanel();
        CurrentApp.PaddockManager.LayoutChanged -= RefreshUndo;
        _viewModel.FlushSave();
        base.OnClosed(e);
    }

    // Escape inside a hotkey or colour field is handled there and never reaches this.
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close();
    }

    internal void ShowRules() => Sections.SelectedIndex = 3;

    private void About_Click(object sender, RoutedEventArgs e) => CurrentApp.ShowAbout();

    private void History_Click(object sender, RoutedEventArgs e) => new HistoryWindow(CurrentApp) { Owner = this }.ShowDialog();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void RestoreAll_Click(object sender, RoutedEventArgs e) => CurrentApp.RestoreAllIcons();

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => App.OpenSettingsFolder();

    private void ManageConfigs_Click(object sender, RoutedEventArgs e) => CurrentApp.OpenConfigs();


    private void ResetAppearance_Click(object sender, RoutedEventArgs e) => _viewModel.ResetAppearance();
}
