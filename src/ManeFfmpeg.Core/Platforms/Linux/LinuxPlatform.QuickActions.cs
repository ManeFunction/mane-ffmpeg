namespace ManeFfmpeg.Core.Platforms.Linux;

/// <summary>Presets in the right-click menu of Nautilus, Dolphin, Nemo and Caja (<see cref="LinuxQuickActions"/>).</summary>
public sealed partial class LinuxPlatform
{
    private IQuickActions? _quickActions;
    private bool _quickActionsChecked;

    /// <summary>Null, which hides the button, when none of the file managers is installed.</summary>
    public override IQuickActions? QuickActions
    {
        get
        {
            if (_quickActionsChecked)
                return _quickActions;
            _quickActionsChecked = true;
            var locations = new LinuxQuickActions.Location[]
            {
                new(LinuxFileManager.Nautilus, Path.Combine(DataHome, "nautilus", "scripts"), Executables.Find("nautilus") is not null),
                new(LinuxFileManager.Dolphin, Path.Combine(DataHome, "kio", "servicemenus"), Executables.Find("dolphin") is not null),
                new(LinuxFileManager.Nemo, Path.Combine(DataHome, "nemo", "actions"), Executables.Find("nemo") is not null),
                new(LinuxFileManager.Caja, Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "caja", "scripts"), Executables.Find("caja") is not null),
            };
            return _quickActions = locations.Any(l => l.Installed) ? new LinuxQuickActions(locations, QuickActionCommand) : null;
        }
    }

    /// <summary>
    /// The program and arguments a menu item runs (<see cref="Platform.QuickActionCommand"/>; the installed copy keeps
    /// its path across updates), with a development build's DOTNET_ROOT.
    /// </summary>
    private static IReadOnlyList<string> QuickActionCommand(string presetId) =>
        Platform.DevelopmentDotnetRoot is { } root
            ? ["env", $"DOTNET_ROOT={root}", .. Platform.QuickActionCommand(presetId)]
            : Platform.QuickActionCommand(presetId);
}
