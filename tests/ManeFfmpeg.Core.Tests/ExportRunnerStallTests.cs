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
}
