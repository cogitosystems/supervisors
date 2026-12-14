using System.Security.Cryptography;
using Cogito.Supervisor.Secrets;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Tests.Work;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Cogito.Supervisor.Host.Tests.Preflight;

/// <summary>
/// The supervisor's preflight (feature 0169, R1, R2; ADR-0329): the shared checks then the provider's, each bounded at
/// 10 s, over a fake machine and a fake platform; and that, over the real machine, it changes nothing.
/// </summary>
public sealed class PreflightTests : IDisposable
{
    private const string Data = "/var/lib/cogito/supervisor";

    private static readonly Uri Platform = new("http://platform.test/");

    private readonly FakePlatform platform = new("supervisors");
    private readonly FakeMachine machine = new();
    private readonly HttpClient http;
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-preflight-" + Guid.NewGuid().ToString("N"));

    public PreflightTests()
    {
        this.http = new HttpClient(this.platform);
    }

    public void Dispose()
    {
        this.http.Dispose();
        if (Directory.Exists(this.folder))
        {
            Directory.Delete(this.folder, recursive: true);
        }
    }

    [Test]
    public async Task EverySharedCheckPassesOnAMachineWithWhatItNeeds()
    {
        var checks = await this.RunAsync(new FakeProvider());

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo(
            ["platform", "secret-store", "disk", "data-folder", "fake"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(checks.Single(check => check.Name == "disk").Message).Contains("40.0 GiB free");
    }

    [Test]
    [Arguments(3.0, PreflightStatus.Warning, "3.0 GiB free")]
    [Arguments(0.5, PreflightStatus.Failed, "0.5 GiB free")]
    [Arguments(5.0, PreflightStatus.Passed, "5.0 GiB free")]
    [Arguments(1.0, PreflightStatus.Warning, "1.0 GiB free")]
    public async Task DiskIsAWarningUnderFiveGibAndFailedUnderOne(double gib, PreflightStatus status, string message)
    {
        this.machine.Free = (long)(gib * 1024 * 1024 * 1024);

        var disk = (await this.RunAsync(new FakeProvider())).Single(check => check.Name == "disk");

        await Assert.That(disk.Status).IsEqualTo(status);
        await Assert.That(disk.Message).Contains(message);
    }

    [Test]
    public async Task DiskPassesWhenHarnessesDataIsNotOnItsVolume()
    {
        this.machine.Free = 512L * 1024 * 1024;

        var disk = (await this.RunAsync(new FakeProvider { KeepsHarnessDataOnItsVolume = false })).Single(check => check.Name == "disk");

        await Assert.That(disk.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(disk.Message).Contains("0.5 GiB free");
    }

    [Test]
    public async Task ThePlatformUnreachableFails()
    {
        this.platform.Unreachable = 1;

        var check = (await this.RunAsync(new FakeProvider())).Single(check => check.Name == "platform");

        await Assert.That(check.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(check.Message).Contains("could not be reached");
    }

    [Test]
    public async Task ThePlatformNotHealthyFails()
    {
        this.platform.Healthy = false;

        var check = (await this.RunAsync(new FakeProvider())).Single(check => check.Name == "platform");

        await Assert.That(check.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(check.Message).Contains("503");
    }

    [Test]
    public async Task NoConnectionFailsThePlatformCheck()
    {
        var check = (await this.RunAsync(new FakeProvider(), connected: false)).Single(check => check.Name == "platform");

        await Assert.That(check.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(check.Message).Contains("connection key");
    }

    [Test]
    public async Task NoIdentityKeyPassesBeforeTheFirstConnectionAndFailsAfter()
    {
        var before = (await this.RunAsync(new FakeProvider(), identity: () => null)).Single(check => check.Name == "secret-store");
        var after = (await this.RunAsync(new FakeProvider(), identity: () => null, identityExpected: true)).Single(check => check.Name == "secret-store");
        var unreadable = (await this.RunAsync(new FakeProvider(), identity: () => throw new SecretsStoreException("The file is damaged."))).Single(check => check.Name == "secret-store");

        await Assert.That(before.Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(after.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(unreadable.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(unreadable.Message).Contains("The file is damaged.");
    }

    [Test]
    public async Task ADataFolderThatCannotBeWrittenFails()
    {
        this.machine.Refuse = true;

        var check = (await this.RunAsync(new FakeProvider())).Single(check => check.Name == "data-folder");

        await Assert.That(check.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(check.Message).Contains("harnesses");
    }

    [Test]
    public async Task AProviderCheckThatThrowsIsFailedWithItsMessage()
    {
        var checks = await this.RunAsync(new FakeProvider { Throws = new InvalidOperationException("The cloud said no.") });

        var failed = checks.Single(check => check.Name == "fake");
        await Assert.That(failed.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(failed.Message).IsEqualTo("The cloud said no.");
        await Assert.That(checks.Count).IsEqualTo(5);
    }

    [Test]
    public async Task AProviderCheckThatHangsIsFailedAfterTenSecondsAndTheOthersStillRun()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var provider = new FakeProvider { Hangs = true };

        var running = this.Preflight(provider, time: time).RunAsync(identityExpected: false, CancellationToken.None);

        // the bound is on the fake clock, so the test moves it on until the run is seen to end
        await Waits.UntilAsync(
            () =>
            {
                time.Advance(TimeSpan.FromSeconds(1));
                return running.IsCompleted;
            },
            "the preflight ending with its provider's check hung");

        var checks = await running;
        var hung = checks.Single(check => check.Name == "fake");
        await Assert.That(hung.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(hung.Message).Contains("10 s");
        await Assert.That(checks.Take(4).All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(provider.Cancelled).IsTrue();
    }

    [Test]
    public async Task ThePreflightChangesNothing()
    {
        var data = this.Folder("data");
        var harness = Directory.CreateDirectory(Path.Combine(data, "harnesses", Guid.NewGuid().ToString("N"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(harness, "gateway.pid"), "42");
        using var store = EncryptedFileSecretsStore.Open(Path.Combine(data, "secrets.dat"), RandomNumberGenerator.GetBytes(32));
        store.Set("supervisor-private-key", "the-key");
        store.Set("supervisor-node-id", "the-id");
        var files = Listing(data);

        var checks = await new SupervisorPreflight(
            new FakeProvider(),
            data,
            () => Platform,
            () => store.Get("supervisor-private-key"),
            new PreflightMachine(),
            this.http,
            TimeProvider.System,
            NullLogger<SupervisorPreflight>.Instance).RunAsync(identityExpected: true, CancellationToken.None);

        await Assert.That(checks.Single(check => check.Name == "data-folder").Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(checks.Single(check => check.Name == "secret-store").Status).IsEqualTo(PreflightStatus.Passed);
        await Assert.That(Listing(data)).IsEquivalentTo(files);
        await Assert.That(store.Get("supervisor-private-key")).IsEqualTo("the-key");
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo("the-id");
    }

    private static List<string> Listing(string folder) =>
        [.. Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(path => $"{Path.GetRelativePath(folder, path)}:{(File.Exists(path) ? new FileInfo(path).Length : -1)}")
            .Order(StringComparer.Ordinal)];

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(this.folder, name)).FullName;

    private Task<IReadOnlyList<PreflightCheck>> RunAsync(
        IHarnessProvider provider,
        bool connected = true,
        Func<string?>? identity = null,
        bool identityExpected = false) =>
        this.Preflight(provider, connected: connected, identity: identity).RunAsync(identityExpected, CancellationToken.None);

    private SupervisorPreflight Preflight(IHarnessProvider provider, TimeProvider? time = null, bool connected = true, Func<string?>? identity = null) =>
        new(
            provider,
            Data,
            () => connected ? Platform : null,
            identity ?? (() => "the-identity-key"),
            this.machine,
            this.http,
            time ?? TimeProvider.System,
            NullLogger<SupervisorPreflight>.Instance);

    /// <summary>A provider with one check, <c>fake</c>, that passes, throws or never returns.</summary>
    internal sealed class FakeProvider : IHarnessProvider
    {
        public Exception? Throws { get; init; }

        public bool Hangs { get; init; }

        public bool Cancelled { get; private set; }

        // the display name of its one type: changing it changes the catalogue composed over it
        public string TypeName { get; set; } = "Default";

        public string Kind => "fake";

        public bool KeepsHarnessDataOnItsVolume { get; init; } = true;

        public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

        public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("default", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), this.TypeName)]);

        public async Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken)
        {
            if (this.Throws is { } exception)
            {
                throw exception;
            }

            if (this.Hangs)
            {
                cancellationToken.Register(() => this.Cancelled = true);
                await new TaskCompletionSource().Task;
            }

            return [PreflightCheck.Passed("fake", "Fine.")];
        }
    }

    /// <summary>A machine with 40 GiB free whose files are made and deleted in memory.</summary>
    internal sealed class FakeMachine : IPreflightMachine
    {
        private readonly HashSet<string> files = new(StringComparer.Ordinal);

        public long Free { get; set; } = 40L * 1024 * 1024 * 1024;

        public bool Refuse { get; set; }

        public long FreeBytes(string path) => this.Free;

        public void CreateDirectory(string path)
        {
            if (this.Refuse)
            {
                throw new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
            }
        }

        public void CreateFile(string path)
        {
            if (!this.files.Add(path))
            {
                throw new IOException($"{path} exists.");
            }
        }

        public void DeleteFile(string path) => this.files.Remove(path);

        public bool FileExists(string path) => this.files.Contains(path);
    }
}
