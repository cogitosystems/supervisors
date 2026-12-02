using System.Threading.Channels;

namespace Cogito.Supervisor.Host.Preflight;

/// <summary>
/// Asks for a preflight outside its timer (R4): the stream's <c>preflight</c>, and an action reported <c>failed</c>.
/// Requests coalesce: however many arrive while a run is under way, or before it starts, one more run follows.
/// </summary>
public sealed class PreflightSignal
{
    private readonly Channel<bool> requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    /// <summary>Asks for a run; one already asked for and not yet begun is the same run.</summary>
    public void Request() => this.requests.Writer.TryWrite(true);

    /// <summary>Waits until a run is asked for or <paramref name="timeout"/> passes, and answers whether it was asked for.</summary>
    public async Task<bool> WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        if (this.requests.Reader.TryRead(out _))
        {
            return true;
        }

        using var timer = new CancellationTokenSource(timeout, time);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);
        try
        {
            await this.requests.Reader.WaitToReadAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return this.requests.Reader.TryRead(out _);
    }
}
