using System.Text.Json;
using Cogito.Supervisor.Providers.Setup;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>The supervisor reads Setup's <c>status --harness</c> as <c>launcher.md</c> <c>2.0</c> says (feature 0002 R6, feature 0020 R1).</summary>
public sealed class GatewayStatusTests
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Test]
    public async Task ItReadsEveryFieldTheSchemaNames()
    {
        var sample = Protocol.Sample("gateway-status").Trim();
        string[] output = ["Staging nothing: status reads the machine.", sample];

        var status = MachineStatus.Parse(output);

        await Assert.That(status).IsNotNull();
        using var expected = JsonDocument.Parse(sample);
        using var read = JsonDocument.Parse(JsonSerializer.Serialize(status, SnakeCase));
        foreach (var name in SchemaProperties())
        {
            await Assert.That(read.RootElement.TryGetProperty(name, out var value)).IsTrue().Because($"MachineStatus reads '{name}'");
            await Assert.That(value.GetRawText()).IsEqualTo(expected.RootElement.GetProperty(name).GetRawText());
        }
    }

    [Test]
    public async Task ItIgnoresAFieldItDoesNotKnow()
    {
        var status = MachineStatus.Parse(["""{"installed":null,"key_source":null,"connected":false,"active":false,"later":1}"""]);

        await Assert.That(status).IsEqualTo(MachineStatus.Nothing);
    }

    private static IEnumerable<string> SchemaProperties()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "protocol", "schemas", "gateway-status.schema.json")));
        return [.. schema.RootElement.GetProperty("properties").EnumerateObject().Select(property => property.Name)];
    }
}
