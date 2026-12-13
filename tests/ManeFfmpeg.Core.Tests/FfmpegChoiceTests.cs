using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

public sealed class FfmpegChoiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ffmpeg-choice").FullName;

    private string Ffmpeg(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "");
        return path;
    }

    private static Task<FfmpegTools?> Locate(string path) =>
        Task.FromResult<FfmpegTools?>(path.EndsWith("broken") ? null : new FfmpegTools(path, path + "-probe", "ffmpeg 9", new Version(9, 0)));

    [Fact]
    public async Task Picks_the_first_usable_candidate_that_suits_skipping_the_current_and_missing_ones()
    {
        var current = Ffmpeg("current");
        var broken = Ffmpeg("broken");
        var plain = Ffmpeg("plain");
        var full = Ffmpeg("full");
        var later = Ffmpeg("later");
        var asked = new List<string>();
        var chosen = await FfmpegChoice.PickAsync([Path.Combine(_dir, "missing"), current, broken, plain, full, later], current,
            tools =>
            {
                asked.Add(tools.Ffmpeg);
                return Task.FromResult(tools.Ffmpeg != plain);
            }, Locate);
        Assert.Equal(full, chosen?.Ffmpeg);
        Assert.Equal([plain, full], asked);
    }

    [Fact]
    public async Task None_when_no_candidate_suits()
    {
        var plain = Ffmpeg("plain");
        Assert.Null(await FfmpegChoice.PickAsync([plain], null, _ => Task.FromResult(false), Locate));
    }

    public void Dispose() => Directory.Delete(_dir, true);
}
