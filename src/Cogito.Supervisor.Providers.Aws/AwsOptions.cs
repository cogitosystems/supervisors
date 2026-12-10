using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers.Aws;

// The section Aws (R2, ADR-0050): the group whose tag scopes everything the supervisor makes and acts on in the account,
// required. Its harnesses' instance profile is cogito-<group>-harness, which the template makes (R22).
public sealed partial record AwsOptions(string Group)
{
    public const string Section = "Aws";

    public const string GroupKey = "Aws:Group";

    // The instance profile a machine's instance is given: AmazonSSMManagedInstanceCore alone (ADR-0056).
    public string InstanceProfile => $"cogito-{this.Group}-harness";

    // Reads and checks the section.
    // ProviderOptionsException: the group is missing or malformed, naming it and what to write (exit 1).
    public static AwsOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var group = configuration[GroupKey]?.Trim();
        if (string.IsNullOrEmpty(group))
        {
            throw new ProviderOptionsException(
                $"{GroupKey} is not set: set it to the group the supervisor's template was deployed with, whose tag cogito-group scopes what it may make and act on in the account (ADR-0050).");
        }

        if (!GroupName().IsMatch(group))
        {
            throw new ProviderOptionsException($"{GroupKey} is '{group}': a group is 1 to 32 lower-case letters, digits and hyphens.");
        }

        return new AwsOptions(group);
    }

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex GroupName();
}
