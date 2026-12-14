using System.Collections.Immutable;
using CliWrap;
using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Tests;

public class FrameMarkTests
{
    private static readonly Rational Fps25 = new(25, 1);
    private static CutGrid Grid(string _) => new(TimeSpan.FromSeconds(60), Fps25);
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
    private static TimeSpan Frame(long n) => TimeFormat.FrameStart(n, Fps25);

    private static Timeline Clips(params Clip[] clips) => new([.. clips]);

    private static Clip C(string id, string source, double @in, double @out) =>
        new() { Id = id, SourceId = source, In = S(@in), Out = S(@out) };

    [Fact]
    public void The_frame_at_a_time_is_the_one_on_screen_then()
    {
        var timeline = Clips(C("a", "v1", 10, 12), C("b", "v2", 0, 3));
        // Mid-frame: the frame that started before it (10.5 s + 0.03 s into a 40 ms frame).
        Assert.Equal(new FrameMark("v1", Frame(263)), FrameMarkEditor.FrameAt(timeline, S(0.53), Grid));
        // On a frame's start: that frame.
        Assert.Equal(new FrameMark("v1", Frame(251)), FrameMarkEditor.FrameAt(timeline, Frame(1), Grid));
        // On the cut: the next clip's first frame.
        Assert.Equal(new FrameMark("v2", TimeSpan.Zero), FrameMarkEditor.FrameAt(timeline, S(2), Grid));
        // At the very end: the last frame stays on screen.
        Assert.Equal(new FrameMark("v2", Frame(74)), FrameMarkEditor.FrameAt(timeline, S(5), Grid));
        Assert.Null(FrameMarkEditor.FrameAt(Timeline.Empty, S(0), Grid));
        Assert.Null(FrameMarkEditor.FrameAt(timeline, S(1), _ => null));
    }

    [Fact]
    public void A_mark_follows_its_frame_through_edits_and_hides_when_cut_out()
    {
        var mark = new FrameMark("v1", S(11));
        var timeline = Clips(C("a", "v1", 10, 12), C("b", "v2", 0, 3));
        Assert.Equal([S(1)], FrameMarkEditor.Positions(timeline, mark, Grid));

        // Moved after the other clip.
        Assert.Equal([S(4)], FrameMarkEditor.Positions(Clips(C("b", "v2", 0, 3), C("a", "v1", 10, 12)), mark, Grid));
        // Split around it: only the part that plays it.
        Assert.Equal([S(1)], FrameMarkEditor.Positions(Clips(C("a", "v1", 10, 10.5), C("c", "v1", 10.5, 12)), mark, Grid));
        // Trimmed out, and back.
        Assert.Empty(FrameMarkEditor.Positions(Clips(C("a", "v1", 11.5, 12)), mark, Grid));
        // Played twice: both places, and Placed keeps the first.
        var twice = Clips(C("a", "v1", 10, 12), C("d", "v1", 10.5, 11.5));
        Assert.Equal([S(1), S(2.5)], FrameMarkEditor.Positions(twice, mark, Grid));
        var state = new ProjectState([], twice) { FrameMarks = [mark] };
        Assert.Equal([new PlacedFrameMark(mark, S(1))], FrameMarkEditor.Placed(state, Grid));
    }

    [Fact]
    public void A_clip_starting_partway_into_the_marked_frame_shows_it_at_its_start()
    {
        var mark = new FrameMark("v1", Frame(250));
        Assert.Equal([S(0)], FrameMarkEditor.Positions(Clips(C("a", "v1", 10.02, 12)), mark, Grid));
    }

    [Fact]
    public void Marks_make_a_state_different_so_marking_is_an_undoable_edit()
    {
        var state = new ProjectState([], Clips(C("a", "v1", 0, 2)));
        Assert.NotEqual(state, state with { FrameMarks = [new FrameMark("v1", S(1))] });
        Assert.Equal(state with { FrameMarks = [new FrameMark("v1", S(1))] }, state with { FrameMarks = [new FrameMark("v1", S(1))] });
    }

    [Fact]
    public void Toggling_marks_and_unmarks_keeping_the_list_ordered()
    {
        var a = new FrameMark("v1", S(3));
        var b = new FrameMark("v1", S(1));
        var c = new FrameMark("v0", S(9));
        var marks = FrameMarkEditor.Toggle(FrameMarkEditor.Toggle(FrameMarkEditor.Toggle([], a), b), c);
        Assert.Equal([c, b, a], marks);
        Assert.Equal([c, a], FrameMarkEditor.Toggle(marks, b));
    }

    [Fact]
    public void Removing_a_video_removes_its_marks()
    {
        var sources = ImmutableList.Create(
            new SourceMedia { Id = "v1", Path = "/a.mp4" }, new SourceMedia { Id = "v2", Path = "/b.mp4" });
        var state = new ProjectState(sources, Clips(C("a", "v1", 0, 2), C("b", "v2", 0, 2)))
        {
            FrameMarks = [new FrameMark("v1", S(1)), new FrameMark("v2", S(1))],
        };
        Assert.Equal([new FrameMark("v2", S(1))], ProjectEditor.RemoveFile(state, FileKind.Video, "v1").FrameMarks);
        Assert.Equal([new FrameMark("v2", S(1))], ProjectEditor.DropOrphans(state with { Sources = sources.RemoveAt(0) }).FrameMarks);
    }

    [Fact]
    public void Marks_are_saved_with_the_project_as_format_5()
    {
        var path = Path.Combine(Path.GetTempPath(), "marks.mfvp");
        var sources = ImmutableList.Create(new SourceMedia { Id = "v1", Path = "/media/a.mp4" });
        var plain = new Project { State = new ProjectState(sources, Clips(C("a", "v1", 0, 2))) };
        Assert.Contains("\"version\": 1", ProjectFile.Serialize(plain, path));

        var marked = plain with { State = plain.State with { FrameMarks = [new FrameMark("v1", Frame(30)), new FrameMark("v1", Frame(5))] } };
        var json = ProjectFile.Serialize(marked, path);
        Assert.Contains("\"version\": 5", json);
        var read = ProjectFile.Deserialize(json, path);
        Assert.Equal([new FrameMark("v1", Frame(5)), new FrameMark("v1", Frame(30))], read.State.FrameMarks);
    }
}

public class FrameExportTests(FfmpegFixture media) : IClassFixture<FfmpegFixture>
{
    private static FrameExportOptions Options(string formatId, string size = "original", bool crop = true, string folder = "/out", int quality = -1)
    {
        var format = FrameExport.Find(formatId)!;
        return new FrameExportOptions(format, format.Qualities[quality < 0 ? format.DefaultQuality : quality],
            FrameExport.Sizes.First(s => s.Id == size), crop, folder);
    }

    private static FrameExportItem Item(TimeSpan time, bool unreliable = false, Rational sar = default, string path = "/media/a.mp4") =>
        new("a", path, "a", 0, time, TimeSpan.FromMilliseconds(40), sar.IsValid ? sar : new Rational(1, 1), unreliable);

    [Fact]
    public void Every_format_has_qualities_and_a_known_default()
    {
        Assert.Equal(FrameExport.Formats.Count, FrameExport.Formats.Select(f => f.Id).Distinct().Count());
        foreach (var format in FrameExport.Formats)
        {
            Assert.NotEmpty(format.Qualities);
            Assert.InRange(format.DefaultQuality, 0, format.Qualities.Count - 1);
        }
        Assert.Equal(FrameExport.Sizes.Count, FrameExport.Sizes.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void Seeks_a_quarter_frame_early_and_writes_one_picture()
    {
        var args = FrameExport.Arguments(Item(TimeSpan.FromSeconds(2)), Options("jpeg"), null, "/out/a.jpg");
        var text = string.Join(' ', args);
        Assert.Contains("-ss 1.990000 -i /media/a.mp4 -map 0:0 -frames:v 1", text);
        Assert.Contains("-c:v mjpeg -q:v 2 -update 1 /out/a.jpg", text);
        Assert.DoesNotContain("-vf", args);

        // A container that seeks imprecisely: 10 s early, then the exact time after decoding.
        var ts = string.Join(' ', FrameExport.Arguments(Item(TimeSpan.FromSeconds(30), unreliable: true), Options("png"), null, "/out/a.png"));
        Assert.Contains("-ss 19.990000 -i /media/a.mp4 -ss 10.000000", ts);
        // Read from the start: the time counts from the video stream's start.
        var start = FrameExport.Arguments(Item(TimeSpan.FromSeconds(5), unreliable: true) with { VideoStart = TimeSpan.FromSeconds(0.5) },
            Options("png"), null, "/out/a.png");
        Assert.Contains("-i /media/a.mp4 -ss 4.490000", string.Join(' ', start));
        Assert.Equal(1, start.Count(a => a == "-ss"));
        // Never before the start.
        Assert.Contains("-ss 0.000000 -i", string.Join(' ', FrameExport.Arguments(Item(TimeSpan.Zero), Options("png"), null, "/o.png")));
    }

    [Fact]
    public void Filters_square_the_pixels_crop_then_resize()
    {
        var crop = new CropRect(0.25, 0, 0.5, 1);
        var filters = FrameExport.Filters(Item(TimeSpan.Zero, sar: new Rational(4, 3)), Options("avif", "w1280"), crop);
        Assert.Equal("scale=trunc(iw*sar/2)*2:ih,setsar=1,crop=trunc(iw*0.5):trunc(ih*1):trunc(iw*0.25):trunc(ih*0)," +
            "scale='min(iw,1280)':-2:flags=lanczos,crop=trunc(iw/2)*2:trunc(ih/2)*2", filters);
        Assert.Null(FrameExport.Filters(Item(TimeSpan.Zero), Options("png", crop: false), crop));
    }

    [Fact]
    public void Pictures_are_named_after_the_video_and_the_frame_s_time()
    {
        Assert.Equal("01-02-03.040", FrameExport.Stamp(new TimeSpan(0, 1, 2, 3, 40)));
        var folder = Directory.CreateTempSubdirectory("frames").FullName;
        var options = Options("png", folder: folder);
        var item = Item(TimeSpan.FromSeconds(83.5));
        Assert.Equal(Path.Combine(folder, "a_00-01-23.500.png"), FrameExport.OutputPathFor(item, options));
        File.WriteAllText(Path.Combine(folder, "a_00-01-23.500.png"), "");
        Assert.Equal(Path.Combine(folder, "a_00-01-23.500-2.png"), FrameExport.OutputPathFor(item, options));
    }

    [Fact]
    public void A_saved_choice_comes_back_as_the_same_options()
    {
        // Fully qualified on every system: "/pics" alone is not on Windows, where it lacks a drive.
        var pics = Path.GetFullPath("/pics");
        var options = Options("webp", "half", crop: false, folder: pics, quality: 0);
        Assert.Equal(options, FrameExport.FromChoice(FrameExport.ToChoice(options)));
        Assert.Null(FrameExport.FromChoice(new FrameExportChoice { FormatId = "gif", OutputFolder = pics }));
        Assert.Equal(FrameExport.Sizes[0], FrameExport.FromChoice(new FrameExportChoice { FormatId = "png", SizeId = "gone", OutputFolder = pics })!.Size);
    }

    /// <summary>
    /// The fixture's videos flash white for frames 0–2 of every 2 s (30 fps): the picture saved for frame 60 is white and
    /// those for frames 59 and 63 are black, so the frame saved is exactly the marked one, not a neighbour. The MPEG-TS
    /// file's video starts after its audio, which shifts the frames against the container's start.
    /// </summary>
    [FfmpegFact]
    public async Task Saves_exactly_the_marked_frame()
    {
        var tools = FfmpegFixture.Tools!;
        var fps = new Rational(30, 1);
        var folder = Path.Combine(media.Directory, "frames");
        foreach (var (path, unreliable) in new[] { (media.Sync30, false), (media.TransportStream, true) })
        {
            var info = await media.ProbeAsync(path);
            var video = info.Video!;
            Assert.Equal(unreliable, info.HasUnreliableSeeking);
            FrameExportItem At(long frame) => new($"f{frame}", path, Path.GetFileNameWithoutExtension(path), video.Index,
                TimeFormat.FrameStart(frame, fps) + video.StartOffset, TimeFormat.FrameDuration(fps), video.SampleAspectRatio, unreliable,
                video.StartOffset);
            using var session = new ExportSession("test", "test", _ => new NoOpDisposable());
            var report = await FrameExport.SaveAsync([At(59), At(60), At(62), At(63)], Options("png", "quarter", folder: folder),
                null, tools, session, null);
            Assert.Empty(report.Failures);
            Assert.Equal(4, report.Outputs.Count);
            var levels = new List<int>();
            foreach (var output in report.Outputs)
                levels.Add(await BrightnessAsync(tools, output));
            Assert.True(levels[0] < 30 && levels[1] > 220 && levels[2] > 220 && levels[3] < 30, $"{path}: {string.Join(", ", levels)}");
        }
    }

    /// <summary>Both ways of finding the frame in a container that seeks imprecisely: read from the start, and seeked early.</summary>
    [FfmpegFact]
    public async Task Saves_exactly_the_marked_frame_of_a_transport_stream_seeked_early()
    {
        var tools = FfmpegFixture.Tools!;
        var fps = new Rational(30, 1);
        var info = await media.ProbeAsync(media.TransportStream);
        var video = info.Video!;
        var folder = Directory.CreateTempSubdirectory("ts-frames").FullName;
        var levels = new List<int>();
        // The flash at 2 s: at 4.1 s the fixture's mod(t, 2) rounds just under 0.1, so frame 123 is white too.
        foreach (var frame in new long[] { 59, 60, 62, 63 })
        {
            var item = new FrameExportItem("f", media.TransportStream, "ts", video.Index, TimeFormat.FrameStart(frame, fps) + video.StartOffset,
                TimeFormat.FrameDuration(fps), video.SampleAspectRatio, true, video.StartOffset);
            var output = Path.Combine(folder, $"{frame}.png");
            var args = FrameExport.Arguments(item, Options("png", "quarter", folder: folder), null, output, TimeSpan.FromSeconds(1));
            Assert.Equal(2, args.Count(a => a == "-ss"));
            await Cli.Wrap(tools.Ffmpeg).WithArguments(args).ExecuteAsync();
            levels.Add(await BrightnessAsync(tools, output));
        }
        Assert.True(levels[0] < 30 && levels[1] > 220 && levels[2] > 220 && levels[3] < 30, string.Join(", ", levels));
    }

    [FfmpegFact]
    public async Task A_frame_past_the_end_fails_without_leaving_a_file()
    {
        var tools = FfmpegFixture.Tools!;
        var info = await media.ProbeAsync(media.NoAudio);
        var folder = Path.Combine(media.Directory, "past-end");
        var item = new FrameExportItem("x", media.NoAudio, "noaudio", info.Video!.Index, info.Duration + TimeSpan.FromSeconds(5),
            TimeSpan.FromMilliseconds(33), new Rational(1, 1), false);
        using var session = new ExportSession("test", "test", _ => new NoOpDisposable());
        var report = await FrameExport.SaveAsync([item], Options("jpeg", folder: folder), null, tools, session, null);
        Assert.Empty(report.Outputs);
        Assert.Single(report.Failures);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [FfmpegFact]
    public async Task Cancelled_frames_leave_no_files()
    {
        var tools = FfmpegFixture.Tools!;
        var info = await media.ProbeAsync(media.NoAudio);
        var folder = Path.Combine(media.Directory, "cancelled-" + Guid.NewGuid().ToString("N")[..6]);
        var items = Enumerable.Range(0, 3).Select(i => new FrameExportItem($"c{i}", media.NoAudio, "noaudio", info.Video!.Index,
            TimeSpan.FromSeconds(i), TimeSpan.FromMilliseconds(33), new Rational(1, 1), false)).ToList();
        var updates = new List<BatchUpdate>();
        using var session = new ExportSession("test", "test", _ => new NoOpDisposable());
        session.Cancel();
        var report = await FrameExport.SaveAsync(items, Options("png", folder: folder), null, tools, session,
            new SyncProgress<BatchUpdate>(u => { lock (updates) updates.Add(u); }));
        Assert.Empty(report.Outputs);
        Assert.Empty(report.Failures);
        Assert.Equal(3, report.Cancelled);
        Assert.All(items, i => Assert.Equal(BatchState.Cancelled, updates.Last(u => u.Id == i.Id).State));
        Assert.Empty(Directory.GetFiles(folder));
    }

    /// <summary>The picture's average brightness, 0–255.</summary>
    private static async Task<int> BrightnessAsync(FfmpegTools tools, string picture)
    {
        using var pixel = new MemoryStream();
        await Cli.Wrap(tools.Ffmpeg).WithArguments(["-nostdin", "-hide_banner", "-loglevel", "error", "-i", picture,
                "-vf", "scale=1:1:flags=area", "-pix_fmt", "gray", "-f", "rawvideo", "-"])
            .WithStandardOutputPipe(PipeTarget.ToStream(pixel)).ExecuteAsync();
        return pixel.ToArray()[0];
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
