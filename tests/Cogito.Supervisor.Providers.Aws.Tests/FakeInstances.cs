using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Providers.Aws.Tests;

// What runs on the fake's instances, as FakeAwsCloud.Runner, read from the commands Run Command carries: the
// bootstrap's status, the bundle script with its exported environment, and Setup through exec, keeping a gateway per instance and
// harness as Setup's status reports it and changing it as each target would, so that several harnesses share a machine's
// instance (feature 0061). Setup makes a real P-256 install key per install and opens what is sealed to it, as Setup at
// launcher contract 2.4 does.
internal sealed partial class FakeInstances
{
    private const string Launch = "exec /usr/local/sbin/cogito-gateway-setup ";

    private const string NoInput = " < /dev/null";

    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public Dictionary<(string Instance, string Harness), GatewayStatus> Gateways { get; } = [];

    public List<string> Fetched { get; } = [];

    public List<string> Deleted { get; } = [];

    // What the bootstrap's status file holds (ADR-0089): done, or failed: <exit code>: <the log's last line>.
    public string Bootstrap { get; set; } = MachineBootstrap.Done;

    // The end of the bootstrap's log, /var/log/cogito/bootstrap.log.
    public string BootstrapLog { get; set; } = string.Empty;

    public bool LauncherPlaced { get; set; } = true;

    public IReadOnlyList<string> Versions { get; set; } = ["1.2.0", "1.3.0"];

    public MachineStatus? Machine { get; set; } = new("debian 13", 4, 1, false, DateTimeOffset.Parse("2026-12-01T03:12:00Z", System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "security");

    public bool KnowsInstallKey { get; set; } = true;

    // Each instance's install key, made by install-key and deleted when install ends.
    public Dictionary<string, ECDiffieHellman> InstallKeys { get; } = [];

    // What each harness's install on each instance opened from --key-sealed and --store-key-sealed.
    public Dictionary<(string Instance, string Harness), string> ConnectionKeys { get; } = [];

    public Dictionary<(string Instance, string Harness), string> StoreKeys { get; } = [];

    // Setup's targets run, in order, by instance and harness (none for a machine target).
    public List<(string Instance, string? Harness, string Target)> Targets { get; } = [];

    public GatewayStatus Gateway(string instance, string harness) => this.Gateways.GetValueOrDefault((instance, harness)) ?? GatewayStatus.Nothing;

    // The arguments a command passes Setup; none for a command that isn't Setup's.
    public static string[]? ArgumentsOf(string command) =>
        command.StartsWith(Launch, StringComparison.Ordinal) && command.EndsWith(NoInput, StringComparison.Ordinal)
            ? command[Launch.Length..^NoInput.Length].Split(' ')
            : null;

    // What logs --latest reads (launcher contract 2.8).
    public const string LatestLogs = """{"entries":[{"time":"2026-12-23T14:02:11Z","level":"error","log":"gateway","text":"The store didn't open.","cut":false}],"missing":[]}""";

    public RunResult Run(SentCommand sent)
    {
        if (sent.Commands == MachineBootstrap.ReadyScript)
        {
            return new RunResult(this.Bootstrap == MachineBootstrap.Done ? 0 : 1, this.Bootstrap + "\n", false);
        }

        if (sent.Commands == MachineBootstrap.LogScript)
        {
            return new RunResult(0, this.BootstrapLog, false);
        }

        if (sent.Commands.EndsWith(VmBundles.Script, StringComparison.Ordinal))
        {
            var environment = Export().Matches(sent.Commands).ToDictionary(match => match.Groups["name"].Value, match => match.Groups["value"].Value);
            var sha256 = environment[VmBundles.Sha256Parameter];
            (environment[VmBundles.ActionParameter] == "fetch" ? this.Fetched : this.Deleted).Add(sha256);
            return new RunResult(0, $"{VmBundles.Folder}/{sha256}.tar.gz", false);
        }

        if (ArgumentsOf(sent.Commands) is not { } arguments)
        {
            return new RunResult(2, "unknown command", false);
        }

        if (!this.LauncherPlaced)
        {
            return new RunResult(127, "sh: 1: exec: /usr/local/sbin/cogito-gateway-setup: not found", false);
        }

        var instance = sent.InstanceId;
        var harness = Array.IndexOf(arguments, "--harness") is var named and >= 0 ? arguments[named + 1] : null;
        lock (this.Targets)
        {
            this.Targets.Add((instance, harness, arguments[0]));
        }

        // logs --latest (launcher contract 2.8)
        if (arguments[0] == "logs")
        {
            return new RunResult(0, $"Reading.\n{MachineLogsLine.Encode(LatestLogs)}", false);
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

        var at = (instance, harness);
        var gateway = this.Gateway(instance, harness);
        switch (arguments[0])
        {
            case "install-key":
                if (!this.KnowsInstallKey)
                {
                    return new RunResult(2, "error: unknown target 'install-key'. Usage: cogito-gateway-setup <target> [options]", false);
                }

                var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                this.InstallKeys[instance] = pair;
                return new RunResult(0, $"Made an install key.\n{{\"public_key\":\"{Base64Url.EncodeToString(Hpke.PointOf(pair))}\"}}", false);
            case "install":
                if (!this.InstallKeys.Remove(instance, out var installKey))
                {
                    return new RunResult(2, "error: a sealed key doesn't open: there is no install key.", false);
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

                this.Gateways[at] = new GatewayStatus(this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]), arguments.Contains("--store-key-sealed") ? "systemd" : "cogito2", true, true);
                break;
            case "status":
                return new RunResult(0, JsonSerializer.Serialize(gateway, Snake), false);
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

    private static string? Opened(string[] arguments, string option, ECDiffieHellman installKey, string info) =>
        Array.IndexOf(arguments, option) is var at and >= 0
            ? Encoding.UTF8.GetString(Hpke.Open(installKey, Encoding.UTF8.GetBytes(info), [], Base64Url.DecodeFromChars(arguments[at + 1])))
            : null;

    private string VersionOf(string bundle) =>
        this.Versions.First(version => bundle.Contains(Assignments.Sha256(version, "linux-x64"), StringComparison.Ordinal)
            || bundle.Contains(Assignments.Sha256(version, "linux-arm64"), StringComparison.Ordinal));

    [GeneratedRegex("^export (?<name>[A-Z_][A-Z0-9_]*)='(?<value>[^']*)'$", RegexOptions.Multiline)]
    private static partial Regex Export();
}
