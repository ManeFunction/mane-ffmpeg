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

    public override IReadOnlyList<string> UninstallDataPaths(bool keepSettings)
    {
        List<string> paths =
        [
            CacheDirectory,
            LogDirectory,
            Path.Combine(Home, "Library", "Saved Application State", BundleIdentifier + ".savedState"),
        ];
        if (!keepSettings)
        {
            paths.Add(ConfigDirectory);
            paths.Add(Path.Combine(Home, "Library", "Preferences", BundleIdentifier + ".plist"));
        }
        return paths;
    }

    public override IReadOnlyList<UninstallStep> UninstallSteps =>
    [
        new("Quick Actions in Finder", () => FinderQuickActions.RemoveAll()),
        new("Project file type (.mfvp)", async () =>
        {
            if (CanRegisterProjectFiles && await IsProjectFileHandlerAsync())
                await UnregisterProjectFilesAsync();
        }),
    ];

    public override AppFiles UninstallApp(string installed) => new(installed);

    protected override string BeforeAppRemovedScript => $"{Quote(LsRegister)} -u \"$app\" 2>/dev/null || true";
}
