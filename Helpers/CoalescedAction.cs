namespace AgentsWinBar.Helpers;

/// <summary>
/// Runs an action once for all the requests made before it got its turn. One refresh changes the view model many times in a
/// row (loading on, each account's reading, and the notifications that follow each), and the windows only need the last state.
/// </summary>
/// <param name="enqueue">Queues the run; returns false when it no longer can (the window is closing).</param>
/// <param name="action">Reads the current state when it runs.</param>
internal sealed class CoalescedAction(Func<Action, bool> enqueue, Action action)
{
    private int _pending;

    /// <summary>Can be called from any thread.</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        if (!enqueue(Run)) Volatile.Write(ref _pending, 0);
    }

    private void Run()
    {
        // Cleared first, so a change made while the action runs is not lost
        Interlocked.Exchange(ref _pending, 0);
        action();
    }
}
