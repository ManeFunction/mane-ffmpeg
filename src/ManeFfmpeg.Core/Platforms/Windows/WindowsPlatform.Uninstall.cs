using System.Runtime.Versioning;
using System.Text;
using ManeFfmpeg.Core.Persistence;
using Microsoft.Win32;

namespace ManeFfmpeg.Core.Platforms.Windows;

/// <summary>
/// Uninstalling: the registry entries go while the app runs; the script then deletes the package folder and the app's
/// folders in AppData, in Windows PowerShell after the app has quit, since Windows won't delete files that are in use.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform
{
    public IReadOnlyList<string> UninstallDataPaths(bool keepSettings) =>
        // Cache and Logs are both in it.
        keepSettings
            ? [Path.Combine(LocalAppData, AppPaths.AppName)]
            : [ConfigDirectory, Path.Combine(LocalAppData, AppPaths.AppName)];

    public string UninstallSystemEntriesSummary =>
        "its submenu in Explorer's right-click menu, the .mfvp file type and its notification entry";

    public async Task<IReadOnlyList<string>> RemoveSystemEntriesAsync()
    {
        var problems = new List<string>();
        UninstallSteps.Try(problems, "remove the right-click menu", () => QuickActions!.RemoveAll());
        await UninstallSteps.TryAsync(problems, "unregister .mfvp projects", async () =>
        {
            await UnregisterProjectFilesAsync();
            RemoveEmptyExtensionKey();
        });
        UninstallSteps.Try(problems, "remove the notification entry",
            () => Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\AppUserModelId\{AppUserModelId}", throwOnMissingSubKey: false));
        return problems;
    }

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

    public string UninstallAppPath(string installed) => installed;

    public string WriteUninstallScript(string directory, UninstallPlan plan)
    {
        Directory.CreateDirectory(directory);
        var removes = string.Join("\r\n", plan.Remove.Select(path => $"Remove-Entry {PowerShellQuote(path)}"));
        var app = plan.App is { } installed
            ? $"Remove-Entry {PowerShellQuote(Path.GetFullPath(installed).TrimEnd('\\', '/'))}"
            : "Log \"This copy doesn't run from a release package; its files stay.\"";
        var script = Path.Combine(directory, "mane-ffmpeg-uninstall.ps1");
        // Windows PowerShell reads a script without a byte order mark in the ANSI code page, which breaks non-ASCII paths.
        File.WriteAllText(script, $$"""
            # Written by Mane FFmpeg: deletes the app and its files once it has quit.
            $ErrorActionPreference = 'Continue'
            $log = {{PowerShellQuote(plan.Log)}}
            function Log([string]$message) { Add-Content -LiteralPath $log -Value $message -Encoding UTF8 }
            Log "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') Uninstalling Mane FFmpeg"

            foreach ($id in @({{string.Join(", ", plan.WaitFor)}})) {
              $running = Get-Process -Id $id -ErrorAction SilentlyContinue
              if ($running -and -not $running.WaitForExit({{QuitWaitMilliseconds}})) {
                Log "The app (pid $id) is still running; not uninstalling."
                exit 1
              }
            }

            $failed = $false
            # Antivirus scanners and the indexer hold files open for a moment after the app quits.
            function Remove-Entry([string]$path) {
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
            Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue

            """.ReplaceLineEndings("\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return script;
    }
}
