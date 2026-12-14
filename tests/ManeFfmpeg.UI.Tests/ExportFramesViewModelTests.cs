using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

public class ExportFramesViewModelTests
{
    private static ImageFormatSupport Support(params string[] encoders) => new(encoders.ToHashSet());

    /// <summary>Fully qualified on every system: "/videos" alone is not on Windows, where it lacks a drive.</summary>
    private static readonly string Videos = Path.GetFullPath("/videos");

    private static readonly string Pictures = Path.GetFullPath("/pictures");

    private static SettingsStore Settings() => new(Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.json"));

    [Fact]
    public void Formats_ffmpeg_can_t_write_are_listed_but_can_t_be_saved()
    {
        var dialog = new ExportFramesViewModel(3, Support("png", "mjpeg"), Settings(), hasCrop: false, Videos);
        Assert.Equal("Export 3 frames", dialog.Heading);
        Assert.Equal(FrameExport.Formats.Count, dialog.Formats.Count);
        Assert.Equal("png", dialog.SelectedFormat.Format.Id);
        Assert.True(dialog.SaveCommand.CanExecute(null));
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "webp");
        Assert.False(dialog.SelectedFormat.Available);
        Assert.False(dialog.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void WebP_and_JPEG_XL_come_last()
    {
        var dialog = new ExportFramesViewModel(1, null, Settings(), hasCrop: false, Videos);
        Assert.Equal(["webp", "jxl"], dialog.Formats.TakeLast(2).Select(f => f.Format.Id));
    }

    [Fact]
    public async Task Installing_an_ffmpeg_with_every_format_makes_the_chosen_one_available()
    {
        var dialog = new ExportFramesViewModel(1, new ImageFormatSupport(new HashSet<string> { "png" }, CanInstall: true), Settings(),
            hasCrop: false, Videos);
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "jxl");
        dialog.SelectedQuality = dialog.Qualities[0];
        Assert.True(dialog.ShowInstallFormats);
        Assert.Contains("install an ffmpeg that can", dialog.FormatHint);

        dialog.InstallFormatsAsync = () => Task.FromResult<ImageFormatSupport?>(Support("png", "libwebp", "libjxl"));
        await dialog.InstallFormatsCommand.ExecuteAsync(null);
        Assert.Equal("jxl", dialog.SelectedFormat.Format.Id);
        Assert.True(dialog.SelectedFormat.Available);
        Assert.Equal(dialog.Qualities[0], dialog.SelectedQuality);
        Assert.False(dialog.ShowInstallFormats);
        Assert.True(dialog.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void Without_an_installer_the_hint_says_how_to_get_the_format()
    {
        var dialog = new ExportFramesViewModel(1, new ImageFormatSupport(new HashSet<string> { "png" }, Hint: "Install your distribution's ffmpeg."),
            Settings(), hasCrop: false, Videos);
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "webp");
        Assert.False(dialog.ShowInstallFormats);
        Assert.EndsWith("Install your distribution's ffmpeg.", dialog.FormatHint);
    }

    [Fact]
    public void Choosing_a_format_selects_its_default_quality()
    {
        var dialog = new ExportFramesViewModel(1, null, Settings(), hasCrop: true, Videos);
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "jpeg");
        Assert.Equal(dialog.SelectedFormat.Format.Qualities[dialog.SelectedFormat.Format.DefaultQuality], dialog.SelectedQuality);
        Assert.Equal(dialog.SelectedFormat.Format.Qualities, dialog.Qualities);
        Assert.EndsWith(", cropped → .jpg", dialog.Summary);
    }

    [Fact]
    public void The_choices_are_remembered_for_the_next_save()
    {
        var settings = Settings();
        var dialog = new ExportFramesViewModel(1, null, settings, hasCrop: true, Videos);
        FrameExportOptions? chosen = null;
        dialog.RequestClose = o => chosen = o;
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "tiff");
        dialog.SelectedQuality = dialog.Qualities[1];
        dialog.SelectedSize = dialog.Sizes.First(s => s.Id == "w1920");
        dialog.ApplyCrop = false;
        dialog.OutputFolder = Pictures;
        dialog.SaveCommand.Execute(null);
        Assert.NotNull(chosen);

        var next = new ExportFramesViewModel(2, null, settings, hasCrop: true, Path.GetFullPath("/elsewhere"));
        Assert.Equal("tiff", next.SelectedFormat.Format.Id);
        Assert.Equal(dialog.Qualities[1], next.SelectedQuality);
        Assert.Equal("w1920", next.SelectedSize!.Id);
        Assert.False(next.ApplyCrop);
        Assert.Equal(Pictures, next.OutputFolder);
    }

    [Fact]
    public void A_relative_folder_is_refused_with_a_reason()
    {
        var dialog = new ExportFramesViewModel(1, null, Settings(), hasCrop: false, null);
        Assert.False(dialog.SaveCommand.CanExecute(null));
        dialog.OutputFolder = "out";
        Assert.False(dialog.SaveCommand.CanExecute(null));
        Assert.NotNull(dialog.FolderHint);
        dialog.OutputFolder = "~/Pictures";
        Assert.True(dialog.SaveCommand.CanExecute(null));
        Assert.Null(dialog.FolderHint);
    }
}
