using System.Net;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host.Machines;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Tests.Machines;

/// <summary>
/// When the supervisor reads and reports its machines (feature 0029, R6, ADR-0043), against a fake platform and a provider
/// whose machines are given: every machine at start, once enrolled; every machine once a day (a fake clock); a machine
/// after a harness action on it; a machine that can't be read, or that an older Setup refuses, skipped and logged; a report
/// answered <c>404</c> logged and not sent again until the next read; and nothing for a provider without machines.
/// </summary>
public sealed class MachineReportServiceTests : IAsyncDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private static readonly string HarnessA = Guid.NewGuid().ToString("N");

    private static readonly string HarnessB = Guid.NewGuid().ToString("N");

    private static readonly MachineStatus Ubuntu = new(
        "ubuntu 24.04",
        12,
        3,
        false,
        DateTimeOffset.Parse("2026-12-01T03:12:00Z", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        "security");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly MachineReadSignal signal = new();
    private readonly ListLogger logger = new();
    private readonly ConnectionClient client;
    private MachineReportService? service;

    public MachineReportServiceTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
    }

    private int Sent => this.platform.Paths.Count(path => path.EndsWith("/machines/report", StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        if (this.service is not null)
        {
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.identity.Dispose();
    }

    // Scenario: A local supervisor reports its machine at start
    [Test]
    public async Task ALocalSupervisorReportsItsMachineAtStart()
    {
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu };

        await this.StartAsync(provider, TimeProvider.System);

        await WaitUntilAsync(() => this.platform.MachineReports.Count == 1, "the machine's report");
        var report = this.platform.MachineReports.Single();
        await Assert.That(report.GetProperty("location").GetString()).IsEqualTo("default");
        await Assert.That(report.TryGetProperty("harness", out _)).IsFalse();
        await Assert.That(report.GetProperty("os").GetString()).IsEqualTo("ubuntu 24.04");
        await Assert.That(report.GetProperty("updates_pending").GetInt32()).IsEqualTo(12);
        await Assert.That(report.GetProperty("security_updates_pending").GetInt32()).IsEqualTo(3);
        await Assert.That(report.GetProperty("reboot_required").GetBoolean()).IsFalse();
        await Assert.That(report.GetProperty("last_updated_at").GetDateTimeOffset()).IsEqualTo(Ubuntu.LastUpdatedAt!.Value);
        await Assert.That(report.GetProperty("booted_at").GetDateTimeOffset()).IsEqualTo(Ubuntu.BootedAt!.Value);
        await Assert.That(report.GetProperty("maintenance").GetString()).IsEqualTo("security");
        await Assert.That(this.logger.Lines).Contains("Information: Machine environment default: ubuntu 24.04, 12 pending (3 security), no reboot needed.");
    }

    [Test]
    public async Task TheReportAtStartIsSentAgainUntilTheSupervisorHasEnrolled()
    {
        var refusals = 2;
        this.platform.MachineReportRefusal = () => refusals-- > 0 ? new HttpResponseMessage(HttpStatusCode.Conflict) : null;
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu };

        await this.StartAsync(provider, TimeProvider.System);

        await WaitUntilAsync(() => this.Sent == 3, "the report taken once enrolled");
        await Assert.That(this.platform.MachineReports.Count).IsEqualTo(3);

        // the machine was read once: only the report was sent again
        await Assert.That(provider.Reads).IsEquivalentTo([Machine.OfEnvironment("default")]);
    }

    // Scenario: An azure supervisor reports each running VM and skips a deallocated one
    [Test]
    public async Task AMachineThatCannotBeReadNowIsSkippedAndLogged()
    {
        var provider = new FakeMachines { [Machine.OfHarness(HarnessA)] = Ubuntu, [Machine.OfHarness(HarnessB)] = null };
        var time = new WatchedTime(DateTimeOffset.UtcNow);

        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        await Assert.That(this.platform.MachineReports.Single().GetProperty("harness").GetString()).IsEqualTo(HarnessA);
        await Assert.That(provider.Reads).IsEquivalentTo([Machine.OfHarness(HarnessA), Machine.OfHarness(HarnessB)]);
        await Assert.That(this.logger.Lines).Contains(
            $"Information: Machine harness {HarnessB} could not be read now, so it isn't reported; it is read again at its next read.");
    }

    // Scenario: An older Setup
    [Test]
    public async Task AMachineSetupRefusesToReadIsLoggedAndNotReported()
    {
        const string TooOld = "Setup refused machine-status (error: unknown target 'machine-status'.): a Setup before launcher contract 2.2 is too old to report the machine, and one that isn't refuses a machine with neither apt nor dnf.";
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu };
        provider.Failing[Machine.OfEnvironment("default")] = new WorkFailedException(TooOld);
        var time = new WatchedTime(DateTimeOffset.UtcNow);

        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        await Assert.That(this.Sent).IsEqualTo(0);
        await Assert.That(this.logger.Lines).Contains($"Warning: Machine environment default was not read: {TooOld} It is read again at its next read.");
    }

    // Scenario: A day later
    [Test]
    public async Task EveryMachineIsReadAndReportedAgainADayLater()
    {
        var provider = new FakeMachines { [Machine.OfHarness(HarnessA)] = Ubuntu, [Machine.OfHarness(HarnessB)] = Ubuntu with { UpdatesPending = 0 } };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);
        await Assert.That(this.Sent).IsEqualTo(2);

        // not before the day is out
        time.Advance(MachineReportService.Every - TimeSpan.FromMinutes(1));
        await Assert.That(this.Sent).IsEqualTo(2);

        time.Advance(TimeSpan.FromMinutes(1));
        await WaitingAsync(time, 2);
        await Assert.That(this.Sent).IsEqualTo(4);
        await Assert.That(provider.Reads.Count(read => read == Machine.OfHarness(HarnessA))).IsEqualTo(2);
        await Assert.That(provider.Reads.Count(read => read == Machine.OfHarness(HarnessB))).IsEqualTo(2);
    }

    // Scenario: A machine is reported again after work on it
    [Test]
    public async Task AHarnessesMachineIsReadAgainAfterAnActionOnIt()
    {
        var provider = new FakeMachines { [Machine.OfHarness(HarnessA)] = Ubuntu, [Machine.OfHarness(HarnessB)] = Ubuntu };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        // the platform writes a harness's GUID in whichever form; it is the same harness
        this.signal.Request(Guid.ParseExact(HarnessA, "N").ToString("D"), "westeurope");
        await WaitingAsync(time, 2);

        await Assert.That(this.Sent).IsEqualTo(3);
        await Assert.That(this.platform.MachineReports.Last().GetProperty("harness").GetString()).IsEqualTo(HarnessA);
        await Assert.That(provider.Reads.Count(read => read == Machine.OfHarness(HarnessB))).IsEqualTo(1);
    }

    [Test]
    public async Task ALocalMachineIsReadAgainAfterAnActionOnAnyOfItsHarnesses()
    {
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        this.signal.Request(HarnessA, "default");
        await WaitingAsync(time, 2);

        await Assert.That(provider.Reads).IsEquivalentTo([Machine.OfEnvironment("default"), Machine.OfEnvironment("default")]);
        await Assert.That(this.Sent).IsEqualTo(2);
    }

    [Test]
    public async Task AHarnessWithNoMachineHereIsNotRead()
    {
        var provider = new FakeMachines { [Machine.OfHarness(HarnessA)] = Ubuntu };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        // a removed harness's VM is gone
        this.signal.Request(HarnessB, "westeurope");
        await WaitingAsync(time, 2);

        await Assert.That(provider.Reads).IsEquivalentTo([Machine.OfHarness(HarnessA)]);
    }

    // Scenario: A platform that doesn't know the route
    [Test]
    public async Task AReportAnswered404IsLoggedAndSentAgainAtTheNextRead()
    {
        this.platform.MachineReportRefusal = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu };
        var time = new WatchedTime(DateTimeOffset.UtcNow);

        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);
        await Assert.That(this.Sent).IsEqualTo(1);
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith("Warning: Machine environment default's report was answered 404", StringComparison.Ordinal))).IsTrue();

        time.Advance(MachineReportService.Every);
        await WaitingAsync(time, 2);
        await Assert.That(this.Sent).IsEqualTo(2);
    }

    [Test]
    [Arguments(HttpStatusCode.ServiceUnavailable)]
    [Arguments(HttpStatusCode.BadRequest)]
    public async Task AReportNotTakenAfterTheStartIsNotSentAgainUntilTheNextRead(HttpStatusCode status)
    {
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        this.platform.MachineReportRefusal = () => new HttpResponseMessage(status);
        this.signal.Request(HarnessA, null);
        await WaitingAsync(time, 2);

        await Assert.That(this.Sent).IsEqualTo(2);
        await Assert.That(this.logger.Lines.Any(line =>
            line.StartsWith("Warning: Machine environment default's report was not taken", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AProviderWithoutMachinesReadsAndReportsNothing()
    {
        await this.StartAsync(new NoMachines(), TimeProvider.System);

        // it ends at once, having nothing to do
        await this.service!.ExecuteTask!;
        await Assert.That(this.Sent).IsEqualTo(0);
    }

    [Test]
    public async Task ARequestNamesTheHarnesssMachineOrElseItsEnvironments()
    {
        IReadOnlyList<Machine> vms = [Machine.OfHarness(HarnessA), Machine.OfHarness(HarnessB)];
        IReadOnlyList<Machine> local = [Machine.OfEnvironment("default")];

        await Assert.That(MachineReportService.Of(vms, new MachineRead(HarnessB, "westeurope"))).IsEquivalentTo([Machine.OfHarness(HarnessB)]);
        await Assert.That(MachineReportService.Of(vms, new MachineRead(Guid.NewGuid().ToString("N"), "westeurope"))).IsEmpty();
        await Assert.That(MachineReportService.Of(local, new MachineRead(HarnessA, "default"))).IsEquivalentTo(local);
        await Assert.That(MachineReportService.Of(local, new MachineRead(HarnessA, null))).IsEquivalentTo(local);
        await Assert.That(MachineReportService.Of(local, new MachineRead(HarnessA, "elsewhere"))).IsEmpty();
    }

    // Feature 0029, ADR-0044: machine work has its machine read and reported, and waits until it has been.
    [Test]
    public async Task MachineWorkWaitsForItsMachineToBeReadAndReported()
    {
        var provider = new FakeMachines { [Machine.OfHarness(HarnessA)] = Ubuntu, [Machine.OfHarness(HarnessB)] = Ubuntu };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        await this.signal.ReadAsync(Machine.OfHarness(HarnessA), CancellationToken.None).WaitAsync(Waits.Deadline);

        // reported by the time the wait ends, and only it
        await Assert.That(this.Sent).IsEqualTo(3);
        await Assert.That(this.platform.MachineReports.Last().GetProperty("harness").GetString()).IsEqualTo(HarnessA);
        await Assert.That(provider.Reads.Count(read => read == Machine.OfHarness(HarnessB))).IsEqualTo(1);
    }

    [Test]
    public async Task MachineWorkWhoseMachineIsNotReadGoesOn()
    {
        var provider = new FakeMachines { [Machine.OfEnvironment("default")] = Ubuntu, [Machine.OfHarness(HarnessA)] = null };
        var time = new WatchedTime(DateTimeOffset.UtcNow);
        await this.StartAsync(provider, time);
        await WaitingAsync(time, 1);

        // a VM not running reads as none, and a machine that fails to read is logged: the wait ends either way
        await this.signal.ReadAsync(Machine.OfHarness(HarnessA), CancellationToken.None).WaitAsync(Waits.Deadline);
        provider.Failing[Machine.OfEnvironment("default")] = new InvalidOperationException("Setup said nothing.");
        await this.signal.ReadAsync(Machine.OfEnvironment("default"), CancellationToken.None).WaitAsync(Waits.Deadline);

        await Assert.That(this.Sent).IsEqualTo(1);
    }

    // The service waits for its next daily read on a timer of a day: it makes one as it goes back to waiting.
    private static Task WaitingAsync(WatchedTime time, int times) =>
        WaitUntilAsync(() => time.Made(MachineReportService.Every) == times, $"the service waiting for its next read ({times})");

    private static Task WaitUntilAsync(Func<bool> condition, string what) => Waits.UntilAsync(condition, what);

    private async Task StartAsync(IHarnessProvider provider, TimeProvider time)
    {
        this.service = new MachineReportService(
            provider,
            this.client,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            this.signal,
            time,
            this.logger);

        await this.service.StartAsync(CancellationToken.None);
    }

    /// <summary>A provider whose machines are given, each with what reading it answers; it records each read.</summary>
    private sealed class FakeMachines : NoMachines, IMachineProvider
    {
        private readonly List<KeyValuePair<Machine, MachineStatus?>> machines = [];

        public Dictionary<Machine, Exception> Failing { get; } = [];

        public List<Machine> Reads { get; } = [];

        public MachineStatus? this[Machine machine]
        {
            set => this.machines.Add(new(machine, value));
        }

        public Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Machine>>([.. this.machines.Select(machine => machine.Key)]);

        public Task ConfigureAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UpdateAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RebootAsync(IMachineWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken)
        {
            lock (this.Reads)
            {
                this.Reads.Add(machine);
            }

            return this.Failing.TryGetValue(machine, out var failure)
                ? Task.FromException<MachineStatus?>(failure)
                : Task.FromResult(this.machines.First(known => known.Key == machine).Value);
        }
    }

    /// <summary>A provider with harnesses and no machines.</summary>
    private class NoMachines : IHarnessProvider
    {
        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PreflightCheck>>([]);

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProviderType>>([]);
    }

    /// <summary>What the service logged, a line a record, its level first.</summary>
    private sealed class ListLogger : ILogger<MachineReportService>
    {
        private readonly List<string> lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (this.lines)
                {
                    return [.. this.lines];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (this.lines)
            {
                this.lines.Add($"{logLevel}: {formatter(state, exception)}");
            }
        }
    }
}
