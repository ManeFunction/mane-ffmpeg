using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Tests;

public class ConvertAudioViewModelTests
{
    private static ConvertAudioViewModel Dialog() =>
        new(2, null, new SettingsStore(Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.json")), "/music");

    /// <summary>Like the dialog's ComboBoxes: replacing a list clears its selection.</summary>
    private static ConvertAudioViewModel WithComboBoxes(ConvertAudioViewModel dialog)
    {
        dialog.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(dialog.Qualities))
                dialog.SelectedQuality = null;
            else if (e.PropertyName == nameof(dialog.SampleRates))
                dialog.SelectedSampleRate = null;
        };
        return dialog;
    }

    [Theory]
    [InlineData("mp2")]
    [InlineData("flac")]
    [InlineData("opus")]
    public void Choosing_a_format_leaves_a_quality_and_a_rate_selected(string formatId)
    {
        var dialog = WithComboBoxes(Dialog());
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == formatId);
        Assert.Equal(dialog.SelectedFormat.Format.Qualities[dialog.SelectedFormat.Format.DefaultQuality], dialog.SelectedQuality);
        Assert.NotNull(dialog.SelectedSampleRate);
        Assert.True(dialog.ConvertCommand.CanExecute(null));
    }

    [Fact]
    public void A_low_rate_offers_and_selects_only_bitrates_it_allows()
    {
        var dialog = WithComboBoxes(Dialog());
        dialog.SelectedFormat = dialog.Formats.First(f => f.Format.Id == "mp2");
        dialog.SelectedSampleRate = dialog.SampleRates.First(r => r.Value == 22050);
        Assert.All(dialog.Qualities, q => Assert.True(q.Kbps <= 160));
        Assert.Equal(160, dialog.SelectedQuality!.Kbps);

        // Back to a rate that allows more: the choice stays.
        dialog.SelectedSampleRate = dialog.SampleRates.First(r => r.Value == 48000);
        Assert.Equal(160, dialog.SelectedQuality!.Kbps);
        Assert.Contains(dialog.Qualities, q => q.Kbps == 384);
    }

    [Fact]
    public void A_relative_folder_is_refused_with_a_reason()
    {
        var dialog = Dialog();
        dialog.NextToSource = false;
        dialog.OutputFolder = "out";
        Assert.False(dialog.ConvertCommand.CanExecute(null));
        Assert.NotNull(dialog.FolderHint);
        dialog.OutputFolder = "~/Music";
        Assert.True(dialog.ConvertCommand.CanExecute(null));
        Assert.Null(dialog.FolderHint);
    }
}
