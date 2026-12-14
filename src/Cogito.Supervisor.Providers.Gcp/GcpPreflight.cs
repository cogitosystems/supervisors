namespace Cogito.Supervisor.Providers.Gcp;

// The gcp provider's own checks (R17, ADR-0329), beside the ones every provider shares: each reads, lists or tests,
// changes nothing, and is given 10 seconds.
internal sealed class GcpPreflight(IGcpCloud cloud, GcpOptions options, CatalogueOptions catalogue, GcpSizes sizes, TimeProvider time)
{
    public const string Identity = "gcp-identity";

    public const string Permissions = "gcp-permissions";

    public const string Regions = "gcp-regions";

    public const string Sizes = "gcp-sizes";

    public const string OsLogin = "gcp-oslogin";

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // What the provider does in its project (Design, ADR-0069): make, power, read and delete its VMs and their disks in
    // the VPC cogito's subnets, read their host keys and serial ports (#44), make its regions' routers and NAT, list zones
    // and types, log in to its VMs as root through OS Login, read the project's number, and keep its store and its
    // harnesses' keys. Debian's image is public, so using it needs nothing of the project.
    public static readonly IReadOnlyList<string> Needed =
    [
        "compute.instances.create",
        "compute.instances.get",
        "compute.instances.list",
        "compute.instances.start",
        "compute.instances.stop",
        "compute.instances.delete",
        "compute.instances.setMetadata",
        "compute.instances.setLabels",
        "compute.instances.setTags",
        "compute.instances.getGuestAttributes",
        "compute.instances.getSerialPortOutput",
        "compute.instances.osAdminLogin",
        "compute.disks.create",
        "compute.subnetworks.use",
        "compute.routers.create",
        "compute.routers.get",
        "compute.routers.update",
        "compute.networks.get",
        "compute.regions.list",
        "compute.zones.list",
        "compute.machineTypes.list",
        "resourcemanager.projects.get",
        "secretmanager.secrets.create",
        "secretmanager.secrets.get",
        "secretmanager.secrets.list",
        "secretmanager.secrets.delete",
        "secretmanager.versions.add",
        "secretmanager.versions.access",
        "secretmanager.versions.list",
        "secretmanager.versions.destroy",
    ];

    public async Task<IReadOnlyList<PreflightCheck>> RunAsync(CancellationToken cancellationToken)
    {
        var identity = await this.CheckAsync(Identity, this.IdentityAsync, cancellationToken);
        if (identity.Status == PreflightStatus.Failed)
        {
            // every other check asks GCP as the service account, which has no credentials
            var notChecked = $"Not checked: the supervisor has no Google Cloud credentials ({Identity}).";
            return
            [
                identity,
                PreflightCheck.Failed(Permissions, notChecked),
                PreflightCheck.Failed(Regions, notChecked),
                PreflightCheck.Failed(Sizes, notChecked),
                PreflightCheck.Failed(OsLogin, notChecked),
            ];
        }

        return
        [
            identity,
            await this.CheckAsync(Permissions, this.PermissionsAsync, cancellationToken),
            await this.CheckAsync(Regions, this.RegionsAsync, cancellationToken),
            await this.CheckAsync(Sizes, this.SizesAsync, cancellationToken),
            await this.CheckAsync(OsLogin, this.OsLoginAsync, cancellationToken),
        ];
    }

    private async Task<PreflightCheck> IdentityAsync(CancellationToken cancellationToken)
    {
        var account = await cloud.ServiceAccountAsync(cancellationToken);
        var number = await cloud.ProjectNumberAsync(cancellationToken);
        return PreflightCheck.Passed(Identity, $"The supervisor is {account}, in the project {options.Project} ({number}).");
    }

    private async Task<PreflightCheck> PermissionsAsync(CancellationToken cancellationToken)
    {
        var missing = await cloud.MissingPermissionsAsync(Needed, cancellationToken);
        return missing.Count == 0
            ? PreflightCheck.Passed(Permissions, $"The service account may make, reach and remove its VMs, routers and NAT in {options.Project}, and keep its store and its harnesses' keys.")
            : PreflightCheck.Failed(
                Permissions,
                $"The service account lacks {string.Join(", ", missing)} on {options.Project}: grant it the roles deploy/gcp's template grants (ADR-0069).");
    }

    private async Task<PreflightCheck> RegionsAsync(CancellationToken cancellationToken)
    {
        var unknown = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            if (!await cloud.IsRegionAsync(environment.Region!, cancellationToken))
            {
                unknown.Add(environment.Region!);
            }
        }

        return unknown.Count == 0
            ? PreflightCheck.Passed(Regions, $"Each environment is a Compute Engine region: {string.Join(", ", catalogue.Environments.Select(environment => environment.Region!))}.")
            : PreflightCheck.Failed(
                Regions,
                $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a region" : "are not regions")} of Compute Engine: an environment's Region is a region's name, such as europe-west6 (gcloud compute regions list).");
    }

    // R17: each listed type offered in an UP zone of its region.
    private async Task<PreflightCheck> SizesAsync(CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            foreach (var size in environment.Sizes)
            {
                if (await sizes.TypeAsync(environment.Region!, size.Type, cancellationToken) is null)
                {
                    missing.Add($"{size.Type} in {environment.Region!}");
                }
            }
        }

        return missing.Count == 0
            ? PreflightCheck.Passed(Sizes, "Compute Engine offers every type listed in a zone of its region.")
            : PreflightCheck.Failed(
                Sizes,
                $"No zone offers {string.Join(", ", missing)}: list types a zone of the region offers (gcloud compute machine-types list --filter=\"zone~^<region>-\") (ADR-0034).");
    }

    private async Task<PreflightCheck> OsLoginAsync(CancellationToken cancellationToken)
    {
        // OS Login makes a service account's POSIX user at the first key it registers, before its first login (#67)
        var user = await cloud.LoginUserAsync(cancellationToken);
        return PreflightCheck.Passed(
            OsLogin,
            user is null
                ? "OS Login reads the service account's profile; it makes its user when the supervisor first registers a login key."
                : $"OS Login knows the service account, as the user {user}.");
    }

    // A check given its 10 seconds; what GCP refused, or its silence, is the check's failure.
    private async Task<PreflightCheck> CheckAsync(string name, Func<CancellationToken, Task<PreflightCheck>> check, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(Limit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            return await check(linked.Token).WaitAsync(Limit, time, cancellationToken);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            return PreflightCheck.Failed(name, $"Google Cloud did not answer within {Limit.TotalSeconds:0} seconds.");
        }
        catch (WorkFailedException exception)
        {
            return PreflightCheck.Failed(name, exception.Message);
        }
    }
}
