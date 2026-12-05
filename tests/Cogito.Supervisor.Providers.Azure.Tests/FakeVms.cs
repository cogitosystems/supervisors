using System.Text.Json;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// What runs on the fake's VMs, as FakeAzureCloud.Runner: cloud-init's status, the bundle script, and Setup through the
// launcher script, keeping a gateway per VM as Setup's status reports it and changing it as each target would.
internal sealed class FakeVms
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public Dictionary<string, GatewayStatus> Gateways { get; } = [];

    // Bundles fetched on a VM, by SHA-256, and deleted.
    public List<string> Fetched { get; } = [];

    public List<string> Deleted { get; } = [];

    // cloud-init's exit code: 0 done, 1 an error.
    public int Bootstrap { get; set; }

    // Whether the bootstrap placed the launcher.
    public bool LauncherPlaced { get; set; } = true;

    // The versions whose bundles a fetched SHA-256 names.
    public IReadOnlyList<string> Versions { get; set; } = ["1.2.0", "1.3.0"];

    // What status says of an installed gateway's runtime and sandbox (launcher contract 2.1).
    public string? Runtime { get; set; }

    public string? Sandbox { get; set; }

    // When set, status answers this on a VM from its second run there on.
    public RunResult? StatusAgain { get; set; }

    private readonly Dictionary<string, int> statuses = [];

    public GatewayStatus Gateway(string vm) => this.Gateways.GetValueOrDefault(vm) ?? GatewayStatus.Nothing;

    public RunResult Run(RunCall run)
    {
        if (run.Script == AzureProvider.ReadyScript)
        {
            return new RunResult(this.Bootstrap, this.Bootstrap == 0 ? "status: done" : "status: error", false);
        }

        if (run.Script == VmBundles.Script)
        {
            var sha256 = run.Parameters[VmBundles.Sha256Parameter];
            (run.Parameters[VmBundles.ActionParameter] == "fetch" ? this.Fetched : this.Deleted).Add(sha256);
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
        var gateway = this.Gateway(run.Name);
        switch (arguments[0])
        {
            case "status":
                lock (this.statuses)
                {
                    this.statuses[run.Name] = this.statuses.GetValueOrDefault(run.Name) + 1;
                    if (this.StatusAgain is { } again && this.statuses[run.Name] > 1)
                    {
                        return again;
                    }
                }

                var said = gateway.Installed is null ? gateway : gateway with { Runtime = this.Runtime, Sandbox = this.Sandbox };
                return new RunResult(0, JsonSerializer.Serialize(said, Snake), false);
            case "install" or "upgrade":
                var version = this.VersionOf(arguments[Array.IndexOf(arguments, "--bundle") + 1]);
                this.Gateways[run.Name] = arguments[0] == "install"
                    ? new GatewayStatus(version, "cogito2", true, true)
                    : gateway with { Installed = version };
                break;
            case "start" or "restart":
                this.Gateways[run.Name] = gateway with { Active = true };
                break;
            case "stop":
                this.Gateways[run.Name] = gateway with { Active = false };
                break;
        }

        return new RunResult(0, "ok", false);
    }

    private string VersionOf(string bundle) =>
        this.Versions.First(version => bundle.Contains(Assignments.Sha256(version, "linux-x64"), StringComparison.Ordinal)
            || bundle.Contains(Assignments.Sha256(version, "linux-arm64"), StringComparison.Ordinal));
}
