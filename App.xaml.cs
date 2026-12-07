using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace ultra_browser;

public partial class App : Application
{
    private static readonly object CrashLogLock = new();
    private static readonly string CrashLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NeuraPlay", "diagnostics", "crash.log");
    private bool _dispatcherWarningShown;

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrashLog("AppDomain", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog("Task", args.Exception);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        if (args.Exception is OutOfMemoryException)
            return;

        WriteCrashLog("Dispatcher", args.Exception);
        args.Handled = true;
        if (_dispatcherWarningShown)
            return;

        _dispatcherWarningShown = true;
        try
        {
            MessageBox.Show(
                $"O Neura Play encontrou um erro inesperado e registrou os detalhes em:\n{CrashLogPath}\n\nA janela continuará aberta; tente recarregar a aba.",
                "Erro recuperável — Neura Play",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch { }
    }

    internal static void WriteCrashLog(string source, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            var details = exception?.ToString() ?? "Exceção não gerenciada sem detalhes.";
            lock (CrashLogLock)
                File.AppendAllText(CrashLogPath, $"{DateTimeOffset.Now:O} [{source}] {details}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
