using System.Diagnostics;
using System.IO;
#if WINDOWS
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
#else
using SkiaSharp;
#endif

namespace Bdownload;

internal static class WatermarkChecks
{
    public static async Task RunAsync(string tools, string output)
    {
        var root = Directory.CreateDirectory(Path.Combine(output, "水印 " + Guid.NewGuid().ToString("N")[..8])).FullName;
        var source = Path.Combine(root, "测试 & 100%.mp4");
        var engine = new DownloadEngine(tools);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;

        async Task Ffmpeg(params string[] args)
        {
            var start = new ProcessStartInfo(DownloadEngine.ToolPath(tools, "ffmpeg"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                ArgumentList = { "-nostdin", "-v", "error", "-n" }
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(token);
            Check(process.ExitCode == 0, "Test video creation failed: " + await errors);
        }

        // Reuse the local media fixture from DouyinChecks when available. Never synthesize audio here.
        var fixture = Directory.EnumerateDirectories(output, "抖音 *").Select(d => Path.Combine(d, "sample.mp4"))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        const string picture = "color=c=black:s=160x90:r=12:d=1,drawbox=x=72:y=30:w=24:h=14:c=white:t=fill," +
            "drawbox=x=0:y=0:w=12:h=10:c=white:t=fill";
        string[] audio = fixture == null ? [] : ["-protocol_whitelist", "file", "-f", "mov", "-i", fixture, "-map", "1:a:0", "-c:a", "copy"];
        await Ffmpeg(["-f", "lavfi", "-i", picture, .. audio, "-map", "0:v", "-c:v", "libx264", source]);
        var original = await File.ReadAllBytesAsync(source, token);
        WatermarkRegion[] areas = [new(.4, .25, .25, .32), new(0, 0, .125, .2)];
        var before = Decode(await engine.PreviewFrameAsync(source, .25, token));
        var after = Decode(await engine.PreviewFrameAsync(source, .25, areas, token));
        Check(Pixel(before, 84, 36) > 225 && Pixel(before, 5, 5) > 225 && Pixel(after, 84, 36) < 30 &&
            Pixel(after, 5, 5) < 30, "Preview did not repair both marked areas");

        var progress = new Monitor();
        string cleaned = await engine.RemoveWatermarkAsync(source, areas, progress, token);
        var info = await engine.ProbeAsync(cleaned, token);
        Check(cleaned != source && DownloadEngine.IsOutputFile(root, cleaned) && info.Resolution == "160 × 90" &&
            info.HasAudio == (fixture != null) && progress.Percent == 100, "Export dropped content or progress");
        var frame = Decode(await engine.PreviewFrameAsync(cleaned, 0, token));
        Check(Pixel(frame, 84, 36) < 30 && Pixel(frame, 5, 5) < 30, "Exported marks differ from preview");
        string second = await engine.RemoveWatermarkAsync(source, areas, new Monitor(), token);
        Check(second != cleaned && File.Exists(cleaned) && original.SequenceEqual(await File.ReadAllBytesAsync(source, token)),
            "Export replaced a source or earlier result");

        string rotated = Path.Combine(root, "rotated.mp4");
        await Ffmpeg("-display_rotation:v:0", "90", "-i", source, "-c", "copy", rotated);
        string upright = await engine.RemoveWatermarkAsync(rotated, [new(.22, .30, .45, .40)], new Monitor(), token);
        var portrait = Decode(await engine.PreviewFrameAsync(upright, 0, token));
        Check(portrait.PixelWidth == 90 && portrait.PixelHeight == 160 && Pixel(portrait, 37, 76) < 30,
            "Repair must use the displayed orientation");

        var existing = Directory.GetFiles(root).Order().ToArray();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            await engine.RemoveWatermarkAsync(source, areas, new Monitor(stop), stop.Token);
            throw new Exception("Cancellation did not stop export");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested) { }
        try
        {
            await engine.RemoveWatermarkAsync(source, [new(.9, .9, .4, .3)], new Monitor(), token);
            throw new Exception("An out-of-frame region was accepted");
        }
        catch (InvalidDataException) { }
        Check(existing.SequenceEqual(Directory.GetFiles(root).Order()), "Cancelled or failed export left partial files");
    }

#if WINDOWS
    private static BitmapSource Decode(byte[] png)
    {
        using var input = new MemoryStream(png);
        var decoded = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var image = new FormatConvertedBitmap(decoded.Frames[0], PixelFormats.Bgra32, null, 0);
        image.Freeze();
        return image;
    }

    private static int Pixel(BitmapSource image, int x, int y)
    {
        byte[] pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0];
    }
#else
    // The macOS build already includes Skia. No window server is needed to check the preview.
    private sealed record Frame(int PixelWidth, int PixelHeight, SKColor[] Pixels);

    private static Frame Decode(byte[] png)
    {
        using var image = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid preview PNG");
        return new(image.Width, image.Height, image.Pixels);
    }

    private static int Pixel(Frame image, int x, int y) => image.Pixels[y * image.PixelWidth + x].Blue;
#endif

    private sealed class Monitor(CancellationTokenSource? stop = null) : IProgress<double>
    {
        public double Percent { get; private set; }
        public void Report(double value)
        {
            Check(value >= Percent && value <= 100, "Invalid progress");
            Percent = value;
            if (value is > 0 and < 100) stop?.Cancel();
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
