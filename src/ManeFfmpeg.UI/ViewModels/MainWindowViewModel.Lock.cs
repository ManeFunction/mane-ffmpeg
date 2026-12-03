using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// The timeline is read-only while a tool (the clipping check, the de-sync repair or Convert audio) holds
/// <see cref="ToolSlot"/>: the project can't be edited (no commits, undo or redo, no dragging on the timeline), but it can
/// still be played, seeked, zoomed and selected, and the Selection panel shows the selected clips' settings.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The one tool that may run at a time.</summary>
    public ToolSlot ToolSlot { get; } = new();

    /// <summary>A tool is running, so the project can't be edited.</summary>
    public bool IsTimelineLocked => ToolSlot.IsBusy;

    public bool IsTimelineEditable => !IsTimelineLocked;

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

    private bool _wasLocked;

    /// <summary>A tool started or ended, or its progress changed.</summary>
    private void OnToolSlotChanged()
    {
        OnPropertyChanged(nameof(IsScanningClipping));
        OnPropertyChanged(nameof(ClipScanText));
        OnPropertyChanged(nameof(ClipScanEnabled));
        OnPropertyChanged(nameof(IsRepairingDesync));
        OnPropertyChanged(nameof(RepairDesyncText));
        OnPropertyChanged(nameof(RepairDesyncEnabled));
        OnPropertyChanged(nameof(ToolsText));
        if (_wasLocked != IsTimelineLocked)
        {
            _wasLocked = IsTimelineLocked;
            OnTimelineLockChanged();
        }
    }

    private void OnTimelineLockChanged()
    {
        if (IsTimelineLocked)
        {
            // Nothing may be left half-edited: an open crop is closed, a dragged audio file goes back.
            if (Preview.IsCropping)
                Preview.FinishCropCommand.Execute(null);
            AudioDrag.Cancel();
        }
        // The history refuses changes itself, whichever code path asks.
        History.IsLocked = IsTimelineLocked;
        OnPropertyChanged(nameof(IsTimelineLocked));
        OnPropertyChanged(nameof(IsTimelineEditable));
        Preview.OnTimelineLockChanged();
        // Every command asks again whether it may run: those that change the project check IsTimelineEditable, and a
        // new one needs no list to be kept in step with it.
        foreach (var command in Commands.Select(p => (IRelayCommand)p.GetValue(this)!))
            command.NotifyCanExecuteChanged();
        Timeline.Invalidate();
    }

    /// <summary>The window's commands (the generated <c>…Command</c> properties).</summary>
    private static readonly PropertyInfo[] Commands = [.. typeof(MainWindowViewModel).GetProperties()
        .Where(p => typeof(IRelayCommand).IsAssignableFrom(p.PropertyType) && p.GetIndexParameters().Length == 0)];

    /// <summary>
    /// Says why an edit was refused when the timeline is locked; true when it may go ahead.
    /// </summary>
    internal bool EnsureEditable()
    {
        if (!IsTimelineLocked)
            return true;
        StatusMessage = ToolSlot.Current!.LockedMessage;
        return false;
    }
}
