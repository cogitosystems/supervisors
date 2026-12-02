// Copied from cogitosystems/cogito2@54d2323a6b8548e1a123d0b34d4f39c22a0c1aff,
// gateway/src/Cogito2.Gateway.Setup/Bundles/Checksums.cs (feature 0001, ADR-0007), over System.IO rather than Setup's
// host, refusing with a BundleException, and less Matches, which only Setup's staging used.
// The ADRs it names are cogito2's.

using System.Security.Cryptography;

namespace Cogito.Supervisor.Bundles;

/// <summary>
/// A bundle's <c>SHA256SUMS</c>: <c>&lt;hex&gt;  &lt;relative path&gt;</c> for every file but itself and its signature,
/// <c>SHA256SUMS.sig</c>, as <c>sha256sum</c> writes it. A folder verifies when every listed file is there and matches,
/// and there is no file it does not list.
/// </summary>
public static class Checksums
{
    public const string FileName = "SHA256SUMS";

    private const int HexLength = 64;

    /// <summary>Verifies <paramref name="folder"/> against the checksums it holds, naming the first file that is wrong.</summary>
    /// <exception cref="BundleException">The folder has no checksums, or a file is missing, changed, unlisted or a link.</exception>
    public static void Verify(string folder) => Verify(folder, Read(folder));

    /// <summary>The checksums <paramref name="folder"/> lists, by relative path.</summary>
    internal static IReadOnlyDictionary<string, string> Read(string folder) =>
        Parse(Path.Join(folder, FileName), ReadBytes(folder));

    /// <summary>
    /// The bytes of <paramref name="folder"/>'s <c>SHA256SUMS</c>, read once: what is signed is what is then parsed.
    /// A link is refused, since what it points at could change between reads.
    /// </summary>
    internal static byte[] ReadBytes(string folder)
    {
        var path = Path.Join(folder, FileName);
        if (!File.Exists(path))
        {
            throw new BundleException($"{folder} is not a bundle: it has no {FileName}.");
        }

        if (BundleFiles.IsLink(path))
        {
            throw new BundleException($"{path} is a link: a bundle holds files alone.");
        }

        return File.ReadAllBytes(path);
    }

    /// <summary>The checksums in <paramref name="contents"/>, the bytes of the <c>SHA256SUMS</c> at <paramref name="path"/>.</summary>
    internal static IReadOnlyDictionary<string, string> Parse(string path, byte[] contents)
    {
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in System.Text.Encoding.UTF8.GetString(contents).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var hex = line.Length > HexLength + 1 ? line[..HexLength] : string.Empty;
            var name = hex.Length == 0 ? string.Empty : line[HexLength..].TrimStart(' ', '\t', '*');
            if (name.StartsWith("./", StringComparison.Ordinal))
            {
                name = name[2..];
            }

            if (!hex.All(char.IsAsciiHexDigit) || !IsRelative(name) || !sums.TryAdd(name, hex.ToLowerInvariant()))
            {
                throw new BundleException($"{path} is not a list of checksums: '{line}'.");
            }

            // the signature is over this list, so the list cannot hold it (ADR-0282)
            if (name is FileName or BundleSignature.FileName)
            {
                throw new BundleException($"{path} lists {name}, which a bundle's checksums never list.");
            }
        }

        return sums;
    }

    /// <summary>Verifies <paramref name="folder"/> against <paramref name="expected"/>, naming the first file that is wrong.</summary>
    internal static void Verify(string folder, IReadOnlyDictionary<string, string> expected)
    {
        var files = BundleFiles.List(folder).Where(file => file is not (FileName or BundleSignature.FileName)).ToHashSet(StringComparer.Ordinal);

        foreach (var (name, sum) in expected.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var path = BundleFiles.Under(folder, name);
            if (!files.Contains(name))
            {
                throw new BundleException($"{path} is missing: {FileName} lists it.");
            }

            if (BundleFiles.IsLink(path))
            {
                throw new BundleException($"{path} is a link: a bundle holds files alone.");
            }

            if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) != sum)
            {
                throw new BundleException($"{path} does not match its checksum in {FileName}.");
            }
        }

        if (files.Order(StringComparer.Ordinal).FirstOrDefault(file => !expected.ContainsKey(file)) is { } unlisted)
        {
            throw new BundleException($"{BundleFiles.Under(folder, unlisted)} is not listed in {FileName}.");
        }
    }

    private static bool IsRelative(string name) =>
        name.Length > 0
        && !name.StartsWith('/')
        && !name.Contains('\\')
        && !name.Contains(':')
        && name.Split('/').All(part => part.Length > 0 && part != "." && part != "..");
}
