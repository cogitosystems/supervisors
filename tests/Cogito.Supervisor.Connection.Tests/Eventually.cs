namespace Cogito.Supervisor.Tests.Sdk;

/// <summary>
/// The one way a test waits (ADR-0380): it probes for a signal it can observe, backing off from 50 ms to 1 s, until the
/// signal arrives. The deadline only says how long a real failure takes to report, so it is long, and no test asserts
/// how quickly the signal came.
/// </summary>
public static class Eventually
{
    /// <summary>How long a wait lasts before it fails, unless the test names another.</summary>
    public static TimeSpan Deadline { get; } = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan FirstPause = TimeSpan.FromMilliseconds(50);

    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(1);

    /// <summary>Answers the first value <paramref name="probe"/> gives that is not null.</summary>
    /// <param name="what">What the test waits to see, which the failure names.</param>
    public static async Task<T> Until<T>(Func<Task<T?>> probe, string what, TimeSpan? deadline = null)
        where T : class
    {
        var limit = deadline ?? Deadline;
        var giveUp = DateTimeOffset.UtcNow + limit;
        var pause = FirstPause;

        while (true)
        {
            if (await probe() is { } seen)
            {
                return seen;
            }

            if (DateTimeOffset.UtcNow >= giveUp)
            {
                throw new TimeoutException($"Never saw {what} within {limit}.");
            }

            await Task.Delay(pause);
            pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
        }
    }

    /// <summary>Returns once <paramref name="probe"/> answers true.</summary>
    /// <param name="what">What the test waits to see, which the failure names.</param>
    public static Task Until(Func<Task<bool>> probe, string what, TimeSpan? deadline = null) =>
        Until<object>(async () => await probe() ? Seen : null, what, deadline);

    private static readonly object Seen = new();
}
