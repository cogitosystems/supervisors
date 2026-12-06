namespace Cogito.Supervisor.Providers.Setup;

/// <summary>
/// The key source a supervisor names to Setup's <c>install</c> for a harness whose store key it holds (launcher contract
/// <c>2.4</c>, feature 0031, ADR-0047): <c>keyvault</c> or <c>secretsmanager</c>, and the secret's address. Without one,
/// the source is Setup's default (cogito2 ADR-0541).
/// </summary>
public sealed record KeySource
{
    public const string KeyVault = "keyvault";

    public const string SecretsManager = "secretsmanager";

    public KeySource(string kind, Uri secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        this.Kind = kind is KeyVault or SecretsManager
            ? kind
            : throw new ArgumentException($"'{kind}' is not a key source a supervisor names: {KeyVault} or {SecretsManager}.", nameof(kind));
        this.Secret = secret.IsAbsoluteUri && secret.Scheme == Uri.UriSchemeHttps
            ? secret
            : throw new ArgumentException($"'{secret}' is not a secret's https address.", nameof(secret));
    }

    /// <summary>The source's name, as <c>--key-source</c> takes it.</summary>
    public string Kind { get; }

    /// <summary>The secret's address, as <c>--key-source-uri</c> takes it.</summary>
    public Uri Secret { get; }

    /// <summary><c>install</c>'s options naming it.</summary>
    public IReadOnlyList<string> Arguments => ["--key-source", this.Kind, "--key-source-uri", this.Secret.AbsoluteUri];
}
