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

    private Task<string> RunAsync(UnixPlatform platform, string? app, IReadOnlyList<string> remove, IReadOnlyList<int>? waitFor = null) =>
        RunAsync(platform, app is null ? null : new AppFiles(app), remove, waitFor);

    private async Task<string> RunAsync(UnixPlatform platform, AppFiles? app, IReadOnlyList<string> remove, IReadOnlyList<int>? waitFor = null)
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

    /// <summary>The tarball unpacked into a folder the user already kept things in.</summary>
    [UnixFact]
    public async Task Deletes_only_the_apps_own_files_from_a_folder_with_others()
    {
        var linux = new LinuxPlatform();
        Write("tools/app/ManeFfmpeg");
        foreach (var name in new[] { "install.sh", "mane-ffmpeg.png", "mane-ffmpeg.desktop", "mane-ffmpeg-mime.xml" })
            Write("tools/" + name);
        var video = Write("tools/my videos/a.mp4");

        var log = await RunAsync(linux, linux.UninstallApp(Path.Combine(_dir, "tools", "app")), []);

        Assert.Contains("Uninstalled.", log);
        Assert.True(File.Exists(video));
        Assert.Equal([Path.Combine(_dir, "tools", "my videos")], Directory.GetFileSystemEntries(Path.Combine(_dir, "tools")));

        // Without them, the folder goes too.
        Directory.Delete(Path.Combine(_dir, "tools"), recursive: true);
        File.Delete(Log);
        Write("tools/app/ManeFfmpeg");
        await RunAsync(linux, new AppFiles(Path.Combine(_dir, "tools"), ["app"]), []);
        Assert.False(Directory.Exists(Path.Combine(_dir, "tools")));
    }

    [UnixFact]
    public async Task Leaves_a_copy_that_isnt_a_release_package()
    {
        var dll = Write("dev/ManeFfmpeg.dll");
        var log = await RunAsync(new LinuxPlatform(), (AppFiles?)null, [Path.Combine(_dir, "config")]);
        Assert.Contains("its files stay", log);
        Assert.True(File.Exists(dll));
    }

    [UnixFact]
    public async Task Waits_for_the_app_to_quit()
    {
        Write("config/mane-ffmpeg/settings.json");
        using var app = Process.Start("sleep", "1");
        var started = Stopwatch.StartNew();

        await RunAsync(new LinuxPlatform(), (AppFiles?)null, [Path.Combine(_dir, "config")], waitFor: [app.Id]);

        Assert.True(started.Elapsed >= TimeSpan.FromSeconds(0.8), $"Didn't wait: {started.Elapsed}");
        Assert.False(Directory.Exists(Path.Combine(_dir, "config")));
    }

    [MacFact]
    public async Task Unregisters_a_mac_bundle_before_deleting_it()
    {
        var bundle = Path.Combine(_dir, "Applications", "Mane FFmpeg.app");
        Write("Applications/Mane FFmpeg.app/Contents/MacOS/ManeFfmpeg");
        var script = new MacPlatform().WriteUninstallScript(Path.Combine(_dir, "tmp"), new UninstallPlan(new AppFiles(bundle), [], [], Log));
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
            var all = platform.Uninstall.UninstallDataPaths(keepSettings: false);
            var kept = platform.Uninstall.UninstallDataPaths(keepSettings: true);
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
        // Path.Combine joins with a backslash on Windows, so compare with forward slashes everywhere.
        var paths = new MacPlatform().UninstallDataPaths(keepSettings: false).Select(p => p.Replace('\\', '/'));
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
            string[] files = ["install.sh", "mane-ffmpeg.png", "mane-ffmpeg.desktop", "mane-ffmpeg-mime.xml"];
            var unpacked = Path.Combine(dir, "mane-ffmpeg");
            Directory.CreateDirectory(Path.Combine(unpacked, "app"));
            foreach (var name in files)
                File.WriteAllText(Path.Combine(unpacked, name), "");
            var bundle = linux.UninstallApp(Path.Combine(unpacked, "app"));
            Assert.Equal(unpacked, bundle.Folder);
            Assert.Equal(["app", .. files], bundle.Entries!);

            // Another program's install.sh next to app/ doesn't make the folder ours.
            var loose = Path.Combine(dir, "somewhere", "app");
            Directory.CreateDirectory(loose);
            File.WriteAllText(Path.Combine(dir, "somewhere", "install.sh"), "");
            Assert.Equal(new AppFiles(loose), linux.UninstallApp(loose));

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var standard = linux.UninstallApp(Path.Combine(home, ".local", "opt", "mane-ffmpeg", "app"));
            Assert.Equal(Path.Combine(home, ".local", "opt", "mane-ffmpeg"), standard.Folder);
            Assert.Equal(["app"], standard.Entries!);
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
            var plan = new UninstallPlan(new AppFiles(app), [Path.Combine(dir, "it's config")], [11, 22], Path.Combine(dir, "uninstall.log"));
            var script = new WindowsPlatform().WriteUninstallScript(dir, plan);
            var bytes = File.ReadAllBytes(script);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.Contains("\r\n", text);
            Assert.Contains("foreach ($id in @(11, 22))", text);
            Assert.Contains("Remove-WithRetry '" + Path.Combine(dir, "it''s config") + "'", text);
            Assert.Contains($"$app = '{app}'", text);
            Assert.Contains("Remove-WithRetry $app", text);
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
        var text = FakeUninstall.Uninstaller(new FakeUninstall(), installed: "/Applications/Mane FFmpeg.app").Describe(SettingsChoice.Keep);
        Assert.Contains("• Menu items", text);
        Assert.Contains("your presets and settings stay", text);
        Assert.Contains("The app: /Applications/Mane FFmpeg.app", text);
        Assert.Contains("ffmpeg, libmpv and other tools stay installed", text);
        var loose = FakeUninstall.Uninstaller(new FakeUninstall());
        Assert.Contains("doesn't run from a release package", loose.Describe(SettingsChoice.Remove));
        Assert.Contains("unless you keep them", loose.Describe(SettingsChoice.NotChosen));
    }

    [Fact]
    public void Linux_deletes_the_other_files_when_one_is_missing_or_stuck()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-uninstall-test-").FullName;
        try
        {
            string New(string name)
            {
                var path = Path.Combine(dir, name);
                File.WriteAllText(path, "");
                return path;
            }
            var icon = New("icon.png");
            LinuxPlatform.DeleteFiles(Path.Combine(dir, "missing", "a.desktop"), icon);
            Assert.False(File.Exists(icon));

            // A folder can't be deleted as a file.
            var stuck = Directory.CreateDirectory(Path.Combine(dir, "stuck")).FullName;
            var link = New("mane-ffmpeg");
            var error = Assert.Throws<IOException>(() => LinuxPlatform.DeleteFiles(stuck, link));
            Assert.Contains(stuck, error.Message);
            Assert.False(File.Exists(link));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Every_platform_lists_its_entries_for_the_confirmation()
    {
        foreach (var platform in new IPlatform[] { new MacPlatform(), new LinuxPlatform(), new WindowsPlatform() })
            Assert.Contains(platform.Uninstall.UninstallSteps, step => step.What.Contains(".mfvp", StringComparison.Ordinal));
    }

    [Fact]
    public void Linux_keeps_temporary_files_out_of_the_shared_tmp()
    {
        var linux = new LinuxPlatform();
        Assert.StartsWith(linux.CacheDirectory + "/", linux.TempDirectory);
        Assert.Contains(linux.CacheDirectory, linux.UninstallDataPaths(keepSettings: true));
    }

    [Fact]
    public void Temporary_files_always_go()
    {
        var uninstaller = FakeUninstall.Uninstaller(new FakeUninstall());
        Assert.Contains(Persistence.AppPaths.TempDirectory, uninstaller.DataPaths(keepSettings: true));
        Assert.Contains(Persistence.AppPaths.TempDirectory, uninstaller.DataPaths(keepSettings: false));
    }
}

/// <summary><see cref="Uninstaller.RunAsync"/>'s order of work and its failures, over a fake platform and front end.</summary>
public class UninstallerTests
{
    private sealed class FrontEnd(bool? keep = true, bool ready = true) : IUninstallFrontEnd
    {
        public List<string> Calls { get; } = [];

        public Task RefuseAsync() => Record("refuse");
        public Task<bool?> ConfirmAsync(Uninstaller uninstaller) => Record("confirm").ContinueWith(_ => keep);
        public Task<bool> ReadyToQuitAsync() => Record("ready").ContinueWith(_ => ready);
        public Task FinishAsync(IReadOnlyList<string> problems, string logPath) => Record($"finish {string.Join(", ", problems)}");
        public Task FailedAsync(string message) => Record($"failed {message}");
        public void Quit() => Calls.Add("quit");

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Starts_the_script_after_the_last_word_with_the_user_then_quits()
    {
        var platform = new FakeUninstall();
        var frontEnd = new FrontEnd();
        var startedAtFinish = -1;
        platform.OnStart = () => startedAtFinish = frontEnd.Calls.Count;

        Assert.True(await FakeUninstall.Uninstaller(platform, self: [7]).RunAsync(frontEnd));

        Assert.Equal(["confirm", "ready", "finish ", "quit"], frontEnd.Calls);
        Assert.Equal(3, startedAtFinish);
        Assert.Equal([7], Assert.Single(platform.Plans).WaitFor);
        Assert.Single(platform.Started);
    }

    [Fact]
    public async Task The_script_and_its_log_get_a_folder_of_their_own()
    {
        var platform = new FakeUninstall();
        var dir = Path.Combine(Path.GetTempPath(), $"mane-ffmpeg-uninstall-test-{Guid.NewGuid():N}");
        var uninstaller = new Uninstaller(platform, null, [1], () => [1], () => dir);
        Assert.True(await uninstaller.RunAsync(new FrontEnd()));
        Assert.Equal(Path.Combine(dir, "mane-ffmpeg-uninstall.log"), Assert.Single(platform.Plans).Log);
        Assert.Equal([Path.Combine(dir, "uninstall.sh")], platform.Started);
    }

    [Fact]
    public async Task A_failing_step_still_runs_the_others_and_starts_the_script()
    {
        var ran = new List<string>();
        var platform = new FakeUninstall
        {
            Steps = [new("Broken entry", () => throw new IOException("denied")), new("Menu items", () => ran.Add("menu"))],
        };
        var frontEnd = new FrontEnd(keep: true);

        var app = Path.Combine(Path.GetTempPath(), "app");
        Assert.True(await FakeUninstall.Uninstaller(platform, installed: app).RunAsync(frontEnd));

        Assert.Equal(["menu"], ran);
        Assert.Contains("finish Not removed: Broken entry (denied)", frontEnd.Calls);
        var plan = Assert.Single(platform.Plans);
        Assert.Equal(app, plan.App!.Folder);
        Assert.DoesNotContain("/config", plan.Remove);
        Assert.Contains(Persistence.AppPaths.TempDirectory, plan.Remove);
        Assert.Single(platform.Started);
    }

    [Fact]
    public async Task A_script_that_cannot_start_is_reported_and_nothing_quits()
    {
        var platform = new FakeUninstall { StartFails = new IOException("no shell") };
        var frontEnd = new FrontEnd();
        Assert.False(await FakeUninstall.Uninstaller(platform).RunAsync(frontEnd));
        Assert.Equal("failed no shell", frontEnd.Calls[^1]);
        Assert.DoesNotContain("quit", frontEnd.Calls);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Removes_nothing_when_the_user_backs_out(bool confirmed, bool ready)
    {
        var platform = new FakeUninstall();
        var frontEnd = new FrontEnd(keep: confirmed ? true : null, ready: ready);
        Assert.False(await FakeUninstall.Uninstaller(platform).RunAsync(frontEnd));
        Assert.Empty(platform.Plans);
        Assert.DoesNotContain("quit", frontEnd.Calls);
    }

    [Fact]
    public async Task Refuses_when_the_app_cannot_be_deleted()
    {
        var ran = false;
        var platform = new FakeUninstall { Steps = [new("Menu items", () => ran = true)] };
        var frontEnd = new FrontEnd();
        var missing = Path.Combine(Path.GetTempPath(), $"mane-ffmpeg-missing-{Guid.NewGuid():N}");
        Assert.False(await FakeUninstall.Uninstaller(platform, installed: Path.Combine(missing, "app")).RunAsync(frontEnd));
        Assert.Contains(missing, Assert.Single(frontEnd.Calls));
        Assert.StartsWith("failed ", frontEnd.Calls[0]);
        Assert.False(ran);
        Assert.Empty(platform.Plans);
    }

    [Fact]
    public async Task Refuses_while_another_copy_runs()
    {
        var platform = new FakeUninstall();
        var frontEnd = new FrontEnd();
        Assert.False(await FakeUninstall.Uninstaller(platform, self: [1, 2], running: [1, 2, 3]).RunAsync(frontEnd));
        Assert.Equal(["refuse"], frontEnd.Calls);
        Assert.Empty(platform.Plans);
    }
}

/// <summary>A platform's uninstall part that records what it's asked to do.</summary>
internal sealed class FakeUninstall : IUninstallSupport
{
    public IReadOnlyList<UninstallStep> Steps { get; init; } = [new("Menu items", () => { })];
    public List<UninstallPlan> Plans { get; } = [];
    public List<string> Started { get; } = [];
    public Exception? StartFails { get; init; }
    public Action? OnStart { get; set; }

    public IReadOnlyList<UninstallStep> UninstallSteps => Steps;
    public IReadOnlyList<string> UninstallDataPaths(bool keepSettings) => keepSettings ? ["/cache"] : ["/config", "/cache"];
    public AppFiles UninstallApp(string installed) => new(installed);

    public string WriteUninstallScript(string directory, UninstallPlan plan)
    {
        Plans.Add(plan);
        return Path.Combine(directory, "uninstall.sh");
    }

    public void StartDetachedScript(string script)
    {
        if (StartFails is { } failure)
            throw failure;
        OnStart?.Invoke();
        Started.Add(script);
    }

    public static Uninstaller Uninstaller(FakeUninstall platform, string? installed = null, IReadOnlyList<int>? self = null,
        IReadOnlyList<int>? running = null) =>
        new(platform, installed, self ?? [1], () => running ?? self ?? [1], () => Path.GetTempPath());
}

/// <summary>--uninstall's questions in the terminal.</summary>
public class UninstallCommandTests
{
    private static (Uninstaller Uninstaller, FakeUninstall Platform) Fake(int otherCopies = 0)
    {
        var platform = new FakeUninstall();
        return (FakeUninstall.Uninstaller(platform, self: [1], running: [1, .. Enumerable.Range(1000, otherCopies)]), platform);
    }

    private static async Task<(int Code, string Output)> RunAsync(string input, Uninstaller uninstaller, Action? beforeStart = null)
    {
        var output = new StringWriter();
        var code = await UninstallCommand.RunAsync(new StringReader(input), output, uninstaller, beforeStart);
        return (code, output.ToString());
    }

    [Theory]
    [InlineData("n\ny\n", false)]
    [InlineData("Yes\nY\n", true)]
    [InlineData("maybe\n\nno\nyes\n", false)]
    public async Task Uninstalls_after_both_questions(string input, bool keep)
    {
        var (uninstaller, platform) = Fake();
        var (code, output) = await RunAsync(input, uninstaller);
        Assert.Equal(0, code);
        Assert.Equal(keep, !Assert.Single(platform.Plans).Remove.Contains("/config"));
        Assert.Single(platform.Started);
        Assert.Contains("Keep your presets and settings? [y/n]", output);
        Assert.Contains("Uninstall Mane FFmpeg? [y/n]", output);
        Assert.Contains(keep ? "your presets and settings stay" : "Your presets and settings, caches", output);
    }

    [Theory]
    [InlineData("n\nn\n")]
    [InlineData("y\n")]
    [InlineData("")]
    public async Task Removes_nothing_without_a_yes(string input)
    {
        var (uninstaller, platform) = Fake();
        var (code, output) = await RunAsync(input, uninstaller);
        Assert.Equal(1, code);
        Assert.Empty(platform.Plans);
        Assert.Contains("Nothing was removed.", output);
    }

    [Fact]
    public async Task Starts_the_script_only_once_nothing_waits_on_the_user()
    {
        var (uninstaller, platform) = Fake();
        var startedBeforeEnter = -1;
        var (code, _) = await RunAsync("y\ny\n", uninstaller, beforeStart: () => startedBeforeEnter = platform.Started.Count);
        Assert.Equal(0, code);
        Assert.Equal(0, startedBeforeEnter);
        Assert.Single(platform.Started);
    }

    [Fact]
    public async Task Refuses_while_the_app_runs()
    {
        var (uninstaller, platform) = Fake(otherCopies: 1);
        var (code, output) = await RunAsync("y\ny\n", uninstaller);
        Assert.Equal(1, code);
        Assert.Empty(platform.Plans);
        Assert.Contains("Quit it", output);
        Assert.DoesNotContain("[y/n]", output);
    }
}
