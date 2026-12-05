using Cogito.Supervisor.Host;
using Cogito.Supervisor.Providers.Azure;

// azure's variant (feature 0009 R1, ADR-0009): the supervisor with the provider azure, a container variant with no
// install. Its settings (Azure:Subscription, Azure:ResourceGroup, the environments and their sizes) are given to it,
// in Azure by deploy/azure's template as /settings/appsettings.json (ADR-0033).
return SupervisorProgram.Run(args, AzureRegistration.Instance, Console.Out);
