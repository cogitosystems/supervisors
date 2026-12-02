namespace Cogito.Supervisor.Providers.Setup;

// A bundle in hand on the machine the launcher runs on: its file, and whether it was downloaded, and so is deleted once installed.
public sealed record Bundle(string Path, bool Downloaded);

// Where a version's bundle comes from for the machine the launcher runs on (ADR-0342, ADR-0471): the local provider's
// releases or folder, or the VM itself fetching the assignment's bundle. Nothing in a bundle is checked by the
// supervisor beyond its hash: the launcher checks its signature before anything in it runs (ADR-0282).
public interface IBundleSource
{
    // WorkFailedException: There is no bundle of version for the machine, or it could not be fetched.
    Task<Bundle> GetAsync(IWorkReporter work, string version, CancellationToken cancellationToken);

    // A bundle installed is not needed again: a download is deleted, and a folder's file kept.
    Task InstalledAsync(Bundle bundle, CancellationToken cancellationToken);
}
