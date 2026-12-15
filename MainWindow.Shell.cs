using System.IO;
using System.Windows;
using System.Windows.Threading;
using AhsAnnotate.Services;

namespace AhsAnnotate;

/// <summary>
/// Desktop shortcut + PDF "Open with" integration. The portable exe has
/// no installer, so on first run we offer once to create a Desktop
/// shortcut; the top-bar Shortcut button can create/repair it anytime
/// (also refreshes the path if the exe was moved).
/// </summary>
public partial class MainWindow
{
    private void InitShellIntegration()
    {
        // Offer once, shortly after startup, never blocking first paint
        // or a file the user double-clicked to open.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_closing || !IsLoaded) return;
            try { OfferShortcutOnce(); }
            catch (Exception ex) { ErrorLog.Append(ex, "OfferShortcutOnce"); }
        };
        Loaded += (_, _) => { if (!_closing) timer.Start(); };
    }

    private void OfferShortcutOnce()
    {
        if (_closing) return;
        string flag = ShellLogic.OfferFlagPath(AnnotationStore.AppDataDir);
        if (!ShellLogic.ShouldOfferShortcut(File.Exists(flag), ShellIntegration.ShortcutExists))
            return;

        // Record the offer whatever the answer: ask once, never nag.
        try
        {
            Directory.CreateDirectory(AnnotationStore.AppDataDir);
            File.WriteAllText(flag, DateTime.UtcNow.ToString("O"));
        }
        catch { /* best effort */ }

        var answer = MessageBox.Show(this,
            "Desktop-এ AhsAnnotate-এর shortcut তৈরি করবেন?\n" +
            "তাহলে PDF-তে right-click → Open with → AhsAnnotate-ও পাবেন।\n\n" +
            "Create a Desktop shortcut for AhsAnnotate?\n" +
            "This also adds AhsAnnotate to the PDF \"Open with\" menu.",
            "AhsAnnotate", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
            CreateShortcutAndRegister(showResult: true);
    }

    private void Shortcut_Click(object sender, RoutedEventArgs e) =>
        CreateShortcutAndRegister(showResult: true);

    private void CreateShortcutAndRegister(bool showResult)
    {
        try
        {
            ShellIntegration.CreateDesktopShortcut();
            ShellIntegration.RegisterPdfOpenWith();
            if (showResult)
                MessageBox.Show(this,
                    "Desktop shortcut তৈরি হয়েছে।\n" +
                    "এখন PDF-তে right-click → Open with → AhsAnnotate দিয়েও খুলতে পারবেন।\n\n" +
                    "Desktop shortcut created. You can also open PDFs via " +
                    "right-click → Open with → AhsAnnotate.",
                    "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ErrorLog.Append(ex, "CreateShortcutAndRegister");
            MessageBox.Show(this,
                "Shortcut তৈরি করা যায়নি।\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
