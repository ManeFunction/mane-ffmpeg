using System.Collections.Immutable;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Editing;

/// <summary>A frame mark and where the timeline plays it (the first place, when clips repeat the frame).</summary>
public readonly record struct PlacedFrameMark(FrameMark Mark, TimeSpan Position);

/// <summary>
/// Frame marks (Export frames): which frame the timeline shows at a time, where it plays a marked frame, and marking or
/// unmarking one.
/// </summary>
public static class FrameMarkEditor
{
    /// <summary>The marks in their stored order (by video, then time), each frame once.</summary>
    public static ImmutableList<FrameMark> Normalize(IEnumerable<FrameMark> marks) =>
        [.. marks.Distinct().OrderBy(m => m.SourceId, StringComparer.Ordinal).ThenBy(m => m.Time)];

    /// <summary>
    /// The frame the timeline shows at <paramref name="time"/>: the frame of the clip under it that has started by then
    /// (the next clip's first frame on a cut; the last frame at the very end). Null with no clips or while the clip's
    /// video isn't analyzed (<paramref name="grid"/> returns null), when its frames aren't known.
    /// </summary>
    public static FrameMark? FrameAt(Timeline timeline, TimeSpan time, Func<string, CutGrid?> grid)
    {
        var clips = timeline.Clips;
        if (clips.Count == 0)
            return null;
        var start = TimeSpan.Zero;
        foreach (var clip in clips)
        {
            var end = start + clip.Duration;
            if (time < end || ReferenceEquals(clip, clips[^1]))
            {
                // At the very end the last frame stays on screen (a millisecond before the end is inside it at any
                // usual frame rate, and far enough from its end not to count as on the next frame).
                var offset = time < end ? time - start : clip.Duration - TimeSpan.FromMilliseconds(1);
                return Frame(clip, clip.In + (offset < TimeSpan.Zero ? TimeSpan.Zero : offset), grid);
            }
            start = end;
        }
        return null;
    }

    private static FrameMark? Frame(Clip clip, TimeSpan sourceTime, Func<string, CutGrid?> grid)
    {
        if (grid(clip.SourceId) is not { } g)
            return null;
        return new FrameMark(clip.SourceId, TimeFormat.SnapToFrame(sourceTime, g.FrameRate, g.FramePhase, Math.Floor));
    }

    /// <summary>
    /// Where the timeline plays <paramref name="mark"/>: in every clip of its video that shows the frame, at the clip's
    /// start when the clip starts partway into the frame.
    /// </summary>
    public static IEnumerable<TimeSpan> Positions(Timeline timeline, FrameMark mark, Func<string, CutGrid?> grid)
    {
        var frame = grid(mark.SourceId) is { FrameRate.IsValid: true } g ? TimeFormat.FrameDuration(g.FrameRate) : TimeSpan.Zero;
        var start = TimeSpan.Zero;
        foreach (var clip in timeline.Clips)
        {
            if (clip.SourceId == mark.SourceId && mark.Time < clip.Out && (mark.Time >= clip.In || mark.Time + frame > clip.In))
                yield return start + (mark.Time > clip.In ? mark.Time - clip.In : TimeSpan.Zero);
            start += clip.Duration;
        }
    }

    /// <summary>The marks the timeline plays, at their first place, in timeline order; marks no clip plays are left out.</summary>
    public static IReadOnlyList<PlacedFrameMark> Placed(ProjectState state, Func<string, CutGrid?> grid) =>
    [
        .. state.FrameMarks
            .Select(m => (Mark: m, At: Positions(state.Timeline, m, grid).Cast<TimeSpan?>().FirstOrDefault()))
            .Where(p => p.At is not null)
            .Select(p => new PlacedFrameMark(p.Mark, p.At!.Value))
            .OrderBy(p => p.Position),
    ];

    /// <summary>Marks <paramref name="mark"/>, or unmarks it when it's marked already.</summary>
    public static ImmutableList<FrameMark> Toggle(ImmutableList<FrameMark> marks, FrameMark mark) =>
        marks.Contains(mark) ? marks.Remove(mark) : Normalize(marks.Add(mark));
}
