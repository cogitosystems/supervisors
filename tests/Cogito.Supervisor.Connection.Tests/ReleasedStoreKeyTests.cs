using System.Net;
using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Tests.Sdk;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// The key source <c>cogito2</c> (ADR-0271, ADR-0276), against a platform that enrols, verifies and releases as the
/// real one does: the identity and connection live beside the store, a connection key makes a new identity, the key is
/// released at every start, and a refusal stops the node with the beat's exit codes.
/// </summary>
public sealed class ReleasedStoreKeyTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-released-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlatform platform = new();
    private readonly RecordingLogger logger = new();

    public ReleasedStoreKeyTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    private static ConnectionKey Key(string token = "the-token") => new(new Uri("http://platform.test/"), NodeId, token);

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.folder, recursive: true);
            if (Directory.Exists(this.Credentials))
            {
                Directory.Delete(this.Credentials, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Test]
    public async Task AConnectionKeyMakesAnIdentityEnrolsItAndIsReleasedTheKey()
    {
        using var source = this.Source(Key());

        var key = source.Read(this.folder);

        await Assert.That(key).IsEquivalentTo(this.platform.StoreKey);
        await Assert.That(this.platform.Enrolled).IsEqualTo(source.Identity!.PublicKeySpki);
        await Assert.That(source.Connection).IsEqualTo(Key());
        await Assert.That(this.platform.Paths).IsEquivalentTo(
            new[] { $"/harnesses/{NodeId}/storekey", $"/harnesses/{NodeId}/enroll", $"/harnesses/{NodeId}/storekey" });

        // the identity and the connection are beside the store, where the next start finds them
        var saved = IdentityFile.Read(this.folder)!.Value;
        await Assert.That(saved.Connection).IsEqualTo(Key());
        await Assert.That(saved.Identity.PublicKeySpki).IsEqualTo(source.Identity.PublicKeySpki);
        await Assert.That(source.Description).Contains("cogito2");
    }

    // Feature 0024, ADR-0038: a key released at every start is protected by the platform
    [Test]
    public async Task ItIsProtectedByThePlatform()
    {
        using var source = this.Source(Key());

        await Assert.That(((IStoreKeySource)source).Protection).IsEqualTo(KeyProtection.Platform);
    }

    [Test]
    public async Task ItWarnsThatTheIdentityIsProtectedOnlyByFilePermissions()
    {
        using var source = this.Source(Key());

        source.Read(this.folder);

        await Assert.That(this.logger.Warnings.Any(warning => warning.Contains("identity.json", StringComparison.Ordinal) && warning.Contains("permissions", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.logger.Messages.Any(message => message.Contains(Convert.ToBase64String(this.platform.StoreKey), StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task TheNextStartNeedsNoKeyAndDoesNotEnrolAgain()
    {
        string identity;
        using (var first = this.Source(Key()))
        {
            first.Read(this.folder);
            identity = first.Identity!.PublicKeySpki;
        }

        using var second = this.Source(null);
        var key = second.Read(this.folder);

        await Assert.That(key).IsEquivalentTo(this.platform.StoreKey);
        await Assert.That(second.Identity!.PublicKeySpki).IsEqualTo(identity);
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
    }

    // The same key given again, as a service's command line gives it on every start, is not new.
    [Test]
    public async Task TheSameKeyGivenAgainKeepsTheIdentity()
    {
        string identity;
        using (var first = this.Source(Key()))
        {
            first.Read(this.folder);
            identity = first.Identity!.PublicKeySpki;
        }

        using var second = this.Source(Key());
        second.Read(this.folder);

        await Assert.That(second.Identity!.PublicKeySpki).IsEqualTo(identity);
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
    }

    // Feature 0030: the installer is handed the new identity to seal, and identity.json is never written.
    [Test]
    public async Task ANewIdentityIsHandedToSaveInsteadOfWritten()
    {
        (ConnectionKey Connection, IdentityKey Identity)? saved = null;
        using var source = new ReleasedStoreKey(
            Connector.Gateway, Key(), () => null, this.logger, () => this.platform, save: (connection, identity) => saved = (connection, identity));

        source.Read(this.folder);

        await Assert.That(saved!.Value.Connection).IsEqualTo(Key());
        await Assert.That(saved.Value.Identity.PublicKeySpki).IsEqualTo(this.platform.Enrolled);
        await Assert.That(File.Exists(IdentityFile.PathIn(this.folder))).IsFalse();
        await Assert.That(this.logger.Warnings.Any(warning => warning.Contains("identity.json", StringComparison.Ordinal))).IsFalse();
    }

    // Feature 0030, Scenario: The service reads its sealed identity, is released its key, and says which it read
    [Test]
    public async Task ASealedIdentityIsReadFromTheCredential()
    {
        var identity = this.Seal();

        using var source = this.Source(null, credentials: this.Credentials);
        var key = source.Read(this.folder);

        await Assert.That(key).IsEquivalentTo(this.platform.StoreKey);
        await Assert.That(source.Identity!.PublicKeySpki).IsEqualTo(identity);
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
        await Assert.That(this.logger.Messages).Contains(message => message.Contains("sealed credential", StringComparison.Ordinal));
        await Assert.That(this.logger.Warnings.Any(warning => warning.Contains("identity.json", StringComparison.Ordinal))).IsFalse();
        await Assert.That(File.Exists(IdentityFile.PathIn(this.folder))).IsFalse();
    }

    // Feature 0030, Scenario: A new connection key at start is refused, before the platform is called (exit 2)
    [Test]
    public async Task ANewKeyGivenAtStartIsRefusedWhileTheIdentityIsSealed()
    {
        this.Seal();
        var asked = this.platform.Paths.Count;

        using var source = this.Source(Key("another-token"), credentials: this.Credentials);
        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(refusal).IsNotTypeOf<RefusedStoreKeyException>();
        await Assert.That(refusal.Message).IsEqualTo(
            "This supervisor's identity is sealed to this machine, and a new connection key can't be taken at start: reinstall it with the new key ('sudo ./supervisor.sh uninstall', then install).");
        await Assert.That(this.platform.Paths.Count).IsEqualTo(asked);
        await Assert.That(File.Exists(IdentityFile.PathIn(this.folder))).IsFalse();
    }

    // Feature 0030, Scenario: The same connection key at start: it starts as without it
    [Test]
    public async Task TheSealedConnectionGivenAtStartStartsAsWithoutIt()
    {
        var identity = this.Seal();

        using var source = this.Source(Key(), credentials: this.Credentials);

        await Assert.That(source.Read(this.folder)).IsEquivalentTo(this.platform.StoreKey);
        await Assert.That(source.Identity!.PublicKeySpki).IsEqualTo(identity);
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
    }

    // Feature 0030, Scenario: An installed weak host from before: identity.json, and the warning about its plaintext
    [Test]
    public async Task WithNoCredentialIdentityJsonIsReadAndWarnedAbout()
    {
        string identity;
        using (var first = this.Source(Key()))
        {
            first.Read(this.folder);
            identity = first.Identity!.PublicKeySpki;
        }

        using var source = this.Source(null, credentials: this.Credentials);
        source.Read(this.folder);

        await Assert.That(source.Identity!.PublicKeySpki).IsEqualTo(identity);
        await Assert.That(this.logger.Warnings.Any(warning => warning.Contains("identity.json", StringComparison.Ordinal) && warning.Contains("permissions", StringComparison.Ordinal))).IsTrue();
    }

    // A new connection key is a new identity (ADR-0260), which replaces the saved one once the platform has taken it.
    [Test]
    public async Task ANewKeyMakesANewIdentityWhichReplacesTheSavedOne()
    {
        string identity;
        using (var first = this.Source(Key()))
        {
            first.Read(this.folder);
            identity = first.Identity!.PublicKeySpki;
        }

        // the platform gives the harness a new key: its token changes and the identity it had is retired
        this.platform.IssueKey("the-next-token");

        using var second = this.Source(Key("the-next-token"));
        var release = this.platform.Releases;
        second.Read(this.folder);

        await Assert.That(second.Identity!.PublicKeySpki).IsNotEqualTo(identity);
        await Assert.That(this.platform.Enrolled).IsEqualTo(second.Identity.PublicKeySpki);
        await Assert.That(IdentityFile.Read(this.folder)!.Value.Connection).IsEqualTo(Key("the-next-token"));
        await Assert.That(this.platform.Releases).IsGreaterThan(release);
    }

    [Test]
    public async Task AKeyThePlatformRefusesLeavesTheSavedIdentityAsItWas()
    {
        using (var first = this.Source(Key()))
        {
            first.Read(this.folder);
        }

        var before = File.ReadAllText(IdentityFile.PathIn(this.folder));

        using var second = this.Source(Key("a-token-the-platform-does-not-know"));
        var refusal = Refusal(() => second.Read(this.folder));

        await Assert.That(refusal).IsNotTypeOf<RefusedStoreKeyException>();
        await Assert.That(File.ReadAllText(IdentityFile.PathIn(this.folder))).IsEqualTo(before);
    }

    [Test]
    public async Task WithNoKeyGivenOrSavedItAsksAndWithNobodyToAskItRefuses()
    {
        using var asked = this.Source(null, () => Key());
        await Assert.That(asked.Read(this.folder)).IsEquivalentTo(this.platform.StoreKey);

        File.Delete(IdentityFile.PathIn(this.folder));
        using var alone = this.Source(null);
        var refusal = Refusal(() => alone.Read(this.folder));

        await Assert.That(refusal.Message).Contains("--key");
        await Assert.That(File.Exists(IdentityFile.PathIn(this.folder))).IsFalse();
    }

    [Test]
    public async Task ADisabledNodeStopsWithThree()
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:harness:disabled");
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(refusal).IsTypeOf<RefusedStoreKeyException>();
        await Assert.That(((RefusedStoreKeyException)refusal).ExitCode).IsEqualTo(ExitCodes.Disabled);
    }

    [Test]
    public async Task ANodeDisabledBeforeItEnrolsStopsWithThree()
    {
        this.platform.EnrolRefusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(((RefusedStoreKeyException)refusal).ExitCode).IsEqualTo(ExitCodes.Disabled);
    }

    [Test]
    public async Task ASupervisorInAnEnvironmentOfAnotherKindStopsWithFour()
    {
        this.platform.EnrolRefusal = () => FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.KindProblemType);
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(((RefusedStoreKeyException)refusal).ExitCode).IsEqualTo(ExitCodes.WrongKind);
    }

    [Test]
    public async Task ASupervisorWhoseEnvironmentIsAnothersMachineStopsWithFourSayingWhatToDo()
    {
        this.platform.EnrolRefusal = () => FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.MachineTakenProblemType, "Add this supervisor to a new environment.");
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(((RefusedStoreKeyException)refusal).ExitCode).IsEqualTo(ExitCodes.WrongKind);
        await Assert.That(refusal.Message).Contains("Add this supervisor to a new environment.");
    }

    [Test]
    public async Task AReplacedMachineStopsWithFive()
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, ConnectionClient.ReplacedProblemType);
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(((RefusedStoreKeyException)refusal).ExitCode).IsEqualTo(ExitCodes.Replaced);
    }

    // A refusal at the start names its reason: a disabled tenant's gateway exits 3, saying so (ADR-0334).
    [Test]
    [Arguments("urn:cogito2:harness:tenant-disabled", ExitCodes.Disabled, "tenant is not enabled")]
    [Arguments("urn:cogito2:harness:account-removed", ExitCodes.Disabled, "account was removed")]
    [Arguments("urn:cogito2:harness:deleted", ExitCodes.Replaced, "deleted")]
    public async Task ARefusalAtTheStartIsItsReasonsExitCode(string problemType, int exitCode, string said)
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, problemType);
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(((RefusedStoreKeyException)refusal).ExitCode).IsEqualTo(exitCode);
        await Assert.That(refusal.Message).Contains(said);
    }

    // Under --on-refusal wait a refusal at the start is asked about again after the retry, before the host is built, and
    // the node carries on once it is let back in (ADR-0333).
    [Test]
    public async Task UnderWaitARefusalAtTheStartIsAskedAgainAfterTheRetry()
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:harness:tenant-disabled");
        var clock = new WatchedClock();
        using var source = new ReleasedStoreKey(
            Connector.Gateway, Key(), () => null, this.logger, () => this.platform, clock, onRefusal: OnRefusal.Wait, refusedRetry: TimeSpan.FromHours(1));

        var reading = Task.Run(() => source.Read(this.folder));
        await Until(() => this.platform.Releases >= 1, "the first release");

        // the only way to ask again is its wait ending, which Advance would run before it returns
        await clock.AdvanceWhenWaitingAsync(1, TimeSpan.FromMinutes(59));

        await Assert.That(this.platform.Releases).IsEqualTo(1);
        await Assert.That(reading.IsCompleted).IsFalse();

        this.platform.Refusal = null;
        clock.Advance(TimeSpan.FromMinutes(1));

        await Assert.That(await reading.WaitAsync(Eventually.Deadline)).IsEquivalentTo(this.platform.StoreKey);
    }

    // Under --on-refusal wait a connection key the platform refuses at enrolment, a spent initial key on a new volume
    // (ADR-0023), is waited on and asked about again after the retry, rather than exited on; given a key it takes, the
    // node carries on.
    [Test]
    public async Task UnderWaitAKeyThePlatformRefusesIsAskedAboutAgainAfterTheRetry()
    {
        var clock = new WatchedClock();
        using var source = new ReleasedStoreKey(
            Connector.Gateway, Key("a-spent-token"), () => null, this.logger, () => this.platform, clock, onRefusal: OnRefusal.Wait, refusedRetry: TimeSpan.FromHours(1));

        var reading = Task.Run(() => source.Read(this.folder));
        await Until(() => this.platform.Enrolments >= 1, "the first enrolment");
        await clock.AdvanceWhenWaitingAsync(1, TimeSpan.FromMinutes(59));

        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
        await Assert.That(reading.IsCompleted).IsFalse();
        await Assert.That(this.logger.Messages).Contains(message => message.Contains("used already") && message.Contains("asks again"));

        // the platform takes the token from now on, as if the key had been issued again
        this.platform.Token = "a-spent-token";
        clock.Advance(TimeSpan.FromMinutes(1));

        await Assert.That(await reading.WaitAsync(Eventually.Deadline)).IsEquivalentTo(this.platform.StoreKey);
        await Assert.That(this.platform.Enrolments).IsEqualTo(2);
        await Assert.That(File.Exists(IdentityFile.PathIn(this.folder))).IsTrue();
    }

    // Under --on-refusal wait a node whose data folder was lost, so whose new identity isn't the one the platform
    // enrolled, is rejected asking for its key, and waits and asks again rather than exit (ADR-0023).
    [Test]
    public async Task UnderWaitARejectedRequestForTheKeyIsAskedAgainAfterTheRetry()
    {
        using (var first = this.Source(Key()))
        {
            first.Read(this.folder);
        }

        // the identity its new data folder makes, which the platform never enrolled
        var releases = this.platform.Releases;
        var clock = new WatchedClock();
        using var identity = IdentityKey.Create();
        using var stop = new CancellationTokenSource();
        var releasing = ReleasedStoreKey.ReleaseAsync(
            Connector.Gateway, Key(), identity, this.logger, () => this.platform, clock, cancellationToken: stop.Token, onRefusal: OnRefusal.Wait, refusedRetry: TimeSpan.FromHours(1));

        await clock.AdvanceWhenWaitingAsync(1, TimeSpan.FromMinutes(59));
        await Assert.That(this.platform.Releases).IsEqualTo(releases + 1);
        await Assert.That(releasing.IsCompleted).IsFalse();
        await Assert.That(this.logger.Messages).Contains(message => message.Contains("data folder lost") && message.Contains("asks again"));

        clock.Advance(TimeSpan.FromMinutes(1));
        await Until(() => clock.Timers >= 2, "the second wait");
        await Assert.That(this.platform.Releases).IsEqualTo(releases + 2);
        await Assert.That(releasing.IsCompleted).IsFalse();

        await stop.CancelAsync();
        await Assert.That(async () => await releasing).Throws<OperationCanceledException>();
    }

    // Under --on-refusal wait a refusal for good is not asked about again.
    [Test]
    public async Task UnderWaitARefusalForGoodAtTheStartAsksNoMore()
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:harness:deleted");
        var clock = new WatchedClock();
        using var identity = IdentityKey.Create();
        using var stop = new CancellationTokenSource();

        var releasing = ReleasedStoreKey.ReleaseAsync(
            Connector.Gateway, Key(), identity, this.logger, () => this.platform, clock, cancellationToken: stop.Token, onRefusal: OnRefusal.Wait);
        await Until(() => this.platform.Releases >= 1, "the first release");
        for (var day = 1; day <= 3; day++)
        {
            await clock.AdvanceWhenWaitingAsync(day, TimeSpan.FromDays(1));
        }

        // its fourth daily wait comes after the third day's reminder, which is when it would have asked
        await Until(() => clock.Timers >= 4, "the fourth day's wait");
        await Assert.That(this.platform.Releases).IsEqualTo(1);
        await Assert.That(releasing.IsCompleted).IsFalse();

        await stop.CancelAsync();
        await Assert.That(async () => await releasing).Throws<OperationCanceledException>();
    }

    private static Task Until(Func<bool> condition, string what) =>
        Eventually.Until(() => Task.FromResult(condition()), what);

    [Test]
    public async Task AnEnvironmentThatKeepsItsKeysElsewhereIsSaidSo()
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Conflict, "urn:cogito2:harness:key-not-held", "Start its gateway with --key-source keyvault.");
        using var source = this.Source(Key());

        var refusal = Refusal(() => source.Read(this.folder));

        await Assert.That(refusal).IsNotTypeOf<RefusedStoreKeyException>();
        await Assert.That(refusal.Message).Contains("--key-source keyvault");
    }

    [Test]
    public async Task AnUnknownNodeAndARefusedSignatureAreNoStoreKey()
    {
        this.platform.Refusal = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        using var unknown = this.Source(Key());
        var notFound = Refusal(() => unknown.Read(this.folder));

        this.platform.Refusal = () => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        using var rejected = this.Source(Key());
        var unauthorized = Refusal(() => rejected.Read(this.folder));

        await Assert.That(notFound).IsNotTypeOf<RefusedStoreKeyException>();
        await Assert.That(notFound.Message).Contains("unknown");
        await Assert.That(unauthorized).IsNotTypeOf<RefusedStoreKeyException>();
    }

    [Test]
    public async Task APlatformThatComesBackIsWaitedFor()
    {
        this.platform.Unreachable = 2;
        var clock = new WatchedClock();
        using var source = this.Source(Key(), time: clock);

        var read = Task.Run(() => source.Read(this.folder));
        await clock.RunOutAsync(read);

        await Assert.That(await read).IsEquivalentTo(this.platform.StoreKey);
    }

    // After a minute of retries it gives up with no store key: exit code 2, after which a service manager starts it again.
    [Test]
    public async Task APlatformThatCannotBeReachedIsGivenUpOnAfterAMinute()
    {
        this.platform.Unreachable = int.MaxValue;
        var clock = new WatchedClock();
        var started = clock.GetUtcNow();
        using var source = this.Source(Key(), time: clock);

        var read = Task.Run(() => Refusal(() => source.Read(this.folder)));
        await clock.RunOutAsync(read);

        var refusal = await read;

        await Assert.That(refusal).IsNotTypeOf<RefusedStoreKeyException>();
        await Assert.That(refusal.Message).Contains("could not be reached");
        await Assert.That(clock.GetUtcNow() - started).IsLessThanOrEqualTo(TimeSpan.FromSeconds(75));
        await Assert.That(clock.GetUtcNow() - started).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(40));
        await Assert.That(File.Exists(IdentityFile.PathIn(this.folder))).IsFalse();
    }

    [Test]
    public async Task ASupervisorAsksUnderItsOwnRoutes()
    {
        var supervisors = new FakePlatform("supervisors");
        using var source = new ReleasedStoreKey(Connector.Supervisor with { Provider = "local" }, Key(), () => null, this.logger, () => supervisors);

        await Assert.That(source.Read(this.folder)).IsEquivalentTo(supervisors.StoreKey);
        await Assert.That(supervisors.Paths.All(path => path.StartsWith("/supervisors/", StringComparison.Ordinal))).IsTrue();
    }

    private static StoreKeyException Refusal(Action read)
    {
        try
        {
            read();
        }
        catch (StoreKeyException exception)
        {
            return exception;
        }

        throw new InvalidOperationException("Expected a StoreKeyException and none was thrown.");
    }

    private ReleasedStoreKey Source(ConnectionKey? given, Func<ConnectionKey?>? ask = null, TimeProvider? time = null, string? credentials = null) =>
        new(Connector.Gateway, given, ask ?? (() => null), this.logger, () => this.platform, time, credentialsDirectory: credentials);

    /// <summary>The folder systemd decrypts a unit's credentials into, <c>$CREDENTIALS_DIRECTORY</c>, beside the data folder.</summary>
    private string Credentials => this.folder + "-credentials";

    /// <summary>
    /// Connects as the installer does, the new identity handed over and put where the unit's credential would be
    /// decrypted (Feature 0030); answers the identity's public key.
    /// </summary>
    private string Seal()
    {
        Directory.CreateDirectory(this.Credentials);
        using var source = new ReleasedStoreKey(
            Connector.Gateway,
            Key(),
            () => null,
            this.logger,
            () => this.platform,
            save: (connection, identity) => File.WriteAllBytes(Path.Combine(this.Credentials, IdentityFile.CredentialName), IdentityFile.Serialize(connection, identity)));
        source.Read(this.folder);
        return source.Identity!.PublicKeySpki;
    }

    private sealed class RecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> entries = [];

        public IEnumerable<string> Warnings => this.Entries(LogLevel.Warning);

        public IEnumerable<string> Messages
        {
            get
            {
                lock (this.entries)
                {
                    return [.. this.entries.Select(entry => entry.Message)];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (this.entries)
            {
                this.entries.Add((logLevel, formatter(state, exception)));
            }
        }

        private List<string> Entries(LogLevel level)
        {
            lock (this.entries)
            {
                return [.. this.entries.Where(entry => entry.Level == level).Select(entry => entry.Message)];
            }
        }
    }
}
