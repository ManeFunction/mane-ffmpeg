using System.Diagnostics;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.Core.Updates;

namespace ManeFfmpeg.Core.Uninstall;

/// <summary>
/// Removes the app and everything it made: right-click menu items, the .mfvp file type and the platform's other
/// entries go first, while the app runs (<see cref="IUninstallSupport.UninstallSteps"/>); then a script deletes the
/// app's folders and the app itself once it has quit, like an update replaces it (<see cref="IUninstallSupport.WriteUninstallScript"/>).
/// ffmpeg, libmpv and the package managers stay, as do the user's projects and videos.
/// </summary>
/// <param name="platform">The platform's part.</param>
/// <param name="installed">The release package the app runs from (<see cref="UpdateInstaller.InstalledPath"/>), or null.</param>
/// <param name="self">This process, and the one it was relaunched from: the script waits for them, and they aren't other copies.</param>
/// <param name="scriptDirectory">Where the script and its log go: outside every folder the script deletes.</param>
/// <param name="runningCopies">The running copies of the app, this one included; by default from the process list.</param>
public sealed class Uninstaller(
    IUninstallSupport platform,
    string? installed,
    IReadOnlyList<int> self,
    string scriptDirectory,
    Func<IReadOnlyList<int>>? runningCopies = null)
{
    /// <summary>Starts the uninstall from the command line (<see cref="UninstallCommand"/>).</summary>
    public const string CommandLineFlag = "--uninstall";

    /// <summary>The uninstaller of the running app; <paramref name="self"/> as in the constructor.</summary>
    public static Uninstaller ForThisApp(IReadOnlyList<int> self) =>
        new(Platform.Current.Uninstall, UpdateInstaller.InstalledPath(), self, Path.GetTempPath());

    /// <summary>The script's output: next to it, since the log folder is one of the things it deletes.</summary>
    public string LogPath => Path.Combine(scriptDirectory, "mane-ffmpeg-uninstall.log");

    /// <summary>What uninstalling deletes of the running copy; null when it doesn't run from a release package.</summary>
    public string? AppPath => installed is not null ? platform.UninstallAppPath(installed) : null;

    /// <summary>The folders and files the script deletes besides the app.</summary>
    public IReadOnlyList<string> DataPaths(bool keepSettings) =>
        platform.UninstallDataPaths(keepSettings).Append(AppPaths.TempDirectory).Distinct().ToList();

    /// <summary>What uninstalling removes and what it leaves, for the confirmation.</summary>
    public string Describe(SettingsChoice settings)
    {
        var settingsLine = settings switch
        {
            SettingsChoice.Keep => "Caches, logs and temporary files (your presets and settings stay)",
            SettingsChoice.Remove => "Your presets and settings, caches, logs and temporary files",
            _ => "Your presets and settings (unless you keep them), caches, logs and temporary files",
        };
        var appLine = AppPath is { } app
            ? $"The app: {app}"
            : $"Not the app's own files: this copy doesn't run from a release package ({Environment.ProcessPath})";
        return string.Join("\n",
        [
            "This removes:",
            .. platform.UninstallSteps.Select(step => $"• {step.What}"),
            $"• {settingsLine}",
            $"• {appLine}",
            "",
            "ffmpeg, libmpv and other tools stay installed, and your projects and videos aren't touched.",
        ]);
    }

    /// <summary>
    /// Running copies of the app other than this one: a conversion from the right-click menu, say. Their files can't
    /// be deleted while they run.
    /// </summary>
    public IReadOnlyList<int> OtherCopies() =>
        (runningCopies ?? ProcessesNamedLikeThisOne)().Where(id => !self.Contains(id)).ToList();

    private static IReadOnlyList<int> ProcessesNamedLikeThisOne()
    {
        using var current = Process.GetCurrentProcess();
        var copies = Process.GetProcessesByName(current.ProcessName);
        try
        {
            return copies.Select(p => p.Id).ToList();
        }
        finally
        {
            foreach (var copy in copies)
                copy.Dispose();
        }
    }

    /// <summary>
    /// Removes the system entries and writes the script that deletes the rest once this process (and
    /// <c>self</c>'s others) has exited. Returns what couldn't be removed now (the script deletes the rest anyway).
    /// Throws when the script can't be written, with nothing deleted but the system entries.
    /// </summary>
    /// <remarks>
    /// The script gives up when the app hasn't quit within a minute, so the caller starts it with <see cref="Start"/>
    /// only once nothing waits on the user any more, just before quitting.
    /// </remarks>
    public async Task<PreparedUninstall> PrepareAsync(bool keepSettings)
    {
        var app = AppPath;
        AppLog.Write($"Uninstall: starting (keep settings: {keepSettings}, app: {app ?? "not a release package"}); log in {LogPath}");
        var problems = await RemoveSystemEntriesAsync(platform.UninstallSteps);
        var plan = new UninstallPlan(app, DataPaths(keepSettings), self, LogPath);
        return new PreparedUninstall(problems, platform.WriteUninstallScript(scriptDirectory, plan));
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
    public void Start(PreparedUninstall prepared) => platform.StartUpdateScript(prepared.Script);
}

/// <summary>Whether uninstalling keeps the presets and settings, for <see cref="Uninstaller.Describe"/>.</summary>
public enum SettingsChoice
{
    /// <summary>The user can still choose (a checkbox next to the text).</summary>
    NotChosen,
    Keep,
    Remove,
}

/// <summary>An uninstall whose system entries are gone and whose script waits to be started.</summary>
/// <param name="Problems">What couldn't be removed, one line each.</param>
/// <param name="Script">The script that deletes the rest once the app has quit.</param>
public sealed record PreparedUninstall(IReadOnlyList<string> Problems, string Script);
