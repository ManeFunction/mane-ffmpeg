using System.Globalization;
using CliWrap;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Media;

/// <summary>
/// A place in a source (0-based file time) where its audio timestamps and its samples disagree. A player or an export
/// that plays the samples back to back (mpv, ffmpeg's filters) drifts from the picture there, by <see cref="Drift"/>:
/// positive means more audio than time (packets squeezed together, such as a recorder re-sending the last second),
/// so the sound after it is heard later; negative means a gap in the timestamps, so it is heard earlier.
/// </summary>
public sealed record AudioBreak(TimeSpan Start, TimeSpan End, TimeSpan Drift)
{
    /// <summary>Extra audio was squeezed in (the sound after it lags the picture when played back to back).</summary>
    public bool IsOverlap => Drift > TimeSpan.Zero;

    /// <summary>"3.81 s of extra audio" or "a 0.33 s gap".</summary>
    public string Describe() => IsOverlap
        ? string.Create(CultureInfo.InvariantCulture, $"{Drift.TotalSeconds:0.##} s of extra audio")
        : string.Create(CultureInfo.InvariantCulture, $"a {-Drift.TotalSeconds:0.##} s gap");
}

/// <summary>
/// What a scan of one source found: timestamp breaks, and stretches the recorder wrote twice with ordinary timestamps
/// (<see cref="Replays"/>, which timestamps can't show). <see cref="Unchecked"/> says why the timestamps couldn't be
/// checked.
/// </summary>
public sealed record AudioBreakReport(IReadOnlyList<AudioBreak> Breaks, string? Unchecked = null)
{
    public static readonly AudioBreakReport None = new([]);

    public IReadOnlyList<ReplayEvent> Replays { get; init; } = [];

    /// <summary>How many places need repairing.</summary>
    public int Count => Breaks.Count + Replays.Count;
}

/// <summary>
/// Finds <see cref="AudioBreak"/>s in an audio stream's packet timestamps. Audio codecs with a fixed frame size (AAC,
/// MP3, AC-3…) put the same number of samples in every packet, so consecutive timestamps should be one frame apart;
/// the most common step is taken as the frame length. Steps that are off by more than <see cref="Tolerance"/> are
/// breaks, and breaks closer than <see cref="MergeGap"/> are one place (a recorder's burst of re-sent packets comes
/// in several groups), unless one of them is inside a replay.
/// <para>
/// Given the packets' hashes, it also finds replays (<see cref="AudioReplay"/>): runs of packets that are byte-for-byte
/// copies of packets shortly before them. An encoder never writes the same sound twice, except silence, so a run must
/// hold at least <see cref="MinReplayPackets"/> different packets.
/// </para>
/// </summary>
public sealed class AudioBreakDetector
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);
    public static readonly TimeSpan MergeGap = TimeSpan.FromSeconds(2);

    /// <summary>A place drifting less than this in total isn't reported.</summary>
    public static readonly TimeSpan MinDrift = TimeSpan.FromMilliseconds(10);

    /// <summary>At least this share of the steps must be one frame long, else the codec's packets vary and can't tell.</summary>
    private const double FixedShare = 0.9;

    /// <summary>A replay holds at least this many different packets (silence repeats one packet over and over).</summary>
    public const int MinReplayPackets = 10;

    /// <summary>A replay covers at least this much time; shorter runs of copies are bursts, which the timestamps show.</summary>
    public static readonly TimeSpan MinReplay = TimeSpan.FromMilliseconds(100);

    /// <summary>A copy is of a packet at most this long before it.</summary>
    public static readonly TimeSpan ReplayLookback = TimeSpan.FromSeconds(30);

    private readonly List<double> _pts = [];
    private readonly List<UInt128> _hashes = [];

    /// <summary>
    /// Takes the next packet's timestamp, in seconds, in the order the file stores them, and the hash of its data
    /// (give every packet one, or none).
    /// </summary>
    public void Add(double pts, UInt128? hash = null)
    {
        _pts.Add(pts);
        if (hash is { } h)
            _hashes.Add(h);
    }

    /// <param name="startTime">The container start time: breaks are reported in 0-based file time.</param>
    public AudioBreakReport Finish(TimeSpan startTime)
    {
        if (_pts.Count < 3)
            return AudioBreakReport.None;
        var steps = new double[_pts.Count - 1];
        for (var i = 0; i < steps.Length; i++)
            steps[i] = _pts[i + 1] - _pts[i];

        var replays = FindReplays();
        var found = replays.Select(r => new ReplayEvent(new AudioReplay(Time(r.Start), Time(r.End), Time(r.Source)))).ToList();
        var frame = MostCommon(steps);
        var tolerance = Tolerance.TotalSeconds;
        if (frame <= 0 || steps.Count(s => Math.Abs(s - frame) <= tolerance) < FixedShare * steps.Length)
            return new AudioBreakReport([], "its packets vary in length, so breaks can't be told from their timestamps") { Replays = found };

        // Which replay a time is in (-1: none), so breaks inside one aren't merged with breaks outside it.
        int ReplayAt(double t) => replays.FindIndex(r => t >= r.Start && t < r.End);
        var cluster = -1;

        var breaks = new List<AudioBreak>();
        double start = 0, end = 0, drift = 0;
        var open = false;
        for (var i = 0; i < steps.Length; i++)
        {
            var off = steps[i] - frame;
            if (Math.Abs(off) <= tolerance)
                continue;
            // Packet i's samples end at pts + frame; the next one starts at its own pts. Between the two is either a
            // gap or a stretch heard twice.
            var a = _pts[i] + frame;
            var b = _pts[i + 1];
            var (from, to) = a < b ? (a, b) : (b, a);
            if (open && (from - end > MergeGap.TotalSeconds || ReplayAt(from) != cluster))
            {
                Close();
                open = false;
            }
            if (!open)
            {
                (start, end, drift, open) = (from, to, 0, true);
                cluster = ReplayAt(from);
            }
            start = Math.Min(start, from);
            end = Math.Max(end, to);
            drift -= off;
        }
        if (open)
            Close();
        return new AudioBreakReport(breaks) { Replays = found };

        void Close()
        {
            if (Math.Abs(drift) >= MinDrift.TotalSeconds)
                breaks.Add(new AudioBreak(Time(start), Time(end), TimeFormat.FromSeconds(drift)));
        }

        TimeSpan Time(double seconds)
        {
            var t = TimeFormat.FromSeconds(seconds) - startTime;
            return t < TimeSpan.Zero ? TimeSpan.Zero : t;
        }
    }

    /// <summary>Runs of copied packets: where they start, where the first new packet after them starts, and where the
    /// first copied packet first was (seconds, file time).</summary>
    private List<(double Start, double End, double Source)> FindReplays()
    {
        var replays = new List<(double, double, double)>();
        if (_hashes.Count != _pts.Count)
            return replays;
        var last = new Dictionary<UInt128, int>();
        var distinct = new HashSet<UInt128>();
        int runStart = -1, runSource = -1;
        for (var i = 0; i < _pts.Count; i++)
        {
            var h = _hashes[i];
            var copy = last.TryGetValue(h, out var j) && i - j > 1 && _pts[i] - _pts[j] <= ReplayLookback.TotalSeconds;
            if (copy)
            {
                if (runStart < 0)
                {
                    (runStart, runSource) = (i, j);
                    distinct.Clear();
                }
                distinct.Add(h);
            }
            else if (runStart >= 0)
            {
                Close(i);
            }
            last[h] = i;
        }
        if (runStart >= 0)
            Close(_pts.Count);
        return replays;

        void Close(int next)
        {
            var end = next < _pts.Count ? _pts[next] : _pts[^1];
            if (distinct.Count >= MinReplayPackets && end - _pts[runStart] >= MinReplay.TotalSeconds)
                replays.Add((_pts[runStart], end, _pts[runSource]));
            runStart = -1;
        }
    }

    /// <summary>The most common step, to the microsecond (ffprobe's precision).</summary>
    private static double MostCommon(double[] steps) =>
        steps.GroupBy(s => Math.Round(s * 1e6)).MaxBy(g => g.Count())!.Key / 1e6;
}

/// <summary>
/// Reads an audio stream's packet timestamps and hashes with ffprobe and finds its <see cref="AudioBreak"/>s and
/// replays; for each replay it then looks for the replayed picture (<see cref="VideoReplayScanner"/>).
/// </summary>
/// <summary>
/// Audio break scans (<see cref="AudioBreakScanner"/>) of a file's audio streams, kept per file version and stream, so
/// repairing again is instant. Belongs to one set of tools: new tools start with none.
/// </summary>
public sealed class AudioBreakService(FfmpegTools tools)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AudioBreakReport> _cache = new();

    /// <summary>The stream's scan, if it was scanned already.</summary>
    public AudioBreakReport? TryGet(string path, MediaInfo media, AudioStreamInfo stream) =>
        _cache.TryGetValue(Key(path, media, stream), out var report) ? report : null;

    /// <summary>The stream's scan: the kept one, or a new one (<paramref name="progress"/> reports only a new one).</summary>
    /// <exception cref="InvalidOperationException">ffprobe failed; the message holds its error output.</exception>
    public async Task<AudioBreakReport> GetAsync(string path, MediaInfo media, AudioStreamInfo stream,
        IProgress<double>? progress, CancellationToken ct)
    {
        var key = Key(path, media, stream);
        if (_cache.TryGetValue(key, out var kept))
            return kept;
        var report = await new AudioBreakScanner(tools).ScanAsync(path, media, stream, progress, ct);
        _cache[key] = report;
        return report;
    }

    // A file replaced in place gets a new stamp when probed again, so it is scanned again.
    private static string Key(string path, MediaInfo media, AudioStreamInfo stream) => $"{path}\n{media.Stamp}\n{stream.Index}";
}

public sealed class AudioBreakScanner(FfmpegTools tools)
{
    /// <param name="progress">The fraction of the file read so far.</param>
    /// <exception cref="InvalidOperationException">ffprobe failed; the message holds its error output.</exception>
    public async Task<AudioBreakReport> ScanAsync(string path, MediaInfo media, AudioStreamInfo stream,
        IProgress<double>? progress, CancellationToken ct)
    {
        var detector = new AudioBreakDetector();
        var total = Math.Max(media.Duration.TotalSeconds, 1e-3);
        var start = media.StartTime.TotalSeconds;
        var reported = 0.0;
        var errors = new System.Text.StringBuilder();
        var result = await Cli.Wrap(tools.Ffprobe)
            .WithArguments(["-v", "error", "-select_streams", stream.Index.ToString(CultureInfo.InvariantCulture),
                "-show_entries", "packet=pts_time,data_hash", "-show_data_hash", "MD5", "-of", "csv=p=0", path])
            .WithStandardOutputPipe(PipeTarget.ToDelegate(line =>
            {
                // "pts_time,MD5:hex"; "N/A" for packets without a timestamp.
                var parts = line.Split(',');
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts))
                    return;
                var hash = parts.FirstOrDefault(p => p.StartsWith("MD5:", StringComparison.Ordinal)) is { } md5
                           && UInt128.TryParse(md5.AsSpan(4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h)
                    ? h
                    : (UInt128?)null;
                detector.Add(pts, hash);
                if (progress is not null && pts - start - reported >= 30)
                {
                    reported = pts - start;
                    progress.Report(Math.Clamp(reported / total, 0, 1));
                }
            }))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(errors))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(errors.Length > 0 ? errors.ToString().Trim() : $"ffprobe exited with code {result.ExitCode}.");
        var report = detector.Finish(media.StartTime);
        if (report.Replays.Count == 0 || media.Video is null)
            return report;
        var video = new VideoReplayScanner(tools);
        var replays = new List<ReplayEvent>();
        foreach (var replay in report.Replays)
            replays.Add(await video.FindAsync(path, media, replay.Audio, ct));
        return report with { Replays = replays };
    }
}
