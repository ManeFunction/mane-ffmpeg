using System.Runtime.InteropServices;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Platforms.Linux;

/// <summary>Dialogs under X11 window managers.</summary>
public sealed partial class LinuxPlatform
{
    /// <remarks>
    /// A small question window can't hold focus on Hyprland with <c>input:follow_mouse = 1</c>, even marked modal
    /// (<see cref="MarkDialogModal"/>): touching the blocked owner with the cursor focuses it, Avalonia asks the window
    /// manager to activate the question instead, and Hyprland answers by focusing it and warping the cursor to its
    /// center. The cursor gets stuck in the middle of the question, and if it slips out, focus stays on the owner and
    /// the question's buttons stop reacting. It showed first over dialogs (presets, setup), then over the main window
    /// with "Save changes?" on close. With no second window there is nothing for the window manager to move focus
    /// between.
    /// </remarks>
    public override bool ShowsQuestionsInsideOwner => true;

    /// <remarks>
    /// Avalonia's X11 backend makes a dialog transient for its owner and disables the owner, but never sets
    /// <c>_NET_WM_STATE_MODAL</c>. A window manager then treats the dialog as an ordinary window: on Hyprland (XWayland),
    /// hovering the owner focuses it, Avalonia hands focus back to the dialog, and the dialog flickers while the cursor
    /// jumps to its center. With the flag set, the window manager knows the dialog belongs on top of a blocked owner.
    /// The flag has to be on the window before it is mapped (window rules are matched then), so it is written before
    /// Avalonia shows the window. Avalonia keeps state atoms it finds when it writes its own.
    /// </remarks>
    public override void MarkDialogModal(nint handle, string? handleDescriptor)
    {
        if (handleDescriptor != "XID")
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
                XChangeProperty(display, handle, state, XaAtom, 32, PropModeAppend, [modal], 1);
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
