using System.Diagnostics;
using System.Reflection;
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
/// <param name="runningCopies">The running copies of the app, this one included; by default from the process list.</param>
/// <param name="newScriptDirectory">
/// Makes the folder for the script and its log, outside every folder the script deletes. By default a new one of this
/// user's only in the temporary folder: on Linux that is the shared /tmp, where another user could take a fixed name first.
/// </param>
public sealed class Uninstaller(
    IUninstallSupport platform,
    string? installed,
    IReadOnlyList<int> self,
    Func<IReadOnlyList<int>>? runningCopies = null,
    Func<string>? newScriptDirectory = null)
{
    /// <summary>Starts the uninstall from the command line (<see cref="UninstallCommand"/>).</summary>
    public const string CommandLineFlag = "--uninstall";

    /// <summary>The uninstaller of the running app; <paramref name="self"/> as in the constructor.</summary>
    public static Uninstaller ForThisApp(IReadOnlyList<int> self) =>
        new(Platform.Current.Uninstall, UpdateInstaller.InstalledPath(), self);

    /// <summary>What uninstalling deletes of the running copy; null when it doesn't run from a release package.</summary>
    public AppFiles? App => installed is not null ? platform.UninstallApp(installed) : null;

    /// <summary>
    /// Why the script couldn't delete the app, or null when it can. It runs after the app has quit, with nobody to tell,
    /// and by then everything else would be gone.
    /// </summary>
    private string? CannotDeleteAppReason()
    {
        if (App is not { } app)
            return null;
        // Deleting takes write access to the folder that holds what's deleted.
        var holder = app.Entries is null ? Path.GetDirectoryName(Path.GetFullPath(app.Folder)) ?? app.Folder : app.Folder;
        return UpdateInstaller.IsWritable(holder)
            ? null
            : $"You can't delete files in {holder}, so the app would stay. Nothing was removed. Uninstall from an account that " +
              "can, or move the app to a folder of your own first.";
    }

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
        var appLine = App is { } app
            ? app.Entries is null ? $"The app: {app.Folder}" : $"The app: {app.Folder} (your own files there stay)"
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
        (runningCopies ?? RunningAppProcesses)().Where(id => !self.Contains(id)).ToList();

    /// <summary>
    /// Processes of the app's executable, by name. Not this process's own name: run as <c>dotnet ManeFfmpeg.dll</c>,
    /// that is "dotnet", and every build server and language server would count as a copy. Copies run that way aren't
    /// found, which only matters while developing.
    /// </summary>
    private static IReadOnlyList<int> RunningAppProcesses()
    {
        var name = Assembly.GetEntryAssembly()?.GetName().Name ?? "ManeFfmpeg";
        var copies = Process.GetProcessesByName(name);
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
    private async Task<PreparedUninstall> PrepareAsync(bool keepSettings)
    {
        var app = App;
        var directory = (newScriptDirectory ?? NewScriptDirectory)();
        // Next to the script, since the log folder is one of the things it deletes.
        var log = Path.Combine(directory, "mane-ffmpeg-uninstall.log");
        AppLog.Write($"Uninstall: starting (keep settings: {keepSettings}, app: {app?.Folder ?? "not a release package"}); log in {log}");
        var problems = await RemoveSystemEntriesAsync(platform.UninstallSteps);
        var plan = new UninstallPlan(app, DataPaths(keepSettings), self, log);
        return new PreparedUninstall(problems, platform.WriteUninstallScript(directory, plan), log);
    }

    private static string NewScriptDirectory() => Directory.CreateTempSubdirectory("mane-ffmpeg-uninstall-").FullName;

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
    private void Start(PreparedUninstall prepared) => platform.StartDetachedScript(prepared.Script);

    /// <summary>
    /// The whole uninstall, for either front end: refuses while another copy runs or the app can't be deleted, asks, gets the app ready to quit,
    /// removes the system entries and writes the script, tells the user what stayed, and only then starts the script
    /// and quits. Returns whether the script started; when it returns false, nothing was removed unless
    /// <see cref="IUninstallFrontEnd.FailedAsync"/> said so.
    /// </summary>
    public async Task<bool> RunAsync(IUninstallFrontEnd frontEnd)
    {
        if (OtherCopies().Count > 0)
        {
            await frontEnd.RefuseAsync();
            return false;
        }
        if (CannotDeleteAppReason() is { } reason)
        {
            AppLog.Write($"Uninstall: {reason}");
            await frontEnd.FailedAsync(reason);
            return false;
        }
        if (await frontEnd.ConfirmAsync(this) is not { } keepSettings)
            return false;
        if (!await frontEnd.ReadyToQuitAsync())
        {
            AppLog.Write("Uninstall: cancelled while getting ready to quit");
            return false;
        }
        PreparedUninstall prepared;
        try
        {
            prepared = await PrepareAsync(keepSettings);
        }
        catch (Exception ex)
        {
            return await FailedAsync(frontEnd, ex);
        }
        await frontEnd.FinishAsync(prepared.Problems, prepared.Log);
        try
        {
            Start(prepared);
        }
        catch (Exception ex)
        {
            return await FailedAsync(frontEnd, ex);
        }
        frontEnd.Quit();
        return true;
    }

    private static async Task<bool> FailedAsync(IUninstallFrontEnd frontEnd, Exception ex)
    {
        AppLog.Write($"Uninstall: couldn't start: {ex}");
        await frontEnd.FailedAsync(ex.Message);
        return false;
    }
}

/// <summary>What the terminal and the Settings window each do for <see cref="Uninstaller.RunAsync"/>.</summary>
public interface IUninstallFrontEnd
{
    /// <summary>Another copy of the app runs: says to quit it first. Nothing is removed.</summary>
    Task RefuseAsync();

    /// <summary>
    /// Asks whether to keep the presets and settings and whether to go ahead, showing <see cref="Uninstaller.Describe"/>;
    /// returns whether to keep them, or null to remove nothing.
    /// </summary>
    Task<bool?> ConfirmAsync(Uninstaller uninstaller);

    /// <summary>Gets the app ready to quit (every window agrees to close); false removes nothing.</summary>
    Task<bool> ReadyToQuitAsync();

    /// <summary>
    /// The last moment with the user: shows what couldn't be removed and where the script logs. The script starts once
    /// this returns, and gives up when the app hasn't quit within a minute, so nothing may wait on the user after it.
    /// </summary>
    Task FinishAsync(IReadOnlyList<string> problems, string logPath);

    /// <summary>Says why uninstalling couldn't go on.</summary>
    Task FailedAsync(string message);

    /// <summary>Quits the app right away, so the script can delete it.</summary>
    void Quit();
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
/// <param name="Log">Where the script logs.</param>
public sealed record PreparedUninstall(IReadOnlyList<string> Problems, string Script, string Log);
