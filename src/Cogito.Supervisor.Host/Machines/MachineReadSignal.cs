using System.Threading.Channels;

namespace Cogito.Supervisor.Host.Machines;

/// <summary>
/// Work that ended, whose machine is read and reported again (feature 0029, R6, ADR-0043): a harness action's, named by its
/// harness and the catalogue key of the environment the assignment placed it on, if it named one; or a piece of machine
/// work's (ADR-0044), naming its <paramref name="Machine"/>, with <paramref name="Done"/> to say when it has been read and
/// reported.
/// </summary>
public sealed record MachineRead(string? Harness, string? Environment, Machine? Machine = null, TaskCompletionSource? Done = null);

/// <summary>
/// Asks <see cref="MachineReportService"/> to read a machine outside its daily read (R6): the work loop asks after each
/// harness action ends, done or failed, and after each piece of machine work, which waits for the read before it ends.
/// Requests made while a read is under way are kept for the next.
/// </summary>
public sealed class MachineReadSignal
{
    private readonly Channel<MachineRead> requests = Channel.CreateUnbounded<MachineRead>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Asks for the machine of <paramref name="harness"/>, placed on <paramref name="environment"/>, to be read.</summary>
    public void Request(string harness, string? environment) => this.requests.Writer.TryWrite(new MachineRead(harness, environment));

    /// <summary>Asks for <paramref name="machine"/> to be read and reported, and waits until it has been, or was skipped.</summary>
    public Task ReadAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.requests.Writer.TryWrite(new MachineRead(machine.Harness, machine.Environment, machine, done));
        return done.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Waits until a read is asked for or <paramref name="timeout"/> passes, and answers every read asked for, or
    /// <see langword="null"/> when the time passed with none.
    /// </summary>
    public async Task<IReadOnlyList<MachineRead>?> WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        if (this.Drain() is { Count: > 0 } waiting)
        {
            return waiting;
        }

        using var timer = new CancellationTokenSource(timeout, time);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);
        try
        {
            await this.requests.Reader.WaitToReadAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        return this.Drain();
    }

    private List<MachineRead> Drain()
    {
        var asked = new List<MachineRead>();
        while (this.requests.Reader.TryRead(out var read))
        {
            asked.Add(read);
        }

        return asked;
    }
}
