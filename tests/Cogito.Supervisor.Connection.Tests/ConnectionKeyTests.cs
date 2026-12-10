using System.Buffers.Text;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Connection.Tests;

public sealed class ConnectionKeyTests
{
    private const string Id = "0123456789abcdef0123456789abcdef";

    // the protocol's vector (1.11): this token derives this id
    private const string Token = "c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string DerivedId = "21e6e02dbfc35cf80ba91775613bdd16";

    private static readonly Uri Default = new("https://api.cogito2.ai/");

    [Test]
    public async Task AKeyNamesThePlatformTheNodeAndItsToken()
    {
        var key = ConnectionKey.Parse(Encode("""{"url":"http://localhost:5003/","id":"0123456789abcdef0123456789abcdef","token":"the-token"}"""), Default);

        await Assert.That(key.PlatformBaseUrl).IsEqualTo(new Uri("http://localhost:5003/"));
        await Assert.That(key.NodeId).IsEqualTo(Id);
        await Assert.That(key.EnrollmentToken).IsEqualTo("the-token");
    }

    [Test]
    [Arguments("")]
    [Arguments("not base64url!")]
    [Arguments("bm90IGpzb24")]
    public async Task AnythingElseIsNotAKey(string text)
    {
        await Assert.That(ConnectionKey.TryParse(text, Default, out _)).IsFalse();
    }

    [Test]
    public async Task AKeyWithoutATokenIsNotAKey()
    {
        await Assert.That(ConnectionKey.TryParse(Encode("""{"url":"http://localhost:5003/","id":"x"}"""), Default, out _)).IsFalse();
    }

    [Test]
    public async Task AConfiguredKeyFillsTheOptions()
    {
        var options = OptionsFor(new()
        {
            ["Connection:Key"] = Encode("""{"url":"http://localhost:5003/","id":"0123456789abcdef0123456789abcdef","token":"the-token"}"""),
        });

        await Assert.That(options.PlatformBaseUrl).IsEqualTo("http://localhost:5003/");
        await Assert.That(options.NodeId).IsEqualTo(Id);
        await Assert.That(options.EnrollmentToken).IsEqualTo("the-token");
    }

    // ADR-0074: a key's own address wins over the setting, which is only the address for a key that names none
    [Test]
    public async Task TheKeysAddressWinsOverTheSetting()
    {
        var options = OptionsFor(new()
        {
            ["Connection:Key"] = Encode("""{"url":"http://localhost:5003/","id":"0123456789abcdef0123456789abcdef","token":"the-token"}"""),
            ["Connection:PlatformBaseUrl"] = "https://api.example/",
        });

        await Assert.That(options.PlatformBaseUrl).IsEqualTo("http://localhost:5003/");
        await Assert.That(options.NodeId).IsEqualTo(Id);
    }

    [Test]
    public async Task ABareTokenTakesTheSetting()
    {
        var options = OptionsFor(new()
        {
            ["Connection:Key"] = Token,
            ["Connection:PlatformBaseUrl"] = "https://api.example/",
        });

        await Assert.That(options.PlatformBaseUrl).IsEqualTo("https://api.example/");
        await Assert.That(options.NodeId).IsEqualTo(DerivedId);
        await Assert.That(options.EnrollmentToken).IsEqualTo(Token);
    }

    [Test]
    public async Task ABareTokenWithNoSettingIsRefusedWithoutRepeatingIt()
    {
        var refused = await Assert.That(() => OptionsFor(new() { ["Connection:Key"] = Token })).Throws<InvalidOperationException>();

        await Assert.That(refused!.Message).Contains("Connection:PlatformBaseUrl");
        await Assert.That(refused.Message).DoesNotContain(Token);
    }

    [Test]
    public async Task ABareTokenIsTheConfiguredPlatformAndTheIdItDerives()
    {
        var key = ConnectionKey.Parse(Token, Default);

        await Assert.That(key).IsEqualTo(new ConnectionKey(Default, DerivedId, Token));
    }

    [Test]
    public async Task ABareTokenAsPastedIsReadWithoutItsWhitespace()
    {
        await Assert.That(ConnectionKey.Parse($"  {Token}\n", Default).EnrollmentToken).IsEqualTo(Token);
    }

    [Test]
    public async Task ABareTokenWithNoAddressSaysWhy()
    {
        var read = ConnectionKey.TryParse(Token, null, out var key, out var refusal);

        await Assert.That(read).IsFalse();
        await Assert.That(key).IsNull();
        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).DoesNotContain(Token);
    }

    [Test]
    [Arguments("c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [Arguments("c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [Arguments("c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [Arguments("C2S_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task AMalformedTokenIsNotAKey(string text)
    {
        await Assert.That(ConnectionKey.IsToken(text)).IsFalse();
        await Assert.That(ConnectionKey.TryParse(text, Default, out _, out var refusal)).IsFalse();
        await Assert.That(refusal).IsNull();
    }

    [Test]
    public async Task TheVectorsTokenDerivesItsId()
    {
        await Assert.That(ConnectionKey.SupervisorIdOf(Token)).IsEqualTo(DerivedId);
    }

    [Test]
    public async Task AJsonKeyWithoutAnIdDerivesIt()
    {
        var key = ConnectionKey.Parse(Encode("{\"url\":\"http://localhost:5003/\",\"token\":\"" + Token + "\"}"), Default);

        await Assert.That(key).IsEqualTo(new ConnectionKey(new Uri("http://localhost:5003/"), DerivedId, Token));
    }

    [Test]
    public async Task AJsonKeyNeverTakesTheConfiguredAddress()
    {
        var key = ConnectionKey.Parse(Encode("""{"url":"http://localhost:5003/","id":"0123456789abcdef0123456789abcdef","token":"the-token"}"""), Default);

        await Assert.That(key.PlatformBaseUrl).IsEqualTo(new Uri("http://localhost:5003/"));
    }

    [Test]
    public async Task AJsonKeyWithoutAnAddressIsNotAKey()
    {
        await Assert.That(ConnectionKey.TryParse(Encode("{\"token\":\"" + Token + "\"}"), Default, out _)).IsFalse();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("not an address")]
    [Arguments("ftp://api.cogito2.ai/")]
    [Arguments("/relative")]
    public async Task AnAddressMustBeAbsoluteHttp(string? configured)
    {
        await Assert.That(ConnectionKey.AddressOf(configured)).IsNull();
    }

    [Test]
    public async Task AnEncodedKeyAlwaysCarriesItsId()
    {
        var key = ConnectionKey.Parse(Token, Default);

        await Assert.That(ConnectionKey.Parse(key.Encode(), null)).IsEqualTo(key);
    }

    [Test]
    public async Task AKeyThatCannotBeReadIsRefused()
    {
        await Assert.That(() => OptionsFor(new() { ["Connection:Key"] = "nonsense" })).Throws<InvalidOperationException>();
    }

    private static string Encode(string json) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

    private static ConnectionOptions OptionsFor(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection()
            .AddConnection(configuration, new Connector("supervisors", "supervisor-private-key"), _ => IdentityKey.Create());

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<ConnectionOptions>>().Value;
    }
}
