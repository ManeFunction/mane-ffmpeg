using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CliWrap;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Ffmpeg;

public sealed class FfprobeException(string message) : ToolException(message);

/// <summary>Reads stream and format information with ffprobe.</summary>
public sealed class Ffprobe(FfmpegTools tools)
{
    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        // Stamped before probing: a file changing meanwhile gets probed again next time.
        var stamp = FileStamp.Of(path);
        MediaInfo info;
        try
        {
            info = Parse(await JsonAsync(["-show_format", "-show_streams", path], ct)) with { Stamp = stamp };
        }
        catch (ToolException ex) when (ex is not FfprobeException)
        {
            throw new FfprobeException(FirstLine(ex.Message) ?? ex.Message);
        }
        return info.Video is { Codec: "hevc" } video
            ? info with { Video = video with { DecoderSetup = await HevcSetupAsync(path, video.Index, ct) } }
            : info;
    }

    /// <summary>Asked separately: the option that prints it also prints every attachment of the file.</summary>
    private async Task<string?> HevcSetupAsync(string path, int stream, CancellationToken ct)
    {
        string json;
        try
        {
            json = await JsonAsync(["-select_streams", stream.ToString(CultureInfo.InvariantCulture),
                "-show_entries", "stream=extradata", "-show_data", path], ct);
        }
        catch (ToolException)
        {
            return null;
        }
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("streams", out var streams) && streams.GetArrayLength() > 0
            && Str(streams[0], "extradata") is { } dump
            ? HevcSetup(ParseHexDump(dump))
            : null;
    }

    private async Task<string> JsonAsync(string[] arguments, CancellationToken ct)
    {
        var json = new StringBuilder();
        await ToolRun.ReadAsync(tools.Ffprobe, ["-v", "error", "-print_format", "json", .. arguments], PipeTarget.ToStringBuilder(json), ct);
        return json.ToString();
    }

    /// <summary>ffprobe's "00000000: 0161 0000 …  .a.." lines as bytes.</summary>
    internal static byte[] ParseHexDump(string dump)
    {
        var hex = new StringBuilder();
        foreach (var line in dump.Split('\n'))
            if (line.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon)
                hex.Append(line.AsSpan(colon + 2, Math.Min(40, line.Length - colon - 2)).ToString().Replace(" ", ""));
        try
        {
            return Convert.FromHexString(hex.ToString());
        }
        catch (FormatException)
        {
            return [];
        }
    }

    /// <summary>
    /// A hash of the video, sequence and picture parameter sets in an "hvcC" header (ISO/IEC 14496-15), or null when it
    /// isn't one (MPEG-TS keeps them in the stream). The header's SEI messages don't count: x265 writes its settings
    /// there, and files that differ only in quality join fine.
    /// </summary>
    internal static string? HevcSetup(ReadOnlySpan<byte> header)
    {
        const int Arrays = 22;
        if (header.Length <= Arrays || header[0] != 1)
            return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var at = Arrays + 1;
        for (var array = 0; array < header[Arrays]; array++)
        {
            if (at + 3 > header.Length)
                return null;
            var parameterSets = (header[at] & 0x3F) is >= 32 and <= 34;
            var units = BinaryPrimitives.ReadUInt16BigEndian(header[(at + 1)..]);
            at += 3;
            for (var unit = 0; unit < units; unit++)
            {
                if (at + 2 > header.Length)
                    return null;
                var length = 2 + BinaryPrimitives.ReadUInt16BigEndian(header[at..]);
                if (at + length > header.Length)
                    return null;
                if (parameterSets)
                    hash.AppendData(header.Slice(at, length));
                at += length;
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Parses ffprobe's JSON output (separate for unit tests).</summary>
    public static MediaInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("format", out var format))
            throw new FfprobeException("Not a media file.");

        VideoStreamInfo? video = null;
        var audio = ImmutableArray.CreateBuilder<AudioStreamInfo>();
        TimeSpan streamDuration = TimeSpan.Zero;

        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = Str(s, "codec_type");
                var index = s.TryGetProperty("index", out var idx) ? idx.GetInt32() : 0;
                var duration = Seconds(Str(s, "duration"));
                if (duration > streamDuration)
                    streamDuration = duration;

                if (type == "video" && video is null && !IsAttachedPicture(s))
                {
                    var r = Rational.Parse(Str(s, "r_frame_rate"));
                    var avg = Rational.Parse(Str(s, "avg_frame_rate"));
                    var rate = r.IsValid && r.Value is >= 1 and <= 240 ? r : avg.IsValid ? avg : new Rational(30, 1);
                    var sar = Rational.Parse(Str(s, "sample_aspect_ratio"));
                    video = new VideoStreamInfo
                    {
                        Index = index,
                        Codec = Str(s, "codec_name") ?? "unknown",
                        Width = Int(s, "width"),
                        Height = Int(s, "height"),
                        FrameRate = rate,
                        PixelFormat = Str(s, "pix_fmt") ?? "",
                        SampleAspectRatio = sar.IsValid ? sar : new Rational(1, 1),
                        Rotation = Rotation(s),
                        StartOffset = SignedSeconds(Str(s, "start_time")),
                    };
                }
                else if (type == "audio")
                {
                    var tags = s.TryGetProperty("tags", out var t) ? t : default;
                    audio.Add(new AudioStreamInfo
                    {
                        Index = index,
                        Codec = Str(s, "codec_name") ?? "unknown",
                        SampleRate = int.TryParse(Str(s, "sample_rate"), out var sr) ? sr : 48000,
                        Channels = Int(s, "channels"),
                        ChannelLayout = Str(s, "channel_layout") ?? "",
                        Language = tags.ValueKind == JsonValueKind.Object ? Str(tags, "language") : null,
                        Title = tags.ValueKind == JsonValueKind.Object ? Str(tags, "title") : null,
                        StartOffset = SignedSeconds(Str(s, "start_time")),
                        Duration = duration > TimeSpan.Zero ? duration : null,
                    });
                }
            }
        }

        var formatDuration = Seconds(Str(format, "duration"));
        var startTime = SignedSeconds(Str(format, "start_time"));
        // Stream times as the file gives them, until here.
        TimeSpan FromStart(TimeSpan time) => time > startTime ? time - startTime : TimeSpan.Zero;
        if (video is not null)
            video = video with { StartOffset = FromStart(video.StartOffset) };
        return new MediaInfo
        {
            Duration = formatDuration > TimeSpan.Zero ? formatDuration : streamDuration,
            StartTime = startTime,
            FormatName = Str(format, "format_name") ?? "",
            Video = video,
            AudioStreams = [.. audio.Select(a => a with { StartOffset = FromStart(a.StartOffset) })],
        };
    }

    private static bool IsAttachedPicture(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var d)
        && d.TryGetProperty("attached_pic", out var a)
        && a.ValueKind == JsonValueKind.Number && a.GetInt32() == 1;

    private static int Rotation(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out var list))
            foreach (var item in list.EnumerateArray())
                if (item.TryGetProperty("rotation", out var rot) && rot.ValueKind == JsonValueKind.Number)
                    return (int)Math.Round(rot.GetDouble());
        if (stream.TryGetProperty("tags", out var tags) && int.TryParse(Str(tags, "rotate"), out var tagRotation))
            return tagRotation;
        return 0;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static TimeSpan Seconds(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0
            ? TimeFormat.FromSeconds(s)
            : TimeSpan.Zero;

    private static TimeSpan SignedSeconds(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? TimeFormat.FromSeconds(s) : TimeSpan.Zero;

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
