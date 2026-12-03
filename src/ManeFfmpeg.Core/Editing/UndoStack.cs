namespace ManeFfmpeg.Core.Editing;

/// <summary>Snapshot-based undo history. <see cref="Current"/> is always the live state.</summary>
public sealed class UndoStack<T>(T initial, int capacity = 300) where T : class
{
    private readonly LinkedList<T> _undo = new();
    private readonly Stack<T> _redo = new();

    public T Current { get; private set; } = initial;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public event EventHandler? Changed;

    /// <summary>
    /// The state is read-only (a tool works on it): commits, drag previews, undo, redo and rewinds change nothing.
    /// Finishing or cancelling a drag, and starting over with <see cref="Reset"/>, still work.
    /// </summary>
    public bool IsLocked { get; set; }

    /// <summary>Makes <paramref name="next"/> current and records the previous state. No-op if equal or locked.</summary>
    public bool Commit(T next)
    {
        EndGesture();
        if (IsLocked || Equals(next, Current))
            return false;
        Record(Current);
        Current = next;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private T? _gestureBase;

    public bool InGesture => _gestureBase is not null;

    /// <summary>Starts a drag: later <see cref="ReplaceCurrent"/> calls collapse into one undo step.</summary>
    public void BeginGesture()
    {
        if (!IsLocked)
            _gestureBase ??= Current;
    }

    /// <summary>Replaces the current state without recording history (live drag previews).</summary>
    public void ReplaceCurrent(T state)
    {
        if (IsLocked || Equals(state, Current))
            return;
        Current = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Finishes a drag, recording one undo step if anything changed.</summary>
    public void EndGesture()
    {
        if (_gestureBase is not { } start)
            return;
        _gestureBase = null;
        if (Equals(start, Current))
            return;
        Record(start);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Makes <paramref name="previous"/> the state to undo to; a new step clears what could be redone.</summary>
    private void Record(T previous)
    {
        _undo.AddLast(previous);
        if (_undo.Count > capacity)
            _undo.RemoveFirst();
        _redo.Clear();
    }

    /// <summary>Abandons a drag and restores the state it started from.</summary>
    public void CancelGesture()
    {
        if (_gestureBase is not { } start)
            return;
        _gestureBase = null;
        Current = start;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Goes back to <paramref name="checkpoint"/>, an earlier <see cref="Current"/>, dropping the steps made since as
    /// if they had never been made: they can't be redone, and the history before the checkpoint is kept. False,
    /// changing nothing, when the checkpoint isn't in the history to undo (undone past, trimmed or reset).
    /// </summary>
    public bool RewindTo(T checkpoint)
    {
        EndGesture();
        if (ReferenceEquals(checkpoint, Current))
            return true;
        if (IsLocked)
            return false;
        var node = _undo.Last;
        while (node is not null && !ReferenceEquals(node.Value, checkpoint))
            node = node.Previous;
        if (node is null)
            return false;
        while (_undo.Last != node)
            _undo.RemoveLast();
        _undo.RemoveLast();
        _redo.Clear();
        Current = checkpoint;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Undo()
    {
        EndGesture();
        if (IsLocked || _undo.Last is not { } last)
            return false;
        _undo.RemoveLast();
        _redo.Push(Current);
        Current = last.Value;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        EndGesture();
        if (IsLocked || !_redo.TryPop(out var next))
            return false;
        _undo.AddLast(Current);
        Current = next;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Reset(T state)
    {
        _gestureBase = null;
        _undo.Clear();
        _redo.Clear();
        Current = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
