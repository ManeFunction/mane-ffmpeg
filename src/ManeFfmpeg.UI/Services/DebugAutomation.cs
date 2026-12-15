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
/// The commands are read here; dialogs, gestures and tools have their own files.
/// </summary>
internal static partial class DebugAutomation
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
                        // export-mode <video|audio|convert|frames>: what the export button does
                        if (arg == "frames")
                            vm.Export.UseFramesModeCommand.Execute(null);
                        else if (arg == "convert")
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
                    case "frame-mark":
                        // frame-mark: marks (or unmarks) the frame at the playhead, as M does in Export frames
                        vm.ToggleFrameMarkCommand.Execute(null);
                        Console.WriteLine($"[frame-mark] {vm.StatusMessage} marks: {string.Join(", ", vm.State.FrameMarks.Select(m => m.Time))}");
                        break;
                    case "export-frames":
                        // export-frames <format id> <folder> [dialog snapshot]: Export frames, confirming its dialog
                        await ExportFramesAsync(window, arg.Split(' ', StringSplitOptions.RemoveEmptyEntries));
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
                        await PresetsKeysAsync(window, arg);
                        break;
                    case "presets-menu":
                        await PresetsMenuAsync(window, arg);
                        break;
                    case "popup-esc":
                        await PopupEscAsync(window, arg);
                        break;
                    case "dropdown-esc":
                        await DropdownEscAsync(window, arg);
                        break;
                    case "presets-snapshot":
                        await PresetsSnapshotAsync(window, arg);
                        break;
                    case "quick-action":
                    {
                        // quick-action <preset id>: adds or removes the preset's Quick Action (Finder, or the Linux file managers' menus), as its button does
                        var presetsVm = new PresetsViewModel();
                        if (presetsVm.Presets.All(p => p.Id != arg))
                            presetsVm.KindIndex = 1;
                        presetsVm.ListSelection = presetsVm.Presets.FirstOrDefault(p => p.Id == arg);
                        presetsVm.ToggleQuickActionCommand.Execute(null);
                        Console.WriteLine($"[quick-action] {arg}: installed={presetsVm.IsQuickAction} button='{presetsVm.QuickActionText}' warnings='{presetsVm.Warnings}'");
                        break;
                    }
                    case "settings-snapshot":
                        await SnapshotWindowAsync(new SettingsWindow(), arg);
                        break;
                    case "update-snapshot":
                        await UpdateSnapshotAsync(window, arg);
                        break;
                    case "setup-snapshot":
                        await SetupSnapshotAsync(window, arg);
                        break;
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
                        await DropdownAsync(window, arg);
                        break;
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
                        await ToolsMenuAsync(window, arg);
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

    private static async Task SaveToAsync(MainWindow window, string path)
    {
        var project = new Project { State = window.ViewModel.State, Layout = window.CaptureLayout() };
        await Core.Persistence.ProjectFile.SaveAsync(project, path);
    }

    private static void Snapshot(MainWindow window, string path)
    {
        SaveControl(window, 1, path);
        window.Video.SaveFrame(path + ".frame.png");
    }

    /// <summary>Saves a control at 2× (192 dpi), as a Retina screen shows it.</summary>
    private static void SaveRetina(Control control, string path) => SaveControl(control, 2, path);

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
