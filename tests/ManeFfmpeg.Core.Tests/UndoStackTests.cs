using ManeFfmpeg.Core.Editing;

namespace ManeFfmpeg.Core.Tests;

public class UndoStackTests
{
    [Fact]
    public void A_locked_history_changes_nothing()
    {
        var history = new UndoStack<string>("a");
        history.Commit("b");
        history.Commit("c");
        history.Undo();
        history.IsLocked = true;

        Assert.False(history.Commit("d"));
        Assert.False(history.Undo());
        Assert.False(history.Redo());
        Assert.False(history.RewindTo("a"));
        history.BeginGesture();
        Assert.False(history.InGesture);
        history.ReplaceCurrent("e");
        Assert.Equal("b", history.Current);

        history.IsLocked = false;
        Assert.True(history.Redo());
        Assert.Equal("c", history.Current);
    }

    [Fact]
    public void A_drag_started_before_the_lock_still_ends()
    {
        var history = new UndoStack<string>("a");
        history.BeginGesture();
        history.ReplaceCurrent("b");
        history.IsLocked = true;
        history.ReplaceCurrent("c");
        history.EndGesture();
        Assert.Equal("b", history.Current);
        Assert.True(history.CanUndo);

        history.IsLocked = false;
        history.BeginGesture();
        history.ReplaceCurrent("x");
        history.IsLocked = true;
        history.CancelGesture();
        Assert.Equal("b", history.Current);
    }
}
