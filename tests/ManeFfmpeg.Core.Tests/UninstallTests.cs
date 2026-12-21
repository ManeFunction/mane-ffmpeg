using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using CliWrap;
using CliWrap.Buffered;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.Core.Platforms.Linux;
using ManeFfmpeg.Core.Platforms.Mac;
using ManeFfmpeg.Core.Platforms.Windows;
using ManeFfmpeg.Core.Uninstall;

namespace ManeFfmpeg.Core.Tests;

/// <summary>The script that deletes the app and its folders once it has quit (macOS and Linux).</summary>
[UnsupportedOSPlatform("windows")]
public sealed class UninstallScriptTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-uninstall").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Log => Path.Combine(_dir, "uninstall.log");

    private string Write(string relative, string text = "x")
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<string> RunAsync(UnixPlatform platform, string? app, IReadOnlyList<string> remove, IReadOnlyList<int>? waitFor = null)
    {
        var script = platform.WriteUninstallScript(Path.Combine(_dir, "tmp"), new UninstallPlan(app, remove, waitFor ?? [], Log));
        await Cli.Wrap("/bin/sh").WithArguments([script]).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
        Assert.False(File.Exists(script), "The script removes itself.");
        return File.ReadAllText(Log);
    }

    [UnixFact]
    public async Task Deletes_the_app_and_the_listed_folders_and_nothing_else()
    {
        Write("opt/mane-ffmpeg/app/ManeFfmpeg");
        Write("config/mane-ffmpeg/presets.json");
        Write("cache/mane-ffmpeg/app.log");
        var kept = Write("config/other-app/settings.json");

        var log = await RunAsync(new LinuxPlatform(), Path.Combine(_dir, "opt", "mane-ffmpeg"),
            [Path.Combine(_dir, "config", "mane-ffmpeg"), Path.Combine(_dir, "cache", "mane-ffmpeg"), Path.Combine(_dir, "not-there")]);

        Assert.Contains("Uninstalled.", log);
        Assert.False(Directory.Exists(Path.Combine(_dir, "opt", "mane-ffmpeg")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "config", "mane-ffmpeg")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "cache", "mane-ffmpeg")));
        Assert.True(File.Exists(kept));
        Assert.DoesNotContain("not-there", log);
    }

    [UnixFact]
    public async Task Leaves_a_copy_that_isnt_a_release_package()
    {
        var dll = Write("dev/ManeFfmpeg.dll");
        var log = await RunAsync(new LinuxPlatform(), app: null, [Path.Combine(_dir, "config")]);
        Assert.Contains("its files stay", log);
        Assert.True(File.Exists(dll));
    }

    [UnixFact]
    public async Task Waits_for_the_app_to_quit()
    {
        Write("config/mane-ffmpeg/settings.json");
        using var app = Process.Start("sleep", "1");
        var started = Stopwatch.StartNew();

        await RunAsync(new LinuxPlatform(), null, [Path.Combine(_dir, "config")], waitFor: [app.Id]);

        Assert.True(started.Elapsed >= TimeSpan.FromSeconds(0.8), $"Didn't wait: {started.Elapsed}");
        Assert.False(Directory.Exists(Path.Combine(_dir, "config")));
    }

    [MacFact]
    public async Task Unregisters_a_mac_bundle_before_deleting_it()
    {
        var bundle = Path.Combine(_dir, "Applications", "Mane FFmpeg.app");
        Write("Applications/Mane FFmpeg.app/Contents/MacOS/ManeFfmpeg");
        var script = new MacPlatform().WriteUninstallScript(Path.Combine(_dir, "tmp"), new UninstallPlan(bundle, [], [], Log));
        Assert.Contains("lsregister' -u \"$app\"", File.ReadAllText(script));

        await Cli.Wrap("/bin/sh").WithArguments([script]).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();

        Assert.Contains("Uninstalled.", File.ReadAllText(Log));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_dir, "Applications")));
    }
}

/// <summary>What each platform deletes, checked on any system.</summary>
#pragma warning disable CA1416 // The Windows rules are plain path and text logic.
public class UninstallPlanTests
{
    [Fact]
    public void Keeping_the_settings_keeps_the_settings_folder_only()
    {
        // Elsewhere .NET puts Windows' roaming and local AppData in one folder, so the Windows rules only hold on Windows.
        IPlatform[] platforms = OperatingSystem.IsWindows() ? [new WindowsPlatform()] : [new MacPlatform(), new LinuxPlatform()];
        foreach (var platform in platforms)
        {
            var all = platform.UninstallDataPaths(keepSettings: false);
            var kept = platform.UninstallDataPaths(keepSettings: true);
            Assert.Contains(platform.ConfigDirectory, all);
            Assert.DoesNotContain(platform.ConfigDirectory, kept);
            Assert.NotEmpty(kept);
            Assert.All(kept, path => Assert.Contains(path, all));
            // Logs and caches always go, whether in their own folder or one around them.
            Assert.Contains(kept, path => platform.LogDirectory.StartsWith(path, StringComparison.Ordinal));
            Assert.Contains(kept, path => platform.CacheDirectory.StartsWith(path, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_mac_copy_goes_with_its_state_and_preferences()
    {
        var paths = new MacPlatform().UninstallDataPaths(keepSettings: false);
        Assert.Contains(paths, p => p.EndsWith("Saved Application State/com.manefunction.maneffmpeg.savedState", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.EndsWith("Preferences/com.manefunction.maneffmpeg.plist", StringComparison.Ordinal));
    }

    [UnixFact]
    public void A_linux_copy_goes_with_its_bundle_folder()
    {
        var linux = new LinuxPlatform();
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-bundle").FullName;
        try
        {
            var unpacked = Path.Combine(dir, "mane-ffmpeg");
            Directory.CreateDirectory(Path.Combine(unpacked, "app"));
            File.WriteAllText(Path.Combine(unpacked, "install.sh"), "");
            Assert.Equal(unpacked, linux.UninstallAppPath(Path.Combine(unpacked, "app")));

            var loose = Path.Combine(dir, "somewhere", "app");
            Assert.Equal(loose, linux.UninstallAppPath(loose));

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.Equal(Path.Combine(home, ".local", "opt", "mane-ffmpeg"),
                linux.UninstallAppPath(Path.Combine(home, ".local", "opt", "mane-ffmpeg", "app")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_windows_script_is_PowerShell_with_a_byte_order_mark()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-ps1").FullName;
        try
        {
            var app = Path.Combine(dir, "Mane FFmpeg");
            var plan = new UninstallPlan(app, [Path.Combine(dir, "it's config")], [11, 22], Path.Combine(dir, "uninstall.log"));
            var script = new WindowsPlatform().WriteUninstallScript(dir, plan);
            var bytes = File.ReadAllBytes(script);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.Contains("\r\n", text);
            Assert.Contains("foreach ($id in @(11, 22))", text);
            Assert.Contains("Remove-WithRetry '" + Path.Combine(dir, "it''s config") + "'", text);
            Assert.Contains($"Remove-WithRetry '{app}'", text);
            Assert.Contains("not uninstalling.", text);
            Assert.Contains("Remove-Item -LiteralPath $PSCommandPath", text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_confirmation_says_what_stays()
    {
        var text = Uninstaller.Describe(keepSettings: true, "/Applications/Mane FFmpeg.app");
        Assert.Contains("your presets and settings stay", text);
        Assert.Contains("The app: /Applications/Mane FFmpeg.app", text);
        Assert.Contains("ffmpeg, libmpv and other tools stay installed", text);
        Assert.Contains("doesn't run from a release package", Uninstaller.Describe(keepSettings: false, app: null));
        Assert.Contains("unless you keep them", Uninstaller.Describe(keepSettings: null, app: null));
    }

    [Fact]
    public void Every_platform_lists_its_entries_for_the_confirmation()
    {
        foreach (var platform in new IPlatform[] { new MacPlatform(), new LinuxPlatform(), new WindowsPlatform() })
            Assert.Contains(platform.UninstallSteps, step => step.What.Contains(".mfvp", StringComparison.Ordinal));
    }

    [Fact]
    public void Temporary_files_always_go()
    {
        Assert.Contains(Persistence.AppPaths.TempDirectory, Uninstaller.DataPaths(keepSettings: true));
        Assert.Contains(Persistence.AppPaths.TempDirectory, Uninstaller.DataPaths(keepSettings: false));
    }
}

/// <summary>--uninstall's questions in the terminal.</summary>
public class UninstallCommandTests
{
    private static (UninstallActions Actions, List<string> Started) Actions(int otherCopies = 0)
    {
        var started = new List<string>();
        return (new UninstallActions(
            () => Enumerable.Range(1000, otherCopies).ToList(),
            keep => keep ? "Removes: caches" : "Removes: presets, caches",
            keep =>
            {
                started.Add($"prepared {keep}");
                return Task.FromResult(new PreparedUninstall([], "script"));
            },
            prepared => started.Add($"started {prepared.Script}")), started);
    }

    private static async Task<(int Code, string Output)> RunAsync(string input, UninstallActions actions, Action? beforeStart = null)
    {
        var output = new StringWriter();
        var code = await UninstallCommand.RunAsync(new StringReader(input), output, actions, beforeStart);
        return (code, output.ToString());
    }

    [Theory]
    [InlineData("n\ny\n", false)]
    [InlineData("Yes\nY\n", true)]
    [InlineData("maybe\n\nno\nyes\n", false)]
    public async Task Uninstalls_after_both_questions(string input, bool keep)
    {
        var (actions, started) = Actions();
        var (code, output) = await RunAsync(input, actions);
        Assert.Equal(0, code);
        Assert.Equal([$"prepared {keep}", "started script"], started);
        Assert.Contains("Keep your presets and settings? [y/n]", output);
        Assert.Contains("Uninstall Mane FFmpeg? [y/n]", output);
        Assert.Contains(keep ? "Removes: caches" : "Removes: presets, caches", output);
    }

    [Theory]
    [InlineData("n\nn\n")]
    [InlineData("y\n")]
    [InlineData("")]
    public async Task Removes_nothing_without_a_yes(string input)
    {
        var (actions, started) = Actions();
        var (code, output) = await RunAsync(input, actions);
        Assert.Equal(1, code);
        Assert.Empty(started);
        Assert.Contains("Nothing was removed.", output);
    }

    [Fact]
    public async Task Starts_the_script_only_once_nothing_waits_on_the_user()
    {
        var (actions, started) = Actions();
        var (code, _) = await RunAsync("y\ny\n", actions, beforeStart: () => started.Add("pressed Enter"));
        Assert.Equal(0, code);
        Assert.Equal(["prepared True", "pressed Enter", "started script"], started);
    }

    [Fact]
    public async Task Refuses_while_the_app_runs()
    {
        var (actions, started) = Actions(otherCopies: 1);
        var (code, output) = await RunAsync("y\ny\n", actions);
        Assert.Equal(1, code);
        Assert.Empty(started);
        Assert.Contains("Quit it", output);
        Assert.DoesNotContain("[y/n]", output);
    }
}
