using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Host.Work;

/// <summary>
/// An <see cref="IMachineWorkReporter"/> over the supervisor's <see cref="ConnectionClient"/> (feature 0029, ADR-0044):
/// each phase is a signed report at the work's epoch, naming its machine by its id as the assignment does. It remembers the last
/// phase and message reported.
/// </summary>
internal sealed class MachineWorkReporter(ConnectionClient client, string nodeId, MachineAssignment assignment) : IMachineWorkReporter
{
    public MachineAssignment Assignment => assignment;

    /// <summary>The machine the work names, as held (ADR-0076), set before the provider acts.</summary>
    public Machine Machine { get; set; } = null!;

    /// <summary>The declared environment the machine's location names (ADR-0064), set before the provider acts.</summary>
    public ConfiguredEnvironment? Environment { get; set; }

    /// <summary>The last phase reported, or <see cref="MachinePhases.Pending"/> before any.</summary>
    public string Phase { get; private set; } = MachinePhases.Pending;

    /// <summary>The last message reported.</summary>
    public string? Message { get; private set; }

    public async Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default)
    {
        this.Phase = phase;
        this.Message = message;

        var outcome = await client.ReportMachineWorkAsync(nodeId, this.Report(phase, message, null), cancellationToken);
        if (outcome is ReportOutcome.Lost or ReportOutcome.NotFound)
        {
            throw new AssignmentLostException($"The work on machine {assignment.Named} at epoch {assignment.Epoch} is no longer this supervisor's ({outcome}).");
        }

        // anything else is not fatal to the work: a report that does not arrive only fails to renew the assignment
    }

    /// <summary>Ends the work: done, or failed with why.</summary>
    public async Task<ReportOutcome> EndAsync(string outcome, string? message, CancellationToken cancellationToken)
    {
        var failed = outcome == "failed";
        var report = this.Report(failed ? MachinePhases.Failed : MachinePhases.Done, failed ? message : this.Message, outcome);

        // the end is the report that matters most: a platform briefly out of reach is tried again before the work lapses
        var result = ReportOutcome.Unreachable;
        for (var attempt = 0; attempt < 3 && result == ReportOutcome.Unreachable; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }

            result = await client.ReportMachineWorkAsync(nodeId, report, cancellationToken);
        }

        return result;
    }

    private MachineWorkReport Report(string phase, string? message, string? outcome) =>
        new(assignment.Machine, assignment.Epoch, phase, message, outcome);
}
