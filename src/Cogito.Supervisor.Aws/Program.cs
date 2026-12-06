using Cogito.Supervisor.Host;
using Cogito.Supervisor.Providers.Aws;

// aws's variant (feature 0010 R1, ADR-0009): the supervisor with the provider aws, a container variant with no install.
// Its settings (Aws:Group, the environments and their sizes) are given to it, in AWS by deploy/aws's template as
// /settings/appsettings.json from an SSM parameter (ADR-0052); its store is Secrets Manager (ADR-0053).
return SupervisorProgram.Run(args, AwsRegistration.Instance, Console.Out);
