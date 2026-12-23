using System.Collections.ObjectModel;
using System.ComponentModel;
using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>The open project (<see cref="MainWindowViewModel"/>) as its preview and its export both see it.</summary>
public interface IProjectHost
{
    ProjectState State { get; }

    /// <summary>The state changed; raised after the Files panel is in step.</summary>
    event EventHandler? StateChanged;

    SourceCatalog Catalog { get; }

    ObservableCollection<SourceItemViewModel> Sources { get; }

    /// <summary>Where a source can be cut, or null while it isn't analyzed.</summary>
    CutGrid? GridOf(string sourceId);
}

/// <summary>What the export bar and its jobs need from the project.</summary>
public interface IExportHost : IProjectHost, INotifyPropertyChanged
{
    ObservableCollection<SourceItemViewModel> AudioFiles { get; }

    IMainWindowView? View { get; }

    string? FilePath { get; }

    string ProjectName { get; }

    ToolSlot ToolSlot { get; }

    /// <summary>Cuts snap to keyframes, as the chosen preset copies the video.</summary>
    bool SnapToKeyframes { set; }

    /// <summary>The preset or output path changed, which the project file holds.</summary>
    void RefreshDirty();

    void OnConvertModeChanged(bool on);

    void OnFramesModeChanged();
}

/// <summary>What the preview needs from the project.</summary>
public interface IPreviewHost : IProjectHost
{
    TimelineViewModel Timeline { get; }

    UndoStack<ProjectState> History { get; }

    bool HasClips { get; }

    /// <summary>A volume slider is being dragged.</summary>
    bool IsVolumeDragging { get; }

    bool IsTimelineEditable { get; }

    string? StatusMessage { set; }

    /// <summary>Says why an edit was refused when the timeline is locked; true when it may go ahead.</summary>
    bool EnsureEditable();

    bool Commit(ProjectState next);

    void CommitKeepingFit(ProjectState next);

    void OnSelectionChanged();
}
