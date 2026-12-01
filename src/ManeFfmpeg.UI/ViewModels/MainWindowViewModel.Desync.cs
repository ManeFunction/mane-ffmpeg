using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.Core.Editing;
using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// Repair de-sync (Tools menu): reads the packet timestamps of every video's audio the timeline plays, finds the places
/// where they disagree with the samples (gaps, bursts of re-sent audio) and cuts the clips around them
/// (<see cref="DesyncRepair"/>), as one undoable edit. Scans are kept per file version, so repairing again is instant.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _desyncScan;
    private readonly Dictionary<string, AudioBreakReport> _audioBreaks = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepairDesyncText))]
    [NotifyPropertyChangedFor(nameof(RepairDesyncEnabled))]
    [NotifyPropertyChangedFor(nameof(ToolsText))]
    public partial bool IsRepairingDesync { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepairDesyncText))]
    [NotifyPropertyChangedFor(nameof(ToolsText))]
    public partial double DesyncProgress { get; set; }

    public string RepairDesyncText => IsRepairingDesync
        ? string.Create(CultureInfo.InvariantCulture, $"Checking audio {DesyncProgress * 100:0}%… ✕")
        : "Repair de-sync";

    public bool RepairDesyncEnabled => IsRepairingDesync || (HasClips && !IsScanningClipping);

    public const string RepairDesyncTip =
        "Find places where a video's audio timestamps break (gaps, or audio squeezed in twice, as recorders do after a hiccup) " +
        "or where the recorder wrote a stretch twice, and cut and slip the clips around them so the sound stays in sync. Click again while it runs to cancel; Undo reverts it.";

    /// <summary>The Tools button's label: what runs, or just "Tools".</summary>
    public string ToolsText => IsScanningClipping ? ClipScanText : IsRepairingDesync ? RepairDesyncText : "Tools";

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RepairDesync()
    {
        if (_desyncScan is { } running)
        {
            running.Cancel();
            return;
        }
        if (IsScanningClipping)
            return;
        await _app.ToolsLocated;
        if (_app.Tools is not { } tools)
        {
            StatusMessage = _app.ToolsError;
            return;
        }
        var sources = State.Timeline.Clips.Where(c => c.ReplacedAudio is null).Select(c => c.SourceId).Distinct()
            .Select(id => State.Source(id)).OfType<SourceMedia>()
            .Select(s => (Source: s, Info: _catalog.Info(s.Id), Stream: _catalog.Audio(s)))
            .Where(s => s.Info is not null && s.Stream is not null)
            .ToList();
        if (sources.Count == 0)
        {
            StatusMessage = "No clip plays its video's own sound, so there's nothing to repair.";
            return;
        }

        using var cts = new CancellationTokenSource();
        _desyncScan = cts;
        DesyncProgress = 0;
        IsRepairingDesync = true;
        StatusMessage = "Checking the audio timestamps… The timeline is read-only until it finishes.";
        var reports = new Dictionary<string, AudioBreakReport>();
        try
        {
            for (var i = 0; i < sources.Count; i++)
            {
                var (source, info, stream) = sources[i];
                var key = $"{source.Path}\n{info!.Stamp}\n{stream!.Index}";
                if (!_audioBreaks.TryGetValue(key, out var report))
                {
                    var done = i;
                    var progress = new Progress<double>(p => DesyncProgress = (done + p) / sources.Count);
                    report = await new AudioBreakScanner(tools).ScanAsync(source.Path, info, stream, progress, cts.Token);
                    _audioBreaks[key] = report;
                }
                reports[source.Id] = report;
                // Cuts follow keyframe snapping like any split, so the keyframes must be known first.
                if (SnapToKeyframes && report.Count > 0)
                    await _catalog.KeyframesAsync(source).WaitAsync(cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "De-sync repair cancelled.";
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            StatusMessage = "De-sync repair failed: " + ex.Message.Split('\n')[0];
            return;
        }
        finally
        {
            _desyncScan = null;
            IsRepairingDesync = false;
        }

        // The project may have changed while scanning; the repair works on it as it is now.
        var (timeline, fixes) = DesyncRepair.Apply(State.Timeline, reports.GetValueOrDefault, GridOf);
        if (fixes.Count > 0)
            Commit(State with { Timeline = timeline });
        StatusMessage = DesyncMessage(fixes, reports.Values.Sum(r => r.Count),
            reports.Values.Select(r => r.Unchecked).FirstOrDefault(u => u is not null));
    }

    internal static string DesyncMessage(IReadOnlyList<DesyncFix> fixes, int found, string? cantCheck)
    {
        if (fixes.Count == 0)
            return found > 0 ? "The clips are already repaired around every audio break and repeat: nothing to repair."
                : cantCheck is not null ? $"Can't check the audio: {cantCheck}."
                : "No audio breaks or repeats found: the sound stays in sync.";
        var places = string.Join(", ", fixes.Select(f => $"{TimeFormat.Display(f.At)} ({f.What})"));
        var what = fixes.Count == 1 ? "1 place" : $"{fixes.Count} places";
        var notes = new List<string>();
        if (fixes.Any(f => f.Kind is DesyncFixKind.ReplayedBefore or DesyncFixKind.ReplayedAfter or DesyncFixKind.Muted))
            notes.Add("the piece over squeezed audio replays the sound next to it");
        if (fixes.Any(f => f.Kind == DesyncFixKind.RemovedReplay))
            notes.Add("repeated picture is cut out");
        if (fixes.Any(f => f.Kind is DesyncFixKind.RemovedReplay or DesyncFixKind.Slipped))
            notes.Add("the sound after a repeat is slipped back in sync");
        var note = notes.Count > 0 ? "; " + string.Join(", ", notes) : "";
        return $"Repaired {what} at {places}{note}. Undo reverts it.";
    }
}
