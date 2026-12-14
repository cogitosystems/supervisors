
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

    /// <summary>
    /// Whether its harnesses' data is kept on the supervisor's own volume, which the shared <c>disk</c> check then holds
    /// to its thresholds. A cloud provider's is on its machines, so the check only reports what is free (#65).
    /// </summary>
    bool KeepsHarnessDataOnItsVolume => true;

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

    // The location of an environment its configuration declares (ADR-0064, ADR-0065): derived, never configured, and the
    // same every time; a machine-bound provider's is its machine's. Throws when it cannot be derived yet (a cloud it
    // could not reach), and the supervisor asks again later.
    Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken);

    // The provider's own types in an environment its configuration declares (R2, ADR-0460), each with its
    // specification; a machine-bound provider has one, its machine, whatever the environment.
    Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken);
}
