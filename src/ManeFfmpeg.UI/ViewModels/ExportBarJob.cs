using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>The export bar a job shows in: its progress, pause and cancel, and its result.</summary>
internal interface IExportBar
{
    /// <summary>Shows a result (or why a job can't start), with its log below when there is one.</summary>
    void ShowResult(string message, bool failed, string? log = null);

    /// <summary>
    /// Starts a job: the bar shows its progress (<paramref name="progressText"/> says how far it got, told whether it's
    /// paused) and pauses or cancels the returned session.
    /// </summary>
    ExportSession BeginJob(string title, string kind, Func<bool, string> progressText);

    /// <summary>The job got to <paramref name="percent"/>; its progress text is asked again.</summary>
    void ReportJob(double percent);

    /// <summary>Ends the job; <paramref name="output"/> is what "Show in folder" shows, if anything was saved.</summary>
    void EndJob(string? output);
}

/// <summary>
/// What a mode of the export button does: exporting with a preset (<see cref="PresetExportJob"/>), or a job that asks for its
/// own options in a dialog (Convert audio, Export frames). The export bar asks the current mode's job instead of branching
/// on the mode.
/// </summary>
internal interface IExportBarJob
{
    /// <summary>What the output path field shows while this mode is on.</summary>
    string OutputDisplay { get; }

    /// <summary>The ffmpeg commands the job would run now, for the command panel.</summary>
    /// <param name="status">Shows what it's waiting for meanwhile.</param>
    Task<string> CommandPreviewAsync(FfmpegTools tools, Action<string> status);

    /// <summary>Runs the job in the export bar, after asking for whatever it still needs.</summary>
    Task RunAsync(FfmpegTools tools);

    /// <summary>The export button switched to this mode.</summary>
    void Entered();

    /// <summary>The export button switched to another mode.</summary>
    void Left();
}

/// <summary>The words a batch job's progress and result are told in.</summary>
/// <param name="Noun">What one item is ("file", "frame").</param>
/// <param name="Done">What happened to a finished item ("converted", "saved").</param>
/// <param name="Activity">The job, for "… cancelled" ("Conversion", "Exporting frames").</param>
/// <param name="FailedText">The job failing as a whole ("Converting failed").</param>
/// <param name="ErrorsTitle">The notification title when some items failed.</param>
/// <param name="DoneTitle">The notification title when every item was saved.</param>
/// <param name="OutputNoun">What one output is, in that notification ("file", "picture").</param>
internal sealed record BatchBarTexts(string Noun, string Done, string Activity, string FailedText, string ErrorsTitle, string DoneTitle,
    string OutputNoun);

/// <summary>A job that runs one ffmpeg per item (<see cref="BatchJob"/>) and reports it in the export bar.</summary>
internal abstract class BatchBarJob(IExportBar bar, IProjectServices app) : IExportBarJob
{
    protected IProjectServices App { get; } = app;
    protected IExportBar Bar { get; } = bar;

    public abstract string OutputDisplay { get; }

    public Task<string> CommandPreviewAsync(FfmpegTools tools, Action<string> status) => Task.FromResult(CommandPreview(tools));

    /// <summary>The commands with the last options.</summary>
    protected abstract string CommandPreview(FfmpegTools tools);

    public abstract Task RunAsync(FfmpegTools tools);

    public virtual void Entered()
    {
    }

    public virtual void Left()
    {
    }

    /// <summary>The commands as the command panel shows them, under a line naming the options and how many run at once.</summary>
    protected static string CommandList(FfmpegTools tools, string options, int parallel, IEnumerable<IReadOnlyList<string>> arguments)
    {
        var platform = Platform.Current;
        var commands = arguments.Select(a => platform.CommandLinePrefix + platform.QuoteCommandArgument(tools.Ffmpeg) + " " +
            string.Join(' ', a.Select(platform.QuoteCommandArgument)));
        return $"# With the last options ({options}), {parallel} at once:\n\n" + string.Join("\n\n", commands);
    }

    /// <summary>
    /// Runs <paramref name="run"/> in the export bar: its progress (each item's fraction), its result and a notification.
    /// </summary>
    /// <param name="onUpdate">Also told each item's updates (a row showing its progress).</param>
    /// <param name="success">The result line when every item was saved, given "n of m nouns" and how long it took.</param>
    /// <param name="note">Added to the result line (items that weren't even tried); the result then shows as failed.</param>
    protected async Task RunBatchAsync(string title, string kind, int count, BatchBarTexts texts,
        Func<ExportSession, IProgress<BatchUpdate>, Task<BatchReport>> run, Func<string, string, string> success,
        Action<BatchUpdate>? onUpdate = null, string note = "")
    {
        var fractions = new Dictionary<string, double>();
        var finished = new HashSet<string>();
        string? output = null;
        var plural = count == 1 ? "" : "s";
        var session = Bar.BeginJob(title, kind,
            paused => $"{finished.Count} of {count} {texts.Done}{(paused ? " · paused" : "")}");
        try
        {
            var progress = new Progress<BatchUpdate>(u =>
            {
                onUpdate?.Invoke(u);
                if (u.IsFinished)
                    finished.Add(u.Id);
                fractions[u.Id] = u.IsFinished ? 1 : u.Fraction;
                Bar.ReportJob(fractions.Values.Sum() / count * 100);
            });
            var report = await run(session, progress);
            output = report.Outputs.FirstOrDefault();
            var took = ExportText.Duration(report.Elapsed);
            var saved = $"{report.Outputs.Count} of {count} {texts.Noun}{plural}";
            var verb = char.ToUpperInvariant(texts.Done[0]) + texts.Done[1..];
            if (report.Failures.Count > 0)
            {
                Bar.ShowResult($"{verb} {saved}; {report.Failures.Count} failed (see below).{note}", failed: true, string.Join("\n", report.Failures));
                await App.NotifyAsync(texts.ErrorsTitle, $"{verb} {saved}.");
            }
            else if (report.Cancelled > 0)
            {
                Bar.ShowResult($"{texts.Activity} cancelled: {texts.Done} {saved}.", failed: false);
            }
            else
            {
                Bar.ShowResult(success(saved, took) + note, failed: note.Length > 0);
                var n = report.Outputs.Count;
                await App.NotifyAsync(texts.DoneTitle, $"{n} {texts.OutputNoun}{(n == 1 ? " is" : "s are")} ready ({took}).");
            }
        }
        catch (Exception ex)
        {
            Bar.ShowResult($"{texts.FailedText}: {ex.Message}", failed: true, ex.ToString());
        }
        finally
        {
            Bar.EndJob(output);
        }
    }
}
