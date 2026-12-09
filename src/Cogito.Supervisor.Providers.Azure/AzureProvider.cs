using System.Collections.Concurrent;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure;

// The provider azure (feature 0009): a VM per harness in one resource group (ADR-0031), bootstrapped by cloud-init and
// driven by Setup through managed Run Command (ADR-0030), deallocated whenever its harness is left stopped (ADR-0036).
// Every action finds the harness's VM by name and acts on it only when it is tagged as the harness's; then reads its
// power, and Setup's status decides the rest (SetupActions, unchanged), so each is safe to repeat, by this supervisor or
// another of the environment. Actions for different harnesses run at once; on one harness's VM, one action or read at a
// time. Each VM is a machine to report (feature 0029, ADR-0043): read with Setup's machine-status through Run Command when
// it runs, under the same lock its harness's actions take, and not read when it doesn't (a stopped harness's). Its machine
// work (ADR-0044) takes that lock too: configure and update are Setup's targets through Run Command on a running VM, and a
// reboot is Azure's own restart of the VM, after which its agent is waited for so that the machine can be read again. A
// harness whose owner chose its supervisor's vault (feature 0031, ADR-0047) has its key made in the vault before its VM,
// read by the supervisor at each install and sealed to the VM (feature 0010 R23, ADR-0056); the VM has no identity and is
// granted nothing. A removal deletes the key with the VM, whatever its custody, and any grant #31 made on it. VMs are
// Debian 13 with Trusted Launch, a vTPM that seals the key, where the size allows it (ADR-0057, ADR-0058).
internal sealed class AzureProvider(
    IAzureCloud cloud,
    ProviderContext context,
    AzureOptions options,
    AzureSizes sizes,
    IHarnessKeys keys,
    ILogger<AzureProvider> logger,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider
{
    public const string HarnessTag = "cogito-harness";

    public const string EnvironmentTag = "cogito-environment";

    // R7: how long a VM's agent is waited for, and how often it is asked.
    public static readonly TimeSpan AgentTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan AgentPoll = TimeSpan.FromSeconds(10);

    // R7: how long cloud-init is waited for.
    public static readonly TimeSpan BootstrapTimeout = TimeSpan.FromMinutes(15);

    // R7: the one script run besides the launcher and the bundle's: it waits for cloud-init and says how it ended (0 done,
    // 1 an error, 2 done with warnings).
    public const string ReadyScript = "cloud-init status --wait --long";

    private readonly TimeProvider time = time ?? TimeProvider.System;

    // R5: a lock per VM, by its harness, taken by the harness's actions and its machine's reads alike, so that Setup runs
    // one target at a time on it (launcher contract 2.2).
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    // The vault's resource id, once found (R5).
    private string? vault;

    public string Kind => AzureRegistration.Name;

    public static string NameOf(string harness) => $"harness-{harness}";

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

    // Each action holds its harness's VM's lock (R5): an id Setup couldn't name fails before anything waits.
    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.DeployOnVmAsync, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.UpdateOnVmAsync, cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RestartOnVmAsync, cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.StartOnVmAsync, cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.StopOnVmAsync, cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RemoveOnVmAsync, cancellationToken);

    // R5: a machine per VM in the group tagged as a harness's and named as its VM is, as FindAsync acts on no other.
    public async Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken) =>
        [
            .. (await cloud.ListAsync(cancellationToken))
                .Where(vm => vm.HarnessTag is { } tag && Guid.TryParseExact(tag, "N", out _) && vm.Name == NameOf(tag))
                .Select(vm => Machine.OfHarness(vm.HarnessTag!)),
        ];

    // R5: what Setup's machine-status says the harness's VM is, through Run Command, under the VM's lock; none for a VM
    // that isn't running (deallocated with its stopped harness, ADR-0036), or whose agent isn't ready, which can't run one.
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.Harness is not { } harness)
        {
            return null;
        }

        return await this.HoldingAsync(harness, async () =>
        {
            var vm = await this.FindAsync(harness, cancellationToken);
            if (vm is not { Power: VmPower.Running })
            {
                logger.LogDebug("Harness {Harness}'s VM is {Power}: its machine is not read.", harness, vm?.Power.ToString().ToLowerInvariant() ?? "not there");
                return null;
            }

            if (!await cloud.AgentReadyAsync(vm.Name, cancellationToken))
            {
                logger.LogDebug("{Vm}'s VM agent is not ready: its machine is not read.", vm.Name);
                return null;
            }

            return await this.Actions(vm).MachineStatusAsync(cancellationToken);
        }, cancellationToken);
    }

    // ADR-0044: configure, Setup's machine-configure on the harness's running VM, under its lock.
    public Task ConfigureAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(work, (vm, ct) => this.Actions(vm).MachineConfigureAsync(work, ct), cancellationToken);

    // ADR-0044: update, Setup's machine-update on the harness's running VM, under its lock.
    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(work, (vm, ct) => this.Actions(vm).MachineUpdateAsync(work, ct), cancellationToken);

    // ADR-0044: reboot, Azure's restart of the harness's running VM, which ends when it runs again; then its agent, waited
    // for, so that the machine can be read. Setup's machine-reboot isn't used: a Run Command cut off by its own reboot
    // couldn't be told from one that failed. An agent not back within its time is logged, and the platform fails a reboot
    // that doesn't come back.
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (vm, ct) =>
            {
                await work.ReportAsync(MachinePhases.Rebooting, $"Restarting {vm.Name} through Azure.", ct);
                await cloud.RestartAsync(vm.Name, ct);
                logger.LogInformation("Restarted {Vm} for harness {Harness}: {Size} in {Region}.", vm.Name, vm.HarnessTag, vm.Size, vm.Region);
                if (!await this.AgentAsync(vm, ct))
                {
                    logger.LogWarning("{Vm}'s VM agent did not report ready within {Minutes} minutes of its restart: its machine is read at its next read.", vm.Name, AgentTimeout.TotalMinutes);
                }
            },
            cancellationToken);

    // Machine work on a harness's VM, under its lock: the work names the harness, whose VM must be there and running, its
    // agent ready. A stopped harness's VM is deallocated, and isn't started for its machine's sake (ADR-0036, ADR-0043).
    private async Task WorkAsync(IMachineWorkReporter work, Func<HarnessVm, CancellationToken, Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Machine.Of(work.Assignment).Harness is not { } harness || !Guid.TryParseExact(harness, "N", out _))
        {
            throw new WorkFailedException($"This supervisor's machines are its harnesses' VMs, not {work.Assignment.Named}'s: nothing was run.");
        }

        await this.HoldingAsync(harness, async () =>
        {
            var vm = await this.FindAsync(harness, cancellationToken) ?? throw None(harness);
            if (vm.Power is not (VmPower.Running or VmPower.Starting))
            {
                throw new WorkFailedException($"{vm.Name} is {vm.Power.ToString().ToLowerInvariant()}: its harness is stopped, and its machine is worked on when it runs again.");
            }

            if (!await this.AgentAsync(vm, cancellationToken))
            {
                throw new WorkFailedException($"{vm.Name}'s VM agent did not report ready within {AgentTimeout.TotalMinutes:0} minutes.");
            }

            await act(vm, cancellationToken);
            return 0;
        }, cancellationToken);
    }

    // R4, R5, R10, R11: a VM made when there is none, else found and started; then Setup's deploy; then deallocated when
    // the target is stopped. Under supervisor custody (feature 0031 R6, feature 0010 R23): the key first, then the VM;
    // the key is read only for an install, and sealed to the VM there. A restore reads another harness's key, which must
    // be there before the VM is made, and makes none (feature 0036 R5).
    private async Task DeployOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var key = SetupActions.KeyNameOf(work);
        var version = SetupActions.RequireVersion(work);
        var held = work.Assignment.Custody == WorkAssignment.SupervisorCustody;
        if (held && key != harness)
        {
            await this.UseKeyAsync(work, harness, key, cancellationToken);
        }
        else if (held)
        {
            await this.KeepKeyAsync(work, harness, cancellationToken);
        }

        var vm = await this.FindAsync(harness, cancellationToken);
        if (vm is null)
        {
            vm = await this.MakeAsync(work, harness, version, cancellationToken);
        }
        else
        {
            vm = await this.RunningAsync(vm, cancellationToken);
        }

        var actions = this.Actions(vm);
        await this.ReadyAsync(work, vm, actions, cancellationToken);
        var status = await actions.StatusAsync(harness, cancellationToken);
        var storeKey = held && SetupActions.Installs(status, version) ? new HeldKey(await keys.ReadAsync(harness, key, cancellationToken)) : null;
        await actions.DeployAsync(work, status, cancellationToken, storeKey);
        await this.LeaveAsync(work, vm, cancellationToken);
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

    private async Task UpdateOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (vm, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.UpdateAsync(work, status, cancellationToken);
        await this.LeaveAsync(work, vm, cancellationToken);
    }

    private async Task RestartOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.ServiceAsync(work, status, "restart", cancellationToken);
    }

    private async Task StartOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.ServiceAsync(work, status, "start", cancellationToken);
    }

    // R11: a VM deallocated is stopped already; one powered off but allocated is deallocated; otherwise Setup stops the
    // gateway, then the VM is deallocated.
    private async Task StopOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var vm = await this.FindAsync(harness, cancellationToken) ?? throw None(harness);
        switch (vm.Power)
        {
            case VmPower.Deallocated:
                await work.ReportAsync(WorkPhases.Stopped, $"{vm.Name} is deallocated.", Reference(vm), cancellationToken);
                return;
            case VmPower.Stopped:
                await this.DeallocateAsync(vm, cancellationToken);
                await work.ReportAsync(WorkPhases.Stopped, $"{vm.Name} is deallocated.", Reference(vm), cancellationToken);
                return;
        }

        vm = await this.RunningAsync(vm, cancellationToken);
        var actions = this.Actions(vm);
        await actions.ServiceAsync(work, await actions.StatusAsync(harness, cancellationToken), "stop", cancellationToken);
        await this.DeallocateAsync(vm, cancellationToken);
    }

    // R12: the VM deleted, its disk, NIC and address with it, whatever KeepData says; the region's network stays. Then the
    // harness's key, if it has one, and its grants (feature 0031 R10), whatever its custody; the key by its key name, and
    // kept when the assignment says (feature 0036 R7).
    private async Task RemoveOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        if (await this.FindAsync(harness, cancellationToken) is not { } vm)
        {
            var noKey = await this.ForgetKeyAsync(work, harness, cancellationToken);
            await work.ReportAsync(WorkPhases.Gone, $"There is no VM for harness {harness} in {options.ResourceGroup}{noKey}.", cancellationToken: cancellationToken);
            return;
        }

        await work.ReportAsync(WorkPhases.Removing, $"Deleting {vm.Name}, with its disk, network interface and address.", Reference(vm), cancellationToken);
        await this.DeleteAsync(vm, cancellationToken);
        var key = await this.ForgetKeyAsync(work, harness, cancellationToken);
        await work.ReportAsync(WorkPhases.Gone, $"{vm.Name} is deleted, with its disk, network interface and address{key}.", cancellationToken: cancellationToken);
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

    // An action, under its harness's VM's lock.
    private async Task ActAsync(IWorkReporter work, Func<IWorkReporter, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        await this.HoldingAsync(harness, async () =>
        {
            await action(work, cancellationToken);
            return 0;
        }, cancellationToken);
    }

    // Holds the lock of the harness's VM (32 hexadecimal digits) while it runs.
    private async Task<T> HoldingAsync<T>(string harness, Func<Task<T>> run, CancellationToken cancellationToken)
    {
        var held = this.locks.GetOrAdd(harness, _ => new SemaphoreSlim(1, 1));
        await held.WaitAsync(cancellationToken);
        try
        {
            return await run();
        }
        finally
        {
            held.Release();
        }
    }

    private static WorkFailedException None(string harness) =>
        new($"There is no VM for harness {harness}: deploy it first.");

    private static string Reference(HarnessVm vm) => $"{vm.Name} ({vm.Region}, {vm.Size})";

    private static bool Runs(IWorkReporter work) => work.Assignment.Target?.Run != "stopped";

    // The harness's VM, found running and ready, and what Setup holds of the harness on it: for every action but deploy,
    // remove and stop, which fail when there is no VM.
    private async Task<(HarnessVm Vm, SetupActions Actions, GatewayStatus Status)> ReachAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var vm = await this.FindAsync(harness, cancellationToken) ?? throw None(harness);
        vm = await this.RunningAsync(vm, cancellationToken);
        var actions = this.Actions(vm);
        await this.ReadyAsync(work, vm, actions, cancellationToken);
        return (vm, actions, await actions.StatusAsync(harness, cancellationToken));
    }

    // R4: the VM of the harness's name, refused unless it is tagged as the harness's.
    private async Task<HarnessVm?> FindAsync(string harness, CancellationToken cancellationToken)
    {
        var vm = await cloud.FindAsync(NameOf(harness), cancellationToken);
        if (vm is not null && vm.HarnessTag != harness)
        {
            logger.LogWarning(
                "{Vm} in {Group} is tagged {Tag}={Value}, not harness {Harness}: it is not acted on.", vm.Name, options.ResourceGroup, HarnessTag, vm.HarnessTag ?? "(none)", harness);
            throw new WorkFailedException($"{vm.Name} in {options.ResourceGroup} is not this harness's VM: nothing was done.");
        }

        return vm;
    }

    // R4, R5, R6: the type the assignment's size is, the region's network, then the VM in one request.
    private async Task<HarnessVm> MakeAsync(IWorkReporter work, string harness, string version, CancellationToken cancellationToken)
    {
        var declared = work.Environment ?? throw new WorkFailedException("The assignment names no environment to make the harness's VM in.");
        var region = RegionOf(declared);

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
        var userData = CloudInit.Render(VmBundles.Choose(work, version, rid));

        var name = NameOf(harness);
        var trustedLaunch = await sizes.TrustedLaunchAsync(region, type, cancellationToken);
        var reference = $"{name} ({region}, {type}, {(trustedLaunch ? "TPM" : "no TPM")})";
        await work.ReportAsync(WorkPhases.Provisioning, $"Making {name}, {type} in {region}.", reference, cancellationToken);
        await cloud.EnsureNetworkAsync(region, cancellationToken);

        HarnessVm vm;
        try
        {
            vm = await cloud.CreateAsync(new VmRequest(name, harness, region, type, architecture, userData, trustedLaunch), cancellationToken);
        }
        catch (WorkFailedException)
        {
            // a VM Azure began and failed (an allocation refused) is not left behind; one refused outright isn't there
            if (await cloud.FindAsync(name, CancellationToken.None) is { } begun && begun.HarnessTag == harness)
            {
                await cloud.DeleteAsync(name, CancellationToken.None);
            }

            throw;
        }

        logger.LogInformation("Made {Vm} for harness {Harness}: {Size} in {Region}, {Tpm}.", name, harness, type, region, trustedLaunch ? "with a vTPM" : "with no TPM");
        if (!trustedLaunch)
        {
            logger.LogWarning("{Vm} has no TPM: {Size} can't have Trusted Launch, so harness {Harness}'s machine is a weak host, whose disk alone opens its store (ADR-0058).", name, type, harness);
        }
        await work.ReportAsync(WorkPhases.Provisioning, $"{name} is made; waiting for its agent and bootstrap.", reference, cancellationToken);
        return vm;
    }

    // R11: a VM found anything but running is started.
    private async Task<HarnessVm> RunningAsync(HarnessVm vm, CancellationToken cancellationToken)
    {
        if (vm.Power is VmPower.Running or VmPower.Starting)
        {
            return vm;
        }

        await cloud.StartAsync(vm.Name, cancellationToken);
        logger.LogInformation("Started {Vm} for harness {Harness}: {Size} in {Region}.", vm.Name, vm.HarnessTag, vm.Size, vm.Region);
        return vm with { Power = VmPower.Running };
    }

    // R7: the VM's agent ready, then cloud-init done. A bootstrap that failed where Setup holds nothing of the harness
    // deletes the VM, so the next attempt makes it again; one that failed where something is installed is logged and the
    // action goes on.
    private async Task ReadyAsync(IWorkReporter work, HarnessVm vm, SetupActions actions, CancellationToken cancellationToken)
    {
        if (!await this.AgentAsync(vm, cancellationToken))
        {
            throw new WorkFailedException($"{vm.Name}'s VM agent did not report ready within {AgentTimeout.TotalMinutes:0} minutes.");
        }

        var bootstrap = await cloud.RunAsync(vm.Name, ReadyScript, new Dictionary<string, string>(), new Dictionary<string, string>(), BootstrapTimeout, cancellationToken);
        if (bootstrap.TimedOut)
        {
            throw new WorkFailedException($"{vm.Name}'s bootstrap did not finish within {BootstrapTimeout.TotalMinutes:0} minutes.");
        }

        if (bootstrap.ExitCode is 0 or 2)
        {
            return;
        }

        var harness = SetupActions.HarnessOf(work);
        var said = bootstrap.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
        var held = await HeldAsync(actions, harness, cancellationToken);
        if (held is { Exists: true })
        {
            logger.LogWarning("{Vm}'s bootstrap failed ({Said}), but it holds {Held} of harness {Harness}: going on.", vm.Name, said, held.Description, harness);
            return;
        }

        logger.LogWarning("{Vm}'s bootstrap failed ({Said}) and it holds nothing of harness {Harness}: deleting it.", vm.Name, said, harness);
        await this.DeleteAsync(vm, cancellationToken);
        throw new WorkFailedException($"{vm.Name}'s bootstrap failed ({said}), so it was deleted: the next attempt makes it again.");
    }

    // R7: whether the VM's agent reports ready within its time, asked every AgentPoll.
    private async Task<bool> AgentAsync(HarnessVm vm, CancellationToken cancellationToken)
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

    // What Setup holds of the harness, or none when there is no launcher to ask (a bootstrap that placed none).
    private static async Task<GatewayStatus?> HeldAsync(SetupActions actions, string harness, CancellationToken cancellationToken)
    {
        try
        {
            return await actions.StatusAsync(harness, cancellationToken);
        }
        catch (WorkFailedException)
        {
            return null;
        }
    }

    // R11: a harness left stopped has its VM deallocated, after Setup has stopped the gateway.
    private async Task LeaveAsync(IWorkReporter work, HarnessVm vm, CancellationToken cancellationToken)
    {
        if (!Runs(work))
        {
            await this.DeallocateAsync(vm, cancellationToken);
        }
    }

    private async Task DeallocateAsync(HarnessVm vm, CancellationToken cancellationToken)
    {
        await cloud.DeallocateAsync(vm.Name, cancellationToken);
        logger.LogInformation("Deallocated {Vm} for harness {Harness}: {Size} in {Region}.", vm.Name, vm.HarnessTag, vm.Size, vm.Region);
    }

    private async Task DeleteAsync(HarnessVm vm, CancellationToken cancellationToken)
    {
        await cloud.DeleteAsync(vm.Name, cancellationToken);
        logger.LogInformation("Deleted {Vm} for harness {Harness}: {Size} in {Region}.", vm.Name, vm.HarnessTag, vm.Size, vm.Region);
    }

    // Setup's decisions over the launcher and bundles of the harness's VM (ADR-0030). The launcher runs no sudo, so the only
    // refusal it can report is a launcher that isn't there (exit 127): a bootstrap that didn't place it.
    private SetupActions Actions(HarnessVm vm) =>
        new(
            new RunCommandLauncher(cloud, vm.Name, logger),
            new VmBundles(new AzureScripts(cloud, vm.Name), RidOf(vm.Architecture), logger),
            logger,
            sudoRefused: $"There is no launcher on {vm.Name} ({SetupActions.LauncherPath}): its bootstrap didn't place it. Remove the harness and deploy it again.");

    private static string RidOf(string architecture) =>
        architecture switch
        {
            "x64" => "linux-x64",
            "arm64" => "linux-arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 VMs, not {architecture}."),
        };
}
