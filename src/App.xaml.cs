using System.Threading;
using System.Windows;

namespace Bdownload;

public partial class App : Application
{
    private Mutex? _instance;
    internal bool SessionEndingRequested { get; private set; }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        SessionEndingRequested = !e.Cancel;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _instance = new Mutex(true, @"Local\Bdownload-BDC62E70-9330-43DE-B557-46EA97F5B806", out var first);
        if (!first)
        {
            MessageBox.Show("Bdownload 已在运行，请从任务栏打开。", "Bdownload", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
