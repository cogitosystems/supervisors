using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Host.Tests;

// How these tests wait for a signal (ADR-0380). This project does not reference Cogito.Supervisor.Tests.Sdk, so it keeps its own
// probe; its deadline is Eventually's three minutes, which only bounds a failure: a loaded machine is slow.
internal static class Waits
{
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(3);

    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTimeOffset.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"Never saw {what} within {Deadline}.");
            }

            await Task.Delay(25);
        }
    }
}

// A fake clock that also says how many timers of each length were made on it: a service that makes one as it goes back
// to waiting tells the test that whatever came before has run its course.
internal sealed class WatchedTime(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly List<TimeSpan> made = [];

    public int Made(TimeSpan dueTime)
    {
        lock (this.made)
        {
            return this.made.Count(due => due == dueTime);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        lock (this.made)
        {
            this.made.Add(dueTime);
        }

        return timer;
    }
}
