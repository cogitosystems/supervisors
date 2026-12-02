using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cogito.Supervisor.Install.Tests;

/// <summary>
/// A release of the <c>local</c> supervisor for one runtime identifier, as the releases repository publishes it
/// (ADR-0015, ADR-0016): its archive's files, then <c>SHA256SUMS</c> over them and <c>SHA256SUMS.sig</c> by a key. Its
/// <c>supervisor.sh</c> only records the arguments it was run with, in <c>installed-with</c> beside it.
/// </summary>
public sealed class OfficialRelease
{
    public const string Variant = "local";

    /// <summary>What the installer runs: it records its arguments, one a line.</summary>
    private const string Recorder = """
        #!/bin/sh
        printf '%s\n' "$@" >"$(dirname "$(readlink -f "$0")")/installed-with"

        """;

    public OfficialRelease(string version, string rid)
    {
        this.Version = version;
        this.Rid = rid;
        this.Files["cogito-supervisor"] = Encoding.UTF8.GetBytes($"#!/bin/sh\n# the {Variant} supervisor {version} for {rid}\n");
        this.Files["appsettings.json"] = "{}\n"u8.ToArray();
        this.Files["supervisor.sh"] = Encoding.UTF8.GetBytes(Recorder.ReplaceLineEndings("\n"));
        this.Files["inputs.json"] = Encoding.UTF8.GetBytes(
            $$"""{ "kind": "supervisor", "variant": "{{Variant}}", "version": "{{version}}", "rid": "{{rid}}", "commit": "0123456789abcdef0123456789abcdef01234567" }""" + "\n");
    }

    public string Version { get; }

    public string Rid { get; }

    /// <summary>The archive's files by name: change them before or after <see cref="Sign"/> as a scenario needs.</summary>
    public SortedDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Where the index says it is, under <c>supervisor/</c>.</summary>
    public string Path => $"{Variant}/{this.Version}/supervisor-{Variant}-{this.Version}-{this.Rid}.tar.gz";

    /// <summary>Adds <c>SHA256SUMS</c> over the files there are, and <c>SHA256SUMS.sig</c> over that by <paramref name="key"/>.</summary>
    public OfficialRelease Sign(ECDsa key)
    {
        var sums = string.Concat(this.Files.Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Value))}  {file.Key}\n"));
        this.Files["SHA256SUMS"] = Encoding.UTF8.GetBytes(sums);
        this.Files["SHA256SUMS.sig"] = key.SignData(this.Files["SHA256SUMS"], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return this;
    }

    /// <summary>The archive: a gzipped tar of its files, every one root's, the programs <c>0755</c>.</summary>
    public byte[] Archive()
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, contents) in this.Files)
            {
                var program = name is "cogito-supervisor" or "supervisor.sh";
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    Mode = program
                        ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
                        : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                    Uid = 0,
                    Gid = 0,
                    DataStream = new MemoryStream(contents),
                });
            }
        }

        return output.ToArray();
    }

    /// <summary>
    /// The supervisor index listing <paramref name="releases"/> (ADR-0016), indented as a person would read it; each
    /// archive's <c>sha256</c> is its own unless <paramref name="sha256"/> says otherwise.
    /// </summary>
    public static byte[] Index(IEnumerable<(OfficialRelease Release, byte[] Archive)> releases, Func<OfficialRelease, string>? sha256 = null)
    {
        var versions = new JsonArray();
        foreach (var group in releases.GroupBy(release => release.Release.Version))
        {
            var archives = new JsonArray();
            foreach (var (release, archive) in group)
            {
                archives.Add(new JsonObject
                {
                    ["rid"] = release.Rid,
                    ["path"] = release.Path,
                    ["sha256"] = sha256?.Invoke(release) ?? Convert.ToHexStringLower(SHA256.HashData(archive)),
                    ["executable_sha256"] = Convert.ToHexStringLower(SHA256.HashData(release.Files["cogito-supervisor"])),
                });
            }

            versions.Add(new JsonObject
            {
                ["version"] = group.Key,
                ["published_at"] = "2026-12-02T10:00:00Z",
                ["commit"] = "0123456789abcdef0123456789abcdef01234567",
                ["archives"] = archives,
            });
        }

        var index = new JsonObject
        {
            ["version"] = 1,
            ["variants"] = new JsonArray
            {
                // another variant's, which the installer passes over
                new JsonObject { ["name"] = "azure", ["releases"] = new JsonArray() },
                new JsonObject { ["name"] = Variant, ["releases"] = versions },
            },
        };

        return Encoding.UTF8.GetBytes(index.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }));
    }
}
