namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>
/// Tells a slow ffmpeg from a stuck one by when its output last moved, in running time. An encoder that writes in bursts
/// keeps doing so, so the longest wait so far, times three, is always allowed.
/// </summary>
/// <param name="duration">How long the output will be.</param>
/// <param name="started">The running time when ffmpeg started.</param>
/// <param name="timeout">How long the output may stand still.</param>
/// <param name="firstTimeout">How long it may take to move at all.</param>
internal sealed class StallWatch(TimeSpan duration, TimeSpan started, TimeSpan timeout, TimeSpan firstTimeout)
{
    private readonly Lock _lock = new();
    private TimeSpan _position = TimeSpan.Zero;
    private TimeSpan _moved = started;
    private TimeSpan _patience = firstTimeout;
    private TimeSpan _longest;

    /// <summary>How long the output may stand still now.</summary>
    public TimeSpan Patience
    {
        get
        {
            lock (_lock)
                return _patience;
        }
    }

    public void Saw(TimeSpan position, TimeSpan now)
    {
        // ffmpeg 8 reports a made-up position, racing far past the end, while it writes nothing: that isn't progress.
        if (duration > TimeSpan.Zero && position > duration * 1.5 + TimeSpan.FromSeconds(5))
            return;
        lock (_lock)
        {
            if (position <= _position)
                return;
            _position = position;
            if (now - _moved > _longest)
                _longest = now - _moved;
            _moved = now;
            _patience = _longest * 3 > timeout ? _longest * 3 : timeout;
        }
    }

    public bool IsStuck(TimeSpan now)
    {
        lock (_lock)
            return now - _moved > _patience && (duration <= TimeSpan.Zero || _position < duration - TimeSpan.FromSeconds(1));
    }
}
