using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Tests;

/// <summary>Exports real timelines with ffmpeg and checks durations and A/V sync of the result.</summary>
public class ExportIntegrationTests(FfmpegFixture media) : IClassFixture<FfmpegFixture>
{
    private const double FrameTolerance = 0.045;
    private const double BeepTolerance = 0.03;

    private static readonly Preset FastEncode = new()
    {
        Id = "test-encode",
        Name = "fast encode",
        Arguments = "-c:v libx264 -preset ultrafast -crf 30 -c:a copy",
        Extension = "mp4",
    };

    private static readonly Preset SlowEncode = Preset.ForStorage with { Arguments = "-c:v libx265 -preset veryslow -c:a copy" };

    private static Clip C(string source, double inS, double outS, double offsetMs = 0) => new()
    {
        Id = Guid.NewGuid().ToString("N"), SourceId = source,
        In = TimeSpan.FromSeconds(inS), Out = TimeSpan.FromSeconds(outS), AudioOffset = TimeSpan.FromMilliseconds(offsetMs),
    };

    /// <summary>The crop the next export uses (xUnit makes a new instance per test).</summary>
    private CropRect? _crop;

    private async Task<(ExportPlan Plan, ExportResult Result, string Output)> ExportAsync(
        Preset preset, string extension, IEnumerable<(string Id, string Path)> sources, params Clip[] clips)
    {
        var infos = new Dictionary<string, MediaInfo>();
        var keyframes = new Dictionary<string, KeyframeIndex>();
        var list = new List<SourceMedia>();
        var kf = new KeyframeService(FfmpegFixture.Tools!);
        foreach (var (id, path) in sources)
        {
            list.Add(new SourceMedia { Id = id, Path = path });
            infos[id] = await media.ProbeAsync(path);
            keyframes[id] = await kf.GetAsync(path, infos[id]);
        }
        var output = Path.Combine(media.Directory, $"out-{Guid.NewGuid():N}.{extension}");
        var work = Path.Combine(media.Directory, "work-" + Guid.NewGuid().ToString("N"));
        var plan = ExportPlanner.Plan(new ExportJob
        {
            State = new ProjectState([.. list], new Timeline([.. clips])).WithCrop(_crop),
            Media = infos,
            Preset = preset,
            OutputPath = output,
            WorkDirectory = work,
            Keyframes = keyframes,
        });
        var result = await new ExportRunner(FfmpegFixture.Tools!).RunAsync(plan, null, CancellationToken.None);
        Assert.True(result.Outcome == ExportOutcome.Succeeded, $"{result.Message}\n{result.Log}\n{plan.CommandText("ffmpeg")}");
        Assert.False(Directory.Exists(work));
        return (plan, result, output);
    }

    /// <summary>
    /// Stream copy keeps a few hundredths of a second before the first keyframe (B-frame delay, AAC priming),
    /// shifting everything equally; compare after removing that common shift.
    /// </summary>
    private static void AssertCopyTimes(double[] expectedFlashes, double[] expectedBeeps, List<double> flashes, List<double> beeps)
    {
        Assert.NotEmpty(flashes);
        var shift = flashes[0] - expectedFlashes[0];
        Assert.InRange(shift, -0.01, 0.12);
        AssertTimes(expectedFlashes.Select(f => f + shift), flashes, FrameTolerance, $"flashes (shift {shift:0.000})");
        AssertTimes(expectedBeeps.Select(b => b + shift), beeps, BeepTolerance, $"beeps (shift {shift:0.000})");
    }

    private static void AssertTimes(IEnumerable<double> expected, IReadOnlyList<double> actual, double tolerance, string what)
    {
        var e = expected.ToList();
        Assert.True(e.Count == actual.Count, $"{what}: expected [{string.Join(", ", e)}] but got [{string.Join(", ", actual)}]");
        for (var i = 0; i < e.Count; i++)
            Assert.True(Math.Abs(e[i] - actual[i]) <= tolerance, $"{what}: expected [{string.Join(", ", e)}] but got [{string.Join(", ", actual)}]");
    }

    [FfmpegFact]
    public async Task Encode_reorders_mixed_sources_and_keeps_offsets_in_sync()
    {
        // a: 3.5–7.0 (flashes at 4, 6), b: 1.0–3.5 with audio 120 ms late, c (720p25): 2.5–5.1 with audio 80 ms early.
        var (plan, _, output) = await ExportAsync(FastEncode, "mp4", [("a", media.Sync30), ("c", media.Sync25)],
            C("a", 3.5, 7.0), C("a", 1.0, 3.5, +120), C("c", 2.5, 5.1, -80));

        Assert.Equal(ExportMode.Encode, plan.Mode);
        Assert.Contains(plan.Notes, n => n.Contains("re-encoded"));
        var (flashes, beeps, duration) = await media.MeasureAsync(output);
        Assert.InRange(duration, 8.55, 8.65);
        AssertTimes([0.5, 2.5, 4.5, 7.5], flashes, FrameTolerance, "flashes");
        AssertTimes([0.5, 2.5, 4.62, 7.42], beeps, BeepTolerance, "beeps");
        var info = await media.ProbeAsync(output);
        Assert.Equal(640, info.Video!.Width);
    }

    /// <summary>AVI with B-frames, which has no presentation times.</summary>
    [FfmpegFact]
    public async Task Stream_copy_cuts_avi_at_its_keyframes()
    {
        var avi = Path.Combine(media.Directory, "bframes.avi");
        await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-loglevel", "error", "-y", "-i", media.Sync30,
            "-c:v", "mpeg4", "-bf", "2", "-g", "30", "-sc_threshold", "1000000000", "-q:v", "4", "-c:a", "libmp3lame", avi]).ExecuteAsync();
        var keyframes = await new KeyframeService(FfmpegFixture.Tools!).GetAsync(avi, await media.ProbeAsync(avi));
        Assert.InRange(keyframes.Times.Count, 10, 16);

        // Cut on keyframes, so the flashes at 4 and 6 s come a known time after them.
        var first = keyframes.Times.Last(t => t.TotalSeconds < 3.5).TotalSeconds;
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mkv", [("a", avi)], C("a", first, 7.5), C("a", 0, 3));
        Assert.Equal(ExportMode.StreamCopy, plan.Mode);
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        var second = 7.5 - first;
        AssertCopyTimes([4 - first, 6 - first, second + 2], [4 - first, 6 - first, second + 2], flashes.Where(f => Math.Abs(f - second) > 0.3).ToList(),
            beeps.Where(b => Math.Abs(b - second) > 0.3).ToList());
        // The whole file, copied into another container.
        await ExportAsync(Preset.CopyToMp4, "mp4", [("a", avi)], C("a", 0, 13));
    }

    [FfmpegFact]
    public async Task A_keyframe_scan_that_failed_is_tried_again()
    {
        var path = Path.Combine(media.Directory, "comes-later.mp4");
        var info = await media.ProbeAsync(media.Sync30);
        var keyframes = new KeyframeService(FfmpegFixture.Tools!);
        var error = await Assert.ThrowsAsync<FfprobeException>(() => keyframes.GetAsync(path, info));
        Assert.Contains("comes-later.mp4", error.Message);
        Assert.Null(keyframes.TryGet(path, info));
        File.Copy(media.Sync30, path);
        Assert.Equal(12, (await keyframes.GetAsync(path, info)).Times.Count);
    }

    /// <summary>
    /// Audio that starts 2 s into the video, or has a 1 s gap in its timestamps, stays in sync in every way of exporting it.
    /// </summary>
    [FfmpegFact]
    public async Task Audio_that_starts_late_or_has_a_gap_stays_where_it_is()
    {
        var late = Path.Combine(media.Directory, "late.mp4");
        // Beeps at 2, 4, 6… with the flashes, and no audio at all before 2 s.
        await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-loglevel", "error", "-y", "-i", media.NoAudio,
            "-itsoffset", "2", "-t", "6", "-i", media.Sync30, "-map", "0:v", "-map", "1:a", "-c", "copy", late]).ExecuteAsync();
        var stream = Assert.Single((await media.ProbeAsync(late)).AudioStreams);
        Assert.InRange(stream.StartOffset.TotalSeconds, 1.9, 2.01);

        // The filter graph, from the start and from 1 s.
        var (plan, _, output) = await ExportAsync(FastEncode, "mp4", [("a", late)], C("a", 0, 5), C("a", 1, 6));
        Assert.Equal(ExportMode.Encode, plan.Mode);
        AssertTimes([2.0, 4.0, 6.0, 8.0], (await media.MeasureAsync(output)).Beeps, BeepTolerance, "encoded beeps");

        // Copied next to the video, which keeps timestamps.
        (plan, _, output) = await ExportAsync(FastEncode, "mp4", [("a", late)], C("a", 1, 6));
        Assert.Equal(ExportMode.SingleClipAudioCopy, plan.Mode);
        AssertTimes([1.0, 3.0], (await media.MeasureAsync(output)).Beeps, BeepTolerance, "copied beeps");

        // Alone, a copy would lose the silence before it, unless the clip starts after it.
        (plan, _, output) = await ExportAsync(Preset.ExtractAudio, "flac", [("a", late)], C("a", 0, 5.5));
        Assert.Equal(ExportMode.AudioEncode, plan.Mode);
        AssertTimes([2.0, 4.0], (await media.MeasureAudioAsync(output)).Beeps, BeepTolerance, "extracted beeps");
        (plan, _, _) = await ExportAsync(Preset.ExtractAudio, "m4a", [("a", late)], C("a", 3, 5.5));
        Assert.Equal(ExportMode.AudioCopy, plan.Mode);

        // Beeps at 0, 2, 5 and 7 s of the gap file, behind a 6 s video (one right at the start isn't measured).
        var gap = Path.Combine(media.Directory, "gap.mp4");
        await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-loglevel", "error", "-y", "-i", media.NoAudio,
            "-i", media.AudioGap, "-map", "0:v", "-map", "1:a", "-c", "copy", "-t", "6", gap]).ExecuteAsync();
        (_, _, output) = await ExportAsync(FastEncode, "mp4", [("a", gap)], C("a", 0, 6), C("a", 1, 6));
        AssertTimes([2.0, 5.0, 7.0, 10.0], (await media.MeasureAsync(output)).Beeps, 0.045, "beeps around the gap");
    }

    /// <summary>A PAL widescreen clip (720×576, shown as 1024×576) joined to a 16:9 one keeps its shape.</summary>
    [FfmpegFact]
    public async Task Joined_clips_with_non_square_pixels_arent_squeezed()
    {
        async Task<string> MakeAsync(string name, string size, string sar)
        {
            var path = Path.Combine(media.Directory, name);
            await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", $"color=white:s={size}:r=30:d=2,setsar={sar}", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", path]).ExecuteAsync();
            return path;
        }
        var hd = await MakeAsync("square.mp4", "1280x720", "1");
        foreach (var (sar, expected) in new[] { ("64/45", "crop=1280:720:0:0"), ("16/15", "crop=960:720:160:0"), ("1", "crop=900:720:190:0") })
        {
            var pal = await MakeAsync($"pal{sar.Replace('/', '-')}.mp4", "720x576", sar);
            var (_, _, output) = await ExportAsync(FastEncode, "mp4", [("a", hd), ("b", pal)], C("a", 0, 1), C("b", 0, 2));
            var detected = await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-hide_banner", "-ss", "1.5", "-i", output,
                "-vf", "cropdetect=limit=100:round=2:reset=1", "-f", "null", "-"]).ExecuteBufferedAsync();
            Assert.Contains(expected, detected.StandardError);
        }
    }

    /// <summary>
    /// HEVC decoded with another clip's parameter sets is garbage or nothing at all; x265 also writes its settings into
    /// the header, so files that differ only in quality must still count as the same.
    /// </summary>
    [FfmpegFact]
    public async Task Stream_copy_joins_hevc_only_with_the_same_settings()
    {
        async Task<string> MakeAsync(string name, string preset, string crf)
        {
            var path = Path.Combine(media.Directory, name);
            await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-loglevel", "error", "-y", "-i", media.NoAudio, "-t", "3",
                "-c:v", "libx265", "-preset", preset, "-crf", crf, "-x265-params", "log-level=error", path]).ExecuteAsync();
            return path;
        }
        var fast = await MakeAsync("hevc-fast.mp4", "ultrafast", "35");
        var better = await MakeAsync("hevc-better.mp4", "ultrafast", "25");
        var slow = await MakeAsync("hevc-slow.mp4", "medium", "35");

        await ExportAsync(Preset.PlaneCopy, "mp4", [("a", fast), ("b", better)], C("a", 0, 3), C("b", 0, 3));
        var refused = await Assert.ThrowsAsync<ExportPlanException>(() =>
            ExportAsync(Preset.PlaneCopy, "mp4", [("a", fast), ("b", slow)], C("a", 0, 3), C("b", 0, 3)));
        Assert.Contains("HEVC settings", refused.Message);
    }

    [FfmpegFact]
    public async Task Extract_audio_copies_one_clip_into_its_codecs_file_type()
    {
        // Beeps every 2 s from 0: a clip from 3.0 to 7.5 hears them at 1.0 and 3.0.
        var (plan, _, output) = await ExportAsync(Preset.ExtractAudio, "m4a", [("a", media.Sync30)], C("a", 3.0, 7.5));
        Assert.Equal(ExportMode.AudioCopy, plan.Mode);
        var info = await media.ProbeAsync(output);
        Assert.Null(info.Video);
        Assert.Equal("aac", Assert.Single(info.AudioStreams).Codec);
        var (beeps, duration) = await media.MeasureAudioAsync(output);
        Assert.InRange(duration, 4.45, 4.55);
        AssertTimes([1.0, 3.0], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Extract_audio_copies_alac_into_m4a()
    {
        var (plan, _, output) = await ExportAsync(Preset.ExtractAudio, "m4a", [("a", media.SyncAlac)], C("a", 1.0, 5.5));
        Assert.Equal(ExportMode.AudioCopy, plan.Mode);
        Assert.Equal("alac", Assert.Single((await media.ProbeAsync(output)).AudioStreams).Codec);
        var (beeps, _) = await media.MeasureAudioAsync(output);
        AssertTimes([1.0, 3.0], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Extract_audio_joins_several_clips_losslessly_with_their_offsets()
    {
        // a: 3.5–7.0 (beeps at 4, 6), then 1.0–3.5 with audio 120 ms late (beep at 2).
        var (plan, _, output) = await ExportAsync(Preset.ExtractAudio, "flac", [("a", media.Sync30)], C("a", 3.5, 7.0), C("a", 1.0, 3.5, +120));
        Assert.Equal(ExportMode.AudioEncode, plan.Mode);
        Assert.Equal("flac", Assert.Single((await media.ProbeAsync(output)).AudioStreams).Codec);
        var (beeps, duration) = await media.MeasureAudioAsync(output);
        Assert.InRange(duration, 5.95, 6.05);
        AssertTimes([0.5, 2.5, 4.62], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Built_in_for_storage_preset_encodes_hevc_with_quicktime_tag()
    {
        var (plan, _, output) = await ExportAsync(Preset.ForStorage, "mp4", [("a", media.Sync30)], C("a", 3.5, 6.0), C("a", 1.0, 2.5));
        Assert.Contains("hvc1", plan.Steps[0].Arguments);
        var info = await media.ProbeAsync(output);
        Assert.Equal("hevc", info.Video!.Codec);
        Assert.Equal("yuv420p10le", info.Video.PixelFormat);
        Assert.InRange(info.Duration.TotalSeconds, 3.95, 4.05);
    }

    [FfmpegFact]
    public async Task Plane_copy_cuts_on_keyframes_and_copies_audio_without_offsets()
    {
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mp4", [("a", media.Sync30)], C("a", 3.0, 7.0), C("a", 1.0, 3.5));
        Assert.Equal(ExportMode.StreamCopy, plan.Mode);
        Assert.Contains("0:1", plan.Steps[0].Arguments);
        var (flashes, beeps, duration) = await media.MeasureAsync(output);
        Assert.InRange(duration, 6.45, 6.65);
        AssertCopyTimes([1.0, 3.0, 5.0], [1.0, 3.0, 5.0], flashes, beeps);
    }

    [FfmpegFact]
    public async Task Plane_copy_with_offsets_reencodes_audio_only()
    {
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mp4", [("a", media.Sync30)],
            C("a", 3.0, 7.0), C("a", 1.0, 3.5, +120), C("a", 5.0, 7.5, -80));
        Assert.Equal(ExportMode.StreamCopy, plan.Mode);
        Assert.Contains(plan.Notes, n => n.Contains("offsets"));
        var (flashes, beeps, duration) = await media.MeasureAsync(output);
        Assert.InRange(duration, 8.95, 9.15);
        AssertCopyTimes([1.0, 3.0, 5.0, 7.5], [1.0, 3.0, 5.12, 7.42], flashes, beeps);
        var info = await media.ProbeAsync(output);
        Assert.Equal("h264", info.Video!.Codec);
    }

    [FfmpegFact]
    public async Task Plane_copy_snaps_in_points_to_keyframes()
    {
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mp4", [("a", media.Sync30)], C("a", 3.5, 7.0));
        Assert.Contains(plan.Notes, n => n.Contains("keyframes"));
        var info = await media.ProbeAsync(output);
        Assert.InRange(info.Duration.TotalSeconds, 3.95, 4.15);
    }

    [FfmpegFact]
    public async Task Single_clip_keeps_audio_lossless_with_offset()
    {
        var (plan, _, output) = await ExportAsync(FastEncode, "mp4", [("a", media.Sync30)], C("a", 3.5, 8.0, +120));
        Assert.Equal(ExportMode.SingleClipAudioCopy, plan.Mode);
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        AssertTimes([0.5, 2.5], flashes, FrameTolerance, "flashes");
        AssertTimes([0.62, 2.62], beeps, BeepTolerance, "beeps");
        Assert.Equal("aac", (await media.ProbeAsync(output)).AudioStreams[0].Codec);
    }

    [FfmpegFact]
    public async Task Single_clip_keeps_alac_audio_lossless_with_offset()
    {
        var preset = FastEncode with { Extension = "mov" };
        var (plan, _, output) = await ExportAsync(preset, "mov", [("a", media.SyncAlac)], C("a", 1.5, 6.0, +120));
        Assert.Equal(ExportMode.SingleClipAudioCopy, plan.Mode);
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        AssertTimes([0.5, 2.5], flashes, FrameTolerance, "flashes");
        AssertTimes([0.62, 2.62], beeps, BeepTolerance, "beeps");
        Assert.Equal("alac", (await media.ProbeAsync(output)).AudioStreams[0].Codec);
    }

    [FfmpegFact]
    public async Task Single_clip_offset_past_file_start_adds_leading_silence()
    {
        var (plan, _, output) = await ExportAsync(FastEncode, "mp4", [("a", media.Sync30)], C("a", 0.0, 4.0, +500));
        Assert.Equal(ExportMode.SingleClipAudioCopy, plan.Mode);
        var (_, beeps, _) = await media.MeasureAsync(output);
        AssertTimes([0.5, 2.5], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Whole_file_runs_preset_unchanged()
    {
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mp4", [("a", media.Sync30)], C("a", 0, 12));
        Assert.Equal(ExportMode.Passthrough, plan.Mode);
        Assert.Contains("copy", plan.Steps[0].Arguments);
        Assert.InRange((await media.ProbeAsync(output)).Duration.TotalSeconds, 11.9, 12.1);
    }

    [FfmpegFact]
    public async Task Crop_cuts_the_picture_in_every_encoding_mode_and_keeps_sync()
    {
        _crop = new CropRect(0.25, 0.1, 0.5, 0.6);
        var (whole, _, wholeOut) = await ExportAsync(FastEncode, "mp4", [("a", media.Sync30)], C("a", 0, 12));
        var (single, _, singleOut) = await ExportAsync(FastEncode, "mp4", [("a", media.Sync30)], C("a", 3.5, 8.0, +120));
        var (joined, _, joinedOut) = await ExportAsync(FastEncode, "mp4", [("a", media.Sync30), ("c", media.Sync25)],
            C("a", 3.5, 7.0), C("c", 2.5, 5.1, -80));
        Assert.Equal([ExportMode.Passthrough, ExportMode.SingleClipAudioCopy, ExportMode.Encode], [whole.Mode, single.Mode, joined.Mode]);

        var first = (await media.ProbeAsync(media.Sync30)).Video!;
        var expected = OutputFrame.Of([first]).Pixels(_crop);
        foreach (var output in new[] { wholeOut, singleOut, joinedOut })
        {
            var video = (await media.ProbeAsync(output)).Video!;
            Assert.Equal((expected.Width, expected.Height), (video.Width, video.Height));
        }
        // The flashes fill the frame, so they still show; cropping doesn't move picture against sound.
        var (flashes, beeps, _) = await media.MeasureAsync(joinedOut);
        // a 3.5–7.0 flashes at 4 and 6; c from 2.5 flashes at 4, 1.5 s into it, with its audio 80 ms early.
        AssertTimes([0.5, 2.5, 5.0], flashes, FrameTolerance, "flashes");
        AssertTimes([0.5, 2.5, 4.92], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Clips_without_audio_get_silence()
    {
        var (_, _, output) = await ExportAsync(FastEncode, "mkv", [("a", media.Sync30), ("n", media.NoAudio)],
            C("n", 1.0, 3.0), C("a", 3.5, 5.0));
        var (flashes, beeps, duration) = await media.MeasureAsync(output);
        Assert.InRange(duration, 3.45, 3.6);
        AssertTimes([1.0, 2.5], flashes, FrameTolerance, "flashes");
        AssertTimes([2.5], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Transport_stream_with_nonzero_start_time_cuts_correctly()
    {
        var info = await media.ProbeAsync(media.TransportStream);
        Assert.True(info.StartTime > TimeSpan.Zero);
        var (encodePlan, _, encoded) = await ExportAsync(FastEncode, "mp4", [("t", media.TransportStream)], C("t", 1.5, 4.5));
        var (flashes, _, _) = await media.MeasureAsync(encoded);
        AssertTimes([0.5, 2.5], flashes, FrameTolerance, "encoded flashes\n" + encodePlan.CommandText("ffmpeg"));
        Assert.Equal(ExportMode.SingleClipAudioCopy, encodePlan.Mode);

        // TS video starts ~21 ms after the container start; this file has a keyframe at 1.1213 s.
        var (copyPlan, _, copied) = await ExportAsync(Preset.PlaneCopy, "ts", [("t", media.TransportStream)], C("t", 1.13, 4.5));
        Assert.Equal(2, copyPlan.Steps.Count);
        var (copiedFlashes, copiedBeeps, _) = await media.MeasureAsync(copied);
        AssertCopyTimes([0.9, 2.9], [0.9, 2.9], copiedFlashes, copiedBeeps);
    }

    [FfmpegFact]
    public async Task Transport_stream_plane_copy_from_the_first_keyframe_joins_without_a_gap()
    {
        // The first clip starts at the file's start, where there's less audio before its keyframe than at other
        // cuts. The second cut's keyframe (and its lead-in) sits between two beeps.
        var info = await media.ProbeAsync(media.TransportStream);
        var keyframes = (await new KeyframeService(FfmpegFixture.Tools!).GetAsync(media.TransportStream, info)).Times;
        var second = ExportPlanner.KeyframeAtOrBefore(keyframes, TimeSpan.FromSeconds(5.5)).TotalSeconds;
        Assert.InRange(second, 4.2, 5.5);
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mkv", [("t", media.TransportStream)], C("t", 0, 3), C("t", 5.5, 8.0));
        Assert.Equal(ExportMode.StreamCopy, plan.Mode);
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        double[] expected = [2, 3 + (6 - second)];
        AssertCopyTimes(expected, expected, flashes, beeps);
    }

    [FfmpegFact]
    public async Task Transport_stream_plane_copy_with_offset_keeps_the_first_gop()
    {
        // The offset forces filtered audio, so each segment is cut from the video stream alone.
        var (plan, _, output) = await ExportAsync(Preset.PlaneCopy, "mkv", [("t", media.TransportStream)], C("t", 1.13, 4.5, +120));
        Assert.Equal(ExportMode.StreamCopy, plan.Mode);
        var (flashes, beeps, duration) = await media.MeasureAsync(output);
        Assert.InRange(duration, 3.3, 3.5);
        AssertCopyTimes([0.9, 2.9], [1.02, 3.02], flashes, beeps);
    }

    /// <summary>Clip <c>a in–out</c> of the sync file playing the tone file instead, dropped at its in point.</summary>
    private static Clip T(double inS, double outS, double offsetMs = 0, bool loop = false, double? anchor = null) => C("a", inS, outS) with
    {
        ReplacedAudio = new AudioReplacement
        {
            FileId = "t", Anchor = TimeSpan.FromSeconds(anchor ?? inS), Offset = TimeSpan.FromMilliseconds(offsetMs), Loop = loop,
        },
    };

    /// <summary>Exports clips of the sync file with the tone file available as replacement audio.</summary>
    private async Task<(ExportPlan Plan, string Output)> ExportReplacedAsync(Preset preset, params Clip[] clips)
    {
        var infos = new Dictionary<string, MediaInfo> { ["a"] = await media.ProbeAsync(media.Sync30), ["t"] = await media.ProbeAsync(media.Tone) };
        var keyframes = new Dictionary<string, KeyframeIndex> { ["a"] = await new KeyframeService(FfmpegFixture.Tools!).GetAsync(media.Sync30, infos["a"]) };
        var output = Path.Combine(media.Directory, $"out-{Guid.NewGuid():N}.mp4");
        var work = Path.Combine(media.Directory, "work-" + Guid.NewGuid().ToString("N"));
        var plan = ExportPlanner.Plan(new ExportJob
        {
            State = new ProjectState([new SourceMedia { Id = "a", Path = media.Sync30 }], new Timeline([.. clips]), [new SourceMedia { Id = "t", Path = media.Tone }]),
            Media = infos, Preset = preset, OutputPath = output, WorkDirectory = work, Keyframes = keyframes,
        });
        var result = await new ExportRunner(FfmpegFixture.Tools!).RunAsync(plan, null, CancellationToken.None);
        Assert.True(result.Outcome == ExportOutcome.Succeeded, $"{result.Message}\n{result.Log}\n{plan.CommandText("ffmpeg")}");
        return (plan, output);
    }

    [FfmpegFact]
    public async Task Replaced_audio_plays_once_from_where_it_was_dropped()
    {
        // The video's own beeps (output 1, 3, 5) are gone; the tone beeps once at 0.3 s.
        var (_, output) = await ExportReplacedAsync(FastEncode, T(1.0, 8.0));
        var (flashes, beeps, duration) = await media.MeasureAsync(output);
        Assert.InRange(duration, 6.95, 7.1);
        AssertTimes([1, 3, 5], flashes, FrameTolerance, "flashes");
        AssertTimes([0.3], beeps, BeepTolerance, "beeps");
    }

    [Theory]
    [InlineData(0, new[] { 0.3, 3.3, 6.3 })]
    [InlineData(500, new[] { 0.8, 3.8, 6.8 })]
    [InlineData(-1000, new[] { 2.3, 5.3 })]
    public async Task Looped_audio_repeats_from_its_slipped_phase(double offsetMs, double[] expected)
    {
        if (FfmpegFixture.Tools is null)
            return;
        var (plan, output) = await ExportReplacedAsync(FastEncode, T(1.0, 8.0, offsetMs, loop: true));
        // A few repetitions of a long file: read piece by piece, not held in memory by aloop.
        Assert.DoesNotContain(plan.Steps[0].Arguments, a => a.Contains("aloop"));
        var (_, beeps, _) = await media.MeasureAsync(output);
        AssertTimes(expected, beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Split_halves_continue_the_looped_audio()
    {
        var (_, output) = await ExportReplacedAsync(FastEncode, T(1.0, 4.0, loop: true), T(4.0, 8.0, loop: true, anchor: 1.0));
        var (_, beeps, _) = await media.MeasureAsync(output);
        AssertTimes([0.3, 3.3, 6.3], beeps, BeepTolerance, "beeps");
    }

    [FfmpegFact]
    public async Task Plane_copy_keeps_replaced_audio_in_sync_with_copied_video()
    {
        var (plan, output) = await ExportReplacedAsync(Preset.PlaneCopy, T(1.0, 8.0));
        Assert.Equal(ExportMode.StreamCopy, plan.Mode);
        Assert.Contains(plan.Notes, n => n.Contains("replaced audio"));
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        AssertCopyTimes([1, 3, 5], [0.3], flashes, beeps);
    }

    [FfmpegFact]
    public async Task Own_and_replaced_audio_mix_on_one_timeline()
    {
        // a 3.5–7.0 with its own beeps (0.5, 2.5), then a 1.0–3.5 playing the tone from 3.5 s.
        var (_, output) = await ExportReplacedAsync(FastEncode, C("a", 3.5, 7.0), T(1.0, 3.5));
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        AssertTimes([0.5, 2.5, 4.5], flashes, FrameTolerance, "flashes");
        AssertTimes([0.5, 2.5, 3.8], beeps, BeepTolerance, "beeps");
    }

    /// <summary>A plan for <see cref="FfmpegFixture.Sync30"/>, writing <paramref name="name"/>.mp4 without running it.</summary>
    private async Task<ExportPlan> PlanAsync(Preset preset, string name, params Clip[] clips)
    {
        var infos = new Dictionary<string, MediaInfo> { ["a"] = await media.ProbeAsync(media.Sync30) };
        return ExportPlanner.Plan(new ExportJob
        {
            State = new ProjectState([new SourceMedia { Id = "a", Path = media.Sync30 }], new Timeline([.. clips])),
            Media = infos, Preset = preset,
            OutputPath = Path.Combine(media.Directory, name + ".mp4"), WorkDirectory = Path.Combine(media.Directory, "work-" + name),
        });
    }

    /// <summary>Keeps every report as it arrives, on ffmpeg's output thread.</summary>
    private sealed class ProgressLog : IProgress<ExportProgress>
    {
        private readonly List<ExportProgress> _reports = [];

        public int Count
        {
            get
            {
                lock (_reports)
                    return _reports.Count;
            }
        }

        public TimeSpan Done
        {
            get
            {
                lock (_reports)
                    return _reports.LastOrDefault()?.Done ?? TimeSpan.Zero;
            }
        }

        public void Report(ExportProgress value)
        {
            lock (_reports)
                _reports.Add(value);
        }
    }

    /// <summary>Pids of the processes whose command line mentions <paramref name="text"/> (on Windows, of the ffmpeg.exe ones).</summary>
    private static async Task<string> ProcessesMentioningAsync(string text)
    {
        // Windows has no pgrep, and .NET doesn't expose other processes' command lines there; CIM does. Matching only
        // ffmpeg.exe keeps PowerShell, whose own command line holds the text, out; the text travels in a variable.
        var command = OperatingSystem.IsWindows()
            ? Cli.Wrap("powershell").WithArguments(["-NoProfile", "-NonInteractive", "-Command",
                    "Get-CimInstance Win32_Process -Filter \"Name='ffmpeg.exe'\" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($env:MANE_MENTION) } | ForEach-Object { $_.ProcessId }"])
                .WithEnvironmentVariables(env => env.Set("MANE_MENTION", text))
            : Cli.Wrap("pgrep").WithArguments(["-f", text]);
        return (await command.WithValidation(CommandResultValidation.None).ExecuteBufferedAsync()).StandardOutput.Trim();
    }

    [FfmpegFact]
    public async Task Cancel_removes_partial_output()
    {
        var plan = await PlanAsync(SlowEncode, "cancelled", C("a", 0.5, 11.0), C("a", 0, 0.4));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var result = await new ExportRunner(FfmpegFixture.Tools!).RunAsync(plan, new ProgressLog(), cts.Token);
        Assert.Equal(ExportOutcome.Cancelled, result.Outcome);
        Assert.False(File.Exists(plan.OutputPath));
        Assert.False(Directory.Exists(plan.WorkDirectory));
    }

    [FfmpegFact]
    public async Task Pause_freezes_ffmpeg_and_resume_finishes_the_export()
    {
        var plan = await PlanAsync(SlowEncode, "paused", C("a", 0.5, 6.0), C("a", 0, 0.4));
        var runner = new ExportRunner(FfmpegFixture.Tools!);
        var progress = new ProgressLog();
        var wall = Stopwatch.StartNew();
        var run = Task.Run(() => runner.RunAsync(plan, progress, CancellationToken.None));
        await Wait.Until(() => progress.Done > TimeSpan.Zero, "ffmpeg's first progress");

        runner.Pause();
        // Output ffmpeg wrote just before it stopped may still be in the pipe.
        await Task.Delay(300);
        var frozen = progress.Done;
        await Task.Delay(1500);
        Assert.Equal(frozen, progress.Done);
        Assert.False(run.IsCompleted, run.IsCompleted
            ? $"the export ended while paused, at {frozen} of {plan.Duration}: {run.Result.Outcome} {run.Result.Message}\n{run.Result.Log}"
            : "");
        // Starting another process still works (CliWrap starts it before returning the task).
        await Task.Run(() => media.ProbeAsync(media.Sync30)).WaitAsync(TimeSpan.FromSeconds(10));

        runner.Resume();
        var result = await run;
        Assert.True(result.Outcome == ExportOutcome.Succeeded, $"{result.Message}\n{result.Log}");
        Assert.True(wall.Elapsed - result.Elapsed >= TimeSpan.FromSeconds(1.7), $"elapsed {result.Elapsed} of {wall.Elapsed}");
        Assert.InRange((await media.ProbeAsync(plan.OutputPath)).Duration.TotalSeconds, 5.85, 5.95);
    }

    [FfmpegFact]
    public async Task Pause_before_the_run_holds_the_first_step()
    {
        var plan = await PlanAsync(FastEncode, "paused-early", C("a", 1.0, 4.0), C("a", 5.0, 6.0));
        var runner = new ExportRunner(FfmpegFixture.Tools!);
        var progress = new ProgressLog();
        var wall = Stopwatch.StartNew();
        runner.Pause();
        var run = Task.Run(() => runner.RunAsync(plan, progress, CancellationToken.None));
        await Task.Delay(1000);
        Assert.False(run.IsCompleted);
        Assert.Equal(0, progress.Count);
        Assert.False(File.Exists(plan.OutputPath));

        runner.Resume();
        var result = await run;
        Assert.True(result.Outcome == ExportOutcome.Succeeded, $"{result.Message}\n{result.Log}");
        Assert.True(wall.Elapsed - result.Elapsed >= TimeSpan.FromSeconds(0.9), $"elapsed {result.Elapsed} of {wall.Elapsed}");
    }

    [FfmpegFact]
    public async Task Cancel_while_paused_removes_partial_output()
    {
        var plan = await PlanAsync(SlowEncode, "cancelled-paused", C("a", 0.5, 6.0), C("a", 0, 0.4));
        var runner = new ExportRunner(FfmpegFixture.Tools!);
        var progress = new ProgressLog();
        using var cts = new CancellationTokenSource();
        var run = Task.Run(() => runner.RunAsync(plan, progress, cts.Token));
        // Not the final report (which also has Done > 0): pausing after it would pause a finished export.
        var total = plan.Steps.Aggregate(TimeSpan.Zero, (s, step) => s + step.Duration);
        await Wait.Until(() => progress.Done > TimeSpan.Zero && progress.Done < total, "ffmpeg's first progress",
            () => $"done {progress.Done} of {total}, finished {run.IsCompleted}");
        runner.Pause();
        await Task.Delay(300);

        await cts.CancelAsync();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ExportOutcome.Cancelled, result.Outcome);
        Assert.False(File.Exists(plan.OutputPath));
        Assert.False(Directory.Exists(plan.WorkDirectory), Directory.Exists(plan.WorkDirectory)
            ? $"left behind: {string.Join(", ", Directory.GetFiles(plan.WorkDirectory).Select(Path.GetFileName))}; " +
              $"ffmpeg still using it: [{await ProcessesMentioningAsync(plan.WorkDirectory)}]\n{result.Log}"
            : "");
        Assert.Equal("", await ProcessesMentioningAsync(plan.OutputPath));
    }

    [FfmpegFact]
    public async Task Refuses_to_overwrite_a_source()
    {
        var infos = new Dictionary<string, MediaInfo> { ["a"] = await media.ProbeAsync(media.Sync30) };
        void Refused(string output)
        {
            var ex = Assert.Throws<ExportPlanException>(() => ExportPlanner.Plan(new ExportJob
            {
                State = new ProjectState([new SourceMedia { Id = "a", Path = media.Sync30 }], new Timeline([C("a", 1, 2)])),
                Media = infos, Preset = FastEncode, OutputPath = output, WorkDirectory = "/tmp/x",
            }));
            Assert.Contains("source", ex.Message);
        }
        Refused(media.Sync30);
        var link = Path.Combine(media.Directory, "link-to-source.mp4");
        File.CreateSymbolicLink(link, media.Sync30);
        Refused(link);
        if (OperatingSystem.IsMacOS())
            Refused(Path.ChangeExtension(media.Sync30, ".MP4"));
    }

    [FfmpegFact]
    public async Task A_file_replaced_in_place_is_analyzed_again()
    {
        var path = Path.Combine(media.Directory, "replaced.mp4");
        File.Copy(media.Sync30, path, overwrite: true);
        var keyframes = new KeyframeService(FfmpegFixture.Tools!);
        var waveforms = new WaveformService(FfmpegFixture.Tools!);
        var before = await media.ProbeAsync(path);
        Assert.Equal(12, (await keyframes.GetAsync(path, before)).Times.Count);
        Assert.NotNull(await waveforms.GetAsync(path, before, before.AudioStreams[0].Index));

        File.Copy(media.NoAudio, path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var after = await media.ProbeAsync(path);
        Assert.NotEqual(before.Stamp, after.Stamp);
        Assert.Null(keyframes.TryGet(path, after));
        var fresh = await new KeyframeService(FfmpegFixture.Tools!).GetAsync(media.NoAudio, await media.ProbeAsync(media.NoAudio));
        Assert.Equal(fresh.Times, (await keyframes.GetAsync(path, after)).Times);
        Assert.Equal(12, keyframes.TryGet(path, before)!.Times.Count);
    }

    [FfmpegFact]
    public async Task Waveform_and_keyframes_are_read()
    {
        var info = await media.ProbeAsync(media.Sync30);
        var keyframes = await new KeyframeService(FfmpegFixture.Tools!).GetAsync(media.Sync30, info);
        Assert.Equal(12, keyframes.Times.Count);
        Assert.Equal(TimeSpan.Zero, keyframes.Times[0]);
        Assert.InRange(keyframes.Times[5].TotalSeconds, 4.99, 5.01);
        Assert.InRange(keyframes.ReorderDelay.TotalSeconds, 0.03, 0.1);

        var waveform = await new WaveformService(FfmpegFixture.Tools!).GetAsync(media.Sync30, info, info.AudioStreams[0].Index);
        Assert.NotNull(waveform);
        Assert.InRange(waveform!.Duration.TotalSeconds, 11.9, 12.1);
        Assert.True(waveform.Max(TimeSpan.FromSeconds(2.0), TimeSpan.FromSeconds(2.1)) > 150);
        Assert.True(waveform.Max(TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(3.5)) < 10);
    }

    [FfmpegFact]
    public async Task Waveform_follows_the_audio_timestamps()
    {
        var info = await media.ProbeAsync(media.AudioGap);
        var waveform = await new WaveformService(FfmpegFixture.Tools!).GetAsync(media.AudioGap, info, info.AudioStreams[0].Index);
        Assert.NotNull(waveform);
        Assert.InRange(waveform!.Duration.TotalSeconds, 8.9, 9.1);
        Assert.True(waveform.Max(TimeSpan.FromSeconds(3.0), TimeSpan.FromSeconds(4.0)) < 10);
        Assert.True(waveform.Max(TimeSpan.FromSeconds(5.0), TimeSpan.FromSeconds(5.1)) > 150);
        Assert.True(waveform.Max(TimeSpan.FromSeconds(7.0), TimeSpan.FromSeconds(7.1)) > 150);
    }
}
