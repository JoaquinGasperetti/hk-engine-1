using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace HkEngine.Runtime;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ReportFatalError("Error inesperado en HK Engine Runtime", e.Exception);
        e.Handled = true;
        Shutdown(1);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            ReportFatalError("Error fatal en HK Engine Runtime", ex);
    }

    private static void ReportFatalError(string title, Exception ex)
    {
        try
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "runtime_crash.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {title}\n{ex}\n\n");
        }
        catch { /* ignore logging failures */ }

        MessageBox.Show(
            $"{ex.Message}\n\nDetalles guardados en runtime_crash.log",
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
