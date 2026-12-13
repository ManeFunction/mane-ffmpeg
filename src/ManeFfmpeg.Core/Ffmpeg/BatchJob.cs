using System.Collections.Concurrent;

namespace ManeFfmpeg.Core.Ffmpeg;

public enum BatchState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>Where one item of a batch is: its state, how far it got (0 to 1), its output and a failure's reason.</summary>
public sealed record BatchUpdate(string Id, BatchState State, double Fraction, string? Output, string? Message)
{
    /// <summary>The item is done, one way or another.</summary>
    public bool IsFinished => State is BatchState.Succeeded or BatchState.Failed or BatchState.Cancelled;
}

/// <summary>The files saved, and why each failed item failed ("name: reason"), in the items' order.</summary>
public sealed record BatchReport(IReadOnlyList<string> Outputs, IReadOnlyList<string> Failures, int Cancelled, TimeSpan Elapsed);

/// <summary>
/// What a batch does with each item: its id and name (for failures), the file it writes (asked again until a free
/// one is claimed), the ffmpeg step writing it, and an optional check of the written file (the reason it's no good,
/// or null).
/// </summary>
/// <param name="Folder">Created first; when that fails, every item fails. Null: each item's output picks its own folder.</param>
/// <param name="WorkName">The prefix of each run's work directory.</param>
public sealed record BatchSpec<T>(
    Func<T, string> Id,
    Func<T, string> Name,
    Func<T, string> OutputPath,
    Func<T, string, ExportStep> Step,
    ExportMode Mode,
    string WorkName,
    string? Folder,
    int Parallel,
    Func<string, string?>? Check = null);

/// <summary>
/// Runs one ffmpeg per item, a few at once, in one <see cref="ExportSession"/> (which pauses or cancels them all).
/// Each output is claimed on disk first, so two items never write one file, and an item that fails, is cancelled or
/// fails its check leaves no file behind. An item that fails doesn't stop the others.
/// </summary>
public static class BatchJob
{
    public static async Task<BatchReport> RunAsync<T>(IReadOnlyList<T> items, BatchSpec<T> spec, FfmpegTools tools, ExportSession session,
        IProgress<BatchUpdate>? progress)
    {
        var started = DateTime.UtcNow;
        var outputs = new ConcurrentBag<(int Index, string Path)>();
        var failures = new ConcurrentBag<(int Index, string Message)>();
        var cancelled = 0;

        foreach (var item in items)
            progress?.Report(new BatchUpdate(spec.Id(item), BatchState.Queued, 0, null, null));

        if (spec.Folder is { } folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                foreach (var item in items)
                    progress?.Report(new BatchUpdate(spec.Id(item), BatchState.Failed, 0, null, ex.Message));
                return new BatchReport([], [.. items.Select(i => $"{spec.Name(i)}: {ex.Message}")], 0, TimeSpan.Zero);
            }
        }

        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, spec.Parallel) };
        try
        {
            await Parallel.ForEachAsync(items.Select((item, index) => (item, index)), parallel, async (entry, _) =>
            {
                var (item, index) = entry;
                var id = spec.Id(item);
                if (session.IsCancelled)
                {
                    Interlocked.Increment(ref cancelled);
                    progress?.Report(new BatchUpdate(id, BatchState.Cancelled, 0, null, null));
                    return;
                }
                string output;
                try
                {
                    // Two items that get one name ("a.wav" and "a.flac", the same moment of two videos named alike) never
                    // share a file: the claim is made on disk.
                    output = OutputNaming.Claim(() => spec.OutputPath(item));
                }
                catch (ExportPlanException ex)
                {
                    failures.Add((index, $"{spec.Name(item)}: {ex.Message}"));
                    progress?.Report(new BatchUpdate(id, BatchState.Failed, 0, null, ex.Message));
                    return;
                }

                progress?.Report(new BatchUpdate(id, BatchState.Running, 0, output, null));
                var step = spec.Step(item, output);
                var plan = new ExportPlan(spec.Mode, [step], [], step.Duration, [])
                {
                    OutputPath = output,
                    WorkDirectory = ExportSession.NewWorkDirectory(spec.WorkName),
                };
                ExportResult result;
                try
                {
                    result = await session.RunAsync(tools, plan, new SyncProgress<ExportProgress>(p =>
                        progress?.Report(new BatchUpdate(id, BatchState.Running, p.Fraction, output, null))));
                }
                catch (ObjectDisposedException)
                {
                    result = new ExportResult(ExportOutcome.Cancelled, "Cancelled", TimeSpan.Zero);
                }
                if (result.Outcome == ExportOutcome.Succeeded && spec.Check?.Invoke(output) is { } problem)
                    result = new ExportResult(ExportOutcome.Failed, problem, result.Elapsed);
                switch (result.Outcome)
                {
                    case ExportOutcome.Succeeded:
                        outputs.Add((index, output));
                        progress?.Report(new BatchUpdate(id, BatchState.Succeeded, 1, output, null));
                        break;
                    case ExportOutcome.Cancelled:
                        OutputNaming.DeleteClaim(output);
                        Interlocked.Increment(ref cancelled);
                        progress?.Report(new BatchUpdate(id, BatchState.Cancelled, 0, null, null));
                        break;
                    default:
                        OutputNaming.DeleteClaim(output);
                        failures.Add((index, $"{spec.Name(item)}: {result.Message}"));
                        progress?.Report(new BatchUpdate(id, BatchState.Failed, 0, null, result.Message));
                        break;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        return new BatchReport([.. outputs.OrderBy(o => o.Index).Select(o => o.Path)],
            [.. failures.OrderBy(f => f.Index).Select(f => f.Message)], cancelled, DateTime.UtcNow - started);
    }
}
