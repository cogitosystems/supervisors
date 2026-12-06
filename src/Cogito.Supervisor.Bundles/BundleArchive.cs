using System.Formats.Tar;
using System.IO.Compression;

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// A bundle as it is downloaded, a <c>.tar.gz</c> whose entries are the bundle's files (ADR-0019): read without writing
/// anything to disk or running anything in it.
/// </summary>
public static class BundleArchive
{
    /// <summary>
    /// The manifest in the archive at <paramref name="tarGz"/>, read before anything in it is extracted or verified, so
    /// that a supervisor can refuse it by what it states (ADR-0062); <see langword="null"/> when it holds none.
    /// </summary>
    /// <exception cref="BundleException">The archive is not a <c>.tar.gz</c>, or its manifest is not one.</exception>
    public static BundleManifest? ReadManifest(string tarGz)
    {
        try
        {
            using var file = File.OpenRead(tarGz);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && Relative(entry.Name) == BundleLayout.ManifestName)
                {
                    using var contents = new StreamReader(entry.DataStream ?? Stream.Null);
                    return BundleManifest.Parse($"{tarGz}: {BundleLayout.ManifestName}", contents.ReadToEnd());
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException)
        {
            throw new BundleException($"{tarGz} is not a bundle: it is not a .tar.gz ({ex.Message}).", ex);
        }
    }

    /// <summary>An entry's name as a path relative to the bundle: <c>./manifest.json</c> is <c>manifest.json</c>.</summary>
    public static string Relative(string name)
    {
        while (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name[2..];
        }

        return name.TrimEnd('/');
    }
}
