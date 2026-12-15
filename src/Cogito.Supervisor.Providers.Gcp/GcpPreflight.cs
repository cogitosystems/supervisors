namespace Cogito.Supervisor.Providers.Gcp;

// The gcp provider's own checks (R17, ADR-0329), beside the ones every provider shares: each reads, lists or tests,
// changes nothing, and is given 10 seconds.
internal sealed class GcpPreflight(IGcpCloud cloud, GcpOptions options, CatalogueOptions catalogue, GcpSizes sizes, TimeProvider time)
{
    public const string Identity = "gcp-identity";

    public const string Permissions = "gcp-permissions";

    public const string Regions = "gcp-regions";

    public const string Sizes = "gcp-sizes";

    public const string Quota = "gcp-quota";

    public const string OsLogin = "gcp-oslogin";

    // Feature 0075 R4: the quotas every type is held to beside its series' own: the region's total, where its series has
    // none of its own, and the project's.
    public const string RegionalQuota = "CPUS";

    public const string ProjectQuota = "CPUS_ALL_REGIONS";

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // What the provider does in its project (Design, ADR-0069): make, power, read and delete its VMs and their disks in
    // the VPC cogito's subnets, read their host keys and serial ports (#44), make its regions' routers and NAT, list zones
    // and types and their quotas (feature 0075), log in to its VMs as root through OS Login, read the project's number, and
    // keep its store and its harnesses' keys. Debian's image is public, so using it needs nothing of the project.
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
        "compute.regions.get",
        "compute.regions.list",
        "compute.zones.list",
        "compute.machineTypes.list",
        "compute.projects.get",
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
                PreflightCheck.Failed(Quota, notChecked),
                PreflightCheck.Failed(OsLogin, notChecked),
            ];
        }

        return
        [
            identity,
            await this.CheckAsync(Permissions, this.PermissionsAsync, cancellationToken),
            await this.CheckAsync(Regions, this.RegionsAsync, cancellationToken),
            await this.CheckAsync(Sizes, this.SizesAsync, cancellationToken),
            await this.CheckAsync(Quota, this.QuotaAsync, cancellationToken),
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

    // Feature 0075 R4: room for one more VM of each listed type, each alone, under its series' own quota where the region
    // has one, otherwise the region's CPUS, and under the project's CPUS_ALL_REGIONS. A type no zone offers is gcp-sizes'.
    private async Task<PreflightCheck> QuotaAsync(CancellationToken cancellationToken)
    {
        var noRoom = new List<string>();
        IReadOnlyList<GcpQuota>? project = null;
        foreach (var environment in catalogue.Environments)
        {
            var region = environment.Region!;
            IReadOnlyList<GcpQuota>? regional = null;
            foreach (var size in environment.Sizes)
            {
                if (await sizes.TypeAsync(region, size.Type, cancellationToken) is not { } offered)
                {
                    continue;
                }

                regional ??= await cloud.RegionQuotasAsync(region, cancellationToken);
                project ??= await cloud.ProjectQuotasAsync(cancellationToken);
                var vcpu = offered.Type.Specification.Vcpu;
                var held = new[]
                {
                    Find(regional, SeriesQuotaOf(offered.Type.Type)) ?? Find(regional, RegionalQuota),
                    Find(project, ProjectQuota),
                };
                if (held.FirstOrDefault(quota => quota is not null && quota.Limit - quota.Usage < vcpu) is { } full)
                {
                    noRoom.Add($"{size.Type} in {region} ({vcpu} vCPUs; {full.Metric}: {Number(full.Usage)} of {Number(full.Limit)} used)");
                }
            }
        }

        return noRoom.Count == 0
            ? PreflightCheck.Passed(Quota, "The project's vCPU quotas leave room for one more VM of every type listed.")
            : PreflightCheck.Failed(
                Quota,
                $"The project's vCPU quotas leave no room for {string.Join(", ", noRoom)}: ask Google Cloud for more (IAM & Admin → Quotas & System Limits in the console, or gcloud beta quotas preferences create), as deploy/gcp/README.md says.");

        static GcpQuota? Find(IReadOnlyList<GcpQuota> quotas, string metric) =>
            quotas.FirstOrDefault(quota => string.Equals(quota.Metric, metric, StringComparison.OrdinalIgnoreCase));
    }

    // Feature 0075 R4: a type's series' quota, its name up to its first '-', as N2_CPUS for n2-standard-2.
    internal static string SeriesQuotaOf(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var dash = type.IndexOf('-', StringComparison.Ordinal);
        return $"{(dash < 0 ? type : type[..dash]).ToUpperInvariant()}_CPUS";
    }

    // A quota's usage or limit: whole where it is whole, as vCPUs always are, otherwise to one decimal.
    private static string Number(double value) =>
        value == Math.Floor(value)
            ? value.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
            : value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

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
