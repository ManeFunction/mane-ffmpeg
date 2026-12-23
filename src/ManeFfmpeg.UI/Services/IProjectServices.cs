using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.UI.Services;

/// <summary>What an open project needs from the app: settings, presets, the tools and what they read from files.</summary>
public interface IProjectServices : IMediaAnalyzers
{
    SettingsStore Settings { get; }
    PresetStore Presets { get; }

    /// <summary>ffmpeg and ffprobe, or null while they aren't found.</summary>
    FfmpegTools? Tools { get; }

    /// <summary>Why there are no tools, or what's wrong with them.</summary>
    string? ToolsError { get; }

    /// <summary>Completes once ffmpeg has been looked for at startup (found or not).</summary>
    Task ToolsLocated { get; }

    /// <summary>The tools, or libmpv, were found again or changed.</summary>
    event EventHandler? ToolsChanged;

    /// <summary>libmpv is loaded, so there's a preview.</summary>
    bool MpvAvailable { get; }

    /// <summary>Shows a system notification, unless they're turned off in Settings.</summary>
    Task NotifyAsync(string title, string body);
}
