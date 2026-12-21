using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.Core.Mpv;
using ManeFfmpeg.Core.Persistence;
using ManeFfmpeg.Core.Platforms;
using ManeFfmpeg.Core.Uninstall;

namespace ManeFfmpeg.UI;

internal static partial class Program
{
    /// <summary>Set for the copy started by <see cref="TryRelaunchForBundledMpv"/>, whose parent waits for it.</summary>
    internal const string RelaunchedVariable = "MANE_FFMPEG_RELAUNCHED";

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Write($"Unobserved task exception: {e.Exception}");
            e.SetObserved();
        };
        // Asks in the terminal; needs no window and no libmpv.
        if (args.Contains(Uninstaller.CommandLineFlag))
            return Uninstall();
        // A Quick Action conversion needs no libmpv, so it never relaunches for it.
        var conversion = FileConversion.Parse(args);
        if (conversion is null && TryRelaunchForBundledMpv(args) is { } exitCode)
            return exitCode;
        if (conversion is not null)
        {
            Conversion = QuickActionBatch.Start(conversion, TimeSpan.FromSeconds(10));
            // Handed to the copy that leads: nothing left to do.
            if (Conversion is null)
                return 0;
        }
        AppLog.Write($"Start {typeof(Program).Assembly.GetName().Version} args=[{string.Join(", ", args)}]");
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// The Quick Action batch this copy leads, set before the app starts (on the main thread, which is the UI thread
    /// that ends it); null for a normal start.
    /// </summary>
    internal static QuickActionBatch? Conversion { get; private set; }

    /// <summary>
    /// <c>--uninstall</c> (<see cref="UninstallCommand"/>). The Windows app has no console of its own, so it opens one for
    /// the questions, and keeps it open at the end so the answer can be read.
    /// </summary>
    private static int Uninstall()
    {
        AppLog.Write("Start: --uninstall");
        var ownConsole = OperatingSystem.IsWindows() && AllocConsole();
        // The console stays open until Enter, and only then does the script start: it waits for this process just so long.
        Action? waitForEnter = ownConsole
            ? () =>
            {
                Console.Write("Press Enter to close.");
                Console.ReadLine();
            }
            : null;
        var code = UninstallCommand.RunAsync(Console.In, Console.Out, UninstallCommand.ForThisProcess([Environment.ProcessId]), waitForEnter)
            .GetAwaiter().GetResult();
        if (ownConsole && code != 0)
        {
            Console.Write("Press Enter to close.");
            Console.ReadLine();
        }
        return code;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllocConsole();

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Linux (X11): draw tooltips, menus and dropdowns inside the window. As separate X11
            // windows they carry no window type, so a window manager may focus each one as it opens
            // (Hyprland does), and the main window flickers between focused and unfocused.
            .With(new X11PlatformOptions { OverlayPopups = true })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();

    /// <summary>
    /// Some libmpv copies load only with an environment variable set at process start (IINA's on macOS needs
    /// DYLD_FALLBACK_LIBRARY_PATH), so restart once with it and wait.
    /// </summary>
    private static int? TryRelaunchForBundledMpv(string[] args)
    {
        if (Environment.GetEnvironmentVariable(RelaunchedVariable) == "1")
            return null;
        var settings = new SettingsStore().Current;
        if (MpvLibrary.RelaunchEnvironment(settings.LibMpvPath) is not { } environment)
            return null;

        if (Environment.ProcessPath is null)
            return null;
        AppLog.Write($"Relaunching with {string.Join(", ", environment.Keys)} for {MpvLibrary.Find(settings.LibMpvPath)}");
        // Started as "dotnet ManeFfmpeg.dll": the dll path is passed through.
        var self = Platform.SelfCommand();
        var start = new ProcessStartInfo(self[0]) { UseShellExecute = false };
        foreach (var arg in self.Skip(1))
            start.ArgumentList.Add(arg);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        foreach (var (name, value) in environment)
            start.Environment[name] = value;
        start.Environment[RelaunchedVariable] = "1";
        try
        {
            using var child = Process.Start(start);
            if (child is null)
                return null;
            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
