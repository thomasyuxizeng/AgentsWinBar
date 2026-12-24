using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class CoalescedActionTests
{
    private readonly Queue<Action> _queue = new();
    private int _runs;

    [TestMethod]
    public void Request_SeveralBeforeTheRun_RunsOnce()
    {
        var action = new CoalescedAction(Enqueue, () => _runs++);

        action.Request(); action.Request(); action.Request();
        RunQueue();

        _runs.Should().Be(1);
    }

    [TestMethod]
    public void Request_AfterTheRun_RunsAgain()
    {
        var action = new CoalescedAction(Enqueue, () => _runs++);

        action.Request(); RunQueue();
        action.Request(); RunQueue();

        _runs.Should().Be(2);
    }

    [TestMethod]
    public void Request_DuringTheRun_IsNotLost()
    {
        CoalescedAction? action = null;
        action = new CoalescedAction(Enqueue, () => { if (++_runs == 1) action!.Request(); });

        action.Request();
        RunQueue();

        _runs.Should().Be(2);
    }

    [TestMethod]
    public void Request_WhenTheRunFails_StillRunsTheNextOne()
    {
        var action = new CoalescedAction(Enqueue, () => { if (++_runs == 1) throw new InvalidOperationException(); });

        action.Request();
        FluentActions.Invoking(RunQueue).Should().Throw<InvalidOperationException>();
        action.Request();
        RunQueue();

        _runs.Should().Be(2);
    }

    [TestMethod]
    public void Request_WhenTheQueueRefused_TriesAgainNextTime()
    {
        var accepts = false;
        var action = new CoalescedAction(run => accepts && Enqueue(run), () => _runs++);

        action.Request();
        accepts = true;
        action.Request();
        RunQueue();

        _runs.Should().Be(1);
    }

    private bool Enqueue(Action run) { _queue.Enqueue(run); return true; }

    private void RunQueue() { while (_queue.TryDequeue(out var run)) run(); }
}
