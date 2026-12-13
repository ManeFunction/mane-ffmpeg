using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// Which Export frames formats an ffmpeg writes, which of those that need a full build (WebP, JPEG XL) it's missing,
/// and how to get them: an install from the app, or else a hint.
/// </summary>
/// <param name="Encoders">The ffmpeg's video encoders; empty when they're unknown (then every format counts as written).</param>
/// <param name="CanInstall">The platform's installer offers an ffmpeg that writes every format.</param>
/// <param name="Hint">How to get such an ffmpeg where it can't be installed from the app.</param>
public sealed record ImageFormatSupport(IReadOnlySet<string> Encoders, bool CanInstall = false, string? Hint = null)
{
    /// <summary>The encoders are known.</summary>
    public bool IsKnown => Encoders.Count > 0;

    /// <summary>The ffmpeg writes <paramref name="format"/> (or its encoders are unknown).</summary>
    public bool Writes(ImageFormat format) => !IsKnown || Encoders.Contains(format.Encoder);

    /// <summary>The formats that need a full build and this ffmpeg can't write; none when its encoders are unknown.</summary>
    public IReadOnlyList<ImageFormat> Missing => [.. FrameExport.Formats.Where(f => f.NeedsFullBuild && !Writes(f))];

    /// <summary>"WebP or JPEG XL": the missing formats' names.</summary>
    public string MissingNames => string.Join(" or ", Missing.Select(f => f.Name));

    /// <summary>The ffmpeg is known to write every format.</summary>
    public bool WritesAll => IsKnown && Missing.Count == 0;

    /// <summary>What <paramref name="tools"/>' ffmpeg writes, on this platform; unknown encoders without one.</summary>
    public static async Task<ImageFormatSupport> OfAsync(FfmpegTools? tools)
    {
        var encoders = tools is null ? new HashSet<string>() : await FfmpegEncoders.OfTypeAsync(tools, EncoderType.Video);
        var platform = Platform.Current;
        return new ImageFormatSupport(encoders, platform.ToolInstaller?.FfmpegBuilds.Any(b => b.WritesAllImageFormats) == true,
            platform.ImageFormatsHint);
    }
}
