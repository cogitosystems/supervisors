using System.Net;
using System.Text.Json;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;
using Cogito.Supervisor.Host.Tests.Fakes;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// The supervisor reports its store key's source and what protects its store (feature 0024, ADR-0038, ADR-0039),
/// started whole against a platform at a real address: its enrolment and its first beat carry <c>key_source</c> and
/// <c>key_protection</c> as its source and <c>--key-protection</c> settle them, and a protection it can't use is a
/// warning, never a stop. The platform answers the first beat as one that doesn't know it, so that it enrols, and the
/// next as a disabled supervisor's, which is what stops a host started whole.
/// </summary>
[NotInParallel(nameof(WeakHostTests))]
public sealed class KeyProtectionTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-protection-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlatform platform = new("supervisors");
    private readonly FakePlatformServer server;

    public KeyProtectionTests()
    {
        Directory.CreateDirectory(this.folder);
        this.server = new FakePlatformServer(this.platform);

        var beats = 0;
        this.platform.BeatRefusal = () => Interlocked.Increment(ref beats) == 1
            ? new HttpResponseMessage(HttpStatusCode.Conflict)
            : FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");
    }

    private string Data => Path.Combine(this.folder, "data");

    private string Key => new ConnectionKey(this.server.Address, NodeId, this.platform.Token).Encode();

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

    // Scenario: A supervisor installed on a machine without a TPM reports disk (its enrolment and first heartbeat)
    [Test]
    [Arguments("disk")]
    [Arguments("hardware")]
    public async Task SystemdReportsWhatItsUnitSaysProtectsIt(string protection)
    {
        var exitCode = this.Run("--key-source", "systemd", "--CREDENTIALS_DIRECTORY", this.Credentials(), "--key-protection", protection);

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled);
        await this.ReportedAsync("systemd", protection);
        await Assert.That(this.Logs()).Contains($"), protected by: {protection}.");
    }

    // Scenario: A unit installed before this reports its source alone
    [Test]
    public async Task SystemdWithoutTheSwitchReportsItsSourceAlone()
    {
        var exitCode = this.Run("--key-source", "systemd", "--CREDENTIALS_DIRECTORY", this.Credentials());

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled);
        await this.ReportedAsync("systemd", null);
    }

    // Scenario: A protection systemd doesn't know is a warning, not a stop
    [Test]
    public async Task AProtectionSystemdDoesNotKnowIsAWarningAndReportsNone()
    {
        var exitCode = this.Run("--key-source", "systemd", "--CREDENTIALS_DIRECTORY", this.Credentials(), "--key-protection", "tpm");

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled);
        await this.ReportedAsync("systemd", null);
        await Assert.That(this.Logs()).Contains("'tpm' is not hardware or disk");
    }

    // Scenario: Each source reports what protects it (configuration), and a protection given with another source is ignored
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConfigurationReportsConfiguration(bool withProtection)
    {
        string[] protection = withProtection ? ["--key-protection", "hardware"] : [];
        var exitCode = this.Run(["--key-source", "Configuration", "--StoreKey", Convert.ToBase64String(StoreKey), .. protection]);

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled);
        await this.ReportedAsync("configuration", "configuration");
        await Assert.That(this.Logs().Contains("--key-protection is read only with the key source systemd", StringComparison.Ordinal)).IsEqualTo(withProtection);
    }

    private static byte[] StoreKey { get; } = Enumerable.Repeat((byte)0x24, 32).ToArray();

    /// <summary>The enrolment and the first beat both carried exactly these, each left out when it is null.</summary>
    private async Task ReportedAsync(string? source, string? protection)
    {
        var enrolment = this.platform.EnrolmentBodies.Single();
        var beat = this.platform.BeatBodies.First();

        foreach (var body in new[] { enrolment, beat })
        {
            await Assert.That(Value(body, "key_source")).IsEqualTo(source);
            await Assert.That(Value(body, "key_protection")).IsEqualTo(protection);
        }

        await Assert.That(beat.TryGetProperty("os", out _)).IsTrue();
    }

    private static string? Value(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) ? value.GetString() : null;

    private int Run(params string[] args)
    {
        try
        {
            return FakeRegistration.Run(["--environment", "Production", "--data", this.Data, "--key", this.Key, .. args], new StringWriter());
        }
        finally
        {
            // a host the platform refuses sets the process's exit code, which is the test run's too
            System.Environment.ExitCode = 0;
        }
    }

    /// <summary>A credentials directory, as systemd makes one, holding <c>store-key</c>.</summary>
    private string Credentials()
    {
        var credentials = Path.Combine(this.folder, "credentials");
        Directory.CreateDirectory(credentials);
        File.WriteAllText(Path.Combine(credentials, "store-key"), Convert.ToBase64String(StoreKey));
        return credentials;
    }

    /// <summary>Everything the supervisor logged, once it has stopped and let go of its log.</summary>
    private string Logs()
    {
        var logs = Path.Combine(this.Data, "logs");
        return Directory.Exists(logs) ? string.Concat(Directory.GetFiles(logs).Select(File.ReadAllText)) : string.Empty;
    }
}
