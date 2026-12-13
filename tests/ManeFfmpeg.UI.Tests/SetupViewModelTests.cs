using System.Runtime.Versioning;
using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.Core;
using ManeFfmpeg.Core.Platforms.Mac;

namespace ManeFfmpeg.UI.Tests;

/// <summary>The install dialog's steps, with stand-ins for brew and Terminal.</summary>
[UnsupportedOSPlatform("windows")]
public class SetupViewModelTests
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-ffmpeg-setup").FullName;

    private string StatusFile => Path.Combine(_dir, "install-homebrew.status");

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 250 && !condition(); i++)
            await Task.Delay(20);
        Assert.True(condition());
    }

    private static SetupComponent[] Ffmpeg() => [new SetupComponent("ffmpeg", "ffmpeg", "")];

    private string FakeBrew(string body)
    {
        var path = Path.Combine(_dir, "brew");
        File.WriteAllText(path, $"#!/bin/sh\n{body}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private SetupViewModel Create(Func<string?> findBrew, Func<string, Task>? openInTerminal = null, bool appleSilicon = false) =>
        new(Ffmpeg(), new HomebrewInstaller(findBrew, openInTerminal ?? (_ => Task.CompletedTask), appleSilicon), _dir);

    [UnixFact]
    public void Without_Homebrew_it_offers_to_install_Homebrew_first()
    {
        var vm = Create(() => null);
        Assert.Equal(SetupStep.NeedsManager, vm.Step);
        Assert.True(vm.ShowManager);
        Assert.Equal("Install Homebrew…", vm.PrimaryText);
    }

    [UnixFact]
    public async Task Once_Homebrew_is_installed_it_offers_the_components()
    {
        string? brew = null;
        var opened = new List<string>();
        var vm = Create(() => brew, script =>
        {
            opened.Add(script);
            return Task.CompletedTask;
        });
        var running = vm.ContinueCommand.ExecuteAsync(null);
        await Until(() => vm.Step == SetupStep.WaitingForManager);
        Assert.False(vm.ContinueCommand.CanExecute(null));
        Assert.EndsWith(".command", Assert.Single(opened));

        // The script in Terminal has finished.
        brew = "/opt/homebrew/bin/brew";
        File.WriteAllText(StatusFile, "0\n");
        await running;
        Assert.Equal(SetupStep.Ready, vm.Step);
        Assert.Equal("Install", vm.PrimaryText);
        Assert.False(vm.StatusIsError);
    }

    [UnixFact]
    public async Task A_stopped_Homebrew_installer_can_be_tried_again()
    {
        var vm = Create(() => null, _ =>
        {
            File.WriteAllText(StatusFile, "129\n");
            return Task.CompletedTask;
        });
        await vm.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(SetupStep.NeedsManager, vm.Step);
        Assert.True(vm.StatusIsError);
        Assert.Contains("stopped", vm.Status);
        Assert.True(vm.ContinueCommand.CanExecute(null));
    }

    [UnixFact]
    public void Install_needs_something_selected()
    {
        var vm = Create(() => "/opt/homebrew/bin/brew");
        Assert.Equal(SetupStep.Ready, vm.Step);
        Assert.Equal("brew install ffmpeg", vm.InstallCommand);
        Assert.True(vm.ContinueCommand.CanExecute(null));
        vm.Components[0].IsSelected = false;
        Assert.False(vm.ContinueCommand.CanExecute(null));
    }

    [UnixFact]
    public async Task A_failed_install_shows_brews_output_and_can_be_tried_again()
    {
        var brew = FakeBrew("echo '==> Fetching ffmpeg'; echo 'Error: no bottle available' >&2; exit 1");
        var vm = Create(() => brew);
        await vm.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(SetupStep.Failed, vm.Step);
        Assert.True(vm.StatusIsError);
        Assert.Equal("Try Again", vm.PrimaryText);
        await Until(() => vm.Log?.Contains("Error: no bottle available") == true);
    }

    [UnixFact]
    public async Task Stop_ends_a_running_install()
    {
        var brew = FakeBrew("trap 'kill $!; exit 130' INT\necho ready\nsleep 30 &\nwait");
        var vm = Create(() => brew);
        var running = vm.ContinueCommand.ExecuteAsync(null);
        Assert.True(vm.IsInstalling);
        Assert.Equal("Stop", vm.SecondaryText);
        await Until(() => vm.Log?.Contains("ready") == true);
        vm.DismissCommand.Execute(null);
        await running;
        Assert.Equal(SetupStep.Failed, vm.Step);
        Assert.Equal("Installation stopped.", vm.Status);
    }

    [UnixFact]
    public void On_Intel_Macs_ffmpeg_full_is_a_slower_choice()
    {
        var vm = Create(() => "/usr/local/bin/brew");
        Assert.True(vm.ShowBuilds);
        Assert.Equal(["Standard", "With WebP and JPEG XL"], vm.FfmpegBuilds.Select(b => b.Name));
        Assert.True(vm.FfmpegBuilds[0].IsSelected);
        Assert.Equal("brew install ffmpeg", vm.InstallCommand);
        Assert.Contains("from source", vm.FfmpegBuilds[1].Description);

        vm.FfmpegBuilds[1].IsSelected = true;
        Assert.False(vm.FfmpegBuilds[0].IsSelected);
        Assert.Equal(Homebrew.CompleteFfmpeg, vm.Components[0].Package);
        Assert.Equal("brew install ffmpeg-full", vm.InstallCommand);
    }

    [UnixFact]
    public void On_Apple_Silicon_the_other_build_is_ffmpeg_full_and_the_standard_one_stays_the_default()
    {
        var vm = Create(() => "/opt/homebrew/bin/brew", appleSilicon: true);
        Assert.True(vm.FfmpegBuilds[0].IsSelected);
        Assert.Equal("brew install ffmpeg", vm.InstallCommand);
        Assert.Contains("next to the standard ffmpeg", vm.FfmpegBuilds[1].Description);

        vm.FfmpegBuilds[1].IsSelected = true;
        Assert.Equal("brew install ffmpeg-full", vm.InstallCommand);
    }

    [UnixFact]
    public void The_upgrade_offers_only_the_build_with_WebP_and_JPEG_XL()
    {
        var vm = SetupViewModel.ForImageFormats(new HomebrewInstaller(() => "/opt/homebrew/bin/brew", _ => Task.CompletedTask, appleSilicon: false), _dir);
        Assert.False(vm.ShowBuilds);
        Assert.False(vm.ShowComponents);
        Assert.Equal("Install ffmpeg with WebP and JPEG XL", vm.Title);
        Assert.Contains("several hours", vm.BuildNote);
        Assert.Equal(Homebrew.CompleteFfmpeg, Assert.Single(vm.Components).Package);
    }

    [UnixFact]
    public async Task Building_ffmpeg_says_how_long_it_takes()
    {
        var brew = FakeBrew("trap 'exit 130' INT\nsleep 30 & wait");
        var vm = SetupViewModel.ForImageFormats(new HomebrewInstaller(() => brew, _ => Task.CompletedTask, appleSilicon: false), _dir);
        var running = vm.ContinueCommand.ExecuteAsync(null);
        await Until(() => vm.IsInstalling);
        Assert.Contains("several hours", vm.Status);
        vm.DismissCommand.Execute(null);
        await running;
    }

    [UnixFact]
    public async Task A_successful_install_locates_the_tools_again()
    {
        if (Executables.Find("ffmpeg") is null)
            return;
        var vm = Create(() => FakeBrew("echo '==> Pouring ffmpeg'"));
        await vm.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(SetupStep.Installed, vm.Step);
        Assert.StartsWith("✓ ffmpeg", vm.Status);
        Assert.Equal("Done", vm.PrimaryText);
        Assert.False(vm.HasSecondary);
    }
}
