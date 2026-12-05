using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// The provider <c>local</c> (feature 0171): harnesses on this machine, a gateway each (ADR-0028), installed and run
/// under systemd by Setup from signed bundles, reached as root only through the launcher (<see cref="ILauncher"/>,
/// ADR-0278, ADR-0340). Each action first asks Setup what it holds of the assignment's harness (<c>status --harness</c>,
/// ADR-0343) and the decisions Setup-driven providers share (<see cref="SetupActions"/>, ADR-0471) decide every step
/// from that. One action runs at a time, whichever harness it is for, since the machine is one. The machine is also its
/// one machine to report (feature 0029, ADR-0043): the environment its catalogue declares, read with Setup's
/// <c>machine-status</c> under the same one-at-a-time, so that a read never runs beside an action.
/// </summary>
public sealed class LocalProvider(
    ILauncher launcher,
    AssignmentBundles bundles,
    ILogger<LocalProvider> logger,
    Func<SizeSpecification>? machine = null,
    string environment = CatalogueOptions.DefaultKey) : IHarnessProvider, IMachineProvider
{
    public const string Name = "local";

    /// <summary>The check that <c>sudo</c> runs the launcher and its <c>check</c> passes (R7).</summary>
    public const string SetupCheck = "setup";

    /// <summary>What a refusal by <c>sudo</c> says to do.</summary>
    public const string SudoRefused = "sudo refused the launcher: reinstall the supervisor, which writes its sudoers rule.";

    private readonly SemaphoreSlim acting = new(1, 1);
    private readonly SetupActions actions = new(launcher, bundles, logger, SudoRefused);

    public string Kind => Name;

    // its one type, the machine it runs on (R2)
    public Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderType>>(
            [new ProviderType(CatalogueOptions.DefaultKey, (machine ?? (() => HostSpecification.Read(AppContext.BaseDirectory)))(), "Default")]);

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.actions.DeployAsync, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.actions.UpdateAsync, cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(work, (assigned, status, ct) => this.actions.ServiceAsync(assigned, status, "restart", ct), cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(work, (assigned, status, ct) => this.actions.ServiceAsync(assigned, status, "stop", ct), cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(work, (assigned, status, ct) => this.actions.ServiceAsync(assigned, status, "start", ct), cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.actions.RemoveAsync, cancellationToken);

    /// <summary>
    /// <c>setup</c>: <c>sudo -n</c> runs the launcher and its <c>check</c> passes. It changes nothing. Where a bundle is
    /// downloaded from is each assignment's to say (ADR-0019), so there is no address to check beforehand.
    /// </summary>
    public async Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        [await this.SetupCheckAsync(cancellationToken)];

    /// <summary>Its one machine (R4): the environment its catalogue declares, which is this machine.</summary>
    public Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Machine>>([Machine.OfEnvironment(environment)]);

    /// <summary>
    /// What Setup's <c>machine-status</c> says this machine is (R4), read under the semaphore every action holds, so that it
    /// waits for an action under way and none starts until it ends. A machine not its own is none of its to read.
    /// </summary>
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.Harness is not null || machine.Environment != environment)
        {
            return null;
        }

        await this.acting.WaitAsync(cancellationToken);
        try
        {
            return await this.actions.MachineStatusAsync(cancellationToken);
        }
        finally
        {
            this.acting.Release();
        }
    }

    private async Task ActAsync(IWorkReporter work, Func<IWorkReporter, GatewayStatus, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        // an id Setup could not name fails before anything waits or runs
        var harness = SetupActions.HarnessOf(work);
        await this.acting.WaitAsync(cancellationToken);
        try
        {
            await action(work, await this.actions.StatusAsync(harness, cancellationToken), cancellationToken);
        }
        finally
        {
            this.acting.Release();
        }
    }

    private async Task<PreflightCheck> SetupCheckAsync(CancellationToken cancellationToken)
    {
        if (bundles.Rid is null)
        {
            return PreflightCheck.Failed(
                SetupCheck,
                "The local provider runs harnesses on Linux, x64 or arm64, under systemd, which this machine is not.");
        }

        if (!File.Exists(launcher.Path))
        {
            return PreflightCheck.Failed(
                SetupCheck,
                $"There is no launcher at {launcher.Path}: install the supervisor with 'sudo ./supervisor.sh install …', which places it and its sudoers rule.");
        }

        var check = await launcher.RunAsync(["check"], null, SetupActions.ReadTimeout, cancellationToken);
        if (check.Succeeded)
        {
            return PreflightCheck.Passed(SetupCheck, $"sudo runs {launcher.Path}, and its check passed.");
        }

        if (check.RefusedBySudo)
        {
            return PreflightCheck.Failed(SetupCheck, SudoRefused);
        }

        var failing = check.Lines.Where(line => !line.StartsWith("ok:", StringComparison.Ordinal)).ToList();
        return PreflightCheck.Failed(
            SetupCheck,
            $"The launcher's check failed (exit code {check.ExitCode}): {(failing.Count > 0 ? string.Join(" ", failing) : "it said nothing")}");
    }
}
