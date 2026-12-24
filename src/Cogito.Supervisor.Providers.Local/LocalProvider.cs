using Cogito.Supervisor.Bundles;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// The provider <c>local</c> (feature 0171): harnesses on this machine, a gateway each (ADR-0028), installed and run
/// under systemd by Setup from signed bundles, reached as root only through the launcher (<see cref="ILauncher"/>,
/// ADR-0278, ADR-0340). Each action first asks Setup what it holds of the assignment's harness (<c>status --harness</c>,
/// ADR-0343) and the decisions Setup-driven providers share (<see cref="SetupActions"/>, ADR-0471) decide every step
/// from that. One action runs at a time, whichever harness it is for, since the machine is one. The machine is also its
/// one machine to report (feature 0029, ADR-0043): its environment, named by this machine's location (ADR-0064), read with Setup's
/// <c>machine-status</c> under the same one-at-a-time, so that a read never runs beside an action; and it carries out the
/// machine's work under it too (ADR-0044): <c>machine-configure</c>, <c>machine-update</c>, and <c>machine-reboot</c>,
/// which reboots the machine the supervisor runs on.
/// </summary>
/// <param name="data">
/// Where it remembers the reboot it ran (<see cref="RebootFile"/>), so that the same piece of work, read again once the
/// machine is back, doesn't reboot it again; none: it doesn't remember.
/// </param>
/// <param name="bootId">This boot's id, which changes at every boot; none where it can't be read. By default the kernel's.</param>
public sealed class LocalProvider(
    ILauncher launcher,
    AssignmentBundles bundles,
    ILogger<LocalProvider> logger,
    Func<SizeSpecification>? machine = null,
    Func<string>? location = null,
    string? data = null,
    Func<string?>? bootId = null,
    TimeProvider? time = null) : IHarnessProvider, IMachineProvider, IMachineLogs
{
    public const string Name = "local";

    /// <summary>The type its one machine is offered as, and so its one size's key (R2).</summary>
    public const string MachineType = "default";

    /// <summary>The check that <c>sudo</c> runs the launcher and its <c>check</c> passes (R7).</summary>
    public const string SetupCheck = "setup";

    /// <summary>What a refusal by <c>sudo</c> says to do.</summary>
    public const string SudoRefused = "sudo refused the launcher: reinstall the supervisor, which writes its sudoers rule.";

    /// <summary>The file in its data folder that remembers the reboot it ran: the work's epoch, and the boot it ran in.</summary>
    public const string RebootFile = "machine-reboot";

    // What logs --latest is given (feature 0088, ADR-0097): the launcher's output is read whole through its pipe, so what
    // the protocol's answer carries, less room for the lines before the last.
    public const int MaxLogBytes = 23_000;

    /// <summary>
    /// How long after <c>machine-reboot</c> the machine is taken to be going down, and isn't read: the platform fails a
    /// reboot not back within it (cogito2 spec 0267, R17).
    /// </summary>
    public static readonly TimeSpan GoingDown = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim acting = new(1, 1);

    // this machine's location (ADR-0065): read from its machine id the first time it is asked for, and kept
    private readonly Lazy<string> located = new(location ?? (() => LocalMachineId.Location()));

    private string Location => this.located.Value;
    private readonly SetupActions actions = new(launcher, bundles, logger, SudoRefused);
    private readonly TimeProvider time = time ?? TimeProvider.System;
    private readonly Func<string?> bootId = bootId ?? KernelBootId;
    private DateTimeOffset? rebooted;

    public string Kind => Name;

    // its one type, the machine it runs on (R2)
    // its one environment's location, this machine's (ADR-0065), read once
    public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        Task.FromResult(this.Location);

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderType>>(
            [new ProviderType(MachineType, (machine ?? (() => HostSpecification.Read(AppContext.BaseDirectory)))(), "Default")]);

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, (w, status, ct) => this.actions.DeployAsync(w, status, ct), cancellationToken);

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

    /// <summary>
    /// What Setup's <c>machine-status</c> says this machine is (R4), read under the semaphore every action holds, so that it
    /// waits for an action under way and none starts until it ends. Its machine is the one the platform holds at its one
    /// environment's location, by the id the platform gives it (feature 0061 R7, ADR-0076); a machine at another location is
    /// none of its to read.
    /// </summary>
    public async Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.Location != this.Location)
        {
            return null;
        }

        await this.acting.WaitAsync(cancellationToken);
        try
        {
            if (this.rebooted is { } since && this.time.GetUtcNow() - since < GoingDown)
            {
                // machine-reboot has run: the machine is going down, and this supervisor with it, and its next start reads it
                logger.LogDebug("The machine is rebooting: it is read at the supervisor's next start.");
                return null;
            }

            return await this.actions.MachineStatusAsync(cancellationToken);
        }
        finally
        {
            this.acting.Release();
        }
    }

    // Its one machine's latest logs, or a harness's on it (feature 0088 R5, ADR-0096): Setup's logs through its launcher,
    // never under the semaphore every action holds, so that a read is answered while an install is stuck. A machine at
    // another location isn't this one; a machine going down for its reboot can't be read.
    public async Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (machine.Location != this.Location)
        {
            return MachineLogs.Failed($"Machine {machine.Id} is held at the location {machine.Location}, and this machine is at {this.Location}: it isn't this one.");
        }

        if (this.rebooted is { } since && this.time.GetUtcNow() - since < GoingDown)
        {
            return MachineLogs.Unreachable("The machine is rebooting.");
        }

        return await this.actions.LatestLogsAsync(harness, MaxLogBytes, cancellationToken);
    }

    /// <summary><c>maintain</c> (ADR-0044): Setup's <c>machine-configure</c> on its one machine, under the semaphore every action holds.</summary>
    public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(work, () => this.actions.MachineConfigureAsync(work, cancellationToken), cancellationToken);

    /// <summary><c>update</c> (ADR-0044): Setup's <c>machine-update</c> on its one machine, under the semaphore every action holds.</summary>
    public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(work, () => this.actions.MachineUpdateAsync(work, cancellationToken), cancellationToken);

    /// <summary>
    /// <c>reboot</c> (ADR-0044): reports rebooting, then Setup's <c>machine-reboot</c>, which exits before the reboot takes
    /// the machine, and this supervisor, down; its next start reads and reports the machine (ADR-0043). It remembers the
    /// work's epoch and the boot it ran in first, so that the same work, still live when the supervisor starts again,
    /// finds the machine booted since and doesn't reboot it again: it is done, and the platform ends it.
    /// </summary>
    public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) =>
        this.WorkAsync(
            work,
            async () =>
            {
                var boot = this.bootId();
                if (boot is not null && this.RebootedIn(work.Assignment.Epoch) is { } ranIn && ranIn != boot)
                {
                    logger.LogInformation(
                        "Machine {Machine} has booted since epoch {Epoch}'s reboot was run: it isn't rebooted again.", work.Assignment.Named, work.Assignment.Epoch);
                    await work.ReportAsync(MachinePhases.Rebooting, "The machine has rebooted.", cancellationToken);
                    return;
                }

                await work.ReportAsync(MachinePhases.Rebooting, "Rebooting the machine.", cancellationToken);
                this.Remember(work.Assignment.Epoch, boot);
                await this.actions.MachineRebootAsync(cancellationToken);
                this.rebooted = this.time.GetUtcNow();
                logger.LogInformation(
                    "Machine {Machine} is rebooting: the supervisor stops with it, and reports the machine when it starts again.", work.Assignment.Named);
            },
            cancellationToken);

    /// <summary>
    /// <c>provision</c>, <c>start</c>, <c>stop</c>, <c>deprovision</c> (feature 0061 R7, ADR-0075): never given to a
    /// machine-bound kind, whose machine is its own host, there from the claim; each fails, and nothing is run.
    /// </summary>
    public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Never("provisioned");

    /// <inheritdoc cref="ProvisionAsync"/>
    public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Never("started by the platform");

    /// <inheritdoc cref="ProvisionAsync"/>
    public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Never("stopped by the platform");

    /// <inheritdoc cref="ProvisionAsync"/>
    public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Never("deprovisioned");

    private static Task Never(string done) =>
        Task.FromException(new WorkFailedException($"{Name}'s machine is the supervisor's own host: it is never {done}."));

    // Machine work on its one machine, under the semaphore every action holds; a machine not its own fails before anything waits.
    private async Task WorkAsync(IMachineWorkReporter work, Func<Task> act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (work.Machine.Location != this.Location)
        {
            throw new WorkFailedException($"This supervisor's one machine is at location {this.Location}, not {work.Machine.Location}: nothing was run.");
        }

        await this.acting.WaitAsync(cancellationToken);
        try
        {
            await act();
        }
        finally
        {
            this.acting.Release();
        }
    }

    // The boot the reboot of that epoch was run in, as remembered; none when no reboot of that epoch was.
    private string? RebootedIn(int epoch)
    {
        if (data is null || !File.Exists(Path.Combine(data, RebootFile)))
        {
            return null;
        }

        var remembered = File.ReadAllText(Path.Combine(data, RebootFile)).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return remembered is [var ran, var boot] && ran == epoch.ToString(System.Globalization.CultureInfo.InvariantCulture) ? boot : null;
    }

    private void Remember(int epoch, string? boot)
    {
        if (data is null || boot is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(Path.Combine(data, RebootFile), $"{epoch.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n{boot}\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // not remembered: the same work read again once the machine is back would reboot it once more, which the platform ends
            logger.LogWarning("The reboot could not be remembered in {Folder}: {Reason}", data, exception.Message);
        }
    }

    // The kernel's id of this boot, new at every boot; none where there is none (not Linux).
    private static string? KernelBootId()
    {
        const string path = "/proc/sys/kernel/random/boot_id";
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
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

        // a new machine: the launcher runs, and holds no Setup to check with until a harness is deployed (ADR-0061)
        if (check.ExitCode == 2 && check.Lines.LastOrDefault() is { } refused
            && refused.StartsWith(SetupActions.LauncherPrefix + LauncherContracts.NothingRun, StringComparison.Ordinal))
        {
            return PreflightCheck.Passed(
                SetupCheck, $"sudo runs {launcher.Path}; {LauncherContracts.NothingRun}, so Setup's check runs once a harness is deployed.");
        }

        var failing = check.Lines.Where(line => !line.StartsWith("ok:", StringComparison.Ordinal)).ToList();
        return PreflightCheck.Failed(
            SetupCheck,
            $"The launcher's check failed (exit code {check.ExitCode}): {(failing.Count > 0 ? string.Join(" ", failing) : "it said nothing")}");
    }
}
