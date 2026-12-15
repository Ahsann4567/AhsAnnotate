using System.Diagnostics;
using System.IO;
using System.Windows;
using AhsAnnotate.Services;

namespace AhsAnnotate;

/// <summary>
/// In-app updating: silent background check shortly after startup, manual
/// "Check for updates" in the top bar, non-blocking banner (hidden in
/// fullscreen, reappears after), download with progress + cancel, then a
/// detached helper swaps the portable exe and relaunches. Annotations are
/// autosaved and the session is marked clean before exit, so crash
/// recovery never triggers after an update restart.
/// </summary>
public partial class MainWindow
{
    private UpdateInfo? _pendingUpdate;
    private string? _downloadedUpdatePath;
    private CancellationTokenSource? _downloadCts;
    private bool _updateCheckRunning;
    private bool _updateBannerWanted; // re-show after fullscreen

    private void InitUpdate()
    {
        string version = "v" + UpdateService.CurrentVersion;
        VersionLabel.Text = version;
        StartVersionText.Text = $"Free and open source (MIT) · by AhsAn · {version}";
        CheckUpdatesBtn.ToolTip = $"Check for updates (current {version})";

        // Automatic check once, a few seconds after startup, fully silent:
        // offline or any failure simply shows nothing.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            var result = await UpdateService.CheckAsync();
            if (result.Status != UpdateCheckStatus.UpdateAvailable || result.Info == null) return;
            var dismissed = UpdateService.LoadDismissedVersion(UpdateService.AppDataDir);
            if (!UpdateService.ShouldShowBanner(result.Info, UpdateService.CurrentVersion, dismissed))
                return;
            await Dispatcher.InvokeAsync(() => ShowUpdateBanner(result.Info));
        });
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_updateCheckRunning) return;
        _updateCheckRunning = true;
        CheckUpdatesBtn.IsEnabled = false;
        try
        {
            var result = await UpdateService.CheckAsync();
            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Info != null:
                    // Manual check ignores the dismissed version.
                    ShowUpdateBanner(result.Info);
                    break;
                case UpdateCheckStatus.NoAsset:
                    if (MessageBox.Show(this,
                            $"A new version (v{result.LatestVersion}) is available, but it has " +
                            "no downloadable AhsAnnotate.exe.\n\nOpen the GitHub release page?",
                            "AhsAnnotate update", MessageBoxButton.YesNo,
                            MessageBoxImage.Information) == MessageBoxResult.Yes)
                        OpenInBrowser(result.ReleasePageUrl ?? UpdateService.ReleasesPageUrl);
                    break;
                case UpdateCheckStatus.UpToDate:
                    MessageBox.Show(this,
                        $"You are up to date — AhsAnnotate v{UpdateService.CurrentVersion} " +
                        "is the latest version.\n\nসর্বশেষ version-ই চলছে।",
                        "AhsAnnotate update", MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                default:
                    MessageBox.Show(this,
                        "Could not check for updates (no internet connection?).\n\n" +
                        "Update check করা যায়নি, internet আছে কি না দেখুন।",
                        "AhsAnnotate update", MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
            }
        }
        finally
        {
            _updateCheckRunning = false;
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    // ----- Banner states -----

    private void ShowUpdateBanner(UpdateInfo info)
    {
        _pendingUpdate = info;
        _downloadedUpdatePath = null;
        UpdateBannerText.Text =
            $"নতুন version v{info.Version} এসেছে — এখনই update করবেন? " +
            $"(current v{UpdateService.CurrentVersion})";
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateNowBtn.Visibility = Visibility.Visible;
        UpdateNowBtn.Content = "Update now";
        UpdateCancelBtn.Visibility = Visibility.Collapsed;
        UpdateLaterBtn.Visibility = Visibility.Visible;
        _updateBannerWanted = true;
        UpdateBanner.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
    }

    private void HideUpdateBanner()
    {
        _updateBannerWanted = false;
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    /// <summary>Called when leaving fullscreen so a pending banner reappears.</summary>
    private void RestoreUpdateBanner()
    {
        if (_updateBannerWanted && _pendingUpdate != null)
            UpdateBanner.Visibility = Visibility.Visible;
    }

    private void UpdateLater_Click(object sender, RoutedEventArgs e)
    {
        // Remember the dismissed version so it does not nag every launch;
        // a still-newer release will show again. (After download, "Later"
        // only hides it for this session and keeps the downloaded file.)
        if (_pendingUpdate != null && _downloadedUpdatePath == null)
            UpdateService.SaveDismissedVersion(UpdateService.AppDataDir, _pendingUpdate.Version);
        HideUpdateBanner();
    }

    private void UpdateCancel_Click(object sender, RoutedEventArgs e) => _downloadCts?.Cancel();

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;

        if (_downloadedUpdatePath != null)
        {
            RestartForUpdate();
            return;
        }

        var info = _pendingUpdate;
        _downloadCts = new CancellationTokenSource();
        UpdateNowBtn.Visibility = Visibility.Collapsed;
        UpdateLaterBtn.Visibility = Visibility.Collapsed;
        UpdateCancelBtn.Visibility = Visibility.Visible;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;
        UpdateBannerText.Text = $"Downloading v{info.Version}... 0%";
        try
        {
            var progress = new Progress<int>(pct =>
            {
                UpdateProgress.Value = pct;
                UpdateBannerText.Text = $"Downloading v{info.Version}... {pct}%";
            });
            _downloadedUpdatePath = await UpdateService.DownloadAsync(
                info, UpdateService.UpdatesDir, progress, _downloadCts.Token);

            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateCancelBtn.Visibility = Visibility.Collapsed;
            UpdateBannerText.Text =
                $"Download complete — restart now to update to v{info.Version}?";
            UpdateNowBtn.Content = "Restart now";
            UpdateNowBtn.Visibility = Visibility.Visible;
            UpdateLaterBtn.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            ShowUpdateBanner(info); // back to "Update now" state
        }
        catch (Exception ex)
        {
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateCancelBtn.Visibility = Visibility.Collapsed;
            UpdateBannerText.Text = "Update download failed: " + ex.Message;
            UpdateNowBtn.Content = "Try again";
            UpdateNowBtn.Visibility = Visibility.Visible;
            UpdateLaterBtn.Visibility = Visibility.Visible;
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    // ----- Replace + relaunch -----

    private void RestartForUpdate()
    {
        if (_pendingUpdate == null || _downloadedUpdatePath == null) return;
        string? exePath = Environment.ProcessPath;

        if (exePath == null || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            !IsDirectoryWritable(Path.GetDirectoryName(exePath)))
        {
            // E.g. installed under Program Files without admin rights.
            var answer = MessageBox.Show(this,
                "AhsAnnotate cannot replace its own file here (the folder is not writable).\n\n" +
                $"The downloaded update is saved at:\n{_downloadedUpdatePath}\n\n" +
                "You can close AhsAnnotate and replace the exe manually, or open the " +
                "GitHub release page to download it.\n\nOpen the release page?",
                "AhsAnnotate update", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes)
                OpenInBrowser(_pendingUpdate.ReleasePageUrl);
            return;
        }

        try
        {
            Directory.CreateDirectory(UpdateService.UpdatesDir);
            string scriptPath = Path.Combine(UpdateService.UpdatesDir, "apply-update.ps1");
            string? relaunchArg = _activeEntry?.Path ?? _initialFile;
            File.WriteAllText(scriptPath, UpdateService.BuildHelperScript(
                Environment.ProcessId, exePath, _downloadedUpdatePath, relaunchArg));

            // Autosave + clean session shutdown first: no crash-recovery
            // prompt after the update restart.
            SaveCurrentSync();
            SaveSession(cleanShutdown: true);

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Could not start the update.\n\n" + ex.Message +
                $"\n\nThe downloaded update is saved at:\n{_downloadedUpdatePath}",
                "AhsAnnotate update", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool IsDirectoryWritable(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        try
        {
            string probe = Path.Combine(dir, ".ahsannotate-write-test.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    private static void OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { /* no browser available; nothing else to do */ }
    }
}
