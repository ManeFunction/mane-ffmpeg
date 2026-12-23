using System.Diagnostics;
using System.Globalization;
using CliWrap;
using CliWrap.Buffered;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.Core.Ffmpeg;

public sealed record ExportProgress(double Fraction, TimeSpan Done, TimeSpan Total, double? Speed, TimeSpan? Remaining, string StepTitle);

public enum ExportOutcome
{
    Succeeded,
    Cancelled,
    Failed,
}

public sealed record ExportResult(ExportOutcome Outcome, string Message, TimeSpan Elapsed, string? Log = null);

/// <summary>
/// Runs one <see cref="ExportPlan"/> with ffmpeg, reporting progress and cleaning up after itself.
/// The export can be paused: ffmpeg is frozen where it is (<see cref="IPlatform.Freeze"/>) and continues on resume.
/// </summary>
public sealed class ExportRunner(FfmpegTools tools)
{
    private const int LogLines = 40;

    private readonly Lock _lock = new();

    /// <summary>
    /// How long ffmpeg may run (pauses left out) without its output moving before it counts as stuck and is stopped: some
    /// encoders in some ffmpeg builds loop forever (ffmpeg 9.1's AAC at 192 kbps mono). A step that has been slower
    /// before gets longer (<see cref="StallWatch"/>). The end of a step doesn't count: finishing a file (moving an mp4's
    /// index to the front) writes no progress.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The same until a step that encodes video writes its first frame: AV1 encoders at their slowest first collect and
    /// analyze a few seconds of video (SVT-AV1's preset 0 took over 3 minutes at 4K), which can't be told from being stuck.
    /// </summary>
    public TimeSpan FirstFrameTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Time spent running, pauses left out.</summary>
    private readonly Stopwatch _clock = new();

    /// <summary>Completes on resume; null while not paused.</summary>
    private TaskCompletionSource? _resumed;

    /// <summary>The running ffmpeg, which a pause has to stop.</summary>
    private int? _processId;

    /// <summary>ffmpeg while it's frozen.</summary>
    private IFrozenProcess? _frozen;

    /// <summary>Freezes ffmpeg where it is and holds the next step until <see cref="Resume"/>. Works before the run starts too.</summary>
    public void Pause()
    {
        lock (_lock)
        {
            if (_resumed is not null)
                return;
            _resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _clock.Stop();
            if (_processId is { } pid)
                _frozen = Platform.Current.Freeze(pid);
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (_resumed is null)
                return;
            _frozen?.Resume();
            _frozen = null;
            _clock.Start();
            _resumed.SetResult();
            _resumed = null;
        }
    }

    public async Task<ExportResult> RunAsync(ExportPlan plan, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        var outputPath = plan.OutputPath;
        var workDirectory = plan.WorkDirectory;
        // Planning may have been paused and resumed already; only the run counts.
        lock (_lock)
        {
            if (_resumed is null)
                _clock.Restart();
            else
                _clock.Reset();
        }
        var total = plan.Steps.Aggregate(TimeSpan.Zero, (s, step) => s + step.Duration);
        var doneBefore = TimeSpan.Zero;
        var output = new PendingOutput(plan);
        var log = new Queue<string>();

        try
        {
            Directory.CreateDirectory(workDirectory);
            foreach (var file in plan.Files)
                await File.WriteAllTextAsync(file.Path, file.Content, ct);

            foreach (var step in plan.Steps)
            {
                await WhilePausedAsync(ct);
                var parser = new ProgressParser();
                var stepStart = doneBefore;
                var stepStarted = Stopwatch.GetTimestamp();
                var runningBefore = RunningTime();
                var watch = new StallWatch(step.Duration, runningBefore, StallTimeout, step.EncodesVideo ? FirstFrameTimeout : StallTimeout);
                parser.Updated += p =>
                {
                    watch.Saw(p.Position, RunningTime());
                    var position = p.Position > step.Duration ? step.Duration : p.Position;
                    var done = stepStart + position;
                    var fraction = total > TimeSpan.Zero ? Math.Clamp(done / total, 0, 1) : 0;
                    var speed = UnpausedSpeed(p, Stopwatch.GetElapsedTime(stepStarted) - (RunningTime() - runningBefore));
                    TimeSpan? remaining = speed is > 0 ? TimeSpan.FromSeconds((total - done).TotalSeconds / speed.Value) : null;
                    progress?.Report(new ExportProgress(fraction, done, total, speed, remaining, step.Title));
                };
                progress?.Report(new ExportProgress(total > TimeSpan.Zero ? doneBefore / total : 0, doneBefore, total, null, null, step.Title));

                var arguments = step.Shift is { } shift
                    ? shift.ArgumentsFor(TimeFormat.Seconds(await ConcatShiftAsync(shift.ListPath, ct)))
                    : step.Arguments;
                if (step.WritesOutput)
                    arguments = output.Redirect(arguments);

                using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var command = Platform.Current.StartPausable(tools.Ffmpeg, arguments, OnStarted, parser.Feed, line =>
                {
                    lock (log)
                    {
                        log.Enqueue(line);
                        if (log.Count > LogLines)
                            log.Dequeue();
                    }
                }, stalled.Token);
                CommandResult result;
                try
                {
                    result = await WatchAsync(command, watch, stalled);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await output.DiscardAsync();
                    var waited = watch.Patience;
                    var message = $"ffmpeg stopped making progress ({step.Title}) and was stopped after {(waited.TotalMinutes >= 1 ? $"{waited.TotalMinutes:0.#} min" : $"{waited.TotalSeconds:0} s")}";
                    string text;
                    lock (log)
                        text = string.Join('\n', log);
                    AppLog.Write($"{message}\n{text}");
                    return new ExportResult(ExportOutcome.Failed, message, RunningTime(), text);
                }
                finally
                {
                    lock (_lock)
                    {
                        _processId = null;
                        _frozen?.Release();
                        _frozen = null;
                    }
                }

                if (result.ExitCode != 0)
                {
                    await output.DiscardAsync();
                    string text;
                    lock (log)
                        text = string.Join('\n', log);
                    var first = log.LastOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? $"ffmpeg exited with code {result.ExitCode}";
                    return new ExportResult(ExportOutcome.Failed, first, RunningTime(), text);
                }
                doneBefore += step.Duration;
            }

            if (await output.CommitAsync() is { } notReplaced)
                return new ExportResult(ExportOutcome.Failed, notReplaced, RunningTime());
            progress?.Report(new ExportProgress(1, total, total, null, TimeSpan.Zero, "Done"));
            return new ExportResult(ExportOutcome.Succeeded, $"Saved {Path.GetFileName(outputPath)}", RunningTime());
        }
        catch (OperationCanceledException)
        {
            await output.DiscardAsync();
            return new ExportResult(ExportOutcome.Cancelled, "Export cancelled", RunningTime());
        }
        catch (Exception ex)
        {
            await output.DiscardAsync();
            return new ExportResult(ExportOutcome.Failed, ex.Message, RunningTime(), ex.ToString());
        }
        finally
        {
            await TryDeleteDirectoryAsync(workDirectory);
        }
    }

    /// <summary>Waits for <paramref name="command"/>, cancelling <paramref name="stalled"/> once ffmpeg is stuck.</summary>
    private async Task<CommandResult> WatchAsync(CommandTask<CommandResult> command, StallWatch watch, CancellationTokenSource stalled)
    {
        var check = StallTimeout < TimeSpan.FromSeconds(10) ? StallTimeout / 4 : TimeSpan.FromSeconds(1);
        while (true)
        {
            var finished = await Task.WhenAny(command.Task, Task.Delay(check, CancellationToken.None));
            if (finished == command.Task)
                return await command;
            if (watch.IsStuck(RunningTime()))
                stalled.Cancel();
        }
    }

    private void OnStarted(int pid)
    {
        lock (_lock)
        {
            _processId = pid;
            // Paused while ffmpeg was starting.
            if (_resumed is not null)
                _frozen = Platform.Current.Freeze(pid);
        }
    }

    private TimeSpan RunningTime()
    {
        lock (_lock)
            return _clock.Elapsed;
    }

    private Task WhilePausedAsync(CancellationToken ct)
    {
        lock (_lock)
            return _resumed?.Task.WaitAsync(ct) ?? Task.CompletedTask;
    }

    /// <summary>
    /// ffmpeg's speed is its position over the wall time since it started, so time spent paused
    /// (<paramref name="paused"/>) drags it down until the end. Take that time back out.
    /// </summary>
    private static double? UnpausedSpeed(FfmpegProgress p, TimeSpan paused)
    {
        if (p.Speed is not { } speed)
            return null;
        var ran = p.Position.TotalSeconds / speed - paused.TotalSeconds;
        return ran > 0 ? p.Position.TotalSeconds / ran : speed;
    }

    /// <summary>How far ffmpeg will shift a concat input: minus its start time.</summary>
    private async Task<TimeSpan> ConcatShiftAsync(string list, CancellationToken ct)
    {
        var result = await Cli.Wrap(tools.Ffprobe)
            .WithArguments(["-v", "error", "-f", "concat", "-safe", "0", "-i", list, "-show_entries", "format=start_time", "-of", "csv=p=0"])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);
        return double.TryParse(result.StandardOutput.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var start)
            ? TimeFormat.FromSeconds(-start)
            : TimeSpan.Zero;
    }

    private static Task TryDeleteDirectoryAsync(string path) =>
        FileCleanup.DeleteAsync(() => { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); });
}
