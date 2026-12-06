using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Setup;

// The decisions a harness's gateway on a machine run by Setup is acted on by (ADR-0343, ADR-0471), whichever provider
// reaches it. A machine holds a gateway per harness (launcher contract 2.0, ADR-0028), and every target but check names
// the assignment's harness (--harness), so an action changes that harness's gateway and nothing of another's. Each
// action is given what Setup holds of the harness (its status) and decides every step from that, so that it is safe to
// repeat, whatever a person or an earlier attempt left. A harness's connection key is fetched only for a gateway whose
// data folder holds no connection, since a fetch is a new key (ADR-0298), and goes to the launcher's standard input
// alone. The launcher is sudo -n on the machine itself for local.
// sudoRefused: What a refusal by sudo says to do, which is the provider's own.
public sealed class SetupActions(ILauncher launcher, IBundleSource bundles, ILogger logger, string sudoRefused)
{
    // Where Setup is placed as the launcher (ADR-0278), which the deploy user's sudoers rule names.
    public const string LauncherPath = "/usr/local/sbin/cogito-gateway-setup";

    // The option every target but check names its harness with.
    public const string HarnessOption = "--harness";

    // The launcher contract that added machine-status, the first target to name no harness (feature 0029).
    public const string MachineContract = "2.2";

    // The launcher contract that added the machine work targets: machine-configure, machine-update, machine-reboot
    // (feature 0029, ADR-0044).
    public const string MachineWorkContract = "2.3";

    // The levels machine-configure takes (--maintenance).
    public static readonly IReadOnlyList<string> MaintenanceLevels = ["off", "security", "managed"];

    // How long a read of the machine may take.
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(1);

    // How long a target that changes the machine may take: staging a bundle, and connect, which enrols.
    public static readonly TimeSpan ChangeTimeout = TimeSpan.FromMinutes(15);

    // How long machine-update may take: every pending package downloaded and installed.
    public static readonly TimeSpan UpdateTimeout = TimeSpan.FromMinutes(60);

    // Each machine target: the launcher contract that added it, what it is run to do (as "a Setup too old to …" ends),
    // and what a Setup that knows it refuses (exit 2).
    private static readonly Dictionary<string, (string Since, string Doing, string Refuses)> MachineTargets = new(StringComparer.Ordinal)
    {
        ["machine-status"] = (MachineContract, "report the machine", "a machine with neither apt nor dnf"),
        ["machine-configure"] = (MachineWorkContract, "configure the machine's updates", "a machine with neither apt nor dnf"),
        ["machine-update"] = (MachineWorkContract, "update the machine", "a machine with neither apt nor dnf, and an update that would leave a dependency below its minimum"),
        ["machine-reboot"] = (MachineWorkContract, "reboot the machine", "a machine with neither apt nor dnf"),
    };

    // The assignment's harness as Setup names it: 32 hexadecimal digits. An id that is not a GUID fails the action
    // before the launcher is run (Setup would refuse it too).
    public static string HarnessOf(IWorkReporter work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Guid.TryParse(work.Assignment.Harness, out var id)
            ? id.ToString("N")
            : throw new WorkFailedException($"The harness '{work.Assignment.Harness}' is not a GUID, so Setup cannot name its gateway; nothing was run.");
    }

    // The version the assignment names, which a deploy or update needs.
    public static string RequireVersion(IWorkReporter work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work.Assignment.Version is { Length: > 0 } version
            ? version
            : throw new WorkFailedException("No version is current: the platform's owner makes one current, and the harness is deployed at it.");
    }

    // What Setup holds of the harness's gateway, from its status.
    // harness: 32 hexadecimal digits (HarnessOf).
    public async Task<GatewayStatus> StatusAsync(string harness, CancellationToken cancellationToken)
    {
        var result = await this.RunAsync(harness, "status", [], null, ReadTimeout, cancellationToken);
        return GatewayStatus.Parse(result.Lines)
            ?? throw new WorkFailedException($"Setup's status for harness {harness} said nothing this supervisor can read: {result.Lines.LastOrDefault() ?? "no output"}");
    }

    // A deploy: nothing to do when the harness's gateway runs at the version; the bundle installed or upgraded when its
    // data folder holds its connection (kept from an earlier deploy, which needs no key); otherwise, the bundle installed
    // with a new connection key. No other harness's gateway is touched (ADR-0028). A target that is stopped (a disabled
    // harness) is left stopped. A key source, for a harness whose store key its supervisor holds (feature 0031, ADR-0047),
    // is named to every install (launcher contract 2.4), never to an upgrade, which keeps the source installed.
    public async Task DeployAsync(IWorkReporter work, GatewayStatus status, CancellationToken cancellationToken, KeySource? keySource = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        var harness = HarnessOf(work);
        var version = RequireVersion(work);

        if (status.Connected && status.Installed == version)
        {
            await this.LeaveAsync(work, harness, status.Active, version, cancellationToken);
            return;
        }

        // the bundle first: a version this machine cannot have leaves whatever the harness has as it was
        var bundle = await this.FetchAsync(work, version, cancellationToken);
        await work.ReportAsync(WorkPhases.Provisioning, $"Installing {version}.", cancellationToken: cancellationToken);

        if (status.Connected)
        {
            // its own connection is here: no key is fetched, which would retire the identity it holds (ADR-0298)
            if (status.Installed is null)
            {
                await this.InstallAsync(harness, bundle, "install", ["--bundle", bundle.Path, .. keySource?.Arguments ?? []], null, cancellationToken, keySource);
            }
            else
            {
                await this.InstallAsync(harness, bundle, "upgrade", ["--bundle", bundle.Path], null, cancellationToken);
            }
        }
        else
        {
            var key = await work.GetConnectionKeyAsync(cancellationToken);
            await this.InstallAsync(harness, bundle, "install", ["--bundle", bundle.Path, "--key", "-", .. keySource?.Arguments ?? []], key, cancellationToken, keySource);
        }

        await this.LeaveAsync(work, harness, active: true, version, cancellationToken);
    }

    // An update: the harness's gateway moved to the version (a version it is at already needs no bundle), then started
    // or stopped as its target says.
    public async Task UpdateAsync(IWorkReporter work, GatewayStatus status, CancellationToken cancellationToken)
    {
        var version = RequireVersion(work);
        var harness = RequireInstalled(work, status);

        if (status.Installed != version)
        {
            var bundle = await this.FetchAsync(work, version, cancellationToken);
            await work.ReportAsync(WorkPhases.Provisioning, $"Upgrading to {version}.", cancellationToken: cancellationToken);
            await this.InstallAsync(harness, bundle, "upgrade", ["--bundle", bundle.Path], null, cancellationToken);
        }

        var runs = Runs(work);
        await this.RunAsync(harness, runs ? "start" : "stop", [], null, ReadTimeout, cancellationToken);
        await work.ReportAsync(
            runs ? WorkPhases.Started : WorkPhases.Stopped,
            runs ? await this.StartedAsync(harness, version, cancellationToken) : $"The gateway is installed at version {version}, and stopped.",
            cancellationToken: cancellationToken);
    }

    // A restart, stop or start of the harness's gateway, which must be installed.
    // target: Setup's restart, stop or start.
    public async Task ServiceAsync(IWorkReporter work, GatewayStatus status, string target, CancellationToken cancellationToken)
    {
        var harness = RequireInstalled(work, status);
        var phase = target == "stop" ? WorkPhases.Stopped : WorkPhases.Started;
        await this.RunAsync(harness, target, [], null, ReadTimeout, cancellationToken);
        await work.ReportAsync(
            phase,
            phase == WorkPhases.Stopped ? "The gateway is stopped." : await this.StartedAsync(harness, status.Installed!, cancellationToken),
            cancellationToken: cancellationToken);
    }

    // A removal of the harness's gateway, as the assignment's KeepData says: uninstalled, keeping its data folder and
    // connection for the same harness deployed again, or purged with them. A harness Setup holds nothing of is done.
    public async Task RemoveAsync(IWorkReporter work, GatewayStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);
        var harness = HarnessOf(work);
        if (!status.Exists)
        {
            await work.ReportAsync(WorkPhases.Gone, $"Nothing of harness {harness} is on this machine.", cancellationToken: cancellationToken);
            return;
        }

        var keep = work.Assignment.KeepData;
        await work.ReportAsync(WorkPhases.Removing, keep ? "Uninstalling the gateway, keeping its data." : "Purging the gateway and its data.", cancellationToken: cancellationToken);
        await this.RunAsync(harness, keep ? "uninstall" : "purge", [], null, ChangeTimeout, cancellationToken);
        logger.LogInformation(
            keep ? "Removed harness {Harness}'s gateway; its data is kept on this machine." : "Removed harness {Harness}'s gateway and its data.",
            harness);
        await work.ReportAsync(
            WorkPhases.Gone,
            keep
                ? "The gateway is removed; its data is kept on this machine until the harness is deployed here again, or removed without keeping its data."
                : "The gateway and its data are removed.",
            cancellationToken: cancellationToken);
    }

    // What Setup's machine-status says the machine is (feature 0029, launcher contract 2.2): it takes no --harness, and
    // changes nothing. A Setup that refuses it (exit 2) is one before 2.2, which doesn't know the target, or one on a
    // machine with neither apt nor dnf; either way the machine isn't read, saying so.
    public async Task<MachineStatus> MachineStatusAsync(CancellationToken cancellationToken)
    {
        var result = await this.RunMachineAsync("machine-status", [], ReadTimeout, cancellationToken);
        return MachineStatus.Parse(result.Lines)
            ?? throw new WorkFailedException($"Setup's machine-status said nothing this supervisor can read: {result.Lines.LastOrDefault() ?? "no output"}");
    }

    // configure (ADR-0044, launcher contract 2.3): the machine's updates configured to the assignment's level with
    // machine-configure --maintenance <level>, which converges, so is safe to repeat. A level Setup doesn't take fails
    // before anything is run.
    public async Task MachineConfigureAsync(IMachineWorkReporter work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var level = work.Assignment.Maintenance is { } named && MaintenanceLevels.Contains(named)
            ? named
            : throw new WorkFailedException($"The maintenance level '{work.Assignment.Maintenance}' is none of off, security or managed: nothing was run.");

        await work.ReportAsync(MachinePhases.Running, $"Configuring the machine's updates: {level}.", cancellationToken);
        await this.RunMachineAsync("machine-configure", ["--maintenance", level], ChangeTimeout, cancellationToken);
        logger.LogInformation("Machine {Machine}: its updates are configured to {Level}.", work.Assignment.Named, level);
    }

    // update (ADR-0044, launcher contract 2.3): the machine's pending updates installed with machine-update, which stops
    // no harness. Its exit 2 names a dependency an update would leave below its minimum, and fails with that line.
    public async Task MachineUpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await work.ReportAsync(MachinePhases.Running, "Updating the machine's packages.", cancellationToken);
        await this.RunMachineAsync("machine-update", [], UpdateTimeout, cancellationToken);
        logger.LogInformation("Machine {Machine}: its packages are updated.", work.Assignment.Named);
    }

    // reboot (ADR-0044, launcher contract 2.3): machine-reboot prints the machine's status, then reboots it, exiting 0
    // before the reboot takes this process down with the machine. The caller reports rebooting first.
    public async Task MachineRebootAsync(CancellationToken cancellationToken) =>
        await this.RunMachineAsync("machine-reboot", [], ReadTimeout, cancellationToken);

    // Runs one of Setup's machine targets, which act on the machine and name no harness (launcher contract 2.2, 2.3); a
    // refusal by sudo or a target that fails throws, saying why. A refusal by Setup (exit 2) is said with its last line and
    // what it means: a Setup before the contract that added the target refuses it as unknown, and one that knows it
    // refuses what the target refuses (a machine with neither apt nor dnf, say), as the line tells.
    public async Task<LauncherResult> RunMachineAsync(
        string target, IReadOnlyList<string> options, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = await launcher.RunAsync([target, .. options], null, timeout, cancellationToken);
        if (result.Succeeded)
        {
            return result;
        }

        if (result.RefusedBySudo)
        {
            throw new WorkFailedException(sudoRefused);
        }

        var said = result.Lines.LastOrDefault() ?? "it said nothing";
        if (result.ExitCode == 2 && MachineTargets.TryGetValue(target, out var known))
        {
            throw new WorkFailedException(
                $"Setup refused {target} ({said}): a Setup before launcher contract {known.Since} is too old to {known.Doing}, and one that isn't refuses {known.Refuses}.");
        }

        throw new WorkFailedException($"Setup's {target} exited with code {result.ExitCode}: {said} ({Meaning(result.ExitCode)})");
    }

    // Runs a target for the harness's gateway, naming it (--harness), every target but check acting on one harness's; a
    // refusal by sudo or a target that fails fails the action, saying why.
    // harness: 32 hexadecimal digits (HarnessOf).
    public Task<LauncherResult> RunAsync(
        string harness, string target, IReadOnlyList<string> options, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken) =>
        this.RunAsync(harness, target, options, standardInput, timeout, refused: null, cancellationToken);

    // As above; a refusal by Setup (exit 2) adds refused, what it may mean, to why.
    private async Task<LauncherResult> RunAsync(
        string harness, string target, IReadOnlyList<string> options, string? standardInput, TimeSpan timeout, string? refused, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = await launcher.RunAsync([target, .. options, HarnessOption, harness], standardInput, timeout, cancellationToken);
        if (result.Succeeded)
        {
            return result;
        }

        if (result.RefusedBySudo)
        {
            throw new WorkFailedException(sudoRefused);
        }

        var meaning = result.ExitCode == 2 && refused is not null ? $"{Meaning(result.ExitCode)} {refused}" : Meaning(result.ExitCode);
        throw new WorkFailedException(
            $"Setup's {target} for harness {harness} exited with code {result.ExitCode}: {result.Lines.LastOrDefault() ?? "it said nothing"} ({meaning})");
    }

    // What Setup's exit codes say: 2 a refusal, Setup's own or connect's, and 3 to 5 connect's.
    public static string Meaning(int exitCode) =>
        exitCode == 2
            ? "Setup refused it: the line says why."
            : ConnectExitCodes.Meaning(exitCode);

    private static bool Runs(IWorkReporter work) => work.Assignment.Target?.Run != "stopped";

    // The harness, whose gateway must be installed for the action.
    private static string RequireInstalled(IWorkReporter work, GatewayStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var harness = HarnessOf(work);
        return status.Installed is not null && status.Connected
            ? harness
            : throw new WorkFailedException($"This machine holds no gateway for harness {harness}: it holds {status.Description} of it.");
    }

    // Leaves the harness's gateway as the target says: started, or stopped for a disabled harness, and reports it.
    private async Task LeaveAsync(IWorkReporter work, string harness, bool active, string version, CancellationToken cancellationToken)
    {
        if (!Runs(work))
        {
            if (active)
            {
                await this.RunAsync(harness, "stop", [], null, ReadTimeout, cancellationToken);
            }

            await work.ReportAsync(WorkPhases.Stopped, $"The gateway is installed at version {version}, and stopped.", cancellationToken: cancellationToken);
            return;
        }

        if (!active)
        {
            await this.RunAsync(harness, "start", [], null, ReadTimeout, cancellationToken);
        }

        await work.ReportAsync(WorkPhases.Started, await this.StartedAsync(harness, version, cancellationToken), cancellationToken: cancellationToken);
    }

    // What a started harness's report says (feature 0027, ADR-0041): its gateway's version, and its runtime and sandbox
    // from status read again, since the read before the action describes the machine before it. Neither changes the
    // phase or the outcome, and a second read that fails is logged and the report says the version alone.
    private async Task<string> StartedAsync(string harness, string version, CancellationToken cancellationToken)
    {
        var started = $"The gateway is started at version {version}";
        GatewayStatus status;
        try
        {
            status = await this.StatusAsync(harness, cancellationToken);
        }
        catch (WorkFailedException failed)
        {
            logger.LogWarning("Harness {Harness}'s gateway is started, but its status could not be read again: {Reason}", harness, failed.Message);
            return started + ".";
        }

        var message = status.Parts is { } parts ? $"{started}; {parts}." : started + ".";
        logger.LogInformation("Harness {Harness}: {Message}", harness, message);
        return message;
    }

    // Installs or upgrades from the bundle. A download is not kept either way: once installed it is not needed, and one
    // Setup refused (a damaged or replaced asset) is fetched afresh by the next attempt rather than refused again.
    // With a key source named, a refusal may be a Setup before launcher contract 2.4, which doesn't know it, or the secret
    // its gateway can't read yet (a grant not yet effective, ADR-0047): the next attempt installs again.
    private async Task InstallAsync(
        string harness, Bundle bundle, string target, IReadOnlyList<string> options, string? standardInput, CancellationToken cancellationToken, KeySource? keySource = null)
    {
        var refused = keySource is null
            ? null
            : $"A Setup before launcher contract 2.4 doesn't know --key-source {keySource.Kind}, which a key its supervisor holds needs: make a newer release current.";
        try
        {
            await this.RunAsync(harness, target, options, standardInput, ChangeTimeout, refused, cancellationToken);
        }
        finally
        {
            await bundles.InstalledAsync(bundle, CancellationToken.None);
        }
    }

    private async Task<Bundle> FetchAsync(IWorkReporter work, string version, CancellationToken cancellationToken)
    {
        await work.ReportAsync(WorkPhases.Provisioning, $"Downloading {version}.", cancellationToken: cancellationToken);
        return await bundles.GetAsync(work, version, cancellationToken);
    }
}
