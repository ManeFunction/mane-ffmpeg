using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>Picks which of several installed ffmpeg builds the app should use, without switching to any of them first.</summary>
public static class FfmpegChoice
{
    /// <summary>
    /// The first of <paramref name="candidates"/> (ffmpeg paths, most likely first) that exists, isn't
    /// <paramref name="current"/>, can be used (<paramref name="locate"/>, which finds its ffprobe and version; the app's
    /// own lookup by default) and <paramref name="suits"/>; null when none does.
    /// </summary>
    public static async Task<FfmpegTools?> PickAsync(IEnumerable<string> candidates, string? current, Func<FfmpegTools, Task<bool>> suits,
        Func<string, Task<FfmpegTools?>>? locate = null)
    {
        locate ??= path => FfmpegLocator.LocateAsync(path, null);
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate) || string.Equals(candidate, current, Platform.Current.PathComparison))
                continue;
            if (await locate(candidate) is { } tools && await suits(tools))
                return tools;
        }
        return null;
    }
}
