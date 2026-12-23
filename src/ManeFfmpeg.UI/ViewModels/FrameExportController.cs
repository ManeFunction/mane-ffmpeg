using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Export frames, the export button's orange mode: saves every frame marked on the timeline as a picture, in the format,
/// size and folder the Export frames dialog asks for. The project is read-only meanwhile (it holds the
/// <see cref="ToolSlot"/>).
/// </summary>
internal sealed class FrameExportController(IExportHost owner, IExportBar bar, IProjectServices app) : BatchBarJob(bar, app)
{
    private static readonly BatchBarTexts Texts = new("frame", "saved", "Exporting frames", "Exporting frames failed",
        "Exporting frames finished with errors", "Frames exported", "picture");

    public override string OutputDisplay => "Chosen when exporting frames";

    /// <summary>The timeline shows the marks, and M marks frames, only in this mode.</summary>
    public override void Entered() => owner.OnFramesModeChanged();

    public override void Left() => owner.OnFramesModeChanged();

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
    protected override string CommandPreview(FfmpegTools tools)
    {
        var (items, _) = Items();
        if (items.Count == 0)
            return "Mark frames on the timeline (M at the playhead); each one is saved as a picture with its own ffmpeg command.";
        if (FrameExport.FromChoice(App.Settings.Current.LastFrameExport) is not { } options)
            return "Each marked frame is saved with its own ffmpeg command, using the options chosen in the Export frames dialog.";
        return CommandList(tools, $"{options.Format.Name}, {options.Quality.Label}", FrameExport.Parallel,
            items.Select(i => FrameExport.Arguments(i, options, owner.State.Crop, FrameExport.OutputPathFor(i, options))));
    }

    /// <summary>Asks for the options and saves the marked frames.</summary>
    public override async Task RunAsync(FfmpegTools tools)
    {
        if (owner.State.Sources.Count == 0)
        {
            Bar.ShowResult("Add videos first.", failed: true);
            return;
        }
        var (items, unreadable) = Items();
        if (items.Count == 0)
        {
            Bar.ShowResult(unreadable > 0
                ? "The marked frames' videos can't be read (yet); try again once they are analyzed."
                : "Mark frames on the timeline first: move the playhead to a frame and press M.", failed: true);
            return;
        }
        if (owner.View is not { } view)
            return;
        var dialog = new ExportFramesViewModel(items.Count, await ImageFormatSupport.OfAsync(tools), App.Settings, owner.State.Crop is not null,
            Path.GetDirectoryName(items[0].Path));
        if (await view.AskFrameExportAsync(dialog) is not { } options)
            return;
        // The dialog's Install… may have switched to another ffmpeg: the one that saves is the app's ffmpeg now.
        if (App.Tools is not { } current)
        {
            Bar.ShowResult(App.ToolsError ?? "ffmpeg not found", failed: true);
            return;
        }
        tools = current;
        // The project is read-only while frames are saved, so no other tool may be working on it.
        using var tool = owner.ToolSlot.TryStart(ToolKind.ExportFrames);
        if (tool is null)
        {
            Bar.ShowResult(owner.ToolSlot.Current!.BusyMessage, failed: true);
            return;
        }

        var count = items.Count;
        var crop = owner.State.Crop;
        var skipped = unreadable > 0 ? $" ({unreadable} marked frame{(unreadable == 1 ? "'s video" : "s' videos")} can't be read)" : "";
        await RunBatchAsync($"Exporting {count} frame{(count == 1 ? "" : "s")}", "Export frames", count, Texts,
            (session, progress) => FrameExport.SaveAsync(items, options, crop, tools, session, progress),
            (saved, took) => $"✓ Exported {saved} as {options.Format.Name} to {options.OutputFolder} in {took}", note: skipped);
    }
}
