using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Host.Tests.Fakes;

/// <summary>
/// A provider from outside the host's assembly, plugged in through its registration alone (#3, R6): its switch
/// <c>--fake-target</c> maps to <c>Fake:Target</c>, which it refuses to run without; it is not machine-bound unless told.
/// </summary>
internal sealed class FakeRegistration(bool machineBound = false, IReadOnlyList<SecretsStoreKind>? stores = null) : ProviderRegistration
{
    public override IReadOnlyList<SecretsStoreKind> Stores => stores ?? [];

    public const string TargetKey = "Fake:Target";

    public const string NoTarget = "The fake provider needs --fake-target <target>.";

    public override string Kind => "fake";

    public override IReadOnlyDictionary<string, string> Switches { get; } = new Dictionary<string, string>
    {
        ["--fake-target"] = TargetKey,
    };

    public override bool MachineBound => machineBound;

    /// <summary>The providers it built, each with the target it was given.</summary>
    public List<FakeTargetProvider> Created { get; } = [];

    /// <summary>The contexts it was built from, in order (ADR-0027).</summary>
    public List<ProviderContext> Contexts { get; } = [];

    public override void Validate(IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration[TargetKey]))
        {
            throw new ProviderOptionsException(NoTarget);
        }
    }

    public override IHarnessProvider Create(ProviderContext context)
    {
        this.Contexts.Add(context);
        var provider = new FakeTargetProvider(context.Configuration[TargetKey]!, context.DataDirectory);
        this.Created.Add(provider);
        return provider;
    }

    /// <summary>
    /// Runs the supervisor with a machine-bound fake provider and its target, for tests of the host rather than of the
    /// registration.
    /// </summary>
    public static int Run(string[] args, TextWriter output, IReadOnlyList<SecretsStoreKind>? stores = null) =>
        SupervisorProgram.Run([.. args, "--fake-target", "anywhere"], new FakeRegistration(machineBound: true, stores), output);
}

/// <summary>
/// A vault store a variant gives the host (feature 0010 R18, ADR-0055): <c>fakevault</c> at <c>https://…</c>, its entries
/// held in memory under <c>&lt;StoreName&gt;-&lt;entry&gt;</c>, shared by every store it opens, as a cloud's vault is.
/// </summary>
internal sealed class FakeVaultKind : SecretsStoreKind
{
    public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

    public List<(Uri Uri, string StoreName)> Opened { get; } = [];

    public override string Name => "fakevault";

    public override string Address => "https://<vault>.example/";

    public override void Validate(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new StoreKeyException($"--store-uri is not a fake vault's address: it must look like {this.Address}.");
        }
    }

    public override ISecretsStore Open(Uri uri, string storeName)
    {
        this.Opened.Add((uri, storeName));
        return new Store(this.Secrets, storeName + "-");
    }

    private sealed class Store(Dictionary<string, string> secrets, string prefix) : ISecretsStore
    {
        public IReadOnlyCollection<string> Names => [.. secrets.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Select(name => name[prefix.Length..])];

        public string? Get(string name) => secrets.GetValueOrDefault(prefix + name);

        public void Set(string name, string value) => secrets[prefix + name] = value;

        public bool Remove(string name) => secrets.Remove(prefix + name);
    }
}

/// <summary>A provider whose every action does nothing, with one check, <c>fake</c>, that passes naming its target.</summary>
internal sealed class FakeTargetProvider(string target, string dataDirectory) : IHarnessProvider
{
    public string Target => target;

    public string DataDirectory => dataDirectory;

    public string Kind => "fake";

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        Task.FromResult(Locations.OfScope("fake", environment.Region ?? "machine"));

    public Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("small", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), "Small")]);

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PreflightCheck>>([PreflightCheck.Passed("fake", $"It reaches {target}.")]);
}
