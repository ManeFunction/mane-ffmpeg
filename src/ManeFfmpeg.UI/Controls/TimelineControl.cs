using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.Core.Model;

using static ManeFfmpeg.UI.Controls.TimelineLayout;

namespace ManeFfmpeg.UI.Controls;

/// <summary>
/// The editing timeline: a ruler, the video row (V1), its audio row (A1) and the A2 track mixed over it. Click or drag
/// the ruler to seek, click a clip to select it, drag clips to reorder, drag clip edges to trim, drag on A1 to slip a
/// clip's audio, drag A2 clips to move them and their edges to trim them.
/// </summary>
public sealed class TimelineControl : Control
{
    public static readonly StyledProperty<TimelineViewModel?> TimelineProperty =
        AvaloniaProperty.Register<TimelineControl, TimelineViewModel?>(nameof(Timeline));

    private static readonly Typeface Font = new("Inter");
    private static readonly IBrush Background = new SolidColorBrush(Color.Parse("#17181C"));
    private static readonly IBrush RulerBackground = new SolidColorBrush(Color.Parse("#202127"));
    private static readonly IBrush TrackBackground = new SolidColorBrush(Color.Parse("#1D1E23"));
    private static readonly IBrush HeaderBrush = new SolidColorBrush(Color.Parse("#26272E"));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#A9ADB7"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
    private static readonly IBrush WaveBrush = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
    private static readonly IBrush SilenceBrush = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0));
    private static readonly IBrush BadgeBrush = new SolidColorBrush(Color.Parse("#F5A623"));
    private static readonly IBrush BadgeTextBrush = new SolidColorBrush(Color.Parse("#1D1E22"));
    private static readonly IBrush MissingBrush = new SolidColorBrush(Color.Parse("#7A2E2E"));
    private static readonly IPen TickPen = new Pen(new SolidColorBrush(Color.Parse("#4A4C55")), 1);
    private static readonly IPen MinorTickPen = new Pen(new SolidColorBrush(Color.Parse("#34363D")), 1);
    private static readonly IPen SelectedPen = new Pen(Brushes.White, 2);
    private static readonly IPen ClipPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 1);
    private static readonly IBrush ClipMarkBrush = new SolidColorBrush(Color.FromArgb(130, 255, 40, 40));
    private static readonly IBrush ClipMarkRulerBrush = new SolidColorBrush(Color.Parse("#FF3030"));
    private static readonly IBrush StaleClipMarkBrush = new SolidColorBrush(Color.FromArgb(50, 255, 40, 40));
    private static readonly IBrush StaleClipMarkRulerBrush = new SolidColorBrush(Color.FromArgb(110, 255, 48, 48));
    private static readonly IPen PlayheadPen = new Pen(new SolidColorBrush(Color.Parse("#FF5252")), 1.5);
    // Frame marks (Export frames), in the export button's orange (App.axaml's ExportFramesBrush).
    private static readonly Color FrameMarkColor =
        Application.Current?.TryGetResource("ExportFramesBrush", null, out var brush) == true && brush is ISolidColorBrush orange
            ? orange.Color
            : Colors.Orange;
    private static readonly IBrush FrameMarkBrush = new SolidColorBrush(FrameMarkColor);
    private static readonly IPen FrameMarkPen = new Pen(FrameMarkBrush, 2);
    private static readonly IPen FrameMarkLinePen = new Pen(new SolidColorBrush(FrameMarkColor, 0.8), 1);
    private static readonly IPen FrameMarkOutlinePen = new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 1);
    /// <summary>How close to a frame mark's pin a click on the ruler lands on the mark.</summary>
    private const double FrameMarkGrab = 6;
    private static readonly IPen DropPen = new Pen(new SolidColorBrush(Color.Parse("#FFD54F")), 3);
    private static readonly IPen WavePen = new Pen(WaveBrush, 1);
    private static readonly IPen KeyframePen = new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 1);
    private static readonly IPen HatchPen = new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1);
    // Replaced audio is drawn on its pastel color with dark ink.
    private static readonly Color Ink = Color.FromArgb(185, 29, 30, 34);
    private static readonly IBrush InkBrush = new SolidColorBrush(Ink);
    private static readonly IPen InkPen = new Pen(InkBrush, 1);
    private static readonly IPen InkHatchPen = new Pen(new SolidColorBrush(Color.FromArgb(70, 29, 30, 34)), 1);
    private static readonly IPen SeamPen = new Pen(new SolidColorBrush(Color.FromArgb(150, 29, 30, 34)), 1, new DashStyle([2, 2], 0));
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor SlipCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly TimeSpan LoadingPeriod = TimeSpan.FromMilliseconds(1200);

    // Redraws the "Loading…" pulse on A1 while a drawn clip waits for its waveform; stops once none does.
    private readonly DispatcherTimer _loadingTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private bool _drewLoading;

    public TimelineControl()
    {
        Focusable = true;
        ClipToBounds = true;
        _loadingTimer.Tick += (_, _) => InvalidateVisual();
    }

    public TimelineViewModel? Timeline
    {
        get => GetValue(TimelineProperty);
        set => SetValue(TimelineProperty, value);
    }


    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TimelineProperty)
            return;
        if (change.OldValue is TimelineViewModel old)
            old.Invalidated -= OnInvalidated;
        if (change.NewValue is TimelineViewModel vm)
        {
            vm.Invalidated += OnInvalidated;
            vm.ViewportWidth = Math.Max(100, Bounds.Width - Header);
        }
        InvalidateVisual();
    }

    private void OnInvalidated()
    {
        if (Timeline is { Zoom: <= 0 } vm && vm.Timeline.Clips.Count > 0 && Bounds.Width > Header)
            vm.Fit();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _loadingTimer.Stop();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (Timeline is { } vm)
        {
            vm.ViewportWidth = Math.Max(100, Bounds.Width - Header);
            if (vm.Zoom <= 0 && vm.Timeline.Clips.Count > 0)
                vm.Fit();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, TimelineLayout.Height);

    private static double X(TimelineViewModel vm, TimeSpan t) => TimelineLayout.X(vm.Zoom, vm.Scroll, t);

    private static TimeSpan T(TimelineViewModel vm, double x) => TimelineLayout.Time(vm.Zoom, vm.Scroll, x);

    // ---- Drawing ----------------------------------------------------------------------------------

    public override void Render(DrawingContext context)
    {
        _drewLoading = false;
        DrawTimeline(context);
        _loadingTimer.IsEnabled = _drewLoading;
    }

    private void DrawTimeline(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(Background, new Rect(size));
        if (Timeline is not { } vm)
            return;
        if (vm.Zoom <= 0)
        {
            DrawText(context, "Add videos to build a timeline. Drag clips to reorder, drag edges to trim, drag the audio row to fix sync.",
                new Point(Header + 12, VideoTop + VideoHeight / 2), TextBrush, 13);
            return;
        }

        DrawRuler(context, vm, size);
        context.FillRectangle(TrackBackground, new Rect(Header, VideoTop, size.Width, VideoHeight));
        context.FillRectangle(TrackBackground, new Rect(Header, AudioTop, size.Width, AudioHeight));
        context.FillRectangle(TrackBackground, new Rect(Header, TrackTop, size.Width, TrackHeight));

        using (context.PushClip(new Rect(Header, 0, Math.Max(0, size.Width - Header), size.Height)))
        {
            var start = TimeSpan.Zero;
            var clips = vm.Timeline.Clips;
            for (var i = 0; i < clips.Count; i++)
            {
                var clip = clips[i];
                var x0 = X(vm, start);
                var x1 = X(vm, start + clip.Duration);
                if (x1 >= Header && x0 <= size.Width)
                    DrawClip(context, vm, clip, start, x0, x1, size.Width);
                start += clip.Duration;
            }

            foreach (var trackClip in vm.State.AudioTrack)
            {
                var x0 = X(vm, trackClip.Start);
                var x1 = X(vm, trackClip.End);
                if (x1 >= Header && x0 <= size.Width)
                    DrawTrackClip(context, vm, trackClip, x0, x1, size.Width);
            }
            if (vm.AudioDrop is { TrackStart: { } dropStart } trackDrop)
                DrawTrackDrop(context, vm, trackDrop, dropStart, size.Width);
            // A2 past the timeline's end isn't heard: dim it.
            var end = X(vm, vm.Timeline.Duration);
            if (end < size.Width)
                context.FillRectangle(SilenceBrush, new Rect(Math.Max(end, Header), TrackTop, size.Width - Math.Max(end, Header), TrackHeight));

            DrawClipMarks(context, vm, size.Width);
            DrawFrameMarks(context, vm, size.Width);

            if (vm.Gestures is { IsReordering: true, InsertIndex: >= 0 } gestures)
            {
                var x = X(vm, vm.Timeline.StartOf(gestures.InsertIndex));
                context.DrawLine(DropPen, new Point(x, VideoTop - 4), new Point(x, AudioTop + AudioHeight + 4));
            }

            var ph = X(vm, vm.Playhead);
            if (ph >= Header - 1 && ph <= size.Width + 1)
            {
                context.DrawLine(PlayheadPen, new Point(ph, RulerHeight - 6), new Point(ph, size.Height));
                var head = new StreamGeometry();
                using (var g = head.Open())
                {
                    g.BeginFigure(new Point(ph - 6, RulerHeight - 12), true);
                    g.LineTo(new Point(ph + 6, RulerHeight - 12));
                    g.LineTo(new Point(ph, RulerHeight - 4));
                    g.EndFigure(true);
                }
                context.DrawGeometry(PlayheadPen.Brush, null, head);
            }
        }

        context.FillRectangle(HeaderBrush, new Rect(0, 0, Header, size.Height));
        DrawText(context, "V1", new Point(14, VideoTop + VideoHeight / 2 - 8), TextBrush, 12);
        // A1 and A2 are labelled by buttons over the header (they select the whole track; MainWindow.axaml).
        if (vm.SelectedTrack is { } whole)
        {
            var (top, height) = whole == MixTrack.A2 ? (TrackTop, TrackHeight) : (AudioTop, AudioHeight);
            context.DrawRectangle(null, SelectedPen, new Rect(Header + 1, top, Math.Max(1, size.Width - Header - 2), height), 4, 4);
        }
    }

    /// <summary>
    /// The clipping check's findings: a red band at the foot of the ruler and a red wash over A1 and A2, at least 3 px
    /// wide so a single clipped sample still shows when zoomed out. Faded once the project has changed since the check.
    /// </summary>
    private static void DrawClipMarks(DrawingContext context, TimelineViewModel vm, double width)
    {
        var marks = vm.ClipMarks;
        if (marks.Count == 0)
            return;
        var current = vm.ClipMarksCurrent;
        var wash = current ? ClipMarkBrush : StaleClipMarkBrush;
        var band = current ? ClipMarkRulerBrush : StaleClipMarkRulerBrush;
        var lastRight = double.NegativeInfinity;
        foreach (var mark in marks)
        {
            var x0 = X(vm, mark.Start);
            var x1 = Math.Max(X(vm, mark.End), x0 + 3);
            if (x1 < Header || x0 > width)
                continue;
            // Marks closer than a pixel would only stack their alpha.
            x0 = Math.Max(x0, lastRight);
            if (x1 <= x0)
                continue;
            lastRight = x1;
            context.FillRectangle(band, new Rect(x0, RulerHeight - 5, x1 - x0, 5));
            context.FillRectangle(wash, new Rect(x0, AudioTop, x1 - x0, TrackTop + TrackHeight - AudioTop));
        }
    }

    /// <summary>
    /// Frames marked for Export frames (only in that mode): an orange pin at the foot of the ruler and a line down through
    /// V1 and A1; the mark of the frame under the playhead is drawn bolder.
    /// </summary>
    private static void DrawFrameMarks(DrawingContext context, TimelineViewModel vm, double width)
    {
        if (!vm.ShowFrameMarks)
            return;
        var current = vm.FrameAtPlayhead;
        foreach (var placed in vm.FrameMarks)
        {
            var x = Math.Round(X(vm, placed.Position)) + 0.5;
            if (x < Header - FrameMarkGrab || x > width + FrameMarkGrab)
                continue;
            var atPlayhead = placed.Mark == current;
            context.DrawLine(atPlayhead ? FrameMarkPen : FrameMarkLinePen, new Point(x, RulerHeight - 2), new Point(x, AudioTop + AudioHeight));
            var pin = new StreamGeometry();
            using (var g = pin.Open())
            {
                g.BeginFigure(new Point(x - 4.5, RulerHeight - 13), true);
                g.LineTo(new Point(x + 4.5, RulerHeight - 13));
                g.LineTo(new Point(x + 4.5, RulerHeight - 6));
                g.LineTo(new Point(x, RulerHeight - 1.5));
                g.LineTo(new Point(x - 4.5, RulerHeight - 6));
                g.EndFigure(true);
            }
            context.DrawGeometry(FrameMarkBrush, FrameMarkOutlinePen, pin);
        }
    }

    /// <summary>Where the frame mark whose pin is under <paramref name="x"/> plays; null when none is (or marks aren't shown).</summary>
    private static TimeSpan? FrameMarkAt(TimelineViewModel vm, double x)
    {
        if (!vm.ShowFrameMarks)
            return null;
        TimeSpan? nearest = null;
        var nearestDistance = FrameMarkGrab;
        foreach (var mark in vm.FrameMarks)
        {
            var distance = Math.Abs(X(vm, mark.Position) - x);
            if (distance <= nearestDistance)
                (nearest, nearestDistance) = (mark.Position, distance);
        }
        return nearest;
    }

    private void DrawRuler(DrawingContext context, TimelineViewModel vm, Size size)
    {
        context.FillRectangle(RulerBackground, new Rect(0, 0, size.Width, RulerHeight));
        double[] steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200];
        var step = steps.FirstOrDefault(s => s * vm.Zoom >= 90, 7200);
        var ratio = step is 15 or 30 or 900 or 1800 ? 3 : step is 2 or 0.2 or 120 or 7200 ? 4 : 5;
        var minor = step / ratio;
        var last = vm.Scroll + (size.Width - Header) / vm.Zoom;
        var end = vm.Timeline.Duration.TotalSeconds;
        // Integer tick indexes: accumulating floating-point steps would drift and mislabel ticks.
        for (var k = (long)Math.Floor(vm.Scroll / minor); k * minor <= last; k++)
        {
            var t = k * minor;
            var x = Header + (t - vm.Scroll) * vm.Zoom;
            if (x < Header)
                continue;
            var major = k % ratio == 0;
            context.DrawLine(major ? TickPen : MinorTickPen, new Point(x, major ? 8 : 17), new Point(x, RulerHeight));
            if (major && t <= end + step)
                DrawText(context, RulerLabel(t, step), new Point(x + 4, 4), TextBrush, 10);
        }
    }

    private static string RulerLabel(double seconds, double step)
    {
        var t = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
        if (step < 1)
            return t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss\.f" : @"m\:ss\.f", CultureInfo.InvariantCulture);
        return t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
    }

    private void DrawClip(DrawingContext context, TimelineViewModel vm, Clip clip, TimeSpan start, double x0, double x1, double width)
    {
        var source = vm.State.Source(clip.SourceId);
        var color = SourceItemViewModel.Palette[vm.ColorIndex(clip.SourceId) % SourceItemViewModel.Palette.Length];
        var missing = source is null || vm.HasProblem(clip.SourceId);
        var selected = vm.Selection.Contains(clip.Id);
        var videoRect = new Rect(x0 + 1, VideoTop + 1, Math.Max(1, x1 - x0 - 2), VideoHeight - 2);
        var audioRect = new Rect(x0 + 1, AudioTop + 1, Math.Max(1, x1 - x0 - 2), AudioHeight - 2);
        var dragged = vm.Gestures.IsReordering && selected;
        var alpha = dragged ? (byte)110 : (byte)230;

        // Video row
        context.DrawRectangle(missing ? MissingBrush : new SolidColorBrush(color, alpha / 255.0), ClipPen, videoRect, 4, 4);
        if (vm.ShowKeyframes && source is not null && vm.Keyframes(source) is { } keyframes)
        {
            foreach (var k in keyframes.Times)
            {
                if (k < clip.In || k > clip.Out)
                    continue;
                var x = X(vm, start + (k - clip.In));
                if (x < Header || x > width)
                    continue;
                context.DrawLine(KeyframePen, new Point(x, videoRect.Top + 1), new Point(x, videoRect.Top + 8));
            }
        }
        using (context.PushClip(videoRect))
        {
            var name = source?.DisplayName ?? "missing";
            DrawText(context, name, new Point(Math.Max(videoRect.Left, Header) + 6, videoRect.Top + 6), LabelBrush, 12, FontWeight.SemiBold);
            DrawText(context, $"{TimeFormat.Display(clip.In)} – {TimeFormat.Display(clip.Out)}  ·  {TimeFormat.Display(clip.Duration)}",
                new Point(Math.Max(videoRect.Left, Header) + 6, videoRect.Top + 24), LabelBrush, 10);
        }

        // Audio row: the clip's own sound, or an audio file dropped on it (pastel, dark ink)
        var replaced = clip.ReplacedAudio;
        var heard = vm.State.AudioSourceOf(clip);
        var audioMissing = replaced is null ? missing : heard is null || vm.AudioFileHasProblem(replaced.FileId);
        IBrush audioFill = replaced is null
            ? new SolidColorBrush(Darken(color, 0.55), dragged ? 0.4 : 0.9)
            : new SolidColorBrush(SourceItemViewModel.AudioColor(vm.AudioColorIndex(replaced.FileId)), dragged ? 0.4 : 0.92);
        context.DrawRectangle(audioMissing ? MissingBrush : audioFill, ClipPen, audioRect, 4, 4);
        using (context.PushClip(audioRect))
        {
            var textX = Math.Max(audioRect.Left, Header) + 5;
            // The waveform first, so the badges and labels stay readable over it.
            var sound = vm.Heard(clip);
            if (sound is not null)
            {
                var layout = sound.Layout(clip);
                DrawSilence(context, vm, start, audioRect, layout, replaced is null ? HatchPen : InkHatchPen);
                if (layout is AudioLayout.Looped looped)
                    DrawSeams(context, vm, start, audioRect, looped, width);
                DrawWaveform(context, vm, start, audioRect, layout, vm.Waveform(sound.File), width, replaced is null ? WavePen : InkPen, vm.State.HeardVolume(clip));
            }
            if (clip.ActiveAudioOffset != TimeSpan.Zero)
            {
                var badge = DrawBadge(context, $"♪ {TimeFormat.Offset(clip.ActiveAudioOffset)}", new Point(textX, audioRect.Top + (audioRect.Height - 16) / 2));
                textX += badge + 6;
            }
            if (!Gain.IsUnity(clip.Volume))
            {
                var badge = DrawBadge(context, VolumeBadge(clip.Volume), new Point(textX, audioRect.Top + (audioRect.Height - 16) / 2));
                textX += badge + 6;
            }
            if (sound is null && heard is not null && vm.Info(heard.Id) is not null)
            {
                DrawText(context, "no audio", new Point(textX + 1, audioRect.Top + (audioRect.Height - 14) / 2), TextBrush, 11);
            }
            var loading = !audioMissing && heard is not null && vm.WaveformLoading(heard);
            if (replaced is not null)
            {
                // On a chip of the file's color, so the name stays readable over the waveform.
                var label = Text($"♫ {heard?.DisplayName ?? "missing audio file"}{(clip.LoopsAudio ? "  ⟳" : "")}",
                    audioMissing ? LabelBrush : InkBrush, 10, FontWeight.SemiBold);
                var chip = new Rect(textX, audioRect.Top + (audioRect.Height - label.Height - 2) / 2, label.Width + 10, label.Height + 2);
                if (!audioMissing)
                    context.DrawRectangle(audioFill, InkHatchPen, chip, 6, 6);
                context.DrawText(label, new Point(chip.X + 5, chip.Y + 1));
                textX = chip.Right + 6;
            }
            if (loading)
                DrawLoading(context, textX + 1, audioRect.Center.Y, replaced is null ? LabelBrush : InkBrush);
        }

        if (vm.AudioDrop is { } drop && drop.ClipId == clip.Id)
        {
            context.DrawRectangle(new SolidColorBrush(drop.Color, 0.95), DropPen, audioRect, 4, 4);
            context.DrawRectangle(null, DropPen, videoRect, 4, 4);
            using (context.PushClip(audioRect))
                DrawText(context, $"♫ {drop.Name}", new Point(Math.Max(audioRect.Left, Header) + 6, audioRect.Top + (audioRect.Height - 14) / 2),
                    InkBrush, 11, FontWeight.SemiBold);
        }

        if (selected)
        {
            context.DrawRectangle(null, SelectedPen, videoRect.Deflate(1), 4, 4);
            context.DrawRectangle(null, SelectedPen, audioRect.Deflate(1), 4, 4);
        }
    }

    private static string VolumeBadge(double gain) => $"vol {Gain.Percent(gain)}";

    /// <summary>An A2 clip: its file's color with dark ink, the waveform scaled by its volume, its name and volume.</summary>
    private void DrawTrackClip(DrawingContext context, TimelineViewModel vm, TrackClip clip, double x0, double x1, double width)
    {
        var rect = new Rect(x0 + 1, TrackTop + 1, Math.Max(1, x1 - x0 - 2), TrackHeight - 2);
        var file = vm.State.AudioFile(clip.FileId);
        var missing = file is null || vm.AudioFileHasProblem(clip.FileId);
        var fill = new SolidColorBrush(SourceItemViewModel.AudioColor(vm.AudioColorIndex(clip.FileId)), 0.92);
        context.DrawRectangle(missing ? MissingBrush : fill, ClipPen, rect, 4, 4);
        using (context.PushClip(rect))
        {
            var textX = Math.Max(rect.Left, Header) + 5;
            if (vm.Heard(clip) is { } heard)
            {
                // The clip as a stretch of its file played once from its in point.
                var layout = new AudioLayout.Placed(new AudioPlacement(TimeSpan.Zero, clip.In, clip.Duration, clip.Duration), clip.In);
                DrawWaveform(context, vm, clip.Start, rect, layout, vm.Waveform(heard.File), width, InkPen, vm.State.HeardVolume(clip));
            }
            var label = Text($"♫ {file?.DisplayName ?? "missing audio file"}", missing ? LabelBrush : InkBrush, 10, FontWeight.SemiBold);
            var chip = new Rect(textX, rect.Top + (rect.Height - label.Height - 2) / 2, label.Width + 10, label.Height + 2);
            if (!missing)
                context.DrawRectangle(fill, InkHatchPen, chip, 6, 6);
            context.DrawText(label, new Point(chip.X + 5, chip.Y + 1));
            textX = chip.Right + 6;
            if (!Gain.IsUnity(clip.Volume))
                textX += DrawBadge(context, VolumeBadge(clip.Volume), new Point(textX, rect.Top + (rect.Height - 16) / 2)) + 6;
            if (!missing && file is not null && vm.WaveformLoading(file))
                DrawLoading(context, textX + 1, rect.Center.Y, InkBrush);
        }
        if (vm.Selection.Contains(clip.Id))
            context.DrawRectangle(null, SelectedPen, rect.Deflate(1), 4, 4);
    }

    /// <summary>Where an audio file dragged onto A2 would land.</summary>
    private void DrawTrackDrop(DrawingContext context, TimelineViewModel vm, AudioDropTarget drop, TimeSpan start, double width)
    {
        var x0 = X(vm, start);
        // A file whose length isn't known yet shows as a short block.
        var x1 = drop.TrackLength > TimeSpan.Zero ? X(vm, start + drop.TrackLength) : x0 + 120;
        var rect = new Rect(x0 + 1, TrackTop + 1, Math.Max(4, Math.Min(x1, width + 4) - x0 - 2), TrackHeight - 2);
        context.DrawRectangle(new SolidColorBrush(drop.Color, 0.7), DropPen, rect, 4, 4);
        using (context.PushClip(rect))
            DrawText(context, $"♫ {drop.Name}", new Point(Math.Max(rect.Left, Header) + 6, rect.Top + (rect.Height - 14) / 2), InkBrush, 11, FontWeight.SemiBold);
    }

    /// <summary>Hatches the parts of the clip where the slipped audio runs past the file (silence on export).</summary>
    private void DrawSilence(DrawingContext context, TimelineViewModel vm, TimeSpan start, Rect rect, AudioLayout layout, IPen hatchPen)
    {
        foreach (var span in layout.Spans())
        {
            if (!span.IsSilence)
                continue;
            var a = X(vm, start + span.At);
            var b = X(vm, start + span.At + span.Length);
            if (b - a < 1)
                continue;
            var r = new Rect(a, rect.Top, b - a, rect.Height);
            context.FillRectangle(SilenceBrush, r);
            using (context.PushClip(r))
                for (var x = a - rect.Height; x < b; x += 8)
                    context.DrawLine(hatchPen, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Top));
        }
    }

    /// <summary>Marks where a looped audio file starts again; only the first seam when they would be under 2 px apart.</summary>
    private void DrawSeams(DrawingContext context, TimelineViewModel vm, TimeSpan start, Rect rect, AudioLayout.Looped layout, double width)
    {
        var dense = layout.Loop.Period.TotalSeconds * vm.Zoom < 2;
        var from = dense ? TimeSpan.Zero : T(vm, Math.Max(rect.Left, Header)) - start;
        foreach (var at in layout.Edges(from, T(vm, Math.Min(rect.Right, width)) - start))
        {
            var x = Math.Round(X(vm, start + at)) + 0.5;
            if (x >= rect.Left && x <= rect.Right)
                context.DrawLine(SeamPen, new Point(x, rect.Top + 2), new Point(x, rect.Bottom - 2));
            if (dense)
                break;
        }
    }

    /// <param name="gain">The clip's volume: the waveform is drawn as loud as it will sound (up to the row's height).</param>
    private void DrawWaveform(DrawingContext context, TimelineViewModel vm, TimeSpan start, Rect rect, AudioLayout layout,
        Core.Media.Waveform? waveform, double width, IPen pen, double gain = 1)
    {
        if (waveform is null)
            return;
        var mid = rect.Top + rect.Height / 2;
        var half = rect.Height / 2 - 3;
        var left = Math.Max(rect.Left, Header);
        var right = Math.Min(rect.Right, width);
        var perPixel = TimeSpan.FromSeconds(1 / vm.Zoom);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            for (var x = Math.Floor(left); x < right; x++)
            {
                var fileTime = layout.FileTime(T(vm, x) - start);
                if (fileTime + perPixel < TimeSpan.Zero || fileTime > waveform.Duration)
                    continue;
                var h = Math.Min(half, waveform.Max(fileTime, fileTime + perPixel) / 255.0 * half * gain);
                if (h < 0.5)
                    h = 0.5;
                g.BeginFigure(new Point(x + 0.5, mid - h), false);
                g.LineTo(new Point(x + 0.5, mid + h));
                g.EndFigure(false);
            }
        }
        context.DrawGeometry(null, pen, geometry);
    }

    /// <summary>
    /// "Loading" and three dots pulsing one after another, where the waveform will be. The letters' cap height
    /// to baseline is centered on <paramref name="midY"/> (the "g" tail hangs below, as it does in any label).
    /// </summary>
    private void DrawLoading(DrawingContext context, double x, double midY, IBrush brush)
    {
        const double dotRadius = 1.1;
        _drewLoading = true;
        var color = ((ISolidColorBrush)brush).Color;
        var text = Text("Loading", new SolidColorBrush(color, 0.75), 11);
        var capTop = text.BuildGeometry(default)?.Bounds.Top ?? 0;
        var top = Math.Round(midY - (capTop + text.Baseline) / 2);
        context.DrawText(text, new Point(x, top));
        var phase = Environment.TickCount64 % (long)LoadingPeriod.TotalMilliseconds / LoadingPeriod.TotalMilliseconds;
        var y = top + text.Baseline - dotRadius;
        for (var i = 0; i < 3; i++)
        {
            var t = phase - i * 0.15;
            var lit = Math.Max(0, Math.Sin(2 * Math.PI * (t - Math.Floor(t))));
            var dot = new SolidColorBrush(color, 0.2 + 0.8 * lit);
            context.DrawEllipse(dot, null, new Point(x + text.Width + 2.5 + dotRadius + i * 4, y), dotRadius, dotRadius);
        }
    }

    /// <returns>The badge's width.</returns>
    private static double DrawBadge(DrawingContext context, string text, Point at)
    {
        var formatted = Text(text, BadgeTextBrush, 10, FontWeight.SemiBold);
        var rect = new Rect(at.X, at.Y, formatted.Width + 10, formatted.Height + 2);
        context.DrawRectangle(BadgeBrush, null, rect, 6, 6);
        context.DrawText(formatted, new Point(at.X + 5, at.Y + 1));
        return rect.Width;
    }

    private static Color Darken(Color c, double factor) =>
        Color.FromRgb((byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor));

    private static FormattedText Text(string text, IBrush brush, double size, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Font.FontFamily, FontStyle.Normal, weight), size, brush);

    private static void DrawText(DrawingContext context, string text, Point at, IBrush brush, double size, FontWeight weight = FontWeight.Normal) =>
        context.DrawText(Text(text, brush, size, weight), at);

    // ---- Input ------------------------------------------------------------------------------------

    private static TimelineHit HitTest(TimelineViewModel vm, Point p) => TimelineLayout.HitTest(vm.State, vm.Zoom, vm.Scroll, p.X, p.Y);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Timeline is not { Zoom: > 0 } vm || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Focus();
        var p = e.GetPosition(this);
        if (p.X < Header)
            return;
        e.Handled = true;
        var hit = HitTest(vm, p);
        // A double-click on a clip zooms to it; the first click has already selected it.
        if (e.ClickCount == 2 && hit.ClipId is { } clipId && hit.Zone != TimelineZone.Ruler)
        {
            vm.FitClip(clipId);
            return;
        }
        // A click on a frame mark's pin puts the playhead exactly on the marked frame (so M unmarks it).
        if (hit.Zone == TimelineZone.Ruler && FrameMarkAt(vm, p.X) is { } mark)
            hit = hit with { Time = mark };
        e.Pointer.Capture(this);
        vm.Gestures.Press(hit, (e.KeyModifiers & EditMenu.CommandModifier) != 0, (e.KeyModifiers & KeyModifiers.Shift) != 0);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Timeline is not { Zoom: > 0 } vm)
            return;
        var p = e.GetPosition(this);
        if (!vm.Gestures.IsActive)
        {
            // Read-only (a tool is running): clips can only be clicked to select them, so nothing shows a drag cursor.
            Cursor = p.X < Header || vm.IsReadOnly ? Cursor.Default : HitTest(vm, p).Zone switch
            {
                TimelineZone.TrimIn or TimelineZone.TrimOut or TimelineZone.TrackTrimIn or TimelineZone.TrackTrimOut => ResizeCursor,
                TimelineZone.Audio => SlipCursor,
                TimelineZone.Clip or TimelineZone.TrackClip => HandCursor,
                _ => Cursor.Default,
            };
            return;
        }
        vm.Gestures.Move(T(vm, p.X), shift: (e.KeyModifiers & KeyModifiers.Shift) != 0, alt: (e.KeyModifiers & KeyModifiers.Alt) != 0);
        if (vm.Gestures.IsReordering)
            InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.LeftShift or Key.RightShift)
            Timeline?.Gestures.ShiftChanged(true);
        if (e.Key is Key.LeftAlt or Key.RightAlt)
            Timeline?.Gestures.AltChanged(true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift)
            Timeline?.Gestures.ShiftChanged(false);
        if (e.Key is Key.LeftAlt or Key.RightAlt)
            Timeline?.Gestures.AltChanged(false);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (Timeline is not { } vm || !vm.Gestures.IsActive)
            return;
        vm.Gestures.Release();
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Timeline?.Gestures.Abort();
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Timeline is not { Zoom: > 0 } vm)
            return;
        var p = e.GetPosition(this);
        if ((e.KeyModifiers & EditMenu.CommandModifier) != 0 || (e.KeyModifiers & KeyModifiers.Alt) != 0)
        {
            vm.ZoomBy(Math.Pow(1.15, e.Delta.Y), Math.Max(0, p.X - Header));
        }
        else
        {
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            var maxScroll = Math.Max(0, vm.Timeline.Duration.TotalSeconds - vm.ViewportWidth / vm.Zoom * 0.5);
            vm.Scroll = Math.Clamp(vm.Scroll - delta * 60 / vm.Zoom, 0, maxScroll);
        }
        e.Handled = true;
    }

}
