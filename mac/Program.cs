using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace Bdownload;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
}

internal sealed class App : Application
{
    public override void Initialize()
    {
        Name = "Bdownload";
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var config = Path.Combine(home, "Library", "Application Support", "Bdownload");
            var tools = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Helpers"));
            bool check = desktop.Args is ["--smoke-test"];
            if (check) config = Directory.CreateTempSubdirectory("Bdownload smoke ").FullName;
            var window = new MainWindow(Path.Combine(config, "settings.json"), tools);
            desktop.MainWindow = window;
            if (!check)
                window.Opened += (_, _) => window.StartUpdates();
            if (check)
                window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        CheckWindow(window, tools);
                        Console.WriteLine($"Bdownload macOS UI OK ({RuntimeInformation.ProcessArchitecture})");
                        desktop.Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine(ex);
                        desktop.Shutdown(1);
                    }
                    finally
                    {
                        Directory.Delete(config, recursive: true);
                    }
                }, DispatcherPriority.Background);
        }
        base.OnFrameworkInitializationCompleted();
    }

    // Exercise the installed app, including compiled resources and bindings, without
    // touching the user's real history, clipboard, network or output directory.
    private static void CheckWindow(MainWindow window, string tools)
    {
        if (!window.IsVisible || window.Bounds.Width < 1) throw new InvalidOperationException("No app window");
        foreach (var name in new[] { "yt-dlp", "ffmpeg", "ffprobe", "bili-page" })
            if (!File.Exists(DownloadEngine.ToolPath(tools, name))) throw new FileNotFoundException(name);

        T Control<T>(string name) where T : Control =>
            window.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing {name}");
        var links = Control<TextBox>("Links");
        var output = Control<ComboBox>("Output");
        var comments = Control<CheckBox>("KeepDanmaku");
        var resolver = Control<CheckBox>("Resolver");
        links.Text = "BV1gE411a7hi";
        var link = BiliLinks.Parse(links.Text).Single();
        if (output.ItemCount != 4 || output.SelectedIndex != 0 || resolver.IsChecked == true)
            throw new InvalidOperationException("Invalid download defaults");
        comments.IsChecked = true;
        if (!window.RequestFor(link).KeepDanmaku) throw new InvalidOperationException("Danmaku checkbox");
        foreach (var mode in Enum.GetValues<OutputMode>())
        {
            output.SelectedIndex = (int)mode;
            var request = window.RequestFor(link);
            if (request.Mode != mode || (mode == OutputMode.AudioOnly && request.KeepDanmaku))
                throw new InvalidOperationException($"Invalid output mode {mode}");
        }
        links.Text = "";
    }
}
