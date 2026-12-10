using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Azure.Tests;

// A reporter that records what the provider reports, and gives a key when asked.
internal sealed class FakeWork(WorkAssignment assignment, string? environment = "westeurope") : IWorkReporter
{
    public const string Key = "the-connection-key";

    public WorkAssignment Assignment => assignment;

    // the machine the assignment names, held at its environment's location, as the supervisor resolves it before its
    // provider acts (ADR-0076)
    public Machine Machine { get; } = Machine.Of(assignment.Machine, Assignments.Location(environment ?? "westeurope"));

    // the environment the machine's location names (ADR-0064): these tests name an environment by its region, of those the
    // provider's tests declare
    public ConfiguredEnvironment? Environment { get; set; } = Assignments.Environment(environment);

    public List<(string Phase, string? Message, string? Reference)> Reports { get; } = [];

    public int KeysAsked { get; private set; }

    public Task ReportAsync(string phase, string? message = null, string? reference = null, CancellationToken cancellationToken = default)
    {
        lock (this.Reports)
        {
            this.Reports.Add((phase, message, reference));
        }

        return Task.CompletedTask;
    }

    public Task<string> GetConnectionKeyAsync(CancellationToken cancellationToken = default)
    {
        this.KeysAsked++;
        return Task.FromResult(Key);
    }
}

// A reporter that records the phases a provider reports of a piece of machine work (feature 0029, feature 0061).
internal sealed class FakeMachineWork(MachineAssignment assignment, string? environment = "westeurope") : IMachineWorkReporter
{
    public MachineAssignment Assignment => assignment;

    public Machine Machine { get; } = Machine.Of(assignment.Machine, Assignments.Location(environment ?? "westeurope"));

    public ConfiguredEnvironment? Environment { get; set; } = Assignments.Environment(environment);

    public List<(string Phase, string? Message)> Reports { get; } = [];

    // A machine's work, as the platform gives it: by default, on Assignments' machine; a provision carries its size and
    // the version's bundles (ADR-0077).
    public static MachineAssignment Of(string action, string? machine = null, string? maintenance = "managed", string? size = "small", string? version = "1.2.0") =>
        new(
            machine ?? Assignments.Machine,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            maintenance,
            action == MachineAssignment.Provision ? size : null,
            action == MachineAssignment.Provision ? version : null,
            action == MachineAssignment.Provision && version is not null ? Assignments.Bundles(version) : null);

    public Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default)
    {
        lock (this.Reports)
        {
            this.Reports.Add((phase, message));
        }

        return Task.CompletedTask;
    }
}

// A logger that keeps each line, "Level: message".
internal sealed class ListLogger : ILogger, ILoggerFactory
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (this.Lines)
        {
            this.Lines.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }
}

// The assignments the tests are given, the machine they name, and the bundles of their releases.
internal static class Assignments
{
    public static readonly string Machine = Guid.NewGuid().ToString("N");

    public static readonly string Harness = Guid.NewGuid().ToString("N");

    // A second harness of the account, on the same machine (feature 0061).
    public static readonly string Other = Guid.NewGuid().ToString("N");

    // The machine's VM (ADR-0075).
    public static string Vm => $"machine-{Machine}";

    // An environment's location as the provider says it: the tests' subscription, resource group and the region (ADR-0065).
    public static string Location(string region) =>
        Locations.OfScope("azure", "00000000-0000-0000-0000-000000000001", "harnesses", region);

    // The environment of the region, of those the provider's tests declare; none for one they don't.
    public static ConfiguredEnvironment? Environment(string? region) =>
        region is null ? null : AzureProviderTests.Catalogue.Environments.FirstOrDefault(declared => declared.Region == region);

    public static string Sha256(string version, string rid) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{version}-{rid}")));

    public static string Address(string version, string rid) => $"https://releases.example/echo/{version}/echo-{version}-{rid}.tar.gz";

    public static IReadOnlyList<WorkBundle> Bundles(string version) =>
        [new WorkBundle("linux-x64", Address(version, "linux-x64"), Sha256(version, "linux-x64")), new WorkBundle("linux-arm64", Address(version, "linux-arm64"), Sha256(version, "linux-arm64"))];

    public static WorkAssignment Of(
        string action,
        string? version = "1.2.0",
        string run = "running",
        bool keepData = true,
        string? harness = null,
        string? custody = null,
        bool keepKey = false,
        string? keyOf = null,
        string? machine = null) =>
        new(
            harness ?? Harness,
            machine ?? Machine,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            keepData,
            version,
            new WorkTarget(1, run),
            "echo",
            version is null ? null : Bundles(version),
            custody,
            keepKey,
            keyOf);
}
