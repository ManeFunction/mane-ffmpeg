using System.Diagnostics;
using System.Text;
using CliWrap;
using CliWrap.Buffered;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.Core.Platforms.Windows;

namespace ManeFfmpeg.Core.Tests;

#pragma warning disable CA1416 // The text and path rules are checked everywhere; [WindowsFact] tests touch the system.

/// <summary>Windows' rules that are plain text and paths, checked on any system.</summary>
public class WindowsPlatformRuleTests
{
    private static readonly WindowsPlatform Windows = new();

    [Theory]
    [InlineData("-c:v", "-c:v")]
    [InlineData("libx265", "libx265")]
    [InlineData(@"C:\ffmpeg\bin\ffmpeg.exe", @"C:\ffmpeg\bin\ffmpeg.exe")]
    [InlineData(@"C:\Program Files\out.mp4", @"'C:\Program Files\out.mp4'")]
    [InlineData("it's.mp4", "'it''s.mp4'")]
    [InlineData("scale=1280:-2,fps=30", "'scale=1280:-2,fps=30'")]
    [InlineData("@list", "'@list'")]
    [InlineData("", "''")]
    public void Quotes_arguments_for_PowerShell(string argument, string expected) =>
        Assert.Equal(expected, Windows.QuoteCommandArgument(argument));

    [Fact]
    public void Commands_run_through_the_call_operator() => Assert.Equal("& ", Windows.CommandLinePrefix);

    [Fact]
    public void Tools_are_exe_files()
    {
        Assert.Equal("ffmpeg.exe", Windows.ExecutableFileName("ffmpeg"));
        Assert.Equal("winget.exe", Windows.ExecutableFileName("winget.exe"));
    }

    [Fact]
    public void The_bundled_libmpv_comes_first_after_an_explicit_path()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"), Windows.LibMpvCandidates(null).First());
        Assert.Equal(@"D:\mpv\libmpv-2.dll", Windows.LibMpvCandidates(@"D:\mpv\libmpv-2.dll").First());
        Assert.Equal(["libmpv-2.dll", "mpv-2.dll", "mpv-1.dll"], Windows.LibMpvLoaderNames);
        Assert.Null(Windows.LibMpvRelaunchEnvironment(@"C:\x\libmpv-2.dll"));
    }

    [Fact]
    public void Project_files_open_with_the_quoted_executable() =>
        Assert.Equal("\"C:\\Apps\\Mane FFmpeg\\ManeFfmpeg.exe\" \"%1\"", WindowsPlatform.OpenCommand(@"C:\Apps\Mane FFmpeg\ManeFfmpeg.exe"));

    [Fact]
    public void Encoded_commands_are_utf16_base64() =>
        Assert.Equal("Write-Host 'é'", Encoding.Unicode.GetString(Convert.FromBase64String(WindowsPlatform.EncodeCommand("Write-Host 'é'"))));

    [Fact]
    public void Only_ffmpeg_is_installed_with_winget()
    {
        var winget = new WingetInstaller(() => null, _ => { });
        Assert.Equal("Gyan.FFmpeg", winget.PackageFor("ffmpeg"));
        Assert.Null(winget.PackageFor("libmpv"));
        Assert.Equal("winget install -e --id Gyan.FFmpeg", winget.InstallCommand(["Gyan.FFmpeg"]));
    }

    [Theory]
    [InlineData(unchecked((int)0x8A15002B), true)] // found installed, no newer version
    [InlineData(unchecked((int)0x8A150061), true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(unchecked((int)0x8A150014), false)]
    public void Winget_reporting_the_package_as_installed_counts_as_installed(int code, bool installed) =>
        Assert.Equal(installed, WingetInstaller.MeansAlreadyInstalled(code));

    [Fact]
    public void Path_entries_are_trimmed_unquoted_and_expanded()
    {
        const string variable = "MANE_FFMPEG_TEST_TOOLS";
        Environment.SetEnvironmentVariable(variable, @"D:\Tools");
        try
        {
            Assert.Equal(
                [@"C:\a", @"C:\Program Files\b", @"D:\Tools\bin", @"%MANE_FFMPEG_UNSET%\x"],
                WindowsPlatform.SplitPath(@" C:\a ;;  ;""C:\Program Files\b"";%MANE_FFMPEG_TEST_TOOLS%\bin;%MANE_FFMPEG_UNSET%\x;"));
            Assert.Empty(WindowsPlatform.SplitPath(null));
            Assert.Empty(WindowsPlatform.SplitPath(" ; ;"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void Portable_winget_packages_are_searched_newest_first()
    {
        var root = Directory.CreateTempSubdirectory("mane-ffmpeg-winget").FullName;
        try
        {
            var package = Path.Combine(root, "Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe");
            Directory.CreateDirectory(Path.Combine(package, "ffmpeg-7.1-full_build", "bin"));
            Directory.CreateDirectory(Path.Combine(package, "ffmpeg-8.0-full_build", "bin"));
            Directory.CreateDirectory(Path.Combine(package, "ffmpeg-10.0-full_build", "bin"));
            Directory.CreateDirectory(Path.Combine(package, "unversioned", "bin"));
            Directory.CreateDirectory(Path.Combine(package, "no-bin-here"));
            Directory.CreateDirectory(Path.Combine(root, "Other.Package_x", "y", "bin"));
            Assert.Equal(
                [
                    Path.Combine(package, "ffmpeg-10.0-full_build", "bin"),
                    Path.Combine(package, "ffmpeg-8.0-full_build", "bin"),
                    Path.Combine(package, "ffmpeg-7.1-full_build", "bin"),
                    Path.Combine(package, "unversioned", "bin"),
                ],
                WingetInstaller.FfmpegBinDirectories(root));
            Assert.Empty(WingetInstaller.FfmpegBinDirectories(Path.Combine(root, "missing")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Winget_is_waited_for_until_it_shows_up()
    {
        string? winget = null;
        var opened = new List<string>();
        var installer = new WingetInstaller(() => winget, opened.Add);
        Assert.Contains("Microsoft Store", await installer.StartManagerInstallAsync(""));
        Assert.Equal(WingetInstaller.AppInstallerPage, Assert.Single(opened));
        var waiting = installer.WaitForManagerInstallAsync("", CancellationToken.None);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        winget = @"C:\Users\x\AppData\Local\Microsoft\WindowsApps\winget.exe";
        Assert.Equal(0, await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void The_package_marker_lists_the_packages_files()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-marker").FullName;
        try
        {
            string[] usual = ["ManeFfmpeg.exe", "libmpv-2.dll", "THIRD-PARTY-NOTICES.txt", ".mane-ffmpeg-package"];
            Assert.Equal(usual, WindowsPlatform.PackageEntries(dir));
            var marker = Path.Combine(dir, WindowsPlatform.PackageMarker);
            File.WriteAllText(marker, "");
            Assert.Equal(usual, WindowsPlatform.PackageEntries(dir));
            File.WriteAllText(marker, "ManeFfmpeg.exe\r\n\n..\nC:\\Windows\nlib\n");
            Assert.Equal(["ManeFfmpeg.exe", "lib"], WindowsPlatform.PackageEntries(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_update_script_is_PowerShell_with_a_byte_order_mark()
    {
        var dir = Directory.CreateTempSubdirectory("mane-ffmpeg-ps1").FullName;
        try
        {
            var installed = Path.Combine(dir, "Mane FFmpeg");
            var plan = new UpdatePlan(installed, Path.Combine(dir, "it's new"), new Version(1, 2, 3), [11, 22], Relaunch: true,
                Reopen: [Path.Combine(dir, "a b.mfvp")], Path.Combine(dir, "update.log"), CleanUp: Path.Combine(dir, "work"));
            var script = Windows.WriteUpdateScript(dir, plan);
            var bytes = File.ReadAllBytes(script);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.Contains("\r\n", text);
            Assert.Contains($"$installed = '{installed}'", text);
            Assert.Contains("$staged = '" + Path.Combine(dir, "it''s new") + "'", text);
            Assert.Contains("foreach ($id in @(11, 22))", text);
            Assert.Contains($"-ArgumentList '\"{Path.Combine(dir, "a b.mfvp")}\"'", text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>Windows' system calls and scripts, on Windows.</summary>
public class WindowsPlatformTests
{
    private static readonly WindowsPlatform Windows = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-windows").FullName;

    private string Installed => Path.Combine(_dir, "apps", "Mane FFmpeg");
    private string Staged => Path.Combine(_dir, "work", "new", "Mane FFmpeg");
    private string Log => Path.Combine(_dir, "logs", "update.log");

    private static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>
    /// Runs the update script the way the app starts it. <paramref name="workingDirectory"/> overrides the folder it
    /// starts in (System32).
    /// </summary>
    private async Task<string> RunUpdateAsync(string? staged = null, IReadOnlyList<int>? waitFor = null, string? workingDirectory = null)
    {
        var plan = new UpdatePlan(Installed, staged ?? Staged, new Version(1, 2, 3), waitFor ?? [], Relaunch: false, Reopen: [], Log,
            CleanUp: Path.Combine(_dir, "work"));
        var script = Windows.WriteUpdateScript(Path.Combine(_dir, "script"), plan);
        var start = WindowsPlatform.DetachedScriptStart(script);
        await Cli.Wrap(start.FileName).WithArguments(start.ArgumentList).WithWorkingDirectory(workingDirectory ?? start.WorkingDirectory)
            .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
        return File.ReadAllText(Log);
    }

    private string[] AppsEntries() => [.. Directory.GetFileSystemEntries(Path.Combine(_dir, "apps")).Select(Path.GetFileName).OfType<string>()];

    private void WriteBothVersions()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg.exe"), "old");
        WriteFile(Path.Combine(Installed, WindowsPlatform.PackageMarker), "ManeFfmpeg.exe\r\nremoved.dll\r\nlib\r\nzz-locked.dll\r\n.mane-ffmpeg-package\r\n");
        WriteFile(Path.Combine(Installed, "removed.dll"), "old");
        WriteFile(Path.Combine(Installed, "lib", "old.dll"), "old");
        WriteFile(Path.Combine(Installed, "zz-locked.dll"), "old");
        WriteFile(Path.Combine(Staged, "ManeFfmpeg.exe"), "new");
        WriteFile(Path.Combine(Staged, WindowsPlatform.PackageMarker), "");
    }

    [WindowsFact]
    public async Task The_update_script_replaces_the_app_folder()
    {
        WriteBothVersions();

        var log = await RunUpdateAsync();

        Assert.Contains("Installed.", log);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg.exe")));
        Assert.False(File.Exists(Path.Combine(Installed, "removed.dll")));
        Assert.Equal(["Mane FFmpeg"], Directory.GetFileSystemEntries(Path.Combine(_dir, "apps")).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(_dir, "work")));
    }

    /// <summary>What the user keeps in the app's folder, whichever way the folder is replaced.</summary>
    [WindowsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_update_script_keeps_the_users_own_files(bool folderIsHeld)
    {
        WriteBothVersions();
        WriteFile(Path.Combine(Installed, "ffmpeg.exe"), "mine");
        WriteFile(Path.Combine(Installed, "projects", "trip.mfvp"), "mine");
        WriteFile(Path.Combine(Installed, "clash.txt"), "mine");
        WriteFile(Path.Combine(Staged, "clash.txt"), "new");

        var log = await RunUpdateAsync(workingDirectory: folderIsHeld ? Installed : null);

        Assert.Contains("Installed.", log);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg.exe")));
        Assert.False(File.Exists(Path.Combine(Installed, "removed.dll")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Installed, "ffmpeg.exe")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Installed, "projects", "trip.mfvp")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "clash.txt")));
        var kept = Assert.Single(AppsEntries(), name => name != "Mane FFmpeg");
        Assert.StartsWith("Mane FFmpeg - your files", kept);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_dir, "apps", kept, "clash.txt")));
    }

    [WindowsFact]
    public async Task The_uninstall_script_keeps_the_users_own_files()
    {
        WriteBothVersions();
        WriteFile(Path.Combine(Installed, "ffmpeg.exe"), "mine");
        var log = Path.Combine(_dir, "uninstall.log");
        async Task RunAsync()
        {
            var script = Windows.WriteUninstallScript(Path.Combine(_dir, "script"), new UninstallPlan(Windows.UninstallApp(Installed), [], [], log));
            var start = WindowsPlatform.DetachedScriptStart(script);
            await Cli.Wrap(start.FileName).WithArguments(start.ArgumentList).WithWorkingDirectory(start.WorkingDirectory)
                .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync();
        }

        await RunAsync();
        Assert.Equal(["ffmpeg.exe"], Directory.GetFileSystemEntries(Installed).Select(Path.GetFileName));

        File.Delete(Path.Combine(Installed, "ffmpeg.exe"));
        await RunAsync();
        Assert.Empty(AppsEntries());
        Assert.Contains("Uninstalled.", File.ReadAllText(log));
    }

    /// <summary>
    /// Started from Explorer, the app's current folder is its own folder, and a child process that inherits it keeps
    /// Windows from renaming that folder: the update never went in (2026-11-18 tester report).
    /// </summary>
    [WindowsFact]
    public void The_update_script_starts_outside_the_app_folder() =>
        Assert.Equal(Environment.SystemDirectory, WindowsPlatform.DetachedScriptStart(@"C:\x\apply-update.ps1").WorkingDirectory);

    /// <summary>The tester's case: the script runs with the app folder as its current one, so the folder can't be renamed.</summary>
    [WindowsFact]
    public async Task The_update_script_replaces_what_is_inside_a_folder_it_cannot_rename()
    {
        WriteBothVersions();

        var log = await RunUpdateAsync(workingDirectory: Installed);

        Assert.Contains("replacing what's inside it instead", log);
        Assert.Contains("Installed.", log);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg.exe")));
        Assert.True(File.Exists(Path.Combine(Installed, WindowsPlatform.PackageMarker)));
        Assert.False(File.Exists(Path.Combine(Installed, "removed.dll")));
        Assert.False(Directory.Exists(Path.Combine(Installed, "lib")));
        Assert.Equal(["Mane FFmpeg"], AppsEntries());
        Assert.False(Directory.Exists(Path.Combine(_dir, "work")));
    }

    [WindowsFact]
    public async Task The_update_script_puts_the_old_files_back_when_one_stays_locked()
    {
        WriteBothVersions();
        string log;
        // Get-ChildItem lists folders first, so lib and the other files have been moved aside before this one fails.
        using (File.Open(Path.Combine(Installed, "zz-locked.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            log = await RunUpdateAsync(workingDirectory: Installed);

        Assert.Contains("The update failed", log);
        Assert.Contains("zz-locked.dll", log);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg.exe")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "removed.dll")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "lib", "old.dll")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "zz-locked.dll")));
        Assert.True(File.Exists(Path.Combine(Installed, WindowsPlatform.PackageMarker)));
        Assert.Equal(["Mane FFmpeg"], AppsEntries());
    }

    [WindowsFact]
    public async Task The_update_script_keeps_the_old_version_when_the_new_one_is_missing()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg.exe"), "old");

        var log = await RunUpdateAsync(staged: Path.Combine(_dir, "nothing-here"));

        Assert.Contains("The update failed", log);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg.exe")));
    }

    [WindowsFact]
    public async Task The_update_script_waits_for_the_app_to_quit()
    {
        WriteFile(Path.Combine(Installed, "ManeFfmpeg.exe"), "old");
        WriteFile(Path.Combine(Staged, "ManeFfmpeg.exe"), "new");
        using var app = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { CreateNoWindow = true })!;
        var started = Stopwatch.StartNew();

        await RunUpdateAsync(waitFor: [app.Id]);

        Assert.True(started.Elapsed >= TimeSpan.FromSeconds(0.8), $"Didn't wait: {started.Elapsed}");
        Assert.Equal("new", File.ReadAllText(Path.Combine(Installed, "ManeFfmpeg.exe")));
    }

    /// <summary>cmd.exe runs ping as its child, the way a Chocolatey or Scoop shim runs the real ffmpeg.</summary>
    [WindowsFact]
    public async Task A_frozen_process_and_its_children_are_suspended_until_resumed()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true })!;
        try
        {
            // The tree also holds cmd.exe's conhost.exe, which may come first: wait for ping itself.
            int? ping = null;
            for (var i = 0; i < 50 && ping is null; i++)
            {
                await Task.Delay(100);
                ping = WindowsPlatform.ProcessTree(process.Id).Skip(1).FirstOrDefault(id => NameOf(id) == "PING");
            }
            Assert.True(ping is not null, "ping didn't start");

            // The shim and its real child; conhost.exe is Windows' console host, not part of the export's work.
            // A thread that is already blocked (cmd.exe waiting for ping) shows as suspended only once the kernel has
            // delivered the suspend to it, a moment after NtSuspendProcess returns; likewise for resuming.
            var frozen = Windows.Freeze(process.Id);
            foreach (var id in new[] { process.Id, ping.Value })
                await Wait.Until(() => IsSuspended(id), $"pid {id} to be suspended", () => Threads(id));
            frozen.Resume();
            foreach (var id in new[] { process.Id, ping.Value })
                await Wait.Until(() => !IsSuspended(id), $"pid {id} to be resumed", () => Threads(id));
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }

    /// <summary>Cancelling a paused export kills the shim; its suspended child must not outlive it.</summary>
    [WindowsFact]
    public async Task Releasing_a_frozen_tree_ends_the_children_left_behind()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true })!;
        try
        {
            IReadOnlyList<int> tree = [];
            for (var i = 0; i < 50 && tree.Count < 2; i++)
            {
                await Task.Delay(100);
                tree = WindowsPlatform.ProcessTree(process.Id);
            }
            Assert.True(tree.Count >= 2, "ping didn't start");
            var frozen = Windows.Freeze(process.Id);
            // Kill only the shim, the way a cancelled command may leave the real ffmpeg behind.
            process.Kill(entireProcessTree: false);
            process.WaitForExit();
            frozen.Release();
            foreach (var id in tree.Skip(1))
                await Wait.Until(() => !IsRunning(id), $"pid {id} to end");
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string? NameOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.ToUpperInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The process's name and each thread's state, and the app log (which says when a suspend call failed).</summary>
    private static string Threads(int pid)
    {
        using var process = Process.GetProcessById(pid);
        var threads = process.Threads.Cast<ProcessThread>().Select(t =>
            $"{t.Id} {t.ThreadState}{(t.ThreadState == System.Diagnostics.ThreadState.Wait ? $"/{t.WaitReason}" : "")}");
        var log = File.Exists(AppLog.FilePath) ? File.ReadAllText(AppLog.FilePath) : "(no app log)";
        return $"{process.ProcessName}: {string.Join(", ", threads)}\n{log}";
    }

    private static bool IsSuspended(int pid)
    {
        using var process = Process.GetProcessById(pid);
        return process.Threads.Cast<ProcessThread>()
            .All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
    }

    [WindowsFact]
    public async Task Pausable_commands_report_the_program_itself()
    {
        var pid = 0;
        var lines = new List<string>();
        var result = await Windows.StartPausable("cmd.exe", ["/c", "echo hello"], p => pid = p, lines.Add, _ => { }, CancellationToken.None);
        Assert.Equal(0, result.ExitCode);
        Assert.NotEqual(0, pid);
        Assert.Contains("hello", lines);
    }

    [WindowsFact]
    public void Keeping_awake_holds_a_power_request()
    {
        using var awake = Windows.KeepAwake("Mane FFmpeg test");
        Assert.NotSame(NoOp.Instance, awake);
    }

    [WindowsFact]
    public void Tools_are_found_on_PATH_with_exe_appended() =>
        Assert.EndsWith("cmd.exe", Executables.Find("cmd"), StringComparison.OrdinalIgnoreCase);
}
#pragma warning restore CA1416
