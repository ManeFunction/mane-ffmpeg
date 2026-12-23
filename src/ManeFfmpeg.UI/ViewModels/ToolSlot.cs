using System.ComponentModel;

namespace ManeFfmpeg.UI.ViewModels;

/// <summary>
/// The one long job that may work on a project at a time (the clipping check, the de-sync repair, Convert audio, Export
/// frames). The project is read-only while one runs; a second can't start until the first one ends.
/// </summary>
public sealed class ToolSlot
{
    /// <summary>The job running, or null.</summary>
    public RunningTool? Current { get; private set; }

    public bool IsBusy => Current is not null;

    /// <summary>A job started or ended, or the running one's progress changed.</summary>
    public event Action? Changed;

    /// <summary>Whether <paramref name="kind"/> is the job running.</summary>
    public bool IsRunning(ToolKind kind) => Current?.Kind == kind;

    /// <summary>
    /// Takes the slot for <paramref name="kind"/>; null while another job runs. Disposing the returned job frees the slot.
    /// </summary>
    public RunningTool? TryStart(ToolKind kind)
    {
        if (Current is not null)
            return null;
        Current = new RunningTool(this, kind);
        Changed?.Invoke();
        return Current;
    }

    /// <summary>
    /// Runs <paramref name="work"/> as the job and frees the slot when it ends. Returns its result, or null when it couldn't
    /// start, was cancelled or failed.
    /// </summary>
    /// <param name="name">What it's called in the messages ("Clipping check").</param>
    /// <param name="started">The message while it runs.</param>
    /// <param name="say">Shows a message to the user.</param>
    public async Task<T?> RunAsync<T>(ToolKind kind, string name, string started, Action<string> say, Func<RunningTool, Task<T>> work)
        where T : class
    {
        using var tool = TryStart(kind);
        if (tool is null)
        {
            say(Current!.BusyMessage);
            return null;
        }
        say(started);
        try
        {
            return await work(tool);
        }
        catch (OperationCanceledException)
        {
            say($"{name} cancelled.");
        }
        // Win32Exception: ffmpeg is gone or can't be started.
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            say($"{name} failed: {ex.Message.Split('\n')[0]}");
        }
        return null;
    }

    /// <summary>Asks the running job, if any, to stop.</summary>
    public void Cancel() => Current?.Cancel();

    internal void Release(RunningTool tool)
    {
        if (!ReferenceEquals(Current, tool))
            return;
        Current = null;
        Changed?.Invoke();
    }

    internal void OnProgress() => Changed?.Invoke();
}

public enum ToolKind
{
    ClippingCheck,
    DesyncRepair,
    ConvertAudio,
    ExportFrames,
}

/// <summary>A job holding the <see cref="ToolSlot"/>: its progress and its cancellation.</summary>
public sealed class RunningTool : IDisposable
{
    private readonly ToolSlot _slot;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    internal RunningTool(ToolSlot slot, ToolKind kind)
    {
        _slot = slot;
        Kind = kind;
    }

    public ToolKind Kind { get; }

    public CancellationToken Token => _cts.Token;

    /// <summary>How far it got, 0 to 1.</summary>
    public double Progress
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            _slot.OnProgress();
        }
    }

    /// <summary>
    /// The progress as "  7%", " 42%" or "100%": padded with figure spaces (as wide as a digit in the tabular figures the
    /// Tools button uses), so the button doesn't change width as the number grows.
    /// </summary>
    public string PercentText =>
        Math.Round(Progress * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture).PadLeft(3, '\u2007') + "%";

    /// <summary>Why the project can't be edited while it runs.</summary>
    public string LockedMessage => Kind switch
    {
        ToolKind.ClippingCheck => "The timeline is read-only while clipping is checked; cancel the check in Tools to edit.",
        ToolKind.DesyncRepair => "The timeline is read-only while de-sync is repaired; cancel the repair in Tools to edit.",
        ToolKind.ExportFrames => "The project is read-only while frames are exported; cancel the export to edit.",
        _ => "The project is read-only while audio files are converted; cancel the conversion to edit.",
    };

    /// <summary>Why another job can't start while this one runs.</summary>
    public string BusyMessage => Kind switch
    {
        ToolKind.ClippingCheck => "Clipping is being checked; wait for it or cancel it in Tools first.",
        ToolKind.DesyncRepair => "De-sync is being repaired; wait for it or cancel it in Tools first.",
        ToolKind.ExportFrames => "Frames are being exported; wait for them or cancel the export first.",
        _ => "Audio files are being converted; wait for them or cancel the conversion first.",
    };

    public void Cancel()
    {
        if (!_disposed)
            _cts.Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Dispose();
        _slot.Release(this);
    }
}
