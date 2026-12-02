namespace Cogito.Supervisor.Connection;

/// <summary>
/// How the platform responded to a heartbeat, driving the reactive
/// enrollment and backoff (see <see cref="HeartbeatService"/>).
/// </summary>
public enum HeartbeatOutcome
{
    /// <summary>Accepted (2xx): enrolled and now present.</summary>
    Present,

    /// <summary>The record exists but is not enrolled (409): enroll if a token is configured.</summary>
    NotEnrolled,

    /// <summary>No record with this id (404): a wrong id, or a record deleted more than a day ago — cannot self-heal.</summary>
    NotFound,

    /// <summary>
    /// The platform refuses this harness or supervisor (403), for the <see cref="Refusal"/> its answer names
    /// (ADR-0334): it exits, or waits (ADR-0333).
    /// </summary>
    Refused,

    /// <summary>Signature or timestamp rejected (401/400): key mismatch or clock skew.</summary>
    Rejected,

    /// <summary>The platform could not be reached (transport failure).</summary>
    Unreachable,
}

/// <summary>How the platform answered a heartbeat, and, when it refused it, why.</summary>
public sealed record HeartbeatAnswer(HeartbeatOutcome Outcome, Refusal? Refusal = null);

/// <summary>How the platform answered an enrollment it did not simply reject.</summary>
public enum EnrollOutcome
{
    /// <summary>Accepted (2xx): the platform holds this identity's public key.</summary>
    Enrolled,

    /// <summary>The platform refuses it (403), for the <see cref="Refusal"/> its answer names (ADR-0334).</summary>
    Refused,

    /// <summary>
    /// A supervisor's environment is of another kind than the provider it reported, or, of a machine-bound kind, is
    /// another supervisor's machine or holds more harnesses than the kind's one (409, ADR-0254, ADR-0339).
    /// </summary>
    WrongKind,
}

/// <summary>How the platform answered an enrollment, and, when it refused it, why.</summary>
/// <param name="Detail">The platform's own words for a <see cref="EnrollOutcome.WrongKind"/>, which say what to do.</param>
public sealed record EnrollAnswer(EnrollOutcome Outcome, Refusal? Refusal = null, string? Detail = null);

/// <summary>
/// The exit codes a host's process ends with when the platform refuses it, so that a service manager does not start it
/// again: for systemd, <c>RestartPreventExitStatus=3 4 5</c>. Their names are a compatibility surface; what they mean
/// widened with the refusal's reasons (ADR-0334).
/// </summary>
public static class ExitCodes
{
    /// <summary>Refused until allowed: it is disabled, its tenant is not enabled or its account was removed. Start it again once it is let back in.</summary>
    public const int Disabled = 3;

    /// <summary>A supervisor's environment is of another kind than the supervisor, or is another supervisor's machine: it can never join it.</summary>
    public const int WrongKind = 4;

    /// <summary>Refused for good: it was deleted, or its harness was given a new key and this machine is no longer it (ADR-0260).</summary>
    public const int Replaced = 5;
}
