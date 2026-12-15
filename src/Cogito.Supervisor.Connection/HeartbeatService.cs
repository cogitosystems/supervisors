using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// The connection's lifecycle service. It ensures a keypair exists, then heartbeats on the
/// configured interval. Enrollment is <b>reactive</b>: when the platform reports the
/// record is not yet enrolled, the node enrolls with its token and retries — so a fresh
/// boot, a rebuilt host, or a re-provisioned record all self-heal without inferring
/// enrollment from local state. "Reconnect" is not a concept — the next accepted heartbeat
/// re-establishes presence (ADR-0003). A best-effort goodbye fires on graceful stop.
/// <para>
/// A node the platform <b>refuses</b> (a heartbeat or an enrollment answered <c>403</c>, ADR-0334) exits or waits, by
/// <see cref="ConnectionOptions.OnRefusal"/> (ADR-0333). Exiting ends the host with the refusal's exit code,
/// <see cref="ExitCodes.Disabled"/> (3) when it can be undone and <see cref="ExitCodes.Replaced"/> (5) when it cannot,
/// logging the reason and its remedy; an enrollment refused because the node's environment is of another kind ends it
/// with <see cref="ExitCodes.WrongKind"/>. Waiting sets <see cref="RefusalState"/>, which the node's work pauses on,
/// and asks again after <see cref="ConnectionOptions.RefusedRetry"/>; a refusal for good is not asked about again, and is
/// logged once a day. The next accepted heartbeat clears it. A platform that cannot be reached is never a refusal.
/// </para>
/// <para>
/// A node the platform does not know (<c>404</c>: a wrong id, or one deleted over a day ago, ADR-0335) backs off,
/// doubling, to <see cref="ConnectionOptions.UnknownMaxBackoff"/>.
/// </para>
/// </summary>
public sealed class HeartbeatService : BackgroundService
{
    /// <summary>How often a node waiting on a refusal for good says so in its log.</summary>
    public static readonly TimeSpan FinalRefusalReminder = TimeSpan.FromDays(1);

    private readonly ConnectionClient client;
    private readonly IdentityKey identity;
    private readonly ConnectionOptions options;
    private readonly TimeProvider clock;
    private readonly ILogger<HeartbeatService> logger;
    private readonly IHostApplicationLifetime? lifetime;
    private readonly Action<int> exit;
    private readonly RefusalState refusals;

    // Set once a heartbeat has been accepted, so a graceful stop sends goodbye.
    private volatile bool presenceActive;

    // Whether the host has been reported since the node started or since a beat last failed (ADR-0302).
    private bool hostReported;

    /// <param name="lifetime">The host this node stops when the platform refuses it; with none, only the loop ends.</param>
    /// <param name="exit">Sets the process's exit code when the node stops itself; by default <see cref="Environment.ExitCode"/>.</param>
    /// <param name="refusals">Where a node that waits on a refusal says so, for its work to pause on; by default its own.</param>
    public HeartbeatService(
        ConnectionClient client,
        IdentityKey identity,
        IOptions<ConnectionOptions> options,
        TimeProvider clock,
        ILogger<HeartbeatService> logger,
        IHostApplicationLifetime? lifetime = null,
        Action<int>? exit = null,
        RefusalState? refusals = null)
    {
        this.client = client;
        this.identity = identity;
        this.options = options.Value;
        this.clock = clock;
        this.logger = logger;
        this.lifetime = lifetime;
        this.exit = exit ?? (code => Environment.ExitCode = code);
        this.refusals = refusals ?? new RefusalState();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = this.options.NodeId;
        if (string.IsNullOrEmpty(nodeId))
        {
            this.logger.LogError("No NodeId configured; the node cannot enroll or heartbeat.");
            return;
        }

        try
        {
            await this.RunAsync(nodeId, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown.
        }
    }

    /// <summary>
    /// Beats on the interval; on a "not enrolled" response, enrolls and retries immediately; on a refusal, exits or
    /// waits; on an unknown id, backs off long; on any other failure, backs off before the next attempt.
    /// </summary>
    private async Task RunAsync(string nodeId, CancellationToken cancellationToken)
    {
        var backoff = this.options.InitialBackoff;
        var unknownBackoff = this.options.InitialBackoff;
        while (!cancellationToken.IsCancellationRequested)
        {
            var answer = await this.BeatAsync(nodeId, cancellationToken);
            TimeSpan delay;

            if (answer.Outcome == HeartbeatOutcome.Present)
            {
                this.presenceActive = true;
                this.hostReported = true;
                backoff = this.options.InitialBackoff;
                unknownBackoff = this.options.InitialBackoff;
                delay = this.options.HeartbeatInterval;

                if (this.refusals.Accept())
                {
                    this.logger.LogInformation("Node {NodeId} was accepted by the platform again, and carries on.", nodeId);
                }
            }
            else if (answer.Outcome == HeartbeatOutcome.Refused)
            {
                if (!await this.RefusedAsync(nodeId, answer.Refusal ?? Refusal.Disabled, cancellationToken))
                {
                    return;
                }

                continue;
            }
            else
            {
                // the next beat that is answered reports the host again
                this.hostReported = false;

                var enrolled = answer.Outcome == HeartbeatOutcome.NotEnrolled ? await this.TryEnrollAsync(nodeId, cancellationToken) : null;

                if (enrolled?.Outcome == EnrollOutcome.Enrolled)
                {
                    backoff = this.options.InitialBackoff;
                    delay = TimeSpan.Zero; // enrolled — retry the heartbeat straight away
                }
                else if (enrolled?.Outcome == EnrollOutcome.Refused)
                {
                    if (!await this.RefusedAsync(nodeId, enrolled.Refusal ?? Refusal.Disabled, cancellationToken))
                    {
                        return;
                    }

                    continue;
                }
                else if (enrolled?.Outcome == EnrollOutcome.WrongKind)
                {
                    // the platform's detail says why and what to do (ADR-0339), and the host prints it as it stops
                    if (enrolled.Detail is { Length: > 0 } detail)
                    {
                        this.refusals.RefuseKind(detail);
                        this.Stop(ExitCodes.WrongKind, nodeId, detail.TrimEnd('.'), "it cannot join this environment");
                    }
                    else
                    {
                        this.Stop(ExitCodes.WrongKind, nodeId, "its environment is of another kind", "add it to an environment of its own kind");
                    }

                    return;
                }
                else if (answer.Outcome == HeartbeatOutcome.NotFound)
                {
                    // unknown: a wrong id, or deleted over a day ago (ADR-0335); nothing here can change that soon
                    delay = unknownBackoff;
                    unknownBackoff = Next(unknownBackoff, this.options.UnknownMaxBackoff);
                    this.logger.LogWarning(
                        "Node {NodeId} is unknown to the platform: check its id, or give it a new connection key. It asks again in {Delay}.",
                        nodeId,
                        delay);
                }
                else
                {
                    // NotEnrolled-with-failed-enroll already logged its reason inside TryEnrollAsync.
                    if (answer.Outcome != HeartbeatOutcome.NotEnrolled)
                    {
                        this.LogFailure(answer.Outcome, nodeId);
                    }

                    delay = backoff;
                    backoff = Next(backoff, this.options.MaxBackoff);
                }
            }

            await Task.Delay(delay, this.clock, cancellationToken);
        }
    }

    /// <summary>
    /// The platform refuses this node (ADR-0333, ADR-0334). With <see cref="OnRefusal.Exit"/> it stops, and this answers
    /// <see langword="false"/>. With <see cref="OnRefusal.Wait"/> it says so to its work, then waits: for
    /// <see cref="ConnectionOptions.RefusedRetry"/> before it asks again, answering <see langword="true"/>, or, refused
    /// for good, until it is stopped, saying so once a day.
    /// </summary>
    private async Task<bool> RefusedAsync(string nodeId, Refusal refusal, CancellationToken cancellationToken)
    {
        // no goodbye follows, since the platform would refuse that too, and the next accepted beat reports the host again
        this.presenceActive = false;
        this.hostReported = false;

        // said whether it exits or waits: its work pauses on it, and its host says why it stopped
        this.refusals.Refuse(refusal);

        if (this.options.OnRefusal == OnRefusal.Exit)
        {
            this.Stop(refusal.ExitCode(), nodeId, refusal.Reason(), refusal.Remedy());
            return false;
        }

        if (refusal.IsFinal())
        {
            while (true)
            {
                this.logger.LogError(
                    "Node {NodeId} was refused by the platform for good: {Reason}. It does no work and asks no more; {Remedy}.",
                    nodeId,
                    refusal.Reason(),
                    refusal.Remedy());

                await Task.Delay(FinalRefusalReminder, this.clock, cancellationToken);
            }
        }

        this.logger.LogError(
            "Node {NodeId} was refused by the platform: {Reason}. It does no work, and asks again in {Retry}; it carries on by itself once it is let back in.",
            nodeId,
            refusal.Reason(),
            this.options.RefusedRetry);

        await Task.Delay(this.options.RefusedRetry, this.clock, cancellationToken);
        return true;
    }

    /// <summary>
    /// A beat carries the host only until one is answered after the node started or after a beat failed; the platform
    /// keeps the host it was last sent (ADR-0302).
    /// </summary>
    private async Task<HeartbeatAnswer> BeatAsync(string nodeId, CancellationToken cancellationToken)
    {
        var now = this.clock.GetUtcNow();
        var beat = new SignedBeat(now, this.identity.Sign(nodeId, now));
        if (!this.hostReported)
        {
            var host = this.client.Connector.Host;
            beat = beat with
            {
                Os = host.Os,
                Architecture = host.Architecture,
                Version = this.options.ReportedVersion ?? host.Version,
                Build = host.Build,
                KeySource = host.KeySource,
                KeyProtection = host.KeyProtection,
                Deployment = host.Deployment,
            };
        }

        return await this.client.HeartbeatDetailedAsync(nodeId, beat, cancellationToken);
    }

    /// <summary>
    /// Attempts enrollment when the platform reports the record is not enrolled. Answers how the
    /// platform took it, or <see langword="null"/>, having logged why, when no token is configured or
    /// the platform rejects it or cannot be reached.
    /// </summary>
    private async Task<EnrollAnswer?> TryEnrollAsync(string nodeId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(this.options.EnrollmentToken))
        {
            this.logger.LogWarning(
                "Node {NodeId} is not enrolled and no enrollment token is configured.", nodeId);
            return null;
        }

        try
        {
            var answer = await this.client.EnrollDetailedAsync(
                nodeId, this.options.EnrollmentToken, this.identity.PublicKeySpki, cancellationToken);

            if (answer.Outcome == EnrollOutcome.Enrolled)
            {
                this.logger.LogInformation("Node {NodeId} enrolled.", nodeId);
            }

            return answer;
        }
        catch (EnrollmentException ex)
        {
            this.logger.LogError(ex,
                "Enrollment for node {NodeId} was rejected; re-issue a token to recover.", nodeId);
            return null;
        }
        catch (HttpRequestException ex)
        {
            this.logger.LogWarning(ex, "Enrollment for node {NodeId} could not reach the platform.", nodeId);
            return null;
        }
    }

    /// <summary>
    /// The platform refuses this node, so it stops rather than keep asking (ADR-0255, ADR-0333): the reason and the
    /// exit code are logged, the process's exit code is set, and the host is asked to stop. No goodbye follows, since the
    /// platform would refuse that too.
    /// </summary>
    private void Stop(int exitCode, string nodeId, string reason, string remedy)
    {
        this.logger.LogError(
            "Node {NodeId} was refused by the platform: {Reason}. It is stopping with exit code {ExitCode}; {Remedy}.",
            nodeId,
            reason,
            exitCode,
            remedy);

        this.presenceActive = false;
        this.exit(exitCode);
        this.lifetime?.StopApplication();
    }

    private void LogFailure(HeartbeatOutcome outcome, string nodeId)
    {
        switch (outcome)
        {
            case HeartbeatOutcome.Rejected:
                this.logger.LogWarning(
                    "Heartbeat for node {NodeId} was rejected (signature or clock skew).", nodeId);
                break;
            default:
                this.logger.LogWarning(
                    "Heartbeat for node {NodeId} could not reach the platform.", nodeId);
                break;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        var nodeId = this.options.NodeId;
        if (!string.IsNullOrEmpty(nodeId) && this.presenceActive)
        {
            try
            {
                var now = this.clock.GetUtcNow();
                var beat = new SignedBeat(now, this.identity.Sign(nodeId, now));
                await this.client.GoodbyeAsync(nodeId, beat, cancellationToken);
                this.logger.LogInformation("Node {NodeId} sent goodbye.", nodeId);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Best-effort goodbye for node {NodeId} did not complete.", nodeId);
            }
        }

        await base.StopAsync(cancellationToken);
    }

    private static TimeSpan Next(TimeSpan current, TimeSpan max)
    {
        var doubled = current * 2;
        return doubled < max ? doubled : max;
    }
}
