using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Bdownload;

public partial class MainWindow : Window
{
    private readonly string _settings;
    private readonly DownloadEngine _engine;
    internal readonly ObservableCollection<DownloadItem> Items = [];
    private static readonly int[] Qualities = [0, 2160, 1440, 1080, 720, 480, 360];
    private CancellationTokenSource? _cancellation;
    private bool _busy, _exiting;
    private string _folder;
    private UpdateService? _updates;
    private bool _normalClose;

    public MainWindow() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bdownload", "settings.json"),
        Path.Combine(AppContext.BaseDirectory, "tools"))
    {
        Loaded += (_, _) => StartUpdates();
    }

    internal MainWindow(string settings, string tools)
    {
        _settings = settings;
        _engine = new(tools);
        var prefs = Preferences.Read(_settings);
        _folder = prefs.Folder;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        FolderText.Text = _folder;
        Quality.SelectedIndex = Math.Max(0, Array.IndexOf(Qualities, prefs.Quality));
        Output.SelectionChanged += (_, _) => RefreshOutput();
        foreach (var entry in prefs.History) Items.Add(new DownloadItem(entry));
        Queue.ItemsSource = Items;
        RefreshQueue();
        Loaded += (_, _) => Links.Focus();
    }

    private void StartUpdates()
    {
        if (_updates != null) return;
        try
        {
            _updates = new UpdateService(_settings);
            _updates.Changed += RefreshUpdates;
            RefreshUpdates();
            _ = CheckForUpdates(false);
        }
        catch (Exception)
        {
            UpdateStatus.Text = "暂时无法检查更新，请从 GitHub 下载新版。";
        }
    }

    private void RefreshUpdates()
    {
        if (_updates is not { } service) return;
        UpdateLabel.Text = service.Ready ? "待安装" : "更新";
        AutoUpdate.IsChecked = service.Enabled;
        AutoUpdate.Content = service.CanInstall ? "自动更新" : "自动检查更新";
        UpdateHint.Text = service.CanInstall
            ? "从 GitHub 下载并校验新版，正常退出时安装。\n更新不会中断下载或导出。"
            : "便携版只检查新版本，请从 GitHub 下载并完整解压。安装版支持退出时自动安装。";
        CheckUpdate.IsEnabled = !service.Checking && !service.Ready;
        CheckUpdate.Content = service.Ready ? "已就绪" : service.Checking ? "检查中…" : "检查更新";
        UpdateStatus.Text = service.Status;
    }

    private void ShowUpdates(object sender, RoutedEventArgs e)
    {
        AppVersion.Text = $"Bdownload  ·  当前版本 v{UpdateService.CurrentVersion}";
        if (_updates == null)
        {
            AutoUpdate.IsEnabled = CheckUpdate.IsEnabled = false;
            UpdateStatus.Text = "自动更新不可用，请从 GitHub 下载新版。";
        }
        UpdatePanel.Visibility = Visibility.Visible;
        CloseUpdates.Focus();
    }

    private void HideUpdates(object sender, RoutedEventArgs e)
    {
        UpdatePanel.Visibility = Visibility.Collapsed;
        UpdateButton.Focus();
    }

    private async void ToggleUpdates(object sender, RoutedEventArgs e)
    {
        if (_updates == null) return;
        try { _updates.Enabled = AutoUpdate.IsChecked == true; }
        catch (Exception)
        {
            RefreshUpdates();
            UpdateStatus.Text = "无法保存自动更新设置，请检查本机设置目录的写入权限。";
            return;
        }
        RefreshUpdates();
        if (_updates.Enabled && !_updates.Ready) await CheckForUpdates(true);
    }

    private async void ManualUpdate(object sender, RoutedEventArgs e) => await CheckForUpdates(true);

    private async Task CheckForUpdates(bool manual)
    {
        if (_updates == null || _updates.Checking) return;
        try { await _updates.CheckAsync(manual); }
        catch (Exception) { UpdateStatus.Text = "检查更新失败，请稍后重试或从 GitHub 下载。"; }
    }

    private void OpenReleases(object sender, RoutedEventArgs e)
    {
        const string url = "https://github.com/RosyStorm/Bdownload/releases/latest";
        try { using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { UpdateStatus.Text = $"请在浏览器打开 {url}"; }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_updates != null)
        {
            _updates.Changed -= RefreshUpdates;
            if (_normalClose && !_busy && Application.Current is App { SessionEndingRequested: false })
                _updates.OnExit();
        }
        base.OnClosed(e);
    }

    private void Save()
    {
        try
        {
            var records = Items.Where(i => i.IsActive).Concat(Items.Where(i => !i.IsActive).Take(100));
            new Preferences(_folder, Qualities[Quality.SelectedIndex], records.Select(i => i.Snapshot()).ToList()).Save(_settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowNotice("无法写入本地设置。下载仍可继续，但重启后可能无法恢复记录。");
        }
    }

    internal void RefreshQueue()
    {
        var active = Items.Count(i => i.IsActive);
        Empty.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Queue.Visibility = Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearHistory.Visibility = Items.Count > active ? Visibility.Visible : Visibility.Collapsed;
        QueueCount.Text = Items.Count.ToString();
        StartLabel.Text = active > 0 ? "加入队列" : "开始下载";
    }

    private void ShowNotice(string text = "")
    {
        Notice.Text = text;
        Notice.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        ShowNotice();
        bool hasText = Links.Text.Length > 0;
        Placeholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        EmptyInput.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        bool weChat = false, douyin = false, xhs = false, hasBili = true;
        if (hasText)
        {
            try
            {
                var links = BiliLinks.Parse(Links.Text);
                weChat = links.Any(BiliLinks.IsWeChat);
                douyin = links.Any(BiliLinks.IsDouyin);
                xhs = links.Any(BiliLinks.IsXiaohongshu);
                hasBili = links.Any(s => !BiliLinks.IsWeChat(s) && !BiliLinks.IsDouyin(s) && !BiliLinks.IsXiaohongshu(s));
            }
            catch (FormatException) { } // Incomplete input is validated on submit.
        }
        BiliOptions.Visibility = hasBili ? Visibility.Visible : Visibility.Collapsed;
        KeepDanmaku.Visibility = BiliOptions.Visibility;
        DirectOptions.Visibility = hasBili ? Visibility.Collapsed : Visibility.Visible;
        WeChatOptions.Visibility = weChat ? Visibility.Visible : Visibility.Collapsed;
        DouyinOptions.Visibility = douyin ? Visibility.Visible : Visibility.Collapsed;
        XiaohongshuOptions.Visibility = xhs ? Visibility.Visible : Visibility.Collapsed;
        ResolverPanel.Visibility = !hasText || weChat ? Visibility.Visible : Visibility.Collapsed;
    }

    private OutputMode SelectedOutput => (OutputMode)Output.SelectedIndex;

    private void RefreshOutput()
    {
        bool video = SelectedOutput != OutputMode.AudioOnly;
        Quality.IsEnabled = NoWatermark.IsEnabled = KeepDanmaku.IsEnabled = video;
        Quality.Opacity = NoWatermark.Opacity = KeepDanmaku.Opacity = video ? 1 : .5;
        DirectHint.Text = video ? "画质以网页提供的版本为准" : "仅保存音频，不输出画面";
        OutputHint.Text = SelectedOutput switch
        {
            OutputMode.AudioOnly => "仅保存 M4A 音频，原视频需要有音轨",
            OutputMode.VideoOnly => "仅保存无声的 MP4 画面",
            OutputMode.Separate => "分别保存静音 MP4 和同名的 M4A 音频",
            _ => "默认将画面和声音合并为一个 MP4 文件"
        };
    }

    private void Paste(object sender, RoutedEventArgs e)
    {
        try
        {
            var value = Clipboard.GetText().Trim();
            if (value.Length == 0) { ShowNotice("剪贴板中没有文本，请先复制视频链接。"); return; }
            Links.Text = string.IsNullOrWhiteSpace(Links.Text) ? value : Links.Text.TrimEnd() + Environment.NewLine + value;
            Links.CaretIndex = Links.Text.Length;
            Links.ScrollToEnd();
            Links.Focus();
        }
        catch (System.Runtime.InteropServices.ExternalException) { ShowNotice("无法读取剪贴板，请用 Ctrl + V 粘贴。"); }
    }

    private void ClearInput(object sender, RoutedEventArgs e)
    {
        Links.Clear();
        Links.Focus();
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (UpdatePanel.IsVisible)
        {
            if (e.Key == Key.Escape) { e.Handled = true; HideUpdates(this, e); }
            return;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Enqueue();
        }
    }

    private void StartClick(object sender, RoutedEventArgs e) => Enqueue();

    private int QueueEnd()
    {
        for (int i = Items.Count - 1; i >= 0; i--)
            if (Items[i].IsActive) return i + 1;
        return 0;
    }

    internal DownloadRequest RequestFor(string link)
    {
        bool weChat = BiliLinks.IsWeChat(link);
        bool direct = weChat || BiliLinks.IsDouyin(link) || BiliLinks.IsXiaohongshu(link);
        bool video = SelectedOutput != OutputMode.AudioOnly;
        return new(link, _folder, direct || !video ? 0 : Qualities[Quality.SelectedIndex], !direct && Parts.SelectedIndex == 1,
            AllowPublicResolver: weChat && Resolver.IsChecked == true, NoWatermark: video && NoWatermark.IsChecked == true,
            Mode: SelectedOutput, KeepDanmaku: video && !direct && KeepDanmaku.IsChecked == true);
    }

    private void Enqueue()
    {
        try
        {
            var links = BiliLinks.Parse(Links.Text);
            var requests = links.Select(RequestFor).Where(request => !AlreadyActive(request)).ToList();
            if (requests.Count == 0) { ShowNotice("相同任务已在下载队列中。"); return; }
            var at = QueueEnd();
            var first = at;
            foreach (var request in requests) Items.Insert(at++, new(request));
            Links.Clear();
            ShowNotice();
            RefreshQueue();
            Queue.ScrollIntoView(Items[first]);
            Save();
            RunQueue();
        }
        catch (FormatException e) { ShowNotice(e.Message); Links.Focus(); }
    }

    private bool AlreadyActive(DownloadRequest request) =>
        Items.Any(i => i.IsActive && (i.Request == request ||
            (i.IsWeChat && (i.Request with { AllowPublicResolver = request.AllowPublicResolver }) == request)));

    private async void RunQueue()
    {
        if (_busy || _exiting) return;
        _busy = true;
        try
        {
            while (!_exiting && Items.FirstOrDefault(i => i.State == Stage.Waiting) is { } item)
            {
                // Switching off also withdraws consent for jobs still waiting in the queue.
                if (Resolver.IsChecked != true) item.SetResolver(false);
                using var current = new CancellationTokenSource();
                _cancellation = current;
                item.Start();
                var progress = new Progress<Transfer>(item.Update);
                try
                {
                    await Task.Run(() => _engine.DownloadAsync(item.Request, progress, current.Token));
                    item.Finish();
                }
                catch (Exception) when (current.IsCancellationRequested) { item.Stop(); }
                catch (Exception e)
                {
                    item.Fail(e switch
                    {
                        OperationCanceledException => "连接或文件检查超时，请重试。",
                        UnauthorizedAccessException => "没有写入权限，请更换保存目录。",
                        HttpRequestException => "无法连接短链接，请检查网络或使用完整视频链接。",
                        _ => e.Message
                    });
                }
                finally
                {
                    _cancellation = null;
                    RefreshQueue();
                    Save();
                }
            }
        }
        finally
        {
            _busy = false;
            if (_exiting) Close();
        }
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        var item = (DownloadItem)((Button)sender).DataContext;
        if (item.IsRunning)
        {
            item.Stopping();
            _cancellation?.Cancel();
        }
        else if (item.State == Stage.Waiting) item.Stop();
        RefreshQueue();
        Save();
    }

    private void RetryClick(object sender, RoutedEventArgs e)
    {
        var item = (DownloadItem)((Button)sender).DataContext;
        if (!item.CanRetry) return;
        if (AlreadyActive(item.Request)) { ShowNotice("相同任务已在下载队列中。"); return; }
        ShowNotice();
        Items.Remove(item);
        var at = QueueEnd();
        item.SetResolver(Resolver.IsChecked == true);
        item.Reset();
        Items.Insert(at, item);
        RefreshQueue();
        Queue.ScrollIntoView(item);
        Save();
        RunQueue();
    }

    private void ClearRecords(object sender, RoutedEventArgs e)
    {
        foreach (var item in Items.Where(i => !i.IsActive).ToList()) Items.Remove(item);
        RefreshQueue();
        Save();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        var item = (DownloadItem)((Button)sender).DataContext;
        if (item.IsActive) return;
        Items.Remove(item);
        RefreshQueue();
        Save();
    }

    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择下载文件的保存目录", Multiselect = false };
        if (Directory.Exists(_folder)) dialog.InitialDirectory = _folder;
        if (dialog.ShowDialog(this) != true) return;
        _folder = dialog.FolderName;
        FolderText.Text = _folder;
        ShowNotice();
        Save();
    }

    private void OpenFolder(object sender, RoutedEventArgs e) => Open(_folder, null);
    private void EditLocal(object sender, RoutedEventArgs e) => EditVideo(_folder, null);
    private void EditItem(object sender, RoutedEventArgs e)
    {
        var item = (DownloadItem)((Button)sender).DataContext;
        if (item.CanEdit) EditVideo(item.Request.Folder, item.Count == 1 ? item.FilePath : null);
    }

    private void EditVideo(string folder, string? source)
    {
        if (source == null)
        {
            var picker = new OpenFileDialog { Title = "选择要去水印的视频", Filter = "MP4 视频|*.mp4", CheckFileExists = true };
            if (Directory.Exists(folder)) picker.InitialDirectory = folder;
            if (picker.ShowDialog(this) != true) return;
            source = picker.FileName;
        }
        else if (!DownloadEngine.IsOutputFile(folder, source))
        {
            ShowNotice("找不到原来的视频，请点击“本地去水印”重新选择。");
            return;
        }
        ShowNotice();
        new WatermarkWindow(_engine, source) { Owner = this }.ShowDialog();
    }
    private void OpenOriginalFolder(object sender, RoutedEventArgs e) =>
        Open(((DownloadItem)((Button)sender).DataContext).Request.Folder, null);
    private void OpenItem(object sender, RoutedEventArgs e)
    {
        var item = (DownloadItem)((Button)sender).DataContext;
        Open(item.Request.Folder, item.SingleFile ? item.FilePath : null, item.Request.Mode);
    }

    private void Open(string folder, string? file, OutputMode mode = OutputMode.Merged)
    {
        try
        {
            if (file == null) Directory.CreateDirectory(folder);
            else if (!DownloadEngine.IsOutputFile(folder, file, mode))
            {
                ShowNotice("找不到原来的文件，可能已被移动或重命名。");
                return;
            }
            Process.Start(new ProcessStartInfo(file ?? folder) { UseShellExecute = true });
            ShowNotice();
        }
        catch (Exception e) { ShowNotice("无法打开，请检查目录或默认播放器。" + e.Message); }
    }

    private void Help(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, """
            粘贴哔哩哔哩链接、BV / av 号、抖音、小红书视频笔记或微信视频号分享链接，每行一个。点击“开始下载”或按 Ctrl + Enter。

            默认将音画合并为一个 MP4。可单独保存 M4A 音频或静音 MP4，选择“音画分离”会分别保存这两个文件。重试沿用原任务的输出设置。

            勾选“保留 B 站弹幕”可为每个分 P 另存同名 .ass 文件。用支持 ASS 的播放器打开视频，若未自动显示弹幕，可手动加载该字幕文件。

            小红书支持 xhslink.com 短链、视频笔记网页和整段分享文案。若分享过期，请重新复制。图文笔记、私密或需登录的内容不支持。

            勾选“优先无水印”后，抖音会请求无水印版，获取不到时会提示失败。其他平台优先选择未标注水印的播放源，仍可能含有内嵌标识。重试沿用原选择。

            点击已完成任务的“去水印”，或从“本地去水印”打开 MP4。在预览中框选固定标识，查看效果后另存副本。选区会应用到整段视频，可能留下模糊痕迹。

            视频号优先使用微信公开预览。如果只返回封面，可选择“允许视频号第三方解析”。开启后，新建或重试任务会在需要时把视频号短链发送到 ynvan.com，对方可看到短链和请求 IP。重启后开关自动关闭。

            “当前分 P”保留链接里的 p 参数，未指定时取第一集。“全部分 P”会保存该视频的所有分 P。番剧单集链接只取这一集，整季链接按所选范围处理。

            画质和分 P 设置只用于 B 站，支持续传时会接着下载。其他平台按网页提供的画质保存为 MP4，停止后再次下载会从头开始。

            保存目录和最近 100 条记录保存在本机。移除或清空记录不会删除视频。请仅下载有权保存的公开内容。
            """, "使用说明  ·  Bdownload", MessageBoxButton.OK, MessageBoxImage.Information);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (OwnedWindows.OfType<WatermarkWindow>().Any()) { e.Cancel = true; return; }
        if (_busy)
        {
            e.Cancel = true;
            if (_exiting || MessageBox.Show(this, "仍有任务在下载，确定停止并退出吗？\n已保存的文件会保留，下次打开可点击“继续”。",
                "Bdownload", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            _exiting = true;
            IsEnabled = false;
            foreach (var item in Items.Where(i => i.State == Stage.Waiting)) item.Stop();
            _cancellation?.Cancel();
            if (_busy) return;
            e.Cancel = false;
        }
        Save();
        base.OnClosing(e);
        _normalClose = !e.Cancel;
    }
}
