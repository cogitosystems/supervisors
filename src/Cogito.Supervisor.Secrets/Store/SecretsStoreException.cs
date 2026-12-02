// Copied from cogitosystems/extensions@073cbdd897d9e285fccc9a834c6acdbaf13f5f6b,
// src/Cogito.Extensions.Secrets/SecretsStoreException.cs, with only its namespace changed
// (feature 0001, ADR-0004). The ADRs it names are cogito2's.

namespace Cogito.Supervisor.Secrets;

public sealed class SecretsStoreException : Exception
{
    public SecretsStoreException()
    {
    }

    public SecretsStoreException(string? message)
        : base(message)
    {
    }

    public SecretsStoreException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
