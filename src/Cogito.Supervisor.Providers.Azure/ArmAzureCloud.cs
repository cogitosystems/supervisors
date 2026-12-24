using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.ResourceManager;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.ResourceManager.Authorization;
using Azure.ResourceManager.Authorization.Models;
using Azure.ResourceManager.Models;
using Azure.ResourceManager.Compute;
using Azure.ResourceManager.Compute.Models;
using Azure.ResourceManager.Network;
using Azure.ResourceManager.Network.Models;
using Azure.ResourceManager.Resources;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure;

// IAzureCloud over Azure Resource Manager, as the supervisor's workload identity (DefaultAzureCredential), in the one
// subscription and resource group it is given (ADR-0031). Whatever Azure refuses is a WorkFailedException carrying
// Azure's code and message. Proven in a real subscription (feature 0009, Procedure A), not by unit tests.
internal sealed class ArmAzureCloud : IAzureCloud
{
    // The run command a VM's work runs on (smaller choice 4): replaced for each call and deleted after it.
    public const string RunCommandName = "cogito-setup";

    // The run command a read of its logs runs on (feature 0088, ADR-0096), beside one of work's that may still be going:
    // replaced and deleted as that one is, and never touching it.
    public const string LogsRunCommandName = "cogito-logs";

    public const string AdminUser = "cogito";

    public const int DiskGib = 64;

    // ADR-0032: a network per region, one subnet.
    public const string AddressSpace = "10.0.0.0/16";

    public const string SubnetName = "harnesses";

    public const string SubnetPrefix = "10.0.0.0/20";

    public const string NetworkTag = "cogito-network";

    // Debian 13 from Debian's cloud team (feature 0010 R23, ADR-0057), generation 2, x64 or Arm64. The names are to be
    // confirmed by Procedure B.
    public const string ImagePublisher = "Debian";

    public const string ImageOffer = "debian-13";

    public const string ImageSkuX64 = "13-gen2";

    public const string ImageSkuArm64 = "13-arm64";

    // Key Vault Secrets User, a built-in role: what #31 granted a harness's VM on its key (ADR-0047), taken on removal.
    public const string SecretsUser = "4633458b-17de-408a-b874-0445c86b69e6";

    private static readonly string[] ManagementScope = ["https://management.azure.com/.default"];

    private static readonly HttpClient Management = new() { BaseAddress = new Uri("https://management.azure.com/") };

    // #44: a serial log's blob, by the SAS URI Azure gives for it
    private static readonly HttpClient Blobs = new() { Timeout = TimeSpan.FromSeconds(30) };

    // #44: how much of the end of a serial log is read: the console's last lines, where cloud-init and the agent wrote
    private const long SerialLogTail = 64 * 1024;

    private readonly TokenCredential credential;
    private readonly ArmClient arm;
    private readonly AzureOptions options;
    private readonly ILogger logger;

    public ArmAzureCloud(AzureOptions options, ILogger logger, TokenCredential? credential = null)
    {
        this.options = options;
        this.logger = logger;
        this.credential = credential ?? new DefaultAzureCredential();
        this.arm = new ArmClient(this.credential, options.Subscription.ToString());
    }

    private SubscriptionResource Subscription =>
        this.arm.GetSubscriptionResource(SubscriptionResource.CreateResourceIdentifier(this.options.Subscription.ToString()));

    private ResourceGroupResource Group =>
        this.arm.GetResourceGroupResource(ResourceGroupResource.CreateResourceIdentifier(this.options.Subscription.ToString(), this.options.ResourceGroup));

    public Task AuthenticateAsync(CancellationToken ct) =>
        AskAsync("issue the identity a token", async () =>
        {
            await this.credential.GetTokenAsync(new TokenRequestContext(ManagementScope), ct);
            return 0;
        });

    // R3: Resource SKUs of the region, virtual machines not restricted for the subscription there, x64 or Arm64, booting
    // the image's generation 2 (the Debian images used are Gen2); each with Trusted Launch unless its SKU says
    // TrustedLaunchDisabled (feature 0010 R23).
    public Task<IReadOnlyList<AzureSize>> SizesAsync(string region, CancellationToken ct) =>
        AskAsync($"list the VM sizes of {region}", async () =>
        {
            var sizes = new List<AzureSize>();
            await foreach (var sku in this.Subscription.GetComputeResourceSkusAsync(filter: $"location eq '{region}'", cancellationToken: ct))
            {
                if (!string.Equals(sku.ResourceType, "virtualMachines", StringComparison.OrdinalIgnoreCase) || sku.Name is null)
                {
                    continue;
                }

                // a Location restriction is the subscription's: NotAvailableForSubscription, or the region's capacity
                if (sku.Restrictions.Any(restriction => restriction.RestrictionsType == ComputeResourceSkuRestrictionsType.Location))
                {
                    continue;
                }

                var capabilities = sku.Capabilities.Where(capability => capability.Name is not null).GroupBy(capability => capability.Name!).ToDictionary(group => group.Key, group => group.First().Value);
                var architecture = capabilities.GetValueOrDefault("CpuArchitectureType") switch
                {
                    "x64" => "x64",
                    "Arm64" => "arm64",
                    _ => null,
                };
                if (architecture is null
                    || !(capabilities.GetValueOrDefault("HyperVGenerations")?.Contains("V2", StringComparison.OrdinalIgnoreCase) ?? false)
                    || !int.TryParse(capabilities.GetValueOrDefault("vCPUs"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var vcpu)
                    || !decimal.TryParse(capabilities.GetValueOrDefault("MemoryGB"), NumberStyles.Number, CultureInfo.InvariantCulture, out var memory))
                {
                    continue;
                }

                var trustedLaunch = !string.Equals(capabilities.GetValueOrDefault("TrustedLaunchDisabled"), "True", StringComparison.OrdinalIgnoreCase);
                sizes.Add(new AzureSize(new ProviderType(sku.Name, new SizeSpecification(vcpu, (int)(memory * 1024), DiskGib, null, architecture, "linux")), trustedLaunch, sku.Family));
            }

            return (IReadOnlyList<AzureSize>)[.. sizes.DistinctBy(size => size.Type.Type, StringComparer.OrdinalIgnoreCase)];
        });

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) =>
        AskAsync($"list the subscription's regions", async () =>
        {
            await foreach (var location in this.Subscription.GetLocationsAsync(cancellationToken: ct))
            {
                if (string.Equals(location.Name, region, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        });

    public Task<IReadOnlyList<string>> UnregisteredProvidersAsync(IReadOnlyList<string> namespaces, CancellationToken ct) =>
        AskAsync("read the subscription's resource providers", async () =>
        {
            var unregistered = new List<string>();
            foreach (var name in namespaces)
            {
                var provider = await this.Subscription.GetResourceProviderAsync(name, cancellationToken: ct);
                if (!string.Equals(provider.Value.Data.RegistrationState, "Registered", StringComparison.OrdinalIgnoreCase))
                {
                    unregistered.Add(name);
                }
            }

            return (IReadOnlyList<string>)unregistered;
        });

    public Task<IReadOnlyList<AzureQuota>> QuotasAsync(string region, CancellationToken ct) =>
        AskAsync($"read the subscription's vCPU quotas in {region}", async () =>
        {
            var quotas = new List<AzureQuota>();
            await foreach (var usage in ComputeExtensions.GetUsagesAsync(this.Subscription, new AzureLocation(region), ct))
            {
                if (usage.Name?.Value is { } name)
                {
                    quotas.Add(new AzureQuota(name, usage.CurrentValue, usage.Limit));
                }
            }

            return (IReadOnlyList<AzureQuota>)quotas;
        });

    public Task<MachineVm?> FindAsync(string name, CancellationToken ct) =>
        AskAsync($"read {name}", async () =>
        {
            var found = await this.Group.GetVirtualMachines().GetIfExistsAsync(name, InstanceViewType.InstanceView, ct);
            return found.HasValue && found.Value is { } vm ? Describe(vm.Data) : null;
        });

    // ADR-0032: cogito-<region>, made on the first deploy there and never deleted by the supervisor.
    public Task EnsureNetworkAsync(string region, CancellationToken ct) =>
        AskAsync($"make the network of {region}", async () =>
        {
            var name = NetworkName(region);
            var networks = this.Group.GetVirtualNetworks();
            if ((await networks.ExistsAsync(name, cancellationToken: ct)).Value)
            {
                return 0;
            }

            var network = new VirtualNetworkData { Location = new AzureLocation(region) };
            network.AddressPrefixes.Add(AddressSpace);
            network.Subnets.Add(new SubnetData { Name = SubnetName, AddressPrefix = SubnetPrefix });
            network.Tags[NetworkTag] = region;
            await networks.CreateOrUpdateAsync(WaitUntil.Completed, name, network, ct);
            this.logger.LogInformation("Made the network {Network} in {Region}, in {Group}.", name, region, this.options.ResourceGroup);
            return 0;
        });

    // R5: in one request, the VM with its Standard static IPv4 and NIC (both named as the VM) and its OS disk, each
    // deleted with it; Debian 13, with Trusted Launch (a vTPM and Secure Boot) unless the size can't have it; no identity
    // (ADR-0056); the admin user's SSH key the public half of one made and discarded here; no network
    // security group; the tags; the user data.
    public Task<MachineVm> CreateAsync(VmRequest request, CancellationToken ct) =>
        AskAsync($"make {request.Name}", async () =>
        {
            var data = new VirtualMachineData(new AzureLocation(request.Region))
            {
                HardwareProfile = new VirtualMachineHardwareProfile { VmSize = new VirtualMachineSizeType(request.Size) },
                StorageProfile = new VirtualMachineStorageProfile
                {
                    ImageReference = new ImageReference
                    {
                        Publisher = ImagePublisher,
                        Offer = ImageOffer,
                        Sku = request.Architecture == "arm64" ? ImageSkuArm64 : ImageSkuX64,
                        Version = "latest",
                    },
                    OSDisk = new VirtualMachineOSDisk(DiskCreateOptionType.FromImage)
                    {
                        Name = request.Name,
                        DiskSizeGB = DiskGib,
                        ManagedDisk = new VirtualMachineManagedDisk { StorageAccountType = StorageAccountType.StandardSsdLrs },
                        DeleteOption = DiskDeleteOptionType.Delete,
                    },
                },
                OSProfile = new VirtualMachineOSProfile
                {
                    ComputerName = request.Name,
                    AdminUsername = AdminUser,
                    LinuxConfiguration = new LinuxConfiguration
                    {
                        IsPasswordAuthenticationDisabled = true,
                        ProvisionVmAgent = true,
                        SshPublicKeys = { new SshPublicKeyConfiguration { Path = $"/home/{AdminUser}/.ssh/authorized_keys", KeyData = ThrowawayKey() } },
                    },
                },
                NetworkProfile = new VirtualMachineNetworkProfile
                {
                    NetworkApiVersion = NetworkApiVersion.v2022_11_01,
                    NetworkInterfaceConfigurations =
                    {
                        new VirtualMachineNetworkInterfaceConfiguration(request.Name)
                        {
                            Primary = true,
                            DeleteOption = ComputeDeleteOption.Delete,
                            IPConfigurations =
                            {
                                new VirtualMachineNetworkInterfaceIPConfiguration(request.Name)
                                {
                                    Primary = true,
                                    SubnetId = SubnetResource.CreateResourceIdentifier(
                                        this.options.Subscription.ToString(), this.options.ResourceGroup, NetworkName(request.Region), SubnetName),
                                    PublicIPAddressConfiguration = new VirtualMachinePublicIPAddressConfiguration(request.Name)
                                    {
                                        Sku = new ComputePublicIPAddressSku { Name = ComputePublicIPAddressSkuName.Standard, Tier = ComputePublicIPAddressSkuTier.Regional },
                                        PublicIPAllocationMethod = PublicIPAllocationMethod.Static,
                                        PublicIPAddressVersion = IPVersion.IPv4,
                                        DeleteOption = ComputeDeleteOption.Delete,
                                    },
                                },
                            },
                        },
                    },
                },
                UserData = Convert.ToBase64String(Encoding.UTF8.GetBytes(request.UserData)),
            };
            // #44: its serial console's log kept in storage Azure manages (no account given), to read when its agent is
            // never ready
            data.BootDiagnostics = new BootDiagnostics { Enabled = true };
            if (request.TrustedLaunch)
            {
                // feature 0010 R23, ADR-0058: a vTPM, which seals the gateway's store key, and Secure Boot
                data.SecurityProfile = new SecurityProfile
                {
                    SecurityType = SecurityType.TrustedLaunch,
                    UefiSettings = new UefiSettings { IsSecureBootEnabled = true, IsVirtualTpmEnabled = true },
                };
            }

            data.Tags[AzureProvider.MachineTag] = request.Machine;
            data.Tags[AzureProvider.EnvironmentTag] = request.Region;

            var made = await this.Group.GetVirtualMachines().CreateOrUpdateAsync(WaitUntil.Completed, request.Name, data, cancellationToken: ct);
            return Describe(made.Value.Data) with { Power = VmPower.Running };
        });

    public Task StartAsync(string name, CancellationToken ct) =>
        AskAsync($"start {name}", async () =>
        {
            await (await this.VmAsync(name, ct)).PowerOnAsync(WaitUntil.Completed, ct);
            return 0;
        });

    public Task DeallocateAsync(string name, CancellationToken ct) =>
        AskAsync($"deallocate {name}", async () =>
        {
            await (await this.VmAsync(name, ct)).DeallocateAsync(WaitUntil.Completed, cancellationToken: ct);
            return 0;
        });

    // Feature 0029, ADR-0044: a machine's reboot, Azure's own restart, which completes when the VM runs again.
    public Task RestartAsync(string name, CancellationToken ct) =>
        AskAsync($"restart {name}", async () =>
        {
            await (await this.VmAsync(name, ct)).RestartAsync(WaitUntil.Completed, ct);
            return 0;
        });

    // R12: its disk, NIC and address go with it (deleteOption Delete, R5).
    public Task DeleteAsync(string name, CancellationToken ct) =>
        AskAsync($"delete {name}", async () =>
        {
            var found = await this.Group.GetVirtualMachines().GetIfExistsAsync(name, cancellationToken: ct);
            if (found.HasValue && found.Value is { } vm)
            {
                await vm.DeleteAsync(WaitUntil.Completed, cancellationToken: ct);
            }

            return 0;
        });

    // R7: the instance view's VM agent reports Ready.
    public Task<bool> AgentReadyAsync(string name, CancellationToken ct) =>
        AskAsync($"read {name}'s agent", async () =>
        {
            var view = (await (await this.VmAsync(name, ct)).InstanceViewAsync(ct)).Value;
            return view.VmAgent?.Statuses.Any(status => string.Equals(status.DisplayStatus, "Ready", StringComparison.OrdinalIgnoreCase)) ?? false;
        });

    // #44: the serial log's blob, through a SAS URI Azure gives for 5 minutes, its last SerialLogTail bytes alone: a VM
    // made before boot diagnostics were enabled has none, which Azure refuses.
    public Task<string> SerialLogAsync(string name, CancellationToken ct) =>
        AskAsync($"read {name}'s serial log", async () =>
        {
            var uris = (await (await this.VmAsync(name, ct)).RetrieveBootDiagnosticsDataAsync(5, ct)).Value;
            if (uris.SerialConsoleLogBlobUri is not { } blob)
            {
                return string.Empty;
            }

            try
            {
                using var head = await Blobs.SendAsync(new HttpRequestMessage(HttpMethod.Head, blob), ct);
                head.EnsureSuccessStatusCode();
                var length = head.Content.Headers.ContentLength ?? 0;
                if (length == 0)
                {
                    return string.Empty;
                }

                using var get = new HttpRequestMessage(HttpMethod.Get, blob);
                get.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(Math.Max(0, length - SerialLogTail), length - 1);
                using var read = await Blobs.SendAsync(get, ct);
                read.EnsureSuccessStatusCode();
                return await read.Content.ReadAsStringAsync(ct);
            }
            catch (HttpRequestException exception)
            {
                throw new WorkFailedException($"Azure's storage could not be read for {name}'s serial log: {exception.Message}", exception);
            }
        });

    // R8, smaller choice 4: the run command named (cogito-setup, or cogito-logs for a read of logs) put on the VM synchronously (asyncExecution false), its script's
    // parameters its environment, run as root (Run Command's default on Linux, runAsUser unset), its instance view read
    // for the exit code and output, and deleted after, whatever happened, so no protected parameter outlives its run.
    public async Task<RunResult> RunAsync(
        string name,
        string runCommand,
        string script,
        IReadOnlyDictionary<string, string> parameters,
        IReadOnlyDictionary<string, string> protectedParameters,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var vm = await AskAsync($"read {name}", () => this.VmAsync(name, ct));
        var commands = vm.GetVirtualMachineRunCommands();
        var data = new VirtualMachineRunCommandData(vm.Data.Location)
        {
            Source = new VirtualMachineRunCommandScriptSource { Script = script },
            AsyncExecution = false,
            TimeoutInSeconds = (int)Math.Ceiling(timeout.TotalSeconds),
            TreatFailureAsDeploymentFailure = false,
        };
        foreach (var (key, value) in parameters)
        {
            data.Parameters.Add(new RunCommandInputParameter(key, value));
        }

        foreach (var (key, value) in protectedParameters)
        {
            data.ProtectedParameters.Add(new RunCommandInputParameter(key, value));
        }

        // the run's own timeout, and a margin for Azure to report it
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout + TimeSpan.FromMinutes(5));
        try
        {
            return await AskAsync($"run a command on {name}", async () =>
            {
                try
                {
                    await commands.CreateOrUpdateAsync(WaitUntil.Completed, runCommand, data, limit.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return new RunResult(-1, string.Empty, TimedOut: true);
                }

                var view = (await commands.GetAsync(runCommand, "instanceView", limit.Token)).Value.Data.InstanceView;
                if (view is null)
                {
                    throw new WorkFailedException($"Azure gave no result for the run command on {name}.");
                }

                var output = string.Join('\n', new[] { view.Output, view.Error }.Where(text => !string.IsNullOrEmpty(text)));
                return new RunResult(view.ExitCode ?? -1, output, view.ExecutionState == ExecutionState.TimedOut, Cut: IsCut(view.Output) || IsCut(view.Error));
            });
        }
        finally
        {
            await this.DeleteRunCommandAsync(commands, name, runCommand);
        }
    }

    // Managed Run Command answers each stream's last 4 KB: one at that limit has had its start left out (ADR-0094).
    internal static bool IsCut(string? stream) => stream is not null && System.Text.Encoding.UTF8.GetByteCount(stream) >= RunOutputLimit;

    // What managed Run Command keeps of each stream, from its end.
    internal const int RunOutputLimit = 4096;

    // R13: the identity's permissions on the group, each action allowed by an Actions pattern of a permission and not
    // excluded by that permission's NotActions.
    public Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> actions, CancellationToken ct) =>
        AskAsync($"read the identity's permissions on {this.options.ResourceGroup}", async () =>
        {
            var permissions = new List<(IList<string> Actions, IList<string> NotActions)>();
            await foreach (var permission in this.Group.GetAzurePermissionsForResourceGroupsAsync(ct))
            {
                permissions.Add((permission.Actions, permission.NotActions));
            }

            return (IReadOnlyList<string>)[
                .. actions.Where(action => !permissions.Any(permission =>
                    permission.Actions.Any(allowed => Matches(allowed, action)) && !permission.NotActions.Any(denied => Matches(denied, action)))),
            ];
        });

    // R5: Reader on the vault lets the identity find it by name; a vault in another subscription isn't found.
    public Task<string?> FindVaultAsync(string name, CancellationToken ct) =>
        AskAsync($"find the vault {name}", async () =>
        {
            await foreach (var resource in this.Subscription.GetGenericResourcesAsync(
                filter: $"resourceType eq 'Microsoft.KeyVault/vaults' and name eq '{name.Replace("'", "''", StringComparison.Ordinal)}'", cancellationToken: ct))
            {
                return resource.Id.ToString();
            }

            return (string?)null;
        });

    // R10: every grant on the secret; a scope Azure doesn't know (no secret) holds none.
    public Task RevokeSecretAsync(string vault, string secret, CancellationToken ct) =>
        AskAsync($"take {secret} from its grants", async () =>
        {
            var scope = SecretScope(vault, secret);
            try
            {
                foreach (var grant in await this.SecretsUsersAsync(scope, ct))
                {
                    await grant.DeleteAsync(WaitUntil.Completed, cancellationToken: ct);
                    this.logger.LogInformation("Took {Secret} from {Principal}.", secret, grant.Data.PrincipalId);
                }
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                // nothing to take
            }

            return 0;
        });

    // R11: the identity's permissions on the vault (Microsoft.Authorization/permissions at its scope), each action and data
    // action allowed by a permission's patterns and not excluded by its Not patterns.
    public Task<IReadOnlyList<string>> MissingVaultPermissionsAsync(string vault, IReadOnlyList<string> actions, IReadOnlyList<string> dataActions, CancellationToken ct) =>
        AskAsync($"read the identity's permissions on {vault}", async () =>
        {
            var token = await this.credential.GetTokenAsync(new TokenRequestContext(ManagementScope), ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{vault.TrimStart('/')}/providers/Microsoft.Authorization/permissions?api-version=2022-04-01");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await Management.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new RequestFailedException((int)response.StatusCode, $"Azure answered {(int)response.StatusCode} reading the permissions on {vault}.");
            }

            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var permissions = document.RootElement.GetProperty("value").EnumerateArray()
                .Select(permission => (
                    Actions: Strings(permission, "actions"),
                    NotActions: Strings(permission, "notActions"),
                    DataActions: Strings(permission, "dataActions"),
                    NotDataActions: Strings(permission, "notDataActions")))
                .ToList();

            return (IReadOnlyList<string>)[
                .. actions.Where(action => !permissions.Any(permission =>
                    permission.Actions.Any(allowed => Matches(allowed, action)) && !permission.NotActions.Any(denied => Matches(denied, action)))),
                .. dataActions.Where(action => !permissions.Any(permission =>
                    permission.DataActions.Any(allowed => Matches(allowed, action)) && !permission.NotDataActions.Any(denied => Matches(denied, action)))),
            ];

            static IReadOnlyList<string> Strings(JsonElement permission, string name) =>
                permission.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array
                    ? [.. values.EnumerateArray().Select(value => value.GetString() ?? string.Empty)]
                    : [];
        });

    // A grant's name: a GUID made from its scope (case ignored, as Azure ignores it), principal and role, the same each time.
    public static Guid AssignmentName(ResourceIdentifier scope, Guid principal)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{scope.ToString().ToLowerInvariant()}|{principal:D}|{SecretsUser}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    // A vault's secret as a scope: <vault's resource id>/secrets/<secret>.
    public static ResourceIdentifier SecretScope(string vault, string secret) => new($"{vault.TrimEnd('/')}/secrets/{secret}");

    // The grants of Key Vault Secrets User at the scope itself, not inherited from above it.
    private async Task<List<RoleAssignmentResource>> SecretsUsersAsync(ResourceIdentifier scope, CancellationToken ct)
    {
        var found = new List<RoleAssignmentResource>();
        await foreach (var assignment in this.arm.GetRoleAssignments(scope).GetAllAsync(filter: "atScope()", cancellationToken: ct))
        {
            if (string.Equals(assignment.Data.Scope, scope.ToString(), StringComparison.OrdinalIgnoreCase)
                && assignment.Data.RoleDefinitionId?.ToString().EndsWith(SecretsUser, StringComparison.OrdinalIgnoreCase) == true)
            {
                found.Add(assignment);
            }
        }

        return found;
    }

    // An action pattern as Azure RBAC reads it: case-insensitive, '*' any run of characters.
    public static bool Matches(string pattern, string action)
    {
        var regex = "^" + string.Join(".*", pattern.Split('*').Select(System.Text.RegularExpressions.Regex.Escape)) + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(action, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    // The OpenSSH public key of an RSA key made here and discarded: Azure requires a key for a Linux VM's admin user, and
    // nothing ever signs in with it (ADR-0030).
    public static string ThrowawayKey()
    {
        using var rsa = RSA.Create(3072);
        var key = rsa.ExportParameters(includePrivateParameters: false);
        using var blob = new MemoryStream();
        Write(blob, Encoding.ASCII.GetBytes("ssh-rsa"));
        Write(blob, Positive(key.Exponent!));
        Write(blob, Positive(key.Modulus!));
        return $"ssh-rsa {Convert.ToBase64String(blob.ToArray())} cogito-throwaway";

        static void Write(Stream stream, byte[] value)
        {
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
            stream.Write(length);
            stream.Write(value);
        }

        // an mpint: a leading zero when the high bit is set, so it reads as positive
        static byte[] Positive(byte[] value) => (value[0] & 0x80) != 0 ? [0, .. value] : value;
    }

    private static string NetworkName(string region) => $"cogito-{region}";

    private static MachineVm Describe(VirtualMachineData data)
    {
        var statuses = data.InstanceView?.Statuses.Select(status => status.Code).Where(code => code is not null).ToList() ?? [];
        var power = statuses.FirstOrDefault(code => code!.StartsWith("PowerState/", StringComparison.OrdinalIgnoreCase)) switch
        {
            "PowerState/running" => VmPower.Running,
            "PowerState/starting" => VmPower.Starting,
            "PowerState/stopped" => VmPower.Stopped,
            "PowerState/deallocated" => VmPower.Deallocated,
            _ => VmPower.Other,
        };

        var sku = data.StorageProfile?.ImageReference?.Sku ?? string.Empty;
        return new MachineVm(
            data.Name,
            data.Tags.TryGetValue(AzureProvider.MachineTag, out var machine) ? machine : null,
            data.Location.Name,
            data.HardwareProfile?.VmSize?.ToString() ?? string.Empty,
            sku.Contains("arm64", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64",
            power);
    }

    // What Azure refused, as the action's failure: its code and message.
    private static async Task<T> AskAsync<T>(string doing, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RequestFailedException exception)
        {
            throw new WorkFailedException($"Azure refused to {doing}: {exception.ErrorCode ?? exception.Status.ToString(CultureInfo.InvariantCulture)}: {FirstLine(exception.Message)}", exception);
        }
        catch (AuthenticationFailedException exception)
        {
            // CredentialUnavailableException too: no identity was found at all
            throw new WorkFailedException($"The identity could not {doing}: {FirstLine(exception.Message)}", exception);
        }
    }

    private static async Task AskAsync(string doing, Func<Task<int>> call) => await AskAsync<int>(doing, call);

    private static string FirstLine(string message) => message.Split('\n', 2)[0].Trim();

    private async Task<VirtualMachineResource> VmAsync(string name, CancellationToken ct) =>
        (await this.Group.GetVirtualMachines().GetAsync(name, cancellationToken: ct)).Value;

    private async Task DeleteRunCommandAsync(VirtualMachineRunCommandCollection commands, string name, string runCommand)
    {
        try
        {
            var found = await commands.GetIfExistsAsync(runCommand, cancellationToken: CancellationToken.None);
            if (found.HasValue && found.Value is { } command)
            {
                await command.DeleteAsync(WaitUntil.Completed, CancellationToken.None);
            }
        }
        catch (RequestFailedException exception)
        {
            // the next call replaces it, and deletes it after
            this.logger.LogWarning("The run command {RunCommand} on {Vm} was not deleted: {Message}", runCommand, name, FirstLine(exception.Message));
        }
    }
}
