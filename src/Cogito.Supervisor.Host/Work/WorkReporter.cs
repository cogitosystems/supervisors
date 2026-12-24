using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Host.Work;

/// <summary>
/// An <see cref="IWorkReporter"/> over the supervisor's <see cref="ConnectionClient"/>: each phase is a signed report at
/// the assignment's epoch, and the key a signed release within it. It remembers the last phase and reference reported,
/// which the report that ends the assignment carries.
/// </summary>
internal sealed class WorkReporter(ConnectionClient client, string nodeId, WorkAssignment assignment) : IWorkReporter
{
    public WorkAssignment Assignment => assignment;

    /// <summary>The machine the assignment names, as held (ADR-0076), set before the provider acts.</summary>
    public Machine Machine { get; set; } = null!;

    /// <summary>The declared environment the machine's location names (ADR-0064), set before the provider acts.</summary>
    public ConfiguredEnvironment? Environment { get; set; }

    /// <summary>The last phase reported, or <see cref="WorkPhases.Pending"/> before any.</summary>
    public string Phase { get; private set; } = WorkPhases.Pending;

    /// <summary>The last message reported.</summary>
    public string? Message { get; private set; }

    /// <summary>The last reference reported.</summary>
    public string? Reference { get; private set; }

    public async Task ReportAsync(string phase, string? message = null, string? reference = null, CancellationToken cancellationToken = default)
    {
        this.Phase = phase;
        this.Message = message;
        this.Reference = reference ?? this.Reference;

        var outcome = await client.ReportWorkAsync(nodeId, assignment.Harness, new WorkReport(assignment.Epoch, phase, message, reference), cancellationToken);
        if (outcome is ReportOutcome.Lost or ReportOutcome.NotFound)
        {
            throw new AssignmentLostException($"The assignment of harness {assignment.Harness} at epoch {assignment.Epoch} is no longer this supervisor's ({outcome}).");
        }

        // anything else is not fatal to the work: a report that does not arrive only fails to renew the assignment
    }

    public async Task<string> GetConnectionKeyAsync(CancellationToken cancellationToken = default)
    {
        var released = await client.ReleaseConnectionKeyAsync(nodeId, assignment.Harness, assignment.Epoch, cancellationToken);
        return released.Outcome switch
        {
            // never in a step: redacted from the attempt's output, should anything print it (feature 0087 R9, ADR-0095)
            ConnectionKeyOutcome.Released => Redacted(released.Key!),
            ConnectionKeyOutcome.Lost or ConnectionKeyOutcome.NotFound =>
                throw new AssignmentLostException($"The assignment of harness {assignment.Harness} at epoch {assignment.Epoch} is no longer this supervisor's ({released.Outcome})."),
            _ => throw new WorkFailedException($"The platform did not release the harness's connection key ({released.Outcome})."),
        };
    }

    private static string Redacted(string key)
    {
        Steps.Redact(key);
        return key;
    }

    /// <summary>Ends the assignment: done with the last phase reached, or failed with why.</summary>
    public async Task<ReportOutcome> EndAsync(string outcome, string? message, CancellationToken cancellationToken)
    {
        var phase = outcome == "failed" ? WorkPhases.Failed : this.Phase;
        var said = outcome == "failed" ? message : this.Message;

        // the end is the report that matters most: a platform briefly out of reach is tried again before the assignment lapses
        var result = ReportOutcome.Unreachable;
        for (var attempt = 0; attempt < 3 && result == ReportOutcome.Unreachable; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }

            result = await client.ReportWorkAsync(nodeId, assignment.Harness, new WorkReport(assignment.Epoch, phase, said, this.Reference, outcome), cancellationToken);
        }

        return result;
    }
}
