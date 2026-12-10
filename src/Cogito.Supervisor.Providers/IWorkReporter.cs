using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

/// <summary>The phases a supervisor reports (ADR-0296); it never reports running, which only a gateway says.</summary>
public static class WorkPhases
{
    public const string Pending = "pending";
    public const string Provisioning = "provisioning";
    public const string Started = "started";
    public const string Stopped = "stopped";
    public const string Removing = "removing";
    public const string Gone = "gone";
    public const string Failed = "failed";
}

/// <summary>
/// What a provider tells the platform while it carries out one assignment (ADR-0305): each phase it reaches, which also
/// renews the assignment (ADR-0295), and, for a machine with no gateway identity to keep, the harness's connection key
/// (ADR-0298). The end of the assignment, done or failed, is the supervisor's to report, from how the
/// provider's action returned.
/// </summary>
public interface IWorkReporter
{
    /// <summary>The assignment being carried out.</summary>
    WorkAssignment Assignment { get; }

    /// <summary>The machine the assignment names, with its location, as the supervisor holds it (protocol <c>1.12</c>, ADR-0076).</summary>
    Machine Machine { get; }

    /// <summary>
    /// The environment the machine's location names, of those the configuration declares (ADR-0064): its region, for a
    /// cloud kind. The supervisor fails an assignment on a machine it doesn't hold, or held at a location it doesn't
    /// declare, before its provider is asked.
    /// </summary>
    ConfiguredEnvironment? Environment { get; }

    /// <summary>Reports a phase, with a message for people and the provider's reference for the machine.</summary>
    /// <exception cref="AssignmentLostException">The assignment is no longer this supervisor's: stop.</exception>
    Task ReportAsync(string phase, string? message = null, string? reference = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The harness's connection key, released for this assignment. It is passed to the gateway's standard input and
    /// written nowhere else: no file, log or argument. Asking retires the identity the harness had (ADR-0260).
    /// </summary>
    /// <exception cref="AssignmentLostException">The assignment is no longer this supervisor's.</exception>
    /// <exception cref="WorkFailedException">The platform did not release it.</exception>
    Task<string> GetConnectionKeyAsync(CancellationToken cancellationToken = default);
}

/// <summary>The assignment is no longer this supervisor's at its epoch (<c>409</c>): it stops acting on the harness (ADR-0295).</summary>
public sealed class AssignmentLostException(string message) : Exception(message);

/// <summary>An action that could not be carried out, with the message people are shown; the attempt is reported failed.</summary>
public sealed class WorkFailedException(string message, Exception? inner = null) : Exception(message, inner);
