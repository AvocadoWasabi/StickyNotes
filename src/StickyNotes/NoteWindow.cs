using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;

namespace StickyNotes;

public sealed partial class NoteWindow : Window
{
    public NotePlacement Placement { get; }
    internal Settings SourceSettings => app.Config.ForVault(Placement.VaultId);
    private readonly TextBlock vaultLabel = new() { Name = "VaultLabel", FontSize = 10, Margin = new Thickness(13, 0, 10, 3), Foreground = Brushes.DimGray, TextTrimming = TextTrimming.CharacterEllipsis };
    internal StackPanel NoteControls { get; } = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 3) };
    internal Grid NoteHeader { get; } = new() { Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(12, 0, 0, 0)), Focusable = true };
    private readonly Border controlsHost = new();
    private readonly Button saveButton;
    private readonly DispatcherTimer statusNoticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private static readonly DependencyPropertyDescriptor StatusText = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
    private readonly TextBlock dragHandle = new() { Text = "⠿", Width = 24, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Padding = new Thickness(0, 5, 0, 0), Cursor = Cursors.SizeAll, ToolTip = L10n.Text("NoteWindow.Text01"), Background = Brushes.Transparent };
    private readonly Dictionary<Button, double> controlWidths = new();
    private bool toolbarMenuOpen, headerHovered;
    internal bool IsSaving { get; private set; }
    internal ContextMenu? ToolbarMenu { get; private set; }
    private readonly App app = App.Current;
    private readonly TextBox editor = new() { AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Cascadia Mono,Consolas"), FontSize = 14, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(8), Visibility = Visibility.Collapsed };
    private readonly CalendarCompletion calendarCompletion;
    private readonly TaskEditorBehavior taskEditor;
    private readonly FlowDocumentScrollViewer preview = new() { IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent };
    private static readonly DependencyPropertyDescriptor PreviewZoom = DependencyPropertyDescriptor.FromProperty(FlowDocumentScrollViewer.ZoomProperty, typeof(FlowDocumentScrollViewer));
    private bool applyingScale;
    private readonly DockPanel reading = new();
    private readonly TextBlock title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 3, 0) };
    private readonly TextBlock status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 6, 12, 8), Foreground = Brushes.DarkSlateGray };
    private readonly TextBlock tags = new() { FontSize = 11, Margin = new Thickness(13, 0, 10, 3), Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel eventsPanel = new() { Margin = new Thickness(10, 0, 10, 0) };
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer geometrySave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer focusLossTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer temporaryFrontTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly Func<MessageBoxResult>? confirmFocusSave;
    private readonly Action<Exception>? reportSaveError;
    private bool decisionInProgress, editorContextMenuOpen;
    private long closeRequested;
    private FileSnapshot? snapshot;
    private string content = "";
    private bool editing, dirty, loading, initialized, busy, closed;
    private int? firstClickCaret;
    private System.Windows.Documents.FlowDocument? firstClickDocument;
    private long? lastCalendarCheck;
    private CalendarQuery? displayedCalendarQuery;
    private CancellationTokenSource? calendarRefreshCancellation;
    private string? activeCommand;
    private readonly DailyNoteDisplay dailyDisplay = new();
    private readonly Func<DateTime> today;
    private DateTime displayedDate;
    private DateTime renderedToday;
    private DailyNoteRetention renderedRetention;
    private readonly TextBlock dailyNotice = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 8, 12, 8), Visibility = Visibility.Collapsed };
    internal static string DailyWaitingMessage => L10n.Text("NoteWindow.Text02");

    public NoteWindow(NotePlacement placement) : this(placement, null, null) { }

    internal NoteWindow(NotePlacement placement, Func<MessageBoxResult>? confirmFocusSave, Action<Exception>? reportSaveError, Func<DateTime>? today = null)
    {
        this.today = today ?? (() => DateTime.Today);
        this.confirmFocusSave = confirmFocusSave; this.reportSaveError = reportSaveError;
        SetResourceReference(IconProperty, "AppIcon");
        Placement = placement;
        UpdateTitle(placement.Daily ? null : placement.Path);
        Width = Math.Clamp(placement.Width, 280, 1800); Height = Math.Clamp(placement.Height, 240, 1500);
        MinWidth = 280; MinHeight = 240;
        Left = placement.Left; Top = placement.Top;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResizeWithGrip;
        ApplyTaskbarDisplay(); Topmost = placement.Pinned;
        temporaryFrontTimer.Tick += (_, _) => EndTemporaryFront();
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0) });
        var outer = new Border { BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, 70, 60, 30)), BorderThickness = new Thickness(1) };
        var dock = new DockPanel(); outer.Child = dock; Content = outer;
        var header = NoteHeader;
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        title.Height = 34;
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(title);
        ConfigureTitleRename();
        Button Control(string label, Action action, double width, string? tooltip = null)
        {
            var button = Ui.Button(label, action, tooltip);
            button.Width = width; button.Height = 28; button.FontSize = 12;
            button.Padding = new Thickness(0); button.Margin = new Thickness(1);
            button.Background = Brushes.Transparent;
            button.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 52, 69));
            button.BorderBrush = Brushes.Transparent;
            NoteControls.Children.Add(button);
            controlWidths[button] = width;
            return button;
        }
        saveButton = Control(L10n.Text("NoteWindow.Text05"), () => { _ = SaveEditorAsync(); }, 42, L10n.Text("NoteWindow.Text06"));
        saveButton.Visibility = Visibility.Collapsed;
        headingFilterButton = Control("", OpenHeadingFilter, 88, L10n.Text("HeadingFilter.Title"));
        headingFilterButton.ClearValue(ContentControl.ContentTemplateProperty);
        var pin = Control(placement.Pinned ? "●" : "○", () => { Placement.Pinned = !Placement.Pinned; EndTemporaryFront(); app.SaveConfig(); }, 26, L10n.Text("NoteWindow.Text10"));
        pin.Click += (_, _) => pin.Content = Placement.Pinned ? "●" : "○";
        Control("…", Menu, 26, L10n.Text("NoteWindow.Text08"));
        var controlsRow = new DockPanel();
        DockPanel.SetDock(dragHandle, Dock.Left); controlsRow.Children.Add(dragHandle); controlsRow.Children.Add(NoteControls);
        controlsHost.Child = controlsRow; header.Children.Add(controlsHost);
        Grid.SetColumn(controlsHost, 1);
        header.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == title || e.OriginalSource == header || e.OriginalSource == dragHandle) { DragMove(); e.Handled = true; } };
        header.MouseEnter += (_, _) => { headerHovered = true; UpdateButtonOverlay(); };
        header.MouseLeave += (_, _) => { headerHovered = false; UpdateButtonOverlay(); };
        header.IsKeyboardFocusWithinChanged += (_, _) => UpdateButtonOverlay();
        ApplyButtonDisplay();
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        DockPanel.SetDock(vaultLabel, Dock.Top); dock.Children.Add(vaultLabel);
        DockPanel.SetDock(tags, Dock.Top); dock.Children.Add(tags);
        tags.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(status, Dock.Bottom); dock.Children.Add(status);
        status.Visibility = Visibility.Collapsed;
        StatusText.AddValueChanged(status, OnStatusTextChanged);
        statusNoticeTimer.Tick += (_, _) => { statusNoticeTimer.Stop(); status.Visibility = Visibility.Collapsed; };
        var grid = new Grid();
        var eventScroll = new ScrollViewer { Content = eventsPanel, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var noticeScroll = new ScrollViewer { Content = dailyNotice, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        noticeScroll.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = dailyNotice });
        DockPanel.SetDock(noticeScroll, Dock.Top); reading.Children.Add(noticeScroll);
        DockPanel.SetDock(eventScroll, Dock.Bottom); reading.Children.Add(eventScroll); reading.Children.Add(preview);
        grid.Children.Add(reading); grid.Children.Add(editor); dock.Children.Add(grid);
        calendarCompletion = new CalendarCompletion(this, editor, this.today);
        taskEditor = new TaskEditorBehavior(this, editor, this.today,
            token => TaskCompletionPolicy.IsEnabledAsync(SourceSettings, app.NoteSources, token));
        preview.MinZoom = NotePlacement.MinContentScale; preview.MaxZoom = NotePlacement.MaxContentScale; preview.ZoomIncrement = 10;
        ApplyContentScale();
        PreviewZoom.AddValueChanged(preview, OnPreviewZoomChanged);
        reading.PreviewMouseWheel += (_, e) =>
        {
            if (HandleScaleWheel(e.Delta, Keyboard.Modifiers)) e.Handled = true;
        };
        // WPF first places its text selection at the hit-tested character, including zoom
        // and scrolling. Observe the bubbling event even when text selection handled it.
        preview.AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && HandleBodyClick(e.ClickCount, e.OriginalSource as DependencyObject, preview.Selection?.Start))
                e.Handled = true;
        }), handledEventsToo: true);
        editor.TextChanged += (_, _) => { if (!loading) { dirty = editor.Text != content; status.Text = L10n.Text("NoteWindow.Text12"); } };
        editor.IsKeyboardFocusWithinChanged += (_, _) => { if (editor.IsKeyboardFocusWithin) focusLossTimer.Stop(); else ScheduleFocusLoss(); };
        Deactivated += (_, _) => ScheduleFocusLoss();
        editor.ContextMenuOpening += (_, _) => { editorContextMenuOpen = true; focusLossTimer.Stop(); };
        editor.ContextMenuClosing += (_, _) => { editorContextMenuOpen = false; ScheduleFocusLoss(); };
        focusLossTimer.Tick += (_, _) =>
        {
            // Let toolbar mouse-up/Click run before deciding whether a blur still needs saving.
            if (Mouse.LeftButton == MouseButtonState.Pressed) return;
            focusLossTimer.Stop();
            if (editorContextMenuOpen || toolbarMenuOpen || (IsActive && editor.IsKeyboardFocusWithin)) return;
            FinishFocusEditing();
        };
        PreviewKeyDown += (_, e) =>
        {
            var editingKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (HandleEditingKey(editingKey, Keyboard.Modifiers)) { e.Handled = true; return; }
            if (e.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None) { NoteHeader.Focus(); e.Handled = true; return; }
            if (HandleScaleKey(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { _ = SaveEditorAsync(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.E) { BeginEdit(); e.Handled = true; }
        };
        Loaded += (_, _) => { MonitorLayout.Restore(this, Placement); initialized = true; Reload(); poll.Start(); QueueGeometry(); };
        LocationChanged += (_, _) => QueueGeometry(); SizeChanged += (_, _) => QueueGeometry();
        geometrySave.Tick += (_, _) => { geometrySave.Stop(); if (initialized && !closed) app.Safe(() => { MonitorLayout.Capture(this, Placement); app.SaveConfig(); }); };
        poll.Tick += async (_, _) => await Tick();
        Closing += OnClosing;
        Closed += OnClosed;
        Background = Ui.Color(placement.Color);
    }

    private void QueueGeometry() { if (initialized) { MonitorLayout.Capture(this, Placement); geometrySave.Stop(); geometrySave.Start(); } }

    internal void ApplyTaskbarDisplay() => ShowInTaskbar = app.Config.ShowInTaskbar || app.TestMode;

    internal void BringToFrontTemporarily()
    {
        if (closed) return;
        temporaryFrontTimer.Stop();
        // Raising every note must not move keyboard focus away from an unsaved editor.
        var activateOnShow = ShowActivated;
        try
        {
            ShowActivated = false;
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Topmost = true;
        }
        finally { ShowActivated = activateOnShow; }
        temporaryFrontTimer.Start();
    }

    private void EndTemporaryFront()
    {
        temporaryFrontTimer.Stop();
        Topmost = Placement.Pinned;
    }

    internal void ApplyButtonDisplay()
    {
        var overlay = app.Config.TitleButtonOverlay;
        headerHovered = NoteHeader.IsMouseOver;
        Grid.SetRow(controlsHost, 0);
        NoteHeader.RowDefinitions[0].MinHeight = 34;
        dragHandle.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
        controlsHost.Margin = new Thickness(0);
        foreach (var (button, width) in controlWidths) button.Width = width;
        if (overlay) controlsHost.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Background)) { Source = this });
        else { controlsHost.ClearValue(Border.BackgroundProperty); controlsHost.Background = Brushes.Transparent; }
        UpdateButtonOverlay();
    }

    private void UpdateButtonOverlay()
    {
        controlsHost.Visibility = !app.Config.TitleButtonOverlay || editing || headerHovered || NoteHeader.IsKeyboardFocusWithin || toolbarMenuOpen
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnStatusTextChanged(object? sender, EventArgs e)
    {
        statusNoticeTimer.Stop();
        status.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible;
        // Only known successful save/read messages expire; errors remain visible.
        if (new[] { "NoteWindow.Text17", "NoteWindow.Text18", "NoteWindow.Text28", "NoteWindow.Text34", "NoteWindow.Text41" }
            .Any(key => status.Text.StartsWith(L10n.Text(key), StringComparison.Ordinal))) statusNoticeTimer.Start();
    }

    private void ApplyContentScale()
    {
        applyingScale = true;
        try
        {
            preview.Zoom = Placement.ContentScale;
            var scale = Placement.ContentScale / 100.0;
            // Zoom the document and the other rendered content, keeping window controls at their normal size.
            eventsPanel.LayoutTransform = new ScaleTransform(scale, scale);
            dailyNotice.LayoutTransform = new ScaleTransform(scale, scale);
        }
        finally { applyingScale = false; }
    }

    private void OnPreviewZoomChanged(object? sender, EventArgs e)
    {
        if (!applyingScale && !closed) app.Safe(() => SetContentScale((int)Math.Round(preview.Zoom)));
    }

    internal void SetContentScale(int value)
    {
        if (closed) return;
        var previous = Placement.ContentScale;
        Placement.ContentScale = value;
        ApplyContentScale();
        if (Placement.ContentScale == previous) return;
        try { app.SaveConfig(); }
        catch { Placement.ContentScale = previous; ApplyContentScale(); throw; }
    }

    internal bool HandleScaleKey(Key key, ModifierKeys modifiers)
    {
        if (editing || (modifiers & ModifierKeys.Control) == 0 || (modifiers & ~(ModifierKeys.Control | ModifierKeys.Shift)) != 0) return false;
        int? next = key switch
        {
            Key.Add or Key.OemPlus => Placement.ContentScale + 10,
            Key.Subtract or Key.OemMinus => Placement.ContentScale - 10,
            Key.D0 or Key.NumPad0 => 100,
            _ => null
        };
        if (next is null) return false;
        app.Safe(() => SetContentScale(next.Value));
        return true;
    }

    internal bool HandleScaleWheel(int delta, ModifierKeys modifiers)
    {
        if (editing || modifiers != ModifierKeys.Control || delta == 0) return false;
        app.Safe(() => SetContentScale(Placement.ContentScale + (delta > 0 ? 10 : -10)));
        return true;
    }

    internal MenuItem ContentScaleMenu()
    {
        var menu = new MenuItem { Header = L10n.Format("NoteWindow.Text13", Placement.ContentScale) };
        void Add(string label, int value, bool enabled = true, bool checkable = false)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled, IsCheckable = checkable, IsChecked = checkable && Placement.ContentScale == value };
            item.Click += (_, _) => app.Safe(() => SetContentScale(value));
            menu.Items.Add(item);
        }
        Add(L10n.Text("NoteWindow.Text14"), Placement.ContentScale + 10, Placement.ContentScale < NotePlacement.MaxContentScale);
        Add(L10n.Text("NoteWindow.Text15"), Placement.ContentScale - 10, Placement.ContentScale > NotePlacement.MinContentScale);
        Add(L10n.Text("NoteWindow.Text16"), 100);
        menu.Items.Add(new Separator());
        foreach (var value in new[] { 50, 75, 100, 125, 150, 175, 200 }) Add($"{value}%", value, checkable: true);
        return menu;
    }

    public Action Relocate(IReadOnlyDictionary<string, string> paths)
    {
        var previousPath = Placement.Path;
        var previousSnapshot = snapshot;
        var nextPath = Placement.Path;
        var nextSnapshot = snapshot;
        if (Placement.Path.Length > 0 && paths.TryGetValue(Path.GetFullPath(Placement.Path), out var path)) nextPath = path;
        // Retain the hash and editor state so unsaved text and conflict detection survive the move.
        if (snapshot is not null && paths.TryGetValue(Path.GetFullPath(snapshot.Path), out var snapshotPath))
            nextSnapshot = snapshot with { Path = snapshotPath };
        Placement.Path = nextPath; snapshot = nextSnapshot;
        UpdateTitle(snapshot?.Path ?? (Placement.Daily ? null : Placement.Path));
        return () =>
        {
            Placement.Path = previousPath; snapshot = previousSnapshot;
            UpdateTitle(snapshot?.Path ?? (Placement.Daily ? null : Placement.Path));
        };
    }

    private string ResolvePath()
    {
        if (!Placement.Daily) return Placement.Path;
        if (NoteSource.UsesCli(SourceSettings))
            return Task.Run(() => ResolveCliPathAsync(app.NoteSources(SourceSettings), CancellationToken.None)).GetAwaiter().GetResult();
        return dailyDisplay.Resolve(SourceSettings.DailyFolder, SourceSettings.DailyPattern, today(), SourceSettings.DailyRetention);
    }

    private void Reload()
    {
        if (IsSaving) return;
        if (app.IsChangingFolder) return;
        if (NoteSource.UsesCli(SourceSettings))
        {
            dirty = false; SetEditing(false);
            _ = ReloadCliNoteAsync(true); return;
        }
        CancelCliRead();
        try
        {
            AcceptSnapshot(app.NoteSources(SourceSettings).Read(ResolvePath()));
        }
        catch (Exception ex) { ShowReadError(ex); }
    }

    private void ShowReadError(Exception error)
    {
        CancelQueryPreviews();
        calendarRefreshCancellation?.Cancel();
        snapshot = null; content = ""; activeCommand = null;
        dirty = false; SetEditing(false);
        preview.Document = new System.Windows.Documents.FlowDocument();
        dailyNotice.Text = Placement.Daily && error is DailyNoteMissingException ? DailyWaitingMessage : "";
        dailyNotice.Visibility = dailyNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        eventsPanel.Children.Clear(); tags.Text = "";
        UpdateTitle(Placement.Daily ? null : Placement.Path);
        status.Text = error.Message;
    }

    private void UpdateTitle(string? path)
    {
        vaultLabel.Text = app.Config.VaultName(Placement.VaultId);
        vaultLabel.ToolTip = vaultLabel.Text;
        vaultLabel.Visibility = Placement.Daily || app.Config.AdditionalVaults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        title.Text = string.IsNullOrEmpty(path)
            ? L10n.Text(Placement.Daily ? "NoteWindow.Text19" : "NoteWindow.Text20")
            : Path.GetFileNameWithoutExtension(path);
        Title = title.Text + (BuildFlavor.TasksPreview ? " — Tasks CLI Preview" : "");
        title.ToolTip = title.Text + "\n" + vaultLabel.Text + (Placement.Heading.Length > 0 ? "\n" + Placement.Heading : "") + "\n" + tags.Text + "\n" + path;
    }

    private void Render()
    {
        if (snapshot is null) return;
        renderedToday = today().Date; renderedRetention = SourceSettings.DailyRetention;
        var yesterday = Placement.Daily && displayedDate < today().Date;
        dailyNotice.Text = yesterday ? L10n.Format("NoteWindow.Text21", displayedDate) +
            (SourceSettings.DailyRetention == DailyNoteRetention.UntilRefresh ? L10n.Text("NoteWindow.Text22") : L10n.Text("NoteWindow.Text23")) : "";
        dailyNotice.Visibility = yesterday ? Visibility.Visible : Visibility.Collapsed;
        var metadata = NoteStore.Metadata(snapshot.Text);
        if (Placement.Heading.Length == 0) Placement.Color = metadata.Color;
        Background = Ui.Color(Placement.Color);
        tags.Text = string.Join("  ", metadata.Tags.Select(x => "#" + x)) + (Placement.Heading.Length == 0 ? "   · " + metadata.Status : "");
        UpdateTitle(snapshot.Path);
        RenderQueryPreviews();
        UpdateHeadingFilterStatus();
        var command = MarkdownView.FindCalendarCommand(content, new HeadingFilter(content, Placement.HeadingFilters).Includes);
        if (activeCommand != command) { calendarRefreshCancellation?.Cancel(); activeCommand = command; eventsPanel.Children.Clear(); displayedCalendarQuery = null; lastCalendarCheck = null; }
    }

    private void BeginEdit()
    {
        if (IsSaving) return;
        focusLossTimer.Stop();
        if (snapshot is null) { Reload(); if (snapshot is null) return; }
        if (!editing)
        {
            loading = true; editor.Text = content; loading = false;
            SetEditing(true);
            var selected = new HeadingFilter(content, Placement.HeadingFilters).Selected.FirstOrDefault();
            if (selected is not null)
            {
                editor.Select(selected.Start, 0);
                editor.UpdateLayout();
                var line = editor.GetLineIndexFromCharacterIndex(selected.Start);
                if (line >= 0) editor.ScrollToLine(line);
            }
        }
        editor.Focus();
        // Focus again after layout so a just-revealed editor can receive keyboard/IME input.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!closed && editing && IsActive) Keyboard.Focus(editor);
        }));
        status.Text = L10n.Text("NoteWindow.Text27");
    }

    internal bool HandleBodyClick(int clickCount, DependencyObject? target, System.Windows.Documents.TextPointer? position)
    {
        if (closed || editing || app.IsChangingFolder || !IsBodyEditTarget(target)) return false;
        var caret = MarkdownSourceMap.Position(position);
        if (clickCount <= 1) { firstClickCaret = caret; firstClickDocument = preview.Document; }
        if (app.Config.DoubleClickToEdit)
        {
            if (clickCount != 2) return false;
            // The second native click selects a whole word. Keep the first click's exact caret.
            if (ReferenceEquals(firstClickDocument, preview.Document)) caret = firstClickCaret ?? caret;
        }
        BeginEdit();
        if (!editing) return false;
        editor.Select(Math.Clamp(caret ?? content.Length, 0, editor.Text.Length), 0);
        editor.UpdateLayout();
        var line = editor.GetLineIndexFromCharacterIndex(editor.CaretIndex);
        if (line >= 0) editor.ScrollToLine(line);
        return true;
    }

    internal bool HandleEditingKey(Key key, ModifierKeys modifiers)
    {
        if (!editing || decisionInProgress || editorContextMenuOpen) return false;
        if (taskEditor.IsComposing) return false;
        if (editor.IsKeyboardFocusWithin && TaskToggleShortcut.Matches(app.Config.TaskToggleShortcut, key, modifiers))
            return taskEditor.ToggleCheckbox();
        if (editor.IsKeyboardFocusWithin && calendarCompletion.HandleKey(key, modifiers)) return true;
        if (editor.IsKeyboardFocusWithin && taskEditor.HandleKey(key, modifiers)) return true;
        // IME-owned keys arrive as ImeProcessed, so only a plain Escape saves.
        if (key != Key.Escape || modifiers != ModifierKeys.None) return false;
        _ = SaveEditorAsync();
        return true;
    }

    private void SetEditing(bool value)
    {
        focusLossTimer.Stop();
        editing = value;
        saveButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        headingFilterButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        UpdateButtonOverlay();
        if (value && headingFilterPopup is not null) headingFilterPopup.IsOpen = false;
        UpdateHeadingFilterStatus();
        firstClickDocument = null; firstClickCaret = null;
        reading.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        editor.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool Save()
    {
        if (IsSaving) return false;
        focusLossTimer.Stop();
        var previousDecision = decisionInProgress;
        decisionInProgress = true;
        try { return SaveCore(); }
        finally { decisionInProgress = previousDecision; }
    }

    internal async Task<bool> SaveEditorAsync()
    {
        if (IsSaving || closed || app.IsChangingFolder) return false;
        if (!NoteSource.UsesCli(SourceSettings) || snapshot is null || !editing || !dirty) return Save();
        focusLossTimer.Stop();
        var previousDecision = decisionInProgress;
        decisionInProgress = true; IsSaving = true;
        editor.IsReadOnly = true; saveButton.IsEnabled = false;
        calendarCompletion.Close(); taskEditor.Update();
        try
        {
            var expected = snapshot;
            EnsureWritableSource();
            var updated = UpdatedContent(editor.Text);
            var source = app.NoteSources(SourceSettings);
            var backup = Path.Combine(App.DataDirectory, "backups");
            CancelCliRead();
            status.Text = L10n.Text("NoteWindow.Saving");
            // Only transport work runs off the dispatcher. Keep the draft and snapshot
            // unchanged until the checked write succeeds; settings/close are guarded.
            var saved = await Task.Run(() => source.Save(expected, updated, backup));
            snapshot = saved;
            content = Placement.Heading.Length > 0 ? SectionEditor.Find(saved.Text, Placement.Heading).Content : NoteStore.Split(saved.Text).Body;
            dirty = false; SetEditing(false); Render();
            status.Text = L10n.Text("NoteWindow.Text28");
            return true;
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            if (reportSaveError is not null) reportSaveError(ex);
            else MessageBox.Show(this, ex.Message, L10n.Text("NoteWindow.Text29"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            editor.IsReadOnly = false; saveButton.IsEnabled = true;
            IsSaving = false; decisionInProgress = previousDecision;
        }
    }

    private bool SaveCore()
    {
        if (snapshot is null) return false;
        if (!editing || !dirty) { SetEditing(false); return true; }
        try
        {
            SaveContent(editor.Text); dirty = false; SetEditing(false);
            Render(); status.Text = L10n.Text("NoteWindow.Text28"); return true;
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            if (reportSaveError is not null) reportSaveError(ex);
            else MessageBox.Show(this, ex.Message, L10n.Text("NoteWindow.Text29"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    internal static bool IsBodyEditTarget(DependencyObject? target)
    {
        for (var current = target; current is not null;)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.Thumb or System.Windows.Documents.Hyperlink) return false;
            current = current is FrameworkContentElement contentElement ? contentElement.Parent
                : current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return target is not null;
    }

    private void ScheduleFocusLoss()
    {
        if (closed || !editing || decisionInProgress || editorContextMenuOpen || toolbarMenuOpen) return;
        focusLossTimer.Stop(); focusLossTimer.Start();
    }

    internal async void FinishFocusEditing()
    {
        focusLossTimer.Stop();
        if (closed || !editing || decisionInProgress || editorContextMenuOpen || toolbarMenuOpen) return;
        decisionInProgress = true;
        try
        {
            if (!dirty) { SetEditing(false); return; }
            var answer = app.Config.AutoSaveOnFocusLoss ? MessageBoxResult.Yes : confirmFocusSave?.Invoke() ?? MessageBox.Show(this,
                L10n.Text("NoteWindow.Text30"),
                L10n.Text("NoteWindow.Text31"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Yes) { if (!await SaveEditorAsync() && IsActive && !toolbarMenuOpen) editor.Focus(); }
            else if (answer == MessageBoxResult.No) Reload();
            else if (IsActive) editor.Focus();
        }
        finally { decisionInProgress = false; }
    }

    private string UpdatedContent(string next)
    {
        if (snapshot is null) throw new InvalidOperationException(L10n.Text("NoteWindow.Text32"));
        string updated;
        if (Placement.Heading.Length > 0) updated = SectionEditor.Replace(snapshot.Text, Placement.Heading, next);
        else
        {
            var split = NoteStore.Split(snapshot.Text);
            var prefix = snapshot.Text[..(snapshot.Text.Length - split.Body.Length)];
            var newline = snapshot.Text.Contains("\r\n") ? "\r\n" : "\n";
            // Keep all unrelated YAML bytes when only editing the body.
            prefix = Regex.Replace(prefix, @"(?m)^updated:[^\r\n]*", m => "updated: " + DateTimeOffset.Now.ToString("o"), RegexOptions.None, TimeSpan.FromSeconds(1));
            updated = prefix + next.Replace("\r\n", "\n").Replace("\n", newline);
        }
        return updated;
    }

    private void SaveContent(string next)
    {
        EnsureWritableSource();
        if (snapshot is null) throw new InvalidOperationException(L10n.Text("NoteWindow.Text32"));
        var updated = UpdatedContent(next);
        if (NoteSource.UsesCli(SourceSettings)) CancelCliRead();
        snapshot = app.NoteSources(SourceSettings).Save(snapshot, updated, Path.Combine(App.DataDirectory, "backups"));
        content = Placement.Heading.Length > 0 ? SectionEditor.Find(snapshot.Text, Placement.Heading).Content : NoteStore.Split(snapshot.Text).Body;
    }

    private void ToggleTask(int line, bool value)
    {
        try
        {
            if (editing) throw new InvalidOperationException(L10n.Text("NoteWindow.Text33"));
            if (snapshot is null) return;
            EnsureWritableSource();
            SaveContent(app.NoteSources(SourceSettings).ToggleTaskContent(snapshot, content, line, value));
            Render(); status.Text = L10n.Text("NoteWindow.Text34");
        }
        catch (Exception ex) { status.Text = ex.Message; Render(); }
    }

    private bool CanMoveCheckedTasks()
    {
        if (IsSaving || closed || app.IsChangingFolder || snapshot is null || (editing && editor.IsReadOnly)) return false;
        // Building the menu must not fail on unusual Markdown; the item is just unavailable.
        try { return TaskReorder.HasCandidates(editing ? editor.Text : content); }
        catch { return false; }
    }

    internal void MoveCheckedTasksToEnd()
    {
        if (IsSaving || closed || app.IsChangingFolder) return;
        // While editing, only the draft changes (one undo step); the usual save writes it.
        if (editing)
        {
            if (taskEditor.MoveCheckedToEnd() is { } moved) status.Text = L10n.Text(moved ? "TaskReorder.Done" : "TaskReorder.None");
            return;
        }
        if (snapshot is null) return;
        if (TaskReorder.MoveCheckedToEnd(content) is not { } edit) { status.Text = L10n.Text("TaskReorder.None"); return; }
        EnsureWritableSource();
        SaveContent(content[..edit.Start] + edit.Text + content[(edit.Start + edit.Length)..]);
        Render(); status.Text = L10n.Text("TaskReorder.Done");
    }

    private void ReloadAsked()
    {
        if (IsSaving) return;
        focusLossTimer.Stop();
        decisionInProgress = true;
        try
        {
            if (dirty && MessageBox.Show(this, L10n.Text("NoteWindow.Text35"), L10n.Text("NoteWindow.Text36"), MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            dailyDisplay.Refresh(today());
            ResetQueryRefresh();
            Reload();
        }
        finally { decisionInProgress = false; }
    }

    private async Task Tick()
    {
        if (IsSaving) return;
        if (app.IsChangingFolder) return;
        if (closed) return;
        try
        {
            if (NoteSource.UsesCli(SourceSettings))
            {
                await ReloadCliNoteAsync(false);
                if (!editing && snapshot is not null && cliNoteError is null)
                {
                    await RefreshQueryPreviews();
                    if (lastCalendarCheck is null || Environment.TickCount64 - lastCalendarCheck.Value >= 60_000) await RefreshCalendar();
                }
                return;
            }
            CancelCliRead();
            var path = ResolvePath();
            if (!dirty && !editing)
            {
                if (!File.Exists(path) || snapshot is null || snapshot.Path != path || NoteStore.Read(path).Hash != snapshot.Hash ||
                    (Placement.Daily && (renderedToday != today().Date || renderedRetention != SourceSettings.DailyRetention))) Reload();
            }
            else if (snapshot is not null && (snapshot.Path != path || NoteStore.Read(snapshot.Path).Hash != snapshot.Hash))
                status.Text = L10n.Text("NoteWindow.Text37");
            // A monotonic interval keeps refreshing even when the PC clock is moved backwards.
            if (!editing && snapshot is not null &&
                (lastCalendarCheck is null || Environment.TickCount64 - lastCalendarCheck.Value >= 60_000)) await RefreshCalendar();
            if (!editing && snapshot is not null) await RefreshQueryPreviews();
        }
        catch (Exception ex)
        {
            if (!dirty && !editing) ShowReadError(ex);
            else status.Text = ex.Message;
        }
    }

    private async Task RefreshCalendar()
    {
        if (closed || busy || string.IsNullOrWhiteSpace(activeCommand)) return;
        busy = true; lastCalendarCheck = Environment.TickCount64;
        var command = activeCommand; var calendarId = app.Config.CalendarId;
        using var cancellation = new CancellationTokenSource();
        calendarRefreshCancellation = cancellation;
        try
        {
            var query = CalendarQuery.Parse(command, today());
            // Do not retain yesterday's events if today's request fails or is still loading.
            if (displayedCalendarQuery != query) { eventsPanel.Children.Clear(); displayedCalendarQuery = null; }
            app.Calendar.Configure(app.Config.GoogleCredentialsFile);
            bool Current()
            {
                if (closed || cancellation.IsCancellationRequested || activeCommand != command) return false;
                if (calendarId == app.Config.CalendarId && (query.Until is null || query == CalendarQuery.Parse(command, today()))) return true;
                eventsPanel.Children.Clear(); displayedCalendarQuery = null; lastCalendarCheck = null;
                return false;
            }
            List<CalendarEvent> items = [];
            string? calendarError = null;
            try { items = await app.Calendar.SearchAsync(calendarId, query, cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            catch (Exception ex) { calendarError = ex.Message; }
            if (!Current()) return;
            eventsPanel.Children.Clear();
            displayedCalendarQuery = query;
            eventsPanel.Children.Add(new TextBlock { Text = calendarError is null ? L10n.Format("NoteWindow.Text38", items.Count) : "Calendar: " + calendarError,
                TextWrapping = TextWrapping.Wrap, FontSize = 11, FontWeight = FontWeights.Bold });
            foreach (var item in items)
            {
                var captured = item;
                var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Content = new TextBlock { Text = $"{item.Start}\n{item.Summary}", TextWrapping = TextWrapping.Wrap }, ToolTip = L10n.Text("NoteWindow.Text39") };
                button.Click += async (_, _) => await EditEvent(calendarId, captured);
                eventsPanel.Children.Add(button);
            }
            if (items.Count == 0 && calendarError is null) eventsPanel.Children.Add(new TextBlock { Text = L10n.Text("NoteWindow.Text40") });
            var taskPanel = new StackPanel { Name = "GoogleTasksResults", Margin = new Thickness(0, 8, 0, 0) };
            taskPanel.Children.Add(new TextBlock { Text = L10n.Text("GoogleTasks.Loading") });
            eventsPanel.Children.Add(taskPanel);
            string? tasksError = null;
            try
            {
                var tasks = await app.Calendar.SearchTasksAsync(query, cancellation.Token);
                if (!Current()) return;
                taskPanel.Children.Clear();
                taskPanel.Children.Add(new TextBlock { Text = L10n.Format("GoogleTasks.Count", tasks.Items.Count), FontSize = 11, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
                foreach (var task in tasks.Items)
                    taskPanel.Children.Add(new TextBlock { Text = L10n.Format("GoogleTasks.Item", task.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), task.ListTitle, task.Title),
                        TextWrapping = TextWrapping.Wrap, ToolTip = task.Notes, Margin = new Thickness(0, 4, 0, 4) });
                if (tasks.Items.Count == 0 && !tasks.Truncated) taskPanel.Children.Add(new TextBlock { Text = L10n.Text("GoogleTasks.Empty"), TextWrapping = TextWrapping.Wrap });
                if (tasks.Truncated) taskPanel.Children.Add(new TextBlock { Text = L10n.Text("GoogleTasks.Truncated"), TextWrapping = TextWrapping.Wrap });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!Current()) return;
                tasksError = ex.Message;
                taskPanel.Children.Clear();
                taskPanel.Children.Add(new TextBlock { Text = "Google Tasks: " + tasksError, TextWrapping = TextWrapping.Wrap });
            }
            status.Text = calendarError is not null || tasksError is not null ? L10n.Text("GoogleTasks.Partial") :
                L10n.Text("NoteWindow.Text41") + DateTime.Now.ToString("HH:mm");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { status.Text = "Calendar: " + ex.Message; }
        finally { calendarRefreshCancellation = null; busy = false; }
    }

    private async Task EditEvent(string calendarId, CalendarEvent item)
    {
        var values = Ui.Prompt(L10n.Text("NoteWindow.Text42"), [new("summary", L10n.Text("NoteWindow.Text43"), item.Summary), new("description", L10n.Text("NoteWindow.Text44"), item.Description, true)], this);
        if (values is null || (values["summary"] == item.Summary && values["description"] == item.Description)) return;
        var confirm = L10n.Format("NoteWindow.Text45", item.Start, item.Summary, values["summary"], item.Description, values["description"]);
        if (MessageBox.Show(this, confirm, L10n.Text("NoteWindow.Text46"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { await app.Calendar.UpdateAsync(calendarId, item, values["summary"], values["description"]); status.Text = L10n.Text("NoteWindow.Text47"); await RefreshCalendar(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, L10n.Text("NoteWindow.Text48"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Menu()
    {
        if (toolbarMenuOpen) return;
        var menu = new ContextMenu();
        ToolbarMenu = menu;
        focusLossTimer.Stop();
        toolbarMenuOpen = true; UpdateButtonOverlay();
        menu.Closed += (_, _) => { toolbarMenuOpen = false; ToolbarMenu = null; UpdateButtonOverlay(); ScheduleFocusLoss(); };
        MenuItem Add(string label, Action action, ItemsControl? parent = null)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, e) => { e.Handled = true; app.Safe(action); };
            (parent ?? menu).Items.Add(item);
            return item;
        }
        MenuItem Group(string key)
        {
            var item = new MenuItem { Header = L10n.Text(key) };
            menu.Items.Add(item);
            return item;
        }
        Add(L10n.Text("NoteWindow.Text03"), BeginEdit);
        Add(L10n.Text("NoteWindow.Text07"), ReloadAsked);
        menu.Items.Add(RenameMenuItem());
        Add(L10n.Text("NoteWindow.Text52"), () => Process.Start(new ProcessStartInfo(ResolvePath()) { UseShellExecute = true }));
        Add(L10n.Text("TaskReorder.Menu"), MoveCheckedTasksToEnd).IsEnabled = CanMoveCheckedTasks();
        menu.Items.Add(new Separator());
        var display = Group("NoteMenu.Display");
        var details = Add(L10n.Text("NoteWindow.Details"), () => tags.Visibility = tags.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible, display);
        details.IsCheckable = true; details.IsChecked = tags.Visibility == Visibility.Visible;
        display.Items.Add(ContentScaleMenu());
        display.Items.Add(new Separator());
        Add(L10n.Text("NoteWindow.Text49"), EditMetadata, display);
        var updates = Group("NoteMenu.Refresh");
        if (SourceSettings.ObsidianTasksEnabled) Add(L10n.Text("QueryPreview.Refresh"), () => { ResetQueryRefresh(); _ = RefreshQueryPreviews(); }, updates);
        Add(L10n.Text("NoteWindow.Text51"), () => { _ = RefreshCalendar(); }, updates);
        menu.Items.Add(new Separator());
        var opening = Group("NoteMenu.Open");
        Add(L10n.Text("NoteWindow.Text09"), app.NewNote, opening);
        Add(L10n.Text("NoteWindow.Text55"), app.LinkDaily, opening);
        Add(L10n.Text("NoteWindow.Text54"), app.LinkSection, opening);
        Add(L10n.Text("NoteWindow.Text53"), app.OpenNote, opening);
        opening.Items.Add(new Separator());
        Add(L10n.Text("AppCommands.RestoreClosed"), app.RestoreRecentlyClosedNotes, opening);
        Add(L10n.Text("NoteBrowser.Title"), () => app.BrowseNotes(Placement.VaultId));
        Add(L10n.Text("NoteWindow.Text50"), app.BringNotesToFrontTemporarily).InputGestureText = TemporaryFrontHotkey.Gesture;
        menu.Items.Add(new Separator());
        Add(L10n.Text("NoteWindow.Text56"), () => new SettingsWindow().ShowDialog());
        Add(L10n.Text("NoteWindow.Text11"), Close);
        menu.Items.Add(new Separator());
        Add(L10n.Text("NoteWindow.Text57"), app.Quit);
        menu.IsOpen = true;
    }

    private void EditMetadata()
    {
        if (Placement.Heading.Length > 0) { MessageBox.Show(this, L10n.Text("NoteWindow.Text58")); return; }
        if (snapshot is null || !Save()) return;
        var original = NoteStore.Metadata(snapshot.Text);
        var values = Ui.Prompt(L10n.Text("NoteWindow.Text59"), [new("title", L10n.Text("NoteWindow.Text60"), original.Title), new("tags", L10n.Text("NoteWindow.Text61"), string.Join(" ", original.Tags)), new("status", L10n.Text("NoteWindow.Text62"), original.Status), new("color", L10n.Text("NoteWindow.Text63"), original.Color)], this);
        if (values is null) return;
        EnsureWritableSource();
        var list = values["tags"].Split([' ', ',', '、', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimStart('#')).Distinct().ToArray();
        if (list.Any(t => !Regex.IsMatch(t, @"^[\p{L}\p{N}_/-]+$") || t.All(char.IsDigit))) throw new InvalidOperationException(L10n.Text("NoteWindow.Text64"));
        if (NoteSource.UsesCli(SourceSettings)) CancelCliRead();
        snapshot = app.NoteSources(SourceSettings).Save(snapshot, NoteStore.WithMetadata(snapshot.Text, new(values["title"], list, values["status"], values["color"])), Path.Combine(App.DataDirectory, "backups"));
        Reload(); app.SaveConfig();
    }

    public bool CanClose()
    {
        if (app.IsChangingFolder) return false;
        if (decisionInProgress) return false;
        focusLossTimer.Stop();
        decisionInProgress = true;
        try
        {
            if (!dirty) return true;
            return MessageBox.Show(this, L10n.Text("NoteWindow.Text65"), title.Text, MessageBoxButton.YesNoCancel) switch
            {
                MessageBoxResult.Yes => Save(), MessageBoxResult.No => true, _ => false
            };
        }
        finally { decisionInProgress = false; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        closeRequested = app.CloseClock();
        if (!deleted && !app.Exiting && !CanClose()) { e.Cancel = true; return; }
        if (initialized) MonitorLayout.Capture(this, Placement);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        closed = true; poll.Stop(); geometrySave.Stop(); focusLossTimer.Stop(); temporaryFrontTimer.Stop();
        statusNoticeTimer.Stop(); StatusText.RemoveValueChanged(status, OnStatusTextChanged);
        if (headingFilterPopup is not null) headingFilterPopup.IsOpen = false;
        calendarRefreshCancellation?.Cancel();
        PreviewZoom.RemoveValueChanged(preview, OnPreviewZoomChanged);
        CancelQueryPreviews();
        CancelCliRead();
        app.NoteClosed(this, closeRequested);
    }
}
