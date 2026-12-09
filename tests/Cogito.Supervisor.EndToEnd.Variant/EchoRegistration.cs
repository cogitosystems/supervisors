using Cogito.Supervisor.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.EndToEnd.Variant;

/// <summary>
/// The provider <c>echo-test</c> as the host is given it (ADR-0008): not bound to a machine, holding several harnesses,
/// and told by <c>--harnesses &lt;folder&gt;</c> where it keeps them. Its environment is the one its appsettings.json
/// declares. With <c>Echo:Machine</c> true, it has a machine too, that environment's (feature 0029).
/// </summary>
public sealed class EchoRegistration : ProviderRegistration
{
    public const string FolderKey = "Echo:Folder";

    public const string MachineKey = "Echo:Machine";

    public static readonly EchoRegistration Instance = new();

    private EchoRegistration()
    {
    }

    public override string Kind => EchoProvider.Name;

    public override IReadOnlyDictionary<string, string> Switches { get; } = new Dictionary<string, string>
    {
        ["--harnesses"] = FolderKey,
    };

    public override void Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(configuration[FolderKey]))
        {
            throw new ProviderOptionsException(
                "The echo-test provider needs --harnesses <folder>: where it keeps each harness's bundles, data and processes.");
        }
    }

    public override IHarnessProvider Create(ProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // the gateways it starts beat as often as it does, so that a test need not wait the default 30 seconds
        var harnesses = new EchoProvider(
            Path.GetFullPath(context.Configuration[FolderKey]!),
            new HttpClient { Timeout = TimeSpan.FromMinutes(10) },
            context.Configuration["Connection:HeartbeatInterval"],
            context.Loggers.CreateLogger<EchoProvider>());

        return context.Configuration.GetValue<bool>(MachineKey)
            ? new EchoMachine(harnesses, EchoProvider.LocationOf(context.Catalogue.Environments[0].Region ?? "echo"))
            : harnesses;
    }
}
