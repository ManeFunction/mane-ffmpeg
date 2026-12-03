using ManeFfmpeg.Core.Media;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>Names for exported files: the extension a preset gives them, and a path that doesn't replace anything.</summary>
public static class OutputNaming
{
    /// <summary>
    /// The preset's extension (without its dot), else for saving audio the codec's (.m4a when that can't be told), else
    /// the source's.
    /// </summary>
    public static string Extension(Preset? preset, PresetKind kind, ProjectState state, IReadOnlyDictionary<string, MediaInfo> media,
        string sourcePath)
    {
        if (preset?.Extension?.Trim().TrimStart('.') is { Length: > 0 } own)
            return own;
        if (kind == PresetKind.Audio)
            return (preset is null ? null : ExportPlanner.AudioExtensionFor(state, media, preset)) ?? "m4a";
        return Path.GetExtension(sourcePath).TrimStart('.');
    }

    /// <summary>
    /// "&lt;directory&gt;/&lt;baseName&gt;.&lt;extension&gt;", with "-2", "-3"… added while that is a file or folder already,
    /// or <paramref name="taken"/> says it's spoken for.
    /// </summary>
    public static string FreePath(string directory, string baseName, string extension, Func<string, bool>? taken = null)
    {
        var ext = extension.Length > 0 ? "." + extension : "";
        var candidate = Path.Combine(directory, baseName + ext);
        for (var n = 2; File.Exists(candidate) || Directory.Exists(candidate) || taken?.Invoke(candidate) == true; n++)
            candidate = Path.Combine(directory, $"{baseName}-{n}{ext}");
        return candidate;
    }

    /// <summary>
    /// The path <paramref name="pick"/> chooses, created as an empty file at once, so nothing else (another conversion
    /// of this run, or another process) picks it while ffmpeg starts: ffmpeg runs with -y. <paramref name="pick"/> is
    /// asked again while its choice is taken meanwhile, so it must skip existing files (as <see cref="FreePath"/> does).
    /// </summary>
    /// <exception cref="ExportPlanException">The file can't be created there.</exception>
    public static string Claim(Func<string> pick)
    {
        while (true)
        {
            var candidate = pick();
            try
            {
                new FileStream(candidate, FileMode.CreateNew).Dispose();
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
            {
                // Taken since it was picked; the next try numbers past it.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ExportPlanException($"Can't save {Path.GetFileName(candidate)}: {ex.Message}");
            }
        }
    }

    /// <summary>Removes a claimed output nothing was written to (the runner removes what ffmpeg wrote).</summary>
    public static void DeleteClaim(string output)
    {
        try
        {
            if (new FileInfo(output) is { Exists: true, Length: 0 })
                File.Delete(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// A folder typed by the user as a full path: "~" stands for the home folder; null when it's empty or relative (which
    /// would resolve against wherever the app was started from).
    /// </summary>
    public static string? FullFolderPath(string? text)
    {
        var folder = text?.Trim();
        if (string.IsNullOrEmpty(folder))
            return null;
        if (folder == "~" || folder.StartsWith("~/", StringComparison.Ordinal) || folder.StartsWith(@"~\", StringComparison.Ordinal))
            folder = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder[1..].TrimStart('/', '\\'));
        return Path.IsPathFullyQualified(folder) ? Path.GetFullPath(folder) : null;
    }
}
