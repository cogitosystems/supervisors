using Cogito.Supervisor.Bundles;

namespace Cogito.Supervisor.EndToEnd.Variant;

/// <summary>What one harness's folder holds (<see cref="EchoProvider"/>), and its processes.</summary>
internal sealed class EchoHarness(string folder, string? heartbeatInterval)
{
    private const string EchoRuntime = "runtime/Cogito2.Gateway.EchoRuntime";

    public string Folder => folder;

    /// <summary>The gateway's data folder.</summary>
    public string Data => Path.Join(folder, "data");

    public string ConnectedFile => Path.Join(folder, "connected");

    /// <summary>Whether the gateway's data folder holds the harness's identity, so that no new key is needed.</summary>
    public bool Connected => File.Exists(this.ConnectedFile);

    /// <summary>The version it runs, or none before it was deployed.</summary>
    public string? Version
    {
        get => File.Exists(this.VersionFile) ? File.ReadAllText(this.VersionFile).Trim() : null;
        set => File.WriteAllText(this.VersionFile, value);
    }

    private string VersionFile => Path.Join(folder, "version");

    private string GatewayPid => Path.Join(folder, EchoProcesses.GatewayFile);

    private string RuntimePid => Path.Join(folder, EchoProcesses.RuntimeFile);

    // where a gateway expects its runtime, in its data folder: the runtime's socket, and the contract the gateway writes
    private string Socket => Path.Join(this.Data, "runtime.sock");

    private string Contract => Path.Join(this.Data, "contract");

    public string VersionFolder(string version) => Path.Join(folder, "versions", version);

    /// <summary>
    /// Starts the gateway and its runtime from the version it runs, unless both run from it already; anything else of the
    /// harness's is stopped first. Answers whether it started them.
    /// </summary>
    public async Task<bool> StartAsync(CancellationToken cancellationToken)
    {
        var root = this.VersionFolder(this.Version!);
        if (EchoProcesses.Running(this.GatewayPid, root) is not null && EchoProcesses.Running(this.RuntimePid, root) is not null)
        {
            return false;
        }

        await this.StopAsync(cancellationToken);
        File.Delete(this.Socket);

        var layout = BundleLayout.Read(root);
        Directory.CreateDirectory(this.Contract);
        EchoProcesses.Start(Path.Join(root, layout.Executable(EchoRuntime)), ["--socket", this.Socket, "--contract", this.Contract], this.RuntimePid);

        // with no desired state the gateway listens on its admin address alone (cogito2 ADR-0325): any free one
        List<string> arguments = ["--data", this.Data, "--key-source", "cogito2", "--urls", "http://127.0.0.1:0"];
        if (heartbeatInterval is { Length: > 0 })
        {
            arguments.AddRange(["--Connection:HeartbeatInterval", heartbeatInterval]);
        }

        EchoProcesses.Start(layout.GatewayExecutable, arguments, this.GatewayPid);
        return true;
    }

    /// <summary>Stops the gateway, which says goodbye, then its runtime.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await EchoProcesses.StopAsync(this.GatewayPid, folder, cancellationToken);
        await EchoProcesses.StopAsync(this.RuntimePid, folder, cancellationToken);
    }
}
