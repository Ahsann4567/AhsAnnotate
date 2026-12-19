using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AhsAnnotate.Services;
using Microsoft.Win32;

namespace AhsAnnotate;

/// <summary>One library document: path-only session. Bytes/render exist only
/// while it is the active document; inactive strokes stay in autosave JSON.</summary>
public sealed class LibraryEntry : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public int Page { get; set; }
    public bool Visited { get; set; }

    private bool _hasAnnotations;
    public bool HasAnnotations
    {
        get => _hasAnnotations;
        set
        {
            if (_hasAnnotations == value) return;
            _hasAnnotations = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAnnotations)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeVisibility)));
        }
    }

    public Visibility BadgeVisibility => HasAnnotations ? Visibility.Visible : Visibility.Collapsed;

    private bool _isChecked;
    /// <summary>Multi-select checkmark state (library remove-many).</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckCircleVisibility)));
        }
    }

    private bool _selectMode;
    public bool SelectMode
    {
        get => _selectMode;
        set
        {
            if (_selectMode == value) return;
            _selectMode = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckAreaVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckCircleVisibility)));
        }
    }

    public Visibility CheckAreaVisibility =>
        SelectMode || IsChecked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CheckVisibility =>
        IsChecked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CheckCircleVisibility =>
        SelectMode && !IsChecked ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Document library (500+ PDFs/images), session journal + crash recovery,
/// restored-annotation banner, and batch export. Only the active document's
/// bytes are held in memory; switching autosaves the current document first.
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<LibraryEntry> _library = new();
    private LibraryEntry? _activeEntry;
    private readonly HashSet<string> _bannerDismissed = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressLibrarySelection;
    private bool _suppressSlider;
    private CancellationTokenSource? _batchCts;
    private DispatcherTimer? _sessionTimer;

    private LibraryEntry? _contextEntry;
    private MenuItem? _contextCloseItem;
    private int _thumbContextIndex = -1;

    private void InitLibrary(string? initialFile)
    {
        LibraryList.ItemsSource = _library;

        // Library item context menu, built in code: an event handler inside
        // a Style Setter.Value (the old XAML) makes WPF throw
        // "Set connectionId threw an exception" every time item containers
        // are realized, stacking error dialogs when the panel is shown.
        _contextCloseItem = new MenuItem { Header = "Close file (stays in library)" };
        _contextCloseItem.Click += (_, _) =>
        {
            if (_contextEntry != null && ReferenceEquals(_contextEntry, _activeEntry))
                CloseCurrentFile();
        };
        var menu = new ContextMenu();
        menu.Items.Add(_contextCloseItem);
        LibraryList.ContextMenu = menu;
        LibraryList.ContextMenuOpening += LibraryList_ContextMenuOpening;

        // Remove (✕) button inside the item DataTemplate: wired here via an
        // attached handler instead of Click= in the template, for the same
        // BAML connectionId reason as the context menu above.
        LibraryList.AddHandler(ButtonBase.ClickEvent,
            new RoutedEventHandler(LibraryRemove_Click));

        // Thumbnail right-click menu (code-built, same connectionId rule):
        // add a blank page after this one, or delete this page.
        var addAfterItem = new MenuItem { Header = "＋ Add blank page after this" };
        addAfterItem.Click += (_, _) =>
        {
            if (_thumbContextIndex >= 0) { GoToPage(_thumbContextIndex); AddPageAfterCurrent(); }
        };
        var deleteItem = new MenuItem { Header = "Delete this page (Ctrl+Z to undo)" };
        deleteItem.Click += (_, _) =>
        {
            if (_thumbContextIndex >= 0) DeletePageAt(_thumbContextIndex);
        };
        var thumbMenu = new ContextMenu();
        thumbMenu.Items.Add(addAfterItem);
        thumbMenu.Items.Add(deleteItem);
        ThumbsList.ContextMenu = thumbMenu;
        ThumbsList.ContextMenuOpening += (_, e) =>
        {
            var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            _thumbContextIndex = item != null
                ? ThumbsList.ItemContainerGenerator.IndexFromContainer(item)
                : -1;
            if (_thumbContextIndex < 0) e.Handled = true;
        };
        // Red trash icon on the selected thumbnail (smartboard delete
        // without right-click): attached handler, Tag = slide index.
        ThumbsList.AddHandler(ButtonBase.ClickEvent,
            new RoutedEventHandler(ThumbAction_Click));
        // Multi-select tap handling (checkmarks) for slides + library.
        ThumbsList.PreviewMouseLeftButtonDown += ThumbsList_PreviewMouseDown;
        ThumbsList.PreviewMouseLeftButtonUp += ThumbsList_PreviewMouseUp;
        LibraryList.PreviewMouseLeftButtonDown += LibraryList_PreviewMouseDown;
        LibraryList.PreviewMouseLeftButtonUp += LibraryList_PreviewMouseUp;

        // Delete key inside the thumbnail panel deletes the selected page.
        ThumbsList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete &&
                (_thumbCheckedIds.Count > 0 || ThumbsList.SelectedIndex >= 0))
            {
                ThumbDelete_Click(this, e);
                e.Handled = true;
            }
        };
        var view = CollectionViewSource.GetDefaultView(_library);
        view.Filter = item =>
        {
            string q = LibrarySearch.Text.Trim();
            return q.Length == 0 || item is LibraryEntry e &&
                   (e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    e.Folder.Contains(q, StringComparison.OrdinalIgnoreCase));
        };

        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _sessionTimer.Tick += (_, _) => { _sessionTimer.Stop(); SaveSession(); };

        Loaded += async (_, _) => await StartupAsync(initialFile);
    }

    private async Task StartupAsync(string? initialFile)
    {
        try
        {
            await StartupCoreAsync(initialFile);
        }
        catch (Exception ex)
        {
            // Startup must never die on a bad session journal or file:
            // log it and continue to the start screen.
            ErrorLog.Append(ex, "StartupAsync");
        }
    }

    private async Task StartupCoreAsync(string? initialFile)
    {
        var previous = SessionStore.Load();
        if (SessionStore.NeedsRecovery(previous))
        {
            int count = (previous?.Entries ?? new List<SessionEntry>())
                .Count(e => e != null && File.Exists(e.Path));
            var answer = MessageBox.Show(this,
                $"AhsAnnotate did not close properly last time (crash or power cut).\n" +
                $"Restore the previous library ({count} file(s)) with annotations?\n\n" +
                "আগের library annotation-সহ ফিরিয়ে আনবেন?",
                "Recover session", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                foreach (var e in (previous?.Entries ?? new List<SessionEntry>())
                             .Where(e => e != null && File.Exists(e.Path)))
                    _library.Add(new LibraryEntry { Path = e.Path, Page = e.Page, Visited = true, SelectMode = _librarySelectMode });
                UpdateLibraryTitle();
                RefreshBadgesAsync();
                var active = _library.FirstOrDefault(e =>
                    string.Equals(e.Path, previous?.ActivePath, StringComparison.OrdinalIgnoreCase))
                    ?? _library.FirstOrDefault();
                if (active != null) await ActivateEntryAsync(active);
            }
        }

        SaveSession(); // running now: CleanShutdown = false until normal close

        if (!string.IsNullOrEmpty(initialFile) && File.Exists(initialFile))
            await AddPathsAsync(new[] { initialFile }, recursiveFolders: false, activate: true);
    }

    // ----- Session journal -----

    private void SaveSession(bool cleanShutdown = false)
    {
        if (_activeEntry != null) _activeEntry.Page = _page;
        SessionStore.Save(new SessionData
        {
            CleanShutdown = cleanShutdown,
            ActivePath = _activeEntry?.Path,
            Entries = _library.Select(e => new SessionEntry { Path = e.Path, Page = e.Page }).ToList()
        });
    }

    private void ScheduleSessionSave()
    {
        _sessionTimer?.Stop();
        _sessionTimer?.Start();
    }

    /// <summary>Final autosave + session write; called on close and on unhandled exceptions.</summary>
    public void EmergencySave()
    {
        try { SaveCurrentSync(); }
        catch (Exception ex) { ErrorLog.Append(ex, "EmergencySave:autosave"); }
        try { SaveSession(cleanShutdown: false); }
        catch (Exception ex) { ErrorLog.Append(ex, "EmergencySave:session"); }
    }

    private void SaveCurrentSync()
    {
        if (_doc == null || string.IsNullOrEmpty(_doc.SourcePath)) return;
        AnnotationStore.Save(_doc.SourcePath, _strokes ?? new List<Models.Stroke>(),
            _pages, _doc.PageCount);
        if (_activeEntry != null)
        {
            _activeEntry.Page = _page;
            _activeEntry.HasAnnotations = (_strokes?.Count ?? 0) > 0 ||
                Models.PageSequence.IsModified(_pages, _doc.PageCount);
        }
    }

    // ----- Import -----

    private async Task AddPathsAsync(IEnumerable<string>? paths, bool recursiveFolders, bool activate)
    {
        var pathList = (paths ?? Enumerable.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (pathList.Count == 0) return;
        var existing = _library.Select(e => e.Path).ToList();
        SetBusy(true, "Importing...");
        List<string> newFiles;
        try
        {
            newFiles = await Task.Run(() =>
                LibraryLogic.ExpandPaths(pathList, recursiveFolders, existing));
        }
        finally { SetBusy(false); }

        var added = new List<LibraryEntry>();
        foreach (string file in newFiles)
        {
            var entry = new LibraryEntry { Path = file, SelectMode = _librarySelectMode };
            _library.Add(entry);
            added.Add(entry);
        }
        UpdateLibraryTitle();
        RefreshBadgesAsync();
        SaveSession();

        if (activate)
        {
            // Activate the first newly added file, or the already-known one.
            var target = added.FirstOrDefault()
                ?? _library.FirstOrDefault(e => pathList.Any(p =>
                    string.Equals(Path.GetFullPath(p), e.Path, StringComparison.OrdinalIgnoreCase)));
            if (target != null) await ActivateEntryAsync(target);
        }
        else if (added.Count > 0 && _doc == null)
        {
            await ActivateEntryAsync(added[0]);
        }
    }

    private void RefreshBadgesAsync()
    {
        var entries = _library.ToList();
        _ = Task.Run(() =>
        {
            foreach (var entry in entries)
            {
                bool has = AnnotationStore.HasAnnotations(entry.Path);
                Dispatcher.BeginInvoke(() => entry.HasAnnotations = has);
            }
        });
    }

    private void UpdateLibraryTitle()
    {
        LibraryTitle.Text = _library.Count == 0 ? "Library" : $"Library · {_library.Count} file(s)";
        LibraryBtnText.Text = _library.Count == 0 ? "Library" : $"Library ({_library.Count})";
    }

    private async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Import folder of PDFs / images" };
        if (dialog.ShowDialog(this) != true) return;
        bool recursive = RecursiveCheck.IsChecked == true;
        int before = _library.Count;
        await AddPathsAsync(new[] { dialog.FolderName }, recursive, activate: false);
        int addedCount = _library.Count - before;
        LibraryPanel.Visibility = Visibility.Visible;
        MessageBox.Show(this,
            addedCount > 0
                ? $"Imported {addedCount} file(s). Library now holds {_library.Count} file(s)."
                : "No new PDF/image files found in that folder.",
            "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ----- Switching documents -----

    private async Task ActivateEntryAsync(LibraryEntry? entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.Path) || _closing) return;
        if (ReferenceEquals(entry, _activeEntry) && _doc != null) return;
        SaveCurrentSync(); // never lose the outgoing document's ink

        SetBusy(true, "Opening " + entry.Name + "...");
        try
        {
            var (doc, loaded) = await Task.Run(() =>
            {
                string ext = Path.GetExtension(entry.Path).ToLowerInvariant();
                var opened = ext == ".pdf"
                    ? DocumentService.OpenPdf(entry.Path, File.ReadAllBytes(entry.Path), entry.Name)
                    : DocumentService.OpenImage(entry.Path);
                // Autosave parse also off the UI thread.
                return (opened, AnnotationStore.LoadDocument(entry.Path, opened.OriginalSizes));
            });

            bool firstVisit = !entry.Visited;
            entry.Visited = true;
            _activeEntry = entry;
            ClearRenderCache(); // cache belongs to the outgoing document
            _doc = doc; // previous document's bytes are released here
            _pages = loaded.Pages;
            _strokes = loaded.Strokes;
            _page = Math.Clamp(entry.Page, 0, Math.Max(0, _pages.Count - 1));
            entry.HasAnnotations = _strokes.Count > 0 ||
                Models.PageSequence.IsModified(_pages, doc.PageCount);
            _undo.Clear();
            _redo.Clear();
            _thumbCts?.Cancel();
            _thumbsLoaded = false;

            FileChip.Text = doc.DisplayName;
            Title = doc.DisplayName + " — AhsAnnotate";
            StartScreen.Visibility = Visibility.Collapsed;
            CloseFileBtn.Visibility = Visibility.Visible;
            ExportPdfBtn.IsEnabled = true;
            ExportPngBtn.IsEnabled = true;
            if (AddPageBtn != null) AddPageBtn.IsEnabled = true;
            if (DeletePageBtn != null) DeletePageBtn.IsEnabled = true;
            if (AddPageToolbarBtn != null) AddPageToolbarBtn.IsEnabled = true;
            ThumbsPanel.Visibility = Visibility.Collapsed;
            ClosePopovers();
            BuildThumbnails();
            UpdatePageUi();
            UpdateUndoButtons();
            SyncLibrarySelection();

            // Previous document stays displayed until this one's first
            // bitmap is ready, then swaps instantly — no white screen.
            // First open: Fit Width once, applied at swap time. Later
            // switches keep zoom/position exactly (no refit).
            _fitWidthOnNextSwap = firstVisit;
            Canvas.PageSwapPending = true;
            await RenderCurrentPageAsync();

            // Suggestion banner when previous annotation came back.
            RestoreBanner.Visibility =
                entry.HasAnnotations && !_fullscreen && !_bannerDismissed.Contains(entry.Path)
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            SaveSession();
        }
        catch (Exception ex)
        {
            ErrorLog.Append(ex, "ActivateEntryAsync");
            if (!_closing)
                MessageBox.Show(this, "Could not open this file.\n\n" + ex.Message,
                    "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }

    private void SyncLibrarySelection()
    {
        if (LibraryList == null) return;
        _suppressLibrarySelection = true;
        try
        {
            LibraryList.SelectedItem = _activeEntry; // null clears selection
            if (_activeEntry != null) LibraryList.ScrollIntoView(_activeEntry);
        }
        finally
        {
            _suppressLibrarySelection = false;
        }
    }

    private async void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLibrarySelection) return;
        // Multi-select gestures toggle checkmarks only; no activation.
        if (_librarySelectMode ||
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
            return;
        if (LibraryList.SelectedItem is LibraryEntry entry)
            await ActivateEntryAsync(entry);
    }

    private void Library_Click(object sender, RoutedEventArgs e)
    {
        LibraryPanel.Visibility = LibraryPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (LibraryPanel.Visibility == Visibility.Visible)
            RefreshBadgesAsync();
    }

    private void LibrarySearch_TextChanged(object sender, TextChangedEventArgs e) =>
        CollectionViewSource.GetDefaultView(_library).Refresh();

    /// <summary>Trash / colour icon tap on the selected thumbnail
    /// (attached handler; Tag = "trash:{index}" or "colour:{index}").</summary>
    private void ThumbAction_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Tag: string tag }) return;
        var parts = tag.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int index)) return;
        e.Handled = true;
        if (parts[0] == "trash") DeletePageAt(index);
        else if (parts[0] == "colour") OpenPageColour(index);
    }

    private async void LibraryRemove_Click(object sender, RoutedEventArgs e)
    {
        // Attached handler on LibraryList: the button is e.OriginalSource.
        if (e.OriginalSource is not Button { Tag: string path }) return;
        e.Handled = true;
        var entry = _library.FirstOrDefault(x =>
            string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;
        await RemoveLibraryEntriesAsync(new[] { entry });
    }

    /// <summary>
    /// Removes entries from the library only: files on disk and their
    /// annotation autosaves are untouched. If the open file is among
    /// them, the next remaining file opens (or the start screen).
    /// </summary>
    private async Task RemoveLibraryEntriesAsync(IReadOnlyList<LibraryEntry> entries)
    {
        if (entries.Count == 0) return;
        bool activeRemoved = _activeEntry != null && entries.Contains(_activeEntry);
        if (activeRemoved) SaveCurrentSync();
        foreach (var entry in entries)
        {
            entry.IsChecked = false;
            _library.Remove(entry);
        }
        UpdateLibraryTitle();
        UpdateLibraryHeader();
        SaveSession();

        if (!activeRemoved) return;
        _activeEntry = null;
        _page = 0;
        _doc = null;
        _pages = new List<Models.PageEntry>();
        _strokes = new List<Models.Stroke>();
        var next = _library.FirstOrDefault();
        if (next != null)
            await ActivateEntryAsync(next);
        else
            ShowStartScreen();
    }

    // ----- Close current file (back to start, app stays open) -----

    private void CloseFile_Click(object sender, RoutedEventArgs e) => CloseCurrentFile();

    /// <summary>
    /// Closes the open file and returns to the start screen. Annotations
    /// are autosaved first; the file stays in the library list so it can
    /// be reopened with one click — closing is not removing.
    /// </summary>
    private void CloseCurrentFile()
    {
        if (_doc == null) return;
        if (_fullscreen) ToggleFullscreen(); // start screen is a windowed view
        SaveCurrentSync(); // ink is safe before the view goes away
        _autosaveTimer.Stop();
        _renderTimer.Stop();
        _renderCts?.Cancel();
        _prefetchCts?.Cancel();
        _activeEntry = null;
        _page = 0;
        _doc = null;
        _pages = new List<Models.PageEntry>();
        _strokes = new List<Models.Stroke>();
        _undo.Clear();
        _redo.Clear();
        UpdateUndoButtons();
        ShowStartScreen();
        if (_library.Count > 0)
            LibraryPanel.Visibility = Visibility.Visible; // pick the next file
        SaveSession(); // no active file in the journal now
    }

    private void ShowStartScreen()
    {
        _thumbCts?.Cancel();
        _thumbsLoaded = false;
        ClearRenderCache();
        _displayedDoc = null;
        _displayedPageId = null;
        Canvas.SetPage(null, new Size(0, 0), Array.Empty<Models.Stroke>());
        StartScreen.Visibility = Visibility.Visible;
        CloseFileBtn.Visibility = Visibility.Collapsed;
        RestoreBanner.Visibility = Visibility.Collapsed;
        ThumbsPanel.Visibility = Visibility.Collapsed;
        ClosePopovers();
        FileChip.Text = "No file open";
        Title = "AhsAnnotate";
        ExportPdfBtn.IsEnabled = false;
        ExportPngBtn.IsEnabled = false;
        if (AddPageBtn != null) AddPageBtn.IsEnabled = false;
        if (DeletePageBtn != null) DeletePageBtn.IsEnabled = false;
        if (AddPageToolbarBtn != null) AddPageToolbarBtn.IsEnabled = false;
        // No document: just clear stale thumbnails, never rebuild them.
        _thumbs.Clear();
        if (ThumbsList != null) ThumbsList.ItemsSource = _thumbs;
        UpdatePageUi();
        SyncLibrarySelection();
    }

    /// <summary>Library item context menu: close that file if it is open
    /// (it stays in the library). The menu itself is built in InitLibrary;
    /// here we only record which entry was right-clicked.</summary>
    private void LibraryList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        _contextEntry = item?.DataContext as LibraryEntry;
        if (_contextEntry == null)
        {
            e.Handled = true; // right-click on empty list area: no menu
            return;
        }
        if (_contextCloseItem != null)
            _contextCloseItem.IsEnabled = ReferenceEquals(_contextEntry, _activeEntry);
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match) return match;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    // ----- Restored-annotation banner -----

    private void BannerExport_Click(object sender, RoutedEventArgs e)
    {
        RestoreBanner.Visibility = Visibility.Collapsed;
        if (_activeEntry != null) _bannerDismissed.Add(_activeEntry.Path);
        ExportPdf_Click(sender, e);
    }

    private void BannerLater_Click(object sender, RoutedEventArgs e)
    {
        RestoreBanner.Visibility = Visibility.Collapsed;
        if (_activeEntry != null) _bannerDismissed.Add(_activeEntry.Path);
    }

    // ----- Batch export: one file at a time, never all in memory -----

    private void BatchCancel_Click(object sender, RoutedEventArgs e) => _batchCts?.Cancel();

    private async void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        if (_library.Count == 0)
        {
            MessageBox.Show(this, "The library is empty. Add files or import a folder first.",
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new OpenFolderDialog { Title = "Export all annotated files to folder" };
        if (dialog.ShowDialog(this) != true) return;
        string outputFolder = dialog.FolderName;

        SaveCurrentSync();
        var entries = _library.ToList();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int exported = 0, skipped = 0;
        bool cancelled = false;
        var failures = new List<string>();

        _batchCts = new CancellationTokenSource();
        var token = _batchCts.Token;
        BatchOverlay.Visibility = Visibility.Visible;
        ExportAllBtn.IsEnabled = false;
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (token.IsCancellationRequested) { cancelled = true; break; }
                var entry = entries[i];
                BatchText.Text = $"{i + 1} / {entries.Count} · {entry.Name}";
                BatchBar.Value = entries.Count == 0 ? 100 : (double)i / entries.Count * 100;

                bool isActive = ReferenceEquals(entry, _activeEntry);
                if (!isActive && !AnnotationStore.HasAnnotations(entry.Path))
                {
                    skipped++;
                    continue;
                }
                try
                {
                    string output = LibraryLogic.BatchOutputPath(outputFolder, entry.Path, claimed);
                    var activeStrokes = isActive ? _strokes.ToList() : null;
                    var activePages = isActive ? _pages.ToList() : null;
                    await Task.Run(() =>
                    {
                        string ext = Path.GetExtension(entry.Path).ToLowerInvariant();
                        var doc = ext == ".pdf"
                            ? DocumentService.OpenPdf(entry.Path, File.ReadAllBytes(entry.Path), entry.Name)
                            : DocumentService.OpenImage(entry.Path);
                        var loaded = activeStrokes != null && activePages != null
                            ? new LoadedAnnotations(activePages, activeStrokes)
                            : AnnotationStore.LoadDocument(entry.Path, doc.OriginalSizes);
                        bool modified = Models.PageSequence.IsModified(
                            loaded.Pages, doc.PageCount);
                        if (loaded.Strokes.Count == 0 && !modified)
                            throw new InvalidOperationException("no annotations");
                        ExportService.ExportPdf(doc, loaded.Pages, loaded.Strokes, output);
                        // doc (with its bytes) goes out of scope here: one at a time.
                    }, token);
                    exported++;
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (Exception ex)
                {
                    if (ex.Message == "no annotations") skipped++;
                    else failures.Add($"{entry.Name}: {ex.Message}");
                }
                if (i % 50 == 49) GC.Collect(); // keep memory flat over 500+ files
            }
            BatchBar.Value = 100;
        }
        finally
        {
            BatchOverlay.Visibility = Visibility.Collapsed;
            ExportAllBtn.IsEnabled = true;
            _batchCts.Dispose();
            _batchCts = null;
        }

        string summary =
            $"Exported: {exported}\nSkipped (no annotation): {skipped}\nFailed: {failures.Count}\n\n" +
            $"Folder: {outputFolder}";
        if (failures.Count > 0)
            summary += "\n\n" + string.Join("\n", failures.Take(12)) +
                       (failures.Count > 12 ? $"\n... and {failures.Count - 12} more" : "");
        if (cancelled)
            summary = "Export cancelled.\n\n" + summary;
        MessageBox.Show(this, summary, "Export all annotated",
            MessageBoxButton.OK,
            failures.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    // ----- Go to slide / page slider -----

    private void PageSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSlider || _doc == null) return;
        GoToPage((int)Math.Round(e.NewValue) - 1);
    }

    private void GoTo_Click(object sender, RoutedEventArgs e) => GoToFromBox(GoToBox.Text);

    private void GoToBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { GoToFromBox(GoToBox.Text); e.Handled = true; }
    }

    private void GoToBig_Click(object sender, RoutedEventArgs e)
    {
        GoToFromBox(GoToBigBox.Text);
        GoToOverlay.Visibility = Visibility.Collapsed;
    }

    private void GoToBigBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { GoToBig_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { GoToOverlay.Visibility = Visibility.Collapsed; e.Handled = true; }
    }

    private void GoToCancel_Click(object sender, RoutedEventArgs e) =>
        GoToOverlay.Visibility = Visibility.Collapsed;

    private void ShowGoToOverlay()
    {
        if (_doc == null) return;
        GoToLabel.Text = $"Go to slide (1–{LivePageCount})";
        GoToBigBox.Text = (_page + 1).ToString();
        GoToOverlay.Visibility = Visibility.Visible;
        GoToBigBox.Focus();
        GoToBigBox.SelectAll();
    }

    private void GoToFromBox(string text)
    {
        if (_doc == null) return;
        if (int.TryParse(text.Trim(), out int page))
            GoToPage(page - 1);
    }
}
