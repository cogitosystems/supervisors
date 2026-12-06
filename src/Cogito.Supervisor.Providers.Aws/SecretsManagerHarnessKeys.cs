using System.Security.Cryptography;

namespace Cogito.Supervisor.Providers.Aws;

// The store keys of harnesses whose owners chose their supervisor's custody (R14, ADR-0047 step 1, ADR-0053): each the
// secret harness-<id> in the store's region, made by the supervisor with no resource policy, read by it alone, and
// sealed to the harness's instance at each install (ADR-0056). No instance's role may read it.
internal sealed class SecretsManagerHarnessKeys(IAwsCloud cloud, AwsOptions options, string region)
{
    // How many random bytes a key is (cogito2 ADR-0544): base64, as Setup's --store-key-sealed opens to (ADR-0056).
    public const int KeyBytes = 32;

    // The region the keys are kept in: the store's.
    public string Region => region;

    // The secret a harness's key is (harness: 32 hexadecimal digits).
    public static string NameOf(string harness) => $"harness-{harness}";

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

    // The harness's key's value, for one install, to be sealed and forgotten; never logged.
    public async Task<string> ReadAsync(string harness, CancellationToken cancellationToken)
    {
        if (await cloud.SecretAsync(NameOf(harness), cancellationToken) != SecretState.Present)
        {
            throw new WorkFailedException($"Harness {harness}'s store key, {NameOf(harness)}, is not in Secrets Manager in {region}: the next deploy makes it again.");
        }

        return await cloud.ReadSecretAsync(NameOf(harness), cancellationToken);
    }

    // The harness's key scheduled for deletion, with 30 days' recovery; false: there was none.
    public Task<bool> DeleteAsync(string harness, CancellationToken cancellationToken) => cloud.DeleteSecretAsync(NameOf(harness), cancellationToken);
}

// What EnsureAsync found.
internal enum HarnessKey
{
    Kept,
    Restored,
    Made,
}
