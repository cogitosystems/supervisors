using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Host.Tests.Work;

// An attempt's step sender (feature 0087 R10, ADR-0093) against a platform that answers as each test tells it: steps sent
// in order; a transport failure tried three times in all, two seconds apart, then given up; 413 sent once more halved;
// 404 stopping the attempt's sender; other refusals giving that step up; and, once the attempt ends, what is left sent for
// at most 30 seconds, then counted as lost.
public sealed class StepSenderTests
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private static readonly string Subject = Guid.NewGuid().ToString("N");

    private readonly WatchedTime clock = new(DateTimeOffset.Parse("2026-12-24T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly Platform platform = new();
    private readonly Logs logger = new();

    [Test]
    public async Task StepsAreSentInTheOrderTheyEnded()
    {
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("first");
        Record("second");
        Record("third");
        scope.Dispose();
        await sender;

        await Assert.That(this.platform.Sent.Select(step => step.GetProperty("number").GetInt32())).IsEquivalentTo([1, 2, 3], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.platform.Sent.Select(step => step.GetProperty("subject").GetString())).All().Satisfy(subject => subject.IsEqualTo(Subject));
        await Assert.That(this.logger.Warnings).IsEmpty();
        await Assert.That(this.logger.Lines).Contains("Debug: Step 1 of harness " + Subject + " at epoch 3: first done");
    }

    [Test]
    public async Task ATransportFailureIsTriedAgainThenGivenUpAndTheNextStepIsStillSent()
    {
        this.platform.Answer = number => number == 1 ? null : HttpStatusCode.NoContent;
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("unreachable");
        Record("reached");
        for (var tried = 1; tried < StepSender.Attempts; tried++)
        {
            await Waits.UntilAsync(() => this.platform.Tries(1) == tried && this.clock.Made(StepSender.RetryDelay) == tried, $"try {tried} of step 1, and its wait");
            this.clock.Advance(StepSender.RetryDelay);
        }

        scope.Dispose();
        await sender;

        await Assert.That(this.platform.Tries(1)).IsEqualTo(StepSender.Attempts);
        await Assert.That(this.platform.Tries(2)).IsEqualTo(1);
        await Assert.That(this.logger.Warnings.Single()).Contains("could not be reached in 3 tries");
    }

    [Test]
    public async Task TooLargeIsSentAgainWithTheLastHalfOfItsOutputAndCut()
    {
        this.platform.Answer = number => this.platform.Tries(number) == 1 ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.NoContent;
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("install", output: new string('a', 100) + new string('b', 100));
        scope.Dispose();
        await sender;

        var again = this.platform.Sent[1];
        await Assert.That(again.GetProperty("output").GetString()).IsEqualTo(new string('b', 100));
        await Assert.That(again.GetProperty("cut").GetBoolean()).IsTrue();
        await Assert.That(this.logger.Warnings).IsEmpty();
    }

    [Test]
    public async Task TooLargeTwiceIsGivenUp()
    {
        this.platform.Answer = _ => HttpStatusCode.RequestEntityTooLarge;
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("install", output: "long");
        scope.Dispose();
        await sender;

        await Assert.That(this.platform.Tries(1)).IsEqualTo(2);
        await Assert.That(this.logger.Warnings.Single()).Contains("too large");
    }

    // an older platform answers 404 for the route: one request for the attempt, and none after it
    [Test]
    public async Task AnOlderPlatformStopsAnAttemptsStepsAfterOne()
    {
        this.platform.Answer = _ => HttpStatusCode.NotFound;
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("status");
        Record("install");
        Record("start");
        scope.Dispose();
        await sender;

        await Assert.That(this.platform.Sent.Count).IsEqualTo(1);
        await Assert.That(this.logger.Warnings).IsEmpty();
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith("Debug: The platform knows no attempt", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments(HttpStatusCode.BadRequest)]
    [Arguments(HttpStatusCode.Unauthorized)]
    [Arguments(HttpStatusCode.Forbidden)]
    [Arguments(HttpStatusCode.Conflict)]
    public async Task ARefusalGivesUpThatStepAndTheNextIsSent(HttpStatusCode refusal)
    {
        this.platform.Answer = number => number == 1 ? refusal : HttpStatusCode.NoContent;
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("refused");
        Record("taken");
        scope.Dispose();
        await sender;

        await Assert.That(this.platform.Sent.Select(step => step.GetProperty("number").GetInt32())).IsEquivalentTo([1, 2], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.logger.Warnings.Single()).Contains("refused it");
    }

    // the ending report isn't held for the queue: what is left is sent after it, for at most 30 seconds, then counted lost
    [Test]
    public async Task StepsStillQueuedWhenTheAttemptEndsAreSentForThirtySecondsThenCounted()
    {
        this.platform.Holding = true;
        using var scope = this.Open();
        var sender = this.Send(scope);

        Record("held");
        Record("queued");
        await Waits.UntilAsync(() => this.platform.Held == 1, "the first step held open");
        scope.Dispose();
        await Waits.UntilAsync(() => this.clock.Made(StepSender.DrainLimit) == 1, "the drain's limit");
        this.clock.Advance(StepSender.DrainLimit);
        await sender;

        await Assert.That(this.logger.Warnings.Single()).IsEqualTo(
            $"Warning: 2 steps of harness {Subject} at epoch 3 were not sent: they were still queued 30 seconds after the attempt ended.");
    }

    [Test]
    public async Task StepsLeftWhenTheSupervisorStopsAreCounted()
    {
        this.platform.Holding = true;
        using var stopping = new CancellationTokenSource();
        using var scope = this.Open();
        var sender = StepSender.RunAsync(this.platform.Client(), NodeId, scope, this.logger, this.clock, stopping.Token);

        Record("held");
        await Waits.UntilAsync(() => this.platform.Held == 1, "the step held open");
        await stopping.CancelAsync();
        await sender;

        await Assert.That(this.logger.Warnings.Single()).IsEqualTo($"Warning: 1 steps of harness {Subject} at epoch 3 were not sent: the supervisor is stopping.");
    }

    [Test]
    public async Task AFullQueueIsLoggedWithItsCount()
    {
        this.platform.Answer = _ => HttpStatusCode.NotFound;
        using var scope = this.Open();
        for (var index = 0; index < StepScope.Capacity + 1; index++)
        {
            Record($"step {index}");
        }

        scope.Dispose();
        await this.Send(scope);

        await Assert.That(this.logger.Warnings.Single()).IsEqualTo(
            $"Warning: 1 steps of harness {Subject} at epoch 3 were dropped: {StepScope.Capacity} were already waiting to be sent.");
    }

    private static void Record(string name, string? output = null) =>
        Steps.Record(new StepEntry(Steps.Program, name, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, Steps.Done, 0, output, false));

    private StepScope Open() => StepScope.Open(StepScope.HarnessWork, Subject, 3, [], this.clock);

    private Task Send(StepScope scope) => StepSender.RunAsync(this.platform.Client(), NodeId, scope, this.logger, this.clock, CancellationToken.None);

    // A platform whose answer to each step is the test's: by the step's number; null for a transport failure; or held open
    // until the request is cancelled.
    private sealed class Platform : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<int, int> tries = new();
        private readonly List<JsonElement> sent = [];
        private int held;

        public Func<int, HttpStatusCode?> Answer { get; set; } = _ => HttpStatusCode.NoContent;

        public bool Holding { get; set; }

        public int Held => Volatile.Read(ref this.held);

        public List<JsonElement> Sent
        {
            get
            {
                lock (this.sent)
                {
                    return [.. this.sent];
                }
            }
        }

        public int Tries(int number) => this.tries.GetValueOrDefault(number);

        public ConnectionClient Client() =>
            new(new HttpClient(this) { BaseAddress = new Uri("http://platform.test/") }, Connector.Supervisor);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(Encoding.UTF8.GetString(await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            var step = body.RootElement.Clone();
            var number = step.GetProperty("number").GetInt32();
            this.tries.AddOrUpdate(number, 1, (_, count) => count + 1);
            lock (this.sent)
            {
                this.sent.Add(step);
            }

            if (this.Holding)
            {
                Interlocked.Increment(ref this.held);
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return this.Answer(number) is { } status
                ? new HttpResponseMessage(status)
                : throw new HttpRequestException("The platform is not there.");
        }
    }

    private sealed class Logs : ILogger
    {
        private readonly ConcurrentQueue<string> lines = new();

        public IReadOnlyList<string> Lines => [.. this.lines];

        public IReadOnlyList<string> Warnings => [.. this.lines.Where(line => line.StartsWith("Warning:", StringComparison.Ordinal))];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            this.lines.Enqueue($"{logLevel}: {formatter(state, exception)}");
    }
}
