using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

public class SaveFramesViewModelTests
{
    private static SettingsStore Settings() => new(Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.json"));

    [Fact]
    public void Formats_ffmpeg_can_t_write_are_listed_but_can_t_be_saved()
    {
        var dialog = new SaveFramesViewModel(3, new HashSet<string> { "png", "mjpeg" }, Settings(), hasCrop: false, "/videos");
        Assert.Equal("Export 3 frames", dialog.Heading);
        Assert.Equal(FrameExport.Formats.Count, dialog.Formats.Count);
        Assert.Equal("png", dialog.SelectedFormat.Format.Id);
        Assert.True(dialog.SaveCommand.CanExecute(null));
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "webp");
        Assert.False(dialog.SelectedFormat.Available);
        Assert.False(dialog.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void Choosing_a_format_selects_its_default_quality()
    {
        var dialog = new SaveFramesViewModel(1, null, Settings(), hasCrop: true, "/videos");
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "jpeg");
        Assert.Equal(dialog.SelectedFormat.Format.Qualities[dialog.SelectedFormat.Format.DefaultQuality], dialog.SelectedQuality);
        Assert.Equal(dialog.SelectedFormat.Format.Qualities, dialog.Qualities);
        Assert.EndsWith(", cropped → .jpg", dialog.Summary);
    }

    [Fact]
    public void The_choices_are_remembered_for_the_next_save()
    {
        var settings = Settings();
        var dialog = new SaveFramesViewModel(1, null, settings, hasCrop: true, "/videos");
        FrameExportOptions? chosen = null;
        dialog.RequestClose = o => chosen = o;
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "tiff");
        dialog.SelectedQuality = dialog.Qualities[1];
        dialog.SelectedSize = dialog.Sizes.First(s => s.Id == "w1920");
        dialog.ApplyCrop = false;
        dialog.OutputFolder = "/pictures";
        dialog.SaveCommand.Execute(null);
        Assert.NotNull(chosen);

        var next = new SaveFramesViewModel(2, null, settings, hasCrop: true, "/elsewhere");
        Assert.Equal("tiff", next.SelectedFormat.Format.Id);
        Assert.Equal(dialog.Qualities[1], next.SelectedQuality);
        Assert.Equal("w1920", next.SelectedSize!.Id);
        Assert.False(next.ApplyCrop);
        Assert.Equal("/pictures", next.OutputFolder);
    }

    [Fact]
    public void A_relative_folder_is_refused_with_a_reason()
    {
        var dialog = new SaveFramesViewModel(1, null, Settings(), hasCrop: false, null);
        Assert.False(dialog.SaveCommand.CanExecute(null));
        dialog.OutputFolder = "out";
        Assert.False(dialog.SaveCommand.CanExecute(null));
        Assert.NotNull(dialog.FolderHint);
        dialog.OutputFolder = "~/Pictures";
        Assert.True(dialog.SaveCommand.CanExecute(null));
        Assert.Null(dialog.FolderHint);
    }
}
