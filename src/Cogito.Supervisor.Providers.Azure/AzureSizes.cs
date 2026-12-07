using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers.Azure;

// The VM sizes of a region (R3), read from Azure at most once a day per region (smaller choice 8): the catalogue is
// composed on every connect, and Resource SKUs is a large, slow answer that changes rarely. A read that fails is not kept.
internal sealed class AzureSizes(IAzureCloud cloud, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<AzureSize> Sizes)> read = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<ProviderType>> GetAsync(string region, CancellationToken cancellationToken) =>
        [.. (await this.ReadAsync(region, cancellationToken)).Select(size => size.Type)];

    // feature 0010 R23: whether the region's size may be made with Trusted Launch, and so a vTPM; one Azure doesn't list
    // may not.
    public async Task<bool> TrustedLaunchAsync(string region, string size, CancellationToken cancellationToken) =>
        (await this.ReadAsync(region, cancellationToken))
            .FirstOrDefault(offered => string.Equals(offered.Type.Type, size, StringComparison.OrdinalIgnoreCase))?.TrustedLaunch ?? false;

    // azure-quota: the offered size of that name, with its family; null: the region doesn't offer it.
    public async Task<AzureSize?> FindAsync(string region, string size, CancellationToken cancellationToken) =>
        (await this.ReadAsync(region, cancellationToken))
            .FirstOrDefault(offered => string.Equals(offered.Type.Type, size, StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<AzureSize>> ReadAsync(string region, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(region);
        var now = time.GetUtcNow();
        if (this.read.TryGetValue(region, out var held) && now - held.At < Lifetime)
        {
            return held.Sizes;
        }

        var sizes = await cloud.SizesAsync(region, cancellationToken);
        this.read[region] = (now, sizes);
        return sizes;
    }
}
