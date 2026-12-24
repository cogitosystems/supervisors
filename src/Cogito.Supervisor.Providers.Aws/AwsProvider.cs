using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Aws;

// The provider aws (feature 0010): an EC2 instance per machine the platform names (feature 0061 R11, ADR-0075), in one
// account, scoped by the group's tag (ADR-0050), bootstrapped by cloud-init and driven by Setup through SSM Run Command
// (ADR-0048). The platform runs each machine's lifecycle as machine work: provision runs the instance, machine-<id>,
// tagged cogito-group and cogito-machine=<id>, at the machine's size with the provision's bundle (ADR-0077); start starts
// it; stop stops it; deprovision terminates it. Harness work acts on one harness's gateway on its machine's instance alone,
// and never runs, starts, stops or terminates it: on a machine with no instance it fails, but remove, which forgets the
// harness's key; on an instance that isn't running it fails. Every action finds the machine's instance in its region by
// the group's and the machine's tags, and refuses one named for the machine that isn't tagged so; then Setup's status
// decides the rest (SetupActions), so each is safe to repeat, by this supervisor or another of the group. Work on one
// machine, of either kind, and its reads, run one at a time under the machine's lock (MachineLocks); work on different
// machines runs at once. Each instance is read with Setup's machine-status when it runs and its agent is online, and not
// read when it doesn't. A harness whose owner chose its supervisor's custody has its key made in Secrets Manager before
// its first install, read by the supervisor at each install and sealed to the instance (R14, ADR-0056): the instance's
// role reads no secret, so two harnesses on one instance need no grant of either's. Run Command carries no secret input,
// so the connection key is sealed too (R10). Instances are Debian 13, with NitroTPM where the type has it (R25, ADR-0057,
// ADR-0058).
internal sealed class AwsProvider(
    IAwsCloud cloud,
    ProviderContext context,
    AwsOptions options,
    AwsSizes sizes,
    AwsImages images,
    SecretsManagerHarnessKeys keys,
    ILogger logger,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider, IMachineLogs
{
    public const string GroupTag = "cogito-group";

    // Feature 0061 R11: the tag on a machine's instance, its volume and its interface.
    public const string MachineTag = "cogito-machine";

    // The tag on a harness's key in Secrets Manager, which keeps its name and tag (feature 0061): an instance is a machine's.
    public const string HarnessTag = "cogito-harness";

    public const string EnvironmentTag = "cogito-environment";

    // R9: how long an instance's agent is waited for, and how often it is asked.
    public static readonly TimeSpan AgentTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan AgentPoll = TimeSpan.FromSeconds(10);

    // R9: how long the bootstrap is waited for.
    public static readonly TimeSpan BootstrapTimeout = TimeSpan.FromMinutes(15);

    // What logs --latest is given (feature 0088, ADR-0097): the command keeps the last 24,000 bytes of its output
    // (ADR-0094), less room for the line's newline and the lines before it.
    public const int MaxLogBytes = 23_000;

    private readonly TimeProvider time = time ?? TimeProvider.System;

    // Feature 0061 R8: a lock per machine, taken by its harnesses' actions, its machine work and its reads alike, so that
    // Setup runs one target at a time on it (launcher contract 2.2).
    private readonly MachineLocks locks = new();

    // the account the credentials are in, once STS has said (ADR-0065)
    private string? account;

    public string Kind => AwsRegistration.Name;

    // its harnesses' data is on their machines (#65)
    public bool KeepsHarnessDataOnItsVolume => false;

    // A machine's instance (ADR-0075): machine-<id>.
    public static string NameOf(string machine) => $"machine-{machine}";

    public static string NameOf(MachineInstance instance) => instance.Name ?? instance.Id;

    // an environment's location (ADR-0064, ADR-0065): the account the credentials are in, the group it acts on and the
    // region, so that a supervisor of another group or account is in another environment; the account is asked of STS
    // once, and asked again while it cannot be
    public async Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        this.account ??= await cloud.AccountAsync(cancellationToken);
        return Locations.OfScope(this.Kind, this.account, options.Group, RegionOf(environment));
    }

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        sizes.GetAsync(RegionOf(environment), cancellationToken);

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        new AwsPreflight(cloud, options, context.Catalogue, sizes, this.time).RunAsync(cancellationToken);

    // Each harness action holds its machine's lock (R8): an id Setup couldn't name fails before anything waits.
    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.DeployOnInstanceAsync, cancellationToken);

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

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RemoveOnInstanceAsync, cancellationToken);

    // R16: what Setup's machine-status says the machine's instance is, under the machine's lock; none for an instance that
    // isn't there or isn't running, or whose agent isn't online, which can't run one. Its region is the environment its
    // location names, or, when none of the catalogue's does, every region of the catalogue in turn.
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return await this.locks.HoldingAsync(machine.Id, async () =>
        {
            var instance = await this.LocateAsync(machine.Id, await this.RegionOfAsync(machine, cancellationToken), cancellationToken);
            if (instance is not { State: InstanceState.Running })
            {
                logger.LogDebug(
                    "{Instance} for machine {Machine} is {State}: it is not read.",
                    instance is null ? NameOf(machine.Id) : NameOf(instance),
                    machine.Id,
                    instance?.State.ToString().ToLowerInvariant() ?? "not there");
                return null;
            }

            if (!await cloud.AgentOnlineAsync(instance, null, cancellationToken))
            {
                logger.LogDebug("{Instance} ({InstanceId})'s SSM Agent is not online: machine {Machine} is not read.", NameOf(instance), instance.Id, machine.Id);
                return null;
            }

            return await this.Actions(instance).MachineStatusAsync(cancellationToken);
        }, cancellationToken);
    }

    // Feature 0088 R5, ADR-0096: the machine's latest logs, or a harness's on it, by an SSM command of their own, which runs
    // beside any other, never under the machine's lock. An instance not there, not running or whose agent isn't online is
    // unreachable, with nothing run; one that can't be found for another reason is failed.
    public async Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        MachineInstance? instance;
        try
        {
            instance = await this.LocateAsync(machine.Id, await this.RegionOfAsync(machine, cancellationToken), cancellationToken);
        }
        catch (WorkFailedException failed)
        {
            return MachineLogs.Failed(failed.Message);
        }

        if (instance is null)
        {
            return MachineLogs.Unreachable($"There is no server for machine {machine.Id}.");
        }

        if (instance.State != InstanceState.Running)
        {
            return MachineLogs.Unreachable($"{NameOf(instance)} is {instance.State.ToString().ToLowerInvariant()}: it can't be read until it runs.");
        }

        if (!await cloud.AgentOnlineAsync(instance, null, cancellationToken))
        {
            return MachineLogs.Unreachable($"{NameOf(instance)}'s SSM Agent isn't online: nothing can be run on it.");
        }

        return await this.Actions(instance).LatestLogsAsync(harness, MaxLogBytes, cancellationToken);
    }

    // R11, ADR-0077: provision. An instance there and tagged as the machine's is started if it must be, its agent and
    // bootstrap waited for, and is done; otherwise it is run at the provision's size in its environment's region,
    // bootstrapped with the bundle for its architecture, and waited for. A bootstrap that failed terminates an
    // instance run now, so the next attempt runs it again, and leaves one found, which may hold harnesses. A provision with no version fails before anything is asked of AWS.
    public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var version = work.Assignment.Version is { Length: > 0 } current
                    ? current
                    : throw new WorkFailedException("No version is current: the platform's owner makes one current, and the machine is provisioned with it.");
                var machine = work.Machine.Id;
                var region = work.Environment is { } environment
                    ? RegionOf(environment)
                    : throw new WorkFailedException($"Machine {machine} is in no environment this supervisor declares: nothing was made.");

                var instance = await this.FindAsync(region, machine, ct);
                var made = instance is null;
                if (instance is null)
                {
                    instance = await this.MakeAsync(work, version, region, ct);
                }
                else
                {
                    await work.ReportAsync(MachinePhases.Provisioning, $"{NameOf(instance)} ({instance.Id}) is there already; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent, then checking its bootstrap.", ct);
                    instance = await this.RunningAsync(instance, ct);
                }

                await this.ReadyAsync(work, instance, made, ct);
                await work.ReportAsync(
                    MachinePhases.Provisioning, $"{NameOf(instance)} ({instance.Id}) is made and bootstrapped: {instance.Type} in {instance.Region}.", ct);
            },
            cancellationToken);

    // R11: start. The machine's instance started (done when it runs), waiting out stopping first, and its agent waited
    // for. Each gateway on it left running comes back by its own service (launcher contract 2.6).
    public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var instance = await this.LocateAsync(work.Machine.Id, work.Environment?.Region, ct) ?? throw NoServer(work.Machine.Id);
                await work.ReportAsync(MachinePhases.Starting, $"Starting {NameOf(instance)} ({instance.Id}); waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent.", ct);
                instance = await this.RunningAsync(instance, ct);
                if (!await this.AgentAsync(instance, null, ct))
                {
                    throw await this.AgentOfflineAsync(instance, $"{NameOf(instance)}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes.", ct);
                }
            },
            cancellationToken);

    // R11, ADR-0075 (superseding ADR-0036): stop. The machine's instance stopped, so that it costs no compute; done when it
    // is stopped already.
    public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var instance = await this.LocateAsync(work.Machine.Id, work.Environment?.Region, ct) ?? throw NoServer(work.Machine.Id);
                if (instance.State == InstanceState.Stopped)
                {
                    await work.ReportAsync(MachinePhases.Stopping, $"{NameOf(instance)} ({instance.Id}) is stopped already.", ct);
                    return;
                }

                await work.ReportAsync(MachinePhases.Stopping, $"Stopping {NameOf(instance)} ({instance.Id}).", ct);
                await Steps.CloudAsync("aws stop", $"{NameOf(instance)} {instance.Id}", () => cloud.StopAsync(instance, ct));
                logger.LogInformation(
                    "Stopped {Instance} ({InstanceId}) for machine {Machine}: {Type} in {Region}.", NameOf(instance), instance.Id, work.Machine.Id, instance.Type, instance.Region);
            },
            cancellationToken);

    // R11, R15: deprovision. The machine's instance terminated, its volume and network interface with it, whatever it holds;
    // the region's network and the image stay. Done when there is none.
    public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                if (await this.LocateAsync(work.Machine.Id, work.Environment?.Region, ct) is not { } instance)
                {
                    await work.ReportAsync(MachinePhases.Removing, $"There is no {NameOf(work.Machine.Id)} in group {options.Group}: it is terminated already.", ct);
                    return;
                }

                await work.ReportAsync(MachinePhases.Removing, $"Terminating {NameOf(instance)} ({instance.Id}), with its volume and network interface.", ct);
                await this.TerminateAsync(instance, ct);
            },
            cancellationToken);

    // ADR-0044: maintain, Setup's machine-configure on the machine's running instance, under its lock.
    public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(work, (instance, ct) => this.Actions(instance).MachineConfigureAsync(work, ct), cancellationToken);

    // ADR-0044: update, Setup's machine-update on the machine's running instance, under its lock.
    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(work, (instance, ct) => this.Actions(instance).MachineUpdateAsync(work, ct), cancellationToken);

    // R16: reboot, EC2's reboot of the machine's running instance; then its agent, waited for until it has pinged since,
    // so that the machine can be read. Setup's machine-reboot isn't used: a command cut off by its own reboot couldn't be
    // told from one that failed. An agent not back within its time is logged, and the platform fails a reboot that doesn't
    // come back.
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkOnRunningAsync(
            work,
            async (instance, ct) =>
            {
                await work.ReportAsync(MachinePhases.Rebooting, $"Rebooting {NameOf(instance)} ({instance.Id}) through EC2; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent.", ct);
                var since = this.time.GetUtcNow();
                await Steps.CloudAsync("aws reboot", $"{NameOf(instance)} {instance.Id}", () => cloud.RebootAsync(instance, ct));
                logger.LogInformation(
                    "Rebooted {Instance} ({InstanceId}) for machine {Machine}: {Type} in {Region}.", NameOf(instance), instance.Id, work.Machine.Id, instance.Type, instance.Region);
                if (!await this.AgentAsync(instance, since, ct))
                {
                    logger.LogWarning(
                        "{Instance} ({InstanceId})'s SSM Agent was not online within {Minutes} minutes of its reboot: machine {Machine} is read at its next read.",
                        NameOf(instance),
                        instance.Id,
                        AgentTimeout.TotalMinutes,
                        work.Machine.Id);
                }
            },
            cancellationToken);

    // Machine work, under the machine's lock.
    private Task WorkAsync(IMachineWorkReporter work, Func<CancellationToken, Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return this.locks.HoldingAsync(work.Machine.Id, () => act(cancellationToken), cancellationToken);
    }

    // Machine work on the machine's instance, which must be there and running, its agent online: a stopped machine isn't
    // started for its upkeep's sake.
    private Task WorkOnRunningAsync(IMachineWorkReporter work, Func<MachineInstance, CancellationToken, Task> act, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async ct =>
            {
                var instance = await this.RunningInstanceAsync(work.Machine.Id, work.Environment?.Region, ct);
                await act(instance, ct);
            },
            cancellationToken);

    // R5 (feature 0061): Setup's deploy on the machine's running instance. Under supervisor custody (R14): the key kept or
    // made in Secrets Manager, read only for an install and sealed to the instance there. A restore reads another harness's
    // key, which must be there, and makes none (feature 0036 R5). No other harness's gateway on the instance is touched.
    private async Task DeployOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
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

    // R14: the harness's key in Secrets Manager, kept, restored or made; its value is never seen here.
    private async Task KeepKeyAsync(IWorkReporter work, string harness, CancellationToken cancellationToken)
    {
        var name = SecretsManagerHarnessKeys.NameOf(harness);
        await work.ReportAsync(WorkPhases.Provisioning, $"Keeping harness {harness}'s store key, {name}, in Secrets Manager in {keys.Region}.", cancellationToken: cancellationToken);
        var key = await keys.EnsureAsync(harness, cancellationToken);
        if (key != HarnessKey.Kept)
        {
            logger.LogInformation("{Key} harness {Harness}'s store key, {Secret}, in Secrets Manager in {Region}.", key, harness, name, keys.Region);
        }
    }

    // Feature 0036 R5: another harness's key, which this one reads, found in Secrets Manager; never made or restored.
    private async Task UseKeyAsync(IWorkReporter work, string harness, string key, CancellationToken cancellationToken)
    {
        var name = SecretsManagerHarnessKeys.NameOf(key);
        await keys.RequireAsync(harness, key, cancellationToken);
        await work.ReportAsync(
            WorkPhases.Provisioning, $"Using harness {harness}'s store key, {name}, in Secrets Manager in {keys.Region}; none is made.", cancellationToken: cancellationToken);
        logger.LogInformation("Harness {Harness} reads the store key {Secret} in Secrets Manager in {Region}.", harness, name, keys.Region);
    }

    // A restart, start or stop of the harness's gateway on the machine's running instance; the instance itself is left as
    // it is.
    private Task ServiceAsync(IWorkReporter work, string target, CancellationToken cancellationToken) =>
        this.ActAsync(
            work,
            async (assigned, ct) =>
            {
                var (_, actions, status) = await this.ReachAsync(assigned, ct);
                await actions.ServiceAsync(assigned, status, target, ct);
            },
            cancellationToken);

    // R5 (feature 0061): the harness's gateway uninstalled or purged on the machine's running instance, the instance kept;
    // then the harness's key, if it has one, whatever its custody, by its key name, kept when the assignment says (feature
    // 0036 R7). A machine with no instance (deprovisioned first) holds nothing of the harness: its key alone is forgotten.
    private async Task RemoveOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var machine = work.Machine.Id;
        if (await this.LocateAsync(machine, work.Environment?.Region, cancellationToken) is null)
        {
            var noKey = await this.ForgetKeyAsync(work, harness, cancellationToken);
            await work.ReportAsync(WorkPhases.Gone, $"There is no server for machine {machine}{noKey}.", cancellationToken: cancellationToken);
            return;
        }

        var (instance, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.RemoveAsync(work, status, cancellationToken);
        var key = await this.ForgetKeyAsync(work, harness, cancellationToken);
        if (key.Length > 0)
        {
            await work.ReportAsync(WorkPhases.Gone, $"Harness {harness}'s gateway is removed from {NameOf(instance)}{key}.", cancellationToken: cancellationToken);
        }
    }

    // R15: the harness's key scheduled for deletion (30 days' recovery), unless the assignment keeps it (feature 0036 R7);
    // what the gone report adds.
    private async Task<string> ForgetKeyAsync(IWorkReporter work, string harness, CancellationToken cancellationToken)
    {
        var key = SetupActions.KeyNameOf(work);
        var secret = SecretsManagerHarnessKeys.NameOf(key);
        if (work.Assignment.KeepKey)
        {
            logger.LogInformation("Kept harness {Harness}'s store key, {Secret}, in Secrets Manager in {Region}.", harness, secret, keys.Region);
            return $", and its store key, {secret}, is kept";
        }

        if (!await keys.DeleteAsync(key, cancellationToken))
        {
            return string.Empty;
        }

        logger.LogInformation(
            "Deleted harness {Harness}'s store key, {Secret}, from Secrets Manager in {Region}, recoverable for 30 days.", harness, secret, keys.Region);
        return $", and its store key, {secret}, is scheduled for deletion";
    }

    // A harness action, under its machine's lock.
    private Task ActAsync(IWorkReporter work, Func<IWorkReporter, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        SetupActions.HarnessOf(work);
        return this.locks.HoldingAsync(work.Machine.Id, () => action(work, cancellationToken), cancellationToken);
    }

    // The catalogue's regions, where the group's instances may be.
    private IReadOnlyList<string> Regions => [.. context.Catalogue.Environments.Select(RegionOf)];

    private static WorkFailedException NoServer(string machine) =>
        new($"There is no server for machine {machine}: the platform provisions it first.");

    // a cloud environment's region, which its configuration names
    private static string RegionOf(ConfiguredEnvironment environment) =>
        environment.Region ?? throw new InvalidOperationException("An aws environment is configured with its region.");

    // The region of the catalogue's environment whose location is the machine's; none when no environment's is.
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

    // The machine's instance, there and running, its agent online.
    private async Task<MachineInstance> RunningInstanceAsync(string machine, string? region, CancellationToken cancellationToken)
    {
        var instance = await this.LocateAsync(machine, region, cancellationToken) ?? throw NoServer(machine);
        if (instance.State is not (InstanceState.Running or InstanceState.Pending))
        {
            throw new WorkFailedException($"{NameOf(instance)} is stopped: the platform starts it first.");
        }

        if (!await this.AgentAsync(instance, null, cancellationToken))
        {
            throw await this.AgentOfflineAsync(instance, $"{NameOf(instance)}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes.", cancellationToken);
        }

        return instance;
    }

    // R5 (feature 0061): the machine's instance, there, running and its agent online, and what Setup holds of the harness
    // on it.
    private async Task<(MachineInstance Instance, SetupActions Actions, GatewayStatus Status)> ReachAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var instance = await this.RunningInstanceAsync(work.Machine.Id, work.Environment?.Region, cancellationToken);
        var actions = this.Actions(instance);
        return (instance, actions, await actions.StatusAsync(harness, cancellationToken));
    }

    // The machine's instance in its region, or, with none named, in any region of the catalogue.
    private async Task<MachineInstance?> LocateAsync(string machine, string? region, CancellationToken cancellationToken)
    {
        if (region is { Length: > 0 })
        {
            return await this.FindAsync(region, machine, cancellationToken);
        }

        foreach (var each in this.Regions)
        {
            if (await this.FindAsync(each, machine, cancellationToken) is { } instance)
            {
                return instance;
            }
        }

        return null;
    }

    // R11: the instance of the machine in the region, refused unless it is tagged as the group's and the machine's; the
    // failure names the tag that isn't.
    private async Task<MachineInstance?> FindAsync(string region, string machine, CancellationToken cancellationToken)
    {
        var instance = await cloud.FindAsync(region, machine, cancellationToken);
        if (instance is null || (instance.Group == options.Group && instance.Machine == machine))
        {
            return instance;
        }

        var (tag, value, ours) = instance.Group != options.Group
            ? (GroupTag, instance.Group, $"group {options.Group}'s")
            : (MachineTag, instance.Machine, $"machine {machine}'s");
        logger.LogWarning(
            "{Instance} ({InstanceId}) in {Region} is tagged {Tag}={Value}, not {Ours}: machine {Machine}'s work does not act on it.",
            NameOf(machine), instance.Id, region, tag, value ?? "(none)", ours, machine);
        throw new WorkFailedException($"{NameOf(machine)} in {region} is tagged {tag}={value ?? "(none)"}, not {ours}: nothing was done.");
    }

    // R5, R6, R8, R25, ADR-0077: the type the provision's size is, the region's network, the image, then the instance,
    // bootstrapped with the provision's bundle for the type's architecture.
    private async Task<MachineInstance> MakeAsync(IMachineWorkReporter work, string version, string region, CancellationToken cancellationToken)
    {
        var machine = work.Machine.Id;
        var declared = work.Environment!;
        var types = await sizes.GetAsync(region, cancellationToken);
        var size = work.Assignment.Size;
        if (CatalogueComposer.TypeOf(declared, size, types) is not { } typeName
            || await sizes.TypeAsync(region, typeName, cancellationToken) is not { } type)
        {
            throw new WorkFailedException(
                declared.Sizes.FirstOrDefault(listed => listed.Key == size) is { } listed
                    ? $"{region}'s size {size} is {listed.Type}, which AWS doesn't offer there: nothing was made."
                    : size is null
                        ? $"{region} has no default size: nothing was made."
                        : $"{region} offers no size \"{size}\": nothing was made.");
        }

        var architecture = type.Type.Specification.Architecture;
        var userData = AwsCloudInit.Render(VmBundles.Choose(version, work.Assignment.Bundles, RidOf(architecture)), region, architecture);
        var name = NameOf(machine);
        await work.ReportAsync(MachinePhases.Provisioning, $"Making {name}, {type.Type.Type} in {region}.", cancellationToken);

        var network = await cloud.EnsureNetworkAsync(region, cancellationToken);
        if (network.Made)
        {
            logger.LogInformation(
                "Made group {Group}'s network in {Region}, cogito-{Group}-{Region}: subnet {Subnet}, security group {SecurityGroup}.",
                options.Group, region, options.Group, region, network.SubnetId, network.SecurityGroupId);
        }

        var image = await images.ForAsync(region, architecture, type, cancellationToken, work);
        var instance = await Steps.CloudAsync(
            "aws make", $"{name} {type.Type.Type} {region}", () => cloud.RunAsync(new InstanceRequest(machine, region, type.Type.Type, architecture, image.ImageId, userData, network), cancellationToken));
        var tpm = image.Tpm ? "with NitroTPM" : "with no TPM";
        logger.LogInformation(
            "Made {Instance} ({InstanceId}) for machine {Machine}: {Type} in {Region}, from {Image}, {Tpm}.",
            name, instance.Id, machine, type.Type.Type, region, image.ImageId, tpm);
        if (!image.Tpm)
        {
            logger.LogWarning(
                "{Instance} ({InstanceId}) has no TPM: {Type} has no NitroTPM 2.0, so machine {Machine} is a weak host, whose disk alone opens its stores (ADR-0058).",
                name, instance.Id, type.Type.Type, machine);
        }

        await work.ReportAsync(MachinePhases.Provisioning, $"{name} ({instance.Id}) is made, {tpm}; waiting up to {AgentTimeout.TotalMinutes:0} minutes for its agent.", cancellationToken);
        return instance;
    }

    // R13: an instance found stopped (or stopping) is started, waiting out stopping first.
    private async Task<MachineInstance> RunningAsync(MachineInstance instance, CancellationToken cancellationToken)
    {
        if (instance.State is InstanceState.Running or InstanceState.Pending)
        {
            return instance;
        }

        if (instance.State is not (InstanceState.Stopped or InstanceState.Stopping))
        {
            throw new WorkFailedException($"{NameOf(instance)} ({instance.Id}) is {instance.State.ToString().ToLowerInvariant()}: it can't be started.");
        }

        await Steps.CloudAsync("aws start", $"{NameOf(instance)} {instance.Id}", () => cloud.StartAsync(instance, cancellationToken));
        logger.LogInformation(
            "Started {Instance} ({InstanceId}) for machine {Machine}: {Type} in {Region}.", NameOf(instance), instance.Id, instance.Machine, instance.Type, instance.Region);
        return instance with { State = InstanceState.Running };
    }

    // R9: the instance's agent online, then its bootstrap done. An agent never online on an instance just made terminates it;
    // on one found, the work fails and leaves it. A bootstrap that failed terminates an instance just made, so the next
    // attempt runs it again; one found was there already and may hold the machine's harnesses, so it is left too. Before
    // either fails, what the machine wrote is read and logged in full, and its last lines end the failure (#44): its
    // console's output when its agent is not online, else the bootstrap's status and the end of its log.
    private async Task ReadyAsync(IMachineWorkReporter work, MachineInstance instance, bool made, CancellationToken cancellationToken)
    {
        var name = NameOf(instance);
        if (!await this.AgentAsync(instance, null, cancellationToken))
        {
            if (!made)
            {
                throw await this.AgentOfflineAsync(instance, $"{name}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes.", cancellationToken);
            }

            var offline = await this.AgentOfflineAsync(
                instance,
                $"{name}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes of its making, so it was terminated: the next attempt makes it again.",
                cancellationToken);
            logger.LogWarning(
                "{Instance} ({InstanceId})'s SSM Agent was not online within {Minutes} minutes of its making: terminating it.", name, instance.Id, AgentTimeout.TotalMinutes);
            await this.TerminateAsync(instance, cancellationToken);
            throw offline;
        }

        var online = $"{name}'s agent is online; waiting up to {BootstrapTimeout.TotalMinutes:0} minutes for its bootstrap.";
        logger.LogInformation("{Instance} ({InstanceId}) for machine {Machine}: {Message}", name, instance.Id, instance.Machine, online);
        await work.ReportAsync(MachinePhases.Provisioning, online, cancellationToken);

        var waited = Steps.Now;
        var bootstrap = await cloud.SendAsync(instance, MachineBootstrap.ReadyScript, BootstrapTimeout, cancellationToken);
        Steps.ScriptRan("aws bootstrap wait", null, waited, bootstrap.ExitCode, bootstrap.Output, bootstrap.TimedOut, bootstrap.Cut);
        if (bootstrap.TimedOut)
        {
            var log = await this.BootstrapLogAsync(instance, bootstrap, cancellationToken);
            throw new WorkFailedException(MachineOutput.EndingWith($"{name}'s bootstrap did not finish within {BootstrapTimeout.TotalMinutes:0} minutes.", log));
        }

        if (bootstrap.ExitCode is 0)
        {
            return;
        }

        var said = bootstrap.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
        var written = await this.BootstrapLogAsync(instance, bootstrap, cancellationToken);
        if (!made)
        {
            logger.LogWarning(
                "{Instance} ({InstanceId})'s bootstrap failed ({Said}): it was there already, and may hold machine {Machine}'s harnesses, so it is kept.",
                name,
                instance.Id,
                said,
                instance.Machine);
            throw new WorkFailedException(MachineOutput.EndingWith(
                $"{name}'s bootstrap failed ({said}); it was there already, and is kept: the platform deprovisions the machine and provisions it again.", written));
        }

        logger.LogWarning("{Instance} ({InstanceId})'s bootstrap failed ({Said}): terminating it.", name, instance.Id, said);
        await this.TerminateAsync(instance, cancellationToken);
        throw new WorkFailedException(MachineOutput.EndingWith($"{name}'s bootstrap failed ({said}), so it was terminated: the next attempt makes it again.", written));
    }

    // #44: an instance whose agent is not online, as the failure saying so, ended by the last lines of its console's
    // output, all of which is logged; a console that can't be read is logged and leaves the failure as it is.
    private async Task<WorkFailedException> AgentOfflineAsync(MachineInstance instance, string failure, CancellationToken cancellationToken)
    {
        string output;
        try
        {
            output = await Steps.CloudReadAsync("aws console output", $"{NameOf(instance)} {instance.Id}", () => cloud.ConsoleOutputAsync(instance, cancellationToken));
        }
        catch (WorkFailedException failed)
        {
            logger.LogWarning("{Instance} ({InstanceId})'s console output could not be read: {Reason}", NameOf(instance), instance.Id, failed.Message);
            return new WorkFailedException(failure);
        }

        logger.LogWarning(
            "{Instance} ({InstanceId})'s SSM Agent is not online. Its console output:\n{Output}", NameOf(instance), instance.Id, MachineOutput.Written(output));
        return new WorkFailedException(MachineOutput.EndingWith(failure, output));
    }

    // #44: a bootstrap that failed or ran out of time: its status file, said already, and the end of its log, read
    // now, both logged; the end of the log is returned, empty when it couldn't be read.
    private async Task<string> BootstrapLogAsync(MachineInstance instance, RunResult bootstrap, CancellationToken cancellationToken)
    {
        var log = string.Empty;
        var started = Steps.Now;
        try
        {
            var read = await cloud.SendAsync(instance, MachineBootstrap.LogScript, SetupActions.ReadTimeout, cancellationToken);
            Steps.ScriptRan("aws bootstrap log", null, started, read.ExitCode, read.Output, read.TimedOut, read.Cut);
            log = read.TimedOut ? string.Empty : read.Output;
        }
        catch (WorkFailedException failed)
        {
            Steps.Threw(Steps.Script, "aws bootstrap log", null, started, failed);
            logger.LogWarning("{Instance} ({InstanceId})'s bootstrap log could not be read: {Reason}", NameOf(instance), instance.Id, failed.Message);
        }

        logger.LogWarning(
            "{Instance} ({InstanceId})'s bootstrap did not succeed. Its status said:\n{Status}\nThe end of /var/log/cogito/bootstrap.log:\n{Log}",
            NameOf(instance),
            instance.Id,
            MachineOutput.Written(bootstrap.Output),
            MachineOutput.Written(log));
        return log;
    }

    // R9, R16: whether the instance's agent is online (and has pinged since, when given) within its time, asked every
    // AgentPoll.
    private async Task<bool> AgentAsync(MachineInstance instance, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var waited = this.time.GetTimestamp();
        while (!await cloud.AgentOnlineAsync(instance, since, cancellationToken))
        {
            if (this.time.GetElapsedTime(waited) >= AgentTimeout)
            {
                return false;
            }

            await Task.Delay(AgentPoll, this.time, cancellationToken);
        }

        return true;
    }

    private async Task TerminateAsync(MachineInstance instance, CancellationToken cancellationToken)
    {
        await Steps.CloudAsync("aws delete", $"{NameOf(instance)} {instance.Id}", () => cloud.TerminateAsync(instance, cancellationToken));
        logger.LogInformation(
            "Terminated {Instance} ({InstanceId}) for machine {Machine}: {Type} in {Region}.", NameOf(instance), instance.Id, instance.Machine, instance.Type, instance.Region);
    }

    // Setup's decisions over the launcher and bundles of the machine's instance (ADR-0048). The launcher runs no sudo, so
    // the only refusal it can report is a launcher that isn't there (exit 127): a bootstrap that didn't place it.
    private SetupActions Actions(MachineInstance instance) =>
        new(
            new RunCommandLauncher(cloud, instance, logger),
            new VmBundles(new AwsScripts(cloud, instance), RidOf(instance.Architecture), logger),
            logger,
            sudoRefused: $"There is no launcher on {NameOf(instance)} ({SetupActions.LauncherPath}): its bootstrap didn't place it. The platform deprovisions the machine and provisions it again.");

    private static string RidOf(string architecture) =>
        architecture switch
        {
            "x64" => "linux-x64",
            "arm64" => "linux-arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 instances, not {architecture}."),
        };
}
