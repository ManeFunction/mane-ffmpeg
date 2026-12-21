using System.Runtime.Versioning;
using System.Text;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;
using Microsoft.Win32;

namespace ManeFfmpeg.Core.Platforms.Windows;

/// <summary>
/// Presets in Explorer's right-click menu for videos: a "Mane FFmpeg" submenu with one command per preset, in the
/// registry under HKCU\Software\Classes\SystemFileAssociations\video, so it shows for every file Windows counts as video
/// (on Windows 11 under "Show more options"). Each command only holds the preset's id, so the preset runs as it is when
/// it's chosen. Explorer starts one copy of the app per selected file; they gather in one window
/// (<see cref="Ffmpeg.ConversionHandoff"/>).
/// </summary>
/// <param name="classes">The registry path under HKEY_CURRENT_USER holding the classes: Software\Classes.</param>
/// <param name="commandFor">The program and arguments that start the app for a preset id, quoted; the file comes after them.</param>
/// <param name="icon">The menu icon: the app's executable.</param>
[SupportedOSPlatform("windows")]
public sealed class WindowsQuickActions(string classes, Func<string, string> commandFor, string icon) : IQuickActions
{
    /// <summary>The submenu's key, under the video files' verbs.</summary>
    private string MenuKey => $@"{classes}\SystemFileAssociations\video\shell\ManeFfmpeg";

    /// <summary>The submenu's own commands.</summary>
    private string ItemsKey => MenuKey + @"\shell";

    /// <summary>The value that marks an item as this app's and names its preset.</summary>
    internal const string PresetValue = "ManeFfmpegPreset";

    public string MenuName => "right-click menu";

    public string HowToUse => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
        ? "Right-click videos in Explorer → Show more options → Mane FFmpeg → this preset's name"
        : "Right-click videos in Explorer → Mane FFmpeg → this preset's name";

    public bool IsInstalled(string presetId) => ItemOf(presetId) is not null;

    /// <summary>
    /// Writes the preset's command; a new one goes last. Explorer lists the commands by their keys' names, which are
    /// numbered in the order they were added.
    /// </summary>
    public void Install(Preset preset)
    {
        using (var menu = Registry.CurrentUser.CreateSubKey(MenuKey))
        {
            menu.SetValue("MUIVerb", "Mane FFmpeg");
            // Empty: the commands are in the "shell" key below.
            menu.SetValue("SubCommands", "");
            menu.SetValue("Icon", icon);
        }
        var name = ItemOf(preset.Id) ?? NextName();
        using (var item = Registry.CurrentUser.CreateSubKey($@"{ItemsKey}\{name}"))
        {
            item.SetValue("MUIVerb", MenuText(preset.Name));
            item.SetValue("Icon", icon);
            // Without it the command is hidden for more than 15 files.
            item.SetValue("MultiSelectModel", "Player");
            item.SetValue(PresetValue, preset.Id);
            using var command = item.CreateSubKey("command");
            command.SetValue("", $"{commandFor(preset.Id)} \"%1\"");
        }
        AppLog.Write($"Explorer menu item “{MenuText(preset.Name)}” saved: HKCU\\{ItemsKey}\\{name}");
    }

    public void Remove(string presetId)
    {
        while (ItemOf(presetId) is { } name)
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"{ItemsKey}\{name}", throwOnMissingSubKey: false);
            AppLog.Write($"Explorer menu item removed: HKCU\\{ItemsKey}\\{name}");
        }
        using var items = Registry.CurrentUser.OpenSubKey(ItemsKey);
        // An empty submenu would still show.
        if (items is not null && items.SubKeyCount == 0)
        {
            items.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(MenuKey, throwOnMissingSubKey: false);
        }
    }

    /// <summary>The whole submenu is this app's, so it goes with every command in it.</summary>
    public void RemoveAll()
    {
        Registry.CurrentUser.DeleteSubKeyTree(MenuKey, throwOnMissingSubKey: false);
        AppLog.Write($"Explorer menu removed: HKCU\\{MenuKey}");
    }

    /// <summary>The key name of the preset's command, or null.</summary>
    private string? ItemOf(string presetId)
    {
        using var items = Registry.CurrentUser.OpenSubKey(ItemsKey);
        if (items is null)
            return null;
        foreach (var name in items.GetSubKeyNames())
        {
            using var item = items.OpenSubKey(name);
            if (item?.GetValue(PresetValue) as string == presetId)
                return name;
        }
        return null;
    }

    /// <summary>The key name after the last one: "0001", "0002"…</summary>
    private string NextName()
    {
        using var items = Registry.CurrentUser.OpenSubKey(ItemsKey);
        var last = items?.GetSubKeyNames().Select(n => int.TryParse(n, out var number) ? number : 0).DefaultIfEmpty(0).Max() ?? 0;
        return (last + 1).ToString("D4");
    }

    /// <summary>The preset's name on one line; "&amp;" marks a shortcut key in a menu, so a real one is written twice.</summary>
    internal static string MenuText(string presetName) => IQuickActions.OneLine(presetName).Replace("&", "&&");

    /// <summary>Quotes one argument of a command line the way programs split it (CommandLineToArgvW).</summary>
    internal static string Quote(string argument)
    {
        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // Backslashes before a quote are doubled, and the quote escaped.
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        // Before the closing quote too.
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
