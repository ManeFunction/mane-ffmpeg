using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// The file an export writes, kept apart from the one it replaces: ffmpeg writes a hidden file next to it, which takes
/// its name only once the export succeeded, so an export that fails or is cancelled leaves the old file as it was.
/// Outputs made of several files (HLS playlists, numbered sequences) name their parts after the output, so ffmpeg
/// writes those in place, and a failure removes only what it changed.
/// </summary>
internal sealed class PendingOutput
{
    private readonly string _path;
    private readonly string _target;
    private readonly string? _partial;
    private readonly FileStamp _before;

    public PendingOutput(ExportPlan plan)
    {
        _path = plan.OutputPath;
        // Replacing a link would leave its target as it is; ffmpeg writes through it, so this does too.
        _target = TargetOf(_path);
        _before = FileStamp.Of(_path);
        _partial = WritesInPlace(_path, plan.Steps)
            ? null
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_target))!, $".mane-ffmpeg-{Guid.NewGuid().ToString("N")[..8]}{Path.GetExtension(_path)}");
    }

    /// <summary><paramref name="arguments"/> of the step that writes the output, writing the pending file instead.</summary>
    public IReadOnlyList<string> Redirect(IReadOnlyList<string> arguments) =>
        _partial is not null && arguments.Count > 0 && arguments[^1] == _path ? [.. arguments.SkipLast(1), _partial] : arguments;

    /// <summary>
    /// Puts the finished file in place. Returns null, or why it couldn't (the old file is open in another program, say);
    /// the export is then kept under a free name, which the message gives.
    /// </summary>
    public async Task<string?> CommitAsync()
    {
        // ffmpeg can end well without writing a file (a frame past the end of the video).
        if (_partial is null || !File.Exists(_partial))
            return null;
        if (await FileCleanup.WhileLockedAsync(() => File.Move(_partial, _target, overwrite: true)) is not { } problem)
            return null;
        var kept = _partial;
        try
        {
            var free = OutputNaming.FreePath(Path.GetDirectoryName(_partial)!, Path.GetFileNameWithoutExtension(_path),
                Path.GetExtension(_path).TrimStart('.'));
            File.Move(_partial, free);
            kept = free;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It stays under its temporary name.
        }
        return $"Couldn't replace {Path.GetFileName(_path)} ({problem.Message.TrimEnd('.')}). The export is saved as {Path.GetFileName(kept)}";
    }

    /// <summary>Removes what an export that didn't succeed wrote.</summary>
    public async Task DiscardAsync()
    {
        if (_partial is null && FileStamp.Of(_path) == _before)
            return;
        var file = _partial ?? _path;
        await FileCleanup.DeleteAsync(() =>
        {
            if (File.Exists(file))
                File.Delete(file);
        });
    }

    private static string TargetOf(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    private static bool WritesInPlace(string path, IReadOnlyList<ExportStep> steps) =>
        Path.GetFileName(path).Contains('%')
        || Path.GetExtension(path).ToLowerInvariant() is ".m3u8" or ".mpd"
        || path.StartsWith("/dev/", StringComparison.Ordinal)
        || steps.Where(s => s.WritesOutput).Any(s => s.Arguments.Zip(s.Arguments.Skip(1)).Any(a =>
            a is { First: "-f", Second: "hls" or "dash" or "segment" or "stream_segment" or "ssegment" or "tee" }));
}

/// <summary>Moving and deleting files ffmpeg may still hold.</summary>
internal static class FileCleanup
{
    private const int Attempts = 30;

    /// <summary>
    /// Runs <paramref name="action"/>, retrying for a couple of seconds while the files are in use; returns the last
    /// failure, or null. On Windows a killed ffmpeg holds its files until it has fully exited, and CliWrap only waits for
    /// the process it started, which for Chocolatey's and Scoop's ffmpeg.exe is a shim whose child is the real ffmpeg.
    /// </summary>
    public static async Task<Exception?> WhileLockedAsync(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == Attempts)
                    return ex;
            }
            await Task.Delay(100);
        }
    }

    /// <summary>Like <see cref="WhileLockedAsync"/>; a failure only goes to the log.</summary>
    public static async Task DeleteAsync(Action delete)
    {
        if (await WhileLockedAsync(delete) is { } problem)
            Persistence.AppLog.Write($"Can't clean up after the export: {problem.Message}");
    }
}
