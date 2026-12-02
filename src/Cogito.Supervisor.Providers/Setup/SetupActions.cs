using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Setup;

// The decisions a machine run by Setup is acted on by (ADR-0343, ADR-0471), whichever provider reaches it: each action
// is given what the machine holds (Setup's status) and decides every step from that, so that it is safe to repeat,
// whatever a person or an earlier attempt left. A harness's connection key is fetched only for a machine that is not
// connected, since a fetch is a new key (ADR-0298), and goes to the launcher's standard input alone. The launcher is
// sudo -n on the machine itself for local.
// sudoRefused: What a refusal by sudo says to do, which is the provider's own.
public sealed class SetupActions(ILauncher launcher, IBundleSource bundles, ILogger logger, string sudoRefused)
{
    // Where Setup is placed as the launcher (ADR-0278), which the deploy user's sudoers rule names.
    public const string LauncherPath = "/usr/local/sbin/cogito-gateway-setup";

    // How long a read of the machine may take.
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(1);

    // How long a target that changes the machine may take: staging a bundle, and connect, which enrols.
    public static readonly TimeSpan ChangeTimeout = TimeSpan.FromMinutes(15);

    // The harness's id as Setup records it: 32 hexadecimal digits.
    public static string HarnessOf(IWorkReporter work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Guid.TryParse(work.Assignment.Harness, out var id) ? id.ToString("N") : work.Assignment.Harness;
    }

    // The version the assignment names, which a deploy or update needs.
    public static string RequireVersion(IWorkReporter work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work.Assignment.Version is { Length: > 0 } version
            ? version
            : throw new WorkFailedException("No version is current: the platform's owner makes one current, and the harness is deployed at it.");
    }

    // What the machine holds, from Setup's status.
    public async Task<MachineStatus> StatusAsync(CancellationToken cancellationToken)
    {
        var result = await this.RunAsync(["status"], null, ReadTimeout, cancellationToken);
        return MachineStatus.Parse(result.Lines)
            ?? throw new WorkFailedException($"Setup's status said nothing this supervisor can read: {result.Lines.LastOrDefault() ?? "no output"}");
    }

    // A deploy: nothing to do when the machine runs the harness at the version; the bundle installed when it is
    // connected as the harness (its own kept data, which needs no key); otherwise, a machine connected as another
    // harness purged first (decision 6), the bundle installed with a new connection key. A target that is stopped (a
    // disabled harness) is left stopped.
    public async Task DeployAsync(IWorkReporter work, MachineStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);
        var harness = HarnessOf(work);
        var version = RequireVersion(work);

        if (status.Holds(harness) && status.Installed == version)
        {
            await this.LeaveAsync(work, status.Active, version, cancellationToken);
            return;
        }

        // the bundle first: a version this machine cannot have leaves whatever it holds as it was
        var bundle = await this.FetchAsync(work, version, cancellationToken);

        if (status.Connected && !status.Holds(harness))
        {
            // another harness's kept data, or one Setup cannot name: this machine is now harness H's (decision 6, #174)
            logger.LogWarning(
                "Purging {Other} from this machine to deploy harness {Harness}: its kept data is lost.",
                status.Harness is null ? "a harness Setup cannot name" : $"harness {status.Harness}",
                harness);
            await work.ReportAsync(WorkPhases.Provisioning, $"Purging {(status.Harness is null ? "an unnamed harness" : $"harness {status.Harness}")}'s data.", cancellationToken: cancellationToken);
            await this.RunAsync(["purge"], null, ChangeTimeout, cancellationToken);
            status = MachineStatus.Nothing;
        }

        await work.ReportAsync(WorkPhases.Provisioning, $"Installing {version}.", cancellationToken: cancellationToken);

        if (status.Holds(harness))
        {
            // its own connection is here: no key is fetched, which would retire the identity it holds (ADR-0298)
            await this.InstallAsync(bundle, [status.Installed is null ? "install" : "upgrade", "--bundle", bundle.Path], null, cancellationToken);
        }
        else
        {
            var key = await work.GetConnectionKeyAsync(cancellationToken);
            await this.InstallAsync(bundle, ["install", "--bundle", bundle.Path, "--key", "-"], key, cancellationToken);
        }

        await this.LeaveAsync(work, active: true, version, cancellationToken);
    }

    // An update: the harness's gateway moved to the version (a version it is at already needs no bundle), then started
    // or stopped as its target says.
    public async Task UpdateAsync(IWorkReporter work, MachineStatus status, CancellationToken cancellationToken)
    {
        var version = RequireVersion(work);
        RequireInstalled(work, status);

        if (status.Installed != version)
        {
            var bundle = await this.FetchAsync(work, version, cancellationToken);
            await work.ReportAsync(WorkPhases.Provisioning, $"Upgrading to {version}.", cancellationToken: cancellationToken);
            await this.InstallAsync(bundle, ["upgrade", "--bundle", bundle.Path], null, cancellationToken);
        }

        var runs = Runs(work);
        await this.RunAsync([runs ? "start" : "stop"], null, ReadTimeout, cancellationToken);
        await work.ReportAsync(
            runs ? WorkPhases.Started : WorkPhases.Stopped,
            runs ? $"The gateway is started at version {version}." : $"The gateway is installed at version {version}, and stopped.",
            cancellationToken: cancellationToken);
    }

    // A restart, stop or start of the harness's gateway, which must be what the machine holds.
    // target: Setup's restart, stop or start.
    public async Task ServiceAsync(IWorkReporter work, MachineStatus status, string target, CancellationToken cancellationToken)
    {
        RequireInstalled(work, status);
        var phase = target == "stop" ? WorkPhases.Stopped : WorkPhases.Started;
        await this.RunAsync([target], null, ReadTimeout, cancellationToken);
        await work.ReportAsync(phase, phase == WorkPhases.Stopped ? "The gateway is stopped." : $"The gateway is started at version {status.Installed}.", cancellationToken: cancellationToken);
    }

    // A removal: the gateway uninstalled, keeping its data, or purged; a machine that holds none of it is done.
    public async Task RemoveAsync(IWorkReporter work, MachineStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);
        var harness = HarnessOf(work);
        if (!status.Holds(harness))
        {
            await work.ReportAsync(WorkPhases.Gone, $"Nothing of harness {harness} is on this machine.", cancellationToken: cancellationToken);
            return;
        }

        var keep = work.Assignment.KeepData;
        await work.ReportAsync(WorkPhases.Removing, keep ? "Uninstalling the gateway, keeping its data." : "Purging the gateway and its data.", cancellationToken: cancellationToken);
        await this.RunAsync([keep ? "uninstall" : "purge"], null, ChangeTimeout, cancellationToken);
        await work.ReportAsync(
            WorkPhases.Gone,
            keep ? "The gateway is removed; its data is kept on this machine until another harness is deployed here." : "The gateway and its data are removed.",
            cancellationToken: cancellationToken);
    }

    // Runs the launcher; a refusal by sudo or a target that fails fails the action, saying why.
    public async Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var result = await launcher.RunAsync(arguments, standardInput, timeout, cancellationToken);
        if (result.Succeeded)
        {
            return result;
        }

        if (result.RefusedBySudo)
        {
            throw new WorkFailedException(sudoRefused);
        }

        throw new WorkFailedException(
            $"Setup's {arguments[0]} exited with code {result.ExitCode}: {result.Lines.LastOrDefault() ?? "it said nothing"} ({Meaning(result.ExitCode)})");
    }

    // What Setup's exit codes say: 2 a refusal, Setup's own or connect's, and 3 to 5 connect's.
    public static string Meaning(int exitCode) =>
        exitCode == 2
            ? "Setup refused it: the line says why."
            : ConnectExitCodes.Meaning(exitCode);

    private static bool Runs(IWorkReporter work) => work.Assignment.Target?.Run != "stopped";

    private static void RequireInstalled(IWorkReporter work, MachineStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var harness = HarnessOf(work);
        if (!status.Holds(harness) || status.Installed is null)
        {
            throw new WorkFailedException($"This machine holds {status.Description}, not harness {harness}.");
        }
    }

    // Leaves the gateway as the target says: started, or stopped for a disabled harness, and reports it.
    private async Task LeaveAsync(IWorkReporter work, bool active, string version, CancellationToken cancellationToken)
    {
        if (!Runs(work))
        {
            if (active)
            {
                await this.RunAsync(["stop"], null, ReadTimeout, cancellationToken);
            }

            await work.ReportAsync(WorkPhases.Stopped, $"The gateway is installed at version {version}, and stopped.", cancellationToken: cancellationToken);
            return;
        }

        if (!active)
        {
            await this.RunAsync(["start"], null, ReadTimeout, cancellationToken);
        }

        await work.ReportAsync(WorkPhases.Started, $"The gateway is started at version {version}.", cancellationToken: cancellationToken);
    }

    // Installs or upgrades from the bundle. A download is not kept either way: once installed it is not needed, and one
    // Setup refused (a damaged or replaced asset) is fetched afresh by the next attempt rather than refused again.
    private async Task InstallAsync(Bundle bundle, IReadOnlyList<string> arguments, string? standardInput, CancellationToken cancellationToken)
    {
        try
        {
            await this.RunAsync(arguments, standardInput, ChangeTimeout, cancellationToken);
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
