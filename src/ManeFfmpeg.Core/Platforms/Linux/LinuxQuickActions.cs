using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Platforms.Linux;

/// <summary>The file managers whose right-click menu can hold presets.</summary>
public enum LinuxFileManager
{
    /// <summary>GNOME Files: an executable script under Scripts → Mane FFmpeg.</summary>
    Nautilus,

    /// <summary>KDE: a service menu under Mane FFmpeg, for videos only.</summary>
    Dolphin,

    /// <summary>Cinnamon: an action at the menu's top level, for videos only.</summary>
    Nemo,

    /// <summary>MATE: an executable script under Scripts → Mane FFmpeg, like Nautilus.</summary>
    Caja,
}

/// <summary>
/// Presets in the right-click menu of Linux file managers, which have no shared way to add one: each gets the file its
/// file manager reads. Every file only holds the preset's id, so the preset runs as it is when it's chosen, and a
/// rename rewrites the files. Nautilus and Caja show scripts for any file, the others only for videos.
/// </summary>
/// <param name="locations">Where each file manager's items go, and whether it's installed (new items only go there).</param>
/// <param name="commandFor">The program and arguments that start the app for a preset id; the files come after them.</param>
[UnsupportedOSPlatform("windows")]
public sealed partial class LinuxQuickActions(
    IReadOnlyList<LinuxQuickActions.Location> locations, Func<string, IReadOnlyList<string>> commandFor) : IQuickActions
{
    /// <param name="Directory">
    /// The folder the file manager reads: its scripts folder for Nautilus and Caja (the items go into a "Mane FFmpeg"
    /// folder in it), ~/.local/share/kio/servicemenus for Dolphin, ~/.local/share/nemo/actions for Nemo.
    /// </param>
    public sealed record Location(LinuxFileManager FileManager, string Directory, bool Installed)
    {
        /// <summary>
        /// Whether the items are scripts in a "Mane FFmpeg" folder, named after the preset (Nautilus, Caja), rather than
        /// desktop files named after its id (Dolphin, Nemo).
        /// </summary>
        internal bool IsScripts => FileManager switch
        {
            LinuxFileManager.Nautilus or LinuxFileManager.Caja => true,
            LinuxFileManager.Dolphin or LinuxFileManager.Nemo => false,
            _ => throw Unknown(FileManager),
        };

        /// <summary>Where the menu is, as the presets window says it.</summary>
        internal string Label => FileManager switch
        {
            LinuxFileManager.Nautilus => $"Files (Scripts → {Submenu})",
            LinuxFileManager.Dolphin => $"Dolphin ({Submenu})",
            LinuxFileManager.Nemo => "Nemo",
            LinuxFileManager.Caja => $"Caja (Scripts → {Submenu})",
            _ => throw Unknown(FileManager),
        };

        /// <summary>A desktop file's extension.</summary>
        internal string Extension => FileManager switch
        {
            LinuxFileManager.Dolphin => ".desktop",
            LinuxFileManager.Nemo => ".nemo_action",
            _ => throw Unknown(FileManager),
        };
    }

    private static ArgumentOutOfRangeException Unknown(LinuxFileManager fileManager) =>
        new(nameof(fileManager), fileManager, "Not a file manager Mane FFmpeg knows");

    /// <summary>The submenu every item is in (Scripts → Mane FFmpeg, or Mane FFmpeg in Dolphin).</summary>
    internal const string Submenu = "Mane FFmpeg";

    /// <summary>The line of a script, and the key of a desktop file, that names the preset.</summary>
    internal const string PresetKey = "X-ManeFfmpeg-Preset";

    public string MenuName => "right-click menu";

    public string HowToUse
    {
        get
        {
            var places = locations.Where(l => l.Installed).Select(l => l.Label).ToList();
            var where = places.Count switch
            {
                0 => "the file manager",
                1 => places[0],
                _ => string.Join(", ", places[..^1]) + " or " + places[^1],
            };
            return $"Right-click videos in {where} → this preset's name";
        }
    }

    public bool IsInstalled(string presetId) => locations.Any(l => EntriesOf(l, presetId).Any());

    /// <summary>Writes the preset's item for every installed file manager, and for any other that has one already.</summary>
    public void Install(Preset preset)
    {
        foreach (var location in locations)
        {
            var existing = EntriesOf(location, preset.Id).ToList();
            if (!location.Installed && existing.Count == 0)
                continue;
            var path = location.IsScripts
                ? WriteScript(location.Directory, preset, existing)
                : WriteExecutable(DesktopFilePath(location, preset.Id), DesktopFile(location, preset));
            // The old item only goes once the new one is there: a failed write leaves the preset with an item.
            foreach (var old in existing.Where(p => p != path))
                File.Delete(old);
            AppLog.Write($"{location.FileManager} menu item “{IQuickActions.OneLine(preset.Name)}” saved: {path}");
        }
    }

    public void Remove(string presetId)
    {
        foreach (var location in locations)
            Delete(location, EntriesOf(location, presetId).ToList());
    }

    public void RemoveAll()
    {
        foreach (var location in locations)
            Delete(location, AllEntriesOf(location).ToList());
    }

    private static void Delete(Location location, IReadOnlyList<string> entries)
    {
        foreach (var path in entries)
        {
            File.Delete(path);
            AppLog.Write($"{location.FileManager} menu item removed: {path}");
        }
        // The empty Scripts → Mane FFmpeg folder would still show as a submenu.
        if (location.IsScripts && Directory.Exists(ScriptsFolder(location.Directory))
            && !Directory.EnumerateFileSystemEntries(ScriptsFolder(location.Directory)).Any())
            Directory.Delete(ScriptsFolder(location.Directory));
    }

    /// <summary>Every item of this app's in one file manager's folder: scripts with the marker line, or desktop files named like this app's.</summary>
    private static IEnumerable<string> AllEntriesOf(Location location)
    {
        if (!location.IsScripts)
            return Directory.Exists(location.Directory)
                ? Directory.EnumerateFiles(location.Directory, "mane-ffmpeg-*" + location.Extension)
                : [];
        var folder = ScriptsFolder(location.Directory);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(p => PresetIdOf(p) is not null) : [];
    }

    // Finding the items

    private static string ScriptsFolder(string scriptsDirectory) => Path.Combine(scriptsDirectory, Submenu);

    /// <summary>The preset's items in one file manager's folder (normally one, or none).</summary>
    private static IEnumerable<string> EntriesOf(Location location, string presetId)
    {
        if (!location.IsScripts)
            return File.Exists(DesktopFilePath(location, presetId)) ? [DesktopFilePath(location, presetId)] : [];
        var folder = ScriptsFolder(location.Directory);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(p => PresetIdOf(p) == presetId) : [];
    }

    /// <summary>The preset id in a script's marker line, or null when the file isn't one of this app's scripts.</summary>
    internal static string? PresetIdOf(string script)
    {
        try
        {
            if (new FileInfo(script).Length > 64 * 1024)
                return null;
            var prefix = $"# {PresetKey}=";
            return File.ReadLines(script).Take(5).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Dolphin's and Nemo's items are named after the preset id, so finding one needs no reading: the id itself when it's
    /// plain (the built-in ones and new ones are), else a hash of it.
    /// </summary>
    private static string DesktopFilePath(Location location, string presetId)
    {
        var name = PlainId().IsMatch(presetId)
            ? "mane-ffmpeg-" + presetId
            : "mane-ffmpeg-hash-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(presetId)))[..16];
        return Path.Combine(location.Directory, name + location.Extension);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex PlainId();

    // Writing them

    /// <summary>Writes a file the user can run: Dolphin ignores service menus in the home folder that aren't executable.</summary>
    private static string WriteExecutable(string path, string contents)
    {
        AtomicFile.WriteAllText(path, contents);
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        return path;
    }

    /// <summary>The script, in Scripts → Mane FFmpeg: the file's name is what the menu shows.</summary>
    private string WriteScript(string scriptsDirectory, Preset preset, IReadOnlyCollection<string> own)
    {
        var folder = ScriptsFolder(scriptsDirectory);
        var name = FileName(preset.Name);
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(folder, n == 1 ? name : $"{name} ({n})");
            if (!File.Exists(candidate) && !Directory.Exists(candidate) || own.Contains(candidate))
                return WriteExecutable(candidate, Script(preset));
        }
    }

    /// <summary>A script's file name: no "/" (a file name can't hold one), and no leading "." (that would hide it).</summary>
    internal static string FileName(string presetName)
    {
        var name = IQuickActions.OneLine(presetName).Replace('/', '-').TrimStart('.').Trim();
        return name.Length > 0 ? name : "Mane FFmpeg";
    }

    /// <summary>
    /// The Nautilus and Caja script. They pass the selected files relative to the folder the script runs in, so each is
    /// made absolute first; the app starts in the background so the file manager doesn't wait for it.
    /// </summary>
    internal string Script(Preset preset) => $"""
        #!/bin/sh
        # {PresetKey}={preset.Id.ReplaceLineEndings(" ")}
        # Mane FFmpeg: converts the selected videos with the preset “{IQuickActions.OneLine(preset.Name)}”, next to them.
        # Made by Mane FFmpeg's presets window; remove it there.
        for file do
            case $file in
                /*) ;;
                *) file="$PWD/$file" ;;
            esac
            set -- "$@" "$file"
            shift
        done
        {string.Join(" ", commandFor(preset.Id).Select(UnixPlatform.Quote))} "$@" >/dev/null 2>&1 &

        """;

    /// <summary>The desktop file Dolphin or Nemo reads for the preset.</summary>
    private string DesktopFile(Location location, Preset preset) => location.FileManager switch
    {
        LinuxFileManager.Dolphin => ServiceMenu(preset),
        LinuxFileManager.Nemo => NemoAction(preset),
        _ => throw Unknown(location.FileManager),
    };

    private static string Icon(Preset preset) => preset.Kind == PresetKind.Audio ? "audio-x-generic" : "video-x-generic";

    /// <summary>Dolphin's service menu: one action, in the Mane FFmpeg submenu, for videos.</summary>
    internal string ServiceMenu(Preset preset) => $"""
        [Desktop Entry]
        Type=Service
        X-KDE-ServiceTypes=KonqPopupMenu/Plugin
        MimeType=video/*;
        Actions=convert;
        X-KDE-Submenu={Submenu}
        {PresetKey}={DesktopValue(preset.Id)}

        [Desktop Action convert]
        Name={DesktopValue(IQuickActions.OneLine(preset.Name)).Replace("&", "&&")}
        Icon={Icon(preset)}
        Exec={string.Join(" ", commandFor(preset.Id).Select(LinuxPlatform.ExecArgument))} %F

        """;

    /// <summary>
    /// Nemo's action, for one or more videos. Nemo expands %-tokens in the name and the command (%% is a "%"), shows a
    /// "_" in the name as a shortcut key, and splits the command like a shell; it escapes the paths %F inserts itself.
    /// </summary>
    internal string NemoAction(Preset preset) => $"""
        [Nemo Action]
        Name={DesktopValue(IQuickActions.OneLine(preset.Name)).Replace("%", "%%").Replace("_", "__")}
        Comment=Convert with Mane FFmpeg
        Icon-Name={Icon(preset)}
        Selection=notnone
        Mimetypes=video/*;
        Exec={DesktopValue(string.Join(" ", commandFor(preset.Id).Select(UnixPlatform.Quote))).Replace("%", "%%")} %F
        {PresetKey}={DesktopValue(preset.Id)}

        """;

    /// <summary>A desktop file's string value: a backslash is written as two, and line breaks as \n and \r.</summary>
    private static string DesktopValue(string text) =>
        text.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r");
}
