using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.Providers.Tests;

// VmBundles' fixed script run by sh, as the test's own user, against a real folder in place of /var/lib/cogito/bundles,
// with a curl on PATH that records being run and fails (feature 0041 R3, ADR-0063).
[RunOn(OS.Linux)]
[UnsupportedOSPlatform("windows")]
public sealed class VmBundlesScriptTests : IDisposable
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string root = Directory.CreateTempSubdirectory("vm-bundles-").FullName;

    public VmBundlesScriptTests()
    {
        // made before any test takes away the right to write in root
        Directory.CreateDirectory(this.Bin);
        var curl = Path.Join(this.Bin, "curl");
        File.WriteAllText(curl, $"#!/bin/sh\ntouch '{this.CurlRan}'\nexit 22\n");
        File.SetUnixFileMode(curl, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private string Folder => Path.Join(this.root, "bundles");

    private string Bin => Path.Join(this.root, "bin");

    private string CurlRan => Path.Join(this.root, "curl-ran");

    [Test]
    public async Task AFolderTheRunnerCannotWriteIsRefusedBeforeDownloading()
    {
        SkipAsRoot();
        Directory.CreateDirectory(this.Folder);
        File.SetUnixFileMode(this.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var (code, output) = await this.FetchAsync();

        await Assert.That(code).IsEqualTo(2);
        await Assert.That(output.Trim()).IsEqualTo($"{this.Folder} is not writable by {Environment.UserName}: the provider makes it its runner's when it sets the machine up.");
        await Assert.That(File.Exists(this.CurlRan)).IsFalse();
    }

    [Test]
    public async Task AFolderTheRunnerCannotMakeIsRefusedBeforeDownloading()
    {
        SkipAsRoot();
        File.SetUnixFileMode(this.root, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var (code, output) = await this.FetchAsync();

        await Assert.That(code).IsEqualTo(2);
        await Assert.That(output).Contains($"{this.Folder} is not writable by");
        await Assert.That(File.Exists(this.CurlRan)).IsFalse();
    }

    [Test]
    public async Task AFolderTheRunnerOwnsGetsAsFarAsTheDownload()
    {
        var (code, output) = await this.FetchAsync();

        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output.Trim()).IsEqualTo("The bundle could not be downloaded from https://releases.example/bundle.tar.gz.");
        await Assert.That(File.Exists(this.CurlRan)).IsTrue();
        await Assert.That(File.GetUnixFileMode(this.Folder)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Test]
    public async Task AWholeBundleAlreadyThereIsReusedBeforeTheFolderIsChecked()
    {
        var content = Encoding.UTF8.GetBytes("a bundle");
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        Directory.CreateDirectory(this.Folder);
        var file = Path.Join(this.Folder, $"{sha256}.tar.gz");
        await File.WriteAllBytesAsync(file, content);
        File.SetUnixFileMode(this.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var (code, output) = await this.FetchAsync(sha256);

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(output.Trim()).IsEqualTo(file);
        await Assert.That(File.Exists(this.CurlRan)).IsFalse();
    }

    public void Dispose()
    {
        foreach (var folder in new[] { this.root, this.Folder }.Where(Directory.Exists))
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Delete(this.root, recursive: true);
    }

    // root writes any folder, so a refusal can't be seen as root
    private static void SkipAsRoot()
    {
        if (Environment.UserName == "root")
        {
            Skip.Test("root may write any folder, so the refusal is not seen as root.");
        }
    }

    private async Task<(int Code, string Output)> FetchAsync(string sha256 = Sha256)
    {
        var script = VmBundles.Script.Replace($"dir={VmBundles.Folder};", $"dir='{this.Folder}';", StringComparison.Ordinal);
        if (script == VmBundles.Script)
        {
            throw new InvalidOperationException("The script no longer names its folder as this test expects.");
        }

        var start = new ProcessStartInfo("sh", ["-c", script])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["PATH"] = $"{this.Bin}:{Environment.GetEnvironmentVariable("PATH")}",
                [VmBundles.ActionParameter] = "fetch",
                [VmBundles.Sha256Parameter] = sha256,
                [VmBundles.AddressParameter] = "https://releases.example/bundle.tar.gz",
            },
        };

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, output + error);
    }
}
