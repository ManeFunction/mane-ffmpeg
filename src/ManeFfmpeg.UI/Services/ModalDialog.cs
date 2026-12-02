using System.Runtime.InteropServices;
using Avalonia.Controls;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.UI.Services;

/// <summary>
/// <see cref="Window.ShowDialog(Window)"/> that also tells an X11 window manager the dialog is modal.
/// </summary>
/// <remarks>
/// Avalonia's X11 backend makes a dialog transient for its owner and disables the owner, but never sets
/// <c>_NET_WM_STATE_MODAL</c>. A window manager then treats the dialog as an ordinary window: on Hyprland (XWayland),
/// hovering the owner focuses it, Avalonia hands focus back to the dialog, and the dialog flickers while the cursor
/// jumps to its center. With the flag set, the window manager knows the dialog belongs on top of a blocked owner.
/// The flag has to be on the window before it is mapped (window rules are matched then), so it is written here,
/// before Avalonia shows the window. Avalonia keeps state atoms it finds when it writes its own.
/// </remarks>
public static partial class ModalDialog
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
        if (!OperatingSystem.IsLinux() || dialog.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } handle)
            return;
        try
        {
            // A separate connection: Avalonia doesn't expose its own. The property lives on the X server, so
            // Avalonia's connection sees it as soon as this one is flushed (closing flushes).
            var display = XOpenDisplay(null);
            if (display == IntPtr.Zero)
                return;
            try
            {
                var state = XInternAtom(display, "_NET_WM_STATE", false);
                var modal = XInternAtom(display, "_NET_WM_STATE_MODAL", false);
                XChangeProperty(display, handle.Handle, state, XaAtom, 32, PropModeAppend, [modal], 1);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Write($"Couldn't mark a dialog modal: {ex.Message}");
        }
    }

    private const string LibX11 = "libX11.so.6";
    private static readonly IntPtr XaAtom = 4;
    private const int PropModeAppend = 2;

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr XOpenDisplay(string? name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr XInternAtom(IntPtr display, string name, [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);

    [LibraryImport(LibX11)]
    private static partial int XChangeProperty(IntPtr display, IntPtr window, IntPtr property, IntPtr type, int format,
        int mode, IntPtr[] data, int count);
}
