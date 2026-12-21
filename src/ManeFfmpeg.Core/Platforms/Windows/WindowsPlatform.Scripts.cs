using System.Runtime.Versioning;
using System.Text;

namespace ManeFfmpeg.Core.Platforms.Windows;

/// <summary>The Windows PowerShell scripts that finish a job after the app has quit (update, uninstall).</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform
{
    /// <summary>How long a script waits for the app to quit before it gives up.</summary>
    private const int QuitWaitMilliseconds = 60_000;

    /// <summary>
    /// Writes <paramref name="script"/> at <paramref name="path"/>, with Windows line endings and a byte order mark:
    /// Windows PowerShell reads a script without one in the ANSI code page, which breaks non-ASCII paths. The body
    /// can call <c>Log</c>.
    /// </summary>
    private static void WriteAfterQuitScript(string path, AfterQuitScript script) =>
        File.WriteAllText(path, $$"""
            # Written by Mane FFmpeg: {{script.Purpose}}
            $ErrorActionPreference = 'Continue'
            $log = {{PowerShellQuote(script.Log)}}
            $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log)
            function Log([string]$message) { Add-Content -LiteralPath $log -Value $message -Encoding UTF8 }
            {{script.Setup}}
            Log "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') {{script.Started}}"

            foreach ($id in @({{string.Join(", ", script.WaitFor)}})) {
              $running = Get-Process -Id $id -ErrorAction SilentlyContinue
              if ($running -and -not $running.WaitForExit({{QuitWaitMilliseconds}})) {
                Log "The app (pid $id) is still running; not {{script.NotDoing}}."
                exit 1
              }
            }

            {{script.Body}}
            {{(script.DeleteItself ? "Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue" : "")}}

            """.ReplaceLineEndings("\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
}
