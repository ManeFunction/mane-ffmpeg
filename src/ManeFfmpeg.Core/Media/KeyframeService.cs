using System.Globalization;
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
    private readonly FileCache<KeyframeIndex> _cache = new();

    /// <summary>The keyframes of <paramref name="path"/> as probed in <paramref name="media"/>, if already scanned.</summary>
    public KeyframeIndex? TryGet(string path, MediaInfo media) => _cache.TryGet(Key(path, media));

    /// <summary>The file's keyframes, scanned once; a scan that failed is tried again the next time.</summary>
    /// <exception cref="ToolException">ffprobe couldn't read the file.</exception>
    public Task<KeyframeIndex> GetAsync(string path, MediaInfo media) => _cache.GetAsync(Key(path, media), () => ScanAsync(path, media));

    private static string Key(string path, MediaInfo media) => FileCache<KeyframeIndex>.Key(path, media, media.Video?.Index ?? -1);

    private async Task<KeyframeIndex> ScanAsync(string path, MediaInfo media)
    {
        var video = media.Video ?? throw new InvalidOperationException("No video stream.");
        var result = new List<TimeSpan>();
        TimeSpan? delay = null;
        try
        {
            await ToolRun.ReadAsync(tools.Ffprobe, ["-v", "error", "-select_streams", video.Index.ToString(CultureInfo.InvariantCulture),
                "-show_entries", "packet=pts_time,dts_time,flags", "-of", "csv=p=0", path], PipeTarget.ToDelegate(line =>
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
            }));
        }
        catch (ToolException ex)
        {
            throw new ToolException($"Can't read the keyframes of {Path.GetFileName(path)}: {ex.Message}");
        }
        result.Sort();
        if (result.Count == 0)
            result.Add(TimeSpan.Zero);
        return new KeyframeIndex(result, delay ?? TimeSpan.Zero);
    }
}
