namespace Cogito.Supervisor.Connection;

/// <summary>
/// Whether the platform refuses this node while it waits (ADR-0333): set by <see cref="HeartbeatService"/> on a refusal
/// under <see cref="OnRefusal.Wait"/>, cleared by the next accepted heartbeat. A node's work pauses while it is set.
/// </summary>
public interface IRefusalState
{
    /// <summary>The refusal the node waits on, or <see langword="null"/> while it is accepted.</summary>
    Refusal? Current { get; }

    /// <summary>
    /// What the platform said when it refused the node's enrolment for its kind or its environment's machine
    /// (<see cref="ExitCodes.WrongKind"/>, ADR-0339), for the host to print as it stops; <see langword="null"/> otherwise.
    /// </summary>
    string? WrongKind { get; }

    /// <summary>Completes at once while the node is accepted, otherwise once it is accepted again.</summary>
    Task WaitUntilAcceptedAsync(CancellationToken cancellationToken);
}

/// <summary>The one <see cref="IRefusalState"/> of a host.</summary>
public sealed class RefusalState : IRefusalState
{
    private readonly object gate = new();
    private TaskCompletionSource accepted = Completed();
    private Refusal? current;
    private string? wrongKind;

    public Refusal? Current
    {
        get
        {
            lock (this.gate)
            {
                return this.current;
            }
        }
    }

    public string? WrongKind
    {
        get
        {
            lock (this.gate)
            {
                return this.wrongKind;
            }
        }
    }

    /// <summary>The platform refused the node's enrolment for its kind, saying <paramref name="detail"/>; it stops.</summary>
    public void RefuseKind(string detail)
    {
        lock (this.gate)
        {
            this.wrongKind = detail;
        }
    }

    public Task WaitUntilAcceptedAsync(CancellationToken cancellationToken)
    {
        Task waiting;
        lock (this.gate)
        {
            waiting = this.accepted.Task;
        }

        return waiting.WaitAsync(cancellationToken);
    }

    /// <summary>The platform refuses the node: what reads <see cref="WaitUntilAcceptedAsync"/> waits from now.</summary>
    public void Refuse(Refusal refusal)
    {
        lock (this.gate)
        {
            if (this.current is null)
            {
                this.accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            this.current = refusal;
        }
    }

    /// <summary>The platform accepted the node: what waited goes on. Answers whether it had been refused.</summary>
    public bool Accept()
    {
        lock (this.gate)
        {
            if (this.current is null)
            {
                return false;
            }

            this.current = null;
            this.accepted.TrySetResult();
            return true;
        }
    }

    private static TaskCompletionSource Completed()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }
}
