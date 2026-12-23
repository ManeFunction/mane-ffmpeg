using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Tests;

/// <summary>The export planner on synthetic media, without ffmpeg: mode choice, refusals and command snapshots.</summary>
public class ExportPlannerTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static MediaInfo Media(double seconds, string format = "mov,mp4,m4a,3gp,3g2,mj2", double start = 0, string codec = "h264") => new()
    {
        Duration = S(seconds), StartTime = S(start), FormatName = format,
        Video = new VideoStreamInfo { Index = 0, Codec = codec, Width = 1920, Height = 1080, FrameRate = new Rational(30, 1), PixelFormat = "yuv420p" },
        AudioStreams = [new AudioStreamInfo { Index = 1, Codec = "aac", SampleRate = 48000, Channels = 2, ChannelLayout = "stereo", Duration = S(seconds) }],
    };

    private static readonly KeyframeIndex EverySecond = new([.. Enumerable.Range(0, 20).Select(i => S(i))], TimeSpan.FromTicks(TimeSpan.TicksPerSecond * 2 / 30));

    private static Clip C(string source, double inS, double outS, double offsetMs = 0) =>
        Clip.Create(source, S(inS), S(outS)) with { AudioOffset = TimeSpan.FromMilliseconds(offsetMs) };

    private static ExportJob Job(Preset preset, IReadOnlyDictionary<string, MediaInfo> media, params Clip[] clips) => new()
    {
        State = new ProjectState([.. media.Keys.Select(id => new SourceMedia { Id = id, Path = $"/m/{id}.src" })], new Timeline([.. clips])),
        Media = media,
        Preset = preset,
        OutputPath = "/out/edit.mp4",
        WorkDirectory = "/work",
        Keyframes = media.Keys.ToDictionary(id => id, _ => EverySecond),
    };

    private static readonly Preset Encode = new() { Id = "e", Name = "encode", Arguments = "-c:v libx264 -crf 20 -c:a copy", Extension = "mp4" };

    [Theory]
    [InlineData("whole", "encode", ExportMode.Passthrough)]
    [InlineData("trimmed", "encode", ExportMode.SingleClipAudioCopy)]
    [InlineData("silent", "encode", ExportMode.Encode)]
    [InlineData("two", "encode", ExportMode.Encode)]
    [InlineData("two", "copy", ExportMode.StreamCopy)]
    [InlineData("whole", "copy", ExportMode.Passthrough)]
    public void Picks_the_mode_from_the_edit_and_the_preset(string edit, string preset, ExportMode expected)
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10) };
        Clip[] clips = edit switch
        {
            "whole" => [C("a", 0, 10)],
            "trimmed" => [C("a", 1, 4, 200)],
            // Audio slipped past the whole clip: nothing to copy, so it's silence from the filter graph.
            "silent" => [C("a", 1, 4, -20000)],
            _ => [C("a", 1, 3), C("a", 5, 6)],
        };
        var plan = ExportPlanner.Plan(Job(preset == "copy" ? Preset.PlaneCopy : Encode, media, clips));
        Assert.Equal(expected, plan.Mode);
        Assert.Equal("/out/edit.mp4", plan.OutputPath);
        Assert.Equal("/work", plan.WorkDirectory);
    }

    [Theory]
    // ffmpeg 9 puts AAC's priming into Matroska as CodecDelay, so AAC is cut into NUT.
    [InlineData("aac", "nut", "audio.nut")]
    // NUT has no tag for ALAC (or TrueHD): everything else is cut into Matroska.
    [InlineData("alac", "matroska", "audio.mka")]
    [InlineData("mp3", "matroska", "audio.mka")]
    public void Single_clip_cuts_the_audio_into_a_container_that_carries_its_codec(string codec, string format, string file)
    {
        var info = Media(10);
        info = info with { AudioStreams = [info.AudioStreams[0] with { Codec = codec }] };
        var plan = ExportPlanner.Plan(Job(Encode, new Dictionary<string, MediaInfo> { ["a"] = info }, C("a", 1, 4, 200)));
        Assert.Equal(ExportMode.SingleClipAudioCopy, plan.Mode);
        var cut = plan.Steps[0].Arguments;
        Assert.Equal(format, cut[cut.ToList().IndexOf("-f") + 1]);
        Assert.EndsWith(file, cut[^1]);
        Assert.Contains(plan.Steps[1].Arguments, a => a.EndsWith(file));
    }

    [Fact]
    public void Stream_copy_copies_matching_audio_and_shifts_filtered_audio()
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10) };
        var copied = ExportPlanner.Plan(Job(Preset.PlaneCopy, media, C("a", 1, 3), C("a", 5, 6)));
        Assert.Null(copied.Steps[^1].Shift);
        Assert.Contains("0:1", copied.Steps[^1].Arguments);

        var shifted = ExportPlanner.Plan(Job(Preset.PlaneCopy, media, C("a", 1, 3), C("a", 5, 6, 40)));
        var shift = shifted.Steps[^1].Shift!;
        Assert.Equal("/work/segments.ffconcat", shift.ListPath.Slashes());
        Assert.Contains(shifted.Steps[^1].Arguments, a => a.Contains("PTS+$SHIFT/TB"));
        Assert.Contains(shift.ArgumentsFor("-0.077000"), a => a.Contains("PTS+-0.077000/TB"));
        Assert.Contains(shifted.Notes, n => n.Contains("offsets"));
    }

    [Fact]
    public void Refuses_what_it_cannot_export()
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10), ["b"] = Media(10, codec: "hevc") };
        string Refusal(ExportJob job) => Assert.Throws<ExportPlanException>(() => ExportPlanner.Plan(job)).Message;

        Assert.Contains("empty", Refusal(Job(Encode, media)));
        // Imported but not on the timeline: exporting over it would still lose it.
        Assert.Contains("source videos", Refusal(Job(Encode, media, C("a", 1, 3)) with { OutputPath = "/m/b.src" }));
        Assert.Contains("same format", Refusal(Job(Preset.PlaneCopy, media, C("a", 1, 3), C("b", 1, 3))));
        Assert.Contains("analyzed", Refusal(Job(Encode, new Dictionary<string, MediaInfo> { ["a"] = Media(10) }, C("missing", 1, 3)) with
        {
            State = new ProjectState([new SourceMedia { Id = "missing", Path = "/m/missing.src" }], new Timeline([C("missing", 1, 3)])),
        }));
        Assert.Contains("Keyframes", Refusal(Job(Preset.PlaneCopy, media, C("a", 1, 3)) with { Keyframes = new Dictionary<string, KeyframeIndex>() }));
    }

    [Fact]
    public void Stream_copy_joins_only_videos_that_decode_alike()
    {
        var media = Media(10);
        void Try(VideoStreamInfo other, string? refused)
        {
            var job = Job(Preset.PlaneCopy, new Dictionary<string, MediaInfo> { ["a"] = media, ["b"] = media with { Video = other } }, C("a", 1, 3), C("b", 1, 3));
            if (refused is null)
                Assert.Equal(ExportMode.StreamCopy, ExportPlanner.Plan(job).Mode);
            else
                Assert.Contains(refused, Assert.Throws<ExportPlanException>(() => ExportPlanner.Plan(job)).Message);
        }

        var video = media.Video!;
        Try(video with { SampleAspectRatio = new Rational(4, 4) }, null);
        Try(video with { SampleAspectRatio = new Rational(64, 45) }, "pixel shape");
        Try(video with { Rotation = 90 }, "rotated by 90° instead of 0°");
        Try(video with { PixelFormat = "yuv420p10le" }, "yuv420p10le colors");
        Try(video with { DecoderSetup = "x" }, null);
        media = media with { Video = video with { Rotation = -90, DecoderSetup = "x" } };
        Try(video with { Rotation = 270, DecoderSetup = "x" }, null);
        Try(video with { Rotation = -90, DecoderSetup = "y" }, "HEVC settings");
    }

    [Theory]
    [InlineData("whole", ExportMode.AudioCopy)]
    // Audio 200 ms early: still all read from the file, so it's copied.
    [InlineData("trimmed", ExportMode.AudioCopy)]
    // Audio 500 ms late from the file start: half a second of silence to add.
    [InlineData("late", ExportMode.AudioEncode)]
    [InlineData("two", ExportMode.AudioEncode)]
    [InlineData("replaced", ExportMode.AudioEncode)]
    public void Audio_presets_copy_one_clips_own_audio_and_encode_the_rest(string edit, ExportMode expected)
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10) };
        Clip[] clips = edit switch
        {
            "whole" => [C("a", 0, 10)],
            "trimmed" => [C("a", 1, 4, 200)],
            "late" => [C("a", 0, 4, 500)],
            "replaced" => [C("a", 1, 4) with { ReplacedAudio = new AudioReplacement { FileId = "a", Anchor = S(1) } }],
            _ => [C("a", 1, 3), C("a", 5, 6)],
        };
        var job = Job(Preset.ExtractAudio, media, clips);
        if (edit == "replaced")
            job = job with { State = job.State with { AudioFiles = [new SourceMedia { Id = "a", Path = "/m/a.src" }] } };
        var plan = ExportPlanner.Plan(job);
        Assert.Equal(expected, plan.Mode);
        var args = plan.Steps[^1].Arguments;
        Assert.DoesNotContain("[vout]", args);
        Assert.DoesNotContain("-movflags", args);
        Assert.Contains(expected == ExportMode.AudioCopy ? "copy" : "flac", args);
    }

    [Fact]
    public void Audio_copy_snapshot()
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10) };
        var plan = ExportPlanner.Plan(Job(Preset.ExtractAudio, media, C("a", 5, 8)) with { OutputPath = "/out/edit.m4a" });
        Assert.Equal("""
            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -ss 2.000000 -i /m/a.src -map 0:1 -c:a copy -ss 3.000000 -t 3.000000 /out/edit.m4a
            """.ReplaceLineEndings("\n"), plan.ShCommands());

        var whole = ExportPlanner.Plan(Job(Preset.ExtractAudio, media, C("a", 0, 10)) with { OutputPath = "/out/edit.m4a" });
        Assert.Equal("""
            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -i /m/a.src -map 0:1 -c:a copy /out/edit.m4a
            """.ReplaceLineEndings("\n"), whole.ShCommands());
    }

    [Fact]
    public void Audio_encode_snapshot()
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10) };
        var plan = ExportPlanner.Plan(Job(Preset.ExtractAudio, media, C("a", 1, 3), C("a", 5, 6, 120)) with { OutputPath = "/out/edit.flac" });
        Assert.Equal("""
            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -ss 1.000000 -t 2.000000 -i /m/a.src -ss 4.880000 -t 1.000000 -i /m/a.src -filter_complex '[0:1]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_dur=2.000000,atrim=duration=2.000000,asetpts=N/SR/TB[a0];[1:1]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_dur=1.000000,atrim=duration=1.000000,asetpts=N/SR/TB[a1];[a0][a1]concat=n=2:v=0:a=1[aout]' -map '[aout]' -c:a flac /out/edit.flac
            """.ReplaceLineEndings("\n"), plan.ShCommands());
        Assert.Contains(plan.Notes, n => n.Contains("-c:a flac"));
    }

    [Theory]
    [InlineData("aac", 1, "", "m4a")]
    [InlineData("mp3", 1, "", "mp3")]
    [InlineData("pcm_s24le", 1, "", "wav")]
    [InlineData("pcm_s16be", 1, "", "aiff")]
    [InlineData("truehd", 1, "", "mka")]
    // Several clips are encoded with the fallback (FLAC).
    [InlineData("aac", 2, "", "flac")]
    // A preset's own extension wins.
    [InlineData("aac", 1, "mka", "mka")]
    public void Audio_extension_follows_the_codec_written(string codec, int clips, string extension, string expected)
    {
        var info = Media(10);
        info = info with { AudioStreams = [info.AudioStreams[0] with { Codec = codec }] };
        var media = new Dictionary<string, MediaInfo> { ["a"] = info };
        var job = Job(Preset.ExtractAudio, media, [.. Enumerable.Range(0, clips).Select(i => C("a", i * 3, i * 3 + 2))]);
        Assert.Equal(expected, ExportPlanner.AudioExtensionFor(job.State, media, Preset.ExtractAudio with { Extension = extension }));
        Assert.Equal("mp3", ExportPlanner.AudioExtensionFor(job.State, media, Preset.AudioMp3 with { Extension = "" }));
        // Not analyzed yet: unknown.
        Assert.Null(ExportPlanner.AudioExtensionFor(job.State, new Dictionary<string, MediaInfo>(), Preset.ExtractAudio));
    }

    [Fact]
    public void Audio_presets_refuse_a_timeline_without_audio_and_ignore_the_crop()
    {
        var silent = Media(10) with { AudioStreams = [] };
        var refusal = Assert.Throws<ExportPlanException>(() =>
            ExportPlanner.Plan(Job(Preset.ExtractAudio, new Dictionary<string, MediaInfo> { ["a"] = silent }, C("a", 1, 3))));
        Assert.Contains("no audio", refusal.Message);

        var job = Job(Preset.ExtractAudio, new Dictionary<string, MediaInfo> { ["a"] = Media(10) }, C("a", 1, 3));
        var cropped = ExportPlanner.Plan(job with { State = job.State.WithCrop(new CropRect(0.1, 0.1, 0.5, 0.5)) });
        Assert.Equal(ExportMode.AudioCopy, cropped.Mode);
        Assert.False(PresetAnalysis.Of(Preset.ExtractAudio with { Arguments = "-an" }).IsValid);
        Assert.True(PresetAnalysis.Of(Preset.ExtractAudio with { Arguments = "-vn -c:a copy" }).IsValid);
    }

    [Fact]
    public void Encode_snapshot()
    {
        var media = new Dictionary<string, MediaInfo> { ["a"] = Media(10) };
        var plan = ExportPlanner.Plan(Job(Encode, media, C("a", 1, 3), C("a", 5, 6, 120)));
        Assert.Equal("""
            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -ss 1.000000 -t 2.000000 -i /m/a.src -ss 5.000000 -t 1.000000 -i /m/a.src -ss 1.000000 -t 2.000000 -i /m/a.src -ss 4.880000 -t 1.000000 -i /m/a.src -filter_complex '[0:0]trim=duration=2.000000,setpts=PTS-STARTPTS[v0];[1:0]trim=duration=1.000000,setpts=PTS-STARTPTS[v1];[2:1]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_dur=2.000000,atrim=duration=2.000000,asetpts=N/SR/TB[a0];[3:1]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_dur=1.000000,atrim=duration=1.000000,asetpts=N/SR/TB[a1];[v0][a0][v1][a1]concat=n=2:v=1:a=1[vout][aout]' -map '[vout]' -map '[aout]' -c:v libx264 -crf 20 -c:a aac -b:a 256k -movflags +faststart /out/edit.mp4
            """.ReplaceLineEndings("\n"), plan.ShCommands());
    }

    // Unix only: Path.Combine joins the fake "/work" folder with a backslash on Windows.
    [UnixFact]
    public void Transport_stream_copy_with_an_offset_snapshot()
    {
        // Video-only segments cut half a frame before each keyframe's decode time; audio is filtered and shifted.
        var media = new Dictionary<string, MediaInfo> { ["t"] = Media(10, "mpegts", start: 1.4) };
        var plan = ExportPlanner.Plan(Job(Preset.PlaneCopy, media, C("t", 0, 3), C("t", 5.5, 8, 40)));
        Assert.Equal("""
            # /work/segments.ffconcat:
            # ffconcat version 1.0
            # file '/work/segment000.mkv'
            # duration 3.000000
            # file '/work/segment001.mkv'
            # duration 3.000000

            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -ss 0.000000 -i /m/t.src -map 0:0 -c copy -ss -0.083334 -t 3.016666 -f matroska /work/segment000.mkv

            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -ss 0.000000 -i /m/t.src -map 0:0 -c copy -ss 4.916666 -t 3.016666 -f matroska /work/segment001.mkv

            # $SHIFT: minus the start time of /work/segments.ffconcat, probed before this runs
            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -f concat -safe 0 -i /work/segments.ffconcat -ss 0.000000 -t 3.000000 -i /m/t.src -ss 0.000000 -t 7.960000 -i /m/t.src -filter_complex '[1:1]atrim=start=0.000000:duration=3.000000,asetpts=PTS-0.000000/TB,aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_dur=3.000000,atrim=duration=3.000000,asetpts=N/SR/TB[a0];[2:1]atrim=start=4.960000:duration=3.000000,asetpts=PTS-4.960000/TB,aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_dur=3.000000,atrim=duration=3.000000,asetpts=N/SR/TB[a1];[a0][a1]concat=n=2:v=0:a=1[ashift];[ashift]asetpts=PTS+$SHIFT/TB[aout]' -map 0:0 -map '[aout]' -c:v copy -c:a aac -b:a 256k -movflags +faststart /out/edit.mp4
            """.ReplaceLineEndings("\n"), plan.ShCommands());
    }
}

/// <summary>The planner with clips whose audio is replaced by an audio file.</summary>
public class ReplacedAudioPlannerTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static readonly MediaInfo Video = new()
    {
        Duration = S(10), FormatName = "mov,mp4,m4a,3gp,3g2,mj2",
        Video = new VideoStreamInfo { Index = 0, Codec = "h264", Width = 1920, Height = 1080, FrameRate = new Rational(30, 1), PixelFormat = "yuv420p" },
        AudioStreams = [new AudioStreamInfo { Index = 1, Codec = "aac", SampleRate = 48000, Channels = 2, ChannelLayout = "stereo", Duration = S(10) }],
    };

    private static readonly MediaInfo Tone = new()
    {
        Duration = S(3), FormatName = "mov,mp4,m4a,3gp,3g2,mj2",
        AudioStreams = [new AudioStreamInfo { Index = 0, Codec = "aac", SampleRate = 44100, Channels = 2, ChannelLayout = "stereo", Duration = S(3) }],
    };

    private static readonly Preset Encode = new() { Id = "e", Name = "encode", Arguments = "-c:v libx264 -crf 20 -c:a copy", Extension = "mp4" };

    private static Clip C(double inS, double outS, bool loop = false, double offset = 0) =>
        Clip.Create("a", S(inS), S(outS)) with { ReplacedAudio = new AudioReplacement { FileId = "t", Anchor = S(inS), Offset = S(offset), Loop = loop } };

    private static ExportJob Job(Preset preset, IReadOnlyDictionary<string, MediaInfo> media, params Clip[] clips) => new()
    {
        State = new ProjectState([new SourceMedia { Id = "a", Path = "/m/a.src" }], new Timeline([.. clips]), [new SourceMedia { Id = "t", Path = "/m/t.m4a" }]),
        Media = media,
        Preset = preset,
        OutputPath = "/out/edit.mp4",
        WorkDirectory = "/work",
        Keyframes = new Dictionary<string, KeyframeIndex> { ["a"] = new([.. Enumerable.Range(0, 10).Select(i => S(i))], TimeSpan.Zero) },
    };

    private static readonly Dictionary<string, MediaInfo> Both = new() { ["a"] = Video, ["t"] = Tone };

    [Fact]
    public void Replaced_audio_is_never_copied()
    {
        Assert.Equal(ExportMode.Encode, ExportPlanner.Plan(Job(Encode, Both, C(0, 10))).Mode);
        var single = ExportPlanner.Plan(Job(Encode, Both, C(1, 4)));
        Assert.Equal(ExportMode.Encode, single.Mode);
        Assert.Contains(single.Notes, n => n.Contains("replaced audio"));
        var copy = ExportPlanner.Plan(Job(Preset.PlaneCopy, Both, C(1, 4), C(5, 6)));
        Assert.NotNull(copy.Steps[^1].Shift);
        Assert.Contains(copy.Steps[^1].Arguments, a => a == "/m/t.m4a");
    }

    [Fact]
    public void Refuses_an_audio_file_that_is_not_analyzed()
    {
        var ex = Assert.Throws<ExportPlanException>(() => ExportPlanner.Plan(Job(Encode, new Dictionary<string, MediaInfo> { ["a"] = Video }, C(1, 4))));
        Assert.Contains("t.m4a", ex.Message);
    }

    [Theory]
    [InlineData(7.5, 8.5, 1.0)] // a split half inside the third repetition
    [InlineData(1.0, 2.0, 3.5)] // dropped later, so the clip plays the end of an earlier repetition
    public void Looped_audio_that_does_not_wrap_is_read_not_silenced(double inS, double outS, double anchor)
    {
        var clip = Clip.Create("a", S(inS), S(outS)) with { ReplacedAudio = new AudioReplacement { FileId = "t", Anchor = S(anchor), Loop = true } };
        var args = ExportPlanner.Plan(Job(Encode, Both, clip)).ShCommands();
        Assert.DoesNotContain("anullsrc", args);
        Assert.Contains("-t 1.500000 -i /m/t.m4a", args);
        Assert.Contains("[1:0]atrim=start=0.500000:duration=1.000000,asetpts=PTS-0.500000/TB,aresample=async=1:first_pts=0,aformat=sample_rates=44100:channel_layouts=stereo,apad=whole_dur=1.000000", args);
    }

    [Fact]
    public void A_mono_low_rate_file_does_not_downgrade_the_other_clips()
    {
        var voice = new MediaInfo
        {
            Duration = S(3), FormatName = "mp3",
            AudioStreams = [new AudioStreamInfo { Index = 0, Codec = "mp3", SampleRate = 22050, Channels = 1, ChannelLayout = "mono", Duration = S(3) }],
        };
        var own = Clip.Create("a", S(5), S(6));
        var args = ExportPlanner.Plan(Job(Encode, new Dictionary<string, MediaInfo> { ["a"] = Video, ["t"] = voice }, C(1, 4), own)).ShCommands();
        Assert.DoesNotContain("sample_rates=22050", args);
        Assert.DoesNotContain("channel_layouts=mono", args);
        Assert.Equal(2, args.Split("aformat=sample_rates=48000:channel_layouts=stereo").Length - 1);
    }

    [Fact]
    public void A_short_file_looped_many_times_is_repeated_in_the_graph()
    {
        var blip = new MediaInfo
        {
            Duration = S(0.25), FormatName = "mov,mp4,m4a,3gp,3g2,mj2",
            AudioStreams = [new AudioStreamInfo { Index = 0, Codec = "aac", SampleRate = 44100, Channels = 2, ChannelLayout = "stereo", Duration = S(0.25) }],
        };
        var args = ExportPlanner.Plan(Job(Encode, new Dictionary<string, MediaInfo> { ["a"] = Video, ["t"] = blip }, C(1, 8, loop: true))).ShCommands();
        Assert.Contains("aloop=loop=-1:size=11025", args);
        Assert.Single(args.Split(" -i /m/t.m4a").Skip(1));
    }

    [Fact]
    public void Looped_snapshot()
    {
        var plan = ExportPlanner.Plan(Job(Encode, Both, C(1, 8, loop: true, offset: 0.5)));
        Assert.Equal("""
            ffmpeg -nostdin -hide_banner -loglevel error -nostats -stats_period 0.5 -progress pipe:1 -y -ss 1.000000 -t 7.000000 -i /m/a.src -t 3.000000 -i /m/t.m4a -t 3.000000 -i /m/t.m4a -t 3.000000 -i /m/t.m4a -t 0.500000 -i /m/t.m4a -filter_complex '[0:0]trim=duration=7.000000,setpts=PTS-STARTPTS[v0];[1:0]atrim=start=2.500000:duration=0.500000,asetpts=PTS-2.500000/TB,aresample=async=1:first_pts=0,aformat=sample_rates=44100:channel_layouts=stereo,apad=whole_len=22050,atrim=end_sample=22050[lp1];[2:0]aresample=async=1:first_pts=0,aformat=sample_rates=44100:channel_layouts=stereo,apad=whole_len=132300,atrim=end_sample=132300[lp2];[3:0]aresample=async=1:first_pts=0,aformat=sample_rates=44100:channel_layouts=stereo,apad=whole_len=132300,atrim=end_sample=132300[lp3];[4:0]aresample=async=1:first_pts=0,aformat=sample_rates=44100:channel_layouts=stereo,apad=whole_len=22050,atrim=end_sample=22050[lp4];[lp1][lp2][lp3][lp4]concat=n=4:v=0:a=1,asetpts=N/SR/TB[a0];[v0][a0]concat=n=1:v=1:a=1[vout][aout]' -map '[vout]' -map '[aout]' -c:v libx264 -crf 20 -c:a aac -b:a 256k -movflags +faststart /out/edit.mp4
            """.ReplaceLineEndings("\n"), plan.ShCommands());
    }
}
