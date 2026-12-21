using System.Runtime.Versioning;
using System.Text;

namespace ManeFfmpeg.Core.Platforms.Windows;

/// <summary>What the Windows PowerShell scripts that run after the app has quit (update, uninstall) share.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform
{
    /// <summary>How long a script waits for the app to quit before it gives up.</summary>
    private const int QuitWaitMilliseconds = 60_000;

    /// <summary>
    /// PowerShell: sets up <c>Log</c> into <paramref name="log"/>, logs <paramref name="started"/> with the time, then
    /// waits for each of <paramref name="waitFor"/> to exit and gives up ("not <paramref name="notDoing"/>") after a minute.
    /// <paramref name="started"/> is inside double quotes, so it can name the script's variables.
    /// </summary>
    private static string AfterQuitPreamble(string log, string started, IReadOnlyList<int> waitFor, string notDoing) => $$"""
        $ErrorActionPreference = 'Continue'
        $log = {{PowerShellQuote(log)}}
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log)
        function Log([string]$message) { Add-Content -LiteralPath $log -Value $message -Encoding UTF8 }
        Log "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') {{started}}"

        foreach ($id in @({{string.Join(", ", waitFor)}})) {
          $running = Get-Process -Id $id -ErrorAction SilentlyContinue
          if ($running -and -not $running.WaitForExit({{QuitWaitMilliseconds}})) {
            Log "The app (pid $id) is still running; not {{notDoing}}."
            exit 1
          }
        }
        """;

    /// <summary>
    /// Writes a PowerShell script with Windows line endings and a byte order mark: Windows PowerShell reads a script
    /// without one in the ANSI code page, which breaks non-ASCII paths.
    /// </summary>
    private static void WritePowerShellScript(string path, string text) =>
        File.WriteAllText(path, text.ReplaceLineEndings("\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
}
