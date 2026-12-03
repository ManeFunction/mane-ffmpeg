#if DEBUG
#pragma warning disable CS0618 // Bitmap.Save(string) is fine for debug snapshots
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ManeFfmpeg.UI.Controls;
using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.UI.Views;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.Services;

/// <summary>Mouse drags on the timeline, the Audio tab and the crop overlay, as a user would make them.</summary>
internal static partial class DebugAutomation
{
    /// <summary>
    /// Mouse drag on the crop overlay, between points given as fractions of its bounds. Sent as raw platform input, so
    /// it is hit-tested and routed like a real mouse: it fails where a user's drag would.
    /// </summary>
    private static async Task CropDragAsync(MainWindow window, Point from, Point to, bool shift)
    {
        var control = window.CropOverlay;
        var size = control.Bounds.Size;
        var origin = control.TranslatePoint(new Point(0, 0), window) ?? default;
        Point At(Point f) => origin + new Point(f.X * size.Width, f.Y * size.Height);
        var mouse = new RawMouse(window);
        var mods = shift ? RawInputModifiers.Shift : RawInputModifiers.None;
        mouse.Send("Move", At(from), mods);
        mouse.Send("LeftButtonDown", At(from), mods | RawInputModifiers.LeftMouseButton);
        for (var i = 1; i <= 10; i++)
        {
            var p = new Point(from.X + (to.X - from.X) * i / 10, from.Y + (to.Y - from.Y) * i / 10);
            mouse.Send("Move", At(p), mods | RawInputModifiers.LeftMouseButton);
            await Task.Delay(16);
        }
        mouse.Send("LeftButtonUp", At(to), mods);
        Console.WriteLine($"[crop-drag] crop={window.ViewModel.State.Crop}");
    }

    /// <summary>
    /// Mouse input as the platform delivers it, through the window's internal input callback (see the project notes):
    /// the types it needs are public at runtime but hidden from compilation, hence reflection.
    /// </summary>
    private sealed class RawMouse
    {
        private static readonly System.Reflection.Assembly Input = typeof(InputElement).Assembly;
        private readonly Delegate _deliver;
        private readonly object _root;
        private readonly object _device;

        public RawMouse(Avalonia.Controls.Window window)
        {
            var impl = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(window)!;
            var topLevelImpl = impl.GetType().GetInterfaces().First(i => i.FullName == "Avalonia.Platform.ITopLevelImpl");
            _deliver = (Delegate)topLevelImpl.GetProperty("Input")!.GetValue(impl)!;
            _root = typeof(TopLevel).GetProperty("InputRoot", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(window)!;
            _device = Activator.CreateInstance(Input.GetType("Avalonia.Input.MouseDevice")!, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true))!;
        }

        /// <summary>Sends a RawPointerEventType (<paramref name="type"/>) at a point in window coordinates.</summary>
        public void Send(string type, Point at, RawInputModifiers modifiers)
        {
            var kind = Enum.Parse(Input.GetType("Avalonia.Input.Raw.RawPointerEventType")!, type);
            var args = Activator.CreateInstance(Input.GetType("Avalonia.Input.Raw.RawPointerEventArgs")!,
                _device, (ulong)Environment.TickCount64, _root, kind, at, modifiers)!;
            _deliver.DynamicInvoke(args);
        }
    }

    /// <summary>Synthetic mouse drag on the timeline, in timeline seconds (x) and track rows (y).</summary>
    private static async Task DragAsync(MainWindow window, string row, double from, double to, bool shift, double? milliseconds = null)
    {
        var control = window.TimelineView;
        var vm = window.ViewModel.Timeline;
        var y = row switch
        {
            "ruler" => TimelineLayout.RulerCenter,
            "video" => TimelineLayout.VideoCenter,
            "a2" => TimelineLayout.TrackCenter,
            _ => TimelineLayout.AudioCenter,
        };
        Point At(double t) => new(TimelineLayout.X(vm.Zoom, vm.Scroll, TimeSpan.FromSeconds(t)), y);
        var origin = control.TranslatePoint(new Point(0, 0), window) ?? default;
        var moves = milliseconds is { } ms ? Math.Max(1, (int)(ms / 8)) : 10;
        var presented = window.Video.Counters.Presented;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await SyntheticDragAsync(control, control, window, origin + At(from), origin + At(to), shift ? KeyModifiers.Shift : KeyModifiers.None,
            moves, milliseconds is null ? 16 : 8, () =>
            {
                if (milliseconds is not null)
                    Console.WriteLine($"[drag] {window.Video.Counters.Presented - presented} preview frames shown in {clock.ElapsedMilliseconds} ms of dragging");
            });
    }

    /// <summary>Synthetic drag of an Audio tab item onto the timeline's audio row at <paramref name="at"/> seconds.</summary>
    private static async Task DragAudioAsync(MainWindow window, int index, double at, bool track = false)
    {
        window.ViewModel.FilesTab = FileKind.Audio;
        await Task.Delay(300);
        var list = window.AudioList;
        var item = list.ContainerFromIndex(index) ?? throw new InvalidOperationException("no such audio file");
        var vm = window.ViewModel.Timeline;
        var from = item.TranslatePoint(new Point(40, 10), window) ?? default;
        var y = track ? TimelineLayout.TrackCenter : TimelineLayout.AudioCenter;
        var to = window.TimelineView.TranslatePoint(new Point(TimelineLayout.X(vm.Zoom, vm.Scroll, TimeSpan.FromSeconds(at)), y), window) ?? default;
        await SyntheticDragAsync(item, list, window, from, to, KeyModifiers.None,
            beforeRelease: () => Console.WriteLine($"[drag-audio] target={vm.AudioDrop?.ClipId ?? "none"} a2={vm.AudioDrop?.TrackStart}"));
    }

    /// <summary>
    /// A mouse drag raised straight on controls (not hit-tested): pressed on <paramref name="pressed"/>, moved and
    /// released on <paramref name="moved"/>, in <paramref name="steps"/> moves <paramref name="delayMs"/> apart.
    /// Points are in <paramref name="root"/>'s coordinates.
    /// </summary>
    private static async Task SyntheticDragAsync(Control pressed, Control moved, Window root, Point from, Point to, KeyModifiers modifiers,
        int steps = 10, int delayMs = 16, Action? beforeRelease = null)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var raw = (modifiers & KeyModifiers.Shift) != 0 ? RawInputModifiers.Shift : RawInputModifiers.None;
        ulong ts = 1;
        pressed.RaiseEvent(new PointerPressedEventArgs(pressed, pointer, root, from, ts++,
            new PointerPointProperties(raw | RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), modifiers));
        for (var i = 1; i <= steps; i++)
        {
            moved.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, moved, pointer, root, from + (to - from) * ((double)i / steps), ts++,
                new PointerPointProperties(raw | RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), modifiers));
            await Task.Delay(delayMs);
        }
        beforeRelease?.Invoke();
        moved.RaiseEvent(new PointerReleasedEventArgs(moved, pointer, root, to, ts,
            new PointerPointProperties(raw, PointerUpdateKind.LeftButtonReleased), modifiers, MouseButton.Left));
    }
}
#endif
