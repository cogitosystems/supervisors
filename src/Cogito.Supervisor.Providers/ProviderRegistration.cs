using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Secrets;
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
    /// Whether it holds its harnesses' store keys when their owners choose (feature 0031, cogito2 ADR-0543): makes each in
    /// a vault of its own, and seals it to the harness's machine at each install (ADR-0056). From protocol <c>1.8</c>
    /// (feature 0036, ADR-0059) it also names each key by <see cref="Setup.SetupActions.KeyNameOf"/>, makes none for a harness
    /// that reads another's, and keeps the key on a removal whose <c>KeepKey</c> is set.
    /// </summary>
    public virtual bool HoldsKeys => false;

    /// <summary>
    /// The stores its variant opens besides the file (ADR-0055): <c>Store</c> names one of them, or the file. The host
    /// carries no cloud's code, so a store is a cloud's only through the registration of its provider.
    /// </summary>
    public virtual IReadOnlyList<SecretsStoreKind> Stores => [];

    /// <summary>How its supervisor connects: as a supervisor, reporting its kind and what the kind means (ADR-0254, ADR-0012, ADR-0047).</summary>
    public Connector Connector => Connector.Supervisor with { Provider = this.Kind, MachineBound = this.MachineBound, HoldsKeys = this.HoldsKeys };

    /// <summary>Checks its options before any store opens.</summary>
    /// <exception cref="ProviderOptionsException">They are not ones it can run with; the message says why, to a person.</exception>
    public virtual void Validate(IConfiguration configuration)
    {
    }

    /// <summary>Builds the provider: for <c>check</c> before the host exists, and for the run.</summary>
    public abstract IHarnessProvider Create(ProviderContext context);
}
