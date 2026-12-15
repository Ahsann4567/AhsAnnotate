using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AhsAnnotate.Models;

namespace AhsAnnotate;

/// <summary>Toolbar construction and behaviour: tools, colours, pen/eraser
/// popovers, Air Command-style radial menu, draggable toolbar.</summary>
public partial class MainWindow
{
    private static readonly string[] MainColors =
        { "#FFDC2626", "#FF2563EB", "#FF16A34A", "#FF0F172A", "#FFD97706" };
    private static readonly string[] PaletteColors =
        { "#FFDC2626", "#FFEA580C", "#FFD97706", "#FF16A34A", "#FF0891B2",
          "#FF2563EB", "#FF7C3AED", "#FFDB2777", "#FF0F172A", "#FFFFFFFF" };
    private static readonly double[] Thicknesses = { 1.8, 3.0, 5.0 };

    private readonly List<(Button Button, string Color)> _colorDots = new();
    private readonly List<(Button Button, double Thickness)> _thicknessButtons = new();
    private readonly List<(Button Button, PenType Type)> _penTypeButtons = new();

    private readonly List<(Button Button, ShapeKind Kind)> _shapeButtons = new();
    private ShapeKind _shape = ShapeKind.Line;

    private string _color = "#FFDC2626";
    private double _thickness = 3.0;
    private PenType _penType = PenType.Fountain;
    private ToolKind _tool = ToolKind.Pen;

    private bool _toolbarDragging;
    private Point _toolbarDragStart;
    private Point _toolbarStartPos;

    private void BuildToolbar()
    {
        foreach (var color in MainColors)
            ColorPanel?.Children.Add(MakeColorDot(color, 21));
        foreach (var color in PaletteColors)
            PopColorPanel?.Children.Add(MakeColorDot(color, 24));

        foreach (var thickness in Thicknesses)
        {
            var line = new Border
            {
                Width = 16,
                Height = thickness,
                CornerRadius = new CornerRadius(thickness / 2),
                Background = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            var button = new Button
            {
                Style = (Style)Resources["ToolButton"],
                Width = 30,
                Content = line,
                ToolTip = $"Pen thickness {thickness:0.#}"
            };
            double captured = thickness;
            button.Click += (_, _) => SetThickness(captured);
            _thicknessButtons.Add((button, thickness));
            ThicknessPanel?.Children.Add(button);
        }

        foreach (var type in Enum.GetValues<PenType>())
        {
            var (widthFactor, opacity, _) = PenTypeInfo.Of(type);
            var preview = new Border
            {
                Height = Math.Max(1.5, 3 * widthFactor),
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), 255, 255, 255)),
                Margin = new Thickness(2, 4, 2, 5)
            };
            var content = new StackPanel();
            content.Children.Add(preview);
            content.Children.Add(new TextBlock { Text = type.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold });
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["LabelButton"],
                Content = content,
                Margin = new Thickness(3),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var captured = type;
            button.Click += (_, _) =>
            {
                _penType = captured;
                if (Canvas != null) Canvas.CurrentPenType = captured;
                SelectTool(ToolKind.Pen, keepPopover: true);
                UpdatePenTypeButtons();
            };
            _penTypeButtons.Add((button, type));
            PenTypePanel?.Children.Add(button);
        }

        var shapeLabels = new (ShapeKind Kind, string Label)[]
        {
            (ShapeKind.Line, "╱  Line"),
            (ShapeKind.Arrow, "➔  Arrow"),
            (ShapeKind.Rectangle, "▭  Rectangle"),
            (ShapeKind.Ellipse, "⬭  Ellipse"),
            (ShapeKind.Circle, "○  Circle"),
            (ShapeKind.Triangle, "△  Triangle"),
            (ShapeKind.RightTriangle, "◣  Right triangle"),
            (ShapeKind.Axes, "⌖  Axes (x, y)"),
        };
        foreach (var (kind, label) in shapeLabels)
        {
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["LabelButton"],
                Content = label,
                Margin = new Thickness(3),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = "Drag on the page to draw; Shift constrains"
            };
            var captured = kind;
            button.Click += (_, _) =>
            {
                _shape = captured;
                if (Canvas != null) Canvas.CurrentShape = captured;
                SelectTool(ToolKind.Shapes, keepPopover: true);
                UpdateShapeButtons();
            };
            _shapeButtons.Add((button, kind));
            ShapePanel?.Children.Add(button);
        }
        if (Canvas != null) Canvas.CurrentShape = _shape;
        UpdateShapeButtons();

        if (ThickSlider != null) ThickSlider.Value = _thickness;
        if (ThickValue != null) ThickValue.Text = _thickness.ToString("0.#");
        if (Canvas != null)
        {
            Canvas.CurrentColor = _color;
            Canvas.CurrentThickness = _thickness;
            Canvas.CurrentPenType = _penType;
        }
        UpdateColorDots();
        UpdateThicknessButtons();
        UpdatePenTypeButtons();

        if (Grip != null)
        {
            Grip.MouseMove += Grip_MouseMove;
            Grip.MouseLeftButtonUp += Grip_MouseLeftButtonUp;
        }
        if (RadialCanvas != null)
            RadialCanvas.MouseLeftButtonDown += (_, _) => ClosePopovers();
    }

    private Button MakeColorDot(string colorHex, double size)
    {
        var (a, r, g, b) = Services.ExportService.ParseColor(colorHex);
        var ellipse = new Ellipse
        {
            Width = size - 5,
            Height = size - 5,
            Fill = new SolidColorBrush(Color.FromArgb(a, r, g, b)),
            Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            StrokeThickness = 1
        };
        var button = new Button
        {
            Style = (Style)Resources["ToolButton"],
            Width = size + 6,
            Height = size + 6,
            Content = ellipse,
            ToolTip = "Ink colour"
        };
        button.Click += (_, _) =>
        {
            _color = colorHex;
            if (Canvas != null) Canvas.CurrentColor = colorHex;
            if (_tool is ToolKind.Pointer or ToolKind.Eraser or ToolKind.Select or ToolKind.Laser)
                SelectTool(ToolKind.Pen);
            UpdateColorDots();
        };
        _colorDots.Add((button, colorHex));
        return button;
    }

    private void UpdateColorDots()
    {
        foreach (var (button, color) in _colorDots)
        {
            bool active = string.Equals(color, _color, StringComparison.OrdinalIgnoreCase);
            button.Background = active
                ? (Brush)Application.Current.Resources["HoverBrush"]
                : Brushes.Transparent;
            if (button.Content is Ellipse ellipse)
            {
                ellipse.Stroke = active ? Brushes.White : new SolidColorBrush(Color.FromArgb(90, 255, 255, 255));
                ellipse.StrokeThickness = active ? 2 : 1;
            }
        }
    }

    private void SetThickness(double thickness)
    {
        _thickness = thickness;
        if (Canvas != null) Canvas.CurrentThickness = thickness;
        ThickSlider.Value = thickness;
        if (ThickValue != null) ThickValue.Text = thickness.ToString("0.#");
        UpdateThicknessButtons();
    }

    private void UpdateThicknessButtons()
    {
        foreach (var (button, thickness) in _thicknessButtons)
            SetToolButtonActive(button, Math.Abs(thickness - _thickness) < 0.01);
    }

    private void UpdatePenTypeButtons()
    {
        foreach (var (button, type) in _penTypeButtons)
        {
            bool active = type == _penType;
            button.Background = active
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["PanelAltBrush"];
            button.Foreground = Brushes.White;
        }
    }

    private void ThickSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        _thickness = e.NewValue;
        if (Canvas != null) Canvas.CurrentThickness = e.NewValue;
        if (ThickValue != null) ThickValue.Text = e.NewValue.ToString("0.#");
        UpdateThicknessButtons();
    }

    // ----- Tools -----

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var tool = Enum.Parse<ToolKind>(tag);

        // Clicking pen/eraser/shapes again opens its Note-style options popover.
        if (tool == _tool && tool is ToolKind.Pen or ToolKind.Eraser or ToolKind.Shapes)
        {
            var pop = tool switch
            {
                ToolKind.Pen => PenPop,
                ToolKind.Eraser => EraserPop,
                _ => ShapesPop
            };
            bool wasOpen = pop?.Visibility == Visibility.Visible;
            ClosePopovers();
            if (pop != null)
                pop.Visibility = wasOpen ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        SelectTool(tool);
        if (tool == ToolKind.Shapes && ShapesPop != null)
            ShapesPop.Visibility = Visibility.Visible; // choose shape / ruler first time
    }

    private void SelectTool(ToolKind tool, bool keepPopover = false)
    {
        _tool = tool;
        if (Canvas != null)
        {
            Canvas.Tool = tool;
            Canvas.Cursor = tool switch
            {
                ToolKind.Pointer => Cursors.Hand,
                ToolKind.Select => Cursors.Arrow,
                _ => Cursors.Cross
            };
            if (tool != ToolKind.Select) Canvas.ClearSelection();
        }
        SetToolButtonActive(PointerBtn, tool == ToolKind.Pointer);
        SetToolButtonActive(PenBtn, tool == ToolKind.Pen);
        SetToolButtonActive(HighlighterBtn, tool == ToolKind.Highlighter);
        SetToolButtonActive(EraserBtn, tool == ToolKind.Eraser);
        SetToolButtonActive(SelectBtn, tool == ToolKind.Select);
        SetToolButtonActive(ShapesBtn, tool == ToolKind.Shapes);
        SetToolButtonActive(LaserBtn, tool == ToolKind.Laser);
        if (!keepPopover) ClosePopovers();
    }

    internal static void SetToolButtonActive(Button? button, bool active)
    {
        if (button == null) return;
        button.Background = active
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : Brushes.Transparent;
        button.Foreground = active
            ? Brushes.White
            : (Brush)Application.Current.Resources["TextBrush"];
    }

    private void StrokeEraser_Click(object sender, RoutedEventArgs e) => ClosePopovers();

    private void ClearPage_Click(object sender, RoutedEventArgs e)
    {
        ClosePopovers();
        var pageStrokes = CurrentPageStrokes();
        if (pageStrokes.Count == 0) return;
        foreach (var s in pageStrokes) _strokes.Remove(s);
        PushUndo(new UndoEntry(new(), pageStrokes));
        RefreshCanvasStrokes();
        ScheduleAutosave();
    }

    private void ClosePopovers()
    {
        // Null-conditional throughout: a missing popover element (stale
        // BAML / namescope mismatch) must never crash startup or tool
        // switching. This exact dereference crashed v0.2.4 on launch.
        if (PenPop != null) PenPop.Visibility = Visibility.Collapsed;
        if (EraserPop != null) EraserPop.Visibility = Visibility.Collapsed;
        if (ShapesPop != null) ShapesPop.Visibility = Visibility.Collapsed;
        if (RadialCanvas != null) RadialCanvas.Visibility = Visibility.Collapsed;
    }

    private void UpdateShapeButtons()
    {
        foreach (var (button, kind) in _shapeButtons)
        {
            bool active = kind == _shape;
            button.Background = active
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["PanelAltBrush"];
            button.Foreground = Brushes.White;
        }
    }

    // ----- Geometry overlays + laser (Note 3 inspired; overlays never exported) -----

    private void Ruler_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        Canvas.RulerVisible = !Canvas.RulerVisible;
        SetToolButtonActive(RulerBtn, Canvas.RulerVisible);
    }

    private void Protractor_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        Canvas.ProtractorVisible = !Canvas.ProtractorVisible;
        SetToolButtonActive(ProtractorBtn, Canvas.ProtractorVisible);
    }

    private void Laser_Click(object sender, RoutedEventArgs e)
    {
        SelectTool(ToolKind.Laser);
        ClosePopovers();
    }

    // ----- Air Command-style radial quick menu -----

    private void ShowRadialMenu(Point at)
    {
        if (RadialCanvas == null) return;
        RadialCanvas.Children.Clear();
        RadialCanvas.Visibility = Visibility.Visible;

        double cx = Math.Clamp(at.X, 92, Math.Max(92, (Stage?.ActualWidth ?? 0) - 92));
        double cy = Math.Clamp(at.Y, 92, Math.Max(92, (Stage?.ActualHeight ?? 0) - 92));

        var center = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(23),
            Background = (Brush)Application.Current.Resources["AccentBrush"],
            Child = MakeIcon("IconPen", Brushes.White, 19)
        };
        System.Windows.Controls.Canvas.SetLeft(center, cx - 23);
        System.Windows.Controls.Canvas.SetTop(center, cy - 23);
        RadialCanvas.Children.Add(center);

        var items = new (string Icon, string Tip, Action Action)[]
        {
            ("IconPen", "Pen", () => SelectTool(ToolKind.Pen)),
            ("IconHighlighter", "Highlighter", () => SelectTool(ToolKind.Highlighter)),
            ("IconEraser", "Eraser", () => SelectTool(ToolKind.Eraser)),
            ("IconPointer", "Pointer zoom", () => SelectTool(ToolKind.Pointer)),
            ("IconSelect", "Select / move ink", () => SelectTool(ToolKind.Select)),
            ("IconShapes", "Shapes", () => { SelectTool(ToolKind.Shapes); if (ShapesPop != null) ShapesPop.Visibility = Visibility.Visible; }),
            ("IconUndo", "Undo", () => Undo_Click(this, new RoutedEventArgs())),
            ("IconNext", "Next page", () => GoToPage(_page + 1)),
        };

        for (int i = 0; i < items.Length; i++)
        {
            double angle = i / (double)items.Length * Math.PI * 2 - Math.PI / 2;
            var (icon, tip, action) = items[i];
            var button = new Button
            {
                Style = (Style)Resources["RadialButton"],
                Content = MakeIcon(icon, null, 19),
                ToolTip = tip
            };
            button.Click += (_, _) => { ClosePopovers(); action(); };
            System.Windows.Controls.Canvas.SetLeft(button, cx + Math.Cos(angle) * 64 - 24);
            System.Windows.Controls.Canvas.SetTop(button, cy + Math.Sin(angle) * 64 - 24);
            RadialCanvas.Children.Add(button);
        }
    }

    private Path MakeIcon(string resourceKey, Brush? stroke, double size)
    {
        var path = new Path
        {
            Data = (Geometry)Application.Current.Resources[resourceKey],
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (stroke != null)
        {
            path.Stroke = stroke;
        }
        else
        {
            // Follow the host button's foreground (hover turns it white).
            path.SetBinding(Shape.StrokeProperty,
                new System.Windows.Data.Binding("Foreground")
                {
                    RelativeSource = new System.Windows.Data.RelativeSource(
                        System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
                });
        }
        return path;
    }

    // ----- Draggable toolbar -----

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _toolbarDragging = true;
        _toolbarDragStart = e.GetPosition(Stage);
        var pos = Toolbar.TransformToAncestor(Stage).Transform(new Point(0, 0));
        _toolbarStartPos = pos;
        Toolbar.HorizontalAlignment = HorizontalAlignment.Left;
        Toolbar.VerticalAlignment = VerticalAlignment.Top;
        Toolbar.Margin = new Thickness(pos.X, pos.Y, 0, 0);
        Grip.CaptureMouse();
        e.Handled = true;
    }

    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_toolbarDragging) return;
        var pos = e.GetPosition(Stage);
        double x = Math.Clamp(_toolbarStartPos.X + pos.X - _toolbarDragStart.X,
            0, Math.Max(0, Stage.ActualWidth - Toolbar.ActualWidth));
        double y = Math.Clamp(_toolbarStartPos.Y + pos.Y - _toolbarDragStart.Y,
            0, Math.Max(0, Stage.ActualHeight - Toolbar.ActualHeight));
        Toolbar.Margin = new Thickness(x, y, 0, 0);
    }

    private void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _toolbarDragging = false;
        Grip.ReleaseMouseCapture();
    }
}
