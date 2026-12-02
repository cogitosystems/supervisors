// Copied from cogitosystems/extensions@073cbdd897d9e285fccc9a834c6acdbaf13f5f6b,
// src/Cogito.Extensions.Secrets/ISecretsStore.cs, with only its namespace changed
// (feature 0001, ADR-0004). The ADRs it names are cogito2's.

namespace Cogito.Supervisor.Secrets;

/// <summary>
/// Represents a store of secrets.
/// </summary>
public interface ISecretsStore
{
    /// <summary>
    /// Gets the secret with the specified name.
    /// </summary>
    /// <param name="name">The name of the secret.</param>
    /// <returns>The secret value, or <c>null</c> if not found.</returns>
    string? Get(string name);

    /// <summary>
    /// Sets the secret with the specified name.
    /// </summary>
    /// <param name="name">The name of the secret.</param>
    /// <param name="value">The value of the secret.</param>
    void Set(string name, string value);

    /// <summary>
    /// Removes the secret with the specified name.
    /// </summary>
    /// <param name="name">The name of the secret.</param>
    /// <returns><c>true</c> if the secret was removed; <c>false</c> if it was not found.</returns>
    bool Remove(string name);

    /// <summary>
    /// Gets the names of all secrets in the store.
    /// </summary>
    IReadOnlyCollection<string> Names { get; }
}
