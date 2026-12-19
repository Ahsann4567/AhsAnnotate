using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AhsAnnotate.Models;

namespace AhsAnnotate;

/// <summary>
/// The small round floating bubble left on the desktop in
/// screen-annotation mode. The teacher uses any app/browser behind it;
/// tapping the bubble opens the transparent annotation overlay.
/// Dragging moves it. It never activates/steals focus on show.
/// </summary>
public partial class BubbleWindow : Window
{
    public event Action? Tapped;
    public event Action? BackToAppRequested;
    public event Action? ExitModeRequested;

    private bool _dragging;
    private bool _moved;
    private Point _dragStartScreen;
    private Point _windowStart;

    public BubbleWindow()
    {
        InitializeComponent();

        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Annotate over screen" };
        open.Click += (_, _) => Tapped?.Invoke();
        var back = new MenuItem { Header = "Back to AhsAnnotate" };
        back.Click += (_, _) => BackToAppRequested?.Invoke();
        var exit = new MenuItem { Header = "Exit bubble mode" };
        exit.Click += (_, _) => ExitModeRequested?.Invoke();
        menu.Items.Add(open);
        menu.Items.Add(back);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        ContextMenu = menu;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _dragging = true;
        _moved = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _windowStart = new Point(Left, Top);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var now = PointToScreen(e.GetPosition(this));
        double dx = now.X - _dragStartScreen.X;
        double dy = now.Y - _dragStartScreen.Y;
        // PointToScreen is physical px; threshold in DIP is close enough.
        if (!ChromeLogic.IsTap(dx, dy)) _moved = true;
        if (!_moved) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        Left = _windowStart.X + dx / dpi.DpiScaleX;
        Top = _windowStart.Y + dy / dpi.DpiScaleY;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (!_moved) Tapped?.Invoke();
        e.Handled = true;
    }
}
