namespace Cogito.Supervisor.Providers.Gcp;

// What the gcp provider asks of Google Cloud, in the group's project (ADR-0069): the seam it is tested at. A refusal by
// GCP (a quota, 429, a 5xx, a permission, a timeout) is thrown as a WorkFailedException carrying GCP's message, so that an
// action fails with it and the platform tries again later; a creation refused for a zone's capacity is thrown as a
// ZoneCapacityException, for GcpZones to try the next zone (ADR-0072).
internal interface IGcpCloud
{
    // The service account the metadata server names: who the supervisor is (R17, gcp-identity).
    Task<string> ServiceAccountAsync(CancellationToken ct);

    // The project's number, as Resource Manager says it (R17, R19).
    Task<string> ProjectNumberAsync(CancellationToken ct);

    // Whether the region is one of Compute Engine's (R17, gcp-regions).
    Task<bool> IsRegionAsync(string region, CancellationToken ct);

    // The region's zones, with whether each is UP; none for a region Compute Engine doesn't know.
    Task<IReadOnlyList<GcpZone>> ZonesAsync(string region, CancellationToken ct);

    // R3: the machine types offered in the region's UP zones, not deprecated, each with the zones offering it, in name
    // order; none for a region Compute Engine doesn't know.
    Task<IReadOnlyList<GcpType>> TypesAsync(string region, CancellationToken ct);

    // R4, feature 0061 R12: the machine's VM in the region's zones: the one labelled cogito-machine=<machine>, or else one
    // named machine-<machine> however it is labelled, for the provider to refuse; null: none. Its zone is never stored
    // (ADR-0072).
    Task<MachineVm?> FindAsync(string region, string machine, CancellationToken ct);

    // R6: whether the VPC cogito, the template's, is there.
    Task<bool> NetworkExistsAsync(CancellationToken ct);

    // R6: the region's router and NAT, cogito-<region>, made when missing, never deleted; true: made now.
    Task<bool> EnsureNatAsync(string region, CancellationToken ct);

    // R5: one VM, as R5 has it, in the zone, waiting until it is made.
    // ZoneCapacityException: the zone has no capacity for the type now.
    Task<MachineVm> CreateAsync(VmRequest request, string zone, CancellationToken ct);

    // R13: starts it in its zone and waits for RUNNING; a start refused for capacity fails (WorkFailedException).
    Task StartAsync(MachineVm vm, CancellationToken ct);

    // R13: stops it and waits for TERMINATED.
    Task StopAsync(MachineVm vm, CancellationToken ct);

    // R9, R15: deletes it and its disk, waiting until it is gone; one already gone is not an error.
    Task DeleteAsync(MachineVm vm, CancellationToken ct);

    // R7: its Ed25519 host key as its guest attributes publish it (hostkeys/ssh-ed25519): the key's base64, with or without
    // its type before it; null: none published yet.
    Task<string?> HostKeyAsync(MachineVm vm, CancellationToken ct);

    // The end of its first serial port's output (#44): what the boot and its startup script wrote, read when it can't be
    // logged in to, as nothing can be run on it; empty: none yet.
    Task<string> SerialPortOutputAsync(MachineVm vm, CancellationToken ct);

    // R10: registers the public key (OpenSSH's one line) to the service account's login profile for its lifetime, and
    // answers its POSIX user name.
    Task<string> RegisterLoginKeyAsync(string publicKey, TimeSpan lifetime, CancellationToken ct);

    // R17, gcp-oslogin: the service account's POSIX user name from its login profile, changing nothing; null: the profile
    // holds none yet, as OS Login makes it at the first key registered (#67).
    Task<string?> LoginUserAsync(CancellationToken ct);

    // Feature 0075 R4, gcp-quota: the region's quotas (regions.get), each by its metric, with its usage and limit; none for
    // a region Compute Engine doesn't know.
    Task<IReadOnlyList<GcpQuota>> RegionQuotasAsync(string region, CancellationToken ct);

    // Feature 0075 R4, gcp-quota: the project's quotas (projects.get), CPUS_ALL_REGIONS among them.
    Task<IReadOnlyList<GcpQuota>> ProjectQuotasAsync(CancellationToken ct);

    // R17, gcp-permissions: of the permissions, those the service account lacks on the project.
    Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> permissions, CancellationToken ct);

    // Harness keys (R14), in the project

    // The secret's latest value; null: no secret, or none it can read.
    Task<string?> ReadSecretAsync(string name, CancellationToken ct);

    // Makes the secret, labelled so, with its value; one already there is given the value as a new version.
    Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> labels, CancellationToken ct);

    // Deletes it; false: there was none.
    Task<bool> DeleteSecretAsync(string name, CancellationToken ct);
}

// A zone of a region, and whether it is UP.
internal sealed record GcpZone(string Name, bool Up);

// A machine type a region offers, and the zones offering it, in name order (R3).
internal sealed record GcpType(ProviderType Type, IReadOnlyList<string> Zones);

// A machine's VM (feature 0061, ADR-0075), by its name and zone: its label cogito-machine (null: none), its machine type,
// architecture (x64 or arm64), internal address, whether it was made with a vTPM, and its state.
internal sealed record MachineVm(string Name, string Zone, string? Machine, string Type, string Architecture, string? InternalAddress, bool Tpm, VmState State)
{
    // Its region: its zone's name but the last part (europe-west6-a is in europe-west6).
    public string Region => GcpZones.RegionOf(this.Zone);
}

internal enum VmState
{
    Provisioning,
    Running,
    Stopping,
    Stopped,
    Other,
}

// A VM to make (R5): its machine (32 hexadecimal digits, ADR-0075), region, type, architecture (x64 or arm64) and startup
// script, the bootstrap (ADR-0089). It is given no service account (ADR-0056).
internal sealed record VmRequest(string Machine, string Region, string Type, string Architecture, string Startup);

// A creation a zone refused for its capacity (ZONE_RESOURCE_POOL_EXHAUSTED, ADR-0072), with GCP's message.
internal sealed class ZoneCapacityException(string zone, string message) : Exception(message)
{
    public string Zone => zone;
}

// A quota of Compute Engine's, by its metric (CPUS, N2_CPUS, CPUS_ALL_REGIONS, …), with its usage and limit (feature 0075).
internal sealed record GcpQuota(string Metric, double Usage, double Limit);
