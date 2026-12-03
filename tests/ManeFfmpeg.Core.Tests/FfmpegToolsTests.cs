using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

public class FfmpegToolsTests
{
    private static FfmpegTools Tools(Version? version) => new("ffmpeg", "ffprobe", "ffmpeg", version);

    [Fact]
    public void PassthroughFramesUsesTheOptionTheVersionKnows()
    {
        // -fps_mode came with ffmpeg 5.1; 5.0 (still supported) only knows -vsync.
        Assert.Equal(["-vsync", "passthrough"], Tools(new Version(5, 0)).PassthroughFrames);
        Assert.Equal(["-fps_mode", "passthrough"], Tools(new Version(5, 1)).PassthroughFrames);
        Assert.Equal(["-fps_mode", "passthrough"], Tools(new Version(9, 0)).PassthroughFrames);
        Assert.Equal(["-fps_mode", "passthrough"], Tools(null).PassthroughFrames);
    }
}
