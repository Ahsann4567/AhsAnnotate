using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using AhsAnnotate.Models;

namespace AhsAnnotate;

/// <summary>
/// Screen-annotation bubble mode: AhsAnnotate shrinks to a small round
/// floating bubble so the teacher can use a browser or any app behind
/// it, then tap the bubble to draw over whatever is on screen.
/// Document/session stay exactly as they were; exiting returns here.
/// </summary>
public partial class MainWindow
{
    private BubbleWindow? _bubble;
    private ScreenAnnotateWindow? _overlay;
    private bool _screenAnnotateMode;
    private IntPtr _prevForeground;
    private Point? _bubblePos; // remembered during the session

    private void ScreenAnnotate_Click(object sender, RoutedEventArgs e) =>
        EnterScreenAnnotateMode();

    internal void EnterScreenAnnotateMode()
    {
        if (_screenAnnotateMode) return;
        try
        {
            if (_fullscreen) ToggleFullscreen();
            ClosePopovers();
            SaveCurrentSync();

            EnsureScreenAnnotateWindows();
            _screenAnnotateMode = true;

            // Default: left side of the monitor this window is on.
            var monitor = FullMonitorRectDip();
            var (x, y) = _bubblePos is { } remembered
                ? ScreenInkLogic.ClampBubble(remembered.X, remembered.Y, 68,
                    monitor.Left, monitor.Top, monitor.Width, monitor.Height)
                : ScreenInkLogic.BubbleDefaultPosition(68, monitor.Width, monitor.Height);
            if (_bubblePos == null)
            {
                x += monitor.Left;
                y += monitor.Top;
            }
            _bubble!.Left = x;
            _bubble.Top = y;

            Hide();
            _bubble.Show(); // ShowActivated=false: focus stays where it was
        }
        catch (Exception ex)
        {
            Services.ErrorLog.Append(ex, "EnterScreenAnnotateMode");
            _screenAnnotateMode = false;
            Show();
            Activate();
            MessageBox.Show(this,
                "Screen annotate could not start.\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void EnsureScreenAnnotateWindows()
    {
        if (_bubble == null)
        {
            _bubble = new BubbleWindow();
            _bubble.Tapped += ShowOverlay;
            _bubble.BackToAppRequested += ExitScreenAnnotateMode;
            _bubble.ExitModeRequested += ExitScreenAnnotateMode;
            _bubble.LocationChanged += (_, _) =>
            {
                if (_bubble is { IsVisible: true })
                    _bubblePos = new Point(_bubble.Left, _bubble.Top);
            };
        }
        if (_overlay == null)
        {
            _overlay = new ScreenAnnotateWindow();
            _overlay.MinimizeToBubbleRequested += MinimizeOverlayToBubble;
            _overlay.CloseToAppRequested += ExitScreenAnnotateMode;
            _overlay.AddToSlidesRequested += InsertScreenshotPage;
        }
    }

    /// <summary>Monitor rectangle (DIP) containing the bubble's centre —
    /// the overlay covers that monitor, taskbar included.</summary>
    private Rect BubbleMonitorRectDip()
    {
        if (_bubble == null) return FullMonitorRectDip();
        var centre = _bubble.PointToScreen(
            new Point(_bubble.ActualWidth / 2, _bubble.ActualHeight / 2));
        var pt = new POINT { X = (int)centre.X, Y = (int)centre.Y };
        IntPtr monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO
        {
            cbSize = Marshal.SizeOf<MONITORINFO>(),
        };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            var dpi = VisualTreeHelper.GetDpi(_bubble);
            var (left, top, width, height) = ViewGeometry.PhysicalToDipRect(
                info.rcMonitor.Left, info.rcMonitor.Top,
                info.rcMonitor.Right, info.rcMonitor.Bottom,
                dpi.DpiScaleX, dpi.DpiScaleY);
            return new Rect(left, top, width, height);
        }
        return FullMonitorRectDip();
    }

    private void ShowOverlay()
    {
        if (!_screenAnnotateMode || _overlay == null || _bubble == null) return;
        _prevForeground = GetForegroundWindow();
        var rect = BubbleMonitorRectDip();
        _overlay.Left = rect.Left;
        _overlay.Top = rect.Top;
        _overlay.Width = rect.Width;
        _overlay.Height = rect.Height;
        _bubble.Hide();
        _overlay.Show();
        _overlay.Activate();
        _overlay.Focus();
    }

    /// <summary>
    /// Inserts an annotated screenshot as a new image page right after
    /// the current page (annotatable, exportable, autosaved; PNG bytes
    /// stored beside the autosave JSON). Returns false when no document
    /// is open so the overlay just saves the PNG instead.
    /// </summary>
    private bool InsertScreenshotPage(byte[] pngBytes)
    {
        if (_doc == null || CurrentEntry == null || pngBytes.Length == 0)
            return false;
        try
        {
            int pxW, pxH;
            using (var ms = new System.IO.MemoryStream(pngBytes))
            {
                var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                    ms, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                pxW = decoder.Frames[0].PixelWidth;
                pxH = decoder.Frames[0].PixelHeight;
            }
            if (pxW <= 0 || pxH <= 0) return false;
            var current = CurrentEntry;
            double widthPt = Math.Max(72, current.WidthPt);
            double heightPt = Math.Clamp(widthPt * pxH / pxW, 72, 2000);
            var entry = Models.PageEntry.Image(widthPt, heightPt, "pending.png");
            entry.ImageFile = Services.AnnotationStore.SavePageImage(
                _doc.SourcePath, entry.Id, pngBytes);
            int index = _page + 1;
            _pages.Insert(index, entry);
            PushUndo(new UndoEntry(new(), new(),
                Page: new PageOp(entry, index, true, new())));
            AfterSequenceChanged(index);
            SaveCurrentSync(); // sequence + image reference survive a crash
            return true;
        }
        catch (Exception ex)
        {
            Services.ErrorLog.Append(ex, "InsertScreenshotPage");
            return false;
        }
    }

    private void MinimizeOverlayToBubble()
    {
        if (!_screenAnnotateMode || _overlay == null || _bubble == null) return;
        _overlay.Hide(); // ink preserved inside the overlay window
        _bubble.Show();
        // Give focus back to the app the teacher was using, best effort.
        if (_prevForeground != IntPtr.Zero)
            SetForegroundWindow(_prevForeground);
    }

    private void ExitScreenAnnotateMode()
    {
        if (!_screenAnnotateMode) return;
        _screenAnnotateMode = false;
        _overlay?.Hide();
        _bubble?.Hide();
        Show();
        Activate();
        Focus();
    }

    /// <summary>Called from OnClosing so bubble/overlay never keep the
    /// process alive after the main window closes.</summary>
    private void CloseScreenAnnotateWindows()
    {
        try { _overlay?.Close(); } catch { /* shutting down anyway */ }
        try { _bubble?.Close(); } catch { /* shutting down anyway */ }
        _overlay = null;
        _bubble = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, int flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
