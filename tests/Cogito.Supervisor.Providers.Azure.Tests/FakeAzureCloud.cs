using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// A run command as the fake recorded it: the VM, the script, its parameters and protected parameters, and its timeout.
internal sealed record RunCall(
    string Name, string Script, IReadOnlyDictionary<string, string> Parameters, IReadOnlyDictionary<string, string> ProtectedParameters, TimeSpan Timeout,
    string RunCommand = ArmAzureCloud.RunCommandName);

// Azure, as the provider sees it through IAzureCloud: a resource group's VMs, one per machine (feature 0061), and its
// networks, their power, the run commands run on them (recorded with their parameters, answered by Runner), the sizes of
// each region, and what the identity may do. Every call is recorded by name, in order.
internal sealed class FakeAzureCloud : IAzureCloud
{
    public ConcurrentDictionary<string, MachineVm> Vms { get; } = new();

    public ConcurrentDictionary<string, IReadOnlyList<ProviderType>> Sizes { get; } = new();

    // The sizes whose SKUs say TrustedLaunchDisabled (feature 0010 R23); every other may have Trusted Launch.
    public HashSet<string> NoTrustedLaunch { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Networks { get; } = [];

    public HashSet<string> Regions { get; } = ["westeurope", "northeurope"];

    public List<string> Calls { get; } = [];

    public List<RunCall> Runs { get; } = [];

    public List<VmRequest> Created { get; } = [];

    // The VMs restarted, in order.
    public List<string> Restarted { get; } = [];

    public List<string> NetworksMade { get; } = [];

    public ConcurrentDictionary<string, int> SizesAsked { get; } = new();

    public List<string> Missing { get; } = [];

    // The resource provider namespaces the subscription isn't registered for.
    public List<string> Unregistered { get; } = [];

    // What UnregisteredProvidersAsync throws: Azure refused to read them.
    public Exception? ProvidersFailure { get; set; }

    // Each size's family, by its type; none: Azure names no family.
    public Dictionary<string, string> Families { get; } = [];

    // The vCPU quotas of each region, by the region; none: no quota is reported, and none is held to.
    public Dictionary<string, List<AzureQuota>> Quotas { get; } = [];

    // How a run command answers; by default, it succeeds and says nothing.
    public Func<RunCall, RunResult> Runner { get; set; } = _ => new RunResult(0, string.Empty, false);

    // What CreateAsync throws, as Azure refusing the VM.
    public Exception? CreateFailure { get; set; }

    // Whether a refused VM was begun first, and is left in the group (an allocation that failed).
    public bool CreateBegun { get; set; }

    // What AuthenticateAsync throws: no token.
    public Exception? AuthenticationFailure { get; set; }

    // What MissingPermissionsAsync throws: the group isn't there.
    public Exception? GroupFailure { get; set; }

    // Whether a VM's agent reports ready.
    public bool AgentReady { get; set; } = true;

    // Whether a VM's agent reports ready once it has been restarted; null: as before.
    public bool? AgentReadyAfterRestart { get; set; }

    // The end of a VM's serial log; and what reading it throws, as Azure refusing it.
    public string SerialLog { get; set; } = string.Empty;

    public Exception? SerialLogFailure { get; set; }

    // A call that never answers, by name, to test a check's limit.
    public string? Hang { get; set; }

    // The vault's resource id, as FindVaultAsync finds it by FakeHarnessKeys's name; null: not found (feature 0031).
    public string? VaultId { get; set; } = FakeHarnessKeys.VaultId;

    // The vault names FindVaultAsync was asked for.
    public List<string> VaultsFound { get; } = [];

    // Who holds Key Vault Secrets User on each of the vault's secrets, by the secret's name: grants #31 made, which a
    // removal takes (feature 0010 R23).
    public ConcurrentDictionary<string, HashSet<Guid>> Grants { get; } = new();

    // Of the vault's actions and data actions, those the identity lacks.
    public List<string> VaultMissing { get; } = [];

    public Task AuthenticateAsync(CancellationToken ct) => this.Call(nameof(this.AuthenticateAsync), ct, () => this.AuthenticationFailure is { } failure ? throw failure : 0);

    public Task<IReadOnlyList<AzureSize>> SizesAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.SizesAsync), ct, () =>
        {
            this.SizesAsked.AddOrUpdate(region, 1, (_, asked) => asked + 1);
            return (IReadOnlyList<AzureSize>)[.. (this.Sizes.GetValueOrDefault(region) ?? []).Select(size => new AzureSize(size, !this.NoTrustedLaunch.Contains(size.Type), this.Families.GetValueOrDefault(size.Type)))];
        });

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) => this.Call(nameof(this.IsRegionAsync), ct, () => this.Regions.Contains(region));

    public Task<IReadOnlyList<string>> UnregisteredProvidersAsync(IReadOnlyList<string> namespaces, CancellationToken ct) =>
        this.Call(nameof(this.UnregisteredProvidersAsync), ct, () =>
            this.ProvidersFailure is { } failure ? throw failure : (IReadOnlyList<string>)[.. namespaces.Where(this.Unregistered.Contains)]);

    public Task<IReadOnlyList<AzureQuota>> QuotasAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.QuotasAsync), ct, () => (IReadOnlyList<AzureQuota>)[.. this.Quotas.GetValueOrDefault(region) ?? []]);

    public Task<MachineVm?> FindAsync(string name, CancellationToken ct) => this.Call(nameof(this.FindAsync), ct, () => this.Vms.GetValueOrDefault(name));

    public Task EnsureNetworkAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.EnsureNetworkAsync), ct, () =>
        {
            if (this.Networks.Add(region))
            {
                this.NetworksMade.Add(region);
            }

            return 0;
        });

    public Task<MachineVm> CreateAsync(VmRequest request, CancellationToken ct) =>
        this.Call(nameof(this.CreateAsync), ct, () =>
        {
            var vm = new MachineVm(request.Name, request.Machine, request.Region, request.Size, request.Architecture, VmPower.Running);
            if (this.CreateFailure is { } failure)
            {
                if (this.CreateBegun)
                {
                    this.Vms[request.Name] = vm with { Power = VmPower.Other };
                }

                throw failure;
            }

            this.Created.Add(request);
            this.Vms[request.Name] = vm;
            return vm;
        });

    public Task StartAsync(string name, CancellationToken ct) => this.Call(nameof(this.StartAsync), ct, () => this.Power(name, VmPower.Running));

    public Task DeallocateAsync(string name, CancellationToken ct) => this.Call(nameof(this.DeallocateAsync), ct, () => this.Power(name, VmPower.Deallocated));

    // A restart: the VM runs again, booted now (feature 0029).
    public Task RestartAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.RestartAsync), ct, () =>
        {
            this.Restarted.Add(name);
            this.AgentReady = this.AgentReadyAfterRestart ?? this.AgentReady;
            return this.Power(name, VmPower.Running);
        });

    public Task DeleteAsync(string name, CancellationToken ct) => this.Call(nameof(this.DeleteAsync), ct, () => this.Vms.TryRemove(name, out _));

    public Task<bool> AgentReadyAsync(string name, CancellationToken ct) => this.Call(nameof(this.AgentReadyAsync), ct, () => this.AgentReady);

    public Task<string> SerialLogAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.SerialLogAsync), ct, () => this.SerialLogFailure is { } failure ? throw failure : this.SerialLog);

    public Task<RunResult> RunAsync(
        string name,
        string runCommand,
        string script,
        IReadOnlyDictionary<string, string> parameters,
        IReadOnlyDictionary<string, string> protectedParameters,
        TimeSpan timeout,
        CancellationToken ct) =>
        this.Call(nameof(this.RunAsync), ct, () =>
        {
            var run = new RunCall(name, script, new Dictionary<string, string>(parameters), new Dictionary<string, string>(protectedParameters), timeout, runCommand);
            lock (this.Runs)
            {
                this.Runs.Add(run);
            }

            return this.Runner(run);
        });

    public Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> actions, CancellationToken ct) =>
        this.Call(nameof(this.MissingPermissionsAsync), ct, () =>
            this.GroupFailure is { } failure ? throw failure : (IReadOnlyList<string>)[.. actions.Where(this.Missing.Contains)]);

    public Task<string?> FindVaultAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.FindVaultAsync), ct, () =>
        {
            this.VaultsFound.Add(name);
            return name == FakeHarnessKeys.VaultName ? this.VaultId : null;
        });

    public Task RevokeSecretAsync(string vault, string secret, CancellationToken ct) =>
        this.Call(nameof(this.RevokeSecretAsync), ct, () => this.Grants.TryRemove(secret, out _));

    public Task<IReadOnlyList<string>> MissingVaultPermissionsAsync(string vault, IReadOnlyList<string> actions, IReadOnlyList<string> dataActions, CancellationToken ct) =>
        this.Call(nameof(this.MissingVaultPermissionsAsync), ct, () => (IReadOnlyList<string>)[.. actions.Concat(dataActions).Where(this.VaultMissing.Contains)]);

    // A principal #31 granted a VM's harness's key, made from the VM's name, so the same each time.
    public static Guid PrincipalOf(string vm) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(vm)));

    // A machine's VM, machine-<id>, tagged as its own unless told otherwise.
    public MachineVm Add(
        string machine, VmPower power = VmPower.Running, string? tag = "", string region = "westeurope", string size = "Standard_B2s", string architecture = "x64")
    {
        var vm = new MachineVm($"machine-{machine}", tag == string.Empty ? machine : tag, region, size, architecture, power);
        this.Vms[vm.Name] = vm;
        return vm;
    }

    private int Power(string name, VmPower power)
    {
        this.Vms[name] = this.Vms[name] with { Power = power };
        return 0;
    }

    private async Task<T> Call<T>(string name, CancellationToken ct, Func<T> answer)
    {
        lock (this.Calls)
        {
            this.Calls.Add(name);
        }

        if (this.Hang == name)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        ct.ThrowIfCancellationRequested();
        return answer();
    }

    private async Task Call(string name, CancellationToken ct, Func<object> answer) => await this.Call<object>(name, ct, answer);
}
