using Cogito.Supervisor.Bundles;
using Cogito.Supervisor.Launcher;

// local's launcher (feature 0040, ADR-0061): what the supervisor's user may run as root, and nothing else.
return await LauncherProgram.RunAsync(args, new LinuxLauncherHost(), Console.Out, SignatureVerifier.Default);
