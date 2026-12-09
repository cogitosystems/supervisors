using System.Collections.Concurrent;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp;

// The provider gcp (feature 0051): a Compute Engine VM per harness in the group's project (ADR-0069), with no external
// address, reaching out through its region's Cloud NAT (ADR-0070), made in its environment's region alone (ADR-0072),
// bootstrapped by cloud-init and driven by Setup over SSH as the supervisor's OS Login user (ADR-0068), stopped whenever
// its harness is left stopped (ADR-0036's rule). Every action finds the harness's VM across its region's zones by its
// label, and refuses one named for the harness that isn't labelled so; then reads its state, and Setup's status decides
// the rest (SetupActions), so each is safe to repeat. Actions for different harnesses run at once; on one harness's VM,
// one action or read at a time. Each VM is a machine to report (ADR-0043), read with Setup's machine-status when it runs;
// its machine work (ADR-0044) takes the same lock. A harness whose owner chose its supervisor's custody has its key made
// in Secret Manager before its VM, read at each install and sealed to the VM (R14, ADR-0056); the connection key goes on
// SSH's standard input. VMs are Debian 13 with Shielded VM's vTPM where the image allows it, and no service account.
internal sealed class GcpProvider(
    IGcpCloud cloud,
    ProviderContext context,
    GcpOptions options,
    GcpSizes sizes,
    GcpZones zones,
    GcpSsh ssh,
    SecretManagerHarnessKeys keys,
    ILogger logger,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider
{
    public const string HarnessLabel = "cogito-harness";

    // R9: how long a VM's host key and an SSH login are waited for, and how often they are tried.
    public static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan LoginPoll = TimeSpan.FromSeconds(10);

    // How long one login attempt may take while waiting.
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    // R9: how long cloud-init is waited for.
    public static readonly TimeSpan BootstrapTimeout = TimeSpan.FromMinutes(15);

    // R9: the one command run besides the launcher and the bundle's: it waits for cloud-init and says how it ended (0 done,
    // 1 an error, 2 done with warnings).
    public const string ReadyScript = "cloud-init status --wait --long";

    // R9, R16: what a login runs, which says which boot the VM is in, so that a reboot can be told to have happened.
    public const string BootScript = "cat /proc/sys/kernel/random/boot_id";

    // R16: the reboot, as Setup's machine-reboot isn't used: a command cut off by its own reboot couldn't be told from one
    // that failed.
    public const string RebootScript = "sudo -n systemctl reboot";

    private readonly TimeProvider time = time ?? TimeProvider.System;

    // R12: a lock per VM, by its harness, taken by the harness's actions and its machine's reads alike, so that Setup runs
    // one target at a time on it (launcher contract 2.2).
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    // the project's number, once Resource Manager has said (ADR-0065)
    private string? number;

    public string Kind => GcpRegistration.Name;

    public static string NameOf(string harness) => $"harness-{harness}";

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

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.DeployOnVmAsync, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.UpdateOnVmAsync, cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RestartOnVmAsync, cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.StartOnVmAsync, cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.StopOnVmAsync, cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RemoveOnVmAsync, cancellationToken);

    // R16: a machine per VM labelled as a harness's in the catalogue's regions, named as its VM is, as FindAsync acts on
    // no other.
    public async Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken) =>
        [
            .. (await cloud.ListAsync(this.Regions, cancellationToken))
                .Where(IsHarnesss)
                .Select(vm => Machine.OfHarness(vm.Harness!)),
        ];

    // R16: what Setup's machine-status says the harness's VM is, under its lock; none for a VM that isn't running (stopped
    // with its stopped harness), or that publishes no host key yet, which can't be reached.
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.Harness is not { } harness)
        {
            return null;
        }

        return await this.HoldingAsync(harness, async () =>
        {
            var vm = await this.LocateAsync(harness, null, cancellationToken);
            if (vm is not { State: VmState.Running })
            {
                logger.LogDebug("Harness {Harness}'s VM is {State}: its machine is not read.", harness, vm?.State.ToString().ToLowerInvariant() ?? "not there");
                return null;
            }

            if (await cloud.HostKeyAsync(vm, cancellationToken) is null)
            {
                logger.LogDebug("{Vm} publishes no host key yet: its machine is not read.", vm.Name);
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

    // R16: reboot, systemctl reboot over SSH (Compute Engine's reset is a hard reset); then a login waited for in a boot
    // other than the one before, so that the machine can be read. A VM not back within its time is logged, and the
    // platform fails a reboot that doesn't come back.
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (vm, ct) =>
            {
                await work.ReportAsync(MachinePhases.Rebooting, $"Rebooting {vm.Name} in {vm.Zone}.", ct);
                var before = await this.BootAsync(vm, ct);
                try
                {
                    await ssh.RunAsync(vm, "the reboot", RebootScript, null, ProbeTimeout, ct);
                }
                catch (WorkFailedException cut)
                {
                    // the session ends with the machine
                    logger.LogDebug("{Vm}'s reboot ended its session: {Message}", vm.Name, cut.Message);
                }

                logger.LogInformation("Rebooted {Vm} for harness {Harness}: {Type} in {Zone}.", vm.Name, vm.Harness, vm.Type, vm.Zone);
                if (await this.LoginAsync(vm, before, ct) is null)
                {
                    logger.LogWarning("{Vm} could not be logged in to within {Minutes} minutes of its reboot: its machine is read at its next read.", vm.Name, LoginTimeout.TotalMinutes);
                }
            },
            cancellationToken);

    // Machine work on a harness's VM, under its lock: the work names the harness, whose VM must be there and running, and
    // reachable. A stopped harness's VM isn't started for its machine's sake (ADR-0036, ADR-0043).
    private async Task WorkAsync(IMachineWorkReporter work, Func<HarnessVm, CancellationToken, Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Machine.Of(work.Assignment).Harness is not { } harness || !Guid.TryParseExact(harness, "N", out _))
        {
            throw new WorkFailedException($"This supervisor's machines are its harnesses' VMs, not {work.Assignment.Named}'s: nothing was run.");
        }

        await this.HoldingAsync(harness, async () =>
        {
            var vm = await this.LocateAsync(harness, null, cancellationToken) ?? throw None(harness);
            if (vm.State is not (VmState.Running or VmState.Provisioning))
            {
                throw new WorkFailedException(
                    $"{vm.Name} is {vm.State.ToString().ToLowerInvariant()}: its harness is stopped, and its machine is worked on when it runs again.");
            }

            if (await this.LoginAsync(vm, null, cancellationToken) is null)
            {
                throw new WorkFailedException($"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.");
            }

            await act(vm, cancellationToken);
            return 0;
        }, cancellationToken);
    }

    // R4, R5, R9, R12, R13, R14: under supervisor custody, the key first; then the VM made when there is none, else found
    // and started; ready; then Setup's deploy, given the key when it installs; then stopped when the target is.
    private async Task DeployOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var key = SetupActions.KeyNameOf(work);
        var version = SetupActions.RequireVersion(work);
        var region = RegionOf(work);
        var held = work.Assignment.Custody == WorkAssignment.SupervisorCustody;
        if (held && key != harness)
        {
            await this.UseKeyAsync(work, harness, key, cancellationToken);
        }
        else if (held)
        {
            await this.KeepKeyAsync(work, harness, cancellationToken);
        }

        var vm = await this.FindAsync(region, harness, cancellationToken);
        var made = vm is null;
        vm = vm is null
            ? await this.MakeAsync(work, harness, version, region, cancellationToken)
            : await this.RunningAsync(vm, cancellationToken);

        var actions = this.Actions(vm);
        await this.ReadyAsync(work, vm, actions, made, cancellationToken);
        var status = await actions.StatusAsync(harness, cancellationToken);
        var storeKey = held && SetupActions.Installs(status, version) ? new HeldKey(await keys.ReadAsync(harness, key, cancellationToken)) : null;
        await actions.DeployAsync(work, status, cancellationToken, storeKey);
        await this.LeaveAsync(work, vm, cancellationToken);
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

    // R13: a VM stopped is done; one stopping is waited for; otherwise Setup stops the gateway, then the VM is stopped.
    private async Task StopOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var vm = await this.LocateAsync(harness, work.Environment?.Region, cancellationToken) ?? throw None(harness);
        switch (vm.State)
        {
            case VmState.Stopped:
                await work.ReportAsync(WorkPhases.Stopped, $"{vm.Name} is stopped.", Reference(vm), cancellationToken);
                return;
            case VmState.Stopping:
                await this.StopVmAsync(vm, cancellationToken);
                await work.ReportAsync(WorkPhases.Stopped, $"{vm.Name} is stopped.", Reference(vm), cancellationToken);
                return;
        }

        vm = await this.RunningAsync(vm, cancellationToken);
        var actions = this.Actions(vm);
        await this.ReadyAsync(work, vm, actions, made: false, cancellationToken);
        await actions.ServiceAsync(work, await actions.StatusAsync(harness, cancellationToken), "stop", cancellationToken);
        await this.StopVmAsync(vm, cancellationToken);
    }

    // R15: the VM deleted, its disk with it, whatever KeepData says; the region's router and NAT stay. Then the harness's
    // key, if it has one, whatever its custody; by its key name, and kept when the assignment says (feature 0036 R7).
    private async Task RemoveOnVmAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        if (await this.LocateAsync(harness, work.Environment?.Region, cancellationToken) is not { } vm)
        {
            var noKey = await this.ForgetKeyAsync(work, harness, cancellationToken);
            await work.ReportAsync(WorkPhases.Gone, $"There is no VM for harness {harness}{noKey}.", cancellationToken: cancellationToken);
            return;
        }

        await work.ReportAsync(WorkPhases.Removing, $"Deleting {vm.Name} in {vm.Zone}, with its disk.", Reference(vm), cancellationToken);
        await this.DeleteAsync(vm, cancellationToken);
        var key = await this.ForgetKeyAsync(work, harness, cancellationToken);
        await work.ReportAsync(WorkPhases.Gone, $"{vm.Name} is deleted, with its disk{key}.", cancellationToken: cancellationToken);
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

    // The catalogue's regions, where the group's VMs may be.
    private IReadOnlyList<string> Regions => [.. context.Catalogue.Environments.Select(RegionOf)];

    private static WorkFailedException None(string harness) =>
        new($"There is no VM for harness {harness}: deploy it first.");

    private static bool Runs(IWorkReporter work) => work.Assignment.Target?.Run != "stopped";

    // R4: the assignment's region, its environment's (ADR-0064).
    private static string RegionOf(IWorkReporter work) =>
        work.Environment is { } environment
            ? RegionOf(environment)
            : throw new WorkFailedException("The assignment names no environment to make the harness's VM in.");

    // a cloud environment's region, which its configuration names
    private static string RegionOf(ConfiguredEnvironment environment) =>
        environment.Region ?? throw new InvalidOperationException("A gcp environment is configured with its region.");

    // The VM as R4 names it: labelled as a harness's, and named for that harness.
    private static bool IsHarnesss(HarnessVm vm) =>
        vm.Harness is { } label && Guid.TryParseExact(label, "N", out _) && vm.Name == NameOf(label);

    // The reference the platform shows: the VM's name, zone, type, and whether it has a TPM.
    private static string Reference(HarnessVm vm) =>
        $"{vm.Name} ({vm.Zone}, {vm.Type}, {(vm.Tpm ? "TPM" : "no TPM")})";

    // The harness's VM, found running and ready, and what Setup holds of the harness on it: for every action but deploy,
    // remove and stop, which fail when there is no VM.
    private async Task<(HarnessVm Vm, SetupActions Actions, GatewayStatus Status)> ReachAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var vm = await this.LocateAsync(harness, work.Environment?.Region, cancellationToken) ?? throw None(harness);
        vm = await this.RunningAsync(vm, cancellationToken);
        var actions = this.Actions(vm);
        await this.ReadyAsync(work, vm, actions, made: false, cancellationToken);
        return (vm, actions, await actions.StatusAsync(harness, cancellationToken));
    }

    // The harness's VM in its region, or, with none named, in any region of the catalogue.
    private async Task<HarnessVm?> LocateAsync(string harness, string? region, CancellationToken cancellationToken)
    {
        if (region is { Length: > 0 })
        {
            return await this.FindAsync(region, harness, cancellationToken);
        }

        foreach (var each in this.Regions)
        {
            if (await this.FindAsync(each, harness, cancellationToken) is { } vm)
            {
                return vm;
            }
        }

        return null;
    }

    // R4: the VM of the harness in the region, refused unless it is labelled as the harness's.
    private async Task<HarnessVm?> FindAsync(string region, string harness, CancellationToken cancellationToken)
    {
        var vm = await cloud.FindAsync(region, harness, cancellationToken);
        if (vm is not null && (vm.Harness != harness || vm.Name != NameOf(harness)))
        {
            logger.LogWarning(
                "{Vm} in {Zone} is labelled {HarnessLabel}={Labelled}, not harness {Harness}: it is not acted on.",
                vm.Name, vm.Zone, HarnessLabel, vm.Harness ?? "(none)", harness);
            throw new WorkFailedException($"{NameOf(harness)} in {region} is not this harness's VM: nothing was done.");
        }

        return vm;
    }

    // R4, R5, R6, R8: the type the assignment's size is, the VPC and the region's NAT, then the VM in the first zone with
    // capacity.
    private async Task<HarnessVm> MakeAsync(IWorkReporter work, string harness, string version, string region, CancellationToken cancellationToken)
    {
        var declared = work.Environment ?? throw new WorkFailedException($"This supervisor offers no environment {region}: nothing was made.");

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
        var userData = CloudInit.Render(VmBundles.Choose(work, version, RidOf(architecture)));
        var name = NameOf(harness);
        await work.ReportAsync(WorkPhases.Provisioning, $"Making {name}, {type.Type.Type} in {region}.", cancellationToken: cancellationToken);

        if (!await cloud.NetworkExistsAsync(cancellationToken))
        {
            throw new WorkFailedException(
                $"The project {options.Project} has no VPC cogito: deploy/gcp's template makes the VPC cogito and its SSH rule (ADR-0070). Nothing was made.");
        }

        if (await cloud.EnsureNatAsync(region, cancellationToken))
        {
            logger.LogInformation("Made the router and NAT cogito-{Region} for {Region}'s VMs.", region, region);
        }

        var vm = await zones.CreateAsync(new VmRequest(harness, region, type.Type.Type, architecture, userData), type, cancellationToken);
        logger.LogInformation(
            "Made {Vm} for harness {Harness}: {Type} in {Zone}, {Tpm}.", name, harness, vm.Type, vm.Zone, vm.Tpm ? "with a vTPM" : "with no TPM");
        if (!vm.Tpm)
        {
            logger.LogWarning(
                "{Vm} has no TPM: {Type} or its image has no Shielded VM, so harness {Harness}'s machine is a weak host, whose disk alone opens its store (ADR-0058).",
                name, vm.Type, harness);
        }

        await work.ReportAsync(WorkPhases.Provisioning, $"{name} is made in {vm.Zone}; waiting for its login and bootstrap.", Reference(vm), cancellationToken);
        return vm;
    }

    // R13: a VM found stopped (or stopping) is started in its zone, its stopping waited out first; a start refused for
    // capacity fails the action, and it is never made again elsewhere (ADR-0072).
    private async Task<HarnessVm> RunningAsync(HarnessVm vm, CancellationToken cancellationToken)
    {
        if (vm.State is VmState.Running or VmState.Provisioning)
        {
            return vm;
        }

        if (vm.State is not (VmState.Stopped or VmState.Stopping))
        {
            throw new WorkFailedException($"{vm.Name} in {vm.Zone} is {vm.State.ToString().ToLowerInvariant()}: it can't be started.");
        }

        await cloud.StartAsync(vm, cancellationToken);
        logger.LogInformation("Started {Vm} for harness {Harness}: {Type} in {Zone}.", vm.Name, vm.Harness, vm.Type, vm.Zone);
        return vm with { State = VmState.Running };
    }

    // R9: a login, then cloud-init done. A VM never reachable when just made, or a bootstrap that failed where Setup holds
    // nothing of the harness, is deleted, so the next attempt makes it again; a bootstrap that failed where something is
    // installed is logged and the action goes on. A host key other than the one published fails at once.
    private async Task ReadyAsync(IWorkReporter work, HarnessVm vm, SetupActions actions, bool made, CancellationToken cancellationToken)
    {
        if (await this.LoginAsync(vm, null, cancellationToken) is null)
        {
            if (!made)
            {
                throw new WorkFailedException($"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.");
            }

            logger.LogWarning("{Vm} could not be logged in to within {Minutes} minutes of its making: deleting it.", vm.Name, LoginTimeout.TotalMinutes);
            await this.DeleteAsync(vm, cancellationToken);
            throw new WorkFailedException(
                $"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes of its making, so it was deleted: the next attempt makes it again.");
        }

        var bootstrap = await ssh.RunAsync(vm, "the bootstrap's wait", ReadyScript, null, BootstrapTimeout, cancellationToken);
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
        if (await HeldAsync(actions, harness, cancellationToken) is { Exists: true } held)
        {
            logger.LogWarning("{Vm}'s bootstrap failed ({Said}), but it holds {Held} of harness {Harness}: going on.", vm.Name, said, held.Description, harness);
            return;
        }

        logger.LogWarning("{Vm}'s bootstrap failed ({Said}) and it holds nothing of harness {Harness}: deleting it.", vm.Name, said, harness);
        await this.DeleteAsync(vm, cancellationToken);
        throw new WorkFailedException($"{vm.Name}'s bootstrap failed ({said}), so it was deleted: the next attempt makes it again.");
    }

    // R9, R16: the VM's boot id once a login works (in a boot other than notBoot, when given) within its time, tried every
    // LoginPoll; null: none in time. A host key other than the one published is not waited out.
    private async Task<string?> LoginAsync(HarnessVm vm, string? notBoot, CancellationToken cancellationToken)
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
                logger.LogDebug("{Vm} can't be logged in to yet: {Message}", vm.Name, notYet.Message);
            }

            if (this.time.GetElapsedTime(waited) >= LoginTimeout)
            {
                return null;
            }

            await Task.Delay(LoginPoll, this.time, cancellationToken);
        }
    }

    // The VM's boot now, which a reboot must change.
    private async Task<string> BootAsync(HarnessVm vm, CancellationToken cancellationToken) =>
        await this.LoginAsync(vm, null, cancellationToken)
            ?? throw new WorkFailedException($"{vm.Name} could not be logged in to within {LoginTimeout.TotalMinutes:0} minutes.");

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

    // R13: a harness left stopped has its VM stopped, after Setup has stopped the gateway.
    private async Task LeaveAsync(IWorkReporter work, HarnessVm vm, CancellationToken cancellationToken)
    {
        if (!Runs(work))
        {
            await this.StopVmAsync(vm, cancellationToken);
        }
    }

    private async Task StopVmAsync(HarnessVm vm, CancellationToken cancellationToken)
    {
        await cloud.StopAsync(vm, cancellationToken);
        logger.LogInformation("Stopped {Vm} for harness {Harness}: {Type} in {Zone}.", vm.Name, vm.Harness, vm.Type, vm.Zone);
    }

    private async Task DeleteAsync(HarnessVm vm, CancellationToken cancellationToken)
    {
        await cloud.DeleteAsync(vm, cancellationToken);
        logger.LogInformation("Deleted {Vm} for harness {Harness}: {Type} in {Zone}.", vm.Name, vm.Harness, vm.Type, vm.Zone);
    }

    // Setup's decisions over the launcher and bundles of the harness's VM (ADR-0068). sudo refuses only when the
    // supervisor's OS Login user isn't an admin there, or the bootstrap placed no launcher.
    private SetupActions Actions(HarnessVm vm) =>
        new(
            new SshLauncher(ssh, vm),
            new VmBundles(new GcpScripts(ssh, vm), RidOf(vm.Architecture), logger),
            logger,
            sudoRefused:
                $"sudo on {vm.Name} refused {SetupActions.LauncherPath}: either the bootstrap didn't place it (remove the harness and deploy it again), or the supervisor's service account lacks roles/compute.osAdminLogin on {options.Project} (ADR-0068).");

    private static string RidOf(string architecture) =>
        architecture switch
        {
            "x64" => "linux-x64",
            "arm64" => "linux-arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 VMs, not {architecture}."),
        };
}
