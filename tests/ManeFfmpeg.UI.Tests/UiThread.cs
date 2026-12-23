using System.Collections.Concurrent;

namespace ManeFfmpeg.UI.Tests;

/// <summary>Runs a test on one thread that awaits come back to, as they do in the app.</summary>
internal static class UiThread
{
    private sealed class Queue : SynchronizationContext
    {
        public BlockingCollection<(SendOrPostCallback Callback, object? State)> Work { get; } = [];

        public override void Post(SendOrPostCallback d, object? state) => Work.Add((d, state));
    }

    public static Task Run(Func<Task> test) => Task.Factory.StartNew(() =>
    {
        var queue = new Queue();
        SynchronizationContext.SetSynchronizationContext(queue);
        try
        {
            var running = test();
            running.ContinueWith(_ => queue.Post(_ => { }, null), TaskScheduler.Default);
            while (!running.IsCompleted)
            {
                var (callback, state) = queue.Work.Take();
                callback(state);
            }
            running.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 1500; i++)
        {
            if (condition())
                return;
            await Task.Delay(20);
        }
        Assert.Fail($"Waited 30 s for {what}.");
    }
}
