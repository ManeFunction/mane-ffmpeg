using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.UI.Views;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.UI.Services;

/// <summary>Opens project windows; every window is an independent project with its own player and export.</summary>
public sealed class WindowManager
{
    private readonly List<MainWindow> _windows = [];

    /// <summary>Windows still loading their project, and its path.</summary>
    private readonly Dictionary<MainWindow, string> _loading = [];

    public static WindowManager Instance { get; } = new();

    public IReadOnlyList<MainWindow> Windows => _windows;

    public MainWindow OpenNew(MainWindow? cascadeFrom = null)
    {
        var window = new MainWindow(new MainWindowViewModel(AppServices.Instance));
        if (cascadeFrom is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = cascadeFrom.Position + new PixelPoint(32, 32);
        }
        _windows.Add(window);
        window.Closed += (_, _) => _windows.Remove(window);
        window.Show();
        return window;
    }

    /// <summary>
    /// Opens a project: activates its window if it's already open, reuses <paramref name="requester"/>
    /// when that window is still empty, and otherwise opens a new window.
    /// </summary>
    public async Task OpenProjectAsync(string path, MainWindow? requester)
    {
        var full = Path.GetFullPath(path);
        // A project being loaded counts as open: double-clicking it again meanwhile opens nothing new.
        if (_windows.FirstOrDefault(w => FilePaths.Same(_loading.GetValueOrDefault(w) ?? w.ViewModel.FilePath, full)) is { } existing)
        {
            existing.Activate();
            return;
        }
        var target = requester is { ViewModel.IsEmpty: true } && !_loading.ContainsKey(requester) ? requester : OpenNew(requester ?? _windows.LastOrDefault());
        _loading[target] = full;
        try
        {
            await target.ViewModel.LoadProjectAsync(full);
            target.ApplyLayout();
            AppServices.Instance.Settings.AddRecentProject(full);
        }
        catch (Exception ex) when (ex is ProjectFileException or IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"Open project {full} failed: {ex.Message}");
            await Dialogs.InfoAsync(target, "Couldn't open the project", ex.Message);
            if (target != requester && target.ViewModel.IsEmpty)
                target.Close();
        }
        finally
        {
            _loading.Remove(target);
        }
    }

    /// <summary>Opens dropped or passed files: project files open as projects, videos are added to the requester.</summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> paths, MainWindow? requester)
    {
        // At launch, macOS can hand over files before ffmpeg has been found; projects would show their videos
        // as unreadable until then.
        await AppServices.Instance.ToolsLocated;
        foreach (var project in paths.Where(IsProject))
            await OpenProjectAsync(project, requester);
        var media = paths.Where(p => !IsProject(p) && File.Exists(p)).ToList();
        if (media.Count > 0)
        {
            var target = requester ?? _windows.LastOrDefault() ?? OpenNew();
            await target.ViewModel.AddMediaAsync(media);
        }
    }

    /// <summary>
    /// Asks every window in turn to close the way the user would (saving or stopping what they ask to), without closing
    /// any or stopping an export yet. Stops at the first window the user keeps open. When all agreed, the caller does
    /// what quitting is for and then calls <see cref="QuitNow"/>, so a later "Cancel" loses nothing.
    /// </summary>
    public async Task<CloseAll> ConfirmCloseAllAsync()
    {
        var windows = _windows.ToList();
        foreach (var window in windows)
        {
            window.Activate();
            if (!await window.ConfirmCloseAsync(stopExport: false))
                return new CloseAll(windows, window);
        }
        return new CloseAll(windows, Refused: null);
    }

    /// <summary>Stops the exports and closes the windows that agreed in <see cref="ConfirmCloseAllAsync"/>, then quits.</summary>
    public static void QuitNow(IReadOnlyList<MainWindow> windows)
    {
        foreach (var window in windows)
        {
            window.StopExport();
            window.ForceClose();
        }
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    public static bool IsProject(string path) =>
        string.Equals(Path.GetExtension(path), "." + ProjectFile.Extension, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What <see cref="WindowManager.ConfirmCloseAllAsync"/> found.</summary>
/// <param name="Windows">The windows that were open.</param>
/// <param name="Refused">The window the user kept open, or null when every window agreed to close.</param>
public sealed record CloseAll(IReadOnlyList<MainWindow> Windows, MainWindow? Refused);
