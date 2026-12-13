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

/// <summary>Script commands for the Tools menu, Convert audio and the UI thread's latency.</summary>
internal static partial class DebugAutomation
{
    /// <summary>tools-menu [png]: opens the Tools menu, prints its items (and saves the button at 2×)</summary>
    private static async Task ToolsMenuAsync(MainWindow window, string arg)
    {
        var vm = window.ViewModel;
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
    }

    private static async Task ExportFramesAsync(MainWindow window, string[] args)
    {
        var run = window.ViewModel.Export.ExportCommand.ExecuteAsync(null);
        ExportFramesWindow? dialog = null;
        for (var i = 0; i < 100 && dialog is null; i++)
        {
            await Task.Delay(100);
            dialog = window.OwnedWindows.OfType<ExportFramesWindow>().FirstOrDefault();
        }
        if (dialog?.DataContext is not ExportFramesViewModel dvm)
        {
            Console.WriteLine($"[export-frames] no dialog: {window.ViewModel.Export.ExportStatus}");
            await run;
            return;
        }
        dvm.SelectedFormat = dvm.Formats.First(f => f.Format.Id == args[0]);
        dvm.OutputFolder = args[1];
        if (args.Length > 2)
        {
            await Task.Delay(400);
            SaveControl(dialog, 1, args[2]);
        }
        dvm.SaveCommand.Execute(null);
        await run;
        Console.WriteLine($"[export-frames] {window.ViewModel.Export.ExportStatus}\n{window.ViewModel.Export.ExportLog}");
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
}
#endif
