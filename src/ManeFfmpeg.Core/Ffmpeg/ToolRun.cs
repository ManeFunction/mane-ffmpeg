using CliWrap;

namespace ManeFfmpeg.Core.Ffmpeg;

/// <summary>ffmpeg or ffprobe failed; the message holds what it said.</summary>
public class ToolException(string message) : InvalidOperationException(message);

/// <summary>Runs of ffmpeg and ffprobe that read a file for the app (exports go through <see cref="ExportRunner"/>).</summary>
internal static class ToolRun
{
    /// <summary>Error lines kept for the message: a damaged file can give thousands.</summary>
    private const int MaxErrorLines = 20;

    /// <summary>Runs the tool to its end, its output going to <paramref name="output"/>.</summary>
    /// <param name="isError">Sees each line on stderr and says whether it's an error; by default all are.</param>
    /// <exception cref="ToolException">It exited with an error.</exception>
    public static async Task ReadAsync(string tool, IEnumerable<string> arguments, PipeTarget output, CancellationToken ct = default,
        Func<string, bool>? isError = null)
    {
        var errors = new Queue<string>();
        var result = await Cli.Wrap(tool)
            .WithArguments(arguments)
            .WithStandardOutputPipe(output)
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
            {
                if (line.Length == 0 || isError?.Invoke(line) == false)
                    return;
                errors.Enqueue(line);
                if (errors.Count > MaxErrorLines)
                    errors.Dequeue();
            }))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);
        if (result.ExitCode != 0)
            throw new ToolException(errors.Count > 0
                ? string.Join('\n', errors).Trim()
                : $"{Path.GetFileNameWithoutExtension(tool)} exited with code {result.ExitCode}.");
    }
}
