using Avalonia;
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop;

sealed class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        var culturaAr = CultureInfo.GetCultureInfo("es-AR");
        CultureInfo.DefaultThreadCurrentCulture = culturaAr;
        CultureInfo.DefaultThreadCurrentUICulture = culturaAr;
        Thread.CurrentThread.CurrentCulture = culturaAr;
        Thread.CurrentThread.CurrentUICulture = culturaAr;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            EscribirCrashLog("UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            EscribirCrashLog("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        var mutexName = OperatingSystem.IsWindows()
            ? @"Global\SupermercadoERP.Desktop.SingleInstance"
            : "SupermercadoERP.Desktop.SingleInstance";

        _singleInstanceMutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            return;
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            EscribirCrashLog("MainCatch", ex);
            throw;
        }
        finally
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }
    }

    private static void EscribirCrashLog(string origen, Exception? ex)
    {
        if (ex is null) return;
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SupermercadoERP", "logs");
            Directory.CreateDirectory(dir);
            var ruta = Path.Combine(dir, $"desktop-{DateTime.Now:yyyyMMdd}.log");
            File.AppendAllText(ruta,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{origen}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
