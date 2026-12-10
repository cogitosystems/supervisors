using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// A lock per machine, by its id (feature 0061 R8): every harness action, piece of machine work and read on one machine
/// runs one at a time, since Setup assumes one target at a time on a machine (launcher contract <c>2.2</c>); work on
/// different machines runs at once.
/// </summary>
public sealed class MachineLocks
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    /// <summary>Runs <paramref name="run"/> holding <paramref name="machine"/>'s lock, and answers what it answers.</summary>
    public async Task<T> HoldingAsync<T>(string machine, Func<Task<T>> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var held = this.locks.GetOrAdd(machine, _ => new SemaphoreSlim(1, 1));
        await held.WaitAsync(cancellationToken);
        try
        {
            return await run();
        }
        finally
        {
            held.Release();
        }
    }

    /// <summary>Runs <paramref name="run"/> holding <paramref name="machine"/>'s lock.</summary>
    public Task HoldingAsync(string machine, Func<Task> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        return this.HoldingAsync(
            machine,
            async () =>
            {
                await run();
                return 0;
            },
            cancellationToken);
    }
}
