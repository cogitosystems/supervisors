using System.Security.Cryptography;

namespace Cogito.Supervisor.Providers.Gcp;

// The store keys of harnesses whose owners chose their supervisor's custody (R14, ADR-0047 step 1, ADR-0053's twin): each
// the secret harness-<key> in the group's project, labelled cogito-harness, read by the supervisor alone and sealed to its
// machine's VM at each install (ADR-0056). No VM has a service account, so none may read it, nor one harness another's on
// a VM they share (feature 0061). A key name is the harness, or the harness whose key a restored one reads (feature 0036,
// ADR-0059): 32 hexadecimal digits either way.
internal sealed class SecretManagerHarnessKeys(IGcpCloud cloud, GcpOptions options)
{
    // How many random bytes a key is (cogito2 ADR-0544): base64, as Setup's --store-key-sealed opens to (ADR-0056).
    public const int KeyBytes = 32;

    public string Project => options.Project;

    // The secret a key name's key is (key: 32 hexadecimal digits).
    public static string NameOf(string key) => $"harness-{key}";

    // The harness's key kept as it is when there is one, or made: never overwritten. True: made now.
    public async Task<bool> EnsureAsync(string harness, CancellationToken cancellationToken)
    {
        var name = NameOf(harness);
        if (await cloud.ReadSecretAsync(name, cancellationToken) is not null)
        {
            return false;
        }

        await cloud.CreateSecretAsync(
            name,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes)),
            new Dictionary<string, string> { [GcpProvider.HarnessLabel] = harness },
            cancellationToken);
        return true;
    }

    // Another harness's key, which harness reads (feature 0036 R5): there, or the work fails naming it; none is made.
    public async Task RequireAsync(string harness, string key, CancellationToken cancellationToken)
    {
        if (await cloud.ReadSecretAsync(NameOf(key), cancellationToken) is null)
        {
            throw new WorkFailedException(
                $"Harness {harness}'s store key, {NameOf(key)}, is not in Secret Manager in the project {options.Project}: copy it there under that name, and the platform's next attempt deploys.");
        }
    }

    // The key's value, for one install of harness, to be sealed and forgotten; never logged.
    public async Task<string> ReadAsync(string harness, string key, CancellationToken cancellationToken)
    {
        if (await cloud.ReadSecretAsync(NameOf(key), cancellationToken) is { } value)
        {
            return value;
        }

        var then = key == harness ? "the next deploy makes it again" : "copy it there under that name, and the platform's next attempt deploys";
        throw new WorkFailedException($"Harness {harness}'s store key, {NameOf(key)}, is not in Secret Manager in the project {options.Project}: {then}.");
    }

    // The key deleted; false: there was none.
    public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken) => cloud.DeleteSecretAsync(NameOf(key), cancellationToken);
}
