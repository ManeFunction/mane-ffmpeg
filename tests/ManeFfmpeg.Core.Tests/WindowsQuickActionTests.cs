using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms.Windows;
using Microsoft.Win32;

namespace ManeFfmpeg.Core.Tests;

#pragma warning disable CA1416 // The text rules are checked everywhere; [WindowsFact] tests use the registry.

/// <summary>Presets in Explorer's right-click menu for videos.</summary>
public sealed class WindowsQuickActionTests : IDisposable
{
    private const string TestsKey = @"Software\ManeFfmpegTests";

    /// <summary>Stands in for Software\Classes, so Explorer's real menu is left alone.</summary>
    private readonly string _classes = $@"{TestsKey}\{Guid.NewGuid():N}";

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Registry.CurrentUser.DeleteSubKeyTree(_classes, throwOnMissingSubKey: false);
        // The shared parent goes with the last test's key; another test still running keeps it.
        using (var tests = Registry.CurrentUser.OpenSubKey(TestsKey))
        {
            if (tests is null || tests.SubKeyCount > 0 || tests.ValueCount > 0)
                return;
        }
        try
        {
            Registry.CurrentUser.DeleteSubKey(TestsKey, throwOnMissingSubKey: false);
        }
        catch (InvalidOperationException)
        {
            // Another test added its key meanwhile.
        }
    }

    [Theory]
    [InlineData(@"C:\Program Files\Mane FFmpeg\ManeFfmpeg.exe", @"""C:\Program Files\Mane FFmpeg\ManeFfmpeg.exe""")]
    [InlineData("builtin-share", @"""builtin-share""")]
    [InlineData(@"say ""hi""", @"""say \""hi\""""")]
    [InlineData(@"a\""b", @"""a\\\""b""")]
    [InlineData(@"C:\dir\", @"""C:\dir\\""")]
    [InlineData("", @"""""")]
    public void Arguments_are_quoted_the_way_programs_split_them(string argument, string expected) =>
        Assert.Equal(expected, WindowsQuickActions.Quote(argument));

    [Fact]
    public void An_ampersand_in_a_name_is_shown_not_taken_as_a_shortcut_key() =>
        Assert.Equal("Tom && Jerry 2", WindowsQuickActions.MenuText("Tom & Jerry\n2"));

    private string Items => $@"{_classes}\SystemFileAssociations\video\shell\ManeFfmpeg\shell";

    private WindowsQuickActions Actions() =>
        new(_classes, id => $@"""C:\Apps\ManeFfmpeg.exe"" --quick-action {WindowsQuickActions.Quote(id)}", @"C:\Apps\ManeFfmpeg.exe");

    [WindowsFact]
    public void Presets_are_commands_of_a_submenu_in_the_order_they_were_added()
    {
        var actions = Actions();
        Assert.False(actions.IsInstalled(Preset.Share.Id));
        actions.Install(Preset.Share);
        actions.Install(Preset.ForStorage);
        Assert.True(actions.IsInstalled(Preset.Share.Id));
        Assert.False(actions.IsInstalled(Preset.Harsh.Id));

        using (var menu = Registry.CurrentUser.OpenSubKey($@"{_classes}\SystemFileAssociations\video\shell\ManeFfmpeg")!)
        {
            Assert.Equal("Mane FFmpeg", menu.GetValue("MUIVerb"));
            Assert.Equal("", menu.GetValue("SubCommands"));
        }
        using (var items = Registry.CurrentUser.OpenSubKey(Items)!)
            Assert.Equal(["0001", "0002"], items.GetSubKeyNames().Order());
        using (var share = Registry.CurrentUser.OpenSubKey($@"{Items}\0001")!)
        {
            Assert.Equal("for share (compatibility)", share.GetValue("MUIVerb"));
            Assert.Equal("Player", share.GetValue("MultiSelectModel"));
            Assert.Equal(@"""C:\Apps\ManeFfmpeg.exe"" --quick-action ""builtin-share"" ""%1""",
                share.OpenSubKey("command")!.GetValue(""));
        }

        // A rename keeps the place.
        actions.Install(Preset.Share with { Name = "share small" });
        using (var share = Registry.CurrentUser.OpenSubKey($@"{Items}\0001")!)
            Assert.Equal("share small", share.GetValue("MUIVerb"));

        actions.Remove(Preset.Share.Id);
        Assert.False(actions.IsInstalled(Preset.Share.Id));
        actions.Install(Preset.Share);
        using (var items = Registry.CurrentUser.OpenSubKey(Items)!)
            Assert.Equal(["0002", "0003"], items.GetSubKeyNames().Order());

        // The last one takes the empty submenu with it.
        actions.Remove(Preset.Share.Id);
        actions.Remove(Preset.ForStorage.Id);
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_classes}\SystemFileAssociations\video\shell\ManeFfmpeg"));
    }
}
#pragma warning restore CA1416
