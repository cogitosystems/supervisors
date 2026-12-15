namespace Cogito.Supervisor.Providers.Azure;

// The azure provider's own checks (R13, ADR-0329), beside the ones every provider shares: each reads, lists or asks,
// changes nothing, and is given 10 seconds.
internal sealed class AzurePreflight(IAzureCloud cloud, AzureOptions options, CatalogueOptions catalogue, AzureSizes sizes, IHarnessKeys keys, TimeProvider time)
{
    public const string Identity = "azure-identity";

    public const string Group = "azure-group";

    public const string Regions = "azure-regions";

    public const string Sizes = "azure-sizes";

    public const string Vault = "azure-vault";

    public const string Providers = "azure-providers";

    public const string Quota = "azure-quota";

    // Azure's name for the region's total vCPU quota, beside each family's.
    public const string RegionalQuota = "cores";

    // The resource providers of what the provider makes in its group: VMs, and their networks, NICs and addresses. A
    // deployment of deploy/azure registers what it makes itself, but nothing it makes is one of these, and the identity,
    // Contributor on its group alone, can't register a provider, which is the subscription's.
    public static readonly IReadOnlyList<string> ProviderNamespaces =
    [
        "Microsoft.Compute",
        "Microsoft.Network",
    ];

    // What the provider does on the vault itself (feature 0010 R23): find it, which Reader allows. It grants nothing on
    // it since ADR-0056, so it needs no role-assignment right.
    public static readonly IReadOnlyList<string> VaultActions =
    [
        "Microsoft.KeyVault/vaults/read",
    ];

    // And keep, make, read, recover and delete its harnesses' keys, which Key Vault Secrets Officer allows: each is read
    // at an install and sealed to the harness's VM (ADR-0056).
    public static readonly IReadOnlyList<string> VaultDataActions =
    [
        "Microsoft.KeyVault/vaults/secrets/readMetadata/action",
        "Microsoft.KeyVault/vaults/secrets/getSecret/action",
        "Microsoft.KeyVault/vaults/secrets/setSecret/action",
        "Microsoft.KeyVault/vaults/secrets/delete",
        "Microsoft.KeyVault/vaults/secrets/recover/action",
    ];

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // What the provider does in its group (ADR-0031, ADR-0032, ADR-0036, ADR-0044): make and delete VMs, start, restart and
    // deallocate them, run commands on them, read their serial logs (#44), and make their NICs, addresses and the region's
    // network. Contributor includes them all.
    public static readonly IReadOnlyList<string> Actions =
    [
        "Microsoft.Compute/virtualMachines/write",
        "Microsoft.Compute/virtualMachines/delete",
        "Microsoft.Compute/virtualMachines/start/action",
        "Microsoft.Compute/virtualMachines/deallocate/action",
        "Microsoft.Compute/virtualMachines/restart/action",
        "Microsoft.Compute/virtualMachines/runCommands/write",
        "Microsoft.Compute/virtualMachines/retrieveBootDiagnosticsData/action",
        "Microsoft.Network/networkInterfaces/write",
        "Microsoft.Network/publicIPAddresses/write",
        "Microsoft.Network/virtualNetworks/write",
        "Microsoft.Network/virtualNetworks/subnets/join/action",
    ];

    public async Task<IReadOnlyList<PreflightCheck>> RunAsync(CancellationToken cancellationToken)
    {
        var identity = await this.CheckAsync(Identity, this.IdentityAsync, cancellationToken);
        if (identity.Status == PreflightStatus.Failed)
        {
            // every other check asks Azure as the identity, which has no token
            var notChecked = $"Not checked: the identity has no token ({Identity}).";
            return
            [
                identity,
                PreflightCheck.Failed(Providers, notChecked),
                PreflightCheck.Failed(Group, notChecked),
                PreflightCheck.Failed(Regions, notChecked),
                PreflightCheck.Failed(Sizes, notChecked),
                PreflightCheck.Failed(Quota, notChecked),
                PreflightCheck.Failed(Vault, notChecked),
            ];
        }

        return
        [
            identity,
            await this.CheckAsync(Providers, this.ProvidersAsync, cancellationToken),
            await this.CheckAsync(Group, this.GroupAsync, cancellationToken),
            await this.CheckAsync(Regions, this.RegionsAsync, cancellationToken),
            await this.CheckAsync(Sizes, this.SizesAsync, cancellationToken),
            await this.CheckAsync(Quota, this.QuotaAsync, cancellationToken),
            await this.CheckAsync(Vault, this.VaultAsync, cancellationToken),
        ];
    }

    // R11: the store's vault found in the subscription, and the identity's roles on it.
    private async Task<PreflightCheck> VaultAsync(CancellationToken cancellationToken)
    {
        if (await cloud.FindVaultAsync(keys.VaultName, cancellationToken) is not { } vault)
        {
            return PreflightCheck.Failed(
                Vault,
                $"The vault {keys.VaultName} (StoreUri) is not one of subscription {options.Subscription} the identity can read: it must be in that subscription, and the identity Reader on it (ADR-0047).");
        }

        var missing = await cloud.MissingVaultPermissionsAsync(vault, VaultActions, VaultDataActions, cancellationToken);
        return missing.Count == 0
            ? PreflightCheck.Passed(Vault, $"The identity may keep its harnesses' keys in {keys.VaultName}, and read each to seal it to its harness's VM.")
            : PreflightCheck.Failed(
                Vault,
                $"The identity's roles on {keys.VaultName} don't allow {string.Join(", ", missing)}: grant it Key Vault Secrets Officer, and Reader, on the vault, as deploy/azure/vault.bicep does (ADR-0056).");
    }

    private async Task<PreflightCheck> IdentityAsync(CancellationToken cancellationToken)
    {
        await cloud.AuthenticateAsync(cancellationToken);
        return PreflightCheck.Passed(Identity, "The supervisor's identity is issued a token for Azure Resource Manager.");
    }

    private async Task<PreflightCheck> ProvidersAsync(CancellationToken cancellationToken)
    {
        var unregistered = await cloud.UnregisteredProvidersAsync(ProviderNamespaces, cancellationToken);
        return unregistered.Count == 0
            ? PreflightCheck.Passed(Providers, $"Subscription {options.Subscription} is registered for {string.Join(" and ", ProviderNamespaces)}.")
            : PreflightCheck.Failed(
                Providers,
                $"Subscription {options.Subscription} isn't registered for {string.Join(", ", unregistered)}, so no VM or network can be made: register {(unregistered.Count == 1 ? "it" : "each")} once, as deploy/azure/README.md says (az provider register -n <namespace> --wait).");
    }

    private async Task<PreflightCheck> GroupAsync(CancellationToken cancellationToken)
    {
        var missing = await cloud.MissingPermissionsAsync(Actions, cancellationToken);
        var group = $"resource group {options.ResourceGroup} of subscription {options.Subscription}";
        return missing.Count == 0
            ? PreflightCheck.Passed(Group, $"The identity may make, run commands on and delete VMs and their networks in {group}.")
            : PreflightCheck.Failed(
                Group,
                $"The identity's role on {group} doesn't allow {string.Join(", ", missing)}: grant it Contributor on the group (ADR-0031).");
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
            ? PreflightCheck.Passed(Regions, $"Each environment is a region of the subscription: {string.Join(", ", catalogue.Environments.Select(environment => environment.Region!))}.")
            : PreflightCheck.Failed(
                Regions,
                $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a region" : "are not regions")} of subscription {options.Subscription}: an environment's Region is an Azure region's name, such as westeurope.");
    }

    private async Task<PreflightCheck> SizesAsync(CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            var offered = await sizes.GetAsync(environment.Region!, cancellationToken);
            missing.AddRange(environment.Sizes
                .Where(size => !offered.Any(type => string.Equals(type.Type, size.Type, StringComparison.OrdinalIgnoreCase)))
                .Select(size => $"{size.Type} in {environment.Region!}"));
        }

        return missing.Count == 0
            ? PreflightCheck.Passed(Sizes, "Azure offers the subscription every size listed, in its region.")
            : PreflightCheck.Failed(
                Sizes,
                $"Azure doesn't offer the subscription {string.Join(", ", missing)}: list sizes the region offers it (az vm list-skus --location <region>), or ask Azure for the size (ADR-0034).");
    }

    // Room under the subscription's vCPU quotas for one more VM of each listed size: its family's and the region's total.
    // A size the region doesn't offer is azure-sizes'; one whose family Azure doesn't name is held to the total alone.
    private async Task<PreflightCheck> QuotaAsync(CancellationToken cancellationToken)
    {
        var noRoom = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            var quotas = (await cloud.QuotasAsync(environment.Region!, cancellationToken))
                .GroupBy(quota => quota.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var configured in environment.Sizes)
            {
                if (await sizes.FindAsync(environment.Region!, configured.Type, cancellationToken) is not { } size)
                {
                    continue;
                }

                var vcpu = size.Type.Specification.Vcpu;
                foreach (var name in new[] { size.Family, RegionalQuota })
                {
                    if (name is not null && quotas.TryGetValue(name, out var quota) && quota.Limit - quota.Used < vcpu)
                    {
                        noRoom.Add($"{configured.Type} in {environment.Region!} ({vcpu} vCPUs; {quota.Name}: {quota.Used} of {quota.Limit} used)");
                        break;
                    }
                }
            }
        }

        return noRoom.Count == 0
            ? PreflightCheck.Passed(Quota, "The subscription's vCPU quotas leave room for one more VM of every size listed.")
            : PreflightCheck.Failed(
                Quota,
                $"The subscription's vCPU quotas leave no room for {string.Join(", ", noRoom)}: ask Azure for more (Quotas, Compute, in the portal; or az quota update), as deploy/azure/README.md says.");
    }

    // A check given its 10 seconds; what Azure refused, or its silence, is the check's failure.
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
            return PreflightCheck.Failed(name, $"Azure did not answer within {Limit.TotalSeconds:0} seconds.");
        }
        catch (WorkFailedException exception)
        {
            return PreflightCheck.Failed(name, exception.Message);
        }
    }
}
