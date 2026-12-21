using Avalonia.Controls;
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
        var uninstaller = Uninstaller.ForThisApp(Updater.OwnProcesses());
        if (uninstaller.OtherCopies().Count > 0)
        {
            await Dialogs.InfoAsync(owner, "Mane FFmpeg is still running",
                "Another copy of Mane FFmpeg is running (a conversion from the right-click menu, for example). " +
                "Wait for it to finish or quit it, then uninstall again.");
            return;
        }
        var keep = new CheckBox { Content = "Keep my presets and settings" };
        var choice = await Dialogs.AskAsync(owner, "Uninstall Mane FFmpeg?",
            uninstaller.Describe(SettingsChoice.NotChosen), keep, "Uninstall", "Cancel");
        if (choice != 0)
            return;
        var keepSettings = keep.IsChecked == true;

        if (owner is not MainWindow)
            owner.Close();
        var close = await WindowManager.Instance.ConfirmCloseAllAsync();
        if (close.Refused is not null)
        {
            AppLog.Write("Uninstall: cancelled while closing the windows");
            return;
        }
        var windows = close.Windows;

        PreparedUninstall prepared;
        try
        {
            prepared = await uninstaller.PrepareAsync(keepSettings);
        }
        catch (Exception ex)
        {
            await CouldntUninstallAsync(windows, ex);
            return;
        }
        // Quitting must not install a downloaded update into the folder being deleted.
        Updater.Instance.DiscardPending();
        if (prepared.Problems.Count > 0 && windows.FirstOrDefault() is { } first)
            await Dialogs.InfoAsync(first, "Some entries stay",
                string.Join("\n", prepared.Problems) + $"\n\nEverything else is removed when the app quits. Details: {uninstaller.LogPath}");
        // Only now: the script waits for the app to quit just so long, and the dialog above can stay open for any time.
        try
        {
            uninstaller.Start(prepared);
        }
        catch (Exception ex)
        {
            await CouldntUninstallAsync(windows, ex);
            return;
        }
        WindowManager.QuitNow(windows);
    }

    private static async Task CouldntUninstallAsync(IReadOnlyList<MainWindow> windows, Exception ex)
    {
        AppLog.Write($"Uninstall: couldn't start: {ex}");
        if (windows.FirstOrDefault() is { } window)
            await Dialogs.InfoAsync(window, "Couldn't uninstall", ex.Message);
    }
}
