using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms.Linux;

namespace ManeFfmpeg.Core.Tests;

/// <summary>Presets in the right-click menu of Nautilus, Dolphin, Nemo and Caja. Unix only: the items are executable files.</summary>
#pragma warning disable CA1416
public sealed class LinuxQuickActionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mane-linux-menus").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Nautilus => Path.Combine(_root, "nautilus", "scripts");
    private string Dolphin => Path.Combine(_root, "kio", "servicemenus");
    private string Nemo => Path.Combine(_root, "nemo", "actions");
    private string Caja => Path.Combine(_root, "caja", "scripts");

    private LinuxQuickActions Actions(bool nautilus = true, bool dolphin = true, bool nemo = true, bool caja = true,
        Func<string, IReadOnlyList<string>>? command = null) =>
        new([
            new(LinuxFileManager.Nautilus, Nautilus, nautilus),
            new(LinuxFileManager.Dolphin, Dolphin, dolphin),
            new(LinuxFileManager.Nemo, Nemo, nemo),
            new(LinuxFileManager.Caja, Caja, caja),
        ], command ?? (id => ["/opt/Mane FFmpeg/ManeFfmpeg", "--quick-action", id]));

    [UnixFact]
    public void A_preset_gets_an_item_in_every_installed_file_manager_and_loses_it_again()
    {
        var actions = Actions(nemo: false);
        Assert.False(actions.IsInstalled(Preset.Share.Id));
        actions.Install(Preset.Share);
        Assert.True(actions.IsInstalled(Preset.Share.Id));
        Assert.False(actions.IsInstalled(Preset.ForStorage.Id));

        var script = Path.Combine(Nautilus, "Mane FFmpeg", "for share (compatibility)");
        Assert.Contains("'/opt/Mane FFmpeg/ManeFfmpeg' '--quick-action' 'builtin-share' \"$@\"", File.ReadAllText(script));
        Assert.True(File.Exists(Path.Combine(Caja, "Mane FFmpeg", "for share (compatibility)")));
        var service = File.ReadAllText(Path.Combine(Dolphin, "mane-ffmpeg-builtin-share.desktop"));
        Assert.Contains("MimeType=video/*;", service);
        Assert.Contains("X-KDE-Submenu=Mane FFmpeg", service);
        Assert.Contains("Name=for share (compatibility)", service);
        Assert.Contains("Exec=\"/opt/Mane FFmpeg/ManeFfmpeg\" \"--quick-action\" \"builtin-share\" %F", service);
        Assert.Contains("Icon=video-x-generic", service);
        // Not installed, so nothing is written for it.
        Assert.False(Directory.Exists(Nemo));
        foreach (var file in new[] { script, Path.Combine(Dolphin, "mane-ffmpeg-builtin-share.desktop") })
            Assert.True(File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserExecute), file);

        actions.Remove(Preset.Share.Id);
        Assert.False(actions.IsInstalled(Preset.Share.Id));
        Assert.Empty(Directory.GetFileSystemEntries(Nautilus));
        Assert.Empty(Directory.GetFileSystemEntries(Caja));
        Assert.Empty(Directory.GetFileSystemEntries(Dolphin));
    }

    [UnixFact]
    public void Uninstalling_removes_every_item_of_the_apps_in_every_file_manager_and_no_other()
    {
        Actions().Install(Preset.Share);
        // Written while Nemo was installed; it's gone now, and so is the preset.
        Actions().Install(Preset.ForStorage with { Id = "deleted-since" });
        var ownScript = Path.Combine(Nautilus, "Mane FFmpeg", "my own script");
        File.WriteAllText(ownScript, "#!/bin/sh\n");
        var ownService = Path.Combine(Dolphin, "someone-else.desktop");
        File.WriteAllText(ownService, "[Desktop Entry]\n");

        Actions(nemo: false).RemoveAll();

        Assert.Equal([ownScript], Directory.GetFiles(Path.Combine(Nautilus, "Mane FFmpeg")));
        Assert.False(Directory.Exists(Path.Combine(Caja, "Mane FFmpeg")));
        Assert.Equal([ownService], Directory.GetFiles(Dolphin));
        Assert.Empty(Directory.GetFiles(Nemo));
    }

    [UnixFact]
    public void A_rename_rewrites_the_items_even_in_a_file_manager_that_was_removed_since()
    {
        Actions().Install(Preset.Share);
        var actions = Actions(dolphin: false, nemo: false, caja: false);
        actions.Install(Preset.Share with { Name = "share small" });
        Assert.Equal(["share small"], Directory.GetFiles(Path.Combine(Nautilus, "Mane FFmpeg")).Select(Path.GetFileName));
        Assert.Equal(["share small"], Directory.GetFiles(Path.Combine(Caja, "Mane FFmpeg")).Select(Path.GetFileName));
        Assert.Contains("Name=share small", File.ReadAllText(Path.Combine(Dolphin, "mane-ffmpeg-builtin-share.desktop")));
        Assert.Contains("Name=share small", File.ReadAllText(Path.Combine(Nemo, "mane-ffmpeg-builtin-share.nemo_action")));
    }

    [UnixFact]
    public void Scripts_with_the_same_name_get_numbers_and_the_users_own_are_left_alone()
    {
        var folder = Path.Combine(Nautilus, "Mane FFmpeg");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "for share (compatibility)"), "#!/bin/sh\necho mine\n");
        var actions = Actions();
        actions.Install(Preset.Share);
        actions.Install(Preset.Share with { Id = "other" });
        Assert.Equal(["for share (compatibility)", "for share (compatibility) (2)", "for share (compatibility) (3)"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(Path.Combine(folder, "for share (compatibility)")));
        actions.Remove(Preset.Share.Id);
        actions.Remove("other");
        Assert.Equal(["for share (compatibility)"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [UnixFact]
    public void Odd_names_and_ids_are_escaped_for_each_format()
    {
        var odd = Preset.ExtractAudio with { Id = "it's 50%\\", Name = ".hidden/a_b & 100%\nnext" };
        var actions = Actions(command: id => ["/opt/my $app", "--quick-action", id]);
        actions.Install(odd);
        Assert.True(actions.IsInstalled(odd.Id));

        // No "/" in a file name, and no leading ".", which would hide the script.
        Assert.Equal(["hidden-a_b & 100% next"], Directory.GetFiles(Path.Combine(Nautilus, "Mane FFmpeg")).Select(Path.GetFileName));
        Assert.Contains("'/opt/my $app' '--quick-action' 'it'\\''s 50%\\'", File.ReadAllText(Path.Combine(Nautilus, "Mane FFmpeg", "hidden-a_b & 100% next")));

        var service = File.ReadAllText(Assert.Single(Directory.GetFiles(Dolphin)));
        Assert.Contains("Name=.hidden/a_b && 100% next", service);
        Assert.Contains("Exec=\"/opt/my \\\\$app\" \"--quick-action\" \"it's 50%%\\\\\\\\\" %F", service);
        Assert.Contains("Icon=audio-x-generic", service);

        var nemo = File.ReadAllText(Assert.Single(Directory.GetFiles(Nemo)));
        Assert.Contains("Name=.hidden/a__b & 100%% next", nemo);
        Assert.Contains("Exec='/opt/my $app' '--quick-action' 'it'\\\\''s 50%%\\\\' %F", nemo);

        actions.Remove(odd.Id);
        Assert.False(actions.IsInstalled(odd.Id));
    }

    [UnixFact]
    public void A_line_break_in_an_id_stays_inside_each_items_command()
    {
        var hostile = Preset.Share with { Id = "x\nExec=touch /tmp/pwned\r\nX-Foo=" };
        var actions = Actions(nautilus: false, caja: false);
        actions.Install(hostile);

        foreach (var file in Directory.GetFiles(Dolphin).Concat(Directory.GetFiles(Nemo)))
        {
            var lines = File.ReadAllLines(file);
            Assert.Single(lines, l => l.StartsWith("Exec=", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, l => l.StartsWith("X-Foo=", StringComparison.Ordinal));
        }
        Assert.Contains("Exec=\"/opt/Mane FFmpeg/ManeFfmpeg\" \"--quick-action\" \"x\\nExec=touch /tmp/pwned\\r\\nX-Foo=\" %F",
            File.ReadAllText(Assert.Single(Directory.GetFiles(Dolphin))));
        Assert.True(actions.IsInstalled(hostile.Id));
    }

    [UnixFact]
    public void The_hint_names_the_installed_file_managers()
    {
        Assert.Equal("Right-click videos in Files (Scripts → Mane FFmpeg) → this preset's name",
            Actions(dolphin: false, nemo: false, caja: false).HowToUse);
        Assert.Equal("Right-click videos in Files (Scripts → Mane FFmpeg), Dolphin (Mane FFmpeg) or Nemo → this preset's name",
            Actions(caja: false).HowToUse);
    }

    [UnixFact]
    public async Task The_script_passes_the_selected_files_as_absolute_paths()
    {
        var output = Path.Combine(_root, "args.txt");
        var actions = Actions(dolphin: false, nemo: false, caja: false,
            command: id => ["/bin/sh", "-c", $"printf '%s\\n' \"$@\" > {Platforms.UnixPlatform.Quote(output)}", "sh", "--quick-action", id]);
        actions.Install(Preset.Share);
        // The shell reports its folder with links resolved (macOS's /var is /private/var).
        var videos = RealPath(Directory.CreateDirectory(Path.Combine(_root, "my videos")).FullName);

        // Nautilus runs it in the folder, with the files relative to it.
        var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Nautilus, "Mane FFmpeg", "for share (compatibility)"))
        {
            WorkingDirectory = videos,
            ArgumentList = { "a b.mov", "sub/c.mp4", "/elsewhere/d.mkv" },
        })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        await Wait.Until(() => File.Exists(output) && File.ReadAllText(output).EndsWith("d.mkv\n"), "the arguments");
        Assert.Equal(["--quick-action", "builtin-share", Path.Combine(videos, "a b.mov"), Path.Combine(videos, "sub/c.mp4"), "/elsewhere/d.mkv"],
            File.ReadAllLines(output));
    }

    private static string RealPath(string path)
    {
        var parent = Path.GetDirectoryName(path);
        var resolved = parent is null ? path : Path.Combine(RealPath(parent), Path.GetFileName(path));
        return new DirectoryInfo(resolved).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? resolved;
    }
}
#pragma warning restore CA1416
