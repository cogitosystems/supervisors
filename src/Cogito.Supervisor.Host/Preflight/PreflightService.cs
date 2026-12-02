using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Host.Preflight;

/// <summary>How often the supervisor runs its preflight on its own timer (ADR-0329): <c>Preflight:Every</c>, 15 minutes by default.</summary>
public sealed record PreflightTimings(TimeSpan Every)
{
    public static readonly TimeSpan DefaultEvery = TimeSpan.FromMinutes(15);

    /// <summary>Where <see cref="Every"/> is read from configuration.</summary>
    public const string EveryKey = "Preflight:Every";
}

/// <summary>
/// Runs the preflight and reports it to the platform (R4, ADR-0329): once the host starts, every
/// <see cref="PreflightTimings.Every"/>, and whenever <see cref="PreflightSignal"/> asks (the stream's
/// <c>preflight</c>, an action reported <c>failed</c>), runs asked for while one is under way coalescing into one more.
/// The first run waits for the supervisor to be enrolled: while the platform says it is not, or cannot be reached, it is
/// run again after a backoff. Any later report that does not send is logged and not sent again until the next run. The
/// platform decides what the report means; the supervisor decides nothing from it. While the platform refuses the
/// supervisor and it waits (<see cref="IRefusalState"/>, ADR-0333) nothing is run or reported.
/// </summary>
public sealed class PreflightService(
    SupervisorPreflight preflight,
    ConnectionClient client,
    IOptions<ConnectionOptions> options,
    PreflightSignal signal,
    PreflightTimings timings,
    TimeProvider clock,
    ILogger<PreflightService> logger,
    IRefusalState? refusals = null) : BackgroundService
{
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = options.Value.NodeId;
        if (string.IsNullOrEmpty(nodeId))
        {
            logger.LogError("No NodeId configured; the supervisor's preflight cannot be reported.");
            return;
        }

        try
        {
            // the run at start, until the platform takes it or refuses it for good
            var backoff = InitialBackoff;
            while (await this.RunAsync(nodeId, stoppingToken) is PreflightReportOutcome.NotEnrolled or PreflightReportOutcome.Unreachable)
            {
                await Task.Delay(backoff, clock, stoppingToken);
                backoff = backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var asked = await signal.WaitAsync(timings.Every, clock, stoppingToken);
                logger.LogDebug("Supervisor {NodeId} runs its preflight: {Reason}.", nodeId, asked ? "it was asked to" : "its timer");
                await this.RunAsync(nodeId, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>Runs the checks and reports them, answering how the platform took the report.</summary>
    private async Task<PreflightReportOutcome> RunAsync(string nodeId, CancellationToken cancellationToken)
    {
        // a supervisor the platform refuses, waiting to be let back in, reports nothing (ADR-0333)
        if (refusals is not null)
        {
            await refusals.WaitUntilAcceptedAsync(cancellationToken);
        }

        IReadOnlyList<PreflightCheck> checks;
        PreflightReportOutcome outcome;
        try
        {
            // the host's connection made the identity key as it started, so the store must hold it by now
            checks = await preflight.RunAsync(identityExpected: true, cancellationToken);
            outcome = await client.ReportPreflightAsync(
                nodeId,
                [.. checks.Select(check => new PreflightCheckBody(check.Name, check.StatusName, check.Message))],
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // one run that goes wrong ends neither this service nor the host: the next run tries again
            logger.LogWarning(exception, "Supervisor {NodeId}'s preflight could not be run and reported.", nodeId);
            return PreflightReportOutcome.Unreachable;
        }

        if (outcome == PreflightReportOutcome.Taken)
        {
            logger.LogInformation(
                "Supervisor {NodeId} reported its preflight: {Outcome}.",
                nodeId,
                PreflightCheck.Names.Of(checks.Select(check => check.Status).DefaultIfEmpty(PreflightStatus.Passed).Max()));
        }
        else
        {
            logger.LogWarning("Supervisor {NodeId}'s preflight was not reported: the platform answered {Outcome}.", nodeId, outcome);
        }

        return outcome;
    }
}
