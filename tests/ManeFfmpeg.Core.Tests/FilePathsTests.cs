using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Tests;

public class FilePathsTests
{
    [UnixFact]
    public void Paths_through_links_name_the_same_file()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-paths").FullName;
        try
        {
            string In(params string[] parts) => Path.Combine([dir, .. parts]);
            Directory.CreateDirectory(In("videos", "trip"));
            File.WriteAllText(In("videos", "trip", "a.mp4"), "");
            Directory.CreateSymbolicLink(In("link"), In("videos"));
            // A relative link behind another link.
            Directory.CreateSymbolicLink(In("videos", "last"), "trip");
            File.CreateSymbolicLink(In("a.mp4"), In("link", "last", "a.mp4"));

            Assert.True(FilePaths.Same(In("a.mp4"), In("videos", "trip", "a.mp4")));
            Assert.True(FilePaths.Same(In("link", "trip", "a.mp4"), In("videos", "last", "a.mp4")));
            Assert.True(FilePaths.Same(In("link", "x", "..", "trip", "a.mp4"), In("videos", "trip", "a.mp4")));
            // Not written yet: the folder still counts.
            Assert.True(FilePaths.Same(In("link", "new", "b.mp4"), In("videos", "new", "b.mp4")));
            Assert.False(FilePaths.Same(In("link", "trip", "a.mp4"), In("videos", "trip", "b.mp4")));

            Directory.CreateSymbolicLink(In("loop"), In("loop"));
            Assert.False(FilePaths.Same(In("loop", "a.mp4"), In("a.mp4")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_missing_path_is_never_the_same_file()
    {
        Assert.False(FilePaths.Same(null, null));
        Assert.False(FilePaths.Same("/m/a.mp4", null));
        Assert.True(FilePaths.Same("/m/a.mp4", "/m/a.mp4"));
    }
}
