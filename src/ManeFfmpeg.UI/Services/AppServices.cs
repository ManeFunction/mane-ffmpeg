using System.Collections.Concurrent;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Mpv;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.Services;

/// <summary>App-wide state shared by every window: settings, presets, located tools and media caches.</summary>
public sealed class AppServices : IMediaAnalyzers
{
    private readonly ConcurrentDictionary<string, (long Size, DateTime Write, Task<MediaInfo> Task)> _probes = new();

    public static AppServices Instance { get; } = new();

    public SettingsStore Settings { get; } = new();
    public PresetStore Presets { get; } = new();

    public FfmpegTools? Tools { get; private set; }
    public string? ToolsError { get; private set; }
    public KeyframeService? Keyframes { get; private set; }
    public WaveformService? Waveforms { get; private set; }
    public AudioBreakService? AudioBreaks { get; private set; }

    public bool MpvAvailable => MpvLibrary.IsLoaded;

    private readonly TaskCompletionSource _toolsLocated = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Raised on the thread that called <see cref="LocateToolsAsync"/> once tools are (re)located. Listeners also check
    /// for libmpv then, so call <see cref="LoadMpv"/> first when it may have been installed.
    /// </summary>
    public event EventHandler? ToolsChanged;

    /// <summary>
    /// Completes once ffmpeg has been looked for at startup (found or not). Files opened before that (Open With,
    /// a drop right after launch) wait for it instead of finding no tools.
    /// </summary>
    public Task ToolsLocated => _toolsLocated.Task;

    public async Task LocateToolsAsync()
    {
        var s = Settings.Current;
        var tools = await FfmpegLocator.LocateAsync(s.FfmpegPath, s.FfprobePath);
        var changed = tools != Tools;
        Tools = tools;
        ToolsError = tools is null
            ? Platform.Current.FfmpegMissingHint
            : tools.IsTooOld ? $"{tools.VersionText} is older than {FfmpegTools.Minimum}; some features may fail."
            : tools.KnownIssue;
        // Applying settings locates the tools again; the same tools keep what they've already analyzed.
        if (changed)
        {
            Keyframes = tools is null ? null : new KeyframeService(tools);
            Waveforms = tools is null ? null : new WaveformService(tools);
            AudioBreaks = tools is null ? null : new AudioBreakService(tools);
            _probes.Clear();
        }
        _toolsLocated.TrySetResult();
        ToolsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows a system notification, unless they're turned off in Settings.</summary>
    public async Task NotifyAsync(string title, string body)
    {
        if (Settings.Current.Notifications)
            await Platform.Current.NotifyAsync(title, body);
    }

    public void LoadMpv() => MpvLibrary.TryLoad(Settings.Current.LibMpvPath);

    /// <summary>Probes a file once per (size, modification time).</summary>
    public Task<MediaInfo> ProbeAsync(string path)
    {
        if (Tools is null)
            return Task.FromException<MediaInfo>(new FfprobeException(ToolsError ?? "ffprobe isn't available."));
        var info = new FileInfo(path);
        if (!info.Exists)
            return Task.FromException<MediaInfo>(new FileNotFoundException("File not found.", path));
        if (_probes.TryGetValue(path, out var entry) && entry.Size == info.Length && entry.Write == info.LastWriteTimeUtc
            && !entry.Task.IsFaulted)
            return entry.Task;
        var task = new Ffprobe(Tools).ProbeAsync(path);
        _probes[path] = (info.Length, info.LastWriteTimeUtc, task);
        return task;
    }
}
