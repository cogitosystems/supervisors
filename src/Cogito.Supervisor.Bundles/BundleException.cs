namespace Cogito.Supervisor.Bundles;

/// <summary>A bundle refused: its message says why, naming the file at fault where there is one.</summary>
public sealed class BundleException : Exception
{
    public BundleException()
    {
    }

    public BundleException(string? message)
        : base(message)
    {
    }

    public BundleException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
