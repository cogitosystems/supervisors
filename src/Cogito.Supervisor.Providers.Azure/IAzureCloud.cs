namespace Cogito.Supervisor.Providers.Azure;

// What the azure provider asks of Azure, in the one resource group it is given (ADR-0031): the seam it is tested at. A
// refusal by Azure (a 403, 429 or 5xx, a quota or capacity refusal) is thrown as a WorkFailedException carrying Azure's
// message, so that an action fails with it and the platform tries again later.
internal interface IAzureCloud
{
    // The workload identity is issued a management token (R13, azure-identity).
    Task AuthenticateAsync(CancellationToken ct);

    // The VM sizes the subscription may use in the region (R3, Resource SKUs); none for a region Azure doesn't know.
    Task<IReadOnlyList<ProviderType>> SizesAsync(string region, CancellationToken ct);

    Task<bool> IsRegionAsync(string region, CancellationToken ct);

    // The VM of that name in the group, with its tag and power; null: none.
    Task<HarnessVm?> FindAsync(string name, CancellationToken ct);

    // Every VM in the group that carries a harness tag, with its power (feature 0029, ADR-0043): the provider's machines.
    Task<IReadOnlyList<HarnessVm>> ListAsync(CancellationToken ct);

    // The region's network, cogito-<region>, made when there is none (ADR-0032).
    Task EnsureNetworkAsync(string region, CancellationToken ct);

    // The VM, made in one request with its address, NIC and disk, each deleted with it (R5).
    Task<HarnessVm> CreateAsync(VmRequest request, CancellationToken ct);

    Task StartAsync(string name, CancellationToken ct);

    Task DeallocateAsync(string name, CancellationToken ct);

    // The VM's restart operation, a graceful restart of its operating system, ended when the VM runs again (feature 0029,
    // ADR-0044): a machine's reboot.
    Task RestartAsync(string name, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct);

    // Its VM agent reports ready.
    Task<bool> AgentReadyAsync(string name, CancellationToken ct);

    // Runs a script on the VM through managed Run Command, as root, synchronously, and deletes the run command after it:
    // its parameters are the script's environment, its protected parameters too, and never returned by a read.
    Task<RunResult> RunAsync(
        string name,
        string script,
        IReadOnlyDictionary<string, string> parameters,
        IReadOnlyDictionary<string, string> protectedParameters,
        TimeSpan timeout,
        CancellationToken ct);

    // Of the actions given, those the identity's permissions on the group don't include.
    Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> actions, CancellationToken ct);
}

// A VM in the group, by its name: its cogito-harness tag (null: none), region, size, architecture (x64 or arm64) and power.
internal sealed record HarnessVm(string Name, string? HarnessTag, string Region, string Size, string Architecture, VmPower Power);

internal enum VmPower
{
    Running,
    Starting,
    Stopped,
    Deallocated,
    Other,
}

// A VM to make: its name, its harness (32 hexadecimal digits), region, size, architecture (x64 or arm64) and user data.
internal sealed record VmRequest(string Name, string Harness, string Region, string Size, string Architecture, string UserData);

// What a run command's script did: its exit code, what it wrote (both streams), and whether it ran out of its time.
internal sealed record RunResult(int ExitCode, string Output, bool TimedOut);
