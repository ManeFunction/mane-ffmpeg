using System.Collections.Immutable;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Editing;

/// <summary>A file to add with its probe result, or why probing failed.</summary>
public sealed record ProbedFile(string Path, MediaInfo? Info, string? Error);

/// <summary>Where added files go.</summary>
public enum AddRouting
{
    /// <summary>Videos are listed and appended as whole clips; files with only sound go to the audio files.</summary>
    ByContent,

    /// <summary>Every file with sound goes to the audio files, videos too (their sound can replace a clip's).</summary>
    AllAsAudio,
}

/// <summary>The state after adding files, with the ids of the videos and audio files added and what was skipped.</summary>
public sealed record AddedFiles(ProjectState State, IReadOnlyList<string> Videos, IReadOnlyList<string> AudioFiles, IReadOnlyList<string> Skipped);

/// <summary>
/// Pure edits of a project's files together with the clips that use them. Each keeps the state whole: every clip's
/// video is in <see cref="ProjectState.Sources"/>, and every replaced sound's file is in <see cref="ProjectState.AudioFiles"/>.
/// </summary>
public static class ProjectEditor
{
    /// <summary>The state with <paramref name="file"/> listed, and its id; a path already listed keeps its entry (and id).</summary>
    public static (ProjectState State, string Id) AddFile(ProjectState state, FileKind kind, SourceMedia file)
    {
        var files = state.Files(kind);
        if (files.Find(f => FilePaths.Same(f.Path, file.Path)) is { } existing)
            return (state, existing.Id);
        return (state.WithFiles(kind, files.Add(file)), file.Id);
    }

    /// <summary>Appends a clip of video <paramref name="sourceId"/>; unchanged when that video isn't listed.</summary>
    public static ProjectState AppendClip(ProjectState state, string sourceId, TimeSpan @in, TimeSpan @out) =>
        state.Source(sourceId) is null
            ? state
            : state with { Timeline = TimelineEditor.Append(state.Timeline, Clip.Create(sourceId, @in, @out)) };

    /// <summary>How many clips use the file: clips of a video, or clips whose sound an audio file replaces and its A2 clips.</summary>
    public static int ClipsUsing(ProjectState state, FileKind kind, string id) =>
        kind == FileKind.Audio
            ? state.Timeline.Clips.Count(c => c.ReplacedAudio?.FileId == id) + state.AudioTrack.Count(c => c.FileId == id)
            : state.Timeline.Clips.Count(c => c.SourceId == id);

    /// <summary>Where audio file <paramref name="id"/> plays: the clips whose sound it replaces, and its A2 clips.</summary>
    public static (int Replaced, int OnTrack) AudioFileUses(ProjectState state, string id) =>
        (state.Timeline.Clips.Count(c => c.ReplacedAudio?.FileId == id), state.AudioTrack.Count(c => c.FileId == id));

    /// <summary>
    /// Removes a file with what depends on it: a video's clips go too, clips playing an audio file go back to their
    /// own sound, and its A2 clips go.
    /// </summary>
    public static ProjectState RemoveFile(ProjectState state, FileKind kind, string id)
    {
        var timeline = kind == FileKind.Audio
            ? TimelineEditor.RemoveAudioFile(state.Timeline, id)
            : TimelineEditor.RemoveSource(state.Timeline, id);
        var track = kind == FileKind.Audio ? TrackEditor.RemoveFile(state.AudioTrack, id) : state.AudioTrack;
        var marks = kind == FileKind.Video ? state.FrameMarks.RemoveAll(m => m.SourceId == id) : state.FrameMarks;
        return state.WithFiles(kind, state.Files(kind).RemoveAll(f => f.Id == id)) with { Timeline = timeline, AudioTrack = track, FrameMarks = marks };
    }

    // ---- Edits of the selection: each goes to the track the selection is on -----------------------

    /// <summary>The selection's volume: its V1 clips', its A2 clips' or its whole track's.</summary>
    public static ProjectState SetVolume(ProjectState state, TimelineSelection selection, double gain) => selection.Kind switch
    {
        SelectionKind.WholeTrack => state.WithTrackVolume(selection.Track!.Value, gain),
        SelectionKind.TimelineClips => state with { Timeline = TimelineEditor.SetVolume(state.Timeline, selection.Ids, gain) },
        SelectionKind.TrackClips => state with { AudioTrack = TrackEditor.SetVolume(state.AudioTrack, selection.Ids, gain) },
        _ => state,
    };

    /// <summary>
    /// Deletes the selected clips. V1 clips deleted before the playhead pull what's under it earlier, so the returned
    /// playhead follows it; A2 clips leave everything in place.
    /// </summary>
    public static (ProjectState State, TimeSpan Playhead) DeleteSelection(ProjectState state, TimelineSelection selection, TimeSpan playhead) =>
        selection.Kind switch
        {
            SelectionKind.TimelineClips => (state with { Timeline = TimelineEditor.Delete(state.Timeline, selection.Ids) },
                TimelineEditor.TimeAfterDelete(state.Timeline, selection.Ids, playhead)),
            SelectionKind.TrackClips => (state with { AudioTrack = TrackEditor.Delete(state.AudioTrack, selection.Ids) }, playhead),
            _ => (state, playhead),
        };

    /// <summary>
    /// Splits at the playhead: the selected A2 clips under it, or else the V1 clip under it. Returns null when there's
    /// nothing to split there (no clip, or too close to an edge); for V1, the left half, which keeps the clip's id, to select.
    /// </summary>
    public static (ProjectState State, string? Select)? Split(ProjectState state, TimelineSelection selection, TimeSpan playhead,
        Func<string, CutGrid?> grids)
    {
        if (selection.Kind == SelectionKind.TrackClips)
        {
            var track = TrackEditor.Split(state.AudioTrack, selection.Ids, playhead);
            return ReferenceEquals(track, state.AudioTrack) ? null : (state with { AudioTrack = track }, null);
        }
        var (next, rightId) = TimelineEditor.Split(state.Timeline, playhead, grids);
        return rightId is null ? null : (state with { Timeline = next }, next.Clips[next.IndexOf(rightId) - 1].Id);
    }

    /// <summary>Gives every use of audio file <paramref name="fileId"/> the same volume: clips it replaces the sound of on A1, and its A2 clips.</summary>
    public static ProjectState SetAudioFileVolume(ProjectState state, string fileId, double gain) => state with
    {
        Timeline = TimelineEditor.SetVolumeForAudioFile(state.Timeline, fileId, gain),
        AudioTrack = TrackEditor.SetVolumeForFile(state.AudioTrack, fileId, gain),
    };

    /// <summary>
    /// Puts audio file <paramref name="fileId"/> on A2 at timeline time <paramref name="start"/>: as much of it as fits
    /// before the next A2 clip, up to <paramref name="length"/> (where its audio ends). Returns the new clip's id, or null
    /// (and the same state) when the file isn't listed or that time is taken.
    /// </summary>
    public static (ProjectState State, string? Id) AddTrackClip(ProjectState state, string fileId, TimeSpan start, TimeSpan length)
    {
        if (state.AudioFile(fileId) is null)
            return (state, null);
        var (track, id) = TrackEditor.Add(state.AudioTrack, fileId, start, length);
        return id is null ? (state, null) : (state with { AudioTrack = track }, id);
    }

    /// <summary>
    /// Plays audio file <paramref name="fileId"/> instead of the clip's sound. Returns the same state instance when the
    /// clip or the audio file isn't there.
    /// </summary>
    public static ProjectState ReplaceClipAudio(ProjectState state, string clipId, string fileId) =>
        state.Timeline.IndexOf(clipId) < 0 || state.AudioFile(fileId) is null
            ? state
            : state with { Timeline = TimelineEditor.ReplaceAudio(state.Timeline, clipId, fileId) };

    /// <summary>
    /// Drops what refers to files that aren't listed (a damaged or hand-edited project): clips of unknown videos go,
    /// clips whose replacement audio file is unknown play their own sound, and A2 clips of unknown files go.
    /// </summary>
    public static ProjectState DropOrphans(ProjectState state)
    {
        var videos = state.Sources.Select(s => s.Id).ToHashSet();
        var audio = state.AudioFiles.Select(s => s.Id).ToHashSet();
        var clips = state.Timeline.Clips
            .Where(c => videos.Contains(c.SourceId))
            .Select(c => c.ReplacedAudio is { } r && !audio.Contains(r.FileId) ? c with { ReplacedAudio = null } : c)
            .ToImmutableList();
        var track = TrackEditor.Normalize(state.AudioTrack.Where(c => audio.Contains(c.FileId)));
        var marks = FrameMarkEditor.Normalize(state.FrameMarks.Where(m => videos.Contains(m.SourceId)));
        return state with { Timeline = state.Timeline with { Clips = clips }, AudioTrack = track, FrameMarks = marks };
    }

    /// <summary>
    /// Adds probed files as <paramref name="routing"/> says, each path once (a listed path keeps its entry).
    /// <paramref name="newFile"/> makes the entry for a path that isn't listed yet.
    /// </summary>
    public static AddedFiles AddProbed(ProjectState state, IEnumerable<ProbedFile> files, AddRouting routing, Func<string, SourceMedia> newFile)
    {
        List<string> videos = [], audio = [], skipped = [];
        foreach (var (path, info, error) in files)
        {
            var hasSound = info is { AudioStreams.Length: > 0 };
            if (routing == AddRouting.AllAsAudio ? hasSound : info is { Video: null } && hasSound)
            {
                (state, var id) = AddFile(state, FileKind.Audio, newFile(path));
                audio.Add(id);
            }
            else if (routing == AddRouting.ByContent && info is { Video: not null })
            {
                (state, var id) = AddFile(state, FileKind.Video, newFile(path));
                state = AppendClip(state, id, TimeSpan.Zero, info.Duration);
                videos.Add(id);
            }
            else
            {
                var missing = routing == AddRouting.AllAsAudio ? "no audio stream" : "no video or audio stream";
                skipped.Add($"{System.IO.Path.GetFileName(path)}: {error ?? missing}");
            }
        }
        return new AddedFiles(state, videos, audio, skipped);
    }
}
