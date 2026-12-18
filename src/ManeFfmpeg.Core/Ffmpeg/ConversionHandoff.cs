using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// One conversion window for files chosen together. Explorer starts the app once per selected file, nearly at once: the
/// first copy for a preset takes a named mutex and listens on a named pipe; the others send it their files and quit.
/// A copy that can't hand over (the first one is already done, or doesn't answer) converts its files itself. Only the
/// same user's copies of the app can connect.
/// </summary>
public sealed class ConversionHandoff : IDisposable
{
    /// <summary>The most files one message may hold.</summary>
    private const int MaxFiles = 100_000;

    private readonly Mutex _mutex;
    private readonly Thread _owner = Thread.CurrentThread;
    private readonly string _presetId;
    private readonly ConversionQueue _queue;
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    private ConversionHandoff(Mutex mutex, string presetId, ConversionQueue queue)
    {
        _mutex = mutex;
        _presetId = presetId;
        _queue = queue;
        _ = Task.Run(() => ServeAsync(_stop.Token));
    }

    /// <summary>
    /// Becomes the copy that converts <paramref name="presetId"/>'s files, adding the ones sent to it to
    /// <paramref name="queue"/>; null when another copy already is. Dispose it on the thread that called this. The mutex
    /// counts threads, not processes: the same thread can lead twice.
    /// </summary>
    public static ConversionHandoff? TryLead(string presetId, ConversionQueue queue)
    {
        var mutex = new Mutex(false, Name(presetId));
        bool owned;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The copy that held it crashed; it's ours now.
            owned = true;
        }
        if (owned)
            return new ConversionHandoff(mutex, presetId, queue);
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// Sends the files to the copy converting with <paramref name="presetId"/>; false when it didn't take them.
    /// <paramref name="timeout"/> applies to connecting, and once connected again to sending and reading the answer:
    /// the leader adds the files before it answers, so giving up on the answer late in a shared budget would have both
    /// copies convert them.
    /// </summary>
    public static async Task<bool> TrySendAsync(string presetId, IReadOnlyList<string> files, TimeSpan timeout)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Name(presetId), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using (var connecting = new CancellationTokenSource(timeout))
                await pipe.ConnectAsync(connecting.Token);
            using var cts = new CancellationTokenSource(timeout);
            using (var writer = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(presetId);
                writer.Write(files.Count);
                foreach (var file in files)
                    writer.Write(file);
            }
            await pipe.FlushAsync(cts.Token);
            var reply = new byte[1];
            return await pipe.ReadAsync(reply, cts.Token) == 1 && reply[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        {
            AppLog.Write($"Couldn't hand the files to the running conversion: {ex.Message}");
            return false;
        }
    }

    /// <summary>The mutex's and the pipe's name: one per user and preset.</summary>
    internal static string Name(string presetId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "\n" + presetId));
        return "ManeFfmpeg-convert-" + Convert.ToHexStringLower(hash)[..24];
    }

    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(Name(_presetId), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                server?.Dispose();
                AppLog.Write($"Can't take files from other copies: {ex.Message}");
                return;
            }
            // The next copy can connect while this one is read.
            _ = Task.Run(() => ReceiveAsync(server, ct));
        }
    }

    private async Task ReceiveAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        await using (server)
        {
            try
            {
                var accepted = false;
                using (var reader = new BinaryReader(server, Encoding.UTF8, leaveOpen: true))
                {
                    var presetId = reader.ReadString();
                    var count = reader.ReadInt32();
                    if (presetId == _presetId && count is >= 0 and <= MaxFiles)
                    {
                        var files = new List<string>(count);
                        for (var i = 0; i < count; i++)
                            files.Add(reader.ReadString());
                        accepted = _queue.Add(files);
                        AppLog.Write(accepted
                            ? $"Quick Action: {files.Count} file(s) handed over by another copy"
                            : "Quick Action: files handed over too late, the other copy converts them");
                    }
                }
                server.WriteByte(accepted ? (byte)1 : (byte)0);
                server.Flush();
                // Wait for the other copy to read the answer and hang up, so closing doesn't drop it.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(TimeSpan.FromSeconds(5));
                await server.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, wait.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or EndOfStreamException)
            {
            }
        }
    }

    /// <summary>Stops taking files and lets the next copy lead.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stop.Cancel();
        if (Thread.CurrentThread == _owner)
            _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
