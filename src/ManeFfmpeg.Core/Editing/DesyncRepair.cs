using System.Collections.Immutable;
using System.Globalization;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Editing;

/// <summary>How one audio break was repaired.</summary>
public enum DesyncFixKind
{
    /// <summary>A gap: cut right after it, so the clip after starts in sync.</summary>
    Cut,

    /// <summary>Extra audio: cut before and after it, and the piece between replays the audio just before it.</summary>
    ReplayedBefore,

    /// <summary>Like <see cref="ReplayedBefore"/>, but with the audio just after it (the audio before it has a break too).</summary>
    ReplayedAfter,

    /// <summary>Like <see cref="ReplayedBefore"/>, but silent: no clean audio next to it to replay.</summary>
    Muted,

    /// <summary>A replay: the repeated picture is cut out, and the sound after it slipped back in sync.</summary>
    RemovedReplay,

    /// <summary>A replay: the sound after it is slipped back in sync (the repeated picture stays, as cuts must land on
    /// keyframes, or there was none).</summary>
    Slipped,
}

/// <summary>A repaired place: where it is on the timeline and what the repair did.</summary>
/// <param name="At">Where it starts on the timeline (after the repair).</param>
/// <param name="Piece">How long the piece over it is, or how much repeated picture was cut out (zero for a cut).</param>
/// <param name="What">What was wrong there, such as "a 0.33 s gap".</param>
public sealed record DesyncFix(string SourceId, TimeSpan At, DesyncFixKind Kind, TimeSpan Piece, string What);

/// <summary>
/// Repairs audio breaks (<see cref="AudioBreak"/>) inside clips, so the sound stays in sync with the picture wherever
/// samples are played back to back (the preview, players of copied audio). A clip read from a fresh start is always in sync, so a
/// break only does harm inside a clip, from the break to the clip's end:
/// <list type="bullet">
/// <item>a gap is cut right after it: the sound up to the cut is early by the gap, the clip after it is in sync;</item>
/// <item>extra audio is cut out of the clip's own read: the piece from the in point before it to the in point after
/// it plays the clean audio just before it instead (what a recorder re-sending packets repeats anyway), slipped by the
/// piece's length.</item>
/// </list>
/// Replays (<see cref="ReplayEvent"/>, a recorder writing a stretch twice with ordinary timestamps) are repaired first:
/// the sound after one is off by <see cref="ReplayEvent.Slip"/> for the rest of the file, so a clip across it is cut
/// where the picture goes on again and the part after is slipped; the repeated picture is cut out where an in point can
/// land right after it (not while snapping to keyframes). A clip wholly after a replay gets the slip when it has none
/// of its own yet.
/// Cuts land on the clip's grid like any split (keyframes while snapping to them). Clips playing replaced audio are
/// left alone. Repairing again changes nothing.
/// </summary>
public static class DesyncRepair
{
    /// <param name="reports">A source's scan (times are 0-based file time, in order), or null when it wasn't scanned.</param>
    public static (Timeline Timeline, IReadOnlyList<DesyncFix> Fixes) Apply(
        Timeline timeline, Func<string, AudioBreakReport?> reports, Func<string, CutGrid?> grids)
    {
        var clips = ImmutableList.CreateBuilder<Clip>();
        var fixes = new List<DesyncFix>();
        var start = TimeSpan.Zero;
        foreach (var clip in timeline.Clips)
        {
            var report = clip.ReplacedAudio is null ? reports(clip.SourceId) : null;
            if (report is null)
            {
                clips.Add(clip);
                start += clip.Duration;
                continue;
            }
            var grid = grids(clip.SourceId) ?? CutGrid.Unknown(clip);
            var (parts, replayFixes) = Replays(clip, report.Replays, grid, start);
            fixes.AddRange(replayFixes);
            foreach (var part in parts)
            {
                Clip? rest = part;
                var restStart = start;
                foreach (var b in report.Breaks)
                {
                    // A break only matters where the clip reads across it.
                    if (rest is null || b.Start >= rest.AudioOut || b.End <= rest.AudioIn)
                        continue;
                    var repair = b.IsOverlap ? Overlap(rest, b, report.Breaks, grid) : Gap(rest, b, grid);
                    if (repair is not { } r)
                        continue;
                    // Cuts don't move anything on the timeline, so the break is where it was in the clip.
                    var at = restStart + Max(b.Start + rest.AudioSlip - rest.In, TimeSpan.Zero);
                    fixes.Add(new DesyncFix(clip.SourceId, at, r.Kind, r.Piece, b.Describe()));
                    clips.AddRange(r.Done);
                    restStart += r.Done.Aggregate(TimeSpan.Zero, (sum, c) => sum + c.Duration);
                    rest = r.Rest;
                }
                if (rest is not null)
                    clips.Add(rest);
                start += part.Duration;
            }
        }
        return fixes.Count == 0 ? (timeline, fixes) : (timeline with { Clips = clips.ToImmutable() }, [.. fixes.OrderBy(f => f.At)]);
    }

    /// <summary>An in point this close after a replay's picture lets the repeated picture be cut out.</summary>
    private static readonly TimeSpan RemoveSlack = TimeSpan.FromMilliseconds(100);

    /// <summary>The clip with its replays repaired: the parts it becomes, in order, and what was repaired.</summary>
    private static (List<Clip> Parts, List<DesyncFix> Fixes) Replays(Clip clip, IReadOnlyList<ReplayEvent> events, CutGrid grid, TimeSpan start)
    {
        var fixes = new List<DesyncFix>();
        // The picture's times are measured; on the clip's grid they are whole frames.
        var significant = events.Where(e => e.Slip.Duration() >= TimeSpan.FromMilliseconds(1))
            .Select(e => e with { VideoStart = grid.SnapOutPoint(e.VideoStart), VideoEnd = grid.SnapOutPoint(e.VideoEnd) })
            .OrderBy(e => e.VideoEnd).ToList();
        var rest = clip;
        // A clip wholly after replays plays sound that is off by all of them; a slip of its own is left alone (the
        // user's, or this repair's).
        var expected = significant.Where(e => e.VideoEnd <= clip.In).Aggregate(TimeSpan.Zero, (sum, e) => sum + e.Slip);
        if (expected != TimeSpan.Zero && clip.AudioOffset == TimeSpan.Zero && expected.Duration() <= TimelineEditor.MaxAudioOffset)
        {
            rest = clip with { AudioOffset = expected };
            var what = string.Create(CultureInfo.InvariantCulture,
                $"sound {expected.Duration().TotalSeconds:0.##} s {(expected < TimeSpan.Zero ? "late" : "early")} after a repeat earlier in the video");
            fixes.Add(new DesyncFix(clip.SourceId, start, DesyncFixKind.Slipped, TimeSpan.Zero, what));
        }

        var parts = new List<Clip>();
        var restStart = start;
        foreach (var e in significant.Where(e => e.VideoEnd > clip.In && e.VideoEnd < clip.Out))
        {
            var cut = grid.InPointAtOrAfter(e.VideoEnd);
            if (cut - rest.In < TimelineEditor.MinClipDuration || rest.Out - cut < TimelineEditor.MinClipDuration)
                continue;
            var offset = rest.AudioOffset + e.Slip;
            if (offset.Duration() > TimelineEditor.MaxAudioOffset)
                continue;
            var removing = e.HasVideo && cut - e.VideoEnd <= RemoveSlack;
            var until = removing ? Max(e.VideoStart, rest.In) : cut;
            var keep = until - rest.In >= TimelineEditor.MinClipDuration;
            if (keep)
                parts.Add(rest with { Out = until });
            var at = restStart + (keep ? until - rest.In : TimeSpan.Zero);
            fixes.Add(new DesyncFix(clip.SourceId, at, removing ? DesyncFixKind.RemovedReplay : DesyncFixKind.Slipped,
                removing ? cut - (keep ? until : rest.In) : TimeSpan.Zero, e.Describe()));
            if (keep)
                restStart += until - rest.In;
            rest = rest with { Id = keep ? Ids.New() : rest.Id, In = cut, AudioOffset = offset };
        }
        parts.Add(rest);
        return (parts, fixes);
    }

    /// <summary>The clips a repair finished, the rest of the clip (which may hold more breaks) and what it did.</summary>
    private readonly record struct Repair(List<Clip> Done, Clip? Rest, DesyncFixKind Kind, TimeSpan Piece);

    /// <summary>A gap: one cut at the first in point after it.</summary>
    private static Repair? Gap(Clip clip, AudioBreak b, CutGrid grid)
    {
        var cut = grid.InPointAtOrAfter(b.End + clip.AudioSlip);
        if (cut - clip.In < TimelineEditor.MinClipDuration || clip.Out - cut < TimelineEditor.MinClipDuration)
            return null;
        return new Repair([clip with { Out = cut }], clip with { Id = Ids.New(), In = cut }, DesyncFixKind.Cut, TimeSpan.Zero);
    }

    /// <summary>
    /// Extra audio: a piece from the in point before it to the in point after it, playing clean audio; null when the clip
    /// already is that piece, muted.
    /// </summary>
    private static Repair? Overlap(Clip clip, AudioBreak b, IReadOnlyList<AudioBreak> all, CutGrid grid)
    {
        var slip = clip.AudioSlip;
        var from = grid.InPointAtOrBefore(b.Start + slip);
        if (from - clip.In < TimelineEditor.MinClipDuration)
            from = clip.In;
        var to = grid.InPointAtOrAfter(Max(b.End + slip, from + TimelineEditor.MinClipDuration));
        if (clip.Out - to < TimelineEditor.MinClipDuration)
            to = clip.Out;
        // Too short to be a clip: start it one in point earlier (and at the clip's start only when that's close).
        if (to - from < TimelineEditor.MinClipDuration)
            from = grid.InPointAtOrBefore(to - TimelineEditor.MinClipDuration);
        if (from - clip.In < TimelineEditor.MinClipDuration)
            from = clip.In;
        var length = to - from;

        // The audio just before the piece, else just after it, else silence. A read must stay in the file and must not
        // cross squeezed audio itself.
        bool Clean(TimeSpan readFrom) =>
            readFrom >= TimeSpan.Zero && !all.Any(o => o.IsOverlap && o.Start < readFrom + length && o.End > readFrom);
        var (kind, extra) = Clean(from - slip - length) ? (DesyncFixKind.ReplayedBefore, length)
            : Clean(to - slip) ? (DesyncFixKind.ReplayedAfter, -length)
            : (DesyncFixKind.Muted, TimeSpan.Zero);
        if ((clip.AudioOffset + extra).Duration() > TimelineEditor.MaxAudioOffset)
            (kind, extra) = (DesyncFixKind.Muted, TimeSpan.Zero);
        // A muted piece looks the same to the next repair: it's done already.
        if (kind == DesyncFixKind.Muted && from == clip.In && to == clip.Out && clip.Volume == 0)
            return null;

        var piece = clip with { Id = from == clip.In ? clip.Id : Ids.New(), In = from, Out = to };
        piece = kind == DesyncFixKind.Muted ? piece with { Volume = 0 } : piece with { AudioOffset = clip.AudioOffset + extra };
        List<Clip> done = from > clip.In ? [clip with { Out = from }, piece] : [piece];
        return new Repair(done, to < clip.Out ? clip with { Id = Ids.New(), In = to } : null, kind, length);
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
