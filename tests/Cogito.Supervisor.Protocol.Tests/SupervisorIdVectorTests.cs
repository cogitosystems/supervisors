using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>The supervisor derives its id from its enrolment token as <c>vectors/supervisor-id.json</c> says (protocol 1.11, feature 0059).</summary>
public sealed class SupervisorIdVectorTests
{
    private static readonly System.Text.Json.JsonElement Vector = Protocol.Vector("supervisor-id");

    [Test]
    public async Task EachTokenDerivesItsId()
    {
        foreach (var each in Vector.GetProperty("tokens").EnumerateArray())
        {
            var token = each.GetProperty("token").GetString()!;

            await Assert.That(ConnectionKey.SupervisorIdOf(token)).IsEqualTo(each.GetProperty("id").GetString());
        }
    }

    [Test]
    public async Task EachTokenIsABareToken()
    {
        foreach (var each in Vector.GetProperty("tokens").EnumerateArray())
        {
            await Assert.That(ConnectionKey.IsToken(each.GetProperty("token").GetString())).IsTrue();
        }
    }
}
