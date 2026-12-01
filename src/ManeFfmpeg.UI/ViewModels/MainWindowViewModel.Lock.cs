using CommunityToolkit.Mvvm.Input;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// The timeline is read-only while a tool (the clipping check or the de-sync repair) works on the project: the project
/// can't be edited (no commits, undo or redo, no dragging on the timeline), but it can still be played, seeked,
/// zoomed and selected, and the Selection panel shows the selected clips' settings.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>A tool is running, so the project can't be edited.</summary>
    public bool IsTimelineLocked => IsScanningClipping || IsRepairingDesync;

    public bool IsTimelineEditable => !IsTimelineLocked;

    private string LockedMessage => IsScanningClipping
        ? "The timeline is read-only while clipping is checked; cancel the check in Tools to edit."
        : "The timeline is read-only while de-sync is repaired; cancel the repair in Tools to edit.";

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
