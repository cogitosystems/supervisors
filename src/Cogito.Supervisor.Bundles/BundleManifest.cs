using System.Text.Json;

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// A bundle's <c>manifest.json</c> as it reads, before anything is held to it: the version, the runtime identifier, and
/// the launcher contracts its Setup speaks (ADR-0062), <see langword="null"/> where absent. <see cref="BundleLayout.Read"/>
/// refuses a manifest whose version or runtime identifier can't be used; a <c>launcher</c> that isn't a list of
/// <c>MAJOR.MINOR</c> strings is read as none, so that a bundle is driven as one without the field.
/// </summary>
public sealed record BundleManifest(string? Version, string? Rid, IReadOnlyList<string>? LauncherContracts)
{
    /// <summary>Reads the manifest in <paramref name="json"/>, the contents of <paramref name="path"/>.</summary>
    /// <exception cref="BundleException">It is not JSON, or not an object.</exception>
    public static BundleManifest Parse(string path, string json)
    {
        ManifestDocument? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, BundleJsonContext.Default.ManifestDocument);
        }
        catch (JsonException ex)
        {
            throw new BundleException($"{path} is not a bundle's manifest: {ex.Message}", ex);
        }

        return manifest is null
            ? throw new BundleException($"{path} is not a bundle's manifest: it is null.")
            : new BundleManifest(manifest.Version, manifest.Rid, ContractsIn(manifest.Launcher));
    }

    // a list of MAJOR.MINOR strings, or none
    private static List<string>? ContractsIn(JsonElement? launcher)
    {
        if (launcher is not { ValueKind: JsonValueKind.Array } list)
        {
            return null;
        }

        var contracts = new List<string>();
        foreach (var entry in list.EnumerateArray())
        {
            var contract = entry.ValueKind == JsonValueKind.String ? entry.GetString() : null;
            if (contract is null || !Bundles.LauncherContracts.IsVersion(contract))
            {
                return null;
            }

            contracts.Add(contract);
        }

        return contracts;
    }
}
