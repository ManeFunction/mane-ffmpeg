namespace ManeFfmpeg.Core.Platforms.Linux;

/// <summary>
/// Uninstalling: the right-click menu items, the .mfvp type and what install.sh put in ~/.local go while the app runs;
/// the script then deletes the bundle and the app's folders.
/// </summary>
public sealed partial class LinuxPlatform
{
    private static string IconFileIn(string dataHome) => Path.Combine(dataHome, "icons", "hicolor", "512x512", "apps", "mane-ffmpeg.png");

    /// <summary>The command install.sh links to the app.</summary>
    private static string CommandLink => Path.Combine(Home, ".local", "bin", LinuxName);

    public override IReadOnlyList<string> UninstallDataPaths(bool keepSettings) =>
        // The log is in the cache folder.
        keepSettings ? [CacheDirectory] : [ConfigDirectory, CacheDirectory];

    public override IReadOnlyList<UninstallStep> UninstallSteps =>
    [
        // Every file manager's folder, installed or not: one removed since may still hold items.
        new("Right-click menu items in Files, Dolphin, Nemo and Caja",
            () => new LinuxQuickActions(QuickActionLocations(), QuickActionCommand).RemoveAll()),
        new("Project file type (.mfvp)", UnregisterProjectFilesAsync),
        new("App menu entry and icon, and the mane-ffmpeg command", async () =>
        {
            var files = EntryHomes.SelectMany(home => new[] { DesktopFileIn(home), IconFileIn(home) }).ToList();
            // Only the link install.sh made: a mane-ffmpeg of the user's own stays.
            if (new FileInfo(CommandLink).LinkTarget is not null)
                files.Add(CommandLink);
            DeleteFiles([.. files]);
            await RunAsync("update-desktop-database", Path.GetDirectoryName(DesktopFile)!);
        }),
    ];

    /// <summary>
    /// Deletes every one of <paramref name="files"/> that is there (the app may never have been installed, so not even
    /// their folders have to be), then throws if some couldn't be.
    /// </summary>
    internal static void DeleteFiles(params string[] files)
    {
        var problems = new List<string>();
        foreach (var file in files)
        {
            try
            {
                File.Delete(file);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add(ex.Message);
            }
        }
        if (problems.Count > 0)
            throw new IOException(string.Join(" ", problems));
    }

    /// <summary>What the release tarball holds next to app/ (scripts/package-linux.sh).</summary>
    private static readonly string[] BundleFiles = ["install.sh", "mane-ffmpeg.png", "mane-ffmpeg.desktop", "mane-ffmpeg-mime.xml"];

    /// <summary>
    /// app/ in ~/.local/opt/mane-ffmpeg for the standard install; the tarball's own files when the app runs from where it
    /// was unpacked, which may be a folder the user keeps other things in; just app/ when it's anywhere else.
    /// </summary>
    public override AppFiles UninstallApp(string installed)
    {
        var app = Path.GetFullPath(installed).TrimEnd('/');
        var bundle = Path.GetDirectoryName(app)!;
        if (RunsInstaller(app))
            return new AppFiles(bundle, [AppFolder]);
        // Any install.sh could be there; all four together are ours.
        return BundleFiles.All(name => File.Exists(Path.Combine(bundle, name)))
            ? new AppFiles(bundle, [AppFolder, .. BundleFiles])
            : new AppFiles(app);
    }
}
