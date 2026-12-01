using System.IO;
using System.Threading;
using System.Windows;
using ProcessResourceMonitor.Core.Storage;
using ProcessResourceMonitor.Services;

namespace ProcessResourceMonitor;

public partial class App : Application
{
    private Mutex? _singleInstance;

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogException(e.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, e) => { LogException(e.Exception); e.Handled = true; };
    }

    private bool _ownsMutex;
    private HistoryStore? _history;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            StartApplication();
        }
        catch (Exception ex)
        {
            LogException(ex);
            MessageBox.Show("启动失败：" + ex.Message, "进程资源监视器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void StartApplication()
    {

        _singleInstance = new Mutex(true, "ProcessResourceMonitor.SingleInstance", out _ownsMutex);
        if (!_ownsMutex)
        {
            MessageBox.Show("进程资源监视器已在运行。", "进程资源监视器", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var settings = AppSettings.Load();
        var theme = ThemeService.FromSettings(settings.Theme);
        ThemeService.Apply(theme);

        var dataRoot = ResolveDataRoot(settings);
        try
        {
            Directory.CreateDirectory(dataRoot);
            _history = new HistoryStore(Path.Combine(dataRoot, "history"), settings.RetentionDays);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法初始化数据目录：\n{dataRoot}\n\n{ex.Message}", "进程资源监视器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        var window = new MainWindow(settings, _history);
        ThemeService.AttachWindow(window);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _history?.Dispose();
        if (_ownsMutex)
        {
            try { _singleInstance?.ReleaseMutex(); } catch { }
        }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static void LogException(Exception? ex)
    {
        try
        {
            var text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + ex + Environment.NewLine + Environment.NewLine;
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "startup-error.log"), text);
        }
        catch { }
    }

    private static string ResolveDataRoot(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.DataDirectory))
        {
            return Path.IsPathRooted(settings.DataDirectory)
                ? settings.DataDirectory
                : Path.Combine(AppContext.BaseDirectory, settings.DataDirectory);
        }
        return Path.Combine(AppContext.BaseDirectory, "data");
    }
}
