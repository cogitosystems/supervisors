using System.Net;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Work;

/// <summary>
/// The supervisor's work loop (R12, ADR-0300, ADR-0305) against a fake platform: it reads its work on <c>ready</c> and
/// <c>work</c>, carries out each assignment through its provider, and reports how it ended; a lost assignment is acted
/// on no further.
/// </summary>
public sealed class WorkServiceTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;
    private WorkService? service;

    public WorkServiceTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public async ValueTask DisposeAsync()
    {
        if (this.service is not null)
        {
            this.platform.EndStreams();
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.identity.Dispose();
    }

    [Test]
    public async Task WorkAssignedWhileListeningIsCarriedOutAndReportedDone()
    {
        var provider = new RecordingProvider();
        await this.StartAsync(provider);

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Deploy, harness)]);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(end.GetProperty("phase").GetString()).IsEqualTo(WorkPhases.Started);
        await Assert.That(end.GetProperty("reference").GetString()).IsEqualTo("process:42");
        await Assert.That(end.GetProperty("epoch").GetInt32()).IsEqualTo(1);
    }

    [Test]
    public async Task WorkWaitingWhenTheStreamOpensIsReadOnReady()
    {
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 2, WorkAssignment.Stop, Run: "stopped"));
        var provider = new RecordingProvider();

        await this.StartAsync(provider);

        var end = await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Stop, harness)]);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("done");
    }

    [Test]
    public async Task AFailedActionIsReportedFailedWithWhy()
    {
        await this.StartAsync(new FailingProvider());

        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        var end = await this.EndOfAsync(harness);
        await Assert.That(end.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(end.GetProperty("phase").GetString()).IsEqualTo(WorkPhases.Failed);
        await Assert.That(end.GetProperty("message").GetString()).IsEqualTo(FailingProvider.Why);
    }

    [Test]
    public async Task ALostAssignmentIsActedOnNoFurther()
    {
        var harness = Guid.NewGuid().ToString("N");
        this.platform.WorkRefusal = refused => refused == harness ? FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType) : null;
        var provider = new RecordingProvider();
        await this.StartAsync(provider);

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        await WaitUntilAsync(() => provider.Lost == 1);

        // the first report was refused: the provider stopped there, and nothing ended the assignment; a stop waits for
        // the work under way, so once stopped there is nothing more to come
        await this.StopAsync();
        await Assert.That(provider.Reached).IsEqualTo(0);
        await Assert.That(this.platform.Reports.Count(report => report.Harness == harness)).IsEqualTo(1);
        await Assert.That(this.platform.Reports.Any(report => report.Report.TryGetProperty("outcome", out _))).IsFalse();
    }

    [Test]
    public async Task TheStreamsPreflightAsksForOne()
    {
        var signal = new PreflightSignal();
        await this.StartAsync(new RecordingProvider(), signal);

        this.platform.AskForPreflight();

        await Assert.That(await signal.WaitAsync(Deadline, TimeProvider.System, CancellationToken.None)).IsTrue();
    }

    [Test]
    public async Task ADoneActionAsksForNone()
    {
        var signal = new PreflightSignal();
        await this.StartAsync(new RecordingProvider(), signal);
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await this.EndOfAsync(harness);

        // the end is reported before a failure asks for a preflight: once stopped, the work has run its course
        await this.StopAsync();
        await Assert.That(await signal.WaitAsync(TimeSpan.Zero, TimeProvider.System, CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task AFailedActionAsksForOne()
    {
        var signal = new PreflightSignal();
        await this.StartAsync(new FailingProvider(), signal);
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await this.EndOfAsync(harness);

        await Assert.That(await signal.WaitAsync(Deadline, TimeProvider.System, CancellationToken.None)).IsTrue();
    }

    // Feature 0029, R6: an action that ends, done or failed, asks for its harness's machine to be read again.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnActionThatEndsAsksForItsMachineToBeRead(bool fails)
    {
        var machines = new MachineReadSignal();
        await this.StartAsync(fails ? new FailingProvider() : new RecordingProvider(), machines: machines);
        var harness = Guid.NewGuid().ToString("N");

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        var asked = await machines.WaitAsync(Deadline, TimeProvider.System, CancellationToken.None);
        await Assert.That(asked).IsEquivalentTo([new MachineRead(harness, null)]);
        await Assert.That(this.platform.Reports.Any(report => report.Harness == harness && report.Report.TryGetProperty("outcome", out _))).IsTrue();
    }

    [Test]
    public async Task ALostAssignmentAsksForNoRead()
    {
        var harness = Guid.NewGuid().ToString("N");
        this.platform.WorkRefusal = refused => refused == harness ? FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType) : null;
        var machines = new MachineReadSignal();
        var provider = new RecordingProvider();
        await this.StartAsync(provider, machines: machines);

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));
        await WaitUntilAsync(() => provider.Lost == 1);
        await this.StopAsync();

        await Assert.That(await machines.WaitAsync(TimeSpan.Zero, TimeProvider.System, CancellationToken.None)).IsNull();
    }

    // A supervisor that waits on a refusal (ADR-0333) holds no stream and takes no work, and carries on once it is accepted.
    [Test]
    public async Task ASupervisorWaitingOnARefusalTakesNoWorkUntilItIsAccepted()
    {
        var refusals = new WatchedRefusals();
        refusals.Refuse(Refusal.TenantNotEnabled);
        var provider = new RecordingProvider();
        var harness = Guid.NewGuid().ToString("N");
        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        await this.ServeAsync(provider, refusals: refusals);

        // it waits to be let back in before it opens a stream, so once it is seen waiting it has opened none
        await WaitUntilAsync(() => refusals.Waited, "the service waiting to be let back in");
        await Assert.That(this.platform.StreamsOpened).IsEqualTo(0);
        await Assert.That(provider.Actions).IsEmpty();

        refusals.Accept();

        await this.EndOfAsync(harness);
        await Assert.That(provider.Actions).IsEquivalentTo([(WorkAssignment.Deploy, harness)]);
    }

    private async Task StartAsync(IHarnessProvider provider, PreflightSignal? signal = null, MachineReadSignal? machines = null)
    {
        await this.ServeAsync(provider, signal, machines: machines);
        await WaitUntilAsync(() => this.platform.StreamsOpened > 0);
    }

    /// <summary>Starts the service without waiting for its stream, which a refused supervisor never opens.</summary>
    private async Task ServeAsync(IHarnessProvider provider, PreflightSignal? signal = null, IRefusalState? refusals = null, MachineReadSignal? machines = null)
    {
        this.service = new WorkService(
            this.client,
            provider,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            TimeProvider.System,
            NullLogger<WorkService>.Instance,
            signal,
            refusals: refusals,
            machines: machines);

        await this.service.StartAsync(CancellationToken.None);
    }

    // Ends the stream and stops the service, which waits for the work under way.
    private async Task StopAsync()
    {
        var service = this.service!;
        this.service = null;
        this.platform.EndStreams();
        await service.StopAsync(CancellationToken.None);
        service.Dispose();
    }

    /// <summary>The report that ended the harness's assignment.</summary>
    private async Task<System.Text.Json.JsonElement> EndOfAsync(string harness)
    {
        System.Text.Json.JsonElement? end = null;
        await WaitUntilAsync(() =>
        {
            end = this.platform.Reports
                .Where(report => report.Harness == harness && report.Report.TryGetProperty("outcome", out _))
                .Select(report => (System.Text.Json.JsonElement?)report.Report)
                .FirstOrDefault();
            return end is not null;
        },
        $"the end of harness {harness}'s assignment");

        return end!.Value;
    }

    private static readonly TimeSpan Deadline = Waits.Deadline;

    private static Task WaitUntilAsync(Func<bool> condition, string what = "what the test waits for") =>
        Waits.UntilAsync(condition, what);

    // The host's refusal state, which also says when the service has come to wait on it while refused.
    private sealed class WatchedRefusals : IRefusalState
    {
        private readonly RefusalState state = new();
        private volatile bool waited;

        public bool Waited => this.waited;

        public Refusal? Current => this.state.Current;

        public string? WrongKind => this.state.WrongKind;

        public void Refuse(Refusal refusal) => this.state.Refuse(refusal);

        public void Accept() => this.state.Accept();

        public Task WaitUntilAcceptedAsync(CancellationToken cancellationToken)
        {
            var waiting = this.state.WaitUntilAcceptedAsync(cancellationToken);
            if (!waiting.IsCompleted)
            {
                this.waited = true;
            }

            return waiting;
        }
    }

    /// <summary>A provider every action of which fails, saying why.</summary>
    private sealed class FailingProvider : IHarnessProvider
    {
        public const string Why = "This machine cannot do that.";

        public string Kind => "failing";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => Fail();

        public Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("default", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), "Default")]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PreflightCheck>>([]);

        private static Task Fail() => Task.FromException(new WorkFailedException(Why));
    }

    /// <summary>A provider that reports started and records what it was asked to do.</summary>
    private sealed class RecordingProvider : IHarnessProvider
    {
        public List<(string Action, string Harness)> Actions { get; } = [];

        public int Lost { get; private set; }

        public int Reached { get; private set; }

        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Stopped, cancellationToken);

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Started, cancellationToken);

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, WorkPhases.Gone, cancellationToken);

        public Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("default", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), "Default")]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PreflightCheck>>([]);

        private async Task ActAsync(IWorkReporter work, string phase, CancellationToken cancellationToken)
        {
            lock (this.Actions)
            {
                this.Actions.Add((work.Assignment.Action, work.Assignment.Harness));
            }

            try
            {
                await work.ReportAsync(phase, "Done here.", "process:42", cancellationToken);
            }
            catch (AssignmentLostException)
            {
                this.Lost++;
                throw;
            }

            this.Reached++;
        }
    }
}
