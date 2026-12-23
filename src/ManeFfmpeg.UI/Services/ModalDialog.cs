using Avalonia.Controls;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.Services;

/// <summary>
/// <see cref="Window.ShowDialog(Window)"/> that also tells the window manager the dialog is modal
/// (<see cref="IPlatform.MarkDialogModal"/>).
/// </summary>
public static class ModalDialog
{
    /// <summary>Shows <paramref name="dialog"/> as a modal dialog over <paramref name="owner"/>.</summary>
    public static Task ShowModal(this Window dialog, Window owner)
    {
        MarkModal(dialog);
        return dialog.ShowDialog(owner);
    }

    /// <summary>Same, returning the value the dialog closes with.</summary>
    public static Task<T> ShowModal<T>(this Window dialog, Window owner)
    {
        MarkModal(dialog);
        return dialog.ShowDialog<T>(owner);
    }

    private static void MarkModal(Window dialog)
    {
        if (dialog.TryGetPlatformHandle() is { } handle)
            Platform.Current.MarkDialogModal(handle.Handle, handle.HandleDescriptor);
    }
}
