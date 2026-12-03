using System.Collections.Concurrent;
using System.Globalization;
using CliWrap;
using CliWrap.Buffered;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>One choice of a format's quality: the encoder it runs and that encoder's options ("-q:a 2").</summary>
/// <param name="Kbps">The constant bitrate it asks for; null for a quality level or a lossless format.</param>
public sealed record AudioQuality(string Label, string Encoder, IReadOnlyList<string> Arguments, int? Kbps = null);

/// <summary>The highest bitrate a format allows at sample rates up to <paramref name="UpToRate"/>.</summary>
public sealed record BitrateLimit(int UpToRate, int MaxKbps);

/// <summary>
/// A file type audio can be converted to: its extension and the qualities it offers (bitrates, VBR levels, bit
/// depths or compression levels, as <see cref="QualityName"/> says), and the sample rates its encoders take (null: any).
/// </summary>
public sealed record AudioFormat(
    string Id,
    string Name,
    string Extension,
    bool Lossless,
    string QualityName,
    IReadOnlyList<AudioQuality> Qualities,
    int DefaultQuality,
    IReadOnlyList<int>? SampleRates = null,
    IReadOnlyList<BitrateLimit>? BitrateLimits = null)
{
    public string DisplayName => $"{Name} (.{Extension})";

    /// <summary>The sample rates offered for it: its encoders' own, else the common ones.</summary>
    public IReadOnlyList<int> OfferedSampleRates => SampleRates ?? AudioConversion.CommonRates;

    /// <summary>The highest bitrate the format allows at <paramref name="rate"/>; null: no limit, or the rate isn't known.</summary>
    public int? MaxKbpsAt(int? rate) =>
        rate is > 0 && BitrateLimits?.Where(l => rate <= l.UpToRate).MinBy(l => l.UpToRate) is { } limit ? limit.MaxKbps : null;

    /// <summary>
    /// The qualities that work at <paramref name="rate"/> (null: as the source, where all are offered and a bitrate is
    /// lowered to what the source's rate allows).
    /// </summary>
    public IReadOnlyList<AudioQuality> QualitiesAt(int? rate) =>
        MaxKbpsAt(rate) is { } max ? [.. Qualities.Where(q => q.Kbps is null || q.Kbps <= max)] : Qualities;

    /// <summary>The encoders this format's qualities run.</summary>
    public IEnumerable<string> Encoders => Qualities.Select(q => q.Encoder).Distinct();
}

/// <summary>How the Audio tab's files are converted: format, quality, sample rate and channels (null: as the source), where to.</summary>
/// <param name="OutputFolder">Where the files go; null: next to each source.</param>
/// <param name="Parallel">How many files convert at once.</param>
public sealed record AudioConversionOptions(
    AudioFormat Format,
    AudioQuality Quality,
    int? SampleRate,
    int? Channels,
    string? OutputFolder,
    int Parallel);

/// <summary>A file to convert: its audio stream (ffmpeg's absolute stream index), length (for progress) and sample rate (0: unknown).</summary>
public sealed record AudioConversionInput(string Id, string Path, int StreamIndex, TimeSpan Duration, int SampleRate = 0);

public enum AudioConversionState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>Where one file's conversion is: its state, how far it got (0 to 1), its output and a failure's reason.</summary>
public sealed record AudioConversionUpdate(string Id, AudioConversionState State, double Fraction, string? Output, string? Message);

/// <summary>The files saved, and why each failed one failed ("name: reason").</summary>
public sealed record AudioConversionReport(IReadOnlyList<string> Outputs, IReadOnlyList<string> Failures, int Cancelled, TimeSpan Elapsed);

/// <summary>Converting audio files to another audio format, several at once, each with a single ffmpeg run.</summary>
public static class AudioConversion
{
    public const int MaxParallel = 16;

    /// <summary>The sample rates offered for a format whose encoders take any.</summary>
    public static IReadOnlyList<int> CommonRates { get; } = [8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 176400, 192000];
    private static readonly int[] Mpeg1Rates = [8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000];

    /// <summary>MPEG audio below 32 kHz is MPEG-2 (at most 160 kbps), below 16 kHz MPEG-2.5 (at most 64 kbps, MP3 only).</summary>
    private static readonly BitrateLimit[] MpegLimits = [new(12000, 64), new(24000, 160)];

    private static AudioQuality Bitrate(string encoder, int kbps, string? note = null) =>
        new(note is null ? $"{kbps} kbps" : $"{kbps} kbps ({note})", encoder, ["-b:a", $"{kbps}k"], kbps);

    private static AudioQuality Pcm(string label, string encoder) => new(label, encoder, []);

    /// <summary>Every format offered, lossy first, each checked against ffmpeg 9's encoders and muxers.</summary>
    public static IReadOnlyList<AudioFormat> Formats { get; } =
    [
        new("mp3", "MP3", "mp3", false, "Quality",
        [
            new("VBR V0 (~245 kbps)", "libmp3lame", ["-q:a", "0"]),
            new("VBR V2 (~190 kbps)", "libmp3lame", ["-q:a", "2"]),
            new("VBR V4 (~165 kbps)", "libmp3lame", ["-q:a", "4"]),
            new("VBR V6 (~115 kbps)", "libmp3lame", ["-q:a", "6"]),
            Bitrate("libmp3lame", 320, "CBR"),
            Bitrate("libmp3lame", 256, "CBR"),
            Bitrate("libmp3lame", 192, "CBR"),
            Bitrate("libmp3lame", 128, "CBR"),
            Bitrate("libmp3lame", 96, "CBR"),
        ], 1, Mpeg1Rates, MpegLimits),
        new("aac", "AAC", "m4a", false, "Bitrate",
        [
            Bitrate("aac", 320), Bitrate("aac", 256), Bitrate("aac", 192), Bitrate("aac", 160), Bitrate("aac", 128), Bitrate("aac", 96),
        ], 2, [8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 64000, 88200, 96000]),
        new("opus", "Opus", "opus", false, "Bitrate",
        [
            Bitrate("libopus", 256), Bitrate("libopus", 192), Bitrate("libopus", 160), Bitrate("libopus", 128),
            Bitrate("libopus", 96), Bitrate("libopus", 64), Bitrate("libopus", 48, "speech"), Bitrate("libopus", 32, "speech"),
        ], 3, [8000, 12000, 16000, 24000, 48000]),
        new("vorbis", "Ogg Vorbis", "ogg", false, "Quality",
        [
            new("q10 (~500 kbps)", "libvorbis", ["-q:a", "10"]),
            new("q8 (~256 kbps)", "libvorbis", ["-q:a", "8"]),
            new("q6 (~192 kbps)", "libvorbis", ["-q:a", "6"]),
            new("q5 (~160 kbps)", "libvorbis", ["-q:a", "5"]),
            new("q4 (~128 kbps)", "libvorbis", ["-q:a", "4"]),
            new("q3 (~112 kbps)", "libvorbis", ["-q:a", "3"]),
            new("q2 (~96 kbps)", "libvorbis", ["-q:a", "2"]),
        ], 2),
        new("wma", "WMA", "wma", false, "Bitrate",
        [
            Bitrate("wmav2", 192), Bitrate("wmav2", 160), Bitrate("wmav2", 128), Bitrate("wmav2", 96),
        ], 2, [8000, 11025, 16000, 22050, 32000, 44100, 48000]),
        new("ac3", "Dolby Digital (AC-3)", "ac3", false, "Bitrate",
        [
            Bitrate("ac3", 640), Bitrate("ac3", 448), Bitrate("ac3", 384), Bitrate("ac3", 256), Bitrate("ac3", 192),
        ], 1, [32000, 44100, 48000]),
        new("eac3", "Dolby Digital Plus (E-AC-3)", "eac3", false, "Bitrate",
        [
            Bitrate("eac3", 1024), Bitrate("eac3", 768), Bitrate("eac3", 640), Bitrate("eac3", 448), Bitrate("eac3", 256),
        ], 3, [32000, 44100, 48000]),
        new("mp2", "MP2", "mp2", false, "Bitrate",
        [
            Bitrate("mp2", 384), Bitrate("mp2", 320), Bitrate("mp2", 256), Bitrate("mp2", 192), Bitrate("mp2", 160), Bitrate("mp2", 128),
        ], 3, [16000, 22050, 24000, 32000, 44100, 48000], MpegLimits),
        new("flac", "FLAC", "flac", true, "Compression",
        [
            new("Level 0 (fastest)", "flac", ["-compression_level", "0"]),
            new("Level 5 (default)", "flac", ["-compression_level", "5"]),
            new("Level 8 (small)", "flac", ["-compression_level", "8"]),
            new("Level 12 (smallest, slow)", "flac", ["-compression_level", "12"]),
        ], 1, CommonRates),
        new("alac", "Apple Lossless (ALAC)", "m4a", true, "Bit depth",
        [
            new("As the source", "alac", []),
            new("16-bit", "alac", ["-sample_fmt", "s16p"]),
            new("24-bit", "alac", ["-sample_fmt", "s32p", "-bits_per_raw_sample", "24"]),
        ], 0),
        new("wavpack", "WavPack", "wv", true, "Compression",
        [
            new("Fast", "wavpack", ["-compression_level", "1"]),
            new("Normal", "wavpack", ["-compression_level", "2"]),
            new("High", "wavpack", ["-compression_level", "3"]),
            new("Very high (slow)", "wavpack", ["-compression_level", "8"]),
        ], 1),
        new("wav", "WAV", "wav", true, "Bit depth",
        [
            Pcm("16-bit", "pcm_s16le"), Pcm("24-bit", "pcm_s24le"), Pcm("32-bit", "pcm_s32le"),
            Pcm("32-bit float", "pcm_f32le"), Pcm("8-bit", "pcm_u8"),
        ], 0),
        new("aiff", "AIFF", "aiff", true, "Bit depth",
        [
            Pcm("16-bit", "pcm_s16be"), Pcm("24-bit", "pcm_s24be"), Pcm("32-bit", "pcm_s32be"),
        ], 0),
    ];

    public static AudioFormat? Find(string? id) => Formats.FirstOrDefault(f => f.Id == id);

    /// <summary>How many files may convert at once on this machine: one per core, at most <see cref="MaxParallel"/>.</summary>
    public static int ParallelLimit { get; } = Math.Clamp(Environment.ProcessorCount, 1, MaxParallel);

    /// <summary>A saved number of files at once, fitted to this machine; 0 (never chosen): half the cores, at most 4.</summary>
    public static int FitParallel(int saved) =>
        saved > 0 ? Math.Min(saved, ParallelLimit) : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>
    /// The options a saved choice stands for (a quality that's gone, or that its sample rate doesn't allow, becomes the
    /// format's default); null before the first conversion or when its format is gone.
    /// </summary>
    public static AudioConversionOptions? FromChoice(AudioConversionChoice? choice)
    {
        if (choice is null || Find(choice.FormatId) is not { } format)
            return null;
        var rate = choice.SampleRate is { } r && format.OfferedSampleRates.Contains(r) ? r : (int?)null;
        var qualities = format.QualitiesAt(rate);
        var quality = qualities.FirstOrDefault(q => q.Label == choice.Quality)
            ?? (qualities.Contains(format.Qualities[format.DefaultQuality]) ? format.Qualities[format.DefaultQuality] : qualities[0]);
        return new AudioConversionOptions(format, quality, rate, choice.Channels is 1 or 2 ? choice.Channels : null,
            choice.OutputFolder, FitParallel(choice.Parallel));
    }

    /// <summary>The options as they are saved, for the next conversion to start from.</summary>
    public static AudioConversionChoice ToChoice(AudioConversionOptions options) => new()
    {
        FormatId = options.Format.Id,
        Quality = options.Quality.Label,
        SampleRate = options.SampleRate,
        Channels = options.Channels,
        OutputFolder = options.OutputFolder,
        Parallel = options.Parallel,
    };

    /// <summary>The ffmpeg arguments converting <paramref name="input"/> to <paramref name="output"/>.</summary>
    public static IReadOnlyList<string> Arguments(AudioConversionInput input, AudioConversionOptions options, string output)
    {
        var a = new List<string>(ExportPlanner.Prefix)
        {
            "-i", input.Path, "-map", $"0:{input.StreamIndex}", "-map_metadata", "0", "-c:a", options.Quality.Encoder,
        };
        // "As the source" at a rate the bitrate is too high for: the highest bitrate the rate allows (MP2 refuses a higher
        // one; LAME silently lowers it).
        if (options.Quality.Kbps is { } kbps && options.Format.MaxKbpsAt(options.SampleRate ?? input.SampleRate) is { } max && kbps > max)
            a.AddRange(["-b:a", $"{max}k"]);
        else
            a.AddRange(options.Quality.Arguments);
        if (options.SampleRate is { } rate)
            a.AddRange(["-ar", rate.ToString(CultureInfo.InvariantCulture)]);
        if (options.Channels is { } channels)
            a.AddRange(["-ac", channels.ToString(CultureInfo.InvariantCulture)]);
        a.Add(output);
        return a;
    }

    /// <summary>
    /// Where <paramref name="source"/> converts to: the options' folder or the source's own, named like it with the
    /// format's extension, never an existing file ("-2", "-3"… are added) or one <paramref name="taken"/> says is used.
    /// </summary>
    public static string OutputPathFor(string source, AudioConversionOptions options, Func<string, bool>? taken = null) =>
        OutputNaming.FreePath(options.OutputFolder ?? Path.GetDirectoryName(Path.GetFullPath(source))!,
            Path.GetFileNameWithoutExtension(source), options.Format.Extension, taken);

    /// <summary>
    /// Converts the files, <see cref="AudioConversionOptions.Parallel"/> at a time, in <paramref name="session"/> (which
    /// pauses or cancels them all). A file that fails doesn't stop the others.
    /// </summary>
    public static async Task<AudioConversionReport> ConvertAsync(IReadOnlyList<AudioConversionInput> inputs, AudioConversionOptions options,
        FfmpegTools tools, ExportSession session, IProgress<AudioConversionUpdate>? progress)
    {
        var started = DateTime.UtcNow;
        var outputs = new ConcurrentBag<(int Index, string Path)>();
        var failures = new ConcurrentBag<(int Index, string Message)>();
        var cancelled = 0;

        foreach (var input in inputs)
            progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Queued, 0, null, null));

        if (options.OutputFolder is { } folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                foreach (var input in inputs)
                    progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Failed, 0, null, ex.Message));
                return new AudioConversionReport([], [.. inputs.Select(i => $"{Path.GetFileName(i.Path)}: {ex.Message}")], 0, TimeSpan.Zero);
            }
        }

        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(options.Parallel, 1, MaxParallel) };
        try
        {
            await Parallel.ForEachAsync(inputs.Select((input, index) => (input, index)), parallel, async (item, _) =>
            {
                var (input, index) = item;
                var name = Path.GetFileName(input.Path);
                if (session.IsCancelled)
                {
                    Interlocked.Increment(ref cancelled);
                    progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Cancelled, 0, null, null));
                    return;
                }
                string output;
                try
                {
                    // Two sources with the same name ("a.wav", "a.flac") never get one file: the claim is made on disk.
                    output = OutputNaming.Claim(() => OutputPathFor(input.Path, options));
                }
                catch (ExportPlanException ex)
                {
                    failures.Add((index, $"{name}: {ex.Message}"));
                    progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Failed, 0, null, ex.Message));
                    return;
                }

                progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Running, 0, output, null));
                var plan = new ExportPlan(ExportMode.AudioEncode,
                    [new ExportStep("Converting", Arguments(input, options, output), input.Duration, true)], [], input.Duration, [])
                {
                    OutputPath = output,
                    WorkDirectory = ExportSession.NewWorkDirectory("convert-audio"),
                };
                ExportResult result;
                try
                {
                    result = await session.RunAsync(tools, plan, new SyncProgress<ExportProgress>(p =>
                        progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Running, p.Fraction, output, null))));
                }
                catch (ObjectDisposedException)
                {
                    result = new ExportResult(ExportOutcome.Cancelled, "Cancelled", TimeSpan.Zero);
                }
                switch (result.Outcome)
                {
                    case ExportOutcome.Succeeded:
                        outputs.Add((index, output));
                        progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Succeeded, 1, output, null));
                        break;
                    case ExportOutcome.Cancelled:
                        OutputNaming.DeleteClaim(output);
                        Interlocked.Increment(ref cancelled);
                        progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Cancelled, 0, null, null));
                        break;
                    default:
                        OutputNaming.DeleteClaim(output);
                        failures.Add((index, $"{name}: {result.Message}"));
                        progress?.Report(new AudioConversionUpdate(input.Id, AudioConversionState.Failed, 0, null, result.Message));
                        break;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        return new AudioConversionReport([.. outputs.OrderBy(o => o.Index).Select(o => o.Path)],
            [.. failures.OrderBy(f => f.Index).Select(f => f.Message)], cancelled, DateTime.UtcNow - started);
    }

    private static readonly ConcurrentDictionary<string, Task<IReadOnlySet<string>>> EncoderCache = new();

    /// <summary>
    /// The audio encoders <paramref name="tools"/>' ffmpeg has (asked once per ffmpeg); empty when it can't be asked,
    /// which isn't kept, so the next call asks again.
    /// </summary>
    public static async Task<IReadOnlySet<string>> AudioEncodersAsync(FfmpegTools tools)
    {
        var task = EncoderCache.GetOrAdd(tools.Ffmpeg, ListAudioEncodersAsync);
        var encoders = await task;
        if (encoders.Count == 0)
            EncoderCache.TryRemove(new KeyValuePair<string, Task<IReadOnlySet<string>>>(tools.Ffmpeg, task));
        return encoders;
    }

    private static async Task<IReadOnlySet<string>> ListAudioEncodersAsync(string ffmpeg)
    {
        try
        {
            var result = await Cli.Wrap(ffmpeg).WithArguments(["-hide_banner", "-encoders"])
                .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
            return ParseAudioEncoders(result.StandardOutput);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HashSet<string>();
        }
    }

    /// <summary>The audio encoders in <c>ffmpeg -encoders</c>' output (" A....D libmp3lame  …").</summary>
    internal static IReadOnlySet<string> ParseAudioEncoders(string text)
    {
        var encoders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] == 'A' && parts[1] != "=")
                encoders.Add(parts[1]);
        }
        return encoders;
    }
}
