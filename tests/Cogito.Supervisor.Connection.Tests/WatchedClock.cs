using Cogito.Supervisor.Tests.Sdk;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Connection.Tests;

// A fake clock that says when something has started to wait on it: each Task.Delay on a TimeProvider makes one timer,
// so a test advances the clock once the code is waiting, rather than sleeping and hoping it is (ADR-0380).
internal sealed class WatchedClock : FakeTimeProvider
{
    private readonly object gate = new();
    private int timers;
    private TimeSpan lastDue;

    public int Timers
    {
        get
        {
            lock (this.gate)
            {
                return this.timers;
            }
        }
    }

    public TimeSpan LastDue
    {
        get
        {
            lock (this.gate)
            {
                return this.lastDue;
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);

        lock (this.gate)
        {
            this.timers++;
            this.lastDue = dueTime;
        }

        return timer;
    }

    // Once the code has made its waits-th wait, moves the clock on by how much.
    public async Task AdvanceWhenWaitingAsync(int waits, TimeSpan by)
    {
        await Eventually.Until(() => Task.FromResult(this.Timers >= waits), $"wait {waits} on the clock");
        this.Advance(by);
    }

    // Moves the clock on through each wait the work makes until it ends, by exactly the wait, so no wait is skipped.
    public async Task RunOutAsync(Task work)
    {
        var seen = 0;
        while (true)
        {
            await Eventually.Until(() => Task.FromResult(work.IsCompleted || this.Timers > seen), "the work to end or wait on the clock");
            if (work.IsCompleted)
            {
                return;
            }

            seen = this.Timers;
            this.Advance(this.LastDue);
        }
    }
}
