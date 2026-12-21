using Avalonia.Controls;
using ManeFfmpeg.Core.Uninstall;
using ManeFfmpeg.UI.Views;

namespace ManeFfmpeg.UI.Services;

/// <summary>
/// Settings → Uninstall (<see cref="Uninstaller.RunAsync"/>): asks in a dialog, closes every window the way the user
/// would (saving what they ask to) and quits so the script can delete the app.
/// </summary>
public sealed class AppUninstall(Window owner) : IUninstallFrontEnd
{
    private IReadOnlyList<MainWindow> _windows = [];

    public static Task OfferAsync(Window owner) =>
        Uninstaller.ForThisApp(Updater.OwnProcesses()).RunAsync(new AppUninstall(owner));

    public Task RefuseAsync() =>
        Dialogs.InfoAsync(owner, "Mane FFmpeg is still running",
            "Another copy of Mane FFmpeg is running (a conversion from the right-click menu, for example). " +
            "Wait for it to finish or quit it, then uninstall again.");

    public async Task<bool?> ConfirmAsync(Uninstaller uninstaller)
    {
        var keep = new CheckBox { Content = "Keep my presets and settings" };
        var choice = await Dialogs.AskAsync(owner, "Uninstall Mane FFmpeg?",
            uninstaller.Describe(SettingsChoice.NotChosen), keep, "Uninstall", "Cancel");
        return choice == 0 ? keep.IsChecked == true : null;
    }

    public async Task<bool> ReadyToQuitAsync()
    {
        // Settings is modal over a project window, whose save or stop questions it would block; it closes only for
        // them, and opens again when the user keeps a window open.
        var closeSettings = owner is not MainWindow && WindowManager.Instance.Windows.Any(w => w.NeedsCloseConfirmation);
        var settingsOver = closeSettings ? owner.Owner as MainWindow : null;
        if (closeSettings)
            owner.Close();
        var close = await WindowManager.Instance.ConfirmCloseAllAsync();
        _windows = close.Windows;
        if (close.Refused is null)
            return true;
        if (settingsOver is { IsVisible: true })
            settingsOver.ShowSettings();
        return false;
    }

    /// <summary>Settings while it's still open, else a project window.</summary>
    private Window? DialogOwner => owner.IsVisible ? owner : _windows.FirstOrDefault();

    public async Task FinishAsync(IReadOnlyList<string> problems, string logPath)
    {
        // Quitting must not install a downloaded update into the folder being deleted.
        Updater.Instance.DiscardPending();
        if (problems.Count > 0 && DialogOwner is { } dialogOwner)
            await Dialogs.InfoAsync(dialogOwner, "Some entries stay",
                string.Join("\n", problems) + $"\n\nEverything else is removed when the app quits. Details: {logPath}");
    }

    public async Task FailedAsync(string message)
    {
        if (DialogOwner is { } dialogOwner)
            await Dialogs.InfoAsync(dialogOwner, "Couldn't uninstall", message);
    }

    public void Quit() => WindowManager.QuitNow(_windows);
}
