using ManeFfmpeg.Core.Ffmpeg;

namespace ManeFfmpeg.Core.Tests;

/// <summary>Files chosen together are converted in one window, even when each started its own copy of the app.</summary>
public sealed class ConversionHandoffTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mane-handoff").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string NewFile(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void The_queue_takes_existing_files_once_until_its_last_one_is_taken()
    {
        var a = NewFile("a.mov");
        var b = NewFile("b.mov");
        var queue = new ConversionQueue([a, Path.Combine(_dir, "missing.mov"), "", a]);
        Assert.Equal([a], queue.Files);
        Assert.Equal((a, 0), queue.Next());
        Assert.True(queue.Add([b, a]));
        Assert.Equal(2, queue.Count);
        Assert.Equal((b, 1), queue.Next());
        Assert.Null(queue.Next());
        // Taken to the end: closed, so a late file isn't accepted and then dropped.
        Assert.False(queue.Add([NewFile("c.mov")]));
        Assert.Equal(2, queue.Count);
    }

    [Fact]
    public void A_closed_queue_refuses_files()
    {
        var queue = new ConversionQueue([]);
        queue.Close();
        Assert.False(queue.Add([NewFile("a.mov")]));
        Assert.Null(queue.Next());
    }

    [Fact]
    public void An_empty_queue_closes_at_once_and_one_with_files_stays_open()
    {
        var empty = new ConversionQueue([]);
        Assert.True(empty.CloseIfEmpty());
        Assert.False(empty.Add([NewFile("a.mov")]));

        var queue = new ConversionQueue([NewFile("b.mov")]);
        Assert.False(queue.CloseIfEmpty());
        Assert.True(queue.Add([NewFile("c.mov")]));
        Assert.Equal(2, queue.Count);
    }

    /// <summary>Runs on a thread of its own (a task waited on can run on the waiting thread).</summary>
    private static T OnOtherThread<T>(Func<T> work)
    {
        var result = default(T)!;
        var thread = new Thread(() => result = work());
        thread.Start();
        thread.Join();
        return result;
    }

    // Synchronous on purpose: the mutex belongs to the thread that led, and an await could resume this test on another
    // thread, where Dispose can't release it.
#pragma warning disable xUnit1031
    [Fact]
    public void Later_copies_hand_their_files_to_the_first_one()
    {
        var presetId = "test-" + Guid.NewGuid().ToString("N");
        var first = NewFile("first.mov");
        var queue = new ConversionQueue([first]);
        // Led and released on this thread: the mutex belongs to a thread.
        var lead = ConversionHandoff.TryLead(presetId, queue);
        Assert.NotNull(lead);
        try
        {
            // The others run on their own threads, like other processes.
            Assert.False(OnOtherThread(() =>
            {
                using var other = ConversionHandoff.TryLead(presetId, new ConversionQueue([]));
                return other is not null;
            }));
            var second = NewFile("second one.mov");
            // Windows doesn't allow a line break in a file name.
            var third = NewFile(OperatingSystem.IsWindows() ? "thïrd line.mov" : "thïrd\nline.mov");
            var sent = Task.WhenAll(
                ConversionHandoff.TrySendAsync(presetId, [second], TimeSpan.FromSeconds(10)),
                ConversionHandoff.TrySendAsync(presetId, [third, first], TimeSpan.FromSeconds(10))).Result;
            Assert.Equal([true, true], sent);
            Assert.Equal(3, queue.Count);
            // The two copies' order is whichever arrived first.
            Assert.Equal(first, queue.Files[0]);
            Assert.Equal(new[] { second, third }.Order(), queue.Files.Skip(1).Order());

            // Done: what comes now is refused, and its copy converts it.
            while (queue.Next() is not null)
            {
            }
            Assert.False(ConversionHandoff.TrySendAsync(presetId, [NewFile("late.mov")], TimeSpan.FromSeconds(10)).Result);
            Assert.Equal(3, queue.Count);
            // Another preset has its own leader.
            Assert.False(ConversionHandoff.TrySendAsync(presetId + "-other", [second], TimeSpan.FromMilliseconds(300)).Result);
        }
        finally
        {
            lead.Dispose();
        }
        // Released: the next copy leads.
        Assert.True(OnOtherThread(() =>
        {
            using var again = ConversionHandoff.TryLead(presetId, new ConversionQueue([]));
            return again is not null;
        }));
    }

    [Fact]
    public void A_batch_leads_takes_later_copies_files_and_lets_the_next_copy_lead_once_it_ends()
    {
        var presetId = "test-" + Guid.NewGuid().ToString("N");
        var first = NewFile("first.mov");
        var batch = QuickActionBatch.Start(new ConversionRequest(presetId, [first]), TimeSpan.FromSeconds(10));
        Assert.NotNull(batch);
        try
        {
            var second = NewFile("second.mov");
            // Another copy hands its file over and has nothing left to do.
            Assert.True(OnOtherThread(() => QuickActionBatch.Start(new ConversionRequest(presetId, [second]), TimeSpan.FromSeconds(10)) is null));
            Assert.Equal([first, second], batch.Queue.Files);

            // Cancelled: a later copy converts its own file.
            batch.StopTaking();
            Assert.True(OnOtherThread(() =>
            {
                using var own = QuickActionBatch.Start(new ConversionRequest(presetId, [NewFile("late.mov")]), TimeSpan.FromSeconds(10));
                return own is not null && own.Queue.Count == 1;
            }));
        }
        finally
        {
            batch.Dispose();
        }
        Assert.False(batch.Queue.Add([NewFile("after.mov")]));
        // Ended: the next copy leads.
        Assert.True(OnOtherThread(() =>
        {
            using var again = ConversionHandoff.TryLead(presetId, new ConversionQueue([]));
            return again is not null;
        }));
    }
#pragma warning restore xUnit1031
}
