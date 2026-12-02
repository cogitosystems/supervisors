using Cogito.Supervisor.Host;
using Cogito.Supervisor.Providers.Local;
using Cogito.Supervisor.Providers.Local.Installation;

// local's variant (ADR-0009): `install` and `uninstall` make it a systemd service on this machine (#3, D5); everything
// else runs the supervisor with the provider local.
return InstallCommand.Handles(args)
    ? await InstallCommand.RunAsync(args, Console.Out)
    : SupervisorProgram.Run(args, LocalRegistration.Instance, Console.Out);
