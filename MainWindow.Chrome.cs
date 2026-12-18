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
    private HorizontalAlignment _toolbarSavedHAlign;
    private VerticalAlignment _toolbarSavedVAlign;
    private Thickness _toolbarSavedMargin;
    private Point? _pillPos; // remembered during the session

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
        if (Stage != null) Stage.SizeChanged += (_, _) => ClampChromeToStage();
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
        _toolbarSavedHAlign = Toolbar.HorizontalAlignment;
        _toolbarSavedVAlign = Toolbar.VerticalAlignment;
        _toolbarSavedMargin = Toolbar.Margin;
        Toolbar.Visibility = Visibility.Collapsed;
        _toolbarCollapsed = true;

        ToolbarPill.Visibility = Visibility.Visible;
        ToolbarPill.UpdateLayout();
        double w = ToolbarPill.ActualWidth > 0 ? ToolbarPill.ActualWidth : 76;
        double h = ToolbarPill.ActualHeight > 0 ? ToolbarPill.ActualHeight : 52;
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
        Toolbar.HorizontalAlignment = _toolbarSavedHAlign;
        Toolbar.VerticalAlignment = _toolbarSavedVAlign;
        Toolbar.Margin = _toolbarSavedMargin;
        Toolbar.Visibility = Visibility.Visible;
        ClampChromeToStage();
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

    /// <summary>Keeps a custom-positioned toolbar / the pill inside the
    /// stage after resize or fullscreen changes. Never refits the page.</summary>
    private void ClampChromeToStage()
    {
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
        else if (!_toolbarCollapsed && Toolbar != null &&
                 Toolbar.HorizontalAlignment == HorizontalAlignment.Left &&
                 Toolbar.VerticalAlignment == VerticalAlignment.Top)
        {
            var (x, y) = ChromeLogic.ClampPosition(
                Toolbar.Margin.Left, Toolbar.Margin.Top,
                Toolbar.ActualWidth, Toolbar.ActualHeight,
                Stage.ActualWidth, Stage.ActualHeight);
            Toolbar.Margin = new Thickness(x, y, 0, 0);
        }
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
    }
}
