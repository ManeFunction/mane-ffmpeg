using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.Core.Persistence;

/// <summary>
/// Editing presets with their Quick Actions in step: a preset's Quick Action is renamed with it and goes away with it.
/// The workflow runs whatever the preset is when it's chosen, so only a new name needs it rewritten. A Quick Action
/// that can't be changed is logged and its error returned, to be shown; it doesn't stop the preset's change.
/// </summary>
/// <param name="quickActions">The file manager's menu of presets, or null where the platform has none.</param>
public sealed class PresetLibrary(PresetStore store, IQuickActions? quickActions)
{
    public PresetStore Store => store;

    /// <summary>The file manager's menu of presets, or null where the platform has none.</summary>
    public IQuickActions? QuickActions => quickActions;

    public bool HasQuickActions => quickActions is not null;

    /// <summary>The menu's name for messages, as the presets window's button says it.</summary>
    private string Menu => quickActions?.MenuName ?? "the menu";

    public bool HasQuickAction(string presetId) => quickActions?.IsInstalled(presetId) == true;

    /// <summary>Saves the preset and renames its menu item with it; returns why the rename failed, or null.</summary>
    public string? Save(Preset preset)
    {
        var before = store.Find(preset.Id);
        store.Save(preset);
        return before is not null && before.Name != preset.Name && HasQuickAction(preset.Id)
            ? TryQuickAction(q => q.Install(preset), $"rename “{IQuickActions.OneLine(before.Name)}” to “{IQuickActions.OneLine(preset.Name)}” in {Menu}")
            : null;
    }

    /// <summary>Deletes the preset and its menu item; returns why removing the item failed, or null.</summary>
    public string? Delete(string presetId)
    {
        var name = store.Find(presetId)?.Name ?? presetId;
        store.Delete(presetId);
        return TryQuickAction(q => q.Remove(presetId), $"remove “{IQuickActions.OneLine(name)}” from {Menu}");
    }

    /// <summary>
    /// Puts the built-in presets back; a built-in whose name was edited gets its menu item renamed back. Returns why
    /// renaming items failed, one line each, or null.
    /// </summary>
    public string? RestoreBuiltIns()
    {
        var renamed = Preset.BuiltIns
            .Select(b => (BuiltIn: b, Edited: store.Find(b.Id)?.Name))
            .Where(r => r.Edited is not null && r.Edited != r.BuiltIn.Name && HasQuickAction(r.BuiltIn.Id)).ToList();
        store.RestoreBuiltIns();
        var errors = renamed
            .Select(r => TryQuickAction(q => q.Install(r.BuiltIn),
                $"rename “{IQuickActions.OneLine(r.Edited!)}” back to “{IQuickActions.OneLine(r.BuiltIn.Name)}” in {Menu}"))
            .OfType<string>().ToList();
        return errors.Count > 0 ? string.Join("\n", errors) : null;
    }

    /// <summary>Adds or removes the preset's Quick Action; returns why that failed, or null.</summary>
    public string? SetQuickAction(Preset preset, bool on) =>
        TryQuickAction(q =>
        {
            if (on)
                q.Install(preset);
            else
                q.Remove(preset.Id);
        }, on ? $"add “{IQuickActions.OneLine(preset.Name)}” to {Menu}" : $"remove “{IQuickActions.OneLine(preset.Name)}” from {Menu}");

    private string? TryQuickAction(Action<IQuickActions> change, string what)
    {
        if (quickActions is null)
            return null;
        try
        {
            change(quickActions);
            return null;
        }
        // SecurityException: the registry on Windows.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            var message = $"Couldn't {what}: {ex.Message}";
            AppLog.Write(message);
            return message;
        }
    }
}
