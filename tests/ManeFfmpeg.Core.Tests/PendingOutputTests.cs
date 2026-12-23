using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

/// <summary>An export over an existing file replaces it only once it has succeeded.</summary>
public sealed class PendingOutputTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-output").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ExportPlan Plan(string output, params string[] arguments) =>
        new(ExportMode.AudioEncode, [new ExportStep("Exporting", [.. ExportPlanner.Prefix, .. arguments, output], TimeSpan.FromSeconds(60), true)],
            [], TimeSpan.FromSeconds(60), [])
        {
            OutputPath = output,
            WorkDirectory = Path.Combine(_dir, "work"),
        };

    private string Old(string name = "old.wav")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "old");
        return path;
    }

    private string[] Files() => [.. Directory.GetFiles(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    [FfmpegFact]
    public async Task A_failed_export_leaves_the_file_it_would_have_replaced()
    {
        var output = Old();
        var result = await new ExportRunner(FfmpegFixture.Tools!).RunAsync(
            Plan(output, "-f", "lavfi", "-i", "sine=duration=1", "-nosuchoption", "1"), null, CancellationToken.None);
        Assert.Equal(ExportOutcome.Failed, result.Outcome);
        Assert.Equal("old", File.ReadAllText(output));
        Assert.Equal(["old.wav"], Files());
    }

    [FfmpegFact]
    public async Task A_cancelled_export_leaves_it_too_and_nothing_else()
    {
        var output = Old();
        using var cancel = new CancellationTokenSource();
        // Real time, so it is still writing when it's cancelled.
        var run = new ExportRunner(FfmpegFixture.Tools!).RunAsync(
            Plan(output, "-re", "-f", "lavfi", "-i", "sine", "-t", "60", "-flush_packets", "1"), null, cancel.Token);
        await Wait.Until(() => Files().Length > 1, "ffmpeg to write");
        cancel.Cancel();
        Assert.Equal(ExportOutcome.Cancelled, (await run).Outcome);
        Assert.Equal("old", File.ReadAllText(output));
        Assert.Equal(["old.wav"], Files());
    }

    [FfmpegFact]
    public async Task A_finished_export_takes_its_place()
    {
        var output = Old();
        var result = await new ExportRunner(FfmpegFixture.Tools!).RunAsync(
            Plan(output, "-f", "lavfi", "-i", "sine=duration=1"), null, CancellationToken.None);
        Assert.True(result.Outcome == ExportOutcome.Succeeded, result.Log);
        Assert.True(new FileInfo(output).Length > 1000);
        Assert.Equal(["old.wav"], Files());
    }

    [UnixFact]
    public async Task A_link_keeps_pointing_at_the_replaced_file()
    {
        var target = Old("target.wav");
        var link = Path.Combine(_dir, "link.wav");
        File.CreateSymbolicLink(link, target);
        var output = new PendingOutput(Plan(link));
        File.WriteAllText(output.Redirect([link])[0], "new");
        Assert.Null(await output.CommitAsync());
        Assert.Equal("new", File.ReadAllText(target));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    [Theory]
    [InlineData("frames%03d.png")]
    [InlineData("stream.m3u8")]
    public async Task Several_files_are_written_in_place_and_an_untouched_old_one_stays(string name)
    {
        var path = Old(name);
        var output = new PendingOutput(Plan(path));
        Assert.Equal([path], output.Redirect([path]));
        await output.DiscardAsync();
        Assert.True(File.Exists(path));
        File.WriteAllText(path, "half written");
        await output.DiscardAsync();
        Assert.False(File.Exists(path));
    }
}
