using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Export video and Extract audio, the export button's blue and green modes: the timeline goes through a preset of
/// <paramref name="kind"/> into one file.
/// </summary>
internal sealed class PresetExportJob(MainWindowViewModel owner, IExportBar bar, PresetKind kind) : IExportBarJob
{
    private readonly AppServices _app = AppServices.Instance;

    /// <summary>The running export's latest progress, or what it's doing before ffmpeg starts.</summary>
    private ExportProgress? _progress;
    private string? _preparing;

    public Preset? Preset { get; set; }

    /// <summary>Explicit output path; null means automatic (<see cref="DefaultOutputPath"/>).</summary>
    public string? OutputPath { get; set; }

    /// <summary>An existing output file the user agreed to replace (in the save dialog or when asked).</summary>
    public string? ConfirmedOutputPath { get; set; }

    public string OutputDisplay =>
        OutputPath ?? (DefaultOutputPath() is { } p ? $"{p}  (automatic)" : "Choose where to save…");

    public void Entered()
    {
    }

    public void Left()
    {
    }

    public async Task<string> CommandPreviewAsync(FfmpegTools tools, Action<string> status)
    {
        var plan = await PlanAsync(OutputPath ?? DefaultOutputPath() ?? "out.mp4", Path.Combine(AppPaths.TempDirectory, "preview"), status);
        var notes = plan.Notes.Count > 0 ? string.Join("\n", plan.Notes.Select(n => "• " + n)) + "\n\n" : "";
        return notes + plan.CommandText(tools.Ffmpeg);
    }

    public async Task RunAsync(FfmpegTools tools)
    {
        var output = OutputPath ?? DefaultOutputPath();
        if (output is null)
        {
            bar.ShowResult("Add videos to the timeline first.", failed: true);
            return;
        }
        var audio = kind == PresetKind.Audio;
        var what = audio ? "Extracting audio" : "Export";
        // An output path restored from a project was never confirmed in the save dialog.
        if (output != ConfirmedOutputPath && File.Exists(output) && owner.View is { } view)
        {
            var answer = await view.AskAsync($"Replace “{Path.GetFileName(output)}”?",
                $"A file with this name already exists in {Path.GetDirectoryName(output)}. Exporting will replace it.",
                "Replace", "Cancel");
            if (answer != 0)
                return;
            ConfirmedOutputPath = output;
        }

        _progress = null;
        _preparing = "Preparing…";
        string? saved = null;
        // Started before planning, so a pause while finding keyframes holds the export too.
        var session = bar.BeginJob($"{(audio ? "Extracting audio to" : "Exporting")} {Path.GetFileName(output)}", "Export",
            paused => ExportText.Progress(_progress, paused, _preparing));
        try
        {
            var plan = await PlanAsync(output, ExportSession.NewWorkDirectory("export"), status =>
            {
                _preparing = status;
                bar.ReportJob(0);
            });
            var result = await session.RunAsync(tools, plan, new Progress<ExportProgress>(p =>
            {
                _progress = p;
                bar.ReportJob(p.Fraction * 100);
            }));
            switch (result.Outcome)
            {
                case ExportOutcome.Succeeded:
                    saved = output;
                    bar.ShowResult($"✓ {result.Message} in {ExportText.Duration(result.Elapsed)}", failed: false);
                    await _app.NotifyAsync(audio ? "Audio extracted" : "Export finished", $"{Path.GetFileName(output)} is ready ({ExportText.Duration(result.Elapsed)}).");
                    break;
                case ExportOutcome.Cancelled:
                    bar.ShowResult($"{what} cancelled.", failed: false);
                    break;
                default:
                    bar.ShowResult($"{what} failed: {result.Message}", failed: true, result.Log);
                    await _app.NotifyAsync($"{what} failed", $"{Path.GetFileName(output)}: {result.Message}");
                    break;
            }
        }
        catch (ExportPlanException ex)
        {
            bar.ShowResult(ex.Message, failed: true);
        }
        catch (Exception ex)
        {
            bar.ShowResult($"{what} failed: {ex.Message}", failed: true, ex.ToString());
        }
        finally
        {
            bar.EndJob(saved);
        }
    }

    /// <summary>Next to the first video, under a name no file has yet; null without videos.</summary>
    public string? DefaultOutputPath()
    {
        if (owner.State.Sources.FirstOrDefault() is not { } first)
            return null;
        var dir = Path.GetDirectoryName(first.Path)!;
        var baseName = owner.FilePath is not null ? owner.ProjectName
            : Path.GetFileNameWithoutExtension(first.Path) + (kind == PresetKind.Audio ? "-audio" : "-edit");
        // Never one of the project's own files, even one that's missing right now.
        return OutputNaming.FreePath(dir, baseName, OutputNaming.Extension(Preset, kind, owner.State, owner.Catalog.Media, first.Path),
            c => owner.State.Sources.Any(s => FilePaths.Same(s.Path, c)) || owner.State.AudioFiles.Any(s => FilePaths.Same(s.Path, c)));
    }

    /// <param name="status">Shows what planning is waiting for (the export's progress row, or the command panel).</param>
    private async Task<ExportPlan> PlanAsync(string output, string workDir, Action<string> status)
    {
        if (Preset is not { } preset)
            throw new ExportPlanException("Choose a preset.");
        // The edit as it is now: finding keyframes takes a while, and edits made meanwhile belong to the next export.
        var state = owner.State;
        var media = owner.Catalog.Media;
        var keyframes = new Dictionary<string, KeyframeIndex>();
        if (PresetAnalysis.Of(preset).VideoCopy)
        {
            foreach (var source in state.Sources.Where(s => state.Timeline.Clips.Any(c => c.SourceId == s.Id)))
            {
                if (!media.ContainsKey(source.Id))
                    continue;
                if (owner.Catalog.Keyframes(source) is not { } index)
                {
                    status($"Finding keyframes in {source.DisplayName}…");
                    index = await owner.Catalog.KeyframesAsync(source);
                }
                keyframes[source.Id] = index;
            }
        }
        return ExportPlanner.Plan(new ExportJob
        {
            State = state,
            Media = media,
            Preset = preset,
            OutputPath = output,
            WorkDirectory = workDir,
            Keyframes = keyframes,
        });
    }
}
