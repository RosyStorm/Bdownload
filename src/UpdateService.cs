using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Bdownload;

internal sealed class UpdateService
{
    private sealed record Options(bool Enabled, DateTimeOffset LastCheck);
    private static readonly Version Current = Version.Parse(typeof(UpdateService).Assembly.GetName().Version!.ToString(3));
    internal static string CurrentVersion => Current.ToString();
    private readonly string _settings, _root;
    private readonly UpdateFeed _feed;
    private readonly CancellationTokenSource _exit = new();
    private CancellationTokenSource? _active;
    private Options _options;
    private (UpdatePackage Package, string Path)? _ready;
    private bool _scheduled, _closed;
    private string? _failure;

    internal bool CanInstall { get; }
    internal bool Ready => _ready.HasValue && Enabled;
    internal bool Checking { get; private set; }
    internal string Status { get; private set; }
    internal event Action? Changed;

    internal UpdateService(string settingsPath)
        : this(settingsPath, new UpdateFeed(UpdateFeed.Client, UpdateKey.PublicKey),
            UpdateInstaller.CanInstall, UpdateInstaller.TakeFailureNotice()) { }

    internal UpdateService(string settingsPath, UpdateFeed feed, bool canInstall, string? failure)
    {
        var parent = Path.GetDirectoryName(settingsPath)!;
        _settings = Path.Combine(parent, "updates.json");
        _root = Path.Combine(parent, "updates");
        _feed = feed;
        CanInstall = canInstall;
        _failure = failure;
        _options = new(true, default);
        try
        {
            if (File.Exists(_settings))
                _options = JsonSerializer.Deserialize<Options>(File.ReadAllText(_settings)) ?? _options;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        Status = failure ?? DefaultStatus();
        RemoveOldPackages();
    }

    private string DefaultStatus() => !Enabled ? "已关闭自动更新，可手动检查版本。" :
        !CanInstall ? "当前目录仅支持检查版本，请通过 GitHub 手动更新。" :
        "发现新版后自动下载，正常退出时安装。";

    internal bool Enabled
    {
        get => _options.Enabled;
        set
        {
            if (_closed || _options.Enabled == value) return;
            _options = new(value, default);
            _active?.Cancel();
            Status = Save() ? DefaultStatus() : "无法保存偏好，本次更改仅在当前运行期间生效。";
            if (Ready) Status = $"v{_ready!.Value.Package.Version} 已就绪，退出时安装。";
            Changed?.Invoke();
        }
    }

    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settings)!);
            var temp = _settings + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(_options));
            File.Move(temp, _settings, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task ScheduleAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_exit.Token)) await CheckAsync(false);
        }
        catch (OperationCanceledException) { }
    }

    internal async Task CheckAsync(bool manual)
    {
        if (_closed || Checking || Ready) return;
        if (!_scheduled) { _scheduled = true; _ = ScheduleAsync(); }
        var elapsed = DateTimeOffset.UtcNow - _options.LastCheck;
        if (!manual && (!Enabled || _failure != null || elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromHours(12))) return;
        if (manual) _failure = null;
        Checking = true;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(_exit.Token);
        _active = check;
        Status = "正在检查 GitHub 稳定版…";
        Changed?.Invoke();
        try
        {
            check.CancelAfter(TimeSpan.FromSeconds(30));
            string rid = OperatingSystem.IsWindows() ? "win-x64" :
                RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            var package = await _feed.LatestAsync(rid, check.Token);
            check.Token.ThrowIfCancellationRequested();
            if (package.Version <= Current) Status = $"已是最新版本 v{CurrentVersion}。";
            else if (!Enabled || !CanInstall)
                Status = $"发现 v{package.Version}，可在 GitHub 下载。";
            else
            {
                check.CancelAfter(TimeSpan.FromMinutes(30));
                var directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
                var progress = new Progress<int>(p =>
                {
                    if (_closed || _active != check || !Enabled || Ready) return;
                    Status = $"正在下载 v{package.Version} · {p}%";
                    Changed?.Invoke();
                });
                var path = await _feed.DownloadAsync(package, directory, ((IProgress<int>)progress).Report, check.Token);
                check.Token.ThrowIfCancellationRequested();
                _ready = (package, path);
                Status = $"v{package.Version} 已通过校验，正常退出时安装。";
            }
            _options = _options with { LastCheck = Ready ? default : DateTimeOffset.UtcNow };
            Save();
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException or
            UnauthorizedAccessException or InvalidDataException or JsonException or FormatException or ArgumentException
            or System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            if (!_closed && (Enabled || manual))
                Status = e is InvalidDataException or JsonException or FormatException or System.Security.Cryptography.CryptographicException
                    ? "更新校验失败，已停止安装。请到 GitHub 核对版本。"
                    : "更新暂不可用，请检查网络和可用空间，稍后重试。";
        }
        finally
        {
            _active = null;
            Checking = false;
            if (!_closed) Changed?.Invoke();
        }
    }

    internal void OnExit()
    {
        if (_closed) return;
        _closed = true;
        _exit.Cancel();
        if (!Ready || _ready is not { } ready) return;
        try { UpdateInstaller.ApplyOnExit(ready.Path, ready.Package.Sha256, ready.Package.Version); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
            InvalidDataException or System.ComponentModel.Win32Exception) { }
    }

    private void RemoveOldPackages()
    {
        try
        {
            if (!Directory.Exists(_root) || new DirectoryInfo(_root).LinkTarget != null) return;
            foreach (var dir in new DirectoryInfo(_root).EnumerateDirectories())
            {
                if (dir.LinkTarget != null || !Guid.TryParseExact(dir.Name, "N", out _)) continue;
                foreach (var file in dir.EnumerateFiles("Bdownload-*"))
                {
                    if (file.LinkTarget != null || file.Extension is not (".exe" or ".dmg" or ".part")) continue;
                    if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1) || file.Name.Contains($"-{CurrentVersion}-"))
                        file.Delete();
                }
                if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
