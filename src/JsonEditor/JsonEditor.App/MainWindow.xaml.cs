using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JsonEditor.Core;
using Microsoft.Win32;

namespace JsonEditor;

public partial class MainWindow : Window
{
    // Restored (non-maximized) geometry, so it survives maximize/restore cycles.
    private double _normalWidth = 1280;
    private double _normalHeight = 800;
    private double _normalLeft = double.NaN;
    private double _normalTop = double.NaN;

    private JsonFileDocument? _document;
    private JsonEditNode? _selected;

    // Guards against editor-panel updates re-triggering their own TextChanged/SelectionChanged.
    private bool _suppressEditorEvents;
    // Guards the text editor while we set its content programmatically.
    private bool _suppressTextEvents;

    // Text view: debounce timer + last committed text.
    private readonly DispatcherTimer _textTimer;
    private string _lastEditorText = "";

    // Find state.
    private readonly List<JsonEditNode> _findMatches = [];
    private int _findIndex = -1;

    // JSON tokenizer for the raw text view.
    private static readonly Regex JsonHighlightRegex = new(
        "\"(?:\\\\.|[^\"\\\\])*\"|-?(?:0|[1-9][0-9]*)(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|\\btrue\\b|\\bfalse\\b|\\bnull\\b|[\\{\\}\\[\\],:]",
        RegexOptions.Compiled);

    public MainWindow()
    {
        InitializeComponent();

        // Keyboard shortcuts.
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => ToggleTheme()),
            Key.T, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => OpenFile()),
            Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => SaveFile()),
            Key.S, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => SaveFileAs()),
            Key.S, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => Undo()),
            Key.Z, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => Redo()),
            Key.Y, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => Redo()),
            Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => ShowFindBar()),
            Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(_ => GotoNextMatch()),
            Key.F3, ModifierKeys.None));

        _textTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _textTimer.Tick += OnTextTimerTick;

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
        StateChanged += (_, _) => CaptureNormalBoundsIfRestored();
        PreviewKeyDown += OnPreviewKeyDown;

        // Drag & drop a JSON file onto the window to open it.
        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;

        UpdateThemeButton();
        App.ThemeChanged += _ => Dispatcher.Invoke(() =>
        {
            UpdateThemeButton();
            if (ViewTabs.SelectedIndex == 1) HighlightTextEditor(); // recolor for the new theme
        });
    }

    // ---- Window geometry: restore ----

    private void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        var s = App.CurrentSettings;
        _normalWidth = s.WindowWidth;
        _normalHeight = s.WindowHeight;
        _normalLeft = s.WindowLeft ?? double.NaN;
        _normalTop = s.WindowTop ?? double.NaN;

        Width = _normalWidth;
        Height = _normalHeight;

        if (!double.IsNaN(_normalLeft) && !double.IsNaN(_normalTop))
        {
            Left = _normalLeft;
            Top = _normalTop;
        }

        ClampToVirtualScreen();

        if (s.WindowMaximized)
            WindowState = WindowState.Maximized;

        ApplyFontSize(s.FontSize);

        // Open a file passed on the command line.
        if (App.PendingFile is { } pending)
        {
            App.PendingFile = null;
            _ = OpenPathAsync(pending);
        }
    }

    /// <summary>Keeps the window reachable after monitor/resolution changes.</summary>
    private void ClampToVirtualScreen()
    {
        var vs = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vw = SystemParameters.VirtualScreenWidth;
        var vh = SystemParameters.VirtualScreenHeight;

        if (double.IsNaN(_normalLeft) || double.IsNaN(_normalTop))
            return; // Let WPF center it via default placement.

        // If entirely off-screen, drop the position and let WPF re-place it.
        if (_normalLeft + Width <= vs || _normalLeft >= vs + vw ||
            _normalTop + Height <= vt || _normalTop >= vt + vh)
        {
            Left = double.NaN;
            Top = double.NaN;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        Left = Math.Clamp(_normalLeft, vs, vs + vw - Math.Min(Width, vw));
        Top = Math.Clamp(_normalTop, vt, vt + vh - Math.Min(Height, vh));
    }

    /// <summary>Keeps the restored geometry while the user maximizes/restores.</summary>
    private void CaptureNormalBoundsIfRestored()
    {
        if (WindowState == WindowState.Normal &&
            !double.IsNaN(Left) && !double.IsNaN(Top))
        {
            _normalWidth = Width;
            _normalHeight = Height;
            _normalLeft = Left;
            _normalTop = Top;
        }
    }

    // ---- Window geometry: persist + graceful exit ----

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        // Flush any pending text-view edits before checking dirtiness.
        CommitTextEdits();

        // Dirty-document confirmation before exiting.
        if (_document?.IsDirty == true)
        {
            var result = MessageBox.Show(
                this,
                $"Save changes to \"{_document.DisplayName}\" before exiting?",
                "JSON Editor",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (result == MessageBoxResult.Yes && !TrySaveForExit())
            {
                e.Cancel = true;
                return;
            }
        }

        var s = App.CurrentSettings;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            s.WindowWidth = _normalWidth;
            s.WindowHeight = _normalHeight;
            // WPF reports NaN for Left/Top when the window was never explicitly placed;
            // NaN is not valid JSON, so persist null in that case.
            s.WindowLeft = double.IsNaN(_normalLeft) ? null : _normalLeft;
            s.WindowTop = double.IsNaN(_normalTop) ? null : _normalTop;
        }
        App.Settings.Save(s);
    }

    /// <summary>Saves if possible; shows dialogs on problems. False when exit should be cancelled.</summary>
    private bool TrySaveForExit()
    {
        var doc = _document;
        if (doc is null) return true;

        var error = doc.Validate();
        if (error is not null)
        {
            MessageBox.Show(this, $"Cannot save — {error}", "JSON Editor",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        if (!ConfirmSchemaIfIssues()) return false;

        try
        {
            if (doc.FilePath is null)
            {
                var dialog = new SaveFileDialog
                {
                    Title = "Save before exiting",
                    Filter = "JSON files (*.json;*.jsonc)|*.json;*.jsonc|All files (*.*)|*.*",
                    FileName = doc.DisplayName,
                    DefaultExt = ".json",
                    AddExtension = true,
                };
                if (dialog.ShowDialog(this) != true) return false;
                doc.Save(dialog.FileName);
            }
            else
            {
                doc.Save();
            }
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Save failed: {ex.Message}", "JSON Editor",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    // ---- Settings ----

    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    private SettingsWindow? _settingsWindow;

    private void OpenSettings()
    {
        // Reuse an already-open settings window instead of stacking duplicates.
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(ApplyFontSize) { Owner = this };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    /// <summary>Applies the UI font size to the tree and text views.</summary>
    private void ApplyFontSize(double size)
    {
        JsonTree.FontSize = size;
        TextEditor.FontSize = size;
    }

    // ---- Theme toggle ----

    private void ToggleTheme() =>
        App.ApplyTheme(ThemeNames.IsLight(App.CurrentSettings.Theme) ? ThemeNames.Dark : ThemeNames.Light);

    private void OnThemeToggleClick(object sender, RoutedEventArgs e) => ToggleTheme();

    private void UpdateThemeButton()
    {
        ThemeToggleBtn.Content = ThemeNames.IsLight(App.CurrentSettings.Theme) ? "🌙 Dark" : "☀ Light";
    }

    // ---- Exit ----

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    // ---- Document: open / save ----

    // Large-file policy: above LargeFileBytes the text view loads on demand and a
    // warning is shown; above MaxOpenBytes the file is refused outright.
    private const long LargeFileBytes = 5L * 1024 * 1024;
    private const long MaxOpenBytes = 50L * 1024 * 1024;

    private bool _loading;      // one open at a time
    private long _docSizeBytes; // size of the currently open file
    private bool _textLoaded;   // whether the text view holds the current document's text

    private void OnOpenClick(object sender, RoutedEventArgs e) => OpenFile();

    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveFile();

    private void OnSaveAsClick(object sender, RoutedEventArgs e) => SaveFileAs();

    private static readonly string[] JsonFilter =
        ["JSON files (*.json;*.jsonc)|*.json;*.jsonc|All files (*.*)|*.*"];

    private void OpenFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open JSON file",
            Filter = JsonFilter[0],
            CheckFileExists = true,
        };
        if (_document?.FilePath is { } current)
            dialog.InitialDirectory = Path.GetDirectoryName(current);
        if (dialog.ShowDialog(this) == true)
            _ = OpenPathAsync(dialog.FileName);
    }

    // ---- Recent files ----

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = RecentBtn, Placement = PlacementMode.Bottom };
        var files = App.CurrentSettings.RecentFiles;

        if (files.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(no recent files)", IsEnabled = false });
        }
        foreach (var path in files)
        {
            var exists = File.Exists(path);
            var item = new MenuItem
            {
                Header = exists ? Path.GetFileName(path) : Path.GetFileName(path) + " (missing)",
                Tag = path,
                IsEnabled = exists,
                ToolTip = path,
            };
            item.Click += OnRecentFileClick;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnRecentFileClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Tag is string path)
            _ = OpenPathAsync(path);
    }

    // ---- Drag & drop ----

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
            return;

        var path = files[0];
        if (File.Exists(path))
            _ = OpenPathAsync(path);
        else
            SetStatus($"Not a file: {path}", "DangerBrush");
    }

    /// <summary>
    /// Loads a file from disk off the UI thread and refreshes the tree/status. Never throws.
    /// Large files are refused above <see cref="MaxOpenBytes"/>; above
    /// <see cref="LargeFileBytes"/> the text view loads lazily and a warning is shown.
    /// </summary>
    private async Task OpenPathAsync(string path)
    {
        if (_loading) return; // one open at a time
        _loading = true;
        try
        {
            long size;
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception ex)
            {
                SetStatus($"Could not open {path}: {ex.Message}", "DangerBrush");
                return;
            }

            if (size > MaxOpenBytes)
            {
                SetStatus($"File too large to open: {FormatSize(size)} (limit {FormatSize(MaxOpenBytes)})", "DangerBrush");
                return;
            }

            SetStatus($"Loading {Path.GetFileName(path)} ({FormatSize(size)})…", "SubtleForegroundBrush");

            // Read + parse + tree build happen off the UI thread; the await resumes here.
            var doc = await Task.Run(() => JsonFileDocument.Load(path));

            _document = doc;
            doc.Changed += OnDocumentChanged;
            _docSizeBytes = size;

            // Remember in recents (capped at 10, de-duplicated, most recent first).
            var recents = App.CurrentSettings.RecentFiles;
            recents.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            recents.Insert(0, path);
            if (recents.Count > 10)
                recents.RemoveRange(10, recents.Count - 10);

            ResetFindState();
            RenderDocument();

            if (size > LargeFileBytes)
                SetStatus($"Opened {doc.DisplayName} ({FormatSize(size)}) — large file: text view loads on demand, edits may be slow", "AccentBrush");
            else
            {
                SetStatus(doc.FilePath ?? "(unsaved)", "SubtleForegroundBrush");
                ReportSchemaStatus();
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open {path}: {ex.Message}", "DangerBrush");
        }
        finally
        {
            _loading = false;
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024.0):F1} MB",
    };

    /// <summary>Reports sibling-schema problems in the status bar after a successful open.</summary>
    private void ReportSchemaStatus()
    {
        var doc = _document;
        if (doc?.SchemaFilePath is null) return; // no sibling schema: stay quiet

        var name = Path.GetFileName(doc.SchemaFilePath);
        if (doc.SchemaError is not null)
        {
            SetStatus($"Schema {name} could not be loaded — {doc.SchemaError}", "DangerBrush");
            return;
        }

        var errors = doc.ValidateSchema();
        if (errors.Count > 0)
            SetStatus($"Schema {name}: {errors.Count} error(s) — {errors[0]}", "DangerBrush");
    }

    private void RenderDocument()
    {
        var doc = _document;
        _selected = null;
        EditorPanel.Visibility = Visibility.Collapsed;

        if (doc is null)
        {
            JsonTree.ItemsSource = null;
            EmptyHint.Visibility = Visibility.Visible;
            EmptyHint.Text = "No file open — use Open… (Ctrl+O)";
            Title = "JSON Editor";
            SetStatus("No file open", "SubtleForegroundBrush");
            UpdateCommandStates();
            return;
        }

        JsonTree.ItemsSource = doc.IsParsable ? new List<JsonEditNode> { doc.Root } : null;

        if (doc.IsParsable)
        {
            EmptyHint.Visibility = Visibility.Collapsed;
        }
        else
        {
            EmptyHint.Visibility = Visibility.Visible;
            EmptyHint.Text = "Invalid JSON — " + doc.ParseError;
            SetStatus(doc.ParseError!, "DangerBrush");
        }

        UpdateTitle();
        if (doc.IsParsable)
            SetStatus(doc.FilePath ?? "(unsaved)", "SubtleForegroundBrush");

        // Text view: populate now if it's the visible tab; otherwise leave it
        // empty and fill it lazily on first switch (large files would stall the open).
        _textLoaded = false;
        if (ViewTabs.SelectedIndex == 1 && doc.IsParsable)
            LoadTextIntoEditor();

        UpdateCommandStates();
    }

    private void UpdateTitle()
    {
        var doc = _document;
        Title = doc is null
            ? "JSON Editor"
            : $"{doc.DisplayName}{(doc.IsDirty ? " *" : "")} — JSON Editor";
    }

    private void UpdateCommandStates()
    {
        var doc = _document;
        var parsable = doc?.IsParsable == true;
        SaveBtn.IsEnabled = parsable && doc!.FilePath is not null;
        SaveAsBtn.IsEnabled = parsable;
        FindBtn.IsEnabled = parsable;
        ReformatBtn.IsEnabled = parsable;
        MinifyBtn.IsEnabled = parsable;
        UndoBtn.IsEnabled = parsable && doc!.UndoRedo.CanUndo;
        RedoBtn.IsEnabled = parsable && doc!.UndoRedo.CanRedo;
    }

    private void SetStatus(string text, string brushKey)
    {
        StatusText.Text = text;
        StatusText.Foreground = (Brush)FindResource(brushKey);
    }

    private void OnDocumentChanged()
    {
        UpdateTitle();
        UpdateCommandStates();

        var doc = _document;
        if (doc is null) return;

        // A text replacement (text-view commit, reformat, minify, undo of one)
        // rebuilds the node tree with a new Root — rebind the TreeView to it.
        var boundRoot = (JsonTree.ItemsSource as List<JsonEditNode>) is { Count: 1 } existing
            ? existing[0]
            : null;
        if (doc.IsParsable && doc.Root is not null && !ReferenceEquals(boundRoot, doc.Root))
        {
            JsonTree.ItemsSource = new List<JsonEditNode> { doc.Root };
            _selected = null;
            EditorPanel.Visibility = Visibility.Collapsed;
        }

        // Keep the text view current when the change came from elsewhere
        // (tree edit, undo/redo, reformat/minify) — but only if it was ever loaded
        // (large files keep the text view empty until the user opens the tab).
        // While the user is typing in the text view, editor text == document text,
        // so this is a no-op.
        if (_textLoaded && ViewTabs.SelectedIndex == 1 && doc.IsParsable &&
            GetEditorText() != doc.CurrentText)
        {
            LoadTextIntoEditor();
        }

        RefreshStatusAfterEdit();
    }

    /// <summary>Live validation feedback after each edit (tree errors first, then schema).</summary>
    private void RefreshStatusAfterEdit()
    {
        var doc = _document;
        if (doc is null || !doc.IsParsable) return;

        var error = doc.Validate();
        if (error is not null)
        {
            SetStatus(error, "DangerBrush");
            return;
        }

        var schemaErrors = doc.ValidateSchema();
        if (schemaErrors.Count > 0)
            SetStatus($"Schema: {schemaErrors.Count} error(s) — {schemaErrors[0]}", "DangerBrush");
        else
            SetStatus(doc.FilePath ?? "(unsaved)", "SubtleForegroundBrush");
    }

    private void SaveFile()
    {
        if (_document?.FilePath is null)
        {
            SaveFileAs();
            return;
        }
        WriteToFile(_document.FilePath);
    }

    private void SaveFileAs()
    {
        if (_document is null || !_document.IsParsable)
            return;
        var dialog = new SaveFileDialog
        {
            Title = "Save JSON file as",
            Filter = JsonFilter[0],
            FileName = _document.DisplayName,
            DefaultExt = ".json",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) == true)
            WriteToFile(dialog.FileName);
    }

    private void WriteToFile(string path)
    {
        CommitTextEdits(); // flush pending text-view edits before saving
        if (_document is null)
            return;

        var error = _document.Validate();
        if (error is not null)
        {
            SetStatus($"Cannot save — {error}", "DangerBrush");
            return;
        }

        if (!ConfirmSchemaIfIssues()) return;

        try
        {
            _document.Save(path);
            SetStatus($"Saved {path}", "SubtleForegroundBrush");
            UpdateTitle();
            UpdateCommandStates();
        }
        catch (Exception ex)
        {
            SetStatus($"Save failed: {ex.Message}", "DangerBrush");
        }
    }

    /// <summary>
    /// When a sibling schema reports issues, asks the user to confirm saving anyway.
    /// True means proceed; schema problems never hard-block a save.
    /// </summary>
    private bool ConfirmSchemaIfIssues()
    {
        var doc = _document;
        if (doc?.Schema is null) return true;

        var errors = doc.ValidateSchema();
        if (errors.Count == 0) return true;

        var shown = string.Join("\n", errors.Take(5));
        if (errors.Count > 5) shown += $"\n…and {errors.Count - 5} more";
        var result = MessageBox.Show(
            this,
            $"Schema validation found {errors.Count} issue(s):\n\n{shown}\n\nSave anyway?",
            "JSON Editor",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        return result == MessageBoxResult.Yes;
    }

    // ---- Undo / redo ----

    private void OnUndoClick(object sender, RoutedEventArgs e) => Undo();

    private void OnRedoClick(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        CommitTextEdits();
        _document?.Undo();
        RebindEditorAfterStructureChange();
    }

    private void Redo()
    {
        CommitTextEdits();
        _document?.Redo();
        RebindEditorAfterStructureChange();
    }

    /// <summary>After undo/redo the selected node may be gone; rebind from the tree.</summary>
    private void RebindEditorAfterStructureChange()
    {
        var sel = JsonTree.SelectedItem as JsonEditNode;
        BindEditor(sel);
    }

    // ---- Reformat / minify ----

    private void OnReformatClick(object sender, RoutedEventArgs e) =>
        ApplyTransformedText(_document?.Serialize(2));

    private void OnMinifyClick(object sender, RoutedEventArgs e) =>
        ApplyTransformedText(_document?.Serialize(0));

    private void ApplyTransformedText(string? text)
    {
        if (_document is null || !_document.IsParsable || text is null) return;
        _document.ReplaceText(text); // fires Changed → title/status/text view sync
    }

    // ---- Raw text view ----

    private void OnViewTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_document is null || !_document.IsParsable) return;

        if (ViewTabs.SelectedIndex == 1)
        {
            if (!_textLoaded)
                LoadTextIntoEditor(); // large files: populate on first visit to the tab
            TextEditor.Focus();
        }
        else
        {
            CommitTextEdits(); // flush text edits when leaving the text tab
        }
    }

    private void LoadTextIntoEditor()
    {
        if (_document is null) return;
        _textLoaded = true;
        _suppressTextEvents = true;
        try
        {
            // Mutate the existing FlowDocument in place (replacing RichTextBox.Document
            // leaves the UIA text provider stale).
            var doc = TextEditor.Document;
            doc.Blocks.Clear();
            doc.Blocks.Add(new Paragraph(new Run(_document.CurrentText)) { Margin = new Thickness(0) });
        }
        finally
        {
            _suppressTextEvents = false;
        }
        _lastEditorText = _document.CurrentText;
        HighlightTextEditor();
    }

    private string GetEditorText()
    {
        // RichTextBox reports line breaks as \r\n; normalize to match document text.
        var t = new TextRange(TextEditor.Document.ContentStart, TextEditor.Document.ContentEnd)
            .Text.Replace("\r\n", "\n");
        // Reading a single-paragraph FlowDocument via TextRange appends one phantom
        // trailing newline (the paragraph terminator). Strip it so reads are faithful;
        // real content that ends in "\n" comes back as "\n\n" and is restored correctly.
        if (t.EndsWith("\n")) t = t.Substring(0, t.Length - 1);
        return t;
    }

    private void OnTextEditorChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextEvents) return;
        _textTimer.Stop();
        _textTimer.Start();
    }

    private void OnTextTimerTick(object? sender, EventArgs e)
    {
        _textTimer.Stop();
        CommitTextEdits();
        // Only rebuild the coloring for sizes where the rebuild is fast; large
        // files keep their initial coloring rather than freezing on every pause.
        if (_document is { IsParsable: true } && _document.CurrentText.Length <= InteractiveHighlightLimitChars)
            HighlightTextEditor();
    }

    /// <summary>
    /// If the text view differs from the document and parses, commits it (one undo
    /// entry). Invalid intermediate text is left uncommitted with a status hint.
    /// </summary>
    private void CommitTextEdits()
    {
        var doc = _document;
        if (doc is null || !doc.IsParsable || _suppressTextEvents || !_textLoaded) return;

        var text = GetEditorText();
        if (text == _lastEditorText) return;

        if (JsonFileDocument.IsValidJson(text, out var error))
        {
            _lastEditorText = text;
            doc.ReplaceText(text); // fires Changed → tree + title update
            if (text.Length > InteractiveHighlightLimitChars)
                _textLoaded = false; // coloring is stale; refresh on the next tab visit
        }
        else
        {
            SetStatus($"Text not committed — {error}", "DangerBrush");
        }
    }

    // ---- Syntax highlighting for the text view ----

    // Syntax highlighting is skipped above this text size: building one Run per
    // token on megabyte-scale documents is slow and memory-hungry. Plain text instead.
    // Syntax highlighting is skipped above this text size: building one Run per
    // token on very large documents is slow and memory-hungry. Plain text instead.
    // Aligned with LargeFileBytes so "colorful" and "large" describe the same cutoff.
    private const int HighlightLimitChars = 5 * 1024 * 1024;

    // Re-highlighting after each typing pause is only done up to this size; beyond
    // it the per-pause rebuild would freeze the UI, so big files keep their initial
    // coloring until the tab is reopened.
    private const int InteractiveHighlightLimitChars = 1024 * 1024;

    private void HighlightTextEditor()
    {
        var text = GetEditorText();
        var caret = GetCaretOffset();

        var para = new Paragraph { Margin = new Thickness(0) };

        if (text.Length > HighlightLimitChars)
        {
            para.Inlines.Add(new Run(text)); // too large to tokenize; plain text
        }
        else
        {
            var pos = 0;
            foreach (Match m in JsonHighlightRegex.Matches(text))
            {
                if (m.Index > pos)
                    para.Inlines.Add(new Run(text.Substring(pos, m.Index - pos)));
                var run = new Run(m.Value) { Foreground = ColorForToken(text, m) };
                para.Inlines.Add(run);
                pos = m.Index + m.Length;
            }
            if (pos < text.Length)
                para.Inlines.Add(new Run(text.Substring(pos)));
        }

        _suppressTextEvents = true;
        try
        {
            // Mutate in place — replacing RichTextBox.Document leaves UIA stale.
            TextEditor.Document.Blocks.Clear();
            TextEditor.Document.Blocks.Add(para);
        }
        finally
        {
            _suppressTextEvents = false;
        }
        SetCaretOffset(caret);
    }

    private Brush ColorForToken(string text, Match m)
    {
        var token = m.Value;
        if (token[0] == '"')
        {
            // A string followed by a colon is an object key.
            var i = m.Index + m.Length;
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n')) i++;
            if (i < text.Length && text[i] == ':')
                return (Brush)FindResource("JsonKeyBrush");
            return (Brush)FindResource("JsonStringBrush");
        }
        if (token is "true" or "false")
            return (Brush)FindResource("JsonBooleanBrush");
        if (token == "null")
            return (Brush)FindResource("JsonNullBrush");
        if (char.IsDigit(token[0]) || token[0] == '-')
            return (Brush)FindResource("JsonNumberBrush");
        return (Brush)FindResource("SubtleForegroundBrush"); // punctuation
    }

    private int GetCaretOffset()
    {
        try
        {
            return new TextRange(TextEditor.Document.ContentStart, TextEditor.CaretPosition).Text.Length;
        }
        catch (ArgumentOutOfRangeException)
        {
            return 0;
        }
    }

    private void SetCaretOffset(int offset)
    {
        var end = TextEditor.Document.ContentEnd;
        var pos = TextEditor.Document.ContentStart;
        var remaining = offset;
        while (remaining > 0 && pos != null && pos.CompareTo(end) < 0)
        {
            var next = pos.GetNextInsertionPosition(LogicalDirection.Forward);
            if (next == null) break;
            var len = new TextRange(pos, next).Text.Length;
            if (len == 0) { pos = next; continue; }
            if (len <= remaining) { remaining -= len; pos = next; }
            else break;
        }
        if (pos != null)
        {
            try { TextEditor.CaretPosition = pos; }
            catch (ArgumentOutOfRangeException) { /* ignore */ }
        }
    }

    // ---- Find ----

    private void OnFindClick(object sender, RoutedEventArgs e) => ShowFindBar();

    private void ShowFindBar()
    {
        if (_document?.IsParsable != true) return;
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
        if (FindBox.Text.Length > 0)
            RunSearch();
    }

    private void OnFindCloseClick(object sender, RoutedEventArgs e) => HideFindBar();

    private void HideFindBar()
    {
        FindBar.Visibility = Visibility.Collapsed;
        ResetFindState();
    }

    private void ResetFindState()
    {
        _findMatches.Clear();
        _findIndex = -1;
        if (FindStatus is not null) FindStatus.Text = "";
    }

    private void OnFindBoxChanged(object sender, TextChangedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible)
            RunSearch();
    }

    private void OnFindBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { GotoNextMatch(); e.Handled = true; }
        else if (e.Key == Key.Escape) { HideFindBar(); e.Handled = true; }
    }

    private void OnFindNextClick(object sender, RoutedEventArgs e) => GotoNextMatch();

    private void RunSearch()
    {
        _findMatches.Clear();
        _findIndex = -1;

        var query = FindBox.Text;
        if (_document?.IsParsable == true && query.Length > 0)
            CollectMatches(_document.Root, query);

        UpdateFindStatus();
        if (_findMatches.Count > 0)
            GotoMatch(0);
    }

    private void CollectMatches(JsonEditNode node, string query)
    {
        if (node.KeyDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            node.ValueDisplay.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            _findMatches.Add(node);
        }
        foreach (var child in node.Children)
            CollectMatches(child, query);
    }

    private void GotoNextMatch()
    {
        if (_findMatches.Count == 0) return;
        GotoMatch((_findIndex + 1) % _findMatches.Count);
    }

    private void GotoMatch(int index)
    {
        _findIndex = index;
        var node = _findMatches[index];

        ViewTabs.SelectedIndex = 0; // matches are shown in the tree
        ExpandPathTo(node);
        SelectInTree(node);
        UpdateFindStatus();
    }

    private void UpdateFindStatus()
    {
        if (FindBox.Text.Length == 0) { FindStatus.Text = ""; return; }
        FindStatus.Text = _findMatches.Count == 0
            ? "No matches"
            : $"{_findIndex + 1} of {_findMatches.Count}";
    }

    // ---- Tree selection & editor panel ----

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        BindEditor(e.NewValue as JsonEditNode);
    }

    private void BindEditor(JsonEditNode? node)
    {
        _selected = node;
        _suppressEditorEvents = true;
        try
        {
            if (node is null)
            {
                EditorPanel.Visibility = Visibility.Collapsed;
                return;
            }
            EditorPanel.Visibility = Visibility.Visible;

            // Key editor: editable for object members, read-only index for array items, hidden for root.
            var parent = node.Parent;
            KeyBox.Visibility = parent is null ? Visibility.Collapsed : Visibility.Visible;
            KeyBox.IsReadOnly = parent?.Kind != JsonNodeKind.Object;
            KeyBox.Text = parent is null
                ? ""
                : parent.Kind == JsonNodeKind.Array
                    ? $"[{parent.Children.IndexOf(node)}]"
                    : node.Key;

            // Value editor per kind.
            ValueBox.Visibility = node.Kind is JsonNodeKind.String or JsonNodeKind.Number
                ? Visibility.Visible : Visibility.Collapsed;
            BoolBox.Visibility = node.Kind == JsonNodeKind.Boolean
                ? Visibility.Visible : Visibility.Collapsed;
            NullLabel.Visibility = node.Kind == JsonNodeKind.Null
                ? Visibility.Visible : Visibility.Collapsed;
            ContainerLabel.Visibility = node.IsContainer
                ? Visibility.Visible : Visibility.Collapsed;

            if (node.Kind == JsonNodeKind.String || node.Kind == JsonNodeKind.Number)
                ValueBox.Text = node.Kind == JsonNodeKind.String ? node.StringValue : node.NumberText;
            else if (node.Kind == JsonNodeKind.Boolean)
                BoolBox.SelectedIndex = node.BoolValue ? 0 : 1;
            else if (node.IsContainer)
                ContainerLabel.Text = node.ValueDisplay + " — select a child to edit it";

            // Buttons.
            AddBtn.IsEnabled = node.IsContainer;
            DeleteBtn.IsEnabled = parent is not null;
            MoveUpBtn.IsEnabled = parent is not null && parent.Children.IndexOf(node) > 0;
            MoveDownBtn.IsEnabled = parent is not null &&
                parent.Children.IndexOf(node) < parent.Children.Count - 1;
        }
        finally
        {
            _suppressEditorEvents = false;
        }
    }

    // ---- Inline editing ----

    private void OnKeyBoxChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorEvents || _selected is null) return;
        _document?.SetKey(_selected, KeyBox.Text);
    }

    private void OnValueBoxChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorEvents || _selected is null) return;
        _document?.SetValueText(_selected, ValueBox.Text);
    }

    private void OnBoolBoxChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEditorEvents || _selected is null) return;
        _document?.SetBoolValue(_selected, BoolBox.SelectedIndex == 0);
    }

    // ---- Add / delete / move (buttons + context menu + Delete key) ----

    private static JsonEditNode? NodeFrom(object? sender) =>
        (sender as MenuItem)?.DataContext as JsonEditNode;

    private void OnAddChildClick(object sender, RoutedEventArgs e)
    {
        var node = NodeFrom(sender) ?? _selected;
        if (node is null || !node.IsContainer) return;
        var kindName = (string)((MenuItem)sender).Tag;
        var kind = Enum.Parse<JsonNodeKind>(kindName);

        var child = _document?.AddChild(node, kind);
        if (child is null) return;

        // Reveal and select the new node.
        ExpandPathTo(child);
        SelectInTree(child);
    }

    private void OnAddMenuClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null || !_selected.IsContainer) return;

        var menu = new ContextMenu { PlacementTarget = AddBtn, Placement = PlacementMode.Bottom };
        foreach (var kindName in new[] { "String", "Number", "Boolean", "Null", "Object", "Array" })
        {
            var item = new MenuItem { Header = kindName, Tag = kindName };
            item.Click += OnAddChildClick;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var node = NodeFrom(sender) ?? _selected;
        if (node?.Parent is null) return; // never delete the root

        if (_document?.DeleteChild(node) == true)
        {
            BindEditor(node.Parent); // selection moves to the parent
            SelectInTree(node.Parent!);
        }
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => MoveSelected(-1, sender);

    private void OnMoveDownClick(object sender, RoutedEventArgs e) => MoveSelected(+1, sender);

    private void MoveSelected(int offset, object? sender = null)
    {
        var node = NodeFrom(sender) ?? _selected;
        if (node is null) return;
        if (_document?.MoveChild(node, offset) == true)
        {
            BindEditor(node);
            SelectInTree(node);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Delete key removes the selected node — but not while typing in an editor box.
        if (e.Key == Key.Delete && _selected?.Parent is not null &&
            !ValueBox.IsKeyboardFocusWithin && !KeyBox.IsKeyboardFocusWithin)
        {
            OnDeleteClick(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    // ---- Tree helpers ----

    /// <summary>Expands every ancestor of <paramref name="node"/> top-down so it becomes visible.</summary>
    private void ExpandPathTo(JsonEditNode node)
    {
        var path = new List<JsonEditNode>();
        for (var p = node.Parent; p is not null; p = p.Parent)
            path.Insert(0, p);

        foreach (var ancestor in path)
        {
            var container = FindContainer(ancestor);
            if (container is null) break; // parent not realized yet; best effort
            container.IsExpanded = true;
            container.BringIntoView();
        }
    }

    private void SelectInTree(JsonEditNode node)
    {
        var container = FindContainer(node);
        if (container is null) return; // not realized (virtualized/collapsed); best-effort
        container.IsSelected = true;
        container.BringIntoView();
    }

    /// <summary>Finds the realized TreeViewItem for an item, searching the visual tree.</summary>
    private TreeViewItem? FindContainer(object item) => FindIn(JsonTree, item);

    private static TreeViewItem? FindIn(ItemsControl scope, object item)
    {
        if (scope.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem tvi)
            return tvi;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(scope); i++)
        {
            if (VisualTreeHelper.GetChild(scope, i) is ItemsControl ic)
            {
                var found = FindIn(ic, item);
                if (found is not null) return found;
            }
        }
        return null;
    }

    // Minimal ICommand to avoid pulling in a toolkit just for bindings.
    private sealed class RelayCommand(Action<object?> action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action(parameter);
    }
}