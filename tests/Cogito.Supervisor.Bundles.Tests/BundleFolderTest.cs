using System.Security.Cryptography;
using System.Text;

namespace Cogito.Supervisor.Bundles.Tests;

/// <summary>
/// A bundle extracted into a temporary folder, deleted with the test: what Setup's tests built over their fake host
/// (cogitosystems/cogito2@54d2323a, <c>FakeHost.Bundle</c>), here on the real file system.
/// </summary>
public abstract class BundleFolderTest : IDisposable
{
    protected const string Version = "0.3.0";

    protected BundleFolderTest()
    {
        this.Folder = Path.Combine(Path.GetTempPath(), "cogito-bundle-" + Guid.NewGuid().ToString("N"));
        this.WriteAll(Bundle(Version));
    }

    protected string Folder { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.Folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A signed bundle's files, by relative path: a manifest, a gateway and its settings, and a Setup.</summary>
    protected static Dictionary<string, byte[]> Bundle(string version, string rid = "linux-arm64")
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["manifest.json"] = Encoding.UTF8.GetBytes($$"""{ "version": "{{version}}", "rid": "{{rid}}" }"""),
            ["gateway/Cogito2.Gateway.Host"] = Encoding.UTF8.GetBytes($"the gateway, {version}"),
            ["gateway/appsettings.json"] = Encoding.UTF8.GetBytes("{}"),
            ["setup/Cogito2.Gateway.Setup"] = Encoding.UTF8.GetBytes($"setup, {version}"),
        };

        return Resign(files);
    }

    /// <summary>
    /// Writes <paramref name="files"/>' <c>SHA256SUMS</c> again and signs it with <paramref name="key"/> (the tests'
    /// trusted key by default): what someone who changed a bundle and holds a key would do.
    /// </summary>
    protected static Dictionary<string, byte[]> Resign(Dictionary<string, byte[]> files, ECDsa? key = null)
    {
        files["SHA256SUMS"] = Sums(files);
        files["SHA256SUMS.sig"] = TestBundleKeys.Sign(files["SHA256SUMS"], key ?? TestBundleKeys.Trusted);
        return files;
    }

    /// <summary>A <c>SHA256SUMS</c> for <paramref name="files"/>, as <c>sha256sum</c> writes it: every file but itself and its signature.</summary>
    protected static byte[] Sums(IReadOnlyDictionary<string, byte[]> files) =>
        Encoding.UTF8.GetBytes(string.Concat(files
            .Where(file => file.Key is not ("SHA256SUMS" or "SHA256SUMS.sig"))
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Value))}  {file.Key}\n")));

    /// <summary>Replaces the folder's bundle with <paramref name="files"/>.</summary>
    protected void Replace(IReadOnlyDictionary<string, byte[]> files)
    {
        Directory.Delete(this.Folder, recursive: true);
        this.WriteAll(files);
    }

    protected void Write(string name, byte[] contents)
    {
        var path = Path.Combine(this.Folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
    }

    /// <summary>
    /// Makes <paramref name="name"/> a link to <paramref name="target"/>, skipping the test where this machine may make
    /// none (Windows without Developer Mode).
    /// </summary>
    protected void Link(string name, string target)
    {
        var path = Path.Combine(this.Folder, name);
        File.Delete(path);
        try
        {
            File.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            Skip.Test($"This machine may not make a symbolic link: {ex.Message}");
        }
    }

    private void WriteAll(IReadOnlyDictionary<string, byte[]> files)
    {
        foreach (var (name, contents) in files)
        {
            this.Write(name, contents);
        }
    }
}
