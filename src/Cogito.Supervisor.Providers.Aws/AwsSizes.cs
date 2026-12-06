using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers.Aws;

// The instance types of a region (R3), read from AWS at most once a day per region: the catalogue is composed on every
// connect, and the types a region offers change rarely. A read that fails is not kept.
internal sealed class AwsSizes(IAwsCloud cloud, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<AwsType> Types)> read = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ProviderType>> GetAsync(string region, CancellationToken cancellationToken) =>
        [.. (await this.ReadAsync(region, cancellationToken)).Select(type => type.Type)];

    // The region's type of that name, with whether it has NitroTPM 2.0 and UEFI (R25); null: the region doesn't offer it.
    public async Task<AwsType?> TypeAsync(string region, string type, CancellationToken cancellationToken) =>
        (await this.ReadAsync(region, cancellationToken))
            .FirstOrDefault(offered => string.Equals(offered.Type.Type, type, StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<AwsType>> ReadAsync(string region, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(region);
        var now = time.GetUtcNow();
        if (this.read.TryGetValue(region, out var held) && now - held.At < Lifetime)
        {
            return held.Types;
        }

        var types = await cloud.TypesAsync(region, cancellationToken);
        this.read[region] = (now, types);
        return types;
    }
}
