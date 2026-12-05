using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Host.Machines;

/// <summary>
/// Reads the supervisor's machines and reports each to the platform (feature 0029, R6, ADR-0043): every machine at start,
/// once the supervisor is enrolled, and then once a day (<see cref="Every"/>, fixed); and a machine again after any
/// harness action on it ends, when <see cref="MachineReadSignal"/> asks (<c>azure</c>: the harness's VM; <c>local</c>: its
/// one machine), and after each piece of machine work on it (ADR-0044), which waits for the read. A provider that isn't an <see cref="IMachineProvider"/> has no machines, and nothing is read. A machine
/// that can't be read now (a deallocated VM), or that Setup refuses to read (one too old to know <c>machine-status</c>), is
/// logged and skipped until its next read. A report answered <c>404</c> (a platform before protocol <c>1.5</c>, or a
/// machine it doesn't hold as this supervisor's) is logged as a warning; any other that isn't taken is reported again at
/// its next read, never in a loop, but at start, where one that isn't taken because the supervisor hasn't enrolled yet, or
/// the platform can't be reached, is sent again after a backoff. While the platform refuses the supervisor and it waits
/// (<see cref="IRefusalState"/>, ADR-0333) nothing is read or reported.
/// </summary>
public sealed class MachineReportService(
    IHarnessProvider provider,
    ConnectionClient client,
    IOptions<ConnectionOptions> options,
    MachineReadSignal signal,
    TimeProvider clock,
    ILogger<MachineReportService> logger,
    IRefusalState? refusals = null) : BackgroundService
{
    /// <summary>How often every machine is read: once a day, as <c>machine-status</c>'s facts change (ADR-0043).</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (provider is not IMachineProvider machines)
        {
            logger.LogDebug("The {Provider} provider has no machines: none is read or reported.", provider.Kind);
            return;
        }

        var nodeId = options.Value.NodeId;
        if (string.IsNullOrEmpty(nodeId))
        {
            logger.LogError("No NodeId configured; the supervisor's machines cannot be reported.");
            return;
        }

        try
        {
            await this.ReadAsync(nodeId, machines, null, atStart: true, stoppingToken);
            var next = clock.GetUtcNow() + Every;
            while (!stoppingToken.IsCancellationRequested)
            {
                var due = next - clock.GetUtcNow();
                var asked = await signal.WaitAsync(due > TimeSpan.Zero ? due : TimeSpan.Zero, clock, stoppingToken);
                if (asked is null)
                {
                    await this.ReadAsync(nodeId, machines, null, atStart: false, stoppingToken);
                    next = clock.GetUtcNow() + Every;
                }
                else
                {
                    try
                    {
                        await this.ReadAsync(nodeId, machines, asked, atStart: false, stoppingToken);
                    }
                    finally
                    {
                        // machine work waiting for its machine's read goes on, read or not
                        foreach (var read in asked)
                        {
                            read.Done?.TrySetResult();
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>
    /// The machines a harness action's end asks to be read: the harness's own, where the provider makes a machine per
    /// harness; otherwise the environment's it was placed on, where its kind is machine-bound, or every environment's
    /// when the assignment named none. Machine work's end asks for the machine it named.
    /// </summary>
    internal static IEnumerable<Machine> Of(IReadOnlyList<Machine> machines, MachineRead read)
    {
        if (read.Machine is { } named)
        {
            return [named];
        }

        var harness = Guid.TryParse(read.Harness, out var id) ? id.ToString("N") : read.Harness;
        var its = machines.Where(machine => machine.Harness == harness).ToList();
        return its.Count > 0
            ? its
            : machines.Where(machine => machine.Harness is null && (read.Environment is null || machine.Environment == read.Environment));
    }

    /// <summary>Reads and reports every machine, or those <paramref name="asked"/> names.</summary>
    private async Task ReadAsync(string nodeId, IMachineProvider machines, IReadOnlyList<MachineRead>? asked, bool atStart, CancellationToken cancellationToken)
    {
        // a supervisor the platform refuses, waiting to be let back in, reports nothing (ADR-0333)
        if (refusals is not null)
        {
            await refusals.WaitUntilAcceptedAsync(cancellationToken);
        }

        IReadOnlyList<Machine> all;
        try
        {
            all = await machines.MachinesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Supervisor {NodeId}'s machines could not be listed: {Reason} They are read again at the next read.", nodeId, exception.Message);
            return;
        }

        var reading = asked is null ? all : [.. asked.SelectMany(read => Of(all, read)).DistinctBy(machine => machine.Key)];
        foreach (var machine in reading)
        {
            if (await this.StatusAsync(machines, machine, cancellationToken) is { } status)
            {
                await this.ReportAsync(nodeId, machine, status, atStart, cancellationToken);
            }
        }
    }

    /// <summary>The machine as Setup says it is, logged; none, logged, when it isn't read.</summary>
    private async Task<MachineStatus?> StatusAsync(IMachineProvider machines, Machine machine, CancellationToken cancellationToken)
    {
        MachineStatus? status;
        try
        {
            status = await machines.StatusAsync(machine, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Machine {Machine} was not read: {Reason} It is read again at its next read.", machine, exception.Message);
            return null;
        }

        if (status is null)
        {
            logger.LogInformation("Machine {Machine} could not be read now, so it isn't reported; it is read again at its next read.", machine);
            return null;
        }

        logger.LogInformation("Machine {Machine}: {Status}.", machine, status.Summary);
        return status;
    }

    private async Task ReportAsync(string nodeId, Machine machine, MachineStatus status, bool atStart, CancellationToken cancellationToken)
    {
        var report = new MachineReport(
            machine.Harness is null ? machine.Environment : null,
            machine.Harness,
            status.Os,
            status.UpdatesPending,
            status.SecurityUpdatesPending,
            status.RebootRequired,
            status.LastUpdatedAt,
            status.BootedAt,
            status.Maintenance);

        var backoff = InitialBackoff;
        while (true)
        {
            var outcome = await client.ReportMachineAsync(nodeId, report, cancellationToken);
            switch (outcome)
            {
                case MachineReportOutcome.Taken:
                    logger.LogDebug("Supervisor {NodeId} reported machine {Machine}.", nodeId, machine);
                    return;
                case MachineReportOutcome.NotEnrolled or MachineReportOutcome.Unreachable when atStart:
                    // the report at start waits for the supervisor to be enrolled, and for the platform to answer
                    await Task.Delay(backoff, clock, cancellationToken);
                    backoff = backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
                    continue;
                case MachineReportOutcome.NotFound:
                    logger.LogWarning(
                        "Machine {Machine}'s report was answered 404: the platform doesn't know the route (it is older than protocol 1.5), or holds no such machine of this supervisor's. It is reported again at its next read.",
                        machine);
                    return;
                default:
                    logger.LogWarning(
                        "Machine {Machine}'s report was not taken: the platform answered {Outcome}. It is reported again at its next read.", machine, outcome);
                    return;
            }
        }
    }
}
