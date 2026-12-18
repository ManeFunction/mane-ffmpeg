using ManeFfmpeg.Core.Platforms.Linux;
using ManeFfmpeg.Core.Platforms.Mac;
using ManeFfmpeg.Core.Platforms.Windows;

namespace ManeFfmpeg.Core.Platforms;

/// <summary>
/// The <see cref="IPlatform"/> this process runs on. The one place that checks the operating system; tests that need
/// another platform's rules create its implementation directly.
/// </summary>
public static class Platform
{
    private static readonly Lazy<IPlatform> Detected = new(Detect);

    public static IPlatform Current => Detected.Value;

    /// <summary>
    /// The app's own executable: <see cref="Environment.ProcessPath"/>, or null when it's <c>dotnet</c> running
    /// <c>ManeFfmpeg.dll</c> (<c>dotnet run</c>), which nothing should register or replace.
    /// </summary>
    public static string? RunningExecutable => AppExecutable(Environment.ProcessPath);

    /// <summary><paramref name="processPath"/>, or null when it's missing or the <c>dotnet</c> host.</summary>
    internal static string? AppExecutable(string? processPath) =>
        processPath is not null && Path.GetFileNameWithoutExtension(processPath) != "dotnet" ? processPath : null;

    /// <summary>
    /// The program and arguments that start this app again from anywhere: its executable, or <c>dotnet</c> with the
    /// full path of <c>ManeFfmpeg.dll</c> for a development build.
    /// </summary>
    public static IReadOnlyList<string> SelfCommand() =>
        SelfCommand(Environment.ProcessPath, Environment.GetCommandLineArgs()[0]);

    internal static IReadOnlyList<string> SelfCommand(string? processPath, string entryAssembly) =>
        AppExecutable(processPath) is { } executable ? [executable] : [processPath ?? "dotnet", Path.GetFullPath(entryAssembly)];

    /// <summary>
    /// The DOTNET_ROOT a development build runs with, which a command started outside this process (from a file
    /// manager's menu) has to set itself; null for the packaged app, or when it isn't set.
    /// </summary>
    public static string? DevelopmentDotnetRoot =>
        RunningExecutable is null && Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : null;

    /// <summary>The program and arguments a file manager's menu item runs for a preset; the files come after them.</summary>
    internal static IReadOnlyList<string> QuickActionCommand(string presetId) =>
        [.. SelfCommand(), Ffmpeg.FileConversion.CommandLineFlag, presetId];

    private static IPlatform Detect()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsPlatform();
        if (OperatingSystem.IsMacOS())
            return new MacPlatform();
        // Linux, and other Unix systems, which are close enough for a best effort.
        return new LinuxPlatform();
    }
}
