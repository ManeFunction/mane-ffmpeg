using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

/// <summary>A main window that answers pickers and questions from a script and remembers what it was asked.</summary>
internal sealed class TestWindow : IMainWindowView
{
    public string? SavePath { get; set; }
    public string? ProjectToOpen { get; set; }
    public string? Output { get; set; }
    public IReadOnlyList<string> Media { get; set; } = [];

    /// <summary>The button each question gets, by its title; the last one (Cancel) for the rest.</summary>
    public Func<string, int?> Answer { get; set; } = _ => null;

    /// <summary>Runs when the layout is asked for: while a project is being saved.</summary>
    public Action LayoutCaptured { get; set; } = () => { };

    public List<string> Asked { get; } = [];

    public Task<IReadOnlyList<string>> PickMediaAsync() => Task.FromResult(Media);
    public Task<IReadOnlyList<string>> PickAudioAsync() => Task.FromResult(Media);
    public Task<string?> PickProjectToOpenAsync() => Task.FromResult(ProjectToOpen);
    public Task<string?> PickProjectSavePathAsync(string suggestedName) => Task.FromResult(SavePath);
    public void OpenNewWindow() { }

    public List<string> Opened { get; } = [];

    public Task OpenProjectAsync(string path)
    {
        Opened.Add(path);
        return Task.CompletedTask;
    }

    public Task<string?> PickOutputPathAsync(string suggestedPath) => Task.FromResult(Output);
    public Task<string?> PickFileAsync(string title) => Task.FromResult<string?>(null);

    public Task<int> AskAsync(string title, string message, params string[] buttons)
    {
        Asked.Add(title);
        return Task.FromResult(Answer(title) ?? buttons.Length - 1);
    }

    public Task<AudioConversionOptions?> AskAudioConversionAsync(ConvertAudioViewModel dialog) => Task.FromResult<AudioConversionOptions?>(null);
    public Task<FrameExportOptions?> AskFrameExportAsync(ExportFramesViewModel dialog) => Task.FromResult<FrameExportOptions?>(null);
    public ProjectLayout CaptureLayout()
    {
        LayoutCaptured();
        return new ProjectLayout();
    }
    public void ShowPresets(PresetKind kind) { }
    public void ShowSettings() { }
    public void RevealInFileManager(string path) { }
}
