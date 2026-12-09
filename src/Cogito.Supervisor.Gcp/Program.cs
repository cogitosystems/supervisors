using Cogito.Supervisor.Host;
using Cogito.Supervisor.Providers.Gcp;

// gcp's variant (feature 0051 R1, ADR-0009): the supervisor with the provider gcp, a container variant with no install.
// Its settings (Gcp:Project, the environments and their sizes) are given to it, in Google Cloud by deploy/gcp's template
// as /settings/appsettings.json, a Secret Manager secret Cloud Run mounts (ADR-0071); its store is Secret Manager (R18).
return SupervisorProgram.Run(args, GcpRegistration.Instance, Console.Out);
