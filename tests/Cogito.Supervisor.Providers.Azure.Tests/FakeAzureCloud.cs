using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// A run command as the fake recorded it: the VM, the script, its parameters and protected parameters, and its timeout.
internal sealed record RunCall(
    string Name, string Script, IReadOnlyDictionary<string, string> Parameters, IReadOnlyDictionary<string, string> ProtectedParameters, TimeSpan Timeout);

// Azure, as the provider sees it through IAzureCloud: a resource group's VMs and networks, their power, the run commands
// run on them (recorded with their parameters, answered by Runner), the sizes of each region, and what the identity may
// do. Every call is recorded by name, in order.
internal sealed class FakeAzureCloud : IAzureCloud
{
    public ConcurrentDictionary<string, HarnessVm> Vms { get; } = new();

    public ConcurrentDictionary<string, IReadOnlyList<ProviderType>> Sizes { get; } = new();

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

    // How a run command answers; by default, it succeeds and says nothing.
    public Func<RunCall, RunResult> Runner { get; set; } = _ => new RunResult(0, string.Empty, false);

    // What CreateAsync throws, as Azure refusing the VM.
    public Exception? CreateFailure { get; set; }

    // What AuthenticateAsync throws: no token.
    public Exception? AuthenticationFailure { get; set; }

    // What MissingPermissionsAsync throws: the group isn't there.
    public Exception? GroupFailure { get; set; }

    // Whether a VM's agent reports ready.
    public bool AgentReady { get; set; } = true;

    // Whether a VM's agent reports ready once it has been restarted; null: as before.
    public bool? AgentReadyAfterRestart { get; set; }

    // A call that never answers, by name, to test a check's limit.
    public string? Hang { get; set; }

    // The vault's resource id, as FindVaultAsync finds it by FakeHarnessKeys's name; null: not found (feature 0031).
    public string? VaultId { get; set; } = FakeHarnessKeys.VaultId;

    // The vault names FindVaultAsync was asked for.
    public List<string> VaultsFound { get; } = [];

    // Who holds Key Vault Secrets User on each of the vault's secrets, by the secret's name.
    public ConcurrentDictionary<string, HashSet<Guid>> Grants { get; } = new();

    // The principals whose grants another's took away.
    public List<Guid> Taken { get; } = [];

    // The VMs given an identity they didn't have.
    public List<string> IdentitiesGiven { get; } = [];

    // Of the vault's actions and data actions, those the identity lacks.
    public List<string> VaultMissing { get; } = [];

    public Task AuthenticateAsync(CancellationToken ct) => this.Call(nameof(this.AuthenticateAsync), ct, () => this.AuthenticationFailure is { } failure ? throw failure : 0);

    public Task<IReadOnlyList<ProviderType>> SizesAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.SizesAsync), ct, () =>
        {
            this.SizesAsked.AddOrUpdate(region, 1, (_, asked) => asked + 1);
            return this.Sizes.GetValueOrDefault(region) ?? [];
        });

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) => this.Call(nameof(this.IsRegionAsync), ct, () => this.Regions.Contains(region));

    public Task<HarnessVm?> FindAsync(string name, CancellationToken ct) => this.Call(nameof(this.FindAsync), ct, () => this.Vms.GetValueOrDefault(name));

    // The group's VMs that carry a harness tag (feature 0029).
    public Task<IReadOnlyList<HarnessVm>> ListAsync(CancellationToken ct) =>
        this.Call(nameof(this.ListAsync), ct, () => (IReadOnlyList<HarnessVm>)[.. this.Vms.Values.Where(vm => vm.HarnessTag is not null).OrderBy(vm => vm.Name, StringComparer.Ordinal)]);

    public Task EnsureNetworkAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.EnsureNetworkAsync), ct, () =>
        {
            if (this.Networks.Add(region))
            {
                this.NetworksMade.Add(region);
            }

            return 0;
        });

    public Task<HarnessVm> CreateAsync(VmRequest request, CancellationToken ct) =>
        this.Call(nameof(this.CreateAsync), ct, () =>
        {
            if (this.CreateFailure is { } failure)
            {
                throw failure;
            }

            this.Created.Add(request);
            var vm = new HarnessVm(request.Name, request.Harness, request.Region, request.Size, request.Architecture, VmPower.Running, PrincipalOf(request.Name));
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

    public Task<RunResult> RunAsync(
        string name,
        string script,
        IReadOnlyDictionary<string, string> parameters,
        IReadOnlyDictionary<string, string> protectedParameters,
        TimeSpan timeout,
        CancellationToken ct) =>
        this.Call(nameof(this.RunAsync), ct, () =>
        {
            var run = new RunCall(name, script, new Dictionary<string, string>(parameters), new Dictionary<string, string>(protectedParameters), timeout);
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

    // A VM made before it had one is given one; the principal is the VM's own, the same each time.
    public Task<Guid> EnsureIdentityAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.EnsureIdentityAsync), ct, () =>
        {
            var vm = this.Vms[name];
            if (vm.PrincipalId is { } principal)
            {
                return principal;
            }

            this.IdentitiesGiven.Add(name);
            this.Vms[name] = vm with { PrincipalId = PrincipalOf(name) };
            return PrincipalOf(name);
        });

    public Task GrantSecretAsync(string vault, string secret, Guid principal, CancellationToken ct) =>
        this.Call(nameof(this.GrantSecretAsync), ct, () =>
        {
            var grants = this.Grants.GetOrAdd(secret, _ => []);
            this.Taken.AddRange(grants.Where(other => other != principal));
            grants.Clear();
            grants.Add(principal);
            return 0;
        });

    public Task RevokeSecretAsync(string vault, string secret, CancellationToken ct) =>
        this.Call(nameof(this.RevokeSecretAsync), ct, () => this.Grants.TryRemove(secret, out _));

    public Task<IReadOnlyList<string>> MissingVaultPermissionsAsync(string vault, IReadOnlyList<string> actions, IReadOnlyList<string> dataActions, CancellationToken ct) =>
        this.Call(nameof(this.MissingVaultPermissionsAsync), ct, () => (IReadOnlyList<string>)[.. actions.Concat(dataActions).Where(this.VaultMissing.Contains)]);

    // A VM's system-assigned identity's principal: made from its name, so the same each time.
    public static Guid PrincipalOf(string vm) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(vm)));

    // A VM of a harness, tagged as its own unless told otherwise; with no identity unless given one's principal.
    public HarnessVm Add(
        string harness, VmPower power = VmPower.Running, string? tag = "", string region = "westeurope", string size = "Standard_B2s", string architecture = "x64", Guid? principal = null)
    {
        var vm = new HarnessVm($"harness-{harness}", tag == string.Empty ? harness : tag, region, size, architecture, power, principal);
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
