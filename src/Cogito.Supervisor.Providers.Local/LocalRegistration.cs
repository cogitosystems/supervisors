using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// The provider <c>local</c> as the host is given it (ADR-0008, ADR-0009): bound to this machine, which is its catalogue.
/// It takes no switches: each assignment says where its bundle is (ADR-0019).
/// </summary>
public sealed class LocalRegistration : ProviderRegistration
{
    public static readonly LocalRegistration Instance = new();

    private LocalRegistration()
    {
    }

    public override string Kind => LocalProvider.Name;

    public override bool MachineBound => true;

    public override IHarnessProvider Create(ProviderContext context)
    {
        var processes = new Processes();
        return new LocalProvider(
            new Launcher(processes, context.DataDirectory, context.Loggers.CreateLogger<Launcher>()),
            new AssignmentBundles(
                context.DataDirectory,
                new HttpClient { Timeout = TimeSpan.FromMinutes(10) },
                context.Loggers.CreateLogger<AssignmentBundles>(),
                AssignmentBundles.RidOf(OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture)),
            context.Loggers.CreateLogger<LocalProvider>(),
            machine: () => HostSpecification.Read(context.DataDirectory),
            // its one machine is the one environment its catalogue declares (feature 0029)
            environment: context.Catalogue.Environments.FirstOrDefault()?.Key ?? CatalogueOptions.DefaultKey,
            // where it remembers the reboot it ran, so that its work read again once the machine is back isn't run again
            data: context.DataDirectory);
    }
}
