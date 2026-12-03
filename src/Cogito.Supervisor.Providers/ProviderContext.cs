using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers;

/// <summary>
/// What a provider is built from: the supervisor's configuration, its data folder (a full path), its loggers, and the
/// catalogue it declares, as the host read and checked it (ADR-0027). A provider that deploys into the catalogue's
/// environments finds an assignment's type with <see cref="CatalogueComposer.TypeOf"/>; a machine-bound one may ignore it.
/// </summary>
public sealed record ProviderContext(IConfiguration Configuration, string DataDirectory, ILoggerFactory Loggers, CatalogueOptions Catalogue);
