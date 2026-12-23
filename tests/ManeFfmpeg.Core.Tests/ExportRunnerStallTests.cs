using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

/// <summary>An ffmpeg whose output stops moving is stopped and reported, not waited on forever.</summary>
public class ExportRunnerStallTests(FfmpegFixture media) : IClassFixture<FfmpegFixture>
{
    /// <summary>A one-step plan: ffmpeg reads <paramref name="input"/> (a lavfi source) and writes a WAV.</summary>
    private ExportPlan Plan(string input, TimeSpan duration, params string[] filter)
    {
        var output = Path.Combine(media.Directory, "stall-" + Guid.NewGuid().ToString("N")[..6] + ".wav");
        string[] arguments = [.. ExportPlanner.Prefix, "-f", "lavfi", "-i", input, .. filter, "-f", "wav", output];
        return new ExportPlan(ExportMode.AudioEncode, [new ExportStep("Converting", arguments, duration, true)], [], duration, [])
        {
            OutputPath = output,
            WorkDirectory = ExportSession.NewWorkDirectory("stall-test"),
        };
    }

    /// <summary>aselect=0 drops every frame of an endless source: ffmpeg runs, its output never moves.</summary>
    [FfmpegFact]
    public async Task AStuckFfmpegFailsAfterTheStallTimeout()
    {
        var plan = Plan("sine", TimeSpan.FromSeconds(10), "-af", "aselect=0");
        var runner = new ExportRunner(FfmpegFixture.Tools!) { StallTimeout = TimeSpan.FromSeconds(3) };

        var result = await runner.RunAsync(plan, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(ExportOutcome.Failed, result.Outcome);
        Assert.Contains("stopped making progress", result.Message);
        Assert.False(File.Exists(plan.OutputPath));
        Assert.False(Directory.Exists(plan.WorkDirectory));
    }

    /// <summary>Paused time doesn't count towards the stall timeout.</summary>
    [FfmpegFact]
    public async Task APauseLongerThanTheStallTimeoutIsNotAStall()
    {
        var plan = Plan("sine=duration=2", TimeSpan.FromSeconds(2));
        var runner = new ExportRunner(FfmpegFixture.Tools!) { StallTimeout = TimeSpan.FromSeconds(2) };

        runner.Pause();
        var run = runner.RunAsync(plan, null, CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(5));
        runner.Resume();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(result.Outcome == ExportOutcome.Succeeded, $"{result.Message}\n{result.Log}");
    }

    /// <summary>SVT-AV1 at its slowest: minutes until the first frame, then a burst of frames every few minutes.</summary>
    [Fact]
    public void A_slow_video_encoder_isnt_a_stall()
    {
        static TimeSpan Min(double minutes) => TimeSpan.FromMinutes(minutes);
        var watch = new StallWatch(duration: Min(10), started: Min(1), timeout: Min(2), firstTimeout: Min(30));
        // ffmpeg reports no position yet.
        watch.Saw(TimeSpan.Zero, Min(2));
        Assert.False(watch.IsStuck(Min(20)));
        Assert.True(watch.IsStuck(Min(32)));

        watch.Saw(TimeSpan.FromSeconds(1), Min(4.5));
        Assert.Equal(Min(10.5), watch.Patience);
        Assert.False(watch.IsStuck(Min(14)));
        Assert.True(watch.IsStuck(Min(15.5)));

        // One that moves quickly is stuck after the usual time, but never while it finishes the file.
        var quick = new StallWatch(Min(10), Min(1), Min(2), Min(30));
        quick.Saw(Min(1), Min(1.1));
        Assert.True(quick.IsStuck(Min(3.2)));
        quick.Saw(Min(10), Min(3.3));
        Assert.False(quick.IsStuck(Min(20)));
    }
}
