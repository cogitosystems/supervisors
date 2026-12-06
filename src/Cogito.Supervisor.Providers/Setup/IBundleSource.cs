namespace Cogito.Supervisor.Providers.Setup;

// A bundle in hand on the machine the launcher runs on: its file, and the launcher contracts its manifest says its Setup
// speaks (ADR-0062), or null where that isn't known: a bundle before the field, or one the supervisor doesn't hold.
public sealed record Bundle(string Path, IReadOnlyList<string>? LauncherContracts = null);

// Where the assignment's bundle comes from for the machine the launcher runs on (ADR-0019): for local, downloaded from
// the address the assignment names and checked against its SHA-256. Nothing else in a bundle is checked by the
// supervisor: the launcher checks its signature before anything in it runs (cogito2 ADR-0282).
public interface IBundleSource
{
    // WorkFailedException: There is no bundle of version for the machine, or it could not be fetched.
    Task<Bundle> GetAsync(IWorkReporter work, string version, CancellationToken cancellationToken);

    // Setup has installed or upgraded from the bundle, or failed to: it is not needed again, and is deleted.
    Task InstalledAsync(Bundle bundle, CancellationToken cancellationToken);
}
