using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

// A catalogue as the supervisor reports it, and the configured sizes it left out because the provider has no such type
// in their environment, each "environment/size (type)".
public sealed record ComposedCatalogue(CatalogueBody Body, IReadOnlyList<string> Missing);

// An environment the configuration declares, with the location its provider derived for it (ADR-0064) and the
// provider's types there.
public sealed record DeclaredEnvironment(ConfiguredEnvironment Configured, string Location, IReadOnlyList<ProviderType> Types)
{
    // The environment as a log line names it: its region, or "machine" for a machine-bound kind's.
    public string Named => this.Configured.Region ?? "machine";
}

// Makes the catalogue (R3, ADR-0460): per environment, the configured sizes whose type the provider has there, keeping
// their key, name, tier and default; or, with none configured, every type the provider has, keyed and named by its type.
// The default is the one marked, else the first listed, else the smallest by vCPU, then memory, then disk.
public static partial class CatalogueComposer
{
    public static ComposedCatalogue Compose(IReadOnlyList<DeclaredEnvironment> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);

        var environments = new List<CatalogueEnvironmentBody>();
        var missing = new List<string>();
        foreach (var each in declared)
        {
            var environment = each.Configured;
            var types = each.Types;
            var sizes = new List<(string Key, string? DisplayName, string? Tier, bool Marked, SizeSpecification Specification)>();

            if (environment.Sizes.Count == 0)
            {
                foreach (var type in types)
                {
                    var key = KeyOf(type.Type);
                    if (key.Length > 0 && sizes.All(held => held.Key != key))
                    {
                        sizes.Add((key, type.DisplayName ?? type.Type, null, false, type.Specification));
                    }
                }
            }
            else
            {
                foreach (var size in environment.Sizes)
                {
                    if (types.FirstOrDefault(type => string.Equals(type.Type, size.Type, StringComparison.Ordinal)) is { } type)
                    {
                        sizes.Add((size.Key, size.DisplayName, size.Tier, size.Default, type.Specification));
                    }
                    else
                    {
                        missing.Add($"{each.Named}/{size.Key} ({size.Type})");
                    }
                }
            }

            var fallback = sizes.FindIndex(size => size.Marked);
            if (fallback < 0 && sizes.Count > 0)
            {
                fallback = environment.Sizes.Count > 0
                    ? 0
                    : sizes
                        .Select((size, at) => (size, at))
                        .OrderBy(held => held.size.Specification.Vcpu)
                        .ThenBy(held => held.size.Specification.MemoryMib)
                        .ThenBy(held => held.size.Specification.DiskGib)
                        .ThenBy(held => held.size.Key, StringComparer.Ordinal)
                        .First()
                        .at;
            }

            environments.Add(new CatalogueEnvironmentBody(
                each.Location,
                environment.DisplayName,
                environment.Tier,
                [
                    .. sizes.Select((size, at) => new CatalogueSizeBody(
                        size.Key,
                        size.DisplayName,
                        size.Tier,
                        at == fallback,
                        size.Specification.Vcpu,
                        size.Specification.MemoryMib,
                        size.Specification.DiskGib,
                        size.Specification.DiskFreeGib,
                        size.Specification.Architecture,
                        size.Specification.Os,
                        size.Specification.GpuCount is { } count ? new CatalogueGpuBody(count, size.Specification.GpuModel) : null)),
                ]));
        }

        return new ComposedCatalogue(new CatalogueBody(environments), missing);
    }

    // The provider's type a size in an environment is (#244 R3): the size named, or the environment's default when none
    // is, as Compose declares them; none when the environment does not offer it.
    public static string? TypeOf(ConfiguredEnvironment declared, string? size, IReadOnlyList<ProviderType> types)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(types);

        var sizes = Compose([new DeclaredEnvironment(declared, new string('0', 32), types)])
            .Body.Environments.Single().Sizes;
        if ((size is null ? sizes.FirstOrDefault(held => held.Default) : sizes.FirstOrDefault(held => held.Key == size)) is not { } chosen)
        {
            return null;
        }

        return declared.Sizes.Count > 0
            ? declared.Sizes.First(held => held.Key == chosen.Key).Type
            : types.First(type => KeyOf(type.Type) == chosen.Key).Type;
    }

    // A provider's identifier as a key: lower case, every run of other characters one hyphen (Standard_B2s: standard-b2s).
    public static string KeyOf(string type)
    {
        var key = NotSlug().Replace(type.ToLowerInvariant(), "-").Trim('-');
        return key.Length > CatalogueOptions.MaxKeyLength ? key[..CatalogueOptions.MaxKeyLength].TrimEnd('-') : key;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();
}
