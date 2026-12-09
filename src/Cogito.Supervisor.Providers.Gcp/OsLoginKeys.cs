using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp;

// The supervisor's login to its VMs (R10, ADR-0068): an Ed25519 key made in memory and registered to its service account
// through OS Login for an hour, with the POSIX user name OS Login gives it. A new key is made and registered once the one
// held is within Renewal of its end, and before its first use; keys registered before are left to expire. No private key
// is ever stored.
internal sealed class OsLoginKeys(IGcpCloud cloud, ILogger logger, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    // How long before its end a key is replaced: longer than any one call (Setup's longest, machine-update's hour, is
    // made with a key renewed just before).
    public static readonly TimeSpan Renewal = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim gate = new(1, 1);

    private (LoginKey Key, string User, DateTimeOffset Expires)? held;

    // The key to log in with now, and the user it logs in as.
    public async Task<(LoginKey Key, string User)> CurrentAsync(CancellationToken cancellationToken)
    {
        await this.gate.WaitAsync(cancellationToken);
        try
        {
            var now = time.GetUtcNow();
            if (this.held is { } current && now < current.Expires - Renewal)
            {
                return (current.Key, current.User);
            }

            var key = LoginKey.Make();
            var user = await cloud.RegisterLoginKeyAsync(key.OpenSsh, Lifetime, cancellationToken);
            if (this.held is { } expired && now >= expired.Expires)
            {
                logger.LogWarning("The supervisor's OS Login key had expired at {Expires} before a new one was registered.", expired.Expires);
            }

            this.held = (key, user, now + Lifetime);
            logger.LogInformation("Registered a new OS Login key for {User}, until {Expires}.", user, now + Lifetime);
            return (key, user);
        }
        finally
        {
            this.gate.Release();
        }
    }
}
