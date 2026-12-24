using System.Text.Json;
using Cogito.Supervisor.Providers.Setup;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>
/// The supervisor reads Setup's <c>status --harness</c> as <c>launcher.md</c> <c>2.1</c> says (feature 0002 R6, feature
/// 0020 R1, feature 0027 FR3), and says a harness's runtime and sandbox as a started harness's report does (ADR-0041).
/// </summary>
public sealed class GatewayStatusTests
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Test]
    public async Task ItReadsEveryFieldTheSchemaNames()
    {
        var sample = Protocol.Sample("gateway-status").Trim();
        string[] output = ["Staging nothing: status reads the machine.", sample];

        var status = GatewayStatus.Parse(output);

        await Assert.That(status).IsNotNull();
        using var expected = JsonDocument.Parse(sample);
        using var read = JsonDocument.Parse(JsonSerializer.Serialize(status, SnakeCase));
        foreach (var name in SchemaProperties())
        {
            await Assert.That(read.RootElement.TryGetProperty(name, out var value)).IsTrue().Because($"GatewayStatus reads '{name}'");
            await Assert.That(value.GetRawText()).IsEqualTo(expected.RootElement.GetProperty(name).GetRawText());
        }
    }

    [Test]
    public async Task ItIgnoresAFieldItDoesNotKnow()
    {
        var status = GatewayStatus.Parse(["""{"installed":null,"key_source":null,"connected":false,"active":false,"later":1}"""]);

        await Assert.That(status).IsEqualTo(GatewayStatus.Nothing);
    }

    // Scenario: A 2.0 Setup
    [Test]
    public async Task ALineOfA20SetupReadsNoRuntimeAndNoSandbox()
    {
        var status = GatewayStatus.Parse(["""{"installed":"1.4.0","key_source":"systemd","connected":true,"active":true}"""]);

        await Assert.That(status).IsEqualTo(new GatewayStatus("1.4.0", "systemd", true, true));
        await Assert.That(status!.Runtime).IsNull();
        await Assert.That(status.Sandbox).IsNull();
        await Assert.That(status.Parts).IsNull();
    }

    [Test]
    public async Task ItReadsTheRuntimeAndTheSandbox()
    {
        var status = GatewayStatus.Parse([Protocol.Sample("gateway-status").Trim()]);

        await Assert.That(status!.Runtime).IsEqualTo("running");
        await Assert.That(status.Sandbox).IsEqualTo("ready");
    }

    // #86, launcher contract 2.7 (cogito2 ADR-0698): a machine without a sandbox's controllers, valid and read as it is
    [Test]
    public async Task ALineOfA27SetupSayingTheSandboxIsUnsupportedIsValidAndRead()
    {
        const string line = """{"installed":"1.4.0","key_source":"cogito2","connected":true,"active":true,"runtime":"running","sandbox":"unsupported"}""";

        var status = GatewayStatus.Parse(["This machine's memory controller is disabled by its kernel command line (cgroup_disable=memory).", line]);

        await Assert.That(Protocol.Errors("gateway-status", line)).IsEmpty();
        await Assert.That(status!.Sandbox).IsEqualTo("unsupported");
        await Assert.That(status.Parts).IsEqualTo("its runtime is running, and its sandbox is unsupported");
    }

    [Test]
    [Arguments(null, null, null)]
    [Arguments("running", null, "its runtime is running")]
    [Arguments("waiting", null, "its runtime is waiting for its configuration")]
    [Arguments("failed", null, "its runtime failed")]
    [Arguments("stopped", null, "its runtime is stopped")]
    [Arguments("restarting", null, "its runtime is restarting")]
    [Arguments(null, "ready", "its sandbox is ready")]
    [Arguments(null, "unavailable", "its sandbox is unavailable")]
    [Arguments(null, "unsupported", "its sandbox is unsupported")]
    [Arguments(null, "pulling", "its sandbox is pulling")]
    [Arguments("running", "ready", "its runtime is running, and its sandbox is ready")]
    [Arguments("failed", "ready", "its runtime failed, and its sandbox is ready")]
    [Arguments("running", "unavailable", "its runtime is running, and its sandbox is unavailable")]
    public async Task ItsPartsSayEachValue(string? runtime, string? sandbox, string? said)
    {
        var status = new GatewayStatus("1.4.0", "systemd", true, true, runtime, sandbox);

        await Assert.That(status.Parts).IsEqualTo(said);
    }

    private static IEnumerable<string> SchemaProperties()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "protocol", "schemas", "gateway-status.schema.json")));
        return [.. schema.RootElement.GetProperty("properties").EnumerateObject().Select(property => property.Name)];
    }
}
