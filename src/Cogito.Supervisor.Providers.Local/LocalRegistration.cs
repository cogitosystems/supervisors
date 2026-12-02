using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// The provider <c>local</c> as the host is given it (ADR-0008, ADR-0009): bound to this machine, which is its catalogue;
/// <c>--releases &lt;address|folder&gt;</c> says where it fetches each version's bundle (ADR-0342).
/// </summary>
public sealed class LocalRegistration : ProviderRegistration
{
    public static readonly LocalRegistration Instance = new();

    private LocalRegistration()
    {
    }

    public override string Kind => LocalProvider.Name;

    public override IReadOnlyDictionary<string, string> Switches { get; } = new Dictionary<string, string>
    {
        ["--releases"] = Bundles.ReleasesKey,
    };

    public override bool MachineBound => true;

    public override bool HoldsOneHarness => true;

    public override IHarnessProvider Create(ProviderContext context)
    {
        var releases = context.Configuration[Bundles.ReleasesKey] is { Length: > 0 } given ? given : Bundles.DefaultReleases;
        var processes = new Processes();
        return new LocalProvider(
            new Launcher(processes, context.DataDirectory, context.Loggers.CreateLogger<Launcher>()),
            new Bundles(
                releases,
                context.DataDirectory,
                new HttpClient { Timeout = TimeSpan.FromMinutes(10) },
                context.Loggers.CreateLogger<Bundles>(),
                Bundles.RidOf(OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture)),
            context.Loggers.CreateLogger<LocalProvider>(),
            machine: () => HostSpecification.Read(context.DataDirectory));
    }
}
