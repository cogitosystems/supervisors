
namespace Cogito.Supervisor.Providers;

/// <summary>
/// Where a supervisor makes its harnesses' machines (ADR-0305): one method per action the platform assigns (ADR-0304),
/// each given the assignment through its reporter, each safe to repeat, since an assignment a supervisor lost may be
/// given to another, or to it again, halfway through (ADR-0295). An action that returns has reached its target and is
/// reported done; one that throws <see cref="WorkFailedException"/> is reported failed with its message.
/// </summary>
public interface IHarnessProvider
{
    /// <summary>The provider's kind, reported at enrolment, which its environment adopts (ADR-0254).</summary>
    string Kind { get; }

    Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken);

    Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken);

    Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken);

    Task StopAsync(IWorkReporter work, CancellationToken cancellationToken);

    Task StartAsync(IWorkReporter work, CancellationToken cancellationToken);

    Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken);

    /// <summary>
    /// The provider's own checks of what it needs (ADR-0329), beside the ones every provider shares: each reads, lists,
    /// asks or dry-runs, and changes nothing. A message says what was found and, when not passed, what to do, and never
    /// carries a secret.
    /// </summary>
    Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken);

    // The provider's own types in the environment its configuration declares (R2, ADR-0460), each with its
    // specification; a machine-bound provider has one, its machine, whatever the environment.
    Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken);
}
