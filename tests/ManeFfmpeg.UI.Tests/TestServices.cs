using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.Tests;

/// <summary>Skips the test when no ffmpeg is installed.</summary>
public sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        if (TestServices.InstalledTools is null)
            Skip = "ffmpeg/ffprobe not found";
    }
}

/// <summary>The app's part of a project, with settings and presets of its own in <paramref name="directory"/>; no libmpv.</summary>
internal sealed class TestServices(string directory, FfmpegTools? tools = null) : IProjectServices
{
    private static readonly Lazy<FfmpegTools?> Installed = new(() => Task.Run(() => FfmpegLocator.LocateAsync()).GetAwaiter().GetResult());

    public static FfmpegTools? InstalledTools => Installed.Value;

    private readonly ProbeService? _probes = tools is null ? null : new ProbeService(tools);

    public SettingsStore Settings { get; } = new(Path.Combine(directory, "settings.json"));
    public PresetStore Presets { get; } = new(Path.Combine(directory, "presets.json"));
    public FfmpegTools? Tools => tools;
    public string? ToolsError => tools is null ? "No ffmpeg in this test." : null;
    public Task ToolsLocated => Task.CompletedTask;
    public bool MpvAvailable => false;
    public WaveformService? Waveforms { get; } = tools is null ? null : new WaveformService(tools);
    public KeyframeService? Keyframes { get; } = tools is null ? null : new KeyframeService(tools);
    public AudioBreakService? AudioBreaks { get; } = tools is null ? null : new AudioBreakService(tools);

    public List<string> Notified { get; } = [];

    public event EventHandler? ToolsChanged
    {
        add { }
        remove { }
    }

    public Task<MediaInfo> ProbeAsync(string path) =>
        _probes?.GetAsync(path) ?? Task.FromException<MediaInfo>(new FfprobeException(ToolsError!));

    public Task NotifyAsync(string title, string body)
    {
        Notified.Add(title);
        return Task.CompletedTask;
    }
}
