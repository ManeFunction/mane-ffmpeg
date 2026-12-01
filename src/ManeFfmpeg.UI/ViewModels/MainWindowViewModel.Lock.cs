using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// The timeline is read-only while a tool (the clipping check or the de-sync repair) works on the project: the project
/// can't be edited (no commits, undo or redo, no dragging on the timeline), but it can still be played, seeked,
/// zoomed and selected, and the Selection panel shows the selected clips' settings.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>A tool is running, so the project can't be edited.</summary>
    public bool IsTimelineLocked => IsScanningClipping || IsRepairingDesync || Export is { IsConvertingAudio: true };

    public bool IsTimelineEditable => !IsTimelineLocked;

    private string LockedMessage => IsScanningClipping
        ? "The timeline is read-only while clipping is checked; cancel the check in Tools to edit."
        : IsRepairingDesync
            ? "The timeline is read-only while de-sync is repaired; cancel the repair in Tools to edit."
            : "The project is read-only while audio files are converted; cancel the conversion to edit.";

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

    internal void OnConvertingAudioChanged() => OnTimelineLockChanged();

    partial void OnIsScanningClippingChanged(bool value) => OnTimelineLockChanged();

    partial void OnIsRepairingDesyncChanged(bool value) => OnTimelineLockChanged();

    private void OnTimelineLockChanged()
    {
        if (IsTimelineLocked)
        {
            // Nothing may be left half-edited: an open crop is closed, a dragged audio file goes back.
            if (Preview.IsCropping)
                Preview.FinishCropCommand.Execute(null);
            AudioDrag.Cancel();
        }
        OnPropertyChanged(nameof(IsTimelineLocked));
        OnPropertyChanged(nameof(IsTimelineEditable));
        OnPropertyChanged(nameof(ClipScanEnabled));
        OnPropertyChanged(nameof(RepairDesyncEnabled));
        Preview.OnTimelineLockChanged();
        foreach (var command in EditCommands)
            command.NotifyCanExecuteChanged();
        Timeline.Invalidate();
    }

    /// <summary>Commands that change the project, disabled while the timeline is locked.</summary>
    private IEnumerable<IRelayCommand> EditCommands =>
    [
        UndoCommand, RedoCommand, SplitCommand, DeleteSelectionCommand, RestoreOriginalAudioCommand, ResetVolumeCommand,
        ApplyVolumeToAllCommand, NudgeAudioEarlierCommand, NudgeAudioLaterCommand, NudgeAudioFrameEarlierCommand,
        NudgeAudioFrameLaterCommand, ResetAudioOffsetCommand, ApplyOffsetToSourceCommand, AddMediaCommand, AddAudioCommand,
        AppendSourceCommand, RemoveSourceCommand, RelinkCommand,
    ];

    /// <summary>
    /// Says why an edit was refused when the timeline is locked; true when it may go ahead.
    /// </summary>
    internal bool EnsureEditable()
    {
        if (!IsTimelineLocked)
            return true;
        StatusMessage = LockedMessage;
        return false;
    }
}
