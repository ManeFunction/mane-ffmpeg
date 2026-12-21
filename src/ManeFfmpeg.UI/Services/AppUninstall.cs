using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Uninstall;
using ManeFfmpeg.UI.Views;

namespace ManeFfmpeg.UI.Services;

/// <summary>
/// Settings → Uninstall: asks, closes every window the way the user would (saving what they ask to), starts
/// <see cref="Uninstaller"/> and quits so its script can delete the app.
/// </summary>
public static class AppUninstall
{
    public static async Task OfferAsync(Window owner)
    {
        var self = Updater.OwnProcesses();
        if (Uninstaller.OtherCopies(self).Count > 0)
        {
            await Dialogs.InfoAsync(owner, "Mane FFmpeg is still running",
                "Another copy of Mane FFmpeg is running (a conversion from the right-click menu, for example). " +
                "Wait for it to finish or quit it, then uninstall again.");
            return;
        }
        var keep = new CheckBox { Content = "Keep my presets and settings" };
        var choice = await Dialogs.AskAsync(owner, "Uninstall Mane FFmpeg?",
            Uninstaller.Describe(keepSettings: null, Uninstaller.AppPath()), keep, "Uninstall", "Cancel");
        if (choice != 0)
            return;
        var keepSettings = keep.IsChecked == true;

        if (owner is not MainWindow)
            owner.Close();
        var windows = WindowManager.Instance.Windows.ToList();
        foreach (var window in windows)
        {
            window.Activate();
            if (await window.ConfirmCloseAsync(stopExport: false))
                continue;
            AppLog.Write("Uninstall: cancelled while closing the windows");
            return;
        }

        IReadOnlyList<string> problems;
        try
        {
            problems = await Uninstaller.StartAsync(keepSettings, self);
        }
        catch (Exception ex)
        {
            AppLog.Write($"Uninstall: couldn't start: {ex}");
            if (windows.FirstOrDefault() is { } window)
                await Dialogs.InfoAsync(window, "Couldn't uninstall", ex.Message);
            return;
        }
        // Quitting must not install a downloaded update into the folder being deleted.
        Updater.Instance.DiscardPending();
        if (problems.Count > 0 && windows.FirstOrDefault() is { } first)
            await Dialogs.InfoAsync(first, "Some entries stay",
                string.Join("\n", problems) + $"\n\nEverything else is removed when the app quits. Details: {Uninstaller.LogPath}");
        foreach (var window in windows)
        {
            window.StopExport();
            window.ForceClose();
        }
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
