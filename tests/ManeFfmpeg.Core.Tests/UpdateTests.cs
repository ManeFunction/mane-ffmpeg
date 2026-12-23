using System.Diagnostics;
using System.Runtime.Versioning;
using CliWrap;
using CliWrap.Buffered;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.Core.Platforms.Linux;
using ManeFfmpeg.Core.Platforms.Mac;
using ManeFfmpeg.Core.Platforms.Windows;
using ManeFfmpeg.Core.Updates;

namespace ManeFfmpeg.Core.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("v0.9.1", "0.9.1")]
    [InlineData("0.10.0", "0.10.0")]
    [InlineData("v1.2", "1.2.0")]
    [InlineData("v1.0.0-rc.1", "1.0.0")]
    [InlineData("1.4.2+abc", "1.4.2")]
    public void Parses_tags(string tag, string expected) => Assert.Equal(Version.Parse(expected), AppVersion.Parse(tag));

    [Theory]
    [InlineData("Unreleased")]
    [InlineData("")]
    [InlineData("vnext")]
    public void Rejects_non_versions(string tag) => Assert.Null(AppVersion.Parse(tag));

    [Fact]
    public void Assembly_versions_compare_equal_to_tags() =>
        Assert.Equal(AppVersion.Parse("v0.9.0"), AppVersion.Normalize(new Version(0, 9, 0, 0)));
}

public class ChangelogTests
{
    private const string Markdown = """
        # Changelog

        All notable changes to this project will be documented in this file.

        ## [Unreleased]
        ### Added
        - Not out yet.

        ## [0.10.0] - 2026-11-20
        ### Added
        - Ten.

        ## [0.9.2] - 2026-11-10
        ### Fixed
        - Nine two.

        ## [0.9.1] - 2026-11-01
        ### Fixed
        - Nine one.

        ## [0.9.0] - 2026-10-26
        ### Added
        - First release.

        [0.9.1]: https://github.com/ManeFunction/mane-ffmpeg/compare/v0.9.0...v0.9.1
        """;

    [Fact]
    public void Takes_the_versions_after_the_current_one_up_to_the_latest()
    {
        var text = Changelog.Between(Markdown, new Version(0, 9, 0), new Version(0, 9, 2));
        Assert.Equal("""
            ## [0.9.2] - 2026-11-10
            ### Fixed
            - Nine two.

            ## [0.9.1] - 2026-11-01
            ### Fixed
            - Nine one.
            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Leaves_out_unreleased_older_versions_and_link_references()
    {
        var text = Changelog.Between(Markdown, new Version(0, 8, 0), new Version(0, 10, 0))!;
        Assert.Contains("- Ten.", text);
        Assert.Contains("- First release.", text);
        Assert.DoesNotContain("Not out yet", text);
        Assert.DoesNotContain("compare/", text);
    }

    [Fact]
    public void Is_null_without_newer_sections() =>
        Assert.Null(Changelog.Between(Markdown, new Version(0, 10, 0), new Version(0, 10, 0)));
}

/// <summary>The script that swaps the new version in, run on throwaway folders instead of the installed app.</summary>
[UnsupportedOSPlatform("windows")]
public class ApplyUpdateScriptTests
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-update").FullName;

    private string Installed => Path.Combine(_dir, "opt", "app");
    private string Staged => Path.Combine(_dir, "work", "new", "mane-ffmpeg");
    private string Log => Path.Combine(_dir, "logs", "update.log");

    private void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task<string> RunAsync(bool runInstaller = false, IReadOnlyList<int>? waitFor = null, string? staged = null)
    {
        var plan = new UpdatePlan(Installed, staged ?? Staged, new Version(1, 2, 3), waitFor ?? [], Relaunch: false, Reopen: [], Log,
            CleanUp: Path.Combine(_dir, "work"));
        var script = new LinuxPlatform().WriteUpdateScript(Path.Combine(_dir, "work"), plan, runInstaller);
        await Cli.Wrap("/bin/sh").WithArguments([script]).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
        return File.ReadAllText(Log);
    }

    [UnixFact]
    public async Task Replaces_the_app_folder()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg"), "old");
        WriteFile(Path.Combine(Installed, "removed.dll"), "old");
        WriteFile(Path.Combine(Staged, "app", "ManeFfmpeg"), "new");

        var log = await RunAsync();

        Assert.Contains("Installed.", log);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg")));
        Assert.False(File.Exists(Path.Combine(Installed, "removed.dll")));
        Assert.Equal(["app"], Directory.GetFileSystemEntries(Path.Combine(_dir, "opt")).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(_dir, "work")));
    }

    [UnixFact]
    public async Task Keeps_the_old_version_when_the_new_one_is_missing()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg"), "old");

        var log = await RunAsync(staged: Path.Combine(_dir, "nothing-here"));

        Assert.Contains("The update failed", log);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg")));
        Assert.Equal(["app"], Directory.GetFileSystemEntries(Path.Combine(_dir, "opt")).Select(Path.GetFileName));
    }

    [UnixFact]
    public async Task Runs_the_new_install_script_for_the_standard_install()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg"), "old");
        WriteFile(Path.Combine(Staged, "app", "ManeFfmpeg"), "new");
        var install = Path.Combine(Staged, "install.sh");
        // The file type stays off when the user turned it off: install.sh has to know it's an update.
        WriteFile(install, $"#!/bin/sh\n[ \"$1\" = --update ] || exit 1\ncp -R \"$(dirname \"$0\")/app\" '{Path.Combine(_dir, "opt")}/'\n");
        File.SetUnixFileMode(install, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var log = await RunAsync(runInstaller: true);

        Assert.Contains("Installed.", log);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg")));
        Assert.Equal(["app"], Directory.GetFileSystemEntries(Path.Combine(_dir, "opt")).Select(Path.GetFileName));
    }

    [UnixFact]
    public async Task Restores_the_old_version_when_the_install_script_fails()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg"), "old");
        var install = Path.Combine(Staged, "install.sh");
        WriteFile(install, "#!/bin/sh\nexit 3\n");
        File.SetUnixFileMode(install, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var log = await RunAsync(runInstaller: true);

        Assert.Contains("restoring the old version", log);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg")));
    }

    [UnixFact]
    public async Task Waits_for_the_app_to_quit()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg"), "old");
        WriteFile(Path.Combine(Staged, "app", "ManeFfmpeg"), "new");
        using var app = Process.Start("sleep", "1");
        var started = Stopwatch.StartNew();

        await RunAsync(waitFor: [app.Id]);

        Assert.True(started.Elapsed >= TimeSpan.FromSeconds(0.8), $"Didn't wait: {started.Elapsed}");
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg")));
    }

    [MacFact] // uses ditto
    public async Task Replaces_a_mac_app_bundle()
    {
        var bundle = Path.Combine(_dir, "Applications", "Mane FFmpeg.app");
        WriteFile(Path.Combine(bundle, "Contents", "MacOS", "ManeFfmpeg"), "old");
        var staged = Path.Combine(_dir, "work", "new", "Mane FFmpeg.app");
        WriteFile(Path.Combine(staged, "Contents", "MacOS", "ManeFfmpeg"), "new");
        var plan = new UpdatePlan(bundle, staged, new Version(1, 2, 3), [], Relaunch: false, Reopen: [], Log, CleanUp: Path.Combine(_dir, "work"));

        var script = new MacPlatform().WriteUpdateScript(Path.Combine(_dir, "work"), plan);
        await Cli.Wrap("/bin/sh").WithArguments([script]).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();

        Assert.Contains("Installed.", File.ReadAllText(Log));
        Assert.Equal("new", File.ReadAllText(Path.Combine(bundle, "Contents", "MacOS", "ManeFfmpeg")));
        Assert.Equal(["Mane FFmpeg.app"], Directory.GetFileSystemEntries(Path.Combine(_dir, "Applications")).Select(Path.GetFileName));
    }
}

/// <summary>Each platform's package rules, checked on any system.</summary>
#pragma warning disable CA1416 // WindowsPlatform's package rules are plain path logic, so they're checked everywhere.
public class PlatformPackageTests
{
    private static readonly IPlatform Mac = new MacPlatform();
    private static readonly LinuxPlatform Linux = new();
    private static readonly IPlatform Windows = new WindowsPlatform();

    [Fact]
    public void Assets_are_named_like_the_release_workflow_names_them()
    {
        var version = new Version(1, 2, 3);
        Assert.Equal("mane-ffmpeg-1.2.3-osx-arm64.zip", UpdateInstaller.AssetName(Mac, version, "osx-arm64"));
        Assert.Equal("mane-ffmpeg-1.2.3-linux-x64.tar.gz", UpdateInstaller.AssetName(Linux, version, "linux-x64"));
        Assert.Equal("mane-ffmpeg-1.2.3-win-x64.zip", UpdateInstaller.AssetName(Windows, version, "win-x64"));
        Assert.Equal(("osx", "linux", "win"), (Mac.RuntimePrefix, Linux.RuntimePrefix, Windows.RuntimePrefix));
    }

    [Fact]
    public void The_staged_app_is_where_each_package_keeps_it()
    {
        Assert.Equal(Path.Combine("/w/new", "Mane FFmpeg.app", "Contents", "MacOS", "ManeFfmpeg"),
            Mac.UpdateExecutableIn(Path.Combine("/w/new", Mac.UpdateStagedName)));
        Assert.Equal(Path.Combine("/w/new", "mane-ffmpeg", "app", "ManeFfmpeg"),
            Linux.UpdateExecutableIn(Path.Combine("/w/new", Linux.UpdateStagedName)));
        Assert.Equal(Path.Combine("/w/new", "Mane FFmpeg", "ManeFfmpeg.exe"),
            Windows.UpdateExecutableIn(Path.Combine("/w/new", Windows.UpdateStagedName)));
    }

    [Fact]
    public void A_mac_copy_is_the_bundle_it_runs_from()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-bundle").FullName;
        try
        {
            var bundle = Path.Combine(dir, "Mane FFmpeg.app");
            var executable = Path.Combine(bundle, "Contents", "MacOS", "ManeFfmpeg");
            Assert.Null(Mac.UpdateInstalledPath(executable));
            Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
            File.WriteAllText(Path.Combine(bundle, "Contents", "Info.plist"), "");
            Assert.Equal(bundle, Mac.UpdateInstalledPath(executable));
            Assert.Null(Mac.UpdateInstalledPath(Path.Combine(dir, "bin", "ManeFfmpeg")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
        Assert.NotNull(Mac.UpdateCannotReplaceReason("/private/var/folders/x/AppTranslocation/1/d/Mane FFmpeg.app"));
        Assert.Null(Mac.UpdateCannotReplaceReason("/Applications/Mane FFmpeg.app"));
    }

    [UnixFact]
    public void A_linux_copy_is_the_bundle_s_app_folder()
    {
        Assert.Equal(Path.Combine("/opt/x", "app"), Linux.UpdateInstalledPath(Path.Combine("/opt/x", "app", "ManeFfmpeg")));
        Assert.Null(Linux.UpdateInstalledPath("/usr/bin/ManeFfmpeg"));
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "opt", "mane-ffmpeg", "app");
        Assert.True(Linux.RunsInstallerFor(standard));
        Assert.False(Linux.RunsInstallerFor(Path.GetFullPath("/opt/x/app")));
    }

    [Fact]
    public void A_windows_copy_is_the_folder_marked_as_a_package()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-win").FullName;
        try
        {
            var executable = Path.Combine(dir, "ManeFfmpeg.exe");
            Assert.Null(Windows.UpdateInstalledPath(executable));
            File.WriteAllText(Path.Combine(dir, WindowsPlatform.PackageMarker), "");
            Assert.Equal(dir, Windows.UpdateInstalledPath(executable));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
#pragma warning restore CA1416

public class UpdateWorkDirectoryTests
{
    [Fact]
    public void Cleaning_up_leaves_other_copies_updates()
    {
        var updates = Path.GetDirectoryName(UpdateInstaller.WorkDirectory)!;
        // No process has these ids.
        string Folder(string name, int daysOld)
        {
            var path = Directory.CreateDirectory(Path.Combine(updates, name)).FullName;
            File.WriteAllText(Path.Combine(path, "file"), "");
            Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
            return path;
        }
        var own = Folder(Path.GetFileName(UpdateInstaller.WorkDirectory), 0);
        var justQuit = Folder("2000000001", 0);
        var old = Folder("2000000002", 3);
        // Where older versions of the app unpacked.
        var legacy = Folder("new", 3);

        UpdateInstaller.CleanUp();

        Assert.False(Directory.Exists(own));
        Assert.True(Directory.Exists(justQuit));
        Assert.False(Directory.Exists(old));
        Assert.False(Directory.Exists(legacy));
        Directory.Delete(justQuit, recursive: true);
    }

    [Fact]
    public void An_update_that_is_gone_is_not_installed()
    {
        var update = new PreparedUpdate(new Version(9, 9, 9), Path.Combine(UpdateInstaller.WorkDirectory, "gone"));
        Assert.Throws<IOException>(() => UpdateInstaller.Apply(update, "/nowhere/app", [], relaunch: false, []));
    }
}
