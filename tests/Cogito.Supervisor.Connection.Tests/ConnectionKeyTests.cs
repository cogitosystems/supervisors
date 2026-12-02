using System.Buffers.Text;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Connection.Tests;

public sealed class ConnectionKeyTests
{
    private const string Id = "0123456789abcdef0123456789abcdef";

    [Test]
    public async Task AKeyNamesThePlatformTheNodeAndItsToken()
    {
        var key = ConnectionKey.Parse(Encode("""{"url":"http://localhost:5003/","id":"0123456789abcdef0123456789abcdef","token":"the-token"}"""));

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
        await Assert.That(ConnectionKey.TryParse(text, out _)).IsFalse();
    }

    [Test]
    public async Task AKeyWithoutATokenIsNotAKey()
    {
        await Assert.That(ConnectionKey.TryParse(Encode("""{"url":"http://localhost:5003/","id":"x"}"""), out _)).IsFalse();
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

    [Test]
    public async Task ASettingOfItsOwnWinsOverTheKey()
    {
        var options = OptionsFor(new()
        {
            ["Connection:Key"] = Encode("""{"url":"http://localhost:5003/","id":"0123456789abcdef0123456789abcdef","token":"the-token"}"""),
            ["Connection:PlatformBaseUrl"] = "https://api.example/",
        });

        await Assert.That(options.PlatformBaseUrl).IsEqualTo("https://api.example/");
        await Assert.That(options.NodeId).IsEqualTo(Id);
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
