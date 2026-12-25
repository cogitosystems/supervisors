using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host.Logs;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Work;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Logs;

// The stream's logs and ready have asks taken (feature 0088 R3), and a read is no work (R4, R9): it is answered while an
// install on the same machine holds the machine's lock, which neither waits for it nor is ended by it, and it sends no
// step and no report. So is a read of the supervisor's own log (feature 0089 R5).
public sealed class LogsBesideWorkTests : IAsyncDisposable
{
    private readonly string recentLogs = Path.Combine(Path.GetTempPath(), "cogito-supervisor-beside-" + Guid.NewGuid().ToString("N"));

    private const string Ask = "5d4c3b2a19084f7e8d6c5b4a39281706";

    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;
    private readonly Provider provider = new();
    private WorkService? work;
    private LogService? logs;

    public LogsBesideWorkTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public async ValueTask DisposeAsync()
    {
        this.provider.Installing.TrySetResult();
        this.platform.EndStreams();
        if (this.work is not null)
        {
            await this.work.StopAsync(CancellationToken.None);
            this.work.Dispose();
        }

        if (this.logs is not null)
        {
            await this.logs.StopAsync(CancellationToken.None);
            this.logs.Dispose();
        }

        this.identity.Dispose();
        if (Directory.Exists(this.recentLogs))
        {
            Directory.Delete(this.recentLogs, recursive: true);
        }
    }

    // Scenario: A read runs beside a stuck install; Scenario: A read is no work and no step
    [Test]
    public async Task AReadIsAnsweredBesideAStuckInstallAndIsNoWork()
    {
        await this.StartAsync();
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await this.provider.Entered.Task;

        this.platform.AskForLogs(new { id = Ask, scope = "harness", harness, machine = FakePlatform.DefaultMachine });

        await Waits.UntilAsync(() => this.platform.LogsAnswers.Count == 1, "the answer, while the install holds the machine");
        await Assert.That(this.platform.LogsAnswers.Single().GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(this.work!.Running.Count).IsEqualTo(1);
        await Assert.That(this.platform.Steps).IsEmpty();
        await Assert.That(this.platform.Reports.Where(report => report.Report.TryGetProperty("outcome", out _))).IsEmpty();

        this.provider.Installing.SetResult();
        await Waits.UntilAsync(() => this.platform.Reports.Any(report => report.Report.TryGetProperty("outcome", out var outcome) && outcome.GetString() == "done"), "the install's end");
        await Assert.That(this.platform.Steps).IsEmpty();
    }

    // Scenario: Its own log is read beside work
    [Test]
    public async Task ItsOwnLogIsAnsweredBesideAStuckInstallAndIsNoWork()
    {
        using (var logger = RecentLog.Writing(new Serilog.LoggerConfiguration(), this.recentLogs).CreateLogger())
        {
            logger.Information("Enrolled as node {Node}", NodeId);
        }

        await this.StartAsync();
        this.platform.Assign(new FakeAssignment(Guid.NewGuid().ToString("N"), 1, WorkAssignment.Deploy));
        await this.provider.Entered.Task;

        this.platform.AskForLogs(new { id = Ask, scope = "supervisor" });

        await Waits.UntilAsync(() => this.platform.LogsAnswers.Count == 1, "the answer, while the install holds the machine");
        var answer = this.platform.LogsAnswers.Single();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(answer.GetProperty("entries")[0].GetProperty("text").GetString()).IsEqualTo($"Enrolled as node \"{NodeId}\"");
        await Assert.That(this.work!.Running.Count).IsEqualTo(1);
        await Assert.That(this.platform.Steps).IsEmpty();
        await Assert.That(this.platform.Reports.Where(report => report.Report.TryGetProperty("outcome", out _))).IsEmpty();
    }

    // asks made while the supervisor held no stream are taken at ready
    [Test]
    public async Task AsksMadeBeforeTheStreamAreTakenAtReady()
    {
        this.platform.AskForLogs(new { id = Ask, scope = "machine", machine = FakePlatform.DefaultMachine });
        this.platform.Held[FakePlatform.DefaultMachine] = FakePlatform.DefaultLocation;

        await this.StartAsync();

        await Waits.UntilAsync(() => this.platform.LogsAnswers.Count == 1, "the answer");
        await Assert.That(this.platform.LogsAnswers.Single().GetProperty("id").GetString()).IsEqualTo(Ask);
    }

    private async Task StartAsync()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" });
        var signal = new LogSignal();
        var held = new HeldMachines();
        this.logs = new LogService(this.client, this.provider, options, signal, held, TimeProvider.System, NullLogger<LogService>.Instance, recent: new RecentLog(this.recentLogs));
        this.work = new WorkService(this.client, this.provider, options, TimeProvider.System, NullLogger<WorkService>.Instance, held: held, logs: signal);
        await this.logs.StartAsync(CancellationToken.None);
        await this.work.StartAsync(CancellationToken.None);
        await Waits.UntilAsync(() => this.platform.StreamsOpened > 0, "the stream for work");
    }

    // A provider whose deploy holds its machine's lock until released, and whose reads take no lock.
    private sealed class Provider : IHarnessProvider, IMachineLogs
    {
        private readonly MachineLocks locks = new();

        public TaskCompletionSource Installing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) =>
            this.locks.HoldingAsync(work.Machine.Id, async () =>
            {
                this.Entered.TrySetResult();
                await this.Installing.Task.WaitAsync(cancellationToken);
            }, cancellationToken);

        public Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
        {
            // a recorded step outside an attempt goes nowhere
            Steps.Record(new StepEntry(Steps.Program, "cogito-launcher logs", null, Steps.Now, Steps.Now, Steps.Done, 0, "read", false));
            return Task.FromResult(MachineLogs.Done([], ["sandbox"]));
        }

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) => Task.FromResult(FakePlatform.DefaultLocation);

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PreflightCheck>>([]);
    }
}
