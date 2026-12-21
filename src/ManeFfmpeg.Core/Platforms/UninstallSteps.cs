using ManeFfmpeg.Core.Persistence;

namespace ManeFfmpeg.Core.Platforms;

/// <summary>
/// The steps of <see cref="IPlatform.RemoveSystemEntriesAsync"/>: each runs even when one before it failed, and a failure
/// is logged and kept to be shown.
/// </summary>
internal static class UninstallSteps
{
    public static void Try(List<string> problems, string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Failed(problems, what, ex);
        }
    }

    public static async Task TryAsync(List<string> problems, string what, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception ex)
        {
            Failed(problems, what, ex);
        }
    }

    private static void Failed(List<string> problems, string what, Exception ex)
    {
        var message = $"Couldn't {what}: {ex.Message}";
        AppLog.Write($"Uninstall: {message}");
        problems.Add(message);
    }
}
