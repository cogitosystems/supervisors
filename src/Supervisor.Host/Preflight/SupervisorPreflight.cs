using Cogito.Supervisor.Host.Catalogue;
using Cogito.Supervisor.Host.Providers;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Preflight;

/// <summary>
/// The supervisor's preflight (R1, R2, ADR-0329): the checks every provider shares, then its provider's, one after
/// another, each bounded at <see cref="Bound"/>. A check that throws is <c>failed</c> with the exception's message, and
/// one that does not finish in time is <c>failed</c> saying so; the others still run. It changes nothing.
/// </summary>
/// <param name="platform">The platform's address, once the supervisor has a connection.</param>
/// <param name="identity">Reads the supervisor's identity key from where it is kept, its store or beside it.</param>
public sealed class SupervisorPreflight(
    IHarnessProvider provider,
    string dataDirectory,
    Func<Uri?> platform,
    Func<string?> identity,
    IPreflightMachine machine,
    HttpClient http,
    TimeProvider time,
    ILogger<SupervisorPreflight> logger,
    CatalogueSource? catalogue = null,
    CatalogueSignal? catalogueChanged = null)
{
    /// <summary>How long one check, or the provider's checks together, may take.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    /// <summary>Whether any check failed.</summary>
    public static bool AnyFailed(IEnumerable<PreflightCheck> checks) => checks.Any(check => check.Status == PreflightStatus.Failed);

    /// <summary>
    /// Runs every check and answers them in order. <paramref name="identityExpected"/> says the supervisor has connected,
    /// so its store must hold its identity key.
    /// </summary>
    public async Task<IReadOnlyList<PreflightCheck>> RunAsync(bool identityExpected, CancellationToken cancellationToken)
    {
        var checks = new List<PreflightCheck>
        {
            await this.BoundAsync(SharedChecks.Platform, token => SharedChecks.PlatformAsync(http, platform(), token), cancellationToken),
            await this.BoundAsync(SharedChecks.SecretStore, _ => Task.Run(() => SharedChecks.SecretStoreHolds(identity, identityExpected), CancellationToken.None), cancellationToken),
            await this.BoundAsync(SharedChecks.Disk, _ => Task.Run(() => SharedChecks.FreeSpace(machine, dataDirectory), CancellationToken.None), cancellationToken),
            await this.BoundAsync(SharedChecks.DataFolder, _ => Task.Run(() => SharedChecks.DataFolderWritable(machine, dataDirectory), CancellationToken.None), cancellationToken),
        };

        checks.AddRange(await this.ProvidersAsync(cancellationToken));

        // the catalogue it declares (R3): a configured size the provider has no type for fails it, and every run asks the
        // catalogue service to compare it with the last it sent (R4)
        if (catalogue is not null)
        {
            checks.Add(await this.BoundAsync(CatalogueService.Check, catalogue.CheckAsync, cancellationToken));
            catalogueChanged?.Request();
        }

        foreach (var check in checks)
        {
            logger.Log(
                check.Status == PreflightStatus.Passed ? LogLevel.Information : LogLevel.Warning,
                "Preflight {Check}: {Status}, {Message}",
                check.Name,
                check.StatusName,
                check.Message);
        }

        return checks;
    }

    private async Task<PreflightCheck> BoundAsync(string name, Func<CancellationToken, Task<PreflightCheck>> check, CancellationToken cancellationToken)
    {
        var checks = await this.BoundAllAsync(name, async token => (IReadOnlyList<PreflightCheck>)[await check(token)], cancellationToken);
        return checks[0];
    }

    private Task<IReadOnlyList<PreflightCheck>> ProvidersAsync(CancellationToken cancellationToken) =>
        this.BoundAllAsync(provider.Kind, provider.PreflightAsync, cancellationToken);

    /// <summary>Runs the checks within <see cref="Bound"/>; a timeout or an exception is one failed check named <paramref name="name"/>.</summary>
    private async Task<IReadOnlyList<PreflightCheck>> BoundAllAsync(
        string name,
        Func<CancellationToken, Task<IReadOnlyList<PreflightCheck>>> checks,
        CancellationToken cancellationToken)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            return await checks(bounded.Token).WaitAsync(Bound, time, cancellationToken);
        }
        catch (TimeoutException)
        {
            // whatever it waits on is told to stop; its answer, if it ever comes, is not waited for
            await bounded.CancelAsync();
            return [TimedOut(name)];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [TimedOut(name)];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [PreflightCheck.Failed(name, exception.Message)];
        }
    }

    private static PreflightCheck TimedOut(string name) =>
        PreflightCheck.Failed(name, $"It did not finish within {Bound.TotalSeconds:0} s: something it waits on does not answer.");
}
