using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

// SSH to the fake's VMs, and what runs on them: each VM's host key (published through FakeGcpCloud.HostKeyOf), its boot,
// the bootstrap's status, the bundle script on sh's standard input, and Setup through sudo, keeping a gateway per harness on
// each VM as Setup's status reports it and changing it as each target would. Setup takes the connection key on standard
// input (--key -) and makes a real P-256 install key per install, opening the store key sealed to it, as Setup at
// launcher contract 2.4 does.
internal sealed partial class FakeSsh : ISshClient
{
    private const string Launch = "sudo -n /usr/local/sbin/cogito-gateway-setup ";

    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly Dictionary<string, byte[]> hostKeys = new(StringComparer.Ordinal);

    public Dictionary<string, GatewayStatus> Gateways { get; } = [];

    // Every session, in order: the VM, its command, its standard input, and the user and key it logged in with.
    public List<(string Vm, string Command, string? Input, string User, string PublicKey)> Sessions { get; } = [];

    public List<string> Fetched { get; } = [];

    public List<string> Deleted { get; } = [];

    // The VMs presenting a host key other than the one they publish.
    public HashSet<string> Impostors { get; } = new(StringComparer.Ordinal);

    // The VMs that can't be reached at all.
    public HashSet<string> Unreachable { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, int> Boots { get; } = new(StringComparer.Ordinal);

    // What the bootstrap's status file holds (ADR-0089): done, or failed: <exit code>: <the log's last line>.
    public string Bootstrap { get; set; } = MachineBootstrap.Done;

    // The end of the bootstrap's log, /var/log/cogito/bootstrap.log.
    public string BootstrapLog { get; set; } = string.Empty;

    public IReadOnlyList<string> Versions { get; set; } = ["1.2.0", "1.3.0"];

    public MachineStatus? Machine { get; set; } = new("debian 13", 4, 1, false, null, null, "security");

    public Dictionary<string, ECDiffieHellman> InstallKeys { get; } = [];

    public Dictionary<string, string> ConnectionKeys { get; } = [];

    public Dictionary<string, string> StoreKeys { get; } = [];

    public List<(string Vm, string Target)> Targets { get; } = [];

    // What a VM publishes as its host key in its guest attributes.
    public string HostKeyOf(string vm) => $"ssh-ed25519 {Convert.ToBase64String(this.Key(vm))}";

    // The arguments a command passes Setup; none for a command that isn't Setup's.
    public static string[]? ArgumentsOf(string command) =>
        command.StartsWith(Launch, StringComparison.Ordinal) ? command[Launch.Length..].Split(' ') : null;

    // A harness's gateway on a VM, as Gateways, InstallKeys, ConnectionKeys and StoreKeys key it: several harnesses share
    // a machine's VM (feature 0061).
    public static string GatewayOf(string vm, string harness) => $"{vm}/{harness}";

    public GatewayStatus Gateway(string vm, string harness) => this.Gateways.GetValueOrDefault(GatewayOf(vm, harness)) ?? GatewayStatus.Nothing;

    // What logs --latest reads (launcher contract 2.8).
    public const string LatestLogs = """{"entries":[{"time":"2026-12-23T14:02:11Z","level":"error","log":"gateway","text":"The store didn't open.","cut":false}],"missing":[]}""";

    public Task<SshResult> RunAsync(SshTarget target, string command, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (this.Unreachable.Contains(target.Name))
        {
            throw new WorkFailedException($"{target.Name} could not be reached over SSH at {target.Host}:22: Connection refused.");
        }

        var presented = this.Impostors.Contains(target.Name) ? RandomNumberGenerator.GetBytes(51) : this.Key(target.Name);
        if (target.HostKey != Convert.ToBase64String(presented))
        {
            throw new HostKeyRefusedException($"{target.Name}'s host key is not the one Compute Engine publishes: nothing was sent.");
        }

        lock (this.Sessions)
        {
            this.Sessions.Add((target.Name, command, standardInput, target.User, target.Key.OpenSsh));
        }

        return Task.FromResult(this.Run(target.Name, command, standardInput));
    }

    private SshResult Run(string vm, string command, string? input)
    {
        if (command == GcpProvider.BootScript)
        {
            return new SshResult(0, $"boot-{this.Boots.GetValueOrDefault(vm)}\n", false);
        }

        if (command == GcpProvider.RebootScript)
        {
            this.Boots[vm] = this.Boots.GetValueOrDefault(vm) + 1;
            throw new WorkFailedException($"The SSH session to {vm} was cut off: An established connection was aborted.");
        }

        if (command == MachineBootstrap.ReadyScript)
        {
            return new SshResult(this.Bootstrap == MachineBootstrap.Done ? 0 : 1, this.Bootstrap + "\n", false);
        }

        if (command == MachineBootstrap.LogScript)
        {
            return new SshResult(0, this.BootstrapLog, false);
        }

        if (command == GcpScripts.Command && input is not null && input.Contains(VmBundles.Script, StringComparison.Ordinal))
        {
            var environment = Export().Matches(input).ToDictionary(match => match.Groups["name"].Value, match => match.Groups["value"].Value);
            var sha256 = environment[VmBundles.Sha256Parameter];
            (environment[VmBundles.ActionParameter] == "fetch" ? this.Fetched : this.Deleted).Add(sha256);
            return new SshResult(0, $"{VmBundles.Folder}/{sha256}.tar.gz", false);
        }

        if (ArgumentsOf(command) is not { } arguments)
        {
            return new SshResult(2, "unknown command", false);
        }

        lock (this.Targets)
        {
            this.Targets.Add((vm, arguments[0]));
        }

        // logs --latest (launcher contract 2.8)
        if (arguments[0] == "logs")
        {
            return new SshResult(0, $"Reading.\n{MachineLogsLine.Encode(LatestLogs)}", false);
        }

        if (arguments[0] == "machine-status")
        {
            return this.Machine is { } machine
                ? new SshResult(0, $"Reading the machine.\n{JsonSerializer.Serialize(machine, Snake)}", false)
                : new SshResult(2, "error: unknown target 'machine-status'.", false);
        }

        if (Array.IndexOf(arguments, "--harness") is not (var named and >= 0))
        {
            // a machine's target: machine-configure, machine-update
            return new SshResult(0, "ok", false);
        }

        var harness = arguments[named + 1];
        var on = GatewayOf(vm, harness);
        var gateway = this.Gateway(vm, harness);
        switch (arguments[0])
        {
            case "install-key":
                var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                this.InstallKeys[on] = pair;
                return new SshResult(0, $"Made an install key.\n{{\"public_key\":\"{Base64Url.EncodeToString(Hpke.PointOf(pair))}\"}}", false);
            case "install":
                if (Array.IndexOf(arguments, "--key") is var key and >= 0 && arguments[key + 1] == "-")
                {
                    this.ConnectionKeys[on] = input ?? string.Empty;
                }

                if (Array.IndexOf(arguments, "--store-key-sealed") is var store and >= 0)
                {
                    if (!this.InstallKeys.Remove(on, out var installKey))
                    {
                        return new SshResult(2, "error: a sealed key doesn't open: there is no install key.", false);
                    }

                    using (installKey)
                    {
                        this.StoreKeys[on] = Encoding.UTF8.GetString(
                            Hpke.Open(installKey, Encoding.UTF8.GetBytes($"cogito-gateway:store:{harness}"), [], Base64Url.DecodeFromChars(arguments[store + 1])));
                    }
                }

                this.Gateways[on] = new GatewayStatus(this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]), arguments.Contains("--store-key-sealed") ? "systemd" : "cogito2", true, true);
                break;
            case "status":
                return new SshResult(0, JsonSerializer.Serialize(gateway, Snake), false);
            case "upgrade":
                this.Gateways[on] = gateway with { Installed = this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]) };
                break;
            case "start" or "restart":
                this.Gateways[on] = gateway with { Active = true };
                break;
            case "stop":
                this.Gateways[on] = gateway with { Active = false };
                break;
            case "uninstall" or "purge":
                this.Gateways.Remove(on);
                break;
        }

        return new SshResult(0, "ok", false);
    }

    private byte[] Key(string vm)
    {
        lock (this.hostKeys)
        {
            if (!this.hostKeys.TryGetValue(vm, out var key))
            {
                this.hostKeys[vm] = key = LoginKey.Blob(RandomNumberGenerator.GetBytes(32));
            }

            return key;
        }
    }

    private string VersionOf(string bundle) =>
        this.Versions.First(version => bundle.Contains(Assignments.Sha256(version, "linux-x64"), StringComparison.Ordinal)
            || bundle.Contains(Assignments.Sha256(version, "linux-arm64"), StringComparison.Ordinal));

    [GeneratedRegex("^export (?<name>[A-Z_][A-Z0-9_]*)='(?<value>[^']*)'$", RegexOptions.Multiline)]
    private static partial Regex Export();
}
