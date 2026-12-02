using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers;

/// <summary>What a provider is built from: the supervisor's configuration, its data folder (a full path) and its loggers.</summary>
public sealed record ProviderContext(IConfiguration Configuration, string DataDirectory, ILoggerFactory Loggers);
