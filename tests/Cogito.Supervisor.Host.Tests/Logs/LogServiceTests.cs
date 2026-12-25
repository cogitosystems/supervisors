using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host.Logs;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Work;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Host.Tests.Logs;

// A machine's logs read when the platform asks (feature 0088 R3, R4, R7, R8, R9; ADR-0096, ADR-0098), against
// FakePlatform: each ask taken once and answered once, refused before anything runs where it must be, read through the
// provider's IMachineLogs one at a time a machine, redacted and fitted to 256 KiB, and sent with its retries; and the
// supervisor's own log (feature 0089 R4, R6; ADR-0100), read from its RecentLog in a temporary folder.
public sealed class LogServiceTests : IAsyncDisposable
{
    private readonly string recentLogs = Path.Combine(Path.GetTempPath(), "cogito-supervisor-own-" + Guid.NewGuid().ToString("N"));

    private const string Ask = "5d4c3b2a19084f7e8d6c5b4a39281706";

    private const string Harness = "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d";

    private const string Machine = FakePlatform.DefaultMachine;

    private const string Other = "7a6b5c4d3e2f41a09b8c7d6e5f4a3b2c";

    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly FakePlatform platform = new("supervisors");
    private readonly IdentityKey identity = IdentityKey.Create();
    private readonly ConnectionClient client;
    private readonly LogSignal signal = new();
    private readonly HeldMachines held = new();
    private readonly WatchedTime time = new(DateTimeOffset.Parse("2026-12-24T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly Recorded logged = new();
    private LogService? service;

    public LogServiceTests()
    {
        var signing = new SignedRequestHandler(() => this.identity, () => NodeId, TimeProvider.System) { InnerHandler = this.platform };
        this.client = new ConnectionClient(new HttpClient(signing) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);
        this.held.Set([new HeldMachine(Machine, FakePlatform.DefaultLocation), new HeldMachine(Other, FakePlatform.DefaultLocation)]);
    }

    public async ValueTask DisposeAsync()
    {
        if (this.service is not null)
        {
            await this.service.StopAsync(CancellationToken.None);
            this.service.Dispose();
        }

        this.identity.Dispose();
        if (Directory.Exists(this.recentLogs))
        {
            Directory.Delete(this.recentLogs, recursive: true);
        }
    }

    // Scenario: A harness's logs are fetched and sent
    [Test]
    public async Task AHarnesssLogsAreReadAndSent()
    {
        var provider = new Reading();
        await this.StartAsync(provider);

        this.AskFor(new { id = Ask, scope = "harness", harness = Harness, machine = Machine });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("id").GetString()).IsEqualTo(Ask);
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(answer.GetProperty("entries")[0].GetProperty("text").GetString()).IsEqualTo("The store didn't open.");
        await Assert.That(answer.GetProperty("missing")[0].GetString()).IsEqualTo("sandbox");
        await Assert.That(provider.Reads.Single()).IsEqualTo((new Machine(Machine, FakePlatform.DefaultLocation), (string?)Harness));
        await Assert.That(this.logged.Information.Single()).Contains($"Logs {Ask} of harness {Harness} on machine {Machine}: done");
        await Assert.That(this.logged.All).DoesNotContain(line => line.Contains("The store didn't open.", StringComparison.Ordinal));
    }

    [Test]
    public async Task AMachinesLogsNameNoHarness()
    {
        var provider = new Reading();
        await this.StartAsync(provider);

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        await this.AnswerAsync();
        await Assert.That(provider.Reads.Single().Harness).IsNull();
    }

    // Scenario: A scope the supervisor doesn't know is unknown
    [Test]
    public async Task AScopeItDoesNotKnowIsUnknownWithNothingRead()
    {
        var provider = new Reading();
        await this.StartAsync(provider);

        this.AskFor(new { id = Ask, scope = "cluster" });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("unknown");
        await Assert.That(answer.GetProperty("message").GetString()!).Contains("cluster");
        await Assert.That(provider.Reads).IsEmpty();
    }

    // Scenario: The supervisor answers with its latest lines
    [Test]
    public async Task ItsOwnLogIsAnsweredWithItsLatestEntriesWithin256KiB()
    {
        var line = new string('x', 1000);
        const int Count = 2 * 1024;
        this.Write(logger =>
        {
            for (var at = 0; at < Count; at++)
            {
                logger.Information("{At:D4} {Line:l}", at, line);
            }
        });
        var provider = new Reading();
        await this.StartAsync(provider);

        this.AskFor(new { id = Ask, scope = "supervisor" });

        var answer = await this.AnswerAsync();
        var texts = answer.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("text").GetString()!).ToList();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(answer.GetProperty("missing").GetArrayLength()).IsEqualTo(0);
        await Assert.That(answer.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("log").GetString()!)).All().Satisfy(log => log.IsEqualTo("supervisor"));
        await Assert.That(texts.Last()).StartsWith($"{Count - 1:D4} ");
        await Assert.That(texts.First()).StartsWith($"{Count - texts.Count:D4} ");
        await Assert.That(System.Text.Encoding.UTF8.GetByteCount(answer.GetRawText())).IsLessThanOrEqualTo(ConnectionClient.MaxLogsBody);
        await Assert.That(provider.Reads).IsEmpty();
        await Assert.That(this.logged.Information.Single()).IsEqualTo($"Logs {Ask} of supervisor: done in {this.Duration()} ms, {texts.Count} entries.");
        await Assert.That(this.logged.All).DoesNotContain(line => line.Contains("xxxxxxxx", StringComparison.Ordinal));
    }

    // Scenario: A new container has nothing yet
    [Test]
    public async Task ItsOwnLogWithNoFolderIsDoneWithNoEntries()
    {
        await this.StartAsync(new Reading());

        this.AskFor(new { id = Ask, scope = "supervisor" });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("done");
        await Assert.That(answer.GetProperty("entries").GetArrayLength()).IsEqualTo(0);
    }

    // Scenario: Entries are redacted
    [Test]
    public async Task ItsOwnEntriesAreRedacted()
    {
        this.Write(logger => logger.Information("Couldn't reach {Address:l}", "https://user:secret@example.org/"));
        await this.StartAsync(new Reading());

        this.AskFor(new { id = Ask, scope = "supervisor" });

        var entry = (await this.AnswerAsync()).GetProperty("entries")[0];
        await Assert.That(entry.GetProperty("text").GetString()).IsEqualTo("Couldn't reach https://user:[redacted]@example.org/");
    }

    // Scenario: An ask of the scope naming a machine is a failure
    [Test]
    [Arguments(null, Machine)]
    [Arguments(Harness, null)]
    public async Task ItsOwnLogAskedNamingAHarnessOrMachineIsFailedWithNothingRead(string? harness, string? machine)
    {
        this.Write(logger => logger.Information("written"));
        var provider = new Reading();
        await this.StartAsync(provider);

        this.AskFor(new { id = Ask, scope = "supervisor", harness, machine });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(answer.GetProperty("message").GetString()!).Contains("which the scope doesn't take");
        await Assert.That(answer.TryGetProperty("entries", out _)).IsFalse();
        await Assert.That(provider.Reads).IsEmpty();
    }

    // Scenario: An unreadable folder is a failure
    [Test]
    public async Task ItsOwnLogThatCannotBeReadIsFailedSayingWhy()
    {
        this.Write(logger => logger.Information("written"));
        await this.StartAsync(new Reading());
        using var locked = new FileStream(RecentLog.PathIn(this.recentLogs), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        this.AskFor(new { id = Ask, scope = "supervisor" });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(answer.GetProperty("message").GetString()!).StartsWith("Reading the supervisor's own recent log failed: ");
    }

    // Scenario: A machine not held
    [Test]
    public async Task AMachineNotHeldIsFailedNamingIt()
    {
        var provider = new Reading();
        await this.StartAsync(provider);
        var notHeld = Guid.NewGuid().ToString("N");

        this.AskFor(new { id = Ask, scope = "machine", machine = notHeld });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(answer.GetProperty("message").GetString()).IsEqualTo($"This supervisor doesn't hold machine {notHeld}.");
        await Assert.That(provider.Reads).IsEmpty();
    }

    [Test]
    [Arguments("harness", null, Machine)]
    [Arguments("machine", Harness, Machine)]
    [Arguments("harness", "harness-1", Machine)]
    [Arguments("machine", null, "../etc")]
    public async Task IdsNotAsTheScopeNeedsAreFailedWithNothingRead(string scope, string? harness, string machine)
    {
        var provider = new Reading();
        await this.StartAsync(provider);

        this.AskFor(new { id = Ask, scope, harness, machine });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(provider.Reads).IsEmpty();
    }

    // Scenario: A fork's provider without IMachineLogs
    [Test]
    public async Task AProviderWithoutLogsAnswersFailed()
    {
        await this.StartAsync(new NoLogs());

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("failed");
        await Assert.That(answer.GetProperty("message").GetString()).IsEqualTo("This supervisor's provider can't read a machine's logs.");
    }

    [Test]
    public async Task WhatTheProviderAnsweredIsSentAsItsOutcome()
    {
        await this.StartAsync(new Reading { Answer = MachineLogs.TooOld("error: unknown target 'logs'.") });

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        var answer = await this.AnswerAsync();
        await Assert.That(answer.GetProperty("outcome").GetString()).IsEqualTo("too_old");
        await Assert.That(answer.GetProperty("message").GetString()).IsEqualTo("error: unknown target 'logs'.");
        await Assert.That(answer.TryGetProperty("entries", out _)).IsFalse();
    }

    // Scenario: Entries are redacted before they leave
    [Test]
    public async Task EntriesAreRedactedBeforeTheyLeave()
    {
        const string StoreKey = "c3RvcmUta2V5LW9mLXRoZS1zdXBlcnZpc29yLTMyYg==";
        var secrets = new StepSecrets();
        secrets.AddBase64(StoreKey);
        await this.StartAsync(new Reading { Answer = Logs(Entry($"key {StoreKey} and http://u:pw@mirror.example/ \u0007bell", source: $"src {StoreKey}")) }, secrets);

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        var entry = (await this.AnswerAsync()).GetProperty("entries")[0];
        var text = entry.GetProperty("text").GetString()!;
        await Assert.That(text).IsEqualTo("key [redacted] and http://u:[redacted]@mirror.example/ bell");
        await Assert.That(entry.GetProperty("source").GetString()).IsEqualTo("src [redacted]");
    }

    // Scenario: An answer over 256 KiB loses its oldest entries
    [Test]
    public async Task AnAnswerOver256KiBLosesItsOldestEntries()
    {
        var entries = Enumerable.Range(0, 400).Select(at => Entry($"{at:D4} {new string('x', 1000)}")).ToList();
        await this.StartAsync(new Reading { Answer = Logs([.. entries]) });

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        await Waits.UntilAsync(() => this.platform.LogsAnswers.Count == 1, "the answer");
        var body = this.platform.LogsAnswers.Single();
        var sent = body.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("text").GetString()!).ToList();
        await Assert.That(System.Text.Encoding.UTF8.GetByteCount(body.GetRawText())).IsLessThanOrEqualTo(ConnectionClient.MaxLogsBody);
        await Assert.That(sent.Last()).StartsWith("0399 ");
        await Assert.That(sent.Count).IsLessThan(400);
        await Assert.That(sent.First()).StartsWith($"{400 - sent.Count:D4} ");
    }

    [Test]
    public async Task FittingKeepsTheBodyWithinItsLimitExactly()
    {
        var entries = Enumerable.Range(0, 300).Select(at => Entry(new string('é', 500 + at))).ToList();

        var fitted = LogService.Fit(new LogsAnswer(Ask, LogsOutcomes.Done, null, entries, []));

        await Assert.That(ConnectionClient.LogsBody(fitted).Length).IsLessThanOrEqualTo(ConnectionClient.MaxLogsBody);
        await Assert.That(ConnectionClient.LogsBody(fitted with { Entries = [entries[300 - fitted.Entries!.Count - 1], .. fitted.Entries] }).Length)
            .IsGreaterThan(ConnectionClient.MaxLogsBody);
    }

    // Scenario: An expired ask is dropped
    [Test]
    public async Task AnExpiredAskIsDroppedAndSaidSo()
    {
        this.platform.LogsRefusal = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        await this.StartAsync(new Reading());

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        await Waits.UntilAsync(() => this.logged.Warnings.Count > 0, "the answer dropped");
        await Assert.That(this.platform.LogsAnswers.Count).IsEqualTo(1);
        await Assert.That(this.logged.Warnings.Single()).Contains(Ask);
    }

    // Scenario: A transient failure is tried again
    [Test]
    public async Task ATransientFailureIsTriedAgainTwoSecondsLater()
    {
        var answered = 0;
        this.platform.LogsRefusal = () => Interlocked.Increment(ref answered) == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await this.StartAsync(new Reading());

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        await Waits.UntilAsync(() => this.time.Made(LogService.SendInterval) == 1, "the wait before sending again");
        await Assert.That(this.platform.LogsAnswers.Count).IsEqualTo(1);
        this.time.Advance(LogService.SendInterval);
        await Waits.UntilAsync(() => this.platform.LogsAnswers.Count == 2, "the answer sent again");
        await Waits.UntilAsync(() => this.service!.Answering.Count == 0, "the answer's end");
        await Assert.That(this.logged.Warnings).IsEmpty();
    }

    [Test]
    public async Task AnAnswerIsSentThreeTimesAtMost()
    {
        this.platform.LogsRefusal = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await this.StartAsync(new Reading());

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        for (var wait = 1; wait <= 2; wait++)
        {
            await Waits.UntilAsync(() => this.time.Made(LogService.SendInterval) == wait, $"wait {wait} before sending again");
            this.time.Advance(LogService.SendInterval);
        }

        await Waits.UntilAsync(() => this.logged.Warnings.Count == 1, "the answer dropped");
        await Assert.That(this.platform.LogsAnswers.Count).IsEqualTo(LogService.Sends);
    }

    [Test]
    public async Task TooLargeIsSentOnceMoreWithTheOldestHalfLeftOut()
    {
        this.platform.LogsRefusal = () => new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge);
        await this.StartAsync(new Reading { Answer = Logs(Entry("1"), Entry("2"), Entry("3"), Entry("4")) });

        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });

        await Waits.UntilAsync(() => this.logged.Warnings.Count == 1, "the answer dropped");
        var sent = this.platform.LogsAnswers.Select(answer => answer.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("text").GetString()!).ToList()).ToList();
        await Assert.That(sent.Count).IsEqualTo(2);
        await Assert.That(sent[1]).IsEquivalentTo(["3", "4"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // R4: one read a machine at a time, and different machines at once
    [Test]
    public async Task OneReadAMachineAtATimeAndOtherMachinesAtOnce()
    {
        var provider = new Holding();
        await this.StartAsync(provider);

        this.AskFor(
            new { id = Ask, scope = "machine", machine = Machine },
            new { id = "6e5d4c3b2a19484f7e8d6c5b4a392817", scope = "harness", harness = Harness, machine = Machine },
            new { id = "7f6e5d4c3b2a49384f7e8d6c5b4a3928", scope = "machine", machine = Other });

        await Waits.UntilAsync(() => provider.Entered.Count == 2, "a read of each machine");
        await Assert.That(provider.Entered.Select(entered => entered.Id).Order()).IsEquivalentTo([Other, Machine], TUnit.Assertions.Enums.CollectionOrdering.Any);

        provider.Release();
        await Waits.UntilAsync(() => this.platform.LogsAnswers.Count == 3, "every answer");
        await Assert.That(provider.Entered.Count(entered => entered.Id == Machine)).IsEqualTo(2);
        await Assert.That(provider.MostAtOnce[Machine]).IsEqualTo(1);
    }

    // R9: a stop cancels a read under way, which is never answered
    [Test]
    public async Task AStopCancelsAReadUnanswered()
    {
        var provider = new Holding();
        await this.StartAsync(provider);
        this.AskFor(new { id = Ask, scope = "machine", machine = Machine });
        await Waits.UntilAsync(() => provider.Entered.Count == 1, "the read");

        await this.service!.StopAsync(CancellationToken.None);

        await Assert.That(this.service.Answering).IsEmpty();
        await Assert.That(this.platform.LogsAnswers).IsEmpty();
    }

    private void Write(Action<Serilog.ILogger> write)
    {
        using var logger = RecentLog.Writing(new Serilog.LoggerConfiguration(), this.recentLogs).CreateLogger();
        write(logger);
    }

    // the duration the one Information line names, so that a line is compared whole
    private string Duration() =>
        System.Text.RegularExpressions.Regex.Match(this.logged.Information.Single(), @" in (\d+) ms").Groups[1].Value;

    private static MachineLogs Logs(params LogEntry[] entries) => MachineLogs.Done(entries, []);

    private static LogEntry Entry(string text, string? source = null) =>
        new(DateTimeOffset.Parse("2026-12-23T14:02:11Z", System.Globalization.CultureInfo.InvariantCulture), "error", source, "gateway", text, false);

    private void AskFor(params object[] asks)
    {
        this.platform.AskForLogs(asks);
        this.signal.Request();
    }

    private async Task<JsonElement> AnswerAsync()
    {
        await Waits.UntilAsync(() => !this.platform.LogsAnswers.IsEmpty, "the answer");
        return this.platform.LogsAnswers.Single();
    }

    private async Task StartAsync(IHarnessProvider provider, StepSecrets? secrets = null)
    {
        this.service = new LogService(
            this.client,
            provider,
            Microsoft.Extensions.Options.Options.Create(new ConnectionOptions { NodeId = NodeId, PlatformBaseUrl = "http://platform.test/" }),
            this.signal,
            this.held,
            this.time,
            this.logged,
            secrets,
            new RecentLog(this.recentLogs));
        await this.service.StartAsync(CancellationToken.None);
    }

    // A provider whose reads answer what it is told, recording each.
    private sealed class Reading : NoLogs, IMachineLogs
    {
        public MachineLogs Answer { get; init; } = MachineLogs.Done(
            [new LogEntry(DateTimeOffset.Parse("2026-12-23T14:02:11Z", System.Globalization.CultureInfo.InvariantCulture), "error", null, "gateway", "The store didn't open.", false)],
            ["sandbox"]);

        public ConcurrentQueue<(Machine Machine, string? Harness)> Reads { get; } = new();

        public Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
        {
            this.Reads.Enqueue((machine, harness));
            return Task.FromResult(this.Answer);
        }
    }

    // A provider whose reads wait until released, or until cancelled, counting how many run at once a machine.
    private sealed class Holding : NoLogs, IMachineLogs
    {
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<string, int> running = new();

        public ConcurrentQueue<Machine> Entered { get; } = new();

        public ConcurrentDictionary<string, int> MostAtOnce { get; } = new();

        public void Release() => this.released.TrySetResult();

        public async Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken)
        {
            var now = this.running.AddOrUpdate(machine.Id, 1, (_, count) => count + 1);
            this.MostAtOnce.AddOrUpdate(machine.Id, now, (_, most) => Math.Max(most, now));
            this.Entered.Enqueue(machine);
            try
            {
                await this.released.Task.WaitAsync(cancellationToken);
                return MachineLogs.Done([], []);
            }
            finally
            {
                this.running.AddOrUpdate(machine.Id, 0, (_, count) => count - 1);
            }
        }
    }

    // A fork's provider that hasn't added logs.
    private class NoLogs : IHarnessProvider
    {
        public string Kind => "fake";

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(FakePlatform.DefaultLocation);

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([]);

        public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PreflightCheck>>([]);
    }

    private sealed class Recorded : ILogger<LogService>
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> entries = new();

        public IReadOnlyList<string> All => [.. this.entries.Select(entry => entry.Message)];

        public IReadOnlyList<string> Information => [.. this.entries.Where(entry => entry.Level == LogLevel.Information).Select(entry => entry.Message)];

        public IReadOnlyList<string> Warnings => [.. this.entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message)];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            this.entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
