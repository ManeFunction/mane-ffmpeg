using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>What the view model needs from its window: pickers, prompts and layout.</summary>
public interface IMainWindowView
{
    Task<IReadOnlyList<string>> PickMediaAsync();
    Task<IReadOnlyList<string>> PickAudioAsync();
    Task<string?> PickProjectToOpenAsync();
    Task<string?> PickProjectSavePathAsync(string suggestedName);
    void OpenNewWindow();
    /// <summary>Opens a project in this window while it's empty, else in another one.</summary>
    Task OpenProjectAsync(string path);
    Task<string?> PickOutputPathAsync(string suggestedPath);
    Task<string?> PickFileAsync(string title);
    Task<int> AskAsync(string title, string message, params string[] buttons);
    /// <summary>Shows the Convert audio dialog; the options confirmed, or null when cancelled.</summary>
    Task<AudioConversionOptions?> AskAudioConversionAsync(ConvertAudioViewModel dialog);
    /// <summary>Shows the Export frames dialog; the options confirmed, or null when cancelled.</summary>
    Task<FrameExportOptions?> AskFrameExportAsync(ExportFramesViewModel dialog);
    ProjectLayout CaptureLayout();
    /// <summary>Shows the presets window, open on the tab of <paramref name="kind"/>.</summary>
    void ShowPresets(PresetKind kind);
    void ShowSettings();
    void RevealInFileManager(string path);
}

/// <summary>One open project: its edit history, sources and clip inspector, with the preview and export as children.</summary>
public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable, IAudioDragHost, IExportHost, IPreviewHost
{
    private readonly IProjectServices _app;
    private readonly SourceCatalog _catalog;
    private ProjectState _savedState = ProjectState.Empty;
    private ExportSettings _savedExport = new();

    public MainWindowViewModel(IProjectServices app)
    {
        _app = app;
        _catalog = new SourceCatalog(app);
        History = new UndoStack<ProjectState>(ProjectState.Empty);
        History.Changed += OnHistoryChanged;
        _catalog.Changed += OnSourceAnalyzed;
        Timeline = new TimelineViewModel(this);
        _app.ToolsChanged += OnToolsChanged;
        ToolSlot.Changed += OnToolSlotChanged;
        Sources.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoSources));
        AudioFiles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoAudioFiles));
        Export = new ExportViewModel(this, app);
        Preview = new PreviewViewModel(this, app);
        AudioDrag = new AudioDragGesture(this);
    }

    public IMainWindowView? View { get; set; }

    public UndoStack<ProjectState> History { get; }

    public ProjectState State => History.Current;

    public TimelineViewModel Timeline { get; }

    public PreviewViewModel Preview { get; }

    public ExportViewModel Export { get; }

    /// <summary>Dragging a file from the Audio tab onto a clip.</summary>
    public AudioDragGesture AudioDrag { get; }

    void IAudioDragHost.ShowAudioDrop(AudioDropTarget? target) => Timeline.ShowAudioDrop(target);

    /// <summary>The project state changed (an edit, undo or redo, or loading); raised after the bin is in step.</summary>
    public event EventHandler? StateChanged;

    public ObservableCollection<SourceItemViewModel> Sources { get; } = [];

    /// <summary>The Audio tab: imported audio files that can replace clips' sound.</summary>
    public ObservableCollection<SourceItemViewModel> AudioFiles { get; } = [];

    /// <summary>The Files panel's tab: the videos or the audio files.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoTab), nameof(IsAudioTab), nameof(FilesTabIndex))]
    public partial FileKind FilesTab { get; set; }

    /// <summary>The tab control's selected index; its tabs are in <see cref="FileKind"/> order.</summary>
    public int FilesTabIndex
    {
        get => (int)FilesTab;
        set
        {
            if (Enum.IsDefined((FileKind)value))
                FilesTab = (FileKind)value;
        }
    }

    public bool IsVideoTab => FilesTab == FileKind.Video;

    public bool IsAudioTab => FilesTab == FileKind.Audio;

    /// <summary>What's known about each source: status, probe result, waveform, keyframes.</summary>
    public SourceCatalog Catalog => _catalog;

    /// <summary>Probe results of the ready sources, by source id.</summary>
    public IReadOnlyDictionary<string, MediaInfo> Media => _catalog.Media;

    /// <summary>Layout read from the project file, applied by the window after loading.</summary>
    public ProjectLayout Layout { get; private set; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectName), nameof(Title))]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public string ProjectName => FilePath is null ? "Untitled" : Path.GetFileNameWithoutExtension(FilePath);

    public bool IsDirty => !State.Equals(_savedState) || Export.CurrentExportSettings() != _savedExport;

    public string Title => $"{(IsDirty ? "• " : "")}{ProjectName} — Mane FFmpeg";

    public bool IsEmpty => FilePath is null && State.Sources.Count == 0 && State.AudioFiles.Count == 0;

    /// <summary>Whether closing would lose something: edits, or files that were only imported.</summary>
    public bool HasUnsavedWork => IsDirty && !IsEmpty;

    public bool HasClips => State.Timeline.Clips.Count > 0;

    public bool HasNoSources => Sources.Count == 0;

    public bool HasNoAudioFiles => AudioFiles.Count == 0;

    public string? ToolsError => _app.ToolsError;

    /// <summary>Shown under the Files panel while files can't be dropped from the file manager (an elevated app on Windows).</summary>
    public string? FileDropBlockedReason { get; } = Platform.Current.FileDropBlockedReason;

    /// <summary>
    /// Records <paramref name="next"/> as an undoable edit; refused (with a status message, returning false) while the
    /// timeline is locked.
    /// </summary>
    public bool Commit(ProjectState next)
    {
        if (!EnsureEditable())
            return false;
        History.Commit(next);
        return true;
    }

    /// <summary>Commits an edit of the timeline alone.</summary>
    public void CommitTimeline(Func<Timeline, Timeline> edit) => Commit(State with { Timeline = edit(State.Timeline) });

    /// <summary>Commits, re-fitting the zoom if the whole timeline was visible before (so appended clips show up).</summary>
    public void CommitKeepingFit(ProjectState next)
    {
        var wasFit = Timeline.Zoom <= 0 || State.Timeline.Duration.TotalSeconds * Timeline.Zoom <= Timeline.ViewportWidth + 1;
        Commit(next);
        if (wasFit && HasClips)
            Timeline.Fit();
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        SyncSources();
        Timeline.PruneSelection();
        Timeline.Invalidate();
        if (Timeline.Playhead > State.Timeline.Duration)
            Timeline.Playhead = State.Timeline.Duration;
        RefreshDirty();
        OnPropertyChanged(nameof(HasClips));
        OnPropertyChanged(nameof(ClipScanEnabled));
        OnPropertyChanged(nameof(RepairDesyncEnabled));
        OnPropertyChanged(nameof(TimelineDurationText));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnSelectionChanged();
        OnFrameMarksChanged();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshDirty()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
    }

    private void OnToolsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        OnPropertyChanged(nameof(ToolsError));
        _catalog.Reanalyze();
        // libmpv may have just been installed.
        Preview.StartPlayer();
    });

    // ---- Sources ----------------------------------------------------------------------------------

    /// <summary>Keeps the Files panel and the catalog in step with the project state (after edits, undo, load).</summary>
    private void SyncSources()
    {
        SyncList(Sources, FileKind.Video);
        SyncList(AudioFiles, FileKind.Audio);
        _catalog.Sync(State.Sources, State.AudioFiles);
    }

    private void SyncList(ObservableCollection<SourceItemViewModel> items, FileKind kind)
    {
        var sources = State.Files(kind);
        var ids = sources.Select(s => s.Id).ToHashSet();
        for (var i = items.Count - 1; i >= 0; i--)
            if (!ids.Contains(items[i].Id))
                items.RemoveAt(i);
        foreach (var source in sources)
        {
            var item = items.FirstOrDefault(s => s.Id == source.Id);
            if (item is null)
            {
                item = new SourceItemViewModel(source, FreeColorIndex(items), kind);
                item.AudioStreamChosen += OnAudioStreamChosen;
                items.Add(item);
            }
            else if (item.Source != source)
            {
                item.Update(source);
            }
        }
    }

    /// <summary>The first color no listed file uses: the one the next new file gets.</summary>
    private static int FreeColorIndex(IEnumerable<SourceItemViewModel> items) =>
        Enumerable.Range(0, int.MaxValue).First(c => items.All(s => s.ColorIndex != c));

    /// <summary>The color <paramref name="path"/> has on the Audio tab, or will get once it is added.</summary>
    public Avalonia.Media.Color AudioFileColor(string path) =>
        AudioFiles.FirstOrDefault(f => FilePaths.Same(f.Path, path))?.Color ?? SourceItemViewModel.AudioColor(FreeColorIndex(AudioFiles));

    /// <summary>A video or audio file in the Files panel, by id.</summary>
    public SourceItemViewModel? FileItem(string id) =>
        Sources.FirstOrDefault(s => s.Id == id) ?? AudioFiles.FirstOrDefault(s => s.Id == id);

    private void OnSourceAnalyzed(string sourceId)
    {
        if (FileItem(sourceId) is { } item)
        {
            item.Info = _catalog.Info(sourceId);
            item.Status = _catalog.Status(sourceId);
            item.Error = _catalog.Error(sourceId);
        }
        _analyses++;
        Timeline.Invalidate();
        OnFrameMarksChanged();
    }

    private void OnAudioStreamChosen(SourceItemViewModel item, int index)
    {
        if (!EnsureEditable())
        {
            // The list goes back to the stream in use (after the picker has finished setting it).
            Dispatcher.UIThread.Post(() => item.Update(item.Source));
            return;
        }
        Commit(State.ReplaceFile(item.Kind, item.Source, item.Source with { AudioStreamIndex = index }));
    }

    /// <summary>Adds files by what they hold: videos as sources, each appended as a whole clip; files with only sound to the Audio tab.</summary>
    public async Task AddMediaAsync(IEnumerable<string> paths)
    {
        if (await AddProbedAsync(paths, AddRouting.ByContent) is not { } added || !EnsureEditable())
            return;
        CommitKeepingFit(added.State);
        ShowAdded(added, replacedClip: null);
    }

    /// <summary>Adds every file that has sound to the Audio tab, videos too (their sound can replace a clip's).</summary>
    public async Task AddAudioAsync(IEnumerable<string> paths)
    {
        if (await AddProbedAsync(paths, AddRouting.AllAsAudio) is not { } added || !EnsureEditable())
            return;
        Commit(added.State);
        ShowAdded(added, replacedClip: null);
    }

    /// <summary>
    /// Files dropped on a clip: added like <see cref="AddMediaAsync"/>, and the first audio file replaces the clip's
    /// sound in the same undo step.
    /// </summary>
    public async Task ReplaceClipAudioFromFilesAsync(IEnumerable<string> paths, string clipId)
    {
        if (await AddProbedAsync(paths, AddRouting.ByContent) is not { } added || !EnsureEditable())
            return;
        var state = added.AudioFiles.Count > 0 ? ProjectEditor.ReplaceClipAudio(added.State, clipId, added.AudioFiles[0]) : added.State;
        CommitKeepingFit(state);
        ShowAdded(added, replacedClip: ReferenceEquals(state, added.State) ? null : clipId);
    }

    /// <summary>
    /// Files dropped on A2: added like <see cref="AddMediaAsync"/>, and the first audio file is mixed in at
    /// <paramref name="start"/> in the same undo step.
    /// </summary>
    public async Task AddToTrackFromFilesAsync(IEnumerable<string> paths, TimeSpan start)
    {
        if (await ProbeFilesAsync(paths) is not { } probed || !EnsureEditable())
            return;
        var added = ProjectEditor.AddProbed(State, probed, AddRouting.ByContent, NewSource);
        var (state, id) = added.AudioFiles.Count > 0 && ProbedLength(added.State, added.AudioFiles[0], probed) is { } length
            ? ProjectEditor.AddTrackClip(added.State, added.AudioFiles[0], start, length)
            : (added.State, null);
        CommitKeepingFit(state);
        ShowAdded(added, replacedClip: null);
        if (id is not null)
        {
            Timeline.SelectOnly(id);
            StatusMessage = TrackMessage(added.AudioFiles[0]);
        }
        else if (added.AudioFiles.Count > 0 && ProbedLength(added.State, added.AudioFiles[0], probed) is not null)
            StatusMessage = TrackTakenMessage;
    }

    /// <summary>Where a just-probed audio file's sound ends (the catalog may not have it yet).</summary>
    private static TimeSpan? ProbedLength(ProjectState state, string fileId, IEnumerable<ProbedFile> probed) =>
        state.HeardAudioFile(fileId, id => probed.FirstOrDefault(p => FilePaths.Same(p.Path, state.AudioFile(id)?.Path))?.Info)?.End;

    private async Task<AddedFiles?> AddProbedAsync(IEnumerable<string> paths, AddRouting routing) =>
        await ProbeFilesAsync(paths) is { } results ? ProjectEditor.AddProbed(State, results, routing, NewSource) : null;

    /// <summary>Shows the Audio tab when audio files were added, and says what happened.</summary>
    private void ShowAdded(AddedFiles added, string? replacedClip)
    {
        if (added.AudioFiles.Count > 0)
            FilesTab = FileKind.Audio;
        StatusMessage = added.Skipped.Count > 0 ? "Skipped: " + string.Join("; ", added.Skipped)
            : replacedClip is not null ? ReplacedMessage(added.AudioFiles[0])
            : added.AudioFiles.Count > 0 ? AudioAddedMessage(added.AudioFiles.Count)
            : null;
        if (replacedClip is not null)
            Timeline.SelectOnly(replacedClip);
    }

    private static string AudioAddedMessage(int count) =>
        $"{(count == 1 ? "Audio file added" : $"{count} audio files added")}: drag one onto a clip to replace its sound.";

    /// <summary>Probes the files that exist, once ffmpeg is known; null when there's nothing to add.</summary>
    private async Task<ProbedFile[]?> ProbeFilesAsync(IEnumerable<string> paths)
    {
        var files = paths.Select(Path.GetFullPath).Where(File.Exists).Distinct().ToList();
        if (files.Count == 0 || !EnsureEditable())
            return null;
        await _app.ToolsLocated;
        if (_app.Tools is null)
        {
            StatusMessage = _app.ToolsError;
            return null;
        }
        StatusMessage = files.Count == 1 ? $"Adding {Path.GetFileName(files[0])}…" : $"Adding {files.Count} files…";
        var probes = files.Select(async f =>
        {
            try
            {
                return new ProbedFile(f, await _app.ProbeAsync(f), null);
            }
            catch (Exception ex)
            {
                return new ProbedFile(f, null, ex.Message);
            }
        }).ToList();
        return await Task.WhenAll(probes);
    }

    private static SourceMedia NewSource(string path)
    {
        var info = new FileInfo(path);
        return new SourceMedia { Id = Ids.New(), Path = path, FileSize = info.Length, LastWriteUtc = info.LastWriteTimeUtc };
    }

    [RelayCommand(CanExecute = nameof(IsTimelineEditable))]
    private async Task AddMedia()
    {
        if (View is null)
            return;
        var files = await View.PickMediaAsync();
        await AddMediaAsync(files);
    }

    [RelayCommand(CanExecute = nameof(IsTimelineEditable))]
    private async Task AddAudio()
    {
        if (View is null)
            return;
        var files = await View.PickAudioAsync();
        await AddAudioAsync(files);
    }

    [RelayCommand(CanExecute = nameof(IsTimelineEditable))]
    private void AppendSource(SourceItemViewModel? item)
    {
        if (item?.Info is not { Video: not null } info)
            return;
        CommitKeepingFit(ProjectEditor.AppendClip(State, item.Id, TimeSpan.Zero, info.Duration));
    }

    [RelayCommand(CanExecute = nameof(IsTimelineEditable))]
    private async Task RemoveSource(SourceItemViewModel? item)
    {
        if (item is null || View is null || !EnsureEditable())
            return;
        var used = ProjectEditor.ClipsUsing(State, item.Kind, item.Id);
        if (used > 0)
        {
            var (title, message) = item.Kind == FileKind.Audio
                ? ("Remove audio file?", RemoveAudioMessage(item.Name, ProjectEditor.AudioFileUses(State, item.Id)))
                : ("Remove video?", $"\"{item.Name}\" is used by {used} clip(s) on the timeline. They will be removed too (you can undo).");
            if (await View.AskAsync(title, message, "Remove", "Cancel") != 0)
                return;
        }
        Commit(ProjectEditor.RemoveFile(State, item.Kind, item.Id));
    }

    /// <summary>What removing an audio file does: clips it replaces the sound of go back to their own, its A2 clips go.</summary>
    internal static string RemoveAudioMessage(string name, (int Replaced, int OnTrack) uses)
    {
        var parts = new List<string>();
        if (uses.Replaced > 0)
            parts.Add($"{uses.Replaced} clip(s) will go back to their own audio");
        if (uses.OnTrack > 0)
            parts.Add($"its {uses.OnTrack} A2 clip(s) will be removed");
        return $"\"{name}\" is in use: {string.Join(", and ", parts)} (you can undo).";
    }

    [RelayCommand(CanExecute = nameof(IsTimelineEditable))]
    private async Task Relink(SourceItemViewModel? item)
    {
        if (item is null || View is null)
            return;
        var path = await View.PickFileAsync($"Locate \"{item.Name}\"");
        if (path is null || !EnsureEditable())
            return;
        var file = new FileInfo(path);
        var updated = item.Source with { Path = file.FullName, FileSize = file.Length, LastWriteUtc = file.LastWriteTimeUtc };
        Commit(State.ReplaceFile(item.Kind, item.Source, updated));
    }

    // ---- Files ------------------------------------------------------------------------------------

    public async Task LoadProjectAsync(string path)
    {
        var project = await ProjectFile.LoadAsync(path);
        var preset = await Export.ResolvePresetAsync(project.Export);
        Sources.Clear();
        AudioFiles.Clear();
        FilesTab = FileKind.Video;
        FilePath = path;
        Layout = project.Layout;
        Export.ApplyExportSettings(project.Export, preset);
        _savedExport = Export.CurrentExportSettings();
        _savedState = project.State;
        ForgetClipMarks();
        History.Reset(project.State);
        Timeline.ClearSelection();
        Timeline.Zoom = project.Layout.TimelineZoom;
        Timeline.Scroll = project.Layout.TimelineScroll;
        Timeline.Playhead = project.Layout.Playhead;
        Preview.Volume = project.Layout.Volume;
        RefreshDirty();
    }

    [RelayCommand]
    private void NewWindow() => View?.OpenNewWindow();

    [RelayCommand]
    private async Task Open()
    {
        if (View?.PickProjectToOpenAsync() is not { } pick || await pick is not { } path)
            return;
        await View.OpenProjectAsync(path);
    }

    [RelayCommand]
    private Task<bool> Save() => SaveAsync(saveAs: false);

    [RelayCommand]
    private Task<bool> SaveAs() => SaveAsync(saveAs: true);

    public async Task<bool> SaveAsync(bool saveAs)
    {
        if (View is null)
            return false;
        var path = FilePath;
        if (path is null || saveAs)
        {
            path = await View.PickProjectSavePathAsync(ProjectName == "Untitled" && Sources.Count > 0
                ? Path.GetFileNameWithoutExtension(Sources[0].Name)
                : ProjectName);
            if (path is null)
                return false;
            if (!string.Equals(Path.GetExtension(path), "." + ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
                path += "." + ProjectFile.Extension;
        }
        try
        {
            var export = Export.CurrentExportSettings();
            var project = new Project { State = State, Export = export, Layout = View.CaptureLayout() };
            await ProjectFile.SaveAsync(project, path);
            FilePath = path;
            // What was written, not what is there now: edits made meanwhile are still unsaved.
            _savedState = project.State;
            _savedExport = export;
            RefreshDirty();
            _app.Settings.AddRecentProject(path);
            StatusMessage = $"Saved {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await View.AskAsync("Couldn't save the project", ex.Message, "OK");
            return false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (EnsureEditable())
            History.Undo();
    }

    private bool CanUndo() => History.CanUndo && IsTimelineEditable;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (EnsureEditable())
            History.Redo();
    }

    private bool CanRedo() => History.CanRedo && IsTimelineEditable;

    [RelayCommand]
    // Open on the presets the export button's mode uses: audio presets in Extract audio mode.
    private void ShowPresets() => View?.ShowPresets(Export.Kind);

    [RelayCommand]
    private void ShowSettings() => View?.ShowSettings();

    public void Dispose()
    {
        _app.ToolsChanged -= OnToolsChanged;
        ToolSlot.Cancel();
        Export.Dispose();
        Preview.Dispose();
    }
}
