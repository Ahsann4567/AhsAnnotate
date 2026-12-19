using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AhsAnnotate.Models;
using AhsAnnotate.Services;

namespace AhsAnnotate;

/// <summary>
/// Collapsible bottom toolbar (six-dot grip tap hides it into a small
/// draggable pill; tap the pill to bring the full toolbar back) and the
/// real-time clock overlay (top-right, Windows system time, on/off
/// persisted, shows in fullscreen only when the teacher left it on).
/// </summary>
public partial class MainWindow
{
    private bool _toolbarCollapsed;
    private Point? _pillPos; // remembered during the session

    /// <summary>The full toolbar's one and only home: fixed
    /// bottom-centre, always (teacher's instruction). It never moves
    /// up/down or sideways — only the collapsed bubble is draggable.</summary>
    internal void AnchorToolbar()
    {
        if (Toolbar == null) return;
        Toolbar.HorizontalAlignment = HorizontalAlignment.Center;
        Toolbar.VerticalAlignment = VerticalAlignment.Bottom;
        Toolbar.Margin = new Thickness(0); // flush with the bottom edge
    }

    private bool _pillDragging;
    private bool _pillMoved;
    private Point _pillDragStart;
    private Point _pillStartPos;

    private bool _clockEnabled = true;
    private DispatcherTimer? _clockTimer;

    private void InitChrome()
    {
        _clockEnabled = ClockStore.Load();
        UpdateClockUi();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClockText();
        _clockTimer.Start();
        UpdateClockText();

        if (ToolbarPill != null)
        {
            ToolbarPill.MouseLeftButtonDown += Pill_MouseLeftButtonDown;
            ToolbarPill.MouseMove += Pill_MouseMove;
            ToolbarPill.MouseLeftButtonUp += Pill_MouseLeftButtonUp;
        }
        AnchorToolbar();
        InitCursorVisibility();
        InitResponsive();
        if (Stage != null) Stage.SizeChanged += (_, _) => ClampChromeToStage();
        if (Canvas != null)
        {
            // Refresh clock colour the moment a new page bitmap lands
            // or the view pans/zooms, not only on the 1s tick.
            Canvas.PageImageChanged += (_, _) =>
                Dispatcher.BeginInvoke(UpdateClockColour,
                    System.Windows.Threading.DispatcherPriority.Background);
            Canvas.ViewChanged += (_, _) => UpdateClockColour();
        }
    }

    // ----- Collapsible toolbar -----

    internal void ToggleToolbarCollapsed()
    {
        if (_toolbarCollapsed) ExpandToolbar();
        else CollapseToolbar();
    }

    private void CollapseToolbar()
    {
        if (Toolbar == null || ToolbarPill == null || _toolbarCollapsed) return;
        ClosePopovers();
        Toolbar.Visibility = Visibility.Collapsed;
        _toolbarCollapsed = true;

        ToolbarPill.Visibility = Visibility.Visible;
        ToolbarPill.UpdateLayout();
        double w = ToolbarPill.ActualWidth > 0 ? ToolbarPill.ActualWidth : 56;
        double h = ToolbarPill.ActualHeight > 0 ? ToolbarPill.ActualHeight : 56;
        var (x, y) = _pillPos is { } remembered
            ? ChromeLogic.ClampPosition(remembered.X, remembered.Y, w, h,
                                        Stage?.ActualWidth ?? 0, Stage?.ActualHeight ?? 0)
            : ChromeLogic.CornerPosition(w, h,
                                        Stage?.ActualWidth ?? 0, Stage?.ActualHeight ?? 0);
        PlacePill(x, y);
    }

    private void ExpandToolbar()
    {
        if (Toolbar == null || ToolbarPill == null || !_toolbarCollapsed) return;
        _toolbarCollapsed = false;
        ToolbarPill.Visibility = Visibility.Collapsed;
        AnchorToolbar(); // always back to exact bottom-centre
        Toolbar.Visibility = Visibility.Visible;
    }

    private void PlacePill(double x, double y)
    {
        if (ToolbarPill == null) return;
        ToolbarPill.HorizontalAlignment = HorizontalAlignment.Left;
        ToolbarPill.VerticalAlignment = VerticalAlignment.Top;
        ToolbarPill.Margin = new Thickness(x, y, 0, 0);
        _pillPos = new Point(x, y);
    }

    private void Pill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ToolbarPill == null || Stage == null) return;
        _pillDragging = true;
        _pillMoved = false;
        _pillDragStart = e.GetPosition(Stage);
        _pillStartPos = new Point(ToolbarPill.Margin.Left, ToolbarPill.Margin.Top);
        ToolbarPill.CaptureMouse();
        e.Handled = true;
    }

    private void Pill_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pillDragging || ToolbarPill == null || Stage == null) return;
        var pos = e.GetPosition(Stage);
        double dx = pos.X - _pillDragStart.X;
        double dy = pos.Y - _pillDragStart.Y;
        if (!ChromeLogic.IsTap(dx, dy)) _pillMoved = true;
        if (!_pillMoved) return;
        var (x, y) = ChromeLogic.ClampPosition(
            _pillStartPos.X + dx, _pillStartPos.Y + dy,
            ToolbarPill.ActualWidth, ToolbarPill.ActualHeight,
            Stage.ActualWidth, Stage.ActualHeight);
        PlacePill(x, y);
    }

    private void Pill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pillDragging) return;
        _pillDragging = false;
        ToolbarPill?.ReleaseMouseCapture();
        // Tap (no real movement) expands; a drag just repositions.
        if (!_pillMoved) ExpandToolbar();
        e.Handled = true;
    }

    /// <summary>After resize/fullscreen: the full toolbar re-anchors
    /// to fixed bottom-centre; only the collapsed bubble is clamped
    /// inside the stage (it alone may be dragged). Never refits page.</summary>
    private void ClampChromeToStage()
    {
        AnchorToolbar();
        ApplyResponsive();
        if (Stage == null || Stage.ActualWidth <= 0) return;
        if (_toolbarCollapsed && ToolbarPill != null &&
            ToolbarPill.Visibility == Visibility.Visible)
        {
            var (x, y) = ChromeLogic.ClampPosition(
                ToolbarPill.Margin.Left, ToolbarPill.Margin.Top,
                ToolbarPill.ActualWidth, ToolbarPill.ActualHeight,
                Stage.ActualWidth, Stage.ActualHeight);
            PlacePill(x, y);
        }
        UpdateClockColour();
    }

    // ----- Real-time clock -----

    private void Clock_Click(object sender, RoutedEventArgs e) => ToggleClock();

    internal void ToggleClock()
    {
        _clockEnabled = !_clockEnabled;
        ClockStore.Save(_clockEnabled);
        UpdateClockUi();
        UpdateClockText();
    }

    private void UpdateClockUi()
    {
        if (ClockText != null)
            ClockText.Visibility = _clockEnabled
                ? Visibility.Visible : Visibility.Collapsed;
        if (ClockBtnText != null)
            ClockBtnText.Text = _clockEnabled ? "Clock: On" : "Clock: Off";
        if (ClockBtn != null)
            ClockBtn.ToolTip = _clockEnabled
                ? "Clock is ON — shows top-right, also in fullscreen. Click to turn off."
                : "Clock is OFF — click to show the time top-right (also in fullscreen).";
    }

    private void UpdateClockText()
    {
        if (_closing || ClockText == null) return;
        ClockText.Text = ChromeLogic.FormatClock(DateTime.Now);
        UpdateClockColour();
    }

    /// <summary>
    /// Minimal adaptive clock: sample the rendered page pixels behind
    /// the clock and pick plain white or near-black thin digits.
    /// No outline, no background.
    ///
    /// Root cause of the old always-white bug: the clock bounds were
    /// mapped with TransformToAncestor(Canvas), but Canvas is a SIBLING
    /// of the clock (both children of Stage), not an ancestor — that
    /// call throws InvalidOperationException, the catch swallowed it,
    /// and the colour never left its white default. Now bounds come
    /// from TransformToVisual (valid between any two visuals in the
    /// same tree) and the pure ChromeLogic.ClockSampleRegion maps
    /// them through the view transform, clamping into the bitmap so
    /// off-page clocks sample the nearest page edge instead of
    /// defaulting to white.
    /// </summary>
    private void UpdateClockColour()
    {
        if (ClockText == null || !_clockEnabled || _closing) return;
        try
        {
            if (ClockText.ActualWidth <= 0 || Canvas == null)
            {
                ApplyClockColour(255, 255, 255);
                return;
            }
            var bitmap = Canvas.PageImage;
            if (bitmap == null)
            {
                // Blank/added page (no bitmap): its fill colour is the
                // background. No document: dark stage -> white digits.
                var fill = CurrentEntry?.FillColor;
                if (fill != null)
                {
                    var (_, fr, fg, fb) = ColorMath.SplitHex(fill);
                    ApplyClockColour(fr, fg, fb);
                }
                else ApplyClockColour(11, 18, 32);
                return;
            }
            var bounds = ClockText.TransformToVisual(Canvas)
                .TransformBounds(new Rect(0, 0,
                    ClockText.ActualWidth, ClockText.ActualHeight));
            var region = ChromeLogic.ClockSampleRegion(
                bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                Canvas.ViewOffset.X, Canvas.ViewOffset.Y, Canvas.ViewScale,
                Canvas.PageSizePt.Width, Canvas.PageSizePt.Height,
                bitmap.PixelWidth, bitmap.PixelHeight);
            if (region == null) { ApplyClockColour(255, 255, 255); return; }
            var (cx, cy, cw, ch) = region.Value;

            var bgra = bitmap.Format == System.Windows.Media.PixelFormats.Bgra32
                ? bitmap
                : new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap,
                    System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int stride = cw * 4;
            var pixels = new byte[stride * ch];
            bgra.CopyPixels(new Int32Rect(cx, cy, cw, ch), pixels, stride, 0);
            var avg = ColorMath.AverageRegion(pixels, cw, ch, stride, 0, 0, cw, ch);
            if (avg == null) return;
            ApplyClockColour(avg.Value.R, avg.Value.G, avg.Value.B);
        }
        catch (Exception ex)
        {
            // Cosmetic, but never invisible again: log instead of the
            // silent swallow that hid the always-white bug.
            Services.ErrorLog.Append(ex, "UpdateClockColour");
        }
    }

    private void ApplyClockColour(byte bgR, byte bgG, byte bgB)
    {
        if (ClockText == null) return;
        var (hex, shadow) = ColorMath.ClockTextFor(bgR, bgG, bgB);
        var (_, r, g, b) = ColorMath.SplitHex(hex);
        ClockText.TextColor = System.Windows.Media.Color.FromRgb(r, g, b);
        ClockText.Shadow = shadow;
    }
}

public partial class MainWindow
{
    // ----- Cursor visibility -----
    // Writing: no cursor/icon, only ink. Not writing: pointer visible
    // (teacher must see where the mouse is), auto-hiding after a few
    // seconds idle in fullscreen; any mouse move shows it again.
    private DispatcherTimer? _cursorTimer;
    private DateTime _lastMouseMoveAt = DateTime.UtcNow;

    private void InitCursorVisibility()
    {
        PreviewMouseMove += (_, _) =>
        {
            _lastMouseMoveAt = DateTime.UtcNow;
            UpdateCursorVisibility();
        };
        _cursorTimer = new DispatcherTimer
        { Interval = TimeSpan.FromMilliseconds(400) };
        _cursorTimer.Tick += (_, _) => UpdateCursorVisibility();
        _cursorTimer.Start();
        UpdateCursorVisibility();
    }

    internal void UpdateCursorVisibility()
    {
        if (Canvas == null) return;
        bool writing = Canvas.IsInkActive;
        double idleMs = (DateTime.UtcNow - _lastMouseMoveAt).TotalMilliseconds;
        if (ChromeLogic.ShouldHideCursor(_fullscreen, writing, idleMs))
        {
            Canvas.Cursor = Cursors.None;
            return;
        }
        Canvas.Cursor = Canvas.EyedropperArmed ? Cursors.Cross
            : _tool == ToolKind.Pointer ? Cursors.Hand
            : _tool == ToolKind.Lasso ? Cursors.Cross
            : Cursors.Arrow;
    }
}
