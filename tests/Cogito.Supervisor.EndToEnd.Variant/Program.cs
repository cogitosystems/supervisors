using Cogito.Supervisor.EndToEnd.Variant;
using Cogito.Supervisor.Host;

// The end-to-end suite's variant (#5, D2): the supervisor with the provider echo-test, which runs the published echo
// harness on this machine as processes of its own.
return SupervisorProgram.Run(args, EchoRegistration.Instance, Console.Out);
