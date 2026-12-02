using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>The client signs as <c>vectors/signing.json</c> says (feature 0002 R3, R4; <c>signing.md</c>).</summary>
public sealed class SigningVectorTests : IDisposable
{
    private static readonly System.Text.Json.JsonElement Vector = Protocol.Vector("signing");

    private readonly ECDsa verifier = ECDsa.Create();
    private readonly IdentityKey identity = IdentityKey.FromPrivateKey(Vector.GetProperty("private_key").GetString()!);

    public SigningVectorTests()
    {
        this.verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Vector.GetProperty("public_key").GetString()!), out _);
    }

    private static System.Text.Json.JsonElement Request => Vector.GetProperty("request");

    private static Guid Node => Guid.ParseExact(Vector.GetProperty("node_id").GetString()!, "N");

    private static string Purpose => Request.GetProperty("purpose").GetString()!;

    private static long Timestamp => Request.GetProperty("timestamp").GetInt64();

    private static byte[] Body => Encoding.UTF8.GetBytes(Request.GetProperty("body").GetString()!);

    private static byte[] Canonical => Encoding.UTF8.GetBytes(Request.GetProperty("canonical").GetString()!);

    [Test]
    public async Task TheClientMakesTheVectorsCanonicalString()
    {
        await Assert.That(SignedRequest.HashOf(Body)).IsEqualTo(Request.GetProperty("body_hash").GetString());
        await Assert.That(SignedRequest.Canonical(Purpose, Node, Timestamp, Body)).IsEquivalentTo(Canonical);
    }

    [Test]
    public async Task TheVectorsSignatureVerifies()
    {
        await Assert.That(this.Verifies(Canonical, Base64Url.DecodeFromChars(Request.GetProperty("signature").GetString()))).IsTrue();
    }

    [Test]
    public async Task WhatTheClientSendsVerifiesWithTheVectorsPublicKey()
    {
        var sent = await this.SendSignedAsync(Purpose);

        await Assert.That(sent.Headers.GetValues(SignedRequest.TimestampHeader).Single()).IsEqualTo(Timestamp.ToString(CultureInfo.InvariantCulture));
        await Assert.That(this.Verifies(Canonical, Base64Url.DecodeFromChars(sent.Headers.GetValues(SignedRequest.SignatureHeader).Single()))).IsTrue();
    }

    [Test]
    public async Task ASignatureForAnotherPurposeDoesNotVerify()
    {
        var sent = await this.SendSignedAsync(Purposes.Work);

        await Assert.That(this.Verifies(Canonical, Base64Url.DecodeFromChars(sent.Headers.GetValues(SignedRequest.SignatureHeader).Single()))).IsFalse();
    }

    [Test]
    public async Task TheClientSignsABeatsAssertion()
    {
        var beat = Vector.GetProperty("beat");
        var assertion = Encoding.UTF8.GetBytes(beat.GetProperty("assertion").GetString()!);
        var at = DateTimeOffset.Parse(beat.GetProperty("timestamp_utc").GetString()!, CultureInfo.InvariantCulture);

        var signature = this.identity.Sign(Vector.GetProperty("node_id").GetString()!, at);

        await Assert.That(this.Verifies(assertion, Convert.FromBase64String(beat.GetProperty("signature").GetString()!))).IsTrue();
        await Assert.That(this.Verifies(assertion, Convert.FromBase64String(signature))).IsTrue();
    }

    public void Dispose()
    {
        this.verifier.Dispose();
        this.identity.Dispose();
    }

    private bool Verifies(byte[] data, byte[] signature) =>
        this.verifier.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    // the vector's body, sent as the client sends a signed request, at the vector's time
    private async Task<HttpRequestMessage> SendSignedAsync(string purpose)
    {
        var platform = new Recording();
        var handler = new SignedRequestHandler(() => this.identity, () => Node.ToString("N"), new FixedTime(DateTimeOffset.FromUnixTimeSeconds(Timestamp))) { InnerHandler = platform };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://platform.test/") };
        using var request = new HttpRequestMessage(HttpMethod.Post, "supervisors/x/work/y/report") { Content = new ByteArrayContent(Body) };
        request.Options.Set(SignedRequestHandler.Purpose, purpose);

        using var _ = await client.SendAsync(request);
        return platform.Sent!;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Recording : HttpMessageHandler
    {
        public HttpRequestMessage? Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Sent = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }
}
