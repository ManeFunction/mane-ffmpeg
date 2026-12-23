using System.Diagnostics;
using System.Globalization;
using System.Text;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Mpv;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>The filter graph every encoding plan shares: its inputs, the clips' audio and how they are joined.</summary>
public static partial class ExportPlanner
{
    /// <summary>
    /// The inputs of one ffmpeg run, in order: every reader of a file adds its own here, so nothing else has to know which
    /// number it gets.
    /// </summary>
    /// <param name="first">The first input's number, when the run has others before these.</param>
    /// <param name="options">Options for every input.</param>
    private sealed class GraphInputs(int first = 0, params string[] options)
    {
        private readonly List<string> _arguments = [];

        public IReadOnlyList<string> Arguments => _arguments;

        /// <summary>The number the next input gets.</summary>
        public int Next { get; private set; } = first;

        /// <summary>
        /// Adds an input reading [start, start+length) of a file. Where seeking is unreliable it seeks
        /// <see cref="PreRoll"/> early, and <c>Cut</c> says where in the read stretch the wanted part starts, to be trimmed
        /// exactly in the graph; null when the input reads just that part. Audio-only files are read from their start and
        /// trimmed in the graph: seeking in MP3 or ADTS lands on estimated timestamps, and decoding audio up to the cut is
        /// cheap.
        /// </summary>
        public (int Index, TimeSpan? Cut) Read(string path, MediaInfo media, TimeSpan start, TimeSpan length)
        {
            if (media.Video is null)
                return (Add(path, null, start + length), start > TimeSpan.Zero ? start : null);
            if (!media.HasUnreliableSeeking)
                return (Add(path, start, length), null);
            var seek = start > PreRoll ? start - PreRoll : TimeSpan.Zero;
            return (Add(path, seek, start - seek + length), start - seek);
        }

        private int Add(string path, TimeSpan? seek, TimeSpan length)
        {
            if (seek is { } from)
                _arguments.AddRange(["-ss", TimeFormat.Seconds(from)]);
            _arguments.AddRange(["-t", TimeFormat.Seconds(length), .. options, "-i", path]);
            return Next++;
        }
    }

    /// <summary>
    /// Appends every clip's audio (silence where a clip has none) at its volume as [aN], and A2 as [atrack], for
    /// <see cref="AppendConcat"/> to join.
    /// </summary>
    /// <param name="starts">Where each clip's video really starts in its file, when that isn't its in point (stream copy).</param>
    private static void AppendAudio(StringBuilder graph, Context ctx, GraphInputs inputs, IReadOnlyList<TimeSpan>? starts = null)
    {
        var format = ctx.AudioFormat!.Value;
        for (var i = 0; i < ctx.Items.Count; i++)
        {
            var item = ctx.Items[i];
            var start = starts?[i] ?? item.Clip.In;
            graph.Append(AudioChain(item, start, item.Clip.Out - start, format, inputs)).Append($"[a{i}];");
        }
        // A clip that starts at its keyframe, a little before its in point, has A2 under it start that much earlier too.
        var timeline = ctx.Job.State.Timeline;
        var bounds = timeline.Bounds;
        IReadOnlyList<(TimeSpan, TimeSpan)> ranges = starts is null
            ? [(TimeSpan.Zero, timeline.Duration)]
            : [.. ctx.Items.Select((item, i) => (bounds[i] - (item.Clip.In - starts[i]), bounds[i + 1]))];
        AppendTrack(graph, ctx, ranges, format, inputs);
    }

    /// <summary>
    /// Audio for one clip: the slipped range of the heard file, padded with silence where it runs past the file
    /// (or looped, for replaced audio that loops), and trimmed to exactly <paramref name="length"/> so clips never
    /// drift. Adds an input when audio is read.
    /// </summary>
    private static string AudioChain(Item item, TimeSpan videoStart, TimeSpan length, (int Rate, string Layout) format, GraphInputs inputs)
    {
        var chain = HeardChain(item, videoStart, length, format, inputs);
        return item.Heard is null || Gain.IsUnity(item.Clip.Volume) ? chain : chain + VolumeFilter(item.Clip.Volume);
    }

    private static string HeardChain(Item item, TimeSpan videoStart, TimeSpan length, (int Rate, string Layout) format, GraphInputs inputs)
    {
        var fmt = $"aformat=sample_rates={format.Rate}:channel_layouts={format.Layout}";
        var len = TimeFormat.Seconds(length);
        if (item.Heard is not { } heard)
            return $"anullsrc=r={format.Rate}:cl={format.Layout},atrim=duration={len},asetpts=N/SR/TB";

        var layout = heard.Layout(item.Clip, videoStart, length);
        if (layout is AudioLayout.Looped { Loop: { Wraps: true } loop })
        {
            var pieces = loop.Pieces().ToList();
            return pieces.Count <= MaxLoopPieces || Samples(loop.Period, format.Rate) > int.MaxValue
                ? LoopByPieces(heard, pieces, fmt, format.Rate, inputs)
                : LoopByRepeating(heard, loop, length, fmt, format.Rate, inputs);
        }

        // Looped audio that doesn't wrap is one plain read inside some repetition of the file.
        var placement = layout switch
        {
            AudioLayout.Looped repeated => repeated.Loop.AsPlacement(),
            AudioLayout.Placed placed => placed.Placement,
            _ => throw new UnreachableException(),
        };
        if (placement.IsSilent)
            return $"anullsrc=r={format.Rate}:cl={format.Layout},atrim=duration={len},asetpts=N/SR/TB";

        var chain = new StringBuilder(ReadAudio(heard, placement.ReadFrom, placement.ReadLength, fmt, inputs));
        if (placement.Lead > TimeSpan.Zero)
        {
            var samples = Samples(placement.Lead, format.Rate);
            chain.Append(CultureInfo.InvariantCulture, $",adelay=delays={samples}S:all=1");
        }
        chain.Append($",apad=whole_dur={len},atrim=duration={len},asetpts=N/SR/TB");
        return chain.ToString();
    }

    /// <summary>
    /// Looped audio that repeats at most this many times is read piece by piece; shorter files that repeat more often
    /// are repeated in the graph, which holds one whole file of decoded audio in memory.
    /// </summary>
    private const int MaxLoopPieces = 16;

    /// <summary>
    /// Each piece of the loop read on its own and cut to the samples between its start and end in the stretch, then
    /// joined: sample-exact seams that never drift, and memory that doesn't grow with the file's length.
    /// </summary>
    private static string LoopByPieces(HeardAudio heard, List<(TimeSpan ReadFrom, TimeSpan Length)> pieces, string fmt, int rate, GraphInputs inputs)
    {
        var graph = new StringBuilder();
        var labels = new StringBuilder();
        var at = TimeSpan.Zero;
        foreach (var (readFrom, length) in pieces)
        {
            var samples = Samples(at + length, rate) - Samples(at, rate);
            at += length;
            var label = $"[lp{inputs.Next}]";
            graph.Append(ReadAudio(heard, readFrom, length, fmt, inputs))
                .Append(CultureInfo.InvariantCulture, $",apad=whole_len={samples},atrim=end_sample={samples}{label};");
            labels.Append(label);
        }
        return graph.Append(labels).Append($"concat=n={pieces.Count}:v=0:a=1,asetpts=N/SR/TB").ToString();
    }

    /// <summary>One whole period of the file, padded or cut to exactly that many samples, repeated sample-exactly.</summary>
    private static string LoopByRepeating(HeardAudio heard, AudioLoop loop, TimeSpan length, string fmt, int rate, GraphInputs inputs)
    {
        var period = Samples(loop.Period, rate);
        var phase = Samples(loop.Phase, rate);
        var looped = new StringBuilder(ReadAudio(heard, TimeSpan.Zero, loop.Period, fmt, inputs));
        looped.Append(CultureInfo.InvariantCulture,
            $",apad=whole_dur={TimeFormat.Seconds(loop.Period)},atrim=end_sample={period},aloop=loop=-1:size={period}");
        looped.Append(CultureInfo.InvariantCulture,
            $",atrim=start_sample={phase}:end_sample={phase + Samples(length, rate)},asetpts=N/SR/TB");
        return looped.ToString();
    }

    private static long Samples(TimeSpan time, int rate) => (long)Math.Round(time.TotalSeconds * rate);

    /// <summary>
    /// Adds an input reading [start, start+length) of a heard file and returns the start of its chain, up to and with
    /// <paramref name="fmt"/>. The samples are laid out by their timestamps: sound that starts after the video, or goes on
    /// after a gap, stays where it is instead of moving up.
    /// </summary>
    private static string ReadAudio(HeardAudio heard, TimeSpan start, TimeSpan length, string fmt, GraphInputs inputs)
    {
        var (input, cutAt) = inputs.Read(heard.File.Path, heard.Info, start, length);
        var trim = cutAt is { } cut
            ? $"atrim={TrimStart(cut)}duration={TimeFormat.Seconds(length)},asetpts=PTS-{TimeFormat.Seconds(cut)}/TB,"
            : "";
        return $"[{input}:{heard.Stream.Index}]{trim}aresample=async=1:first_pts=0,{fmt}";
    }

    /// <summary>"start=…:" for a trim filter, or "" without a cut.</summary>
    private static string TrimStart(TimeSpan? cut) => cut is { } start ? $"start={TimeFormat.Seconds(start)}:" : "";

    /// <summary>
    /// Joins the clips' [vN] and [aN], mixes [atrack] (the A2 track) into the joined audio when <paramref name="track"/> is
    /// set, then runs <paramref name="videoFilter"/> and <paramref name="audioFilter"/> on the result.
    /// </summary>
    private static void AppendConcat(StringBuilder graph, int n, bool video, bool audio, string? videoFilter, string? audioFilter,
        string audioOut = "aout", bool track = false)
    {
        for (var i = 0; i < n; i++)
        {
            if (video)
                graph.Append($"[v{i}]");
            if (audio)
                graph.Append($"[a{i}]");
        }
        var vLabel = videoFilter is null ? "vout" : "vcat";
        var aLabel = audioFilter is null ? audioOut : "acat";
        graph.Append($"concat=n={n}:v={(video ? 1 : 0)}:a={(audio ? 1 : 0)}");
        if (video)
            graph.Append($"[{vLabel}]");
        if (audio)
            graph.Append(track ? "[amain]" : $"[{aLabel}]");
        if (audio && track)
            graph.Append(';').Append(TimelineMix.Mix("amain", "atrack", aLabel));
        if (video && videoFilter is not null)
            graph.Append($";[vcat]{videoFilter}[vout]");
        if (audio && audioFilter is not null)
            graph.Append($";[acat]{audioFilter}[{audioOut}]");
    }
}
