using System.Globalization;
using System.Text;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>Video copied without re-encoding: cut at keyframes and joined by the concat demuxer.</summary>
public static partial class ExportPlanner
{
    private static ExportPlan StreamCopy(Context ctx)
    {
        var notes = new List<string>();
        var first = ctx.Items[0];
        foreach (var item in ctx.Items.Skip(1))
        {
            if (CopyMismatch(item.Video, first.Video) is { } mismatch)
                throw new ExportPlanException(
                    $"Stream copy can only join videos with the same format, but \"{item.Source.DisplayName}\" " +
                    $"differs from \"{first.Source.DisplayName}\" ({mismatch}). Use an encoding preset.");
        }

        // Effective in points: the keyframe at or before each in point.
        var starts = new List<TimeSpan>();
        var maxShift = TimeSpan.Zero;
        var shifted = 0;
        foreach (var item in ctx.Items)
        {
            if (!ctx.Job.Keyframes.TryGetValue(item.Source.Id, out var keyframes) || keyframes.Times.Count == 0)
                throw new ExportPlanException($"Keyframes of \"{item.Source.DisplayName}\" aren't known yet.");
            var start = KeyframeAtOrBefore(keyframes.Times, item.Clip.In);
            if (item.Clip.In - start > Tolerance)
            {
                shifted++;
                maxShift = TimeSpan.FromTicks(Math.Max(maxShift.Ticks, (item.Clip.In - start).Ticks));
            }
            starts.Add(start);
        }
        if (shifted > 0)
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"Stream copy cuts at keyframes: {shifted} clip(s) start earlier, by up to {maxShift.TotalSeconds:0.###} s. Turn on keyframe snapping to see exact cuts."));

        var allHaveAudio = ctx.Items.All(i => i.Audio is not null);
        var sameAudio = allHaveAudio && ctx.Items.All(i =>
            i.Audio!.Codec == first.Audio!.Codec && i.Audio.SampleRate == first.Audio.SampleRate
            && i.Audio.Channels == first.Audio.Channels && i.Audio.Index == first.Audio.Index);
        var copyAudio = ctx.AnyAudio && ctx.Args.AudioCopy && sameAudio && ctx.CopyBlocker is null;

        // Where the container seeks unreliably (MPEG-TS…), the concat demuxer's inpoint lands early, so each
        // clip is first cut into an exact temporary segment and the segments are joined.
        var segmented = ctx.Items.Any(i => i.Media.HasUnreliableSeeking);
        // How long a segment runs before its keyframe: with copied audio, it starts at the keyframe's decode
        // time, the reorder delay earlier, but no earlier than the file. A clip from the file's first keyframe
        // therefore has a shorter lead; the durations in the list make up for it, so clips join without a gap.
        var leads = ctx.Items.Select((item, i) =>
        {
            var delay = ctx.Job.Keyframes[item.Source.Id].ReorderDelay;
            return segmented && copyAudio ? (starts[i] < delay ? starts[i] : delay) : TimeSpan.Zero;
        }).ToList();
        var steps = new List<ExportStep>();
        var list = new StringBuilder("ffconcat version 1.0\n");
        for (var i = 0; i < ctx.Items.Count; i++)
        {
            var item = ctx.Items[i];
            var length = item.Clip.Out - starts[i];
            var delay = ctx.Job.Keyframes[item.Source.Id].ReorderDelay;
            var toEnd = item.Clip.Out >= item.Media.Duration - Tolerance;
            if (segmented)
            {
                var segment = Path.Combine(ctx.Job.WorkDirectory, $"segment{i:D3}.mkv");
                var seek = starts[i] > PreRoll ? starts[i] - PreRoll : TimeSpan.Zero;
                var cut = new List<string>(Prefix);
                cut.AddRange([.. GeneratedTimes(item.Media), "-ss", TimeFormat.Seconds(seek), "-i", item.Source.Path, "-map", $"0:{item.Video.Index}"]);
                // Output-side seek and length compare decode timestamps; the keyframe decodes "delay" early.
                var cutStart = starts[i] - delay - seek;
                var cutLength = length;
                if (copyAudio)
                    cut.AddRange(["-map", $"0:{item.Audio!.Index}"]);
                else
                {
                    // With video alone, ffmpeg counts output time from the video's first timestamp rather than
                    // the container start, and a seek even slightly past the keyframe drops its whole GOP.
                    // Seek by that difference and half a frame earlier; the frame before is no keyframe and
                    // isn't copied.
                    var margin = TimeFormat.FrameDuration(item.Video.FrameRate) / 2;
                    cutStart -= item.Video.StartOffset + margin;
                    cutLength += margin;
                }
                cut.AddRange(["-c", "copy", "-ss", TimeFormat.Seconds(cutStart)]);
                if (!toEnd)
                    cut.AddRange(["-t", TimeFormat.Seconds(cutLength)]);
                cut.AddRange(["-f", "matroska", segment]);
                steps.Add(new ExportStep($"Cutting clip {i + 1} of {ctx.Items.Count}", cut, length, false));
                list.Append("file ").Append(ConcatQuote(segment)).Append('\n');
            }
            else
            {
                list.Append("file ").Append(ConcatQuote(item.Source.Path)).Append('\n')
                    .Append("inpoint ").Append(TimeFormat.Seconds(starts[i] + item.Media.StartTime)).Append('\n');
                // The concat demuxer stops at a *decode* timestamp; with B-frames the next GOP's keyframe is
                // decoded before the cut, so stop earlier by the reorder delay. A clip ending at the file end
                // simply runs to the end.
                if (!toEnd)
                    list.Append("outpoint ").Append(TimeFormat.Seconds(item.Clip.Out - delay + item.Media.StartTime)).Append('\n');
            }
            // Explicit length, so the next segment starts at the real cut and not at the earlier outpoint.
            var nextLead = i + 1 < ctx.Items.Count ? leads[i + 1] : leads[i];
            list.Append("duration ").Append(TimeFormat.Seconds(length + leads[i] - nextLead)).Append('\n');
        }
        var listPath = Path.Combine(ctx.Job.WorkDirectory, "segments.ffconcat");
        var videoMap = segmented ? "0:0" : $"0:{first.Video.Index}";
        var audioMap = segmented ? "0:1" : $"0:{first.Audio?.Index}";

        // Audio that isn't copied goes through a filter graph, shifted like the concat input (see ConcatShift).
        var filteredAudio = !copyAudio && ctx.AnyAudio;
        // Input 0 is the concat list.
        var inputs = new GraphInputs(first: 1);
        var graph = new StringBuilder();
        var outputTokens = ctx.Args.OutputTokens;
        if (filteredAudio)
        {
            AppendAudio(graph, ctx, inputs, starts);
            AppendConcat(graph, ctx.Items.Count, video: false, audio: true, null, ctx.Args.AudioFilter, audioOut: "ashift", track: ctx.HasTrack);
            outputTokens = AudioTokens(ctx, true, notes,
                AudioReencodeReason(ctx, otherwise: allHaveAudio ? "the clips' audio formats differ" : "some clips have no audio"));
        }

        IReadOnlyList<string> JoinArguments(string shift)
        {
            var a = new List<string>(Prefix) { "-f", "concat", "-safe", "0", "-i", listPath };
            if (filteredAudio)
            {
                a.AddRange(inputs.Arguments);
                a.AddRange(["-filter_complex", $"{graph};[ashift]asetpts=PTS+{shift}/TB[aout]", "-map", videoMap, "-map", "[aout]"]);
            }
            else
            {
                a.AddRange(["-map", videoMap]);
                if (copyAudio)
                    a.AddRange(["-map", audioMap]);
            }
            a.AddRange(outputTokens);
            a.AddRange(ContainerFlags(ctx, IsHevc(ctx.Args, first)));
            a.Add(ctx.Out);
            return a;
        }

        var duration = TimeSpan.Zero;
        for (var i = 0; i < ctx.Items.Count; i++)
            duration += ctx.Items[i].Clip.Out - starts[i];
        steps.Add(new ExportStep(segmented ? "Joining" : "Copying", JoinArguments(ConcatShift.Placeholder), duration, true)
        {
            Shift = filteredAudio ? new ConcatShift(listPath, JoinArguments) : null,
        });
        return new ExportPlan(ExportMode.StreamCopy, steps, [new PlannedFile(listPath, list.ToString())], duration, notes);
    }

    public static TimeSpan KeyframeAtOrBefore(IReadOnlyList<TimeSpan> keyframes, TimeSpan time)
    {
        var best = keyframes[0];
        foreach (var k in keyframes)
        {
            if (k > time + Tolerance)
                break;
            best = k;
        }
        return best > time ? time : best;
    }

    /// <summary>What keeps <paramref name="video"/> from joining <paramref name="first"/> without re-encoding, or null.</summary>
    private static string? CopyMismatch(VideoStreamInfo video, VideoStreamInfo first)
    {
        static string Format(VideoStreamInfo v) => $"{v.Codec} {v.Width}×{v.Height}";
        // Rotation as a turn: -90 and 270 are the same one.
        static int Turn(VideoStreamInfo v) => (v.Rotation % 360 + 360) % 360;
        if (Format(video) != Format(first))
            return $"{Format(video)} instead of {Format(first)}";
        if (video.PixelFormat != first.PixelFormat)
            return $"{video.PixelFormat} colors instead of {first.PixelFormat}";
        if (Turn(video) != Turn(first))
            return $"rotated by {Turn(video)}° instead of {Turn(first)}°";
        if (!video.SampleAspectRatio.Equivalent(first.SampleAspectRatio))
            return "another pixel shape";
        if (video.Index != first.Index)
            return "another order of streams";
        if (video.DecoderSetup is { } setup && first.DecoderSetup is { } firstSetup && setup != firstSetup)
            return "encoded with other HEVC settings";
        return null;
    }

    private static string ConcatQuote(string path) => "'" + path.Replace("'", "'\\''") + "'";
}
