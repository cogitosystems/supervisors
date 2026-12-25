using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cogito.Supervisor.Sealing;

namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// The platform as a node's own calls see it (ADR-0270): it enrols a public key against a token, verifies a signed
/// request for the store key against the key enrolled, and releases the store key sealed to the request's ephemeral
/// key. As a supervisor's platform it also holds the node's assignments (ADR-0300): it answers them, takes reports on
/// them, releases a harness's connection key sealed within one (ADR-0298), and holds an event stream that says
/// <c>work</c> when the test gives more. What it refuses, and with what, is set by the test. It is linked into the
/// hosts' tests too.
/// </summary>
public sealed class FakePlatform : HttpMessageHandler
{
    public const string Tenant = "acme";

    private readonly string segment;
    private string? enrolled;

    public FakePlatform(string segment = "harnesses")
    {
        this.segment = segment;
    }

    /// <summary>The store key it holds for the node.</summary>
    public byte[] StoreKey { get; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>The token an enrolment must present.</summary>
    public string Token { get; set; } = "the-token";

    /// <summary>How many requests fail to reach it before one does.</summary>
    public int Unreachable { get; set; }

    /// <summary>What every release is answered with instead of the key, when set.</summary>
    public Func<HttpResponseMessage>? Refusal { get; set; }

    /// <summary>What every enrolment is answered with instead of being taken, when set.</summary>
    public Func<HttpResponseMessage>? EnrolRefusal { get; set; }

    /// <summary>What every heartbeat is answered with instead of being taken, when set.</summary>
    public Func<HttpResponseMessage>? BeatRefusal { get; set; }

    public int Beats { get; private set; }

    /// <summary>The paths asked for, in order.</summary>
    public List<string> Paths { get; } = [];

    public int Enrolments { get; private set; }

    /// <summary>The enrolments' bodies, in order, as they were sent.</summary>
    public ConcurrentQueue<JsonElement> EnrolmentBodies { get; } = new();

    /// <summary>The heartbeats' bodies, in order, as they were sent.</summary>
    public ConcurrentQueue<JsonElement> BeatBodies { get; } = new();

    public int Releases { get; private set; }

    /// <summary>The public key enrolled, base64 SubjectPublicKeyInfo.</summary>
    public string? Enrolled => this.enrolled;

    /// <summary>The node's live assignments, by harness: what <c>/work</c> answers. A report that ends one removes it.</summary>
    public ConcurrentDictionary<string, FakeAssignment> Assignments { get; } = new(StringComparer.Ordinal);

    /// <summary>Every report taken or refused, in order: the harness and the report's JSON.</summary>
    public ConcurrentQueue<(string Harness, JsonElement Report)> Reports { get; } = new();

    /// <summary>What a report or a key on that harness is answered with instead, when set.</summary>
    public Func<string, HttpResponseMessage?>? WorkRefusal { get; set; }

    /// <summary>The connection key a release seals.</summary>
    public string ConnectionKey { get; set; } = "the-connection-key";

    /// <summary>How many connection keys were released.</summary>
    public int KeyReleases { get; private set; }

    /// <summary>How many times the event stream was opened.</summary>
    public int StreamsOpened => this.streamsOpened;

    private readonly ConcurrentBag<EventStreamContent> streams = [];
    private int streamsOpened;

    /// <summary>The harness's configuration (ADR-0309): what <c>/configuration</c> answers, or <c>404</c> while none is set.</summary>
    public FetchedConfiguration? Configuration { get; private set; }

    /// <summary>Every configuration report taken or refused, in order, as its JSON.</summary>
    public ConcurrentQueue<JsonElement> ConfigurationReports { get; } = new();

    /// <summary>How many times the configuration was fetched.</summary>
    public int ConfigurationFetches => this.configurationFetches;

    private int configurationFetches;

    /// <summary>Changes the harness's configuration, as an owner's edit does: every open stream says <c>configuration</c>.</summary>
    public void Configure(string version, System.Text.Json.Nodes.JsonObject document)
    {
        this.Configuration = new FetchedConfiguration(version, document);
        foreach (var stream in this.streams)
        {
            stream.Write("configuration");
        }
    }

    /// <summary>Whether <c>/health</c> answers <c>200</c>; otherwise <c>503</c>.</summary>
    public bool Healthy { get; set; } = true;

    /// <summary>The preflights the node reported, in order: each report's body.</summary>
    public ConcurrentQueue<JsonElement> Preflights { get; } = new();

    /// <summary>What a preflight report is answered with instead of <c>204</c>, while it answers one.</summary>
    public Func<HttpResponseMessage?>? PreflightRefusal { get; set; }

    // the catalogues the node reported, in order: each report's body
    public ConcurrentQueue<JsonElement> Catalogues { get; } = new();

    // what a catalogue is answered with instead of 204, while it answers one
    public Func<HttpResponseMessage?>? CatalogueRefusal { get; set; }

    /// <summary>The machine reports the node sent, in order: each report's body (feature 0029).</summary>
    public ConcurrentQueue<JsonElement> MachineReports { get; } = new();

    /// <summary>What a machine report is answered with instead of <c>204</c>, while it answers one.</summary>
    public Func<HttpResponseMessage?>? MachineReportRefusal { get; set; }

    // the steps the node sent, in order: each step's body (protocol 1.14, feature 0087)
    public ConcurrentQueue<JsonElement> Steps { get; } = new();

    // what a step is answered with instead of 204, while it answers one
    public Func<HttpResponseMessage?>? StepRefusal { get; set; }

    // the asks for logs not yet taken, each given once (protocol 1.15, feature 0088)
    public ConcurrentQueue<object> LogsAsks { get; } = new();

    // how many times the node took its asks
    public int LogsTakes => this.logsTakes;

    private int logsTakes;

    // what a take is answered with instead of the asks, while it answers one
    public Func<HttpResponseMessage?>? TakeRefusal { get; set; }

    // the answers the node sent, in order: each answer's body
    public ConcurrentQueue<JsonElement> LogsAnswers { get; } = new();

    // what an answer is answered with instead of 204, while it answers one
    public Func<HttpResponseMessage?>? LogsRefusal { get; set; }

    // Asks the node for logs: each ask is held until taken, and every open stream says logs.
    public void AskForLogs(params object[] asks)
    {
        foreach (var ask in asks)
        {
            this.LogsAsks.Enqueue(ask);
        }

        foreach (var stream in this.streams)
        {
            stream.Write("logs");
        }
    }

    /// <summary>The node's live machine work, by machine id: what <c>/work</c> answers as <c>machines</c>.</summary>
    public ConcurrentDictionary<string, FakeMachineAssignment> MachineAssignments { get; } = new(StringComparer.Ordinal);

    /// <summary>The machine a harness assignment is on when it names none (protocol <c>1.12</c>).</summary>
    public const string DefaultMachine = "3f8e7d6c5b4a49388271605f4e3d2c1b";

    /// <summary>The location a machine is held at when the test holds it nowhere itself.</summary>
    public const string DefaultLocation = "c93af13b7a01449a86dbfab4b3f7b0ec";

    /// <summary>
    /// The machines the node holds, by id, with their locations: what <c>/work</c> answers as <c>held</c> (protocol
    /// <c>1.12</c>, ADR-0076), with every machine its work names and this doesn't, at <see cref="DefaultLocation"/>,
    /// while <see cref="HoldsWhatWorkNames"/>.
    /// </summary>
    public ConcurrentDictionary<string, string> Held { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether a machine the node's work names is held, at <see cref="DefaultLocation"/>, though <see cref="Held"/> doesn't list it.</summary>
    public bool HoldsWhatWorkNames { get; set; } = true;

    /// <summary>Whether <c>/work</c> answers <c>held</c> at all; a platform before protocol <c>1.12</c> doesn't.</summary>
    public bool SendsHeld { get; set; } = true;

    /// <summary>Has the node hold a machine at a location, and every open stream says <c>work</c>.</summary>
    public void Hold(string machine, string location)
    {
        this.Held[machine] = location;
        foreach (var stream in this.streams)
        {
            stream.Write("work");
        }
    }

    /// <summary>Every machine work report taken or refused, in order, as its JSON (feature 0029).</summary>
    public ConcurrentQueue<JsonElement> MachineWorkReports { get; } = new();

    /// <summary>What a machine work report is answered with instead, when set: given the report.</summary>
    public Func<JsonElement, HttpResponseMessage?>? MachineWorkRefusal { get; set; }

    /// <summary>Gives the node machine work: it is answered by <c>/work</c>'s <c>machines</c>, and every open stream says <c>work</c>.</summary>
    public void AssignMachine(FakeMachineAssignment assignment)
    {
        this.MachineAssignments[assignment.Key] = assignment;
        foreach (var stream in this.streams)
        {
            stream.Write("work");
        }
    }

    /// <summary>Asks the node to check itself, as an owner's <em>Check now</em> does: every open stream says <c>preflight</c>.</summary>
    public void AskForPreflight()
    {
        foreach (var stream in this.streams)
        {
            stream.Write("preflight");
        }
    }

    /// <summary>Gives the node work: the assignment is answered by <c>/work</c>, and every open stream says <c>work</c>.</summary>
    public void Assign(FakeAssignment assignment)
    {
        this.Assignments[assignment.Harness] = assignment;
        foreach (var stream in this.streams)
        {
            stream.Write("work");
        }
    }

    /// <summary>Ends every open event stream, as the platform does at a stream's longest life.</summary>
    public void EndStreams()
    {
        foreach (var stream in this.streams)
        {
            stream.End();
        }
    }

    /// <summary>Gives the node a new connection key, as its owner does: the identity it had enrolled is retired (ADR-0260).</summary>
    public void IssueKey(string token)
    {
        this.Token = token;
        this.enrolled = null;
    }

    public static HttpResponseMessage Problem(HttpStatusCode status, string type, string? detail = null) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { type, title = "Refused", status = (int)status, detail }),
                Encoding.UTF8,
                "application/problem+json"),
        };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        this.Paths.Add(path);

        if (this.Unreachable > 0)
        {
            this.Unreachable--;
            throw new HttpRequestException("The platform is not there.");
        }

        // the anonymous health a supervisor's preflight reads (ADR-0329)
        if (path == "/health")
        {
            return new HttpResponseMessage(this.Healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        }

        var parts = path.Trim('/').Split('/');
        if (parts.Length is not (3 or 4 or 5) || parts[0] != this.segment)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        if (parts.Length == 4)
        {
            // a gateway reports its sealing key and the names it holds before each stream (ADR-0273): taken, and nothing kept
            if (parts[2] == "secrets" && parts[3] == "report" && Signed(request, Purposes.SecretsReport))
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            // a supervisor takes the logs asked of it (protocol 1.15, feature 0088)
            if (parts[2] == "logs" && parts[3] == "take" && Signed(request, Purposes.LogsTake))
            {
                return this.TakeLogs();
            }

            // a supervisor reports one of its machines (feature 0029)
            if (parts[2] == "machines" && parts[3] == "report" && Signed(request, Purposes.MachineReport))
            {
                return this.ReportMachine(body);
            }

            return parts[2] == "configuration" && parts[3] == "report" && Signed(request, Purposes.ConfigurationReport)
                ? this.ReportConfiguration(body)
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (parts.Length == 5)
        {
            // a supervisor reports on its machine work (feature 0029, ADR-0044)
            if (parts[2] == "machines" && parts[3] == "work" && parts[4] == "report")
            {
                return Signed(request, Purposes.MachineWorkReport) ? this.ReportMachineWork(body) : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return parts[2] == "work" && Signed(request, parts[4] == "key" ? Purposes.ConnectionKey : Purposes.WorkReport)
                ? parts[4] switch
                {
                    "report" => this.Report(parts[3], body),
                    "key" => this.ReleaseConnectionKey(parts[3], body),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        return parts[2] switch
        {
            "enroll" => this.Enrol(body),
            "storekey" => this.Release(request, Guid.ParseExact(parts[1], "N"), body),
            "heartbeat" => this.Beat(body),
            "goodbye" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "work" when Signed(request, Purposes.Work) => this.Work(),
            "events" when Signed(request, Purposes.Events) => this.Events(),
            "secrets" when Signed(request, Purposes.Secrets) => Json(new { tenant = Tenant, operations = Array.Empty<object>() }),
            "configuration" when Signed(request, Purposes.Configuration) => this.FetchConfiguration(),
            "preflight" when Signed(request, Purposes.Preflight) => this.ReportPreflight(body),
            "catalogue" when Signed(request, Purposes.Catalogue) => this.ReportCatalogue(body),
            "steps" when Signed(request, Purposes.Steps) => this.RecordStep(body),
            "logs" when Signed(request, Purposes.Logs) => this.AnswerLogs(body),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    /// <summary>Whether the request was signed for that purpose; the signature itself is the store key's route's to check.</summary>
    private static bool Signed(HttpRequestMessage request, string purpose) =>
        request.Headers.Contains(SignedRequest.TimestampHeader)
        && request.Headers.Contains(SignedRequest.SignatureHeader)
        && request.Options.TryGetValue(SignedRequestHandler.Purpose, out var named) is var known && (!known || named == purpose);

    private HttpResponseMessage Work()
    {
        var assignments = this.Assignments.Values.Select(assignment => new
        {
            harness = assignment.Harness,
            machine = assignment.Machine ?? DefaultMachine,
            epoch = assignment.Epoch,
            expires_at = DateTimeOffset.UtcNow.AddMinutes(5),
            action = assignment.Action,
            keep_data = assignment.KeepData,
            version = assignment.Version,
            target = new { generation = assignment.Generation, run = assignment.Run },
            custody = assignment.Custody,
            keep_key = assignment.KeepKey,
            key_of = assignment.KeyOf,
        }).ToList();

        var machines = this.MachineAssignments.Values.Select(assignment => new
        {
            machine = assignment.Machine,
            epoch = assignment.Epoch,
            expires_at = DateTimeOffset.UtcNow.AddMinutes(5),
            action = assignment.Action,
            maintenance = assignment.Maintenance,
            size = assignment.Size,
            version = assignment.Version,
        }).ToList();

        if (!this.SendsHeld)
        {
            return Json(new { assignments, machines });
        }

        var held = new Dictionary<string, string>(this.Held, StringComparer.Ordinal);
        if (this.HoldsWhatWorkNames)
        {
            foreach (var named in assignments.Select(each => each.machine).Concat(machines.Select(each => each.machine)))
            {
                held.TryAdd(named, DefaultLocation);
            }
        }

        return Json(new { held = held.Select(each => new { machine = each.Key, location = each.Value }), assignments, machines });
    }

    private HttpResponseMessage ReportMachineWork(byte[] body)
    {
        using var report = JsonDocument.Parse(body);
        var root = report.RootElement.Clone();
        this.MachineWorkReports.Enqueue(root);

        if (this.MachineWorkRefusal?.Invoke(root) is { } refusal)
        {
            return refusal;
        }

        var key = root.GetProperty("machine").GetString()!;
        if (!this.MachineAssignments.TryGetValue(key, out var assignment))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (assignment.Epoch != root.GetProperty("epoch").GetInt32())
        {
            return Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType);
        }

        if (root.TryGetProperty("outcome", out _))
        {
            this.MachineAssignments.TryRemove(key, out _);
        }

        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage ReportPreflight(byte[] body)
    {
        if (this.PreflightRefusal?.Invoke() is { } refusal)
        {
            return refusal;
        }

        using var report = JsonDocument.Parse(body);
        this.Preflights.Enqueue(report.RootElement.Clone());
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage ReportCatalogue(byte[] body)
    {
        if (this.CatalogueRefusal?.Invoke() is { } refusal)
        {
            return refusal;
        }

        using var report = JsonDocument.Parse(body);
        this.Catalogues.Enqueue(report.RootElement.Clone());
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage RecordStep(byte[] body)
    {
        using var step = JsonDocument.Parse(body);
        this.Steps.Enqueue(step.RootElement.Clone());
        return this.StepRefusal?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage TakeLogs()
    {
        Interlocked.Increment(ref this.logsTakes);
        if (this.TakeRefusal?.Invoke() is { } refusal)
        {
            return refusal;
        }

        var asks = new List<object>();
        while (this.LogsAsks.TryDequeue(out var ask))
        {
            asks.Add(ask);
        }

        return Json(new { asks });
    }

    private HttpResponseMessage AnswerLogs(byte[] body)
    {
        using var answer = JsonDocument.Parse(body);
        this.LogsAnswers.Enqueue(answer.RootElement.Clone());
        return this.LogsRefusal?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage ReportMachine(byte[] body)
    {
        using var report = JsonDocument.Parse(body);
        this.MachineReports.Enqueue(report.RootElement.Clone());
        return this.MachineReportRefusal?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage FetchConfiguration()
    {
        Interlocked.Increment(ref this.configurationFetches);
        return this.Configuration is { } configuration
            ? Json(new { version = configuration.Version, document = configuration.Document })
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage ReportConfiguration(byte[] body)
    {
        using var report = JsonDocument.Parse(body);
        this.ConfigurationReports.Enqueue(report.RootElement.Clone());

        return this.Configuration is { } current && report.RootElement.GetProperty("version").GetString() == current.Version
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : Problem(HttpStatusCode.Conflict, ConnectionClient.ConfigurationChangedProblemType);
    }

    private HttpResponseMessage Events()
    {
        // the stream is held before it is counted: a test that waits for StreamsOpened then writes to every stream must
        // find this one among them
        var content = new EventStreamContent();
        this.streams.Add(content);
        content.Write("ready");
        Interlocked.Increment(ref this.streamsOpened);

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private HttpResponseMessage Report(string harness, byte[] body)
    {
        using var report = JsonDocument.Parse(body);
        this.Reports.Enqueue((harness, report.RootElement.Clone()));

        if (this.WorkRefusal?.Invoke(harness) is { } refusal)
        {
            return refusal;
        }

        if (!this.Assignments.TryGetValue(harness, out var assignment))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (assignment.Epoch != report.RootElement.GetProperty("epoch").GetInt32())
        {
            return Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType);
        }

        if (report.RootElement.TryGetProperty("outcome", out _))
        {
            this.Assignments.TryRemove(harness, out _);
        }

        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage ReleaseConnectionKey(string harness, byte[] body)
    {
        if (this.WorkRefusal?.Invoke(harness) is { } refusal)
        {
            return refusal;
        }

        using var ask = JsonDocument.Parse(body);
        if (!this.Assignments.TryGetValue(harness, out var assignment))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (assignment.Epoch != ask.RootElement.GetProperty("epoch").GetInt32())
        {
            return Problem(HttpStatusCode.Conflict, ConnectionClient.AssignmentLostProblemType);
        }

        this.KeyReleases++;
        var ephemeral = Base64Url.DecodeFromChars(ask.RootElement.GetProperty("ephemeral_key").GetString());
        var sealedKey = Hpke.Seal(ephemeral, SealingInfo.ConnectionKey(Tenant, Guid.ParseExact(harness, "N")), [], Encoding.UTF8.GetBytes(this.ConnectionKey));

        return Json(new { sealed_key = Base64Url.EncodeToString(sealedKey), tenant = Tenant });
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private HttpResponseMessage Beat(byte[] body)
    {
        this.Beats++;
        if (body.Length > 0)
        {
            using var beat = JsonDocument.Parse(body);
            this.BeatBodies.Enqueue(beat.RootElement.Clone());
        }

        return this.BeatRefusal?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Enrol(byte[] body)
    {
        this.Enrolments++;
        using (var sent = JsonDocument.Parse(body))
        {
            this.EnrolmentBodies.Enqueue(sent.RootElement.Clone());
        }

        if (this.EnrolRefusal is { } refusal)
        {
            return refusal();
        }

        using var request = JsonDocument.Parse(body);
        if (request.RootElement.GetProperty("enrollment_token").GetString() != this.Token)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        this.enrolled = request.RootElement.GetProperty("public_key").GetString();
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    private HttpResponseMessage Release(HttpRequestMessage request, Guid id, byte[] body)
    {
        this.Releases++;
        if (this.Refusal is { } refusal)
        {
            return refusal();
        }

        if (this.enrolled is null)
        {
            return new HttpResponseMessage(HttpStatusCode.Conflict);
        }

        if (!request.Headers.TryGetValues(SignedRequest.TimestampHeader, out var timestamps)
            || !request.Headers.TryGetValues(SignedRequest.SignatureHeader, out var signatures))
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(this.enrolled), out _);
        var canonical = SignedRequest.Canonical(Purposes.StoreKey, id, long.Parse(timestamps.Single(), System.Globalization.CultureInfo.InvariantCulture), body);
        if (!key.VerifyData(canonical, Base64Url.DecodeFromChars(signatures.Single()), HashAlgorithmName.SHA256, SignedRequest.SignatureFormat))
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        using var ask = JsonDocument.Parse(body);
        var ephemeral = Base64Url.DecodeFromChars(ask.RootElement.GetProperty("ephemeral_key").GetString());
        var sealedKey = Hpke.Seal(ephemeral, SealingInfo.StoreKey(Tenant, id), [], this.StoreKey);

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { sealed_key = Base64Url.EncodeToString(sealedKey), tenant = Tenant }), Encoding.UTF8, "application/json"),
        };
    }
}


/// <summary>One of a supervisor's assignments, as the fake platform holds it: on its machine, or <see cref="FakePlatform.DefaultMachine"/>.</summary>
public sealed record FakeAssignment(
    string Harness,
    int Epoch,
    string Action,
    bool KeepData = true,
    int Generation = 1,
    string Run = "running",
    string? Version = null,
    string? Custody = null,
    bool KeepKey = false,
    string? KeyOf = null,
    string? Machine = null);

/// <summary>A piece of a supervisor's machine work, as the fake platform holds it, by its machine's id (protocol <c>1.12</c>).</summary>
public sealed record FakeMachineAssignment(
    string Machine, int Epoch, string Action, string? Maintenance = "managed", string? Size = null, string? Version = null)
{
    public string Key => this.Machine;
}

/// <summary>A Server-Sent Events response body the test writes events to as it goes, and ends.</summary>
public sealed class EventStreamContent : HttpContent
{
    private readonly System.Threading.Channels.Channel<string> events = System.Threading.Channels.Channel.CreateUnbounded<string>();

    public EventStreamContent()
    {
        this.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
    }

    public void Write(string name) => this.events.Writer.TryWrite(name);

    public void End() => this.events.Writer.TryComplete();

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        await this.SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        await foreach (var name in this.events.Reader.ReadAllAsync(cancellationToken))
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"event: {name}\ndata: {{}}\n\n"), cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
    }

    // read as it is written, not buffered whole, as a real stream's content is
    protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Reading(this.events.Reader));

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    private sealed class Reading(System.Threading.Channels.ChannelReader<string> events) : Stream
    {
        private byte[] pending = [];
        private int offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => this.ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (this.offset >= this.pending.Length)
            {
                if (!await events.WaitToReadAsync(cancellationToken) || !events.TryRead(out var name))
                {
                    if (events.Completion.IsCompleted)
                    {
                        return 0;
                    }

                    continue;
                }

                this.pending = Encoding.UTF8.GetBytes($"event: {name}\ndata: {{}}\n\n");
                this.offset = 0;
            }

            var length = Math.Min(buffer.Length, this.pending.Length - this.offset);
            this.pending.AsMemory(this.offset, length).CopyTo(buffer);
            this.offset += length;
            return length;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}