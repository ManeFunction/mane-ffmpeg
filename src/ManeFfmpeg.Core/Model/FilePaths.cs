using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.Core.Model;

/// <summary>Comparing file paths by the file they name.</summary>
public static class FilePaths
{
    /// <summary>A chain of links longer than this is a loop.</summary>
    private const int MaxLinks = 40;

    /// <summary>
    /// Whether two paths name the same file: compared after resolving symbolic links, in folders too, and ignoring case
    /// where the usual file systems treat "clip.mp4" and "clip.MP4" as one file (<see cref="IPlatform.PathComparison"/>).
    /// The files don't have to exist.
    /// </summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && (a == b || string.Equals(Real(a, 0), Real(b, 0), Platform.Current.PathComparison));

    private static string Real(string path, int links)
    {
        var full = Path.GetFullPath(path);
        var real = Path.GetPathRoot(full)!;
        var parts = full[real.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var next = Path.Combine(real, parts[i]);
            try
            {
                // One link at a time: what it points to may lie behind other links.
                real = links < MaxLinks && File.ResolveLinkTarget(next, returnFinalTarget: false) is { } target
                    ? Real(target.FullName, links + 1)
                    : next;
            }
            // It doesn't exist or can't be looked at, so there are no links to follow from here on.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Path.Combine([real, .. parts[i..]]);
            }
        }
        return real;
    }
}
