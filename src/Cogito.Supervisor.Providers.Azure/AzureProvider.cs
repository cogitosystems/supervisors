using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure;

// The provider azure (feature 0009): a VM per harness in one resource group (ADR-0031), bootstrapped by cloud-init and
// driven by Setup through managed Run Command (ADR-0030), deallocated whenever its harness is left stopped (ADR-0036).
// Every action finds the harness's VM by name and acts on it only when it is tagged as the harness's; then reads its
// power, and Setup's status decides the rest (SetupActions, unchanged), so each is safe to repeat, by this supervisor or
// another of the environment. Actions for different harnesses run at once.
internal sealed class AzureProvider(
    IAzureCloud cloud,
    ProviderContext context,
    AzureOptions options,
    AzureSizes sizes,
    ILogger<AzureProvider> logger,
    TimeProvider? time = null) : IHarnessProvider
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

    public string Kind => AzureRegistration.Name;

    public static string NameOf(string harness) => $"harness-{harness}";

    public Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken) => sizes.GetAsync(environment, cancellationToken);

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        new AzurePreflight(cloud, options, context.Catalogue, sizes, this.time).RunAsync(cancellationToken);

    // R4, R5, R10, R11: a VM made when there is none, else found and started; then Setup's deploy; then deallocated when
    // the target is stopped.
    public async Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        var version = SetupActions.RequireVersion(work);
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
        await actions.DeployAsync(work, await actions.StatusAsync(harness, cancellationToken), cancellationToken);
        await this.LeaveAsync(work, vm, cancellationToken);
    }

    public async Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (vm, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.UpdateAsync(work, status, cancellationToken);
        await this.LeaveAsync(work, vm, cancellationToken);
    }

    public async Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.ServiceAsync(work, status, "restart", cancellationToken);
    }

    public async Task StartAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var (_, actions, status) = await this.ReachAsync(work, cancellationToken);
        await actions.ServiceAsync(work, status, "start", cancellationToken);
    }

    // R11: a VM deallocated is stopped already; one powered off but allocated is deallocated; otherwise Setup stops the
    // gateway, then the VM is deallocated.
    public async Task StopAsync(IWorkReporter work, CancellationToken cancellationToken)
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

    // R12: the VM deleted, its disk, NIC and address with it, whatever KeepData says; the region's network stays.
    public async Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken)
    {
        var harness = SetupActions.HarnessOf(work);
        if (await this.FindAsync(harness, cancellationToken) is not { } vm)
        {
            await work.ReportAsync(WorkPhases.Gone, $"There is no VM for harness {harness} in {options.ResourceGroup}.", cancellationToken: cancellationToken);
            return;
        }

        await work.ReportAsync(WorkPhases.Removing, $"Deleting {vm.Name}, with its disk, network interface and address.", Reference(vm), cancellationToken);
        await this.DeleteAsync(vm, cancellationToken);
        await work.ReportAsync(WorkPhases.Gone, $"{vm.Name} is deleted, with its disk, network interface and address.", cancellationToken: cancellationToken);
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
        var region = work.Assignment.Environment is { Length: > 0 } environment
            ? environment
            : throw new WorkFailedException("The assignment names no environment to make the harness's VM in.");
        if (context.Catalogue.Environments.FirstOrDefault(declared => declared.Key == region) is not { } declared)
        {
            throw new WorkFailedException($"This supervisor offers no environment {region}: nothing was made.");
        }

        var types = await sizes.GetAsync(region, cancellationToken);
        var size = work.Assignment.Size;
        if (CatalogueComposer.TypeOf(context.Catalogue, region, size, types) is not { } type)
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
        var reference = $"{name} ({region}, {type})";
        await work.ReportAsync(WorkPhases.Provisioning, $"Making {name}, {type} in {region}.", reference, cancellationToken);
        await cloud.EnsureNetworkAsync(region, cancellationToken);

        HarnessVm vm;
        try
        {
            vm = await cloud.CreateAsync(new VmRequest(name, harness, region, type, architecture, userData), cancellationToken);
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

        logger.LogInformation("Made {Vm} for harness {Harness}: {Size} in {Region}.", name, harness, type, region);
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
        var waited = this.time.GetTimestamp();
        while (!await cloud.AgentReadyAsync(vm.Name, cancellationToken))
        {
            if (this.time.GetElapsedTime(waited) >= AgentTimeout)
            {
                throw new WorkFailedException($"{vm.Name}'s VM agent did not report ready within {AgentTimeout.TotalMinutes:0} minutes.");
            }

            await Task.Delay(AgentPoll, this.time, cancellationToken);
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
            new VmBundles(cloud, vm.Name, RidOf(vm.Architecture), logger),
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
