using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers.Azure;

// The section Azure (R2, ADR-0031): the subscription and the one resource group the supervisor acts in, both required.
public sealed partial record AzureOptions(Guid Subscription, string ResourceGroup)
{
    public const string Section = "Azure";

    public const string SubscriptionKey = "Azure:Subscription";

    public const string ResourceGroupKey = "Azure:ResourceGroup";

    // Reads and checks the section.
    // ProviderOptionsException: a setting is missing or not one Azure takes, naming it and what to write (exit 1).
    public static AzureOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var subscription = configuration[SubscriptionKey]?.Trim();
        if (string.IsNullOrEmpty(subscription))
        {
            throw new ProviderOptionsException(
                $"{SubscriptionKey} is not set: set it to the id of the Azure subscription the harnesses' resource group is in (a GUID).");
        }

        if (!Guid.TryParse(subscription, out var id))
        {
            throw new ProviderOptionsException($"{SubscriptionKey} is '{subscription}': it is the subscription's id, a GUID.");
        }

        var group = configuration[ResourceGroupKey]?.Trim();
        if (string.IsNullOrEmpty(group))
        {
            throw new ProviderOptionsException(
                $"{ResourceGroupKey} is not set: set it to the name of the resource group the supervisor makes its harnesses' VMs in, on which its identity is Contributor (ADR-0031).");
        }

        if (!GroupName().IsMatch(group) || group.EndsWith('.'))
        {
            throw new ProviderOptionsException(
                $"{ResourceGroupKey} is '{group}': a resource group's name is 1 to 90 letters, digits, '-', '_', '.', '(' and ')', and does not end in '.'.");
        }

        return new AzureOptions(id, group);
    }

    [GeneratedRegex(@"^[\p{L}\p{N}\-_.()]{1,90}$")]
    private static partial Regex GroupName();
}
