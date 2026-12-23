using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.UI.Controls;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.Views;

public partial class MainWindow : Window, IMainWindowView
{
    private static readonly string[] VideoPatterns =
        ["*.mp4", "*.mov", "*.m4v", "*.mkv", "*.webm", "*.avi", "*.mts", "*.m2ts", "*.ts", "*.mpg", "*.mpeg", "*.wmv", "*.flv", "*.3gp", "*.mxf", "*.ogv"];

    private static readonly string[] AudioPatterns =
        ["*.mp3", "*.m4a", "*.aac", "*.wav", "*.aif", "*.aiff", "*.flac", "*.ogg", "*.oga", "*.opus", "*.wma", "*.mka", "*.ac3", "*.eac3", "*.dts", "*.caf"];

    // An audio file pressed in the Audio tab, and whether it is being dragged towards the timeline.
    private Point _audioPressPoint;
    private static readonly Cursor DropCursor = new(StandardCursorType.DragCopy);
    private static readonly Cursor NoDropCursor = new(StandardCursorType.No);

    private bool _closeConfirmed;

    // Keys consumed as shortcuts on key-down; their key-up is swallowed too, so a focused button or
    // checkbox doesn't also react to it (Space would otherwise start playback and click "pause" on release).
    private readonly HashSet<Key> _shortcutKeysDown = [];

    // Compact mode: height of the panel row without the preview, and the sizes to restore afterwards.
    private const double CompactTopHeight = 330;
    private const double NormalMinHeight = 640;
    private const double CompactMinHeight = 470;
    private double? _expandedHeight;
    private GridLength _expandedLeftWidth = new(300);
    private NativeMenuItem? _compactMenuItem;

    public MainWindow() : this(new MainWindowViewModel(AppServices.Instance))
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        viewModel.View = this;
        BuildMenu();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ViewModel.Timeline.ShowAudioDrop(null));
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
        AudioOffsetBox.AddHandler(KeyDownEvent, OnAudioOffsetKeyDown, RoutingStrategies.Tunnel);
        CropOverlay.Committed += crop => ViewModel.Preview.CommitCrop(crop);
        // A picked shape leaves the field, so Enter, Escape and C act on the crop again.
        CropAspectBox.DropDownClosed += (_, _) => TimelineView.Focus();
        Deactivated += (_, _) => _shortcutKeysDown.Clear();
        Closing += OnClosing;
        viewModel.Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewViewModel.IsCompact))
                ApplyCompact(viewModel.Preview.IsCompact);
        };
        Closed += (_, _) => ViewModel.Dispose();
        // In a narrow window the time labels, then Snap to keyframes, give way so the buttons don't overlap.
        RowOverflowHider.Attach(TransportBar, PositionLabel);
        RowOverflowHider.Attach(TimelineBar, DurationLabel, CompactPositionLabel, SnapCheckBox);
        // A tiling window manager (Hyprland, Sway…) may give the window less than MinWidth, but Avalonia still lays the
        // content out at MinWidth, cutting off its right side. So the minimum follows the width the window really got.
        var normalMinWidth = MinWidth;
        Resized += (_, e) => MinWidth = Math.Min(normalMinWidth, e.ClientSize.Width);
    }

    public MainWindowViewModel ViewModel { get; }

    private static KeyModifiers Cmd => EditMenu.CommandModifier;

    // ---- Menu -------------------------------------------------------------------------------------

    private void BuildMenu()
    {
        var vm = ViewModel;
        NativeMenuItem Item(string header, System.Windows.Input.ICommand command, Key? key = null, KeyModifiers modifiers = KeyModifiers.None)
        {
            var item = new NativeMenuItem(header) { Command = command };
            if (key is { } k)
                item.Gesture = new KeyGesture(k, modifiers);
            return item;
        }

        var recent = new NativeMenu();
        var recentItem = new NativeMenuItem("Open Recent") { Menu = recent };
        void FillRecent()
        {
            recent.Items.Clear();
            foreach (var path in AppServices.Instance.Settings.Current.RecentProjects.Where(File.Exists))
            {
                var p = path;
                var item = new NativeMenuItem(Path.GetFileName(p)) { ToolTip = p };
                item.Click += async (_, _) => await WindowManager.Instance.OpenProjectAsync(p, this);
                recent.Items.Add(item);
            }
            if (recent.Items.Count == 0)
                recent.Items.Add(new NativeMenuItem("No recent projects") { IsEnabled = false });
        }
        FillRecent();
        // The settings outlive this window: unsubscribe when it closes, or closed windows stay alive.
        EventHandler recentChanged = (_, _) => FillRecent();
        AppServices.Instance.Settings.Changed += recentChanged;
        Closed += (_, _) => AppServices.Instance.Settings.Changed -= recentChanged;

        var file = new NativeMenu
        {
            Item("New Window", vm.NewWindowCommand, Key.N, Cmd),
            Item("Open Project…", vm.OpenCommand, Key.O, Cmd),
            recentItem,
            new NativeMenuItemSeparator(),
            Item("Add Videos…", vm.AddMediaCommand, Key.I, Cmd),
            Item("Add Audio…", vm.AddAudioCommand, Key.I, Cmd | KeyModifiers.Shift),
            new NativeMenuItemSeparator(),
            Item("Save Project", vm.SaveCommand, Key.S, Cmd),
            Item("Save Project As…", vm.SaveAsCommand, Key.S, Cmd | KeyModifiers.Shift),
            new NativeMenuItemSeparator(),
            Item("Export", vm.Export.ExportCommand, Key.E, Cmd),
            Item("Pause Export", vm.Export.PauseExportCommand),
            Item("Resume Export", vm.Export.ResumeExportCommand),
            Item("Cancel Export", vm.Export.CancelExportCommand),
        };
        var closeItem = new NativeMenuItem("Close Window") { Gesture = new KeyGesture(Key.W, Cmd), Command = new RelayCommand(Close) };
        file.Items.Add(new NativeMenuItemSeparator());
        file.Items.Add(closeItem);
        if (!Platform.Current.HasGlobalAppMenu)
        {
            var settings = new NativeMenuItem("Settings…");
            settings.Click += (_, _) => ShowSettings();
            file.Items.Add(settings);
        }

        // Undo/Redo/Select All act on the focused text field, otherwise on the timeline.
        var edit = EditMenu.Create(this,
            undo: () => vm.UndoCommand.Execute(null),
            redo: () => vm.RedoCommand.Execute(null),
            selectAll: () => vm.SelectAllCommand.Execute(null));
        foreach (var item in new NativeMenuItemBase[]
        {
            new NativeMenuItemSeparator(),
            Item("Split at Playhead", vm.SplitCommand),
            Item("Delete Selected Clips", vm.DeleteSelectionCommand),
            new NativeMenuItemSeparator(),
            Item("Audio 10 ms Earlier", vm.NudgeAudioEarlierCommand),
            Item("Audio 10 ms Later", vm.NudgeAudioLaterCommand),
            Item("Audio 1 Frame Earlier", vm.NudgeAudioFrameEarlierCommand),
            Item("Audio 1 Frame Later", vm.NudgeAudioFrameLaterCommand),
            Item("Reset Audio Offset", vm.ResetAudioOffsetCommand),
            Item("Use Original Audio", vm.RestoreOriginalAudioCommand),
            new NativeMenuItemSeparator(),
            Item("Crop Picture", vm.Preview.ToggleCropCommand),
            Item("Reset Crop", vm.Preview.ResetCropCommand),
        })
            edit.Items.Add(item);

        _compactMenuItem = Item("Compact Mode",vm.Preview.ToggleCompactCommand, Key.C, Cmd | KeyModifiers.Shift);
        _compactMenuItem.ToggleType = MenuItemToggleType.CheckBox;
        var view = new NativeMenu
        {
            _compactMenuItem,
            new NativeMenuItemSeparator(),
            Item("Play / Pause", vm.Preview.PlayPauseCommand),
            Item("Zoom In", vm.ZoomInCommand, Key.OemPlus, Cmd),
            Item("Zoom Out", vm.ZoomOutCommand, Key.OemMinus, Cmd),
            Item("Fit Timeline", vm.ZoomFitCommand, Key.D0, Cmd),
        };

        var presets = new NativeMenu
        {
            Item("Edit Presets…", vm.ShowPresetsCommand),
        };

        var bar = new NativeMenu
        {
            new NativeMenuItem("File") { Menu = file },
            new NativeMenuItem("Edit") { Menu = edit },
            new NativeMenuItem("View") { Menu = view },
            new NativeMenuItem("Presets") { Menu = presets },
        };
        // macOS has these in the app menu (App.axaml); elsewhere they go in Help, the last menu.
        if (!Platform.Current.HasGlobalAppMenu)
            bar.Items.Add(new NativeMenuItem("Help") { Menu = BuildHelpMenu() });
        NativeMenu.SetMenu(this, bar);
        EditMenu.BindShortcuts(this);
    }

    private NativeMenu BuildHelpMenu()
    {
        var updates = new NativeMenuItem(App.CheckForUpdatesHeader);
        updates.Click += (_, _) => App.CheckForUpdates(owner: this);
        App.ShowUpdateBusy(updates);
        // The updater outlives this window: unsubscribe when it closes, or closed windows stay alive.
        Action busyChanged = () => App.ShowUpdateBusy(updates);
        Updater.Instance.BusyChanged += busyChanged;
        Closed += (_, _) => Updater.Instance.BusyChanged -= busyChanged;

        var about = new NativeMenuItem("About Mane FFmpeg");
        about.Click += (_, _) => App.ShowAbout(this);
        return new NativeMenu { updates, new NativeMenuItemSeparator(), about };
    }

    // ---- Keyboard ---------------------------------------------------------------------------------

    private static bool IsInDropdown(object? element) =>
        (element as ILogical)?.FindLogicalAncestorOfType<ComboBox>(includeSelf: true) is not null;

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // A question shown inside the window waits for its answer; nothing behind it reacts.
        if (InWindowQuestion.IsOpenOver(this))
            return;
        // Single-key shortcuts must not fire while typing, or while picking from an open dropdown (its items have the focus).
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is TextBox or NumericUpDown || IsInDropdown(focused) || IsInDropdown(e.Source))
            return;
        if ((e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
            return;
        // Holding a toggle key auto-repeats key-down; only the first press counts.
        if (e.Key is Key.Space or Key.K && _shortcutKeysDown.Contains(e.Key))
        {
            e.Handled = true;
            return;
        }
        var vm = ViewModel;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        var handled = true;
        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                vm.Preview.PlayPauseCommand.Execute(null);
                break;
            case Key.Left when alt:
                if (shift)
                    vm.NudgeAudioFrameEarlierCommand.Execute(null);
                else
                    vm.NudgeAudioEarlierCommand.Execute(null);
                break;
            case Key.Right when alt:
                if (shift)
                    vm.NudgeAudioFrameLaterCommand.Execute(null);
                else
                    vm.NudgeAudioLaterCommand.Execute(null);
                break;
            case Key.Left:
                if (shift)
                    vm.Preview.JumpBackCommand.Execute(null);
                else
                    vm.Preview.StepBackCommand.Execute(null);
                break;
            case Key.Right:
                if (shift)
                    vm.Preview.JumpForwardCommand.Execute(null);
                else
                    vm.Preview.StepForwardCommand.Execute(null);
                break;
            case Key.J:
                vm.Preview.SkipBackCommand.Execute(null);
                break;
            case Key.L:
                vm.Preview.SkipForwardCommand.Execute(null);
                break;
            case Key.Up:
                vm.Preview.PreviousCutCommand.Execute(null);
                break;
            case Key.Down:
                vm.Preview.NextCutCommand.Execute(null);
                break;
            case Key.Home:
                vm.Preview.GoToStartCommand.Execute(null);
                break;
            case Key.End:
                vm.Preview.GoToEndCommand.Execute(null);
                break;
            case Key.S:
            case Key.B:
                vm.SplitCommand.Execute(null);
                break;
            case Key.Delete:
            case Key.Back:
                vm.DeleteSelectionCommand.Execute(null);
                break;
            case Key.I when vm.Preview.CanMark:
                vm.Preview.SetMarkInCommand.Execute(null);
                break;
            case Key.O when vm.Preview.CanMark:
                vm.Preview.SetMarkOutCommand.Execute(null);
                break;
            case Key.M when vm.IsFramesMode && !shift && !alt:
                vm.ToggleFrameMarkCommand.Execute(null);
                break;
            case Key.C when !shift && !alt:
                vm.Preview.ToggleCropCommand.Execute(null);
                break;
            case Key.Enter when vm.Preview.IsCropping:
                vm.Preview.FinishCropCommand.Execute(null);
                break;
            case Key.Enter when vm.Preview.CanMark:
                vm.Preview.AddMarkedRangeCommand.Execute(null);
                break;
            case Key.Escape:
                if (vm.AudioDrag.IsDragging)
                    CancelAudioDrag();
                else if (vm.Preview.IsCropping)
                    vm.Preview.FinishCropCommand.Execute(null);
                else if (vm.Preview.IsSourceMode)
                    vm.Preview.BackToTimelineCommand.Execute(null);
                else
                    vm.Timeline.ClearSelection();
                break;
            case Key.OemPlus:
            case Key.Add:
                vm.ZoomInCommand.Execute(null);
                break;
            case Key.OemMinus:
            case Key.Subtract:
                vm.ZoomOutCommand.Execute(null);
                break;
            default:
                handled = false;
                break;
        }
        e.Handled = handled;
        if (handled)
            _shortcutKeysDown.Add(e.Key);
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (_shortcutKeysDown.Remove(e.Key))
            e.Handled = true;
    }

    // ---- Audio offset field -----------------------------------------------------------------------

    // Enter applies the typed offset and Escape drops it; either way the field gives up focus,
    // so the single-key shortcuts work again straight away.
    private void OnAudioOffsetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        if (e.Key == Key.Enter)
            ViewModel.AudioOffsetText = AudioOffsetBox.Text ?? "";
        else
            AudioOffsetBox.Text = ViewModel.AudioOffsetText;
        TimelineView.Focus();
        e.Handled = true;
    }

    // The spinner arrows, Up/Down keys and mouse wheel step by 1 ms from what's typed in the field.
    private void OnAudioOffsetSpin(object? sender, SpinEventArgs e)
    {
        ViewModel.AudioOffsetText = AudioOffsetBox.Text ?? "";
        ViewModel.NudgeAudio(TimeSpan.FromMilliseconds(e.Direction == SpinDirection.Increase ? 1 : -1));
    }

    // ---- Drag and drop ----------------------------------------------------------------------------

    private static List<string>? DroppedPaths(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();

    private static bool LooksLikeAudio(string path) =>
        AudioPatterns.Any(p => string.Equals(Path.GetExtension(path), p[1..], StringComparison.OrdinalIgnoreCase));

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // The project waits behind an in-window question (Linux), as it would behind a dialog window.
        if (InWindowQuestion.IsOpenOver(this))
        {
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var paths = DroppedPaths(e);
        e.DragEffects = paths is { Count: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        // Audio files from the file manager over a clip replace its sound when dropped, and over A2 are mixed in: show where.
        var audio = ViewModel.IsTimelineEditable ? paths?.FirstOrDefault(LooksLikeAudio) : null;
        var target = audio is null ? null : DropAt(e.GetPosition(TimelineView));
        ViewModel.Timeline.ShowAudioDrop(audio is null ? null : target switch
        {
            AudioDropPoint.ClipDrop(var clip) => new AudioDropTarget(Path.GetFileName(audio), ViewModel.AudioFileColor(Path.GetFullPath(audio)), clip),
            AudioDropPoint.TrackDrop(var start) => new AudioDropTarget(Path.GetFileName(audio), ViewModel.AudioFileColor(Path.GetFullPath(audio)), null,
                start, ViewModel.TrackLengthOfPath(audio) ?? default),
            _ => null,
        });
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (InWindowQuestion.IsOpenOver(this))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        var paths = DroppedPaths(e);
        ViewModel.Timeline.ShowAudioDrop(null);
        if (paths is not { Count: > 0 })
            return;
        if (!paths.Any(WindowManager.IsProject))
        {
            // Onto the Audio tab: everything with sound becomes an audio file, videos too.
            if (ViewModel.IsAudioTab && IsOver(BinPanel, e.GetPosition(BinPanel)))
            {
                await ViewModel.AddAudioAsync(paths);
                return;
            }
            // Onto a clip: audio files are added and the first replaces that clip's sound; onto A2, it's mixed in there.
            if (DropAt(e.GetPosition(TimelineView)) is { } target && paths.Any(LooksLikeAudio))
            {
                if (target is AudioDropPoint.ClipDrop(var clip))
                    await ViewModel.ReplaceClipAudioFromFilesAsync(paths, clip);
                else if (target is AudioDropPoint.TrackDrop(var start))
                    await ViewModel.AddToTrackFromFilesAsync(paths, start);
                return;
            }
        }
        await WindowManager.Instance.OpenFilesAsync(paths, this);
    }

    private static bool IsOver(Control control, Point p) => p.X >= 0 && p.Y >= 0 && p.X < control.Bounds.Width && p.Y < control.Bounds.Height;

    /// <summary>
    /// Where an audio file dropped at a point of the timeline control goes: the V1 clip under it (V1 or A1 row), or A2 at
    /// the time under it (anywhere on that row; a clip already there refuses it on drop). Null elsewhere.
    /// </summary>
    private AudioDropPoint? DropAt(Point p)
    {
        var vm = ViewModel.Timeline;
        if (vm.Zoom <= 0 || !IsOver(TimelineView, p) || p.X < TimelineLayout.Header)
            return null;
        if (TimelineLayout.InTrackRow(p.Y))
            return AudioDropPoint.OnTrack(TimelineLayout.Time(vm.Zoom, vm.Scroll, p.X));
        return TimelineLayout.HitTest(vm.State, vm.Zoom, vm.Scroll, p.X, p.Y) is { ClipId: { } id, Zone: ViewModels.TimelineZone.Clip or ViewModels.TimelineZone.TrimIn or ViewModels.TimelineZone.TrimOut or ViewModels.TimelineZone.Audio }
            ? AudioDropPoint.OnClip(id)
            : null;
    }

    // ---- Dragging an audio file onto a clip (AudioDragGesture) -------------------------------------

    private void OnAudioListPressed(object? sender, PointerPressedEventArgs e)
    {
        // While a tool runs the timeline is read-only, so files can't be dragged onto it.
        var left = e.GetCurrentPoint(AudioList).Properties.IsLeftButtonPressed && ViewModel.IsTimelineEditable;
        ViewModel.AudioDrag.Press(left ? (e.Source as Control)?.DataContext as SourceItemViewModel : null);
        _audioPressPoint = e.GetPosition(this);
    }

    private void OnAudioListMoved(object? sender, PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        var started = !ViewModel.AudioDrag.IsDragging;
        if (!ViewModel.AudioDrag.Move(Math.Abs(p.X - _audioPressPoint.X) + Math.Abs(p.Y - _audioPressPoint.Y), DropAt(e.GetPosition(TimelineView))))
            return;
        if (started)
            e.Pointer.Capture(AudioList);
        AudioList.Cursor = ViewModel.AudioDrag.Target is null ? NoDropCursor : DropCursor;
        e.Handled = true;
    }

    private void OnAudioListReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ViewModel.AudioDrag.Release())
            return;
        AudioList.Cursor = Cursor.Default;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void CancelAudioDrag()
    {
        if (ViewModel.AudioDrag.Cancel())
            AudioList.Cursor = Cursor.Default;
    }

    // ---- Media bin context menu -------------------------------------------------------------------

    private static SourceItemViewModel? ItemOf(object? sender) => (sender as Control)?.DataContext as SourceItemViewModel;

    private void OnPreviewSourceClicked(object? sender, RoutedEventArgs e) => ViewModel.Preview.PreviewSourceCommand.Execute(ItemOf(sender));

    private void OnAppendSourceClicked(object? sender, RoutedEventArgs e) => RunEdit(ViewModel.AppendSourceCommand, ItemOf(sender));

    private void OnRelinkSourceClicked(object? sender, RoutedEventArgs e) => RunEdit(ViewModel.RelinkCommand, ItemOf(sender));

    private void OnRemoveSourceClicked(object? sender, RoutedEventArgs e) => RunEdit(ViewModel.RemoveSourceCommand, ItemOf(sender));

    /// <summary>Runs a context-menu edit, or says why not while a tool keeps the timeline read-only.</summary>
    private void RunEdit(System.Windows.Input.ICommand command, SourceItemViewModel? item)
    {
        if (ViewModel.EnsureEditable())
            command.Execute(item);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        SourcesList.DoubleTapped += (_, _) => ViewModel.Preview.PreviewSourceCommand.Execute(SourcesList.SelectedItem as SourceItemViewModel);
        AudioList.DoubleTapped += (_, _) => ViewModel.Preview.PreviewSourceCommand.Execute(AudioList.SelectedItem as SourceItemViewModel);
        AudioList.AddHandler(PointerPressedEvent, OnAudioListPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AudioList.AddHandler(PointerMovedEvent, OnAudioListMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AudioList.AddHandler(PointerReleasedEvent, OnAudioListReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AudioList.PointerCaptureLost += (_, _) => CancelAudioDrag();
        // A drag of the volume slider's thumb is one undo step, and is heard as it goes.
        VolumeSlider.AddHandler(Thumb.DragStartedEvent, (_, _) => ViewModel.BeginVolumeDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        VolumeSlider.AddHandler(Thumb.DragCompletedEvent, (_, _) => ViewModel.EndVolumeDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // ---- Closing ----------------------------------------------------------------------------------

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed)
            return;
        e.Cancel = true;
        if (await ConfirmCloseAsync())
            ForceClose();
    }

    /// <summary>
    /// Asks before a running export or unsaved edits would be lost (stopping or saving them as the user chooses);
    /// false when the user would rather keep the window open.
    /// </summary>
    /// <param name="stopExport">
    /// Stop an export the user agreed to stop right away. Closing several windows at once passes false and calls
    /// <see cref="StopExport"/> once every window has agreed, so a later "Cancel" loses nothing.
    /// </param>
    public async Task<bool> ConfirmCloseAsync(bool stopExport = true)
    {
        if (!NeedsCloseConfirmation)
            return true;
        if (ViewModel.Export.IsExporting)
        {
            var stop = await AskAsync("An export is still running", "Stop the export and close this window?", "Stop and close", "Keep working");
            if (stop != 0)
                return false;
            if (stopExport)
                StopExport();
        }
        if (ViewModel.HasUnsavedWork)
        {
            var answer = await AskAsync($"Save changes to “{ViewModel.ProjectName}”?", "Your edits will be lost if you don't save them.",
                "Save", "Don't save", "Cancel");
            if (answer == 2 || answer < 0)
                return false;
            if (answer == 0 && !await ViewModel.SaveAsync(saveAs: false))
                return false;
        }
        return true;
    }

    /// <summary>Whether <see cref="ConfirmCloseAsync"/> would ask: an export runs, or there are unsaved edits.</summary>
    public bool NeedsCloseConfirmation => ViewModel.Export.IsExporting || ViewModel.HasUnsavedWork;

    public void StopExport()
    {
        if (ViewModel.Export.IsExporting)
            ViewModel.Export.CancelExportCommand.Execute(null);
    }

    /// <summary>Closes without asking (after <see cref="ConfirmCloseAsync"/>, or when the app quits from automation).</summary>
    public void ForceClose()
    {
        _closeConfirmed = true;
        Close();
    }

    // ---- Compact mode -----------------------------------------------------------------------------

    /// <summary>
    /// Hides the preview, puts the video list and clip inspector side by side and shrinks the window to fit;
    /// turning it off restores the previous layout and height. The window changes height at its top edge,
    /// so the timeline and export controls along the bottom stay where they are on screen.
    /// </summary>
    private void ApplyCompact(bool compact)
    {
        if (_compactMenuItem is not null)
            _compactMenuItem.IsChecked = compact;
        if (compact == !PreviewPanel.IsVisible)
            return;

        var resize = WindowState == WindowState.Normal;
        var topHeight = TopGrid.Bounds.Height;
        var height = Height;
        if (compact)
        {
            _expandedLeftWidth = TopGrid.ColumnDefinitions[0].Width;
            if (resize)
                _expandedHeight = height;
            TopGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            TopGrid.ColumnDefinitions[1].Width = new GridLength(0);
            TopGrid.ColumnDefinitions[2].Width = new GridLength(0);
            PreviewSplitter.IsVisible = false;
            PreviewPanel.IsVisible = false;
            Grid.SetRowSpan(BinPanel, 2);
            Grid.SetRow(InspectorPanel, 0);
            Grid.SetColumn(InspectorPanel, 1);
            Grid.SetRowSpan(InspectorPanel, 2);
            InspectorPanel.Width = 330;
            InspectorPanel.Margin = new Thickness(8, 0, 0, 0);
            MinHeight = CompactMinHeight;
            if (resize && topHeight > CompactTopHeight)
                ResizeKeepingBottom(height, Math.Max(CompactMinHeight, height - topHeight + CompactTopHeight));
        }
        else
        {
            TopGrid.ColumnDefinitions[0].Width = _expandedLeftWidth;
            TopGrid.ColumnDefinitions[1].Width = new GridLength(6);
            TopGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            PreviewSplitter.IsVisible = true;
            PreviewPanel.IsVisible = true;
            Grid.SetRowSpan(BinPanel, 1);
            Grid.SetRow(InspectorPanel, 1);
            Grid.SetColumn(InspectorPanel, 0);
            Grid.SetRowSpan(InspectorPanel, 1);
            InspectorPanel.Width = double.NaN;
            InspectorPanel.Margin = new Thickness(0, 8, 0, 0);
            MinHeight = NormalMinHeight;
            if (resize)
                ResizeKeepingBottom(height, Math.Max(NormalMinHeight, _expandedHeight ?? height + 420));
        }
    }

    // Changes the height from `from` to `to`, moving the top edge instead of the bottom one, in the same frame.
    private void ResizeKeepingBottom(double from, double to)
    {
        var top = TopForHeight(from, to);
        var moved = TryGetPlatformHandle() is { } handle
            && Platform.Current.TryChangeWindowFrame(handle.Handle, handle.HandleDescriptor, (top - Position.Y) / DesktopScaling, to - from);
        Height = to;
        if (!moved)
        {
            // The resize waits for a layout pass: run it now, so the move follows straight after.
            UpdateLayout();
            Position = new PixelPoint(Position.X, top);
        }
    }

    // Where the top edge goes when the height changes with the bottom edge kept, but never above the screen's working area.
    private int TopForHeight(double from, double to)
    {
        var top = Position.Y + (int)Math.Round((from - to) * DesktopScaling);
        return Screens.ScreenFromWindow(this) is { } screen ? Math.Max(top, screen.WorkingArea.Y) : top;
    }

    // ---- Layout -----------------------------------------------------------------------------------

    public void ApplyLayout()
    {
        var layout = ViewModel.Layout;
        if (layout.Window is { } w)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = Math.Max(MinWidth, w.Width);
            Height = Math.Max(MinHeight, w.Height);
            var position = new PixelPoint(w.X, w.Y);
            if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is { } main
                && !Screens.All.Any(s => WindowPlacement.IsReachable(position, Width * s.Scaling, s.WorkingArea)))
            {
                Width = Math.Clamp(Width, MinWidth, Math.Max(MinWidth, main.WorkingArea.Width / main.Scaling));
                Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, main.WorkingArea.Height / main.Scaling));
                position = WindowPlacement.Center(PixelSize.FromSize(new Size(Width, Height), main.Scaling), main.WorkingArea);
            }
            Position = position;
            if (w.Maximized)
                WindowState = WindowState.Maximized;
        }
        TopGrid.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(layout.LeftPaneWidth, 220, 600));
        if (layout.Compact)
        {
            // Bounds above are the full-size ones; shrink once the full layout has been measured.
            _expandedHeight = Height;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ViewModel.Preview.IsCompact = true, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else
        {
            ViewModel.Preview.IsCompact = false;
        }
    }

    public ProjectLayout CaptureLayout()
    {
        var compact = ViewModel.Preview.IsCompact;
        // A compact window is saved with its full-size bounds, which reach up from its bottom edge.
        var height = compact ? _expandedHeight ?? Height : Height;
        var top = compact && WindowState == WindowState.Normal ? TopForHeight(Height, height) : Position.Y;
        return new()
        {
            Window = new WindowBounds(Position.X, top, Width, height, WindowState == WindowState.Maximized),
            LeftPaneWidth = compact ? _expandedLeftWidth.Value : TopGrid.ColumnDefinitions[0].ActualWidth,
            Compact = compact,
            TimelineZoom = ViewModel.Timeline.Zoom,
            TimelineScroll = ViewModel.Timeline.Scroll,
            Playhead = ViewModel.Timeline.Playhead,
            Volume = ViewModel.Preview.Volume,
        };
    }

    // ---- IMainWindowView --------------------------------------------------------------------------

    private async Task<IStorageFolder?> FolderAsync(string? path) =>
        path is not null && Directory.Exists(path) ? await StorageProvider.TryGetFolderFromPathAsync(path) : null;

    public async Task<IReadOnlyList<string>> PickMediaAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add videos",
            AllowMultiple = true,
            SuggestedStartLocation = await FolderAsync(AppServices.Instance.Settings.Current.LastMediaFolder),
            FileTypeFilter = [new FilePickerFileType("Videos") { Patterns = VideoPatterns }, FilePickerFileTypes.All],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
            AppServices.Instance.Settings.Update(s => s with { LastMediaFolder = Path.GetDirectoryName(paths[0]) });
        return paths;
    }

    public async Task<IReadOnlyList<string>> PickAudioAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add audio",
            AllowMultiple = true,
            SuggestedStartLocation = await FolderAsync(AppServices.Instance.Settings.Current.LastMediaFolder),
            FileTypeFilter =
            [
                new FilePickerFileType("Audio") { Patterns = AudioPatterns },
                new FilePickerFileType("Videos (use their sound)") { Patterns = VideoPatterns },
                FilePickerFileTypes.All,
            ],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
            AppServices.Instance.Settings.Update(s => s with { LastMediaFolder = Path.GetDirectoryName(paths[0]) });
        return paths;
    }

    public async Task<string?> PickProjectToOpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open project",
            SuggestedStartLocation = await FolderAsync(AppServices.Instance.Settings.Current.LastProjectFolder),
            FileTypeFilter = [new FilePickerFileType("Mane FFmpeg project") { Patterns = ["*." + ProjectFile.Extension] }],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickProjectSavePathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project",
            SuggestedFileName = suggestedName + "." + ProjectFile.Extension,
            DefaultExtension = ProjectFile.Extension,
            SuggestedStartLocation = await FolderAsync(ProjectFolderHint()),
            FileTypeChoices = [new FilePickerFileType("Mane FFmpeg project") { Patterns = ["*." + ProjectFile.Extension] }],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    private string? ProjectFolderHint()
    {
        if (ViewModel.FilePath is { } project)
            return Path.GetDirectoryName(project);
        if (AppServices.Instance.Settings.Current.LastProjectFolder is { } last)
            return last;
        return ViewModel.Sources.FirstOrDefault()?.Path is { } source ? Path.GetDirectoryName(source) : null;
    }

    public async Task<string?> PickOutputPathAsync(string suggestedPath)
    {
        var ext = Path.GetExtension(suggestedPath).TrimStart('.');
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export to",
            SuggestedFileName = Path.GetFileName(suggestedPath),
            DefaultExtension = ext,
            SuggestedStartLocation = await FolderAsync(Path.GetDirectoryName(suggestedPath)),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFileAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public Task<int> AskAsync(string title, string message, params string[] buttons) => Dialogs.AskAsync(this, title, message, buttons);

    public Task<AudioConversionOptions?> AskAudioConversionAsync(ConvertAudioViewModel dialog) => new ConvertAudioWindow(dialog).ShowAsync(this);

    public Task<FrameExportOptions?> AskFrameExportAsync(ExportFramesViewModel dialog) => new ExportFramesWindow(dialog).ShowAsync(this);

    public void OpenNewWindow() => WindowManager.Instance.OpenNew(this);

    public Task OpenProjectAsync(string path) => WindowManager.Instance.OpenProjectAsync(path, this);

    public void ShowPresets(PresetKind kind) => new PresetsWindow(kind).ShowModal(this);

    public void ShowSettings() => new SettingsWindow().ShowModal(this);

    public void RevealInFileManager(string path) => Platform.Current.RevealInFileManager(path);
}
