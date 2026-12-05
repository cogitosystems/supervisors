using System.Threading.Channels;

namespace Cogito.Supervisor.Host.Machines;

/// <summary>
/// A harness action that ended, whose machine is read and reported again (feature 0029, R6, ADR-0043): the harness, and
/// the catalogue key of the environment the assignment placed it on, if it named one.
/// </summary>
public sealed record MachineRead(string Harness, string? Environment);

/// <summary>
/// Asks <see cref="MachineReportService"/> to read a machine outside its daily read (R6): the work loop asks after each
/// harness action ends, done or failed. Requests made while a read is under way are kept for the next.
/// </summary>
public sealed class MachineReadSignal
{
    private readonly Channel<MachineRead> requests = Channel.CreateUnbounded<MachineRead>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Asks for the machine of <paramref name="harness"/>, placed on <paramref name="environment"/>, to be read.</summary>
    public void Request(string harness, string? environment) => this.requests.Writer.TryWrite(new MachineRead(harness, environment));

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
