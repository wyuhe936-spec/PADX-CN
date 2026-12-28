using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Paddock.App.Helpers;
using Paddock.App.ViewModels;
using Paddock.Core.Models;
using Paddock.Core.Services;
using Paddock.Shell;
using StorageFile = Windows.Storage.StorageFile;
using Windows.Storage.FileProperties;

namespace Paddock.App.Views;

internal partial class FolderWindow : Window
{
    private static App CurrentApp => (App)Application.Current;
    private static readonly List<FolderWindow> Pinned = [];
    private static FolderWindow? _preview;
    internal static string PinFile = Path.Combine(AppPaths.DataFolder, "folder-pins.json");
    private static readonly SemaphoreSlim Thumbnails = new(3);
    private const int Batch = 80;
    private readonly PaddockModel _model;
    private readonly bool _pinned;
    private string _path;
    private int _page, _size = 48, _revision;
    private FileInfoRow[] _files = [];
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _reading;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(420) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private bool _closed;
    private record FileInfoRow(string Path, bool Folder, long Bytes);

    internal static void Preview(string path)
    {
        _preview?.Close();
        _preview = new FolderWindow(new PaddockModel { Title = Normalize(path) }, false);
        _preview.Show();
        _preview.Activate();
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static void Pick()
    {
        var dialog = new OpenFolderDialog { Title = "选择固定到桌面的文件夹" };
        if (dialog.ShowDialog() == true) PinPath(dialog.FolderName);
    }

    private static bool PinPath(string path)
    {
        path = Normalize(path);
        if (Pinned.FirstOrDefault(w => string.Equals(w._model.Title, path, StringComparison.OrdinalIgnoreCase)) is { } prior)
        {
            prior.Navigate(path);
            prior.Show();
            prior.Activate();
            return true;
        }
        var area = ScreenHelper.GetFullWorkArea(false);
        var offset = 24 * (Pinned.Count % 6);
        var model = new PaddockModel { Title = path, X = area.Left + 48 + offset, Y = area.Top + 56 + offset,
            Width = 540, Height = 388, DisplayKey = ScreenHelper.DisplayKey() };
        var window = new FolderWindow(model, true);
        if (SavePins()) return true;
        window.Close();
        return false;
    }

    internal static void RestorePins()
    {
        if (!File.Exists(PinFile)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<List<PaddockModel>>(File.ReadAllText(PinFile), SettingsService.SerializerOptions);
            foreach (var pin in saved ?? [])
                if (pin != null && !string.IsNullOrWhiteSpace(pin.Title) && Path.IsPathFullyQualified(pin.Title))
                    _ = new FolderWindow(pin, true);
        }
        catch (Exception ex) { Log.Warn($"Folder pins: {ex.Message}"); }
    }

    private static bool SavePins()
    {
        try
        {
            File.WriteAllText(PinFile + ".tmp", JsonSerializer.Serialize(Pinned.Select(w => w._model), SettingsService.SerializerOptions));
            File.Move(PinFile + ".tmp", PinFile, true);
            return true;
        }
        catch (Exception ex) { Log.Warn($"Folder pins: {ex.Message}"); DigitalDialog.Inform("固定文件夹", "位置保存失败，请检查设置目录。"); return false; }
    }

    internal static void RepinAll()
    {
        foreach (var w in Pinned)
            if (w.IsVisible && !w.IsActive) CurrentApp.ShellHookService.SendToDesktopLevel(new WindowInteropHelper(w).Handle);
    }

    internal static void ShowPins(bool visible)
    {
        foreach (var w in Pinned)
            if (visible) w.Show(); else w.Hide();
        if (visible) RepinAll();
    }

    private FolderWindow(PaddockModel model, bool pinned)
    {
        _model = model;
        _pinned = pinned;
        _path = model.Title;
        _size = (int)Math.Clamp(model.Style.IconSize ?? 48, 32, 96);
        InitializeComponent();
        _refresh.Tick += (_, _) => { _refresh.Stop(); ReadDirectory(); };
        _save.Tick += (_, _) => { _save.Stop(); SavePins(); };
        Dismiss.ToolTip = pinned ? "取消固定（保留文件夹）" : "关闭预览 (Esc)";
        if (pinned)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            ApplyPlacement();
            Pin.Content = "返回根目录";
            Pinned.Add(this);
            SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
                CurrentApp.ShellHookService.SendToDesktopLevel(handle);
            };
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
        }
        Loaded += (_, _) => { Navigate(_model.Title); Items.Focus(); };
        if (pinned) Deactivated += (_, _) => RepinAll();
        Closed += (_, _) =>
        {
            _closed = true;
            _reading?.Cancel();
            _refresh.Stop();
            _save.Stop();
            _watcher?.Dispose();
            if (_preview == this) _preview = null;
            if (_pinned)
            {
                SystemEvents.DisplaySettingsChanged -= DisplayChanged;
                Pinned.Remove(this);
            }
        };
        if (pinned) Show();
    }

    private IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == ShellHookService.WindowPosChangingMessage)
            CurrentApp.ShellHookService.EnforceDesktopZOrder(l);
        if (msg == 0x0112) // Don't let a taskbar-less window minimize out of reach.
        {
            switch (w.ToInt32() & 0xfff0)
            {
                case 0xf020:
                case 0xf030:
                    handled = true;
                    break;
                case 0xf060:
                    handled = true;
                    Dispatcher.InvokeAsync(() => Dismiss_Click(this, new RoutedEventArgs()));
                    break;
            }
        }
        if (msg == 0x0232 && WindowState == WindowState.Normal) // WM_EXITSIZEMOVE
        {
            (_model.X, _model.Y, _model.Width, _model.Height) = (Left, Top, ActualWidth, ActualHeight);
            SavePins();
        }
        return IntPtr.Zero;
    }

    private void DisplayChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (_closed) return;
        ScreenHelper.Invalidate();
        ApplyPlacement();
        _save.Stop(); _save.Start();
    });

    private void ApplyPlacement()
    {
        DisplayLayouts.Switch(_model, ScreenHelper.DisplayKey());
        CurrentApp.LayoutEngine.ClampToBounds(_model, ScreenHelper.GetWorkAreaFor(_model));
        (Left, Top, Width, Height) = (_model.X, _model.Y, _model.Width, _model.Height);
    }

    private void Navigate(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        _refresh.Stop();
        _path = path;
        _page = 0;
        Location.Text = path;
        Location.ToolTip = path;
        Title = Heading.Text = Path.GetFileName(path) is { Length: > 0 } name ? name : path;
        Up.IsEnabled = !string.Equals(path, _model.Title, StringComparison.OrdinalIgnoreCase);
        if (_pinned) Pin.Visibility = Up.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        _files = [];
        Items.Items.Clear();
        ReadDirectory();
    }

    private int _refreshQueued;
    private void Changed(object sender, FileSystemEventArgs e) => RefreshSoon(sender);
    private void RefreshSoon(object source)
    {
        if (source != _watcher || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (source != _watcher || _closed) return;
            _refresh.Stop(); _refresh.Start();
        });
    }

    private async void ReadDirectory()
    {
        _reading?.Cancel();
        var token = (_reading = new CancellationTokenSource()).Token;
        string path = _path;
        if (_files.Length == 0) Notice.Text = "正在读取…";
        try
        {
            if (_watcher == null)
            {
                var watcher = await Task.Run(() =>
                {
                    try { return new FileSystemWatcher(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size }; }
                    catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
                });
                if (token.IsCancellationRequested) { watcher?.Dispose(); return; }
                if (watcher != null)
                {
                    _watcher = watcher;
                    watcher.Created += Changed; watcher.Deleted += Changed; watcher.Renamed += Changed; watcher.Changed += Changed;
                    watcher.Error += (_, _) => Dispatcher.InvokeAsync(() =>
                    {
                        if (_closed || _watcher != watcher) return;
                        watcher.Dispose();
                        _watcher = null;
                        _refresh.Stop(); _refresh.Start();
                    });
                    try { watcher.EnableRaisingEvents = true; }
                    catch (Exception) { watcher.Dispose(); _watcher = null; }
                }
            }
            var result = await Task.Run(() =>
            {
                var rows = new List<FileInfoRow>();
                foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    rows.Add(new(item.FullName, item is DirectoryInfo, item is FileInfo file ? file.Length : 0));
                }
                return rows.OrderByDescending(r => r.Folder).ThenBy(r => r.Path, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }, token);
            if (token.IsCancellationRequested) return;
            _files = result;
            DrawPage();
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _watcher?.Dispose(); _watcher = null;
            _files = []; DrawPage();
            Notice.Text = "文件夹暂时不可用，请检查路径或权限后按 F5 重试。";
            Status.Text = "";
            Log.Warn($"Folder preview: {ex.GetType().Name}");
        }
    }
    private void DrawPage()
    {
        var revision = ++_revision;
        var selected = Selected()?.Path;
        var list = _model.ListView;
        Mode.Content = list ? "图标" : "列表";
        int pages = Math.Max(1, (_files.Length + Batch - 1) / Batch);
        _page = Math.Clamp(_page, 0, pages - 1);
        Previous.IsEnabled = _page > 0;
        Next.IsEnabled = _page + 1 < pages;
        Pager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageNumber.Text = $"{_page+1} / {pages}";
        Notice.Text = _files.Length == 0 ? "空文件夹" : "";
        Status.Text = $"{_files.Length} 个项目   ·   {Size(_files.Sum(f => (double)f.Bytes))}   ·   " +
            (_watcher == null ? "F5 刷新" : "空格预览");
        Status.ToolTip = "大小仅统计当前目录的可见文件，不含子文件夹内容。Ctrl + 滚轮调整图标大小";
        Items.Items.Clear();
        Items.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(list ? typeof(StackPanel) : typeof(WrapPanel)));
        foreach (var file in _files.Skip(_page*Batch).Take(Batch))
        {
            var label = Path.GetFileName(file.Path);
            var panel = new DockPanel();
            double size = list ? Math.Clamp(_size / 2, 18, 38) : _size;
            var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform, Margin = new Thickness(4) };
            DockPanel.SetDock(image, list ? Dock.Left : Dock.Top);
            panel.Children.Add(image);
            if (list)
            {
                var bytes = new TextBlock { Text = file.Folder ? "文件夹" : Size(file.Bytes), Foreground = Brushes.LightSteelBlue,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0,6,0) };
                DockPanel.SetDock(bytes, Dock.Right);
                panel.Children.Add(bytes);
            }
            else panel.Width = Math.Max(86, size+24);
            panel.Children.Add(new TextBlock { Text = label, Foreground = Brushes.WhiteSmoke,
                TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = list ? TextAlignment.Left : TextAlignment.Center,
                TextWrapping = list ? TextWrapping.NoWrap : TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                Height = list ? 19 : 37, Margin = new Thickness(5,1,5,0) });
            var item = new ListBoxItem { Content = panel, Tag = file, ToolTip = label };
            item.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) { e.Handled = true; OpenItem(file); } };
            item.MouseRightButtonDown += (_, _) => ShellContextMenu.Prepare(item, file.Path, "重命名");
            item.MouseRightButtonUp += async (_, e) =>
            {
                e.Handled = true;
                Items.SelectedItem = item;
                var point = item.PointToScreen(e.GetPosition(item));
                var result = await ShellContextMenu.ShowAsync(item, file.Path, point, "重命名");
                if (result == ShellMenuResult.Rename && item.IsLoaded) Rename(file);
            };
            Items.Items.Add(item);
            if (file.Path == selected) Items.SelectedItem = item;
            LoadIcon(file, image, revision);
        }
        if (Items.Items.Count > 0) Items.ScrollIntoView(Items.SelectedItem ?? Items.Items[0]);
    }

    private static string Size(double bytes) => bytes switch {
        >= 1073741824 => $"{bytes/1073741824:F1} GB",
        >= 1048576 => $"{bytes/1048576:F1} MB",
        >= 1024 => $"{bytes/1024:F1} KB",
        _ => $"{bytes:0} B"
    };

    private async void LoadIcon(FileInfoRow row, Image image, int revision)
    {
        if (!row.Folder && Path.GetExtension(row.Path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".mp4" or ".avi" or ".mov" or ".mkv")
        {
            await Thumbnails.WaitAsync();
            try
            {
                if (_closed || _revision != revision) return;
                var file = await StorageFile.GetFileFromPathAsync(row.Path);
                using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 144, ThumbnailOptions.None);
                if (_closed || _revision != revision) return;
                if (thumb != null)
                {
                    using var input = thumb.AsStreamForRead();
                    var bmp = new BitmapImage();
                    bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = input; bmp.EndInit(); bmp.Freeze();
                    image.Source = bmp;
                    return;
                }
            }
            catch (Exception) { /* Fall back to the shell icon. */ }
            finally { Thumbnails.Release(); }
        }
        if (!_closed && revision == _revision)
            CurrentApp.IconExtractor.RequestIcon(row.Path, icon => Dispatcher.InvokeAsync(() =>
            {
                if (!_closed && revision == _revision) image.Source = icon;
            }));
    }

    private static void Rename(FileInfoRow file)
    {
        var old = Path.GetFileName(file.Path);
        var name = DigitalDialog.Prompt("重命名", "请输入新名称", old);
        if (string.IsNullOrWhiteSpace(name) || name == old) return;
        try
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' '))
                throw new ArgumentException("名称包含不可用的字符。");
            var target = Path.Combine(Path.GetDirectoryName(file.Path)!, name);
            if (file.Folder) Directory.Move(file.Path, target);
            else File.Move(file.Path, target);
        }
        catch (Exception ex) { DigitalDialog.Inform("无法重命名", ex.Message); }
    }

    private FileInfoRow? Selected() => (Items.SelectedItem as ListBoxItem)?.Tag as FileInfoRow;
    private void OpenItem(FileInfoRow file)
    {
        if (file.Folder) Navigate(file.Path);
        else new IconViewModel(new IconEntry { DesktopPath = file.Path }).Launch("folder");
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Space:
                if (e.IsRepeat) return;
                if (Selected() is { } row)
                {
                    if (row.Folder) Navigate(row.Path);
                    else QuickPreview.Open(row.Path);
                }
                else if (!_pinned) Close();
                break;
            case Key.Escape: if (!_pinned) Close(); else Items.SelectedIndex = -1; break;
            case Key.Enter: if (!e.IsRepeat && Selected() is { } item) OpenItem(item); break;
            case Key.Back: Up_Click(this,e); break;
            case Key.F5: ReadDirectory(); break;
            default: e.Handled = false; break;
        }
    }

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        _size = Math.Clamp(_size + Math.Sign(e.Delta)*8, 32, 96);
        if (_pinned)
        {
            _model.Style.IconSize = _size;
            _save.Stop();
            _save.Start();
        }
        DrawPage();
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_pinned)
        {
            Pinned.Remove(this);
            if (!SavePins()) { Pinned.Add(this); return; }
        }
        Close();
    }
    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_pinned) Navigate(_model.Title);
        else if (PinPath(_path)) Close();
    }
    private void Previous_Click(object sender, RoutedEventArgs e) { _page--; DrawPage(); }
    private void Next_Click(object sender, RoutedEventArgs e) { _page++; DrawPage(); }
    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (Up.IsEnabled && Path.GetDirectoryName(_path) is { } parent) Navigate(parent);
    }
    private void Reload_Click(object sender, RoutedEventArgs e) => ReadDirectory();
    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        _model.ListView = !_model.ListView;
        DrawPage();
        if (_pinned) SavePins();
    }
    private void Explorer_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true, Verb = "explore" }); }
        catch (Exception ex) { DigitalDialog.Inform("无法打开目录", ex.Message); }
    }
}
