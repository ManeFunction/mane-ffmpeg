using System.Collections.Concurrent;
using CliWrap;
using CliWrap.Buffered;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>The encoders an ffmpeg build has, asked once per ffmpeg file: a new one installed at the same path is asked again.</summary>
public static class FfmpegEncoders
{
    private static readonly ConcurrentDictionary<string, Task<IReadOnlyDictionary<string, char>>> Cache = new();

    /// <summary>
    /// The encoders <paramref name="tools"/>' ffmpeg has, by name, with their type ('A' audio, 'V' video, 'S' subtitle);
    /// empty when it can't be asked, which isn't kept, so the next call asks again.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, char>> AllAsync(FfmpegTools tools)
    {
        var key = $"{tools.Ffmpeg}|{Stamp(tools.Ffmpeg)}";
        var task = Cache.GetOrAdd(key, _ => ListAsync(tools.Ffmpeg));
        var encoders = await task;
        if (encoders.Count == 0)
            Cache.TryRemove(new KeyValuePair<string, Task<IReadOnlyDictionary<string, char>>>(key, task));
        return encoders;
    }

    /// <summary>The encoders of one type ('A', 'V' or 'S'); empty when ffmpeg can't be asked.</summary>
    public static async Task<IReadOnlySet<string>> OfTypeAsync(FfmpegTools tools, char type) =>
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

    private static async Task<IReadOnlyDictionary<string, char>> ListAsync(string ffmpeg)
    {
        try
        {
            var result = await Cli.Wrap(ffmpeg).WithArguments(["-hide_banner", "-encoders"])
                .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
            return Parse(result.StandardOutput);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dictionary<string, char>();
        }
    }

    /// <summary>The encoders in <c>ffmpeg -encoders</c>' output (" A....D libmp3lame  …", " VF...D png  …").</summary>
    internal static IReadOnlyDictionary<string, char> Parse(string text)
    {
        var encoders = new Dictionary<string, char>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] is 'A' or 'V' or 'S' && parts[1] != "=")
                encoders.TryAdd(parts[1], parts[0][0]);
        }
        return encoders;
    }
}
