using ManeFfmpeg.Core.Ffmpeg;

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
    /// The program and arguments a menu item runs: this executable (the installed copy keeps its path across updates),
    /// or <c>dotnet ManeFfmpeg.dll</c> for a development build, with its DOTNET_ROOT.
    /// </summary>
    private static IReadOnlyList<string> QuickActionCommand(string presetId)
    {
        var processPath = Environment.ProcessPath ?? "";
        var command = new List<string>();
        if (Platform.AppExecutable(processPath) is null)
        {
            if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } dotnetRoot)
                command.AddRange(["env", $"DOTNET_ROOT={dotnetRoot}"]);
            command.AddRange([processPath, Path.GetFullPath(Environment.GetCommandLineArgs()[0])]);
        }
        else
        {
            command.Add(processPath);
        }
        command.AddRange([FileConversion.CommandLineFlag, presetId]);
        return command;
    }
}
