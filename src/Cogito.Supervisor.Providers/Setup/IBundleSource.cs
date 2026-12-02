namespace Cogito.Supervisor.Providers.Setup;

// A bundle in hand on the machine the launcher runs on: its file.
public sealed record Bundle(string Path);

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
