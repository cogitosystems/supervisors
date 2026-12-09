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

    public Dictionary<string, HarnessVm> Vms { get; } = new(StringComparer.Ordinal);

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

    public int TypeReads { get; private set; }

    public Task<string> ServiceAccountAsync(CancellationToken ct) => Task.FromResult(Account);

    public Task<string> ProjectNumberAsync(CancellationToken ct) => Task.FromResult(Number);

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) => Task.FromResult(this.Zones.ContainsKey(region));

    public Task<IReadOnlyList<GcpZone>> ZonesAsync(string region, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GcpZone>>(this.Zones.GetValueOrDefault(region) ?? []);

    public Task<IReadOnlyList<GcpType>> TypesAsync(string region, CancellationToken ct)
    {
        this.TypeReads++;
        return Task.FromResult<IReadOnlyList<GcpType>>(this.Types.GetValueOrDefault(region) ?? []);
    }

    public Task<HarnessVm?> FindAsync(string region, string harness, CancellationToken ct)
    {
        var inRegion = this.Vms.Values.Where(vm => vm.Region == region).ToList();
        return Task.FromResult(inRegion.FirstOrDefault(vm => vm.Harness == harness) ?? inRegion.FirstOrDefault(vm => vm.Name == $"harness-{harness}"));
    }

    public Task<IReadOnlyList<HarnessVm>> ListAsync(IReadOnlyList<string> regions, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HarnessVm>>([.. this.Vms.Values.Where(vm => vm.Harness is not null && regions.Contains(vm.Region))]);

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

    public Task<HarnessVm> CreateAsync(VmRequest request, string zone, CancellationToken ct)
    {
        this.CreationsTried.Add(zone);
        if (this.OutOfCapacity.Contains(zone))
        {
            throw new ZoneCapacityException(zone, $"The zone 'projects/{Project}/zones/{zone}' does not have enough resources available to fulfill the request.");
        }

        if (this.Refusing.TryGetValue(zone, out var refusal))
        {
            throw new WorkFailedException($"Compute Engine refused making harness-{request.Harness} in {zone}: {refusal}");
        }

        var vm = new HarnessVm($"harness-{request.Harness}", zone, request.Harness, request.Type, request.Architecture, $"10.172.0.{this.Vms.Count + 2}", this.Tpm, VmState.Running);
        this.Vms[vm.Name] = vm;
        this.Created.Add((request, zone));
        this.Events.Add($"vm {vm.Name} in {zone}");
        this.HostKeys.TryAdd(vm.Name, this.HostKeyOf?.Invoke(vm.Name));
        return Task.FromResult(vm);
    }

    public Task StartAsync(HarnessVm vm, CancellationToken ct)
    {
        if (this.StartRefused.Contains(vm.Zone))
        {
            throw new WorkFailedException($"Compute Engine refused starting {vm.Name} in {vm.Zone}: ZONE_RESOURCE_POOL_EXHAUSTED: The zone does not have enough resources available.");
        }

        this.Vms[vm.Name] = this.Vms[vm.Name] with { State = VmState.Running };
        this.Events.Add($"start {vm.Name}");
        return Task.CompletedTask;
    }

    public Task StopAsync(HarnessVm vm, CancellationToken ct)
    {
        this.Vms[vm.Name] = this.Vms[vm.Name] with { State = VmState.Stopped };
        this.Events.Add($"stop {vm.Name}");
        return Task.CompletedTask;
    }

    public Task DeleteAsync(HarnessVm vm, CancellationToken ct)
    {
        this.Vms.Remove(vm.Name);
        this.Events.Add($"delete {vm.Name}");
        return Task.CompletedTask;
    }

    public Task<string?> HostKeyAsync(HarnessVm vm, CancellationToken ct) => Task.FromResult(this.HostKeys.GetValueOrDefault(vm.Name));

    public Task<string> RegisterLoginKeyAsync(string publicKey, TimeSpan lifetime, CancellationToken ct)
    {
        this.LoginKeys.Add((publicKey, lifetime));
        return Task.FromResult(User);
    }

    public Task<string> LoginUserAsync(CancellationToken ct) => Task.FromResult(User);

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

    // A VM there already, as a test begins.
    public HarnessVm Add(string harness, string zone = "europe-west6-a", VmState state = VmState.Running, string? label = "", string type = "e2-standard-2")
    {
        var vm = new HarnessVm($"harness-{harness}", zone, label == string.Empty ? harness : label, type, "x64", "10.172.0.9", true, state);
        this.Vms[vm.Name] = vm;
        this.HostKeys[vm.Name] = this.HostKeyOf?.Invoke(vm.Name);
        return vm;
    }
}
