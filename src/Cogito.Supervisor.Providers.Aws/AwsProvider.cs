using System.Collections.Concurrent;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Aws;

// The provider aws (feature 0010): an EC2 instance per harness in one account, scoped by the group's tag (ADR-0050),
// bootstrapped by cloud-init and driven by Setup through SSM Run Command (ADR-0048), stopped whenever its harness is left
// stopped (ADR-0036's rule). Every action finds the harness's instance in its region by the group's and the harness's
// tags, and refuses one named for the harness that isn't tagged so; then reads its state, and Setup's status decides the
// rest (SetupActions), so each is safe to repeat, by this supervisor or another of the group. Actions for different
// harnesses run at once; on one harness's instance, one action or read at a time. Each instance is a machine to report
// (ADR-0043): read with Setup's machine-status when it runs and its agent is online. Its machine work (ADR-0044) takes the
// same lock: configure and update are Setup's targets, and a reboot is EC2's, after which the agent is waited for. A
// harness whose owner chose its supervisor's custody has its key made in Secrets Manager before its instance, read at each
// install and sealed to the instance (R14, ADR-0056): the instance's role reads no secret. Run Command carries no secret
// input, so the connection key is sealed too (R10). Instances are Debian 13, with NitroTPM where the type has it (R25,
// ADR-0057, ADR-0058).
internal sealed class AwsProvider(
    IAwsCloud cloud,
    ProviderContext context,
    AwsOptions options,
    AwsSizes sizes,
    AwsImages images,
    SecretsManagerHarnessKeys keys,
    ILogger logger,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider
{
    public const string GroupTag = "cogito-group";

    public const string HarnessTag = "cogito-harness";

    public const string EnvironmentTag = "cogito-environment";

    // R9: how long an instance's agent is waited for, and how often it is asked.
    public static readonly TimeSpan AgentTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan AgentPoll = TimeSpan.FromSeconds(10);

    // R9: how long cloud-init is waited for.
    public static readonly TimeSpan BootstrapTimeout = TimeSpan.FromMinutes(15);

    // R9: the one command run besides the launcher and the bundle's: it waits for cloud-init and says how it ended (0 done,
    // 1 an error, 2 done with warnings).
    public const string ReadyScript = "cloud-init status --wait --long";

    private readonly TimeProvider time = time ?? TimeProvider.System;

    // R12: a lock per instance, by its harness, taken by the harness's actions and its machine's reads alike, so that Setup
    // runs one target at a time on it (launcher contract 2.2).
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    // the account the credentials are in, once STS has said (ADR-0065)
    private string? account;

    public string Kind => AwsRegistration.Name;

    public static string NameOf(string harness) => $"harness-{harness}";

    public static string NameOf(HarnessInstance instance) => instance.Name ?? instance.Id;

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

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.DeployOnInstanceAsync, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.UpdateOnInstanceAsync, cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RestartOnInstanceAsync, cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.StartOnInstanceAsync, cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.StopOnInstanceAsync, cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.RemoveOnInstanceAsync, cancellationToken);

    // R16: a machine per instance of the group, in every region of the catalogue, tagged as a harness's and named as its
    // instance is, as FindAsync acts on no other.
    public async Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken) =>
        [
            .. (await cloud.ListAsync(this.Regions, cancellationToken))
                .Where(this.IsHarnesss)
                .Select(instance => Machine.OfHarness(instance.Harness!)),
        ];

    // R16: what Setup's machine-status says the harness's instance is, under its lock; none for an instance that isn't
    // running (stopped with its stopped harness), or whose agent isn't online, which can't run one.
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.Harness is not { } harness)
        {
            return null;
        }

        return await this.HoldingAsync(harness, async () =>
        {
            var instance = await this.LocateAsync(harness, null, cancellationToken);
            if (instance is not { State: InstanceState.Running })
            {
                logger.LogDebug("Harness {Harness}'s instance is {State}: its machine is not read.", harness, instance?.State.ToString().ToLowerInvariant() ?? "not there");
                return null;
            }

            if (!await cloud.AgentOnlineAsync(instance, null, cancellationToken))
            {
                logger.LogDebug("{Instance}'s SSM Agent is not online: its machine is not read.", NameOf(instance));
                return null;
            }

            return await this.Actions(instance).MachineStatusAsync(cancellationToken);
        }, cancellationToken);
    }

    // ADR-0044: configure, Setup's machine-configure on the harness's running instance, under its lock.
    public Task ConfigureAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(work, (instance, ct) => this.Actions(instance).MachineConfigureAsync(work, ct), cancellationToken);

    // ADR-0044: update, Setup's machine-update on the harness's running instance, under its lock.
    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(work, (instance, ct) => this.Actions(instance).MachineUpdateAsync(work, ct), cancellationToken);

    // R16: reboot, EC2's reboot of the harness's running instance; then its agent, waited for until it has pinged since,
    // so that the machine can be read. Setup's machine-reboot isn't used: a command cut off by its own reboot couldn't be
    // told from one that failed. An agent not back within its time is logged, and the platform fails a reboot that doesn't
    // come back.
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async (instance, ct) =>
            {
                await work.ReportAsync(MachinePhases.Rebooting, $"Rebooting {NameOf(instance)} ({instance.Id}) through EC2.", ct);
                var since = this.time.GetUtcNow();
                await cloud.RebootAsync(instance, ct);
                logger.LogInformation(
                    "Rebooted {Instance} ({InstanceId}) for harness {Harness}: {Type} in {Region}.", NameOf(instance), instance.Id, instance.Harness, instance.Type, instance.Region);
                if (!await this.AgentAsync(instance, since, ct))
                {
                    logger.LogWarning(
                        "{Instance}'s SSM Agent was not online within {Minutes} minutes of its reboot: its machine is read at its next read.", NameOf(instance), AgentTimeout.TotalMinutes);
                }
            },
            cancellationToken);

    // Machine work on a harness's instance, under its lock: the work names the harness, whose instance must be there and
    // running, its agent online. A stopped harness's instance isn't started for its machine's sake (ADR-0036, ADR-0043).
    private async Task WorkAsync(IMachineWorkReporter work, Func<HarnessInstance, CancellationToken, Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Machine.Of(work.Assignment).Harness is not { } harness || !Guid.TryParseExact(harness, "N", out _))
        {
            throw new WorkFailedException($"This supervisor's machines are its harnesses' instances, not {work.Assignment.Named}'s: nothing was run.");
        }

        await this.HoldingAsync(harness, async () =>
        {
            var instance = await this.LocateAsync(harness, null, cancellationToken) ?? throw None(harness);
            if (instance.State is not (InstanceState.Running or InstanceState.Pending))
            {
                throw new WorkFailedException(
                    $"{NameOf(instance)} is {instance.State.ToString().ToLowerInvariant()}: its harness is stopped, and its machine is worked on when it runs again.");
            }

            if (!await this.AgentAsync(instance, null, cancellationToken))
            {
                throw new WorkFailedException($"{NameOf(instance)}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes.");
            }

            await act(instance, cancellationToken);
            return 0;
        }, cancellationToken);
    }

    // R4, R5, R9, R12, R13, R14: under supervisor custody, the key first; then the instance made when there is none, else
    // found and started; ready; then Setup's deploy, given the key when it installs; then stopped when the target is.
    private async Task DeployOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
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

        var instance = await this.FindAsync(region, harness, cancellationToken);
        var made = instance is null;
        instance = instance is null
            ? await this.MakeAsync(work, harness, version, region, cancellationToken)
            : await this.RunningAsync(instance, cancellationToken);

        var actions = this.Actions(instance);
        await this.ReadyAsync(work, instance, actions, made, cancellationToken);
        var status = await actions.StatusAsync(harness, cancellationToken);
        var storeKey = held && SetupActions.Installs(status, version) ? new HeldKey(await keys.ReadAsync(harness, key, cancellationToken)) : null;
        await actions.DeployAsync(work, status, cancellationToken, storeKey);
        await this.LeaveAsync(work, instance, cancellationToken);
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

    private async Task UpdateOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (instance, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.UpdateAsync(work, status, cancellationToken);
        await this.LeaveAsync(work, instance, cancellationToken);
    }

    private async Task RestartOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.ServiceAsync(work, status, "restart", cancellationToken);
    }

    private async Task StartOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.ServiceAsync(work, status, "start", cancellationToken);
    }

    // R13: an instance stopped is done; one stopping is waited for; otherwise Setup stops the gateway, then the instance is
    // stopped.
    private async Task StopOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var instance = await this.LocateAsync(harness, work.Environment?.Region, cancellationToken) ?? throw None(harness);
        switch (instance.State)
        {
            case InstanceState.Stopped:
                await work.ReportAsync(WorkPhases.Stopped, $"{NameOf(instance)} is stopped.", await this.ReferenceAsync(instance, cancellationToken), cancellationToken);
                return;
            case InstanceState.Stopping:
                await this.StopInstanceAsync(instance, cancellationToken);
                await work.ReportAsync(WorkPhases.Stopped, $"{NameOf(instance)} is stopped.", await this.ReferenceAsync(instance, cancellationToken), cancellationToken);
                return;
        }

        instance = await this.RunningAsync(instance, cancellationToken);
        var actions = this.Actions(instance);
        await this.ReadyAsync(work, instance, actions, made: false, cancellationToken);
        await actions.ServiceAsync(work, await actions.StatusAsync(harness, cancellationToken), "stop", cancellationToken);
        await this.StopInstanceAsync(instance, cancellationToken);
    }

    // R15: the instance terminated, its volume and network interface with it, whatever KeepData says; the region's network
    // and the image stay. Then the harness's key, if it has one, whatever its custody; by its key name, and kept when the
    // assignment says (feature 0036 R7).
    private async Task RemoveOnInstanceAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        if (await this.LocateAsync(harness, work.Environment?.Region, cancellationToken) is not { } instance)
        {
            var noKey = await this.ForgetKeyAsync(work, harness, cancellationToken);
            await work.ReportAsync(WorkPhases.Gone, $"There is no instance for harness {harness}{noKey}.", cancellationToken: cancellationToken);
            return;
        }

        await work.ReportAsync(
            WorkPhases.Removing, $"Terminating {NameOf(instance)} ({instance.Id}), with its volume and network interface.", await this.ReferenceAsync(instance, cancellationToken), cancellationToken);
        await this.TerminateAsync(instance, cancellationToken);
        var key = await this.ForgetKeyAsync(work, harness, cancellationToken);
        await work.ReportAsync(WorkPhases.Gone, $"{NameOf(instance)} ({instance.Id}) is terminated, with its volume and network interface{key}.", cancellationToken: cancellationToken);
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

    // An action, under its harness's instance's lock.
    private async Task ActAsync(IWorkReporter work, Func<IWorkReporter, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        await this.HoldingAsync(harness, async () =>
        {
            await action(work, cancellationToken);
            return 0;
        }, cancellationToken);
    }

    // Holds the lock of the harness's instance (32 hexadecimal digits) while it runs.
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

    // The catalogue's regions, where the group's instances may be.
    private IReadOnlyList<string> Regions => [.. context.Catalogue.Environments.Select(RegionOf)];

    private static WorkFailedException None(string harness) =>
        new($"There is no instance for harness {harness}: deploy it first.");

    private static bool Runs(IWorkReporter work) => work.Assignment.Target?.Run != "stopped";

    // R4: the assignment's region, its environment's (ADR-0064).
    private static string RegionOf(IWorkReporter work) =>
        work.Environment is { } environment
            ? RegionOf(environment)
            : throw new WorkFailedException("The assignment names no environment to make the harness's instance in.");

    // a cloud environment's region, which its configuration names
    private static string RegionOf(ConfiguredEnvironment environment) =>
        environment.Region ?? throw new InvalidOperationException("An aws environment is configured with its region.");

    // The instance as R4 names it, refused unless the group's.
    private bool IsHarnesss(HarnessInstance instance) =>
        instance.Group == options.Group && instance.Harness is { } tag && Guid.TryParseExact(tag, "N", out _) && instance.Name == NameOf(tag);

    // The reference the platform shows: the instance's name, region, type, id, and whether it has a TPM.
    private async Task<string> ReferenceAsync(HarnessInstance instance, CancellationToken cancellationToken)
    {
        var tpm = (await sizes.TypeAsync(instance.Region, instance.Type, cancellationToken))?.Tpm ?? false;
        return Reference(instance, tpm);
    }

    private static string Reference(HarnessInstance instance, bool tpm) =>
        $"{NameOf(instance)} ({instance.Region}, {instance.Type}, {instance.Id}, {(tpm ? "TPM" : "no TPM")})";

    // The harness's instance, found running and ready, and what Setup holds of the harness on it: for every action but
    // deploy, remove and stop, which fail when there is no instance.
    private async Task<(HarnessInstance Instance, SetupActions Actions, GatewayStatus Status)> ReachAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var instance = await this.LocateAsync(harness, work.Environment?.Region, cancellationToken) ?? throw None(harness);
        instance = await this.RunningAsync(instance, cancellationToken);
        var actions = this.Actions(instance);
        await this.ReadyAsync(work, instance, actions, made: false, cancellationToken);
        return (instance, actions, await actions.StatusAsync(harness, cancellationToken));
    }

    // The harness's instance in its region, or, with none named, in any region of the catalogue.
    private async Task<HarnessInstance?> LocateAsync(string harness, string? region, CancellationToken cancellationToken)
    {
        if (region is { Length: > 0 })
        {
            return await this.FindAsync(region, harness, cancellationToken);
        }

        foreach (var each in this.Regions)
        {
            if (await this.FindAsync(each, harness, cancellationToken) is { } instance)
            {
                return instance;
            }
        }

        return null;
    }

    // R4: the instance of the harness in the region, refused unless it is tagged as the group's and the harness's.
    private async Task<HarnessInstance?> FindAsync(string region, string harness, CancellationToken cancellationToken)
    {
        var instance = await cloud.FindAsync(region, harness, cancellationToken);
        if (instance is not null && (instance.Group != options.Group || instance.Harness != harness))
        {
            logger.LogWarning(
                "{Instance} ({InstanceId}) in {Region} is tagged {GroupTag}={Group} and {HarnessTag}={Tagged}, not group {Ours}'s harness {Harness}: it is not acted on.",
                NameOf(harness), instance.Id, region, GroupTag, instance.Group ?? "(none)", HarnessTag, instance.Harness ?? "(none)", options.Group, harness);
            throw new WorkFailedException($"{NameOf(harness)} in {region} is not this harness's instance: nothing was done.");
        }

        return instance;
    }

    // R4, R5, R6, R8, R25: the type the assignment's size is, the region's network, the image, then the instance.
    private async Task<HarnessInstance> MakeAsync(IWorkReporter work, string harness, string version, string region, CancellationToken cancellationToken)
    {
        var declared = work.Environment ?? throw new WorkFailedException($"This supervisor offers no environment {region}: nothing was made.");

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
        var userData = AwsCloudInit.Render(VmBundles.Choose(work, version, RidOf(architecture)), region, architecture);
        var name = NameOf(harness);
        await work.ReportAsync(WorkPhases.Provisioning, $"Making {name}, {type.Type.Type} in {region}.", cancellationToken: cancellationToken);

        var network = await cloud.EnsureNetworkAsync(region, cancellationToken);
        if (network.Made)
        {
            logger.LogInformation(
                "Made group {Group}'s network in {Region}, cogito-{Group}-{Region}: subnet {Subnet}, security group {SecurityGroup}.",
                options.Group, region, options.Group, region, network.SubnetId, network.SecurityGroupId);
        }

        var image = await images.ForAsync(region, architecture, type, cancellationToken);
        var instance = await cloud.RunAsync(new InstanceRequest(harness, region, type.Type.Type, architecture, image.ImageId, userData, network), cancellationToken);
        var reference = Reference(instance, image.Tpm);
        logger.LogInformation(
            "Made {Instance} ({InstanceId}) for harness {Harness}: {Type} in {Region}, from {Image}, {Tpm}.",
            name, instance.Id, harness, type.Type.Type, region, image.ImageId, image.Tpm ? "with NitroTPM" : "with no TPM");
        if (!image.Tpm)
        {
            logger.LogWarning(
                "{Instance} ({InstanceId}) has no TPM: {Type} has no NitroTPM 2.0, so harness {Harness}'s machine is a weak host, whose disk alone opens its store (ADR-0058).",
                name, instance.Id, type.Type.Type, harness);
        }

        await work.ReportAsync(WorkPhases.Provisioning, $"{name} is made; waiting for its agent and bootstrap.", reference, cancellationToken);
        return instance;
    }

    // R13: an instance found stopped (or stopping) is started, waiting out stopping first.
    private async Task<HarnessInstance> RunningAsync(HarnessInstance instance, CancellationToken cancellationToken)
    {
        if (instance.State is InstanceState.Running or InstanceState.Pending)
        {
            return instance;
        }

        if (instance.State is not (InstanceState.Stopped or InstanceState.Stopping))
        {
            throw new WorkFailedException($"{NameOf(instance)} ({instance.Id}) is {instance.State.ToString().ToLowerInvariant()}: it can't be started.");
        }

        await cloud.StartAsync(instance, cancellationToken);
        logger.LogInformation(
            "Started {Instance} ({InstanceId}) for harness {Harness}: {Type} in {Region}.", NameOf(instance), instance.Id, instance.Harness, instance.Type, instance.Region);
        return instance with { State = InstanceState.Running };
    }

    // R9: the instance's agent online, then cloud-init done. An agent never online on an instance just made, or a bootstrap
    // that failed where Setup holds nothing of the harness, terminates the instance, so the next attempt makes it again; a
    // bootstrap that failed where something is installed is logged and the action goes on.
    private async Task ReadyAsync(IWorkReporter work, HarnessInstance instance, SetupActions actions, bool made, CancellationToken cancellationToken)
    {
        var name = NameOf(instance);
        if (!await this.AgentAsync(instance, null, cancellationToken))
        {
            if (!made)
            {
                throw new WorkFailedException($"{name}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes.");
            }

            logger.LogWarning("{Instance}'s SSM Agent was not online within {Minutes} minutes of its making: terminating it.", name, AgentTimeout.TotalMinutes);
            await this.TerminateAsync(instance, cancellationToken);
            throw new WorkFailedException(
                $"{name}'s SSM Agent was not online within {AgentTimeout.TotalMinutes:0} minutes of its making, so it was terminated: the next attempt makes it again.");
        }

        var bootstrap = await cloud.SendAsync(instance, ReadyScript, BootstrapTimeout, cancellationToken);
        if (bootstrap.TimedOut)
        {
            throw new WorkFailedException($"{name}'s bootstrap did not finish within {BootstrapTimeout.TotalMinutes:0} minutes.");
        }

        if (bootstrap.ExitCode is 0 or 2)
        {
            return;
        }

        var harness = SetupActions.HarnessOf(work);
        var said = bootstrap.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
        if (await HeldAsync(actions, harness, cancellationToken) is { Exists: true } held)
        {
            logger.LogWarning("{Instance}'s bootstrap failed ({Said}), but it holds {Held} of harness {Harness}: going on.", name, said, held.Description, harness);
            return;
        }

        logger.LogWarning("{Instance}'s bootstrap failed ({Said}) and it holds nothing of harness {Harness}: terminating it.", name, said, harness);
        await this.TerminateAsync(instance, cancellationToken);
        throw new WorkFailedException($"{name}'s bootstrap failed ({said}), so it was terminated: the next attempt makes it again.");
    }

    // R9, R16: whether the instance's agent is online (and has pinged since, when given) within its time, asked every
    // AgentPoll.
    private async Task<bool> AgentAsync(HarnessInstance instance, DateTimeOffset? since, CancellationToken cancellationToken)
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

    // R13: a harness left stopped has its instance stopped, after Setup has stopped the gateway.
    private async Task LeaveAsync(IWorkReporter work, HarnessInstance instance, CancellationToken cancellationToken)
    {
        if (!Runs(work))
        {
            await this.StopInstanceAsync(instance, cancellationToken);
        }
    }

    private async Task StopInstanceAsync(HarnessInstance instance, CancellationToken cancellationToken)
    {
        await cloud.StopAsync(instance, cancellationToken);
        logger.LogInformation(
            "Stopped {Instance} ({InstanceId}) for harness {Harness}: {Type} in {Region}.", NameOf(instance), instance.Id, instance.Harness, instance.Type, instance.Region);
    }

    private async Task TerminateAsync(HarnessInstance instance, CancellationToken cancellationToken)
    {
        await cloud.TerminateAsync(instance, cancellationToken);
        logger.LogInformation(
            "Terminated {Instance} ({InstanceId}) for harness {Harness}: {Type} in {Region}.", NameOf(instance), instance.Id, instance.Harness, instance.Type, instance.Region);
    }

    // Setup's decisions over the launcher and bundles of the harness's instance (ADR-0048). The launcher runs no sudo, so
    // the only refusal it can report is a launcher that isn't there (exit 127): a bootstrap that didn't place it.
    private SetupActions Actions(HarnessInstance instance) =>
        new(
            new RunCommandLauncher(cloud, instance, logger),
            new VmBundles(new AwsScripts(cloud, instance), RidOf(instance.Architecture), logger),
            logger,
            sudoRefused: $"There is no launcher on {NameOf(instance)} ({SetupActions.LauncherPath}): its bootstrap didn't place it. Remove the harness and deploy it again.");

    private static string RidOf(string architecture) =>
        architecture switch
        {
            "x64" => "linux-x64",
            "arm64" => "linux-arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 instances, not {architecture}."),
        };
}
