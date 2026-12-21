namespace ManeFfmpeg.Core.Platforms.Mac;

/// <summary>
/// Uninstalling: the Quick Actions and the .mfvp default go while the app runs; the script then unregisters the bundle
/// from Launch Services and deletes it with the app's folders in ~/Library.
/// </summary>
public sealed partial class MacPlatform
{
    /// <summary>The bundle's CFBundleIdentifier (scripts/package-macos.sh), which names its files in ~/Library.</summary>
    internal const string BundleIdentifier = "com.manefunction.maneffmpeg";

    private const string LsRegister =
        "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister";

    public override IReadOnlyList<string> UninstallDataPaths(bool keepSettings) =>
    [
        .. keepSettings
            ? Array.Empty<string>()
            : [ConfigDirectory, Path.Combine(Home, "Library", "Preferences", BundleIdentifier + ".plist")],
        CacheDirectory,
        LogDirectory,
        Path.Combine(Home, "Library", "Saved Application State", BundleIdentifier + ".savedState"),
    ];

    public override string UninstallSystemEntriesSummary => "the Quick Actions it added to Finder and its .mfvp file type";

    public override async Task<IReadOnlyList<string>> RemoveSystemEntriesAsync()
    {
        var problems = new List<string>();
        UninstallSteps.Try(problems, "remove the Quick Actions", () => QuickActions!.RemoveAll());
        await UninstallSteps.TryAsync(problems, "unregister .mfvp projects", async () =>
        {
            if (CanRegisterProjectFiles && await IsProjectFileHandlerAsync())
                await UnregisterProjectFilesAsync();
        });
        return problems;
    }

    public override string UninstallAppPath(string installed) => installed;

    protected override string BeforeAppRemovedScript => $"{Quote(LsRegister)} -u \"$app\" 2>/dev/null || true";
}
