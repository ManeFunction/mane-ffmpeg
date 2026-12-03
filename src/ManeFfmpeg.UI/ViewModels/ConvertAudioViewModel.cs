using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>A format in the Convert audio dialog; one the user's ffmpeg can't write is listed but can't be chosen to convert.</summary>
public sealed record AudioFormatChoice(AudioFormat Format, bool Available)
{
    public string Label => Available ? Format.DisplayName : $"{Format.DisplayName} — not in your ffmpeg";

    public string Group => Format.Lossless ? "Lossless" : "Lossy";
}

/// <summary>A choice that is either a number or "as the source" (null).</summary>
public sealed record OptionalNumber(int? Value, string Label);

/// <summary>
/// The Convert audio dialog: format, quality, sample rate, channels, where the files go and how many convert at
/// once. Its choices are remembered for the next conversion.
/// </summary>
public sealed partial class ConvertAudioViewModel : ViewModelBase
{
    private static readonly OptionalNumber SameRate = new(null, "As the source");

    public static IReadOnlyList<OptionalNumber> ChannelChoices { get; } =
        [new(null, "As the source"), new(1, "Mono"), new(2, "Stereo")];

    private readonly SettingsStore _settings;

    /// <param name="encoders">The encoders ffmpeg has; null when unknown (every format is offered).</param>
    public ConvertAudioViewModel(int fileCount, IReadOnlySet<string>? encoders, SettingsStore settings, string? suggestedFolder)
    {
        _settings = settings;
        FileCount = fileCount;
        Formats = [.. AudioConversion.Formats.Select(f => new AudioFormatChoice(f,
            encoders is not { Count: > 0 } || f.Encoders.All(encoders.Contains)))];
        ParallelLimit = Math.Clamp(Environment.ProcessorCount, 1, AudioConversion.MaxParallel);

        var last = settings.Current.LastAudioConversion;
        OutputFolder = last?.OutputFolder ?? suggestedFolder;
        NextToSource = last?.OutputFolder is null;
        Parallel = last is { Parallel: > 0 } ? Math.Min(last.Parallel, ParallelLimit) : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        SelectedChannels = ChannelChoices.FirstOrDefault(c => c.Value == last?.Channels) ?? ChannelChoices[0];
        SelectedFormat = Formats.FirstOrDefault(f => f.Format.Id == last?.FormatId && f.Available)
            ?? Formats.FirstOrDefault(f => f.Format.Id == "mp3" && f.Available) ?? Formats.FirstOrDefault(f => f.Available) ?? Formats[0];
        if (last?.FormatId == SelectedFormat.Format.Id)
        {
            SelectedQuality = Qualities.FirstOrDefault(q => q.Label == last.Quality) ?? SelectedQuality;
            SelectedSampleRate = SampleRates.FirstOrDefault(r => r.Value == last.SampleRate) ?? SampleRates[0];
        }
    }

    public int FileCount { get; }

    public string Heading => FileCount == 1 ? "Convert 1 audio file" : $"Convert {FileCount} audio files";

    public IReadOnlyList<AudioFormatChoice> Formats { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Qualities), nameof(SampleRates), nameof(QualityName), nameof(FormatHint), nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    public partial AudioFormatChoice SelectedFormat { get; set; }

    /// <summary>The format's qualities that work at the chosen sample rate (MP3 and MP2 allow less bitrate below 32 kHz).</summary>
    public IReadOnlyList<AudioQuality> Qualities => SelectedFormat.Format.QualitiesAt(SelectedSampleRate?.Value);

    public string QualityName => SelectedFormat.Format.QualityName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    public partial AudioQuality? SelectedQuality { get; set; }

    public IReadOnlyList<OptionalNumber> SampleRates =>
    [
        SameRate,
        .. (SelectedFormat.Format.SampleRates ?? [8000, 11025, 16000, 22050, 32000, 44100, 48000, 88200, 96000, 192000])
            .Select(r => new OptionalNumber(r, string.Create(CultureInfo.InvariantCulture, $"{r / 1000.0:0.###} kHz"))),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(Qualities))]
    public partial OptionalNumber? SelectedSampleRate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial OptionalNumber SelectedChannels { get; set; }

    /// <summary>Each file is saved in its own folder; otherwise all go to <see cref="OutputFolder"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesFolder), nameof(FolderHint))]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    public partial bool NextToSource { get; set; }

    public bool UsesFolder
    {
        get => !NextToSource;
        set => NextToSource = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderHint))]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    public partial string? OutputFolder { get; set; }

    /// <summary>Why the typed folder can't be used; null when it can (or isn't used).</summary>
    public string? FolderHint => NextToSource || string.IsNullOrWhiteSpace(OutputFolder) || OutputNaming.FullFolderPath(OutputFolder) is not null
        ? null
        : "Type the folder's full path (“~” is your home folder), or choose one.";

    public int ParallelLimit { get; }

    [ObservableProperty]
    public partial int Parallel { get; set; }

    public string FormatHint => SelectedFormat switch
    {
        { Available: false } => "Your ffmpeg can't write this format; choose another one or install a full ffmpeg build.",
        { Format.Lossless: true } => "Lossless: the sound is kept exactly (converting a lossy file to it only makes it bigger).",
        _ => "Lossy: smaller files; each lossy conversion loses a little quality.",
    };

    public string Summary =>
        $"{SelectedFormat.Format.Name}, {SelectedQuality?.Label}" +
        (SelectedSampleRate?.Value is null ? "" : $", {SelectedSampleRate.Label}") +
        (SelectedChannels.Value is null ? "" : $", {SelectedChannels.Label.ToLowerInvariant()}") +
        $" → .{SelectedFormat.Format.Extension}";

    /// <summary>Asks for a folder (set by the window).</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Closes the dialog with the chosen options, or null when cancelled (set by the window).</summary>
    public Action<AudioConversionOptions?>? RequestClose { get; set; }

    partial void OnSelectedFormatChanged(AudioFormatChoice value)
    {
        var format = value.Format;
        // A rate the new format takes is kept; otherwise "as the source", which ffmpeg fits to the encoder itself.
        var rate = SelectedSampleRate?.Value;
        SelectedSampleRate = SampleRates.FirstOrDefault(r => r.Value == rate) ?? SampleRates[0];
        SelectedQuality = format.Qualities[Math.Clamp(format.DefaultQuality, 0, format.Qualities.Count - 1)];
        FitQuality();
    }

    partial void OnSelectedSampleRateChanged(OptionalNumber? value) => FitQuality();

    /// <summary>A quality the rate doesn't allow becomes the highest bitrate it does.</summary>
    private void FitQuality()
    {
        if (SelectedQuality is { } quality && !Qualities.Contains(quality))
            SelectedQuality = Qualities.Where(q => q.Kbps is not null).MaxBy(q => q.Kbps) ?? Qualities.FirstOrDefault();
    }

    private bool CanConvert => SelectedFormat.Available && SelectedQuality is not null
        && (NextToSource || OutputNaming.FullFolderPath(OutputFolder) is not null);

    [RelayCommand]
    private async Task ChooseFolder()
    {
        if (PickFolder is null)
            return;
        if (await PickFolder() is { } folder)
        {
            OutputFolder = folder;
            NextToSource = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConvert))]
    private void Convert()
    {
        if (SelectedQuality is not { } quality)
            return;
        var folder = NextToSource ? null : OutputNaming.FullFolderPath(OutputFolder);
        var options = new AudioConversionOptions(SelectedFormat.Format, quality, SelectedSampleRate?.Value, SelectedChannels.Value,
            folder, Math.Clamp(Parallel, 1, ParallelLimit));
        _settings.Update(s => s with
        {
            LastAudioConversion = new AudioConversionChoice
            {
                FormatId = options.Format.Id,
                Quality = quality.Label,
                SampleRate = options.SampleRate,
                Channels = options.Channels,
                OutputFolder = folder,
                Parallel = options.Parallel,
            },
        });
        RequestClose?.Invoke(options);
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(null);
}

/// <summary>Converters for the Convert audio dialog.</summary>
public static class ConvertAudioWindowConverters
{
    /// <summary>A format ffmpeg can't write is shown faded.</summary>
    public static Avalonia.Data.Converters.FuncValueConverter<bool, double> AvailableOpacity { get; } = new(available => available ? 1 : 0.5);
}
