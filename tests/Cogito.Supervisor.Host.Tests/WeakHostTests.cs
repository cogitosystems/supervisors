using System.Net;
using Cogito.Supervisor.Host.Tests.Fakes;
using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Connection.Tests;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// The supervisor on a weak host, <c>--key-source cogito2</c> (ADR-0276), started whole against a platform at a real
/// address: it accepts its connection key, enrols, is released its store key, opens its store and connects, with its
/// identity beside the store, exactly as a gateway does; and a platform that refuses it stops it with the beat's exit
/// code.
/// </summary>
[NotInParallel(nameof(WeakHostTests))]
public sealed class WeakHostTests : IDisposable
{
    private static readonly string NodeId = Guid.NewGuid().ToString("N");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-weak-" + Guid.NewGuid().ToString("N"));
    private readonly FakePlatform platform = new("supervisors");
    private readonly FakePlatformServer server;

    public WeakHostTests()
    {
        Directory.CreateDirectory(this.folder);
        this.server = new FakePlatformServer(this.platform);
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

    [Test]
    public async Task ASupervisorOnAWeakHostEnrolsIsReleasedItsKeyOpensItsStoreAndConnects()
    {
        // its first heartbeat is answered as a disabled supervisor's is, which is what stops a host started whole
        this.platform.BeatRefusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");

        var (exitCode, output) = this.Run("--key-source", "cogito2", "--key", this.Key);

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled);
        await Assert.That(output).Contains($"Supervisor {NodeId} is connecting");
        await Assert.That(this.platform.Enrolments).IsEqualTo(1);
        await Assert.That(this.platform.Beats).IsGreaterThanOrEqualTo(1);

        // identity.json in its data folder holds its identity, which is the one the platform enrolled
        var saved = IdentityFile.Read(this.Data)!.Value;
        await Assert.That(saved.Identity.PublicKeySpki).IsEqualTo(this.platform.Enrolled);
        await Assert.That(saved.Connection.NodeId).IsEqualTo(NodeId);

        // the store was made with the key the platform holds, and holds neither identity nor connection
        using var store = EncryptedFileSecretsStore.Open(Path.Combine(this.Data, "secrets.dat"), this.platform.StoreKey);
        await Assert.That(store.Get("supervisor-private-key")).IsNull();
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
    }

    [Test]
    public async Task ADisabledSupervisorIsNotReleasedItsKeyAndExitsWithThree()
    {
        this.platform.Refusal = () => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled");

        var (exitCode, output) = this.Run("--key-source", "cogito2", "--key", this.Key);

        await Assert.That(exitCode).IsEqualTo(ExitCodes.Disabled);
        await Assert.That(output).Contains("disabled");
        await Assert.That(File.Exists(Path.Combine(this.Data, "secrets.dat"))).IsFalse();
    }

    [Test]
    public async Task ASupervisorWhoseEnvironmentIsOfAnotherKindExitsWithFour()
    {
        this.platform.EnrolRefusal = () => FakePlatform.Problem(HttpStatusCode.Conflict, ConnectionClient.KindProblemType);

        var (exitCode, _) = this.Run("--key-source", "cogito2", "--key", this.Key);

        await Assert.That(exitCode).IsEqualTo(ExitCodes.WrongKind);
        await Assert.That(File.Exists(IdentityFile.PathIn(this.Data))).IsFalse();
    }

    [Test]
    public async Task WhatIsNotAConnectionKeyExitsWithTwoBeforeAnythingIsAsked()
    {
        var (exitCode, output) = this.Run("--key-source", "cogito2", "--key", "not-a-connection-key");

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("That is not a connection key");
        await Assert.That(this.platform.Paths).IsEmpty();
    }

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
}
