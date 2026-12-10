using System.Runtime.InteropServices;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host.Tests.Work;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cogito.Supervisor.Providers.Local.Tests;

/// <summary>
/// The assignment's bundle (#7, R1 to R3; ADR-0019): picked by this machine's runtime identifier, downloaded from its
/// address under a temporary name, its SHA-256 checked, renamed; every failure reported naming the release, and nothing
/// left behind; and the folder emptied once Setup has used it.
/// </summary>
public sealed class AssignmentBundlesTests : IDisposable
{
    private readonly string data = Path.Combine(Path.GetTempPath(), "cogito-bundles-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDownloads downloads = new();

    public AssignmentBundlesTests()
    {
        Directory.CreateDirectory(this.data);
    }

    private string Folder => Path.Combine(this.data, "bundles");

    public void Dispose()
    {
        if (Directory.Exists(this.data))
        {
            Directory.Delete(this.data, recursive: true);
        }
    }

    [Test]
    public async Task ItDownloadsThisMachinesBundleFromItsAddressAndNamesItByItsSha256()
    {
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64", "linux-arm64"));

        var bundle = await this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None);

        var address = EchoRelease.Address("1.0.0", "linux-x64");
        await Assert.That(this.downloads.Requested).IsEquivalentTo([address]);
        await Assert.That(bundle.Path).IsEqualTo(Path.Combine(this.Folder, $"{EchoRelease.Sha256(address)}.tar.gz"));
        await Assert.That(await File.ReadAllBytesAsync(bundle.Path)).IsEquivalentTo(EchoRelease.Content(address));
        await Assert.That(Directory.GetFiles(this.Folder)).IsEquivalentTo([bundle.Path]);
    }

    [Test]
    public async Task AnUpperCaseSha256IsTheSameDigest()
    {
        var assigned = EchoRelease.Bundles("1.0.0", "linux-x64")[0];
        var work = Work([assigned with { Sha256 = assigned.Sha256.ToUpperInvariant() }]);

        var bundle = await this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None);

        await Assert.That(Path.GetFileName(bundle.Path)).IsEqualTo($"{assigned.Sha256}.tar.gz");
    }

    [Test]
    public async Task WithNoBundleForThisMachineItFailsNamingTheReleaseAndDownloadsNothing()
    {
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64", "win-x64"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-arm64").GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo("echo 1.0.0 has no bundle for linux-arm64.");
        await Assert.That(this.downloads.Requested).IsEmpty();
    }

    [Test]
    public async Task WithNoBundlesAtAllItFailsTheSame()
    {
        var work = Work(null);

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).IsEqualTo("echo 1.0.0 has no bundle for linux-x64.");
    }

    [Test]
    public async Task ADownloadWhoseSha256DiffersFailsNamingBothAndLeavesNothing()
    {
        this.downloads.Replaced = [1, 2, 3];
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None));

        var expected = EchoRelease.Sha256(EchoRelease.Address("1.0.0", "linux-x64"));
        var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([1, 2, 3]));
        await Assert.That(failure!.Message).Contains("echo 1.0.0");
        await Assert.That(failure.Message).Contains(expected);
        await Assert.That(failure.Message).Contains(actual);
        await Assert.That(Directory.EnumerateFileSystemEntries(this.Folder)).IsEmpty();
    }

    [Test]
    public async Task ADownloadThatAnswers404FailsNamingTheAddressAndTheStatusAndLeavesNothing()
    {
        this.downloads.Missing = true;
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).Contains("echo 1.0.0");
        await Assert.That(failure.Message).Contains(EchoRelease.Address("1.0.0", "linux-x64"));
        await Assert.That(failure.Message).Contains("404");
        await Assert.That(Directory.EnumerateFileSystemEntries(this.Folder)).IsEmpty();
    }

    [Test]
    public async Task ADownloadCutShortFailsNamingTheAddressAndLeavesNothing()
    {
        this.downloads.CutShort = true;
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).Contains(EchoRelease.Address("1.0.0", "linux-x64"));
        await Assert.That(Directory.EnumerateFileSystemEntries(this.Folder)).IsEmpty();
    }

    [Test]
    public async Task AnAddressThatIsNotOneIsRefusedBeforeAnythingIsFetched()
    {
        var work = Work([new WorkBundle("linux-x64", "file:///etc/passwd", new string('0', 64))]);

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).Contains("no address to download it from");
        await Assert.That(this.downloads.Requested).IsEmpty();
    }

    [Test]
    public async Task ASha256ThatIsNotOneIsRefusedBeforeAnythingIsFetched()
    {
        var work = Work([new WorkBundle("linux-x64", EchoRelease.Address("1.0.0", "linux-x64"), "../../etc/cron.d/x")]);

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).Contains("no SHA-256 to check it by");
        await Assert.That(this.downloads.Requested).IsEmpty();
    }

    [Test]
    public async Task OnAMachineLocalDoesNotRunItFailsSayingSo()
    {
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64"));

        var failure = await Assert.ThrowsAsync<WorkFailedException>(() => this.Bundles(null).GetAsync(work, "1.0.0", CancellationToken.None));

        await Assert.That(failure!.Message).Contains("Linux, x64 or arm64");
        await Assert.That(this.downloads.Requested).IsEmpty();
    }

    [Test]
    public async Task OnceUsedTheFolderIsEmptiedOfItAndOfWhatEarlierVersionsLeft()
    {
        Directory.CreateDirectory(this.Folder);
        await File.WriteAllBytesAsync(Path.Combine(this.Folder, "gateway-1.2.0-linux-x64.tar.gz"), [9]);
        await File.WriteAllBytesAsync(Path.Combine(this.Folder, "gateway-1.3.0-linux-x64.tar.gz.download"), [9]);
        var bundles = this.Bundles("linux-x64");
        var bundle = await bundles.GetAsync(Work(EchoRelease.Bundles("1.0.0", "linux-x64")), "1.0.0", CancellationToken.None);

        await bundles.InstalledAsync(bundle, CancellationToken.None);

        await Assert.That(Directory.EnumerateFileSystemEntries(this.Folder)).IsEmpty();
    }

    [Test]
    public async Task ItsRuntimeIdentifierIsLinuxX64OrArm64()
    {
        await Assert.That(AssignmentBundles.RidOf(linux: true, Architecture.X64)).IsEqualTo("linux-x64");
        await Assert.That(AssignmentBundles.RidOf(linux: true, Architecture.Arm64)).IsEqualTo("linux-arm64");
        await Assert.That(AssignmentBundles.RidOf(linux: true, Architecture.Arm)).IsNull();
        await Assert.That(AssignmentBundles.RidOf(linux: false, Architecture.X64)).IsNull();
    }

    // Feature 0040, R6: the manifest is read from the bundle as downloaded, for the launcher contracts its Setup speaks
    [Test]
    [Arguments("""{ "version": "1.4.0", "rid": "linux-x64", "launcher": ["3.0"] }""", "3.0")]
    [Arguments("""{ "version": "1.4.0", "rid": "linux-x64", "launcher": ["2.6", "3.0"] }""", "2.6 3.0")]
    [Arguments("""{ "version": "1.4.0", "rid": "linux-x64" }""", null)]
    public async Task TheBundlesLauncherContractsAreReadFromItsManifest(string manifest, string? contracts)
    {
        this.downloads.Replaced = TarGz(("./manifest.json", manifest), ("./setup/Cogito2.Gateway.Setup", "setup"));
        var address = EchoRelease.Address("1.4.0", "linux-x64");
        var work = Work([new WorkBundle("linux-x64", address, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(this.downloads.Replaced)))]);

        var bundle = await this.Bundles("linux-x64").GetAsync(work, "1.4.0", CancellationToken.None);

        await Assert.That(bundle.LauncherContracts is null ? null : string.Join(' ', bundle.LauncherContracts)).IsEqualTo(contracts);
        await Assert.That(File.Exists(bundle.Path)).IsTrue();
    }

    [Test]
    public async Task ABundleWhoseManifestCantBeReadStatesNone()
    {
        var work = Work(EchoRelease.Bundles("1.0.0", "linux-x64"));

        var bundle = await this.Bundles("linux-x64").GetAsync(work, "1.0.0", CancellationToken.None);

        await Assert.That(bundle.LauncherContracts).IsNull();
    }

    private static byte[] TarGz(params (string Name, string Contents)[] files)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new System.Formats.Tar.TarWriter(gzip, System.Formats.Tar.TarEntryFormat.Pax))
        {
            foreach (var (name, contents) in files)
            {
                tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(contents)),
                });
            }
        }

        return buffer.ToArray();
    }

    private static FakeReporter Work(IReadOnlyList<WorkBundle>? bundles) =>
        new(new WorkAssignment(
            Guid.NewGuid().ToString("N"),
            FakeReporter.MachineId,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            WorkAssignment.Deploy,
            KeepData: true,
            "1.0.0",
            new WorkTarget(1, "running"),
            EchoRelease.Runtime,
            bundles));

    private AssignmentBundles Bundles(string? rid) =>
        new(this.data, new HttpClient(this.downloads), NullLogger<AssignmentBundles>.Instance, rid);
}
