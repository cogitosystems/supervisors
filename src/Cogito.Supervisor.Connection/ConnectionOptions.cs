namespace Cogito.Supervisor.Connection;

/// <summary>
/// Node-side configuration for enrollment and heartbeat. Bound from section
/// <see cref="SectionName"/>. The secret-store path and its injected 32-byte key are
/// supplied per deployment target (Feature 0001) and are not modelled here.
/// </summary>
public sealed class ConnectionOptions
{
    /// <summary>Configuration section these options bind from.</summary>
    public const string SectionName = "Connection";

    /// <summary>
    /// A connection key from the web app (spike #138): a bare <c>c2s_</c> token or the JSON key (protocol 1.11). Its
    /// address always replaces <see cref="PlatformBaseUrl"/> (ADR-0074), and it supplies <see cref="NodeId"/> and
    /// <see cref="EnrollmentToken"/> wherever they are not set themselves.
    /// </summary>
    public string? Key { get; set; }

    /// <summary>
    /// Base URL of the platform control plane, e.g. <c>https://platform.example</c>: the address a key that names none,
    /// a bare token, connects to (ADR-0074). A key's own address, and a saved connection's, always win over it.
    /// </summary>
    public string PlatformBaseUrl { get; set; } = string.Empty;

    /// <summary>The pre-created record's id this node enrolls against.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>The single-use enrollment token, supplied for first-run enrollment only.</summary>
    public string? EnrollmentToken { get; set; }

    /// <summary>How often to heartbeat once enrolled.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Initial backoff after a failed heartbeat; doubles up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Ceiling for heartbeat retry backoff.</summary>
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// What the node does when the platform refuses it (ADR-0333): exits with the refusal's code, by default, or waits,
    /// asking again every <see cref="RefusedRetry"/>. A supervisor binds it (<c>--on-refusal</c>); a gateway always exits.
    /// </summary>
    public OnRefusal OnRefusal { get; set; } = OnRefusal.Exit;

    /// <summary>How long a node waiting on a refusal it can be let back in from waits before it asks again.</summary>
    public TimeSpan RefusedRetry { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Ceiling for the backoff of a heartbeat the platform answers unknown (404): a node deleted over a day ago.</summary>
    public TimeSpan UnknownMaxBackoff { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// The version the node reports in its host, in place of its program's own: a gateway run from a release reports the
    /// release's version, which is what its supervisor reached and the platform compares (ADR-0499). Its host sets it;
    /// none reports the program's version.
    /// </summary>
    public string? ReportedVersion { get; set; }
}

/// <summary>What a node does when the platform refuses it (ADR-0333).</summary>
public enum OnRefusal
{
    /// <summary>It exits with the refusal's code (3 or 5), so that whoever runs it decides whether to start it again.</summary>
    Exit,

    /// <summary>
    /// It stays up, does no work and asks again after <see cref="ConnectionOptions.RefusedRetry"/>, carrying on once it
    /// is accepted: for a node run unattended, under a runtime that restarts it whatever its exit code. A refusal for
    /// good is not asked about again.
    /// </summary>
    Wait,
}
