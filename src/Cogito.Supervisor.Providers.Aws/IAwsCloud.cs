namespace Cogito.Supervisor.Providers.Aws;

// What the aws provider asks of AWS, in one account and scoped by its group's tag (ADR-0050): the seam it is tested at. A
// refusal by AWS (throttling, a 5xx, InsufficientInstanceCapacity, VcpuLimitExceeded, UnauthorizedOperation, a timeout)
// is thrown as a WorkFailedException carrying AWS's message, so that an action fails with it and the platform tries again
// later.
internal interface IAwsCloud
{
    // The task role is who STS says the caller is (R17, aws-identity).
    Task AuthenticateAsync(CancellationToken ct);

    // The account the credentials are in (ADR-0065), as STS says it: twelve digits.
    Task<string> AccountAsync(CancellationToken ct);

    // The instance types offered in the region whose architecture is x86_64 or arm64 and that support HVM and EBS, each
    // with whether it supports NitroTPM 2.0 and UEFI boot (R3, R25); none for a region AWS doesn't know or the account
    // hasn't enabled.
    Task<IReadOnlyList<AwsType>> TypesAsync(string region, CancellationToken ct);

    // Whether the region is one enabled for the account (R17, aws-regions).
    Task<bool> IsRegionAsync(string region, CancellationToken ct);

    // The machine's instance in the region, not terminated (feature 0061 R11): the one tagged cogito-group and
    // cogito-machine as the machine's, or else one named machine-<id> however it is tagged, for the provider to refuse;
    // null: none.
    Task<MachineInstance?> FindAsync(string region, string machine, CancellationToken ct);

    // The region's network, cogito-<group>-<region>, found by its tags and made or completed when missing (R6).
    Task<HarnessNetwork> EnsureNetworkAsync(string region, CancellationToken ct);

    // One instance, as R5 has it, tagged on its instance, volume and network interface.
    Task<MachineInstance> RunAsync(InstanceRequest request, CancellationToken ct);

    // Starts it, waiting out stopping first, and waits for running (R13).
    Task StartAsync(MachineInstance instance, CancellationToken ct);

    // Stops it and waits for stopped (R13).
    Task StopAsync(MachineInstance instance, CancellationToken ct);

    // EC2's reboot of it (R16).
    Task RebootAsync(MachineInstance instance, CancellationToken ct);

    // Terminates it and waits for terminated (R9, R15); one already gone is not an error.
    Task TerminateAsync(MachineInstance instance, CancellationToken ct);

    // Its console's output, the latest EC2 holds (#44): what the boot and cloud-init wrote, read when its agent is not
    // online, as nothing can be run on it; empty: none yet.
    Task<string> ConsoleOutputAsync(MachineInstance instance, CancellationToken ct);

    // Whether its SSM Agent is Online (R9), and, given since, has pinged SSM since then (R16, after a reboot).
    Task<bool> AgentOnlineAsync(MachineInstance instance, DateTimeOffset? since, CancellationToken ct);

    // Runs commands on it through SSM Run Command (AWS-RunShellScript), as root, waiting for a final status or its time to
    // run out (R7). Whatever is sent is kept in the account's command history: never a secret.
    Task<RunResult> SendAsync(MachineInstance instance, string commands, TimeSpan timeout, CancellationToken ct);

    // Of the probes given, those the task role's policies deny it (iam:SimulatePrincipalPolicy, each on its resource and in
    // its context).
    Task<IReadOnlyList<PermissionProbe>> DeniedAsync(IReadOnlyList<PermissionProbe> probes, CancellationToken ct);

    // Quotas (feature 0075, aws-quota)

    // The value of EC2's quota of that code in the region, from Service Quotas, or AWS's default where the account has no
    // value of its own; null: Service Quotas holds neither.
    Task<double?> QuotaAsync(string region, string code, CancellationToken ct);

    // The region's pending and running instances that aren't spot, of every owner: each one's type, and its vCPUs as
    // DescribeInstances gives them.
    Task<IReadOnlyList<RunningInstance>> RunningAsync(string region, CancellationToken ct);

    // Images (R25)

    // Debian 13's AMI for the architecture (amd64 or arm64) in the region, from Debian's public parameter, and whether it
    // is registered with TpmSupport v2.0.
    Task<SourceImage> DebianImageAsync(string region, string arch, CancellationToken ct);

    // The group's image of that name in the region, any state but deregistered; null: none.
    Task<GroupImage?> FindImageAsync(string region, string name, CancellationToken ct);

    // Every image of the group in the region, copies included.
    Task<IReadOnlyList<GroupImage>> GroupImagesAsync(string region, CancellationToken ct);

    // A copy of the source, named so and tagged with the group and the source; one of that name already made (by another
    // supervisor of the group) is found.
    Task<GroupImage> CopyImageAsync(string region, SourceImage source, string name, CancellationToken ct);

    // An image registered from the copy's root snapshot with UEFI, TpmSupport v2.0 and ENA, named so and tagged with the
    // group and the source; one of that name already made is found.
    Task<GroupImage> RegisterTpmImageAsync(string region, GroupImage copy, SourceImage source, string name, CancellationToken ct);

    Task<ImageState> ImageStateAsync(string region, string imageId, CancellationToken ct);

    // Whether an instance in the region not terminated was run from the image.
    Task<bool> ImageInUseAsync(string region, string imageId, CancellationToken ct);

    // Deregisters the image, and deletes its snapshot when told to.
    Task DeregisterImageAsync(GroupImage image, bool deleteSnapshot, CancellationToken ct);

    // Harness keys, in the store's region (R14)

    Task<SecretState> SecretAsync(string name, CancellationToken ct);

    // Creates the secret with its value and tags, and no resource policy.
    Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> tags, CancellationToken ct);

    Task<string> ReadSecretAsync(string name, CancellationToken ct);

    Task RestoreSecretAsync(string name, CancellationToken ct);

    // Schedules its deletion with 30 days' recovery; false: there was none.
    Task<bool> DeleteSecretAsync(string name, CancellationToken ct);
}

// An instance type a region offers, with whether it supports NitroTPM 2.0 and UEFI boot (R3, R25).
internal sealed record AwsType(ProviderType Type, bool NitroTpm2, bool Uefi)
{
    // A type an instance of which has a TPM: NitroTPM 2.0 needs UEFI boot (ADR-0058).
    public bool Tpm => this.NitroTpm2 && this.Uefi;
}

// A machine's instance (feature 0061 R11), by its id: its region, its tags Name, cogito-group and cogito-machine (null:
// none), its type, its architecture (x64 or arm64), the image it was run from, and its state.
internal sealed record MachineInstance(
    string Id, string Region, string? Name, string? Group, string? Machine, string Type, string Architecture, string ImageId, InstanceState State);

internal enum InstanceState
{
    Pending,
    Running,
    Stopping,
    Stopped,
    ShuttingDown,
    Other,
}

// An instance to run (R5): its machine, region, type, architecture (x64 or arm64), image, user data and network.
internal sealed record InstanceRequest(string Machine, string Region, string Type, string Architecture, string ImageId, string UserData, HarnessNetwork Network);

// A region's network (R6): the subnet and security group an instance is run in, and whether any of it was made now.
internal sealed record HarnessNetwork(string SubnetId, string SecurityGroupId, bool Made = false);

// Debian's AMI for an architecture in a region (amd64 or arm64), and whether it is registered with TpmSupport v2.0.
internal sealed record SourceImage(string ImageId, string Arch, bool TpmSupport);

// One of the group's images in a region: its id, name, the Debian AMI it was made from, its root snapshot, and its state.
internal sealed record GroupImage(string Region, string ImageId, string Name, string SourceImageId, string? SnapshotId, ImageState State)
{
    // What a copy's name ends with: the copy a TPM image is registered from, deregistered once it is.
    public const string CopySuffix = "-copy";

    public bool IsCopy => this.Name.EndsWith(CopySuffix, StringComparison.Ordinal);
}

internal enum ImageState
{
    Pending,
    Available,
    Failed,
}

// A secret, by its name (R14).
internal enum SecretState
{
    Missing,
    Present,
    ScheduledForDeletion,
}

// What a command did: its exit code, what it wrote (both streams), whether it ran out of its time, and whether some of its
// output was left out (ADR-0094).
internal sealed record RunResult(int ExitCode, string Output, bool TimedOut, bool Cut = false);

// An action the role must be allowed, on an example of the resource the policy scopes it to: an ARN in which the cloud
// puts {partition}, {account}, {region} (the supervisor's own) and {group}, or * for an action no resource scopes. It is
// asked with the group's tags on the request and the resource when Tagged, as the provider acts on what it made, and with
// the resource's owner when given, as for Debian's image, which carries no tag of the group's.
internal sealed record PermissionProbe(string Action, string Resource, bool Tagged = true, string? Owner = null);

// An instance counted against its group's quota (feature 0075 R1): its type, and its vCPUs as DescribeInstances gives
// them.
internal sealed record RunningInstance(string Type, int Vcpu);
