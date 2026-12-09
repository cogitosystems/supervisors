using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers;

// A size a configuration offers in an environment (ADR-0460): its key, display name and tier, the provider's type it is,
// and whether it is the environment's default.
public sealed record ConfiguredSize(string Key, string? DisplayName, string? Tier, string Type, bool Default);

// An environment a configuration declares (ADR-0459, ADR-0064): its region, for a cloud kind (none for a machine-bound one,
// whose environment is its machine), its display name and tier, and the sizes it narrows the provider's types to, none
// offering every type. It is named on the wire by the location its provider derives, never by anything configured here.
public sealed record ConfiguredEnvironment(string? Region, string? DisplayName, string? Tier, IReadOnlyList<ConfiguredSize> Sizes);

// The configuration is not a catalogue the supervisor can declare: it says why, and the host exits 2.
public sealed class CatalogueException(string message) : Exception(message);

// The section Catalogue (R1): for a cloud kind, Environments, each with its region and sizes; a machine-bound kind has
// none, its one environment being its machine (ADR-0064).
public sealed partial record CatalogueOptions(IReadOnlyList<ConfiguredEnvironment> Environments)
{
    public const string Section = "Catalogue";

    public const int MaxKeyLength = 63;

    // Reads and checks the section: regions and size keys are slugs, none repeated; at most one size of an environment is
    // its default; a machine-bound kind configures none; any other kind lists at least one environment. Environment and
    // an environment's Key, which named environments before protocol 1.9, are refused, naming what replaces them.
    public static CatalogueOptions Read(IConfiguration configuration, bool machineBound)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(Section);
        var listed = section.GetSection("Environments").GetChildren().ToList();

        if (section["Environment"] is { Length: > 0 })
        {
            throw new CatalogueException(
                "Catalogue:Environment is no longer read: an environment is where the supervisor is, which it works out itself (ADR-0064). Remove it, and name the environment in the web app.");
        }

        if (machineBound)
        {
            if (listed.Count > 0)
            {
                throw new CatalogueException(
                    "A machine-bound provider declares one environment, its machine, and configures none: remove Catalogue:Environments.");
            }

            return new CatalogueOptions([new ConfiguredEnvironment(null, null, null, [])]);
        }

        if (listed.Count == 0)
        {
            throw new CatalogueException("This provider deploys into the environments its configuration lists: list at least one in Catalogue:Environments.");
        }

        var environments = new List<ConfiguredEnvironment>();
        var regions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var environment in listed)
        {
            var where = $"Catalogue:Environments:{environment.Key}";
            if (environment["Key"] is { Length: > 0 })
            {
                throw new CatalogueException($"{where}:Key is no longer read: name the environment's region with {where}:Region (ADR-0064).");
            }

            var key = environment["Region"]?.Trim() ?? string.Empty;
            RequireSlug(key, $"{where}:Region");
            if (!regions.Add(key))
            {
                throw new CatalogueException($"The region '{key}' is listed twice in Catalogue:Environments.");
            }

            var sizes = new List<ConfiguredSize>();
            var sizeKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var size in environment.GetSection("Sizes").GetChildren())
            {
                var at = $"{where}:Sizes:{size.Key}";
                var sizeKey = size["Key"]?.Trim() ?? string.Empty;
                RequireSlug(sizeKey, $"{at}:Key");
                if (!sizeKeys.Add(sizeKey))
                {
                    throw new CatalogueException($"The size '{sizeKey}' is listed twice in environment '{key}'.");
                }

                if (size["Type"] is not { Length: > 0 } type)
                {
                    throw new CatalogueException($"{at}:Type names the provider's type the size '{sizeKey}' is.");
                }

                sizes.Add(new ConfiguredSize(sizeKey, Text(size["DisplayName"]), Tier(size["Tier"], $"{at}:Tier"), type.Trim(), Flag(size["Default"], $"{at}:Default")));
            }

            if (sizes.Count(size => size.Default) > 1)
            {
                throw new CatalogueException($"Environment '{key}' marks more than one size Default.");
            }

            environments.Add(new ConfiguredEnvironment(key, Text(environment["DisplayName"]), Tier(environment["Tier"], $"{where}:Tier"), sizes));
        }

        return new CatalogueOptions(environments);
    }

    public static bool IsSlug(string? value) => value is { Length: > 0 and <= MaxKeyLength } && Slug().IsMatch(value);

    private static void RequireSlug(string value, string where)
    {
        if (!IsSlug(value))
        {
            throw new CatalogueException($"{where} is '{value}': a key is 1 to {MaxKeyLength} lower-case letters, digits and hyphens, and starts with a letter or digit.");
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Tier(string? value, string where)
    {
        var tier = Text(value);
        if (tier is not null && !(tier.Length <= 32 && Slug().IsMatch(tier)))
        {
            throw new CatalogueException($"{where} is '{tier}': a tier is a slug of 1 to 32 characters.");
        }

        return tier;
    }

    private static bool Flag(string? value, string where) =>
        string.IsNullOrWhiteSpace(value) ? false
        : bool.TryParse(value, out var flag) ? flag
        : throw new CatalogueException($"{where} is '{value}': it is true or false.");

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex Slug();
}
