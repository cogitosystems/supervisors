using Cogito.Supervisor.Secrets.Gcp;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers.Gcp;

// The section Gcp (R2, ADR-0069): the group's project, which is the boundary of everything the supervisor makes and acts
// on, and where its store and its harnesses' keys are kept. Required; nothing else is set.
public sealed record GcpOptions(string Project)
{
    public const string Section = "Gcp";

    public const string ProjectKey = SecretManagerStoreKind.ProjectKey;

    // Reads and checks the section.
    // ProviderOptionsException: the project is missing or not a project id, naming it and what to write (exit 1).
    public static GcpOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var project = configuration[ProjectKey]?.Trim();
        if (string.IsNullOrEmpty(project))
        {
            throw new ProviderOptionsException(
                $"{ProjectKey} is not set: set it to the id of the group's project, which the supervisor's template was deployed in and which is all it may act on (ADR-0069).");
        }

        if (!SecretManagerStoreKind.IsProject(project))
        {
            throw new ProviderOptionsException(
                $"{ProjectKey} is '{project}': a project id is 6 to 30 lower-case letters, digits and hyphens, starting with a letter (the id, not the project's name or number).");
        }

        return new GcpOptions(project);
    }
}
