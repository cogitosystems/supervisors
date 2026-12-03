using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Host.Tests.Fakes;

/// <summary>
/// A provider from outside the host's assembly, plugged in through its registration alone (#3, R6): its switch
/// <c>--fake-target</c> maps to <c>Fake:Target</c>, which it refuses to run without; it is not machine-bound unless told.
/// </summary>
internal sealed class FakeRegistration(bool machineBound = false) : ProviderRegistration
{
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
    public static int Run(string[] args, TextWriter output) =>
        SupervisorProgram.Run([.. args, "--fake-target", "anywhere"], new FakeRegistration(machineBound: true), output);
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

    public Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderType>>([new ProviderType("small", new SizeSpecification(2, 4096, 40, 20, "x64", "Linux"), "Small")]);

    public Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PreflightCheck>>([PreflightCheck.Passed("fake", $"It reaches {target}.")]);
}
