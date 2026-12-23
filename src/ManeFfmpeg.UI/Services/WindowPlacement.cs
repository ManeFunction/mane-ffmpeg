using Avalonia;

namespace ManeFfmpeg.UI.Services;

/// <summary>Keeps a restored window where the user can get hold of it: its monitor may be gone since it was saved.</summary>
public static class WindowPlacement
{
    /// <summary>The part of the title bar that has to be on a screen, in its pixels.</summary>
    private const int TitleBarHeight = 28, GrabWidth = 100, GrabHeight = 14;

    /// <summary>Whether enough of the title bar at <paramref name="position"/> is in a screen's <paramref name="workingArea"/>.</summary>
    /// <param name="width">The window's width in the screen's pixels.</param>
    public static bool IsReachable(PixelPoint position, double width, PixelRect workingArea)
    {
        var shown = new PixelRect(position, new PixelSize((int)width, TitleBarHeight)).Intersect(workingArea);
        return shown.Width >= GrabWidth && shown.Height >= GrabHeight;
    }

    /// <summary>The position that centers a window of <paramref name="size"/> in <paramref name="workingArea"/>, its top always inside.</summary>
    public static PixelPoint Center(PixelSize size, PixelRect workingArea) => new(
        workingArea.X + Math.Max(0, (workingArea.Width - size.Width) / 2),
        workingArea.Y + Math.Max(0, (workingArea.Height - size.Height) / 2));
}
