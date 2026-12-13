using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Frame marks for Export frames: in that mode of the export button, M (or the timeline bar's button) marks the frame
/// under the playhead, or unmarks it, and the marks are drawn orange on the timeline. Marks are part of the project:
/// they're undoable and saved with it.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The export button saves frames, so the timeline shows the marks and M marks frames.</summary>
    public bool IsFramesMode => Export is { IsFramesMode: true };

    /// <summary>The frame the preview shows at the playhead; null while its video isn't analyzed.</summary>
    public FrameMark? FrameAtPlayhead => FrameMarkEditor.FrameAt(State.Timeline, Timeline.Playhead, GridOf);

    /// <summary>The frame at the playhead is marked.</summary>
    public bool IsFrameMarked => FrameAtPlayhead is { } frame && State.FrameMarks.Contains(frame);

    /// <summary>Counts finished video analyses, which can place marks that had no frame rate yet.</summary>
    private int _analyses;

    /// <summary>The placed marks for one project state and analysis count, so painting and playhead moves reuse them.</summary>
    private (ProjectState State, int Analyses, IReadOnlyList<PlacedFrameMark> Marks)? _placedFrameMarks;

    /// <summary>The marks the timeline plays, where it plays them.</summary>
    public IReadOnlyList<PlacedFrameMark> PlacedFrameMarks
    {
        get
        {
            if (_placedFrameMarks is { } cached && ReferenceEquals(cached.State, State) && cached.Analyses == _analyses)
                return cached.Marks;
            var marks = FrameMarkEditor.Placed(State, GridOf);
            _placedFrameMarks = (State, _analyses, marks);
            return marks;
        }
    }

    public string FrameMarkText => IsFrameMarked ? "Unmark frame (M)" : "Mark frame (M)";

    public string FrameMarksText => PlacedFrameMarks.Count switch
    {
        0 => "No frames marked",
        1 => "1 frame marked",
        var n => $"{n} frames marked",
    };

    private bool CanMarkFrame => IsTimelineEditable && HasClips;

    /// <summary>Marks the frame at the playhead, or unmarks it.</summary>
    [RelayCommand(CanExecute = nameof(CanMarkFrame))]
    private void ToggleFrameMark()
    {
        if (FrameAtPlayhead is not { } frame)
        {
            StatusMessage = HasClips ? "This video is still being analyzed; mark its frames in a moment." : "Add videos to the timeline first.";
            return;
        }
        var marked = State.FrameMarks.Contains(frame);
        if (!Commit(State with { FrameMarks = FrameMarkEditor.Toggle(State.FrameMarks, frame) }))
            return;
        StatusMessage = marked ? "Frame unmarked." : "Frame marked; the export button saves the marked frames.";
    }

    private bool CanClearFrameMarks => IsTimelineEditable && State.FrameMarks.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearFrameMarks))]
    private void ClearFrameMarks()
    {
        if (Commit(State with { FrameMarks = [] }))
            StatusMessage = "Frame marks cleared (Undo brings them back).";
    }

    /// <summary>The marks, the playhead or a video's analysis changed: the mark button and counts follow.</summary>
    internal void OnFrameMarksChanged()
    {
        if (!IsFramesMode)
            return;
        OnPropertyChanged(nameof(IsFrameMarked));
        OnPropertyChanged(nameof(FrameMarkText));
        OnPropertyChanged(nameof(FrameMarksText));
        ToggleFrameMarkCommand.NotifyCanExecuteChanged();
        ClearFrameMarksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The export button switched to or from Export frames: the marks show or hide.</summary>
    internal void OnFramesModeChanged()
    {
        OnPropertyChanged(nameof(IsFramesMode));
        OnFrameMarksChanged();
        Timeline.Invalidate();
    }
}
