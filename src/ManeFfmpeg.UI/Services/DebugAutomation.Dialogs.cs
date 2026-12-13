#if DEBUG
#pragma warning disable CS0618 // Bitmap.Save(string) is fine for debug snapshots
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ManeFfmpeg.UI.Controls;
using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.UI.Views;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.Services;

/// <summary>Script commands that open the app's dialogs and popups, press keys in them and snapshot them.</summary>
internal static partial class DebugAutomation
{
    /// <summary>
    /// presets-keys <Key> [<Key>…]: sends Cmd/Ctrl+<Key> presses to the arguments box of the presets window
    /// </summary>
    private static async Task PresetsKeysAsync(MainWindow window, string arg)
    {
        var dialog = new PresetsWindow();
        dialog.Show();
        await Task.Delay(800);
        var box = dialog.FindControl<TextBox>("ArgumentsBox")!;
        box.Focus();
        var modifier = EditMenu.CommandModifier;
        foreach (var k in arg.Split(' '))
        {
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Enum.Parse<Key>(k), KeyModifiers = modifier, Source = box });
            await Task.Delay(400);
            Console.WriteLine($"[presets-keys] after Cmd+{k}: '{box.Text}' sel={box.SelectionStart}-{box.SelectionEnd}");
        }
        dialog.Close();
    }

    /// <summary>
    /// presets-menu <Item>[,<Item>…]: clicks Edit menu items of the presets window with its arguments box focused
    /// </summary>
    private static async Task PresetsMenuAsync(MainWindow window, string arg)
    {
        var dialog = new PresetsWindow();
        dialog.Show();
        await Task.Delay(800);
        var box = dialog.FindControl<TextBox>("ArgumentsBox")!;
        box.Focus();
        var edit = NativeMenu.GetMenu(dialog)!.Items.OfType<NativeMenuItem>().First(i => i.Header == "Edit").Menu!;
        foreach (var header in arg.Split(','))
        {
            var item = edit.Items.OfType<NativeMenuItem>().First(i => i.Header == header);
            var methods = typeof(NativeMenuItem).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            var click = methods.First(m => m.Name.Contains("Click") && m.GetParameters().Length == 0 && !m.Name.StartsWith("get_") && !m.Name.StartsWith("add_") && !m.Name.StartsWith("remove_"));
            click.Invoke(item, null);
            await Task.Delay(400);
            Console.WriteLine($"[presets-menu] after {header} ({click.Name}): '{box.Text}' sel={box.SelectionStart}-{box.SelectionEnd}");
        }
        dialog.Close();
    }

    /// <summary>
    /// popup-esc presets|settings|ask|about [focus]: opens the popup, presses Esc, reports if it closed
    /// </summary>
    private static async Task PopupEscAsync(MainWindow window, string arg)
    {
        var parts = arg.Split(' ');
        Avalonia.Controls.Window popup;
        Task? pending = null;
        switch (parts[0])
        {
            case "presets":
                popup = new PresetsWindow();
                popup.Show(window);
                break;
            case "settings":
                popup = new SettingsWindow();
                popup.Show(window);
                break;
            default:
                pending = parts[0] == "ask"
                    ? Dialogs.AskAsync(window, "Save changes?", "Test", "Save", "Don't save", "Cancel").ContinueWith(t => Console.WriteLine($"[popup-esc] ask result {t.Result}"), TaskScheduler.FromCurrentSynchronizationContext())
                    : Dialogs.InfoAsync(window, "About", "Test");
                await Task.Delay(800);
                popup = window.OwnedWindows.Last();
                break;
        }
        await Task.Delay(800);
        if (parts.Length > 1 && popup.FindControl<Control>(parts[1]) is { } inner)
            inner.Focus();
        var closed = false;
        popup.Closed += (_, _) => closed = true;
        var target = popup.FocusManager?.GetFocusedElement() as Avalonia.Interactivity.Interactive ?? popup;
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = target });
        await Task.Delay(500);
        Console.WriteLine($"[popup-esc] {arg}: focus={target.GetType().Name} closed={closed}");
        if (!closed)
            popup.Close();
        if (pending is not null)
            await pending;
    }

    /// <summary>
    /// Opens the settings theme dropdown, presses Esc twice: first closes the dropdown, then the window.
    /// </summary>
    private static async Task DropdownEscAsync(MainWindow window, string arg)
    {
        var popup = new SettingsWindow();
        popup.Show(window);
        await Task.Delay(800);
        var combo = popup.GetVisualDescendants().OfType<ComboBox>().First();
        combo.Focus();
        combo.IsDropDownOpen = true;
        await Task.Delay(400);
        var closed = false;
        popup.Closed += (_, _) => closed = true;
        for (var i = 1; i <= 2; i++)
        {
            var target = popup.FocusManager?.GetFocusedElement() as Avalonia.Interactivity.Interactive ?? popup;
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = target });
            await Task.Delay(400);
            Console.WriteLine($"[dropdown-esc] Esc #{i}: dropdownOpen={combo.IsDropDownOpen} windowClosed={closed}");
        }
        if (!closed)
            popup.Close();
    }

    /// <summary>
    /// presets-snapshot [audio] <png>: the presets window, on its Audio tab with "audio"
    /// </summary>
    private static async Task PresetsSnapshotAsync(MainWindow window, string arg)
    {
        var presets = new PresetsWindow();
        if (arg.StartsWith("audio ", StringComparison.Ordinal))
        {
            ((PresetsViewModel)presets.DataContext!).KindIndex = 1;
            arg = arg["audio ".Length..];
        }
        await SnapshotWindowAsync(presets, arg);
    }

    /// <summary>
    /// update-snapshot <fake installed .app> <png>: the update window offering the latest release as if
    /// this were 0.8.0. It then clicks Update and also snapshots the download (<png>.downloading.png)
    /// and the ready step (<png>.ready.png). Nothing is installed.
    /// </summary>
    private static async Task UpdateSnapshotAsync(MainWindow window, string arg)
    {
        var parts = arg.Split(' ', 2);
        using var http = Core.Updates.UpdateChecker.CreateHttpClient();
        var current = new Version(0, 8, 0);
        var offer = await Core.Updates.UpdateChecker.CheckAsync(http, current)
            ?? throw new InvalidOperationException("No release newer than 0.8.0.");
        var update = new UpdateViewModel(offer, current, http, parts[0]);
        var dialog = new UpdateWindow(update);
        dialog.Show(window);
        await Task.Delay(800);
        SaveSnapshot(dialog, parts[1]);
        _ = update.PrimaryCommand.ExecuteAsync(null);
        while (update.Progress < 30 && update.IsDownloading)
            await Task.Delay(50);
        SaveSnapshot(dialog, parts[1] + ".downloading.png");
        while (update.IsDownloading)
            await Task.Delay(100);
        await Task.Delay(300);
        SaveSnapshot(dialog, parts[1] + ".ready.png");
        Console.WriteLine($"[update] step={update.Step} status='{update.Status}' staged={update.Prepared?.Staged}");
        dialog.Close();
        Core.Updates.UpdateInstaller.CleanUp();
    }

    /// <summary>
    /// setup-snapshot none|<fake manager> <png>: this platform's install dialog offering everything. With
    /// a fake brew (macOS) or winget (Windows) script it clicks Install and also snapshots while the
    /// manager runs (<png>.running.png). "nobrew" still means none. A third word picks the ffmpeg with WebP and JPEG
    /// XL: "full" in the usual dialog, "formats" for the upgrade one (Export frames' and Settings' Install button).
    /// </summary>
    private static async Task SetupSnapshotAsync(MainWindow window, string arg)
    {
        var parts = arg.Split(' ', 3);
        var brew = parts[0] is "none" or "nobrew" ? null : parts[0];
        var build = parts.Length > 2 ? parts[2] : null;
        IToolInstaller? installer = Platform.Current.Kind switch
        {
            PlatformKind.MacOS => new Core.Platforms.Mac.HomebrewInstaller(() => brew, _ => Task.CompletedTask),
            PlatformKind.Windows => new Core.Platforms.Windows.WingetInstaller(() => brew, _ => { }),
            _ => null,
        };
        if (installer is null)
        {
            Console.WriteLine("[setup] this platform has no install dialog");
            return;
        }
        var setup = build == "formats"
            ? SetupViewModel.ForImageFormats(installer)
            : new SetupViewModel(SetupViewModel.AllComponents(installer), installer);
        if (build == "full")
            setup.FfmpegBuilds[^1].IsSelected = true;
        var dialog = new SetupWindow(setup);
        dialog.Show(window);
        await Task.Delay(800);
        if (brew is not null)
        {
            _ = setup.ContinueCommand.ExecuteAsync(null);
            await Task.Delay(1500);
            SaveSnapshot(dialog, parts[1] + ".running.png");
            while (setup.IsInstalling)
                await Task.Delay(100);
            await Task.Delay(500);
        }
        SaveSnapshot(dialog, parts[1]);
        Console.WriteLine($"[setup] step={setup.Step} status='{setup.Status}'");
        dialog.Close();
    }

    /// <summary>
    /// dropdown <n|settings> <png>: opens the n-th visible dropdown of the window (or the Settings
    /// theme dropdown), saves its list at 2× and prints its rows.
    /// </summary>
    private static async Task DropdownAsync(MainWindow window, string arg)
    {
        var parts = arg.Split(' ', 2);
        Avalonia.Controls.Window? settings = null;
        if (parts[0] == "settings")
        {
            settings = new SettingsWindow();
            settings.Show(window);
            await Task.Delay(800);
        }
        var combo = ((Visual?)settings ?? window).GetVisualDescendants().OfType<ComboBox>()
            .Where(c => c.IsEffectivelyVisible).ElementAt(settings is null ? int.Parse(parts[0], CultureInfo.InvariantCulture) : 0);
        combo.IsDropDownOpen = true;
        await Task.Delay(600);
        var list = (Control)combo.GetVisualDescendants()
            .OfType<Avalonia.Controls.Primitives.Popup>().First().Child!;
        SaveRetina(list, parts[1]);
        foreach (var item in list.GetVisualDescendants().OfType<ComboBoxItem>())
            Console.WriteLine($"[dropdown] item y={item.TranslatePoint(default, list)?.Y:0.##} h={item.Bounds.Height:0.##} font={item.FontSize}");
        combo.IsDropDownOpen = false;
        settings?.Close();
    }

    private static async Task SnapshotWindowAsync(Avalonia.Controls.Window dialog, string path)
    {
        dialog.Show();
        await Task.Delay(800);
        SaveSnapshot(dialog, path);
        dialog.Close();
    }
}
#endif
