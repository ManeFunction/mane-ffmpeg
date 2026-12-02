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

/// <summary>
/// Development aid: when MANE_FFMPEG_SCRIPT points at a text file, runs its commands against the first
/// window (add, seek, split, export, snapshot…) and prints state, so the real UI can be checked end to end.
/// </summary>
internal static class DebugAutomation
{
    public static void StartIfRequested(MainWindow window)
    {
        if (Environment.GetEnvironmentVariable("MANE_FFMPEG_SCRIPT") is not { Length: > 0 } script || !File.Exists(script))
            return;
        var lines = File.ReadAllLines(script);
        Dispatcher.UIThread.Post(async () => await RunAsync(window, lines), DispatcherPriority.Background);
    }

    private static async Task RunAsync(MainWindow window, string[] lines)
    {
        var vm = window.ViewModel;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var space = line.IndexOf(' ');
            var cmd = space < 0 ? line : line[..space];
            var arg = space < 0 ? "" : line[(space + 1)..].Trim();
            Console.WriteLine($"[script] {line}");
            try
            {
                switch (cmd)
                {
                    case "wait":
                        await Task.Delay(TimeSpan.FromSeconds(double.Parse(arg, CultureInfo.InvariantCulture)));
                        break;
                    case "waitfor":
                        // waitfor ready|idle|loaded
                        for (var i = 0; i < 600; i++)
                        {
                            var done = arg switch
                            {
                                "ready" => vm.Sources.Count > 0 && vm.Sources.All(s => s.Status != Core.Media.SourceStatus.Analyzing),
                                "idle" => !vm.Export.IsExporting,
                                _ => true,
                            };
                            if (done)
                                break;
                            await Task.Delay(100);
                        }
                        break;
                    case "add":
                        await vm.AddMediaAsync(arg.Split('|'));
                        break;
                    case "add-audio":
                        await vm.AddAudioAsync(arg.Split('|'));
                        break;
                    case "files-tab":
                        vm.FilesTab = arg == "audio" ? FileKind.Audio : FileKind.Video;
                        break;
                    case "replace-audio":
                    {
                        // replace-audio <clip index> <audio file index>
                        var parts = arg.Split(' ');
                        vm.ReplaceClipAudio(vm.State.Timeline.Clips[int.Parse(parts[0], CultureInfo.InvariantCulture)].Id,
                            vm.AudioFiles[int.Parse(parts[1], CultureInfo.InvariantCulture)].Id);
                        break;
                    }
                    case "drag-audio":
                    {
                        // drag-audio <audio file index> <timeline seconds> [a2]: a pointer drag from the Audio tab to the A1 row (or A2)
                        var parts = arg.Split(' ');
                        await DragAudioAsync(window, int.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture),
                            parts.Length > 2 && parts[2] == "a2");
                        break;
                    }
                    case "select-track":
                        vm.Timeline.Select(vm.State.AudioTrack[int.Parse(arg, CultureInfo.InvariantCulture)].Id, false, false);
                        break;
                    case "volume":
                        // volume <percent>: the selected clips' volume, as the Selection slider sets it
                        vm.ClipVolume = double.Parse(arg, CultureInfo.InvariantCulture);
                        Console.WriteLine($"[volume] {vm.ClipVolumeText} graph={vm.Preview.Player?.GetString("lavfi-complex")}");
                        break;
                    case "graph":
                        Console.WriteLine($"[graph] {vm.Preview.Player?.GetString("lavfi-complex")} time-pos={vm.Preview.Player?.GetString("time-pos")}");
                        break;
                    case "loop":
                        vm.LoopAudio = arg == "on";
                        break;
                    case "original-audio":
                        vm.RestoreOriginalAudioCommand.Execute(null);
                        break;
                    case "preview-audio":
                        vm.Preview.PreviewSourceCommand.Execute(vm.AudioFiles[int.Parse(arg, CultureInfo.InvariantCulture)]);
                        break;
                    case "open":
                        await WindowManager.Instance.OpenProjectAsync(arg, window);
                        break;
                    case "save":
                        await SaveToAsync(window, arg);
                        break;
                    case "play":
                        if (!vm.Preview.IsPlaying)
                            vm.Preview.PlayPauseCommand.Execute(null);
                        break;
                    case "pause":
                        if (vm.Preview.IsPlaying)
                            vm.Preview.PlayPauseCommand.Execute(null);
                        break;
                    case "seek":
                        vm.Preview.SeekTo(TimeSpan.FromSeconds(double.Parse(arg, CultureInfo.InvariantCulture)), false);
                        break;
                    case "split":
                        vm.SplitCommand.Execute(null);
                        break;
                    case "select":
                        vm.Timeline.Select(vm.State.Timeline.Clips[int.Parse(arg, CultureInfo.InvariantCulture)].Id, false, false);
                        break;
                    case "select-all":
                        vm.SelectAllCommand.Execute(null);
                        break;
                    case "move":
                        // move <insertIndex> (moves the selection)
                        vm.Timeline.MoveSelection(int.Parse(arg, CultureInfo.InvariantCulture));
                        break;
                    case "nudge":
                        vm.NudgeAudio(TimeSpan.FromMilliseconds(double.Parse(arg, CultureInfo.InvariantCulture)));
                        break;
                    case "delete":
                        vm.DeleteSelectionCommand.Execute(null);
                        break;
                    case "undo":
                        vm.UndoCommand.Execute(null);
                        break;
                    case "redo":
                        vm.RedoCommand.Execute(null);
                        break;
                    case "export-mode":
                        // export-mode <video|audio|convert>: what the export button does
                        if (arg == "convert")
                            vm.Export.UseConvertModeCommand.Execute(null);
                        else if (arg == "audio")
                            vm.Export.UseAudioModeCommand.Execute(null);
                        else
                            vm.Export.UseVideoModeCommand.Execute(null);
                        break;
                    case "convert":
                        // convert <format id> [dialog snapshot] [snapshot while running]: Convert audio, confirming its dialog
                        await ConvertAudioAsync(window, arg.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                        break;
                    case "preset":
                        vm.Export.SelectedPreset = vm.Export.Presets.First(p => p.Name == arg);
                        break;
                    case "output":
                        vm.Export.OutputPath = arg;
                        break;
                    case "command":
                        vm.Export.ShowCommand = true;
                        await Task.Delay(1500);
                        Console.WriteLine(vm.Export.CommandPreview);
                        break;
                    case "export":
                        await vm.Export.ExportCommand.ExecuteAsync(null);
                        Console.WriteLine($"[export] {vm.Export.ExportStatus}\n{vm.Export.ExportLog}");
                        break;
                    case "newwindow":
                        WindowManager.Instance.OpenNew(window);
                        break;
                    case "window":
                        // window <index>: later commands target that window
                        window = WindowManager.Instance.Windows[int.Parse(arg, CultureInfo.InvariantCulture)];
                        vm = window.ViewModel;
                        break;
                    case "export-async":
                        _ = vm.Export.ExportCommand.ExecuteAsync(null);
                        break;
                    case "export-pause":
                        vm.Export.PauseExportCommand.Execute(null);
                        break;
                    case "export-resume":
                        vm.Export.ResumeExportCommand.Execute(null);
                        break;
                    case "export-progress":
                        Console.WriteLine($"[progress] {vm.Export.ExportProgressText} paused={vm.Export.IsExportPaused} status={vm.Export.ExportStatus}");
                        break;
                    case "drag":
                    {
                        // drag <ruler|video|audio|a2> <fromSeconds> <toSeconds> [shift] [milliseconds]: by default ten moves,
                        // 16 ms apart; given a duration, a move every 8 ms (and prints the preview frames shown meanwhile)
                        var parts = arg.Split(' ');
                        var duration = parts.Skip(3).Select(p => double.TryParse(p, CultureInfo.InvariantCulture, out var ms) ? ms : (double?)null)
                            .FirstOrDefault(ms => ms is not null);
                        await DragAsync(window, parts[0], double.Parse(parts[1], CultureInfo.InvariantCulture),
                            double.Parse(parts[2], CultureInfo.InvariantCulture), parts.Skip(3).Contains("shift"), duration);
                        break;
                    }
                    case "focus":
                        // focus <x:Name of a control in the window>
                        (window.FindControl<Avalonia.Controls.Control>(arg) ?? throw new InvalidOperationException($"no control {arg}")).Focus();
                        break;
                    case "click":
                    {
                        // click <x:Name of a button in the window>: runs its command, as a click would
                        var button = window.FindControl<Button>(arg) ?? throw new InvalidOperationException($"no button {arg}");
                        button.Command?.Execute(button.CommandParameter);
                        break;
                    }
                    case "keypress":
                    {
                        // Like a real key press: KeyDown then KeyUp, both sent to the focused element.
                        var key = Enum.Parse<Key>(arg);
                        var target = window.FocusManager?.GetFocusedElement() as Avalonia.Interactivity.Interactive ?? window;
                        Console.WriteLine($"[keypress] target={target.GetType().Name}");
                        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = target });
                        await Task.Delay(120);
                        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = target });
                        break;
                    }
                    case "text":
                    {
                        // text <x:Name of a text box> <text>: replaces its text, as typing would (bindings aren't pushed)
                        var parts = arg.Split(' ', 2);
                        var box = window.FindControl<TextBox>(parts[0]) ?? throw new InvalidOperationException($"no text box {parts[0]}");
                        box.Text = parts.Length > 1 ? parts[1] : "";
                        break;
                    }
                    case "focused":
                    {
                        var focused = window.FocusManager?.GetFocusedElement();
                        Console.WriteLine($"[focused] {focused?.GetType().Name ?? "nothing"} {(focused as Control)?.Name}");
                        break;
                    }
                    case "key":
                        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Enum.Parse<Key>(arg), Source = window });
                        break;
                    case "preview-source":
                        vm.Preview.PreviewSourceCommand.Execute(vm.Sources[int.Parse(arg, CultureInfo.InvariantCulture)]);
                        break;
                    case "source-seek":
                        vm.Preview.Player?.Command("seek", arg, "absolute+exact");
                        break;
                    case "compact":
                        vm.Preview.IsCompact = arg == "on";
                        break;
                    case "size":
                        Console.WriteLine($"[size] {window.Width:0}x{window.Height:0} at {window.Position.X},{window.Position.Y} min={window.MinHeight}");
                        break;
                    case "resize":
                    {
                        // resize <width> [height]: sets the window's size (clamped to its minimum, as dragging would be)
                        var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        window.Width = double.Parse(parts[0], CultureInfo.InvariantCulture);
                        if (parts.Length > 1)
                            window.Height = double.Parse(parts[1], CultureInfo.InvariantCulture);
                        await Task.Delay(300);
                        break;
                    }
                    case "bar-width":
                    {
                        // bar-width <width>|off: lays the export bar out at that width (for when a tiling window manager
                        // won't resize the window) and prints where its parts end up
                        window.ExportBar.Width = arg == "off" ? double.NaN : double.Parse(arg, CultureInfo.InvariantCulture);
                        await Task.Delay(300);
                        var bar = window.ExportBar;
                        Console.WriteLine($"[bar-width] window client={window.ClientSize} bounds={window.Bounds.Size} min={window.MinWidth} bar desired={bar.DesiredSize} bounds={bar.Bounds.Size}");
                        foreach (var name in new[] { "SaveToRow", "ExportButton", "ExportModeButton" })
                        {
                            var c = window.FindControl<Control>(name)!;
                            var at = c.TranslatePoint(default, bar) ?? default;
                            Console.WriteLine($"[bar-width] {name} x={at.X:0.#} y={at.Y:0.#} w={c.Bounds.Width:0.#} right={at.X + c.Bounds.Width:0.#} bar={bar.Bounds.Width:0.#}");
                        }
                        break;
                    }
                    case "theme":
                        App.ApplyTheme(Enum.Parse<Core.Persistence.ThemeChoice>(arg, ignoreCase: true));
                        break;
                    case "bounds":
                    {
                        var t = window.TimelineView.TranslatePoint(default, window) ?? default;
                        var v = window.Video.TranslatePoint(default, window) ?? default;
                        Console.WriteLine($"[bounds] {arg} timeline y={t.Y:0.#} h={window.TimelineView.Bounds.Height:0.#} video y={v.Y:0.#} h={window.Video.Bounds.Height:0.#} exporting={vm.Export.IsExporting}");
                        break;
                    }
                    case "snap":
                        vm.SnapToKeyframes = arg == "on";
                        break;
                    case "presets-keys":
                    {
                        // presets-keys <Key> [<Key>…]: sends Cmd/Ctrl+<Key> presses to the arguments box of the presets window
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
                        break;
                    }
                    case "presets-menu":
                    {
                        // presets-menu <Item>[,<Item>…]: clicks Edit menu items of the presets window with its arguments box focused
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
                        break;
                    }
                    case "popup-esc":
                    {
                        // popup-esc presets|settings|ask|about [focus]: opens the popup, presses Esc, reports if it closed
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
                        break;
                    }
                    case "dropdown-esc":
                    {
                        // Opens the settings theme dropdown, presses Esc twice: first closes the dropdown, then the window.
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
                        break;
                    }
                    case "presets-snapshot":
                    {
                        // presets-snapshot [audio] <png>: the presets window, on its Audio tab with "audio"
                        var presets = new PresetsWindow();
                        if (arg.StartsWith("audio ", StringComparison.Ordinal))
                        {
                            ((PresetsViewModel)presets.DataContext!).KindIndex = 1;
                            arg = arg["audio ".Length..];
                        }
                        await SnapshotWindowAsync(presets, arg);
                        break;
                    }
                    case "quick-action":
                    {
                        // quick-action <preset id>: adds or removes the preset's Finder Quick Action, as its button does
                        var presetsVm = new PresetsViewModel();
                        if (presetsVm.Presets.All(p => p.Id != arg))
                            presetsVm.KindIndex = 1;
                        presetsVm.ListSelection = presetsVm.Presets.FirstOrDefault(p => p.Id == arg);
                        presetsVm.ToggleQuickActionCommand.Execute(null);
                        Console.WriteLine($"[quick-action] {arg}: installed={presetsVm.IsQuickAction} button='{presetsVm.QuickActionText}' warnings='{presetsVm.Warnings}'");
                        break;
                    }
                    case "buttons":
                    {
                        // buttons main|presets|settings <png>: the window at 2× and every visible button's bounds,
                        // padding and font, to compare where their labels and icons sit
                        var parts = arg.Split(' ', 2);
                        Window target = parts[0] switch
                        {
                            "presets" => new PresetsWindow(),
                            "settings" => new SettingsWindow(),
                            _ => window,
                        };
                        if (target != window)
                        {
                            target.Show();
                            await Task.Delay(800);
                        }
                        await Task.Delay(300);
                        ReportButtons(target, parts[1]);
                        if (target != window)
                            target.Close();
                        break;
                    }
                    case "settings-snapshot":
                        await SnapshotWindowAsync(new SettingsWindow(), arg);
                        break;
                    case "update-snapshot":
                    {
                        // update-snapshot <fake installed .app> <png>: the update window offering the latest release as if
                        // this were 0.8.0. It then clicks Update and also snapshots the download (<png>.downloading.png)
                        // and the ready step (<png>.ready.png). Nothing is installed.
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
                        break;
                    }
                    case "setup-snapshot":
                    {
                        // setup-snapshot none|<fake manager> <png>: this platform's install dialog offering everything. With
                        // a fake brew (macOS) or winget (Windows) script it clicks Install and also snapshots while the
                        // manager runs (<png>.running.png). "nobrew" still means none.
                        var parts = arg.Split(' ', 2);
                        var brew = parts[0] is "none" or "nobrew" ? null : parts[0];
                        IToolInstaller? installer = Platform.Current.Kind switch
                        {
                            PlatformKind.MacOS => new Core.Platforms.Mac.HomebrewInstaller(() => brew, _ => Task.CompletedTask),
                            PlatformKind.Windows => new Core.Platforms.Windows.WingetInstaller(() => brew, _ => { }),
                            _ => null,
                        };
                        if (installer is null)
                        {
                            Console.WriteLine("[setup] this platform has no install dialog");
                            break;
                        }
                        var setup = new SetupViewModel(SetupViewModel.AllComponents(installer), installer);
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
                        break;
                    }
                    case "crop":
                    {
                        // crop <x> <y> <width> <height> (fractions of the frame) | crop off
                        if (arg == "off")
                        {
                            vm.Preview.CommitCrop(null);
                            break;
                        }
                        var n = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                        vm.Preview.CommitCrop(new CropRect(n[0], n[1], n[2], n[3]));
                        break;
                    }
                    case "crop-edit":
                        if ((arg == "on") != vm.Preview.IsCropping)
                            vm.Preview.ToggleCropCommand.Execute(null);
                        break;
                    case "crop-aspect":
                        vm.Preview.SelectedCropAspect = PreviewViewModel.CropAspects.First(a => a.Name == arg);
                        break;
                    case "crop-drag":
                    {
                        // crop-drag <x1> <y1> <x2> <y2> [shift]: fractions of the overlay's bounds
                        var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var n = parts.Take(4).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                        await CropDragAsync(window, new Point(n[0], n[1]), new Point(n[2], n[3]), parts.Length > 4 && parts[4] == "shift");
                        break;
                    }
                    case "dropdown":
                    {
                        // dropdown <n|settings> <png>: opens the n-th visible dropdown of the window (or the Settings
                        // theme dropdown), saves its list at 2× and prints its rows.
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
                        break;
                    }
                    case "crop-state":
                        Console.WriteLine($"[crop] title='{vm.Preview.PreviewTitle}' editing={vm.Preview.IsCropping} can={vm.Preview.CanCrop} " +
                                          $"crop={vm.State.Crop} shown={window.Video.Crop} picture={vm.Preview.PictureAspect:0.###} frame={vm.Preview.FrameAspect:0.###} " +
                                          $"pixels={vm.Preview.FramePixels} lock={vm.Preview.AspectLock:0.###} reset={vm.Preview.ResetCropCommand.CanExecute(null)} status='{vm.StatusMessage}' undo={vm.History.CanUndo}");
                        break;
                    case "master-volume":
                        vm.Preview.Volume = double.Parse(arg, CultureInfo.InvariantCulture);
                        break;
                    case "mute":
                        // mute [png]: clicks the preview's speaker icon, prints the volume (and saves the icon at 2×)
                        window.SpeakerButton.Command?.Execute(null);
                        await Task.Delay(50);
                        Console.WriteLine($"[mute] volume={vm.Preview.Volume:0.#} muted={vm.Preview.IsMuted} tip='{vm.Preview.MuteTip}'");
                        if (arg.Length > 0)
                            SaveRetina(window.SpeakerButton, arg);
                        break;
                    case "clip-scan":
                        // clip-scan: runs the clipping check to its end and prints what it marked (with marks shown, clears them instead)
                        await vm.ScanClippingCommand.ExecuteAsync(null);
                        Console.WriteLine($"[clip-scan] status='{vm.StatusMessage}' current={vm.ClipMarksCurrent} marks=" +
                                          string.Join(" ", vm.ClipMarks.Select(m => string.Create(CultureInfo.InvariantCulture,
                                              $"{m.Start.TotalSeconds:0.###}-{m.End.TotalSeconds:0.###}({m.PeakDb:+0.0;-0.0})"))));
                        break;
                    case "desync-repair":
                        // desync-repair: runs Tools → Repair de-sync to its end and prints the clips it left
                        await vm.RepairDesyncCommand.ExecuteAsync(null);
                        Console.WriteLine($"[desync-repair] status='{vm.StatusMessage}' clips=" +
                                          string.Join(" ", vm.State.Timeline.Clips.Select(c => string.Create(CultureInfo.InvariantCulture,
                                              $"{c.In.TotalSeconds:0.###}-{c.Out.TotalSeconds:0.###}{(c.AudioOffset != TimeSpan.Zero ? $"@{c.AudioOffset.TotalSeconds:+0.###;-0.###}" : "")}{(c.Volume == 0 ? "(muted)" : "")}"))));
                        break;
                    case "tools-menu":
                        // tools-menu [png]: opens the Tools menu, prints its items (and saves the button at 2×)
                        window.ToolsButton.Flyout?.ShowAt(window.ToolsButton);
                        await Task.Delay(300);
                        if (window.ToolsButton.Flyout is Avalonia.Controls.MenuFlyout menu)
                            Console.WriteLine("[tools-menu] button='" + vm.ToolsText + "' items=" + string.Join(" | ",
                                menu.Items.OfType<Avalonia.Controls.MenuItem>().Select(m => $"{m.Header}{(m.IsEffectivelyEnabled ? "" : " (disabled)")}")));
                        if (arg.Length > 0 && window.ToolsButton.Flyout is Avalonia.Controls.MenuFlyout shown
                            && shown.Items.OfType<Avalonia.Controls.MenuItem>().FirstOrDefault()?.GetVisualAncestors()
                                .OfType<Avalonia.Controls.MenuFlyoutPresenter>().FirstOrDefault() is { } presenter)
                        {
                            SaveRetina(presenter, arg);
                            foreach (var item in presenter.GetVisualDescendants().OfType<Avalonia.Controls.MenuItem>())
                            {
                                var label = item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().FirstOrDefault(t => !string.IsNullOrEmpty(t.Text));
                                Console.WriteLine($"[tools-menu] item y={item.TranslatePoint(default, presenter)?.Y:0.##} h={item.Bounds.Height:0.##} pad={item.Padding} font={item.FontSize} " +
                                                  $"label y={label?.TranslatePoint(default, item)?.Y:0.##} h={label?.Bounds.Height:0.##}");
                            }
                        }
                        window.ToolsButton.Flyout?.Hide();
                        break;
                    case "meters":
                        // meters [png]: the level meters' state (and the mixer strip at 2×)
                        Console.WriteLine($"[meters] width={window.MixerStrip.Bounds.Width:0.#} {window.LevelMeters.Describe()}");
                        if (arg.Length > 0)
                            SaveRetina(window.MixerStrip, arg);
                        break;
                    case "snapshot":
                        await Task.Delay(300);
                        Snapshot(window, arg);
                        break;
                    case "snapshot-export":
                        // The export button with its mode arrow, at 2x.
                        await Task.Delay(300);
                        SaveControl((Control)window.FindControl<Button>("ExportButton")!.Parent!, 2, arg);
                        break;
                    case "state":
                        PrintState(window);
                        break;
                    case "latency":
                        await MeasureLatencyAsync(window, double.Parse(arg, CultureInfo.InvariantCulture));
                        break;
                    case "quit":
                        foreach (var w in WindowManager.Instance.Windows.ToList())
                            w.ForceClose();
                        return;
                    default:
                        Console.WriteLine($"[script] unknown command {cmd}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[script] {cmd} failed: {ex}");
            }
        }
    }

    /// <summary>
    /// How long work posted at input priority waits for the UI thread (what a click waits for), sampled every
    /// 50 ms for <paramref name="seconds"/>, with the video view's frame counters over the same span.
    /// </summary>
    private static async Task MeasureLatencyAsync(MainWindow window, double seconds)
    {
        var samples = new List<double>();
        var before = window.Video.Counters;
        var timingsBefore = window.Video.Timings;
        var mpv = window.ViewModel.Preview.Player;
        double Mpv(string name) => mpv?.GetDouble(name) ?? double.NaN;
        var (posBefore, dropBefore, decDropBefore) = (Mpv("time-pos"), Mpv("frame-drop-count"), Mpv("decoder-frame-drop-count"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var posted = clock.Elapsed;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Input);
            samples.Add((clock.Elapsed - posted).TotalMilliseconds);
            await Task.Delay(50);
        }
        var after = window.Video.Counters;
        var timings = window.Video.Timings;
        var rendered = Math.Max(1, after.Rendered - before.Rendered);
        var presented = Math.Max(1, after.Presented - before.Presented);
        samples.Sort();
        double At(double q) => samples[Math.Min(samples.Count - 1, (int)(q * samples.Count))];
        var span = clock.Elapsed.TotalSeconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"[latency] n={samples.Count} p50={At(0.5):F1}ms p95={At(0.95):F1}ms max={samples[^1]:F1}ms rendered={(after.Rendered - before.Rendered) / span:F1}/s presented={(after.Presented - before.Presented) / span:F1}/s speed={(Mpv("time-pos") - posBefore) / span:F2}x vo-drops={Mpv("frame-drop-count") - dropBefore} dec-drops={Mpv("decoder-frame-drop-count") - decDropBefore} render={(timings.Render - timingsBefore.Render) / rendered:F1}ms/frame present-wait={(timings.PresentWait - timingsBefore.PresentWait) / presented:F1}ms copy={(timings.Copy - timingsBefore.Copy) / presented:F1}ms hwdec={mpv?.GetString("hwdec-current")}"));
    }

    private static async Task SaveToAsync(MainWindow window, string path)
    {
        var project = new Project { State = window.ViewModel.State, Layout = window.CaptureLayout() };
        await Core.Persistence.ProjectFile.SaveAsync(project, path);
    }

    private static async Task ConvertAudioAsync(MainWindow window, string[] args)
    {
        var run = window.ViewModel.Export.ExportCommand.ExecuteAsync(null);
        ConvertAudioWindow? dialog = null;
        for (var i = 0; i < 100 && dialog is null; i++)
        {
            await Task.Delay(100);
            dialog = window.OwnedWindows.OfType<ConvertAudioWindow>().FirstOrDefault();
        }
        if (dialog?.DataContext is not ConvertAudioViewModel dvm)
        {
            Console.WriteLine($"[convert] no dialog: {window.ViewModel.Export.ExportStatus}");
            await run;
            return;
        }
        if (args.Length > 0)
            dvm.SelectedFormat = dvm.Formats.First(f => f.Format.Id == args[0]);
        dvm.NextToSource = false;
        dvm.OutputFolder = Path.Combine(Path.GetTempPath(), "mane-convert-debug");
        if (args.Length > 1)
        {
            await Task.Delay(400);
            SaveControl(dialog, 1, args[1]);
        }
        dvm.ConvertCommand.Execute(null);
        if (args.Length > 2)
        {
            await Task.Delay(700);
            SaveControl(window, 1, args[2]);
        }
        await run;
        Console.WriteLine($"[convert] {window.ViewModel.Export.ExportStatus}\n{window.ViewModel.Export.ExportLog}");
        foreach (var file in window.ViewModel.AudioFiles)
            Console.WriteLine($"[convert] {file.Name}: {file.ConvertText}");
    }

    private static void Snapshot(MainWindow window, string path)
    {
        SaveControl(window, 1, path);
        window.Video.SaveFrame(path + ".frame.png");
    }

    /// <summary>
    /// Mouse drag on the crop overlay, between points given as fractions of its bounds. Sent as raw platform input, so
    /// it is hit-tested and routed like a real mouse: it fails where a user's drag would.
    /// </summary>
    private static async Task CropDragAsync(MainWindow window, Point from, Point to, bool shift)
    {
        var control = window.CropOverlay;
        var size = control.Bounds.Size;
        var origin = control.TranslatePoint(new Point(0, 0), window) ?? default;
        Point At(Point f) => origin + new Point(f.X * size.Width, f.Y * size.Height);
        var mouse = new RawMouse(window);
        var mods = shift ? RawInputModifiers.Shift : RawInputModifiers.None;
        mouse.Send("Move", At(from), mods);
        mouse.Send("LeftButtonDown", At(from), mods | RawInputModifiers.LeftMouseButton);
        for (var i = 1; i <= 10; i++)
        {
            var p = new Point(from.X + (to.X - from.X) * i / 10, from.Y + (to.Y - from.Y) * i / 10);
            mouse.Send("Move", At(p), mods | RawInputModifiers.LeftMouseButton);
            await Task.Delay(16);
        }
        mouse.Send("LeftButtonUp", At(to), mods);
        Console.WriteLine($"[crop-drag] crop={window.ViewModel.State.Crop}");
    }

    /// <summary>
    /// Mouse input as the platform delivers it, through the window's internal input callback (see the project notes):
    /// the types it needs are public at runtime but hidden from compilation, hence reflection.
    /// </summary>
    private sealed class RawMouse
    {
        private static readonly System.Reflection.Assembly Input = typeof(InputElement).Assembly;
        private readonly Delegate _deliver;
        private readonly object _root;
        private readonly object _device;

        public RawMouse(Avalonia.Controls.Window window)
        {
            var impl = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(window)!;
            var topLevelImpl = impl.GetType().GetInterfaces().First(i => i.FullName == "Avalonia.Platform.ITopLevelImpl");
            _deliver = (Delegate)topLevelImpl.GetProperty("Input")!.GetValue(impl)!;
            _root = typeof(TopLevel).GetProperty("InputRoot", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(window)!;
            _device = Activator.CreateInstance(Input.GetType("Avalonia.Input.MouseDevice")!, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true))!;
        }

        /// <summary>Sends a RawPointerEventType (<paramref name="type"/>) at a point in window coordinates.</summary>
        public void Send(string type, Point at, RawInputModifiers modifiers)
        {
            var kind = Enum.Parse(Input.GetType("Avalonia.Input.Raw.RawPointerEventType")!, type);
            var args = Activator.CreateInstance(Input.GetType("Avalonia.Input.Raw.RawPointerEventArgs")!,
                _device, (ulong)Environment.TickCount64, _root, kind, at, modifiers)!;
            _deliver.DynamicInvoke(args);
        }
    }

    /// <summary>Synthetic mouse drag on the timeline, in timeline seconds (x) and track rows (y).</summary>
    private static async Task DragAsync(MainWindow window, string row, double from, double to, bool shift, double? milliseconds = null)
    {
        var control = window.TimelineView;
        var vm = window.ViewModel.Timeline;
        var y = row switch
        {
            "ruler" => TimelineLayout.RulerCenter,
            "video" => TimelineLayout.VideoCenter,
            "a2" => TimelineLayout.TrackCenter,
            _ => TimelineLayout.AudioCenter,
        };
        Point At(double t) => new(TimelineLayout.X(vm.Zoom, vm.Scroll, TimeSpan.FromSeconds(t)), y);
        var origin = control.TranslatePoint(new Point(0, 0), window) ?? default;
        var moves = milliseconds is { } ms ? Math.Max(1, (int)(ms / 8)) : 10;
        var presented = window.Video.Counters.Presented;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await SyntheticDragAsync(control, control, window, origin + At(from), origin + At(to), shift ? KeyModifiers.Shift : KeyModifiers.None,
            moves, milliseconds is null ? 16 : 8, () =>
            {
                if (milliseconds is not null)
                    Console.WriteLine($"[drag] {window.Video.Counters.Presented - presented} preview frames shown in {clock.ElapsedMilliseconds} ms of dragging");
            });
    }

    /// <summary>Synthetic drag of an Audio tab item onto the timeline's audio row at <paramref name="at"/> seconds.</summary>
    private static async Task DragAudioAsync(MainWindow window, int index, double at, bool track = false)
    {
        window.ViewModel.FilesTab = FileKind.Audio;
        await Task.Delay(300);
        var list = window.AudioList;
        var item = list.ContainerFromIndex(index) ?? throw new InvalidOperationException("no such audio file");
        var vm = window.ViewModel.Timeline;
        var from = item.TranslatePoint(new Point(40, 10), window) ?? default;
        var y = track ? TimelineLayout.TrackCenter : TimelineLayout.AudioCenter;
        var to = window.TimelineView.TranslatePoint(new Point(TimelineLayout.X(vm.Zoom, vm.Scroll, TimeSpan.FromSeconds(at)), y), window) ?? default;
        await SyntheticDragAsync(item, list, window, from, to, KeyModifiers.None,
            beforeRelease: () => Console.WriteLine($"[drag-audio] target={vm.AudioDrop?.ClipId ?? "none"} a2={vm.AudioDrop?.TrackStart}"));
    }

    /// <summary>
    /// A mouse drag raised straight on controls (not hit-tested): pressed on <paramref name="pressed"/>, moved and
    /// released on <paramref name="moved"/>, in <paramref name="steps"/> moves <paramref name="delayMs"/> apart.
    /// Points are in <paramref name="root"/>'s coordinates.
    /// </summary>
    private static async Task SyntheticDragAsync(Control pressed, Control moved, Window root, Point from, Point to, KeyModifiers modifiers,
        int steps = 10, int delayMs = 16, Action? beforeRelease = null)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var raw = (modifiers & KeyModifiers.Shift) != 0 ? RawInputModifiers.Shift : RawInputModifiers.None;
        ulong ts = 1;
        pressed.RaiseEvent(new PointerPressedEventArgs(pressed, pointer, root, from, ts++,
            new PointerPointProperties(raw | RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), modifiers));
        for (var i = 1; i <= steps; i++)
        {
            moved.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, moved, pointer, root, from + (to - from) * ((double)i / steps), ts++,
                new PointerPointProperties(raw | RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), modifiers));
            await Task.Delay(delayMs);
        }
        beforeRelease?.Invoke();
        moved.RaiseEvent(new PointerReleasedEventArgs(moved, pointer, root, to, ts,
            new PointerPointProperties(raw, PointerUpdateKind.LeftButtonReleased), modifiers, MouseButton.Left));
    }

    private static async Task SnapshotWindowAsync(Avalonia.Controls.Window dialog, string path)
    {
        dialog.Show();
        await Task.Delay(800);
        SaveSnapshot(dialog, path);
        dialog.Close();
    }

    /// <summary>Saves a control at 2× (192 dpi), as a Retina screen shows it.</summary>
    private static void SaveRetina(Control control, string path) => SaveControl(control, 2, path);

    private static void ReportButtons(Window window, string path)
    {
        SaveControl(window, 2, path);
        foreach (var b in window.GetVisualDescendants().OfType<Button>())
        {
            if (!b.IsEffectivelyVisible || b.TranslatePoint(default, window) is not { } at)
                continue;
            var label = b.Content as string ?? b.Name ?? b.Content?.GetType().Name ?? "?";
            Console.WriteLine(FormattableString.Invariant(
                $"[button] {at.X:0.##}|{at.Y:0.##}|{b.Bounds.Width:0.##}|{b.Bounds.Height:0.##}|{b.Padding}|{b.FontSize}|{string.Join('.', b.Classes)}|{label}"));
        }
    }

    private static void SaveSnapshot(Window dialog, string path) => SaveControl(dialog, 1, path);

    /// <summary>Saves what a control draws at <paramref name="scale"/> times its size (a window rounded down, as before).</summary>
    private static void SaveControl(Control control, double scale, string path)
    {
        var size = scale == 1
            ? new PixelSize((int)control.Bounds.Width, (int)control.Bounds.Height)
            : new PixelSize((int)Math.Ceiling(control.Bounds.Width * scale), (int)Math.Ceiling(control.Bounds.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(control);
        bitmap.Save(path);
        Console.WriteLine($"[snapshot] {path}");
    }

    private static void PrintState(MainWindow window)
    {
        var vm = window.ViewModel;
        Console.WriteLine($"[state] title={vm.Title} snap={vm.SnapToKeyframes} playing={vm.Preview.IsPlaying} playhead={vm.Timeline.Playhead} zoom={vm.Timeline.Zoom:0.##} " +
                          $"preview='{vm.Preview.PreviewMessage}' status='{vm.StatusMessage}' mpv={vm.Preview.Player is not null} " +
                          $"time-pos={vm.Preview.Player?.GetString("time-pos")} vid={vm.Preview.Player?.GetString("vid")} aid={vm.Preview.Player?.GetString("aid")} " +
                          $"path={vm.Preview.Player?.GetString("path")?[..Math.Min(80, vm.Preview.Player?.GetString("path")?.Length ?? 0)]}");
        Console.WriteLine($"[state] video counters={window.Video.Counters} center={window.Video.CenterPixel()}");
        foreach (var s in vm.Sources)
            Console.WriteLine($"[state]   source {s.Name} {s.Status} {s.Details}");
        foreach (var s in vm.AudioFiles)
            Console.WriteLine($"[state]   audio {s.Name} {s.Status} {s.Details}");
        foreach (var c in vm.State.Timeline.Clips)
            Console.WriteLine($"[state]   clip {c.Id} {vm.State.Source(c.SourceId)?.DisplayName} {c.In}–{c.Out} offset={c.AudioOffset.TotalMilliseconds}ms" +
                              (c.ReplacedAudio is { } r ? $" audio={vm.State.AudioFile(r.FileId)?.DisplayName} anchor={r.Anchor} offset={r.Offset.TotalMilliseconds}ms loop={r.Loop}" : "") +
                              (vm.Timeline.Selection.Contains(c.Id) ? " *" : ""));
    }
}
#endif
