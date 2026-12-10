using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Machines;

/// <summary>
/// The machines the platform has the supervisor hold (feature 0061 R3, protocol <c>1.12</c>, ADR-0076): the <c>held</c> of
/// its latest <c>GET work</c>, which <see cref="Work.WorkService"/> sets each time it reads its work. Each piece of work
/// finds its machine and its location here, and the supervisor reads and reports exactly these machines. An answer with no
/// <c>held</c> (a platform before <c>1.12</c>) holds none, which is logged.
/// </summary>
public sealed class HeldMachines(ILogger<HeldMachines>? logger = null)
{
    private readonly ILogger logger = logger ?? NullLogger<HeldMachines>.Instance;
    private readonly TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IReadOnlyList<HeldMachine> held = [];
    private bool said;

    /// <summary>The machines held at the latest read of the work; none before it.</summary>
    public IReadOnlyList<HeldMachine> Current => Volatile.Read(ref this.held);

    /// <summary>Whether the work has been read at least once.</summary>
    public bool Known => this.read.Task.IsCompleted;

    /// <summary>Keeps the <c>held</c> of the work just read; none (a platform before <c>1.12</c>) holds no machine.</summary>
    public void Set(IReadOnlyList<HeldMachine>? held)
    {
        if (held is null)
        {
            if (!this.said)
            {
                this.logger.LogWarning(
                    "The platform's answer to GET work holds no machines (held): it holds this supervisor no machine, and none is read or reported. A platform before protocol 1.12 sends none.");
                this.said = true;
            }
        }
        else
        {
            this.said = false;
        }

        Volatile.Write(ref this.held, [.. (held ?? []).Select(machine => machine with { Machine = Normal(machine.Machine) })]);
        this.read.TrySetResult();
    }

    /// <summary>Waits for the work's first read, and answers the machines it held.</summary>
    public async Task<IReadOnlyList<HeldMachine>> WaitAsync(CancellationToken cancellationToken)
    {
        await this.read.Task.WaitAsync(cancellationToken);
        return this.Current;
    }

    /// <summary>The machine held of that id, in any form a GUID takes, or none when it isn't held.</summary>
    public HeldMachine? Find(string machine)
    {
        var id = Normal(machine);
        return this.Current.FirstOrDefault(held => held.Machine == id);
    }

    private static string Normal(string id) => Guid.TryParse(id, out var parsed) ? parsed.ToString("N") : id;
}
