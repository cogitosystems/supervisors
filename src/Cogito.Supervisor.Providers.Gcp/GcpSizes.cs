using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers.Gcp;

// The machine types of a region (R3), read from Compute Engine at most once a day per region: the catalogue is composed
// on every connect, and the types a region offers change rarely. A read that fails is not kept.
internal sealed class GcpSizes(IGcpCloud cloud, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<GcpType> Types)> read = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ProviderType>> GetAsync(string region, CancellationToken cancellationToken) =>
        [.. (await this.ReadAsync(region, cancellationToken)).Select(type => type.Type)];

    // The region's type of that name, with the zones offering it; null: no zone of the region offers it.
    public async Task<GcpType?> TypeAsync(string region, string type, CancellationToken cancellationToken) =>
        (await this.ReadAsync(region, cancellationToken))
            .FirstOrDefault(offered => string.Equals(offered.Type.Type, type, StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<GcpType>> ReadAsync(string region, CancellationToken cancellationToken)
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
