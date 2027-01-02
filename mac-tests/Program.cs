using Bdownload;
using System.Runtime.InteropServices;

if ((args.Length != 1 && args is not [_, "--live" or "--bili-live"]) || !Directory.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: dotnet run --project mac-tests/MacChecks.csproj -c Release -- /path/to/tools [--live | --bili-live]");
    return 2;
}

var tools = Path.GetFullPath(args[0]);
Console.WriteLine($"Testing {RuntimeInformation.RuntimeIdentifier} ({RuntimeInformation.ProcessArchitecture})");
foreach (var tool in new[] { "yt-dlp", "ffmpeg", "ffprobe" })
{
    var path = DownloadEngine.ToolPath(tools, tool);
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"Missing bundled tool {tool}");
        return 2;
    }
}

if (args is [_, "--bili-live"]) return await BiliLiveChecks.RunAsync(tools);
if (args is [_, "--live"]) return await LiveChecks.RunAsync(tools);

// Keep both settings and downloaded files separate from the user's real library.
var work = Directory.CreateTempSubdirectory("Bdownload Mac ");
try
{
    var root = work.FullName;
    LinkChecks.Run();
    BiliPageChecks.Run();
    await UpdateChecks.RunAsync();
    CheckHistory(root);
    await EngineChecks.RunAsync(tools, root, online: false);
    await DanmakuChecks.RunAsync(root);
    Console.WriteLine("Links, queue history, engine and danmaku passed.");
    await MediaChecks.RunAsync(tools, root, online: false);
    Console.WriteLine("Bilibili local playlist, track repair and four output modes passed.");
    await WeChatChecks.RunAsync(tools, root);
    await DouyinChecks.RunAsync(tools, root);
    await XiaohongshuChecks.RunAsync(tools, root);
    Console.WriteLine("WeChat, Douyin and Xiaohongshu fixture transfers passed.");
    await WatermarkChecks.RunAsync(tools, root);
    Console.WriteLine("Watermark preview, export, rotation and cancellation passed.");
    return EditorChecks.Run(tools, root);
}
finally
{
    work.Delete(recursive: true);
}

static void CheckHistory(string root)
{
    string settings = Path.Combine(root, "Application Support", "Bdownload", "settings.json");
    string folder = Path.Combine(root, "样例 视频");
    var requests = Enum.GetValues<OutputMode>().Select(mode =>
        new DownloadRequest("https://www.bilibili.com/video/BV1xx411c7mD", folder, 720, AllParts: true,
            NoWatermark: mode != OutputMode.AudioOnly, Mode: mode, KeepDanmaku: mode != OutputMode.AudioOnly)).ToList();
    requests.Add(new DownloadRequest("https://weixin.qq.com/sph/MockShare1", folder, 0, false, AllowPublicResolver: true));
    var history = requests.Select(request =>
    {
        var item = new DownloadItem(request);
        item.Start();
        return item.Snapshot();
    }).ToList();
    var preferences = new Preferences(folder, 720, history);
    preferences.Save(settings);
    preferences.Save(settings);
    var saved = Preferences.Read(settings);
    var items = saved.History.Select(entry => new DownloadItem(entry)).ToList();
    if (saved.Folder != folder || saved.Quality != 720 || items.Any(item => item.State != Stage.Stopped || !item.CanRetry) ||
        !items.Select(item => item.Request).SequenceEqual(requests.Select(r => r with { AllowPublicResolver = false })))
        throw new InvalidDataException("History must preserve output options, stop active jobs and forget resolver consent");
}
