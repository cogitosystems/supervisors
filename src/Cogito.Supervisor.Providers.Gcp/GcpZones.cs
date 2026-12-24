using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp;

// Where a machine's VM is made at its provision (R5, ADR-0072; feature 0061 R12): in its environment's region alone, in
// the first of the region's UP zones offering its type, in name order, trying the next on a capacity refusal. Any other
// refusal fails at once; when every zone refuses, the work fails naming each zone and its refusal. No zone of another
// region is ever tried.
internal sealed class GcpZones(IGcpCloud cloud, ILogger logger)
{
    // A zone's region: its name but the last part.
    public static string RegionOf(string zone)
    {
        ArgumentException.ThrowIfNullOrEmpty(zone);
        var dash = zone.LastIndexOf('-');
        return dash > 0 ? zone[..dash] : zone;
    }

    public async Task<MachineVm> CreateAsync(IMachineWorkReporter work, VmRequest request, GcpType type, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(type);

        var up = (await cloud.ZonesAsync(request.Region, cancellationToken)).Where(zone => zone.Up).Select(zone => zone.Name).ToHashSet(StringComparer.Ordinal);
        var zones = type.Zones
            .Where(zone => up.Contains(zone) && RegionOf(zone) == request.Region)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (zones.Count == 0)
        {
            throw new WorkFailedException($"No zone of {request.Region} that is up offers {request.Type}: nothing was made.");
        }

        var refusals = new List<string>();
        for (var at = 0; at < zones.Count; at++)
        {
            var zone = zones[at];
            try
            {
                return await Steps.CloudAsync(
                    "gcp make", $"{GcpProvider.NameOf(request.Machine)} {request.Type} {zone}", () => cloud.CreateAsync(request, zone, cancellationToken));
            }
            catch (ZoneCapacityException refused)
            {
                refusals.Add($"{zone}: {refused.Message}");
                logger.LogInformation(
                    "{Zone} has no capacity for {Type} ({Message}){Next}.",
                    zone,
                    request.Type,
                    refused.Message,
                    at == zones.Count - 1 ? ": no zone of the region is left" : ", trying " + zones[at + 1]);
                if (at < zones.Count - 1)
                {
                    // feature 0073 R4: the zone tried next, for people watching the provision
                    await work.ReportAsync(MachinePhases.Provisioning, $"{zone} has no capacity for {request.Type}; trying {zones[at + 1]}.", cancellationToken);
                }
            }
        }

        throw new WorkFailedException(
            $"No zone of {request.Region} has capacity for {request.Type} now, and no other region is tried (ADR-0072): {string.Join("; ", refusals)}. The platform tries again later.");
    }
}
