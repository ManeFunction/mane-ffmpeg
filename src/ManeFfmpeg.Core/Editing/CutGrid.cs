using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Editing;

/// <summary>
/// Where cuts may land in one source, and how long it is. Every cut lands on a whole frame. With
/// <see cref="Keyframes"/> (snapping for stream copy, which can only start a clip on a keyframe), in points
/// land on the nearest keyframe instead.
/// </summary>
public sealed record CutGrid(TimeSpan Duration, Rational FrameRate = default, TimeSpan FramePhase = default,
    IReadOnlyList<TimeSpan>? Keyframes = null)
{
    public static CutGrid For(MediaInfo media, IReadOnlyList<TimeSpan>? keyframes = null) =>
        new(media.Duration, media.Video?.FrameRate ?? default, media.Video?.StartOffset ?? TimeSpan.Zero, keyframes);

    /// <summary>For a source that hasn't been analyzed: nothing to snap to, and a clip can't grow past its out point.</summary>
    public static CutGrid Unknown(Clip clip) => new(clip.Out);

    public TimeSpan SnapInPoint(TimeSpan time) =>
        Keyframes is { Count: > 0 } keyframes ? keyframes.MinBy(k => Math.Abs((k - time).Ticks)) : SnapOutPoint(time);

    public TimeSpan SnapOutPoint(TimeSpan time) => TimeFormat.SnapToFrame(time, FrameRate, FramePhase);

    /// <summary>The last in point at or before <paramref name="time"/> (the first keyframe when none is).</summary>
    public TimeSpan InPointAtOrBefore(TimeSpan time) =>
        Keyframes is { Count: > 0 } keyframes
            ? keyframes.LastOrDefault(k => k <= time, keyframes[0])
            : TimeFormat.SnapToFrame(time, FrameRate, FramePhase, Math.Floor);

    /// <summary>The first in point at or after <paramref name="time"/> (the end of the source when none is).</summary>
    public TimeSpan InPointAtOrAfter(TimeSpan time) =>
        Keyframes is { Count: > 0 } keyframes
            ? keyframes.FirstOrDefault(k => k >= time, Duration)
            : TimeFormat.SnapToFrame(time, FrameRate, FramePhase, Math.Ceiling);
}
