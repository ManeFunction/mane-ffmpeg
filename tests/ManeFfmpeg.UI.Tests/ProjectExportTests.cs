using CliWrap;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

/// <summary>An open project's export bar and tools: what each mode remembers, asks and runs.</summary>
public sealed class ProjectExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-export").FullName;
    private readonly TestWindow _window = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private MainWindowViewModel Project(TestServices services) => new(services) { View = _window };

    /// <summary>4 s of moving picture and a tone, with a keyframe every half second.</summary>
    private async Task<string> VideoAsync()
    {
        var path = Path.Combine(_dir, "clip.mp4");
        await Cli.Wrap(TestServices.InstalledTools!.Ffmpeg)
            .WithArguments([.. FfmpegTools.Quiet, "-y", "-f", "lavfi", "-i", "testsrc=s=160x120:r=30:d=4", "-f", "lavfi", "-i", "sine=d=4",
                "-c:v", "mpeg4", "-g", "15", "-c:a", "aac", "-shortest", path])
            .ExecuteAsync();
        return path;
    }

    private async Task<(MainWindowViewModel Project, TestServices Services)> OpenVideoAsync()
    {
        var path = await VideoAsync();
        var services = new TestServices(_dir, TestServices.InstalledTools);
        var project = Project(services);
        await project.AddMediaAsync([path]);
        await UiThread.Until(() => project.Sources is [{ Status: SourceStatus.Ready }], "the video to be analyzed");
        Assert.True(project.HasClips);
        return (project, services);
    }

    [Fact]
    public void Each_mode_keeps_its_own_preset_and_output()
    {
        var services = new TestServices(_dir);
        using var project = Project(services);
        var export = project.Export;
        Assert.True(export.IsVideoMode);
        export.SelectedPreset = services.Presets.Find(Preset.Share.Id);
        export.OutputPath = "/out/video.mp4";

        export.UseAudioModeCommand.Execute(null);
        Assert.Equal(PresetKind.Audio, export.SelectedPreset!.Kind);
        Assert.All(export.Presets, p => Assert.Equal(PresetKind.Audio, p.Kind));
        Assert.Null(export.OutputPath);
        Assert.True(export.UsesPresets);

        export.UseConvertModeCommand.Execute(null);
        Assert.False(export.UsesPresets);
        Assert.Equal("Chosen when converting", export.OutputDisplay);
        Assert.Equal(FileKind.Audio, project.FilesTab);

        export.UseVideoModeCommand.Execute(null);
        Assert.Equal(Preset.Share.Id, export.SelectedPreset!.Id);
        Assert.Equal("/out/video.mp4", export.OutputPath);
        Assert.Equal(FileKind.Video, project.FilesTab);
    }

    [Fact]
    public void The_next_project_starts_with_the_preset_chosen_last()
    {
        var services = new TestServices(_dir);
        using (var project = Project(services))
            project.Export.SelectedPreset = services.Presets.Find(Preset.Share.Id);
        using var next = Project(services);
        Assert.Equal(Preset.Share.Id, next.Export.SelectedPreset!.Id);

        // A preset that comes with a project isn't the user's choice.
        next.Export.ApplyExportSettings(new ExportSettings(), services.Presets.Find(Preset.ForStorage.Id));
        Assert.Equal(Preset.ForStorage.Id, next.Export.SelectedPreset!.Id);
        Assert.Equal(Preset.Share.Id, services.Settings.Current.LastVideoPresetId);
    }

    [Fact]
    public void Nothing_edits_the_project_while_a_tool_runs()
    {
        using var project = Project(new TestServices(_dir));
        var edited = ProjectState.Empty with { Sources = [new SourceMedia { Id = "v", Path = "/m/v.mp4" }] };
        using (var tool = project.ToolSlot.TryStart(ToolKind.ClippingCheck))
        {
            Assert.False(project.Commit(edited));
            Assert.Equal(tool!.LockedMessage, project.StatusMessage);
            Assert.False(project.AddMediaCommand.CanExecute(null));
        }
        Assert.True(project.Commit(edited));
        Assert.True(project.AddMediaCommand.CanExecute(null));
    }

    [FfmpegFact]
    public Task An_export_keeps_the_edit_it_was_started_with() => UiThread.Run(async () =>
    {
        var (project, services) = await OpenVideoAsync();
        using var _ = project;
        project.Export.OutputPath = Path.Combine(_dir, "out.mkv");
        project.Export.SelectedPreset = services.Presets.Find(Preset.PlaneCopy.Id);
        // A cut, so the copy needs the keyframes, which are being read when the clip is cut again.
        project.CommitTimeline(t => t with { Clips = [t.Clips[0] with { Out = TimeSpan.FromSeconds(3) }] });
        var export = project.Export.ExportCommand.ExecuteAsync(null);
        Assert.Contains("Finding keyframes", project.Export.ExportProgressText);
        project.CommitTimeline(t => t with { Clips = [t.Clips[0] with { Out = TimeSpan.FromSeconds(1) }] });
        await export;

        Assert.False(project.Export.ExportFailed, project.Export.ExportStatus);
        Assert.True(project.Export.CanReveal);
        Assert.Equal(["Export finished"], services.Notified);
        Assert.InRange((await services.ProbeAsync(project.Export.OutputPath!)).Duration.TotalSeconds, 2.8, 3.2);
    });

    [FfmpegFact]
    public Task Replacing_a_file_takes_a_yes() => UiThread.Run(async () =>
    {
        var (project, _) = await OpenVideoAsync();
        using var __ = project;
        var output = Path.Combine(_dir, "there.mp4");
        File.WriteAllText(output, "mine");
        project.Export.OutputPath = output;
        await project.Export.ExportCommand.ExecuteAsync(null);
        Assert.Equal(["Replace “there.mp4”?"], _window.Asked);
        Assert.Equal("mine", File.ReadAllText(output));

        // Chosen in the save dialog, which asks by itself.
        _window.Output = output;
        await project.Export.ChooseOutputCommand.ExecuteAsync(null);
        await project.Export.ExportCommand.ExecuteAsync(null);
        Assert.Single(_window.Asked);
        Assert.False(project.Export.ExportFailed, project.Export.ExportStatus);
        Assert.True(new FileInfo(output).Length > 1000);
    });

    [FfmpegFact]
    public Task The_tools_check_and_repair_the_timeline() => UiThread.Run(async () =>
    {
        var (project, _) = await OpenVideoAsync();
        using var __ = project;
        await project.ScanClippingCommand.ExecuteAsync(null);
        Assert.StartsWith("No clipping", project.StatusMessage);
        await project.RepairDesyncCommand.ExecuteAsync(null);
        Assert.StartsWith("No audio breaks", project.StatusMessage);
        Assert.True(project.IsTimelineEditable);
    });
}
