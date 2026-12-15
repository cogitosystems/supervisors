using System.Net.Http.Headers;
using Cogito.Supervisor.Secrets.Gcp;
using Google.Cloud.Compute.V1;
using Google.Cloud.OsLogin.Common;
using Google.Cloud.OsLogin.V1;
using Google.Cloud.ResourceManager.V3;
using ProjectName = Google.Api.Gax.ResourceNames.ProjectName;
using ProjectsClient = Google.Cloud.ResourceManager.V3.ProjectsClient;
using Google.Cloud.SecretManager.V1;
using Google.LongRunning;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using ComputeOperation = Google.Cloud.Compute.V1.Operation;
using Metadata = Google.Cloud.Compute.V1.Metadata;

namespace Cogito.Supervisor.Providers.Gcp;

// IGcpCloud over Google's clients, as the Application Default Credentials: the service account of the supervisor's
// worker pool, read from the metadata server (ADR-0069, ADR-0071). Proven by Procedure G, not by tests here.
internal sealed class GoogleGcpCloud(GcpOptions options, ILogger logger) : IGcpCloud
{
    public const string Network = "cogito";

    // Feature 0061 R12: a machine's VM is labelled cogito-machine=<id> and carries the network tag cogito-machine, which
    // the template's SSH rule targets.
    public const string MachineTag = GcpProvider.MachineLabel;

    // The metadata server, which names the service account the supervisor runs as.
    public static readonly Uri MetadataServer = new("http://metadata.google.internal/computeMetadata/v1/");

    // R5: the boot disk's size; the catalogue reports it.
    public const int DiskGib = 64;

    // #44: how much of the end of a serial port's output is kept: the console's last lines, where the boot and the guest
    // agent wrote, the startup script's output among them.
    private const int SerialPortTail = 64 * 1024;

    // R2 (feature 0080, ADR-0089): a VM's metadata. OS Login, the guest attributes its host keys are published in, and the
    // bootstrap as the startup script, which Google's guest agent runs as root at every boot (the script itself runs once
    // to done). Debian's GCP images carry no cloud-init, so no user-data is set.
    internal static Metadata MetadataOf(VmRequest request) => new()
    {
        Items =
        {
            new Items { Key = "enable-oslogin", Value = "TRUE" },
            new Items { Key = "enable-guest-attributes", Value = "TRUE" },
            new Items { Key = "startup-script", Value = request.Startup },
        },
    };

    // ADR-0072: what Compute Engine says when a zone has no capacity for a type now.
    private static readonly string[] CapacityCodes = ["ZONE_RESOURCE_POOL_EXHAUSTED", "ZONE_RESOURCE_POOL_EXHAUSTED_WITH_DETAILS"];

    private static readonly TimeSpan StatePoll = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan StateTimeout = TimeSpan.FromMinutes(10);

    private readonly Lazy<InstancesClient> instances = new(InstancesClient.Create);
    private readonly Lazy<ZonesClient> zones = new(ZonesClient.Create);
    private readonly Lazy<RegionsClient> regions = new(RegionsClient.Create);
    private readonly Lazy<MachineTypesClient> machineTypes = new(MachineTypesClient.Create);
    private readonly Lazy<NetworksClient> networks = new(NetworksClient.Create);
    private readonly Lazy<RoutersClient> routers = new(RoutersClient.Create);
    private readonly Lazy<ImagesClient> images = new(ImagesClient.Create);
    private readonly Lazy<OsLoginServiceClient> osLogin = new(OsLoginServiceClient.Create);
    private readonly Lazy<ProjectsClient> projects = new(ProjectsClient.Create);
    private readonly Lazy<Google.Cloud.Compute.V1.ProjectsClient> computeProjects = new(Google.Cloud.Compute.V1.ProjectsClient.Create);
    private readonly Lazy<GoogleSecretManager> secrets = new(GoogleSecretManager.Create);

    private string? account;

    private string Project => options.Project;

    public async Task<string> ServiceAccountAsync(CancellationToken ct)
    {
        if (this.account is { } known)
        {
            return known;
        }

        using var http = new HttpClient { BaseAddress = MetadataServer, Timeout = TimeSpan.FromSeconds(5) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "instance/service-accounts/default/email");
        request.Headers.Add("Metadata-Flavor", "Google");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        try
        {
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return this.account = (await response.Content.ReadAsStringAsync(ct)).Trim();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new WorkFailedException(
                $"The metadata server names no service account ({ex.Message}): the supervisor runs in Google Cloud, as the service account deploy/gcp's template makes (ADR-0071).");
        }
    }

    public Task<string> ProjectNumberAsync(CancellationToken ct) =>
        Guard("reading the project", async () =>
        {
            var project = await this.projects.Value.GetProjectAsync(ProjectName.FromProject(this.Project), ct);
            return project.Name["projects/".Length..];
        });

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) =>
        Guard($"reading the region {region}", async () =>
        {
            try
            {
                await this.regions.Value.GetAsync(this.Project, region, ct);
                return true;
            }
            catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument)
            {
                return false;
            }
        });

    // Feature 0075 R4: from regions.get; none for a region Compute Engine doesn't know.
    public Task<IReadOnlyList<GcpQuota>> RegionQuotasAsync(string region, CancellationToken ct) =>
        Guard($"reading {region}'s quotas", async () =>
        {
            try
            {
                var read = await this.regions.Value.GetAsync(this.Project, region, ct);
                return (IReadOnlyList<GcpQuota>)[.. read.Quotas.Select(quota => new GcpQuota(quota.Metric, quota.Usage, quota.Limit))];
            }
            catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument)
            {
                return [];
            }
        });

    // Feature 0075 R4: from projects.get, CPUS_ALL_REGIONS among them.
    public Task<IReadOnlyList<GcpQuota>> ProjectQuotasAsync(CancellationToken ct) =>
        Guard("reading the project's quotas", async () =>
        {
            var read = await this.computeProjects.Value.GetAsync(this.Project, ct);
            return (IReadOnlyList<GcpQuota>)[.. read.Quotas.Select(quota => new GcpQuota(quota.Metric, quota.Usage, quota.Limit))];
        });

    public Task<IReadOnlyList<GcpZone>> ZonesAsync(string region, CancellationToken ct) =>
        Guard($"listing {region}'s zones", async () =>
        {
            var found = new List<GcpZone>();
            await foreach (var zone in this.zones.Value.ListAsync(new ListZonesRequest { Project = this.Project }).WithCancellation(ct))
            {
                if (LastPart(zone.Region) == region)
                {
                    found.Add(new GcpZone(zone.Name, zone.Status == "UP"));
                }
            }

            return (IReadOnlyList<GcpZone>)[.. found.OrderBy(zone => zone.Name, StringComparer.Ordinal)];
        });

    // R3: each type offered in an UP zone of the region and not deprecated, x86 or Arm. Each zone is listed on its own,
    // together: every zone's types at once are tens of thousands, longer to read than a preflight check's 10 s (#65).
    public async Task<IReadOnlyList<GcpType>> TypesAsync(string region, CancellationToken ct)
    {
        var up = (await this.ZonesAsync(region, ct)).Where(zone => zone.Up).Select(zone => zone.Name).ToList();
        if (up.Count == 0)
        {
            return [];
        }

        return await Guard($"listing {region}'s machine types", async () =>
        {
            var zones = await Task.WhenAll(up.Select(async zone =>
            {
                var types = new List<MachineType>();
                var request = new ListMachineTypesRequest { Project = this.Project, Zone = zone };
                await foreach (var type in this.machineTypes.Value.ListAsync(request).WithCancellation(ct))
                {
                    types.Add(type);
                }

                return (Zone: zone, Types: types);
            }));

            var offered = new Dictionary<string, (MachineType Type, SortedSet<string> Zones)>(StringComparer.Ordinal);
            foreach (var (zone, types) in zones)
            {
                foreach (var type in types.Where(type => type.Deprecated is null || string.IsNullOrEmpty(type.Deprecated.State)))
                {
                    if (!offered.TryGetValue(type.Name, out var held))
                    {
                        offered[type.Name] = held = (type, new SortedSet<string>(StringComparer.Ordinal));
                    }

                    held.Zones.Add(zone);
                }
            }

            return (IReadOnlyList<GcpType>)
            [
                .. offered.Values
                    .OrderBy(held => held.Type.Name, StringComparer.Ordinal)
                    .Select(held => new GcpType(
                        new ProviderType(held.Type.Name, new SizeSpecification(held.Type.GuestCpus, held.Type.MemoryMb, DiskGib, null, ArchitectureOf(held.Type.Architecture, held.Type.Name), "linux")),
                        [.. held.Zones])),
            ];
        });
    }

    public Task<MachineVm?> FindAsync(string region, string machine, CancellationToken ct) =>
        Guard($"finding {GcpProvider.NameOf(machine)} in {region}", async () =>
        {
            var filter = $"(name = \"{GcpProvider.NameOf(machine)}\") OR (labels.{MachineTag} = \"{machine}\")";
            var found = await this.ListInstancesAsync(filter, region, ct);
            return found.FirstOrDefault(vm => vm.Machine == machine) ?? found.FirstOrDefault();
        });

    public Task<bool> NetworkExistsAsync(CancellationToken ct) =>
        Guard($"reading the VPC {Network}", async () =>
        {
            try
            {
                await this.networks.Value.GetAsync(this.Project, Network, ct);
                return true;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
            {
                return false;
            }
        });

    // R6: the router cogito-<region> on the VPC, with its NAT of automatic addresses for all subnets.
    public Task<bool> EnsureNatAsync(string region, CancellationToken ct) =>
        Guard($"making {region}'s router and NAT", async () =>
        {
            var name = $"{Network}-{region}";
            try
            {
                var router = await this.routers.Value.GetAsync(this.Project, region, name, ct);
                if (router.Nats.Count > 0)
                {
                    return false;
                }

                throw new WorkFailedException($"The router {name} in {region} has no NAT: delete it, and the next provision there makes it again with its NAT.");
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
            {
                // made below
            }

            var made = new Router
            {
                Name = name,
                Network = $"projects/{this.Project}/global/networks/{Network}",
                Description = "cogito: the outbound route of the region's machines' VMs (ADR-0070)",
                Nats =
                {
                    new RouterNat
                    {
                        Name = name,
                        NatIpAllocateOption = "AUTO_ONLY",
                        SourceSubnetworkIpRangesToNat = "ALL_SUBNETWORKS_ALL_IP_RANGES",
                    },
                },
            };
            try
            {
                await Complete(await this.routers.Value.InsertAsync(this.Project, region, made, ct), $"making the router {name}");
                return true;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.AlreadyExists)
            {
                // another supervisor of the group made it first
                return false;
            }
        });

    // R5: Debian 13 for the architecture, Shielded VM where the image supports it, no external address and no service
    // account, labelled and tagged as the machine's (feature 0061 R12).
    public async Task<MachineVm> CreateAsync(VmRequest request, string zone, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var family = request.Architecture == "arm64" ? "debian-13-arm64" : "debian-13";
        var image = await Guard($"reading Debian's image {family}", () => this.images.Value.GetFromFamilyAsync("debian-cloud", family, ct));
        var tpm = image.GuestOsFeatures.Any(feature => feature.Type == "UEFI_COMPATIBLE");
        var name = GcpProvider.NameOf(request.Machine);

        var instance = new Instance
        {
            Name = name,
            MachineType = $"zones/{zone}/machineTypes/{request.Type}",
            Description = "cogito: a machine's VM (feature 0051, feature 0061)",
            Disks =
            {
                new AttachedDisk
                {
                    Boot = true,
                    AutoDelete = true,
                    Type = "PERSISTENT",
                    InitializeParams = new AttachedDiskInitializeParams
                    {
                        SourceImage = image.SelfLink,
                        DiskSizeGb = DiskGib,
                        DiskType = $"zones/{zone}/diskTypes/{DiskTypeOf(request.Type)}",
                        Labels = { [MachineTag] = request.Machine },
                    },
                },
            },
            NetworkInterfaces =
            {
                new NetworkInterface
                {
                    Network = $"global/networks/{Network}",
                    Subnetwork = $"regions/{request.Region}/subnetworks/{Network}",
                },
            },
            Tags = new Tags { Items = { MachineTag } },
            Labels = { [MachineTag] = request.Machine },
            Metadata = MetadataOf(request),
        };
        if (tpm)
        {
            instance.ShieldedInstanceConfig = new ShieldedInstanceConfig { EnableVtpm = true, EnableIntegrityMonitoring = true, EnableSecureBoot = false };
        }

        try
        {
            var operation = await this.instances.Value.InsertAsync(this.Project, zone, instance, ct);
            var completed = await operation.PollUntilCompletedAsync();
            if (completed.IsFaulted)
            {
                var errors = completed.Metadata?.Error?.Errors ?? [];
                var message = errors.FirstOrDefault()?.Message ?? completed.Exception?.Message ?? "it failed";
                if (errors.Any(error => CapacityCodes.Contains(error.Code)))
                {
                    throw new ZoneCapacityException(zone, message);
                }

                throw new WorkFailedException($"Compute Engine refused making {name} in {zone}: {string.Join("; ", errors.Select(error => $"{error.Code}: {error.Message}").DefaultIfEmpty(message))}");
            }
        }
        catch (RpcException ex) when (CapacityCodes.Any(code => ex.Status.Detail.Contains(code, StringComparison.Ordinal)))
        {
            throw new ZoneCapacityException(zone, ex.Status.Detail);
        }
        catch (RpcException ex)
        {
            throw Refused($"making {name} in {zone}", ex);
        }

        return await Guard($"reading {name}", async () => ToVm(await this.instances.Value.GetAsync(this.Project, zone, name, ct)));
    }

    // R13: its stopping waited out, then started in its zone.
    public async Task StartAsync(MachineVm vm, CancellationToken ct)
    {
        await this.WaitForAsync(vm, "TERMINATED", ct);
        await Guard($"starting {vm.Name} in {vm.Zone}", async () =>
        {
            await Complete(await this.instances.Value.StartAsync(this.Project, vm.Zone, vm.Name, ct), $"starting {vm.Name} in {vm.Zone}");
            return 0;
        });
    }

    public async Task StopAsync(MachineVm vm, CancellationToken ct) =>
        await Guard($"stopping {vm.Name} in {vm.Zone}", async () =>
        {
            await Complete(await this.instances.Value.StopAsync(this.Project, vm.Zone, vm.Name, ct), $"stopping {vm.Name} in {vm.Zone}");
            return 0;
        });

    public async Task DeleteAsync(MachineVm vm, CancellationToken ct) =>
        await Guard($"deleting {vm.Name} in {vm.Zone}", async () =>
        {
            try
            {
                await Complete(await this.instances.Value.DeleteAsync(this.Project, vm.Zone, vm.Name, ct), $"deleting {vm.Name} in {vm.Zone}");
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
            {
                // already gone
            }

            return 0;
        });

    // #44: Compute Engine keeps the last 1 MB; its last SerialPortTail characters are kept.
    public Task<string> SerialPortOutputAsync(MachineVm vm, CancellationToken ct) =>
        Guard($"reading {vm.Name}'s serial port", async () =>
        {
            var output = await this.instances.Value.GetSerialPortOutputAsync(
                new GetSerialPortOutputInstanceRequest { Project = this.Project, Zone = vm.Zone, Instance = vm.Name, Port = 1 }, ct);
            var contents = output.Contents ?? string.Empty;
            return contents.Length > SerialPortTail ? contents[^SerialPortTail..] : contents;
        });

    public Task<string?> HostKeyAsync(MachineVm vm, CancellationToken ct) =>
        Guard($"reading {vm.Name}'s host keys", async () =>
        {
            try
            {
                var attributes = await this.instances.Value.GetGuestAttributesAsync(
                    new GetGuestAttributesInstanceRequest { Project = this.Project, Zone = vm.Zone, Instance = vm.Name, QueryPath = "hostkeys/" }, ct);
                return attributes.QueryValue?.Items.FirstOrDefault(item => item.Namespace == "hostkeys" && item.Key == LoginKey.Algorithm)?.Value;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
            {
                // the guest agent has published nothing yet
                return null;
            }
        });

    public async Task<string> RegisterLoginKeyAsync(string publicKey, TimeSpan lifetime, CancellationToken ct)
    {
        var user = UserName.FromUser(await this.ServiceAccountAsync(ct));
        var key = new SshPublicKey { Key = publicKey, ExpirationTimeUsec = (DateTimeOffset.UtcNow + lifetime).ToUnixTimeMilliseconds() * 1000 };
        return await Guard("registering the supervisor's OS Login key", async () =>
            PosixUser(await this.osLogin.Value.ImportSshPublicKeyAsync(user, key, this.Project, ct)).Username);
    }

    public async Task<string?> LoginUserAsync(CancellationToken ct)
    {
        var user = UserName.FromUser(await this.ServiceAccountAsync(ct));
        return await Guard("reading the supervisor's OS Login profile", async () =>
        {
            var profile = await this.osLogin.Value.GetLoginProfileAsync(new GetLoginProfileRequest { UserName = user, ProjectId = this.Project }, ct);
            return (profile.PosixAccounts.FirstOrDefault(account => account.Primary) ?? profile.PosixAccounts.FirstOrDefault())?.Username;
        });
    }

    public Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> permissions, CancellationToken ct) =>
        Guard("testing the service account's permissions", async () =>
        {
            var request = new Google.Cloud.Iam.V1.TestIamPermissionsRequest { Resource = $"projects/{this.Project}", Permissions = { permissions } };
            var allowed = (await this.projects.Value.TestIamPermissionsAsync(request, ct)).Permissions.ToHashSet(StringComparer.Ordinal);
            return (IReadOnlyList<string>)[.. permissions.Where(permission => !allowed.Contains(permission))];
        });

    public Task<string?> ReadSecretAsync(string name, CancellationToken ct) =>
        Guard($"reading the secret {name}", () => this.secrets.Value.ReadAsync(this.Project, name, ct));

    public Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> labels, CancellationToken ct) =>
        Guard($"making the secret {name}", async () =>
        {
            await this.secrets.Value.CreateAsync(this.Project, name, labels, ct);
            await this.secrets.Value.WriteAsync(this.Project, name, value, ct);
            return 0;
        });

    public Task<bool> DeleteSecretAsync(string name, CancellationToken ct) =>
        Guard($"deleting the secret {name}", () => this.secrets.Value.DeleteAsync(this.Project, name, ct));

    // R5: Compute Engine's fourth-generation families take Hyperdisk alone; every other, a balanced persistent disk.
    public static string DiskTypeOf(string type) =>
        type.Split('-')[0] is "c4" or "c4a" or "c4d" or "n4" or "n4a" or "n4d" or "m4" or "x4" or "h4d" ? "hyperdisk-balanced" : "pd-balanced";

    // x64 or arm64, from what Compute Engine says, or the type's family where it says nothing.
    public static string ArchitectureOf(string? architecture, string type) =>
        architecture switch
        {
            "ARM64" => "arm64",
            "X86_64" => "x64",
            _ => type.Split('-')[0] is "t2a" or "c4a" or "n4a" or "a4x" ? "arm64" : "x64",
        };

    private static string LastPart(string? url) => url?[(url.LastIndexOf('/') + 1)..] ?? string.Empty;

    private static PosixAccount PosixUser(ImportSshPublicKeyResponse response) =>
        response.LoginProfile?.PosixAccounts.FirstOrDefault(account => account.Primary) ?? response.LoginProfile?.PosixAccounts.FirstOrDefault()
        ?? throw new WorkFailedException("OS Login gave the supervisor's service account no POSIX account: is OS Login's API enabled in the project?");

    private static VmState StateOf(string status) =>
        status switch
        {
            "PROVISIONING" or "STAGING" => VmState.Provisioning,
            "RUNNING" => VmState.Running,
            "STOPPING" or "SUSPENDING" => VmState.Stopping,
            "TERMINATED" => VmState.Stopped,
            _ => VmState.Other,
        };

    private static MachineVm ToVm(Instance instance)
    {
        var machine = instance.Labels.TryGetValue(MachineTag, out var label) ? label : null;
        var boot = instance.Disks.FirstOrDefault(disk => disk.Boot);
        var type = LastPart(instance.MachineType);
        return new MachineVm(
            instance.Name,
            LastPart(instance.Zone),
            machine,
            type,
            ArchitectureOf(boot?.Architecture, type),
            instance.NetworkInterfaces.FirstOrDefault()?.NetworkIP is { Length: > 0 } address ? address : null,
            instance.ShieldedInstanceConfig?.EnableVtpm ?? false,
            StateOf(instance.Status));
    }

    // A long-running operation waited for; one that failed is GCP's refusal.
    private static async Task Complete(Operation<ComputeOperation, ComputeOperation> operation, string doing)
    {
        var completed = await operation.PollUntilCompletedAsync();
        if (completed.IsFaulted)
        {
            var errors = completed.Metadata?.Error?.Errors ?? [];
            var message = errors.Count > 0 ? string.Join("; ", errors.Select(error => $"{error.Code}: {error.Message}")) : completed.Exception?.Message ?? "it failed";
            throw new WorkFailedException($"Compute Engine refused {doing}: {message}");
        }
    }

    // A call, its refusal thrown as the action's failure with GCP's message (R15's errors).
    private static async Task<T> Guard<T>(string doing, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RpcException ex)
        {
            throw Refused(doing, ex);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Application Default Credentials", StringComparison.Ordinal))
        {
            throw new WorkFailedException($"Google Cloud could not be asked {doing}: {ex.Message}");
        }
    }

    private static WorkFailedException Refused(string doing, RpcException ex) =>
        new($"Google Cloud refused {doing}: {ex.StatusCode} ({ex.Status.Detail}).", ex);

    // The instances in the region matching filter, across its zones (ADR-0072).
    private async Task<List<MachineVm>> ListInstancesAsync(string filter, string region, CancellationToken ct)
    {
        var found = new List<MachineVm>();
        var request = new AggregatedListInstancesRequest { Project = this.Project, Filter = filter };
        await foreach (var (scope, list) in this.instances.Value.AggregatedListAsync(request).WithCancellation(ct))
        {
            if (!scope.StartsWith("zones/", StringComparison.Ordinal) || GcpZones.RegionOf(LastPart(scope)) != region)
            {
                continue;
            }

            found.AddRange(list.Instances.Select(ToVm));
        }

        return found;
    }

    // A VM's state waited for, when it is on its way there (stopping).
    private async Task WaitForAsync(MachineVm vm, string status, CancellationToken ct)
    {
        if (vm.State != VmState.Stopping)
        {
            return;
        }

        var waited = TimeProvider.System.GetTimestamp();
        while (true)
        {
            var now = await Guard($"reading {vm.Name}", () => this.instances.Value.GetAsync(this.Project, vm.Zone, vm.Name, ct));
            if (now.Status == status)
            {
                return;
            }

            if (TimeProvider.System.GetElapsedTime(waited) >= StateTimeout)
            {
                throw new WorkFailedException($"{vm.Name} was still {now.Status.ToLowerInvariant()} after {StateTimeout.TotalMinutes:0} minutes.");
            }

            logger.LogDebug("{Vm} is {Status}: waiting for {Wanted}.", vm.Name, now.Status, status);
            await Task.Delay(StatePoll, ct);
        }
    }
}
