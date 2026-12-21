namespace ManeFfmpeg.Core.Uninstall;

/// <summary>
/// <c>--uninstall</c>: asks in the terminal whether to keep the presets and settings and whether to go ahead, each with
/// [y/n], then uninstalls (<see cref="Uninstaller.RunAsync"/>). Without an answer (no terminal, end of input) nothing
/// is removed.
/// </summary>
/// <param name="beforeStart">
/// Runs last, before the script starts: the script waits for this process only so long, so it mustn't start while the
/// command still waits on the user (a "Press Enter" to close its console, say).
/// </param>
public sealed class UninstallCommand(TextReader input, TextWriter output, Action? beforeStart = null) : IUninstallFrontEnd
{
    /// <summary>Returns the exit code: 0 when uninstalling started, 1 when it didn't.</summary>
    public static async Task<int> RunAsync(TextReader input, TextWriter output, Uninstaller uninstaller, Action? beforeStart = null) =>
        await uninstaller.RunAsync(new UninstallCommand(input, output, beforeStart)) ? 0 : 1;

    public Task RefuseAsync()
    {
        output.WriteLine("Mane FFmpeg is running. Quit it, then run --uninstall again.");
        return Task.CompletedTask;
    }

    public Task<bool?> ConfirmAsync(Uninstaller uninstaller)
    {
        if (Ask("Keep your presets and settings?") is not { } keep)
            return NothingRemoved();
        output.WriteLine();
        output.WriteLine(uninstaller.Describe(keep ? SettingsChoice.Keep : SettingsChoice.Remove));
        output.WriteLine();
        return Ask("Uninstall Mane FFmpeg?") is true ? Task.FromResult<bool?>(keep) : NothingRemoved();
    }

    public Task<bool> ReadyToQuitAsync() => Task.FromResult(true);

    public Task FinishAsync(IReadOnlyList<string> problems, string logPath)
    {
        foreach (var problem in problems)
            output.WriteLine(problem);
        output.WriteLine($"The rest is removed in the background once this command ends. Details: {logPath}");
        beforeStart?.Invoke();
        return Task.CompletedTask;
    }

    public Task FailedAsync(string message)
    {
        output.WriteLine($"Couldn't uninstall: {message}");
        return Task.CompletedTask;
    }

    /// <summary>The command ends by itself.</summary>
    public void Quit()
    {
    }

    private Task<bool?> NothingRemoved()
    {
        output.WriteLine("Nothing was removed.");
        return Task.FromResult<bool?>(null);
    }

    /// <summary>Asks until the answer is y or n (any case, "yes" and "no" too); null when the input ends.</summary>
    private bool? Ask(string question)
    {
        while (true)
        {
            output.Write($"{question} [y/n] ");
            output.Flush();
            var answer = input.ReadLine();
            if (answer is null)
            {
                output.WriteLine();
                return null;
            }
            switch (answer.Trim().ToLowerInvariant())
            {
                case "y" or "yes":
                    return true;
                case "n" or "no":
                    return false;
            }
        }
    }
}
