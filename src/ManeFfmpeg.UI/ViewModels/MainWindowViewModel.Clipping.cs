using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// The clipping scan: the whole timeline's audio, mixed exactly as it would be exported (clip, A1/A2 and A2 clip
/// volumes), checked for samples at full scale. The clipped stretches are marked red on the timeline; once the project
/// changes they stay as faded marks until the next scan (undoing back to the scanned state makes them current again).
/// While marks are shown the button clears them instead of scanning.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private ProjectState? _clipScanState;

    /// <summary>The last scan's clipped stretches, in timeline time; empty before any scan.</summary>
    public IReadOnlyList<ClipRange> ClipMarks
    {
        get;
        private set
        {
            field = value;
            OnPropertyChanged(nameof(HasClipMarks));
            OnPropertyChanged(nameof(ClipScanText));
            OnPropertyChanged(nameof(ClipScanEnabled));
            OnPropertyChanged(nameof(ClipScanTip));
        }
    } = [];

    /// <summary>The timeline shows marks from a scan, so the button clears them.</summary>
    public bool HasClipMarks => ClipMarks.Count > 0;

    /// <summary>Scanning needs clips and no other tool running; clearing stays possible even after every clip is deleted.</summary>
    public bool ClipScanEnabled => IsScanningClipping || HasClipMarks || (HasClips && !ToolSlot.IsBusy);

    /// <summary>The marks describe the project as it is now (nothing changed since the scan).</summary>
    public bool ClipMarksCurrent => ReferenceEquals(_clipScanState, State) || Equals(_clipScanState, State);

    public bool IsScanningClipping => ToolSlot.IsRunning(ToolKind.ClippingCheck);

    public string ClipScanText => IsScanningClipping
        ? $"Scanning {ToolSlot.Current!.PercentText}… ✕"
        : HasClipMarks ? "Clear clipping" : "Check clipping";

    public string ClipScanTip => HasClipMarks
        ? "Remove the clipping marks from the timeline."
        : "Check the whole timeline's audio for clipping at the current clip and track volumes (as it would be exported). " +
          "Clipped places are marked red on the timeline; click again while it runs to cancel.";

    /// <summary>Starts a scan, cancels the one running, or clears the marks a finished one left.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ScanClipping()
    {
        if (HasClipMarks && !IsScanningClipping)
        {
            ForgetClipMarks();
            Timeline.Invalidate();
            StatusMessage = "Clipping marks cleared.";
            return;
        }
        if (await ToolsForAsync(ToolKind.ClippingCheck) is not { } tools)
            return;
        var state = State;
        AudioScanPlan? plan;
        try
        {
            plan = ExportPlanner.AudioScan(state, Media);
        }
        catch (ExportPlanException ex)
        {
            StatusMessage = "Can't check clipping: " + ex.Message;
            return;
        }
        if (plan is null)
        {
            StatusMessage = "The timeline has no audio to check.";
            return;
        }

        var started = DateTime.UtcNow;
        var report = await ToolSlot.RunAsync(ToolKind.ClippingCheck, "Clipping check",
            "Checking the mix for clipping… The timeline is read-only until it finishes.", message => StatusMessage = message,
            tool => new ClippingScanner(tools).ScanAsync(plan, new Progress<double>(p => tool.Progress = p), tool.Token));
        if (report is null)
            return;
        ClipMarks = report.Ranges;
        _clipScanState = state;
        Timeline.Invalidate();
        StatusMessage = ClipScanMessage(report, DateTime.UtcNow - started);
    }

    internal static string ClipScanMessage(ClippingReport report, TimeSpan took)
    {
        var peak = double.IsNegativeInfinity(report.PeakDb) ? "silent" : string.Create(CultureInfo.InvariantCulture, $"peak {report.PeakDb:+0.0;−0.0;0.0} dBFS");
        var time = string.Create(CultureInfo.InvariantCulture, $"{took.TotalSeconds:0.0} s");
        if (!report.Clips)
            return $"No clipping ({peak}, checked in {time}).";
        var places = report.Ranges.Count == 1 ? "1 place" : $"{report.Ranges.Count} places";
        return $"Clipping in {places}, marked red on the timeline ({peak}, checked in {time}).";
    }

    private void ForgetClipMarks()
    {
        if (IsScanningClipping)
            ToolSlot.Cancel();
        ClipMarks = [];
        _clipScanState = null;
    }
}
