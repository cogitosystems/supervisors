using Cogito.Extensions.Secrets;
using Cogito.Supervisor.Host.Providers;
using Cogito2.Shared.Connection;
using Cogito2.Shared.Secrets;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Preflight;

/// <summary>
/// <c>Supervisor.Host check --data &lt;folder&gt; --key-source &lt;source&gt; [--provider …]</c> (R9,
/// ADR-0332): opens the store, runs the preflight, prints every check and exits <see cref="Passed"/> when none failed or
/// <see cref="Failed"/> when one did. It starts no host, neither enrols nor reports, and changes nothing. Handed off by
/// <see cref="Program"/> before any host is built, as <c>install</c> is.
/// </summary>
internal static class CheckCommand
{
    public const string Verb = "check";

    /// <summary>The exit code when every check passed or warned.</summary>
    public const int Passed = 0;

    /// <summary>The exit code when a check failed; <c>check</c>'s alone, the running host never exits with it.</summary>
    public const int Failed = 6;

    public static bool Handles(string[] args) => args.Length > 0 && args[0] == Verb;

    /// <param name="source">The store key's source, already settled.</param>
    /// <param name="released">The key source <c>cogito2</c>, whose identity and connection live beside the store, or none.</param>
    /// <param name="configuredPlatform">The platform's address as configuration gives it, ahead of the saved connection's.</param>
    public static async Task<int> RunAsync(
        IStoreKeySource source,
        ReleasedStoreKey? released,
        string dataDirectory,
        IHarnessProvider provider,
        string? configuredPlatform,
        ILoggerFactory loggers,
        TextWriter output,
        Catalogue.CatalogueOptions? catalogue = null)
    {
        EncryptedFileSecretsStore store;
        try
        {
            store = SecretStoreComposition.Open(dataDirectory, source);
        }
        catch (StoreKeyException exception)
        {
            output.WriteLine(exception.Message);
            return exception is RefusedStoreKeyException refused ? refused.ExitCode : Program.NoStoreKey;
        }

        using (store)
        {
            var connection = released?.Connection ?? SavedConnection.LoadOrSave(null, store.Get, store.Set, Program.ConnectionPrefix);
            var platform = !string.IsNullOrWhiteSpace(configuredPlatform) && Uri.TryCreate(configuredPlatform, UriKind.Absolute, out var configured)
                ? configured
                : connection?.PlatformBaseUrl;

            using var http = new HttpClient();
            var preflight = new SupervisorPreflight(
                provider,
                dataDirectory,
                () => platform,
                () => Program.IdentityOf(store, released),
                new PreflightMachine(),
                http,
                TimeProvider.System,
                loggers.CreateLogger<SupervisorPreflight>(),
                catalogue is null ? null : new Catalogue.CatalogueSource(provider, catalogue));

            var checks = await preflight.RunAsync(identityExpected: false, CancellationToken.None);

            output.WriteLine(connection is null
                ? $"The preflight of this supervisor, with the {provider.Kind} provider (it has no connection yet):"
                : $"The preflight of supervisor {connection.NodeId}, with the {provider.Kind} provider:");
            foreach (var check in checks)
            {
                output.WriteLine(check);
            }

            if (SupervisorPreflight.AnyFailed(checks))
            {
                output.WriteLine($"A check failed (exit code {Failed}): the platform gives this supervisor no work while its latest preflight fails.");
                return Failed;
            }

            return Passed;
        }
    }
}
