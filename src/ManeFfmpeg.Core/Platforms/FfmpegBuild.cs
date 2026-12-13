namespace ManeFfmpeg.Core.Platforms;

/// <summary>An ffmpeg the platform's package manager can install (see <see cref="IToolInstaller.FfmpegBuilds"/>).</summary>
/// <param name="Name">"Standard", "With WebP and JPEG XL".</param>
/// <param name="Package">What <see cref="IToolInstaller.InstallAsync"/> is given to install it.</param>
/// <param name="Description">What it is and how long it takes, for the install dialog.</param>
/// <param name="WritesAllImageFormats">It has libwebp and libjxl, so Export frames can write WebP and JPEG XL.</param>
/// <param name="InstallingHint">Shown while it installs, in place of the installer's usual hint.</param>
public sealed record FfmpegBuild(string Name, string Package, string Description, bool WritesAllImageFormats, string? InstallingHint = null);
