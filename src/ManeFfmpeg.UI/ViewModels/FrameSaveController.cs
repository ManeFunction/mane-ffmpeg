using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Export frames, the export button's orange mode: saves every frame marked on the timeline as a picture, in the format,
/// size and folder the Export frames dialog asks for. The frames are taken as they were when saving started, so the
/// project stays editable meanwhile.
/// </summary>
internal sealed class FrameSaveController(MainWindowViewModel owner, IExportBar bar)
{
    private readonly AppServices _app = AppServices.Instance;

    /// <summary>The marked frames the timeline plays, in timeline order, and how many of them can't be read.</summary>
    private (List<FrameExportItem> Items, int Unreadable) Items()
    {
        var state = owner.State;
        List<FrameExportItem> items = [];
        var unreadable = 0;
        foreach (var placed in FrameMarkEditor.Placed(state, owner.GridOf))
        {
            var mark = placed.Mark;
            if (state.Source(mark.SourceId) is not { } source || owner.Sources.FirstOrDefault(s => s.Id == source.Id) is { IsProblem: true }
                || owner.Catalog.Info(source.Id) is not { Video: { } video } info)
            {
                unreadable++;
                continue;
            }
            items.Add(new FrameExportItem($"{source.Id}@{mark.Time.Ticks}", source.Path, Path.GetFileNameWithoutExtension(source.Path),
                video.Index, mark.Time, video.FrameRate.IsValid ? TimeFormat.FrameDuration(video.FrameRate) : TimeSpan.Zero,
                video.SampleAspectRatio, info.HasUnreliableSeeking, video.StartOffset));
        }
        return (items, unreadable);
    }

    /// <summary>The ffmpeg commands saving the marked frames with the last options, for the command panel.</summary>
    public string CommandPreview(FfmpegTools tools)
    {
        var (items, _) = Items();
        if (items.Count == 0)
            return "Mark frames on the timeline (M at the playhead); each one is saved as a picture with its own ffmpeg command.";
        if (FrameExport.FromChoice(_app.Settings.Current.LastFrameExport) is not { } options)
            return "Each marked frame is saved with its own ffmpeg command, using the options chosen in the Export frames dialog.";
        var platform = Platform.Current;
        var commands = items.Select(i => platform.CommandLinePrefix + platform.QuoteCommandArgument(tools.Ffmpeg) + " " +
            string.Join(' ', FrameExport.Arguments(i, options, owner.State.Crop, FrameExport.OutputPathFor(i, options))
                .Select(platform.QuoteCommandArgument)));
        return $"# With the last options ({options.Format.Name}, {options.Quality.Label}), {FrameExport.Parallel} at once:\n\n" +
            string.Join("\n\n", commands);
    }

    /// <summary>Asks for the options and saves the marked frames.</summary>
    public async Task RunAsync(FfmpegTools tools)
    {
        if (owner.State.Sources.Count == 0)
        {
            bar.ShowResult("Add videos first.", failed: true);
            return;
        }
        var (items, unreadable) = Items();
        if (items.Count == 0)
        {
            bar.ShowResult(unreadable > 0
                ? "The marked frames' videos can't be read (yet); try again once they are analyzed."
                : "Mark frames on the timeline first: move the playhead to a frame and press M.", failed: true);
            return;
        }
        if (owner.View is not { } view)
            return;
        var encoders = await FfmpegEncoders.OfTypeAsync(tools, 'V');
        var dialog = new SaveFramesViewModel(items.Count, encoders, _app.Settings, owner.State.Crop is not null,
            Path.GetDirectoryName(items[0].Path), SetupViewModel.CanInstallImageFormats, Platform.Current.ImageFormatsHint);
        if (await view.AskFrameExportAsync(dialog) is not { } options)
            return;
        // The dialog's Install… may have switched to another ffmpeg: the one that saves is the app's ffmpeg now.
        if (_app.Tools is not { } current)
        {
            bar.ShowResult(_app.ToolsError ?? "ffmpeg not found", failed: true);
            return;
        }
        tools = current;

        var count = items.Count;
        var finished = new HashSet<string>();
        string? output = null;
        var session = bar.BeginJob($"Exporting {count} frame{(count == 1 ? "" : "s")}", "Export frames",
            paused => $"{finished.Count} of {count} saved{(paused ? " · paused" : "")}", converting: false);
        try
        {
            var progress = new Progress<FrameExportUpdate>(u =>
            {
                if (u.State is FrameExportState.Running || !finished.Add(u.Id))
                    return;
                bar.ReportJob(finished.Count * 100.0 / count);
            });
            var report = await FrameExport.SaveAsync(items, options, owner.State.Crop, tools, session, progress);
            output = report.Outputs.FirstOrDefault();
            var took = ExportText.Duration(report.Elapsed);
            var saved = $"{report.Outputs.Count} of {count} frame{(count == 1 ? "" : "s")}";
            var skipped = unreadable > 0 ? $" ({unreadable} marked frame{(unreadable == 1 ? "'s video" : "s' videos")} can't be read)" : "";
            if (report.Failures.Count > 0)
            {
                bar.ShowResult($"Saved {saved}; {report.Failures.Count} failed (see below).{skipped}", failed: true, string.Join("\n", report.Failures));
                await _app.NotifyAsync("Exporting frames finished with errors", $"Saved {saved}.");
            }
            else if (report.Cancelled > 0)
            {
                bar.ShowResult($"Exporting frames cancelled: saved {saved}.", failed: false);
            }
            else
            {
                bar.ShowResult($"✓ Exported {saved} as {options.Format.Name} to {options.OutputFolder} in {took}{skipped}", failed: unreadable > 0);
                await _app.NotifyAsync("Frames exported", $"{report.Outputs.Count} picture{(report.Outputs.Count == 1 ? " is" : "s are")} ready ({took}).");
            }
        }
        catch (Exception ex)
        {
            bar.ShowResult($"Exporting frames failed: {ex.Message}", failed: true, ex.ToString());
        }
        finally
        {
            bar.EndJob(output);
        }
    }
}
