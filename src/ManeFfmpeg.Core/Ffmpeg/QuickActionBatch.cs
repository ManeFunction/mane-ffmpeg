using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// The files one Quick Action converts with one preset. A file manager can start the app once per selected file: the
/// first copy for the preset leads the batch, and the others hand their files to it (<see cref="ConversionHandoff"/>)
/// and quit. The batch owns its <see cref="Queue"/> and the lead, and ending it (<see cref="Dispose"/>) refuses further
/// files and lets the next copy lead, so a file is never accepted and then dropped.
/// </summary>
public sealed class QuickActionBatch : IDisposable
{
    private readonly ConversionHandoff? _handoff;

    private QuickActionBatch(string presetId, ConversionQueue queue, ConversionHandoff? handoff)
    {
        PresetId = presetId;
        Queue = queue;
        _handoff = handoff;
    }

    public string PresetId { get; }

    /// <summary>The files to convert, which other copies' files join while it runs.</summary>
    public ConversionQueue Queue { get; }

    /// <summary>
    /// Leads the batch for <paramref name="request"/>'s preset, or hands its files to the copy that already leads one:
    /// null then, and this copy has nothing left to do. A copy that can't hand over (the leader is done, or doesn't
    /// answer within <paramref name="sendTimeout"/>) converts its files itself. Blocks; dispose the batch on the thread
    /// that called this, which owns the lead.
    /// </summary>
    public static QuickActionBatch? Start(ConversionRequest request, TimeSpan sendTimeout)
    {
        var queue = new ConversionQueue(request.Files);
        var handoff = ConversionHandoff.TryLead(request.PresetId, queue);
        // A copy with no file it can find shows that in its own window.
        if (handoff is null && queue.Count > 0
            && ConversionHandoff.TrySendAsync(request.PresetId, queue.Files, sendTimeout).GetAwaiter().GetResult())
        {
            AppLog.Write($"Quick Action: {queue.Count} file(s) handed to the running conversion");
            return null;
        }
        return new QuickActionBatch(request.PresetId, queue, handoff);
    }

    /// <summary>A batch of only <paramref name="request"/>'s files, which takes none from other copies.</summary>
    public static QuickActionBatch Alone(ConversionRequest request) =>
        new(request.PresetId, new ConversionQueue(request.Files), null);

    /// <summary>Refuses files from now on (the conversion was cancelled); other copies convert theirs themselves.</summary>
    public void StopTaking() => Queue.Close();

    /// <summary>Ends the batch: refuses further files and lets the next copy lead.</summary>
    public void Dispose()
    {
        Queue.Close();
        _handoff?.Dispose();
    }
}
