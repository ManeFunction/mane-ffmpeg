using System.Runtime.Versioning;
using ManeFfmpeg.Core.Persistence;
using Microsoft.Win32;

namespace ManeFfmpeg.Core.Platforms.Windows;

/// <summary>
/// Uninstalling: the registry entries go while the app runs; the script then deletes the package folder and the app's
/// folders in AppData, in Windows PowerShell after the app has quit, since Windows won't delete files that are in use.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform : IUninstallSupport
{
    public IUninstallSupport Uninstall => this;

    public IReadOnlyList<string> UninstallDataPaths(bool keepSettings) =>
        // Cache and Logs are both in it.
        keepSettings
            ? [Path.Combine(LocalAppData, AppPaths.AppName)]
            : [ConfigDirectory, Path.Combine(LocalAppData, AppPaths.AppName)];

    public IReadOnlyList<UninstallStep> UninstallSteps =>
    [
        new("Submenu in Explorer's right-click menu", () => ExplorerMenu.RemoveAll()),
        new("Project file type (.mfvp)", async () =>
        {
            await UnregisterProjectFilesAsync();
            RemoveEmptyExtensionKey();
        }),
        new("Notification entry",
            () => Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\AppUserModelId\{AppUserModelId}", throwOnMissingSubKey: false)),
    ];

    /// <summary>The .mfvp key the app made, once unregistering left nothing in it but its own values.</summary>
    private static void RemoveEmptyExtensionKey()
    {
        using (var extension = Registry.CurrentUser.OpenSubKey($@"{Classes}\{Extension}"))
        {
            if (extension is null || extension.GetValue(null) is not null)
                return;
            using var openWith = extension.OpenSubKey("OpenWithProgids");
            if (openWith?.ValueCount > 0 || extension.GetSubKeyNames().Any(n => n != "OpenWithProgids"))
                return;
        }
        Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\{Extension}", throwOnMissingSubKey: false);
    }

    public AppFiles UninstallApp(string installed) => new(installed, PackageEntries(installed));

    /// <summary>PowerShell: deletes <c>$app</c>, or only its own entries and then the folder when nothing else is in it.</summary>
    private static string RemoveApp(AppFiles app) => app.Entries is not { } entries
        ? "Remove-WithRetry $app"
        : $$"""
            foreach ($name in @({{string.Join(", ", entries.Select(PowerShellQuote))}})) { Remove-WithRetry (Join-Path $app $name) }
            if (Test-Path -LiteralPath $app) {
              if (@(Get-ChildItem -LiteralPath $app -Force).Count -eq 0) { Remove-WithRetry $app }
              else { Log "Kept $app, which holds other files." }
            }
            """;

    public string WriteUninstallScript(string directory, UninstallPlan plan)
    {
        Directory.CreateDirectory(directory);
        var removes = string.Join("\r\n", plan.Remove.Select(path => $"Remove-WithRetry {PowerShellQuote(path)}"));
        var app = plan.App is { } installed
            ? $"""
                $app = {PowerShellQuote(Path.GetFullPath(installed.Folder).TrimEnd('\\', '/'))}
                {RemoveApp(installed)}
                """
            : "Log \"This copy doesn't run from a release package; its files stay.\"";
        var script = Path.Combine(directory, "mane-ffmpeg-uninstall.ps1");
        WriteAfterQuitScript(script, new AfterQuitScript(
            Purpose: "deletes the app and its files once it has quit.",
            plan.Log,
            Started: "Uninstalling Mane FFmpeg",
            plan.WaitFor,
            NotDoing: "uninstalling",
            Setup: "$failed = $false",
            Body: $$"""
                # Antivirus scanners and the indexer hold files open for a moment after the app quits; unlike the update
                # script's Remove-Entry, this one retries, logs and remembers a failure.
                function Remove-WithRetry([string]$path) {
                  if (-not (Test-Path -LiteralPath $path)) { return }
                  for ($try = 1; $try -le 40; $try++) {
                    try {
                      Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
                      Log "Removed $path"
                      return
                    }
                    catch { $failure = $_; Start-Sleep -Milliseconds 250 }
                  }
                  Log "Couldn't remove ${path}: $failure"
                  $script:failed = $true
                }

                {{removes}}
                {{app}}

                if ($failed) { Log "Uninstalled, except what's listed above." } else { Log "Uninstalled." }
                """,
            DeleteItself: true));
        return script;
    }
}
