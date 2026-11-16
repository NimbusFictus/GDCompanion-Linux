using Avalonia;
using Avalonia.Markup.Xaml;
using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

class Program
{
    private static void Log(string kind, object? error)
    {
        try
        {
            var path = Path.Combine(CompanionDataPaths.DirectoryPath, "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{kind}] {error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }

    [STAThread]
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("task", e.Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log("exit", "process exit");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
