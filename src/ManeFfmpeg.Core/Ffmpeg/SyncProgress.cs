namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// Passes reports on at once, on the reporting thread (unlike <see cref="Progress{T}"/>, which posts them); the
/// caller's own <see cref="Progress{T}"/> moves them to its thread.
/// </summary>
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
