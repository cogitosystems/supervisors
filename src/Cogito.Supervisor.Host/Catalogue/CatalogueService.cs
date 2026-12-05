using System.Text.Json;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cogito.Supervisor.Host.Catalogue;

// The catalogue as it is now: the configuration over the provider's types in each environment it declares.
public sealed class CatalogueSource(IHarnessProvider provider, CatalogueOptions configured)
{
    public async Task<ComposedCatalogue> ComposeAsync(CancellationToken cancellationToken)
    {
        var types = new Dictionary<string, IReadOnlyList<ProviderType>>(StringComparer.Ordinal);
        foreach (var environment in configured.Environments)
        {
            types[environment.Key] = await provider.TypesAsync(environment.Key, cancellationToken);
        }

        return CatalogueComposer.Compose(configured, types);
    }

    // The preflight's catalogue check (R3): failed when a configured size's type is not the provider's there.
    public async Task<PreflightCheck> CheckAsync(CancellationToken cancellationToken)
    {
        var composed = await this.ComposeAsync(cancellationToken);
        if (composed.Missing.Count > 0)
        {
            return PreflightCheck.Failed(
                CatalogueService.Check,
                $"The provider has no such type for the configured sizes {string.Join(", ", composed.Missing)}: correct them in Catalogue:Environments, or remove them.");
        }

        var sizes = composed.Body.Environments.Sum(environment => environment.Sizes.Count);
        return PreflightCheck.Passed(
            CatalogueService.Check,
            $"It declares {composed.Body.Environments.Count} {(composed.Body.Environments.Count == 1 ? "environment" : "environments")} offering {sizes} {(sizes == 1 ? "size" : "sizes")}.");
    }
}

// Reports the supervisor's catalogue (R4, ADR-0462): once it is enrolled, at start, and again whenever what it composes
// differs from the last it sent, which it checks at every preflight run (the signal) and on the preflight's timer. A
// report that does not send is tried again with the preflight's backoff. A machine-bound environment held by another
// machine, an environment that holds another behaviour for the supervisor's kind (ADR-0012), or a catalogue the platform
// refuses as invalid, is logged as an error and not sent again until the catalogue changes.
public sealed class CatalogueService(
    CatalogueSource source,
    ConnectionClient client,
    IOptions<ConnectionOptions> options,
    CatalogueSignal signal,
    PreflightTimings timings,
    TimeProvider clock,
    ILogger<CatalogueService> logger,
    IRefusalState? refusals = null) : BackgroundService
{
    public const string Check = "catalogue";

    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = options.Value.NodeId;
        if (string.IsNullOrEmpty(nodeId))
        {
            logger.LogError("No NodeId configured; the supervisor's catalogue cannot be reported.");
            return;
        }

        string? sent = null;
        var backoff = InitialBackoff;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (refusals is not null)
                {
                    await refusals.WaitUntilAcceptedAsync(stoppingToken);
                }

                CatalogueBody catalogue;
                try
                {
                    catalogue = (await source.ComposeAsync(stoppingToken)).Body;
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "Supervisor {NodeId}'s catalogue could not be composed.", nodeId);
                    await signal.WaitAsync(timings.Every, clock, stoppingToken);
                    continue;
                }

                var composed = JsonSerializer.Serialize(catalogue, ConnectionJsonContext.Default.CatalogueBody);
                if (composed == sent)
                {
                    await signal.WaitAsync(timings.Every, clock, stoppingToken);
                    continue;
                }

                var result = await client.ReportCatalogueAsync(nodeId, catalogue, stoppingToken);
                switch (result.Outcome)
                {
                    case CatalogueOutcome.Reported:
                        logger.LogInformation(
                            "Supervisor {NodeId} reported its catalogue: {Environments}.",
                            nodeId,
                            string.Join(", ", catalogue.Environments.Select(environment => $"{environment.Key} ({environment.Sizes.Count} sizes)")));
                        break;
                    case CatalogueOutcome.MachineTaken:
                        logger.LogError("Supervisor {NodeId}'s catalogue was refused: {Detail}", nodeId, result.Detail);
                        break;
                    case CatalogueOutcome.WrongKind:
                        logger.LogError("Supervisor {NodeId}'s catalogue was refused for its kind: {Detail}", nodeId, result.Detail);
                        break;
                    case CatalogueOutcome.Invalid:
                        logger.LogError("Supervisor {NodeId}'s catalogue was refused as invalid: {Detail}", nodeId, result.Detail);
                        break;
                    case CatalogueOutcome.Refused:
                        // the heartbeat stops or waits on a refusal; the catalogue is sent again once it is let back in
                        logger.LogWarning("Supervisor {NodeId}'s catalogue was refused: the platform refuses the supervisor.", nodeId);
                        await Task.Delay(backoff, clock, stoppingToken);
                        backoff = Next(backoff);
                        continue;
                    default:
                        // not enrolled yet, or unreachable: again, after a while
                        await Task.Delay(backoff, clock, stoppingToken);
                        backoff = Next(backoff);
                        continue;
                }

                sent = composed;
                backoff = InitialBackoff;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    private static TimeSpan Next(TimeSpan backoff) => backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
}

// Asks the catalogue service to compose again (each preflight run): requests coalesce, as the preflight's do.
public sealed class CatalogueSignal
{
    private readonly PreflightSignal inner = new();

    public void Request() => this.inner.Request();

    public Task<bool> WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken) =>
        this.inner.WaitAsync(timeout, time, cancellationToken);
}
