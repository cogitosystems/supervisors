using System.Net;
using System.Text.Json.Nodes;
using Cogito.Supervisor.Sealing;
using Microsoft.AspNetCore.Http;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>
/// A gateway's routes beyond enrolment and presence, which are the gateway's protocol, not the supervisor's (#5, D4):
/// verified as the gateway signs them, and answered with nothing to do. What a gateway does with its configuration and
/// its secrets is cogito2's to test.
/// </summary>
public sealed partial class StandInPlatform
{
    private Answer HarnessRoute(StandInNode node, string route, HttpRequest request, byte[] body) =>
        route switch
        {
            // no configuration: the gateway runs as it is, with no desired state
            "configuration" => this.Verified(node, route, Purposes.Configuration, request, body) ?? new Answer(HttpStatusCode.NotFound),
            "configuration/report" => this.Verified(node, route, Purposes.ConfigurationReport, request, body) ?? new Answer(HttpStatusCode.NoContent),

            // no secrets waiting
            "secrets/report" => this.Verified(node, route, Purposes.SecretsReport, request, body) ?? new Answer(HttpStatusCode.NoContent),
            "secrets" => this.Verified(node, route, Purposes.Secrets, request, body)
                ?? new Answer(HttpStatusCode.OK, new JsonObject { ["tenant"] = Tenant, ["operations"] = new JsonArray() }),
            "secrets/ack" => this.Verified(node, route, Purposes.SecretsAck, request, body) ?? new Answer(HttpStatusCode.NoContent),
            _ => new Answer(HttpStatusCode.NotFound),
        };
}
