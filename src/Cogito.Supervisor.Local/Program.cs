using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Host;
using Cogito.Supervisor.Providers.Local;
using Cogito.Supervisor.Providers.Local.Installation;
using Microsoft.Extensions.Configuration;

// local's variant (ADR-0009): `install` and `uninstall` make it a systemd service on this machine (#3, D5); everything
// else runs the supervisor with the provider local.
// install runs before any host is built, so it reads the address a bare token connects to itself (ADR-0074)
return InstallCommand.Handles(args)
    ? await InstallCommand.RunAsync(args, Console.Out, ConnectionKey.AddressOf(PlatformBaseUrl()))
    : SupervisorProgram.Run(args, LocalRegistration.Instance, Console.Out);

static string? PlatformBaseUrl() =>
    new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true)
        .AddEnvironmentVariables()
        .Build()["Connection:PlatformBaseUrl"];
