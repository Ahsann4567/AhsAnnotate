using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AhsAnnotate.Models;
using AhsAnnotate.Services;
using Microsoft.Win32;

namespace AhsAnnotate;

public partial class MainWindow : Window
{
    private enum ViewMode { FitWidth, FitPage, Free }

    private OpenDocument? _doc;
    private int _page;
    private List<Stroke> _strokes = new();
    private readonly Stack<UndoEntry> _undo = new();
    private readonly Stack<UndoEntry> _redo = new();

    private ViewMode _mode = ViewMode.FitWidth;
    private bool _applyingFit;
    private bool _pendingFit;
    private bool _fullscreen;
    private WindowState _prevState;
    private WindowStyle _prevStyle;
    private ResizeMode _prevResize;
    private double _topBarHeight;

    private int _renderSeq;
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _autosaveTimer;
    private CancellationTokenSource? _thumbCts;
    private bool _thumbsLoaded;
    private bool _suppressThumbSelection;

    private sealed record UndoEntry(List<Stroke> Added, List<Stroke> Removed);

    public MainWindow(string? initialFile)
    {
        InitializeComponent();

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _renderTimer.Tick += (_, _) => { _renderTimer.Stop(); _ = RenderCurrentPageAsync(); };

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _autosaveTimer.Tick += (_, _) =>
        {
            _autosaveTimer.Stop();
            if (_doc != null) AnnotationStore.Save(_doc.SourcePath, _strokes);
        };

        BuildToolbar();
        SelectTool(ToolKind.Pen);
        UpdateSegButtons();
        UpdateUndoButtons();

        Canvas.ViewChanged += (_, _) =>
        {
            ZoomLabel.Text = Canvas.ZoomPercent + "%";
            if (!_applyingFit && _doc != null)
            {
                _mode = ViewMode.Free;
                UpdateSegButtons();
            }
            ScheduleRender();
        };
        Canvas.StrokeCompleted += stroke =>
        {
            stroke.Page = _page;
            _strokes.Add(stroke);
            PushUndo(new UndoEntry(new() { stroke }, new()));
            RefreshCanvasStrokes();
            ScheduleAutosave();
        };
        Canvas.StrokesErased += erased =>
        {
            foreach (var s in erased) _strokes.Remove(s);
            PushUndo(new UndoEntry(new(), erased));
            RefreshCanvasStrokes();
            ScheduleAutosave();
        };
        Canvas.RadialMenuRequested += ShowRadialMenu;

        Stage.SizeChanged += (_, _) =>
        {
            if (_pendingFit && Stage.ActualWidth > 0)
            {
                _pendingFit = false;
                ApplyFit(ViewMode.FitWidth);
            }
            // Any other resize deliberately does NOT refit the page.
        };

        if (!string.IsNullOrEmpty(initialFile) && File.Exists(initialFile))
            Loaded += async (_, _) => await OpenFileAsync(initialFile);
    }

    // ----- Document open / pages -----

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open PDF or image",
            Filter = "PDF and images|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PDF files|*.pdf|Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            await OpenFileAsync(dialog.FileName);
    }

    private async Task OpenFileAsync(string path)
    {
        if (!DocumentService.IsSupported(path))
        {
            MessageBox.Show(this,
                "AhsAnnotate opens PDF and image files (PNG, JPG, BMP, GIF, WebP).\n\n" +
                "শুধু PDF আর ছবির ফাইল খোলা যাবে।",
                "Unsupported file", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true, "Opening " + Path.GetFileName(path) + "...");
        try
        {
            var doc = await Task.Run(() =>
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                return ext == ".pdf"
                    ? DocumentService.OpenPdf(path, File.ReadAllBytes(path), Path.GetFileName(path))
                    : DocumentService.OpenImage(path);
            });

            _doc = doc;
            _page = 0;
            _strokes = AnnotationStore.Load(path);
            _undo.Clear();
            _redo.Clear();
            _thumbCts?.Cancel();
            _thumbsLoaded = false;

            FileChip.Text = doc.DisplayName;
            Title = doc.DisplayName + " — AhsAnnotate";
            StartScreen.Visibility = Visibility.Collapsed;
            ExportPdfBtn.IsEnabled = true;
            ExportPngBtn.IsEnabled = true;
            ThumbsPanel.Visibility = Visibility.Collapsed;
            ClosePopovers();
            BuildThumbnails();
            UpdatePageUi();
            UpdateUndoButtons();

            Canvas.SetPage(null, doc.PageSizes[0], CurrentPageStrokes());
            _pendingFit = true;
            if (Stage.ActualWidth > 0)
            {
                _pendingFit = false;
                // Let layout settle, then Fit Width once (the default view).
                _ = Dispatcher.BeginInvoke(() => ApplyFit(ViewMode.FitWidth), DispatcherPriority.Loaded);
            }
            await RenderCurrentPageAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open this file.\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private List<Stroke> CurrentPageStrokes() => _strokes.Where(s => s.Page == _page).ToList();

    private void RefreshCanvasStrokes() => Canvas.SetStrokes(CurrentPageStrokes());

    private void GoToPage(int page)
    {
        if (_doc == null) return;
        page = Math.Clamp(page, 0, _doc.PageCount - 1);
        if (page == _page) return;
        _page = page;
        // Zoom and position stay exactly as the user left them.
        Canvas.SetPage(null, _doc.PageSizes[_page], CurrentPageStrokes());
        UpdatePageUi();
        _ = RenderCurrentPageAsync();
    }

    private void UpdatePageUi()
    {
        CountBtn.Content = _doc == null ? "– / –" : $"{_page + 1} / {_doc.PageCount}";
        if (ThumbsList.Items.Count > _page)
        {
            _suppressThumbSelection = true;
            ThumbsList.SelectedIndex = _page;
            ThumbsList.ScrollIntoView(ThumbsList.SelectedItem);
            _suppressThumbSelection = false;
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => GoToPage(_page - 1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => GoToPage(_page + 1);

    private void Count_Click(object sender, RoutedEventArgs e)
    {
        bool show = ThumbsPanel.Visibility != Visibility.Visible;
        ThumbsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) _ = LoadThumbnailsAsync();
    }

    private void ThumbsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThumbSelection) return;
        if (ThumbsList.SelectedIndex >= 0)
            GoToPage(ThumbsList.SelectedIndex);
    }

    // ----- Rendering -----

    private void ScheduleRender()
    {
        if (_doc == null || _doc.IsImage) return;
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private int DesiredDpi()
    {
        if (_doc == null) return 150;
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double pageWidthPt = _doc.PageSizes[_page].Width;
        double targetPx = pageWidthPt * Canvas.ViewScale * dpiScale * 1.15;
        targetPx = Math.Min(targetPx, 6500);
        int dpi = (int)Math.Round(targetPx / pageWidthPt * 72);
        return Math.Clamp(dpi, 72, 420);
    }

    private async Task RenderCurrentPageAsync()
    {
        if (_doc == null) return;
        int seq = ++_renderSeq;
        int page = _page;
        var doc = _doc;
        int dpi = DesiredDpi();
        try
        {
            var image = await Task.Run(() => DocumentService.RenderPage(doc, page, dpi));
            if (seq != _renderSeq || page != _page || !ReferenceEquals(doc, _doc)) return;
            Canvas.SetPage(image, doc.PageSizes[page], CurrentPageStrokes());
        }
        catch
        {
            // Keep the previous render; a failed re-render must not lose the page.
        }
    }

    private readonly ObservableCollection<ThumbItem> _thumbs = new();

    private void BuildThumbnails()
    {
        _thumbs.Clear();
        if (_doc != null)
        {
            for (int i = 0; i < _doc.PageCount; i++)
                _thumbs.Add(new ThumbItem { Number = i + 1 });
        }
        ThumbsList.ItemsSource = _thumbs;
        UpdatePageUi();
    }

    private async Task LoadThumbnailsAsync()
    {
        if (_doc == null || _thumbsLoaded) return;
        _thumbsLoaded = true;
        _thumbCts?.Cancel();
        _thumbCts = new CancellationTokenSource();
        var token = _thumbCts.Token;
        var doc = _doc;
        try
        {
            for (int i = 0; i < doc.PageCount; i++)
            {
                if (token.IsCancellationRequested) return;
                int page = i;
                int dpi = (int)Math.Clamp(170.0 / doc.PageSizes[page].Width * 72, 24, 150);
                var image = await Task.Run(() => DocumentService.RenderPage(doc, page, dpi), token);
                if (token.IsCancellationRequested || !ReferenceEquals(doc, _doc)) return;
                _thumbs[page].Thumbnail = image;
            }
        }
        catch (OperationCanceledException) { }
        catch { /* thumbnails are decorative */ }
    }

    // ----- View modes / zoom / fullscreen -----

    private void ApplyFit(ViewMode mode)
    {
        if (_doc == null) return;
        _mode = mode;
        _applyingFit = true;
        if (mode == ViewMode.FitWidth) Canvas.FitWidth();
        else if (mode == ViewMode.FitPage) Canvas.FitPage();
        _applyingFit = false;
        ZoomLabel.Text = Canvas.ZoomPercent + "%";
        UpdateSegButtons();
        ScheduleRender();
    }

    private void FitWidth_Click(object sender, RoutedEventArgs e) => ApplyFit(ViewMode.FitWidth);
    private void FitPage_Click(object sender, RoutedEventArgs e) => ApplyFit(ViewMode.FitPage);

    private void FreeZoom_Click(object sender, RoutedEventArgs e)
    {
        _mode = ViewMode.Free;
        UpdateSegButtons();
        SelectTool(ToolKind.Pointer);
    }

    private void UpdateSegButtons()
    {
        SetSeg(FitWidthBtn, _mode == ViewMode.FitWidth);
        SetSeg(FitPageBtn, _mode == ViewMode.FitPage);
        SetSeg(FreeZoomBtn, _mode == ViewMode.Free);
    }

    private static void SetSeg(Button button, bool active)
    {
        button.Background = active
            ? (System.Windows.Media.Brush)Application.Current.Resources["AccentBrush"]
            : System.Windows.Media.Brushes.Transparent;
        button.Foreground = active
            ? System.Windows.Media.Brushes.White
            : (System.Windows.Media.Brush)Application.Current.Resources["MutedBrush"];
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Canvas.ZoomCenter(1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Canvas.ZoomCenter(0.8);

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _prevState = WindowState;
            _prevStyle = WindowStyle;
            _prevResize = ResizeMode;
            _topBarHeight = TopBar.ActualHeight;

            ThumbsPanel.Visibility = Visibility.Collapsed;
            ClosePopovers();
            TopBar.Visibility = Visibility.Collapsed;
            // Stage grows upward by the top-bar height; compensate so the page
            // stays at the same absolute position, same zoom. No refit, ever.
            Canvas.ShiftOffset(0, _topBarHeight);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _fullscreen = true;
        }
        else
        {
            WindowState = _prevState;
            WindowStyle = _prevStyle;
            ResizeMode = _prevResize;
            TopBar.Visibility = Visibility.Visible;
            Canvas.ShiftOffset(0, -_topBarHeight);
            _fullscreen = false;
        }
        SetToolButtonActive(FullscreenBtn, _fullscreen);
    }

    // ----- Export -----

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Export annotated PDF",
            Filter = "PDF files|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(_doc.DisplayName) + "-annotated.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;

        SetBusy(true, "Exporting PDF...");
        try
        {
            var doc = _doc;
            var strokes = _strokes.ToList();
            await Task.Run(() => ExportService.ExportPdf(doc, strokes, dialog.FileName));
            MessageBox.Show(this, "Annotated PDF saved:\n" + dialog.FileName,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "PDF export failed.\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }

    private async void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Export page as PNG",
            Filter = "PNG image|*.png",
            FileName = $"{Path.GetFileNameWithoutExtension(_doc.DisplayName)}-page{_page + 1}-annotated.png"
        };
        if (dialog.ShowDialog(this) != true) return;

        SetBusy(true, "Exporting PNG...");
        try
        {
            var doc = _doc;
            int page = _page;
            var strokes = _strokes.ToList();
            await Task.Run(() => ExportService.ExportPagePng(doc, page, strokes, dialog.FileName));
            MessageBox.Show(this, "Page image saved:\n" + dialog.FileName,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "PNG export failed.\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }

    // ----- Undo / redo / autosave -----

    private void PushUndo(UndoEntry entry)
    {
        _undo.Push(entry);
        _redo.Clear();
        UpdateUndoButtons();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0) return;
        var entry = _undo.Pop();
        foreach (var s in entry.Added) _strokes.Remove(s);
        foreach (var s in entry.Removed) _strokes.Add(s);
        _redo.Push(entry);
        RefreshCanvasStrokes();
        UpdateUndoButtons();
        ScheduleAutosave();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_redo.Count == 0) return;
        var entry = _redo.Pop();
        foreach (var s in entry.Removed) _strokes.Remove(s);
        foreach (var s in entry.Added) _strokes.Add(s);
        _undo.Push(entry);
        RefreshCanvasStrokes();
        UpdateUndoButtons();
        ScheduleAutosave();
    }

    private void UpdateUndoButtons()
    {
        UndoBtn.IsEnabled = _undo.Count > 0;
        RedoBtn.IsEnabled = _redo.Count > 0;
    }

    private void ScheduleAutosave()
    {
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_doc != null)
            AnnotationStore.Save(_doc.SourcePath, _strokes);
        base.OnClosing(e);
    }

    // ----- Keyboard / drag-drop / busy -----

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool sliderFocused = Keyboard.FocusedElement is Slider;

        switch (e.Key)
        {
            case Key.V when !ctrl: SelectTool(ToolKind.Pointer); break;
            case Key.P when !ctrl: SelectTool(ToolKind.Pen); break;
            case Key.H when !ctrl: SelectTool(ToolKind.Highlighter); break;
            case Key.E when ctrl && shift: ExportPdf_Click(this, e); break;
            case Key.E when !ctrl: SelectTool(ToolKind.Eraser); break;
            case Key.O when ctrl: Open_Click(this, e); break;
            case Key.Z when ctrl && shift: Redo_Click(this, e); break;
            case Key.Z when ctrl: Undo_Click(this, e); break;
            case Key.Y when ctrl: Redo_Click(this, e); break;
            case Key.PageDown: GoToPage(_page + 1); break;
            case Key.PageUp: GoToPage(_page - 1); break;
            case Key.Right when !sliderFocused: GoToPage(_page + 1); break;
            case Key.Left when !sliderFocused: GoToPage(_page - 1); break;
            case Key.OemPlus when !ctrl:
            case Key.Add: Canvas.ZoomCenter(1.25); break;
            case Key.OemMinus when !ctrl:
            case Key.Subtract: Canvas.ZoomCenter(0.8); break;
            case Key.F11: ToggleFullscreen(); break;
            case Key.Escape:
                if (RadialCanvas.Visibility == Visibility.Visible ||
                    PenPop.Visibility == Visibility.Visible ||
                    EraserPop.Visibility == Visibility.Visible ||
                    ThumbsPanel.Visibility == Visibility.Visible)
                {
                    ClosePopovers();
                    ThumbsPanel.Visibility = Visibility.Collapsed;
                }
                else if (_fullscreen) ToggleFullscreen();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            await OpenFileAsync(files[0]);
    }

    private void SetBusy(bool busy, string? text = null)
    {
        if (text != null) BusyText.Text = text;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Cursor = busy ? Cursors.Wait : null;
    }
}

public sealed class ThumbItem : INotifyPropertyChanged
{
    public int Number { get; init; }
    private BitmapSource? _thumbnail;
    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
