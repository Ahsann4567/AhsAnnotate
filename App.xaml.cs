using System.Windows;
using System.Windows.Threading;
using AhsAnnotate.Services;

namespace AhsAnnotate;

public partial class App : Application
{
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Last-resort safety: on any unhandled exception, try to autosave
        // annotations + session journal before showing the error, so work
        // is not lost even if the app then has to close.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            ErrorLog.Append(args.ExceptionObject as Exception, "AppDomain.UnhandledException");
            EmergencySave();
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Append(args.Exception, "UnobservedTaskException");
            EmergencySave();
            args.SetObserved();
        };

        try
        {
            _window = new MainWindow(e?.Args is { Length: > 0 } ? e.Args[0] : null);
            MainWindow = _window;
            _window.Show();
        }
        catch (Exception ex)
        {
            ErrorLog.Append(ex, "OnStartup");
            try
            {
                MessageBox.Show(
                    "AhsAnnotate could not start.\n\n" + ex.Message +
                    "\n\nDetails saved to error.log (%AppData%\\AhsAnnotate\\error.log).",
                    "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { /* nothing more we can do */ }
            Shutdown();
        }
    }

    private void EmergencySave()
    {
        try { _window?.EmergencySave(); }
        catch { /* nothing more we can do */ }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Append(e.Exception, "DispatcherUnhandledException");
        EmergencySave();
        try
        {
            MessageBox.Show(
                "Something went wrong, but your annotations were autosaved.\n\n" +
                "কিছু একটা সমস্যা হয়েছে, তবে annotation autosave হয়ে গেছে।\n\n" +
                (e.Exception?.Message ?? "Unknown error") +
                "\n\nDetails saved to error.log (%AppData%\\AhsAnnotate\\error.log).",
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { /* even the error dialog must not take the app down */ }
        e.Handled = true; // keep running; autosave/session are already safe
    }
}
