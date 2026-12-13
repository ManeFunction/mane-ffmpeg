namespace ManeFfmpeg.Core.Platforms;

/// <summary>An ffmpeg the platform's package manager can install (see <see cref="IToolInstaller.FfmpegBuilds"/>).</summary>
/// <param name="Name">"Standard", "With WebP and JPEG XL".</param>
/// <param name="Package">What <see cref="IToolInstaller.InstallAsync"/> is given to install it.</param>
/// <param name="Description">What it is and how long it takes, for the install dialog.</param>
/// <param name="WritesAllImageFormats">It has libwebp and libjxl, so Export frames can write WebP and JPEG XL.</param>
/// <param name="InstallingHint">Shown while it installs, in place of the installer's usual hint.</param>
public sealed record FfmpegBuild(string Name, string Package, string Description, bool WritesAllImageFormats, string? InstallingHint = null)
{
    /// <summary>The encoders that only some ffmpeg builds have, for the picture formats that need them.</summary>
    public static IReadOnlyList<(string Encoder, string Format)> ImageEncoders { get; } =
        [("libwebp", "WebP"), ("libjxl", "JPEG XL")];

    /// <summary>The picture formats an ffmpeg with <paramref name="encoders"/> can't write; none when they're unknown.</summary>
    public static IReadOnlyList<string> MissingImageFormats(IReadOnlySet<string>? encoders) =>
        encoders is not { Count: > 0 } ? [] : [.. ImageEncoders.Where(e => !encoders.Contains(e.Encoder)).Select(e => e.Format)];
}
