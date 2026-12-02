using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// A provider, as the host asks it everything it needs before and around <see cref="IHarnessProvider"/> (ADR-0008): its
/// kind, the command-line switches it reads, whether its catalogue is this machine, checking its options, and building
/// it. A variant gives the host one (ADR-0009); the host names no provider.
/// </summary>
public abstract class ProviderRegistration
{
    /// <summary>The provider's kind, which its <see cref="IHarnessProvider.Kind"/> reports.</summary>
    public abstract string Kind { get; }

    /// <summary>The command-line switches it reads, each mapped to its configuration key: <c>--harnesses</c> to <c>Harnesses</c>, say.</summary>
    public virtual IReadOnlyDictionary<string, string> Switches { get; } = new Dictionary<string, string>();

    /// <summary>Whether it is bound to this machine, which is then its catalogue's one environment (ADR-0459).</summary>
    public virtual bool MachineBound => false;

    /// <summary>
    /// Whether an environment of its kind holds one harness (ADR-0339). Reported at enrolment beside
    /// <see cref="MachineBound"/>, so that the platform reads neither from the kind's name (ADR-0012).
    /// </summary>
    public virtual bool HoldsOneHarness => false;

    /// <summary>How its supervisor connects: as a supervisor, reporting its kind and what the kind means (ADR-0254, ADR-0012).</summary>
    public Connector Connector => Connector.Supervisor with { Provider = this.Kind, MachineBound = this.MachineBound, HoldsOneHarness = this.HoldsOneHarness };

    /// <summary>Checks its options before any store opens.</summary>
    /// <exception cref="ProviderOptionsException">They are not ones it can run with; the message says why, to a person.</exception>
    public virtual void Validate(IConfiguration configuration)
    {
    }

    /// <summary>Builds the provider: for <c>check</c> before the host exists, and for the run.</summary>
    public abstract IHarnessProvider Create(ProviderContext context);
}
