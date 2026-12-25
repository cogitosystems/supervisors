using System.Text.Json;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Work;

// Each attempt is a step scope (feature 0087 R2, R10, ADR-0092, ADR-0093): what its provider records reaches the
// platform as steps of that attempt, a harness's or a machine's, at its epoch; a platform that holds every step open never
// holds the work, whose ending report is sent first and its steps after; and a read outside any attempt is no step.
public sealed class WorkServiceStepTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly HoldingSteps holding;
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;
    private WorkService? service;

    public WorkServiceStepTests()
    {
        this.holding = new HoldingSteps { InnerHandler = this.platform };
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.holding };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    public async ValueTask DisposeAsync()
    {
        this.holding.Release();
        this.holding.Dispose();
        if (this.service is not null)
        {
            this.platform.EndStreams();
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.identity.Dispose();
    }

    [Test]
    public async Task WhatAHarnessAttemptRecordsReachesThePlatformAsItsSteps()
    {
        await this.StartAsync();
        var harness = Guid.NewGuid().ToString("N");

        this.platform.Assign(new FakeAssignment(harness, 3, WorkAssignment.Deploy));

        await Waits.UntilAsync(() => this.platform.Steps.Count == 2, "the attempt's two steps");
        var steps = this.platform.Steps.ToList();
        await Assert.That(steps.Select(step => (step.GetProperty("number").GetInt32(), step.GetProperty("name").GetString()!))).IsEquivalentTo(
            [(1, "cogito-launcher status"), (2, "cogito-launcher install")], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(steps.All(step => step.GetProperty("work").GetString() == "harness" && step.GetProperty("subject").GetString() == harness && step.GetProperty("epoch").GetInt32() == 3)).IsTrue();
    }

    [Test]
    public async Task WhatAMachineAttemptRecordsReachesThePlatformAsItsSteps()
    {
        await this.StartAsync();

        this.platform.AssignMachine(new FakeMachineAssignment(FakePlatform.DefaultMachine, 2, MachineAssignment.Provision, Size: "b2s", Version: "1.4.0"));

        await Waits.UntilAsync(() => this.platform.Steps.Count == 2, "the attempt's two steps");
        var steps = this.platform.Steps.ToList();
        await Assert.That(steps.All(step => step.GetProperty("work").GetString() == "machine" && step.GetProperty("subject").GetString() == FakePlatform.DefaultMachine && step.GetProperty("epoch").GetInt32() == 2)).IsTrue();
    }

    // the secrets given to every scope, the supervisor's own keys, are redacted from what is sent
    [Test]
    public async Task TheSupervisorsOwnKeysAreRedactedFromEveryStep()
    {
        var secrets = new StepSecrets();
        secrets.AddBase64(Provider.SupervisorKey);
        await this.StartAsync(secrets);

        this.platform.Assign(new FakeAssignment(Guid.NewGuid().ToString("N"), 1, WorkAssignment.Deploy));

        await Waits.UntilAsync(() => this.platform.Steps.Count == 2, "the attempt's two steps");
        await Assert.That(this.platform.Steps.Last().GetProperty("output").GetString()).IsEqualTo("printed [redacted]");
    }

    // a platform that holds every step open never holds the work: its ending report is sent while the steps wait, and
    // they are sent after it
    [Test]
    public async Task APlatformThatHoldsStepsNeverHoldsTheWork()
    {
        this.holding.Holding = true;
        await this.StartAsync();
        var harness = Guid.NewGuid().ToString("N");

        this.platform.Assign(new FakeAssignment(harness, 1, WorkAssignment.Deploy));

        await Waits.UntilAsync(() => this.platform.Reports.Any(report => report.Harness == harness && report.Report.TryGetProperty("outcome", out _)), "the end of the attempt");
        await Assert.That(this.platform.Steps).IsEmpty();
        await Assert.That(this.service!.Draining).IsNotEmpty();

        this.holding.Release();
        await Waits.UntilAsync(() => this.platform.Steps.Count == 2, "the steps, after the ending report");
        await Waits.UntilAsync(() => this.service.Draining.Count == 0, "the sender's end");
    }

    private async Task StartAsync(StepSecrets? secrets = null)
    {
        this.service = new WorkService(
            this.client,
            new Provider(),
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            TimeProvider.System,
            NullLogger<WorkService>.Instance,
            secrets: secrets);
        await this.service.StartAsync(CancellationToken.None);
        await Waits.UntilAsync(() => this.platform.StreamsOpened > 0, "the stream for work");
    }

    // Holds every steps request until released, when told to.
    private sealed class HoldingSteps : DelegatingHandler
    {
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Holding { get; set; }

        public void Release() => this.released.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (this.Holding && request.RequestUri!.AbsolutePath.EndsWith("/steps", StringComparison.Ordinal))
            {
                await this.released.Task.WaitAsync(cancellationToken);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    // A provider whose every action records two steps, as SetupActions would, the second printing the supervisor's key.
    private sealed class Provider : IHarnessProvider, IMachineProvider
    {
        public const string SupervisorKey = "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQg";

        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => Record(() => work.ReportAsync(WorkPhases.Started, cancellationToken: cancellationToken));

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.DeployAsync(work, cancellationToken);

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.DeployAsync(work, cancellationToken);

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => this.DeployAsync(work, cancellationToken);

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => this.DeployAsync(work, cancellationToken);

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.DeployAsync(work, cancellationToken);

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PreflightCheck>>([]);

        public Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken) => Task.FromResult<MachineStatus?>(null);

        public Task ProvisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        public Task StartAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        public Task StopAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        public Task DeprovisionAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        public Task MaintainAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => Record(() => Task.CompletedTask);

        private static async Task Record(Func<Task> then)
        {
            Steps.Record(new StepEntry(Steps.Program, "cogito-launcher status", null, Steps.Now, Steps.Now, Steps.Done, 0, "{}", false));
            await Task.Yield();
            Steps.Record(new StepEntry(Steps.Program, "cogito-launcher install", null, Steps.Now, Steps.Now, Steps.Done, 0, $"printed {SupervisorKey}", false));
            await then();
        }
    }
}
