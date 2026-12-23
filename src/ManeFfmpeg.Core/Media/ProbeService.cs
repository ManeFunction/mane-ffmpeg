using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Media;

/// <summary>Probe results (<see cref="Ffprobe"/>), kept per file version. Belongs to one set of tools.</summary>
public sealed class ProbeService(FfmpegTools tools)
{
    private readonly FileCache<MediaInfo> _cache = new();

    /// <exception cref="FileNotFoundException">There's no such file.</exception>
    /// <exception cref="FfprobeException">ffprobe couldn't read it.</exception>
    public Task<MediaInfo> GetAsync(string path)
    {
        var stamp = FileStamp.Of(path);
        return stamp == default
            ? Task.FromException<MediaInfo>(new FileNotFoundException("File not found.", path))
            : _cache.GetAsync($"{path}\n{stamp}", () => new Ffprobe(tools).ProbeAsync(path));
    }
}
