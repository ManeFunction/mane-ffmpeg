using System.Collections.Concurrent;
using System.Globalization;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>One choice of a picture format's quality: the encoder options it adds ("-q:v 2").</summary>
public sealed record ImageQuality(string Label, IReadOnlyList<string> Arguments);

/// <summary>
/// A picture file type frames can be saved as: its encoder, extension and qualities (quality levels, bit depths or
/// compression, as <see cref="QualityName"/> says).
/// </summary>
/// <param name="EvenSize">The encoder only takes even widths and heights (4:2:0 chroma): a pixel is cut off an odd edge.</param>
public sealed record ImageFormat(
    string Id,
    string Name,
    string Extension,
    string Encoder,
    bool Lossless,
    string QualityName,
    IReadOnlyList<ImageQuality> Qualities,
    int DefaultQuality,
    bool EvenSize = false)
{
    public string DisplayName => $"{Name} (.{Extension})";
}

/// <summary>A picture size: the original frame, a fraction of it, or at most a width (never enlarged).</summary>
/// <param name="Filter">The scale filter; null keeps the size.</param>
public sealed record FrameSize(string Id, string Label, string? Filter);

/// <summary>How Export frames writes pictures: format, quality, size, whether the project's crop applies, where to.</summary>
public sealed record FrameExportOptions(ImageFormat Format, ImageQuality Quality, FrameSize Size, bool Crop, string OutputFolder);

/// <summary>
/// One marked frame to save: its video's file and video stream, the frame's start time (0-based), the frame length
/// (zero: unknown) and what the picture needs to look as the preview shows it.
/// </summary>
/// <param name="Name">The video's name, which the picture is named after.</param>
/// <param name="UnreliableSeeking">The container seeks imprecisely (<see cref="MediaInfo.HasUnreliableSeeking"/>).</param>
/// <param name="VideoStart">Where the video stream starts in the file (<see cref="VideoStreamInfo.StartOffset"/>).</param>
public sealed record FrameExportItem(
    string Id,
    string Path,
    string Name,
    int StreamIndex,
    TimeSpan Time,
    TimeSpan FrameDuration,
    Rational SampleAspectRatio,
    bool UnreliableSeeking,
    TimeSpan VideoStart = default);

public enum FrameExportState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>Where one frame is: its state, its picture and a failure's reason.</summary>
public sealed record FrameExportUpdate(string Id, FrameExportState State, string? Output, string? Message);

/// <summary>The pictures saved, and why each failed one failed ("name at time: reason").</summary>
public sealed record FrameExportReport(IReadOnlyList<string> Outputs, IReadOnlyList<string> Failures, int Cancelled, TimeSpan Elapsed);

/// <summary>Export frames: marked video frames written as pictures, each with its own ffmpeg run, a few at once.</summary>
public static class FrameExport
{
    /// <summary>How many frames are saved at once: seeking decodes from a keyframe, which is mostly one core's work.</summary>
    public static int Parallel { get; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>Seeking a container that seeks imprecisely starts this much early; the exact frame is picked after.</summary>
    internal static readonly TimeSpan PreRoll = TimeSpan.FromSeconds(10);

    private static ImageQuality Q(string label, params string[] arguments) => new(label, arguments);

    /// <summary>Every format offered, the common ones first; WebP and JPEG XL, which many ffmpeg builds can't write, last.</summary>
    public static IReadOnlyList<ImageFormat> Formats { get; } =
    [
        new("png", "PNG", "png", "png", true, "Bit depth",
            [Q("8-bit", "-pix_fmt", "rgb24"), Q("16-bit", "-pix_fmt", "rgb48be")], 0),
        new("jpeg", "JPEG", "jpg", "mjpeg", false, "Quality",
        [
            Q("Best", "-q:v", "1", "-qmin", "1"), Q("High", "-q:v", "2"), Q("Good", "-q:v", "4"), Q("Medium", "-q:v", "7"),
            Q("Small", "-q:v", "12"),
        ], 1),
        new("avif", "AVIF", "avif", "libsvtav1", false, "Quality",
        [
            Q("Best (CRF 10)", "-crf", "10", "-preset", "6", "-pix_fmt", "yuv420p"),
            Q("High (CRF 20)", "-crf", "20", "-preset", "6", "-pix_fmt", "yuv420p"),
            Q("Good (CRF 28)", "-crf", "28", "-preset", "6", "-pix_fmt", "yuv420p"),
            Q("Small (CRF 38)", "-crf", "38", "-preset", "6", "-pix_fmt", "yuv420p"),
        ], 1, EvenSize: true),
        new("tiff", "TIFF", "tiff", "tiff", true, "Compression",
        [
            Q("LZW", "-compression_algo", "lzw"), Q("Deflate", "-compression_algo", "deflate"),
            Q("PackBits", "-compression_algo", "packbits"), Q("None", "-compression_algo", "raw"),
        ], 0),
        new("bmp", "BMP", "bmp", "bmp", true, "Compression", [Q("None")], 0),
        new("webp", "WebP", "webp", "libwebp", false, "Quality",
        [
            Q("Lossless", "-lossless", "1"), Q("95", "-quality", "95"), Q("90", "-quality", "90"), Q("80", "-quality", "80"),
            Q("70", "-quality", "70"), Q("50", "-quality", "50"),
        ], 2),
        new("jxl", "JPEG XL", "jxl", "libjxl", false, "Quality",
        [
            Q("Lossless", "-distance", "0"), Q("Visually lossless", "-distance", "1"), Q("High", "-distance", "2"),
            Q("Good", "-distance", "3"),
        ], 1),
    ];

    /// <summary>The sizes offered: the frame as it is, a half or a quarter of it, or at most a width.</summary>
    public static IReadOnlyList<FrameSize> Sizes { get; } =
    [
        new("original", "Original size", null),
        new("half", "Half (50 %)", "scale=trunc(iw/4)*2:-2:flags=lanczos"),
        new("quarter", "Quarter (25 %)", "scale=trunc(iw/8)*2:-2:flags=lanczos"),
        .. new[] { 3840, 2560, 1920, 1280, 640 }.Select(w =>
            new FrameSize($"w{w}", $"At most {w} px wide", $"scale='min(iw,{w})':-2:flags=lanczos")),
    ];

    public static ImageFormat? Find(string? id) => Formats.FirstOrDefault(f => f.Id == id);

    /// <summary>
    /// The options a saved choice stands for (a quality or size that's gone becomes the default); null before the first
    /// save, when its format is gone or it has no folder.
    /// </summary>
    public static FrameExportOptions? FromChoice(FrameExportChoice? choice)
    {
        if (choice is null || Find(choice.FormatId) is not { } format || OutputNaming.FullFolderPath(choice.OutputFolder) is not { } folder)
            return null;
        var quality = format.Qualities.FirstOrDefault(q => q.Label == choice.Quality) ?? format.Qualities[format.DefaultQuality];
        var size = Sizes.FirstOrDefault(s => s.Id == choice.SizeId) ?? Sizes[0];
        return new FrameExportOptions(format, quality, size, choice.Crop, folder);
    }

    /// <summary>The options as they are saved, for the next save to start from.</summary>
    public static FrameExportChoice ToChoice(FrameExportOptions options) => new()
    {
        FormatId = options.Format.Id,
        Quality = options.Quality.Label,
        SizeId = options.Size.Id,
        Crop = options.Crop,
        OutputFolder = options.OutputFolder,
    };

    /// <summary>
    /// The filters making the picture look as the preview shows the frame (square pixels), cropped like the export
    /// when <paramref name="crop"/> is given, then resized; null when none is needed. Rotation is applied by ffmpeg.
    /// </summary>
    public static string? Filters(FrameExportItem item, FrameExportOptions options, CropRect? crop)
    {
        var filters = new List<string>();
        var sar = item.SampleAspectRatio;
        if (sar.IsValid && sar.Num != sar.Den)
            filters.Add("scale=trunc(iw*sar/2)*2:ih,setsar=1");
        if (options.Crop && crop is not null)
            filters.Add(string.Create(CultureInfo.InvariantCulture,
                $"crop=trunc(iw*{crop.Width:0.######}):trunc(ih*{crop.Height:0.######}):trunc(iw*{crop.X:0.######}):trunc(ih*{crop.Y:0.######})"));
        if (options.Size.Filter is { } scale)
            filters.Add(scale);
        if (options.Format.EvenSize)
            filters.Add("crop=trunc(iw/2)*2:trunc(ih/2)*2");
        return filters.Count == 0 ? null : string.Join(',', filters);
    }

    /// <summary>
    /// The ffmpeg arguments writing <paramref name="item"/>'s frame to <paramref name="output"/>. The seek lands a
    /// quarter frame before the frame's start, so a timestamp rounded a hair late still keeps that frame and never
    /// the one before it.
    /// </summary>
    public static IReadOnlyList<string> Arguments(FrameExportItem item, FrameExportOptions options, CropRect? crop, string output) =>
        Arguments(item, options, crop, output, PreRoll);

    /// <param name="preRoll">How early an imprecise container is seeked (shorter in tests, to cover both ways).</param>
    internal static IReadOnlyList<string> Arguments(FrameExportItem item, FrameExportOptions options, CropRect? crop, string output,
        TimeSpan preRoll)
    {
        var at = item.Time - item.FrameDuration / 4;
        if (at < TimeSpan.Zero)
            at = TimeSpan.Zero;
        var a = new List<string>(ExportPlanner.Prefix);
        if (item.UnreliableSeeking)
        {
            // The output -ss picks the frame after decoding. With only the video mapped, ffmpeg counts it from the
            // container's start after an input seek, but from the video stream's own start without one (checked with
            // ffmpeg 9 on MPEG-TS whose video starts 21 ms after its audio: counting from the container saved the next
            // frame).
            var seek = at > preRoll ? at - preRoll : TimeSpan.Zero;
            if (seek > TimeSpan.Zero)
            {
                a.AddRange(["-ss", TimeFormat.Seconds(seek), "-i", item.Path, "-ss", TimeFormat.Seconds(at - seek)]);
            }
            else
            {
                var own = at - item.VideoStart;
                a.AddRange(["-i", item.Path, "-ss", TimeFormat.Seconds(own < TimeSpan.Zero ? TimeSpan.Zero : own)]);
            }
        }
        else
        {
            a.AddRange(["-ss", TimeFormat.Seconds(at), "-i", item.Path]);
        }
        a.AddRange(["-map", $"0:{item.StreamIndex}", "-frames:v", "1", "-map_metadata", "-1"]);
        if (Filters(item, options, crop) is { } filters)
            a.AddRange(["-vf", filters]);
        a.AddRange(["-c:v", options.Format.Encoder]);
        a.AddRange(options.Quality.Arguments);
        // One picture, not a numbered sequence.
        a.AddRange(["-update", "1", output]);
        return a;
    }

    /// <summary>
    /// Where the frame is saved: the options' folder, named after the video and the frame's time in it
    /// ("holiday_00-01-23.456.png"), never an existing file ("-2", "-3"… are added).
    /// </summary>
    public static string OutputPathFor(FrameExportItem item, FrameExportOptions options) =>
        OutputNaming.FreePath(options.OutputFolder, $"{item.Name}_{Stamp(item.Time)}", options.Format.Extension);

    /// <summary>A frame's time for a file name: "00-01-23.456".</summary>
    public static string Stamp(TimeSpan time) => string.Create(CultureInfo.InvariantCulture,
        $"{(int)time.TotalHours:00}-{time.Minutes:00}-{time.Seconds:00}.{time.Milliseconds:000}");

    /// <summary>
    /// Saves the frames, <see cref="Parallel"/> at a time, in <paramref name="session"/> (which pauses or cancels them
    /// all). A frame that fails doesn't stop the others.
    /// </summary>
    public static async Task<FrameExportReport> SaveAsync(IReadOnlyList<FrameExportItem> items, FrameExportOptions options, CropRect? crop,
        FfmpegTools tools, ExportSession session, IProgress<FrameExportUpdate>? progress)
    {
        var started = DateTime.UtcNow;
        var outputs = new ConcurrentBag<(int Index, string Path)>();
        var failures = new ConcurrentBag<(int Index, string Message)>();
        var cancelled = 0;

        try
        {
            Directory.CreateDirectory(options.OutputFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var item in items)
                progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Failed, null, ex.Message));
            return new FrameExportReport([], [ex.Message], 0, TimeSpan.Zero);
        }

        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Parallel };
        try
        {
            await System.Threading.Tasks.Parallel.ForEachAsync(items.Select((item, index) => (item, index)), parallel, async (entry, _) =>
            {
                var (item, index) = entry;
                var name = $"{item.Name} at {TimeFormat.Display(item.Time)}";
                if (session.IsCancelled)
                {
                    Interlocked.Increment(ref cancelled);
                    progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Cancelled, null, null));
                    return;
                }
                string output;
                try
                {
                    // Two frames that get one name (the same millisecond of two videos named alike) never share a file.
                    output = OutputNaming.Claim(() => OutputPathFor(item, options));
                }
                catch (ExportPlanException ex)
                {
                    failures.Add((index, $"{name}: {ex.Message}"));
                    progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Failed, null, ex.Message));
                    return;
                }

                progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Running, output, null));
                var length = item.FrameDuration > TimeSpan.Zero ? item.FrameDuration : TimeSpan.FromMilliseconds(40);
                var plan = new ExportPlan(ExportMode.Frame,
                    [new ExportStep("Saving frame", Arguments(item, options, crop, output), length, true)], [], length, [])
                {
                    OutputPath = output,
                    WorkDirectory = ExportSession.NewWorkDirectory("save-frames"),
                };
                ExportResult result;
                try
                {
                    result = await session.RunAsync(tools, plan, null);
                }
                catch (ObjectDisposedException)
                {
                    result = new ExportResult(ExportOutcome.Cancelled, "Cancelled", TimeSpan.Zero);
                }
                // ffmpeg ends without an error when the seek lands past the last frame; it just writes nothing.
                if (result.Outcome == ExportOutcome.Succeeded && !HasPicture(output))
                    result = new ExportResult(ExportOutcome.Failed, "ffmpeg found no frame there", result.Elapsed);
                switch (result.Outcome)
                {
                    case ExportOutcome.Succeeded:
                        outputs.Add((index, output));
                        progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Succeeded, output, null));
                        break;
                    case ExportOutcome.Cancelled:
                        OutputNaming.DeleteClaim(output);
                        Interlocked.Increment(ref cancelled);
                        progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Cancelled, null, null));
                        break;
                    default:
                        OutputNaming.DeleteClaim(output);
                        failures.Add((index, $"{name}: {result.Message}"));
                        progress?.Report(new FrameExportUpdate(item.Id, FrameExportState.Failed, null, result.Message));
                        break;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        return new FrameExportReport([.. outputs.OrderBy(o => o.Index).Select(o => o.Path)],
            [.. failures.OrderBy(f => f.Index).Select(f => f.Message)], cancelled, DateTime.UtcNow - started);
    }

    private static bool HasPicture(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true, Length: > 0 };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
