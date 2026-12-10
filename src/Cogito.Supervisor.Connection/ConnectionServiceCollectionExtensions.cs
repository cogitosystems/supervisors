using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Connection;

/// <summary>DI wiring for a node's identity, control-plane client, and heartbeat service.</summary>
public static class ConnectionServiceCollectionExtensions
{
    /// <summary>
    /// Registers node enrollment and presence for the given <paramref name="descriptor"/> (its resource
    /// segment and private-key name). The node's <see cref="IdentityKey"/> is produced by
    /// <paramref name="identityFactory"/> — the host supplies it, loading or generating the private key
    /// against its own secret store (Feature 0001), so the client itself depends on no store abstraction.
    /// </summary>
    public static IServiceCollection AddConnection(
        this IServiceCollection services,
        IConfiguration configuration,
        Connector descriptor,
        Func<IServiceProvider, IdentityKey> identityFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(identityFactory);

        services.Configure<ConnectionOptions>(configuration.GetSection(ConnectionOptions.SectionName));
        services.PostConfigure<ConnectionOptions>(ApplyKey);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(descriptor);
        services.AddSingleton(identityFactory);

        // The requests a node signs for a purpose (ADR-0270) are signed on their way out, with the identity and id this
        // host connects as; enrol, heartbeat and goodbye pass through.
        services.AddHttpClient<ConnectionClient>((sp, http) =>
        {
            var options = sp.GetRequiredService<IOptions<ConnectionOptions>>().Value;
            http.BaseAddress = new Uri(EnsureTrailingSlash(options.PlatformBaseUrl));
        }).AddHttpMessageHandler(sp => new SignedRequestHandler(
            sp.GetRequiredService<IdentityKey>,
            () => sp.GetRequiredService<IOptions<ConnectionOptions>>().Value.NodeId,
            sp.GetRequiredService<TimeProvider>()));

        // whether the platform refuses the node while it waits (ADR-0333), for its work to pause on
        services.TryAddSingleton<RefusalState>();
        services.TryAddSingleton<IRefusalState>(sp => sp.GetRequiredService<RefusalState>());

        services.AddHostedService<HeartbeatService>();

        return services;
    }

    /// <summary>
    /// A connection key's address is always the one used, a bare token's being the configured address (ADR-0074); its id
    /// and token fill whatever is not configured on its own. A key that cannot be read stops the host.
    /// </summary>
    internal static void ApplyKey(ConnectionOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Key))
        {
            return;
        }

        if (!ConnectionKey.TryParse(options.Key, ConnectionKey.AddressOf(options.PlatformBaseUrl), out var key, out var refusal))
        {
            throw new InvalidOperationException(refusal ?? $"{ConnectionOptions.SectionName}:{nameof(ConnectionOptions.Key)} is not a connection key.");
        }

        options.PlatformBaseUrl = key.PlatformBaseUrl.ToString();

        if (string.IsNullOrEmpty(options.NodeId))
        {
            options.NodeId = key.NodeId;
        }

        if (string.IsNullOrEmpty(options.EnrollmentToken))
        {
            options.EnrollmentToken = key.EnrollmentToken;
        }
    }

    private static string EnsureTrailingSlash(string url) =>
        url.EndsWith('/') ? url : url + "/";
}
