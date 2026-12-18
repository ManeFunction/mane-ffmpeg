using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.Core.Tests;

/// <summary>How a file manager's menu item, or a relaunch, starts this app again.</summary>
public class SelfCommandTests
{
    [Fact]
    public void The_packaged_app_starts_its_own_executable()
    {
        var executable = Path.Combine(Path.GetTempPath(), "Mane FFmpeg", "ManeFfmpeg");
        Assert.Equal([executable], Platform.SelfCommand(executable, "ignored.dll"));
    }

    [Fact]
    public void A_development_build_starts_dotnet_with_the_full_dll_path()
    {
        var dotnet = Path.Combine(Path.GetTempPath(), "sdk", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Assert.Equal([dotnet, Path.GetFullPath("ManeFfmpeg.dll")], Platform.SelfCommand(dotnet, "ManeFfmpeg.dll"));
    }

    [Theory]
    [InlineData("for share\n(small)\t", "for share (small)")]
    [InlineData(" \r\n\t", "Mane FFmpeg")]
    public void Menu_names_are_one_line(string name, string expected) =>
        Assert.Equal(expected, IQuickActions.OneLine(name));
}
