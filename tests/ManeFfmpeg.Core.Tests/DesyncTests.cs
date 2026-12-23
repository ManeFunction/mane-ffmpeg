using CliWrap;
using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Tests;

public class AudioBreakDetectorTests
{
    /// <summary>One AAC frame at 48 kHz.</summary>
    private const double F = 1024.0 / 48000;

    private static AudioBreakReport Detect(IEnumerable<double> pts, double startTime = 0)
    {
        var detector = new AudioBreakDetector();
        foreach (var p in pts)
            detector.Add(p);
        return detector.Finish(TimeSpan.FromSeconds(startTime));
    }

    private static IEnumerable<double> Steady(int count, double from = 0) => Enumerable.Range(0, count).Select(i => from + i * F);

    /// <summary>A recorder's burst: <paramref name="count"/> packets stamped one sample apart after packet <paramref name="at"/>.</summary>
    private static List<double> WithBurst(int total, int at, int count)
    {
        var pts = Steady(at + 1).ToList();
        for (var k = 1; k <= count; k++)
            pts.Add(at * F + k / 48000.0);
        while (pts.Count < total)
            pts.Add(pts[^1] + F);
        return pts;
    }

    [Fact]
    public void Packets_squeezed_together_are_extra_audio()
    {
        var report = Detect(WithBurst(3000, 1000, 48));
        var b = Assert.Single(report.Breaks);
        Assert.True(b.IsOverlap);
        Assert.Equal(48 * 1023 / 48000.0, b.Drift.TotalSeconds, 3);
        Assert.Equal(1000 * F, b.Start.TotalSeconds, 3);
        Assert.Equal(1000 * F + 48 / 48000.0 + F, b.End.TotalSeconds, 3);
        Assert.Equal("1.02 s of extra audio", b.Describe());
    }

    [Fact]
    public void A_jump_in_the_timestamps_is_a_gap()
    {
        var report = Detect([.. Steady(500), .. Steady(500, 500 * F + 0.5)]);
        var b = Assert.Single(report.Breaks);
        Assert.False(b.IsOverlap);
        Assert.Equal(-0.5, b.Drift.TotalSeconds, 3);
        Assert.Equal(500 * F, b.Start.TotalSeconds, 3);
        Assert.Equal(500 * F + 0.5, b.End.TotalSeconds, 3);
        Assert.Equal("a 0.5 s gap", b.Describe());
    }

    [Fact]
    public void Rounding_jitter_of_a_sample_is_no_break()
    {
        // Timestamps rounded to another clock: steps of 1023 and 1025 samples that even out.
        var pts = Enumerable.Range(0, 2000).Select(i => i * F + (i % 3 == 1 ? 1 / 48000.0 : 0)).ToList();
        Assert.Empty(Detect(pts).Breaks);
        Assert.Null(Detect(pts).Unchecked);
    }

    [Fact]
    public void Bursts_close_together_are_one_place()
    {
        // Two bursts of 48 packets 1.5 s apart, like the recorder that re-sent the same second four times.
        var pts = WithBurst(1100, 1000, 48);
        var resume = pts.Count;
        for (var k = 1; k <= 48; k++)
            pts.Add(pts[resume - 1] + k / 48000.0);
        while (pts.Count < 3000)
            pts.Add(pts[^1] + F);
        var b = Assert.Single(Detect(pts).Breaks);
        Assert.Equal(2 * 48 * 1023 / 48000.0, b.Drift.TotalSeconds, 3);
    }

    [Fact]
    public void Breaks_far_apart_are_reported_apart_and_in_file_time()
    {
        var pts = WithBurst(3000, 1000, 48).Select(p => p + 1.5).ToList();
        for (var i = 2000; i < pts.Count; i++)
            pts[i] += 0.25;
        var breaks = Detect(pts, startTime: 1.5).Breaks;
        Assert.Equal(2, breaks.Count);
        Assert.Equal(1000 * F, breaks[0].Start.TotalSeconds, 3);
        Assert.True(breaks[1].Drift < TimeSpan.Zero);
    }

    /// <summary>Distinct packets, except where a stretch is written again: packets [from, from + count) copied after packet at.</summary>
    private static AudioBreakReport DetectWithHashes(IReadOnlyList<double> pts, Func<int, UInt128> hash)
    {
        var detector = new AudioBreakDetector();
        for (var i = 0; i < pts.Count; i++)
            detector.Add(pts[i], hash(i));
        return detector.Finish(TimeSpan.Zero);
    }

    [Fact]
    public void Packets_written_again_with_ordinary_timestamps_are_a_replay()
    {
        // Packets 1000–1072 are copies of 900–972: 1.56 s of sound written twice.
        var pts = Steady(3000).ToList();
        var report = DetectWithHashes(pts, i => (UInt128)(i is >= 1000 and < 1073 ? i - 100 : i));
        Assert.Empty(report.Breaks);
        var replay = Assert.Single(report.Replays).Audio;
        Assert.Equal(1000 * F, replay.Start.TotalSeconds, 4);
        Assert.Equal(1073 * F, replay.End.TotalSeconds, 4);
        Assert.Equal(900 * F, replay.SourceStart.TotalSeconds, 4);
        Assert.Equal(-73 * F, Assert.Single(report.Replays).Slip.TotalSeconds, 4);
    }

    [Fact]
    public void Silence_and_bursts_are_no_replay()
    {
        // Silence encodes to the same packet again and again; a burst's copies take no time.
        var pts = WithBurst(3000, 1000, 48);
        var report = DetectWithHashes(pts, i => i is >= 2000 and < 2500 ? (UInt128)7 : i is > 1000 and <= 1048 ? (UInt128)(i - 48) : (UInt128)i + 10);
        Assert.Empty(report.Replays);
        Assert.Single(report.Breaks);
    }

    [Fact]
    public void A_burst_inside_a_replay_is_not_merged_with_one_before_it()
    {
        // Bursts 1 s apart, the second inside a replay: two places, not one.
        var pts = WithBurst(1100, 1000, 48);
        var replayFrom = pts.Count;
        for (var k = 1; k <= 48; k++)
            pts.Add(pts[replayFrom - 1] + k / 48000.0);
        while (pts.Count < 3000)
            pts.Add(pts[^1] + F);
        var report = DetectWithHashes(pts, i => (UInt128)(i >= 1060 && i < 1200 ? i - 150 : i) + 100000);
        Assert.Single(report.Replays);
        Assert.Equal(2, report.Breaks.Count);
    }

    [Fact]
    public void Packets_of_varying_length_cannot_be_checked()
    {
        var random = new Random(7);
        var pts = new List<double> { 0 };
        for (var i = 0; i < 1000; i++)
            pts.Add(pts[^1] + random.Next(1, 30) / 1000.0);
        var report = Detect(pts);
        Assert.Empty(report.Breaks);
        Assert.NotNull(report.Unchecked);
    }
}

public class DesyncRepairTests
{
    private static readonly CutGrid Frames = new(TimeSpan.FromSeconds(100), new Rational(30, 1));

    private static readonly CutGrid Keyframes = new(TimeSpan.FromSeconds(100), new Rational(30, 1),
        Keyframes: [TimeSpan.Zero, S(40.1667), S(48.5), S(56.8333)]);

    /// <summary>The user's recording: a 0.33 s gap at 40:35 and 3.8 s re-sent at 40:41 (here in seconds, not minutes).</summary>
    private static readonly AudioBreak Gap = new(S(35.343), S(35.67), S(-0.326));

    private static readonly AudioBreak Burst = new(S(41.75), S(43.333), S(4.114));

    private static TimeSpan S(double seconds) => TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    private static Clip C(double inS, double outS, double offset = 0) => new()
    {
        Id = Ids.New(), SourceId = "a", In = S(inS), Out = S(outS), AudioOffset = S(offset),
    };

    private static (Timeline Timeline, IReadOnlyList<DesyncFix> Fixes) Repair(CutGrid grid, IReadOnlyList<AudioBreak> breaks, params Clip[] clips) =>
        Repair(grid, new AudioBreakReport(breaks), clips);

    private static (Timeline Timeline, IReadOnlyList<DesyncFix> Fixes) Repair(CutGrid grid, AudioBreakReport report, params Clip[] clips) =>
        DesyncRepair.Apply(new Timeline([.. clips]), id => id == "a" ? report : null, _ => grid);

    /// <summary>
    /// The user's recording at 40:42 (here in seconds): the audio from 42.031 to 43.588 is a copy of 40.491 on, and the
    /// picture from 42 to 43.167 replays 40.433–41.967 faster. Afterwards the sound is 0.39 s late.
    /// </summary>
    private static readonly ReplayEvent Replay = new(new AudioReplay(S(42.031), S(43.588), S(40.491)), S(42), S(43.166667));

    /// <summary>Its bursts: one just before the replay, one inside it.</summary>
    private static readonly AudioBreak BurstBefore = new(S(41.75), S(41.775), S(2.046));

    private static readonly AudioBreak BurstInside = new(S(43.289), S(43.332), S(2.046));

    private static readonly AudioBreakReport Recording = new([Gap, BurstBefore, BurstInside]) { Replays = [Replay] };

    private static string Describe(Timeline timeline) => string.Join(" ", timeline.Clips.Select(c =>
        FormattableString.Invariant($"{c.In.TotalSeconds:0.###}-{c.Out.TotalSeconds:0.###}") +
        (c.AudioOffset != TimeSpan.Zero ? FormattableString.Invariant($"@{c.AudioOffset.TotalSeconds:+0.###;-0.###}") : "") +
        (c.Volume == 0 ? "(muted)" : "")));

    [Fact]
    public void Extra_audio_becomes_a_piece_replaying_the_audio_before_it()
    {
        var clip = C(0, 100);
        var (timeline, fixes) = Repair(Frames, [Burst], clip);
        // Frames around 41.75–43.333: 41.733 and 43.333; the piece is 1.6 s and plays the 1.6 s before it.
        Assert.Equal("0-41.733 41.733-43.333@+1.6 43.333-100", Describe(timeline));
        Assert.Equal(clip.Id, timeline.Clips[0].Id);
        Assert.Equal(3, timeline.Clips.Select(c => c.Id).Distinct().Count());
        var fix = Assert.Single(fixes);
        Assert.Equal(DesyncFixKind.ReplayedBefore, fix.Kind);
        Assert.Equal(1.6, fix.Piece.TotalSeconds, 3);
        Assert.Equal(41.75, fix.At.TotalSeconds, 3);
        Assert.Equal(clip.Duration, timeline.Duration);
    }

    [Fact]
    public void While_snapping_to_keyframes_the_piece_runs_from_keyframe_to_keyframe()
    {
        var (timeline, _) = Repair(Keyframes, [Burst], C(0, 100));
        Assert.Equal("0-40.167 40.167-48.5@+8.333 48.5-100", Describe(timeline));
    }

    [Fact]
    public void A_gap_is_cut_right_after_it()
    {
        var (timeline, fixes) = Repair(Frames, [Gap], C(0, 100));
        Assert.Equal("0-35.7 35.7-100", Describe(timeline));
        Assert.Equal(DesyncFixKind.Cut, Assert.Single(fixes).Kind);
    }

    [Fact]
    public void Repairing_again_changes_nothing()
    {
        foreach (var grid in new[] { Frames, Keyframes })
        {
            var (once, fixes) = Repair(grid, [Gap, Burst], C(0, 100));
            Assert.Equal(2, fixes.Count);
            var (twice, again) = DesyncRepair.Apply(once, _ => new AudioBreakReport([Gap, Burst]), _ => grid);
            Assert.Empty(again);
            Assert.Same(once, twice);
        }
    }

    [Fact]
    public void Breaks_outside_what_a_clip_reads_are_left_alone()
    {
        var clip = C(50, 90);
        var (timeline, fixes) = Repair(Frames, [Gap, Burst], clip);
        Assert.Empty(fixes);
        Assert.Equal([clip], timeline.Clips);
    }

    [Fact]
    public void A_slipped_clip_is_cut_where_it_hears_the_break()
    {
        // Audio 0.5 s later: the break in the file at 41.75 is heard at 42.25 of the video.
        var (timeline, fixes) = Repair(Frames, [Burst], C(10, 100, offset: 0.5));
        Assert.Equal("10-42.233@+0.5 42.233-43.833@+2.1 43.833-100@+0.5", Describe(timeline));
        Assert.Equal(32.25, Assert.Single(fixes).At.TotalSeconds, 3);
    }

    [Fact]
    public void Clips_playing_replaced_audio_are_left_alone()
    {
        var clip = C(0, 100) with { ReplacedAudio = new AudioReplacement { FileId = "m" } };
        Assert.Empty(Repair(Frames, [Burst], clip).Fixes);
    }

    [Fact]
    public void Fixes_are_placed_on_the_timeline()
    {
        var (_, fixes) = Repair(Frames, [Burst], C(80, 90), C(30, 60));
        Assert.Equal(10 + 11.75, Assert.Single(fixes).At.TotalSeconds, 3);
    }

    [Fact]
    public void Near_the_file_start_the_piece_replays_the_audio_after_it()
    {
        var (timeline, fixes) = Repair(Frames, [new AudioBreak(S(0.5), S(1.5), S(1))], C(0, 100));
        Assert.Equal("0-0.5 0.5-1.5@-1 1.5-100", Describe(timeline));
        Assert.Equal(DesyncFixKind.ReplayedAfter, Assert.Single(fixes).Kind);
    }

    [Fact]
    public void A_piece_between_other_squeezed_audio_is_muted()
    {
        // The audio before the piece (from 9.5) and after it (to 12.5) both cross other squeezed audio.
        var before = new AudioBreak(S(9.8), S(10.2), S(1));
        var after = new AudioBreak(S(12), S(12.5), S(1));
        var (timeline, fixes) = Repair(Frames, [before, new AudioBreak(S(10.5), S(11.5), S(1)), after], C(0, 100));
        var muted = timeline.Clips.Single(c => c.In == S(10.5));
        Assert.Equal(0, muted.Volume);
        Assert.Contains(fixes, f => f.Kind == DesyncFixKind.Muted);
    }

    [Fact]
    public void Repairing_a_muted_piece_again_changes_nothing()
    {
        var report = new AudioBreakReport([new AudioBreak(S(9.8), S(10.2), S(1)), new AudioBreak(S(10.5), S(11.5), S(1)),
            new AudioBreak(S(12), S(12.5), S(1))]);
        var (once, first) = DesyncRepair.Apply(new Timeline([C(0, 100)]), _ => report, _ => Frames);
        Assert.Contains(first, f => f.Kind == DesyncFixKind.Muted);
        var (twice, again) = DesyncRepair.Apply(once, _ => report, _ => Frames);
        Assert.Empty(again);
        Assert.Same(once, twice);
    }

    [Fact]
    public void A_replay_is_cut_out_and_the_sound_after_it_slipped()
    {
        var clip = C(0, 100);
        var (timeline, fixes) = Repair(Frames, new AudioBreakReport([]) { Replays = [Replay] }, clip);
        // 1.167 s of picture and 1.557 s of sound repeated: the sound after it comes 0.39 s from later in the file.
        Assert.Equal("0-42 43.167-100@-0.39", Describe(timeline));
        Assert.Equal(clip.Id, timeline.Clips[0].Id);
        var fix = Assert.Single(fixes);
        Assert.Equal(DesyncFixKind.RemovedReplay, fix.Kind);
        Assert.Equal(42, fix.At.TotalSeconds, 3);
        Assert.Equal(1.167, fix.Piece.TotalSeconds, 3);
        Assert.Equal("1.17 s of picture and 1.56 s of sound repeated", fix.What);
        Assert.Equal(clip.Duration - fix.Piece, timeline.Duration);
    }

    [Fact]
    public void The_whole_recording_is_repaired_and_stays_repaired()
    {
        var (timeline, fixes) = Repair(Frames, Recording, C(0, 100));
        // The gap is cut after it, the burst before the replay gets its piece, the burst inside it goes with it.
        Assert.Equal("0-35.7 35.7-41.733 41.733-41.8@+0.067 41.8-42 43.167-100@-0.39", Describe(timeline));
        Assert.Equal(3, fixes.Count);
        Assert.Same(timeline, DesyncRepair.Apply(timeline, _ => Recording, _ => Frames).Timeline);
    }

    [Fact]
    public void While_snapping_to_keyframes_the_repeated_picture_stays_and_the_sound_after_it_is_slipped()
    {
        var (timeline, fixes) = Repair(Keyframes, Recording, C(0, 100));
        Assert.Equal("0-40.167 40.167-48.5@+8.333 48.5-100@-0.39", Describe(timeline));
        Assert.Contains(fixes, f => f.Kind == DesyncFixKind.Slipped && Math.Abs(f.At.TotalSeconds - 48.5) < 1e-3);
        Assert.Same(timeline, DesyncRepair.Apply(timeline, _ => Recording, _ => Keyframes).Timeline);
    }

    [Fact]
    public void A_clip_after_a_replay_is_slipped_unless_it_has_a_slip_of_its_own()
    {
        var report = new AudioBreakReport([]) { Replays = [Replay] };
        var (after, slipped) = Repair(Frames, report, C(10, 20), C(60, 90));
        Assert.Equal("10-20 60-90@-0.39", Describe(after));
        Assert.Equal("sound 0.39 s late after a repeat earlier in the video", Assert.Single(slipped).What);
        var own = C(60, 90, offset: 0.2);
        var (timeline, fixes) = Repair(Frames, report, own);
        Assert.Empty(fixes);
        Assert.Equal([own], timeline.Clips);
    }

    [Fact]
    public void A_replay_of_sound_alone_slips_the_sound_from_where_it_starts()
    {
        var report = new AudioBreakReport([]) { Replays = [new ReplayEvent(new AudioReplay(S(42.031), S(43.588), S(40.491)))] };
        var (timeline, fixes) = Repair(Frames, report, C(0, 100));
        Assert.Equal("0-42.033 42.033-100@-1.557", Describe(timeline));
        Assert.Equal(DesyncFixKind.Slipped, Assert.Single(fixes).Kind);
        Assert.Equal("1.56 s of sound repeated", fixes[0].What);
    }

}

/// <summary>Recordings with timestamp breaks made with ffmpeg, scanned and exported for real.</summary>
public class DesyncIntegrationTests(FfmpegFixture media) : IClassFixture<FfmpegFixture>
{
    /// <summary>AAC packet N (packet 0 is the encoder's priming) at 48 kHz starts at (N − 1) × 1024 samples.</summary>
    private const string SqueezeSecondAfter4224 =
        "setts=ts=if(between(N\\,199\\,246)\\,PTS-(N-199)*1023\\,if(gte(N\\,247)\\,PTS-48*1023\\,PTS))";

    private static async Task Ffmpeg(params string[] args) =>
        await Cli.Wrap(FfmpegFixture.Tools!.Ffmpeg).WithArguments(["-nostdin", "-hide_banner", "-loglevel", "error", "-y", .. args]).ExecuteAsync();

    /// <summary>
    /// Flashes and beeps every 2 s, like the fixture's files, but with 1.024 s of extra audio at 4.224 s stamped into
    /// 48 samples: a recorder re-sending a second of sound. Played by its timestamps it is in sync; played back to back
    /// (mpv, ffmpeg filters) every beep from 6 s on is 1.023 s late.
    /// </summary>
    private async Task<string> RecordingWithBurstAsync()
    {
        var raw = Path.Combine(media.Directory, $"burst-raw-{Guid.NewGuid():N}.mp4");
        var path = Path.Combine(media.Directory, $"burst-{Guid.NewGuid():N}.mp4");
        await Ffmpeg("-f", "lavfi", "-t", "12", "-i", "color=c=black:s=320x180:r=30,drawbox=c=white:t=fill:enable='lt(mod(t\\,2)\\,0.1)'",
            "-f", "lavfi", "-t", "13.024", "-i",
            "aevalsrc='if(between(t\\,4.224\\,5.248)\\,0\\,if(lt(mod(if(lt(t\\,4.224)\\,t\\,t-1.024)\\,2)\\,0.1)\\,0.5*sin(2*PI*1000*t)\\,0))':s=48000:c=stereo",
            "-c:v", "libx264", "-preset", "veryfast", "-g", "30", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", raw);
        await Ffmpeg("-i", raw, "-map", "0", "-c", "copy", "-bsf:a", SqueezeSecondAfter4224, "-t", "12", path);
        return path;
    }

    [FfmpegFact]
    public async Task The_scanner_finds_audio_squeezed_into_a_moment()
    {
        var path = await RecordingWithBurstAsync();
        var info = await media.ProbeAsync(path);
        var report = await new AudioBreakScanner(FfmpegFixture.Tools!).ScanAsync(path, info, info.AudioStreams[0], null, CancellationToken.None);
        var b = Assert.Single(report.Breaks);
        Assert.True(b.IsOverlap);
        Assert.InRange(b.Drift.TotalSeconds, 1.0, 1.05);
        Assert.InRange(b.Start.TotalSeconds, 4.15, 4.3);
        Assert.Empty((await new AudioBreakScanner(FfmpegFixture.Tools!).ScanAsync(media.Sync30, await media.ProbeAsync(media.Sync30),
            (await media.ProbeAsync(media.Sync30)).AudioStreams[0], null, CancellationToken.None)).Breaks);
    }

    [FfmpegFact]
    public async Task An_export_of_the_repaired_clip_stays_in_sync()
    {
        var path = await RecordingWithBurstAsync();
        var info = await media.ProbeAsync(path);
        var report = await new AudioBreakScanner(FfmpegFixture.Tools!).ScanAsync(path, info, info.AudioStreams[0], null, CancellationToken.None);
        // Not the whole file: that would be exported as it is, which keeps the timestamps.
        var clip = Clip.Create("a", TimeSpan.Zero, TimeSpan.FromSeconds(11.5));

        var unrepaired = await ExportAsync(path, info, new Timeline([clip]));
        // The export goes by the timestamps, so even without a repair the extra second doesn't push the rest later.
        Assert.Equal(5, unrepaired.Beeps.Count);
        Assert.All(unrepaired.Beeps.Zip([2.0, 4, 6, 8, 10]), b => Assert.InRange(b.First - b.Second, -0.05, 0.1));

        var (repaired, fixes) = DesyncRepair.Apply(new Timeline([clip]), _ => report, _ => CutGrid.For(info));
        Assert.Single(fixes);
        Assert.Equal(3, repaired.Clips.Count);
        var fixedUp = await ExportAsync(path, info, repaired);
        // Pulses are measured from the end of the quiet before them, so the ones at 0 aren't counted: 2, 4 … 10 s.
        Assert.Equal(5, fixedUp.Beeps.Count);
        Assert.Equal(5, fixedUp.Flashes.Count);
        for (var i = 0; i < 5; i++)
            Assert.True(Math.Abs(fixedUp.Beeps[i] - fixedUp.Flashes[i]) < 0.05,
                $"beeps [{string.Join(", ", fixedUp.Beeps)}] vs flashes [{string.Join(", ", fixedUp.Flashes)}]");
    }

    /// <summary>
    /// A recorder replay: flashes and beeps every 2 s over a drifting box and a faint chirp (so no two packets are
    /// alike), but at 6 s the picture repeats 5–6 s and the sound repeats 4.03–6.02 s, both copied packet for packet,
    /// and each goes on where it left off. From 7 s on the picture shows what was filmed a second earlier, and from 8 s
    /// on the sound what was recorded two seconds earlier: the beeps are a second late.
    /// </summary>
    private async Task<string> RecordingWithReplayAsync()
    {
        var dir = Path.Combine(media.Directory, "replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var base_ = Path.Combine(dir, "base.mp4");
        await Ffmpeg("-f", "lavfi", "-t", "12", "-i",
            "color=c=black:s=320x180:r=30[bg];color=c=gray:s=16x16:r=30[b];[bg][b]overlay=x='4+t*20':y=80:shortest=1," +
            "drawbox=c=white:t=fill:enable='lt(mod(t\\,2)\\,0.1)'[out0]",
            "-f", "lavfi", "-t", "12", "-i",
            "aevalsrc='if(lt(mod(t\\,2)\\,0.1)\\,0.5*sin(2*PI*1000*t)\\,0.003*sin(2*PI*(300+40*t)*t))':s=48000:c=stereo",
            "-c:v", "libx264", "-preset", "veryfast", "-g", "15", "-keyint_min", "15", "-sc_threshold", "0", "-bf", "0", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k", base_);
        await File.WriteAllTextAsync(Path.Combine(dir, "v.txt"), "file 'base.mp4'\ninpoint 0\noutpoint 6\nfile 'base.mp4'\ninpoint 5\noutpoint 6\nfile 'base.mp4'\ninpoint 6\n");
        await Ffmpeg("-f", "concat", "-safe", "0", "-i", Path.Combine(dir, "v.txt"), "-map", "0:v", "-c", "copy", Path.Combine(dir, "v.mp4"));
        // The sound is put together from its AAC frames (1024 samples, 21.3 ms): the concat demuxer would add stray
        // packets at each join. Frame 0 is the encoder's priming; 282 frames are 6.016 s, 189 are 4.032 s.
        var adts = Path.Combine(dir, "a.aac");
        await Ffmpeg("-i", base_, "-map", "0:a", "-c", "copy", "-f", "adts", adts);
        var frames = AdtsFrames(await File.ReadAllBytesAsync(adts));
        var replayed = frames.Skip(1).Take(282).Concat(frames.Skip(1 + 189).Take(282 - 189)).Concat(frames.Skip(1 + 282));
        await File.WriteAllBytesAsync(adts, replayed.SelectMany(f => f).ToArray());
        var path = Path.Combine(dir, "replay.mp4");
        await Ffmpeg("-i", Path.Combine(dir, "v.mp4"), "-f", "aac", "-i", adts, "-map", "0:v", "-map", "1:a", "-c", "copy", path);
        return path;
    }

    /// <summary>The frames of an ADTS stream (each with its 7- or 9-byte header).</summary>
    private static List<byte[]> AdtsFrames(byte[] data)
    {
        var frames = new List<byte[]>();
        for (var i = 0; i + 7 <= data.Length;)
        {
            var length = ((data[i + 3] & 3) << 11) | (data[i + 4] << 3) | (data[i + 5] >> 5);
            if (data[i] != 0xFF || (data[i + 1] & 0xF0) != 0xF0 || length < 7)
                throw new InvalidDataException($"No ADTS frame at byte {i}.");
            frames.Add(data[i..(i + length)]);
            i += length;
        }
        return frames;
    }

    [FfmpegFact]
    public async Task A_replay_is_found_and_its_repaired_export_stays_in_sync()
    {
        var path = await RecordingWithReplayAsync();
        var info = await media.ProbeAsync(path);
        var report = await new AudioBreakScanner(FfmpegFixture.Tools!).ScanAsync(path, info, info.AudioStreams[0], null, CancellationToken.None);
        var replay = Assert.Single(report.Replays);
        Assert.InRange(replay.Audio.Start.TotalSeconds, 5.95, 6.05);
        Assert.InRange(replay.Audio.Length.TotalSeconds, 1.95, 2.05);
        // Measured within a few milliseconds; the repair puts them on whole frames.
        Assert.InRange(replay.VideoStart.TotalSeconds, 5.98, 6.02);
        Assert.InRange(replay.VideoEnd.TotalSeconds, 6.98, 7.02);
        Assert.InRange(replay.Slip.TotalSeconds, -1.05, -0.95);

        var clip = Clip.Create("a", TimeSpan.Zero, TimeSpan.FromSeconds(12.5));
        var broken = await ExportAsync(path, info, new Timeline([clip]));
        // After the replay the beeps come a second after their flashes.
        Assert.Contains(broken.Flashes, f => Math.Abs(f - 9) < 0.06);
        Assert.Contains(broken.Beeps, b => Math.Abs(b - 10) < 0.06);

        var (repaired, fixes) = DesyncRepair.Apply(new Timeline([clip]), _ => report, _ => CutGrid.For(info));
        // The file's joins also left two overlaps of a few hundredths of a second, which get their short pieces.
        Assert.Single(fixes, f => f.Kind == DesyncFixKind.RemovedReplay);
        Assert.DoesNotContain(fixes, f => f.Kind == DesyncFixKind.Muted || f.Piece > TimeSpan.FromSeconds(1));
        var fixedUp = await ExportAsync(path, info, repaired);
        // The repeated second of picture is gone: pulses at 2, 4, 6, 8 and 10 s, each beep with its flash.
        var measured = $"beeps [{string.Join(", ", fixedUp.Beeps)}] vs flashes [{string.Join(", ", fixedUp.Flashes)}], clips " +
                       string.Join(" ", repaired.Clips.Select(c => $"{c.In.TotalSeconds:0.###}-{c.Out.TotalSeconds:0.###}@{c.AudioOffset.TotalSeconds:0.###}"));
        Assert.True(fixedUp.Beeps.Count == 5 && fixedUp.Flashes.Count == 5, measured);
        for (var i = 0; i < 5; i++)
            Assert.True(Math.Abs(fixedUp.Beeps[i] - fixedUp.Flashes[i]) < 0.05, measured);
    }

    private async Task<(List<double> Flashes, List<double> Beeps)> ExportAsync(string path, MediaInfo info, Timeline timeline)
    {
        var output = Path.Combine(media.Directory, $"out-{Guid.NewGuid():N}.mp4");
        var plan = ExportPlanner.Plan(new ExportJob
        {
            State = new ProjectState([new SourceMedia { Id = "a", Path = path }], timeline),
            Media = new Dictionary<string, MediaInfo> { ["a"] = info },
            Preset = new Preset { Id = "t", Name = "t", Arguments = "-c:v libx264 -preset ultrafast -crf 30 -c:a aac", Extension = "mp4" },
            OutputPath = output,
            WorkDirectory = Path.Combine(media.Directory, "work-" + Guid.NewGuid().ToString("N")),
            Keyframes = new Dictionary<string, KeyframeIndex>(),
        });
        var result = await new ExportRunner(FfmpegFixture.Tools!).RunAsync(plan, null, CancellationToken.None);
        Assert.True(result.Outcome == ExportOutcome.Succeeded, $"{result.Message}\n{result.Log}");
        var (flashes, beeps, _) = await media.MeasureAsync(output);
        return (flashes, beeps);
    }
}
