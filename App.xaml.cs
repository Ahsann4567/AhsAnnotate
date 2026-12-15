using System.Windows;
using System.Windows.Threading;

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
        AppDomain.CurrentDomain.UnhandledException += (_, _) => EmergencySave();
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            EmergencySave();
            args.SetObserved();
        };

        _window = new MainWindow(e.Args.Length > 0 ? e.Args[0] : null);
        MainWindow = _window;
        _window.Show();
    }

    private void EmergencySave()
    {
        try { _window?.EmergencySave(); }
        catch { /* nothing more we can do */ }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        EmergencySave();
        MessageBox.Show(
            "Something went wrong, but your annotations were autosaved.\n\n" +
            "কিছু একটা সমস্যা হয়েছে, তবে annotation autosave হয়ে গেছে।\n\n" +
            e.Exception.Message,
            "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true; // keep running; autosave/session are already safe
    }
}
