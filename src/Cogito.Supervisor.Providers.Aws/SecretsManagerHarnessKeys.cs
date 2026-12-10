using System.Security.Cryptography;

namespace Cogito.Supervisor.Providers.Aws;

// The store keys of harnesses whose owners chose their supervisor's custody (R14, ADR-0047 step 1, ADR-0053): each the
// secret harness-<id> in the store's region, made by the supervisor with no resource policy, read by it alone, and
// sealed to its machine's instance at each install (ADR-0056). No instance's role may read it. A key name is the harness,
// or the harness whose key a restored one reads (feature 0036, ADR-0059): 32 hexadecimal digits either way.
internal sealed class SecretsManagerHarnessKeys(IAwsCloud cloud, AwsOptions options, string region)
{
    // How many random bytes a key is (cogito2 ADR-0544): base64, as Setup's --store-key-sealed opens to (ADR-0056).
    public const int KeyBytes = 32;

    // The region the keys are kept in: the store's.
    public string Region => region;

    // The secret a key name's key is (key: 32 hexadecimal digits).
    public static string NameOf(string key) => $"harness-{key}";

    // The harness's key kept as it is when there is one, restored when it was scheduled for deletion, or made: never
    // overwritten.
    public async Task<HarnessKey> EnsureAsync(string harness, CancellationToken cancellationToken)
    {
        var name = NameOf(harness);
        switch (await cloud.SecretAsync(name, cancellationToken))
        {
            case SecretState.Present:
                return HarnessKey.Kept;
            case SecretState.ScheduledForDeletion:
                await cloud.RestoreSecretAsync(name, cancellationToken);
                return HarnessKey.Restored;
        }

        await cloud.CreateSecretAsync(
            name,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes)),
            new Dictionary<string, string> { [AwsProvider.HarnessTag] = harness, [AwsProvider.GroupTag] = options.Group },
            cancellationToken);
        return HarnessKey.Made;
    }

    // Another harness's key, which harness reads (feature 0036 R5): there, or the work fails naming it; one scheduled for
    // deletion is never restored, and none is made.
    public async Task RequireAsync(string harness, string key, CancellationToken cancellationToken)
    {
        var name = NameOf(key);
        switch (await cloud.SecretAsync(name, cancellationToken))
        {
            case SecretState.Present:
                return;
            case SecretState.ScheduledForDeletion:
                throw new WorkFailedException(
                    $"Harness {harness}'s store key, {name}, is deleted from Secrets Manager in {region}: recover it to restore from it, and the platform's next attempt deploys.");
            default:
                throw new WorkFailedException(
                    $"Harness {harness}'s store key, {name}, is not in Secrets Manager in {region}: copy it there under that name, and the platform's next attempt deploys.");
        }
    }

    // The key's value, for one install of harness, to be sealed and forgotten; never logged.
    public async Task<string> ReadAsync(string harness, string key, CancellationToken cancellationToken)
    {
        if (await cloud.SecretAsync(NameOf(key), cancellationToken) != SecretState.Present)
        {
            var then = key == harness ? "the next deploy makes it again" : "copy it there under that name, and the platform's next attempt deploys";
            throw new WorkFailedException($"Harness {harness}'s store key, {NameOf(key)}, is not in Secrets Manager in {region}: {then}.");
        }

        return await cloud.ReadSecretAsync(NameOf(key), cancellationToken);
    }

    // The key scheduled for deletion, with 30 days' recovery; false: there was none.
    public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken) => cloud.DeleteSecretAsync(NameOf(key), cancellationToken);
}

// What EnsureAsync found.
internal enum HarnessKey
{
    Kept,
    Restored,
    Made,
}
