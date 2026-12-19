using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AhsAnnotate.Controls;
using AhsAnnotate.Models;
using AhsAnnotate.Services;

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
    private static readonly double[] Thicknesses = ChromeLogic.ThicknessPresets;

    private readonly List<(Button Button, string Color)> _colorDots = new();
    private readonly List<(Button Button, double Thickness)> _thicknessButtons = new();
    private readonly List<(Button Button, PenType Type)> _penTypeButtons = new();

    private readonly List<(Button Button, ShapeKind Kind)> _shapeButtons = new();
    private ShapeKind _shape = ShapeKind.Line;

    /// <summary>Tool to return to when the one-shot compass finishes.</summary>
    private ToolKind _toolBeforeCompass = ToolKind.Pen;

    private string _color = "#FFDC2626";
    private string _highlighterColor = "#FFFACC15";
    private List<string> _recentColors = new();
    private bool _syncingColor;
    private double _thickness = 3.0;
    private PenType _penType = PenType.Fountain;
    private ToolKind _tool = ToolKind.Pen;

    private bool _toolbarDragging;
    private bool _toolbarDragMoved;
    private Point _toolbarDragStart;

    private void BuildToolbar()
    {
        foreach (var color in MainColors)
            ColorPanel?.Children.Add(MakeColorDot(color, 24));
        foreach (var color in PaletteColors)
            PopColorPanel?.Children.Add(MakeColorDot(color, 28));

        // Thickness = three circles (small / medium / large), one tap,
        // instant. Same control in the toolbar and the pen popover;
        // the old slider (and its laggy binding round-trip) is gone.
        foreach (var thickness in Thicknesses)
        {
            ThicknessPanel?.Children.Add(MakeThicknessCircle(thickness, 40));
            PenThicknessPanel?.Children.Add(MakeThicknessCircle(thickness, 52));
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
            // Icon-based pen types (teacher's request): nib/brush/pencil/
            // marker icon + ink-width preview, name in the tooltip.
            string iconKey = type switch
            {
                PenType.Brush => "IconBrush",
                PenType.Pencil => "IconPencil",
                PenType.Marker => "IconMarker",
                _ => "IconFountain",
            };
            string tip = type switch
            {
                PenType.Brush => "Brush — soft, wide, pressure-sensitive",
                PenType.Pencil => "Pencil — thin, light, pressure-sensitive",
                PenType.Marker => "Marker — bold, translucent",
                _ => "Fountain pen — classic pressure ink",
            };
            var content = new StackPanel();
            var icon = MakeIcon(iconKey, null, 26);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(icon);
            content.Children.Add(preview);
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["LabelButton"],
                Content = content,
                MinHeight = 56,
                Margin = new Thickness(3),
                ToolTip = tip,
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

        // Shapes: icons only (teacher's request), name in the tooltip.
        var shapeIcons = new (ShapeKind Kind, string Icon, string Name)[]
        {
            (ShapeKind.Line, "IconShapeLine", "Line"),
            (ShapeKind.Arrow, "IconShapeArrow", "Arrow"),
            (ShapeKind.Rectangle, "IconShapeRect", "Rectangle"),
            (ShapeKind.Ellipse, "IconShapeEllipse", "Ellipse"),
            (ShapeKind.Circle, "IconShapeCircle", "Circle"),
            (ShapeKind.Triangle, "IconShapeTriangle", "Triangle"),
            (ShapeKind.RightTriangle, "IconShapeRightTriangle", "Right triangle"),
            (ShapeKind.Axes, "IconShapeAxes", "Axes (x, y)"),
        };
        foreach (var (kind, icon, name) in shapeIcons)
        {
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["LabelButton"],
                Content = MakeIcon(icon, null, 26),
                MinHeight = 52,
                Margin = new Thickness(3),
                ToolTip = name + " — drag on the page to draw; Shift constrains"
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

        if (Canvas != null)
        {
            Canvas.CurrentColor = _color;
            Canvas.CurrentThickness = _thickness;
            Canvas.CurrentPenType = _penType;
        }
        UpdateColorDots();
        UpdateThicknessButtons();
        UpdatePenTypeButtons();

        InitColorWheel();
        if (Canvas != null)
        {
            Canvas.GeoToolChanged += SyncGeometryButtons;
            // Compass done: instrument away, drawn shape stays selected
            // (move/resize/duplicate). Cancelled: back to previous tool.
            Canvas.CompassOneShotEnded += completed =>
            {
                _compassSelectionActive = completed;
                SelectTool(completed ? ToolKind.Select : _toolBeforeCompass);
                SyncGeometryButtons();
                UpdateSelectionBar();
            };
            Canvas.SelectionChanged += UpdateSelectionBar;
        }
        SyncGeometryButtons();

        if (Grip != null)
        {
            Grip.MouseMove += Grip_MouseMove;
            Grip.MouseLeftButtonUp += Grip_MouseLeftButtonUp;
        }
        if (RadialCanvas != null)
            RadialCanvas.MouseLeftButtonDown += (_, _) => ClosePopovers();
    }

    private Button MakeThicknessCircle(double thickness, double buttonSize)
    {
        double dot = thickness switch { <= 2 => 8, <= 4 => 14, _ => 22 };
        string name = thickness switch { <= 2 => "Small", <= 4 => "Medium", _ => "Large" };
        var circle = new Ellipse
        {
            Width = dot, Height = dot, Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var button = new Button
        {
            Style = (Style)Resources["ToolButton"],
            Width = buttonSize, Height = buttonSize,
            Content = circle,
            ToolTip = $"Pen thickness: {name}"
        };
        double captured = thickness;
        button.Click += (_, _) => SetThickness(captured);
        _thicknessButtons.Add((button, thickness));
        return button;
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
            if ((_tool is ToolKind.Pointer or ToolKind.Eraser or ToolKind.Laser)
                    && Canvas?.HasSelection != true)
                SelectTool(ToolKind.Pen);
            SetInkColor(colorHex, pushRecent: true);
        };
        _colorDots.Add((button, colorHex));
        return button;
    }

    private void UpdateColorDots()
    {
        string current = _tool == ToolKind.Highlighter ? _highlighterColor : _color;
        foreach (var (button, color) in _colorDots)
        {
            bool active = string.Equals(color, current, StringComparison.OrdinalIgnoreCase);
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
        if (Canvas != null)
        {
            Canvas.CurrentThickness = thickness;
            // Selected shape/art takes the new thickness too (edit).
            if (Canvas.ApplySelectionStyle(null, thickness) is { } items)
            {
                PushUndo(new UndoEntry(new(), new(), items));
                RefreshCanvasStrokes();
                ScheduleAutosave();
            }
        }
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

    // ----- Tools -----

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var tool = Enum.Parse<ToolKind>(tag);

        // Clicking pen/highlighter/eraser/shapes again opens its options popover.
        if (tool == _tool && tool is ToolKind.Pen or ToolKind.Highlighter
                or ToolKind.Eraser or ToolKind.Shapes)
        {
            var pop = tool switch
            {
                ToolKind.Pen or ToolKind.Highlighter => PenPop,
                ToolKind.Eraser => EraserPop,
                _ => ShapesPop
            };
            if (pop == PenPop) SyncColorUi();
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
        // Geometry instruments stay while choosing ink/shapes, and are
        // dismissed when switching to pointer/eraser/select/laser.
        if (Canvas != null && tool is ToolKind.Pointer or ToolKind.Eraser
                or ToolKind.Select or ToolKind.Laser)
            Canvas.SetGeoTool(GeoToolKind.None);
        if (Canvas != null)
        {
            Canvas.Tool = tool;
            Canvas.Cursor = tool switch
            {
                ToolKind.Pointer => Cursors.Hand,
                ToolKind.Select => Cursors.Arrow,
                _ => Cursors.None  // nothing while writing: only the ink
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
        UpdateColorDots();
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
        if (PageColourPop != null) PageColourPop.Visibility = Visibility.Collapsed;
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
        ClosePopovers();
    }

    private void Protractor_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        Canvas.ProtractorVisible = !Canvas.ProtractorVisible;
        SetToolButtonActive(ProtractorBtn, Canvas.ProtractorVisible);
        ClosePopovers();
    }

    private void Laser_Click(object sender, RoutedEventArgs e)
    {
        SelectTool(ToolKind.Laser);
        ClosePopovers();
    }

    // ----- Colour wheel + recent colours -----

    private void InitColorWheel()
    {
        _recentColors = RecentColorsStore.Load();
        RebuildRecentColors();
        if (ColorWheelControl != null)
            ColorWheelControl.ColorPicked += hex => SetInkColor(hex, pushRecent: false);
        if (BrightnessSlider != null)
            BrightnessSlider.ValueChanged += (_, e) =>
            {
                if (_syncingColor || ColorWheelControl == null) return;
                ColorWheelControl.SetBrightness(e.NewValue);
                SetInkColor(ColorWheelControl.CurrentHex, pushRecent: false);
            };
        if (HexBox != null)
            HexBox.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                string? parsed = ColorMath.ParseHex(HexBox.Text);
                if (parsed != null) SetInkColor(parsed, pushRecent: true);
                else SyncColorUi(); // revert invalid text
                e.Handled = true;
            };
        SyncColorUi();
    }

    /// <summary>Applies a colour to the active ink (pen/shapes share one,
    /// highlighter has its own) and refreshes wheel/hex/dots.</summary>
    private void SetInkColor(string hex, bool pushRecent)
    {
        string? parsed = ColorMath.ParseHex(hex);
        if (parsed == null) return;
        if (_tool == ToolKind.Highlighter)
        {
            _highlighterColor = parsed;
            if (Canvas != null) Canvas.HighlighterColor = parsed;
        }
        else
        {
            _color = parsed;
            if (Canvas != null) Canvas.CurrentColor = parsed;
        }
        // Selected shape/art recolours with the dots/wheel (edit).
        if (Canvas?.ApplySelectionStyle(parsed, null) is { } styleItems)
        {
            PushUndo(new UndoEntry(new(), new(), styleItems));
            RefreshCanvasStrokes();
            ScheduleAutosave();
        }
        if (pushRecent)
        {
            _recentColors = ColorMath.PushRecent(_recentColors, parsed);
            RecentColorsStore.Save(_recentColors);
            RebuildRecentColors();
        }
        SyncColorUi();
        UpdateColorDots();
    }

    private void SyncColorUi()
    {
        string current = _tool == ToolKind.Highlighter ? _highlighterColor : _color;
        _syncingColor = true;
        try
        {
            if (PenPopTitle != null)
                PenPopTitle.Text = _tool == ToolKind.Highlighter ? "HIGHLIGHTER" : "PEN";
            if (PenTypePanel != null)
                PenTypePanel.Visibility = _tool == ToolKind.Highlighter
                    ? Visibility.Collapsed : Visibility.Visible;
            if (LaserBtn != null)
                LaserBtn.Visibility = _tool == ToolKind.Highlighter
                    ? Visibility.Visible : Visibility.Collapsed;
            ColorWheelControl?.SetColor(current);
            if (BrightnessSlider != null && ColorWheelControl != null)
                BrightnessSlider.Value = ColorWheelControl.Brightness;
            if (HexBox != null && !HexBox.IsKeyboardFocused)
                HexBox.Text = "#" + current[3..]; // #RRGGBB
            if (CurrentColorPreview != null)
            {
                var (a, r, g, b) = ColorMath.SplitHex(current);
                CurrentColorPreview.Background =
                    new SolidColorBrush(Color.FromArgb(a, r, g, b));
            }
        }
        finally { _syncingColor = false; }
    }

    private void RebuildRecentColors()
    {
        if (RecentPanel == null) return;
        RecentPanel.Children.Clear();
        foreach (string color in _recentColors)
        {
            var (a, r, g, b) = ColorMath.SplitHex(color);
            var button = new Button
            {
                Style = (Style)Resources["ToolButton"],
                Width = 34,
                Height = 34,
                Content = new Ellipse
                {
                    Width = 24,
                    Height = 24,
                    Fill = new SolidColorBrush(Color.FromArgb(a, r, g, b)),
                    Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                    StrokeThickness = 1
                },
                ToolTip = "Recent colour " + color
            };
            string captured = color;
            button.Click += (_, _) => SetInkColor(captured, pushRecent: true);
            RecentPanel.Children.Add(button);
        }
        if (RecentLabel != null)
            RecentLabel.Visibility = _recentColors.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
    }

    // ----- Geometry box buttons -----

    private void Compass_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        if (Canvas.ActiveGeoTool != GeoToolKind.Compass)
            _toolBeforeCompass = _tool is ToolKind.Pen or ToolKind.Highlighter
                or ToolKind.Shapes ? _tool : ToolKind.Pen;
        Canvas.ToggleGeoTool(GeoToolKind.Compass);
        ClosePopovers(); // instrument is out; menu gets out of the way
    }
    private void Divider_Click(object sender, RoutedEventArgs e)
    {
        Canvas?.ToggleGeoTool(GeoToolKind.Divider);
        ClosePopovers();
    }
    private void DividerLock_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas != null) Canvas.SetDividerLocked(!Canvas.DividerLocked);
    }
    private void SetSquare45_Click(object sender, RoutedEventArgs e)
    {
        Canvas?.ToggleGeoTool(GeoToolKind.SetSquare45);
        ClosePopovers();
    }
    private void SetSquare60_Click(object sender, RoutedEventArgs e)
    {
        Canvas?.ToggleGeoTool(GeoToolKind.SetSquare60);
        ClosePopovers();
    }
    private void Drafter_Click(object sender, RoutedEventArgs e)
    {
        Canvas?.ToggleGeoTool(GeoToolKind.Drafter);
        ClosePopovers();
    }

    private void SyncGeometryButtons()
    {
        if (Canvas == null) return;
        SetToolButtonActive(CompassBtn, Canvas.ActiveGeoTool == GeoToolKind.Compass);
        SetToolButtonActive(DividerBtn, Canvas.ActiveGeoTool == GeoToolKind.Divider);
        SetToolButtonActive(DividerLockBtn, Canvas.DividerLocked);
        SetToolButtonActive(SetSquare45Btn, Canvas.ActiveGeoTool == GeoToolKind.SetSquare45);
        SetToolButtonActive(SetSquare60Btn, Canvas.ActiveGeoTool == GeoToolKind.SetSquare60);
        SetToolButtonActive(DrafterBtn, Canvas.ActiveGeoTool == GeoToolKind.Drafter);
        SetToolButtonActive(RulerBtn, Canvas.RulerVisible);
        SetToolButtonActive(ProtractorBtn, Canvas.ProtractorVisible);
    }

    // ----- About -----

    private void About_Click(object sender, RoutedEventArgs e)
    {
        if (AboutVersionText != null)
            AboutVersionText.Text = $"Version {UpdateService.CurrentVersion}";
        if (AboutOverlay != null) AboutOverlay.Visibility = Visibility.Visible;
    }

    private void AboutClose_Click(object sender, RoutedEventArgs e)
    {
        if (AboutOverlay != null) AboutOverlay.Visibility = Visibility.Collapsed;
    }

    private void AboutGitHub_Click(object sender, RoutedEventArgs e) =>
        OpenInBrowser("https://github.com/Ahsann4567/AhsAnnotate");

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
            ("IconPointer", "Pointer (swipe slides)", () => SelectTool(ToolKind.Pointer)),
            ("IconSelect", "Select / move ink", () => SelectTool(ToolKind.Select)),
            ("IconShapes", "Shapes", () => { SelectTool(ToolKind.Shapes); if (ShapesPop != null) ShapesPop.Visibility = Visibility.Visible; }),
            ("IconUndo", "Undo", () => Undo_Click(this, new RoutedEventArgs())),
            ("IconNext", "Next page", () => GoToPage(_page + 1)),
            ("IconClock", "Clock on/off", () => ToggleClock()),
            ("IconScreen", "Screen annotate bubble", () => EnterScreenAnnotateMode()),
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

    // ----- Toolbar grip: tap collapses; toolbar itself never moves -----

    /// <summary>The full toolbar is fixed bottom-centre always
    /// (teacher's instruction). The six-dot grip only collapses it
    /// into the draggable round bubble on tap — dragging the grip no
    /// longer repositions the toolbar up/down or sideways.</summary>
    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _toolbarDragging = true;
        _toolbarDragMoved = false;
        _toolbarDragStart = e.GetPosition(Stage);
        Grip.CaptureMouse();
        e.Handled = true;
    }

    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_toolbarDragging) return;
        var pos = e.GetPosition(Stage);
        if (!Models.ChromeLogic.IsTap(pos.X - _toolbarDragStart.X,
                                      pos.Y - _toolbarDragStart.Y))
            _toolbarDragMoved = true; // a drag: ignore, toolbar stays put
    }

    private void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool wasTap = _toolbarDragging && !_toolbarDragMoved;
        _toolbarDragging = false;
        Grip.ReleaseMouseCapture();
        AnchorToolbar();
        if (wasTap) CollapseToolbar();
    }
}
