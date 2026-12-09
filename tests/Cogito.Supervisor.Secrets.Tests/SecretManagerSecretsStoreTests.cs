using Cogito.Supervisor.Secrets.Gcp;
using Grpc.Core;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>
/// The store <c>secretmanager</c> (feature 0051 R18): each entry the secret <c>&lt;StoreName&gt;-&lt;entry&gt;</c> in the
/// group's project, its own read when it opens and written through as a new version, the older destroyed; Secret Manager
/// the service account can't use stops it, saying which.
/// </summary>
public sealed class SecretManagerSecretsStoreTests
{
    private static readonly string[] Entries =
        ["supervisor-private-key", "supervisor-platform-url", "supervisor-node-id", "supervisor-enrollment-token"];

    [Test]
    public async Task EachEntryIsASecretOfItsNameUnderTheStoresNameLabelledWithTheStore()
    {
        var manager = new FakeSecretManager();
        var store = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);

        foreach (var name in Entries)
        {
            store.Set(name, "value of " + name);
        }

        await Assert.That(manager.Secrets.Keys).IsEquivalentTo(Entries.Select(entry => "cogito-test/eu-1-" + entry));
        await Assert.That(manager.Secrets["cogito-test/eu-1-supervisor-node-id"]).IsEqualTo("value of supervisor-node-id");
        await Assert.That(manager.Labels["cogito-test/eu-1-supervisor-node-id"]).IsEqualTo("cogito-store=eu-1");
        await Assert.That(store.Names).IsEquivalentTo(Entries);
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo("value of supervisor-node-id");
    }

    // Scenario: The store survives a restart
    [Test]
    public async Task AReplacedInstanceReadsTheSameEntriesBack()
    {
        var manager = new FakeSecretManager();
        var first = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);
        foreach (var name in Entries)
        {
            first.Set(name, "value of " + name);
        }

        var writes = manager.Writes;
        var again = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);

        await Assert.That(again.Names).IsEquivalentTo(Entries);
        foreach (var name in Entries)
        {
            await Assert.That(again.Get(name)).IsEqualTo("value of " + name);
        }

        await Assert.That(manager.Writes).IsEqualTo(writes);
    }

    [Test]
    public async Task AnotherSupervisorsEntriesHarnessKeysAndOtherProjectsAreNotRead()
    {
        var manager = new FakeSecretManager();
        manager.Secrets["cogito-test/eu-1-supervisor-private-key"] = "first's";
        manager.Secrets["cogito-test/eu-10-supervisor-private-key"] = "a longer name's";
        manager.Secrets["cogito-test/my-eu-1-supervisor-node-id"] = "a name it is within";
        manager.Secrets["cogito-test/harness-0f8e3c1d2b4a59687766554433221100"] = "a harness's key";
        manager.Secrets["other-project/eu-1-supervisor-node-id"] = "another project's";

        var store = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);

        await Assert.That(store.Names).IsEquivalentTo(["supervisor-private-key"]);
        await Assert.That(store.Get("supervisor-private-key")).IsEqualTo("first's");
        await Assert.That(manager.Read).IsEquivalentTo(["cogito-test/eu-1-supervisor-private-key"]);
    }

    [Test]
    public async Task ASetOfAnEntryThereIsANewVersion()
    {
        var manager = new FakeSecretManager();
        var store = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);

        store.Set("supervisor-enrollment-token", "first");
        store.Set("supervisor-enrollment-token", "second");

        await Assert.That(manager.Writes).IsEqualTo(2);
        await Assert.That(manager.Created).IsEqualTo(1);
        await Assert.That(manager.Secrets["cogito-test/eu-1-supervisor-enrollment-token"]).IsEqualTo("second");
        await Assert.That(store.Get("supervisor-enrollment-token")).IsEqualTo("second");
    }

    [Test]
    public async Task ARemoveDeletesTheSecret()
    {
        var manager = new FakeSecretManager();
        manager.Secrets["cogito-test/eu-1-supervisor-node-id"] = "node";
        var store = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);

        var removed = store.Remove("supervisor-node-id");
        var again = store.Remove("supervisor-node-id");

        await Assert.That(removed).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(manager.Deleted).IsEquivalentTo(["cogito-test/eu-1-supervisor-node-id"]);
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
    }

    [Test]
    public async Task PermissionDeniedIsRefusedNamingTheProjectTheStoreAndWhatToGrant()
    {
        var manager = new FakeSecretManager
        {
            OnList = new RpcException(new Status(StatusCode.PermissionDenied, "Permission 'secretmanager.secrets.list' denied")),
        };

        var refusal = Refusal(() => new SecretManagerSecretsStore("cogito-test", "eu-1", manager));

        await Assert.That(refusal.Message).Contains("could not read Secret Manager in the project cogito-test for eu-1-*");
        await Assert.That(refusal.Message).Contains("secretmanager.secrets.list");
        await Assert.That(refusal.Message).Contains("roles/secretmanager.admin");
    }

    [Test]
    public async Task ASetTheServiceAccountMayNotWriteIsRefusedAndNotKept()
    {
        var manager = new FakeSecretManager { OnCreate = new RpcException(new Status(StatusCode.PermissionDenied, "denied")) };
        var store = new SecretManagerSecretsStore("cogito-test", "eu-1", manager);

        var refusal = Refusal(() => store.Set("supervisor-node-id", "node"));

        await Assert.That(refusal.Message).Contains("could not write Secret Manager in the project cogito-test");
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
    }

    [Test]
    public async Task TheKindIsBoundToTheProjectItsSettingNames()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Gcp:Project", "cogito-test"), new("Store", "secretmanager"), new("StoreUri", "https://secretmanager.googleapis.com/"), new("StoreName", "eu-1")])
            .Build();

        var choice = StoreOptions.Resolve(configuration, [SecretManagerStoreKind.Instance])!;

        await Assert.That(((SecretManagerStoreKind)choice.Kind).Project).IsEqualTo("cogito-test");
        await Assert.That(SecretManagerStoreKind.Instance.Project).IsNull();
    }

    [Test]
    [Arguments(null)]
    [Arguments("Cogito-Test")]
    [Arguments("short")]
    [Arguments("ends-with-")]
    public async Task AKindWithNoProjectIsRefused(string? project)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Gcp:Project", project)]).Build();

        var refusal = Refusal(() => SecretManagerStoreKind.Instance.For(configuration));

        await Assert.That(refusal.Message).Contains("Gcp:Project");
    }

    [Test]
    [Arguments("https://secretmanager.googleapis.com/")]
    [Arguments("https://secretmanager.googleapis.com")]
    public async Task TheAddressIsSecretManagers(string address) =>
        await Assert.That(() => SecretManagerStoreKind.Instance.Validate(new Uri(address))).ThrowsNothing();

    [Test]
    [Arguments("http://secretmanager.googleapis.com/")]
    [Arguments("https://secretmanager.googleapis.com/v1/projects/x")]
    [Arguments("https://secretmanager.europe-west6.rep.googleapis.com/")]
    [Arguments("https://secretsmanager.eu-west-1.amazonaws.com/")]
    public async Task AnyOtherAddressIsRefused(string address)
    {
        var refusal = Refusal(() => SecretManagerStoreKind.Instance.Validate(new Uri(address)));

        await Assert.That(refusal.Message).Contains("https://secretmanager.googleapis.com/");
    }

    private static StoreKeyException Refusal(Action action)
    {
        try
        {
            action();
        }
        catch (StoreKeyException ex)
        {
            return ex;
        }

        throw new InvalidOperationException("Expected a StoreKeyException and none was thrown.");
    }

    /// <summary>Secrets by project and id, standing where Google's client would call Secret Manager.</summary>
    private sealed class FakeSecretManager : ISecretManager
    {
        public SortedDictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Labels { get; } = [];

        public List<string> Read { get; } = [];

        public List<string> Deleted { get; } = [];

        public int Writes { get; private set; }

        public int Created { get; private set; }

        public Exception? OnList { get; init; }

        public Exception? OnCreate { get; init; }

        // the name filter matches within a name
        public async IAsyncEnumerable<string> ListAsync(string project, string prefix, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (this.OnList is not null)
            {
                throw this.OnList;
            }

            await Task.Yield();
            foreach (var key in this.Secrets.Keys.ToList())
            {
                var (inProject, id) = Split(key);
                if (inProject == project && id.Contains(prefix, StringComparison.Ordinal))
                {
                    yield return id;
                }
            }
        }

        public Task<string?> ReadAsync(string project, string secret, CancellationToken cancellationToken)
        {
            this.Read.Add($"{project}/{secret}");
            return Task.FromResult(this.Secrets.GetValueOrDefault($"{project}/{secret}"));
        }

        public Task<bool> CreateAsync(string project, string secret, IReadOnlyDictionary<string, string> labels, CancellationToken cancellationToken)
        {
            if (this.OnCreate is not null)
            {
                throw this.OnCreate;
            }

            var key = $"{project}/{secret}";
            if (this.Labels.ContainsKey(key) || this.Secrets.ContainsKey(key))
            {
                return Task.FromResult(false);
            }

            this.Created++;
            this.Labels[key] = string.Join(",", labels.Select(label => $"{label.Key}={label.Value}"));
            return Task.FromResult(true);
        }

        public Task WriteAsync(string project, string secret, string value, CancellationToken cancellationToken)
        {
            this.Writes++;
            this.Secrets[$"{project}/{secret}"] = value;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string project, string secret, CancellationToken cancellationToken)
        {
            var key = $"{project}/{secret}";
            this.Deleted.Add(key);
            this.Labels.Remove(key);
            return Task.FromResult(this.Secrets.Remove(key));
        }

        private static (string Project, string Id) Split(string key)
        {
            var slash = key.IndexOf('/', StringComparison.Ordinal);
            return (key[..slash], key[(slash + 1)..]);
        }
    }
}
