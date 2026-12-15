using System.Text.Json;
using Cogito.Supervisor.EndToEnd.StandIn;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>
/// A scenario of the supervisor end to end (#5): its own stand-in platform on its own port, its own folder for the
/// supervisor's data and its harnesses, and the variant run as a process against them. At its end every process it
/// left is killed, and it fails if any body the stand-in received broke its schema or any signature did not verify.
/// </summary>
public abstract class EndToEndTest
{
    /// <summary>How often the supervisor, and the gateways it starts, beat: a heartbeat is quick to wait for.</summary>
    protected static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(2);

    /// <summary>How long a scenario waits for what it expects: it bounds a failure, since a loaded machine is slow.</summary>
    protected static readonly TimeSpan Within = TimeSpan.FromMinutes(3);

    private readonly List<SupervisorRun> runs = [];

    protected StandInPlatform Platform { get; private set; } = null!;

    /// <summary>The scenario's folder, short, since a runtime's socket in it is limited to 108 characters.</summary>
    protected string Folder { get; private set; } = null!;

    /// <summary>The supervisor's data folder (<c>--data</c>).</summary>
    protected string Data => Path.Join(this.Folder, "supervisor");

    /// <summary>Where the provider keeps its harnesses (<c>--harnesses</c>).</summary>
    protected string Harnesses => Path.Join(this.Folder, "harnesses");

    protected IReadOnlyList<Received> SupervisorSent(string route) =>
        this.Platform.From(StandInNode.Supervisors, this.Platform.Supervisor.Id, route);

    protected IReadOnlyList<Received> GatewaySent(string harness, string route) =>
        this.Platform.From(StandInNode.Harnesses, harness, route);

    [Before(Test)]
    public async Task StartStandInAsync()
    {
        this.Folder = Path.Join(Path.GetTempPath(), $"e2e-{Guid.NewGuid():N}"[..12]);
        Directory.CreateDirectory(this.Folder);
        this.Platform = await StandInPlatform.StartAsync();
    }

    [After(Test)]
    public async Task CleanUpAsync()
    {
        foreach (var run in this.runs)
        {
            await run.DisposeAsync();
        }

        Leftovers.Kill(this.Folder);
        await this.Platform.DisposeAsync();

        try
        {
            Directory.Delete(this.Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // the system's temporary folder is cleared in time
        }

        if (this.Platform.Failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"The stand-in refused what the protocol doesn't allow:\n  {string.Join("\n  ", this.Platform.Failures)}");
        }
    }

    /// <summary>
    /// Starts the variant against the stand-in, with a new connection key unless <paramref name="withKey"/> is false, and
    /// <paramref name="more"/> after its own arguments.
    /// </summary>
    protected SupervisorRun Start(bool withKey = true, params string[] more)
    {
        List<string> arguments =
        [
            "--data", this.Data,
            "--harnesses", this.Harnesses,
            "--key-source", "cogito2",
            "--Connection:HeartbeatInterval", Heartbeat.ToString(),
        ];

        if (withKey)
        {
            arguments.AddRange(["--key", this.Platform.IssueSupervisorKey()]);
        }

        arguments.AddRange(more);

        return this.Run(arguments);
    }

    /// <summary>What each variant this test starts has in its environment, as a template sets it.</summary>
    protected Dictionary<string, string> VariantEnvironment { get; } = [];

    /// <summary>Starts the variant with exactly <paramref name="arguments"/>.</summary>
    protected SupervisorRun Run(IEnumerable<string> arguments)
    {
        var run = SupervisorRun.Start(arguments, this.VariantEnvironment);
        this.runs.Add(run);
        return run;
    }

    /// <summary>Waits for <paramref name="condition"/>; failing, it names <paramref name="what"/> and what the stand-in saw.</summary>
    protected async Task EventuallyAsync(Func<bool> condition, string what)
    {
        var deadline = DateTimeOffset.UtcNow + Within;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"The stand-in never saw {what} within {Within}.\n{this.Platform.Describe()}\nThe supervisor said:\n{this.runs.LastOrDefault()?.Said()}");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>Waits for a heartbeat taken from the supervisor (or <paramref name="harness"/>'s gateway) after <paramref name="since"/>.</summary>
    protected Task BeatsAsync(DateTimeOffset since, string? harness = null) =>
        this.EventuallyAsync(
            () => (harness is null ? this.SupervisorSent("heartbeat") : this.GatewaySent(harness, "heartbeat")).Any(beat => beat.Taken && beat.At > since),
            $"a heartbeat from {(harness is null ? "the supervisor" : $"harness {harness}'s gateway")} after {since:HH:mm:ss.fff}");

    /// <summary>Waits for the report that ends <paramref name="assignment"/>, and answers it.</summary>
    protected async Task<JsonElement> EndedAsync(StandInAssignment assignment)
    {
        JsonElement? ended = null;
        await this.EventuallyAsync(
            () => (ended = this.Platform.Reports(assignment.Harness)
                .Cast<JsonElement?>()
                .FirstOrDefault(report => report!.Value.GetProperty("epoch").GetInt32() == assignment.Epoch && report.Value.TryGetProperty("outcome", out _))) is not null,
            $"the report that ends {assignment.Action} of harness {assignment.Harness} at epoch {assignment.Epoch}");
        return ended!.Value;
    }

    /// <summary>Waits for the report that ends <paramref name="assignment"/>, and that it was done, reaching <paramref name="phase"/>.</summary>
    protected async Task DoneAsync(StandInAssignment assignment, string phase)
    {
        var ended = await this.EndedAsync(assignment);
        await Assert.That(ended.GetProperty("outcome").GetString()).IsEqualTo("done").Because(ended.GetRawText());
        await Assert.That(ended.GetProperty("phase").GetString()).IsEqualTo(phase).Because(ended.GetRawText());
    }

    /// <summary>Releases echo, assigns a new harness to the supervisor, and waits for it to be deployed and its gateway to beat.</summary>
    protected async Task<string> DeployAsync()
    {
        this.Platform.Release(EchoBundle.Version, await EchoBundle.PathAsync(), EchoBundle.Sha256);
        var harness = this.Platform.NewHarness();
        await this.DoneAsync(this.Platform.Assign(harness, "deploy", EchoBundle.Version), "started");
        await this.BeatsAsync(DateTimeOffset.MinValue, harness);
        return harness;
    }

    /// <summary>The gateway of <paramref name="harness"/> that runs, by its pid file, or none.</summary>
    protected int? GatewayOf(string harness) => this.Running(harness, "gateway.pid");

    /// <summary>The runtime of <paramref name="harness"/> that runs, by its pid file, or none.</summary>
    protected int? RuntimeOf(string harness) => this.Running(harness, "runtime.pid");

    protected string FolderOf(string harness) => Path.Join(this.Harnesses, harness);

    private int? Running(string harness, string file)
    {
        var path = Path.Join(this.FolderOf(harness), file);
        return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var pid) && Leftovers.RunsFrom(pid, this.FolderOf(harness))
            ? pid
            : null;
    }
}
