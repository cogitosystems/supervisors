using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// What runs on the fake's VMs, as FakeAzureCloud.Runner: the bootstrap's status, the bundle script, and Setup through the
// launcher script, keeping a gateway per VM and harness as Setup's status reports it and changing it as each target would,
// so that several harnesses share a machine's VM (feature 0061). Setup makes a real P-256 install key per install and opens
// what is sealed to it, as Setup at launcher contract 2.4 does.
internal sealed class FakeVms
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly Dictionary<(string Vm, string Harness), int> statuses = [];

    public Dictionary<(string Vm, string Harness), GatewayStatus> Gateways { get; } = [];

    // Bundles fetched on a VM, by SHA-256, and deleted.
    public List<string> Fetched { get; } = [];

    public List<string> Deleted { get; } = [];

    // What the bootstrap's status file holds (ADR-0089): done, or failed: <exit code>: <the log's last line>.
    public string Bootstrap { get; set; } = MachineBootstrap.Done;

    // The end of the bootstrap's log, /var/log/cogito/bootstrap.log.
    public string BootstrapLog { get; set; } = string.Empty;

    // Whether the bootstrap placed the launcher.
    public bool LauncherPlaced { get; set; } = true;

    // The versions whose bundles a fetched SHA-256 names.
    public IReadOnlyList<string> Versions { get; set; } = ["1.2.0", "1.3.0"];

    // What status says of an installed gateway's runtime and sandbox (launcher contract 2.1).
    public string? Runtime { get; set; }

    public string? Sandbox { get; set; }

    // What machine-status says of every VM (launcher contract 2.2); null: Setup refuses it as an unknown target, as one
    // before 2.2 does.
    public MachineStatus? Machine { get; set; } = new("debian 13", 12, 3, false, DateTimeOffset.Parse("2026-12-01T03:12:00Z", System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "security");

    // When set, a run of Setup on a VM waits for it, having said so on Entered.
    public TaskCompletionSource? Holding { get; set; }

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Whether Setup knows install-key (launcher contract 2.4, ADR-0056); a Setup before it refuses it as an unknown target.
    public bool KnowsInstallKey { get; set; } = true;

    // Each VM's install key, made by install-key and deleted when install ends, as Setup keeps it.
    public Dictionary<string, ECDiffieHellman> InstallKeys { get; } = [];

    // What each harness's install on each VM opened from --store-key-sealed and --key-sealed.
    public Dictionary<(string Vm, string Harness), string> StoreKeys { get; } = [];

    public Dictionary<(string Vm, string Harness), string> ConnectionKeys { get; } = [];

    // Setup's targets run, in order, by VM and harness (none for a machine target).
    public List<(string Vm, string? Harness, string Target)> Targets { get; } = [];

    // When set, status answers this on a VM from its second run there on, for a harness.
    public RunResult? StatusAgain { get; set; }

    // What logs --latest reads (launcher contract 2.8).
    public const string LatestLogs = """{"entries":[{"time":"2026-12-23T14:02:11Z","level":"error","log":"gateway","text":"The store didn't open.","cut":false}],"missing":[]}""";

    public GatewayStatus Gateway(string vm, string harness) => this.Gateways.GetValueOrDefault((vm, harness)) ?? GatewayStatus.Nothing;

    public RunResult Run(RunCall run)
    {
        if (run.Script == MachineBootstrap.ReadyScript)
        {
            return new RunResult(this.Bootstrap == MachineBootstrap.Done ? 0 : 1, this.Bootstrap + "\n", false);
        }

        if (run.Script == MachineBootstrap.LogScript)
        {
            return new RunResult(0, this.BootstrapLog, false);
        }

        if (run.Script == VmBundles.Script)
        {
            var sha256 = run.Parameters[VmBundles.Sha256Parameter];
            lock (this.Fetched)
            {
                (run.Parameters[VmBundles.ActionParameter] == "fetch" ? this.Fetched : this.Deleted).Add(sha256);
            }

            return new RunResult(0, $"{VmBundles.Folder}/{sha256}.tar.gz", false);
        }

        if (run.Script != RunCommandLauncher.Script)
        {
            return new RunResult(2, "unknown script", false);
        }

        if (!this.LauncherPlaced)
        {
            return new RunResult(127, "/usr/local/sbin/cogito-gateway-setup: not found", false);
        }

        var arguments = run.Parameters[RunCommandLauncher.ArgumentsParameter].Split(' ');
        var harness = Array.IndexOf(arguments, "--harness") is var named and >= 0 ? arguments[named + 1] : null;
        lock (this.Targets)
        {
            this.Targets.Add((run.Name, harness, arguments[0]));
        }

        // logs is read-only, and runs beside a target held (launcher contract 2.8)
        if (arguments[0] == "logs")
        {
            return new RunResult(0, $"Reading.\n{MachineLogsLine.Encode(LatestLogs)}", false);
        }

        if (this.Holding is { } holding)
        {
            this.Entered.TrySetResult();
            holding.Task.Wait(TimeSpan.FromMinutes(1));
        }

        if (arguments[0] == "machine-status")
        {
            return this.Machine is { } machine
                ? new RunResult(0, $"Reading the machine.\n{JsonSerializer.Serialize(machine, Snake)}", false)
                : new RunResult(2, "error: unknown target 'machine-status'.", false);
        }

        if (harness is null)
        {
            return new RunResult(0, "ok", false);
        }

        lock (this.Gateways)
        {
            return this.Setup(run, arguments, harness);
        }
    }

    private RunResult Setup(RunCall run, string[] arguments, string harness)
    {
        var at = (run.Name, harness);
        var gateway = this.Gateway(run.Name, harness);
        switch (arguments[0])
        {
            case "install-key":
                if (!this.KnowsInstallKey)
                {
                    return new RunResult(2, "error: unknown target 'install-key'. Usage: cogito-gateway-setup <target> [options]", false);
                }

                var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                this.InstallKeys[run.Name] = pair;
                return new RunResult(0, $"Made an install key.\n{{\"public_key\":\"{Base64Url.EncodeToString(Hpke.PointOf(pair))}\"}}", false);
            case "install" when arguments.Contains("--key-sealed") || arguments.Contains("--store-key-sealed"):
                if (!this.InstallKeys.Remove(run.Name, out var installKey))
                {
                    return new RunResult(2, "error: --store-key-sealed doesn't open: there is no install key.", false);
                }

                using (installKey)
                {
                    if (Opened(arguments, "--key-sealed", installKey, $"cogito-gateway:connection:{harness}") is { } connection)
                    {
                        this.ConnectionKeys[at] = connection;
                    }

                    if (Opened(arguments, "--store-key-sealed", installKey, $"cogito-gateway:store:{harness}") is { } store)
                    {
                        this.StoreKeys[at] = store;
                    }
                }

                if (run.ProtectedParameters.TryGetValue(RunCommandLauncher.InputParameter, out var input))
                {
                    this.ConnectionKeys[at] = input;
                }

                this.Gateways[at] = new GatewayStatus(this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]), "systemd", true, true);
                break;
            case "status":
                this.statuses[at] = this.statuses.GetValueOrDefault(at) + 1;
                if (this.StatusAgain is { } again && this.statuses[at] > 1)
                {
                    return again;
                }

                var said = gateway.Installed is null ? gateway : gateway with { Runtime = this.Runtime, Sandbox = this.Sandbox };
                return new RunResult(0, JsonSerializer.Serialize(said, Snake), false);
            case "install":
                if (run.ProtectedParameters.TryGetValue(RunCommandLauncher.InputParameter, out var key))
                {
                    this.ConnectionKeys[at] = key;
                }

                this.Gateways[at] = new GatewayStatus(this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]), "cogito2", true, true);
                break;
            case "upgrade":
                this.Gateways[at] = gateway with { Installed = this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]) };
                break;
            case "start" or "restart":
                this.Gateways[at] = gateway with { Active = true };
                break;
            case "stop":
                this.Gateways[at] = gateway with { Active = false };
                break;
            case "uninstall" or "purge":
                this.Gateways.Remove(at);
                break;
        }

        return new RunResult(0, "ok", false);
    }

    // What the option's value opens to with the install key under info; none when the option isn't given.
    private static string? Opened(string[] arguments, string option, ECDiffieHellman installKey, string info) =>
        Array.IndexOf(arguments, option) is var at and >= 0
            ? Encoding.UTF8.GetString(Hpke.Open(installKey, Encoding.UTF8.GetBytes(info), [], Base64Url.DecodeFromChars(arguments[at + 1])))
            : null;

    private string VersionOf(string bundle) =>
        this.Versions.First(version => bundle.Contains(Assignments.Sha256(version, "linux-x64"), StringComparison.Ordinal)
            || bundle.Contains(Assignments.Sha256(version, "linux-arm64"), StringComparison.Ordinal));
}
