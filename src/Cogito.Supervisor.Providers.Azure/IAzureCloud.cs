namespace Cogito.Supervisor.Providers.Azure;

// What the azure provider asks of Azure, in the one resource group it is given (ADR-0031): the seam it is tested at. A
// refusal by Azure (a 403, 429 or 5xx, a quota or capacity refusal) is thrown as a WorkFailedException carrying Azure's
// message, so that an action fails with it and the platform tries again later.
internal interface IAzureCloud
{
    // The workload identity is issued a management token (R13, azure-identity).
    Task AuthenticateAsync(CancellationToken ct);

    // The VM sizes the subscription may use in the region (R3, Resource SKUs), each with whether it allows Trusted Launch
    // (feature 0010 R23); none for a region Azure doesn't know.
    Task<IReadOnlyList<AzureSize>> SizesAsync(string region, CancellationToken ct);

    Task<bool> IsRegionAsync(string region, CancellationToken ct);

    // Of the resource provider namespaces given, those the subscription isn't registered for (azure-providers): a VM or
    // a network can't be made until it is.
    Task<IReadOnlyList<string>> UnregisteredProvidersAsync(IReadOnlyList<string> namespaces, CancellationToken ct);

    // The subscription's vCPU quotas in the region, with what is used of each (azure-quota).
    Task<IReadOnlyList<AzureQuota>> QuotasAsync(string region, CancellationToken ct);

    // The VM of that name in the group, with its tag and power; null: none.
    Task<MachineVm?> FindAsync(string name, CancellationToken ct);

    // The region's network, cogito-<region>, made when there is none (ADR-0032).
    Task EnsureNetworkAsync(string region, CancellationToken ct);

    // The VM, made in one request with its address, NIC and disk, each deleted with it (R5); from Debian 13, with Trusted
    // Launch when the request asks for it (feature 0010 R23, ADR-0057, ADR-0058).
    Task<MachineVm> CreateAsync(VmRequest request, CancellationToken ct);

    Task StartAsync(string name, CancellationToken ct);

    Task DeallocateAsync(string name, CancellationToken ct);

    // The VM's restart operation, a graceful restart of its operating system, ended when the VM runs again (feature 0029,
    // ADR-0044): a machine's reboot.
    Task RestartAsync(string name, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct);

    // Its VM agent reports ready.
    Task<bool> AgentReadyAsync(string name, CancellationToken ct);

    // The end of its serial console's log, from boot diagnostics (#44): what the boot and cloud-init wrote, read when its
    // agent is never ready, as nothing can be run on it; empty: none yet.
    Task<string> SerialLogAsync(string name, CancellationToken ct);

    // Runs a script on the VM through managed Run Command, as root, synchronously, and deletes the run command after it:
    // its parameters are the script's environment, its protected parameters too, and never returned by a read. runCommand
    // names the run command, which each call replaces and deletes: ArmAzureCloud.RunCommandName for work, and
    // ArmAzureCloud.LogsRunCommandName for a read of logs, so that a read never touches a run still going (ADR-0096).
    Task<RunResult> RunAsync(
        string name,
        string runCommand,
        string script,
        IReadOnlyDictionary<string, string> parameters,
        IReadOnlyDictionary<string, string> protectedParameters,
        TimeSpan timeout,
        CancellationToken ct);

    // Of the actions given, those the identity's permissions on the group don't include.
    Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> actions, CancellationToken ct);

    // The resource id of the Key Vault of that name in the subscription, as the identity can read it (feature 0031 R5,
    // ADR-0047); null: there is none it can read.
    Task<string?> FindVaultAsync(string name, CancellationToken ct);

    // Key Vault Secrets User on the vault's secret taken from every principal; none there, or no secret, is not an error
    // (feature 0031 R10). Nothing is granted since ADR-0056; this takes what #31 granted the VMs it made.
    Task RevokeSecretAsync(string vault, string secret, CancellationToken ct);

    // Of the actions and data actions given, those the identity's permissions on the vault don't include (R11).
    Task<IReadOnlyList<string>> MissingVaultPermissionsAsync(string vault, IReadOnlyList<string> actions, IReadOnlyList<string> dataActions, CancellationToken ct);
}

// A machine's VM in the group, by its name: its cogito-machine tag (null: none), region, size, architecture (x64 or arm64) and power.
internal sealed record MachineVm(string Name, string? MachineTag, string Region, string Size, string Architecture, VmPower Power);

// A VM size a region offers, and whether it may be made with Trusted Launch (its SKU doesn't say TrustedLaunchDisabled).
internal sealed record AzureSize(ProviderType Type, bool TrustedLaunch, string? Family = null);

// A vCPU quota of the subscription in a region, by Azure's name: cores, the region's total, or a family's, such as
// standardBasv2Family.
internal sealed record AzureQuota(string Name, long Used, long Limit);

internal enum VmPower
{
    Running,
    Starting,
    Stopped,
    Deallocated,
    Other,
}

// A VM to make: its name, its machine (32 hexadecimal digits, ADR-0075), region, size, architecture (x64 or arm64), user data, and
// whether it has Trusted Launch, a vTPM and Secure Boot (ADR-0058). It is given no identity (ADR-0056).
internal sealed record VmRequest(string Name, string Machine, string Region, string Size, string Architecture, string UserData, bool TrustedLaunch = true);

// What a run command's script did: its exit code, what it wrote (both streams), and whether it ran out of its time.
internal sealed record RunResult(int ExitCode, string Output, bool TimedOut, bool Cut = false);
