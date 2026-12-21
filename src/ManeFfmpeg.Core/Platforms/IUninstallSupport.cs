namespace ManeFfmpeg.Core.Platforms;

/// <summary>What a platform does for <see cref="Uninstall.Uninstaller"/> (<see cref="IPlatform.Uninstall"/>).</summary>
public interface IUninstallSupport
{
    /// <summary>
    /// The folders and files the app keeps for the user: settings and presets, caches, logs, saved window state. With
    /// <paramref name="keepSettings"/>, the settings and presets stay.
    /// </summary>
    IReadOnlyList<string> UninstallDataPaths(bool keepSettings);

    /// <summary>
    /// What the app registered with the system, to remove while the app still runs: every preset's right-click menu
    /// item, the .mfvp file type, and the platform's own entries.
    /// </summary>
    IReadOnlyList<UninstallStep> UninstallSteps { get; }

    /// <summary>What uninstalling deletes of the copy whose <see cref="IPlatform.UpdateInstalledPath"/> is <paramref name="installed"/>.</summary>
    string UninstallAppPath(string installed);

    /// <summary>Writes the script that deletes the app and its files once it has quit (see <see cref="UninstallPlan"/>); returns its path.</summary>
    string WriteUninstallScript(string directory, UninstallPlan plan);

    /// <summary>Starts a script from <see cref="WriteUninstallScript"/> in the background; it outlives this process.</summary>
    void StartDetachedScript(string script);
}
