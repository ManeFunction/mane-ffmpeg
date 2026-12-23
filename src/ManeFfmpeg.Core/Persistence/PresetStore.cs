using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManeFfmpeg.Core.Model;

namespace ManeFfmpeg.Core.Persistence;

/// <summary>The user's export presets, shared by all windows and saved to presets.json.</summary>
public sealed class PresetStore
{
    private const int CurrentVersion = 5;

    private readonly SharedConfigFile _file;
    private List<Preset> _presets;

    /// <summary>The last save failed, so the presets in memory are newer than the file.</summary>
    private bool _unsaved;

    public PresetStore(string? path = null)
    {
        _file = new SharedConfigFile(path ?? Path.Combine(AppPaths.ConfigDirectory, "presets.json"));
        _presets = [.. Preset.BuiltIns];
        try
        {
            var stored = Load();
            _presets = stored.Presets ?? _presets;
            if (stored.Presets is null && stored.Damaged)
                LoadProblem = $"{_file.Name} is damaged, so the built-in presets are used. Your next change to them saves the damaged file as {_file.Name}.bad.";
            else if (stored.Damaged)
                LoadProblem = $"Some presets in {_file.Name} are damaged and were skipped. Your next change to the presets saves the damaged file as {_file.Name}.bad.";
            if (stored.Migrated)
                Change(_ => true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoadProblem = $"{_file.Name} can't be read, so the built-in presets are used: {ex.Message}";
        }
        if (LoadProblem is not null)
            AppLog.Write(LoadProblem);
    }

    /// <summary>What was wrong with the file when the app started, for the user, or null.</summary>
    public string? LoadProblem { get; }

    /// <summary>
    /// Gives the audio built-ins their kind back. A build before version 5 doesn't know about kinds, and saving there
    /// drops them (and writes version 4 again); when this build next loads the file, its audio built-ins are already
    /// listed, so the version 5 migration leaves them alone, and they would stay video presets for good.
    /// </summary>
    private static bool RepairKinds(List<Preset> presets)
    {
        var changed = false;
        for (var i = 0; i < presets.Count; i++)
        {
            if (presets[i].Kind != PresetKind.Audio && Preset.BuiltIns.Any(b => b.Kind == PresetKind.Audio && b.Id == presets[i].Id))
            {
                presets[i] = presets[i] with { Kind = PresetKind.Audio };
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Version 2 made "for storage" keep more detail and kept the old settings as "harsh": an unedited
    /// "for storage" gets the new arguments, and "harsh" is added next to it. Version 3 added "share".
    /// Version 4 renamed the built-ins (a name the user edited is kept), moved "share" to second
    /// place and added "copy to mp4", taking over the user's own "plane copy but mp4" if they made one.
    /// Version 5 added audio presets: the built-in ones are added after the user's presets.
    /// </summary>
    private static bool Migrate(List<Preset> presets, int version)
    {
        if (version < 2)
        {
            var storage = presets.FindIndex(p => p.Id == Preset.ForStorage.Id);
            if (storage >= 0 && presets[storage].Arguments.Trim() == Preset.ForStorageV1Arguments)
                presets[storage] = presets[storage] with { Arguments = Preset.ForStorage.Arguments };
            if (presets.All(p => p.Id != Preset.Harsh.Id))
                presets.Insert(storage >= 0 ? storage + 1 : 0, Preset.Harsh);
        }
        if (version < 3 && presets.All(p => p.Id != Preset.Share.Id))
        {
            var harsh = presets.FindIndex(p => p.Id == Preset.Harsh.Id);
            presets.Insert(harsh >= 0 ? harsh + 1 : presets.Count, Preset.Share);
        }
        if (version < 4)
            MigrateTo4(presets);
        if (version < 5)
            presets.AddRange(Preset.BuiltIns.Where(b => b.Kind == PresetKind.Audio && presets.All(p => p.Id != b.Id)));
        return true;
    }

    /// <summary>Built-in names before version 4 of the presets file, by preset id.</summary>
    private static readonly Dictionary<string, string> V3Names = new()
    {
        [Preset.ForStorage.Id] = "for storage",
        [Preset.Harsh.Id] = "harsh",
        [Preset.Share.Id] = "share",
        [Preset.PlaneCopy.Id] = "plane copy",
    };

    /// <summary>What users called "copy to mp4" before it was built in; such a preset becomes the built-in.</summary>
    private const string OwnCopyToMp4Name = "plane copy but mp4";

    private static void MigrateTo4(List<Preset> presets)
    {
        RenameUneditedBuiltIns(presets);
        MoveTo(presets, Preset.Share.Id, 1);
        AdoptOrInsertCopyToMp4(presets);
    }

    /// <summary>Built-ins still called by their version 3 name get the new one; a name the user chose is kept.</summary>
    private static void RenameUneditedBuiltIns(List<Preset> presets)
    {
        for (var i = 0; i < presets.Count; i++)
        {
            if (V3Names.TryGetValue(presets[i].Id, out var oldName) && presets[i].Name == oldName)
                presets[i] = presets[i] with { Name = Preset.BuiltIns.First(b => b.Id == presets[i].Id).Name };
        }
    }

    /// <summary>Moves a preset up to <paramref name="index"/>; one already there or above stays.</summary>
    private static void MoveTo(List<Preset> presets, string id, int index)
    {
        var from = presets.FindIndex(p => p.Id == id);
        if (from <= index)
            return;
        var preset = presets[from];
        presets.RemoveAt(from);
        presets.Insert(index, preset);
    }

    /// <summary>
    /// The user's own "copy to mp4" becomes the built-in (keeping its options); without one, the built-in is added
    /// after "copy".
    /// </summary>
    private static void AdoptOrInsertCopyToMp4(List<Preset> presets)
    {
        var own = presets.FindIndex(p => p.Id != Preset.CopyToMp4.Id && (p.Name == OwnCopyToMp4Name || p.Name == Preset.CopyToMp4.Name));
        if (own >= 0)
            presets[own] = presets[own] with { Id = Preset.CopyToMp4.Id, Name = Preset.CopyToMp4.Name };
        else if (presets.All(p => p.Id != Preset.CopyToMp4.Id))
        {
            var copy = presets.FindIndex(p => p.Id == Preset.PlaneCopy.Id);
            presets.Insert(copy >= 0 ? copy + 1 : presets.Count, Preset.CopyToMp4);
        }
    }

    public IReadOnlyList<Preset> Presets => _presets;

    /// <summary>Why the last save failed (full disk, read-only folder…), or null. Changes stay in memory either way.</summary>
    public string? SaveError { get; private set; }

    public event EventHandler? Changed;

    public Preset? Find(string? id) => id is null ? null : _presets.Find(p => p.Id == id);

    /// <summary>
    /// The preset a project names: the one with its id, or else one that runs exactly like the project's copy of it
    /// (a preset that got another id, like a "plane copy but mp4" that became "copy to mp4"). Picking it trusts no
    /// new options. Null when there is none.
    /// </summary>
    public Preset? FindFor(string? id, Preset? snapshot) =>
        Find(id) ?? (snapshot is null ? null : _presets.Find(p => p.RunsLike(snapshot.WithDefaults())));

    public void Save(Preset preset) => Change(presets =>
    {
        var index = presets.FindIndex(p => p.Id == preset.Id);
        if (index >= 0)
            presets[index] = preset;
        else
            presets.Add(preset);
        return true;
    });

    /// <summary>
    /// Moves a preset to another place among the presets of its kind (and in the export bar's menu):
    /// <paramref name="index"/> counts only those, as the presets window lists them.
    /// </summary>
    public void Move(string id, int index) => Change(presets =>
    {
        var from = presets.FindIndex(p => p.Id == id);
        if (from < 0)
            return false;
        var preset = presets[from];
        var sameKind = presets.Where(p => p.Kind == preset.Kind).ToList();
        var target = sameKind[Math.Clamp(index, 0, sameKind.Count - 1)];
        // Taking the target's place puts the preset before it when moving up and after it when moving down.
        var to = presets.FindIndex(p => p.Id == target.Id);
        if (to == from)
            return false;
        presets.RemoveAt(from);
        presets.Insert(to, preset);
        return true;
    });

    public void Delete(string id) => Change(presets => presets.RemoveAll(p => p.Id == id) > 0);

    /// <summary>Puts the built-in presets back (replacing edited copies with the same id).</summary>
    public void RestoreBuiltIns() => Change(presets =>
    {
        foreach (var builtIn in Preset.BuiltIns.Reverse())
        {
            var index = presets.FindIndex(p => p.Id == builtIn.Id);
            if (index >= 0)
                presets[index] = builtIn;
            else
                presets.Insert(0, builtIn);
        }
        return true;
    });

    /// <summary>
    /// Makes <paramref name="edit"/> (which says whether it changed anything) to the presets as they are in the file now,
    /// so what another running copy of the app saved meanwhile stays, and saves them.
    /// </summary>
    private void Change(Func<List<Preset>, bool> edit)
    {
        using (_file.Lock())
        {
            List<Preset>? edited = null;
            try
            {
                var stored = Load();
                edited = !_unsaved && stored.Presets is { } current ? current : [.. _presets];
                if (!edit(edited))
                {
                    _presets = edited;
                    return;
                }
                _presets = edited;
                if (stored.Damaged)
                    _file.KeepDamagedCopy();
                _file.Write(JsonSerializer.Serialize(new PresetFile { Version = CurrentVersion, Presets = _presets }, PresetJsonContext.Readable.PresetFile));
                _unsaved = false;
                SaveError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (edited is null && !edit(_presets))
                    return;
                _unsaved = true;
                SaveError = $"Couldn't save the presets: {ex.Message}";
                AppLog.Write(SaveError);
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <param name="Presets">The file's presets, brought up to this version; null when there is no file or none of it can be read.</param>
    /// <param name="Migrated">They differ from what the file says.</param>
    /// <param name="Damaged">Something in the file couldn't be read.</param>
    private readonly record struct Stored(List<Preset>? Presets, bool Migrated, bool Damaged);

    /// <summary>Reads the file, leaving out presets that make no sense: one bad entry doesn't cost the others.</summary>
    private Stored Load()
    {
        if (_file.Read() is not { } text)
            return default;
        var presets = new List<Preset>();
        var version = 0;
        var skipped = 0;
        try
        {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.TryGetProperty("version", out var number))
                version = number.GetInt32();
            foreach (var entry in json.RootElement.GetProperty("presets").EnumerateArray())
            {
                if (Parse(entry) is { } preset)
                    presets.Add(preset.WithDefaults());
                else
                    skipped++;
            }
        }
        // InvalidOperationException, FormatException: a value of another type than expected.
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new Stored(null, false, Damaged: true);
        }
        if (presets.Count == 0 && skipped > 0)
            return new Stored(null, false, Damaged: true);
        var migrated = version < CurrentVersion && Migrate(presets, version);
        migrated |= RepairKinds(presets);
        return new Stored(presets, migrated, Damaged: skipped > 0);
    }

    private static Preset? Parse(JsonElement entry)
    {
        try
        {
            return entry.Deserialize(PresetJsonContext.Readable.Preset) is { Name: not null, Arguments: not null } preset
                && !string.IsNullOrWhiteSpace(preset.Id) ? preset : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal sealed class PresetFile
    {
        public int Version { get; set; }
        public List<Preset> Presets { get; set; } = [];
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PresetStore.PresetFile))]
internal sealed partial class PresetJsonContext : JsonSerializerContext
{
    /// <summary>Keeps quotes and non-ASCII (e.g. Cyrillic paths) readable instead of \\u-escapes.</summary>
    private static PresetJsonContext? _readable;

    public static PresetJsonContext Readable => _readable ??= new(new JsonSerializerOptions(Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
