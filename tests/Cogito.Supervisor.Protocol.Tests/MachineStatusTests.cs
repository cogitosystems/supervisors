using System.Text.Json;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Providers;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>
/// The supervisor reads Setup's <c>machine-status</c> as <c>launcher.md</c> <c>2.2</c> says (feature 0029, R2, R3), and
/// reports each machine as <c>machines.md</c> says (R1): the report is <c>machine-status</c>'s line with the machine named.
/// </summary>
public sealed class MachineStatusTests
{
    private const string NodeId = "0f8e7d6c5b4a49388271605f4e3d2c1b";

    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Test]
    public async Task ItReadsEveryFieldTheSchemaNames()
    {
        var sample = Protocol.Sample("machine-status").Trim();

        var status = MachineStatus.Parse(["Reading the machine.", sample]);

        await Assert.That(status).IsNotNull();
        using var expected = JsonDocument.Parse(sample);
        using var read = JsonDocument.Parse(JsonSerializer.Serialize(status, SnakeCase));
        foreach (var name in SchemaProperties("machine-status"))
        {
            await Assert.That(read.RootElement.TryGetProperty(name, out var value)).IsTrue().Because($"MachineStatus reads '{name}'");
            var written = expected.RootElement.GetProperty(name);
            var same = name.EndsWith("_at", StringComparison.Ordinal)
                ? value.GetDateTimeOffset() == written.GetDateTimeOffset()
                : JsonElement.DeepEquals(value, written);
            await Assert.That(same).IsTrue().Because($"'{name}' is read as Setup wrote it: {written}, not {value}");
        }
    }

    [Test]
    public async Task ItIgnoresAFieldItDoesNotKnowAndReadsNullsAsNone()
    {
        var status = MachineStatus.Parse(["""{"os":null,"updates_pending":0,"security_updates_pending":null,"reboot_required":true,"last_updated_at":null,"booted_at":"2026-11-30T08:00:00Z","maintenance":null,"later":1}"""]);

        await Assert.That(status).IsEqualTo(new MachineStatus(null, 0, null, true, null, DateTimeOffset.Parse("2026-11-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture), null));
        await Assert.That(status!.Summary).IsEqualTo("an unknown system, 0 pending, a reboot needed");
    }

    [Test]
    public async Task OutputWithNoStatusLineReadsNone()
    {
        await Assert.That(MachineStatus.Parse(["error: unknown target 'machine-status'."])).IsNull();
        await Assert.That(MachineStatus.Parse(["{not json"])).IsNull();
    }

    [Test]
    [Arguments("c93af13b7a01449a86dbfab4b3f7b0ec", null)]
    [Arguments(null, "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d")]
    public async Task AMachineReportIsValid(string? environment, string? harness)
    {
        var platform = new Capturing();
        var status = MachineStatus.Parse([Protocol.Sample("machine-status").Trim()])!;

        // as the machine report service builds it
        await platform.Client(Connector.Supervisor).ReportMachineAsync(
            NodeId,
            new MachineReport(environment, harness, status.Os, status.UpdatesPending, status.SecurityUpdatesPending, status.RebootRequired, status.LastUpdatedAt, status.BootedAt, status.Maintenance),
            CancellationToken.None);

        await Assert.That(platform.Requests.Single().Path).IsEqualTo($"/supervisors/{NodeId}/machines/report");
        await Assert.That(Protocol.Errors("machine-report", platform.Body)).IsEmpty();
    }

    [Test]
    [Arguments("""{"location":"c93af13b7a01449a86dbfab4b3f7b0ec","harness":"a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d"}""")]
    [Arguments("""{}""")]
    [Arguments("""{"location":null,"harness":null}""")]
    public async Task AReportNamingBothMachinesOrNeitherIsInvalid(string naming)
    {
        var report = System.Text.Json.Nodes.JsonNode.Parse(Protocol.Sample("machine-report"))!.AsObject();
        report.Remove("location");
        foreach (var (name, value) in System.Text.Json.Nodes.JsonNode.Parse(naming)!.AsObject().ToList())
        {
            report[name] = value?.DeepClone();
        }

        await Assert.That(Protocol.Errors("machine-report", report.ToJsonString())).IsNotEmpty();
    }

    [Test]
    public async Task TheReportIsTheStatusWithTheMachineNamed()
    {
        var status = SchemaProperties("machine-status");
        var report = SchemaProperties("machine-report");

        await Assert.That(report).IsEquivalentTo(["location", "harness", .. status]);
    }

    private static IReadOnlyList<string> SchemaProperties(string name)
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "protocol", "schemas", name + ".schema.json")));
        return [.. schema.RootElement.GetProperty("properties").EnumerateObject().Select(property => property.Name)];
    }
}
