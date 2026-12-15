using System.Net;
using System.Text.Json;
using Cogito.Supervisor.Tests.Sdk;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>Reactive enrollment and heartbeat behaviour of <see cref="HeartbeatService"/>.</summary>
public sealed class HeartbeatServiceTests
{
    private const string NodeId = "node-9";

    private static readonly Connector Descriptor = Connector.Gateway;

    private static ConnectionOptions Options() => new()
    {
        PlatformBaseUrl = "http://node.test/",
        NodeId = NodeId,
        EnrollmentToken = "enrol-token",
        HeartbeatInterval = TimeSpan.FromSeconds(30),
    };

    private static HeartbeatService Service(
        ConnectionClient client, IdentityKey identity, ConnectionOptions options, TimeProvider clock) =>
        new(client, identity, Microsoft.Extensions.Options.Options.Create(options),
            clock, NullLogger<HeartbeatService>.Instance);

    private static ConnectionClient ClientOver(RecordingHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://node.test/") }, Descriptor);

    [Test]
    public async Task When_the_platform_accepts_heartbeats_the_node_does_not_enroll()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(r =>
            r.RequestUri!.AbsolutePath.EndsWith("/enroll", StringComparison.Ordinal)
                ? HttpStatusCode.InternalServerError // would fail loudly if wrongly called
                : HttpStatusCode.NoContent);
        var options = Options();
        var clock = new WatchedClock();
        var service = Service(ClientOver(handler), identity, options, clock);

        await service.StartAsync(CancellationToken.None);
        await handler.HeartbeatSeen.WaitAsync(Eventually.Deadline);

        // The handler signals on receipt, but presence — the thing that makes a graceful stop send
        // goodbye — is only established once the service has read the response. Its wait for the next
        // beat proves the first was processed, rather than racing StopAsync against it.
        await Until(() => clock.Timers >= 1, "the service waiting for its next beat");

        await service.StopAsync(CancellationToken.None);

        var paths = handler.Requests.Select(r => r.Path).ToArray();
        await Assert.That(paths.Any(p => p.EndsWith("/enroll", StringComparison.Ordinal))).IsFalse();
        await Assert.That(paths.Any(p => p.EndsWith("/heartbeat", StringComparison.Ordinal))).IsTrue();
        await Assert.That(paths.Any(p => p.EndsWith("/goodbye", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task When_the_platform_reports_not_enrolled_the_node_enrolls_then_heartbeats()
    {
        using var identity = IdentityKey.Create();

        // The record is not enrolled until the node enrolls: heartbeats 409 until then, 204 after.
        var enrolled = false;
        var handler = new RecordingHandler(r =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path.EndsWith("/enroll", StringComparison.Ordinal))
            {
                enrolled = true;
                return HttpStatusCode.OK;
            }

            if (path.EndsWith("/heartbeat", StringComparison.Ordinal))
            {
                return enrolled ? HttpStatusCode.NoContent : HttpStatusCode.Conflict;
            }

            return HttpStatusCode.NoContent; // goodbye
        });
        var service = Service(ClientOver(handler), identity, Options(), new FakeTimeProvider());

        await service.StartAsync(CancellationToken.None);
        await handler.EnrollSeen.WaitAsync(Eventually.Deadline);
        await Until(() => handler.HeartbeatCount >= 2, "a heartbeat after enrolling"); // 409 then accepted
        await service.StopAsync(CancellationToken.None);

        var requests = handler.Requests.ToArray();
        var enrollIndex = Array.FindIndex(requests, r => r.Path.EndsWith("/enroll", StringComparison.Ordinal));
        await Assert.That(enrollIndex).IsGreaterThanOrEqualTo(0);

        // A rejected heartbeat preceded enrollment; an accepted one followed it.
        await Assert.That(requests.Take(enrollIndex).Any(r => r.Path.EndsWith("/heartbeat", StringComparison.Ordinal))).IsTrue();
        await Assert.That(requests.Skip(enrollIndex + 1).Any(r => r.Path.EndsWith("/heartbeat", StringComparison.Ordinal))).IsTrue();

        var payload = JsonSerializer.Deserialize(requests[enrollIndex].Body, ConnectionJsonContext.Default.EnrollRequest);
        await Assert.That(payload!.PublicKey).IsEqualTo(identity.PublicKeySpki);
        await Assert.That(payload.EnrollmentToken).IsEqualTo("enrol-token");
    }

    // A node reports its host on the first beat after it starts and after a beat that failed, and not otherwise (ADR-0302).
    [Test]
    public async Task TheHostIsReportedOnConnectingAndAfterAFailedBeatOnly()
    {
        using var identity = IdentityKey.Create();
        var failNext = 0;
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/heartbeat", StringComparison.Ordinal) && Interlocked.Exchange(ref failNext, 0) == 1
                ? HttpStatusCode.ServiceUnavailable
                : HttpStatusCode.NoContent);
        var options = Options();
        var clock = new WatchedClock();
        var service = Service(ClientOver(handler), identity, options, clock);

        await service.StartAsync(CancellationToken.None);
        await clock.AdvanceWhenWaitingAsync(1, options.HeartbeatInterval);
        await Until(() => handler.HeartbeatCount >= 2, "the second beat");

        // the third beat fails; the one after it reports the host again, and the one after that does not
        Volatile.Write(ref failNext, 1);
        await clock.AdvanceWhenWaitingAsync(2, options.HeartbeatInterval);
        await Until(() => handler.HeartbeatCount >= 3, "the third beat");
        await clock.AdvanceWhenWaitingAsync(3, options.MaxBackoff);
        await Until(() => handler.HeartbeatCount >= 4, "the beat after the one that failed");
        await clock.AdvanceWhenWaitingAsync(4, options.HeartbeatInterval);
        await Until(() => handler.HeartbeatCount >= 5, "the fifth beat");
        await service.StopAsync(CancellationToken.None);

        var beats = handler.Requests
            .Where(request => request.Path.EndsWith("/heartbeat", StringComparison.Ordinal))
            .Select(request => JsonSerializer.Deserialize(request.Body, ConnectionJsonContext.Default.SignedBeat)!)
            .Take(5)
            .Select(beat => beat.Os is not null)
            .ToArray();

        await Assert.That(beats).IsEquivalentTo([true, false, false, true, false], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // ADR-0499: a gateway run from a release reports the release's version in place of its program's
    [Test]
    public async Task AReportedVersionStandsForTheProgramsOwn()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var options = Options();
        options.ReportedVersion = "1.0.0";
        var service = Service(ClientOver(handler), identity, options, new WatchedClock());

        await service.StartAsync(CancellationToken.None);
        await Until(() => handler.HeartbeatCount >= 1, "the first beat");
        await service.StopAsync(CancellationToken.None);

        var beat = handler.Requests
            .Where(request => request.Path.EndsWith("/heartbeat", StringComparison.Ordinal))
            .Select(request => JsonSerializer.Deserialize(request.Body, ConnectionJsonContext.Default.SignedBeat)!)
            .First();
        await Assert.That(beat.Version).IsEqualTo("1.0.0");
        await Assert.That(beat.Os).IsEqualTo(HostReport.Current.Os);
        await Assert.That(beat.Build).IsEqualTo(HostReport.Current.Build);
    }

    // Feature 0024, ADR-0038: the beat that carries the host carries the store key's source and what protects the store,
    // from the connector, and each is left out when it is unknown
    [Test]
    [Arguments("systemd", "hardware")]
    [Arguments("systemd", null)]
    [Arguments(null, "vault")]
    public async Task TheHostCarriesTheKeySourceAndWhatProtectsTheStore(string? source, string? protection)
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        var connector = Descriptor with { Host = HostReport.Current with { KeySource = source, KeyProtection = protection } };
        var client = new ConnectionClient(new HttpClient(handler) { BaseAddress = new Uri("http://node.test/") }, connector);
        var service = Service(client, identity, Options(), new WatchedClock());

        await service.StartAsync(CancellationToken.None);
        await Until(() => handler.HeartbeatCount >= 1, "the first beat");
        await service.StopAsync(CancellationToken.None);

        var body = handler.Requests.First(request => request.Path.EndsWith("/heartbeat", StringComparison.Ordinal)).Body;
        var beat = JsonSerializer.Deserialize(body, ConnectionJsonContext.Default.SignedBeat)!;
        await Assert.That(beat.Os).IsEqualTo(HostReport.Current.Os);
        await Assert.That(beat.KeySource).IsEqualTo(source);
        await Assert.That(beat.KeyProtection).IsEqualTo(protection);
        await Assert.That(body.Contains("key_source", StringComparison.Ordinal)).IsEqualTo(source is not null);
        await Assert.That(body.Contains("key_protection", StringComparison.Ordinal)).IsEqualTo(protection is not null);
    }

    // Feature 0079 R2, ADR-0090: the beat that carries the host carries where it is deployed, its keys as written, and
    // leaves it out when there is none
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheHostCarriesWhereItIsDeployed(bool deployed)
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => HttpStatusCode.NoContent);
        IReadOnlyDictionary<string, string>? deployment = deployed
            ? new Dictionary<string, string> { ["stack"] = "prod-supervisor", ["settings_parameter"] = "/cogito/settings" }
            : null;
        var connector = Descriptor with { Host = HostReport.Current with { Deployment = deployment } };
        var client = new ConnectionClient(new HttpClient(handler) { BaseAddress = new Uri("http://node.test/") }, connector);
        var service = Service(client, identity, Options(), new WatchedClock());

        await service.StartAsync(CancellationToken.None);
        await Until(() => handler.HeartbeatCount >= 1, "the first beat");
        await service.StopAsync(CancellationToken.None);

        var body = handler.Requests.First(request => request.Path.EndsWith("/heartbeat", StringComparison.Ordinal)).Body;
        if (deployed)
        {
            await Assert.That(body).Contains("\"deployment\":{\"stack\":\"prod-supervisor\",\"settings_parameter\":\"/cogito/settings\"}");
        }
        else
        {
            await Assert.That(body).DoesNotContain("deployment");
        }
    }

    // A disabled supervisor (or a revoked harness) is refused its heartbeat: it stops, rather than keep asking (ADR-0255).
    [Test]
    public async Task AForbiddenHeartbeatStopsTheHostWithTheDisabledExitCode()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled"));
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var clock = new FakeTimeProvider();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(Options()), clock, NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add);

        await service.StartAsync(CancellationToken.None);
        await lifetime.Stopped.WaitAsync(Eventually.Deadline);

        // it has stopped beating: no time that passes brings another, and stopping sends no goodbye
        clock.Advance(TimeSpan.FromMinutes(10));
        await service.StopAsync(CancellationToken.None);

        await Assert.That(exitCodes).IsEquivalentTo([3]);
        await Assert.That(handler.Requests.Select(request => request.Path)).IsEquivalentTo([$"/harnesses/{NodeId}/heartbeat"]);
    }

    // A harness given a new key refuses the machine that held the old one, which stops for good (ADR-0260).
    [Test]
    public async Task AReplacedHeartbeatStopsTheHostWithTheReplacedExitCode()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, ConnectionClient.ReplacedProblemType));
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var clock = new FakeTimeProvider();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(Options()), clock, NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add);

        await service.StartAsync(CancellationToken.None);
        await lifetime.Stopped.WaitAsync(Eventually.Deadline);

        // it neither enrolls with its old token, nor beats again, nor says goodbye
        clock.Advance(TimeSpan.FromMinutes(10));
        await service.StopAsync(CancellationToken.None);

        await Assert.That(exitCodes).IsEquivalentTo([5]);
        await Assert.That(handler.Requests.Select(request => request.Path)).IsEquivalentTo([$"/harnesses/{NodeId}/heartbeat"]);
    }

    [Test]
    public async Task AForbiddenEnrollmentStopsTheHostWithTheDisabledExitCode()
    {
        var (lifetime, exitCodes, handler) = await RefusedEnrollmentAsync(RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled"));

        await Assert.That(lifetime.Stopped.IsCompleted).IsTrue();
        await Assert.That(exitCodes).IsEquivalentTo([3]);
        await Assert.That(handler.Requests.Count(request => request.Path.EndsWith("/enroll", StringComparison.Ordinal))).IsEqualTo(1);
    }

    // Feature 0048, F9: refused for the plan limit at enrolment, it stops as a disabled one does
    [Test]
    public async Task AnEnrollmentRefusedForThePlanLimitStopsTheHostWithTheDisabledExitCode()
    {
        var (lifetime, exitCodes, handler) = await RefusedEnrollmentAsync(RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:plan-limit"));

        await Assert.That(lifetime.Stopped.IsCompleted).IsTrue();
        await Assert.That(exitCodes).IsEquivalentTo([3]);
        await Assert.That(handler.Requests.Count(request => request.Path.EndsWith("/enroll", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task AnEnrollmentOfAnotherKindStopsTheHostWithTheWrongKindExitCode()
    {
        var (lifetime, exitCodes, _) = await RefusedEnrollmentAsync(RecordingHandler.Problem(HttpStatusCode.Conflict, ConnectionClient.KindProblemType));

        await Assert.That(lifetime.Stopped.IsCompleted).IsTrue();
        await Assert.That(exitCodes).IsEquivalentTo([4]);
    }

    // Every refusal names its reason, and the node exits 3 when it can be undone and 5 when it cannot (ADR-0334); a
    // problem type this client does not know is read as disabled, as every 403 was before the reasons were named.
    [Test]
    [Arguments("urn:cogito2:supervisor:disabled", 3)]
    [Arguments("urn:cogito2:supervisor:tenant-disabled", 3)]
    [Arguments("urn:cogito2:harness:account-removed", 3)]
    [Arguments("urn:cogito2:supervisor:account-suspended", 3)]
    [Arguments("urn:cogito2:supervisor:deleted", 5)]
    [Arguments("urn:cogito2:harness:replaced", 5)]
    [Arguments("urn:cogito2:supervisor:kind-not-offered", 3)]
    [Arguments("urn:cogito2:supervisor:not-official", 3)]
    [Arguments("urn:cogito2:supervisor:something-new", 3)]
    [Arguments("about:blank", 3)]
    public async Task ARefusedHeartbeatExitsWithItsReasonsCode(string problemType, int exitCode)
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, problemType));
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(Options()), new FakeTimeProvider(), NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add);

        await service.StartAsync(CancellationToken.None);
        await lifetime.Stopped.WaitAsync(Eventually.Deadline);
        await service.StopAsync(CancellationToken.None);

        await Assert.That(exitCodes).IsEquivalentTo([exitCode]);
    }

    // A 403 with no problem at all, as a platform answers that knows no reasons, is disabled.
    [Test]
    public async Task AForbiddenHeartbeatWithNoProblemIsDisabled()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => HttpStatusCode.Forbidden);
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var refusals = new RefusalState();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(Options()), new FakeTimeProvider(), NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add, refusals);

        await service.StartAsync(CancellationToken.None);
        await lifetime.Stopped.WaitAsync(Eventually.Deadline);
        await service.StopAsync(CancellationToken.None);

        await Assert.That(exitCodes).IsEquivalentTo([ExitCodes.Disabled]);
        await Assert.That(refusals.Current).IsEqualTo(Refusal.Disabled);
    }

    // A node run unattended waits on a refusal it can be let back in from (ADR-0333): it stays up, does no work, asks
    // again after its refusal retry, and carries on by itself once it is accepted.
    [Test]
    public async Task UnderWaitARefusedNodeStaysUpAsksAgainAndCarriesOn()
    {
        using var identity = IdentityKey.Create();
        var refused = 1;
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/heartbeat", StringComparison.Ordinal) && Volatile.Read(ref refused) == 1
                ? RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:tenant-disabled")
                : new HttpResponseMessage(HttpStatusCode.NoContent));
        var options = Options();
        options.OnRefusal = OnRefusal.Wait;
        options.RefusedRetry = TimeSpan.FromHours(1);
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var refusals = new RefusalState();
        var clock = new WatchedClock();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(options), clock, NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add, refusals);

        await service.StartAsync(CancellationToken.None);
        await Until(() => refusals.Current is not null, "the refusal");
        var waiting = refusals.WaitUntilAcceptedAsync(CancellationToken.None);

        // nothing more is asked before the retry, however many heartbeat intervals pass: the only way to ask again is
        // its wait ending, which Advance would run before it returns
        await clock.AdvanceWhenWaitingAsync(1, TimeSpan.FromMinutes(59));
        await Assert.That(handler.HeartbeatCount).IsEqualTo(1);
        await Assert.That(waiting.IsCompleted).IsFalse();

        // let back in: the next ask is accepted, and what waited on it goes on
        Volatile.Write(ref refused, 0);
        clock.Advance(TimeSpan.FromMinutes(1));
        await waiting.WaitAsync(Eventually.Deadline);
        await service.StopAsync(CancellationToken.None);

        await Assert.That(refusals.Current).IsNull();
        await Assert.That(handler.HeartbeatCount).IsEqualTo(2);
        await Assert.That(lifetime.Stopped.IsCompleted).IsFalse();
        await Assert.That(exitCodes).IsEmpty();
    }

    // A node waiting on a refusal for good asks the platform no more (ADR-0334).
    [Test]
    public async Task UnderWaitANodeRefusedForGoodAsksNoMore()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => RecordingHandler.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:deleted"));
        var options = Options();
        options.OnRefusal = OnRefusal.Wait;
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var refusals = new RefusalState();
        var clock = new WatchedClock();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(options), clock, NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add, refusals);

        await service.StartAsync(CancellationToken.None);
        await Until(() => refusals.Current is not null, "the refusal");
        for (var day = 1; day <= 3; day++)
        {
            await clock.AdvanceWhenWaitingAsync(day, TimeSpan.FromDays(1));
        }

        // its fourth daily wait comes after the third day's reminder, which is when it would have asked
        await Until(() => clock.Timers >= 4, "the fourth day's wait");
        await service.StopAsync(CancellationToken.None);

        await Assert.That(refusals.Current).IsEqualTo(Refusal.Deleted);
        await Assert.That(handler.Requests.Select(request => request.Path)).IsEquivalentTo([$"/harnesses/{NodeId}/heartbeat"]);
        await Assert.That(exitCodes).IsEmpty();
    }

    // A platform that cannot be reached is never a refusal: the node backs off and asks again, and does not stop.
    [Test]
    public async Task AnUnreachablePlatformIsNotARefusal()
    {
        using var identity = IdentityKey.Create();
        Func<HttpRequestMessage, HttpResponseMessage> unreachable = _ => throw new HttpRequestException("no route to the platform");
        var handler = new RecordingHandler(unreachable);
        var options = Options();
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var refusals = new RefusalState();
        var clock = new WatchedClock();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(options), clock, NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add, refusals);

        await service.StartAsync(CancellationToken.None);
        for (var beats = 2; beats <= 3; beats++)
        {
            await clock.AdvanceWhenWaitingAsync(beats - 1, options.MaxBackoff);
            await Until(() => handler.HeartbeatCount >= beats, $"beat {beats}");
        }
        await service.StopAsync(CancellationToken.None);

        await Assert.That(lifetime.Stopped.IsCompleted).IsFalse();
        await Assert.That(exitCodes).IsEmpty();
        await Assert.That(refusals.Current).IsNull();
    }

    // An id the platform does not know (deleted over a day ago, ADR-0335) backs off, doubling, past the ordinary ceiling
    // to UnknownMaxBackoff.
    [Test]
    public async Task AnUnknownNodeBacksOffToItsOwnLongerCeiling()
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(_ => HttpStatusCode.NotFound);
        var options = Options();
        options.InitialBackoff = TimeSpan.FromSeconds(1);
        options.MaxBackoff = TimeSpan.FromSeconds(2);
        options.UnknownMaxBackoff = TimeSpan.FromSeconds(8);
        var clock = new WatchedClock();
        var service = Service(ClientOver(handler), identity, options, clock);

        await service.StartAsync(CancellationToken.None);

        // beats come 1, 2 and 4 seconds apart, then 8
        foreach (var (wait, beats) in new[] { (1, 2), (2, 3), (4, 4) })
        {
            await clock.AdvanceWhenWaitingAsync(beats - 1, TimeSpan.FromSeconds(wait));
            await Until(() => handler.HeartbeatCount >= beats, $"beat {beats}");
        }

        // past the ordinary two seconds and short of eight, nothing: a wait that ended would have run within Advance
        await clock.AdvanceWhenWaitingAsync(4, TimeSpan.FromSeconds(7));
        await Assert.That(handler.HeartbeatCount).IsEqualTo(4);

        clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => handler.HeartbeatCount >= 5, "beat 5");
        await service.StopAsync(CancellationToken.None);
    }

    /// <summary>A node whose heartbeat says it is not enrolled, and whose enrollment is then answered <paramref name="refusal"/>.</summary>
    // ADR-0339: another supervisor holds the environment's machine; the node stops with 4, and its host prints the
    // platform's own words, which say what to do.
    [Test]
    public async Task AnEnrollmentRefusedForItsMachineStopsWithFourKeepingThePlatformsDetail()
    {
        var refusals = new RefusalState();
        var (lifetime, exitCodes, _) = await RefusedEnrollmentAsync(
            RecordingHandler.Problem(HttpStatusCode.Conflict, ConnectionClient.MachineTakenProblemType, "Environment 'local' is a local environment, which is one machine."),
            refusals);

        await Assert.That(lifetime.Stopped.IsCompleted).IsTrue();
        await Assert.That(exitCodes).IsEquivalentTo([ExitCodes.WrongKind]);
        await Assert.That(refusals.WrongKind).IsEqualTo("Environment 'local' is a local environment, which is one machine.");
        await Assert.That(refusals.Current).IsNull();
    }

    private static async Task<(RecordingLifetime Lifetime, List<int> ExitCodes, RecordingHandler Handler)> RefusedEnrollmentAsync(HttpResponseMessage refusal, RefusalState? refusals = null)
    {
        using var identity = IdentityKey.Create();
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/enroll", StringComparison.Ordinal) ? refusal : new HttpResponseMessage(HttpStatusCode.Conflict));
        var lifetime = new RecordingLifetime();
        var exitCodes = new List<int>();
        var service = new HeartbeatService(
            ClientOver(handler), identity, Microsoft.Extensions.Options.Options.Create(Options()), new FakeTimeProvider(), NullLogger<HeartbeatService>.Instance, lifetime, exitCodes.Add, refusals);

        await service.StartAsync(CancellationToken.None);
        await lifetime.Stopped.WaitAsync(Eventually.Deadline);
        await service.StopAsync(CancellationToken.None);

        return (lifetime, exitCodes, handler);
    }

    private sealed class RecordingLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Stopped => this.stopped.Task;

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => this.stopped.TrySetResult();
    }

    private static Task Until(Func<bool> condition, string what) =>
        Eventually.Until(() => Task.FromResult(condition()), what);
}
