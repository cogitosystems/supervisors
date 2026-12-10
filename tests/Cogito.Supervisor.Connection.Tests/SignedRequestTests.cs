using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Sealing;
using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// The requests a node signs (ADR-0270): the handler that signs them, the client's calls that carry a purpose, the
/// identity file a weak host keeps, and the gateway's event stream.
/// </summary>
public sealed class SignedRequestTests : IDisposable
{
    private static readonly Guid Id = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly string NodeId = Id.ToString("N");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-signed-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero));
    private readonly IdentityKey identity = IdentityKey.Create();

    public SignedRequestTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    public void Dispose()
    {
        this.identity.Dispose();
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
    public async Task ARequestNamingAPurposeIsSignedOverItsBodyAndTheTime()
    {
        HttpRequestMessage? seen = null;
        byte[]? sent = null;
        var client = this.ClientOver(new Capturing(async request =>
        {
            seen = request;
            sent = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }));

        await client.ReportSecretsAsync(NodeId, "spki", [new SecretVersion("OPENROUTER_KEY", 2)], CancellationToken.None);

        var timestamp = long.Parse(seen!.Headers.GetValues(SignedRequest.TimestampHeader).Single(), System.Globalization.CultureInfo.InvariantCulture);
        var signature = Base64Url.DecodeFromChars(seen.Headers.GetValues(SignedRequest.SignatureHeader).Single());

        await Assert.That(seen.RequestUri!.AbsolutePath).IsEqualTo($"/harnesses/{NodeId}/secrets/report");
        await Assert.That(timestamp).IsEqualTo(this.clock.GetUtcNow().ToUnixTimeSeconds());
        await Assert.That(Encoding.UTF8.GetString(sent!)).IsEqualTo("""{"sealing_key":"spki","secrets":[{"name":"OPENROUTER_KEY","version":2}]}""");
        await Assert.That(this.Verifies(Purposes.SecretsReport, timestamp, sent!, signature)).IsTrue();
        await Assert.That(this.Verifies(Purposes.Secrets, timestamp, sent!, signature)).IsFalse();
    }

    [Test]
    public async Task EachCallIsSignedForItsOwnPurpose()
    {
        var purposes = new Dictionary<string, string>();
        var client = this.ClientOver(new Capturing(async request =>
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync();
            var timestamp = long.Parse(request.Headers.GetValues(SignedRequest.TimestampHeader).Single(), System.Globalization.CultureInfo.InvariantCulture);
            var signature = Base64Url.DecodeFromChars(request.Headers.GetValues(SignedRequest.SignatureHeader).Single());
            string[] all = [Purposes.StoreKey, Purposes.Events, Purposes.SecretsReport, Purposes.Secrets, Purposes.SecretsAck];
            purposes[request.RequestUri!.AbsolutePath] = all.Single(purpose => this.Verifies(purpose, timestamp, body, signature));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        await client.ReleaseStoreKeyAsync(NodeId, CancellationToken.None);
        (await client.OpenEventsAsync(NodeId, CancellationToken.None)).Dispose();
        await client.ReportSecretsAsync(NodeId, "spki", [], CancellationToken.None);
        await client.TakeSecretsAsync(NodeId, CancellationToken.None);
        await client.AcknowledgeSecretsAsync(NodeId, [new SecretVersion("A", 1)], CancellationToken.None);

        await Assert.That(purposes).IsEquivalentTo(new Dictionary<string, string>
        {
            [$"/harnesses/{NodeId}/storekey"] = Purposes.StoreKey,
            [$"/harnesses/{NodeId}/events"] = Purposes.Events,
            [$"/harnesses/{NodeId}/secrets/report"] = Purposes.SecretsReport,
            [$"/harnesses/{NodeId}/secrets"] = Purposes.Secrets,
            [$"/harnesses/{NodeId}/secrets/ack"] = Purposes.SecretsAck,
        });
    }

    // Enrol, heartbeat and goodbye name no purpose: a beat is signed in its body, by the rule it has always had.
    [Test]
    public async Task ARequestNamingNoPurposePassesThroughUnsigned()
    {
        HttpRequestMessage? seen = null;
        var client = this.ClientOver(new Capturing(request =>
        {
            seen = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));

        await client.HeartbeatAsync(NodeId, new SignedBeat(this.clock.GetUtcNow(), this.identity.Sign(NodeId, this.clock.GetUtcNow())), CancellationToken.None);

        await Assert.That(seen!.Headers.Contains(SignedRequest.SignatureHeader)).IsFalse();
        await Assert.That(seen.Headers.Contains(SignedRequest.TimestampHeader)).IsFalse();
    }

    [Test]
    public async Task AReleasedKeyIsOpenedWithTheKeyMadeForTheRequestAndEveryRefusalIsToldApart()
    {
        var platform = new FakePlatform();
        var client = this.ClientOver(platform);

        await Assert.That((await client.ReleaseStoreKeyAsync(NodeId, CancellationToken.None)).Outcome).IsEqualTo(ReleaseOutcome.NotEnrolled);

        await client.EnrollAsync(NodeId, platform.Token, this.identity.PublicKeySpki, CancellationToken.None);
        var released = await client.ReleaseStoreKeyAsync(NodeId, CancellationToken.None);

        await Assert.That(released.Outcome).IsEqualTo(ReleaseOutcome.Released);
        await Assert.That(released.Key).IsEquivalentTo(platform.StoreKey);
        await Assert.That(released.Tenant).IsEqualTo(FakePlatform.Tenant);

        var refusals = new (Func<HttpResponseMessage> Answer, ReleaseOutcome Outcome)[]
        {
            (() => FakePlatform.Problem(HttpStatusCode.Forbidden, "urn:cogito2:harness:disabled"), ReleaseOutcome.Refused),
            (() => FakePlatform.Problem(HttpStatusCode.Forbidden, ConnectionClient.ReplacedProblemType), ReleaseOutcome.Refused),
            (() => FakePlatform.Problem(HttpStatusCode.Conflict, "urn:cogito2:harness:key-not-held"), ReleaseOutcome.KeyNotHeld),
            (() => FakePlatform.Problem(HttpStatusCode.Conflict, "urn:cogito2:supervisor:key-not-held"), ReleaseOutcome.KeyNotHeld),
            (() => new HttpResponseMessage(HttpStatusCode.Conflict), ReleaseOutcome.NotEnrolled),
            (() => new HttpResponseMessage(HttpStatusCode.NotFound), ReleaseOutcome.NotFound),
            (() => new HttpResponseMessage(HttpStatusCode.Unauthorized), ReleaseOutcome.Rejected),
            (() => new HttpResponseMessage(HttpStatusCode.BadRequest), ReleaseOutcome.Rejected),
            (() => new HttpResponseMessage(HttpStatusCode.BadGateway), ReleaseOutcome.Unreachable),
        };

        foreach (var (answer, outcome) in refusals)
        {
            platform.Refusal = answer;
            await Assert.That((await client.ReleaseStoreKeyAsync(NodeId, CancellationToken.None)).Outcome).IsEqualTo(outcome);
        }

        platform.Refusal = null;
        platform.Unreachable = 1;
        await Assert.That((await client.ReleaseStoreKeyAsync(NodeId, CancellationToken.None)).Outcome).IsEqualTo(ReleaseOutcome.Unreachable);
        await Assert.That((await client.ReleaseStoreKeyAsync("not-an-id", CancellationToken.None)).Outcome).IsEqualTo(ReleaseOutcome.NotFound);
    }

    // An answer sealed to another key, or for another node, is not the platform's: it does not open, and is no key.
    [Test]
    public async Task AnAnswerThatDoesNotOpenIsRejected()
    {
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var sealedToAnother = Base64Url.EncodeToString(Hpke.Seal(Hpke.PointOf(other), SealingInfo.StoreKey("acme", Id), [], new byte[32]));
        var client = this.ClientOver(new Capturing(_ => Task.FromResult(Json(new { sealed_key = sealedToAnother, tenant = "acme" }))));
        var empty = this.ClientOver(new Capturing(_ => Task.FromResult(Json(new { }))));
        var garbage = this.ClientOver(new Capturing(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") })));

        await Assert.That((await client.ReleaseStoreKeyAsync(NodeId, CancellationToken.None)).Outcome).IsEqualTo(ReleaseOutcome.Rejected);
        await Assert.That((await empty.ReleaseStoreKeyAsync(NodeId, CancellationToken.None)).Outcome).IsEqualTo(ReleaseOutcome.Rejected);
        await Assert.That((await garbage.ReleaseStoreKeyAsync(NodeId, CancellationToken.None)).Outcome).IsEqualTo(ReleaseOutcome.Rejected);
    }

    [Test]
    public async Task TheWaitingOperationsAreReadWithTheTenantTheirValuesAreBoundTo()
    {
        var client = this.ClientOver(new Capturing(_ => Task.FromResult(Json(new
        {
            tenant = "acme",
            operations = new object[]
            {
                new { op = "set", name = "A", version = 3, @sealed = "c2VhbGVk" },
                new { op = "remove", name = "B", version = 1, @sealed = (string?)null },
            },
        }))));

        var waiting = await client.TakeSecretsAsync(NodeId, CancellationToken.None);

        await Assert.That(waiting!.Tenant).IsEqualTo("acme");
        await Assert.That(waiting.Operations).IsEquivalentTo(
            new[] { new SecretOperation("set", "A", 3, "c2VhbGVk"), new SecretOperation("remove", "B", 1, null) });
    }

    [Test]
    public async Task ARefusedCallAnswersThatItWasNotTaken()
    {
        var client = this.ClientOver(new Capturing(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))));

        await Assert.That(await client.ReportSecretsAsync(NodeId, "spki", [], CancellationToken.None)).IsFalse();
        await Assert.That(await client.TakeSecretsAsync(NodeId, CancellationToken.None)).IsNull();
        await Assert.That(await client.AcknowledgeSecretsAsync(NodeId, [], CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task TheStreamsEventsAreReadByNameAndItsCommentsPassedOver()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("event: ready\ndata: {}\n\n: \n\nevent: secrets\ndata: {}\n\n: \n\ndata: nameless\n\nevent: secrets\ndata: {}\n\n"));

        var names = new List<string>();
        await foreach (var name in EventStream.ReadAsync(stream))
        {
            names.Add(name);
        }

        await Assert.That(names).IsEquivalentTo(new[] { "ready", "secrets", "secrets" });
    }

    [Test]
    public async Task TheIdentityFileHoldsTheConnectionAndTheKeyAndIsItsOwnersAlone()
    {
        var connection = new ConnectionKey(new Uri("https://api.cogito2.test/"), NodeId, "the-token");

        IdentityFile.Write(this.folder, connection, this.identity);

        var path = Path.Combine(this.folder, "identity.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var saved = IdentityFile.Read(this.folder)!.Value;

        await Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name)).IsEquivalentTo(new[] { "connection", "private_key" });
        await Assert.That(ConnectionKey.Parse(document.RootElement.GetProperty("connection").GetString()!, null)).IsEqualTo(connection);
        await Assert.That(saved.Connection).IsEqualTo(connection);
        await Assert.That(saved.Identity.PublicKeySpki).IsEqualTo(this.identity.PublicKeySpki);
        await Assert.That(File.Exists(path + ".tmp")).IsFalse();

        if (!OperatingSystem.IsWindows())
        {
            await Assert.That(File.GetUnixFileMode(path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Test]
    public async Task AnIdentityFileIsReplacedWholeAndADamagedOneIsRefusedWithoutBeingEchoed()
    {
        var first = new ConnectionKey(new Uri("https://api.cogito2.test/"), NodeId, "one");
        var second = new ConnectionKey(new Uri("https://api.cogito2.test/"), NodeId, "two");
        using var next = IdentityKey.Create();

        await Assert.That(IdentityFile.Read(this.folder)).IsNull();

        IdentityFile.Write(this.folder, first, this.identity);
        IdentityFile.Write(this.folder, second, next);
        var saved = IdentityFile.Read(this.folder)!.Value;

        await Assert.That(saved.Connection).IsEqualTo(second);
        await Assert.That(saved.Identity.PublicKeySpki).IsEqualTo(next.PublicKeySpki);

        foreach (var damaged in new[] { "not json at all", "{}", """{"connection":"abc","private_key":"def"}""", $$"""{"connection":"{{second.Encode()}}","private_key":"not a key"}""" })
        {
            File.WriteAllText(IdentityFile.PathIn(this.folder), damaged);

            StoreKeyException? refusal = null;
            try
            {
                IdentityFile.Read(this.folder);
            }
            catch (StoreKeyException exception)
            {
                refusal = exception;
            }

            await Assert.That(refusal).IsNotNull();
            await Assert.That(refusal!.Message).Contains("identity.json");
            await Assert.That(refusal.Message).DoesNotContain("not a key");
        }
    }

    [Test]
    public async Task AConnectionKeyIsWrittenAsItIsRead()
    {
        var key = new ConnectionKey(new Uri("https://api.cogito2.test/"), NodeId, "the-token");

        await Assert.That(ConnectionKey.Parse(key.Encode(), null)).IsEqualTo(key);
    }

    [Test]
    public async Task TheSignedWireIsSnakeCase()
    {
        var context = ConnectionJsonContext.Default;

        await Assert.That(JsonSerializer.Serialize(new ReleaseRequest("point"), context.ReleaseRequest)).IsEqualTo("""{"ephemeral_key":"point"}""");
        await Assert.That(JsonSerializer.Serialize(new SecretsAcknowledgement([new SecretVersion("A", 1)]), context.SecretsAcknowledgement))
            .IsEqualTo("""{"done":[{"name":"A","version":1}]}""");
        await Assert.That(JsonSerializer.Deserialize("""{"sealed_key":"s","tenant":"acme"}""", context.ReleaseResponse)).IsEqualTo(new ReleaseResponse("s", "acme"));
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private ConnectionClient ClientOver(HttpMessageHandler platform) =>
        new(
            new HttpClient(new SignedRequestHandler(() => this.identity, () => NodeId, this.clock) { InnerHandler = platform }) { BaseAddress = new Uri("http://platform.test/") },
            Connector.Gateway);

    private bool Verifies(string purpose, long timestamp, byte[] body, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(this.identity.PublicKeySpki), out _);
        return key.VerifyData(SignedRequest.Canonical(purpose, Id, timestamp, body), signature, HashAlgorithmName.SHA256, SignedRequest.SignatureFormat);
    }

    private sealed class Capturing(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}
