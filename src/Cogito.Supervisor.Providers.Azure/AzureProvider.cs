using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure;

// The provider azure (feature 0009): a VM per machine the platform names (feature 0061, ADR-0075), in one resource group
// (ADR-0031), bootstrapped by cloud-init and driven by Setup through managed Run Command (ADR-0030). The platform runs each
// machine's lifecycle as machine work: provision makes the VM, machine-<id>, tagged cogito-machine=<id>, at the machine's
// size with the provision's bundle (ADR-0077); start starts it; stop deallocates it; deprovision deletes it. Harness work
// acts on one harness's gateway on its machine's VM alone, and never makes, starts, stops or deletes it: on a machine with
// no VM it fails, but remove, which forgets the harness's key; on a VM that isn't running it fails. Every action finds the
// machine's VM by name and acts on it only when it is tagged as the machine's; then Setup's status decides the rest
// (SetupActions), so each is safe to repeat. Work on one machine, of either kind, and its reads, run one at a time under
// the machine's lock (MachineLocks); work on different machines runs at once. Each VM is read with Setup's machine-status
// through Run Command when it runs, and not read when it doesn't. A harness whose owner chose its supervisor's vault
// (feature 0031, ADR-0047) has its key made in the vault before its first install, read by the supervisor at each install
// and sealed to the VM (ADR-0056); the VM has no identity and is granted nothing. A removal deletes the key, whatever its
// custody, and any grant #31 made on it. VMs are Debian 13 with Trusted Launch, a vTPM that seals the key, where the size
// allows it (ADR-0057, ADR-0058).
internal sealed class AzureProvider(
    IAzureCloud cloud,
    ProviderContext context,
    AzureOptions options,
    AzureSizes sizes,
    IHarnessKeys keys,
    ILogger<AzureProvider> logger,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider, IMachineLogs
{
    public const string MachineTag = "cogito-machine";

    // The tag on a harness's key in the vault, which keeps its name and tag (feature 0061): a server is a machine's.
    public const string HarnessTag = "cogito-harness";

    public const string EnvironmentTag = "cogito-environment";

    // R7: how long a VM's agent is waited for, and how often it is asked.
    public static readonly TimeSpan AgentTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan AgentPoll = TimeSpan.FromSeconds(10);

    // R7: how long the bootstrap is waited for.
    public static readonly TimeSpan BootstrapTimeout = TimeSpan.FromMinutes(15);

    // What logs --latest is given (feature 0088, ADR-0097): Run Command keeps the last 4 KB of each stream, less room for
    // the line's newline and the lines before it.
    public const int MaxLogBytes = 4_000;

    private readonly TimeProvider time = time ?? TimeProvider.System;

    // Feature 0061 R8: a lock per machine, taken by its harnesses' actions, its machine work and its reads alike, so that
    // Setup runs one target at a time on it (launcher contract 2.2).
    private readonly MachineLocks locks = new();

    // The vault's resource id, once found (R5).
    private string? vault;

    public string Kind => AzureRegistration.Name;

    // its harnesses' data is on their machines (#65)
    public bool KeepsHarnessDataOnItsVolume => false;

    // A machine's VM (ADR-0075): machine-<id>.
    public static string NameOf(string machine) => $"machine-{machine}";

    // an environment's location (ADR-0064, ADR-0065): the subscription, the resource group it acts in and the region, so
    // that a supervisor of another resource group or subscription is in another environment
    public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return Task.FromResult(Locations.OfScope(this.Kind, options.Subscription.ToString("D"), options.ResourceGroup, RegionOf(environment)));
    }

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        sizes.GetAsync(RegionOf(environment), cancellationToken);

    // a cloud environment's region, which its configuration names (ADR-0064)
    private static string RegionOf(ConfiguredEnvironment environment) =>
        environment.Region ?? throw new InvalidOperationException("An azure environment is configured with its region.");

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        new AzurePreflight(cloud, options, context.Catalogue, sizes, keys, this.time).RunAsync(cancellationToken);

    // Each harness action holds its machine's lock (R8): an id Setup couldn't name fails before anything waits.
    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.DeployOnVmAsync, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(
            work,
            async (assigned, ct) =>
            {
                var (_, actions, status) = await this.ReachAsync(assigned, ct);
                await actions.UpdateAsync(assigned, status, ct);
            },
            cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ServiceAsync(work, "restart", cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ServiceAsync(work, "start", cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ServiceAsync(work, "stop", cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RemoveOnVmAsync, cancellationToken);

    // R3: what Setup's machine-status says the machine's VM is, through Run Command, under the machine's lock; none for a VM
    // that isn't there or isn't running, or whose agent isn't ready, which can't run one.
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return await this.locks.HoldingAsync(machine.Id, async () =>
        {
            var vm = await this.FindAsync(machine.Id, cancellationToken);
            if (vm is not { Power: VmPower.Running })
            {
                logger.LogDebug(
                    "{Vm} for machine {Machine} is {Power}: it is not read.", NameOf(machine.Id), machine.Id, vm?.Power.ToString().ToLowerInvariant() ?? "not there");
                return null;
            }

            if (!await cloud.AgentReadyAsync(vm.Name, cancellationToken))
            {
                logger.LogDebug("{Vm}'s VM agent is not ready: machine {Machine} is not read.", vm.Name, machine.Id);
                return null;
            }

            return await this.Actions(vm).MachineStatusAsync(cancellationToken);
        }, cancellationToken);
    }

    // Feature 0088 R5, ADR-0096: the machine's latest logs, or a harness's on it, through Run Command on cogito-logs, never
    // under the machine's lock nor on cogito-setup, so that it answers beside work still running and never ends it. A VM
    // not there, not running or whose agent isn't ready is unreachable, with nothing run; one tagged for another machine
    // is failed.
    public async Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        MachineVm? vm;
        try
        {
            vm = await this.FindAsync(machine.Id, cancellationToken);
        }
        catch (WorkFailedException failed)
        {
            return MachineLogs.Failed(failed.Message);
        }

        if (vm is null)
        {
            return MachineLogs.Unreachable($"There is no server for machine {machine.Id} in {options.ResourceGroup}.");
        }

        if (vm.Power is not VmPower.Running)
        {
            return MachineLogs.Unreachable($"{vm.Name} is {vm.Power.ToString().ToLowerInvariant()}: it can't be read until it runs.");
        }

        if (!await cloud.AgentReadyAsync(vm.Name, cancellationToken))
        {
            return MachineLogs.Unreachable($"{vm.Name}'s VM agent isn't ready: nothing can be run on it.");
        }

        var actions = new SetupActions(
            new RunCommandLauncher(cloud, vm.Name, logger, ArmAzureCloud.LogsRunCommandName),
            new VmBundles(new AzureScripts(cloud, vm.Name), RidOf(vm.Architecture), logger),
            logger,
            sudoRefused: $"There is no launcher on {vm.Name} ({SetupActions.LauncherPath}): its bootstrap didn't place it.");
        return await actions.LatestLogsAsync(harness, MaxLogBytes, cancellationToken);
    }

    // R6, ADR-0077: provision. A VM there and tagged as the machine's is started if it must be, its agent and bootstrap
    // waited for, and is done; otherwise it is made at the provision's size in its environment, bootstrapped with the
    // bundle for its architecture, and waited for. A bootstrap that failed deletes the VM, so the next attempt makes it again.
    public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var machine = work.Machine.Id;
                var vm = await this.FindAsync(machine, ct);
                var made = vm is null;
                if (vm is null)
                {
                    vm = await this.MakeAsync(work, ct);
                }
                else
                {
                    await work.ReportAsync(MachinePhases.Provisioning, $"{vm.Name} is there already; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent, then checking its bootstrap.", ct);
                    vm = await this.RunningAsync(vm, ct);
                }

                await this.ReadyAsync(work, vm, made, ct);
                await work.ReportAsync(MachinePhases.Provisioning, $"{vm.Name} is made and bootstrapped: {vm.Size} in {vm.Region}.", ct);
            },
            cancellationToken);

    // R6: start. The machine's VM started (done when it runs), and its agent waited for. Each gateway on it left running
    // comes back by its own service (launcher contract 2.6).
    public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var vm = await this.FindAsync(work.Machine.Id, ct) ?? throw NoServer(work.Machine.Id);
                await work.ReportAsync(MachinePhases.Starting, $"Starting {vm.Name}; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent.", ct);
                vm = await this.RunningAsync(vm, ct);
                if (!await this.AgentAsync(vm, ct))
                {
                    throw await this.AgentNotReadyAsync(vm, $"{vm.Name}'s VM agent did not report ready within {AgentTimeout.TotalMinutes:0} minutes.", ct);
                }
            },
            cancellationToken);

    // R6, ADR-0075 (superseding ADR-0036): stop. The machine's VM deallocated, so that it costs nothing; done when it is.
    public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var vm = await this.FindAsync(work.Machine.Id, ct) ?? throw NoServer(work.Machine.Id);
                if (vm.Power == VmPower.Deallocated)
                {
                    await work.ReportAsync(MachinePhases.Stopping, $"{vm.Name} is deallocated already.", ct);
                    return;
                }

                await work.ReportAsync(MachinePhases.Stopping, $"Deallocating {vm.Name}.", ct);
                await Steps.CloudAsync("azure stop", vm.Name, () => cloud.DeallocateAsync(vm.Name, ct));
                logger.LogInformation("Deallocated {Vm} for machine {Machine}: {Size} in {Region}.", vm.Name, work.Machine.Id, vm.Size, vm.Region);
            },
            cancellationToken);

    // R6: deprovision. The machine's VM deleted with its disk, NIC and address, whatever it holds; the region's network
    // stays. Done when there is none.
    public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                if (await this.FindAsync(work.Machine.Id, ct) is not { } vm)
                {
                    await work.ReportAsync(MachinePhases.Removing, $"There is no {NameOf(work.Machine.Id)} in {options.ResourceGroup}: it is deleted already.", ct);
                    return;
                }

                await work.ReportAsync(MachinePhases.Removing, $"Deleting {vm.Name}, with its disk, network interface and address.", ct);
                await this.DeleteAsync(vm, work.Machine.Id, ct);
            },
            cancellationToken);

    // ADR-0044: maintain, Setup's machine-configure on the machine's running VM, under its lock.
    public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(work, (vm, ct) => this.Actions(vm).MachineConfigureAsync(work, ct), cancellationToken);

    // ADR-0044: update, Setup's machine-update on the machine's running VM, under its lock.
    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(work, (vm, ct) => this.Actions(vm).MachineUpdateAsync(work, ct), cancellationToken);

    // ADR-0044: reboot, Azure's restart of the machine's running VM, which ends when it runs again; then its agent, waited
    // for, so that the machine can be read. Setup's machine-reboot isn't used: a Run Command cut off by its own reboot
    // couldn't be told from one that failed. An agent not back within its time is logged, and the platform fails a reboot
    // that doesn't come back.
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(
            work,
            async (vm, ct) =>
            {
                await work.ReportAsync(MachinePhases.Rebooting, $"Restarting {vm.Name} through Azure; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent.", ct);
                await Steps.CloudAsync("azure reboot", vm.Name, () => cloud.RestartAsync(vm.Name, ct));
                logger.LogInformation("Restarted {Vm} for machine {Machine}: {Size} in {Region}.", vm.Name, work.Machine.Id, vm.Size, vm.Region);
                if (!await this.AgentAsync(vm, ct))
                {
                    logger.LogWarning("{Vm}'s VM agent did not report ready within {Minutes} minutes of its restart: its machine is read at its next read.", vm.Name, AgentTimeout.TotalMinutes);
                }
            },
            cancellationToken);

    // Machine work, under the machine's lock.
    private Task WorkAsync(IMachineWorkReporter work, Func<CancellationToken, Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return this.locks.HoldingAsync(work.Machine.Id, () => act(cancellationToken), cancellationToken);
    }

    // Machine work on the machine's VM, which must be there and running, its agent ready: a stopped machine isn't started
    // for its upkeep's sake.
    private Task WorkOnRunningAsync(IMachineWorkReporter work, Func<MachineVm, CancellationToken, Task> act, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var vm = await this.RunningVmAsync(work.Machine.Id, ct);
                await act(vm, ct);
            },
            cancellationToken);

    // R5: Setup's deploy on the machine's running VM. Under supervisor custody (feature 0031 R6, feature 0010 R23): the key
    // kept or made in the vault, read only for an install and sealed to the VM there. A restore reads another harness's key,
    // which must be there, and makes none (feature 0036 R5). No other harness's gateway on the VM is touched.
    private async Task DeployOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var key = SetupActions.KeyNameOf(work);
        var version = SetupActions.RequireVersion(work);
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);

        var held = work.Assignment.Custody == WorkAssignment.SupervisorCustody;
        if (held && key != harness)
        {
            await this.UseKeyAsync(work, harness, key, cancellationToken);
        }
        else if (held)
        {
            await this.KeepKeyAsync(work, harness, cancellationToken);
        }

        var storeKey = held && SetupActions.Installs(status, version) ? new HeldKey(await keys.ReadAsync(harness, key, cancellationToken)) : null;
        await actions.DeployAsync(work, status, cancellationToken, storeKey);
    }

    // R6: the harness's key in the vault, kept, recovered or made; its value is never seen here.
    private async Task KeepKeyAsync(IWorkReporter work, string harness, CancellationToken cancellationToken)
    {
        await work.ReportAsync(WorkPhases.Provisioning, $"Keeping harness {harness}'s store key in {keys.VaultName}.", cancellationToken: cancellationToken);
        var key = await keys.EnsureAsync(harness, cancellationToken);
        logger.LogInformation("{Key} harness {Harness}'s store key, {Secret}, in {Vault}.", key, harness, IHarnessKeys.NameOf(harness), keys.VaultName);
    }

    // Feature 0036 R5: another harness's key, which this one reads, found in the vault; never made or recovered.
    private async Task UseKeyAsync(IWorkReporter work, string harness, string key, CancellationToken cancellationToken)
    {
        await keys.RequireAsync(harness, key, cancellationToken);
        await work.ReportAsync(
            WorkPhases.Provisioning, $"Using harness {harness}'s store key, {IHarnessKeys.NameOf(key)}, in {keys.VaultName}; none is made.", cancellationToken: cancellationToken);
        logger.LogInformation("Harness {Harness} reads the store key {Secret} in {Vault}.", harness, IHarnessKeys.NameOf(key), keys.VaultName);
    }

    // R5: the vault's resource id, found by name in the subscription once.
    private async Task<string> VaultAsync(CancellationToken cancellationToken) =>
        this.vault ??= await cloud.FindVaultAsync(keys.VaultName, cancellationToken)
            ?? throw new WorkFailedException(
                $"The vault {keys.VaultName} is not one of subscription {options.Subscription} the supervisor's identity can read: grant it Reader on the vault, which must be in that subscription (ADR-0047).");

    // A restart, start or stop of the harness's gateway on the machine's running VM; the VM itself is left as it is.
    private Task ServiceAsync(IWorkReporter work, string target, CancellationToken cancellationToken) =>
        this.ActAsync(
            work,
            async (assigned, ct) =>
            {
                var (_, actions, status) = await this.ReachAsync(assigned, ct);
                await actions.ServiceAsync(assigned, status, target, ct);
            },
            cancellationToken);

    // R5: the harness's gateway uninstalled or purged on the machine's running VM, the VM kept; then the harness's key and
    // its grants (feature 0031 R10), whatever its custody, by its key name, kept when the assignment says (feature 0036 R7).
    // A machine with no VM (deprovisioned first) holds nothing of the harness: its key alone is forgotten.
    private async Task RemoveOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var machine = work.Machine.Id;
        if (await this.FindAsync(machine, cancellationToken) is null)
        {
            var noKey = await this.ForgetKeyAsync(work, harness, cancellationToken);
            await work.ReportAsync(WorkPhases.Gone, $"There is no server for machine {machine}{noKey}.", cancellationToken: cancellationToken);
            return;
        }

        var (vm, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.RemoveAsync(work, status, cancellationToken);
        var key = await this.ForgetKeyAsync(work, harness, cancellationToken);
        if (key.Length > 0)
        {
            await work.ReportAsync(WorkPhases.Gone, $"Harness {harness}'s gateway is removed from {vm.Name}{key}.", cancellationToken: cancellationToken);
        }
    }

    // R10: the grants on the harness's key taken (#31's VMs had them), then the key deleted, unless the assignment keeps it
    // (feature 0036 R7); what the gone report adds.
    private async Task<string> ForgetKeyAsync(IWorkReporter work, string harness, CancellationToken cancellationToken)
    {
        var key = SetupActions.KeyNameOf(work);
        var secret = IHarnessKeys.NameOf(key);
        await cloud.RevokeSecretAsync(await this.VaultAsync(cancellationToken), secret, cancellationToken);
        if (work.Assignment.KeepKey)
        {
            logger.LogInformation("Kept harness {Harness}'s store key, {Secret}, in {Vault}.", harness, secret, keys.VaultName);
            return $", and its store key, {secret}, is kept";
        }

        if (!await keys.DeleteAsync(key, cancellationToken))
        {
            return string.Empty;
        }

        logger.LogInformation("Deleted harness {Harness}'s store key, {Secret}, from {Vault}.", harness, secret, keys.VaultName);
        return $", and its store key, {secret}, is deleted";
    }

    // A harness action, under its machine's lock.
    private Task ActAsync(IWorkReporter work, Func<IWorkReporter, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        SetupActions.HarnessOf(work);
        return this.locks.HoldingAsync(work.Machine.Id, () => action(work, cancellationToken), cancellationToken);
    }

    private static WorkFailedException NoServer(string machine) =>
        new($"There is no server for machine {machine}: the platform provisions it first.");

    // The machine's VM, there and running, its agent ready.
    private async Task<MachineVm> RunningVmAsync(string machine, CancellationToken cancellationToken)
    {
        var vm = await this.FindAsync(machine, cancellationToken) ?? throw NoServer(machine);
        if (vm.Power is not (VmPower.Running or VmPower.Starting))
        {
            throw new WorkFailedException($"{vm.Name} is stopped: the platform starts it first.");
        }

        if (!await this.AgentAsync(vm, cancellationToken))
        {
            throw await this.AgentNotReadyAsync(vm, $"{vm.Name}'s VM agent did not report ready within {AgentTimeout.TotalMinutes:0} minutes.", cancellationToken);
        }

        return vm;
    }

    // R5: the machine's VM, there, running and ready, and what Setup holds of the harness on it.
    private async Task<(MachineVm Vm, SetupActions Actions, GatewayStatus Status)> ReachAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var vm = await this.RunningVmAsync(work.Machine.Id, cancellationToken);
        var actions = this.Actions(vm);
        return (vm, actions, await actions.StatusAsync(harness, cancellationToken));
    }

    // R9: the VM of the machine's name, refused unless it is tagged as the machine's.
    private async Task<MachineVm?> FindAsync(string machine, CancellationToken cancellationToken)
    {
        var vm = await cloud.FindAsync(NameOf(machine), cancellationToken);
        if (vm is not null && vm.MachineTag != machine)
        {
            logger.LogWarning(
                "{Vm} in {Group} is tagged {Tag}={Value}, not machine {Machine}: it is not acted on.", vm.Name, options.ResourceGroup, MachineTag, vm.MachineTag ?? "(none)", machine);
            throw new WorkFailedException(
                $"{vm.Name} in {options.ResourceGroup} is tagged {MachineTag}={vm.MachineTag ?? "(none)"}, not machine {machine}'s: nothing was done.");
        }

        return vm;
    }

    // R6, ADR-0077: the type the provision's size is, the region's network, then the VM in one request, bootstrapped with
    // the provision's bundle for the type's architecture.
    private async Task<MachineVm> MakeAsync(IMachineWorkReporter work, CancellationToken cancellationToken)
    {
        var machine = work.Machine.Id;
        var declared = work.Environment ?? throw new WorkFailedException($"Machine {machine} is in no environment this supervisor declares: nothing was made.");
        var region = RegionOf(declared);
        var version = work.Assignment.Version is { Length: > 0 } current
            ? current
            : throw new WorkFailedException("No version is current: the platform's owner makes one current, and the machine is provisioned with it.");

        var types = await sizes.GetAsync(region, cancellationToken);
        var size = work.Assignment.Size;
        if (CatalogueComposer.TypeOf(declared, size, types) is not { } type)
        {
            throw new WorkFailedException(
                declared.Sizes.FirstOrDefault(listed => listed.Key == size) is { } listed
                    ? $"{region}'s size {size} is {listed.Type}, which Azure doesn't offer this subscription there: nothing was made."
                    : size is null
                        ? $"{region} has no default size: nothing was made."
                        : $"{region} offers no size \"{size}\": nothing was made.");
        }

        var architecture = types.First(offered => string.Equals(offered.Type, type, StringComparison.OrdinalIgnoreCase)).Specification.Architecture;
        var rid = RidOf(architecture);
        var userData = MachineBootstrap.Render(VmBundles.Choose(version, work.Assignment.Bundles, rid));

        var name = NameOf(machine);
        var trustedLaunch = await sizes.TrustedLaunchAsync(region, type, cancellationToken);
        await work.ReportAsync(MachinePhases.Provisioning, $"Making {name}, {type} in {region}, {(trustedLaunch ? "with a vTPM" : "with no TPM")}.", cancellationToken);
        await cloud.EnsureNetworkAsync(region, cancellationToken);

        MachineVm vm;
        try
        {
            vm = await Steps.CloudAsync(
                "azure make", $"{name} {type} {region}", () => cloud.CreateAsync(new VmRequest(name, machine, region, type, architecture, userData, trustedLaunch), cancellationToken));
        }
        catch (WorkFailedException)
        {
            // a VM Azure began and failed (an allocation refused) is not left behind; one refused outright isn't there
            if (await cloud.FindAsync(name, CancellationToken.None) is { } begun && begun.MachineTag == machine)
            {
                await Steps.CloudAsync("azure delete", name, () => cloud.DeleteAsync(name, CancellationToken.None));
            }

            throw;
        }

        logger.LogInformation("Made {Vm} for machine {Machine}: {Size} in {Region}, {Tpm}.", name, machine, type, region, trustedLaunch ? "with a vTPM" : "with no TPM");
        if (!trustedLaunch)
        {
            logger.LogWarning("{Vm} has no TPM: {Size} can't have Trusted Launch, so machine {Machine} is a weak host, whose disk alone opens its stores (ADR-0058).", name, type, machine);
        }

        await work.ReportAsync(MachinePhases.Provisioning, $"{name} is made; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent.", cancellationToken);
        return vm;
    }

    // A VM found anything but running is started.
    private async Task<MachineVm> RunningAsync(MachineVm vm, CancellationToken cancellationToken)
    {
        if (vm.Power is VmPower.Running or VmPower.Starting)
        {
            return vm;
        }

        await Steps.CloudAsync("azure start", vm.Name, () => cloud.StartAsync(vm.Name, cancellationToken));
        logger.LogInformation("Started {Vm} for machine {Machine}: {Size} in {Region}.", vm.Name, vm.MachineTag, vm.Size, vm.Region);
        return vm with { Power = VmPower.Running };
    }

    // R7: the VM's agent ready, then its bootstrap done. A bootstrap that failed on a VM this provision made deletes it, so the
    // next attempt makes it again; one on a VM found there already, which may hold harnesses, keeps it, and the platform
    // deprovisions the machine and provisions it again. Before either fails, what the VM wrote is read and logged in full,
    // and its last lines end the failure (#44): its serial log when its agent is never ready, else the bootstrap's status
    // and the end of its log.
    private async Task ReadyAsync(IMachineWorkReporter work, MachineVm vm, bool made, CancellationToken cancellationToken)
    {
        if (!await this.AgentAsync(vm, cancellationToken))
        {
            throw await this.AgentNotReadyAsync(vm, $"{vm.Name}'s VM agent did not report ready within {AgentTimeout.TotalMinutes:0} minutes.", cancellationToken);
        }

        var ready = $"{vm.Name}'s agent is ready; waiting up to {BootstrapTimeout.TotalMinutes:0} minutes for its bootstrap.";
        logger.LogInformation("{Vm}: {Message}", vm.Name, ready);
        await work.ReportAsync(MachinePhases.Provisioning, ready, cancellationToken);

        var waited = Steps.Now;
        var bootstrap = await cloud.RunAsync(vm.Name, ArmAzureCloud.RunCommandName, MachineBootstrap.ReadyScript, new Dictionary<string, string>(), new Dictionary<string, string>(), BootstrapTimeout, cancellationToken);
        Steps.ScriptRan("azure bootstrap wait", null, waited, bootstrap.ExitCode, bootstrap.Output, bootstrap.TimedOut, bootstrap.Cut);
        if (bootstrap.TimedOut)
        {
            var log = await this.BootstrapLogAsync(vm, bootstrap, cancellationToken);
            throw new WorkFailedException(MachineOutput.EndingWith($"{vm.Name}'s bootstrap did not finish within {BootstrapTimeout.TotalMinutes:0} minutes.", log));
        }

        if (bootstrap.ExitCode is 0)
        {
            return;
        }

        var said = bootstrap.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
        var written = await this.BootstrapLogAsync(vm, bootstrap, cancellationToken);
        if (!made)
        {
            logger.LogWarning("{Vm}'s bootstrap failed ({Said}): it was there already, and may hold machine {Machine}'s harnesses, so it is kept.", vm.Name, said, vm.MachineTag);
            throw new WorkFailedException(MachineOutput.EndingWith(
                $"{vm.Name}'s bootstrap failed ({said}); it was there already, and is kept: the platform deprovisions the machine and provisions it again.", written));
        }

        logger.LogWarning("{Vm}'s bootstrap failed ({Said}): deleting it.", vm.Name, said);
        await this.DeleteAsync(vm, vm.MachineTag, cancellationToken);
        throw new WorkFailedException(MachineOutput.EndingWith($"{vm.Name}'s bootstrap failed ({said}), so it was deleted: the next attempt makes it again.", written));
    }

    // #44: a VM whose agent is never ready, as the failure saying so, ended by the last lines of its serial log, all of
    // which is logged; a log that can't be read (a VM made before boot diagnostics were enabled) is logged and leaves the
    // failure as it is.
    private async Task<WorkFailedException> AgentNotReadyAsync(MachineVm vm, string failure, CancellationToken cancellationToken)
    {
        string output;
        try
        {
            output = await Steps.CloudReadAsync("azure serial log", vm.Name, () => cloud.SerialLogAsync(vm.Name, cancellationToken));
        }
        catch (WorkFailedException failed)
        {
            logger.LogWarning("{Vm}'s serial log could not be read: {Reason}", vm.Name, failed.Message);
            return new WorkFailedException(failure);
        }

        logger.LogWarning("{Vm}'s VM agent is not ready. The end of its serial log:\n{Output}", vm.Name, MachineOutput.Written(output));
        return new WorkFailedException(MachineOutput.EndingWith(failure, output));
    }

    // #44: a bootstrap that failed or ran out of time: its status file, said already, and the end of its log, read
    // now through Run Command, both logged; the end of the log is returned, empty when it couldn't be read.
    private async Task<string> BootstrapLogAsync(MachineVm vm, RunResult bootstrap, CancellationToken cancellationToken)
    {
        var log = string.Empty;
        var started = Steps.Now;
        try
        {
            var read = await cloud.RunAsync(
                vm.Name, ArmAzureCloud.RunCommandName, MachineBootstrap.LogScript, new Dictionary<string, string>(), new Dictionary<string, string>(), SetupActions.ReadTimeout, cancellationToken);
            Steps.ScriptRan("azure bootstrap log", null, started, read.ExitCode, read.Output, read.TimedOut, read.Cut);
            log = read.TimedOut ? string.Empty : read.Output;
        }
        catch (WorkFailedException failed)
        {
            Steps.Threw(Steps.Script, "azure bootstrap log", null, started, failed);
            logger.LogWarning("{Vm}'s bootstrap log could not be read: {Reason}", vm.Name, failed.Message);
        }

        logger.LogWarning(
            "{Vm}'s bootstrap did not succeed. Its status said:\n{Status}\nThe end of /var/log/cogito/bootstrap.log:\n{Log}",
            vm.Name,
            MachineOutput.Written(bootstrap.Output),
            MachineOutput.Written(log));
        return log;
    }

    // R7: whether the VM's agent reports ready within its time, asked every AgentPoll.
    private async Task<bool> AgentAsync(MachineVm vm, CancellationToken cancellationToken)
    {
        var waited = this.time.GetTimestamp();
        while (!await cloud.AgentReadyAsync(vm.Name, cancellationToken))
        {
            if (this.time.GetElapsedTime(waited) >= AgentTimeout)
            {
                return false;
            }

            await Task.Delay(AgentPoll, this.time, cancellationToken);
        }

        return true;
    }

    private async Task DeleteAsync(MachineVm vm, string? machine, CancellationToken cancellationToken)
    {
        await Steps.CloudAsync("azure delete", vm.Name, () => cloud.DeleteAsync(vm.Name, cancellationToken));
        logger.LogInformation("Deleted {Vm} for machine {Machine}: {Size} in {Region}.", vm.Name, machine, vm.Size, vm.Region);
    }

    // Setup's decisions over the launcher and bundles of the machine's VM (ADR-0030). The launcher runs no sudo, so the
    // only refusal it can report is a launcher that isn't there (exit 127): a bootstrap that didn't place it.
    private SetupActions Actions(MachineVm vm) =>
        new(
            new RunCommandLauncher(cloud, vm.Name, logger),
            new VmBundles(new AzureScripts(cloud, vm.Name), RidOf(vm.Architecture), logger),
            logger,
            sudoRefused: $"There is no launcher on {vm.Name} ({SetupActions.LauncherPath}): its bootstrap didn't place it. The platform deprovisions the machine and provisions it again.");

    private static string RidOf(string architecture) =>
        architecture switch
        {
            "x64" => "linux-x64",
            "arm64" => "linux-arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 VMs, not {architecture}."),
        };
}
