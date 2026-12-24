using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cogito.Supervisor.Sealing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>
/// One request the stand-in received: from which node, on which route, about which harness, with which body, and the
/// status it answered.
/// </summary>
public sealed record Received(string Routes, string Id, string Route, string? Harness, JsonElement? Body, int Status, DateTimeOffset At)
{
    /// <summary>Whether it was taken: answered 2xx.</summary>
    public bool Taken => this.Status is >= 200 and < 300;

    public override string ToString()
    {
        var body = this.Body?.GetRawText() ?? string.Empty;
        return $"{this.At:HH:mm:ss.fff} {this.Routes}/{this.Id} {this.Route}{(this.Harness is null ? string.Empty : $" {this.Harness}")} {body} → {this.Status}";
    }
}

/// <summary>
/// An assignment as the stand-in holds it: what <c>work</c> answers, until a report ends it; its custody none unless given;
/// its keep_key and key_of (protocol 1.8) false and none unless given.
/// </summary>
public sealed record StandInAssignment(
    string Harness, int Epoch, string Action, string? Version, int Generation, string Run, string? Address, string? Sha256, string? Custody = null,
    bool KeepKey = false, string? KeyOf = null);

/// <summary>
/// Machine work as the stand-in holds it (machines.md): on its one machine, by id (protocol 1.12), until a report ends it;
/// a provision with the size and version it is made at.
/// </summary>
public sealed record StandInMachineWork(string Machine, int Epoch, string Action, string? Maintenance, string? Size = null, string? Version = null);

/// <summary>
/// The platform, standing in (ADR-0013): an ASP.NET Core server on a loopback port speaking <c>protocol/</c> to one
/// supervisor, and to the gateways of the harnesses it assigns that supervisor through their routes (#5, D4). It verifies
/// every signature with the identity the node enrolled and checks every body against its schema: what fails either is a
/// failure the test fails on. It records what it received, and the tests drive it: they issue the supervisor's key, assign
/// work, release versions, refuse an enrolment, add what the protocol doesn't name, and stop answering.
/// </summary>
public sealed partial class StandInPlatform : IAsyncDisposable
{
    public const string Tenant = "stand-in";

    private readonly WebApplication app;
    private readonly ConcurrentDictionary<string, StandInNode> harnesses = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<Received> received = new();
    private readonly ConcurrentQueue<string> failures = new();
    private volatile bool away;
    private volatile bool disabled;

    private StandInPlatform(WebApplication app)
    {
        this.app = app;
        // its id derived from its first token, so its first key carries none (protocol 1.11)
        this.Supervisor = StandInNode.WithDerivedId(StandInNode.Supervisors);
    }

    /// <summary>Its address, which every connection key it issues names.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>The one supervisor it serves.</summary>
    public StandInNode Supervisor { get; }

    /// <summary>Everything it received, in order.</summary>
    public IReadOnlyList<Received> Seen => [.. this.received];

    /// <summary>Every body that broke its schema, and every signature that did not verify.</summary>
    public IReadOnlyList<string> Failures => [.. this.failures];

    /// <summary>
    /// Whether it adds what <c>protocol/</c> doesn't name: a property to every JSON object it answers, and an event
    /// <c>unknown</c> before every event it sends. A reader ignores what it doesn't know (protocol/README.md).
    /// </summary>
    public bool Unknowns { get; set; }

    /// <summary>
    /// Whether it has stopped answering: every connection is cut, its streams with them, until it answers again.
    /// </summary>
    public bool Away
    {
        get => this.away;
        set
        {
            this.away = value;
            if (value)
            {
                this.Supervisor.EndStreams();
                foreach (var harness in this.harnesses.Values)
                {
                    harness.EndStreams();
                }
            }
        }
    }

    /// <summary>
    /// Whether its supervisor is disabled: every request it makes is refused, <c>403</c>
    /// <c>urn:cogito2:supervisor:disabled</c>, before anything else is looked at (refusals.md), until it is enabled again.
    /// </summary>
    public bool Disabled
    {
        get => this.disabled;
        set => this.disabled = value;
    }

    /// <summary>
    /// Whether a signed request from an identity it didn't enrol is expected, as from a supervisor whose data folder was
    /// lost: it is answered <c>401</c>, as any whose signature doesn't verify is, and not counted a failure, since the
    /// two can't be told apart.
    /// </summary>
    public bool Strangers { get; set; }

    public static async Task<StandInPlatform> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var platform = new StandInPlatform(builder.Build());
        platform.app.Run(platform.AnswerAsync);
        await platform.app.StartAsync();
        platform.Address = new Uri(platform.app.Urls.Single() + "/");
        return platform;
    }

    /// <summary>A harness of its supervisor's, with no key yet: one is issued when the supervisor asks for it.</summary>
    public string NewHarness()
    {
        var harness = new StandInNode(StandInNode.Harnesses, Guid.NewGuid().ToString("N"));
        this.harnesses[harness.Id] = harness;
        return harness.Id;
    }

    /// <summary>The harness <paramref name="id"/> as the stand-in holds it.</summary>
    public StandInNode Harness(string id) => this.harnesses[id];

    /// <summary>What <paramref name="routes"/>/<paramref name="id"/> sent on <paramref name="route"/>, in order.</summary>
    public IReadOnlyList<Received> From(string routes, string id, string route) =>
        [.. this.received.Where(seen => seen.Routes == routes && seen.Id == id && seen.Route == route)];

    /// <summary>The supervisor's reports on <paramref name="harness"/>, in order.</summary>
    public IReadOnlyList<JsonElement> Reports(string harness) =>
        [.. this.received.Where(seen => seen.Route == "work/report" && seen.Harness == harness && seen.Body is not null).Select(seen => seen.Body!.Value)];

    /// <summary>What it received, latest last, and what failed, for a test's failure message.</summary>
    public string Describe()
    {
        var lines = new StringBuilder();
        var seen = this.Seen;
        lines.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"The stand-in received {seen.Count} requests; the latest:");
        foreach (var request in seen.TakeLast(80))
        {
            lines.Append("  ").AppendLine(request.ToString());
        }

        foreach (var failure in this.failures)
        {
            lines.Append("  FAILED: ").AppendLine(failure);
        }

        return lines.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        this.Away = true;
        await this.app.StopAsync();
        await this.app.DisposeAsync();
    }

    private static JsonObject Problem(HttpStatusCode status, string type, string detail) =>
        new() { ["type"] = type, ["title"] = "Refused", ["status"] = (int)status, ["detail"] = detail };

    private static Answer Disabling =>
        new(
            HttpStatusCode.Forbidden,
            Problem(HttpStatusCode.Forbidden, "urn:cogito2:supervisor:disabled", "This supervisor is disabled. Enable it in the web app."),
            Problem: true);

    private async Task AnswerAsync(HttpContext context)
    {
        if (this.away)
        {
            context.Abort();
            return;
        }

        var path = context.Request.Path.Value!.Trim('/').Split('/');
        if (path is ["health"])
        {
            // the anonymous health a supervisor's preflight reads
            context.Response.StatusCode = StatusCodes.Status200OK;
            return;
        }

        if (path is ["bundles", var name])
        {
            await this.ServeBundleAsync(context, name);
            return;
        }

        var node = path switch
        {
            [StandInNode.Supervisors, var id, ..] when id == this.Supervisor.Id => this.Supervisor,
            [StandInNode.Harnesses, var id, ..] => this.harnesses.GetValueOrDefault(id),
            _ => null,
        };

        if (node is null || path.Length < 3)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        var body = buffer.ToArray();

        // work/{harness}/report and work/{harness}/key are named by their last part
        var harness = path is [_, _, "work", var assigned, _] ? assigned : null;
        var route = harness is null ? string.Join('/', path[2..]) : $"work/{path[4]}";
        void Seen(HttpStatusCode status) =>
            this.received.Enqueue(new Received(node.Routes, node.Id, route, harness, Parsed(body), (int)status, DateTimeOffset.UtcNow));

        if (node == this.Supervisor && this.Disabled)
        {
            Seen(HttpStatusCode.Forbidden);
            await this.WriteAsync(context, Disabling);
            return;
        }

        if (route == "events")
        {
            if (this.Verified(node, route, Purposes.Events, context.Request, body) is { } refused)
            {
                Seen(refused.Status);
                await this.WriteAsync(context, refused);
                return;
            }

            Seen(HttpStatusCode.OK);
            await this.StreamAsync(context, node);
            return;
        }

        var answer = route switch
        {
            "enroll" => this.Enrol(node, body),
            "heartbeat" or "goodbye" => this.Beat(node, route, body),
            "storekey" => this.Verified(node, route, Purposes.StoreKey, context.Request, body)
                ?? this.Checked(node, route, "release-request", body)
                ?? ReleaseStoreKey(node, body),
            _ when node.Routes == StandInNode.Supervisors => this.SupervisorRoute(node, route, harness, context.Request, body),
            _ => this.HarnessRoute(node, route, context.Request, body),
        };

        Seen(answer.Status);
        await this.WriteAsync(context, answer);
    }

    private static JsonElement? Parsed(byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task WriteAsync(HttpContext context, Answer answer)
    {
        context.Response.StatusCode = (int)answer.Status;
        if (answer.Body is { } body)
        {
            if (this.Unknowns)
            {
                AddUnknowns(body);
            }

            context.Response.ContentType = answer.Problem ? "application/problem+json" : "application/json";
            await context.Response.WriteAsync(body.ToJsonString(), context.RequestAborted);
        }
    }

    // a property no schema names, on every object
    private static void AddUnknowns(JsonNode node)
    {
        switch (node)
        {
            case JsonObject json:
                foreach (var (_, child) in json.ToList())
                {
                    if (child is not null)
                    {
                        AddUnknowns(child);
                    }
                }

                json["unknown_to_protocol_1_0"] = "a reader ignores it";
                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    if (child is not null)
                    {
                        AddUnknowns(child);
                    }
                }

                break;
        }
    }

    /// <summary>A failure recorded: the test fails on it at its end.</summary>
    private void Fail(StandInNode node, string route, string why) =>
        this.failures.Enqueue($"{node.Routes}/{node.Id} {route}: {why}");

    /// <summary>A refusal when <paramref name="body"/> breaks <paramref name="schema"/>, recorded as a failure; none when it is valid.</summary>
    private Answer? Checked(StandInNode node, string route, string schema, byte[] body)
    {
        var errors = SchemaCheck.Errors(schema, body);
        if (errors.Count == 0)
        {
            return null;
        }

        this.Fail(node, route, $"the body breaks {schema}.schema.json: {string.Join("; ", errors)} ({Encoding.UTF8.GetString(body)})");
        return new Answer(HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// A signed request's refusals (signing.md): <c>409</c> before the node enrolled, <c>401</c> for a signature that
    /// does not verify, which is recorded as a failure; none when it verifies.
    /// </summary>
    private Answer? Verified(StandInNode node, string route, string purpose, HttpRequest request, byte[] body)
    {
        if (node.Enrolled is null)
        {
            return new Answer(HttpStatusCode.Conflict);
        }

        if (SignatureCheck.Request(node, purpose, request, body) is { } why)
        {
            if (!this.Strangers)
            {
                this.Fail(node, route, why);
            }

            return new Answer(HttpStatusCode.Unauthorized);
        }

        return null;
    }

    private Answer Enrol(StandInNode node, byte[] body)
    {
        if (this.Checked(node, "enroll", "enroll-request", body) is { } refused)
        {
            return refused;
        }

        if (node == this.Supervisor && this.EnrolmentRefusal is { } refusal)
        {
            return refusal;
        }

        using var request = JsonDocument.Parse(body);
        var key = request.RootElement.GetProperty("public_key").GetString();
        if (request.RootElement.GetProperty("enrollment_token").GetString() != node.Token)
        {
            return new Answer(HttpStatusCode.Unauthorized);
        }

        // enrolling the key already enrolled is harmless; a new key with a used token is refused
        if (node.TokenUsed && key != node.Enrolled)
        {
            return new Answer(HttpStatusCode.Unauthorized);
        }

        node.TokenUsed = true;
        node.Enrolled = key;
        return new Answer(HttpStatusCode.NoContent);
    }

    private Answer Beat(StandInNode node, string route, byte[] body)
    {
        if (this.Checked(node, route, "signed-beat", body) is { } refused)
        {
            return refused;
        }

        if (node.Enrolled is null)
        {
            return new Answer(HttpStatusCode.Conflict);
        }

        if (SignatureCheck.Beat(node, body) is { } why)
        {
            this.Fail(node, route, why);
            return new Answer(HttpStatusCode.Unauthorized);
        }

        return new Answer(HttpStatusCode.NoContent);
    }

    private static Answer ReleaseStoreKey(StandInNode node, byte[] body)
    {
        using var ask = JsonDocument.Parse(body);
        var ephemeral = Base64Url.DecodeFromChars(ask.RootElement.GetProperty("ephemeral_key").GetString());
        var sealedKey = Hpke.Seal(ephemeral, SealingInfo.StoreKey(Tenant, Guid.ParseExact(node.Id, "N")), [], node.StoreKey);
        return Released(sealedKey);
    }

    private static Answer Released(byte[] sealedKey)
    {
        var released = new JsonObject { ["sealed_key"] = Base64Url.EncodeToString(sealedKey), ["tenant"] = Tenant };
        return new Answer(HttpStatusCode.OK, Own("release-response", released));
    }

    /// <summary>What the stand-in answers, held to the schema it is: a stand-in that breaks the protocol is a broken test.</summary>
    private static JsonObject Own(string schema, JsonObject body)
    {
        var errors = SchemaCheck.Errors(schema, Encoding.UTF8.GetBytes(body.ToJsonString()));
        return errors.Count == 0
            ? body
            : throw new InvalidOperationException($"The stand-in's own {schema} breaks its schema: {string.Join("; ", errors)}");
    }

    private async Task StreamAsync(HttpContext context, StandInNode node)
    {
        var stream = node.OpenStream();
        try
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/event-stream";
            await this.SendAsync(context, EventNames.Ready);

            await foreach (var name in stream.Reader.ReadAllAsync(context.RequestAborted))
            {
                await this.SendAsync(context, name);
            }

            // ended: by the stand-in going away, it is cut rather than closed
            if (this.away)
            {
                context.Abort();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // the node let it go
        }
        finally
        {
            node.CloseStream(stream);
        }
    }

    private async Task SendAsync(HttpContext context, string name)
    {
        if (this.Unknowns)
        {
            await context.Response.WriteAsync("event: unknown\ndata: {}\n\n", context.RequestAborted);
        }

        await context.Response.WriteAsync($"event: {name}\ndata: {{}}\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    /// <summary>An answer: a status, and a JSON body or a problem.</summary>
    private sealed record Answer(HttpStatusCode Status, JsonObject? Body = null, bool Problem = false);

    private static class EventNames
    {
        public const string Ready = "ready";

        public const string Work = "work";

        public const string Logs = "logs";
    }
}
