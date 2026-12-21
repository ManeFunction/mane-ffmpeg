namespace ManeFfmpeg.Core.Platforms;

/// <summary>
/// A script that finishes a job once the app has quit (an update, an uninstall), as each platform writes it: the
/// platform adds what they all do (logging into <see cref="Log"/>, waiting for <see cref="WaitFor"/> to exit and
/// giving up after a minute, deleting the script when asked) around <see cref="Body"/>, and starts it with
/// <see cref="IPlatform.StartDetachedScript"/>.
/// </summary>
/// <param name="Purpose">What it does, for its first comment: "installs 3.2.1 once the app has quit".</param>
/// <param name="Log">Where its output goes; the folder is created.</param>
/// <param name="Started">Its first log line, after the time. It's inside double quotes, so it can name <paramref name="Setup"/>'s variables.</param>
/// <param name="WaitFor">The processes to wait for.</param>
/// <param name="NotDoing">What it gives up when they don't exit: "updating".</param>
/// <param name="Setup">Variables, set before anything runs.</param>
/// <param name="Body">The job, once the app has quit.</param>
/// <param name="DeleteItself">Removes the script at the end (a script whose folder the body deletes doesn't need to).</param>
public sealed record AfterQuitScript(
    string Purpose,
    string Log,
    string Started,
    IReadOnlyList<int> WaitFor,
    string NotDoing,
    string Setup,
    string Body,
    bool DeleteItself);
