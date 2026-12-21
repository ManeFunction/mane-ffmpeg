namespace ManeFfmpeg.Core.Uninstall;

/// <summary>What the command runs: <see cref="Uninstaller"/>'s steps, or test doubles.</summary>
/// <param name="OtherCopies">Running copies of the app that block uninstalling.</param>
/// <param name="Describe">The confirmation text for a settings choice (<see cref="Uninstaller.Describe"/>).</param>
/// <param name="Prepare">Removes the system entries and writes the script, keeping the settings or not.</param>
/// <param name="Start">Starts the prepared script.</param>
public sealed record UninstallActions(
    Func<IReadOnlyList<int>> OtherCopies,
    Func<bool, string> Describe,
    Func<bool, Task<PreparedUninstall>> Prepare,
    Action<PreparedUninstall> Start);

/// <summary>
/// <c>--uninstall</c>: asks in the terminal whether to keep the presets and settings and whether to go ahead, each with
/// [y/n], then uninstalls. Without an answer (no terminal, end of input) nothing is removed.
/// </summary>
public static class UninstallCommand
{
    public static UninstallActions ForThisProcess(IReadOnlyList<int> self) =>
        new(() => Uninstaller.OtherCopies(self),
            keep => Uninstaller.Describe(keep, Uninstaller.AppPath()),
            keep => Uninstaller.PrepareAsync(keep, self),
            Uninstaller.Start);

    /// <summary>
    /// Returns the exit code: 0 when uninstalling started, 1 when it didn't. <paramref name="beforeStart"/> runs last,
    /// before the script starts: the script waits for this process only so long, so it mustn't start while the
    /// command still waits on the user (a "Press Enter" to close its console, say).
    /// </summary>
    public static async Task<int> RunAsync(TextReader input, TextWriter output, UninstallActions actions, Action? beforeStart = null)
    {
        if (actions.OtherCopies().Count > 0)
        {
            output.WriteLine("Mane FFmpeg is running. Quit it, then run --uninstall again.");
            return 1;
        }
        if (Ask(input, output, "Keep your presets and settings?") is not { } keep)
            return NothingRemoved(output);
        output.WriteLine();
        output.WriteLine(actions.Describe(keep));
        output.WriteLine();
        if (Ask(input, output, "Uninstall Mane FFmpeg?") is not true)
            return NothingRemoved(output);

        PreparedUninstall prepared;
        try
        {
            prepared = await actions.Prepare(keep);
        }
        catch (Exception ex)
        {
            output.WriteLine($"Couldn't uninstall: {ex.Message}");
            return 1;
        }
        foreach (var problem in prepared.Problems)
            output.WriteLine(problem);
        output.WriteLine($"The rest is removed in the background once this command ends. Details: {Uninstaller.LogPath}");
        beforeStart?.Invoke();
        try
        {
            actions.Start(prepared);
        }
        catch (Exception ex)
        {
            output.WriteLine($"Couldn't uninstall: {ex.Message}");
            return 1;
        }
        return 0;
    }

    private static int NothingRemoved(TextWriter output)
    {
        output.WriteLine("Nothing was removed.");
        return 1;
    }

    /// <summary>Asks until the answer is y or n (any case, "yes" and "no" too); null when the input ends.</summary>
    internal static bool? Ask(TextReader input, TextWriter output, string question)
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
