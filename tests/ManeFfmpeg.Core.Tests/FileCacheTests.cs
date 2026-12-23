using CliWrap;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;

namespace ManeFfmpeg.Core.Tests;

public class FileCacheTests
{
    [Fact]
    public async Task A_read_is_shared_and_kept()
    {
        var cache = new FileCache<string>();
        var reads = 0;
        var running = new TaskCompletionSource<string>();
        Task<string> Read()
        {
            reads++;
            return running.Task;
        }
        var first = cache.GetAsync("k", Read);
        var second = cache.GetAsync("k", Read);
        Assert.True(cache.IsLoading("k"));
        Assert.Null(cache.TryGet("k"));
        running.SetResult("read");
        Assert.Equal("read", await first);
        Assert.Equal("read", await second);
        Assert.Equal("read", cache.TryGet("k"));
        Assert.False(cache.IsLoading("k"));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task A_failed_read_is_tried_again()
    {
        var cache = new FileCache<string>();
        await Assert.ThrowsAsync<ToolException>(() => cache.GetAsync("k", () => Task.FromException<string>(new ToolException("no"))));
        Assert.Equal("read", await cache.GetAsync("k", () => Task.FromResult("read")));
    }

    [Fact]
    public async Task Cancelling_a_read_doesnt_cancel_the_others_waiting_for_it()
    {
        var cache = new FileCache<string>();
        using var cancel = new CancellationTokenSource();
        var first = cache.GetAsync("k", async () =>
        {
            await Task.Delay(Timeout.Infinite, cancel.Token);
            return "";
        }, cancel.Token);
        var second = cache.GetAsync("k", () => Task.FromResult("read"), CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal("read", await second.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [FfmpegFact]
    public async Task A_failed_run_throws_what_the_tool_said()
    {
        var error = await Assert.ThrowsAsync<ToolException>(() =>
            ToolRun.ReadAsync(FfmpegFixture.Tools!.Ffprobe, ["-v", "error", "/nowhere/missing.mp4"], PipeTarget.Null));
        Assert.Contains("missing.mp4", error.Message);
    }
}
