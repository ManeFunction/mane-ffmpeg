using ManeFfmpeg.Core.Model;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

/// <summary>An open project behind its window: what counts as unsaved work, and saving it.</summary>
public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-project").FullName;
    private readonly TestWindow _window = new();
    private readonly MainWindowViewModel _project;

    public MainWindowViewModelTests() => _project = new MainWindowViewModel { View = _window };

    public void Dispose()
    {
        _project.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static readonly SourceMedia Video = new() { Id = "v", Path = "/m/v.mp4" };

    private static readonly ProjectState OneSource = ProjectState.Empty with { Sources = [Video] };

    [Fact]
    public async Task Imported_files_and_an_emptied_project_are_unsaved_work()
    {
        Assert.False(_project.HasUnsavedWork);
        // Files alone, before any clip.
        _project.Commit(OneSource);
        Assert.True(_project.HasUnsavedWork);
        _project.UndoCommand.Execute(null);
        Assert.False(_project.HasUnsavedWork);

        _project.Commit(OneSource);
        _window.SavePath = Path.Combine(_dir, "a.mfvp");
        Assert.True(await _project.SaveAsync(saveAs: false));
        Assert.False(_project.HasUnsavedWork);
        _project.Commit(ProjectState.Empty);
        Assert.True(_project.HasUnsavedWork);
    }
}
