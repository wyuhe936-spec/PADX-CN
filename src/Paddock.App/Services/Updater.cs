using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using Paddock.Core.Services;

namespace Paddock.App.Services;

internal sealed class Updater
{
    internal sealed class Preferences
    {
        public bool Automatic { get; set; } = true;
        public DateTimeOffset Last { get; set; }
        public string? Skipped { get; set; }
        public string Mirror { get; set; } = "";
    }

    public static Version Current => typeof(App).Assembly.GetName().Version!;
    private static readonly HttpClient Http = new() { MaxResponseContentBufferSize = 524288 };
    private readonly string _file = Path.Combine(AppPaths.DataFolder,"updates.json");
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(40) };
    private CancellationTokenSource? _operation;
    public Preferences Options { get; private set; } = new();
    public string Status { get; private set; } = "可随时手动检查更新";
    public UpdateManifest? Latest { get; private set; }
    public bool Busy => _operation != null;
    public int Progress { get; private set; } = -1;
    public bool Available => Latest != null && Options.Skipped != Latest.Version;
    public event Action? Changed;
    public event Action<string>? Notify;

    static Updater() => Http.DefaultRequestHeaders.UserAgent.ParseAdd($"PADX-CN/{Current.ToString(3)}");

    public Updater()
    {
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(_file)) is { } p)
            {
                Options = p;
                if (!UpdateManifest.ValidMirror(p.Mirror)) p.Mirror = "";
            }
        }
        catch (Exception) { Options.Automatic = false; }
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(1);
            if (Options.Automatic && !Busy && DateTimeOffset.UtcNow - Options.Last >= TimeSpan.FromDays(1))
                await CheckAsync(true);
        };
    }

    public void Start() => _timer.Start();
    public void Stop() { _timer.Stop(); Cancel(); }
    public void Cancel() => _operation?.Cancel();
    public void Show(string status) { Status = status; Changed?.Invoke(); }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataFolder);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Options));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception) { Status = "设置保存失败，请检查本机目录权限。"; }
        Changed?.Invoke();
    }

    public void Skip()
    {
        if (Latest == null) return;
        Options.Skipped = Latest.Version;
        Status = $"已跳过 v{Latest.Version}，手动检查可重新显示。";
        Save();
    }

    private static async Task<byte[]> ReadAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return await Http.GetByteArrayAsync(url, timeout.Token);
    }

    private async Task<UpdateManifest?> FindAsync(CancellationToken token)
    {
        if (Options.Mirror.Length > 0)
        {
            try
            {
                var mirrored = UpdateManifest.Verify(await ReadAsync(Options.Mirror.TrimEnd('/') + "/update.json", token));
                if (UpdateCheck.IsNewer(mirrored.Number, Current)) return mirrored;
            }
            catch (Exception) when (!token.IsCancellationRequested) { Log.Warn("Update mirror unavailable or invalid."); }
        }
        using var json = JsonDocument.Parse(await ReadAsync("https://api.github.com/repos/wyuhe936-spec/PADX-CN/releases/latest", token));
        var root = json.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag is not ['v', ..] || !UpdateManifest.Stable(tag[1..])) throw new InvalidDataException();
        if (!UpdateCheck.IsNewer(Version.Parse(tag[1..]), Current)) return null;
        var manifest = UpdateManifest.Verify(await ReadAsync($"{UpdateManifest.Repository}/download/{tag}/update.json", token));
        if ("v" + manifest.Version != tag) throw new InvalidDataException();
        return manifest;
    }

    public async Task CheckAsync(bool background = false)
    {
        if (Busy) return;
        using var operation = _operation = new();
        Show("正在检查更新…");
        try
        {
            var latest = await FindAsync(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            Latest = latest;
            Options.Last = DateTimeOffset.UtcNow;
            if (!background) Options.Skipped = null;
            Status = Latest == null ? "已是最新版本" : Available ? $"发现新版本 v{Latest.Version}" : $"已跳过 v{Latest.Version}";
            Save();
            if (background && Available) Notify?.Invoke(Status);
        }
        catch (Exception ex)
        {
            Status = operation.IsCancellationRequested ? "已取消检查" : ex is InvalidDataException
                ? "更新信息校验失败，已阻止安装。" : "暂时无法检查更新，请稍后重试。";
            Log.Warn($"Update check: {ex.GetType().Name}");
        }
        finally { _operation = null; Changed?.Invoke(); }
    }

    internal async Task DownloadAsync(UpdateManifest info, string file, IProgress<int> progress, CancellationToken token)
    {
        foreach (var url in info.Downloads(Options.Mirror))
        {
            bool github = url.StartsWith(UpdateManifest.Repository + "/", StringComparison.Ordinal);
            Show(github ? "正在从 GitHub 下载" : "正在从国内源下载");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                timeout.CancelAfter(TimeSpan.FromMinutes(10));
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                await info.CopyVerifiedAsync(stream, output, progress.Report, timeout.Token);
                return;
            }
            catch (Exception) when (!token.IsCancellationRequested && !github)
            { Log.Warn("Mirror download failed, switching to GitHub."); }
        }
        throw new InvalidDataException();
    }

    public async Task InstallAsync(App app)
    {
        if (Busy || !Available || Latest is not { } info) return;
        using var operation = _operation = new();
        var token = operation.Token;
        string? file = null;
        bool launched = false;
        try
        {
            var folder = Directory.CreateTempSubdirectory("padx-update-").FullName;
            file = Path.Combine(folder, info.Filename);
            Progress = 0;
            var progress = new Progress<int>(p => { if (_operation == operation) { Progress = p; Changed?.Invoke(); } });
            await DownloadAsync(info, file, progress, token);
            token.ThrowIfCancellationRequested();
            Show("正在备份设置…");
            app.PaddockManager.SaveLayout();
            string target = Path.GetDirectoryName(Environment.ProcessPath!)!;
            string backup = Path.Combine(AppPaths.DataFolder, "update-backup");
            using var guard = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            await Task.Run(() =>
            {
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(guard));
                if (!hash.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                Directory.CreateDirectory(backup);
                foreach (var source in Directory.EnumerateFiles(AppPaths.DataFolder, "*.json").Append(Environment.ProcessPath!))
                    File.Copy(source, Path.Combine(backup, Path.GetFileName(source)), true);
            }, token);
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = folder };
            foreach (string arg in new[] { "/SILENT", "/NORESTART", "/SP-", "/PADXUPDATE=1", "/DIR=" + target })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException();
            launched = true;
            app.ExitLog?.Request("installer-update");
            app.Shutdown();
        }
        catch (Exception ex)
        {
            Status = operation.IsCancellationRequested ? "已取消更新" : ex is InvalidDataException
                ? "安装包校验失败，已阻止安装。" : "下载或准备安装失败，请重试或打开发布页。";
            Log.Warn($"Update installation: {ex.GetType().Name}");
        }
        finally
        {
            if (!launched && file != null)
            {
                try { File.Delete(file); Directory.Delete(Path.GetDirectoryName(file)!); } catch (Exception) { }
            }
            Progress = -1;
            _operation = null;
            Changed?.Invoke();
        }
    }
}
