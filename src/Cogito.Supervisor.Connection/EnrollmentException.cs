namespace Cogito.Supervisor.Connection;

/// <summary>
/// Thrown when the platform rejects an enrollment attempt (e.g. bad, expired, or
/// consumed token, or a non-Registered record) — a terminal condition, distinct from
/// a transient transport failure which is retried.
/// </summary>
public sealed class EnrollmentException : Exception
{
    public EnrollmentException(string message) : base(message)
    {
    }

    public EnrollmentException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
