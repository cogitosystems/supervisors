using System.Threading.Channels;

namespace Cogito.Supervisor.Host.Logs;

// Asks LogService to take what is asked of it (feature 0088 R3): the stream's logs, and its ready. Requests coalesce:
// however many arrive before a take begins, one take follows.
public sealed class LogSignal
{
    private readonly Channel<bool> requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public void Request() => this.requests.Writer.TryWrite(true);

    // Waits until a take is asked for.
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        while (!this.requests.Reader.TryRead(out _))
        {
            await this.requests.Reader.WaitToReadAsync(cancellationToken);
        }
    }
}
