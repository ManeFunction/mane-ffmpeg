using System.Globalization;
using CliWrap;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Media;

/// <summary>
/// Audio a recorder wrote twice with ordinary timestamps (0-based file time): the packets from <see cref="Start"/> to
/// <see cref="End"/> are copies of the ones from <see cref="SourceStart"/> on. The sound after it goes on where the
/// copied stretch ended, so from <see cref="End"/> on it is <see cref="Length"/> later than its timestamps say.
/// </summary>
public sealed record AudioReplay(TimeSpan Start, TimeSpan End, TimeSpan SourceStart)
{
    public TimeSpan Length => End - Start;
}

/// <summary>
/// One recorder hiccup: the audio it replayed, and the picture it replayed with it, from <see cref="VideoStart"/> to
/// <see cref="VideoEnd"/> (empty, both at the audio replay's start, when the picture went on undisturbed). Each stream
/// goes on where it left off, so after the hiccup the sound is <see cref="Slip"/> off: negative means it plays late
/// and must come from later in the file.
/// </summary>
public sealed record ReplayEvent(AudioReplay Audio, TimeSpan VideoStart, TimeSpan VideoEnd)
{
    public ReplayEvent(AudioReplay audio) : this(audio, audio.Start, audio.Start) { }

    public bool HasVideo => VideoEnd > VideoStart;

    public TimeSpan VideoLength => VideoEnd - VideoStart;

    /// <summary>The audio offset that puts the sound after the hiccup back in sync.</summary>
    public TimeSpan Slip => VideoLength - Audio.Length;

    /// <summary>"1.17 s of picture and 1.56 s of sound repeated".</summary>
    public string Describe() => HasVideo
        ? string.Create(CultureInfo.InvariantCulture, $"{VideoLength.TotalSeconds:0.##} s of picture and {Audio.Length.TotalSeconds:0.##} s of sound repeated")
        : string.Create(CultureInfo.InvariantCulture, $"{Audio.Length.TotalSeconds:0.##} s of sound repeated");
}

/// <summary>
/// Finds the picture a recorder replayed along with its sound, in small gray frames decoded around an audio replay.
/// A replay starts with a jump (a frame far from the one before it) to a frame that is almost the same as one shown
/// shortly before; from there each frame is a copy of a frame at or after the one the previous copy matched (the
/// replay may run faster than real time), until a frame matches nothing clearly better than the copies did. The
/// copies are re-encoded, so they are only nearly equal to the originals.
/// </summary>
public static class VideoReplayDetector
{
    /// <summary>How far from the audio replay's start the picture replay may start.</summary>
    public static readonly TimeSpan StartWindow = TimeSpan.FromSeconds(1);

    /// <summary>How long before itself a copy's original may be.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromSeconds(6);

    /// <summary>The original of a copy is at least this long before it (closer frames are just the next moment).</summary>
    public static readonly TimeSpan MinDistance = TimeSpan.FromMilliseconds(200);

    /// <summary>The start of the replayed picture and the first frame after it, or null when there's no replay.</summary>
    /// <param name="times">Each frame's time (0-based file time), in order.</param>
    /// <param name="frames">The frames: the same number of gray bytes each.</param>
    public static (TimeSpan Start, TimeSpan End)? Find(IReadOnlyList<TimeSpan> times, IReadOnlyList<byte[]> frames, AudioReplay near)
    {
        var n = Math.Min(times.Count, frames.Count);
        if (n < 10)
            return null;
        var step = new double[n];
        for (var i = 1; i < n; i++)
            step[i] = Distance(frames[i], frames[i - 1]);
        var typical = Median(step.Skip(1));

        // The start: a jump to a near copy of an earlier frame.
        int start = -1, origin = -1;
        var bestScore = double.MaxValue;
        for (var i = 1; i < n; i++)
        {
            if ((times[i] - near.Start).Duration() > StartWindow || step[i] < 3 * typical || step[i] <= 0)
                continue;
            var (j, e) = Closest(i, 0, i - 1, j => times[i] - times[j] >= MinDistance && times[i] - times[j] <= Lookback);
            if (j < 0 || e > 0.3 * step[i])
                continue;
            // The clearest jump wins; on a tie, the one nearest the sound's replay.
            var score = e / step[i];
            if (score < bestScore || (score == bestScore && (times[i] - near.Start).Duration() < (times[start] - near.Start).Duration()))
                (bestScore, start, origin) = (score, i, j);
        }
        if (start < 0)
            return null;

        // The copies: each matches an original at or a little after the previous one's, never past the frame before
        // the replay.
        var errors = new List<double> { Distance(frames[start], frames[origin]) };
        var previous = origin;
        var k = start + 1;
        for (; k < n && k - start <= 3 * (start - origin) + 3; k++)
        {
            var (j, e) = Closest(k, previous, Math.Min(previous + 4, start - 1), _ => true);
            if (j < 0 || e > 2 * Median(errors))
                break;
            errors.Add(e);
            previous = j;
        }
        if (k >= n || errors.Count < 3)
            return null;
        return (times[start], times[k]);

        (int Index, double Error) Closest(int i, int from, int to, Func<int, bool> allowed)
        {
            var (best, error) = (-1, double.MaxValue);
            for (var j = Math.Max(0, from); j <= to; j++)
            {
                if (!allowed(j))
                    continue;
                var e = Distance(frames[i], frames[j]);
                if (e < error)
                    (best, error) = (j, e);
            }
            return (best, error);
        }
    }

    private static double Distance(byte[] a, byte[] b)
    {
        long sum = 0;
        var length = Math.Min(a.Length, b.Length);
        for (var i = 0; i < length; i++)
            sum += Math.Abs(a[i] - b[i]);
        return length == 0 ? 0 : (double)sum / length;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }
}

/// <summary>Decodes the picture around an audio replay into small gray frames and looks for the replayed picture.</summary>
public sealed class VideoReplayScanner(FfmpegTools tools)
{
    public const int Width = 128;
    public const int Height = 72;

    /// <summary>How much picture before and after the audio replay is decoded.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(2);

    /// <exception cref="InvalidOperationException">ffmpeg failed; the message holds its error output.</exception>
    public async Task<ReplayEvent> FindAsync(string path, MediaInfo media, AudioReplay replay, CancellationToken ct)
    {
        if (media.Video is not { } video)
            return new ReplayEvent(replay);
        var from = replay.Start - Margin - VideoReplayDetector.Lookback;
        if (from < TimeSpan.Zero)
            from = TimeSpan.Zero;
        var length = replay.End + Margin - from;
        var pixels = new MemoryStream();
        var times = new List<TimeSpan>();
        var errors = new System.Text.StringBuilder();
        var result = await Cli.Wrap(tools.Ffmpeg)
            .WithArguments(["-hide_banner", "-nostdin", "-nostats", "-v", "info",
                "-ss", TimeFormat.Seconds(from), "-i", path, "-t", TimeFormat.Seconds(length),
                "-map", $"0:{video.Index}", "-an", "-sn", "-dn",
                "-vf", $"scale={Width}:{Height}:flags=area,format=gray,showinfo", "-fps_mode", "passthrough",
                "-f", "rawvideo", "pipe:1"])
            .WithStandardOutputPipe(PipeTarget.ToStream(pixels))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
            {
                // showinfo: "... n:  12 pts: 6144 pts_time:0.4 ..." (times from the seek point)
                var at = line.IndexOf(" pts_time:", StringComparison.Ordinal);
                if (at < 0)
                {
                    if (line.Contains("rror", StringComparison.Ordinal))
                        errors.AppendLine(line);
                    return;
                }
                var text = line[(at + 10)..].TrimStart();
                var end = text.IndexOf(' ');
                if (double.TryParse(end < 0 ? text : text[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                    times.Add(from + TimeFormat.FromSeconds(t));
            }))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(errors.Length > 0 ? errors.ToString().Trim() : $"ffmpeg exited with code {result.ExitCode}.");

        var bytes = pixels.ToArray();
        var size = Width * Height;
        var frames = new List<byte[]>();
        for (var offset = 0; offset + size <= bytes.Length; offset += size)
            frames.Add(bytes[offset..(offset + size)]);
        return VideoReplayDetector.Find(times, frames, replay) is { } found
            ? new ReplayEvent(replay, found.Start, found.End)
            : new ReplayEvent(replay);
    }
}
