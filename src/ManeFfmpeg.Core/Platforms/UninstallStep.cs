namespace ManeFfmpeg.Core.Platforms;

/// <summary>
/// One thing uninstalling removes from the system while the app still runs (<see cref="IUninstallSupport.UninstallSteps"/>).
/// The same step both describes itself in the confirmation and removes the entry, so the two can't drift apart.
/// </summary>
/// <param name="What">What it removes, as a confirmation bullet: "Quick Actions in Finder".</param>
/// <param name="Run">Removes it; throws when it can't.</param>
public sealed record UninstallStep(string What, Func<Task> Run)
{
    public UninstallStep(string what, Action run)
        : this(what, () =>
        {
            run();
            return Task.CompletedTask;
        })
    {
    }
}
