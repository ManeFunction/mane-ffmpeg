using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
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
    ExportSession BeginJob(string title, string kind, Func<bool, string> progressText, bool converting);

    /// <summary>The job got to <paramref name="percent"/>; its progress text is asked again.</summary>
    void ReportJob(double percent);

    /// <summary>Ends the job; <paramref name="output"/> is what "Show in folder" shows, if anything was saved.</summary>
    void EndJob(string? output);
}

/// <summary>
/// Convert audio, the export button's purple mode: converts every file on the Audio tab to the format the Convert audio
/// dialog asks for, several at once, each file showing its progress on its row. The project is read-only meanwhile
/// (it holds the <see cref="ToolSlot"/>).
/// </summary>
internal sealed class AudioConversionController(MainWindowViewModel owner, IExportBar bar)
{
    private readonly AppServices _app = AppServices.Instance;

    /// <summary>The file's audio to convert (its chosen stream), or null while it can't be read.</summary>
    private static AudioConversionInput? InputOf(SourceItemViewModel file) =>
        !file.IsProblem && file.Info is { } info && info.Audio(file.Source.AudioStreamIndex) is { } stream
            ? new AudioConversionInput(file.Id, file.Path, stream.Index, info.Duration, stream.SampleRate)
            : null;

    /// <summary>The ffmpeg commands converting the Audio tab's files with the last options, for the command panel.</summary>
    public string CommandPreview(FfmpegTools tools)
    {
        if (AudioConversion.FromChoice(_app.Settings.Current.LastAudioConversion) is not { } options)
            return "Each audio file is converted with its own ffmpeg command, using the options chosen in the Convert audio dialog.";
        var inputs = owner.AudioFiles.Select(InputOf).OfType<AudioConversionInput>().ToList();
        if (inputs.Count == 0)
            return "Add audio files to the Audio tab to convert them.";
        var platform = Platform.Current;
        var commands = inputs.Select(i => platform.CommandLinePrefix + platform.QuoteCommandArgument(tools.Ffmpeg) + " " +
            string.Join(' ', AudioConversion.Arguments(i, options, AudioConversion.OutputPathFor(i.Path, options)).Select(platform.QuoteCommandArgument)));
        return $"# With the last options ({options.Format.Name}, {options.Quality.Label}), {options.Parallel} at once:\n\n" +
            string.Join("\n\n", commands);
    }

    /// <summary>Asks for the options and converts the Audio tab's files.</summary>
    public async Task RunAsync(FfmpegTools tools)
    {
        var files = owner.AudioFiles.ToList();
        if (files.Count == 0)
        {
            bar.ShowResult("Add audio files to the Audio tab first.", failed: true);
            return;
        }
        // A file still being analyzed has no stream to convert yet; it isn't one that can't be read.
        if (files.Any(f => f.Status == SourceStatus.Analyzing))
        {
            bar.ShowResult("Some audio files are still being analyzed; try again in a moment.", failed: true);
            return;
        }
        var inputs = files.Select(f => (File: f, Input: InputOf(f))).ToList();
        var ready = inputs.Where(i => i.Input is not null).ToList();
        if (ready.Count == 0)
        {
            bar.ShowResult("None of the audio files can be read.", failed: true);
            return;
        }
        if (owner.View is not { } view)
            return;
        var encoders = await AudioConversion.AudioEncodersAsync(tools);
        var dialog = new ConvertAudioViewModel(ready.Count, encoders, _app.Settings, Path.GetDirectoryName(ready[0].File.Path));
        if (await view.AskAudioConversionAsync(dialog) is not { } options)
            return;
        // The project is read-only while files convert, so no other tool may be working on it.
        using var tool = owner.ToolSlot.TryStart(ToolKind.ConvertAudio);
        if (tool is null)
        {
            bar.ShowResult(owner.ToolSlot.Current!.BusyMessage, failed: true);
            return;
        }

        foreach (var (file, input) in inputs)
        {
            file.ClearConversion();
            if (input is null)
                file.ApplyConversion(new AudioConversionUpdate(file.Id, AudioConversionState.Failed, 0, null, "can't be read"));
        }
        var byId = ready.ToDictionary(r => r.File.Id, r => r.File);
        var fractions = new Dictionary<string, double>();
        var count = ready.Count;
        var finished = 0;
        string? output = null;
        var session = bar.BeginJob($"Converting {count} audio file{(count == 1 ? "" : "s")}", "Convert audio",
            paused => $"{finished} of {count} converted{(paused ? " · paused" : "")}", converting: true);
        try
        {
            var progress = new Progress<AudioConversionUpdate>(u =>
            {
                if (!byId.TryGetValue(u.Id, out var file))
                    return;
                var wasDone = file.IsConversionFinished;
                file.ApplyConversion(u);
                if (!wasDone && file.IsConversionFinished)
                    finished++;
                fractions[u.Id] = file.IsConversionFinished ? 1 : u.Fraction;
                bar.ReportJob(fractions.Values.Sum() / count * 100);
            });
            var report = await AudioConversion.ConvertAsync([.. ready.Select(r => r.Input!)], options, tools, session, progress);
            output = report.Outputs.FirstOrDefault();
            var took = ExportText.Duration(report.Elapsed);
            var saved = $"{report.Outputs.Count} of {count} file{(count == 1 ? "" : "s")}";
            if (report.Failures.Count > 0)
            {
                bar.ShowResult($"Converted {saved}; {report.Failures.Count} failed (see below).", failed: true, string.Join("\n", report.Failures));
                await _app.NotifyAsync("Audio conversion finished with errors", $"Converted {saved}.");
            }
            else if (report.Cancelled > 0)
            {
                bar.ShowResult($"Conversion cancelled: converted {saved}.", failed: false);
            }
            else
            {
                bar.ShowResult($"✓ Converted {saved} to {options.Format.Name} in {took}", failed: false);
                await _app.NotifyAsync("Audio converted", $"{report.Outputs.Count} file{(report.Outputs.Count == 1 ? " is" : "s are")} ready ({took}).");
            }
        }
        catch (Exception ex)
        {
            bar.ShowResult($"Converting failed: {ex.Message}", failed: true, ex.ToString());
        }
        finally
        {
            bar.EndJob(output);
        }
    }
}
