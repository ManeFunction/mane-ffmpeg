using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

public class ToolSlotTests
{
    [Theory]
    [InlineData(ToolKind.DesyncRepair, ToolKind.ConvertAudio)]
    [InlineData(ToolKind.ConvertAudio, ToolKind.DesyncRepair)]
    [InlineData(ToolKind.ClippingCheck, ToolKind.DesyncRepair)]
    [InlineData(ToolKind.ConvertAudio, ToolKind.ClippingCheck)]
    [InlineData(ToolKind.ExportFrames, ToolKind.ConvertAudio)]
    [InlineData(ToolKind.DesyncRepair, ToolKind.ExportFrames)]
    public void A_second_tool_cant_start_while_one_runs(ToolKind first, ToolKind second)
    {
        var slot = new ToolSlot();
        using var running = slot.TryStart(first);
        Assert.NotNull(running);
        Assert.Null(slot.TryStart(second));
        Assert.True(slot.IsRunning(first));
        Assert.False(slot.IsRunning(second));
    }

    [Fact]
    public void Ending_a_tool_frees_the_slot()
    {
        var slot = new ToolSlot();
        var changes = 0;
        slot.Changed += () => changes++;
        var tool = slot.TryStart(ToolKind.DesyncRepair)!;
        Assert.True(slot.IsBusy);
        tool.Dispose();
        tool.Dispose();
        Assert.False(slot.IsBusy);
        Assert.Equal(2, changes);
        Assert.NotNull(slot.TryStart(ToolKind.ConvertAudio));
    }

    [Fact]
    public void Cancelling_reaches_the_running_tool()
    {
        var slot = new ToolSlot();
        using var tool = slot.TryStart(ToolKind.ClippingCheck)!;
        slot.Cancel();
        Assert.True(tool.Token.IsCancellationRequested);
    }

    [Fact]
    public void Progress_is_reported_once_per_change()
    {
        var slot = new ToolSlot();
        using var tool = slot.TryStart(ToolKind.ClippingCheck)!;
        var changes = 0;
        slot.Changed += () => changes++;
        tool.Progress = 0.5;
        tool.Progress = 0.5;
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Each_tool_says_why_the_project_is_locked()
    {
        foreach (var kind in Enum.GetValues<ToolKind>())
        {
            using var tool = new ToolSlot().TryStart(kind)!;
            Assert.Contains("read-only", tool.LockedMessage);
            Assert.NotEmpty(tool.BusyMessage);
        }
    }

    [Theory]
    [InlineData(0, "\u2007\u20070%")]
    [InlineData(0.074, "\u2007\u20077%")]
    [InlineData(0.42, "\u200742%")]
    [InlineData(1, "100%")]
    public void The_percentage_keeps_its_width(double progress, string expected)
    {
        using var tool = new ToolSlot().TryStart(ToolKind.ClippingCheck)!;
        tool.Progress = progress;
        Assert.Equal(expected, tool.PercentText);
    }

    [Fact]
    public async Task A_run_returns_its_result_and_frees_the_slot()
    {
        var slot = new ToolSlot();
        var said = new List<string>();
        var result = await slot.RunAsync(ToolKind.ClippingCheck, "Check", "Checking…", said.Add, tool =>
        {
            Assert.True(slot.IsRunning(ToolKind.ClippingCheck));
            return Task.FromResult("done");
        });
        Assert.Equal("done", result);
        Assert.False(slot.IsBusy);
        Assert.Equal(["Checking…"], said);
    }

    [Fact]
    public async Task A_run_says_why_it_gave_no_result()
    {
        var slot = new ToolSlot();
        var said = new List<string>();
        Task<string?> Run(Func<RunningTool, Task<string>> work) => slot.RunAsync(ToolKind.ClippingCheck, "Check", "Checking…", said.Add, work);

        Assert.Null(await Run(_ => throw new InvalidOperationException("no such file\ndetails")));
        Assert.Equal("Check failed: no such file", said[^1]);

        Assert.Null(await Run(async tool =>
        {
            slot.Cancel();
            await Task.Delay(Timeout.Infinite, tool.Token);
            return "";
        }));
        Assert.Equal("Check cancelled.", said[^1]);
        Assert.False(slot.IsBusy);

        using var other = slot.TryStart(ToolKind.ConvertAudio);
        Assert.Null(await Run(_ => Task.FromResult("done")));
        Assert.Equal(other!.BusyMessage, said[^1]);
        Assert.True(slot.IsRunning(ToolKind.ConvertAudio));
    }
}
