using System.Collections.Concurrent;
using CliWrap;
using CliWrap.Buffered;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>What an encoder encodes; the values are the letters <c>ffmpeg -encoders</c> lists them with.</summary>
public enum EncoderType
{
    Audio = 'A',
    Video = 'V',
    Subtitle = 'S',
}

/// <summary>The encoders an ffmpeg build has, asked once per ffmpeg file: a new one installed at the same path is asked again.</summary>
public static class FfmpegEncoders
{
    private static readonly ConcurrentDictionary<string, Task<IReadOnlyDictionary<string, EncoderType>>> Cache = new();

    /// <summary>
    /// The encoders <paramref name="tools"/>' ffmpeg has, by name, with their type;
    /// empty when it can't be asked, which isn't kept, so the next call asks again.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, EncoderType>> AllAsync(FfmpegTools tools)
    {
        var key = $"{tools.Ffmpeg}|{Stamp(tools.Ffmpeg)}";
        var task = Cache.GetOrAdd(key, _ => ListAsync(tools.Ffmpeg));
        var encoders = await task;
        if (encoders.Count == 0)
            Cache.TryRemove(new KeyValuePair<string, Task<IReadOnlyDictionary<string, EncoderType>>>(key, task));
        return encoders;
    }

    /// <summary>The encoders of one type; empty when ffmpeg can't be asked.</summary>
    public static async Task<IReadOnlySet<string>> OfTypeAsync(FfmpegTools tools, EncoderType type) =>
        (await AllAsync(tools)).Where(e => e.Value == type).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>When the file (a symlink's target) last changed; brew and winget replace it when they install another build.</summary>
    private static long Stamp(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static async Task<IReadOnlyDictionary<string, EncoderType>> ListAsync(string ffmpeg)
    {
        try
        {
            var result = await Cli.Wrap(ffmpeg).WithArguments(["-hide_banner", "-encoders"])
                .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
            return Parse(result.StandardOutput);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dictionary<string, EncoderType>();
        }
    }

    /// <summary>The encoders in <c>ffmpeg -encoders</c>' output (" A....D libmp3lame  …", " VF...D png  …").</summary>
    internal static IReadOnlyDictionary<string, EncoderType> Parse(string text)
    {
        var encoders = new Dictionary<string, EncoderType>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] is 'A' or 'V' or 'S' && parts[1] != "=")
                encoders.TryAdd(parts[1], (EncoderType)parts[0][0]);
        }
        return encoders;
    }
}
