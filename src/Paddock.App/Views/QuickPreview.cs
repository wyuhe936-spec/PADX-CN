using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Paddock.Core.Services;
using Windows.Data.Pdf;
using Windows.Storage;

namespace Paddock.App.Views;

internal sealed class QuickPreview : Window
{
    private static QuickPreview? _current;
    private readonly ContentControl _view = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _hint = new() { Foreground = Brushes.LightSteelBlue, Margin = new Thickness(0,12,0,0) };
    private MediaElement? _media;
    private PdfDocument? _pdf;
    private uint _page;
    private bool _closed, _rendering, _paused;

    internal static void Open(string path)
    {
        _current?.Close();
        if (Directory.Exists(path))
        {
            FolderWindow.Preview(path);
            return;
        }
        _current = new QuickPreview(path);
        _current.Show();
        _current.Activate();
    }

    private QuickPreview(string path)
    {
        Title = "PADX   ·   " + Path.GetFileName(path);
        Width = Math.Min(840, SystemParameters.WorkArea.Width * .85);
        Height = Math.Min(720, SystemParameters.WorkArea.Height * .85);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(17,24,32));
        Foreground = Brushes.White;
        var panel = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(_hint, Dock.Bottom);
        panel.Children.Add(_hint);
        panel.Children.Add(_view);
        Content = panel;
        Hint("只读预览");
        Message("正在读取…");
        Loaded += async (_, _) => await LoadFile(path);
        Closed += (_, _) =>
        {
            _closed = true;
            _media?.Close();
            _pdf = null;
            _view.Content = null;
            if (_current == this) _current = null;
        };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is Key.Space or Key.Escape)
            {
                e.Handled = true;
                if (!e.IsRepeat) Close();
            }
            else if (_pdf != null && e.Key is Key.Left or Key.Right or Key.PageDown or Key.PageUp)
            {
                e.Handled = true;
                await Render((int)_page + (e.Key is Key.Right or Key.PageDown ? 1 : -1));
            }
            else if (_media != null && e.Key == Key.Enter)
            {
                if (_paused) _media.Play(); else _media.Pause();
                _paused = !_paused;
            }
        };
    }

    private void Hint(string text) => _hint.Text = text + "       ·       空格 / Esc 关闭";
    private void Message(string text) => _view.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 16 };

    private async Task LoadFile(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".png" or ".jpeg" or ".jpg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".webp")
            {
                var bitmap = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(path);
                    return Decode(stream);
                });
                if (!_closed) _view.Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            }
            else if (ext == ".pdf")
            {
                var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
                var doc = await PdfDocument.LoadFromFileAsync(file);
                if (_closed) return;
                _pdf = doc;
                await Render(0);
            }
            else if (ext is ".mp4" or ".wmv" or ".avi" or ".mov" or ".mkv" or ".mp3" or ".wav" or ".m4a")
            {
                _media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Volume = .35 };
                _media.MediaFailed += (_, _) => Message("系统无法解码此媒体。");
                _view.Content = _media;
                _media.Source = new Uri(path, UriKind.Absolute);
                _media.Play();
                Hint("媒体预览   ·   Enter 暂停 / 继续");
            }
            else if (ext is ".txt" or ".md" or ".csv" or ".json" or ".xml" or ".log" or ".ini" or ".cs" or ".py" or ".js" or ".html" or ".docx" or ".xlsx" or ".pptx")
            {
                Hint(ext switch { ".xlsx" => "首张工作表文字摘要", ".docx" => "文档文字摘要", ".pptx" => "前 12 张幻灯片文字摘要", _ => "文本预览" });
                var text = await Task.Run(() => PreviewText.Read(path));
                if (!_closed) _view.Content = new TextBox { IsReadOnly = true, Text = text, Background = Brushes.Transparent,
                    Foreground = Brushes.WhiteSmoke, BorderThickness = new Thickness(0), FontSize = 16, Padding = new Thickness(10),
                    TextWrapping = ext == ".xlsx" ? TextWrapping.NoWrap : TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            }
            else
            {
                var summary = await Task.Run(() =>
                {
                    var info = new FileInfo(path);
                    return info.Exists ? $"{info.Name}\n\n{info.Length:N0} 字节    ·    修改于 {info.LastWriteTime:g}" : Path.GetFileName(path);
                });
                if (!_closed) Message(summary + "\n\n此类型暂不支持内容预览。");
            }
        }
        catch (Exception) { if (!_closed) Message("无法预览，请检查文件是否可用、受保护或格式不受支持。"); }
    }

    private static BitmapImage Decode(Stream stream)
    {
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width >= height && width > 1600) image.DecodePixelWidth = 1600;
        else if (height > 1600) image.DecodePixelHeight = 1600;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async Task Render(int number)
    {
        if (_rendering || _pdf == null || number < 0 || number >= _pdf.PageCount) return;
        _rendering = true;
        try
        {
            using var page = _pdf.GetPage((uint)number);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, page.Size.Width >= page.Size.Height
                ? new PdfPageRenderOptions { DestinationWidth = 1600 }
                : new PdfPageRenderOptions { DestinationHeight = 1600 });
            if (_closed || _pdf == null) return;
            stream.Seek(0);
            using var input = stream.AsStreamForRead();
            _view.Content = new Image { Source = Decode(input), Stretch = Stretch.Uniform };
            _page = (uint)number;
            Hint($"第 {_page+1} / {_pdf.PageCount} 页    ·    ← → 翻页");
        }
        catch (Exception) { if (!_closed) Message("此页无法预览。"); }
        finally { _rendering = false; }
    }
}
