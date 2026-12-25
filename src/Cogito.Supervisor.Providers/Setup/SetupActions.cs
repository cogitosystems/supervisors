using Cogito.Supervisor.Bundles;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Setup;

// The decisions a harness's gateway on a machine run by Setup is acted on by (ADR-0343, ADR-0471), whichever provider
// reaches it. A machine holds a gateway per harness (launcher contract 2.0, ADR-0028), and every target but check names
// the assignment's harness (--harness), so an action changes that harness's gateway and nothing of another's. Each
// action is given what Setup holds of the harness (its status) and decides every step from that, so that it is safe to
// repeat, whatever a person or an earlier attempt left. A harness's connection key is fetched only for a gateway whose
// data folder holds no connection, since a fetch is a new key (ADR-0298), and goes to the launcher's standard input
// alone, or, on a launcher that can't carry it secretly, sealed to the machine (ADR-0056). A store key its supervisor
// holds is always sealed. The launcher is sudo -n on the machine itself for local.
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

    // The launcher contract that added install-key, and install's --key-sealed and --store-key-sealed (ADR-0056).
    public const string SealingContract = "2.4";

    // The launcher contract that added logs, read-only and the one target that may run beside another (feature 0088,
    // ADR-0097).
    public const string LogsContract = "2.8";

    // The launcher contract this supervisor speaks (protocol/versions.json's launcher): a bundle whose manifest states
    // none of its major is refused before the launcher is run (ADR-0062, launcher contract 2.5).
    public const string LauncherContract = LauncherContracts.Current;

    // How a line local's launcher writes itself starts (feature 0040): never Setup's, nor sudo's.
    public const string LauncherPrefix = "cogito-launcher: ";

    // The levels machine-configure takes (--maintenance).
    public static readonly IReadOnlyList<string> MaintenanceLevels = ["off", "security", "managed"];

    // How long a read of the machine may take.
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(1);

    // How long a target that changes the machine may take: staging a bundle, and connect, which enrols.
    public static readonly TimeSpan ChangeTimeout = TimeSpan.FromMinutes(15);

    // How long a read of the logs may take: past it, the channel is taken to be unreachable (ADR-0098).
    public static readonly TimeSpan LogsTimeout = TimeSpan.FromMinutes(1);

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

    // The harness whose store key this one reads (feature 0036 R3, ADR-0059): key_of, 32 hexadecimal digits, for a
    // harness restored from another's archive; otherwise, or when it names the harness itself, the harness. The key is
    // the secret harness-<key name> for every action. The host has refused a key_of that isn't a harness id.
    public static string KeyNameOf(IWorkReporter work)
    {
        var harness = HarnessOf(work);
        return work.Assignment.KeyOf is { } keyOf && Guid.TryParse(keyOf, out var id) ? id.ToString("N") : harness;
    }

    // Whether the harness reads another's store key: a restore (feature 0036 R5).
    public static bool ReadsAnothersKey(IWorkReporter work) => KeyNameOf(work) != HarnessOf(work);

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
    // harness) is left stopped. A store key its supervisor holds (feature 0031, ADR-0047) is sealed to the machine and
    // given to every install (launcher contract 2.4, ADR-0056), never to an upgrade, which keeps the key installed.
    public async Task DeployAsync(IWorkReporter work, GatewayStatus status, CancellationToken cancellationToken, HeldKey? storeKey = null)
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
        await work.ReportAsync(WorkPhases.Provisioning, $"Installing {version}; waiting up to {ChangeTimeout.TotalMinutes:0} minutes for Setup.", cancellationToken: cancellationToken);

        if (status.Connected && status.Installed is not null)
        {
            await this.InstallAsync(harness, bundle, "upgrade", ["--bundle", bundle.Path], null, cancellationToken);
        }
        else
        {
            // its own connection is here when it is connected: no key is fetched, which would retire the identity it holds
            // (ADR-0298)
            await this.InstallFreshAsync(work, harness, version, bundle, connect: !status.Connected, storeKey, cancellationToken);
        }

        await this.LeaveAsync(work, harness, active: true, version, cancellationToken);
    }

    // Whether a deploy from status installs (and so needs a held store key, R24), rather than leaving the gateway as it is
    // or upgrading it: a provider reads a held key only for an install.
    public static bool Installs(GatewayStatus status, string version)
    {
        ArgumentNullException.ThrowIfNull(status);
        return !status.Connected || status.Installed is null;
    }

    // R24: an install, with a new connection key when connect, and the held store key when there is one. Keys that must be
    // sealed are sealed to an install key Setup makes first; the connection key is fetched only once Setup has made it,
    // so that a Setup too old to seal to retires no key. The bundle is deleted however it ends.
    private async Task InstallFreshAsync(
        IWorkReporter work, string harness, string version, Bundle bundle, bool connect, HeldKey? storeKey, CancellationToken cancellationToken)
    {
        var sealConnection = connect && !launcher.CarriesSecretInput;
        var options = new List<string> { "--bundle", bundle.Path };
        string? input = null;
        try
        {
            var installKey = storeKey is not null || sealConnection ? await this.InstallKeyAsync(work, harness, version, cancellationToken) : null;
            if (connect)
            {
                var key = await work.GetConnectionKeyAsync(cancellationToken);
                if (sealConnection)
                {
                    options.AddRange(["--key-sealed", this.Sealed(installKey!, harness, "--key-sealed", InstallKey.ConnectionInfo(harness), key)]);
                }
                else
                {
                    options.AddRange(["--key", "-"]);
                    input = key;
                }
            }

            if (storeKey is not null)
            {
                Steps.Redact(storeKey.Value);
                options.AddRange(["--store-key-sealed", this.Sealed(installKey!, harness, "--store-key-sealed", InstallKey.StoreInfo(harness), storeKey.Value)]);
            }
        }
        catch
        {
            await bundles.InstalledAsync(bundle, CancellationToken.None);
            throw;
        }

        await this.InstallAsync(harness, bundle, "install", options, input, cancellationToken);
    }

    // install-key's public key for the harness's next install (launcher contract 2.4). A Setup before 2.4 refuses the
    // target as unknown (exit 2), and one whose answer isn't a P-256 point is not one this supervisor can seal to: either
    // fails the work, naming the release, before anything is installed.
    private async Task<InstallKey> InstallKeyAsync(IWorkReporter work, string harness, string version, CancellationToken cancellationToken)
    {
        var release = $"{work.Assignment.Runtime ?? "The release"} {version}";
        var result = await this.RunLauncherAsync(["install-key", HarnessOption, harness], null, ReadTimeout, cancellationToken);
        if (!result.Succeeded)
        {
            this.LogFailed("install-key", harness, result);
        }

        if (result.RefusedBySudo)
        {
            throw new WorkFailedException(sudoRefused);
        }

        if (result.ExitCode == 2)
        {
            throw new WorkFailedException(
                $"Setup refused install-key for harness {harness} ({result.Lines.LastOrDefault() ?? "it said nothing"}): {release}'s Setup predates launcher contract {SealingContract} and can't take a sealed key, which this harness needs: make a newer release current.");
        }

        if (!result.Succeeded)
        {
            throw new WorkFailedException(
                $"Setup's install-key for harness {harness} exited with code {result.ExitCode}: {result.Lines.LastOrDefault() ?? "it said nothing"} ({Meaning(result.ExitCode)})");
        }

        return InstallKey.Parse(result.Lines)
            ?? throw new WorkFailedException(
                $"Setup's install-key for harness {harness} answered no P-256 public key ({result.Lines.LastOrDefault() ?? "no output"}): {release}'s Setup is not one this supervisor can seal a key to, and nothing was installed.");
    }

    // A key sealed to the install key for one option, logged by its length alone.
    private string Sealed(InstallKey installKey, string harness, string option, string info, string key)
    {
        var value = installKey.Seal(info, key);
        logger.LogDebug("Sealed {Option} for harness {Harness} to its install key: {Length} characters.", option, harness, value.Length);
        return value;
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
            await work.ReportAsync(WorkPhases.Provisioning, $"Upgrading to {version}; waiting up to {ChangeTimeout.TotalMinutes:0} minutes for Setup.", cancellationToken: cancellationToken);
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

    // The machine's latest logs, or with harness (32 hexadecimal digits) that harness's, as Setup's logs --latest reads them
    // within maxBytes (feature 0088, launcher contract 2.8, ADR-0096, ADR-0097). It changes nothing and isn't work: it is
    // never recorded as a step, and takes no lock, which is the provider's and which a provider doesn't take for it. Its
    // output is never logged, its length and exit code at Debug alone, since its entries may hold traces of conversations.
    // Each way it can end is an outcome (ADR-0098): exit 0 decoded is done; exit 2 is too old, but for local's launcher's
    // own refusal, which is failed; a channel that refused or ran out of its minute is unreachable; else failed.
    public async Task<MachineLogs> LatestLogsAsync(string? harness, int maxBytes, CancellationToken cancellationToken)
    {
        List<string> arguments = ["logs"];
        if (harness is not null)
        {
            arguments.AddRange([HarnessOption, harness]);
        }

        arguments.AddRange(["--latest", "--max-bytes", maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

        LauncherResult result;
        try
        {
            result = await launcher.RunAsync(arguments, null, LogsTimeout, cancellationToken);
        }
        catch (WorkFailedException failed)
        {
            // the channel couldn't run it: a cloud's refusal, a host key not yet published
            return MachineLogs.Unreachable(failed.Message);
        }

        logger.LogDebug(
            "Setup's logs on {Machine} exited with code {ExitCode}, having written {Length} characters.", launcher.Machine, result.ExitCode, result.Output.Length);

        if (result.TimedOut)
        {
            return MachineLogs.Unreachable($"Setup's logs on {launcher.Machine} did not finish within {LogsTimeout.TotalMinutes:0} minute.");
        }

        if (result.RefusedBySudo)
        {
            return MachineLogs.Failed(sudoRefused);
        }

        if (result.Succeeded)
        {
            if (MachineLogsLine.Find(result.Lines) is not { } line)
            {
                return MachineLogs.Failed($"Setup's logs on {launcher.Machine} wrote no line this supervisor can decode.");
            }

            try
            {
                return MachineLogsLine.Decode(line);
            }
            catch (FormatException undecodable)
            {
                return MachineLogs.Failed($"Setup's logs on {launcher.Machine} wrote a last line that couldn't be decoded: {undecodable.Message}.");
            }
        }

        var said = result.Lines.LastOrDefault() ?? "it said nothing";
        if (result.ExitCode == 2)
        {
            // local's launcher refusing before any Setup ran (no bundle run through it yet) isn't a Setup too old
            return said.StartsWith(LauncherPrefix, StringComparison.Ordinal) ? MachineLogs.Failed(said) : MachineLogs.TooOld(said);
        }

        return MachineLogs.Failed($"Setup's logs exited with code {result.ExitCode}: {said} ({Meaning(result.ExitCode)})");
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
        var result = await this.RunLauncherAsync([target, .. options], null, timeout, cancellationToken);
        if (result.Succeeded)
        {
            return result;
        }

        this.LogFailed(target, null, result);

        if (result.RefusedBySudo)
        {
            throw new WorkFailedException(sudoRefused);
        }

        var said = result.Lines.LastOrDefault() ?? "it said nothing";
        if (result.ExitCode == 2 && said.StartsWith(LauncherPrefix, StringComparison.Ordinal))
        {
            // local's launcher refused it itself, before any Setup ran (feature 0040): no bundle has been run, say
            throw new WorkFailedException($"The launcher refused {target}: {said[LauncherPrefix.Length..]}");
        }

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
    public async Task<LauncherResult> RunAsync(
        string harness, string target, IReadOnlyList<string> options, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = await this.RunLauncherAsync([target, .. options, HarnessOption, harness], standardInput, timeout, cancellationToken);
        if (result.Succeeded)
        {
            return result;
        }

        this.LogFailed(target, harness, result);

        if (result.RefusedBySudo)
        {
            throw new WorkFailedException(sudoRefused);
        }

        throw new WorkFailedException(
            $"Setup's {target} for harness {harness} exited with code {result.ExitCode}: {result.Lines.LastOrDefault() ?? "it said nothing"} ({Meaning(result.ExitCode)})");
    }

    // Every run of the launcher, recorded as a program step of the attempt (feature 0087 R3, ADR-0092): named by the
    // launcher's file name and target, with the rest of its arguments, sealed values left out, and never its standard
    // input. A launcher that throws is a failed step, and the exception goes on; one that ran out of its time is a
    // timed_out step with what it wrote, and fails the work (R6, ADR-0094).
    private async Task<LauncherResult> RunLauncherAsync(
        IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var target = arguments[0];
        var name = $"{launcher.Path[(launcher.Path.LastIndexOf('/') + 1)..]} {target}";
        var recorded = StepOutput.Arguments([.. arguments.Skip(1)]);
        var started = Steps.Now;
        LauncherResult result;
        try
        {
            result = await launcher.RunAsync(arguments, standardInput, timeout, cancellationToken);
        }
        catch (Exception exception)
        {
            Steps.Threw(Steps.Program, name, recorded, started, exception);
            throw;
        }

        Steps.Record(new StepEntry(
            Steps.Program,
            name,
            recorded,
            started,
            Steps.Now,
            result.TimedOut ? Steps.TimedOut : result.Succeeded ? Steps.Done : Steps.Failed,
            result.TimedOut ? null : result.ExitCode,
            result.Output,
            result.Cut));

        if (result.TimedOut)
        {
            logger.LogWarning("The launcher's {Target} on {Machine} did not finish within {Timeout}.", target, launcher.Machine, timeout);
            throw new WorkFailedException($"Setup's {target} on {launcher.Machine} did not finish within {timeout}.");
        }

        return result;
    }

    // A target that failed, with all that Setup and sudo wrote (#44): the failure says its last line alone, and the cause
    // is usually in the lines before it. Setup writes no secret: a key reaches it on standard input or sealed, never echoed.
    private void LogFailed(string target, string? harness, LauncherResult result)
    {
        var output = result.Output.Trim() is { Length: > 0 } written ? written : "(nothing)";
        if (harness is null)
        {
            logger.LogWarning("Setup's {Target} exited with code {ExitCode}. It wrote:\n{Output}", target, result.ExitCode, output);
        }
        else
        {
            logger.LogWarning(
                "Setup's {Target} for harness {Harness} exited with code {ExitCode}. It wrote:\n{Output}", target, harness, result.ExitCode, output);
        }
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
    private async Task InstallAsync(
        string harness, Bundle bundle, string target, IReadOnlyList<string> options, string? standardInput, CancellationToken cancellationToken)
    {
        try
        {
            await this.RunAsync(harness, target, options, standardInput, ChangeTimeout, cancellationToken);
        }
        finally
        {
            await bundles.InstalledAsync(bundle, CancellationToken.None);
        }
    }

    // The bundle, refused when its manifest states no launcher contract of this supervisor's major (ADR-0062): before the
    // launcher is run, so the harness keeps what it has, and deleted as on any failure.
    private async Task<Bundle> FetchAsync(IWorkReporter work, string version, CancellationToken cancellationToken)
    {
        await work.ReportAsync(WorkPhases.Provisioning, $"Downloading {version}.", cancellationToken: cancellationToken);
        var bundle = await bundles.GetAsync(work, version, cancellationToken);
        if (LauncherContracts.Speaks(bundle.LauncherContracts, LauncherContract))
        {
            return bundle;
        }

        await bundles.InstalledAsync(bundle, CancellationToken.None);
        var release = work.Assignment.Runtime is { } runtime ? $"{runtime} {version}" : version;
        throw new WorkFailedException(LauncherContracts.Refusal(release, bundle.LauncherContracts!, LauncherContract));
    }
}
