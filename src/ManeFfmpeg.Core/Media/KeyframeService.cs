using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using CliWrap;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Media;

/// <summary>
/// Keyframe times (0-based) of a video stream, plus its reorder delay: how much earlier than its display
/// time a frame is decoded (B-frames). Stream-copy cuts need both.
/// </summary>
public sealed record KeyframeIndex(IReadOnlyList<TimeSpan> Times, TimeSpan ReorderDelay);

/// <summary>Keyframe (seek point) times of a file's video stream, from ffprobe packet flags. Cached per file version.</summary>
public sealed class KeyframeService(FfmpegTools tools)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<KeyframeIndex>>> _cache = new();

    /// <summary>The keyframes of <paramref name="path"/> as probed in <paramref name="media"/>, if already scanned.</summary>
    public KeyframeIndex? TryGet(string path, MediaInfo media) =>
        _cache.TryGetValue(Key(path, media), out var lazy) && lazy.Value.IsCompletedSuccessfully ? lazy.Value.Result : null;

    /// <summary>The file's keyframes, scanned once; a scan that failed is tried again the next time.</summary>
    /// <exception cref="FfprobeException">ffprobe couldn't read the file.</exception>
    public Task<KeyframeIndex> GetAsync(string path, MediaInfo media)
    {
        var key = Key(path, media);
        if (_cache.TryGetValue(key, out var kept) && (kept.Value.IsFaulted || kept.Value.IsCanceled))
            _cache.TryRemove(new(key, kept));
        return _cache.GetOrAdd(key, _ => new Lazy<Task<KeyframeIndex>>(() => ScanAsync(path, media))).Value;
    }

    // A file replaced in place gets a new stamp when probed again, so it is scanned again.
    private static string Key(string path, MediaInfo media) => $"{path}\n{media.Stamp}";

    private async Task<KeyframeIndex> ScanAsync(string path, MediaInfo media)
    {
        var video = media.Video ?? throw new InvalidOperationException("No video stream.");
        var result = new List<TimeSpan>();
        TimeSpan? delay = null;
        var errors = new StringBuilder();
        var run = await Cli.Wrap(tools.Ffprobe)
            .WithArguments(["-v", "error", "-select_streams", video.Index.ToString(CultureInfo.InvariantCulture),
                "-show_entries", "packet=pts_time,dts_time,flags", "-of", "csv=p=0", path])
            .WithStandardOutputPipe(PipeTarget.ToDelegate(line =>
            {
                // "pts_time,dts_time,flags"
                var parts = line.Split(',');
                if (parts.Length < 3 || !parts[2].Contains('K'))
                    return;
                var hasDts = double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var dts);
                var hasPts = double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts);
                // AVI only knows when a frame is decoded; that is also when ffmpeg shows it.
                if (!hasPts && hasDts)
                    (pts, hasPts) = (dts, true);
                if (!hasPts)
                    return;
                result.Add(TimeFormat.FromSeconds(pts) - media.StartTime);
                if (hasDts)
                {
                    var d = TimeFormat.FromSeconds(pts - dts);
                    if (d >= TimeSpan.Zero && (delay is null || d < delay))
                        delay = d;
                }
            }))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(errors))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync();
        if (run.ExitCode != 0)
            throw new FfprobeException($"Can't read the keyframes of {Path.GetFileName(path)}: " +
                (errors.Length > 0 ? errors.ToString().Trim() : $"ffprobe exited with code {run.ExitCode}."));
        result.Sort();
        if (result.Count == 0)
            result.Add(TimeSpan.Zero);
        return new KeyframeIndex(result, delay ?? TimeSpan.Zero);
    }
}
