using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp;

// The provider gcp (feature 0051): a Compute Engine VM per machine the platform names (feature 0061, ADR-0075) in the
// group's project (ADR-0069), with no external address, reaching out through its region's Cloud NAT (ADR-0070),
// bootstrapped by its startup script (ADR-0089) and driven by Setup over SSH as the supervisor's OS Login user
// (ADR-0068). The platform runs each machine's lifecycle as machine work: provision makes the VM, machine-<id>,
// labelled cogito-machine=<id> and tagged cogito-machine, at the machine's size with the provision's bundle (ADR-0077),
// in its environment's region alone, its zones tried in turn (ADR-0072); start starts it; stop stops it; deprovision
// deletes it. Harness work acts on one harness's gateway on its machine's VM alone, and never makes, starts, stops or
// deletes it: on a machine with no VM it fails, but remove, which forgets the harness's key; on a VM that isn't running
// it fails. Every action finds the machine's VM across its region's zones by its label, its zone never stored, and acts
// on it only when it is labelled as the machine's and named for it; then Setup's status decides the rest
// (SetupActions), so each is safe to repeat. Work on one machine, of either kind, and its reads, run one at a time
// under the machine's lock (MachineLocks); work on different machines runs at once. Each VM is read with Setup's
// machine-status when it runs, and not read when it doesn't. A harness whose owner chose its supervisor's custody has
// its key made in Secret Manager before its first install, read by the supervisor at each install and sealed to the VM
// (R14, ADR-0056): the VM has no service account and reads no secret, so two harnesses on it never read each other's
// key. The connection key goes on SSH's standard input. VMs are Debian 13 with Shielded VM's vTPM where the image
// allows it.
internal sealed class GcpProvider(
    IGcpCloud cloud,
    ProviderContext context,
    GcpOptions options,
    GcpSizes sizes,
    GcpZones zones,
    GcpSsh ssh,
    SecretManagerHarnessKeys keys,
    ILogger logger,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider, IMachineLogs
{
    // Feature 0061 R12: a machine's VM's label and network tag.
    public const string MachineLabel = "cogito-machine";

    // The label on a harness's key in Secret Manager, which keeps its name and label (feature 0061): a VM is a machine's.
    public const string HarnessLabel = "cogito-harness";

    // R9: how long a VM's host key and an SSH login are waited for, and how often they are tried.
    public static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan LoginPoll = TimeSpan.FromSeconds(10);

    // How long one login attempt may take while waiting.
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    // R9: how long the bootstrap is waited for.
    public static readonly TimeSpan BootstrapTimeout = TimeSpan.FromMinutes(15);

    // R9, R16: what a login runs, which says which boot the VM is in, so that a reboot can be told to have happened.
    public const string BootScript = "cat /proc/sys/kernel/random/boot_id";

    // R16: the reboot, as Setup's machine-reboot isn't used: a command cut off by its own reboot couldn't be told from one
    // that failed.
    public const string RebootScript = "sudo -n systemctl reboot";

    // What logs --latest is given (feature 0088, ADR-0097): an SSH session carries the whole output, so what the protocol's
    // answer carries, less room for the lines before the last.
    public const int MaxLogBytes = 23_000;

    private readonly TimeProvider time = time ?? TimeProvider.System;

    // Feature 0061 R8: a lock per machine, taken by its harnesses' actions, its machine work and its reads alike, so that
    // Setup runs one target at a time on it (launcher contract 2.2).
    private readonly MachineLocks locks = new();

    // the project's number, once Resource Manager has said (ADR-0065)
    private string? number;

    public string Kind => GcpRegistration.Name;

    // its harnesses' data is on their machines (#65)
    public bool KeepsHarnessDataOnItsVolume => false;

    // A machine's VM (ADR-0075): machine-<id>.
    public static string NameOf(string machine) => $"machine-{machine}";

    // R19: an environment's location (ADR-0064, ADR-0065): the project's number and the region, so that a supervisor of
    // another project is in another environment; the number is asked once, and asked again while it cannot be.
    public async Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        this.number ??= await cloud.ProjectNumberAsync(cancellationToken);
        return Locations.OfScope(this.Kind, this.number, RegionOf(environment));
    }

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        sizes.GetAsync(RegionOf(environment), cancellationToken);

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        new GcpPreflight(cloud, options, context.Catalogue, sizes, this.time).RunAsync(cancellationToken);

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

    // Feature 0088 R5, ADR-0096: the machine's latest logs, or a harness's on it, over an SSH session of their own, which
    // runs beside any other, never under the machine's lock. A VM not there, not running or publishing no host key yet is
    // unreachable, with nothing run; one held at a location no environment is, or that can't be found, is failed.
    public async Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (await this.RegionOfAsync(machine, cancellationToken) is not { } region)
        {
            return MachineLogs.Failed($"Machine {machine.Id} is held at the location {machine.Location}, which is none of this supervisor's environments.");
        }

        MachineVm? vm;
        try
        {
            vm = await this.FindAsync(region, machine.Id, cancellationToken);
        }
        catch (WorkFailedException failed)
        {
            return MachineLogs.Failed(failed.Message);
        }

        if (vm is null)
        {
            return MachineLogs.Unreachable($"There is no server for machine {machine.Id} in {region}.");
        }

        if (vm.State != VmState.Running)
        {
            return MachineLogs.Unreachable($"{vm.Name} is {vm.State.ToString().ToLowerInvariant()}: it can't be read until it runs.");
        }

        if (await cloud.HostKeyAsync(vm, cancellationToken) is null)
        {
            return MachineLogs.Unreachable($"{vm.Name} publishes no host key yet: nothing can be run on it.");
        }

        return await this.Actions(vm).LatestLogsAsync(harness, MaxLogBytes, cancellationToken);
    }

    // R16: what Setup's machine-status says the machine's VM is, under the machine's lock; none for a VM that isn't there
    // or isn't running, or that publishes no host key yet, which can't be reached. Its region is the one whose location
    // the machine is held at.
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return await this.locks.HoldingAsync(machine.Id, async () =>
        {
            if (await this.RegionOfAsync(machine, cancellationToken) is not { } region)
            {
                logger.LogDebug("Machine {Machine} is held at a location no environment of this supervisor is: {Vm} is not read.", machine.Id, NameOf(machine.Id));
                return null;
            }

            var vm = await this.FindAsync(region, machine.Id, cancellationToken);
            if (vm is not { State: VmState.Running })
            {
                logger.LogDebug(
                    "{Vm} for machine {Machine} is {State}: it is not read.", NameOf(machine.Id), machine.Id, vm?.State.ToString().ToLowerInvariant() ?? "not there");
                return null;
            }

            if (await cloud.HostKeyAsync(vm, cancellationToken) is null)
            {
                logger.LogDebug("{Vm} publishes no host key yet: machine {Machine} is not read.", vm.Name, machine.Id);
                return null;
            }

            return await this.Actions(vm).MachineStatusAsync(cancellationToken);
        }, cancellationToken);
    }

    // R6, ADR-0077: provision. A VM there and labelled as the machine's is started if it must be, its login and bootstrap
    // waited for, and is done; otherwise it is made at the provision's size in its environment's region, in the region's
    // zones in turn (ADR-0072), bootstrapped with the bundle for its architecture, and waited for. A VM made now that can't
    // be logged in to, or whose bootstrap failed, is deleted, so the next attempt makes it again.
    public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (region, ct) =>
            {
                var version = work.Assignment.Version is { Length: > 0 } current
                    ? current
                    : throw new WorkFailedException("No version is current: the platform's owner makes one current, and the machine is provisioned with it.");

                var vm = await this.FindAsync(region, work.Machine.Id, ct);
                var made = vm is null;
                if (vm is null)
                {
                    vm = await this.MakeAsync(work, region, version, ct);
                }
                else
                {
                    await work.ReportAsync(MachinePhases.Provisioning, $"{vm.Name} is there already, in {vm.Zone}; waiting up to {LoginTimeout.TotalMinutes:0} minutes for its login, then checking its bootstrap.", ct);
                    vm = await this.RunningAsync(vm, ct);
                }

                await this.ReadyAsync(work, vm, made, ct);
                await work.ReportAsync(MachinePhases.Provisioning, $"{vm.Name} is made and bootstrapped: {vm.Type} in {vm.Zone}, {(vm.Tpm ? "with a vTPM" : "with no TPM")}.", ct);
            },
            cancellationToken);

    // R6: start. The machine's VM started in its zone (done when it runs), and a login waited for. Each gateway on it left
    // running comes back by its own service (launcher contract 2.6). A start refused for capacity fails, and the VM is
    // never made again elsewhere (ADR-0072).
    public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (region, ct) =>
            {
                var vm = await this.FindAsync(region, work.Machine.Id, ct) ?? throw NoServer(work.Machine.Id);
                await work.ReportAsync(MachinePhases.Starting, vm.State is VmState.Running ? $"{vm.Name} is running already; waiting up to {LoginTimeout.TotalMinutes:0} minutes for its login." : $"Starting {vm.Name} in {vm.Zone}; waiting up to {LoginTimeout.TotalMinutes:0} minutes for its login.", ct);
                vm = await this.RunningAsync(vm, ct);
                if (await this.LoginAsync(vm, null, ct) is null)
                {
                    throw await this.NoLoginAsync(vm, $"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.", ct);
                }
            },
            cancellationToken);

    // R6, ADR-0075 (superseding ADR-0036): stop. The machine's VM stopped, so that it costs no compute; done when it is.
    public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (region, ct) =>
            {
                var vm = await this.FindAsync(region, work.Machine.Id, ct) ?? throw NoServer(work.Machine.Id);
                if (vm.State == VmState.Stopped)
                {
                    await work.ReportAsync(MachinePhases.Stopping, $"{vm.Name} is stopped already.", ct);
                    return;
                }

                await work.ReportAsync(MachinePhases.Stopping, $"Stopping {vm.Name} in {vm.Zone}.", ct);
                await Steps.CloudAsync("gcp stop", $"{vm.Name} {vm.Zone}", () => cloud.StopAsync(vm, ct));
                logger.LogInformation("Stopped {Vm} for machine {Machine}: {Type} in {Zone}.", vm.Name, work.Machine.Id, vm.Type, vm.Zone);
            },
            cancellationToken);

    // R6, R15: deprovision. The machine's VM deleted with its disk, whatever it holds; the region's router and NAT stay.
    // Done when there is none.
    public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (region, ct) =>
            {
                if (await this.FindAsync(region, work.Machine.Id, ct) is not { } vm)
                {
                    await work.ReportAsync(MachinePhases.Removing, $"There is no {NameOf(work.Machine.Id)} in {region}: it is deleted already.", ct);
                    return;
                }

                await work.ReportAsync(MachinePhases.Removing, $"Deleting {vm.Name} in {vm.Zone}, with its disk.", ct);
                await this.DeleteAsync(vm, ct);
            },
            cancellationToken);

    // ADR-0044: maintain, Setup's machine-configure on the machine's running VM, under its lock.
    public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(work, (vm, ct) => this.Actions(vm).MachineConfigureAsync(work, ct), cancellationToken);

    // ADR-0044: update, Setup's machine-update on the machine's running VM, under its lock.
    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(work, (vm, ct) => this.Actions(vm).MachineUpdateAsync(work, ct), cancellationToken);

    // R16: reboot, systemctl reboot over SSH (Compute Engine's reset is a hard reset); then a login waited for in a boot
    // other than the one before, so that the machine can be read. A VM not back within its time is logged, and the
    // platform fails a reboot that doesn't come back.
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(
            work,
            async (vm, ct) =>
            {
                await work.ReportAsync(MachinePhases.Rebooting, $"Rebooting {vm.Name} in {vm.Zone}; waiting up to {LoginTimeout.TotalMinutes:0} minutes for its login.", ct);
                var before = await this.LoginStepAsync(vm, null, ct)
                    ?? throw await this.NoLoginAsync(vm, $"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.", ct);
                var started = Steps.Now;
                try
                {
                    var reboot = await ssh.RunAsync(vm, "the reboot", RebootScript, null, ProbeTimeout, ct);
                    Steps.ScriptRan("gcp reboot", vm.Name, started, reboot.ExitCode, reboot.Output, reboot.TimedOut, false);
                }
                catch (WorkFailedException cut)
                {
                    // the session ends with the machine
                    Steps.Threw(Steps.Script, "gcp reboot", vm.Name, started, cut);
                    logger.LogDebug("{Vm}'s reboot ended its session: {Message}", vm.Name, cut.Message);
                }

                logger.LogInformation("Rebooted {Vm} for machine {Machine}: {Type} in {Zone}.", vm.Name, work.Machine.Id, vm.Type, vm.Zone);
                if (await this.LoginStepAsync(vm, before, ct) is null)
                {
                    logger.LogWarning(
                        "{Vm} could not be logged in to within {Minutes} minutes of its reboot: machine {Machine} is read at its next read.", vm.Name, LoginTimeout.TotalMinutes, work.Machine.Id);
                }
            },
            cancellationToken);

    // Machine work, under the machine's lock, in its environment's region.
    private Task WorkAsync(IMachineWorkReporter work, Func<string, CancellationToken, Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var region = RegionOf(work.Environment, work.Machine.Id);
        return this.locks.HoldingAsync(work.Machine.Id, () => act(region, cancellationToken), cancellationToken);
    }

    // Machine work on the machine's VM, which must be there and running, and reachable: a stopped machine isn't started
    // for its upkeep's sake.
    private Task WorkOnRunningAsync(IMachineWorkReporter work, Func<MachineVm, CancellationToken, Task> act, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (region, ct) =>
            {
                var vm = await this.RunningVmAsync(region, work.Machine.Id, ct);
                await act(vm, ct);
            },
            cancellationToken);

    // R5, R14: Setup's deploy on the machine's running VM. Under supervisor custody, the key kept or made in Secret Manager,
    // read only for an install and sealed to the VM there (ADR-0056); a restore reads another harness's key, which must be
    // there, and makes none (feature 0036 R5). No other harness's gateway on the VM is touched.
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

    // R14: the harness's key in Secret Manager, kept or made; its value is never seen here.
    private async Task KeepKeyAsync(IWorkReporter work, string harness, CancellationToken cancellationToken)
    {
        var name = SecretManagerHarnessKeys.NameOf(harness);
        await work.ReportAsync(WorkPhases.Provisioning, $"Keeping harness {harness}'s store key, {name}, in Secret Manager in {keys.Project}.", cancellationToken: cancellationToken);
        if (await keys.EnsureAsync(harness, cancellationToken))
        {
            logger.LogInformation("Made harness {Harness}'s store key, {Secret}, in Secret Manager in {Project}.", harness, name, keys.Project);
        }
    }

    // Feature 0036 R5: another harness's key, which this one reads, found in Secret Manager; never made.
    private async Task UseKeyAsync(IWorkReporter work, string harness, string key, CancellationToken cancellationToken)
    {
        var name = SecretManagerHarnessKeys.NameOf(key);
        await keys.RequireAsync(harness, key, cancellationToken);
        await work.ReportAsync(
            WorkPhases.Provisioning, $"Using harness {harness}'s store key, {name}, in Secret Manager in {keys.Project}; none is made.", cancellationToken: cancellationToken);
        logger.LogInformation("Harness {Harness} reads the store key {Secret} in Secret Manager in {Project}.", harness, name, keys.Project);
    }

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

    // R5, R15: the harness's gateway uninstalled or purged on the machine's running VM, the VM kept; then the harness's key,
    // if it has one, whatever its custody, by its key name, kept when the assignment says (feature 0036 R7). A machine with
    // no VM (deprovisioned first) holds nothing of the harness: its key alone is forgotten.
    private async Task RemoveOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var machine = work.Machine.Id;
        if (await this.FindAsync(RegionOf(work.Environment, machine), machine, cancellationToken) is null)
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

    // R15: the harness's key deleted, unless the assignment keeps it (feature 0036 R7); what the gone report adds.
    private async Task<string> ForgetKeyAsync(IWorkReporter work, string harness, CancellationToken cancellationToken)
    {
        var key = SetupActions.KeyNameOf(work);
        var secret = SecretManagerHarnessKeys.NameOf(key);
        if (work.Assignment.KeepKey)
        {
            logger.LogInformation("Kept harness {Harness}'s store key, {Secret}, in Secret Manager in {Project}.", harness, secret, keys.Project);
            return $", and its store key, {secret}, is kept";
        }

        if (!await keys.DeleteAsync(key, cancellationToken))
        {
            return string.Empty;
        }

        logger.LogInformation("Deleted harness {Harness}'s store key, {Secret}, from Secret Manager in {Project}.", harness, secret, keys.Project);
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

    // The region of the machine's environment (ADR-0064), which the supervisor resolved from where it holds the machine.
    private static string RegionOf(ConfiguredEnvironment? environment, string machine) =>
        environment is { } declared
            ? RegionOf(declared)
            : throw new WorkFailedException($"Machine {machine} is in no environment this supervisor declares: nothing was done.");

    // a cloud environment's region, which its configuration names
    private static string RegionOf(ConfiguredEnvironment environment) =>
        environment.Region ?? throw new InvalidOperationException("A gcp environment is configured with its region.");

    // The region of the environment whose location the machine is held at; null: none this supervisor declares.
    private async Task<string?> RegionOfAsync(Machine machine, CancellationToken cancellationToken)
    {
        foreach (var environment in context.Catalogue.Environments)
        {
            if (await this.LocationAsync(environment, cancellationToken) == machine.Location)
            {
                return RegionOf(environment);
            }
        }

        return null;
    }

    // The machine's VM, there and running, and reachable.
    private async Task<MachineVm> RunningVmAsync(string region, string machine, CancellationToken cancellationToken)
    {
        var vm = await this.FindAsync(region, machine, cancellationToken) ?? throw NoServer(machine);
        if (vm.State is not (VmState.Running or VmState.Provisioning))
        {
            throw new WorkFailedException(
                vm.State is VmState.Stopped or VmState.Stopping
                    ? $"{vm.Name} is stopped: the platform starts it first."
                    : $"{vm.Name} in {vm.Zone} is not running: the platform starts it first.");
        }

        if (await this.LoginAsync(vm, null, cancellationToken) is null)
        {
            throw await this.NoLoginAsync(vm, $"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.", cancellationToken);
        }

        return vm;
    }

    // R5: the machine's VM, there, running and reachable, and what Setup holds of the harness on it.
    private async Task<(MachineVm Vm, SetupActions Actions, GatewayStatus Status)> ReachAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var vm = await this.RunningVmAsync(RegionOf(work.Environment, work.Machine.Id), work.Machine.Id, cancellationToken);
        var actions = this.Actions(vm);
        return (vm, actions, await actions.StatusAsync(harness, cancellationToken));
    }

    // R4, feature 0061 R12: the machine's VM in the region, refused unless it is labelled as the machine's and named for it.
    private async Task<MachineVm?> FindAsync(string region, string machine, CancellationToken cancellationToken)
    {
        var vm = await cloud.FindAsync(region, machine, cancellationToken);
        if (vm is not null && (vm.Machine != machine || vm.Name != NameOf(machine)))
        {
            logger.LogWarning(
                "{Vm} in {Zone} is labelled {Label}={Labelled}, not machine {Machine}'s {Name}: it is not acted on.",
                vm.Name, vm.Zone, MachineLabel, vm.Machine ?? "(none)", machine, NameOf(machine));
            throw new WorkFailedException(
                vm.Machine != machine
                    ? $"{vm.Name} in {vm.Zone} is labelled {MachineLabel}={vm.Machine ?? "(none)"}, not machine {machine}'s: nothing was done."
                    : $"{vm.Name} in {vm.Zone} is labelled {MachineLabel}={machine}, but machine {machine}'s VM is {NameOf(machine)}: nothing was done.");
        }

        return vm;
    }

    // R4, R5, R6, R8, ADR-0077: the type the provision's size is, the VPC and the region's NAT, then the VM in the first of
    // the region's zones with capacity, bootstrapped with the provision's bundle for the type's architecture.
    private async Task<MachineVm> MakeAsync(IMachineWorkReporter work, string region, string version, CancellationToken cancellationToken)
    {
        var machine = work.Machine.Id;
        var declared = work.Environment ?? throw new WorkFailedException($"Machine {machine} is in no environment this supervisor declares: nothing was made.");

        var types = await sizes.GetAsync(region, cancellationToken);
        var size = work.Assignment.Size;
        if (CatalogueComposer.TypeOf(declared, size, types) is not { } typeName
            || await sizes.TypeAsync(region, typeName, cancellationToken) is not { } type)
        {
            throw new WorkFailedException(
                declared.Sizes.FirstOrDefault(listed => listed.Key == size) is { } listed
                    ? $"{region}'s size {size} is {listed.Type}, which no zone of {region} offers: nothing was made."
                    : size is null
                        ? $"{region} has no default size: nothing was made."
                        : $"{region} offers no size \"{size}\": nothing was made.");
        }

        var architecture = type.Type.Specification.Architecture;
        var startup = MachineBootstrap.Render(VmBundles.Choose(version, work.Assignment.Bundles, RidOf(architecture)));
        var name = NameOf(machine);
        await work.ReportAsync(MachinePhases.Provisioning, $"Making {name}, {type.Type.Type} in {region}.", cancellationToken);

        if (!await cloud.NetworkExistsAsync(cancellationToken))
        {
            throw new WorkFailedException(
                $"The project {options.Project} has no VPC cogito: deploy/gcp's template makes the VPC cogito and its SSH rule (ADR-0070). Nothing was made.");
        }

        if (await cloud.EnsureNatAsync(region, cancellationToken))
        {
            logger.LogInformation("Made the router and NAT cogito-{Region} for {Region}'s VMs.", region, region);
        }

        var vm = await zones.CreateAsync(work, new VmRequest(machine, region, type.Type.Type, architecture, startup), type, cancellationToken);
        logger.LogInformation(
            "Made {Vm} for machine {Machine}: {Type} in {Zone}, {Tpm}.", name, machine, vm.Type, vm.Zone, vm.Tpm ? "with a vTPM" : "with no TPM");
        if (!vm.Tpm)
        {
            logger.LogWarning(
                "{Vm} has no TPM: {Type} or its image has no Shielded VM, so machine {Machine} is a weak host, whose disk alone opens its stores (ADR-0058).",
                name, vm.Type, machine);
        }

        await work.ReportAsync(MachinePhases.Provisioning, $"{name} is made in {vm.Zone}; waiting up to {LoginTimeout.TotalMinutes:0} minutes for its login.", cancellationToken);
        return vm;
    }

    // R13: a VM found stopped (or stopping) is started in its zone, its stopping waited out first; a start refused for
    // capacity fails the work, and it is never made again elsewhere (ADR-0072).
    private async Task<MachineVm> RunningAsync(MachineVm vm, CancellationToken cancellationToken)
    {
        if (vm.State is VmState.Running or VmState.Provisioning)
        {
            return vm;
        }

        if (vm.State is not (VmState.Stopped or VmState.Stopping))
        {
            throw new WorkFailedException($"{vm.Name} in {vm.Zone} is {vm.State.ToString().ToLowerInvariant()}: it can't be started.");
        }

        await Steps.CloudAsync("gcp start", $"{vm.Name} {vm.Zone}", () => cloud.StartAsync(vm, cancellationToken));
        logger.LogInformation("Started {Vm} for machine {Machine}: {Type} in {Zone}.", vm.Name, vm.Machine, vm.Type, vm.Zone);
        return vm with { State = VmState.Running };
    }

    // R9: a login, then its bootstrap done. A VM made now that is never reachable, or whose bootstrap failed, is deleted, so
    // the next attempt makes it again; the platform provisions a machine before any harness is deployed on it. A VM found
    // there already may hold harnesses, so it is kept, and the work fails. A host key other than the one published fails
    // at once. Before either fails, what the VM wrote is read and logged in full, and its last lines end the failure
    // (#44): its serial port's output when it can't be logged in to, else the bootstrap's status and the end of its log.
    private async Task ReadyAsync(IMachineWorkReporter work, MachineVm vm, bool made, CancellationToken cancellationToken)
    {
        if (await this.LoginAsync(vm, null, cancellationToken) is null)
        {
            if (!made)
            {
                throw await this.NoLoginAsync(vm, $"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.", cancellationToken);
            }

            var unreachable = await this.NoLoginAsync(
                vm,
                $"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes of its making, so it was deleted: the next attempt makes it again.",
                cancellationToken);
            logger.LogWarning("{Vm} for machine {Machine} could not be logged in to within {Minutes} minutes of its making: deleting it.", vm.Name, vm.Machine, LoginTimeout.TotalMinutes);
            await this.DeleteAsync(vm, cancellationToken);
            throw unreachable;
        }

        var reached = $"{vm.Name} can be logged in to; waiting up to {BootstrapTimeout.TotalMinutes:0} minutes for its bootstrap.";
        logger.LogInformation("{Vm}: {Message}", vm.Name, reached);
        await work.ReportAsync(MachinePhases.Provisioning, reached, cancellationToken);

        var waited = Steps.Now;
        var bootstrap = await ssh.RunAsync(vm, "the bootstrap's wait", MachineBootstrap.ReadyScript, null, BootstrapTimeout, cancellationToken);
        Steps.ScriptRan("gcp bootstrap wait", null, waited, bootstrap.ExitCode, bootstrap.Output, bootstrap.TimedOut, false);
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
            logger.LogWarning("{Vm}'s bootstrap failed ({Said}): it was there already, and may hold machine {Machine}'s harnesses, so it is kept.", vm.Name, said, vm.Machine);
            throw new WorkFailedException(MachineOutput.EndingWith(
                $"{vm.Name}'s bootstrap failed ({said}); it was there already, and is kept: the platform deprovisions the machine and provisions it again.", written));
        }

        logger.LogWarning("{Vm}'s bootstrap failed ({Said}): deleting it, made now for machine {Machine}.", vm.Name, said, vm.Machine);
        await this.DeleteAsync(vm, cancellationToken);
        throw new WorkFailedException(MachineOutput.EndingWith($"{vm.Name}'s bootstrap failed ({said}), so it was deleted: the next attempt makes it again.", written));
    }

    // #44: a VM that can't be logged in to, as the failure saying so, ended by the last lines of its serial port's output,
    // all of which is logged; output that can't be read is logged and leaves the failure as it is.
    private async Task<WorkFailedException> NoLoginAsync(MachineVm vm, string failure, CancellationToken cancellationToken)
    {
        string output;
        try
        {
            output = await Steps.CloudReadAsync("gcp serial port output", $"{vm.Name} {vm.Zone}", () => cloud.SerialPortOutputAsync(vm, cancellationToken));
        }
        catch (WorkFailedException failed)
        {
            logger.LogWarning("{Vm}'s serial port could not be read: {Reason}", vm.Name, failed.Message);
            return new WorkFailedException(failure);
        }

        logger.LogWarning("{Vm} can't be logged in to. The end of its serial port's output:\n{Output}", vm.Name, MachineOutput.Written(output));
        return new WorkFailedException(MachineOutput.EndingWith(failure, output));
    }

    // #44: a bootstrap that failed or ran out of time: its status file, said already, and the end of its log, read
    // now over SSH, both logged; the end of the log is returned, empty when it couldn't be read.
    private async Task<string> BootstrapLogAsync(MachineVm vm, SshResult bootstrap, CancellationToken cancellationToken)
    {
        var log = string.Empty;
        var started = Steps.Now;
        try
        {
            var read = await ssh.RunAsync(vm, "the bootstrap's log", MachineBootstrap.LogScript, null, SetupActions.ReadTimeout, cancellationToken);
            Steps.ScriptRan("gcp bootstrap log", null, started, read.ExitCode, read.Output, read.TimedOut, false);
            log = read.TimedOut ? string.Empty : read.Output;
        }
        catch (WorkFailedException failed)
        {
            Steps.Threw(Steps.Script, "gcp bootstrap log", null, started, failed);
            logger.LogWarning("{Vm}'s bootstrap log could not be read: {Reason}", vm.Name, failed.Message);
        }

        logger.LogWarning(
            "{Vm}'s bootstrap did not succeed. Its status said:\n{Status}\nThe end of /var/log/cogito/bootstrap.log:\n{Log}",
            vm.Name,
            MachineOutput.Written(bootstrap.Output),
            MachineOutput.Written(log));
        return log;
    }

    // R9, R16: the VM's boot id once a login works (in a boot other than notBoot, when given) within its time, tried every
    // LoginPoll; null: none in time. A host key other than the one published is not waited out.
    private async Task<string?> LoginAsync(MachineVm vm, string? notBoot, CancellationToken cancellationToken)
    {
        var waited = this.time.GetTimestamp();
        while (true)
        {
            try
            {
                var boot = await ssh.RunAsync(vm, "a login", BootScript, null, ProbeTimeout, cancellationToken);
                if (boot is { TimedOut: false, ExitCode: 0 } && boot.Output.Trim() is { Length: > 0 } id && id != notBoot)
                {
                    return id;
                }
            }
            catch (WorkFailedException refused) when (refused.InnerException is HostKeyRefusedException)
            {
                throw;
            }
            catch (WorkFailedException notYet)
            {
                logger.LogDebug("{Vm} for machine {Machine} can't be logged in to yet: {Message}", vm.Name, vm.Machine, notYet.Message);
            }

            if (this.time.GetElapsedTime(waited) >= LoginTimeout)
            {
                return null;
            }

            await Task.Delay(LoginPoll, this.time, cancellationToken);
        }
    }

    // A reboot's login probe over SSH, waited for as LoginAsync does, recorded as one script step (feature 0087 R5): done
    // with the boot id it found, or timed out. Its polls are not steps.
    private async Task<string?> LoginStepAsync(MachineVm vm, string? notBoot, CancellationToken cancellationToken)
    {
        var started = Steps.Now;
        var boot = await this.LoginAsync(vm, notBoot, cancellationToken);
        Steps.Record(new StepEntry(
            Steps.Script,
            "gcp login",
            vm.Name,
            started,
            Steps.Now,
            boot is null ? Steps.TimedOut : Steps.Done,
            boot is null ? null : 0,
            boot ?? $"{vm.Name} could not be logged in to{(notBoot is null ? string.Empty : " in a new boot")} within {LoginTimeout.TotalMinutes:0} minutes.",
            false));
        return boot;
    }

    private async Task DeleteAsync(MachineVm vm, CancellationToken cancellationToken)
    {
        await Steps.CloudAsync("gcp delete", $"{vm.Name} {vm.Zone}", () => cloud.DeleteAsync(vm, cancellationToken));
        logger.LogInformation("Deleted {Vm} for machine {Machine}: {Type} in {Zone}.", vm.Name, vm.Machine, vm.Type, vm.Zone);
    }

    // Setup's decisions over the launcher and bundles of the machine's VM (ADR-0068). sudo refuses only when the
    // supervisor's OS Login user isn't an admin there, or the bootstrap placed no launcher.
    private SetupActions Actions(MachineVm vm) =>
        new(
            new SshLauncher(ssh, vm),
            new VmBundles(new GcpScripts(ssh, vm), RidOf(vm.Architecture), logger),
            logger,
            sudoRefused:
                $"sudo on {vm.Name} refused {SetupActions.LauncherPath}: either the bootstrap didn't place it (the platform deprovisions the machine and provisions it again), or the supervisor's service account lacks roles/compute.osAdminLogin on {options.Project} (ADR-0068).");

    private static string RidOf(string architecture) =>
        architecture switch
        {
            "x64" => "linux-x64",
            "arm64" => "linux-arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 VMs, not {architecture}."),
        };
}
