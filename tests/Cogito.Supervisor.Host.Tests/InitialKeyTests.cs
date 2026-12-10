using System.Net;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Secrets;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// <c>Connection:InitialKey</c> (feature 0008 R2, ADR-0023): read only while the supervisor holds no connection, which it
/// then enrols with and saves as it would <c>--key</c>'s; ignored, whatever it says, once one is held; beaten by
/// <c>--key</c>; never said. Each host is started whole against a platform that refuses its first beat, which is what stops
/// it, once it has connected.
/// </summary>
[NotInParallel(nameof(WeakHostTests))]
public sealed class InitialKeyTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    // the protocol's vector token (1.11)
    private const string BareToken = "c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-initial-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlatform platform = new("supervisors");
    private readonly FakePlatformServer server;

    public InitialKeyTests()
    {
        Directory.CreateDirectory(this.folder);
        this.server = new FakePlatformServer(this.platform);
        this.platform.BeatRefusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");
    }

    private string Data => Path.Combine(this.folder, "data");

    public void Dispose()
    {
        this.server.Dispose();
        try
        {
            Directory.Delete(this.folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Test]
    public async Task WithNoConnectionHeldItEnrolsWithTheInitialKeyAndSavesItNeverSayingIt()
    {
        var (exitCode, output) = this.Run("--key-source", "cogito2", "--Connection:InitialKey", this.Key());

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled).Because(output);
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
        await Assert.That(IdentityFile.Read(this.Data)!.Value.Connection).IsEqualTo(this.Connection());
        await Assert.That(output).DoesNotContain(this.platform.Token);
        await Assert.That(this.Logs()).DoesNotContain(this.platform.Token);
    }

    [Test]
    public async Task OnceAConnectionIsHeldTheInitialKeyIsIgnoredWhateverItSays()
    {
        this.Run("--key-source", "cogito2", "--Connection:InitialKey", this.Key());
        var saved = File.ReadAllText(IdentityFile.PathIn(this.Data));

        var (another, _) = this.Run("--key-source", "cogito2", "--Connection:InitialKey", this.Key("another-token"));
        var (nonsense, output) = this.Run("--key-source", "cogito2", "--Connection:InitialKey", "not-a-connection-key");

        await Assert.That(another).IsEqualTo(ExitCodes.Disabled);
        await Assert.That(nonsense).IsEqualTo(ExitCodes.Disabled).Because(output);
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
        await Assert.That(File.ReadAllText(IdentityFile.PathIn(this.Data))).IsEqualTo(saved);
    }

    [Test]
    public async Task KeyWinsOverTheInitialKey()
    {
        // the initial key's token is one the platform doesn't take: had it been used, the supervisor wouldn't have enrolled
        var (exitCode, output) = this.Run(
            "--key-source", "cogito2", "--key", this.Key(), "--Connection:InitialKey", this.Key("a-token-the-platform-does-not-know"));

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled).Because(output);
        await Assert.That(this.platform.Enrolled).IsNotNull();
        await Assert.That(IdentityFile.Read(this.Data)!.Value.Connection).IsEqualTo(this.Connection());
    }

    [Test]
    public async Task InAStoreTheInitialKeyIsSavedOnceAndThenIgnored()
    {
        var storeKey = Convert.ToBase64String(Enumerable.Repeat((byte)0x2C, 32).ToArray());
        string[] source = ["--key-source", "configuration", "--StoreKey", storeKey];

        var (first, output) = this.Run([.. source, "--Connection:InitialKey", this.Key()]);
        var (second, _) = this.Run([.. source, "--Connection:InitialKey", this.Key("another-token")]);

        await Assert.That(first).IsEqualTo(ExitCodes.Disabled).Because(output);
        await Assert.That(second).IsEqualTo(ExitCodes.Disabled);
        using var store = EncryptedFileSecretsStore.Open(Path.Combine(this.Data, "secrets.dat"), Convert.FromBase64String(storeKey));
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo(NodeId);
        await Assert.That(store.Get("supervisor-enrollment-token")).IsEqualTo(this.platform.Token);
        await Assert.That(output).DoesNotContain(this.platform.Token);
        await Assert.That(this.Logs()).DoesNotContain(this.platform.Token);
    }

    [Test]
    public async Task AnInitialKeyThatIsNotOneExitsWithTwoWithoutRepeatingIt()
    {
        var (exitCode, output) = this.Run("--key-source", "cogito2", "--Connection:InitialKey", "certainly-not-a-key");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("Connection:InitialKey is not a connection key");
        await Assert.That(output).DoesNotContain("certainly-not-a-key");
        await Assert.That(this.platform.Paths).IsEmpty();
    }

    // Feature 0059 (ADR-0074): a bare token connects to the configured platform as the id it derives, given as the
    // initial key or with --key, and is refused, unsaid, with no platform configured.
    [Test]
    [Arguments("--Connection:InitialKey")]
    [Arguments("--key")]
    public async Task ABareTokenEnrolsAtTheConfiguredPlatformAsTheIdItDerives(string option)
    {
        this.platform.Token = BareToken;

        var (exitCode, output) = this.Run("--key-source", "cogito2", "--Connection:PlatformBaseUrl", this.server.Address.ToString(), option, BareToken);

        var derived = ConnectionKey.SupervisorIdOf(BareToken);
        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled).Because(output);
        await Assert.That(this.platform.Paths).Contains($"/supervisors/{derived}/enroll");
        await Assert.That(IdentityFile.Read(this.Data)!.Value.Connection).IsEqualTo(new ConnectionKey(this.server.Address, derived, BareToken));
        await Assert.That(output).DoesNotContain(BareToken);
        await Assert.That(this.Logs()).DoesNotContain(BareToken);
    }

    [Test]
    public async Task ABareTokenWithNoPlatformConfiguredIsRefusedWithoutRepeatingIt()
    {
        var (exitCode, output) = this.Run("--key-source", "cogito2", "--Connection:InitialKey", BareToken);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("Connection:PlatformBaseUrl");
        await Assert.That(output).DoesNotContain(BareToken);
        await Assert.That(this.platform.Paths).IsEmpty();
    }

    // A saved connection's address wins over the setting (ADR-0074): a supervisor that has connected never moves.
    [Test]
    public async Task ASavedConnectionsAddressWinsOverTheSetting()
    {
        this.Run("--key-source", "cogito2", "--Connection:InitialKey", this.Key());
        var elsewhere = new FakePlatform("supervisors");
        using var other = new FakePlatformServer(elsewhere);
        var before = this.platform.Paths.Count;

        var (exitCode, output) = this.Run("--key-source", "cogito2", "--Connection:PlatformBaseUrl", other.Address.ToString());

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled).Because(output);
        await Assert.That(this.platform.Paths.Count).IsGreaterThan(before);
        await Assert.That(elsewhere.Paths).IsEmpty();
    }

    private ConnectionKey Connection(string? token = null) => new(this.server.Address, NodeId, token ?? this.platform.Token);

    private string Key(string? token = null) => this.Connection(token).Encode();

    private (int ExitCode, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        try
        {
            var exitCode = FakeRegistration.Run(["--environment", "Production", "--data", this.Data, .. args], output);
            return (exitCode, output.ToString());
        }
        finally
        {
            // a host the platform refuses sets the process's exit code, which is the test run's too
            System.Environment.ExitCode = 0;
        }
    }

    /// <summary>Everything the supervisor logged, once it has stopped and let go of its log.</summary>
    private string Logs()
    {
        var logs = Path.Combine(this.Data, "logs");
        return Directory.Exists(logs) ? string.Concat(Directory.GetFiles(logs).Select(File.ReadAllText)) : string.Empty;
    }
}
