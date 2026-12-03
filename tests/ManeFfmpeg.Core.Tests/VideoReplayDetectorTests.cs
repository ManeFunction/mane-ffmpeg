using ManeFfmpeg.Core.Media;

namespace ManeFfmpeg.Core.Tests;

/// <summary>
/// The picture side of replay detection on synthetic frames: frame m of the original picture is 16 gray bytes of
/// m + (pixel % 8), so neighbours differ by 1 and frames d apart by d.
/// </summary>
public class VideoReplayDetectorTests
{
    private const double Fps = 30;

    private static byte[] Frame(int m, int noise = 0) => [.. Enumerable.Range(0, 16).Select(p => (byte)(m + p % 8 + (p % 2 == 0 ? noise : 0)))];

    private static TimeSpan T(int index) => TimeSpan.FromSeconds(index / Fps);

    /// <summary>120 frames; from <paramref name="at"/> on, <paramref name="length"/> frames copy the picture from <paramref name="back"/> frames earlier.</summary>
    private static (List<TimeSpan> Times, List<byte[]> Frames) Recording(int at, int length, int back, int noise = 0)
    {
        var frames = new List<byte[]>();
        for (var i = 0; i < 120; i++)
            frames.Add(i >= at && i < at + length ? Frame(i - back, noise) : Frame(i));
        return ([.. Enumerable.Range(0, 120).Select(T)], frames);
    }

    private static AudioReplay SoundAt(int index) => new(T(index), T(index) + TimeSpan.FromSeconds(0.5), T(index) - TimeSpan.FromSeconds(0.5));

    [Fact]
    public void A_replayed_stretch_is_found_from_its_jump_to_its_end()
    {
        var (times, frames) = Recording(at: 60, length: 10, back: 15);
        Assert.Equal((T(60), T(70)), VideoReplayDetector.Find(times, frames, SoundAt(60)));
    }

    [Fact]
    public void Slightly_different_copies_are_still_a_replay()
    {
        // Re-encoded copies aren't byte for byte the same.
        var (times, frames) = Recording(at: 60, length: 10, back: 15, noise: 1);
        Assert.Equal((T(60), T(70)), VideoReplayDetector.Find(times, frames, SoundAt(60)));
    }

    [Fact]
    public void Steady_picture_has_no_replay() =>
        Assert.Null(VideoReplayDetector.Find([.. Enumerable.Range(0, 120).Select(T)], [.. Enumerable.Range(0, 120).Select(i => Frame(i))], SoundAt(60)));

    [Fact]
    public void A_jump_far_from_the_sounds_replay_isnt_it()
    {
        var (times, frames) = Recording(at: 60, length: 10, back: 15);
        // The sound replays 1.5 s away, past the start window.
        Assert.True(TimeSpan.FromSeconds(1.5) > VideoReplayDetector.StartWindow);
        Assert.Null(VideoReplayDetector.Find(times, frames, SoundAt(60 + 45)));
    }

    [Fact]
    public void Two_repeated_frames_are_too_few()
    {
        var (times, frames) = Recording(at: 60, length: 2, back: 15);
        Assert.Null(VideoReplayDetector.Find(times, frames, SoundAt(60)));
    }

    [Fact]
    public void An_original_too_far_back_or_too_close_isnt_a_copy()
    {
        // Picture that drifts like real video (each pixel a random walk), at 10 fps: 70 frames back is 7 s, past the
        // lookback, where no original can be found.
        var random = new Random(7);
        var walk = new List<byte[]> { Enumerable.Range(0, 256).Select(_ => (byte)random.Next(64, 192)).ToArray() };
        for (var i = 1; i < 120; i++)
            walk.Add([.. walk[^1].Select(v => (byte)Math.Clamp(v + random.Next(-3, 4), 0, 255))]);
        var farTimes = Enumerable.Range(0, 120).Select(i => TimeSpan.FromSeconds(i / 10.0)).ToList();
        var sound = new AudioReplay(farTimes[100], farTimes[105], farTimes[95]);
        Assert.Null(VideoReplayDetector.Find(farTimes, [.. Enumerable.Range(0, 120).Select(i => i is >= 100 and < 110 ? walk[i - 70] : walk[i])], sound));
        // The same copies 5 s back are found.
        Assert.Equal((farTimes[100], farTimes[110]),
            VideoReplayDetector.Find(farTimes, [.. Enumerable.Range(0, 120).Select(i => i is >= 100 and < 110 ? walk[i - 50] : walk[i])], sound));

        var (times, frames) = Recording(at: 60, length: 10, back: 3);
        Assert.Null(VideoReplayDetector.Find(times, frames, SoundAt(60)));
    }

    [Fact]
    public void Too_few_frames_say_nothing()
    {
        var (times, frames) = Recording(at: 3, length: 4, back: 2);
        Assert.Null(VideoReplayDetector.Find(times.Take(9).ToList(), frames.Take(9).ToList(), SoundAt(3)));
    }
}
