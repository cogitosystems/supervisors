namespace Cogito.Supervisor.Secrets;

/// <summary>
/// A node could not get its store key, or the key does not open its store. The message names the source and what it
/// looked for, and never the key; a host prints it and exits with code 2 (ADR-0263).
/// </summary>
public class StoreKeyException : Exception
{
    public StoreKeyException()
    {
    }

    public StoreKeyException(string? message)
        : base(message)
    {
    }

    public StoreKeyException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
