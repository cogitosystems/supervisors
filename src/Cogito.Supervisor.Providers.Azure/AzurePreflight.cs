namespace Cogito.Supervisor.Providers.Azure;

// The azure provider's own checks (R13, ADR-0329), beside the ones every provider shares: each reads, lists or asks,
// changes nothing, and is given 10 seconds.
internal sealed class AzurePreflight(IAzureCloud cloud, AzureOptions options, CatalogueOptions catalogue, AzureSizes sizes, TimeProvider time)
{
    public const string Identity = "azure-identity";

    public const string Group = "azure-group";

    public const string Regions = "azure-regions";

    public const string Sizes = "azure-sizes";

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // What the provider does in its group (ADR-0031, ADR-0032, ADR-0036, ADR-0044): make and delete VMs, start, restart and
    // deallocate them, run commands on them, and make their NICs, addresses and the region's network. Contributor includes
    // them all.
    public static readonly IReadOnlyList<string> Actions =
    [
        "Microsoft.Compute/virtualMachines/write",
        "Microsoft.Compute/virtualMachines/delete",
        "Microsoft.Compute/virtualMachines/start/action",
        "Microsoft.Compute/virtualMachines/deallocate/action",
        "Microsoft.Compute/virtualMachines/restart/action",
        "Microsoft.Compute/virtualMachines/runCommands/write",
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
            return [identity, PreflightCheck.Failed(Group, notChecked), PreflightCheck.Failed(Regions, notChecked), PreflightCheck.Failed(Sizes, notChecked)];
        }

        return
        [
            identity,
            await this.CheckAsync(Group, this.GroupAsync, cancellationToken),
            await this.CheckAsync(Regions, this.RegionsAsync, cancellationToken),
            await this.CheckAsync(Sizes, this.SizesAsync, cancellationToken),
        ];
    }

    private async Task<PreflightCheck> IdentityAsync(CancellationToken cancellationToken)
    {
        await cloud.AuthenticateAsync(cancellationToken);
        return PreflightCheck.Passed(Identity, "The supervisor's identity is issued a token for Azure Resource Manager.");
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
            if (!await cloud.IsRegionAsync(environment.Key, cancellationToken))
            {
                unknown.Add(environment.Key);
            }
        }

        return unknown.Count == 0
            ? PreflightCheck.Passed(Regions, $"Each environment is a region of the subscription: {string.Join(", ", catalogue.Environments.Select(environment => environment.Key))}.")
            : PreflightCheck.Failed(
                Regions,
                $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a region" : "are not regions")} of subscription {options.Subscription}: an environment's Key is an Azure region's name, such as westeurope.");
    }

    private async Task<PreflightCheck> SizesAsync(CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            var offered = await sizes.GetAsync(environment.Key, cancellationToken);
            missing.AddRange(environment.Sizes
                .Where(size => !offered.Any(type => string.Equals(type.Type, size.Type, StringComparison.OrdinalIgnoreCase)))
                .Select(size => $"{size.Type} in {environment.Key}"));
        }

        return missing.Count == 0
            ? PreflightCheck.Passed(Sizes, "Azure offers the subscription every size listed, in its region.")
            : PreflightCheck.Failed(
                Sizes,
                $"Azure doesn't offer the subscription {string.Join(", ", missing)}: list sizes the region offers it (az vm list-skus --location <region>), or ask Azure for the size (ADR-0034).");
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
