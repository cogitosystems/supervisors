using Google.Api.Gax.ResourceNames;
using Google.Cloud.SecretManager.V1;
using Google.Protobuf;
using Grpc.Core;

namespace Cogito.Supervisor.Secrets.Gcp;

// What the store and gcp's harness keys ask of Secret Manager, in one project: the seam they are tested at. A refusal is
// thrown as the client throws it (an RpcException), for the caller to say what it was doing.
internal interface ISecretManager
{
    // The ids of the project's secrets whose names begin with prefix (Secret Manager's name filter matches within a name,
    // so each is checked again here).
    IAsyncEnumerable<string> ListAsync(string project, string prefix, CancellationToken cancellationToken);

    // The value of the secret's latest version; null: no secret, or no version it can read.
    Task<string?> ReadAsync(string project, string secret, CancellationToken cancellationToken);

    // Makes the secret (automatic replication) with its labels and no version; false: it was there already.
    Task<bool> CreateAsync(string project, string secret, IReadOnlyDictionary<string, string> labels, CancellationToken cancellationToken);

    // Adds a version of value, and destroys every other version still enabled or disabled: one version is kept, the
    // latest.
    Task WriteAsync(string project, string secret, string value, CancellationToken cancellationToken);

    // Deletes the secret and its versions; false: there was none.
    Task<bool> DeleteAsync(string project, string secret, CancellationToken cancellationToken);
}

// Secret Manager through Google's client, as the Application Default Credentials: the metadata server's service account
// on Cloud Run, a developer's gcloud login locally. Nothing interactive.
internal sealed class GoogleSecretManager(SecretManagerServiceClient client) : ISecretManager
{
    public static GoogleSecretManager Create() => new(SecretManagerServiceClient.Create());

    public async IAsyncEnumerable<string> ListAsync(string project, string prefix, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = new ListSecretsRequest { ParentAsProjectName = ProjectName.FromProject(project), Filter = $"name:{prefix}" };
        await foreach (var secret in client.ListSecretsAsync(request).WithCancellation(cancellationToken))
        {
            if (secret.SecretName?.SecretId is { } id && id.StartsWith(prefix, StringComparison.Ordinal))
            {
                yield return id;
            }
        }
    }

    public async Task<string?> ReadAsync(string project, string secret, CancellationToken cancellationToken)
    {
        try
        {
            var version = await client.AccessSecretVersionAsync(SecretVersionName.FromProjectSecretSecretVersion(project, secret, "latest"), cancellationToken);
            return version.Payload.Data.ToStringUtf8();
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.FailedPrecondition)
        {
            // no secret, or its latest version destroyed or disabled
            return null;
        }
    }

    public async Task<bool> CreateAsync(string project, string secret, IReadOnlyDictionary<string, string> labels, CancellationToken cancellationToken)
    {
        var made = new Secret { Replication = new Replication { Automatic = new Replication.Types.Automatic() } };
        foreach (var (key, value) in labels)
        {
            made.Labels[key] = value;
        }
        try
        {
            await client.CreateSecretAsync(ProjectName.FromProject(project), secret, made, cancellationToken);
            return true;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.AlreadyExists)
        {
            return false;
        }
    }

    public async Task WriteAsync(string project, string secret, string value, CancellationToken cancellationToken)
    {
        var name = SecretName.FromProjectSecret(project, secret);
        var added = await client.AddSecretVersionAsync(name, new SecretPayload { Data = ByteString.CopyFromUtf8(value) }, cancellationToken);
        var older = client.ListSecretVersionsAsync(new ListSecretVersionsRequest { ParentAsSecretName = name, Filter = "state:(ENABLED OR DISABLED)" });
        await foreach (var version in older.WithCancellation(cancellationToken))
        {
            if (version.Name != added.Name)
            {
                await client.DestroySecretVersionAsync(version.SecretVersionName, cancellationToken);
            }
        }
    }

    public async Task<bool> DeleteAsync(string project, string secret, CancellationToken cancellationToken)
    {
        try
        {
            await client.DeleteSecretAsync(SecretName.FromProjectSecret(project, secret), cancellationToken);
            return true;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return false;
        }
    }
}
