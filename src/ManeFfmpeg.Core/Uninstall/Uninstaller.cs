using System.Diagnostics;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.Core.Updates;

namespace ManeFfmpeg.Core.Uninstall;

/// <summary>
/// Removes the app and everything it made: right-click menu items, the .mfvp file type and the platform's other
/// entries go first, while the app runs (<see cref="IPlatform.UninstallSteps"/>); then a script deletes the
/// app's folders and the app itself once it has quit, like an update replaces it (<see cref="IPlatform.WriteUninstallScript"/>).
/// ffmpeg, libmpv and the package managers stay, as do the user's projects and videos.
/// </summary>
public static class Uninstaller
{
    /// <summary>Starts the uninstall from the command line (<see cref="UninstallCommand"/>).</summary>
    public const string CommandLineFlag = "--uninstall";

    /// <summary>The script's output: in the temporary folder, since the log folder is one of the things it deletes.</summary>
    public static string LogPath => Path.Combine(Path.GetTempPath(), "mane-ffmpeg-uninstall.log");

    /// <summary>Where the script goes: outside every folder it deletes.</summary>
    private static string ScriptDirectory => Path.GetTempPath();

    /// <summary>What uninstalling deletes of the running copy; null when it doesn't run from a release package.</summary>
    public static string? AppPath() =>
        UpdateInstaller.InstalledPath() is { } installed ? Platform.Current.UninstallAppPath(installed) : null;

    /// <summary>The folders and files the script deletes besides the app.</summary>
    public static IReadOnlyList<string> DataPaths(bool keepSettings) =>
        Platform.Current.UninstallDataPaths(keepSettings).Append(AppPaths.TempDirectory).Distinct().ToList();

    /// <summary>
    /// What uninstalling removes and what it leaves, for the confirmation. <paramref name="keepSettings"/> is null
    /// while the user can still choose.
    /// </summary>
    public static string Describe(bool? keepSettings, string? app)
    {
        var settings = keepSettings switch
        {
            true => "Caches, logs and temporary files (your presets and settings stay)",
            false => "Your presets and settings, caches, logs and temporary files",
            null => "Your presets and settings (unless you keep them), caches, logs and temporary files",
        };
        var appLine = app is not null
            ? $"The app: {app}"
            : $"Not the app's own files: this copy doesn't run from a release package ({Environment.ProcessPath})";
        return string.Join("\n",
        [
            "This removes:",
            .. Platform.Current.UninstallSteps.Select(step => $"• {step.What}"),
            $"• {settings}",
            $"• {appLine}",
            "",
            "ffmpeg, libmpv and other tools stay installed, and your projects and videos aren't touched.",
        ]);
    }

    /// <summary>
    /// Running copies of the app other than <paramref name="self"/> (this process, and the one it was relaunched from):
    /// a conversion from the right-click menu, say. Their files can't be deleted while they run.
    /// </summary>
    public static IReadOnlyList<int> OtherCopies(IReadOnlyList<int> self)
    {
        using var current = Process.GetCurrentProcess();
        var copies = Process.GetProcessesByName(current.ProcessName);
        try
        {
            return copies.Select(p => p.Id).Where(id => !self.Contains(id)).ToList();
        }
        finally
        {
            foreach (var copy in copies)
                copy.Dispose();
        }
    }

    /// <summary>
    /// Removes the system entries and writes the script that deletes the rest once every process in
    /// <paramref name="waitFor"/> has exited. Returns what couldn't be removed now (the script deletes the rest anyway).
    /// Throws when the script can't be written, with nothing deleted but the system entries.
    /// </summary>
    /// <remarks>
    /// The script gives up when the app hasn't quit within a minute, so the caller starts it with <see cref="Start"/>
    /// only once nothing waits on the user any more, just before quitting.
    /// </remarks>
    public static async Task<PreparedUninstall> PrepareAsync(bool keepSettings, IReadOnlyList<int> waitFor)
    {
        var platform = Platform.Current;
        var app = AppPath();
        AppLog.Write($"Uninstall: starting (keep settings: {keepSettings}, app: {app ?? "not a release package"}); log in {LogPath}");
        var problems = await RemoveSystemEntriesAsync(platform.UninstallSteps);
        var plan = new UninstallPlan(app, DataPaths(keepSettings), waitFor, LogPath);
        return new PreparedUninstall(problems, platform.WriteUninstallScript(ScriptDirectory, plan));
    }

    /// <summary>Runs every step, even after one failed; returns what each failure left, one line each.</summary>
    private static async Task<IReadOnlyList<string>> RemoveSystemEntriesAsync(IReadOnlyList<UninstallStep> steps)
    {
        var problems = new List<string>();
        foreach (var step in steps)
        {
            try
            {
                await step.Run();
            }
            catch (Exception ex)
            {
                var problem = $"Not removed: {step.What} ({ex.Message})";
                AppLog.Write($"Uninstall: {problem}");
                problems.Add(problem);
            }
        }
        return problems;
    }

    /// <summary>Starts the script from <see cref="PrepareAsync"/>; the caller quits next. Throws when it can't start.</summary>
    public static void Start(PreparedUninstall prepared) => Platform.Current.StartUpdateScript(prepared.Script);
}

/// <summary>An uninstall whose system entries are gone and whose script waits to be started.</summary>
/// <param name="Problems">What couldn't be removed, one line each.</param>
/// <param name="Script">The script that deletes the rest once the app has quit.</param>
public sealed record PreparedUninstall(IReadOnlyList<string> Problems, string Script);
