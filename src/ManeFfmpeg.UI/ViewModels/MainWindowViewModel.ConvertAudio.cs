using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Convert audio works on the Audio tab's files (<see cref="AudioConversionController"/>), so the Files panel stays on
/// that tab while it's the export button's mode.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The Files panel was switched to the Audio tab by Convert audio (not by the user), so leaving it switches back.</summary>
    private bool _audioTabForConvert;

    /// <summary>Convert audio works on the Audio tab, so the Files panel stays there while it's the export button's mode.</summary>
    internal void OnConvertModeChanged(bool on)
    {
        if (on)
        {
            _audioTabForConvert = FilesTab != FileKind.Audio;
            FilesTab = FileKind.Audio;
        }
        else
        {
            if (_audioTabForConvert && FilesTab == FileKind.Audio)
                FilesTab = FileKind.Video;
            _audioTabForConvert = false;
        }
    }

    partial void OnFilesTabChanged(FileKind value)
    {
        if (value != FileKind.Audio && Export is { IsConvertMode: true })
            FilesTab = FileKind.Audio;
    }
}
