using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.UI.Services;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Convert audio, the export button's purple mode: converts every file on the Audio tab to the format the Convert audio
/// dialog asks for, several at once, each file showing its progress on its row. The project is read-only meanwhile
/// (it holds the <see cref="ToolSlot"/>).
/// </summary>
internal sealed class AudioConversionController(IExportHost owner, IExportBar bar, IProjectServices app) : BatchBarJob(bar, app)
{
    private static readonly BatchBarTexts Texts = new("file", "converted", "Conversion", "Converting failed",
        "Audio conversion finished with errors", "Audio converted", "file");

    public override string OutputDisplay => "Chosen when converting";

    /// <summary>Convert audio works on the Audio tab, so the Files panel goes there.</summary>
    public override void Entered() => owner.OnConvertModeChanged(true);

    public override void Left()
    {
        foreach (var file in owner.AudioFiles)
            file.ClearConversion();
        owner.OnConvertModeChanged(false);
    }

    /// <summary>The file's audio to convert (its chosen stream), or null while it can't be read.</summary>
    private static AudioConversionInput? InputOf(SourceItemViewModel file) =>
        !file.IsProblem && file.Info is { } info && info.Audio(file.Source.AudioStreamIndex) is { } stream
            ? new AudioConversionInput(file.Id, file.Path, stream.Index, info.Duration, stream.SampleRate)
            : null;

    /// <summary>The ffmpeg commands converting the Audio tab's files with the last options, for the command panel.</summary>
    protected override string CommandPreview(FfmpegTools tools)
    {
        if (AudioConversion.FromChoice(App.Settings.Current.LastAudioConversion) is not { } options)
            return "Each audio file is converted with its own ffmpeg command, using the options chosen in the Convert audio dialog.";
        var inputs = owner.AudioFiles.Select(InputOf).OfType<AudioConversionInput>().ToList();
        if (inputs.Count == 0)
            return "Add audio files to the Audio tab to convert them.";
        return CommandList(tools, $"{options.Format.Name}, {options.Quality.Label}", options.Parallel,
            inputs.Select(i => AudioConversion.Arguments(i, options, AudioConversion.OutputPathFor(i.Path, options))));
    }

    /// <summary>Asks for the options and converts the Audio tab's files.</summary>
    public override async Task RunAsync(FfmpegTools tools)
    {
        var files = owner.AudioFiles.ToList();
        if (files.Count == 0)
        {
            Bar.ShowResult("Add audio files to the Audio tab first.", failed: true);
            return;
        }
        // A file still being analyzed has no stream to convert yet; it isn't one that can't be read.
        if (files.Any(f => f.Status == SourceStatus.Analyzing))
        {
            Bar.ShowResult("Some audio files are still being analyzed; try again in a moment.", failed: true);
            return;
        }
        var inputs = files.Select(f => (File: f, Input: InputOf(f))).ToList();
        var ready = inputs.Where(i => i.Input is not null).ToList();
        if (ready.Count == 0)
        {
            Bar.ShowResult("None of the audio files can be read.", failed: true);
            return;
        }
        if (owner.View is not { } view)
            return;
        var encoders = await FfmpegEncoders.OfTypeAsync(tools, EncoderType.Audio);
        var dialog = new ConvertAudioViewModel(ready.Count, encoders, App.Settings, Path.GetDirectoryName(ready[0].File.Path));
        if (await view.AskAudioConversionAsync(dialog) is not { } options)
            return;
        // The project is read-only while files convert, so no other tool may be working on it.
        using var tool = owner.ToolSlot.TryStart(ToolKind.ConvertAudio);
        if (tool is null)
        {
            Bar.ShowResult(owner.ToolSlot.Current!.BusyMessage, failed: true);
            return;
        }

        foreach (var (file, input) in inputs)
        {
            file.ClearConversion();
            if (input is null)
                file.ApplyConversion(new BatchUpdate(file.Id, BatchState.Failed, 0, null, "can't be read"));
        }
        var byId = ready.ToDictionary(r => r.File.Id, r => r.File);
        var count = ready.Count;
        await RunBatchAsync($"Converting {count} audio file{(count == 1 ? "" : "s")}", "Convert audio", count, Texts,
            (session, progress) => AudioConversion.ConvertAsync([.. ready.Select(r => r.Input!)], options, tools, session, progress),
            (saved, took) => $"✓ Converted {saved} to {options.Format.Name} in {took}",
            u =>
            {
                if (byId.TryGetValue(u.Id, out var file))
                    file.ApplyConversion(u);
            });
    }
}
