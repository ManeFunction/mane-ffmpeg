namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// The files one conversion window works through. Files can still be added while it runs (Explorer starts the app once
/// per selected file, and the later copies hand their file to the first: <see cref="ConversionHandoff"/>), until the
/// last one has been taken: then the queue is closed and refuses more, so a file is never accepted and then dropped.
/// Safe to use from any thread.
/// </summary>
public sealed class ConversionQueue
{
    private readonly Lock _lock = new();
    private readonly List<string> _files = [];
    private int _next;
    private bool _closed;

    public ConversionQueue(IEnumerable<string> files) => Add(files);

    /// <summary>How many files there are, done or not.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
                return _files.Count;
        }
    }

    public IReadOnlyList<string> Files
    {
        get
        {
            lock (_lock)
                return [.. _files];
        }
    }

    /// <summary>
    /// Adds the files that exist, as full paths, skipping ones already in; false when the queue is closed, so the
    /// caller converts them some other way.
    /// </summary>
    public bool Add(IEnumerable<string> files)
    {
        var found = files.Where(f => f.Length > 0).Select(Path.GetFullPath).Where(File.Exists).ToList();
        lock (_lock)
        {
            if (_closed)
                return false;
            foreach (var file in found)
            {
                if (!_files.Contains(file))
                    _files.Add(file);
            }
            return true;
        }
    }

    /// <summary>The next file and its index, or null when all were taken, which closes the queue.</summary>
    public (string File, int Index)? Next()
    {
        lock (_lock)
        {
            if (_next < _files.Count)
                return (_files[_next], _next++);
            _closed = true;
            return null;
        }
    }

    /// <summary>
    /// Closes the queue when it has no files, in one step, so a file handed over at that moment is either refused or
    /// converted; true when it was empty.
    /// </summary>
    public bool CloseIfEmpty()
    {
        lock (_lock)
        {
            if (_files.Count > 0)
                return false;
            _closed = true;
            return true;
        }
    }

    /// <summary>Refuses more files (when the conversion is cancelled, or never starts).</summary>
    public void Close()
    {
        lock (_lock)
            _closed = true;
    }
}
