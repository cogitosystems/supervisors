using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Cogito.Supervisor.Secrets.Aws;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>
/// The store <c>secretsmanager</c> (feature 0010 R19, ADR-0053): each entry the secret <c>&lt;StoreName&gt;-&lt;entry&gt;</c>
/// in the store's region, its own read when it opens and written through; Secrets Manager the role can't use stops it,
/// saying which.
/// </summary>
public sealed class SecretsManagerSecretsStoreTests
{
    private static readonly string[] Entries =
        ["supervisor-private-key", "supervisor-platform-url", "supervisor-node-id", "supervisor-enrollment-token"];

    // Scenario: A supervisor keeps its identity and connection in Secrets Manager
    [Test]
    public async Task EachEntryIsASecretOfItsNameUnderTheStoresNameTaggedWithTheStore()
    {
        var manager = new FakeSecretsManager();
        var store = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);

        foreach (var name in Entries)
        {
            store.Set(name, "value of " + name);
        }

        await Assert.That(manager.Secrets.Keys).IsEquivalentTo(Entries.Select(entry => "eu-1-" + entry));
        await Assert.That(manager.Secrets["eu-1-supervisor-node-id"]).IsEqualTo("value of supervisor-node-id");
        await Assert.That(manager.Tags["eu-1-supervisor-node-id"]).IsEqualTo("cogito-store=eu-1");
        await Assert.That(store.Names).IsEquivalentTo(Entries);
        await Assert.That(store.Get("supervisor-node-id")).IsEqualTo("value of supervisor-node-id");
    }

    // Scenario: A replaced task is the same supervisor
    [Test]
    public async Task AReplacedTaskReadsTheSameEntriesBack()
    {
        var manager = new FakeSecretsManager();
        var first = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);
        foreach (var name in Entries)
        {
            first.Set(name, "value of " + name);
        }

        var writes = manager.Writes;
        var again = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);

        await Assert.That(again.Names).IsEquivalentTo(Entries);
        foreach (var name in Entries)
        {
            await Assert.That(again.Get(name)).IsEqualTo("value of " + name);
        }

        await Assert.That(manager.Writes).IsEqualTo(writes);
    }

    // Scenario: The store reads only its own entries
    [Test]
    public async Task AnotherSupervisorsEntriesAndHarnessKeysAreNotRead()
    {
        var manager = new FakeSecretsManager();
        manager.Secrets["eu-1-supervisor-private-key"] = "first's";
        manager.Secrets["eu-2-supervisor-private-key"] = "second's";
        manager.Secrets["eu-10-supervisor-private-key"] = "a longer name's";
        manager.Secrets["harness-0f8e3c1d2b4a59687766554433221100"] = "a harness's key";
        manager.Secrets["EU-1-supervisor-node-id"] = "another case's";

        var store = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);

        await Assert.That(store.Names).IsEquivalentTo(["supervisor-private-key"]);
        await Assert.That(store.Get("supervisor-private-key")).IsEqualTo("first's");
        await Assert.That(manager.Got).IsEquivalentTo(["eu-1-supervisor-private-key"]);
    }

    [Test]
    public async Task ItIsReadOnceWhenItOpensAcrossPages()
    {
        var manager = new FakeSecretsManager { PageSize = 1 };
        manager.Secrets["eu-1-supervisor-node-id"] = "node";
        manager.Secrets["eu-1-supervisor-platform-url"] = "https://platform";
        var store = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);
        var reads = manager.Got.Count;

        _ = store.Get("supervisor-node-id");
        _ = store.Names;

        await Assert.That(reads).IsEqualTo(2);
        await Assert.That(manager.Got.Count).IsEqualTo(2);
        await Assert.That(store.Names).IsEquivalentTo(["supervisor-node-id", "supervisor-platform-url"]);
    }

    [Test]
    public async Task ASetOfAnEntryThereIsANewValue()
    {
        var manager = new FakeSecretsManager();
        var store = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);

        store.Set("supervisor-enrollment-token", "first");
        store.Set("supervisor-enrollment-token", "second");

        await Assert.That(manager.Writes).IsEqualTo(2);
        await Assert.That(manager.Secrets["eu-1-supervisor-enrollment-token"]).IsEqualTo("second");
        await Assert.That(store.Get("supervisor-enrollment-token")).IsEqualTo("second");
    }

    [Test]
    public async Task ARemoveDeletesTheSecretWithNoRecoveryWindow()
    {
        var manager = new FakeSecretsManager();
        manager.Secrets["eu-1-supervisor-node-id"] = "node";
        var store = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);

        var removed = store.Remove("supervisor-node-id");
        var again = store.Remove("supervisor-node-id");

        await Assert.That(removed).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(manager.ForceDeleted).IsEquivalentTo(["eu-1-supervisor-node-id"]);
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
    }

    [Test]
    public async Task AccessDeniedIsRefusedNamingTheRegionTheStoreAndWhatToGrant()
    {
        var manager = new FakeSecretsManager
        {
            OnList = new AmazonSecretsManagerException("User: arn:aws:sts::1:assumed-role/x is not authorized to perform: secretsmanager:ListSecrets")
            {
                ErrorCode = "AccessDeniedException",
                StatusCode = HttpStatusCode.BadRequest,
            },
        };

        var refusal = Refusal(() => new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager));

        await Assert.That(refusal.Message).Contains("could not read Secrets Manager in eu-west-1 for eu-1-*");
        await Assert.That(refusal.Message).Contains("400 AccessDeniedException");
        await Assert.That(refusal.Message).Contains("give the task role");
    }

    [Test]
    public async Task ARegionNotEnabledIsRefusedSayingSo()
    {
        var manager = new FakeSecretsManager
        {
            OnList = new AmazonSecretsManagerException("The security token included in the request is invalid.")
            {
                ErrorCode = "UnrecognizedClientException",
                StatusCode = HttpStatusCode.BadRequest,
            },
        };

        var refusal = Refusal(() => new SecretsManagerSecretsStore("ap-east-2", "eu-1", manager));

        await Assert.That(refusal.Message).Contains("is ap-east-2 a region enabled for the account?");
    }

    [Test]
    public async Task AnEndpointThatCannotBeReachedIsRefusedSayingSo()
    {
        var manager = new FakeSecretsManager { OnList = new AmazonClientException("Request failed.", new HttpRequestException("No such host is known.")) };

        var refusal = Refusal(() => new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager));

        await Assert.That(refusal.Message).Contains("eu-west-1");
        await Assert.That(refusal.Message).Contains("could not be reached");
    }

    [Test]
    public async Task CredentialsNotFoundAreRefusedSayingSo()
    {
        var manager = new FakeSecretsManager { OnList = new AmazonClientException("Failed to resolve AWS credentials.") };

        var refusal = Refusal(() => new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager));

        await Assert.That(refusal.Message).Contains("the credentials failed: Failed to resolve AWS credentials.");
    }

    [Test]
    public async Task ASetTheRoleMayNotWriteIsRefusedAndNotKept()
    {
        var manager = new FakeSecretsManager
        {
            OnCreate = new AmazonSecretsManagerException("not authorized") { ErrorCode = "AccessDeniedException", StatusCode = HttpStatusCode.BadRequest },
        };
        var store = new SecretsManagerSecretsStore("eu-west-1", "eu-1", manager);

        var refusal = Refusal(() => store.Set("supervisor-node-id", "node"));

        await Assert.That(refusal.Message).Contains("could not write Secrets Manager in eu-west-1");
        await Assert.That(store.Get("supervisor-node-id")).IsNull();
    }

    [Test]
    [Arguments("https://secretsmanager.eu-west-1.amazonaws.com/", "eu-west-1")]
    [Arguments("https://secretsmanager.us-gov-west-1.amazonaws.com", "us-gov-west-1")]
    public async Task TheKindReadsTheRegionFromTheAddress(string address, string region) =>
        await Assert.That(SecretsManagerStoreKind.Instance.RegionOf(new Uri(address))).IsEqualTo(region);

    [Test]
    [Arguments("http://secretsmanager.eu-west-1.amazonaws.com/")]
    [Arguments("https://secretsmanager.eu-west-1.amazonaws.com/eu-1")]
    [Arguments("https://cogito.vault.azure.net/")]
    [Arguments("https://secretsmanager.amazonaws.com/")]
    [Arguments("https://secretsmanager.eu-west-1.amazonaws.com:8443/")]
    public async Task AnyOtherAddressIsRefused(string address)
    {
        var refusal = Refusal(() => SecretsManagerStoreKind.Instance.Validate(new Uri(address)));

        await Assert.That(refusal.Message).Contains("https://secretsmanager.<region>.amazonaws.com/");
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

    /// <summary>Secrets in a region, standing where the client would call Secrets Manager.</summary>
    private sealed class FakeSecretsManager() : AmazonSecretsManagerClient(new AnonymousAWSCredentials(), RegionEndpoint.EUWest1)
    {
        public SortedDictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Tags { get; } = [];

        public List<string> Got { get; } = [];

        public List<string> ForceDeleted { get; } = [];

        public int Writes { get; private set; }

        public int PageSize { get; init; } = 100;

        public Exception? OnList { get; init; }

        public Exception? OnCreate { get; init; }

        public override Task<ListSecretsResponse> ListSecretsAsync(ListSecretsRequest request, CancellationToken cancellationToken = default)
        {
            if (this.OnList is not null)
            {
                throw this.OnList;
            }

            // the name filter matches a prefix, ignoring case
            var prefix = request.Filters.Single(filter => filter.Key == FilterNameStringType.Name).Values.Single();
            var matched = this.Secrets.Keys.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            var from = request.NextToken is { } token ? int.Parse(token, System.Globalization.CultureInfo.InvariantCulture) : 0;
            var page = matched.Skip(from).Take(this.PageSize).ToList();
            return Task.FromResult(new ListSecretsResponse
            {
                SecretList = [.. page.Select(name => new SecretListEntry { Name = name })],
                NextToken = from + page.Count < matched.Count ? (from + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            });
        }

        public override Task<GetSecretValueResponse> GetSecretValueAsync(GetSecretValueRequest request, CancellationToken cancellationToken = default)
        {
            this.Got.Add(request.SecretId);
            return this.Secrets.TryGetValue(request.SecretId, out var value)
                ? Task.FromResult(new GetSecretValueResponse { Name = request.SecretId, SecretString = value })
                : throw new ResourceNotFoundException("Secrets Manager can't find the specified secret.");
        }

        public override Task<CreateSecretResponse> CreateSecretAsync(CreateSecretRequest request, CancellationToken cancellationToken = default)
        {
            if (this.OnCreate is not null)
            {
                throw this.OnCreate;
            }

            if (this.Secrets.ContainsKey(request.Name))
            {
                throw new ResourceExistsException($"The operation failed because the secret {request.Name} already exists.");
            }

            this.Writes++;
            this.Secrets[request.Name] = request.SecretString;
            this.Tags[request.Name] = string.Join(",", request.Tags.Select(tag => $"{tag.Key}={tag.Value}"));
            return Task.FromResult(new CreateSecretResponse { Name = request.Name });
        }

        public override Task<PutSecretValueResponse> PutSecretValueAsync(PutSecretValueRequest request, CancellationToken cancellationToken = default)
        {
            this.Writes++;
            this.Secrets[request.SecretId] = request.SecretString;
            return Task.FromResult(new PutSecretValueResponse { Name = request.SecretId });
        }

        public override Task<DeleteSecretResponse> DeleteSecretAsync(DeleteSecretRequest request, CancellationToken cancellationToken = default)
        {
            if (request.ForceDeleteWithoutRecovery == true)
            {
                this.ForceDeleted.Add(request.SecretId);
            }

            this.Secrets.Remove(request.SecretId);
            return Task.FromResult(new DeleteSecretResponse { Name = request.SecretId });
        }
    }
}
