using System.Collections.Concurrent;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Media;

/// <summary>
/// What was read from files, kept per file version: whoever asks while it's being read gets the same run, and a read that
/// failed or was cancelled isn't kept, so the next one tries again.
/// </summary>
internal sealed class FileCache<T>
{
    private readonly ConcurrentDictionary<string, Lazy<Task<T>>> _reads = new();

    /// <summary>The key of a stream of a probed file. One replaced in place gets a new stamp when it's probed again.</summary>
    public static string Key(string path, MediaInfo media, int stream) => $"{path}\n{media.Stamp}\n{stream}";

    /// <summary>What was read, or the default while it's being read or when it wasn't.</summary>
    public T? TryGet(string key) =>
        _reads.TryGetValue(key, out var read) && read.Value.IsCompletedSuccessfully ? read.Value.Result : default;

    public bool IsLoading(string key) => _reads.TryGetValue(key, out var read) && !read.Value.IsCompleted;

    public Task<T> GetAsync(string key, Func<Task<T>> read)
    {
        if (_reads.TryGetValue(key, out var kept) && (kept.Value.IsFaulted || kept.Value.IsCanceled))
            _reads.TryRemove(new(key, kept));
        return _reads.GetOrAdd(key, _ => new Lazy<Task<T>>(read)).Value;
    }

    /// <summary>
    /// Same, for a read that can be cancelled: <paramref name="ct"/> stops the read this call started. When the one who
    /// started it gives up, the others start it again.
    /// </summary>
    public async Task<T> GetAsync(string key, Func<Task<T>> read, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                return await GetAsync(key, read).WaitAsync(ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
        }
    }
}
