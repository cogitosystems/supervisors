using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>
/// Harness bundles as cogito2's build writes them (cogito2 feature 0009): a <c>.tar.gz</c> of a manifest, a gateway and a
/// Setup, their <c>SHA256SUMS</c>, and its signature by a key made for this run, which the tests' verifier alone trusts.
/// </summary>
internal static class TestBundles
{
    public static ECDsa Trusted { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static ECDsa Stranger { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>A verifier trusting <see cref="Trusted"/> alone, as <c>test-1</c>.</summary>
    public static SignatureVerifier Verifier { get; } = new([new BundleKey("test-1", Trusted.ExportSubjectPublicKeyInfoPem())]);

    /// <summary>A bundle's files, by relative path: its Setup holds <c>setup, &lt;version&gt;</c>.</summary>
    public static Dictionary<string, byte[]> Files(string version, string rid = "linux-x64", string? launcher = null)
    {
        var manifest = launcher is null
            ? $$"""{ "version": "{{version}}", "rid": "{{rid}}" }"""
            : $$"""{ "version": "{{version}}", "rid": "{{rid}}", "launcher": {{launcher}} }""";
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["manifest.json"] = Encoding.UTF8.GetBytes(manifest),
            ["gateway/Cogito2.Gateway.Host"] = Encoding.UTF8.GetBytes($"the gateway, {version}"),
            ["setup/Cogito2.Gateway.Setup"] = Encoding.UTF8.GetBytes($"setup, {version}"),
        };
    }

    /// <summary>Writes <paramref name="files"/>, signed by <paramref name="key"/>, as a <c>.tar.gz</c> at <paramref name="path"/>.</summary>
    public static string Write(string path, Dictionary<string, byte[]> files, ECDsa? key = null, Action<TarWriter>? more = null)
    {
        var sums = Encoding.UTF8.GetBytes(string.Concat(files
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Value))}  {file.Key}\n")));
        var signed = new Dictionary<string, byte[]>(files, StringComparer.Ordinal)
        {
            ["SHA256SUMS"] = sums,
            ["SHA256SUMS.sig"] = (key ?? Trusted).SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./"));
        foreach (var (name, contents) in signed)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./" + name)
            {
                Mode = name.StartsWith("setup/", StringComparison.Ordinal) ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100,
                DataStream = new MemoryStream(contents),
            });
        }

        more?.Invoke(tar);
        return path;
    }
}
