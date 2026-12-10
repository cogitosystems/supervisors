namespace Cogito.Supervisor.Providers.Tests;

/// <summary>
/// Feature 0061, R8: one lock per machine. Scenario: two harnesses and machine work on one machine run one at a time, and
/// work on another machine runs beside them.
/// </summary>
public sealed class MachineLocksTests
{
    private const string MachineA = "3f8e7d6c5b4a49388271605f4e3d2c1b";

    private const string MachineB = "7a6b5c4d3e2f41a09b8c7d6e5f4a3b2c";

    [Test]
    public async Task WorkOnOneMachineRunsOneAtATimeAndOnAnotherBesideIt()
    {
        var locks = new MachineLocks();
        var inside = 0;
        var most = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task WorkAsync()
        {
            var now = Interlocked.Increment(ref inside);
            InterlockedMax(ref most, now);
            await gate.Task;
            await Task.Yield();
            Interlocked.Decrement(ref inside);
        }

        // a deploy of harness 1, a deploy of harness 2 and an update, all on machine A
        var onA = Enumerable.Range(0, 3).Select(_ => locks.HoldingAsync(MachineA, WorkAsync, CancellationToken.None)).ToList();

        // machine B's work runs while machine A's first is still under way
        var otherRan = false;
        await locks.HoldingAsync(MachineB, () => { otherRan = true; return Task.CompletedTask; }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(otherRan).IsTrue();
        await Assert.That(onA.Count(task => task.IsCompleted)).IsEqualTo(0);

        gate.SetResult();
        await Task.WhenAll(onA).WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(most).IsEqualTo(1);
    }

    [Test]
    public async Task AFailureReleasesTheMachine()
    {
        var locks = new MachineLocks();

        await Assert.That(() => locks.HoldingAsync(MachineA, () => Task.FromException(new InvalidOperationException("Setup failed.")), CancellationToken.None))
            .Throws<InvalidOperationException>();

        var answer = await locks.HoldingAsync(MachineA, () => Task.FromResult(42), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(answer).IsEqualTo(42);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
