namespace ManeFfmpeg.Core.Platforms.Linux;

/// <summary>
/// Uninstalling: the right-click menu items, the .mfvp type and what install.sh put in ~/.local go while the app runs;
/// the script then deletes the bundle and the app's folders.
/// </summary>
public sealed partial class LinuxPlatform
{
    private static string IconFile => Path.Combine(DataHome, "icons", "hicolor", "512x512", "apps", "mane-ffmpeg.png");

    /// <summary>The command install.sh links to the app.</summary>
    private static string CommandLink => Path.Combine(Home, ".local", "bin", LinuxName);

    public override IReadOnlyList<string> UninstallDataPaths(bool keepSettings) =>
        // The log is in the cache folder.
        keepSettings ? [CacheDirectory] : [ConfigDirectory, CacheDirectory];

    public override string UninstallSystemEntriesSummary =>
        "its right-click menu items in Files, Dolphin, Nemo and Caja, the .mfvp file type, the app menu entry and icon, " +
        "and the mane-ffmpeg command";

    public override async Task<IReadOnlyList<string>> RemoveSystemEntriesAsync()
    {
        var problems = new List<string>();
        // Every file manager's folder, installed or not: one removed since may still hold items.
        UninstallSteps.Try(problems, "remove the right-click menu items",
            () => new LinuxQuickActions(QuickActionLocations(), QuickActionCommand).RemoveAll());
        await UninstallSteps.TryAsync(problems, "unregister .mfvp projects", UnregisterProjectFilesAsync);
        UninstallSteps.Try(problems, "remove the app menu entry, icon and command", () =>
        {
            File.Delete(DesktopFile);
            File.Delete(IconFile);
            // Only the link install.sh made: a mane-ffmpeg of the user's own stays.
            if (new FileInfo(CommandLink).LinkTarget is not null)
                File.Delete(CommandLink);
        });
        await UninstallSteps.TryAsync(problems, "refresh the app menu",
            () => RunAsync("update-desktop-database", Path.GetDirectoryName(DesktopFile)!));
        return problems;
    }

    /// <summary>
    /// The whole bundle: ~/.local/opt/mane-ffmpeg for the standard install, or the unpacked mane-ffmpeg folder (with its
    /// install.sh) the app runs from. Just app/ when it's anywhere else.
    /// </summary>
    public override string UninstallAppPath(string installed)
    {
        var bundle = Path.GetDirectoryName(Path.GetFullPath(installed).TrimEnd('/'))!;
        return RunsInstaller(installed) || File.Exists(Path.Combine(bundle, "install.sh")) ? bundle : installed;
    }
}
