using Cogito.Supervisor.Providers;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>The supervisor derives locations as <c>vectors/locations.json</c> says (feature 0048, ADR-0065).</summary>
public sealed class LocationVectorTests
{
    private static readonly System.Text.Json.JsonElement Vector = Protocol.Vector("locations");

    [Test]
    public async Task TheContextIsTheOnePublished() =>
        await Assert.That(Vector.GetProperty("context").GetString()).IsEqualTo(Locations.ContextId);

    // the value systemd-id128 printed for the machine id: a local supervisor reports what systemd would
    [Test]
    public async Task AMachinesLocationIsSystemdsAppSpecificId()
    {
        foreach (var machine in Vector.GetProperty("machines").EnumerateArray())
        {
            var location = Locations.OfMachine(machine.GetProperty("machine_id").GetString()!);

            await Assert.That(location).IsEqualTo(machine.GetProperty("location").GetString());
        }
    }

    [Test]
    public async Task AScopesLocationIsItsHmacUnderTheContext()
    {
        foreach (var scope in Vector.GetProperty("scopes").EnumerateArray())
        {
            var parts = scope.GetProperty("scope").EnumerateArray().Select(part => part.GetString()!).ToArray();

            await Assert.That(Locations.OfScope(parts)).IsEqualTo(scope.GetProperty("location").GetString());
        }
    }

    [Test]
    public async Task EveryLocationIsOne()
    {
        foreach (var each in Vector.GetProperty("machines").EnumerateArray().Concat(Vector.GetProperty("scopes").EnumerateArray()))
        {
            await Assert.That(Locations.IsLocation(each.GetProperty("location").GetString())).IsTrue();
        }
    }
}
