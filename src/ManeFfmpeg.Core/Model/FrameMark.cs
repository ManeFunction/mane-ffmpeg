namespace ManeFfmpeg.Core.Model;

/// <summary>
/// A frame marked for Export frames: a video and the start of one of its frames (0-based source time). It belongs to the
/// video, not to a place on the timeline, so it moves with its clip when clips are reordered, trimmed or split, and is
/// hidden while no clip plays it.
/// </summary>
public sealed record FrameMark(string SourceId, TimeSpan Time);
