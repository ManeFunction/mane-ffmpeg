using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Persistence;

/// <summary>
/// A settings file several running copies of the app may change (each Quick Action is its own process): a change is made
/// to what is in the file now, one copy at a time, and a damaged file is copied aside before it's written over.
/// </summary>
internal sealed class SharedConfigFile(string path)
{
    /// <summary>How long a save waits for another copy; a save takes milliseconds, so then something is wrong with the lock.</summary>
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);

    public string Name => Path.GetFileName(path);

    /// <summary>The file's text, or null when there is none.</summary>
    /// <exception cref="IOException">It's there but can't be read, so it mustn't be written over.</exception>
    public string? Read() => File.Exists(path) ? File.ReadAllText(path) : null;

    public void Write(string text) => AtomicFile.WriteAllText(path, text);

    /// <summary>Copies the file next to itself as "name.bad" (numbered when there is one).</summary>
    public void KeepDamagedCopy()
    {
        var copy = OutputNaming.FreePath(Path.GetDirectoryName(Path.GetFullPath(path))!, Name, "bad");
        File.Copy(path, copy);
        AppLog.Write($"{Name} is damaged; kept a copy as {Path.GetFileName(copy)}");
    }

    /// <summary>Keeps other copies out until disposed. Null when there can be no lock (a read-only folder, say).</summary>
    public IDisposable? Lock()
    {
        var give = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < give)
            {
                Thread.Sleep(20);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
