using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace Bdownload;

internal enum Stage { Waiting, Running, Stopping, Stopped, Failed, Complete }

internal sealed record HistoryItem(DownloadRequest Request, string Title, string Detail, Stage Stage, string? FilePath, int Count);
internal sealed record Preferences(string Folder, int Quality, List<HistoryItem> History)
{
    public static string DefaultFolder
    {
        get
        {
            if (OperatingSystem.IsMacOS())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies", "Bdownload");
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrEmpty(videos)) videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
            return Path.Combine(videos, "Bdownload");
        }
    }

    internal static Preferences Read(string path)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path));
            if (saved != null && ValidFolder(saved.Folder) && saved.History != null)
            {
                saved.History.RemoveAll(entry => entry?.Request == null || !ValidFolder(entry.Request.Folder) ||
                    string.IsNullOrWhiteSpace(entry.Request.Link) || !ValidLink(entry.Request.Link) ||
                    !Enum.IsDefined(entry.Request.Mode) || !Enum.IsDefined(entry.Stage) || string.IsNullOrWhiteSpace(entry.Title));
                return saved;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException) { }
        return new(DefaultFolder, 0, []);
    }

    private static bool ValidFolder(string? folder) => !string.IsNullOrWhiteSpace(folder) &&
        Path.IsPathFullyQualified(folder) && folder.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    private static bool ValidLink(string url)
    {
        try { return BiliLinks.Parse(url) is [var link] && link == url; }
        catch (FormatException) { return false; }
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}

internal sealed class DownloadItem : INotifyPropertyChanged
{
    private int _danmakuSaved;
    public DownloadRequest Request { get; private set; }
    public bool IsWeChat => BiliLinks.IsWeChat(Request.Link);
    public bool IsDouyin => BiliLinks.IsDouyin(Request.Link);
    public bool IsXiaohongshu => BiliLinks.IsXiaohongshu(Request.Link);
    public string Title { get; private set; }
    public string Detail { get; private set; } = "";
    public string? FilePath { get; private set; }
    public int Count { get; private set; }
    public Stage State { get; private set; }
    public bool IsActive => State is Stage.Waiting or Stage.Running or Stage.Stopping;
    public bool IsRunning => State == Stage.Running;
    public bool CanRetry => State is Stage.Failed or Stage.Stopped;
    public bool Completed => State == Stage.Complete;
    public bool SingleFile => Completed && Count == 1 && Request.Mode != OutputMode.Separate;
    public bool IsAudioOnly => Request.Mode == OutputMode.AudioOnly;
    public bool CanEdit => Completed && !IsAudioOnly;
    public bool CanCancel => State is Stage.Waiting or Stage.Running;
    public string RetryLabel => State == Stage.Stopped ? "继续" : "重试";
    public string Badge => State switch
    {
        Stage.Waiting => "排队中",
        Stage.Running => "下载中",
        Stage.Stopping => "停止中",
        Stage.Stopped => "已停止",
        Stage.Failed => "失败",
        _ => "已完成"
    };
    public double Percent { get; private set; }
    public bool Indeterminate { get; private set; }
    public string OutputLabel => Request.Mode switch
    {
        OutputMode.AudioOnly => "仅音频",
        OutputMode.VideoOnly => "仅画面",
        OutputMode.Separate => "音画分离",
        _ => "音画合并"
    };
    public string Tooltip => $"{Title}\n{OutputLabel}{(Request.KeepDanmaku ? " · 已选保留弹幕" : "")}\n{Detail}\n" +
        $"{(IsXiaohongshu ? Request.Link.Split('?')[0] : Request.Link)}\n{(SingleFile ? FilePath : Request.Folder)}";
    public string OpenLabel => !SingleFile ? "打开目录" : IsAudioOnly ? "播放音频" : "播放";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public DownloadItem(DownloadRequest request)
    {
        Request = request;
        Title = new Uri(request.Link).AbsolutePath.TrimEnd('/').Split('/')[^1];
        Reset();
    }

    public DownloadItem(HistoryItem entry) : this(entry.Request)
    {
        Title = entry.Title;
        State = entry.Stage;
        Count = entry.Count;
        FilePath = entry.FilePath;
        if (IsActive) Stop();
        else Detail = entry.Detail;
    }

    internal HistoryItem Snapshot() => new(Request, Title, Detail, State, FilePath, Count);

    public void SetResolver(bool enabled)
    {
        if (IsWeChat) Request = Request with { AllowPublicResolver = enabled };
    }

    public void Reset()
    {
        FilePath = null;
        Count = 0;
        _danmakuSaved = 0;
        State = Stage.Waiting;
        var quality = IsAudioOnly ? "B 站" : Request.Quality == 0 ? "最高可用" : Request.Quality + "P";
        Detail = IsXiaohongshu ? "小红书  ·  等待下载" : IsDouyin ? "抖音  ·  等待下载" : IsWeChat ? "微信视频号  ·  等待下载" :
            quality + (Request.AllParts ? "  ·  全部分 P" : "  ·  当前分 P") + "  ·  等待下载";
        Changed();
    }

    private void Set(Stage state, string detail)
    {
        State = state;
        Detail = detail;
        Changed();
    }

    public void Start()
    {
        Indeterminate = true;
        Percent = 0;
        Set(Stage.Running, "正在读取视频信息…");
    }

    public void Update(Transfer transfer)
    {
        if (State != Stage.Running) return;
        if (transfer.Title.Length > 0) Title = transfer.Title;
        Detail = transfer.Detail;
        Percent = transfer.Percent ?? 0;
        Indeterminate = transfer.Percent == null;
        if (transfer.File != null)
        {
            Count++;
            FilePath = transfer.File;
            if (transfer.DanmakuSaved == true) _danmakuSaved++;
        }
        Changed();
    }

    public void Stopping() => Set(Stage.Stopping, "正在停止下载…");
    public void Stop() => Set(Stage.Stopped, "点击继续可重新连接，已有文件将保留。");
    public void Fail(string error) => Set(Stage.Failed, (Count > 0 ? $"已保存 {Count} 项  ·  " : "") + error);

    public void Finish()
    {
        if (Count == 0) { Fail("未检测到下载文件，请重试。"); return; }
        string unit = Request.Mode switch
        {
            OutputMode.Separate => "组 MP4 + M4A",
            OutputMode.AudioOnly => "个 M4A 文件",
            _ => "个 MP4 文件"
        };
        string comments = Request.KeepDanmaku ? $"  ·  弹幕 {_danmakuSaved}/{Count}" : "";
        Set(Stage.Complete, Count > 1 ? $"已完成 {Count} {unit}{comments}  ·  {Request.Folder}" : Detail);
    }
}
