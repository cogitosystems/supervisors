namespace Cogito.Supervisor.Providers.Gcp.Tests;

// Google Cloud as the gcp provider sees it, in memory: a project's zones, types and VMs, its routers, OS Login and
// Secret Manager. Every change it makes is also kept in Events, in order, for tests of what comes before what.
internal sealed class FakeGcpCloud : IGcpCloud
{
    public const string Project = "cogito-test";

    public const string Number = "123456789012";

    public const string Account = "cogito-supervisor@cogito-test.iam.gserviceaccount.com";

    public const string User = "sa_103927364839273648392";

    public Dictionary<string, List<GcpZone>> Zones { get; } = new(StringComparer.Ordinal)
    {
        ["europe-west6"] = [new("europe-west6-a", true), new("europe-west6-b", true), new("europe-west6-c", true)],
        ["europe-west2"] = [new("europe-west2-a", true)],
    };

    public Dictionary<string, List<GcpType>> Types { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, MachineVm> Vms { get; } = new(StringComparer.Ordinal);

    // Zones refusing a creation for capacity, and zones refusing it otherwise (a quota), each with GCP's message.
    public HashSet<string> OutOfCapacity { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Refusing { get; } = new(StringComparer.Ordinal);

    // Zones in which a start is refused for capacity.
    public HashSet<string> StartRefused { get; } = new(StringComparer.Ordinal);

    public bool NetworkExists { get; set; } = true;

    public HashSet<string> Routers { get; } = new(StringComparer.Ordinal);

    public List<string> Events { get; } = [];

    public List<(VmRequest Request, string Zone)> Created { get; } = [];

    public List<string> CreationsTried { get; } = [];

    // Host keys the VMs publish, by name; a VM made is given FakeSsh's key for it.
    public Dictionary<string, string?> HostKeys { get; } = new(StringComparer.Ordinal);

    public List<(string PublicKey, TimeSpan Lifetime)> LoginKeys { get; } = [];

    public HashSet<string> Missing { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, IReadOnlyDictionary<string, string>> SecretLabels { get; } = new(StringComparer.Ordinal);

    public bool Tpm { get; set; } = true;

    public Func<string, string>? HostKeyOf { get; set; }

    // What a VM's serial port holds; and what reading it throws, as Google Cloud refusing it.
    public string SerialPort { get; set; } = string.Empty;

    public Exception? SerialPortFailure { get; set; }

    // The VMs whose serial port was read, in order, beside Events.
    public List<string> SerialPortsRead { get; } = [];

    public int TypeReads { get; private set; }

    // What ServiceAccountAsync throws: no credentials.
    public Exception? IdentityFailure { get; set; }

    public Task<string> ServiceAccountAsync(CancellationToken ct) =>
        this.IdentityFailure is { } failure ? Task.FromException<string>(failure) : Task.FromResult(Account);

    // Feature 0075: each region's quotas and the project's (none by default), and what reading a region's throws.
    public Dictionary<string, List<GcpQuota>> RegionQuotas { get; } = new(StringComparer.Ordinal);

    public List<GcpQuota> ProjectQuotas { get; } = [];

    public Exception? QuotaFailure { get; set; }

    public List<string> QuotasRead { get; } = [];

    public Task<IReadOnlyList<GcpQuota>> RegionQuotasAsync(string region, CancellationToken ct)
    {
        this.QuotasRead.Add(region);
        return this.QuotaFailure is { } failure
            ? Task.FromException<IReadOnlyList<GcpQuota>>(failure)
            : Task.FromResult<IReadOnlyList<GcpQuota>>([.. this.RegionQuotas.GetValueOrDefault(region) ?? []]);
    }

    public Task<IReadOnlyList<GcpQuota>> ProjectQuotasAsync(CancellationToken ct)
    {
        this.QuotasRead.Add("project");
        return Task.FromResult<IReadOnlyList<GcpQuota>>([.. this.ProjectQuotas]);
    }

    public Task<string> ProjectNumberAsync(CancellationToken ct) => Task.FromResult(Number);

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) => Task.FromResult(this.Zones.ContainsKey(region));

    public Task<IReadOnlyList<GcpZone>> ZonesAsync(string region, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GcpZone>>(this.Zones.GetValueOrDefault(region) ?? []);

    public Task<IReadOnlyList<GcpType>> TypesAsync(string region, CancellationToken ct)
    {
        this.TypeReads++;
        return Task.FromResult<IReadOnlyList<GcpType>>(this.Types.GetValueOrDefault(region) ?? []);
    }

    // The regions a VM was looked for in, in order.
    public List<string> Finds { get; } = [];

    public Task<MachineVm?> FindAsync(string region, string machine, CancellationToken ct)
    {
        this.Finds.Add(region);
        var inRegion = this.Vms.Values.Where(vm => vm.Region == region).ToList();
        return Task.FromResult(inRegion.FirstOrDefault(vm => vm.Machine == machine) ?? inRegion.FirstOrDefault(vm => vm.Name == $"machine-{machine}"));
    }

    public Task<bool> NetworkExistsAsync(CancellationToken ct) => Task.FromResult(this.NetworkExists);

    public Task<bool> EnsureNatAsync(string region, CancellationToken ct)
    {
        if (!this.Routers.Add($"cogito-{region}"))
        {
            return Task.FromResult(false);
        }

        this.Events.Add($"router cogito-{region}");
        return Task.FromResult(true);
    }

    public Task<MachineVm> CreateAsync(VmRequest request, string zone, CancellationToken ct)
    {
        this.CreationsTried.Add(zone);
        if (this.OutOfCapacity.Contains(zone))
        {
            throw new ZoneCapacityException(zone, $"The zone 'projects/{Project}/zones/{zone}' does not have enough resources available to fulfill the request.");
        }

        if (this.Refusing.TryGetValue(zone, out var refusal))
        {
            throw new WorkFailedException($"Compute Engine refused making machine-{request.Machine} in {zone}: {refusal}");
        }

        var vm = new MachineVm($"machine-{request.Machine}", zone, request.Machine, request.Type, request.Architecture, $"10.172.0.{this.Vms.Count + 2}", this.Tpm, VmState.Running);
        this.Vms[vm.Name] = vm;
        this.Created.Add((request, zone));
        this.Events.Add($"vm {vm.Name} in {zone}");
        this.HostKeys.TryAdd(vm.Name, this.HostKeyOf?.Invoke(vm.Name));
        return Task.FromResult(vm);
    }

    public Task StartAsync(MachineVm vm, CancellationToken ct)
    {
        if (this.StartRefused.Contains(vm.Zone))
        {
            throw new WorkFailedException($"Compute Engine refused starting {vm.Name} in {vm.Zone}: ZONE_RESOURCE_POOL_EXHAUSTED: The zone does not have enough resources available.");
        }

        this.Vms[vm.Name] = this.Vms[vm.Name] with { State = VmState.Running };
        this.Events.Add($"start {vm.Name}");
        return Task.CompletedTask;
    }

    public Task StopAsync(MachineVm vm, CancellationToken ct)
    {
        this.Vms[vm.Name] = this.Vms[vm.Name] with { State = VmState.Stopped };
        this.Events.Add($"stop {vm.Name}");
        return Task.CompletedTask;
    }

    public Task DeleteAsync(MachineVm vm, CancellationToken ct)
    {
        this.Vms.Remove(vm.Name);
        this.Events.Add($"delete {vm.Name}");
        return Task.CompletedTask;
    }

    public Task<string?> HostKeyAsync(MachineVm vm, CancellationToken ct) => Task.FromResult(this.HostKeys.GetValueOrDefault(vm.Name));

    public Task<string> SerialPortOutputAsync(MachineVm vm, CancellationToken ct)
    {
        this.SerialPortsRead.Add(vm.Name);
        return this.SerialPortFailure is { } failure ? Task.FromException<string>(failure) : Task.FromResult(this.SerialPort);
    }

    public Task<string> RegisterLoginKeyAsync(string publicKey, TimeSpan lifetime, CancellationToken ct)
    {
        this.LoginKeys.Add((publicKey, lifetime));
        return Task.FromResult(User);
    }

    // null: OS Login has made no POSIX account for it yet
    public string? LoginUser { get; set; } = User;

    public Task<string?> LoginUserAsync(CancellationToken ct) => Task.FromResult(this.LoginUser);

    public Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> permissions, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. permissions.Where(this.Missing.Contains)]);

    public Task<string?> ReadSecretAsync(string name, CancellationToken ct) => Task.FromResult(this.Secrets.GetValueOrDefault(name));

    public Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
    {
        this.Secrets[name] = value;
        this.SecretLabels[name] = labels;
        this.Events.Add($"secret {name}");
        return Task.CompletedTask;
    }

    public Task<bool> DeleteSecretAsync(string name, CancellationToken ct)
    {
        var deleted = this.Secrets.Remove(name);
        if (deleted)
        {
            this.Events.Add($"delete secret {name}");
        }

        return Task.FromResult(deleted);
    }

    // A machine's VM there already, as a test begins: labelled as the machine's unless label says otherwise (null: none).
    public MachineVm Add(string machine, string zone = "europe-west6-a", VmState state = VmState.Running, string? label = "", string type = "e2-standard-2")
    {
        var vm = new MachineVm($"machine-{machine}", zone, label == string.Empty ? machine : label, type, "x64", "10.172.0.9", true, state);
        this.Vms[vm.Name] = vm;
        this.HostKeys[vm.Name] = this.HostKeyOf?.Invoke(vm.Name);
        return vm;
    }
}
