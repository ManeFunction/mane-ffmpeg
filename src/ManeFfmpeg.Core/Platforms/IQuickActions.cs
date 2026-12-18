using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Platforms;

/// <summary>
/// Presets offered in the file manager's context menu (Finder's Quick Actions, the right-click menu of Linux file
/// managers). Choosing one starts the app with <see cref="Ffmpeg.FileConversion.CommandLineFlag"/>, which converts the
/// selected videos next to themselves.
/// </summary>
public interface IQuickActions
{
    /// <summary>The menu, as the presets window's button names it: "Add to Quick Actions".</summary>
    string MenuName => "Quick Actions";

    /// <summary>How to choose a preset's item, said before what it does: "… → this preset's name converts …".</summary>
    string HowToUse => "Right-click videos in Finder → Quick Actions → this preset's name";

    /// <summary>Whether <paramref name="presetId"/> has a Quick Action.</summary>
    bool IsInstalled(string presetId);

    /// <summary>Adds the preset's Quick Action, or renames it after the preset was renamed.</summary>
    void Install(Preset preset);

    /// <summary>Removes the preset's Quick Action; nothing happens when there is none.</summary>
    void Remove(string presetId);

    /// <summary>
    /// A preset's name on one line, as menus show it ("Mane FFmpeg" when nothing is left); each platform escapes it
    /// further for its own menu.
    /// </summary>
    internal static string OneLine(string presetName)
    {
        var name = string.Join(" ", presetName.Split((char[])['\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return name.Length > 0 ? name : "Mane FFmpeg";
    }
}
