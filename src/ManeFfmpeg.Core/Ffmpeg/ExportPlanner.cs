using System.Text;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>Turns a timeline and a preset into ffmpeg commands. Pure, apart from resolving symbolic links.</summary>
public static partial class ExportPlanner
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan AudioPreSeek = TimeSpan.FromSeconds(3);

    /// <summary>How far before a cut to seek in containers with unreliable seeking.</summary>
    private static readonly TimeSpan PreRoll = TimeSpan.FromSeconds(10);

    /// <summary>Leading options of every run the export runner drives: quiet, progress on stdout, replacing the (claimed) output.</summary>
    internal static readonly string[] Prefix = [.. FfmpegTools.Quiet, "-nostats", "-stats_period", "0.5", "-progress", "pipe:1", "-y"];

    public static ExportPlan Plan(ExportJob job)
    {
        var ctx = Prepare(job);
        // All of the project's files, not just the ones on the timeline: undo may bring those back.
        if (job.State.Sources.Any(s => FilePaths.Same(s.Path, job.OutputPath)))
            throw new ExportPlanException("The output file is one of the source videos. Choose another name.");
        if (job.State.AudioFiles.Any(f => FilePaths.Same(f.Path, job.OutputPath)))
            throw new ExportPlanException("The output file is one of the audio files. Choose another name.");

        if (job.Preset.Kind == PresetKind.Audio)
        {
            var audio = AudioOnly(ctx);
            return audio with
            {
                Notes = [.. ctx.Analysis.Warnings, .. audio.Notes, .. TrackNotes(ctx)],
                OutputPath = job.OutputPath,
                WorkDirectory = job.WorkDirectory,
            };
        }

        var crop = ctx.Job.State.Crop;
        if (crop is not null && ctx.Args.VideoCopy)
            throw new ExportPlanException(
                $"Preset \"{job.Preset.Name}\" copies the video, and a copied picture can't be cropped. Choose an encoding preset or reset the crop.");
        ctx = ctx with { Crop = crop };
        var items = ctx.Items;
        var plan = items.Count == 1 && IsWholeFile(items[0]) && ctx.CopyBlocker is null
            ? Passthrough(ctx)
            : ctx.Args.VideoCopy
                ? StreamCopy(ctx)
                : items.Count == 1 && ctx.Args.AudioCopy && items[0].Audio is not null && ctx.CutBlocker is null
                    ? SingleClipAudioCopy(ctx) ?? Encode(ctx)
                    : Encode(ctx);
        IEnumerable<string> cropped = ctx.CropPixels is { } p
            ? [$"Cropped to {p.Width}×{p.Height}, from {p.X},{p.Y} of the {ctx.Frame.Width}×{ctx.Frame.Height} frame."]
            : [];
        return plan with
        {
            Notes = [.. ctx.Args.Warnings, .. plan.Notes, .. TrackNotes(ctx), .. cropped],
            OutputPath = job.OutputPath,
            WorkDirectory = job.WorkDirectory,
        };
    }

    /// <summary>
    /// What every plan starts from, and what <see cref="AudioExtensionFor"/> asks the same questions of: the track
    /// volumes folded into the clips' gains, the preset's arguments, and each clip and A2 clip with the audio it plays.
    /// </summary>
    private static Context Prepare(ExportJob job)
    {
        // Track volumes become part of each clip's gain, so everything below only looks at clip volumes.
        job = job with { State = job.State.WithTrackVolumesApplied() };
        var clips = job.State.Timeline.Clips;
        if (clips.Count == 0)
            throw new ExportPlanException("The timeline is empty.");

        var analysis = PresetAnalysis.Of(job.Preset);
        if (!analysis.IsValid)
            throw new ExportPlanException($"Preset \"{job.Preset.Name}\": {analysis.Errors[0]}");
        var args = analysis.Arguments!;
        var items = clips.Select(c => Resolve(job.State, job.Media, c, args)).ToList();
        return new Context(job, analysis, items, OutputFrame.Of([.. items.Select(i => i.Video)]))
        {
            Track = ResolveTrack(job.State, job.Media, args),
        };
    }

    /// <param name="Heard">What the clip plays (an audio file dropped on it, or <paramref name="Source"/>), or null for silence.</param>
    private sealed record Item(Clip Clip, SourceMedia Source, MediaInfo Media, VideoStreamInfo Video, HeardAudio? Heard)
    {
        /// <summary>The heard stream, or null for silence.</summary>
        public AudioStreamInfo? Audio => Heard?.Stream;

        /// <summary>
        /// The clip plays its video's own audio (none dropped on it). Replaced audio is always re-encoded: the audio
        /// file's codec may not fit the output container.
        /// </summary>
        public bool PlaysOwnAudio => Clip.ReplacedAudio is null;
    }

    /// <summary>An A2 clip with the file it plays.</summary>
    private sealed record TrackItem(TrackClip Clip, HeardAudio Heard);

    /// <param name="Frame">The joined picture, which the crop is a part of.</param>
    private sealed record Context(ExportJob Job, PresetAnalysis Analysis, List<Item> Items, OutputFrame Frame)
    {
        public string Out => Job.OutputPath;

        public PresetArguments Args => Analysis.Arguments!;

        /// <summary>The preset's audio fallback, used where it copies audio that has to be encoded.</summary>
        public IReadOnlyList<string> Fallback => Analysis.Fallback;

        /// <summary>The part of the frame to keep, or null for all of it (and for audio alone).</summary>
        public CropRect? Crop { get; init; }

        /// <summary>The A2 clips mixed over the clips' audio; empty when A2 has none or the preset drops audio.</summary>
        public IReadOnlyList<TrackItem> Track { get; init; } = [];

        public bool HasTrack => Track.Count > 0;

        /// <summary>The clips have sound of their own, or A2 adds some.</summary>
        public bool AnyAudio => Items.Any(i => i.Audio is not null) || HasTrack;

        /// <summary>
        /// Why the clips' audio can't be copied along with the video, or null when it can: every clip plays its own
        /// sound, in sync and at its own volume, with nothing on A2. This is the one place that decides it; every mode
        /// and every note asks here.
        /// </summary>
        public string? CopyBlocker => Blocker(offsets: true);

        /// <summary>
        /// Like <see cref="CopyBlocker"/>, for audio cut on its own (one clip's, then muxed or saved): a slipped clip
        /// can still be cut without re-encoding, so offsets don't block it.
        /// </summary>
        public string? CutBlocker => Blocker(offsets: false);

        private string? Blocker(bool offsets) =>
            Items.Any(i => !i.PlaysOwnAudio) ? "clips have replaced audio"
            : offsets && Items.Any(i => i.Clip.AudioOffset != TimeSpan.Zero) ? "clips have audio offsets"
            : Items.Any(i => !Gain.IsUnity(i.Clip.Volume)) ? "clips or A1 have their volume changed"
            : HasTrack ? "A2 is mixed in"
            : null;

        /// <summary>The format all audio is converted to before it's joined and mixed; null without audio.</summary>
        public (int Rate, string Layout)? AudioFormat =>
            ExportPlanner.AudioFormat([.. Items.Select(i => i.Audio), .. Track.Select(t => t.Heard.Stream)]);

        /// <summary>What the crop keeps of the frame, or null without one.</summary>
        public PixelCrop? CropPixels => Crop is null ? null : Frame.Pixels(Crop);

        /// <summary>The filters for the finished picture: the crop, then the preset's own -vf. Null when there are none.</summary>
        public string? VideoFilter => CropPixels is { } pixels
            ? Args.VideoFilter is { } preset ? $"{pixels.Filter},{preset}" : pixels.Filter
            : Args.VideoFilter;
    }

    private static Item Resolve(ProjectState state, IReadOnlyDictionary<string, MediaInfo> mediaById, Clip clip, PresetArguments args)
    {
        var source = state.Source(clip.SourceId)
            ?? throw new ExportPlanException("A clip refers to a source that is no longer in the project.");
        if (!mediaById.TryGetValue(source.Id, out var media))
            throw new ExportPlanException($"\"{source.DisplayName}\" is missing or hasn't been analyzed yet.");
        var video = media.Video ?? throw new ExportPlanException($"\"{source.DisplayName}\" has no video stream.");
        if (clip.ReplacedAudio is not { } replaced)
            return new Item(clip, source, media, video,
                !args.NoAudio && media.Audio(source.AudioStreamIndex) is { } own ? new HeardAudio(source, media, own) : null);
        var file = state.AudioFile(replaced.FileId)
            ?? throw new ExportPlanException("A clip plays an audio file that is no longer in the project.");
        if (!mediaById.TryGetValue(file.Id, out var fileMedia))
            throw new ExportPlanException($"\"{file.DisplayName}\" is missing or hasn't been analyzed yet.");
        var stream = fileMedia.Audio(file.AudioStreamIndex);
        if (stream is null && !args.NoAudio)
            throw new ExportPlanException($"\"{file.DisplayName}\" has no audio stream.");
        return new Item(clip, source, media, video, args.NoAudio ? null : new HeardAudio(file, fileMedia, stream!));
    }

    /// <summary>The A2 clips heard on the timeline, with their files; none when the preset drops audio.</summary>
    private static List<TrackItem> ResolveTrack(ProjectState state, IReadOnlyDictionary<string, MediaInfo> mediaById, PresetArguments args)
    {
        var track = new List<TrackItem>();
        if (args.NoAudio)
            return track;
        // What starts after the timeline ends isn't heard, so its file doesn't matter.
        foreach (var clip in state.AudioTrack.Where(c => c.Start < state.Timeline.Duration))
        {
            var file = state.AudioFile(clip.FileId)
                ?? throw new ExportPlanException("An A2 clip plays an audio file that is no longer in the project.");
            if (!mediaById.TryGetValue(file.Id, out var media))
                throw new ExportPlanException($"\"{file.DisplayName}\" is missing or hasn't been analyzed yet.");
            var stream = media.Audio(file.AudioStreamIndex)
                ?? throw new ExportPlanException($"\"{file.DisplayName}\" has no audio stream.");
            track.Add(new TrackItem(clip, new HeardAudio(file, media, stream)));
        }
        return track;
    }

    private static IEnumerable<string> TrackNotes(Context ctx)
    {
        if (ctx.HasTrack)
            yield return $"A2 is mixed in: {ctx.Track.Count} clip(s).";
        var left = ctx.Args.NoAudio ? 0 : ctx.Job.State.AudioTrack.Count - ctx.Track.Count;
        if (left > 0)
            yield return $"{left} A2 clip(s) start after the timeline ends and are left out.";
    }

    private static bool IsWholeFile(Item item) =>
        item.Clip.In <= Tolerance && item.Clip.Out >= item.Media.Duration - Tolerance;

    // ---- Passthrough -----------------------------------------------------------------------------------

    private static ExportPlan Passthrough(Context ctx)
    {
        var item = ctx.Items[0];
        var a = new List<string>(Prefix);
        if (ctx.Args.VideoCopy)
            a.AddRange(GeneratedTimes(item.Media));
        a.AddRange(["-i", item.Source.Path, "-map", $"0:{item.Video.Index}"]);
        if (item.Audio is not null)
            a.AddRange(["-map", $"0:{item.Audio.Index}"]);
        if (ctx.VideoFilter is { } videoFilter)
            a.AddRange(["-vf", videoFilter]);
        if (ctx.Args.AudioFilter is not null && item.Audio is not null)
            a.AddRange(["-af", ctx.Args.AudioFilter]);
        a.AddRange(ctx.Args.OutputTokens);
        a.AddRange(ContainerFlags(ctx, IsHevc(ctx.Args, item)));
        a.Add(ctx.Out);
        var note = ctx.Crop is null ? "Whole file, no edits: the preset runs unchanged." : "Whole file, cropped: the preset runs on it.";
        return new ExportPlan(ExportMode.Passthrough, [new ExportStep("Exporting", a, item.Media.Duration, true) { EncodesVideo = !ctx.Args.VideoCopy }], [], item.Media.Duration, [note]);
    }

    // ---- Encode ----------------------------------------------------------------------------------------

    private static ExportPlan Encode(Context ctx)
    {
        var notes = new List<string>();
        var inputs = new GraphInputs();
        var graph = new StringBuilder();
        var norm = VideoNormalization(ctx);
        var n = ctx.Items.Count;

        for (var i = 0; i < n; i++)
        {
            var item = ctx.Items[i];
            var (input, cut) = inputs.Read(item.Source.Path, item.Media, item.Clip.In, item.Clip.Duration);
            graph.Append($"[{input}:{item.Video.Index}]trim={TrimStart(cut)}duration={TimeFormat.Seconds(item.Clip.Duration)},setpts=PTS-STARTPTS{norm}[v{i}];");
        }

        if (ctx.AnyAudio)
            AppendAudio(graph, ctx, inputs);
        AppendConcat(graph, n, video: true, audio: ctx.AnyAudio, ctx.VideoFilter, ctx.Args.AudioFilter, track: ctx.HasTrack);

        var a = new List<string>(Prefix);
        a.AddRange(inputs.Arguments);
        a.AddRange(["-filter_complex", graph.ToString(), "-map", "[vout]"]);
        if (ctx.AnyAudio)
            a.AddRange(["-map", "[aout]"]);
        a.AddRange(AudioTokens(ctx, ctx.AnyAudio, notes, AudioReencodeReason(ctx, otherwise: "the edit has cuts")));
        a.AddRange(ContainerFlags(ctx, IsHevc(ctx.Args, ctx.Items[0])));
        a.Add(ctx.Out);

        if (norm.Length > 0)
            notes.Add($"Clips differ in size, frame rate or pixel format: all are converted to {ctx.Frame.Width}×{ctx.Frame.Height} like the first clip.");
        var duration = ctx.Items.Aggregate(TimeSpan.Zero, (s, it) => s + it.Clip.Duration);
        return new ExportPlan(ExportMode.Encode, [new ExportStep("Exporting", a, duration, true) { EncodesVideo = true }], [], duration, notes);
    }

    // ---- Single clip, lossless audio -------------------------------------------------------------------

    /// <summary>
    /// The container the audio is cut into: Matroska carries every codec. AAC goes into NUT instead, because since ffmpeg 9
    /// Matroska stores AAC's encoder delay (priming) as CodecDelay even for a cut from mid-file, and reading it back drops
    /// the first packet and plays the audio a packet early. NUT can't carry every codec (ALAC comes back as an unknown
    /// codec), so it's only for AAC.
    /// </summary>
    internal static (string Extension, string Format) AudioCutContainer(string codec) =>
        codec == "aac" ? ("nut", "nut") : ("mka", "matroska");

    private static ExportPlan? SingleClipAudioCopy(Context ctx)
    {
        var item = ctx.Items[0];
        var heard = item.Heard!;
        var clip = item.Clip;
        if (heard.Layout(clip) is not AudioLayout.Placed { Placement: { IsSilent: false } placement })
            return null;
        var (lead, readFrom, readLength, _) = placement;

        var preSeek = readFrom > AudioPreSeek ? readFrom - AudioPreSeek : TimeSpan.Zero;
        var (extension, format) = AudioCutContainer(heard.Stream.Codec);
        var tmp = Path.Combine(ctx.Job.WorkDirectory, "audio." + extension);

        var extract = new List<string>(Prefix)
        {
            "-ss", TimeFormat.Seconds(preSeek), "-i", heard.File.Path, "-map", $"0:{heard.Stream.Index}", "-c", "copy",
            "-ss", TimeFormat.Seconds(readFrom - preSeek), "-t", TimeFormat.Seconds(readLength), "-f", format, tmp,
        };

        var inputs = new GraphInputs();
        var (_, cut) = inputs.Read(item.Source.Path, item.Media, clip.In, clip.Duration);
        var mux = new List<string>(Prefix);
        mux.AddRange(inputs.Arguments);
        // The copied cut starts at the first whole packet at or after readFrom, and its timestamps say how far after
        // (up to a packet: 21 ms of AAC, 85 ms of ALAC). ffmpeg moves an input's start to zero, which would play the
        // audio that much early; "-seek_timestamp 1 -ss 0" keeps its timestamps as they are.
        mux.AddRange(["-seek_timestamp", "1", "-ss", "0"]);
        if (lead > TimeSpan.Zero)
            mux.AddRange(["-itsoffset", TimeFormat.Seconds(lead)]);
        mux.AddRange(["-i", tmp, "-map", $"0:{item.Video.Index}", "-map", "1:a:0"]);
        var notes = new List<string> { "Audio is copied without re-encoding (cut separately, then muxed)." };
        var videoFilters = new List<string>();
        if (cut is not null)
            videoFilters.Add($"trim={TrimStart(cut)}duration={TimeFormat.Seconds(clip.Duration)},setpts=PTS-STARTPTS");
        if (ctx.VideoFilter is { } videoFilter)
            videoFilters.Add(videoFilter);
        if (videoFilters.Count > 0)
            mux.AddRange(["-vf", string.Join(',', videoFilters)]);
        mux.AddRange(ctx.Args.OutputTokens);
        mux.AddRange(ContainerFlags(ctx, IsHevc(ctx.Args, item)));
        mux.AddRange(["-t", TimeFormat.Seconds(clip.Duration), ctx.Out]);

        return new ExportPlan(ExportMode.SingleClipAudioCopy,
            [new ExportStep("Cutting audio", extract, readLength, false), new ExportStep("Exporting", mux, clip.Duration, true) { EncodesVideo = true }],
            [], clip.Duration, notes);
    }

    // ---- Shared pieces ---------------------------------------------------------------------------------

    /// <summary>Input options for copying a video whose file doesn't say when its frames are shown.</summary>
    private static string[] GeneratedTimes(MediaInfo media) => media.LacksPresentationTimes ? ["-fflags", "+genpts"] : [];

    /// <summary>Why audio can't be copied: <see cref="Context.CopyBlocker"/>, else <paramref name="otherwise"/>.</summary>
    private static string AudioReencodeReason(Context ctx, string otherwise) => ctx.CopyBlocker ?? otherwise;

    /// <summary>Preset output options, with "-c:a copy" swapped for the fallback when audio is filtered.</summary>
    private static IReadOnlyList<string> AudioTokens(Context ctx, bool audioFiltered, List<string> notes, string reason)
    {
        if (!audioFiltered || !ctx.Args.AudioCopy)
            return ctx.Args.OutputTokens;
        notes.Add($"Audio is re-encoded with \"{ctx.Job.Preset.AudioFallbackArguments}\" because {reason} (stream copy isn't possible).");
        return ctx.Args.WithAudioCodecReplaced(ctx.Fallback);
    }

    /// <summary>Filters that make every clip match the first one, or "" when they already match.</summary>
    private static string VideoNormalization(Context ctx)
    {
        var items = ctx.Items;
        var r = items[0].Video;
        var rateDiffers = items.Any(i => !i.Video.FrameRate.Equivalent(r.FrameRate));
        var formatDiffers = items.Any(i => i.Video.PixelFormat != r.PixelFormat) && r.PixelFormat.Length > 0;
        var sb = new StringBuilder();
        if (rateDiffers)
            sb.Append(",fps=").Append(r.FrameRate.ToString());
        if (ctx.Frame.Normalized)
            sb.Append(',').Append(ctx.Frame.FitFilter);
        if (formatDiffers)
            sb.Append(",format=").Append(r.PixelFormat);
        return sb.ToString();
    }

    /// <summary>
    /// The format every clip's audio (and A2's) is converted to: the highest sample rate and the widest channel layout
    /// among them, so a low-rate or mono audio file never downgrades the others.
    /// </summary>
    private static (int Rate, string Layout)? AudioFormat(IEnumerable<AudioStreamInfo?> heard)
    {
        var streams = heard.OfType<AudioStreamInfo>().ToList();
        if (streams.Count == 0)
            return null;
        var widest = streams.MaxBy(a => a.Channels)!;
        return (streams.Max(a => a.SampleRate), widest.EffectiveLayout);
    }

    private static IEnumerable<string> ContainerFlags(Context ctx, bool hevc)
    {
        var ext = Path.GetExtension(ctx.Out).TrimStart('.').ToLowerInvariant();
        if (ext is not ("mp4" or "m4v" or "mov"))
            yield break;
        if (!ctx.Args.SetsMovFlags)
        {
            yield return "-movflags";
            yield return "+faststart";
        }
        if (hevc && !ctx.Args.SetsVideoTag)
        {
            yield return "-tag:v";
            yield return "hvc1";
        }
    }

    private static bool IsHevc(PresetArguments args, Item first) =>
        args.VideoCodec is { } codec
            ? codec == "copy" ? first.Video.Codec == "hevc" : codec.Contains("265") || codec.Contains("hevc")
            : false;
}
