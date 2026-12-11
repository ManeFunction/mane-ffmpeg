using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>A format in the Export frames dialog; one the user's ffmpeg can't write is listed but can't be chosen to save.</summary>
public sealed record ImageFormatChoice(ImageFormat Format, bool Available)
{
    public string Label => Available ? Format.DisplayName : $"{Format.DisplayName} — not in your ffmpeg";

    public string Group => Format.Lossless ? "Lossless" : "Lossy";
}

/// <summary>
/// The Export frames dialog: picture format, quality, size, whether the project's crop applies and the folder the
/// pictures go to. Its choices are remembered for the next save.
/// </summary>
public sealed partial class SaveFramesViewModel : ViewModelBase
{
    private readonly SettingsStore _settings;

    /// <param name="encoders">The video encoders ffmpeg has; null or empty when unknown (every format is offered).</param>
    /// <param name="hasCrop">The project has a crop, which the pictures may take too.</param>
    public SaveFramesViewModel(int frameCount, IReadOnlySet<string>? encoders, SettingsStore settings, bool hasCrop, string? suggestedFolder)
    {
        _settings = settings;
        FrameCount = frameCount;
        HasCrop = hasCrop;
        Formats = [.. FrameExport.Formats.Select(f => new ImageFormatChoice(f, encoders is not { Count: > 0 } || encoders.Contains(f.Encoder)))];

        var last = settings.Current.LastFrameExport;
        OutputFolder = last?.OutputFolder ?? suggestedFolder;
        ApplyCrop = last?.Crop ?? true;
        SelectedSize = Sizes.FirstOrDefault(s => s.Id == last?.SizeId) ?? Sizes[0];
        SelectedFormat = Formats.FirstOrDefault(f => f.Format.Id == last?.FormatId && f.Available)
            ?? Formats.FirstOrDefault(f => f.Available) ?? Formats[0];
        if (last?.FormatId == SelectedFormat.Format.Id)
            SelectedQuality = Qualities.FirstOrDefault(q => q.Label == last.Quality) ?? SelectedQuality;
    }

    public int FrameCount { get; }

    public string Heading => FrameCount == 1 ? "Export 1 frame" : $"Export {FrameCount} frames";

    public IReadOnlyList<ImageFormatChoice> Formats { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityName), nameof(FormatHint), nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial ImageFormatChoice SelectedFormat { get; set; }

    /// <summary>The chosen format's qualities.</summary>
    public IReadOnlyList<ImageQuality> Qualities { get; private set; } = [];

    public string QualityName => SelectedFormat.Format.QualityName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial ImageQuality? SelectedQuality { get; set; }

    public IReadOnlyList<FrameSize> Sizes => FrameExport.Sizes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial FrameSize? SelectedSize { get; set; }

    /// <summary>The project has a crop; otherwise the crop choice is disabled.</summary>
    public bool HasCrop { get; }

    /// <summary>Pictures are cropped like the exported video (when the project has a crop).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(CropChecked))]
    public partial bool ApplyCrop { get; set; }

    /// <summary>The crop box: unchecked while the project has no crop, without forgetting the choice.</summary>
    public bool CropChecked
    {
        get => HasCrop && ApplyCrop;
        set => ApplyCrop = value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? OutputFolder { get; set; }

    /// <summary>Why the typed folder can't be used; null when it can.</summary>
    public string? FolderHint => string.IsNullOrWhiteSpace(OutputFolder) || OutputNaming.FullFolderPath(OutputFolder) is not null
        ? null
        : "Type the folder's full path (“~” is your home folder), or choose one.";

    public string FormatHint => SelectedFormat switch
    {
        { Available: false } => "Your ffmpeg can't write this format; choose another one or install a full ffmpeg build.",
        { Format.Lossless: true } => "Lossless: the frame is kept exactly as decoded (bigger files).",
        _ => "Lossy: smaller files, at the quality chosen.",
    };

    public string Summary =>
        $"{SelectedFormat.Format.Name}, {SelectedQuality?.Label}" +
        (SelectedSize?.Filter is null ? "" : $", {SelectedSize.Label.ToLowerInvariant()}") +
        (HasCrop && ApplyCrop ? ", cropped" : "") +
        $" → .{SelectedFormat.Format.Extension}";

    /// <summary>Asks for a folder (set by the window).</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Closes the dialog with the chosen options, or null when cancelled (set by the window).</summary>
    public Action<FrameExportOptions?>? RequestClose { get; set; }

    // A ComboBox clears its selection when its list is replaced, so the list is replaced before its selection is set.
    partial void OnSelectedFormatChanged(ImageFormatChoice value)
    {
        var format = value.Format;
        Qualities = format.Qualities;
        OnPropertyChanged(nameof(Qualities));
        SelectedQuality = format.Qualities[Math.Clamp(format.DefaultQuality, 0, format.Qualities.Count - 1)];
    }

    private bool CanSave => SelectedFormat.Available && SelectedQuality is not null && SelectedSize is not null
        && OutputNaming.FullFolderPath(OutputFolder) is not null;

    [RelayCommand]
    private async Task ChooseFolder()
    {
        if (PickFolder is not null && await PickFolder() is { } folder)
            OutputFolder = folder;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (SelectedQuality is not { } quality || SelectedSize is not { } size || OutputNaming.FullFolderPath(OutputFolder) is not { } folder)
            return;
        var options = new FrameExportOptions(SelectedFormat.Format, quality, size, ApplyCrop, folder);
        _settings.Update(s => s with { LastFrameExport = FrameExport.ToChoice(options) });
        RequestClose?.Invoke(options);
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(null);
}
