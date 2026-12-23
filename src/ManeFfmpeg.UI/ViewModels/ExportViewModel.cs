using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>One project's export: preset, output file, the ffmpeg command preview and the running export.</summary>
public sealed partial class ExportViewModel : ViewModelBase, IExportBar, IDisposable
{
    private readonly IExportHost _owner;
    private readonly IProjectServices _app;

    private readonly DispatcherTimer _planTimer;
    private ExportSession? _session;
    private string? _lastOutputPath;

    /// <summary>The running job's progress text, told whether it's paused.</summary>
    private Func<bool, string>? _progressText;

    /// <summary>What each mode of the export button does. The project saves the video job's preset and output path.</summary>
    private readonly Dictionary<ExportButtonMode, IExportBarJob> _jobs;
    private readonly PresetExportJob _video;
    private readonly PresetExportJob _audio;

    private IExportBarJob CurrentJob => _jobs[Mode];

    /// <summary>The job of a kind of preset; it keeps that mode's preset and explicit output path.</summary>
    private PresetExportJob Choice(PresetKind kind) => kind == PresetKind.Audio ? _audio : _video;

    /// <summary>The job whose presets the menu shows; <see cref="SelectedPreset"/> and <see cref="OutputPath"/> are its.</summary>
    private PresetExportJob CurrentChoice => Choice(Kind);

    /// <summary>Set while the menu is refilled, when its selection changing isn't the user's choice.</summary>
    private bool _refilling;

    /// <summary>
    /// Set while the code selects a preset (a project's, or the mode's after the menu was refilled), which isn't
    /// remembered as the user's last choice.
    /// </summary>
    private bool _selectingFromCode;

    private IMainWindowView? View => _owner.View;

    /// <summary>The current mode's presets: video presets for Export video, audio presets for Extract audio.</summary>
    public ObservableCollection<Preset> Presets { get; } = [];

    /// <summary>
    /// What the export button does: export the video (blue), save the timeline's audio alone (green), convert every
    /// file on the Audio tab (purple) or save the frames marked on the timeline as pictures (orange). Converting and
    /// saving frames don't use the preset or output path: their dialogs ask for the format and folder.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoMode), nameof(IsAudioMode), nameof(IsConvertMode), nameof(IsFramesMode), nameof(Kind),
        nameof(OutputExtensionHint), nameof(UsesPresets), nameof(OutputDisplay))]
    public partial ExportButtonMode Mode { get; set; }

    public bool IsVideoMode => Mode == ExportButtonMode.Video;

    public bool IsAudioMode => Mode == ExportButtonMode.Audio;

    public bool IsConvertMode => Mode == ExportButtonMode.Convert;

    public bool IsFramesMode => Mode == ExportButtonMode.Frames;

    /// <summary>
    /// The preset and output path can be changed: not while exporting, and not used for converting audio or saving
    /// frames.
    /// </summary>
    public bool UsesPresets => IsIdle && CurrentJob is PresetExportJob;

    /// <summary>The presets the menu shows: audio ones for saving audio, video ones otherwise.</summary>
    public PresetKind Kind => KindOf(Mode);

    private static PresetKind KindOf(ExportButtonMode mode) => mode == ExportButtonMode.Audio ? PresetKind.Audio : PresetKind.Video;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputExtensionHint))]
    public partial Preset? SelectedPreset { get; set; }

    /// <summary>Explicit output path; null means "derive from the first video".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputDisplay))]
    public partial string? OutputPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(UsesPresets))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(CancelExportCommand), nameof(PauseExportCommand), nameof(UseVideoModeCommand),
        nameof(UseAudioModeCommand), nameof(UseConvertModeCommand), nameof(UseFramesModeCommand))]
    public partial bool IsExporting { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PauseExportCommand), nameof(ResumeExportCommand))]
    public partial bool IsExportPaused { get; private set; }

    [ObservableProperty]
    public partial double ExportProgress { get; private set; }

    [ObservableProperty]
    public partial string? ExportProgressText { get; private set; }

    [ObservableProperty]
    public partial string? ExportStatus { get; private set; }

    [ObservableProperty]
    public partial bool ExportFailed { get; private set; }

    [ObservableProperty]
    public partial bool CanReveal { get; private set; }

    [ObservableProperty]
    public partial string? ExportLog { get; private set; }

    [ObservableProperty]
    public partial string? CommandPreview { get; private set; }

    [ObservableProperty]
    public partial bool ShowCommand { get; set; }

    public bool IsIdle => !IsExporting;

    private bool CanPauseExport => IsExporting && !IsExportPaused;

    public string OutputDisplay => CurrentJob.OutputDisplay;

    public string OutputExtensionHint => SelectedPreset is { Extension.Length: > 0 } p ? $".{p.Extension}"
        : IsAudioMode ? "by audio codec" : "same as source";

    public ExportViewModel(IExportHost owner, IProjectServices app)
    {
        _owner = owner;
        _app = app;
        _video = new PresetExportJob(owner, this, app, PresetKind.Video);
        _audio = new PresetExportJob(owner, this, app, PresetKind.Audio);
        _jobs = new()
        {
            [ExportButtonMode.Video] = _video,
            [ExportButtonMode.Audio] = _audio,
            [ExportButtonMode.Convert] = new AudioConversionController(owner, this, app),
            [ExportButtonMode.Frames] = new FrameExportController(owner, this, app),
        };
        _planTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, OnPlanTimer);
        ReloadPresets();
        Mode = _app.Settings.Current.ExportButton;
        _app.Presets.Changed += OnPresetsChanged;
        owner.StateChanged += (_, _) => InvalidatePlanPreview();
        owner.Catalog.Changed += _ => InvalidatePlanPreview();
        owner.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IExportHost.FilePath))
                OnPropertyChanged(nameof(OutputDisplay));
        };
    }

    private void OnPlanTimer(object? sender, EventArgs e)
    {
        _planTimer.Stop();
        _ = UpdatePlanPreviewAsync();
    }

    private void OnPresetsChanged(object? sender, EventArgs e) => ReloadPresets();

    /// <summary>Refills the menu with the current mode's presets, keeping each mode's choice where it still exists.</summary>
    private void ReloadPresets()
    {
        foreach (var kind in Enum.GetValues<PresetKind>())
            Choice(kind).Preset = Current(Choice(kind).Preset, kind);
        _refilling = true;
        try
        {
            Presets.Clear();
            foreach (var preset in _app.Presets.Presets.Where(p => p.Kind == Kind))
                Presets.Add(preset);
        }
        finally
        {
            _refilling = false;
        }
        SelectFromCode(CurrentChoice.Preset);
    }

    private void SelectFromCode(Preset? preset)
    {
        _selectingFromCode = true;
        try
        {
            SelectedPreset = preset;
        }
        finally
        {
            _selectingFromCode = false;
        }
    }

    /// <summary>The store's version of <paramref name="chosen"/>, or the default preset of that kind.</summary>
    private Preset? Current(Preset? chosen, PresetKind kind) =>
        _app.Presets.Presets.FirstOrDefault(p => p.Id == chosen?.Id && p.Kind == kind) ?? DefaultPreset(kind);

    /// <summary>
    /// The preset last chosen for this kind (kept between sessions), else "for storage" for video and "extract audio
    /// (as is)" for saving audio.
    /// </summary>
    private Preset? DefaultPreset(PresetKind kind)
    {
        var presets = _app.Presets.Presets;
        if (LastPresetId(kind) is { } last && presets.FirstOrDefault(p => p.Id == last && p.Kind == kind) is { } remembered)
            return remembered;
        var id = kind == PresetKind.Audio ? Preset.ExtractAudio.Id : Preset.ForStorage.Id;
        return presets.FirstOrDefault(p => p.Id == id) ?? presets.FirstOrDefault(p => p.Kind == kind);
    }

    private string? LastPresetId(PresetKind kind) =>
        kind == PresetKind.Audio ? _app.Settings.Current.LastAudioPresetId : _app.Settings.Current.LastVideoPresetId;

    private void RememberPreset(PresetKind kind, Preset preset)
    {
        if (LastPresetId(kind) == preset.Id)
            return;
        _app.Settings.Update(s => kind == PresetKind.Audio ? s with { LastAudioPresetId = preset.Id } : s with { LastVideoPresetId = preset.Id });
    }

    partial void OnModeChanged(ExportButtonMode oldValue, ExportButtonMode newValue)
    {
        if (_app.Settings.Current.ExportButton != newValue || _app.Settings.Current.ExportMode is null)
            _app.Settings.Update(s => s.WithExportButton(newValue));
        if (KindOf(oldValue) != KindOf(newValue))
        {
            OutputPath = CurrentChoice.OutputPath;
            ReloadPresets();
        }
        ExportStatus = null;
        CanReveal = false;
        ExportLog = null;
        if (oldValue != newValue)
        {
            _jobs[oldValue].Left();
            _jobs[newValue].Entered();
        }
        InvalidatePlanPreview();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void UseVideoMode() => Mode = ExportButtonMode.Video;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void UseAudioMode() => Mode = ExportButtonMode.Audio;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void UseConvertMode() => Mode = ExportButtonMode.Convert;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void UseFramesMode() => Mode = ExportButtonMode.Frames;

    partial void OnSelectedPresetChanged(Preset? value)
    {
        // Refilling the menu clears its selection for a moment; that isn't the user's choice.
        if (_refilling)
            return;
        CurrentChoice.Preset = value;
        if (value is not null && !_selectingFromCode)
            RememberPreset(Kind, value);
        if (Kind == PresetKind.Video && value is not null && PresetAnalysis.Of(value).Arguments is { } args)
            _owner.SnapToKeyframes = args.VideoCopy;
        OnPropertyChanged(nameof(OutputDisplay));
        _owner.RefreshDirty();
        InvalidatePlanPreview();
    }

    partial void OnOutputPathChanged(string? value)
    {
        CurrentChoice.OutputPath = value;
        _owner.RefreshDirty();
        InvalidatePlanPreview();
    }

    partial void OnShowCommandChanged(bool value)
    {
        if (value)
            InvalidatePlanPreview();
    }

    internal ExportSettings CurrentExportSettings() =>
        new() { PresetId = Choice(PresetKind.Video).Preset?.Id, PresetSnapshot = Choice(PresetKind.Video).Preset, OutputPath = Choice(PresetKind.Video).OutputPath };

    /// <summary>
    /// The project's preset, or one that runs exactly like it. One this machine doesn't have comes from the project file and its arguments go
    /// straight to ffmpeg, so it's only added when the user agrees, and never in place of an existing preset.
    /// </summary>
    internal async Task<Preset?> ResolvePresetAsync(ExportSettings settings)
    {
        if (_app.Presets.FindFor(settings.PresetId, settings.PresetSnapshot) is { Kind: PresetKind.Video } known)
            return known;
        if (settings.PresetSnapshot is not { Kind: PresetKind.Video } snapshot || snapshot.Id != settings.PresetId || View is null)
            return null;
        var answer = await View.AskAsync($"Add the preset “{snapshot.Name}”?",
            $"This project was exported with a preset you don't have:\n\n{snapshot.Arguments}\n\n" +
            "Only add presets from projects you trust: ffmpeg runs these options as they are.",
            "Add preset", "Use my default");
        if (answer != 0)
            return null;
        _app.Presets.Save(snapshot.WithDefaults());
        return _app.Presets.Find(snapshot.Id);
    }

    public void ApplyExportSettings(ExportSettings settings, Preset? preset)
    {
        var output = settings.OutputPath is { } path && Path.IsPathFullyQualified(path) ? path : null;
        // The menu shows audio presets: the project's video choice waits for the switch back to video.
        if (Kind != PresetKind.Video)
        {
            Choice(PresetKind.Video).Preset = preset is { Kind: PresetKind.Video } ? preset : DefaultPreset(PresetKind.Video);
            Choice(PresetKind.Video).OutputPath = output;
            _owner.RefreshDirty();
            return;
        }
        SelectFromCode(preset is { Kind: PresetKind.Video } ? preset : DefaultPreset(PresetKind.Video));
        OutputPath = output;
    }

    internal void InvalidatePlanPreview()
    {
        OnPropertyChanged(nameof(OutputDisplay));
        if (!ShowCommand)
            return;
        _planTimer.Stop();
        _planTimer.Start();
    }

    private async Task UpdatePlanPreviewAsync()
    {
        if (_app.Tools is not { } tools)
        {
            CommandPreview = _app.ToolsError;
            return;
        }
        try
        {
            CommandPreview = await CurrentJob.CommandPreviewAsync(tools, status => CommandPreview = status);
        }
        catch (Exception ex)
        {
            CommandPreview = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ChooseOutput()
    {
        if (View is null)
            return;
        var job = CurrentChoice;
        var path = await View.PickOutputPathAsync(job.OutputPath ?? job.DefaultOutputPath() ?? "export.mp4");
        if (path is null)
            return;
        // The save dialog has already asked about replacing an existing file.
        job.ConfirmedOutputPath = path;
        OutputPath = path;
    }

    [RelayCommand]
    private void UseAutomaticOutput() => OutputPath = null;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task Export()
    {
        if (_app.Tools is not { } tools)
        {
            ShowResult(_app.ToolsError ?? "ffmpeg not found", failed: true);
            return;
        }
        await CurrentJob.RunAsync(tools);
    }

    public ExportSession BeginJob(string title, string kind, Func<bool, string> progressText)
    {
        IsExporting = true;
        ExportFailed = false;
        CanReveal = false;
        ExportLog = null;
        ExportStatus = null;
        ExportProgress = 0;
        _progressText = progressText;
        ShowProgressText();
        return _session = new ExportSession(title, kind);
    }

    public void ReportJob(double percent)
    {
        ExportProgress = percent;
        ShowProgressText();
    }

    public void EndJob(string? output)
    {
        if (output is not null)
            _lastOutputPath = output;
        CanReveal = output is not null;
        IsExporting = false;
        IsExportPaused = false;
        _progressText = null;
        _session?.Dispose();
        _session = null;
        InvalidatePlanPreview();
    }

    private void ShowProgressText()
    {
        if (_progressText is { } text)
            ExportProgressText = text(IsExportPaused);
    }

    public void ShowResult(string message, bool failed, string? log = null)
    {
        ExportStatus = message;
        ExportFailed = failed;
        ExportProgressText = null;
        if (log is not null)
            ExportLog = log;
    }

    [RelayCommand(CanExecute = nameof(CanPauseExport))]
    private void PauseExport()
    {
        _session?.Pause();
        IsExportPaused = true;
        ShowProgressText();
    }

    [RelayCommand(CanExecute = nameof(IsExportPaused))]
    private void ResumeExport()
    {
        IsExportPaused = false;
        _session?.Resume();
        ShowProgressText();
    }

    [RelayCommand(CanExecute = nameof(IsExporting))]
    private void CancelExport() => _session?.Cancel();

    [RelayCommand]
    private void RevealOutput()
    {
        if (_lastOutputPath is not null && File.Exists(_lastOutputPath))
            View?.RevealInFileManager(_lastOutputPath);
    }

    public void Dispose()
    {
        _app.Presets.Changed -= OnPresetsChanged;
        _planTimer.Stop();
        _session?.Cancel();
    }
}
