using System.Threading.Channels;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

// One attempt's steps (feature 0087, ADR-0092): the attempt (work, subject, epoch), its numbering, the values redacted from
// what it sends (ADR-0095), and the queue its sender reads (ADR-0093). It is ambient, flowing to everything awaited within
// the attempt once opened; with none open, nothing is recorded.
public sealed class StepScope : IDisposable
{
    // How many steps wait to be sent before one is dropped.
    public const int Capacity = 64;

    // A value shorter than this is not redacted, so that redaction can't erase ordinary text (ADR-0095).
    public const int ShortestSecret = 8;

    public const string HarnessWork = "harness";

    public const string MachineWork = "machine";

    private static readonly AsyncLocal<StepScope?> Ambient = new();

    private readonly Lock gate = new();
    private readonly HashSet<string> secrets = new(StringComparer.Ordinal);
    private readonly Channel<Step> queue;
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int number;
    private int dropped;
    private bool closed;

    private StepScope(string work, string subject, int epoch, TimeProvider clock)
    {
        this.Work = work;
        this.Subject = subject;
        this.Epoch = epoch;
        this.Clock = clock;
        this.queue = Channel.CreateBounded<Step>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true },
            _ => Interlocked.Increment(ref this.dropped));
    }

    // The attempt's scope this flow is within, if any.
    public static StepScope? Current => Ambient.Value;

    public string Work { get; }

    public string Subject { get; }

    public int Epoch { get; }

    public TimeProvider Clock { get; }

    // The steps waiting to be sent, in the order they ended; completed when the attempt ends.
    public ChannelReader<Step> Queue => this.queue.Reader;

    // Completed when the attempt ends.
    public Task Ended => this.ended.Task;

    // How many steps found the queue full, and were dropped.
    public int Dropped => Volatile.Read(ref this.dropped);

    // How many steps were recorded: the last one's number.
    public int Recorded
    {
        get
        {
            lock (this.gate)
            {
                return this.number;
            }
        }
    }

    // Opens the attempt's scope, current in this flow until it is disposed. A subject that is a GUID is written as 32
    // lower-case hexadecimal digits, as the protocol names it.
    public static StepScope Open(string work, string subject, int epoch, IEnumerable<string> secrets, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(work);
        ArgumentException.ThrowIfNullOrEmpty(subject);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(clock);

        var scope = new StepScope(work, Guid.TryParse(subject, out var id) ? id.ToString("N") : subject, epoch, clock);
        foreach (var secret in secrets)
        {
            scope.Redact(secret);
        }

        Ambient.Value = scope;
        return scope;
    }

    // A value to redact from every step recorded from now on; ignored under 8 characters.
    public void Redact(string? value)
    {
        if (value is null || value.Length < ShortestSecret)
        {
            return;
        }

        lock (this.gate)
        {
            this.secrets.Add(value);
        }
    }

    // Records a step: redacted, cleaned and cut, numbered in the order steps end, and queued for the sender. Nothing is
    // recorded once the attempt has ended.
    internal void Add(StepEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (this.gate)
        {
            if (this.closed)
            {
                return;
            }

            var (output, cut) = entry.Output is null ? (null, entry.Cut) : StepOutput.Prepare(entry.Output, this.secrets, entry.Cut);
            var arguments = entry.Arguments is null ? null : StepOutput.PrepareArguments(entry.Arguments, this.secrets);
            var name = entry.Name.Length <= 200 ? entry.Name : entry.Name[..200];
            this.number++;
            this.queue.Writer.TryWrite(new Step(
                this.Work, this.Subject, this.Epoch, this.number, entry.Kind, name, arguments,
                entry.StartedAt, entry.EndedAt, entry.Outcome, entry.ExitCode, output, cut));
        }
    }

    // Ends the attempt: its queue is completed, so the sender drains what is left, and it is no longer current.
    public void Dispose()
    {
        lock (this.gate)
        {
            if (!this.closed)
            {
                this.closed = true;
                this.queue.Writer.TryComplete();
            }
        }

        this.ended.TrySetResult();

        if (Ambient.Value == this)
        {
            Ambient.Value = null;
        }
    }
}
