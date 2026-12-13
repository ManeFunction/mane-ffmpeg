using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Mpv;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.ViewModels;

public enum SetupStep
{
    /// <summary>The package manager is missing; installing it is offered first.</summary>
    NeedsManager,
    /// <summary>The package manager's installer runs (in Terminal, or the Microsoft Store).</summary>
    WaitingForManager,
    Ready,
    Installing,
    Installed,
    Failed,
}

/// <summary>A missing tool and the package that provides it.</summary>
public sealed partial class SetupComponent(string name, string package, string purpose) : ObservableObject
{
    /// <summary>"ffmpeg" or "libmpv".</summary>
    public string Name { get; } = name;
    /// <summary>For ffmpeg, the chosen build's package.</summary>
    [ObservableProperty]
    public partial string Package { get; set; } = package;

    public string Purpose { get; } = purpose;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;
}

/// <summary>An ffmpeg build offered in the install dialog; one of them is picked.</summary>
public sealed partial class SetupFfmpegBuild(FfmpegBuild build) : ObservableObject
{
    public FfmpegBuild Build { get; } = build;

    public string Name => Build.Name;

    public string Description => Build.Description;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>What the install dialog is for, and so what it says and shows.</summary>
/// <param name="ShowComponents">The components are listed to pick from.</param>
/// <param name="ShowAskAtStartup">The "ask at startup" choice is shown.</param>
/// <param name="ChooseBuild">The ffmpeg builds are listed to choose from (where there's more than one).</param>
/// <param name="ShowBuildNote">The one build offered is described, as there's no choice to describe it in.</param>
/// <param name="Offers">The ffmpeg builds offered.</param>
public sealed record SetupPurpose(
    string Title,
    string Introduction,
    bool ShowComponents,
    bool ShowAskAtStartup,
    bool ChooseBuild,
    bool ShowBuildNote,
    Func<FfmpegBuild, bool> Offers)
{
    /// <summary>Installing what's missing (ffmpeg, libmpv), at startup or from Settings.</summary>
    public static SetupPurpose MissingComponents(IToolInstaller installer) =>
        new("Install missing components", installer.Introduction, ShowComponents: true, ShowAskAtStartup: true, ChooseBuild: true,
            ShowBuildNote: false, _ => true);

    /// <summary>Replacing an ffmpeg without libwebp or libjxl with one that has both.</summary>
    public static SetupPurpose ImageFormats(IToolInstaller installer) =>
        new("Install ffmpeg with WebP and JPEG XL",
            $"Your ffmpeg can't write WebP or JPEG XL pictures. {installer.ManagerName} can install an ffmpeg that writes both.",
            ShowComponents: false, ShowAskAtStartup: false, ChooseBuild: false, ShowBuildNote: true, b => b.WritesAllImageFormats);
}

/// <summary>
/// Installs missing components (ffmpeg, libmpv) with the platform's package manager (<see cref="IToolInstaller"/>:
/// Homebrew on macOS, winget on Windows), and the package manager itself first when it's missing. The install runs here
/// with its output shown.
/// </summary>
public sealed partial class SetupViewModel : ViewModelBase, IDisposable
{
    private const int LogLines = 300;

    private readonly AppServices _app = AppServices.Instance;
    private readonly IToolInstaller _installer;
    private readonly string _workDirectory;
    private readonly Queue<string> _log = new();
    private CancellationTokenSource? _cts;
    private string? _manager;
    private readonly SetupPurpose _purpose;

    /// <param name="components">What to offer; <see cref="MissingComponents"/> by default.</param>
    /// <param name="installer">The package manager; the platform's by default. Tests and debug automation replace it.</param>
    /// <param name="workDirectory">Where the package manager's installer keeps its files.</param>
    /// <param name="purpose">What the dialog is for; installing what's missing by default (see <see cref="ForImageFormats"/>).</param>
    public SetupViewModel(IEnumerable<SetupComponent>? components = null, IToolInstaller? installer = null, string? workDirectory = null,
        SetupPurpose? purpose = null)
    {
        _installer = installer ?? Platform.Current.ToolInstaller
            ?? throw new PlatformNotSupportedException("The app doesn't install tools on this system.");
        _workDirectory = workDirectory ?? Path.Combine(AppPaths.TempDirectory, "setup");
        _purpose = purpose ?? SetupPurpose.MissingComponents(_installer);
        Components = [.. components ?? MissingComponents(_installer)];
        foreach (var component in Components)
            component.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SetupComponent.IsSelected))
                    OnSelectionChanged();
            };
        FfmpegBuilds = [.. _installer.FfmpegBuilds.Where(_purpose.Offers).Select(b => new SetupFfmpegBuild(b))];
        foreach (var build in FfmpegBuilds)
            build.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SetupFfmpegBuild.IsSelected) && build.IsSelected)
                    OnBuildChosen(build);
            };
        if (FfmpegBuilds.Count > 0)
            FfmpegBuilds[0].IsSelected = true;
        _manager = _installer.FindManager();
        Step = _manager is null ? SetupStep.NeedsManager : SetupStep.Ready;
        AskAtStartup = _app.Settings.Current.AskToInstallAtStartup;
        AppLog.Write($"Setup: offering {string.Join(", ", Components.Select(c => c.Name))}; {_installer.ManagerName}: {_manager ?? "not found"}");
    }

    /// <summary>The dialog that replaces an ffmpeg without libwebp or libjxl with one that has both.</summary>
    public static SetupViewModel ForImageFormats(IToolInstaller? installer = null, string? workDirectory = null)
    {
        installer ??= Platform.Current.ToolInstaller ?? throw new PlatformNotSupportedException("The app doesn't install tools on this system.");
        var build = installer.FfmpegBuilds.FirstOrDefault(b => b.WritesAllImageFormats)
            ?? throw new PlatformNotSupportedException($"{installer.ManagerName} has no ffmpeg with WebP and JPEG XL.");
        return new SetupViewModel([new SetupComponent("ffmpeg", build.Package, "Reads, analyzes and exports your videos.")], installer,
            workDirectory, SetupPurpose.ImageFormats(installer));
    }

    /// <summary>Whether <see cref="ForImageFormats"/> can install an ffmpeg that writes WebP and JPEG XL here.</summary>
    public static bool CanInstallImageFormats =>
        Platform.Current.ToolInstaller?.FfmpegBuilds.Any(b => b.WritesAllImageFormats) == true;

    /// <summary>Whether something this dialog installs is missing, on a platform where it installs things.</summary>
    public static bool IsNeeded => Platform.Current.ToolInstaller is { } installer && MissingComponents(installer).Any();

    public static bool ShouldAskAtStartup => IsNeeded && AppServices.Instance.Settings.Current.AskToInstallAtStartup;

    /// <summary>Everything the dialog can install with <paramref name="installer"/>.</summary>
    public static IEnumerable<SetupComponent> AllComponents(IToolInstaller installer) =>
        new[]
        {
            ("ffmpeg", "Reads, analyzes and exports your videos. Required."),
            ("libmpv", "Plays the preview. Editing and exporting work without it."),
        }
        .Select(c => installer.PackageFor(c.Item1) is { } package ? new SetupComponent(c.Item1, package, c.Item2) : null)
        .OfType<SetupComponent>();

    public static IEnumerable<SetupComponent> MissingComponents(IToolInstaller installer) =>
        AllComponents(installer).Where(c => !IsAvailable(c.Name));

    private static bool IsAvailable(string component) =>
        component == "ffmpeg" ? AppServices.Instance.Tools is not null : MpvLibrary.IsLoaded;

    public string ManagerName => _installer.ManagerName;

    public string Title => _purpose.Title;

    public string Introduction => _purpose.Introduction;

    /// <summary>The ffmpeg builds to choose from (more than one only where they differ, as on macOS).</summary>
    public IReadOnlyList<SetupFfmpegBuild> FfmpegBuilds { get; }

    /// <summary>The builds are listed to choose from: ffmpeg is offered and there's a choice.</summary>
    public bool ShowBuilds => _purpose.ChooseBuild && FfmpegBuilds.Count > 1 && FfmpegComponent is not null;

    /// <summary>What the one build offered does and costs, when there's no choice to show it in.</summary>
    public string? BuildNote => _purpose.ShowBuildNote ? SelectedBuild?.Description : null;

    public bool ShowComponents => _purpose.ShowComponents;

    public bool ShowAskAtStartup => _purpose.ShowAskAtStartup;

    private SetupComponent? FfmpegComponent => Components.FirstOrDefault(c => c.Name == "ffmpeg");

    private FfmpegBuild? SelectedBuild => FfmpegBuilds.FirstOrDefault(b => b.IsSelected)?.Build;

    private void OnBuildChosen(SetupFfmpegBuild chosen)
    {
        foreach (var other in FfmpegBuilds)
            if (other != chosen)
                other.IsSelected = false;
        if (FfmpegComponent is { } ffmpeg)
            ffmpeg.Package = chosen.Build.Package;
        OnPropertyChanged(nameof(InstallCommand));
        OnPropertyChanged(nameof(BuildNote));
    }

    public string ManagerTitle => $"{_installer.ManagerName.ToUpperInvariant()} ISN'T INSTALLED";

    public string ManagerExplanation => _installer.ManagerSetupExplanation;

    public IReadOnlyList<SetupComponent> Components { get; }

    /// <summary>Closes the dialog ("Done", "Not Now").</summary>
    public Action? RequestClose { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowManager), nameof(CanEditComponents), nameof(IsInstalling), nameof(IsInstalled),
        nameof(PrimaryText), nameof(SecondaryText), nameof(HasSecondary))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial SetupStep Step { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    /// <summary>The package manager's recent output; null until an install starts.</summary>
    [ObservableProperty]
    public partial string? Log { get; private set; }

    [ObservableProperty]
    public partial bool AskAtStartup { get; set; }

    partial void OnAskAtStartupChanged(bool value)
    {
        if (_app.Settings.Current.AskToInstallAtStartup != value)
            _app.Settings.Update(s => s with { AskToInstallAtStartup = value });
    }

    public bool ShowManager => Step is SetupStep.NeedsManager or SetupStep.WaitingForManager;

    public bool CanEditComponents => Step is SetupStep.NeedsManager or SetupStep.Ready or SetupStep.Failed;

    public bool IsInstalling => Step == SetupStep.Installing;

    public bool IsInstalled => Step == SetupStep.Installed;

    public string ManagerCommand => _installer.ManagerInstallCommand;

    public string InstallCommand => _installer.InstallCommand(Selected.Select(c => c.Package));

    public string PrimaryText => Step switch
    {
        SetupStep.NeedsManager => $"Install {_installer.ManagerName}…",
        SetupStep.WaitingForManager => $"Waiting for {_installer.ManagerName}…",
        SetupStep.Installing => "Installing…",
        SetupStep.Installed => "Done",
        SetupStep.Failed => "Try Again",
        _ => "Install",
    };

    public string SecondaryText => Step switch
    {
        SetupStep.Installing => "Stop",
        SetupStep.Failed => "Close",
        _ => "Not Now",
    };

    public bool HasSecondary => Step != SetupStep.Installed;

    private IEnumerable<SetupComponent> Selected => Components.Where(c => c.IsSelected);

    private bool CanContinue() => Step switch
    {
        SetupStep.WaitingForManager or SetupStep.Installing => false,
        SetupStep.Installed => true,
        _ => Selected.Any(),
    };

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private async Task Continue()
    {
        switch (Step)
        {
            case SetupStep.NeedsManager:
                await InstallManagerAsync();
                break;
            case SetupStep.Installed:
                RequestClose?.Invoke();
                break;
            default:
                await InstallComponentsAsync();
                break;
        }
    }

    /// <summary>"Not Now" and "Close" close the dialog; "Stop" stops the install.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        if (IsInstalling)
            _cts?.Cancel();
        else
            RequestClose?.Invoke();
    }

    private async Task InstallManagerAsync()
    {
        var name = _installer.ManagerName;
        ShowStatus(null);
        string waiting;
        try
        {
            waiting = await _installer.StartManagerInstallAsync(_workDirectory);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, error: true);
            return;
        }
        AppLog.Write($"Setup: {name}'s installer started");
        Step = SetupStep.WaitingForManager;
        ShowStatus(waiting);

        int code;
        _cts = new CancellationTokenSource();
        try
        {
            code = await _installer.WaitForManagerInstallAsync(_workDirectory, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
        }
        AppLog.Write($"Setup: {name}'s installer exited with {code}");
        _manager = code == 0 ? _installer.FindManager() : null;
        if (_manager is not null)
        {
            Step = SetupStep.Ready;
            ShowStatus($"{name} is installed. Choose Install to continue.");
            return;
        }
        Step = SetupStep.NeedsManager;
        ShowStatus(_installer.DescribeManagerInstallFailure(code), error: true);
    }

    private async Task InstallComponentsAsync()
    {
        var chosen = Selected.ToList();
        var names = string.Join(" and ", chosen.Select(c => c.Name));
        Step = SetupStep.Installing;
        lock (_log)
            _log.Clear();
        Log = "";
        var hint = FfmpegComponent is { } offered && chosen.Contains(offered) && SelectedBuild?.InstallingHint is { } buildHint
            ? buildHint
            : _installer.InstallingHint;
        ShowStatus($"Installing {names}. {hint}");
        AppLog.Write($"Setup: {InstallCommand}");

        int code;
        _cts = new CancellationTokenSource();
        IProgress<string> progress = new Progress<string>(AppendLog);
        try
        {
            code = await _installer.InstallAsync(_manager!, [.. chosen.Select(c => c.Package)], progress.Report, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            Step = SetupStep.Failed;
            ShowStatus("Installation stopped.");
            return;
        }
        catch (Exception ex)
        {
            Step = SetupStep.Failed;
            ShowStatus($"Couldn't run {_installer.ManagerName}: {ex.Message}", error: true);
            return;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
        }
        AppLog.Write($"Setup: {_installer.ManagerName} exited with {code}");
        if (code != 0)
        {
            Step = SetupStep.Failed;
            ShowStatus($"{_installer.ManagerName} couldn't install {names} (exit code {code}). Its output above shows why.", error: true);
            return;
        }

        // libmpv first: the ToolsChanged raised when ffmpeg is located again also starts the open windows' previews.
        _app.LoadMpv();
        await _app.LocateToolsAsync();
        // ffmpeg-full is keg-only, so the ffmpeg found may be another one, or none.
        var problem = FfmpegComponent is { } ffmpeg && chosen.Contains(ffmpeg) && SelectedBuild is { WritesAllImageFormats: true }
            ? await UseFfmpegWithImageFormatsAsync()
            : null;
        var unusable = chosen.Where(c => !IsAvailable(c.Name)).ToList();
        if (unusable.Count == 0 && problem is not null)
        {
            Step = SetupStep.Failed;
            ShowStatus(problem, error: true);
            return;
        }
        if (unusable.Count == 0)
        {
            Step = SetupStep.Installed;
            var ready = chosen.Select(c => c.Name == "ffmpeg" && _app.Tools?.Version is { } v ? $"ffmpeg {v}" : c.Name);
            ShowStatus($"✓ {string.Join(" and ", ready)} {(chosen.Count == 1 ? "is" : "are")} ready.");
            return;
        }
        Step = SetupStep.Failed;
        var mpvError = unusable.Any(c => c.Name == "libmpv") ? $" {MpvLibrary.LoadError}" : "";
        ShowStatus($"{_installer.ManagerName} installed {string.Join(" and ", unusable.Select(c => c.Name))}, but the app still can't use it. " +
                   $"Check the paths in Settings.{mpvError}", error: true);
    }

    /// <summary>
    /// Makes sure the ffmpeg the app uses now writes WebP and JPEG XL. When another ffmpeg is found first (one on PATH,
    /// another package), or none (a keg-only formula), the new one's path goes into Settings. Returns what's still wrong,
    /// or null; no ffmpeg at all is left to the caller.
    /// </summary>
    private async Task<string?> UseFfmpegWithImageFormatsAsync()
    {
        var tools = _app.Tools;
        IReadOnlyList<string> missing = tools is null ? ["WebP", "JPEG XL"] : await MissingImageFormatsAsync(tools);
        if (missing.Count == 0)
            return null;
        var saved = _app.Settings.Current;
        foreach (var candidate in _installer.InstalledFfmpegCandidates(_manager!))
        {
            if (!File.Exists(candidate) || string.Equals(candidate, tools?.Ffmpeg, Platform.Current.PathComparison))
                continue;
            _app.Settings.Update(s => s with { FfmpegPath = candidate, FfprobePath = null });
            await _app.LocateToolsAsync();
            if (_app.Tools is { } found && await MissingImageFormatsAsync(found) is { Count: 0 })
            {
                AppLog.Write($"Setup: ffmpeg path set to {candidate}, which writes WebP and JPEG XL");
                return null;
            }
            _app.Settings.Update(s => s with { FfmpegPath = saved.FfmpegPath, FfprobePath = saved.FfprobePath });
            await _app.LocateToolsAsync();
        }
        if (tools is null)
            return null;
        return $"{_installer.ManagerName} finished, but the ffmpeg the app uses ({tools.Ffmpeg}) still can't write " +
               $"{string.Join(" or ", missing)}. Its output above shows why; or set ffmpeg's path in Settings.";
    }

    private static async Task<IReadOnlyList<string>> MissingImageFormatsAsync(FfmpegTools tools) =>
        FfmpegBuild.MissingImageFormats(await FfmpegEncoders.OfTypeAsync(tools, 'V'));

    private void AppendLog(string line)
    {
        lock (_log)
        {
            _log.Enqueue(line);
            if (_log.Count > LogLines)
                _log.Dequeue();
            Log = string.Join('\n', _log);
        }
    }

    private void ShowStatus(string? text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(InstallCommand));
        ContinueCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Stops waiting for the package manager's installer, or stops the install.</summary>
    public void Dispose() => _cts?.Cancel();
}
